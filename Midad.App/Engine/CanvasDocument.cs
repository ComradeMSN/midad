using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Midad.Models;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// One open map: its size, background colour, undo history and the layer tree (Eras view and Global
/// Stack), where every non-folder layer owns a sparse <see cref="TileBuffer"/>.
///
/// Compositing (bottom to top): background colour, Global layers with the Base role, the visible eras
/// (each era's layers bottom to top, the era's opacity multiplied in), then the other Global layers
/// (topography, glow, cities). The composite of each 512 x 512 tile is cached for the screen, and a
/// 1/8 overview of the whole map is kept for far-out zoom; both refresh only the tiles that change.
/// </summary>
public sealed class CanvasDocument : IDisposable
{
    /// <summary>Overview is the whole map shrunk by this factor, used when zoomed out below 25%.</summary>
    public const int OverviewFactor = 8;
    private const int T = TileBuffer.TileSize;

    public CanvasDocument(int width, int height)
    {
        Width = width;
        Height = height;
        Hook(Eras);
        Hook(Globals);
        Layer = new TileBuffer(width, height); // replaced as soon as a layer is added and selected
    }

    /// <summary>Undo / redo history for this document.</summary>
    public UndoHistory History { get; } = new();

    public int Width { get; }
    public int Height { get; }
    public int TilesX => (Width + T - 1) / T;
    public int TilesY => (Height + T - 1) / T;
    public SKColor Background { get; set; } = SKColor.Parse("#34587C");

    /// <summary>Era folders (top of the list = top of the panel).</summary>
    public ObservableCollection<LayerNode> Eras { get; } = new();
    /// <summary>Layers shared by every era (top of the list = top of the panel).</summary>
    public ObservableCollection<LayerNode> Globals { get; } = new();

    /// <summary>The layer tools paint on (the selected layer's pixels).</summary>
    public TileBuffer Layer { get; set; }

    /// <summary>A new empty layer buffer of this map's size.</summary>
    public TileBuffer NewBuffer() => new(Width, Height);

    /// <summary>Raised (UI thread) when the layer stack or a layer's look changed: redraw everything.</summary>
    public event Action? StackChanged;

    /// <summary>Per-map tool settings (per the user: sizes and Border-Lock colours are remembered with the map).</summary>
    public MapSettings Settings { get; set; } = new();

    // ---------------- Layer tree ----------------

    private readonly HashSet<LayerNode> _hooked = new();
    private readonly HashSet<TileBuffer> _attached = new();

    private void Hook(ObservableCollection<LayerNode> list)
    {
        list.CollectionChanged += OnListChanged;
        foreach (var n in list) HookNode(n);
    }

