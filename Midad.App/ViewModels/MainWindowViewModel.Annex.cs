using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Bucket, Fill: Annex (per the user). The Secondary colour is the nation that takes the land, the Primary
/// colour is the border colour. Clicking a country (or a slice cut off with a new border drawn by the Brush)
/// fills it with the nation's colour; with Dissolve old border on, the border between it and the nation's
/// land goes too (<see cref="Annex"/>). One undo step, live like the normal bucket.
/// </summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _annexDissolve = true;

    /// <summary>Width of the new border the Annex brush draws where the taken land meets another country.</summary>
    [ObservableProperty] private int _annexBorderWidth = 3;
    private bool _annexStroke;

    public bool ShowAnnexOption => SelectedTool.Kind is ToolKind.Bucket or ToolKind.Brush;
    public bool ShowAnnexOptions => ShowAnnexOption && PatternIndex == 2;
    public bool ShowAnnexBrushOptions => SelectedTool.Kind == ToolKind.Brush && PatternIndex == 2;

    /// <summary>Annex brush, stroke ended: new border along the edge, old borders dissolved (same undo step).</summary>
    private string FinishAnnexStroke(Stroke stroke, TileEditSession session)
    {
        var painted = stroke.PaintedMask();
        if (painted.IsEmpty) return "Nothing annexed (the Annex brush only takes land)";
        var (line, gone) = Annex.FinishBrush(session.Buffer, painted, ToSk(SecondaryColor), ToSk(PrimaryColor),
            Math.Max(1, AnnexBorderWidth), AnnexDissolve, session);
        return $"Annexed {painted.CountPixels():N0} px" + (line > 0 ? $", new border {line:N0} px" : "")
            + (AnnexDissolve ? (gone > 0 ? $", old border dissolved ({gone:N0} px)" : "") : "");
    }

    partial void OnAnnexDissolveChanged(bool value) { if (_live is { Tool: ToolKind.Bucket } && PatternIndex == 2) RequestLiveUpdate(); }

    private async Task RunAnnexBucket(LiveFill live, bool global, double tol, int gap, bool lockB, int px, int py, SelectionMask? clip)
    {
        var nation = ToSk(SecondaryColor);
        var border = Annex.Argb(ToSk(PrimaryColor));
        var dissolve = AnnexDissolve;
        var layer = live.Layer;
        StatusMessage = "Annexing...";
        var sw = Stopwatch.StartNew();
        var (session, dissolved) = await Task.Run(() =>
        {
            var region = FloodFill.Find(layer, px, py, tol, !global, gap, lockB);
            if (clip != null) region = SelectionMask.Combine(clip, region, SelectionMode.Intersect);
            if (region.IsEmpty) return ((TileEditSession?)null, 0L);
            var sess = new TileEditSession(layer);
            PaintEngine.FillMask(layer, region, nation, 1, erase: false, sess);
            long count = 0;
            if (dissolve)
            {
                var old = Annex.FindOldBorder(layer, region, Annex.Argb(nation), border);
                if (clip != null) old = SelectionMask.Combine(clip, old, SelectionMode.Intersect);
                count = old.CountPixels();
                if (count > 0) PaintEngine.FillMask(layer, old, nation, 1, erase: false, sess);
            }
            return (sess, count);
        });
        if (live.Cancelled) { session?.Commit("Annex")?.Undo(); AfterEdit("Annex cancelled"); return; }
        if (session == null) { AfterEdit("Nothing to annex there"); return; }
        live.Cmd = PushEdit(session, "Annex");
        if (_live != live) return;
        StatusMessage = $"Annexed into #{nation.Red:X2}{nation.Green:X2}{nation.Blue:X2}"
            + (dissolve ? (dissolved > 0 ? $", old border dissolved ({dissolved:N0} px)" : ", no old border found next to that colour") : "")
            + $" in {sw.ElapsedMilliseconds} ms. Change the colours or options to adjust it, Enter or click elsewhere to finish";
    }
}
