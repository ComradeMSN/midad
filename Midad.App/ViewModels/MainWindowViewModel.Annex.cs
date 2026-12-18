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

    private bool _annexStroke;

    public bool ShowAnnexOption => SelectedTool.Kind is ToolKind.Bucket or ToolKind.Brush;
    public bool ShowAnnexOptions => ShowAnnexOption && PatternIndex == 2;

    /// <summary>Why the colours cannot annex, or null when they can.</summary>
    private string? AnnexColorProblem(bool brush)
    {
        var nation = Annex.Argb(ToSk(SecondaryColor));
        if (Annex.BadNation(nation))
            return "Annex: put the winning country's colour in Secondary (it is a border, sea or see-through colour now). Right-click with the Color Picker (K) to pick it";
        if (brush && Annex.Argb(ToSk(PrimaryColor)) == nation)
            return "Annex: Primary is the new border's colour, so it must differ from the winning country's colour (Secondary)";
        return null;
    }

    /// <summary>Annex brush, stroke ended: the land the new border cuts off next to the nation joins it (same undo step).</summary>
    private string FinishAnnexStroke(Stroke stroke, TileEditSession session)
    {
        var buffer = session.Buffer;
        var line = stroke.PaintedMask();
        if (line.IsEmpty) return "Nothing drawn (the new border is only drawn over other countries' land)";
        // An end that stops just short of a border, the winner or the map's edge is carried on to it,
        // so a small gap never leaves the land uncut.
        var nation = Annex.Argb(ToSk(SecondaryColor));
        var border = Annex.Argb(ToSk(PrimaryColor));
        var size = stroke.Settings.Size;
        var reach = Math.Max(12, size * 3);
        var extended = 0;
        foreach (var (ex, ey) in new[] { (stroke.StartX, stroke.StartY), (stroke.LastX, stroke.LastY) })
        {
            if (Annex.Anchor(buffer, line, ex, ey, reach, nation, border) is not { } a || a.dist <= size / 2.0 + 1.5) continue;
            var bridge = new Stroke(buffer, stroke.Settings, session, ex, ey);
            bridge.LineTo(a.x + 0.5, a.y + 0.5);
            line = SelectionMask.Combine(line, bridge.PaintedMask(), SelectionMode.Add);
            extended++;
        }
        var (annexed, gone) = Annex.FinishBrush(buffer, line, ToSk(SecondaryColor), ToSk(PrimaryColor), AnnexDissolve, session, Tolerance, Clip);
        var joined = extended > 0 ? $" (the border's {(extended == 2 ? "ends were" : "end was")} carried on to the nearest border)" : "";
        if (annexed == 0)
            return "New border drawn" + joined + ". Nothing was cut off next to the Secondary colour: start and end the border in that country, or on other borders";
        return $"Annexed {annexed:N0} px" + (AnnexDissolve && gone > 0 ? $", old border dissolved ({gone:N0} px)" : "") + joined;
    }

    partial void OnAnnexDissolveChanged(bool value) { if (_live is { Tool: ToolKind.Bucket } && PatternIndex == 2) RequestLiveUpdate(); }

    private async Task RunAnnexBucket(LiveFill live, bool global, double tol, int gap, bool lockB, int px, int py, SelectionMask? clip)
    {
        var nation = ToSk(SecondaryColor);
        var border = Annex.Argb(ToSk(PrimaryColor));
        var dissolve = AnnexDissolve;
        var layer = live.Layer;
        if (AnnexColorProblem(brush: false) is { } problem) { AfterEdit(problem); return; }
        if (Annex.BadStart(layer, px, py, border)) { AfterEdit("Annex: click inside the country being annexed (not on a border or the sea)"); return; }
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
