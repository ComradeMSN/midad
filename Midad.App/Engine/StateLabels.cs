using System.Numerics;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// One connected piece of land (4-connected, so a 1 px diagonal border line separates two pieces), kept as
/// horizontal runs of pixels sorted by row then column.
/// </summary>
public sealed class Region
{
    public List<(int Y, int X0, int X1)> Runs { get; } = new();
    public long Area { get; internal set; }
    public SKRectI Box { get; internal set; }

    /// <summary>True when the pixel (x, y) belongs to this piece.</summary>
    public bool Contains(int x, int y)
    {
        if (x < Box.Left || x >= Box.Right || y < Box.Top || y >= Box.Bottom) return false;
        int lo = 0, hi = Runs.Count - 1;
        // first run of row y
        while (lo < hi) { var mid = (lo + hi) / 2; if (Runs[mid].Y < y) lo = mid + 1; else hi = mid; }
        for (var i = lo; i < Runs.Count && Runs[i].Y == y; i++)
            if (x >= Runs[i].X0 && x < Runs[i].X1) return true;
        return false;
    }

    /// <summary>
    /// Mean thickness of the piece, 2 x area / outline length (a line t px wide gives about t, a country hundreds):
    /// lines, rivers and coloured borders are thin, countries are not.
    /// </summary>
    public double Thickness
    {
        get
        {
            if (Area == 0) return 0;
            long edge = 0;
            // rows as index ranges (runs are sorted by row)
            var rows = new List<(int Y, int Start, int End)>();
            for (var i = 0; i < Runs.Count;)
            {
                var j = i;
                while (j < Runs.Count && Runs[j].Y == Runs[i].Y) j++;
                rows.Add((Runs[i].Y, i, j));
                i = j;
            }
            long Overlap((int Y, int Start, int End) a, (int Y, int Start, int End) b)
            {
                long o = 0;
                int i = a.Start, j = b.Start;
                while (i < a.End && j < b.End)
                {
                    var lo = Math.Max(Runs[i].X0, Runs[j].X0);
                    var hi = Math.Min(Runs[i].X1, Runs[j].X1);
                    if (hi > lo) o += hi - lo;
                    if (Runs[i].X1 < Runs[j].X1) i++; else j++;
                }
                return o;
            }
            for (var r = 0; r < rows.Count; r++)
            {
                long len = 0;
                for (var i = rows[r].Start; i < rows[r].End; i++) len += Runs[i].X1 - Runs[i].X0;
                edge += 2L * (rows[r].End - rows[r].Start);
                var up = r > 0 && rows[r - 1].Y == rows[r].Y - 1 ? Overlap(rows[r], rows[r - 1]) : 0;
                var down = r + 1 < rows.Count && rows[r + 1].Y == rows[r].Y + 1 ? Overlap(rows[r], rows[r + 1]) : 0;
                edge += 2 * len - up - down;
            }
            return edge == 0 ? Area : 2.0 * Area / edge;
        }
    }

    /// <summary>Squared distance from (x, y) to the nearest pixel of this piece (0 inside).</summary>
    public double DistanceSq(double x, double y)
    {
        var best = double.MaxValue;
        foreach (var (ry, x0, x1) in Runs)
        {
            var dy = ry + 0.5 - y;
            if (dy * dy >= best) continue;
            var dx = x < x0 ? x0 - x : x > x1 ? x - x1 : 0;
            var d = dx * dx + dy * dy;
            if (d < best) best = d;
        }
        return best;
    }
}

/// <summary>Where an automatic label goes: its curve (start, middle, end) and its size as a % of its group's size.</summary>
public sealed record LabelFit(float[] Curve, float Scale, float FontPx);

/// <summary>Settings of the label fitter.</summary>
public sealed record FitOptions
{
    /// <summary>Share of the curve the text fills (HOI4 labels fill most of their country).</summary>
    public double Fill { get; init; } = 0.8;
    /// <summary>Smallest letter size worth placing, in map pixels; smaller pieces get no label.</summary>
    public double MinFontPx { get; init; } = 9;
    /// <summary>Largest label size, % of the group size.</summary>
    public double MaxScale { get; init; } = 2000;
    /// <summary>Letters need this much land around the curve on each side, as a share of the letter size.</summary>
    public double Clearance { get; init; } = 0.45;
    /// <summary>Most the curve may bow, as a share of its length.</summary>
    public double MaxBend { get; init; } = 0.16;
    /// <summary>Gaps in the land up to this many pixels (rivers, province lines) are filled before fitting.</summary>
    public int Bridge { get; init; } = StateLabels.DefaultBridge;
    /// <summary>Map pixels the gap filling must never cover (another country's land): labels cross water, not neighbours.</summary>
    public Func<int, int, bool>? Barrier { get; init; }
}

/// <summary>
/// Pieces of one country that get one label: a single piece, or pieces facing each other across water only
/// (Denmark, the UK, Norway, island states), merged into <see cref="Region"/>; <see cref="Bridge"/> = the gap the
/// fitter fills between them (water may be under the label).
/// </summary>
public sealed record PieceGroup(Region Region, int Bridge)
{
    public FitOptions Options(FitOptions o, Func<int, int, bool>? barrier) =>
        Bridge > o.Bridge ? o with { Bridge = Bridge, Barrier = barrier } : o;
}

