using System.Buffers.Binary;
using System.Formats.Nrbf;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Midad.Models;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Reads Paint.NET .pdn files (Paint.NET 3.x to 5.x) into a Midad map: every Paint.NET layer becomes a
/// Midad layer (name, visibility, opacity, blend mode), in one era named after the file.
/// Read-only: the file is never changed.
///
/// File layout: "PDN3", a 24-bit little-endian length, an XML header, the bytes 00 01, then the
/// layer list as a .NET binary-serialized object graph (decoded safely with System.Formats.Nrbf:
/// no code runs, it is parsed as data). The pixels follow the graph, one block per layer in order:
/// a format byte (0 = gzip chunks, 1 = raw), then for gzip a big-endian chunk size and the chunks,
/// each with a big-endian chunk number and byte count. Pixels are BGRA, not premultiplied.
/// Layers are streamed 512 rows at a time, so a big file never sits in memory whole.
/// </summary>
public static class PdnImport
{
    private const int T = TileBuffer.TileSize;

    private sealed record LayerInfo(string Name, bool Visible, byte Opacity, int BlendMode, int Width, int Height, int Stride, long Length);

    public sealed record Result(CanvasDocument Document, int Layers, int VisibleLayers, IReadOnlyList<string> Notes)
    {
        /// <summary>How many year layers became eras (0 = everything went into one era).</summary>
        public int YearEras { get; init; }
    }

    private static readonly Regex YearName = new(@"^\s*(\d{3,4})(?![\d])", RegexOptions.Compiled);

    /// <summary>True for layer names that start with a year, such as "1914" or "1938-sudetenland".</summary>
    public static bool IsYear(string name) => YearName.IsMatch(name);

    /// <summary>
    /// Builds the layer tree, keeping the drawing order. With year layers (per the user: each year is a
    /// full map), every year layer becomes its own era; layers above the top year go to the Global Stack
    /// (Multiply ones as topography), layers below the bottom year become Global base layers, and other
    /// layers between years join the era of the year layer under them. The top visible year is the
    /// active era. Without year layers, everything goes into one era named after the file.
    /// </summary>
    private static int Arrange(CanvasDocument doc, List<LayerNode> bottomFirst, string fileName)
    {
        var land = CanvasDocument.SKColorToColor(SKColor.Parse("#ABA194"));
        var years = bottomFirst.Where(n => IsYear(n.Name)).ToList();
        if (years.Count == 0)
        {
            var era = new LayerNode(fileName, LayerRole.EraFolder, land);
            foreach (var n in bottomFirst) { n.Parent = era; era.Children.Insert(0, n); }
            doc.Eras.Add(era);
            if (bottomFirst.Count > 0) doc.Layer = bottomFirst[^1].Pixels!;
            return 0;
        }
        var first = bottomFirst.IndexOf(years[0]);
        var last = bottomFirst.IndexOf(years[^1]);
        // Below the bottom year: global base layers (drawn under every era).
        for (var i = 0; i < first; i++)
        {
            bottomFirst[i].Role = LayerRole.Base;
            doc.Globals.Insert(0, bottomFirst[i]);
        }
        LayerNode? current = null;
        for (var i = first; i <= last; i++)
        {
            var n = bottomFirst[i];
            if (IsYear(n.Name))
            {
                current = new LayerNode(n.Name, LayerRole.EraFolder, land) { IsActiveEra = false };
                n.Parent = current;
                n.Name = "Political Fills & Borders";
                n.IsVisible = true; // eras are shown / hidden by soloing, not by this layer
                current.Children.Add(n);
                doc.Eras.Insert(0, current);
            }
            else
            {
                n.Parent = current;
                current!.Children.Insert(0, n);
            }
        }
        // Above the top year: global layers (topography, glow, ...), drawn over every era.
        for (var i = last + 1; i < bottomFirst.Count; i++)
        {
            var n = bottomFirst[i];
            if (n.BlendMode == "Multiply") n.Role = LayerRole.Topography;
            doc.Globals.Insert(0, n);
        }
        // The era that was showing in Paint.NET: the top visible year layer.
        var shown = years.LastOrDefault(y => y.Tag is true) ?? years[^1];
        foreach (var e in doc.Eras) e.IsActiveEra = e.Children.Contains(shown);
        doc.Layer = shown.Pixels!;
        return years.Count;
    }

