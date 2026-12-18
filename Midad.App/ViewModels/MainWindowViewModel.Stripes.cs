using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Occupation stripes with the Paint Bucket and the Brush (Pattern: Stripes). The flat colour goes
/// into a striped layer just above the map layer (made on first use, one undo step with the fill);
/// the bucket still finds the region on the map layer. Selecting a striped layer loads its stripe
/// settings into the bar, and changing them restyles the whole layer at once.
/// </summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private int _stripeWidth = 8;
    [ObservableProperty] private int _stripeGap = 8;
    [ObservableProperty] private int _stripeAngle = 45;
    /// <summary>0 = one colour (the paint colour), 1 = + colour 2, 2 = + colours 2 and 3.</summary>
    [ObservableProperty] private int _stripeColorsIndex;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StripeColor2Brush))] private Color _stripeColor2 = Color.Parse("#000000");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StripeColor3Brush))] private Color _stripeColor3 = Color.Parse("#FFFFFF");
    public IBrush StripeColor2Brush => new SolidColorBrush(StripeColor2);
    public IBrush StripeColor3Brush => new SolidColorBrush(StripeColor3);

    public bool ShowStripeOptions => ShowPattern && PatternIndex == 1 && SelectedTool.Kind == ToolKind.Bucket;
    public bool ShowBrushDash => ShowPattern && PatternIndex == 1 && SelectedTool.Kind == ToolKind.Brush;
    partial void OnPatternIndexChanged(int value) { OnPropertyChanged(nameof(ShowStripeOptions)); OnPropertyChanged(nameof(ShowBrushDash)); OnPropertyChanged(nameof(ShowAnnexOptions)); OnPropertyChanged(nameof(ShowAnnexBrushOptions)); }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public StripeStyle CurrentStripeStyle() => new(Math.Max(1, StripeWidth), Math.Max(0, StripeGap), StripeAngle,
        StripeColorsIndex >= 1 ? Hex(StripeColor2) : null, StripeColorsIndex >= 2 ? Hex(StripeColor3) : null);

    private bool _loadingStripes;

    /// <summary>A striped layer was selected: its settings go into the bar.</summary>
    private void LoadStripeOptions(LayerNode? n)
    {
        if (n?.Stripes is not { } s) return;
        _loadingStripes = true;
        StripeWidth = s.Width; StripeGap = s.Gap; StripeAngle = (int)Math.Round(s.Angle);
        StripeColorsIndex = s.ColorCount - 1;
        if (s.Color2 != null) StripeColor2 = Color.Parse(s.Color2);
        if (s.Color3 != null) StripeColor3 = Color.Parse(s.Color3);
        PatternIndex = 1;
        _loadingStripes = false;
    }

    partial void OnStripeWidthChanged(int value) => StripeOptionChanged();
    partial void OnStripeGapChanged(int value) => StripeOptionChanged();
    partial void OnStripeAngleChanged(int value) => StripeOptionChanged();
    partial void OnStripeColorsIndexChanged(int oldValue, int newValue)
    {
        if (!_loadingStripes)
        {
            _loadingStripes = true;
            if (oldValue < 1 && newValue >= 1) StripeColor2 = SecondaryColor;
            if (oldValue < 2 && newValue >= 2 && StripeColor3 == StripeColor2) StripeColor3 = PrimaryColor;
            _loadingStripes = false;
        }
        StripeOptionChanged();
    }
    partial void OnStripeColor2Changed(Color value) => StripeOptionChanged();
    partial void OnStripeColor3Changed(Color value) => StripeOptionChanged();

    /// <summary>Live: a selected striped layer takes the new settings right away (one undo step per change).</summary>
    private void StripeOptionChanged()
    {
        if (_loadingStripes) return;
        if (_live is { Tool: ToolKind.Bucket } && PatternIndex == 1) { RequestLiveUpdate(); return; }
        if (SelectedLayer is { Stripes: not null } n && n.Stripes != CurrentStripeStyle()) n.Stripes = CurrentStripeStyle();
    }

    // colour 2 / 3 come from the secondary colour (per the user), when added and when their chip is clicked
    [RelayCommand] private void StripeColor2FromPrimary() { StripeColor2 = SecondaryColor; if (StripeColorsIndex < 1) StripeColorsIndex = 1; }
    [RelayCommand] private void StripeColor3FromPrimary() { StripeColor3 = SecondaryColor; StripeColorsIndex = 2; }

    /// <summary>
    /// Where striped paint goes (per the user): occupation layers live in the Global Stack, each one
    /// linked to one map layer. Painting on a map layer edits its own occupation layer (made on first
    /// use); painting with the occupation layer selected edits it, finding regions on its map layer.
    /// </summary>
    private (TileBuffer Source, LayerNode Target, IUndoCommand? Created)? StripeTarget(LayerNode? reuse = null)
    {
        if (PaintNode is not { Pixels: not null } sel) return null;
        if (sel.Stripes != null || sel.Role == LayerRole.Occupation)
        {
            var map = sel.LinkId is { } id ? Document.AllNodes().FirstOrDefault(x => x.Id == id && x.Pixels != null) : null;
            return ((map ?? sel).Pixels!, sel, null);
        }
        if (OccupationOf(sel) is { } existing) return (sel.Pixels, existing, null);
        var era = EraOf(sel);
        var mainMap = era?.Children.LastOrDefault(c => c.Pixels != null && c.Role == LayerRole.EraMap);
        var name = era == null ? $"{sel.Name} occupation" : sel == mainMap ? $"{era.Name} occupation" : $"{era.Name} {sel.Name} occupation";
        var node = reuse ?? new LayerNode(name, LayerRole.Occupation, Colors.Transparent)
        {
            Pixels = Document.NewBuffer(), Stripes = CurrentStripeStyle(), LinkId = sel.Id,
        };
        var list = GlobalLayers;
        list.Insert(0, node);
        var created = new LayerCommand("Add Occupation Layer", () => list.Remove(node), () => list.Insert(0, node));
        UpdateLinkHighlights();
        return (sel.Pixels, node, created);
    }

    /// <summary>The occupation layer that belongs to this map layer, if any.</summary>
    public LayerNode? OccupationOf(LayerNode map) =>
        Document.AllNodes().FirstOrDefault(x => x.Role == LayerRole.Occupation && x.LinkId == map.Id && x.Pixels != null);

    /// <summary>The layer linked to the given one: an occupation layer's map layer, or a map layer's occupation layer.</summary>
    public LayerNode? LinkedLayer(LayerNode n) =>
        n.LinkId is { } id ? Document.AllNodes().FirstOrDefault(x => x.Id == id) : OccupationOf(n);

    /// <summary>Marks (in the panel) the layer linked to the selected one, so pairs are easy to find.</summary>
    private void UpdateLinkHighlights()
    {
        var linked = SelectedLayer is { } s ? LinkedLayer(s) : null;
        foreach (var n in Document.AllNodes()) n.IsLinkHighlight = n == linked;
    }

    /// <summary>Right-click "Go to Linked Layer": jumps between a map layer and its occupation layer.</summary>
    public void GoToLinked(LayerNode n)
    {
        if (LinkedLayer(n) is not { } other) { StatusMessage = n.Role == LayerRole.Occupation ? "This occupation layer is not linked to a map layer" : "This layer has no occupation layer yet: stripe-fill on it to make one"; return; }
        var root = Root(other);
        if (EraLayers.Contains(root)) { IsErasView = true; if (EraOf(other) is { } era && era != ActiveEra) SetActiveEra(era); }
        else IsGlobalView = true;
        for (var p = other.Parent; p != null; p = p.Parent) p.IsExpanded = true;
        SelectedLayer = other;
        StatusMessage = $"Linked layer: {other.Name}";
    }

    /// <summary>The bar's stripe settings applied to the target layer (part of the same undo step).</summary>
    private IUndoCommand? RestyleStripes(LayerNode target)
    {
        var style = CurrentStripeStyle();
        var old = target.Stripes;
        if (old == style) return null;
        IgnoreLayerChangesThisTick(); // this command restores it, not an automatic property step
        target.Stripes = style;
        return new LayerCommand("", () => target.Stripes = old, () => target.Stripes = style);
    }
}