/// <summary>
/// HOI4-style automatic state labels (Phase 4, spec 6.6): finds a country's pieces of land, then for a piece fits a
/// gentle curve along its long axis through the middle of its widest parts and sizes the text to fill it without
/// touching its borders (or the flags placed on it).
/// </summary>
public static class StateLabels
{
    private const int T = TileBuffer.TileSize;
    /// <summary>Land of one colour split by lines up to this wide (rivers, province lines) stays one piece.</summary>
    public const int DefaultBridge = 2;

    // ---------------- Masks ----------------

    /// <summary>
    /// For each colour, the pixels of that colour (within <paramref name="tolerance"/> per channel, opaque only)
    /// in the composite of <paramref name="layers"/> over <paramref name="background"/>. Every tile is drawn once.
    /// </summary>
    public static SelectionMask[] ColorMasks(RenderLayer[] layers, int width, int height, SKColor background,
        IReadOnlyList<SKColor> colors, int tolerance = 2, SKRectI? area = null, CancellationToken cancel = default)
    {
        var masks = colors.Select(_ => new SelectionMask(width, height)).ToArray();
        if (colors.Count == 0 || layers.Length == 0) return masks;
        var tilesX = (width + T - 1) / T;
        var tilesY = (height + T - 1) / T;
        var r = area is { } a ? SKRectI.Intersect(a, SKRectI.Create(0, 0, width, height)) : SKRectI.Create(0, 0, width, height);
        if (r.IsEmpty) return masks;
        var tiles = new List<(int tx, int ty)>();
        for (var ty = r.Top / T; ty <= (r.Bottom - 1) / T && ty < tilesY; ty++)
        for (var tx = r.Left / T; tx <= (r.Right - 1) / T && tx < tilesX; tx++)
            if (background.Alpha > 0 || layers.Any(l => l.Buffer.HasTile(tx, ty))) tiles.Add((tx, ty));
        var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
        var gate = new object();
        // tiles are read in parallel, each worker with its own bitmap and colour memo
        Parallel.ForEach(tiles, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) },
            () => new Worker(colors, tolerance),
            (key, _, wk) =>
            {
                var (tx, ty) = key;
                using (var c = new SKCanvas(wk.Bmp))
                {
                    c.Clear(background);
                    CanvasDocument.CompositeTile(c, layers, tx, ty, SKRect.Create(0, 0, T, T), sampling);
                }
                var bits = new ulong[colors.Count][];
                var px = wk.Bmp.GetPixelSpan();
                int w = Math.Min(T, width - tx * T), h = Math.Min(T, height - ty * T);
                for (var y = 0; y < h; y++)
                {
                    var gy = ty * T + y;
                    if (gy < r.Top || gy >= r.Bottom) continue;
                    var row = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(px.Slice(y * wk.Bmp.RowBytes, T * 4));
                    uint last = 0; var lastK = -1; var first = true;
                    var x0 = Math.Max(0, r.Left - tx * T); var x1 = Math.Min(w, r.Right - tx * T);
                    for (var x = x0; x < x1; x++)
                    {
                        var v = row[x];
                        int k;
                        if (!first && v == last) k = lastK;
                        else { k = wk.Lookup(v); last = v; lastK = k; first = false; }
                        if (k < 0) continue;
                        (bits[k] ??= new ulong[T * T / 64])[y * (T / 64) + (x >> 6)] |= 1UL << (x & 63);
                    }
                }
                lock (gate)
                    for (var k = 0; k < bits.Length; k++)
                        if (bits[k] != null) masks[k].PutTile(tx, ty, bits[k]);
                return wk;
            },
            wk => wk.Bmp.Dispose());
        return masks;
    }

    /// <summary>The colour of the composite at one map pixel (over <paramref name="background"/>).</summary>
    public static SKColor PixelAt(RenderLayer[] layers, int width, int height, SKColor background, int x, int y)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return SKColors.Transparent;
        using var bmp = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(background);
            int tx = x / T, ty = y / T;
            CanvasDocument.CompositeTile(c, layers, tx, ty, SKRect.Create(tx * T - x, ty * T - y, T, T), new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return bmp.GetPixel(0, 0);
    }

    /// <summary>The piece of <paramref name="pieces"/> holding (x, y), else the nearest one; null when there are none.</summary>
    public static Region? PieceAt(IReadOnlyList<Region> pieces, double x, double y)
    {
        Region? best = null; var bd = double.MaxValue;
        foreach (var p in pieces)
        {
            if (p.Contains((int)Math.Floor(x), (int)Math.Floor(y))) return p;
            var d = p.DistanceSq(x, y);
            if (d < bd) { bd = d; best = p; }
        }
        return best;
    }

    private sealed class Worker(IReadOnlyList<SKColor> colors, int tolerance)
    {
        // premultiplied: drawing into an unpremultiplied bitmap is about 40 times slower
        public SKBitmap Bmp { get; } = new(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        // map colour -> index of the nation colour (or -1); flat maps have few colours, so this stays small
        private readonly Dictionary<uint, int> _memo = new();

        public int Lookup(uint bgra)
        {
            if (_memo.TryGetValue(bgra, out var k)) return k;
            k = -1;
            int b = (byte)bgra, g = (byte)(bgra >> 8), rr = (byte)(bgra >> 16), al = (byte)(bgra >> 24);
            if (al is >= 200 and < 255) { b = b * 255 / al; g = g * 255 / al; rr = rr * 255 / al; }
            if (al >= 200)
                for (var i = 0; i < colors.Count; i++)
                {
                    var c = colors[i];
                    if (Math.Abs(c.Red - rr) <= tolerance && Math.Abs(c.Green - g) <= tolerance && Math.Abs(c.Blue - b) <= tolerance) { k = i; break; }
                }
            _memo[bgra] = k;
            return k;
        }
    }

    // ---------------- Pieces ----------------

    /// <summary>
    /// The pieces of a mask, largest first. <paramref name="bridge"/> = 0: 4-connected. Above 0, pixels at most that
    /// many pixels apart belong to one piece, so thin lines across a country (rivers, province lines, a 2 px strait)
    /// do not split it; the pieces keep their own pixels only.
    /// </summary>
    public static List<Region> Components(SelectionMask mask, int bridge = 0, CancellationToken cancel = default)
    {
        var runs = new List<(int Y, int X0, int X1)>();
        var tileRows = mask.TileKeys.GroupBy(k => k.ty).OrderBy(g => g.Key);
        var wpr = T / 64;
        foreach (var grp in tileRows)
        {
            var tiles = grp.Select(k => k.tx).OrderBy(x => x).ToArray();
            var ty = grp.Key;
            for (var yy = 0; yy < T; yy++)
            {
                var y = ty * T + yy;
                if (y >= mask.Height) break;
                var open = -1; var lastEnd = int.MinValue;
                foreach (var tx in tiles)
                {
                    var tb = mask.TileBits(tx, ty)!;
                    for (var k = 0; k < wpr; k++)
                    {
                        var bx = tx * T + k * 64;
                        if (bx != lastEnd && open >= 0) { runs.Add((y, open, lastEnd)); open = -1; }
                        var w = tb[yy * wpr + k];
                        lastEnd = bx + 64;
                        if (w == 0) { if (open >= 0) { runs.Add((y, open, bx)); open = -1; } continue; }
                        var i = 0;
                        while (i < 64)
                        {
                            if (open < 0)
                            {
                                var rem = w >> i;
                                if (rem == 0) break;
                                i += BitOperations.TrailingZeroCount(rem);
                                open = bx + i;
                            }
                            var ones = BitOperations.TrailingZeroCount(~(w >> i));
                            if (i + ones >= 64) { i = 64; break; }
                            runs.Add((y, open, bx + i + ones));
                            open = -1;
                            i += ones;
                        }
                    }
                }
                if (open >= 0) runs.Add((y, open, Math.Min(lastEnd, mask.Width)));
            }
            cancel.ThrowIfCancellationRequested();
        }
        // runs are in row order, and within a row left to right
        var parent = new int[runs.Count];
        for (var i = 0; i < parent.Length; i++) parent[i] = i;
        int Find(int a) { while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; }
        void Union(int i, int j)
        {
            int a = Find(i), b = Find(j);
            if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
        }
        // first run of each row (rows without runs are absent)
        var rowStarts = new List<(int Y, int Start, int End)>();
        for (var i = 0; i < runs.Count;)
        {
            var j = i;
            while (j < runs.Count && runs[j].Y == runs[i].Y) j++;
            rowStarts.Add((runs[i].Y, i, j));
            i = j;
        }
        for (var ri = 0; ri < rowStarts.Count; ri++)
        {
            var (y, cs, ce) = rowStarts[ri];
            // same row: runs closer than the bridge
            if (bridge > 0)
                for (var c = cs + 1; c < ce; c++)
                    if (runs[c].X0 - runs[c - 1].X1 <= bridge) Union(c - 1, c);
            // rows above, up to bridge + 1 rows away
            for (var pi = ri - 1; pi >= 0 && y - rowStarts[pi].Y <= bridge + 1; pi--)
            {
                var (_, ps, pe) = rowStarts[pi];
                var reach = rowStarts[pi].Y == y - 1 ? (bridge > 0 ? bridge : -1) : bridge;
                // a, b connect when the horizontal gap between them is at most reach (-1 = they must overlap)
                if (reach < 0)
                {
                    int p = ps, c = cs;
                    while (p < pe && c < ce)
                    {
                        if (runs[p].X0 < runs[c].X1 && runs[c].X0 < runs[p].X1) Union(p, c);
                        if (runs[p].X1 < runs[c].X1) p++; else c++;
                    }
                }
                else
                    for (int q = ps, c2 = cs; q < pe; q++)
                    {
                        while (c2 < ce && runs[c2].X1 + reach < runs[q].X0) c2++;
                        for (var k = c2; k < ce && runs[k].X0 <= runs[q].X1 + reach; k++) Union(q, k);
                    }
            }
            if ((ri & 1023) == 0) cancel.ThrowIfCancellationRequested();
        }
        var byRoot = new Dictionary<int, Region>();
        var boxes = new Dictionary<int, (int l, int t, int r, int b)>();
        for (var i = 0; i < runs.Count; i++)
        {
            var root = Find(i);
            if (!byRoot.TryGetValue(root, out var reg)) { reg = new Region(); byRoot[root] = reg; boxes[root] = (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue); }
            var run = runs[i];
            reg.Runs.Add(run);
            reg.Area += run.X1 - run.X0;
            var bb = boxes[root];
            boxes[root] = (Math.Min(bb.l, run.X0), Math.Min(bb.t, run.Y), Math.Max(bb.r, run.X1), Math.Max(bb.b, run.Y + 1));
        }
        foreach (var (root, reg) in byRoot)
        {
            var bb = boxes[root];
            reg.Box = new SKRectI(bb.l, bb.t, bb.r, bb.b);
        }
        return byRoot.Values.OrderByDescending(r => r.Area).ToList();
    }

    /// <summary>One piece made of several (runs sorted by row, then by x).</summary>
    public static Region Merge(IEnumerable<Region> pieces)
    {
        var list = pieces.ToList();
        if (list.Count == 1) return list[0];
        var r = new Region();
        r.Runs.AddRange(list.SelectMany(p => p.Runs).OrderBy(q => q.Y).ThenBy(q => q.X0));
        r.Area = list.Sum(p => p.Area);
        var b = list[0].Box;
        foreach (var p in list.Skip(1)) b = SKRectI.Union(b, p.Box);
        r.Box = b;
        return r;
    }

    /// <summary>
    /// Groups a country's significant pieces (largest first) that face each other across water only (per the user:
    /// Denmark, the UK, Norway, island states). Two pieces join when the water between them is narrow: each hop at
    /// most half the size (square root of the area) of the country's smallest significant piece, where its own small
    /// islands (<paramref name="stones"/>, e.g. Funen between Jutland and Zealand) can be stepped on, and no straight hop
    /// touches another country's land (<paramref name="otherLand"/>). Germany and East Prussia (a country between)
    /// stay apart, and so does an exclave far out at sea. Stones on a joined chain are part of the group. Largest group first.
    /// </summary>
    public static List<PieceGroup> JoinAcrossWater(IReadOnlyList<Region> pieces, Func<int, int, bool> otherLand, IReadOnlyList<Region>? stones = null)
    {
        if (pieces.Count == 0) return [];
        if (pieces.Count == 1) return [new PieceGroup(pieces[0], 0)];
        var sig = pieces.Take(16).ToList();
        var limit = Math.Max(8, 0.5 * Math.Sqrt(sig.Min(p => p.Area)));
        var nodes = new List<Region>(sig);
        if (stones != null)
        {
            // islands near any significant piece, smallest kept out
            var boxes = sig.Select(p => SKRectI.Inflate(p.Box, (int)limit * 4, (int)limit * 4)).ToList();
            nodes.AddRange(stones.Where(r => r.Area >= 20 && !sig.Contains(r) && boxes.Any(b => b.IntersectsWith(r.Box))).Take(48));
        }
        var n = nodes.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        var edges = nodes.Select(Edge).ToList();
        var gapOf = new int[n];
        for (var i = 0; i < n; i++)
        for (var j = i + 1; j < n; j++)
        {
            var bi = SKRectI.Inflate(nodes[i].Box, (int)Math.Ceiling(limit), (int)Math.Ceiling(limit));
            if (!bi.IntersectsWith(nodes[j].Box)) continue;
            var (d, a, b) = Nearest(edges[i], edges[j]);
            if (d > limit) continue;
            if (CrossesLand(a, b, otherLand)) continue;
            int ri = Find(i), rj = Find(j);
            if (ri == rj) continue;
            parent[rj] = ri;
            gapOf[ri] = Math.Max(Math.Max(gapOf[ri], gapOf[rj]), (int)Math.Ceiling(d));
        }
        var groups = new List<PieceGroup>();
        foreach (var g in Enumerable.Range(0, n).GroupBy(Find))
        {
            var bigOnes = g.Where(i => i < sig.Count).ToList();
            if (bigOnes.Count == 0) continue; // islands only
            var members = bigOnes.Count > 1 ? g.Select(i => nodes[i]).ToList() : [nodes[bigOnes[0]]];
            // the fitter fills the water between the big pieces (their own nearest neighbour, islands aside);
            // closing fills gaps up to twice its radius in theory, ragged coasts need about the whole gap
            var bridge = 0;
            if (bigOnes.Count > 1)
                foreach (var i in bigOnes)
                    bridge = Math.Max(bridge, (int)Math.Ceiling(bigOnes.Where(j => j != i).Min(j => Nearest(edges[i], edges[j]).D)));
            groups.Add(new PieceGroup(Merge(members), bigOnes.Count > 1 ? Math.Max(bridge, gapOf[g.Key]) + 2 : 0));
        }
        return groups.OrderByDescending(g => g.Region.Area).ToList();
    }

    /// <summary>Points on a piece's outline: run ends, and the parts of runs with no land above or below (every 3 px).</summary>
    private static List<SKPointI> Edge(Region r)
    {
        var pts = new List<SKPointI>();
        var rows = new Dictionary<int, List<(int X0, int X1)>>();
        foreach (var (y, x0, x1) in r.Runs)
        {
            if (!rows.TryGetValue(y, out var l)) rows[y] = l = new();
            l.Add((x0, x1));
        }
        bool Covered(int x, int y) => rows.TryGetValue(y, out var l) && l.Any(q => x >= q.X0 && x < q.X1);
        foreach (var (y, x0, x1) in r.Runs)
        {
            pts.Add(new SKPointI(x0, y));
            if (x1 - 1 != x0) pts.Add(new SKPointI(x1 - 1, y));
            for (var x = x0 + 3; x < x1 - 1; x += 3)
                if (!Covered(x, y - 1) || !Covered(x, y + 1)) pts.Add(new SKPointI(x, y));
        }
        var step = Math.Max(1, pts.Count / 1200);
        return step == 1 ? pts : pts.Where((_, i) => i % step == 0).ToList();
    }

    private static (double D, SKPointI A, SKPointI B) Nearest(List<SKPointI> a, List<SKPointI> b)
    {
        var best = long.MaxValue; SKPointI pa = default, pb = default;
        foreach (var p in a)
        foreach (var q in b)
        {
            long dx = p.X - q.X, dy = p.Y - q.Y, d = dx * dx + dy * dy;
            if (d < best) { best = d; pa = p; pb = q; }
        }
        return (Math.Sqrt(best), pa, pb);
    }

    private static bool CrossesLand(SKPointI a, SKPointI b, Func<int, int, bool> otherLand)
    {
        var len = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        for (var i = 0; i <= len; i++)
        {
            var t = len == 0 ? 0 : (double)i / len;
            var x = (int)Math.Round(a.X + (b.X - a.X) * t);
            var y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
            if (otherLand(x, y)) return true;
        }
        return false;
    }

    /// <summary>The pieces worth a label: the largest, and others at least <paramref name="minShare"/> of its area.</summary>
    public static List<Region> Significant(IReadOnlyList<Region> pieces, double minShare, long minPixels = 40)
    {
        if (pieces.Count == 0) return [];
        var main = pieces.Max(p => p.Area);
        return pieces.Where(p => p.Area >= minPixels && (p.Area == main || p.Area >= main * minShare)).OrderByDescending(p => p.Area).ToList();
    }

    // ---------------- Fitting ----------------

    /// <summary>
    /// Fits a curved label to a piece of land. <paramref name="width100"/> = the text's width at 100% of its group
    /// size <paramref name="size100"/> (both in map pixels). <paramref name="obstacles"/> (flags) are kept clear when
    /// there is room. Null when the piece is too small for the smallest readable text.
    /// </summary>
    public static LabelFit? Fit(Region r, float width100, float size100, FitOptions? options = null, IReadOnlyList<SKRectI>? obstacles = null)
    {
        options ??= new FitOptions();
        if (r.Area == 0 || width100 <= 0 || size100 <= 0) return null;
        var grid = Grid.Build(r, obstacles, options.Bridge, options.Barrier);
        LabelFit? best = null;
        if (grid.HasObstacles) best = FitOnGrid(grid, grid.DistObstacles, width100, size100, options);
        var free = FitOnGrid(grid, grid.Dist, width100, size100, options);
        // flags are avoided unless that makes the label much smaller
        if (best == null || (free != null && best.FontPx < free.FontPx * 0.45)) best = free;
        return best;
    }

    private sealed class Grid
    {
        public int W, H, S;          // cells across, down, pixels per cell
        public int OX, OY;           // map pixel of cell (0, 0)'s corner
        public bool[] Inside = [];
        public float[] Cover = [];
        public float[] Dist = [];          // distance to the nearest cell outside, in cells
        public float[] DistObstacles = []; // the same with flag cells counted as outside
        public bool HasObstacles;

        public static Grid Build(Region r, IReadOnlyList<SKRectI>? obstacles, int bridge, Func<int, int, bool>? barrier = null)
        {
            var b = r.Box;
            var s = Math.Max(1, (int)Math.Ceiling(Math.Max(b.Width, b.Height) / 360.0));
            var rc = bridge > 0 ? (bridge + s - 1) / s : 0;   // closing radius in cells
            var pad = 1 + rc;
            var g = new Grid { S = s, W = (b.Width + s - 1) / s + 2 * pad, H = (b.Height + s - 1) / s + 2 * pad, OX = b.Left - pad * s, OY = b.Top - pad * s };
            g.Cover = new float[g.W * g.H];
            foreach (var (y, x0, x1) in r.Runs)
            {
                var cy = (y - g.OY) / s;
                var x = x0;
                while (x < x1)
                {
                    var cx = (x - g.OX) / s;
                    var cellEnd = g.OX + (cx + 1) * s;
                    var e = Math.Min(x1, cellEnd);
                    g.Cover[cy * g.W + cx] += e - x;
                    x = e;
                }
            }
            var full = (float)s * s;
            g.Inside = new bool[g.Cover.Length];
            for (var i = 0; i < g.Cover.Length; i++) { g.Cover[i] /= full; g.Inside[i] = g.Cover[i] >= 0.5f; }
            // a thin piece (a 1 px river-like strip at 1/4 size) would vanish: keep its best cells
            if (!g.Inside.Any(v => v))
                for (var i = 0; i < g.Cover.Length; i++) g.Inside[i] = g.Cover[i] > 0;
            if (rc > 0)
            {
                // close thin gaps (rivers, province lines): grow the land by rc cells, then shrink it back
                var outside = g.Inside.Select(v => !v).ToArray();
                var toLand = Edt(outside, g.W, g.H);           // outside cells: distance to the land
                var grown = new bool[g.Inside.Length];
                for (var i = 0; i < grown.Length; i++) grown[i] = g.Inside[i] || toLand[i] <= rc + 0.01f;
                var depth = Edt(grown, g.W, g.H);
                for (var i = 0; i < grown.Length; i++)
                {
                    if (g.Inside[i] || depth[i] <= rc + 0.01f) continue;
                    // never across another country's land (only water and lines are bridged)
                    if (barrier != null && barrier(g.OX + (i % g.W) * s + s / 2, g.OY + (i / g.W) * s + s / 2)) continue;
                    g.Inside[i] = true;
                }
            }
            g.Dist = Edt(g.Inside, g.W, g.H);
            if (obstacles is { Count: > 0 })
            {
                var blocked = (bool[])g.Inside.Clone();
                foreach (var o in obstacles)
                {
                    if (SKRectI.Intersect(o, SKRectI.Create(g.OX, g.OY, g.W * s, g.H * s)) is not { IsEmpty: false } hit) continue;
                    g.HasObstacles = true;
                    for (var cy = (hit.Top - g.OY) / s; cy <= (hit.Bottom - 1 - g.OY) / s; cy++)
                    for (var cx = (hit.Left - g.OX) / s; cx <= (hit.Right - 1 - g.OX) / s; cx++)
                        blocked[cy * g.W + cx] = false;
                }
                if (g.HasObstacles) g.DistObstacles = Edt(blocked, g.W, g.H);
            }
            return g;
        }

        /// <summary>Distance (cells) at a point in cell coordinates (nearest cell).</summary>
        public float At(float[] d, double x, double y)
        {
            var cx = (int)Math.Floor(x); var cy = (int)Math.Floor(y);
            if (cx < 0 || cy < 0 || cx >= W || cy >= H) return 0;
            return d[cy * W + cx];
        }

        public bool In(double x, double y)
        {
            var cx = (int)Math.Floor(x); var cy = (int)Math.Floor(y);
            return cx >= 0 && cy >= 0 && cx < W && cy < H && Inside[cy * W + cx];
        }
    }

    /// <summary>Exact Euclidean distance transform (Felzenszwalb): distance from each inside cell to the nearest outside cell.</summary>
    private static float[] Edt(bool[] inside, int w, int h)
    {
        const double Inf = 1e12;
        var n = Math.Max(w, h);
        var f = new double[n];
        var tmp = new double[n];
        var v = new int[n];
        var z = new double[n + 1];
        var d = new double[w * h];
        for (var i = 0; i < d.Length; i++) d[i] = inside[i] ? Inf : 0;
        void Pass(int len)
        {
            var k = 0; v[0] = 0; z[0] = -Inf; z[1] = Inf;
            for (var q = 1; q < len; q++)
            {
                var s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                while (s <= z[k])
                {
                    k--;
                    s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                }
                k++; v[k] = q; z[k] = s; z[k + 1] = Inf;
            }
            k = 0;
            for (var q = 0; q < len; q++)
            {
                while (z[k + 1] < q) k++;
                tmp[q] = (double)(q - v[k]) * (q - v[k]) + f[v[k]];
            }
        }
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++) f[y] = d[y * w + x];
            Pass(h);
            for (var y = 0; y < h; y++) d[y * w + x] = tmp[y];
        }
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++) f[x] = d[y * w + x];
            Pass(w);
            for (var x = 0; x < w; x++) d[y * w + x] = tmp[x];
        }
        var r = new float[d.Length];
        for (var i = 0; i < d.Length; i++) r[i] = (float)Math.Sqrt(Math.Min(d[i], 1e9));
        return r;
    }

    private static LabelFit? FitOnGrid(Grid g, float[] dist, float width100, float size100, FitOptions o)
    {
        // ---- principal axis (PCA of the land, weighted by cover) ----
        double sw = 0, mx = 0, my = 0;
        for (var cy = 0; cy < g.H; cy++)
        for (var cx = 0; cx < g.W; cx++)
        {
            var i = cy * g.W + cx;
            if (!g.Inside[i]) continue;
            sw += 1; mx += cx + 0.5; my += cy + 0.5;
        }
        if (sw == 0) return null;
        mx /= sw; my /= sw;
        double sxx = 0, syy = 0, sxy = 0;
        for (var cy = 0; cy < g.H; cy++)
        for (var cx = 0; cx < g.W; cx++)
        {
            if (!g.Inside[cy * g.W + cx]) continue;
            double dx = cx + 0.5 - mx, dy = cy + 0.5 - my;
            sxx += dx * dx; syy += dy * dy; sxy += dx * dy;
        }
        var theta = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
        var tr = sxx + syy; var det = sxx * syy - sxy * sxy;
        var disc = Math.Sqrt(Math.Max(0, tr * tr / 4 - det));
        double l1 = tr / 2 + disc, l2 = Math.Max(1e-9, tr / 2 - disc);
        var elong = Math.Sqrt(l1 / l2);
        // round-ish land reads best level; long land follows its axis
        if (elong < 1.3) theta = 0;
        else if (elong < 1.8) theta *= (elong - 1.3) / 0.5;
        if (theta > Math.PI / 2) theta -= Math.PI; else if (theta <= -Math.PI / 2) theta += Math.PI;

        // candidate axes: the main one and level (a level label sometimes fits better)
        LabelFit? best = null;
        foreach (var th in theta == 0 ? new[] { 0.0 } : new[] { theta, 0.0 })
        {
            var fit = FitAlong(g, dist, th, mx, my, width100, size100, o);
            if (fit == null) continue;
            // level wins only when clearly larger
            if (best == null || (th == 0 && fit.FontPx > best.FontPx * 1.25)) best = fit;
        }
        return best;
    }

    private static LabelFit? FitAlong(Grid g, float[] dist, double theta, double mx, double my, float width100, float size100, FitOptions o)
    {
        double ax = Math.Cos(theta), ay = Math.Sin(theta), nx = -ay, ny = ax;
        double umin = double.MaxValue, umax = double.MinValue, vmin = double.MaxValue, vmax = double.MinValue;
        for (var cy = 0; cy < g.H; cy++)
        for (var cx = 0; cx < g.W; cx++)
        {
            if (!g.Inside[cy * g.W + cx]) continue;
            double dx = cx + 0.5 - mx, dy = cy + 0.5 - my;
            var u = dx * ax + dy * ay; var v = dx * nx + dy * ny;
            umin = Math.Min(umin, u); umax = Math.Max(umax, u); vmin = Math.Min(vmin, v); vmax = Math.Max(vmax, v);
        }
        // ---- cross-sections: the middle of the land's main body across the axis ----
        const int K = 21;
        var st = new List<(double U, double V, double Len, double D)>();
        for (var k = 0; k < K; k++)
        {
            var u = umin + (k + 0.5) / K * (umax - umin);
            double bestD = 0, bestMid = 0, bestLen = 0;
            double? runStart = null; double runD = 0;
            for (var v = vmin - 1; v <= vmax + 1.001; v += 0.5)
            {
                double px = mx + u * ax + v * nx, py = my + u * ay + v * ny;
                var inside = g.In(px, py);
                if (inside)
                {
                    runStart ??= v;
                    runD = Math.Max(runD, g.At(dist, px, py));
                }
                else if (runStart is { } s0)
                {
                    if (runD > bestD) { bestD = runD; bestMid = (s0 + v - 0.5) / 2; bestLen = v - s0; }
                    runStart = null; runD = 0;
                }
            }
            if (bestD > 0) st.Add((u, bestMid, bestLen, bestD));
        }
        if (st.Count == 0) return null;
        var dTop = st.Max(s => s.D);
        var use = st.Where(s => s.D >= dTop * 0.5).ToList();
        // ---- weighted least squares: v = a u^2 + b u + c ----
        double a = 0, b = 0, c;
        if (use.Count >= 3)
            (a, b, c) = Quadratic(use.Select(s => (s.U, s.V, s.D * s.D)).ToList());
        else
            c = use.Sum(s => s.V * s.D) / use.Sum(s => s.D);

        // ---- size: the largest letters that fit along some stretch of the curve ----
        var su = Math.Max(0.25, (umax - umin) / 400);
        var us = new List<double>();
        for (var u = umin; u <= umax; u += su) us.Add(u);

        // the curve through the middle of the land, and the same curve shifted sideways (around a flag, or to a
        // wider part): the largest letters win, a shift has to earn its place
        var ext = Math.Max(1, vmax - vmin);
        LabelFit? best = null; var bestScore = 0.0;
        for (var k = 0; k <= 12; k++)
        {
            var shift = (k % 2 == 1 ? 1 : -1) * ((k + 1) / 2) * ext / 16;
            if (Place(a, b, c + shift) is not { } f) continue;
            var score = f.FontPx * (1 - 0.3 * Math.Abs(shift) / ext);
            if (best == null || score > bestScore * 1.02) { best = f; bestScore = score; }
        }
        return best;

        LabelFit? Place(double a, double b, double c)
        {
            (double X, double Y) P(double u) { var v = a * u * u + b * u + c; return (mx + u * ax + v * nx, my + u * ay + v * ny); }
            var bendDone = false;
            while (true)
            {
                var clear = us.Select(u => { var p = P(u); return g.At(dist, p.X, p.Y) * g.S; }).ToArray(); // map px
                var arc = new double[us.Count]; // arc length (map px) from the first sample
                for (var i = 1; i < us.Count; i++)
                {
                    var p0 = P(us[i - 1]); var p1 = P(us[i]);
                    arc[i] = arc[i - 1] + Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y)) * g.S;
                }
                // longest stretch with clearance >= need
                (int i0, int i1) Longest(double need)
                {
                    int bi0 = -1, bi1 = -1, s = -1;
                    for (var i = 0; i <= clear.Length; i++)
                    {
                        if (i < clear.Length && clear[i] >= need) { if (s < 0) s = i; continue; }
                        if (s >= 0 && (bi0 < 0 || arc[i - 1] - arc[s] > arc[bi1] - arc[bi0])) { bi0 = s; bi1 = i - 1; }
                        s = -1;
                    }
                    return (bi0, bi1);
                }
                bool Fits(double font, out int i0, out int i1)
                {
                    (i0, i1) = Longest(Math.Max(0.5, o.Clearance * font));
                    if (i0 < 0) return false;
                    return width100 * font / size100 <= o.Fill * (arc[i1] - arc[i0]);
                }
                double lo = o.MinFontPx, hi = Math.Max(lo, size100 * o.MaxScale / 100);
                if (!Fits(lo, out _, out _)) return null;
                for (var it = 0; it < 40 && hi - lo > 0.25; it++)
                {
                    var mid = (lo + hi) / 2;
                    if (Fits(mid, out _, out _)) lo = mid; else hi = mid;
                }
                // a little below the largest size, so the text can sit near the middle of the land, not squeezed
                // into the one stretch where the largest size just fits
                var font = Math.Max(o.MinFontPx, lo * 0.94);
                var textLen = width100 * font / size100 / o.Fill;
                var clearNeed = Math.Max(0.5, o.Clearance * font);
                // stretches long enough: take the one nearest the land's centre (u = 0), then slide the text towards it
                var centreIdx = 0;
                for (var i = 1; i < us.Count; i++) if (Math.Abs(us[i]) < Math.Abs(us[centreIdx])) centreIdx = i;
                int j0 = -1, j1 = -1; var bestGap = double.MaxValue;
                for (int i = 0, s = -1; i <= clear.Length; i++)
                {
                    if (i < clear.Length && clear[i] >= clearNeed) { if (s < 0) s = i; continue; }
                    if (s >= 0 && arc[i - 1] - arc[s] >= textLen * o.Fill)
                    {
                        var gap = centreIdx < s ? arc[s] - arc[centreIdx] : centreIdx > i - 1 ? arc[centreIdx] - arc[i - 1] : 0;
                        if (gap < bestGap) { bestGap = gap; j0 = s; j1 = i - 1; }
                    }
                    s = -1;
                }
                if (j0 < 0) { font = lo; Fits(font, out j0, out j1); textLen = width100 * font / size100 / o.Fill; }
                var need = Math.Min(arc[j1] - arc[j0], textLen);
                var lowMid = arc[j0] + need / 2;
                var midArc = Math.Clamp(arc[centreIdx], lowMid, Math.Max(lowMid, arc[j1] - need / 2));
                double UAt(double sArc)
                {
                    var i = Array.BinarySearch(arc, sArc);
                    if (i >= 0) return us[i];
                    i = ~i;
                    if (i <= 0) return us[0];
                    if (i >= arc.Length) return us[^1];
                    var f = (sArc - arc[i - 1]) / Math.Max(1e-9, arc[i] - arc[i - 1]);
                    return us[i - 1] + f * (us[i] - us[i - 1]);
                }
                double u0 = UAt(midArc - need / 2), u1 = UAt(midArc + need / 2);
                // ---- keep the bow gentle ----
                var chord = (u1 - u0) * g.S;
                var sag = Math.Abs(a) * (u1 - u0) * (u1 - u0) / 4 * g.S;
                if (!bendDone && chord > 0 && sag > o.MaxBend * chord)
                {
                    var k = o.MaxBend * chord / sag;
                    // flatten around the middle of the stretch, keeping its middle point
                    var um = (u0 + u1) / 2; var vm = a * um * um + b * um + c;
                    var slope = 2 * a * um + b;
                    a *= k;
                    b = slope - 2 * a * um;
                    c = vm - a * um * um - b * um;
                    bendDone = true;
                    continue;
                }
                var pa = P(u0); var pm = P((u0 + u1) / 2); var pb = P(u1);
                float Mx(double x) => (float)(g.OX + x * g.S);
                float My(double y) => (float)(g.OY + y * g.S);
                var curve = new[] { Mx(pa.X), My(pa.Y), Mx(pm.X), My(pm.Y), Mx(pb.X), My(pb.Y) };
                var scale = (float)Math.Clamp(font / size100 * 100, 1, o.MaxScale);
                return new LabelFit(curve, scale, (float)font);
            }

        }
    }

    private static (double A, double B, double C) Quadratic(List<(double X, double Y, double W)> pts)
    {
        // normal equations for y = a x^2 + b x + c
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var (x, y, w) in pts)
        {
            var x2 = x * x;
            s0 += w; s1 += w * x; s2 += w * x2; s3 += w * x2 * x; s4 += w * x2 * x2;
            t0 += w * y; t1 += w * x * y; t2 += w * x2 * y;
        }
        // | s4 s3 s2 | |a|   |t2|
        // | s3 s2 s1 | |b| = |t1|
        // | s2 s1 s0 | |c|   |t0|
        var m = new double[,] { { s4, s3, s2 }, { s3, s2, s1 }, { s2, s1, s0 } };
        double Det(double[,] q) =>
            q[0, 0] * (q[1, 1] * q[2, 2] - q[1, 2] * q[2, 1]) - q[0, 1] * (q[1, 0] * q[2, 2] - q[1, 2] * q[2, 0]) + q[0, 2] * (q[1, 0] * q[2, 1] - q[1, 1] * q[2, 0]);
        var d = Det(m);
        if (Math.Abs(d) < 1e-12) return (0, 0, t0 / Math.Max(1e-12, s0));
        double[] rhs = [t2, t1, t0];
        var res = new double[3];
        for (var col = 0; col < 3; col++)
        {
            var mc = (double[,])m.Clone();
            for (var row = 0; row < 3; row++) mc[row, col] = rhs[row];
            res[col] = Det(mc) / d;
        }
        return (res[0], res[1], res[2]);
    }
}