    public static Result Import(string path, IProgress<double>? progress = null)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var head = new byte[7];
        fs.ReadExactly(head);
        if (head[0] != 'P' || head[1] != 'D' || head[2] != 'N' || head[3] != '3')
            throw new InvalidDataException("This is not a Paint.NET file.");
        var xmlLen = head[4] | head[5] << 8 | head[6] << 16;
        var xml = new byte[xmlLen];
        fs.ReadExactly(xml);
        var xmlText = System.Text.Encoding.UTF8.GetString(xml);
        int Attr(string name)
        {
            var m = Regex.Match(xmlText, name + "=\"(\\d+)\"");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }
        int w = Attr("width"), h = Attr("height");
        if (w < 1 || h < 1) throw new InvalidDataException("The Paint.NET header has no image size.");
        if (w > DocumentIO.MaxSide || h > DocumentIO.MaxSide)
            throw new InvalidDataException($"The image is {w} x {h}; Midad opens images up to {DocumentIO.MaxSide} px on each side.");
        var mark = new byte[2];
        fs.ReadExactly(mark);
        if (mark[0] != 0 || mark[1] != 1) throw new InvalidDataException("This Paint.NET file uses a layout Midad does not know.");

        var layers = ReadLayerList(NrbfDecoder.Decode(fs, leaveOpen: true));
        var name = Path.GetFileNameWithoutExtension(path);
        var doc = new CanvasDocument(w, h) { Background = SKColors.Transparent };
        var notes = new List<string>();
        var visible = 0;
        var nodes = new List<LayerNode>(); // bottom first, as in the file
        foreach (var layer in layers)
        {
            var blend = LayerBlend.FromPdn(layer.BlendMode);
            if (!LayerBlend.IsExact(blend)) notes.Add($"\"{layer.Name}\" uses {blend}, drawn as Normal for now");
            if (layer.Visible) visible++;
            var pixels = doc.NewBuffer();
            var fits = layer.Width == w && layer.Height == h;
            ReadPixels(fs, layer, fits ? (y0, rows, strip) => Store(pixels, strip, layer.Stride, y0, rows) : null,
                () => progress?.Report((double)fs.Position / fs.Length));
            nodes.Add(new LayerNode(layer.Name, LayerRole.EraMap, Avalonia.Media.Colors.Transparent)
            {
                Pixels = pixels,
                IsVisible = layer.Visible,
                Opacity = Math.Round(layer.Opacity * 100 / 255.0),
                BlendMode = blend,
            });
        }
        foreach (var n in nodes) n.Tag = n.IsVisible;
        var eras = Arrange(doc, nodes, name);
        foreach (var n in nodes) n.Tag = null;
        return new Result(doc, layers.Count, visible, notes) { YearEras = eras };
    }

    private static List<LayerInfo> ReadLayerList(SerializationRecord root)
    {
        if (root is not ClassRecord document || document.GetClassRecord("layers") is not { } list)
            throw new InvalidDataException("No layers found in this Paint.NET file.");
        var size = Convert.ToInt32(list.GetRawValue("ArrayList+_size"));
        var items = list.GetRawValue("ArrayList+_items") is SZArrayRecord<SerializationRecord> arr ? arr.GetArray() : [];
        var result = new List<LayerInfo>();
        for (var i = 0; i < size && i < items.Length; i++)
        {
            if (items[i] is not ClassRecord layer) continue;
            var props = layer.GetClassRecord("Layer+properties");
            var surface = layer.GetClassRecord("surface");
            var block = surface?.GetClassRecord("scan0");
            if (props == null || surface == null || block == null)
                throw new InvalidDataException($"Layer {i + 1} has a kind Midad cannot read yet.");
            var blend = props.GetRawValue("blendMode") is ClassRecord bm ? Convert.ToInt32(bm.GetRawValue("value__")) : 0;
            result.Add(new LayerInfo(
                props.GetString("name") ?? $"Layer {i + 1}",
                props.GetBoolean("visible"),
                Convert.ToByte(props.GetRawValue("opacity")),
                blend,
                surface.GetInt32("width"),
                surface.GetInt32("height"),
                surface.GetInt32("stride"),
                Convert.ToInt64(block.GetRawValue("length64"))));
        }
        return result;
    }

    /// <summary>
    /// Reads one layer's pixel block from the stream, handing over 512-row strips (or skipping
    /// them when onStrip is null, for hidden layers: the bytes must still be read).
    /// </summary>
    private static void ReadPixels(Stream s, LayerInfo layer, Action<int, int, byte[]>? onStrip, Action progress)
    {
        var stride = layer.Stride;
        var stripBytes = (long)stride * T;
        var strip = onStrip != null ? new byte[stripBytes] : null;
        long stripStart = 0;
        var y0 = 0;

        void Deliver(ReadOnlySpan<byte> data, long offset)
        {
            // data covers [offset, offset + data.Length) of the layer, delivered in order.
            while (data.Length > 0)
            {
                var inStrip = (int)(offset - stripStart);
                var take = (int)Math.Min(data.Length, stripBytes - inStrip);
                if (strip != null) data[..take].CopyTo(strip.AsSpan(inStrip));
                data = data[take..];
                offset += take;
                var rowsDone = (int)((offset - stripStart) / stride);
                var lastStrip = offset == layer.Length;
                if (offset - stripStart == stripBytes || lastStrip)
                {
                    var rows = Math.Min(T, Math.Min(rowsDone, layer.Height - y0));
                    if (rows > 0) onStrip?.Invoke(y0, rows, strip!);
                    y0 += T;
                    stripStart += stripBytes;
                    if (strip != null) Array.Clear(strip);
                    progress();
                }
            }
        }

        var format = s.ReadByte();
        if (format == 1)
        {
            var buf = new byte[1 << 20];
            long done = 0;
            while (done < layer.Length)
            {
                var n = (int)Math.Min(buf.Length, layer.Length - done);
                s.ReadExactly(buf, 0, n);
                Deliver(buf.AsSpan(0, n), done);
                done += n;
            }
            return;
        }
        if (format != 0) throw new InvalidDataException("Unknown pixel format in this Paint.NET file.");

        Span<byte> u32 = stackalloc byte[4];
        s.ReadExactly(u32);
        var chunkSize = (int)BinaryPrimitives.ReadUInt32BigEndian(u32);
        var chunkCount = (int)((layer.Length + chunkSize - 1) / chunkSize);
        var pending = new Dictionary<int, byte[]>();
        var next = 0;
        var chunk = new byte[chunkSize];
        for (var i = 0; i < chunkCount; i++)
        {
            s.ReadExactly(u32);
            var number = (int)BinaryPrimitives.ReadUInt32BigEndian(u32);
            s.ReadExactly(u32);
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(u32);
            var packed = new byte[size];
            s.ReadExactly(packed);
            var expected = (int)Math.Min(chunkSize, layer.Length - (long)number * chunkSize);
            var plain = number == next ? chunk : new byte[expected];
            using (var gz = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress))
                gz.ReadExactly(plain, 0, expected);
            if (number != next) { pending[number] = plain; continue; }
            Deliver(plain.AsSpan(0, expected), (long)next * chunkSize);
            next++;
            while (pending.Remove(next, out var later))
            {
                Deliver(later.AsSpan(0, (int)Math.Min(chunkSize, layer.Length - (long)next * chunkSize)), (long)next * chunkSize);
                next++;
            }
        }
    }

    /// <summary>Stores one strip of a layer in its tiles (straight BGRA to premultiplied), skipping empty tiles.</summary>
    private static unsafe void Store(TileBuffer target, byte[] strip, int stride, int y0, int rows)
    {
        var w = target.Width;
        var ty = y0 / T;
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        fixed (byte* p = strip)
        {
            for (var tx = 0; tx * T < w; tx++)
            {
                var x0 = tx * T;
                var cols = Math.Min(T, w - x0);
                if (!AnyVisible(strip, stride, x0, cols, rows)) continue;
                var info = new SKImageInfo(cols, rows, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using var img = SKImage.FromPixels(info, (IntPtr)(p + x0 * 4), stride);
                var tile = target.GetTile(tx, ty, true)!;
                using (var canvas = new SKCanvas(tile))
                    canvas.DrawImage(img, 0, 0, paint);
                target.MarkDirty(tx, ty);
            }
        }
    }

    private static bool AnyVisible(byte[] strip, int stride, int x0, int cols, int rows)
    {
        for (var r = 0; r < rows; r++)
        {
            var o = r * stride + x0 * 4 + 3;
            for (var c = 0; c < cols; c++, o += 4)
                if (strip[o] != 0) return true;
        }
        return false;
    }
}
