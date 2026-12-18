using Midad.Models;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>One picture of a batch export: an era (null = the map as shown, for a map without eras) in one language.</summary>
public sealed record BatchJob(LayerNode? Era, bool Arabic, string Path);

/// <summary>
/// Batch export (spec 6.7): any ticked eras x [ENG, AR] as PNGs named 1939_ENG.png, 1939_AR.png, ...
/// Each picture draws its era as if it were the only era shown, flags and labels in its language,
/// Border Glow made from that era's map, and never a reference layer. Streamed in 512-row strips like Export PNG.
/// </summary>
public static class BatchExport
{
    private const int T = TileBuffer.TileSize;

    /// <summary>"1939" + Arabic = "1939_AR.png"; characters Windows does not allow in file names become "_".</summary>
    public static string FileName(string name, bool arabic) => $"{Safe(name)}_{(arabic ? "AR" : "ENG")}.png";

    public static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var s = new string(name.Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        return s.Length == 0 ? "Era" : s;
    }

    /// <summary>
    /// The pictures to write, eras in the order given, ENG before AR. Two eras with the same file name
    /// get " (2)", " (3)" ... so nothing is written twice.
    /// </summary>
    public static List<BatchJob> Plan(IEnumerable<LayerNode?> eras, bool english, bool arabic, string folder, string mapName)
    {
        var jobs = new List<BatchJob>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var era in eras)
        {
            var baseName = Safe(era?.Name ?? mapName);
            var name = baseName;
            for (var i = 2; used.Contains(name); i++) name = $"{baseName} ({i})";
            used.Add(name);
            if (english) jobs.Add(new BatchJob(era, false, Path.Combine(folder, FileName(name, false))));
            if (arabic) jobs.Add(new BatchJob(era, true, Path.Combine(folder, FileName(name, true))));
        }
        return jobs;
    }

    /// <summary>
    /// The layers of one picture, bottom first. Flags and Labels layers are drawn again in the picture's language
    /// and Glow layers again from the picture's own map, into temporary buffers the caller disposes.
    /// </summary>
    /// <param name="glowCache">Glow buffers by glow layer id, kept by the caller while the era stays the same (the glow does not depend on the language).</param>
    public static (RenderLayer[] Stack, List<TileBuffer> Temp) StackFor(CanvasDocument doc, LayerNode? era, bool arabic, FlagLook look,
        IReadOnlyDictionary<LabelGroup, LabelStyle>? styles, Dictionary<string, TileBuffer>? glowCache = null)
    {
        var order = doc.DrawOrder(era).Where(l => l.Visible && l.Opacity > 0 && l.Node.Role != LayerRole.Reference).ToList();
        static byte Alpha(double op) => (byte)Math.Clamp(Math.Round(op * 255), 0, 255);
        var temp = new List<TileBuffer>();
        var stack = new List<RenderLayer>();
        foreach (var (node, op, _) in order)
        {
            var buf = node.Pixels!;
            if (node.PlacedFlags is { } flags)
            {
                buf = doc.NewBuffer();
                temp.Add(buf);
                FlagRender.RenderAll(buf, flags, look with { Arabic = arabic });
            }
            else if (node.Labels is { } labels)
            {
                buf = doc.NewBuffer();
                temp.Add(buf);
                LabelRender.Render(buf, labels, styles, arabic);
            }
            else if (node.Role == LayerRole.Glow)
            {
                // same sources as the live glow: the map layers shown in this picture (optionally only those of one name)
                if (glowCache != null && glowCache.TryGetValue(node.Id, out var cached))
                {
                    stack.Add(new RenderLayer(cached, Alpha(op), LayerBlend.ToSkia(node.BlendMode), node.Stripes));
                    continue;
                }
                var g = node.Glow ?? new GlowSettings();
                var sources = order.Where(l => l.Node.Role is LayerRole.Base or LayerRole.EraMap && (g.Source == null || l.Node.Name == g.Source))
                    .Select(l => new RenderLayer(l.Node.Pixels!, Alpha(l.Opacity), LayerBlend.ToSkia(l.Node.BlendMode)))
                    .ToArray();
                buf = doc.NewBuffer();
                if (glowCache != null) glowCache[node.Id] = buf; else temp.Add(buf);
                Glow(buf, sources, g);
            }
            stack.Add(new RenderLayer(buf, Alpha(op), LayerBlend.ToSkia(node.BlendMode), node.Stripes));
        }
        return (stack.ToArray(), temp);
    }

    /// <summary>Fills <paramref name="target"/> with the glow of <paramref name="sources"/> (only tiles near painted ones).</summary>
    public static void Glow(TileBuffer target, RenderLayer[] sources, GlowSettings s)
    {
        var tiles = new HashSet<(int, int)>();
        foreach (var src in sources.Select(l => l.Buffer).Distinct())
            foreach (var (tx, ty) in src.Keys())
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    if (target.InRange(tx + dx, ty + dy)) tiles.Add((tx + dx, ty + dy));
        Parallel.ForEach(tiles, t =>
        {
            var bytes = GlowFx.RenderTile(sources, s, t.Item1, t.Item2);
            if (bytes != null) target.RestoreTile(t.Item1, t.Item2, bytes);
        });
    }

    /// <summary>Writes every picture of <paramref name="jobs"/>; progress runs 0..1 over all of them.</summary>
    public static void Run(CanvasDocument doc, IReadOnlyList<BatchJob> jobs, FlagLook look, IReadOnlyDictionary<LabelGroup, LabelStyle>? styles,
        IProgress<(int Index, double Fraction)>? progress = null)
    {
        var glow = new Dictionary<string, TileBuffer>();
        void DropGlow() { foreach (var b in glow.Values) b.Dispose(); glow.Clear(); }
        try
        {
            for (var i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                var index = i;
                if (i > 0 && jobs[i - 1].Era != job.Era) DropGlow();
                progress?.Report((index, (double)index / jobs.Count));
                var (stack, temp) = StackFor(doc, job.Era, job.Arabic, look, styles, glow);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(job.Path))!);
                    var p = progress == null ? null : new SyncProgress(f => progress.Report((index, (index + f) / jobs.Count)));
                    DocumentIO.ExportPng(doc, job.Path, p, stack);
                }
                finally
                {
                    foreach (var b in temp) b.Dispose();
                }
            }
        }
        finally { DropGlow(); }
        progress?.Report((jobs.Count - 1, 1));
    }

    /// <summary>Passes progress straight on (Progress&lt;T&gt; would post it later, out of order).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
