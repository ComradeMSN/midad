using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Sparse raster layer made of 512x512 BGRA premultiplied tiles.
/// Unpainted (fully transparent) regions allocate no memory at all.
/// All access goes through <see cref="SyncRoot"/> because the render thread reads tiles.
/// </summary>
public sealed class TileBuffer : IDisposable
{
    public const int TileSize = 512;

    private readonly Dictionary<(int tx, int ty), SKBitmap> _tiles = new();
    private readonly Dictionary<(int tx, int ty), SKImage> _images = new();

    public TileBuffer(int width, int height)
    {
        Width = width;
        Height = height;
        TilesX = (width + TileSize - 1) / TileSize;
        TilesY = (height + TileSize - 1) / TileSize;
    }

    public object SyncRoot { get; } = new();
    public int Width { get; }
    public int Height { get; }
    public int TilesX { get; }
    public int TilesY { get; }

    /// <summary>Bumped on every change so caches (overview, thumbnails) know to refresh.</summary>
    public int Version { get; private set; }

    public int TileCount { get { lock (SyncRoot) return _tiles.Count; } }
    public long AllocatedBytes => (long)TileCount * TileSize * TileSize * 4;

    public bool InRange(int tx, int ty) => tx >= 0 && ty >= 0 && tx < TilesX && ty < TilesY;

    /// <summary>Returns the tile, or null when it was never painted (and create is false).</summary>
    public SKBitmap? GetTile(int tx, int ty, bool create)
    {
        if (!InRange(tx, ty)) return null;
        lock (SyncRoot)
        {
            if (_tiles.TryGetValue((tx, ty), out var t)) return t;
            if (!create) return null;
            t = new SKBitmap(new SKImageInfo(TileSize, TileSize, SKColorType.Bgra8888, SKAlphaType.Premul));
            t.Erase(SKColors.Transparent);
            _tiles[(tx, ty)] = t;
            return t;
        }
    }

    /// <summary>Raised (outside the lock) after a tile's pixels changed or the tile was added or removed.</summary>
    public event Action<int, int>? TileChanged;

    /// <summary>Call after mutating a tile's pixels (also calls NotifyPixelsChanged).</summary>
    public void MarkDirty(int tx, int ty)
    {
        lock (SyncRoot)
        {
            if (_tiles.TryGetValue((tx, ty), out var t)) t.NotifyPixelsChanged();
            if (_images.Remove((tx, ty), out var img)) img.Dispose();
            Version++;
        }
        TileChanged?.Invoke(tx, ty);
    }

    public bool HasTile(int tx, int ty)
    {
        lock (SyncRoot) return _tiles.ContainsKey((tx, ty));
    }

    /// <summary>Copy of a tile's raw BGRA bytes, or null if the tile does not exist (used by undo).</summary>
    public byte[]? CopyTileBytes(int tx, int ty)
    {
        lock (SyncRoot)
            return _tiles.TryGetValue((tx, ty), out var t) ? t.GetPixelSpan().ToArray() : null;
    }

    /// <summary>Puts a tile back to the given bytes; null removes the tile (used by undo / redo).</summary>
    public void RestoreTile(int tx, int ty, byte[]? data)
    {
        lock (SyncRoot)
        {
            if (data == null)
            {
                if (_tiles.Remove((tx, ty), out var old)) old.Dispose();
            }
            else
            {
                var t = GetTile(tx, ty, true)!;
                data.CopyTo(t.GetPixelSpan());
            }
        }
        MarkDirty(tx, ty);
    }

    /// <summary>Frees the given tiles if they became fully transparent (for example after erasing).</summary>
    public void CompactTiles(IEnumerable<(int tx, int ty)> keys)
    {
        foreach (var key in keys)
        {
            bool removed;
            lock (SyncRoot)
            {
                removed = _tiles.TryGetValue(key, out var t) && IsEmpty(t);
                if (removed)
                {
                    _tiles[key].Dispose();
                    _tiles.Remove(key);
                }
            }
            if (removed) MarkDirty(key.tx, key.ty);
        }
    }

    /// <summary>Most tile snapshots kept for drawing; enough for a full screen at 25% zoom.</summary>
    private const int MaxCachedImages = 256;
    private readonly Queue<(int tx, int ty)> _imageOrder = new();

