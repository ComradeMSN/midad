using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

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

    /// <summary>The annex colours for a click (per the user, like painting: left = Primary, right = Secondary).
    /// Bucket: the clicked button's colour is the winning country, the other is the border colour.
    /// Brush: the clicked button's colour is the new border, the other is the winning country.</summary>
    private (Color nation, Color border) AnnexColors(bool brush, bool secondary)
    {
        var clicked = secondary ? SecondaryColor : PrimaryColor;
        var other = secondary ? PrimaryColor : SecondaryColor;
        return brush ? (other, clicked) : (clicked, other);
    }

    private bool _annexSecondary;

    /// <summary>Why the colours cannot annex, or null when they can.</summary>
    private string? AnnexColorProblem(bool brush, bool secondary)
    {
        var (n, b) = AnnexColors(brush, secondary);
        var nation = Annex.Argb(ToSk(n));
        string Slot(bool sec) => sec ? "Secondary" : "Primary";
        // the winner's colour is in Secondary for a left-click brush or a right-click bucket
        var nationSlot = Slot(brush ? !secondary : secondary);
        var button = secondary ? "right" : "left";
        if (Annex.BadNation(nation))
            return $"Annex ({button} click): the winning country's colour goes in {nationSlot} (it is a border, sea or see-through colour now). Pick it with the Color Picker (K)";
        if (brush && Annex.Argb(ToSk(b)) == nation)
            return $"Annex ({button} click): the new border's colour ({Slot(secondary)}) must differ from the winning country's colour ({nationSlot})";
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
        var (nationColor, borderColor) = AnnexColors(brush: true, _annexSecondary);
        var nation = Annex.Argb(ToSk(nationColor));
        var border = Annex.Argb(ToSk(borderColor));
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
        var (annexed, gone) = Annex.FinishBrush(buffer, line, ToSk(nationColor), ToSk(borderColor), AnnexDissolve, session, Tolerance, Clip);
        var joined = extended > 0 ? $" (the border's {(extended == 2 ? "ends were" : "end was")} carried on to the nearest border)" : "";
        if (annexed == 0)
            return "New border drawn" + joined + ". Nothing was cut off next to the winning country: start and end the border in that country, or on other borders";
        return $"Annexed {annexed:N0} px" + (AnnexDissolve && gone > 0 ? $", old border dissolved ({gone:N0} px)" : "") + joined;
    }

    partial void OnAnnexDissolveChanged(bool value) { if (_live is { Tool: ToolKind.Bucket } && PatternIndex == 2) RequestLiveUpdate(); }

    private async Task RunAnnexBucket(LiveFill live, bool global, double tol, int gap, bool lockB, int px, int py, SelectionMask? clip)
    {
        var (nationColor, borderColor) = AnnexColors(brush: false, live.Secondary);
        var nation = ToSk(nationColor);
        var border = Annex.Argb(ToSk(borderColor));
        var dissolve = AnnexDissolve;
        var layer = live.Layer;
        if (AnnexColorProblem(brush: false, live.Secondary) is { } problem) { AfterEdit(problem); return; }
        if (Annex.BadStart(layer, px, py, border)) { AfterEdit("Annex: click inside the country being annexed (not on a border or the sea)"); return; }
        StatusMessage = "Annexing...";
        var sw = Stopwatch.StartNew();
        var loser = Annex.PixelAt(layer, px, py);
        // the loser's flags in this layer's era: by their remembered colour, or the colour under them now
        var node = Document.AllNodes().FirstOrDefault(n => n.Pixels == layer);
        var era = node != null ? EraOf(node) : null;
        var loserFlags = new List<(LayerNode layer, PlacedFlag flag)>();
        foreach (var fl in (era != null ? Document.AllNodes().Where(n => EraOf(n) == era) : GlobalLayers).Where(n => n.PlacedFlags != null && n.Pixels != null))
            foreach (var f in fl.PlacedFlags!)
            {
                var c = f.Color is { } k ? Annex.Argb(k)
                    : Annex.PixelAt(layer, Math.Clamp(f.Rect.MidX, 0, DocWidth - 1), Math.Clamp(f.Rect.MidY, 0, DocHeight - 1));
                if (Annex.SameNation(c, loser)) loserFlags.Add((fl, f));
            }
        var (session, dissolved, gone) = await Task.Run(() =>
        {
            var region = FloodFill.Find(layer, px, py, tol, !global, gap, lockB);
            if (clip != null) region = SelectionMask.Combine(clip, region, SelectionMode.Intersect);
            if (region.IsEmpty) return ((TileEditSession?)null, 0L, false);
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
            return (sess, count, loserFlags.Count > 0 && !Annex.ColorLeft(layer, loser));
        });
        if (live.Cancelled) { session?.Commit("Annex")?.Undo(); AfterEdit("Annex cancelled"); return; }
        if (session == null) { AfterEdit("Nothing to annex there"); return; }
        var fill = session.Commit("Annex");
        if (fill == null) { AfterEdit("Nothing changed"); return; }
        // per the user: a country annexed whole is gone, so its flag goes too (same undo step)
        var parts = new List<IUndoCommand> { fill };
        var hidden = new List<string>();
        if (gone)
            foreach (var group in loserFlags.GroupBy(f => f.layer))
            {
                var fl = group.Key;
                var before = fl.PlacedFlags!.ToList();
                var after = before.Where(f => !group.Any(g => g.flag == f)).ToList();
                var cmd = new FlagListCommand("Remove Flag", fl.PlacedFlags!, fl.Pixels!, before, after, () => CurrentFlagLook, FlagListChanged);
                cmd.Redo();
                parts.Add(cmd);
                hidden.AddRange(group.Select(g => IsArabic && g.flag.NameAr != "" ? g.flag.NameAr : g.flag.NameEn));
            }
        live.Cmd = parts.Count == 1 ? fill : new CompositeCommand("Annex", parts);
        Document.History.Push(live.Cmd);
        AfterEdit("Annex");
        if (_live != live) return;
        StatusMessage = $"Annexed into #{nation.Red:X2}{nation.Green:X2}{nation.Blue:X2}"
            + (dissolve ? (dissolved > 0 ? $", old border dissolved ({dissolved:N0} px)" : ", no old border found next to that colour") : "")
            + (hidden.Count > 0 ? $", {string.Join(", ", hidden.Where(h => h != ""))} flag removed (the country is gone)" : "")
            + $" in {sw.ElapsedMilliseconds} ms. Change the colours or options to adjust it, Enter or click elsewhere to finish";
    }
}