    private void HookNode(LayerNode n)
    {
        if (_hooked.Add(n))
        {
            n.PropertyChanged += OnNodeChanged;
            n.PropertyChanging += (s, e) => { if (e.PropertyName != null) NodeChanging?.Invoke((LayerNode)s!, e.PropertyName); };
            Hook(n.Children);
        }
        if (n.Pixels is { } b && _attached.Add(b)) b.TileChanged += OnTileChanged;
    }

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (LayerNode n in e.NewItems) HookNode(n);
        RebuildStack();
        TreeChanged?.Invoke();
    }

    private static readonly HashSet<string> LookProps = [nameof(LayerNode.IsVisible), nameof(LayerNode.Opacity), nameof(LayerNode.BlendMode), nameof(LayerNode.Role), nameof(LayerNode.Stripes)];

    /// <summary>Raised when any layer's property changes (for one-at-a-time groups).</summary>
    public event Action<LayerNode, string>? NodeChanged;
    /// <summary>Raised when a layer is added, removed or moved anywhere in the tree.</summary>
    public event Action? TreeChanged;
    /// <summary>Raised just before a layer's property changes (the old value can still be read).</summary>
    public event Action<LayerNode, string>? NodeChanging;

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is LayerNode node && e.PropertyName != null) NodeChanged?.Invoke(node, e.PropertyName);
        if (e.PropertyName != null && LookProps.Contains(e.PropertyName)) RebuildStack();
    }

    /// <summary>Every node, folders included, top to bottom as shown in the panel.</summary>
    public IEnumerable<LayerNode> AllNodes()
    {
        IEnumerable<LayerNode> Walk(IEnumerable<LayerNode> list)
        {
            foreach (var n in list)
            {
                yield return n;
                foreach (var c in Walk(n.Children)) yield return c;
            }
        }
        return Walk(Eras).Concat(Walk(Globals));
    }

    public IEnumerable<LayerNode> RasterLayers() => AllNodes().Where(n => n.Pixels != null);

    /// <summary>
    /// Drawing order of layer types, bottom first: base, map, occupation, topography, glow,
    /// reference, labels, cities, flags (flags on top, so topography never darkens them).
    /// </summary>
    public static int RoleRank(LayerRole r) => r switch
    {
        LayerRole.Base => 0,
        LayerRole.EraMap or LayerRole.Folder or LayerRole.EraFolder => 1,
        LayerRole.Occupation => 2,
        LayerRole.Topography => 3,
        LayerRole.Glow => 4,
        LayerRole.Reference => 5,
        LayerRole.Labels => 6,
        LayerRole.Cities => 7,
        LayerRole.Flags => 8,
        _ => 1,
    };

    /// <summary>
    /// Raster layers in drawing order (bottom first), with their effective opacity; hidden ones included.
    /// With <paramref name="soloEra"/> (batch export) that era is drawn as if it were the only era shown.
    /// </summary>
    public List<(LayerNode Node, double Opacity, bool Visible)> DrawOrder(LayerNode? soloEra = null)
    {
        var result = new List<(LayerNode, double, bool)>();
        var shown = new Dictionary<string, bool>();
        void Add(LayerNode n, double parentOpacity, bool parentVisible)
        {
            var op = parentOpacity * n.Opacity / 100.0;
            var self = soloEra != null && n.IsEra && Eras.Contains(n) ? n == soloEra : n.IsVisible;
            var vis = parentVisible && self;
            shown[n.Id] = vis;
            if (n.Pixels != null) result.Add((n, op, vis));
            for (var i = n.Children.Count - 1; i >= 0; i--) Add(n.Children[i], op, vis);
        }
        for (var i = Globals.Count - 1; i >= 0; i--) if (Globals[i].Role == LayerRole.Base) Add(Globals[i], 1, true);
        for (var i = Eras.Count - 1; i >= 0; i--) Add(Eras[i], 1, true);
        for (var i = Globals.Count - 1; i >= 0; i--) if (Globals[i].Role != LayerRole.Base) Add(Globals[i], 1, true);
        // An occupation layer belongs to one map layer: it is drawn only while that layer is.
        for (var i = 0; i < result.Count; i++)
            if (result[i].Item1.LinkId is { } link && shown.TryGetValue(link, out var linkShown) && !linkShown)
                result[i] = (result[i].Item1, result[i].Item2, false);
        // Fixed order of layer types (per the user), bottom to top; the panel order counts within a type.
        return result.Select((l, i) => (l, i)).OrderBy(x => RoleRank(x.l.Item1.Role)).ThenBy(x => x.i).Select(x => x.l).ToList();
    }

    /// <summary>What a PNG export draws: the layers shown now, without reference layers (never exported).</summary>
    public RenderLayer[] ExportStack() =>
        DrawOrder().Where(l => l.Visible && l.Opacity > 0 && l.Node.Role != LayerRole.Reference)
            .Select(l => new RenderLayer(l.Node.Pixels!, (byte)Math.Clamp(Math.Round(l.Opacity * 255), 0, 255), LayerBlend.ToSkia(l.Node.BlendMode), l.Node.Stripes))
            .ToArray();

    /// <summary>What gets drawn, bottom first. Rebuilt on the UI thread; readers just take the array.</summary>
    public RenderLayer[] Stack { get; private set; } = [];

    /// <summary>Recomputes <see cref="Stack"/> after the tree or a layer's visibility / opacity / mode changed.</summary>
    public void RebuildStack()
    {
        var stack = DrawOrder()
            .Where(l => l.Visible && l.Opacity > 0)
            .Select(l => new RenderLayer(l.Node.Pixels!, (byte)Math.Clamp(Math.Round(l.Opacity * 255), 0, 255), LayerBlend.ToSkia(l.Node.BlendMode), l.Node.Stripes))
            .ToArray();
        if (stack.SequenceEqual(Stack)) return;
        Stack = stack;
        lock (_cacheLock)
        {
            foreach (var img in _cache.Values) img.Dispose();
            _cache.Clear();
            _cacheOrder.Clear();
            _cacheBytes = 0;
        }
        lock (_overviewDirty) _overviewDirtyAll = true;
        StackChanged?.Invoke();
    }

    // ---------------- Compositing ----------------

    /// <summary>
    /// Draws every visible layer's tile (tx, ty) into dst (no background). The canvas should already
    /// hold what is underneath (the background colour). Returns false when no layer has pixels there.
    /// </summary>
    public static bool CompositeTile(SKCanvas canvas, RenderLayer[] stack, int tx, int ty, SKRect dst, SKSamplingOptions sampling)
    {
        var any = false;
        using var paint = new SKPaint();
        foreach (var l in stack)
        {
            paint.Color = new SKColor(255, 255, 255, l.Alpha);
            paint.BlendMode = l.Blend;
            if (l.Stripes != null) { any |= Stripes.DrawTile(canvas, l.Buffer, l.Stripes, tx, ty, dst, sampling, paint); continue; }
            any |= l.Buffer.DrawTileUncached(canvas, tx, ty, dst, sampling, l.Alpha == 255 && l.Blend == SKBlendMode.SrcOver ? null : paint);
        }
        return any;
    }

    private readonly object _cacheLock = new();

    /// <summary>Hold this while drawing images from <see cref="GetComposite"/>, so none is freed mid-draw.</summary>
    public object CompositeLock => _cacheLock;
    private readonly Dictionary<(int tx, int ty, int level), SKImage> _cache = new();
    private readonly Queue<(int tx, int ty, int level)> _cacheOrder = new();
    private long _cacheBytes;
    private const long CacheLimit = 320L << 20; // screen tiles kept composited

    /// <summary>
    /// The composited tile for the screen: level 0 = full size, 1 = half size (zoom below 50%).
    /// Null when nothing (not even a background) covers it.
    /// </summary>
    public SKImage? GetComposite(int tx, int ty, int level)
    {
        var key = (tx, ty, level);
        lock (_cacheLock)
            if (_cache.TryGetValue(key, out var hit)) return hit;

        var stack = Stack;
        var size = T >> level;
        var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        bool any;
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(Background);
            any = CompositeTile(c, stack, tx, ty, SKRect.Create(0, 0, size, size),
                level == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        if (!any && Background.Alpha == 0) { bmp.Dispose(); return null; }
        bmp.SetImmutable();
        var img = SKImage.FromBitmap(bmp);
        bmp.Dispose();
        lock (_cacheLock)
        {
            if (stack != Stack) return img; // the stack changed meanwhile: use once, do not keep (leaks one frame's image to the GC)
            if (_cache.Remove(key, out var old)) { old.Dispose(); _cacheBytes -= (long)size * size * 4; }
            _cache[key] = img;
            _cacheOrder.Enqueue(key);
            _cacheBytes += (long)size * size * 4;
            while (_cacheBytes > CacheLimit && _cacheOrder.TryDequeue(out var k))
                if (_cache.Remove(k, out var gone))
                {
                    _cacheBytes -= (long)(T >> k.level) * (T >> k.level) * 4;
                    gone.Dispose();
                }
        }
        return img;
    }

    private void OnTileChanged(int tx, int ty)
    {
        lock (_cacheLock)
            for (var level = 0; level < 2; level++)
                if (_cache.Remove((tx, ty, level), out var img))
                {
                    _cacheBytes -= (long)(T >> level) * (T >> level) * 4;
                    img.Dispose();
                }
        lock (_overviewDirty) _overviewDirty.Add((tx, ty));
    }

    /// <summary>The merged colour of one map pixel (background and all visible layers), not premultiplied.</summary>
    public SKColor SampleMerged(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return SKColors.Transparent;
        using var bmp = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(Background);
            int tx = x / T, ty = y / T;
            c.Translate(tx * T - x, ty * T - y);
            CompositeTile(c, Stack, tx, ty, SKRect.Create(0, 0, T, T), new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return bmp.GetPixel(0, 0);
    }

    // ---------------- Overview ----------------

    private SKBitmap? _overviewBmp;
    private SKImage? _overview;
    private readonly object _overviewLock = new();
    public object OverviewLock => _overviewLock;
    private readonly HashSet<(int tx, int ty)> _overviewDirty = new();
    private bool _overviewDirtyAll = true;

    /// <summary>
    /// Downscaled composite of the whole map for far-out zoom. Built once, then only the tiles that
    /// changed since the last frame are redrawn into it.
    /// </summary>
    public SKImage GetOverview()
    {
        lock (_overviewLock)
        {
            List<(int tx, int ty)> dirty;
            bool all;
            lock (_overviewDirty)
            {
                dirty = _overviewDirty.ToList();
                _overviewDirty.Clear();
                all = _overviewDirtyAll;
                _overviewDirtyAll = false;
            }
            if (_overview != null && !all && dirty.Count == 0) return _overview;

            _overviewBmp ??= new SKBitmap(new SKImageInfo(Math.Max(1, Width / OverviewFactor), Math.Max(1, Height / OverviewFactor),
                SKColorType.Bgra8888, SKAlphaType.Premul));

            const int S = T / OverviewFactor; // one tile = 64 overview pixels
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            var stack = Stack;
            using (var c = new SKCanvas(_overviewBmp))
            {
                IEnumerable<(int tx, int ty)> todo = dirty;
                if (all)
                {
                    c.Clear(Background);
                    todo = stack.SelectMany(l => l.Buffer.Keys()).Distinct().ToList();
                }
                foreach (var (tx, ty) in todo)
                {
                    var dst = SKRect.Create(tx * S, ty * S, S, S);
                    c.Save();
                    c.ClipRect(dst);
                    c.Clear(Background);
                    CompositeTile(c, stack, tx, ty, dst, sampling);
                    c.Restore();
                }
            }
            _overviewBmp.NotifyPixelsChanged();
            _overview?.Dispose();
            _overview = SKImage.FromBitmap(_overviewBmp);
            return _overview;
        }
    }

    // ---------------- New maps ----------------

    /// <summary>A map made of one image: one era named after the file, holding one layer.</summary>
    public static CanvasDocument ForImage(int width, int height, string name, out TileBuffer pixels)
    {
        var doc = new CanvasDocument(width, height) { Background = SKColors.Transparent };
        var era = new LayerNode(name, LayerRole.EraFolder, SKColorToColor(SKColor.Parse("#ABA194")));
        var layer = new LayerNode(name, LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = pixels = doc.NewBuffer() };
        era.Children.Add(layer);
        doc.Eras.Add(era);
        doc.Layer = pixels;
        return doc;
    }

    internal static Avalonia.Media.Color SKColorToColor(SKColor c) => Avalonia.Media.Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    /// <summary>
    /// A demo continent drawn with hard (non anti-aliased) edges, so zoom, pan, the pixel grid
    /// and sparse tiles can be tested before a real map is opened.
    /// </summary>
    public static CanvasDocument CreateDemo(int width, int height)
    {
        var doc = new CanvasDocument(width, height);
        var era = new LayerNode("1945", LayerRole.EraFolder, SKColorToColor(SKColor.Parse("#ABA194")));
        var map = new LayerNode("Political Fills & Borders", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        era.Children.Add(map);
        doc.Eras.Add(era);
        doc.Globals.Add(new LayerNode("Topography", LayerRole.Topography, Avalonia.Media.Colors.Transparent) { Pixels = doc.NewBuffer() });
        doc.Layer = map.Pixels!;

        var sx = width / 1600f;
        var sy = height / 800f;
        SKPath Shape(params float[] pts)
        {
            var p = new SKPath();
            p.MoveTo(pts[0] * sx, pts[1] * sy);
            for (var i = 2; i < pts.Length; i += 2) p.LineTo(pts[i] * sx, pts[i + 1] * sy);
            p.Close();
            return p;
        }
        using var main = Shape(520, 120, 640, 90, 760, 140, 820, 110, 930, 150, 1010, 120, 1120, 170, 1180, 260,
            1140, 330, 1210, 400, 1150, 480, 1060, 500, 1000, 600, 900, 620, 860, 560, 780, 590, 700, 540,
            640, 600, 560, 560, 520, 470, 450, 430, 470, 340, 420, 280, 470, 200);
        using var isle = Shape(300, 420, 360, 380, 400, 430, 360, 480, 310, 470);
        using var islet = Shape(1240, 300, 1252, 296, 1256, 310, 1244, 314);
        using var border = new SKPath();
        border.MoveTo(820 * sx, 110 * sy);
        border.LineTo(800 * sx, 260 * sy);
        border.LineTo(860 * sx, 380 * sy);
        border.LineTo(860 * sx, 560 * sy);

        using var land = new SKPaint { Color = SKColor.Parse("#ABA194"), IsAntialias = false, Style = SKPaintStyle.Fill };
        using var coast = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
        using var front = new SKPaint { Color = SKColors.Red, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 4 };

        foreach (var p in new[] { main, isle, islet })
        {
            var b = p.Bounds;
            var r = new SKRectI((int)b.Left - 8, (int)b.Top - 8, (int)b.Right + 8, (int)b.Bottom + 8);
            doc.Layer.DrawRegion(r, c =>
            {
                c.DrawPath(p, land);
                c.DrawPath(p, coast);
                if (p == main) c.DrawPath(border, front);
            });
        }
        return doc;
    }

    public void Dispose()
    {
        foreach (var b in _attached) b.Dispose();
        lock (_cacheLock)
        {
            foreach (var img in _cache.Values) img.Dispose();
            _cache.Clear();
        }
        _overview?.Dispose();
        _overviewBmp?.Dispose();
    }
}

/// <summary>Tool settings saved inside each .midad.</summary>
public sealed class MapSettings
{
    public double? BrushSize { get; set; }
    public double? EraserSize { get; set; }
    public double? LineSize { get; set; }
    /// <summary>Extra Border-Lock colours, "#RRGGBB".</summary>
    public List<string> LockColors { get; set; } = [];
    /// <summary>Height of the next placed flag in map pixels (per the user: it follows the previous flag).</summary>
    public int? FlagHeight { get; set; }
    /// <summary>Frame around every flag, % of the flag's height (0 = none; 5 = 6 px on a 120 px flag).</summary>
    public double? FlagFramePct { get; set; }
    /// <summary>Names above the flags.</summary>
    public bool? FlagNames { get; set; }
    /// <summary>Name size, % of the name band above the flag (80 = the old flag maker's default).</summary>
    public double? FlagTextPct { get; set; }
    /// <summary>Label group styles (Text tool); a group missing here uses its default.</summary>
    public Dictionary<LabelGroup, LabelStyle>? LabelStyles { get; set; }
    /// <summary>Label nations: a nation's other pieces of land get a label too when they are at least this % of its largest.</summary>
    public double? ExclavePct { get; set; }
    /// <summary>Colours the user marked "Not a country" in a naming run (lakes, rivers, lines; #RRGGBB): never queued again.</summary>
    public List<string>? NotCountries { get; set; }
}
