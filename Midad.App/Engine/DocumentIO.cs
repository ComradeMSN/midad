using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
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

        var doc = new CanvasDocument(w, h) { Background = SKColors.Transparent };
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
                SliceStrip(doc.Layer, strip, w, y0 / T, rows);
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
                SliceStrip(doc.Layer, strip, w, y0 / T, rows);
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

    /// <summary>Writes the composited map (background + layer) as a PNG, 512 rows at a time.</summary>
    public static void ExportPng(CanvasDocument doc, string path, IProgress<double>? progress = null)
    {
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
                    for (var tx = 0; tx < doc.Layer.TilesX; tx++)
                        doc.Layer.DrawTileUncached(canvas, tx, ty, SKRect.Create(tx * T, 0, T, T), sampling);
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

    private sealed record Manifest(string Format, int Version, int Width, int Height, string Background, List<ManifestLayer> Layers);
    private sealed record ManifestLayer(string Name, string Folder);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Saves to a temporary file first, so a failed save never damages the previous file.</summary>
    public static void SaveMidad(CanvasDocument doc, string path, IProgress<double>? progress = null)
    {
        var tmp = path + ".part";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var bg = doc.Background;
            var manifest = new Manifest("midad", 1, doc.Width, doc.Height, $"#{bg.Alpha:X2}{bg.Red:X2}{bg.Green:X2}{bg.Blue:X2}",
                [new ManifestLayer("Map", "layers/0")]);
            using (var e = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open())
                JsonSerializer.Serialize(e, manifest, Json);

            var keys = doc.Layer.Keys();
            var info = new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul);
            var done = 0;
            foreach (var chunk in keys.Chunk(64))
            {
                // Encode in parallel, write to the ZIP in order (PNG is already compressed).
                var pngs = new byte[chunk.Length][];
                Parallel.For(0, chunk.Length, i =>
                {
                    var bytes = doc.Layer.CopyTileBytes(chunk[i].tx, chunk[i].ty);
                    if (bytes == null) return;
                    using var img = SKImage.FromPixelCopy(info, bytes, T * 4);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                    pngs[i] = data.ToArray();
                });
                for (var i = 0; i < chunk.Length; i++)
                {
                    if (pngs[i] == null) continue;
                    using var e = zip.CreateEntry($"layers/0/{chunk[i].tx}_{chunk[i].ty}.png", CompressionLevel.NoCompression).Open();
                    e.Write(pngs[i]);
                }
                done += chunk.Length;
                progress?.Report((double)done / Math.Max(1, keys.Count));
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
        if (m.Version > 1) throw new InvalidDataException($"This file was saved by a newer Midad (format {m.Version}).");
        if (m.Width is < 1 or > MaxSide || m.Height is < 1 or > MaxSide) throw new InvalidDataException("The map size in this file is not valid.");

        var doc = new CanvasDocument(m.Width, m.Height) { Background = SKColor.Parse(m.Background) };
        var folder = m.Layers.Count > 0 ? m.Layers[0].Folder.TrimEnd('/') + "/" : "layers/0/";
        var entries = zip.Entries.Where(e => e.FullName.StartsWith(folder, StringComparison.Ordinal) && e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
        var info = new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul);
        var done = 0;
        foreach (var chunk in entries.Chunk(64))
        {
            // ZIP reading stays on one thread; decoding runs in parallel.
            var raw = chunk.Select(e =>
            {
                using var s = e.Open();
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
                var parts = Path.GetFileNameWithoutExtension(chunk[i].Name).Split('_');
                if (tiles[i] == null || parts.Length != 2 || !int.TryParse(parts[0], out var tx) || !int.TryParse(parts[1], out var ty)) continue;
                if (tx < 0 || ty < 0 || tx >= doc.Layer.TilesX || ty >= doc.Layer.TilesY) continue;
                doc.Layer.RestoreTile(tx, ty, tiles[i]);
            }
            done += chunk.Length;
            progress?.Report((double)done / Math.Max(1, entries.Count));
        }
        return doc;
    }
}