    /// <summary>
    /// Immutable snapshot of a tile for on-screen drawing, cached until the tile changes.
    /// Only recently drawn tiles are cached, so memory stays near one copy of the layer.
    /// </summary>
    public SKImage? GetImage(int tx, int ty)
    {
        lock (SyncRoot)
        {
            if (_images.TryGetValue((tx, ty), out var img)) return img;
            if (!_tiles.TryGetValue((tx, ty), out var t)) return null;
            img = SKImage.FromBitmap(t);
            _images[(tx, ty)] = img;
            _imageOrder.Enqueue((tx, ty));
            while (_images.Count > MaxCachedImages && _imageOrder.TryDequeue(out var old))
                if (_images.Remove(old, out var oldImg)) oldImg.Dispose();
            return img;
        }
    }

    /// <summary>Draws one tile without caching a snapshot (compositing, overview, export). Returns false if the tile is empty.</summary>
    public bool DrawTileUncached(SKCanvas canvas, int tx, int ty, SKRect dst, SKSamplingOptions sampling, SKPaint? paint = null)
    {
        lock (SyncRoot)
        {
            if (_images.TryGetValue((tx, ty), out var cached))
            {
                canvas.DrawImage(cached, SKRect.Create(0, 0, TileSize, TileSize), dst, sampling, paint);
                return true;
            }
            if (!_tiles.TryGetValue((tx, ty), out var t)) return false;
            using var img = SKImage.FromPixels(t.PeekPixels()); // wraps the pixels, no copy
            canvas.DrawImage(img, SKRect.Create(0, 0, TileSize, TileSize), dst, sampling, paint);
            return true;
        }
    }

    /// <summary>A full copy of this layer's pixels (for Duplicate Layer / Clone Era).</summary>
    public TileBuffer Clone()
    {
        var copy = new TileBuffer(Width, Height);
        lock (SyncRoot)
            foreach (var (key, t) in _tiles)
            {
                var n = new SKBitmap(t.Info);
                t.GetPixelSpan().CopyTo(n.GetPixelSpan());
                copy._tiles[key] = n;
            }
        return copy;
    }

    /// <summary>Frees tiles whose pixels are all fully transparent.</summary>
    public void Compact()
    {
        lock (SyncRoot)
        {
            foreach (var key in _tiles.Keys.ToList())
            {
                if (!IsEmpty(_tiles[key])) continue;
                _tiles[key].Dispose();
                _tiles.Remove(key);
                if (_images.Remove(key, out var img)) img.Dispose();
            }
            Version++;
        }
    }

    internal static bool IsEmpty(SKBitmap bmp)
    {
        var span = bmp.GetPixelSpan();
        for (var i = 3; i < span.Length; i += 4)
            if (span[i] != 0) return false;
        return true;
    }

    /// <summary>
    /// Draws into every tile that intersects <paramref name="docBounds"/>, creating tiles as needed.
    /// The callback receives a canvas already translated into document coordinates.
    /// </summary>
    public void DrawRegion(SKRectI docBounds, Action<SKCanvas> draw)
    {
        var tx0 = Math.Max(0, docBounds.Left / TileSize);
        var ty0 = Math.Max(0, docBounds.Top / TileSize);
        var tx1 = Math.Min(TilesX - 1, (docBounds.Right - 1) / TileSize);
        var ty1 = Math.Min(TilesY - 1, (docBounds.Bottom - 1) / TileSize);
        for (var ty = ty0; ty <= ty1; ty++)
        for (var tx = tx0; tx <= tx1; tx++)
        {
            var tile = GetTile(tx, ty, true)!;
            lock (SyncRoot)
            {
                using (var c = new SKCanvas(tile))
                {
                    c.Translate(-tx * TileSize, -ty * TileSize);
                    draw(c);
                }
            }
            MarkDirty(tx, ty);
        }
        Compact();
    }

    /// <summary>Tiles currently allocated, as keys. Caller must hold SyncRoot while using images.</summary>
    public List<(int tx, int ty)> Keys()
    {
        lock (SyncRoot) return _tiles.Keys.ToList();
    }

    public void Dispose()
    {
        lock (SyncRoot)
        {
            foreach (var t in _tiles.Values) t.Dispose();
            foreach (var i in _images.Values) i.Dispose();
            _tiles.Clear();
            _images.Clear();
        }
    }
}
