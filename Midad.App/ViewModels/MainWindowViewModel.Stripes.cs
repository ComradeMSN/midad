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

    public bool ShowStripeOptions => ShowPattern && PatternIndex == 1;
    partial void OnPatternIndexChanged(int value) => OnPropertyChanged(nameof(ShowStripeOptions));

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
    partial void OnStripeColorsIndexChanged(int value) => StripeOptionChanged();
    partial void OnStripeColor2Changed(Color value) => StripeOptionChanged();
    partial void OnStripeColor3Changed(Color value) => StripeOptionChanged();

    /// <summary>Live: a selected striped layer takes the new settings right away (one undo step per change).</summary>
    private void StripeOptionChanged()
    {
        if (_loadingStripes) return;
        if (_live is { Tool: ToolKind.Bucket } && PatternIndex == 1) { RequestLiveUpdate(); return; }
        if (SelectedLayer is { Stripes: not null } n && n.Stripes != CurrentStripeStyle()) n.Stripes = CurrentStripeStyle();
    }

    [RelayCommand] private void StripeColor2FromPrimary() { StripeColor2 = PrimaryColor; if (StripeColorsIndex < 1) StripeColorsIndex = 1; }
    [RelayCommand] private void StripeColor3FromPrimary() { StripeColor3 = PrimaryColor; StripeColorsIndex = 2; }

    /// <summary>
    /// Where striped paint goes: the selected striped layer, the striped layer right above the
    /// selected one, or a new one made there. Source = the layer whose regions the bucket follows.
    /// </summary>
    private (TileBuffer Source, LayerNode Target, IUndoCommand? Created)? StripeTarget(LayerNode? reuse = null)
    {
        if (SelectedLayer is not { Pixels: not null } sel) return null;
        var list = SiblingsOf(sel);
        var idx = list.IndexOf(sel);
        if (sel.Stripes != null)
        {
            var below = list.Skip(idx + 1).FirstOrDefault(n => n.Pixels != null && n.Stripes == null);
            return ((below ?? sel).Pixels!, sel, null);
        }
        if (idx > 0 && list[idx - 1] is { Stripes: not null, Pixels: not null } above) return (sel.Pixels, above, null);
        // a live fill redone with new options keeps the same layer
        var node = reuse ?? new LayerNode("Occupation Stripes", LayerRole.Occupation, Colors.Transparent, sel.Parent)
        {
            Pixels = Document.NewBuffer(), Stripes = CurrentStripeStyle(),
        };
        list.Insert(idx, node);
        var created = new LayerCommand("Add Stripes Layer", () => list.Remove(node), () => list.Insert(Math.Min(idx, list.Count), node));
        return (sel.Pixels, node, created);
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
