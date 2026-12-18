using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Midad.Models;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Opening and saving maps without ever holding a whole 24K image in memory:
/// PNG import decodes 512 rows at a time and keeps only tiles that have visible pixels,
/// PNG export composites and compresses 512-row strips straight into the file,
/// and .midad is a ZIP of manifest.json plus one lossless PNG per non-empty tile.
/// All methods run on a background thread.
/// </summary>
public static class DocumentIO
{
    private const int T = TileBuffer.TileSize;
    public const int MaxSide = 24000;

    // ---------------- Image import (PNG, JPG, WebP, BMP, GIF) ----------------

    public static CanvasDocument ImportPng(string path, IProgress<double>? progress = null) => ImportImage(path, progress);

    public static CanvasDocument ImportImage(string path, IProgress<double>? progress = null)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("This file is not an image Midad can read.");
        var w = codec.Info.Width;
        var h = codec.Info.Height;
        if (w > MaxSide || h > MaxSide) throw new InvalidDataException($"The image is {w} x {h}; Midad opens images up to {MaxSide} px on each side.");

        var doc = CanvasDocument.ForImage(w, h, Path.GetFileNameWithoutExtension(path), out var pixels);
        var rowBytes = w * 4;
        var strip = new byte[rowBytes * T];
        var full = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);

        if (codec.StartScanlineDecode(full) == SKCodecResult.Success)
        {
            for (var y0 = 0; y0 < h; y0 += T)
            {
                var rows = Math.Min(T, h - y0);
                Array.Clear(strip);
                unsafe
                {
                    fixed (byte* p = strip) codec.GetScanlines((IntPtr)p, rows, rowBytes);
                }
                SliceStrip(pixels, strip, w, y0 / T, rows);
                progress?.Report((double)(y0 + rows) / h);
            }
        }
        else
        {
            // Interlaced PNGs (and some other formats) cannot be read row by row: decode whole (still sliced, empty tiles dropped).
            stream.Position = 0;
            using var bmp = SKBitmap.Decode(stream, full) ?? throw new InvalidDataException("The image could not be decoded.");
            var all = bmp.GetPixelSpan();
            for (var y0 = 0; y0 < h; y0 += T)
            {
                var rows = Math.Min(T, h - y0);
                Array.Clear(strip);
                all.Slice(y0 * rowBytes, rows * rowBytes).CopyTo(strip);
                SliceStrip(pixels, strip, w, y0 / T, rows);
                progress?.Report((double)(y0 + rows) / h);
            }
        }
        return doc;
    }

    /// <summary>Cuts one 512-row strip into tiles, skipping tiles with no visible pixel.</summary>
    private static void SliceStrip(TileBuffer layer, byte[] strip, int w, int ty, int rows)
    {
        var px = MemoryMarshal.Cast<byte, uint>(strip);
        for (var tx = 0; tx * T < w; tx++)
        {
            var x0 = tx * T;
            var cols = Math.Min(T, w - x0);
            var any = false;
            for (var r = 0; r < rows && !any; r++)
            {
                var row = px.Slice(r * w + x0, cols);
                foreach (var c in row)
                    if ((c & 0xFF000000u) != 0) { any = true; break; }
            }
            if (!any) continue;
            var tile = new byte[T * T * 4];
            for (var r = 0; r < rows; r++)
                Buffer.BlockCopy(strip, (r * w + x0) * 4, tile, r * T * 4, cols * 4);
            layer.RestoreTile(tx, ty, tile);
        }
    }

    // ---------------- PNG export ----------------

    /// <summary>
    /// Writes the composited map (background + visible layers, never reference layers) as a PNG, 512 rows at a time.
    /// <paramref name="stack"/> replaces the layers shown now (batch export draws one era in one language).
    /// </summary>
    public static void ExportPng(CanvasDocument doc, string path, IProgress<double>? progress = null, RenderLayer[]? stack = null)
    {
        stack ??= doc.ExportStack();
        int w = doc.Width, h = doc.Height;
        var opaque = doc.Background.Alpha == 255;
        var channels = opaque ? 3 : 4;
        var tmp = path + ".part";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            fs.Write([137, 80, 78, 71, 13, 10, 26, 10]);
            var ihdr = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
            BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
            ihdr[8] = 8;                     // bits per channel
            ihdr[9] = (byte)(opaque ? 2 : 6); // RGB or RGBA
            WriteChunk(fs, "IHDR", ihdr);

            using (var idat = new IdatStream(fs))
            using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
            using (var stripBmp = new SKBitmap(new SKImageInfo(w, T, SKColorType.Bgra8888, SKAlphaType.Premul)))
            using (var canvas = new SKCanvas(stripBmp))
            {
                var line = new byte[1 + w * channels];
                var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
                for (var y0 = 0; y0 < h; y0 += T)
                {
                    var ty = y0 / T;
                    canvas.Clear(doc.Background);
                    for (var tx = 0; tx < doc.TilesX; tx++)
                        CanvasDocument.CompositeTile(canvas, stack, tx, ty, SKRect.Create(tx * T, 0, T, T), sampling);
                    canvas.Flush();

                    var px = MemoryMarshal.Cast<byte, uint>(stripBmp.GetPixelSpan());
                    var rows = Math.Min(T, h - y0);
                    for (var r = 0; r < rows; r++)
                    {
                        WriteRow(px.Slice(r * w, w), line, channels);
                        z.Write(line);
                    }
                    progress?.Report((double)(y0 + rows) / h);
                }
            }
            WriteChunk(fs, "IEND", []);
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>One PNG row with the Sub filter (great for flat map colours): straight RGB(A) from premultiplied BGRA.</summary>
    private static void WriteRow(ReadOnlySpan<uint> src, byte[] line, int channels)
    {
        line[0] = 1; // Sub filter
        Span<byte> prev = stackalloc byte[4];
        prev.Clear();
        var o = 1;
        foreach (var c in src)
        {
            int a = (int)(c >> 24), r = (int)((c >> 16) & 0xFF), g = (int)((c >> 8) & 0xFF), b = (int)(c & 0xFF);
            if (a != 255 && a != 0)
            {
                r = Math.Min(255, (r * 255 + a / 2) / a);
                g = Math.Min(255, (g * 255 + a / 2) / a);
                b = Math.Min(255, (b * 255 + a / 2) / a);
            }
            line[o++] = (byte)(r - prev[0]); prev[0] = (byte)r;
            line[o++] = (byte)(g - prev[1]); prev[1] = (byte)g;
            line[o++] = (byte)(b - prev[2]); prev[2] = (byte)b;
            if (channels == 4) { line[o++] = (byte)(a - prev[3]); prev[3] = (byte)a; }
        }
    }

    private static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> head = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
        for (var i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        s.Write(head);
        s.Write(data);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, head[4..]), data) ^ 0xFFFFFFFFu;
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        s.Write(tail);
    }

    /// <summary>Collects compressed bytes and writes them out as 1 MB IDAT chunks.</summary>
    private sealed class IdatStream(Stream output) : Stream
    {
        private readonly byte[] _buf = new byte[1 << 20];
        private int _n;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                var k = Math.Min(data.Length, _buf.Length - _n);
                data[..k].CopyTo(_buf.AsSpan(_n));
                _n += k;
                data = data[k..];
                if (_n == _buf.Length) FlushChunk();
            }
        }

        private void FlushChunk()
        {
            if (_n == 0) return;
            WriteChunk(output, "IDAT", _buf.AsSpan(0, _n));
            _n = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) FlushChunk();
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static class Crc32
    {
        private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }

    // ---------------- .midad ----------------
    //
    // Version 2: manifest.json holds the layer tree (eras, then global stack, top first); every raster
    // layer's tiles are PNGs in layers/<id>/<tx>_<ty>.png. Version 1 (one layer in layers/0) still opens.

    private sealed class Manifest
    {
        public string Format { get; set; } = "midad";
        public int Version { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string Background { get; set; } = "#00000000";
        public List<ManifestNode>? Eras { get; set; }
        public List<ManifestNode>? Globals { get; set; }
        public List<ManifestV1Layer>? Layers { get; set; } // version 1
        public MapSettings? Settings { get; set; }
    }

    private sealed class ManifestNode
    {
        public string Name { get; set; } = "";
        public string Role { get; set; } = nameof(LayerRole.EraMap);
        public bool Visible { get; set; } = true;
        public bool Locked { get; set; }
        public double Opacity { get; set; } = 100;
        public string Blend { get; set; } = "Normal";
        public bool Expanded { get; set; } = true;
        public bool ActiveEra { get; set; }
        public int Group { get; set; }
        public string? Folder { get; set; }
        public List<ManifestNode>? Children { get; set; }
        public GlowSettings? Glow { get; set; }
        public StripeStyle? Stripes { get; set; }
        public string? Id { get; set; }
        public string? LinkId { get; set; }
        /// <summary>Older maps: one placed flag per layer (now merged into one Flags layer per era when opened).</summary>
        public ManifestFlag? Flag { get; set; }
        /// <summary>The placed flags of a Flags layer, bottom first.</summary>
        public List<ManifestFlag>? Flags { get; set; }
        public List<MapLabel>? Labels { get; set; }
    }

    /// <summary>
    /// Older maps had one layer per placed flag. Per the user, an era keeps all its flags in one Flags layer: the
    /// shown one-flag layers side by side in a list are joined into the top one (the flags keep their drawing order).
    /// </summary>
    private static void MergeLegacyFlags(System.Collections.ObjectModel.ObservableCollection<LayerNode> list, HashSet<LayerNode> legacy)
    {
        foreach (var n in list) MergeLegacyFlags(n.Children, legacy);
        var olds = list.Where(n => legacy.Contains(n) && n.IsVisible).ToList();
        if (olds.Count < 2) return;
        var keep = olds[0]; // top of the panel = drawn last
        var flags = new List<PlacedFlag>();
        for (var i = olds.Count - 1; i >= 0; i--) flags.AddRange(olds[i].PlacedFlags!);
        keep.PlacedFlags = flags;
        keep.Name = "Flags";
        foreach (var o in olds.Skip(1)) list.Remove(o);
    }

    /// <summary>A placed flag: its picture (flags/&lt;hash&gt;.png, stored once) and its box on the map.</summary>
    private sealed class ManifestFlag
    {
        public string Picture { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string? Source { get; set; }
        public string? NameEn { get; set; }
        public string? NameAr { get; set; }
        public int? Year { get; set; }
        /// <summary>The territory colour under the flag, #RRGGBB.</summary>
        public string? Color { get; set; }
    }

    private sealed record ManifestV1Layer(string Name, string Folder);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Saves to a temporary file first, so a failed save never damages the previous file.</summary>
    /// <summary>The whole map as a PNG, longest side <paramref name="max"/> pixels.</summary>
    public static byte[] Thumbnail(CanvasDocument doc, int max)
    {
        var ov = doc.GetOverview();
        var k = Math.Min(1f, max / (float)Math.Max(ov.Width, ov.Height));
        int w = Math.Max(1, (int)Math.Round(ov.Width * k)), h = Math.Max(1, (int)Math.Round(ov.Height * k));
        using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        surf.Canvas.Clear(doc.Background);
        lock (doc.OverviewLock)
            surf.Canvas.DrawImage(ov, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var img = surf.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    public static void SaveMidad(CanvasDocument doc, string path, IProgress<double>? progress = null)
    {
        // Snapshot the tree first (the caller keeps the UI from changing it while saving).
        var buffers = new List<TileBuffer>();
        var pictures = new Dictionary<string, FlagPicture>();
        ManifestNode Describe(LayerNode n)
        {
            var m = new ManifestNode
            {
                Name = n.Name, Role = n.Role.ToString(), Visible = n.IsVisible, Locked = n.IsLocked, Opacity = n.Opacity,
                Blend = n.BlendMode, Expanded = n.IsExpanded, ActiveEra = n.IsActiveEra, Group = n.Group,
                Glow = n.Role == LayerRole.Glow ? n.Glow : null,
                Stripes = n.Stripes,
                Id = n.Id, LinkId = n.LinkId,
                Labels = n.Labels,
            };
            if (n.PlacedFlags is { } flags)
                m.Flags = flags.Select(f =>
                {
                    var pic = $"flags/{f.Picture.Key}.png";
                    pictures[pic] = f.Picture;
                    return new ManifestFlag
                    {
                        Picture = pic, X = f.Rect.Left, Y = f.Rect.Top, Width = f.Rect.Width, Height = f.Rect.Height,
                        Source = f.Source, NameEn = f.NameEn, NameAr = f.NameAr, Year = f.Year,
                        Color = f.Color is { } fc ? $"#{fc.Red:X2}{fc.Green:X2}{fc.Blue:X2}" : null,
                    };
                }).ToList();
            if (n.Pixels != null)
            {
                m.Folder = $"layers/{buffers.Count}";
                buffers.Add(n.Pixels);
            }
            if (n.Children.Count > 0) m.Children = n.Children.Select(Describe).ToList();
            return m;
        }
        var bg = doc.Background;
        var manifest = new Manifest
        {
            Version = 2, Width = doc.Width, Height = doc.Height, Background = $"#{bg.Alpha:X2}{bg.Red:X2}{bg.Green:X2}{bg.Blue:X2}",
            Eras = doc.Eras.Select(Describe).ToList(),
            Globals = doc.Globals.Select(Describe).ToList(),
            Settings = doc.Settings,
        };

        var tmp = path + ".part";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var e = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open())
                JsonSerializer.Serialize(e, manifest, Json);

            // A small picture of the map, shown by Windows Explorer as the file's thumbnail (like Paint.NET).
            try
            {
                var png = Thumbnail(doc, 512);
                using var te = zip.CreateEntry("thumbnail.png", CompressionLevel.NoCompression).Open();
                te.Write(png);
            }
            catch { /* a missing thumbnail never stops a save */ }

            // Placed flags keep their original picture, so they can be moved and resized again after opening.
            foreach (var (name, pic) in pictures)
            {
                using var fe = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                fe.Write(pic.Png);
            }

            var all = buffers.SelectMany((b, id) => b.Keys().Select(k => (id, b, k.tx, k.ty))).ToList();
            var info = new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul);
            var done = 0;
            foreach (var chunk in all.Chunk(64))
            {
                // Encode in parallel, write to the ZIP in order (PNG is already compressed).
                var pngs = new byte[chunk.Length][];
                Parallel.For(0, chunk.Length, i =>
                {
                    var bytes = chunk[i].b.CopyTileBytes(chunk[i].tx, chunk[i].ty);
                    if (bytes == null) return;
                    using var img = SKImage.FromPixelCopy(info, bytes, T * 4);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                    pngs[i] = data.ToArray();
                });
                for (var i = 0; i < chunk.Length; i++)
                {
                    if (pngs[i] == null) continue;
                    using var e = zip.CreateEntry($"layers/{chunk[i].id}/{chunk[i].tx}_{chunk[i].ty}.png", CompressionLevel.NoCompression).Open();
                    e.Write(pngs[i]);
                }
                done += chunk.Length;
                progress?.Report((double)done / Math.Max(1, all.Count));
            }
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static CanvasDocument LoadMidad(string path, IProgress<double>? progress = null)
    {
        using var zip = ZipFile.OpenRead(path);
        var me = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("This is not a Midad file (no manifest.json).");
        Manifest m;
        using (var s = me.Open())
            m = JsonSerializer.Deserialize<Manifest>(s, Json) ?? throw new InvalidDataException("The manifest is empty.");
        if (m.Format != "midad") throw new InvalidDataException("This is not a Midad file.");
        if (m.Version > 2) throw new InvalidDataException($"This file was saved by a newer Midad (format {m.Version}).");
        if (m.Width is < 1 or > MaxSide || m.Height is < 1 or > MaxSide) throw new InvalidDataException("The map size in this file is not valid.");

        var doc = new CanvasDocument(m.Width, m.Height) { Background = SKColor.Parse(m.Background), Settings = m.Settings ?? new MapSettings() };
        var folders = new Dictionary<string, TileBuffer>();
        var pictures = new Dictionary<string, FlagPicture?>();
        FlagPicture? Picture(string name)
        {
            if (pictures.TryGetValue(name, out var p)) return p;
            try
            {
                if (zip.GetEntry(name) is { } fe)
                {
                    using var s = fe.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    p = new FlagPicture(ms.ToArray());
                }
            }
            catch (InvalidDataException) { p = null; } // the flag stays as plain pixels
            return pictures[name] = p;
        }
        if (m.Version < 2)
        {
            // Version 1: one layer.
            var name = Path.GetFileNameWithoutExtension(path);
            var era = new LayerNode(name, LayerRole.EraFolder, CanvasDocument.SKColorToColor(SKColor.Parse("#ABA194")));
            var layer = new LayerNode("Map", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
            era.Children.Add(layer);
            doc.Eras.Add(era);
            folders[(m.Layers is { Count: > 0 } l ? l[0].Folder : "layers/0").TrimEnd('/') + "/"] = layer.Pixels;
        }
        else
        {
            var legacy = new HashSet<LayerNode>(); // layers of older maps that held one flag each
            LayerNode Build(ManifestNode n, LayerNode? parent)
            {
                var role = Enum.TryParse<LayerRole>(n.Role, out var r) ? r : LayerRole.EraMap;
                var node = new LayerNode(n.Name, role, role == LayerRole.EraFolder ? CanvasDocument.SKColorToColor(SKColor.Parse("#ABA194")) : Avalonia.Media.Colors.Transparent, parent)
                {
                    IsVisible = n.Visible, IsLocked = n.Locked, Opacity = n.Opacity, BlendMode = n.Blend, IsExpanded = n.Expanded, IsActiveEra = n.ActiveEra, Group = n.Group,
                    Glow = n.Glow,
                    Stripes = n.Stripes,
                    LinkId = n.LinkId,
                };
                if (!string.IsNullOrEmpty(n.Id)) node.Id = n.Id;
                if (n.Labels != null) node.Labels = n.Labels;
                PlacedFlag? ToFlag(ManifestFlag mf) => Picture(mf.Picture) is { } pic
                    ? new PlacedFlag(pic)
                    {
                        Rect = SKRectI.Create(mf.X, mf.Y, Math.Max(1, mf.Width), Math.Max(1, mf.Height)),
                        Source = mf.Source ?? "", NameEn = mf.NameEn ?? "", NameAr = mf.NameAr ?? "", Year = mf.Year,
                        Color = mf.Color != null && SKColor.TryParse(mf.Color, out var mc) ? mc : null,
                    }
                    : null;
                if (n.Flags != null) node.PlacedFlags = n.Flags.Select(ToFlag).OfType<PlacedFlag>().ToList();
                else if (n.Flag is { } one && ToFlag(one) is { } single)
                {
                    node.PlacedFlags = [single];
                    legacy.Add(node);
                }
                if (n.Folder != null)
                {
                    node.Pixels = doc.NewBuffer();
                    folders[n.Folder.TrimEnd('/') + "/"] = node.Pixels;
                }
                foreach (var c in n.Children ?? []) node.Children.Add(Build(c, node));
                return node;
            }
            foreach (var n in m.Eras ?? []) doc.Eras.Add(Build(n, null));
            foreach (var n in m.Globals ?? []) doc.Globals.Add(Build(n, null));
            MergeLegacyFlags(doc.Eras, legacy);
            MergeLegacyFlags(doc.Globals, legacy);
        }
        doc.Layer = doc.RasterLayers().FirstOrDefault()?.Pixels ?? doc.Layer;

        var entries = zip.Entries
            .Where(e => e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .Select(e => (e, buf: folders.GetValueOrDefault(e.FullName[..(e.FullName.Length - e.Name.Length)])))
            .Where(x => x.buf != null)
            .ToList();
        var info = new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul);
        var done = 0;
        foreach (var chunk in entries.Chunk(64))
        {
            // ZIP reading stays on one thread; decoding runs in parallel.
            var raw = chunk.Select(x =>
            {
                using var s = x.e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }).ToArray();
            var tiles = new byte[chunk.Length][];
            Parallel.For(0, chunk.Length, i =>
            {
                using var bmp = SKBitmap.Decode(raw[i], info);
                if (bmp != null && bmp.RowBytes == T * 4) tiles[i] = bmp.GetPixelSpan().ToArray();
            });
            for (var i = 0; i < chunk.Length; i++)
            {
                var parts = Path.GetFileNameWithoutExtension(chunk[i].e.Name).Split('_');
                if (tiles[i] == null || parts.Length != 2 || !int.TryParse(parts[0], out var tx) || !int.TryParse(parts[1], out var ty)) continue;
                var buf = chunk[i].buf!;
                if (!buf.InRange(tx, ty)) continue;
                buf.RestoreTile(tx, ty, tiles[i]);
            }
            done += chunk.Length;
            progress?.Report((double)done / Math.Max(1, entries.Count));
        }
        return doc;
    }
}
