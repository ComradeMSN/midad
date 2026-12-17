using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Live Border Glow (spec 6.2): every Glow layer is redrawn from the border colours of the map
/// layers under it, a moment after they change (only the tiles that changed), in the background.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly HashSet<(int tx, int ty)> _glowDirty = new();
    private bool _glowAll;
    private bool _glowRunning;
    private DispatcherTimer? _glowTimer;
    private RenderLayer[] _glowSources = [];
    private (TileBuffer Buffer, bool Visible)[] _glowTargets = [];
    private readonly Dictionary<TileBuffer, Action<int, int>> _glowHooks = new();
    private CanvasDocument? _glowDoc;

    /// <summary>
    /// The layers a glow comes from (per the user: map layers only, never flags; the user may pick one):
    /// the shown map layers named like settings.Source, or else each shown era's main (bottom) map layer.
    /// </summary>
    private RenderLayer[] GlowSourcesFor(GlowSettings s)
    {
        var mains = EraLayers.Select(e => e.Children.LastOrDefault(c => c.Pixels != null && c.Role == LayerRole.EraMap)).Where(n => n != null).ToHashSet();
        return Document.DrawOrder()
            .Where(l => l.Visible && l.Opacity > 0 && l.Node.Role == LayerRole.EraMap
                        && (s.Source == null ? mains.Contains(l.Node) : l.Node.Name == s.Source))
            .Select(l => new RenderLayer(l.Node.Pixels!, 255, SkiaSharp.SKBlendMode.SrcOver))
            .ToArray();
    }

    private (TileBuffer, string)[] _glowSourceKey = [];

    /// <summary>Called when a map is opened / created.</summary>
    private void HookGlow()
    {
        if (_glowDoc != null) _glowDoc.StackChanged -= OnGlowStackChanged;
        foreach (var (b, h) in _glowHooks) b.TileChanged -= h;
        _glowHooks.Clear();
        _glowSources = [];
        _glowSourceKey = [];
        _glowTargets = [];
        _glowDoc = Document;
        Document.StackChanged += OnGlowStackChanged;
        OnGlowStackChanged();
    }

    private List<LayerNode> GlowLayers() => Document.RasterLayers().Where(n => n.Role == LayerRole.Glow).ToList();

    private void OnGlowStackChanged()
    {
        var glowNodes = GlowLayers();
        var key = glowNodes.SelectMany(n => GlowSourcesFor(n.Glow ??= new GlowSettings()).Select(r => (r.Buffer, n.Id))).ToArray();
        var sources = key.Select(k => new RenderLayer(k.Item1, 255, SkiaSharp.SKBlendMode.SrcOver)).Distinct().ToArray();
        var targets = glowNodes.Select(n => (n.Pixels!, n.IsVisible && !n.HiddenByParent)).ToArray();
        if (key.SequenceEqual(_glowSourceKey) && targets.SequenceEqual(_glowTargets)) return;
        _glowSourceKey = key;
        // follow the tiles of the new sources
        foreach (var (b, h) in _glowHooks) b.TileChanged -= h;
        _glowHooks.Clear();
        foreach (var src in sources.Select(s => s.Buffer).Distinct())
        {
            Action<int, int> h = (tx, ty) => GlowSourceChanged(tx, ty);
            src.TileChanged += h;
            _glowHooks[src] = h;
        }
        _glowSources = sources;
        _glowTargets = targets;
        SyncGlowPanel();
        _glowAll = true;
        ScheduleGlow();
    }

    private void GlowSourceChanged(int tx, int ty)
    {
        lock (_glowDirty)
            for (var y = ty - 1; y <= ty + 1; y++)
            for (var x = tx - 1; x <= tx + 1; x++)
                _glowDirty.Add((x, y));
        if (Dispatcher.UIThread.CheckAccess()) ScheduleGlow(); else Dispatcher.UIThread.Post(ScheduleGlow);
    }

    private void ScheduleGlow()
    {
        if (Avalonia.Application.Current == null) return; // headless tests call UpdateGlowNow
        if (_glowTargets.Length == 0) { lock (_glowDirty) _glowDirty.Clear(); _glowAll = false; return; }
        _glowTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => RunGlow());
        _glowTimer.Stop();
        _glowTimer.Start();
    }

    /// <summary>The tiles to redraw now, and the glow layers with their settings (snapshot).</summary>
    private (List<(int, int)> Tiles, List<(TileBuffer Buffer, GlowSettings Settings, RenderLayer[] Sources)> Layers) TakeGlowWork()
    {
        List<(int, int)> tiles;
        lock (_glowDirty)
        {
            if (_glowAll)
            {
                tiles = [];
                for (var y = 0; y < Document.Layer.TilesY; y++)
                for (var x = 0; x < Document.Layer.TilesX; x++) tiles.Add((x, y));
            }
            else tiles = _glowDirty.Where(t => Document.Layer.InRange(t.tx, t.ty)).ToList();
            _glowDirty.Clear();
            _glowAll = false;
        }
        var layers = GlowLayers().Where(n => n.IsVisible && !n.HiddenByParent)
            .Select(n => { var g = (n.Glow ??= new GlowSettings()).Clone(); return (n.Pixels!, g, GlowSourcesFor(g)); }).ToList();
        return (tiles, layers);
    }

    private void RunGlow()
    {
        _glowTimer?.Stop();
        if (_glowRunning || _stroke != null || IsBusy) { _glowTimer?.Start(); return; }
        var (tiles, layers) = TakeGlowWork();
        if (tiles.Count == 0 || layers.Count == 0) return;
        _glowRunning = true;
        var doc = Document;
        Task.Run(() => ComputeGlow(tiles, layers)).ContinueWith(t =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _glowRunning = false;
                if (t.IsCompletedSuccessfully && doc == Document) ApplyGlow(t.Result);
                bool more;
                lock (_glowDirty) more = _glowAll || _glowDirty.Count > 0;
                if (more) ScheduleGlow();
            });
        });
    }

    private static List<(TileBuffer, int, int, byte[]?)> ComputeGlow(List<(int, int)> tiles, List<(TileBuffer Buffer, GlowSettings Settings, RenderLayer[] Sources)> layers)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<(TileBuffer, int, int, byte[]?)>();
        Parallel.ForEach(tiles, t =>
        {
            foreach (var (buffer, settings, sources) in layers)
                results.Add((buffer, t.Item1, t.Item2, GlowFx.RenderTile(sources, settings, t.Item1, t.Item2)));
        });
        return results.ToList();
    }

    private static void ApplyGlow(List<(TileBuffer Buffer, int Tx, int Ty, byte[]? Data)> results)
    {
        foreach (var (b, tx, ty, data) in results)
        {
            if (data == null && !b.HasTile(tx, ty)) continue;
            b.RestoreTile(tx, ty, data);
        }
    }

    /// <summary>Redraws the glow right away, all of it (tests, and after loading).</summary>
    public void UpdateGlowNow()
    {
        OnGlowStackChanged();
        _glowAll = true;
        var (tiles, layers) = TakeGlowWork();
        if (layers.Count > 0) ApplyGlow(ComputeGlow(tiles, layers));
    }

    // ---------------- The settings panel (shown when a Glow layer is selected) ----------------

    private GlowSettings? SelGlow => SelectedLayer is { IsGlow: true } n ? n.Glow ??= new GlowSettings() : null;

    public ObservableCollection<SwatchItem> GlowColors { get; } = new();

    private void SyncGlowPanel()
    {
        GlowColors.Clear();
        if (SelGlow is { } g)
            foreach (var hex in g.Colors)
                if (Color.TryParse(hex, out var c)) GlowColors.Add(new SwatchItem("Lines of this colour glow in this colour (right-click to remove)", c));
        OnPropertyChanged(nameof(GlowRadius));
        OnPropertyChanged(nameof(GlowTolerance));
        OnPropertyChanged(nameof(GlowStrength));
        OnPropertyChanged(nameof(GlowLandOnly));
        OnPropertyChanged(nameof(GlowSourceChoices));
        OnPropertyChanged(nameof(GlowSourceChoice));
    }

    private const string MainMapChoice = "Main map layer of each era";

    /// <summary>Map layers a glow can come from: the main one of each era, or one picked by name.</summary>
    public List<string> GlowSourceChoices =>
        [MainMapChoice, .. Document.AllNodes().Where(n => n.Pixels != null && n.Role == LayerRole.EraMap).Select(n => n.Name).Distinct()];

    public string GlowSourceChoice
    {
        get => SelGlow?.Source ?? MainMapChoice;
        set
        {
            var src = value == MainMapChoice || string.IsNullOrEmpty(value) ? null : value;
            ChangeGlow(g => g.Source = src, g => g.Source != src);
            OnGlowStackChanged();
        }
    }

    public int GlowRadius { get => SelGlow?.Radius ?? 5; set => ChangeGlow(g => g.Radius = Math.Clamp(value, 1, 60), g => g.Radius != value); }
    public int GlowTolerance { get => SelGlow?.Tolerance ?? 10; set => ChangeGlow(g => g.Tolerance = Math.Clamp(value, 0, 100), g => g.Tolerance != value); }
    public int GlowStrength { get => SelGlow?.Strength ?? 100; set => ChangeGlow(g => g.Strength = Math.Clamp(value, 10, 400), g => g.Strength != value); }
    public bool GlowLandOnly { get => SelGlow?.LandOnly ?? false; set => ChangeGlow(g => g.LandOnly = value, g => g.LandOnly != value); }

    /// <summary>One settings change: one undo step (quick changes in a row merge into one), then the glow is redrawn.</summary>
    private void ChangeGlow(Action<GlowSettings> change, Func<GlowSettings, bool>? differs = null)
    {
        if (SelectedLayer is not { IsGlow: true } node || SelGlow is not { } g) return;
        if (differs != null && !differs(g)) return;
        var before = g.Clone();
        change(g);
        if (Document.History.Last is GlowCommand last && last.Node == node && DateTime.UtcNow - last.At < TimeSpan.FromSeconds(2))
        {
            last.After = g.Clone();
            last.At = DateTime.UtcNow;
        }
        else Document.History.Push(new GlowCommand(node, before, g.Clone(), s => { node.Glow = s.Clone(); GlowSettingsChanged(); }));
        GlowSettingsChanged();
    }

    private void GlowSettingsChanged()
    {
        OnGlowStackChanged();
        _glowAll = true;
        ScheduleGlow();
        SyncGlowPanel();
    }


    private bool _pickForGlow;

    /// <summary>Glow "+": the next colour clicked on the map becomes a colour the glow comes from.</summary>
    [RelayCommand]
    private void AddGlowColor()
    {
        if (SelGlow == null) return;
        _pickForLock = false;
        SelectToolByKey("K");
        _pickForGlow = true;
        StatusMessage = "Click a border or coastline colour on the map: the glow will come from it too (Esc to cancel)";
    }

    public void AddGlowColorValue(Color c)
    {
        var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if (SelGlow is not { } g) return;
        if (g.Colors.Contains(hex, StringComparer.OrdinalIgnoreCase)) { StatusMessage = "The glow already comes from that colour"; return; }
        ChangeGlow(s => s.Colors.Add(hex));
        StatusMessage = $"The glow now also comes from {hex}";
    }

    public void RemoveGlowColor(SwatchItem item)
    {
        var hex = $"#{item.Color.R:X2}{item.Color.G:X2}{item.Color.B:X2}";
        ChangeGlow(s => s.Colors.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase)));
        StatusMessage = $"The glow no longer comes from {hex}";
    }

    private sealed class GlowCommand(LayerNode node, GlowSettings before, GlowSettings after, Action<GlowSettings> set) : IUndoCommand
    {
        public LayerNode Node { get; } = node;
        public GlowSettings After { get; set; } = after;
        public DateTime At { get; set; } = DateTime.UtcNow;
        public string Name => "Glow Settings";
        public void Undo() => set(before);
        public void Redo() => set(After);
    }
}
