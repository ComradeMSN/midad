using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// HOI4-style state labels (Phase 4). Two ways, per the user:
/// <list type="bullet">
/// <item>Smart: "Label nations" (Nations tab, Layers menu, Ctrl+Shift+L) names every nation of the active era from its
/// flags: each flag knows its territory colour, so all land of that colour is found, split into its pieces, and the
/// largest piece plus every piece at least <see cref="ExclaveShare"/> % of it gets a curved label with the flag's
/// names (ENG and AR). Two nations of one colour: each piece goes to the flag on it, else the nearest. One undo step.
/// Labelling again replaces only the labels not touched by hand; a piece holding a hand-edited label is left alone.</item>
/// <item>By hand: select land (Magic Wand, Lasso; exclaves too), Text tool, click inside: the new label is fitted to
/// that piece (and refitted while its name is typed); a flag on that land fills in the name. The "Fit" button fits the
/// selected label to the selection, or to the land of its colour under it.</item>
/// </list>
/// Labels made this way are ordinary curved labels (drag, bend, rename, delete with the Text tool), remembering their
/// nation's colour (<see cref="MapLabel.Nation"/>).
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Exclaves (and islands) get their own label when at least this % of the nation's largest piece.</summary>
    public double ExclaveShare
    {
        get => Document.Settings.ExclavePct ?? 15;
        set
        {
            var v = Math.Clamp(Math.Round(value), 1, 100);
            if (v == ExclaveShare) return;
            Document.Settings.ExclavePct = v;
            OnPropertyChanged();
        }
    }

    public static LayerNode? EraOfNode(LayerNode n) => EraOf(n);

    private static string Hex(SKColor c) => $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";

    /// <summary>Flags layers of an era (the Global Stack's when <paramref name="era"/> is null).</summary>
    private IEnumerable<LayerNode> FlagLayersIn(LayerNode? era) =>
        (era != null ? Document.AllNodes().Where(n => EraOf(n) == era) : GlobalLayers.AsEnumerable())
        .Where(n => n.PlacedFlags != null && n.Pixels != null);

    private IEnumerable<LayerNode> LabelLayersIn(LayerNode? era) =>
        (era != null ? Document.AllNodes().Where(n => EraOf(n) == era) : GlobalLayers.AsEnumerable())
        .Where(n => n.Labels != null && n.Pixels != null);

    /// <summary>Labels of a nation (by its colour) in an era.</summary>
    public int NationLabelCount(LayerNode? era, SKColor color)
    {
        var key = Hex(color);
        return LabelLayersIn(era).Sum(n => n.Labels!.Count(l => l.Nation == key));
    }

    /// <summary>The era's Labels layer (the one at the top of the era); made, not yet in the tree, when there is none.</summary>
    private (LayerNode Node, bool Made) LabelsLayerOf(LayerNode? era)
    {
        var where = era?.Children ?? GlobalLayers;
        if (where.FirstOrDefault(n => n.Labels != null) is { } found) return (found, false);
        return (new LayerNode("Labels", LayerRole.Labels, Colors.Transparent, era) { Pixels = Document.NewBuffer(), Labels = [] }, true);
    }

    private sealed record NationJob(string Key, SKColor Color, string En, string Ar, List<PlacedFlag> Flags, float Width);

    private FitOptions FitOptionsFor(LabelStyle s) => new() { MinFontPx = Math.Max(6, Math.Min(12, s.Size * 0.3)) };

    /// <summary>Text width of a nation's names at 100% of the group size (the wider of ENG and AR: they share one curve).</summary>
    private static float NameWidth(string en, string ar, LabelStyle s) => Math.Max(LabelRender.TextWidth(en, s), LabelRender.TextWidth(ar, s));

    [RelayCommand]
    private Task LabelNations() => LabelNationsIn(ActiveEra, null);

    /// <summary>Flag menu / Nations list: label this flag's nation only.</summary>
    public Task LabelNation(FlagRef r) => LabelNationsIn(EraOf(r.Node), r.Flag);

    /// <summary>
    /// Labels the nations of <paramref name="era"/> (only <paramref name="only"/>'s nation when given): see the class
    /// summary. Runs in the background; one undo step.
    /// </summary>
    private async Task LabelNationsIn(LayerNode? era, PlacedFlag? only)
    {
        if (IsBusy) return;
        var flagLayers = FlagLayersIn(era).ToList();
        var refs = flagLayers.SelectMany(n => n.PlacedFlags!.Select(f => new FlagRef(n, f))).ToList();
        if (refs.Count == 0)
        {
            StatusMessage = era != null ? $"No flags placed in {era.Name}: place a flag on each country (Flag tool, G), then Label nations"
                : "No flags placed: place a flag on each country (Flag tool, G), then Label nations";
            return;
        }
        // flags without a territory colour yet read it now
        foreach (var r in refs.Where(r => r.Flag.Color == null)) LearnNationColor(r);
        var style = StyleOf(LabelGroup.States);
        var jobs = new List<NationJob>();
        var noColour = new List<string>();
        foreach (var r in refs)
        {
            var f = r.Flag;
            var title = FlagTitle(f);
            if (f.Color is not { } c) { noColour.Add(title); continue; }
            var key = Hex(c);
            var en = f.NameEn.Trim(); var ar = f.NameAr.Trim();
            if (en.Length == 0 && ar.Length == 0) en = r.Node.Name;
            var same = jobs.FirstOrDefault(j => j.Key == key && j.En == en && j.Ar == ar);
            if (same != null) { same.Flags.Add(f); continue; }
            jobs.Add(new NationJob(key, c, en, ar, [f], NameWidth(en, ar, style)));
        }
        var wanted = only?.Color is { } oc ? jobs.Where(j => j.Flags.Contains(only)).ToList() : jobs;
        if (only != null && wanted.Count == 0) { StatusMessage = $"{FlagTitle(only)}: no territory colour found under this flag"; return; }

        var (labelsNode, made) = LabelsLayerOf(era);
        if (labelsNode.IsLocked) { StatusMessage = $"Layer \"{labelsNode.Name}\" is locked"; return; }
        var list = labelsNode.Labels!;
        var wantedKeys = wanted.Select(j => j.Key).ToHashSet();
        // labels touched by hand stay, and their piece of land is left alone
        var kept = LabelLayersIn(era).SelectMany(n => n.Labels!).Where(l => l.Nation != null && wantedKeys.Contains(l.Nation) && !l.Auto).ToList();
        var sources = NationSources(flagLayers[0]);
        var look = CurrentFlagLook;
        var obstacles = refs.Select(r => FlagRender.Bounds(r.Flag, look)).ToList();
        var colours = jobs.Select(j => j.Color).Distinct().ToList();
        var wantedColours = wanted.Select(j => j.Color).Distinct().ToList();
        var share = ExclaveShare / 100.0;
        var opts = FitOptionsFor(style);
        int w = DocWidth, h = DocHeight;
        var bg = Document.Background;
        var size100 = (float)style.Size;

        IsBusy = true;
        StatusMessage = only != null ? $"Finding {FlagTitle(only)}'s land..." : $"Finding the land of {wanted.Count} nations...";
        var sw = Stopwatch.StartNew();
        List<(NationJob Job, LabelFit Fit)> fits;
        List<string> tooSmall, noLand;
        int keptPieces;
        try
        {
            (fits, tooSmall, noLand, keptPieces) = await Task.Run(() =>
            {
                var res = new List<(NationJob, LabelFit)>();
                var small = new List<string>();
                var none = new List<string>();
                var keptN = 0;
                // every land colour (countries without flags too): a label may cross water, never a neighbour
                var allColours = wantedColours.Concat(LandColours(sources, w, h, bg).Where(c => !wantedColours.Contains(c))).ToList();
                var masks = StateLabels.ColorMasks(sources, w, h, bg, allColours);
                var land = Classify(masks, allColours, share, w, h, out _, out _, out _);
                for (var ci = 0; ci < wantedColours.Count; ci++)
                {
                    var colour = wantedColours[ci];
                    var self = masks[ci];
                    bool Other(int x, int y) => land.Get(x, y) && !self.Get(x, y);
                    var pieces = StateLabels.Components(masks[ci], StateLabels.DefaultBridge);
                    var nations = jobs.Where(j => j.Color == colour).ToList();
                    // each piece belongs to the nation whose flag stands on it, else to the nearest flag
                    var owned = nations.ToDictionary(n => n, _ => new List<Region>());
                    foreach (var p in pieces)
                    {
                        NationJob? owner = null; var best = double.MaxValue;
                        foreach (var n in nations)
                            foreach (var f in n.Flags)
                            {
                                double fx = f.Rect.MidX, fy = f.Rect.MidY;
                                if (p.Contains((int)fx, (int)fy)) { owner = n; best = -1; break; }
                                if (nations.Count == 1) { owner = n; best = 0; continue; }
                                var d = p.DistanceSq(fx, fy);
                                if (d < best) { best = d; owner = n; }
                            }
                        if (owner != null) owned[owner].Add(p);
                    }
                    foreach (var n in nations)
                    {
                        if (!wanted.Contains(n)) continue;
                        var mine = StateLabels.Significant(owned[n], share);
                        if (mine.Count == 0) { none.Add(n.En.Length > 0 ? n.En : n.Ar); continue; }
                        var placed = 0;
                        foreach (var g in StateLabels.JoinAcrossWater(mine, Other, owned[n]))
                        {
                            var p = g.Region;
                            if (kept.Any(l => l.Nation == n.Key && p.Contains((int)l.Anchor.X, (int)l.Anchor.Y))) { keptN++; placed++; continue; }
                            var fit = StateLabels.Fit(p, n.Width, size100, g.Options(opts, Other), obstacles);
                            if (fit == null) continue;
                            res.Add((n, fit));
                            placed++;
                        }
                        if (placed == 0) small.Add(n.En.Length > 0 ? n.En : n.Ar);
                    }
                }
                return (res, small, none, keptN);
            });
        }
        finally { IsBusy = false; }

        // the old automatic labels of these nations go; the new ones come in, one undo step
        var before = LabelsCommand.Snapshot(list);
        var oldAuto = LabelLayersIn(era).Where(n => n != labelsNode)
            .Select(n => (Node: n, Before: LabelsCommand.Snapshot(n.Labels!))).ToList();
        list.RemoveAll(l => l.Auto && l.Nation != null && wantedKeys.Contains(l.Nation));
        foreach (var (job, fit) in fits)
        {
            var c = fit.Curve;
            list.Add(new MapLabel
            {
                TextEn = job.En, TextAr = job.Ar, Group = LabelGroup.States, Curve = c, X = (c[0] + c[4]) / 2, Y = (c[1] + c[5]) / 2,
                Scale = fit.Scale, Nation = job.Key, Auto = true,
            });
        }
        var steps = new List<IUndoCommand>();
        foreach (var (n, b) in oldAuto)
        {
            if (n.Labels!.RemoveAll(l => l.Auto && l.Nation != null && wantedKeys.Contains(l.Nation)) == 0) continue;
            var node = n;
            steps.Add(new LabelsCommand("Label Nations", n.Labels!, b, LabelsCommand.Snapshot(n.Labels!), () => LabelsUndone(node)));
            RenderLabels(n);
        }
        var after = LabelsCommand.Snapshot(list);
        if (fits.Count == 0 && steps.Count == 0 && SameLabels(before, after))
        {
            StatusMessage = Summary(0, 0, keptPieces, tooSmall, noLand, noColour, sw);
            return;
        }
        if (made) Insert(era?.Children ?? GlobalLayers, 0, labelsNode);
        var main = new LabelsCommand("Label Nations", list, before, after, () => LabelsUndone(labelsNode));
        if (made)
        {
            var where = era?.Children ?? GlobalLayers;
            steps.Insert(0, new LayerCommand("Add Labels Layer",
                () => { where.Remove(labelsNode); if (SelectedLayer == labelsNode) SelectedLayer = where.FirstOrDefault() ?? Document.RasterLayers().FirstOrDefault(); },
                () => Insert(where, 0, labelsNode)));
        }
        steps.Add(main);
        var name = only != null ? $"Label {FlagTitle(only)}" : "Label Nations";
        Document.History.Push(steps.Count == 1 ? new LabelsCommand(name, list, before, after, () => LabelsUndone(labelsNode)) : new CompositeCommand(name, steps));
        _labelId = null;
        RenderLabels(labelsNode);
        if (!labelsNode.IsVisible) labelsNode.IsVisible = true;
        var nationsDone = fits.Select(f => f.Job).Distinct().Count();
        AfterEdit(Summary(nationsDone, fits.Count, keptPieces, tooSmall, noLand, noColour, sw));
        RefreshNations();
    }

    private static string Summary(int nations, int labels, int kept, List<string> tooSmall, List<string> noLand, List<string> noColour, Stopwatch sw)
    {
        static string Names(List<string> l) => string.Join(", ", l.Distinct().Take(6)) + (l.Distinct().Count() > 6 ? $" and {l.Distinct().Count() - 6} more" : "");
        var parts = new List<string>
        {
            labels == 0 ? "No new labels" : $"Labelled {nations} nation{(nations == 1 ? "" : "s")} ({labels} label{(labels == 1 ? "" : "s")}) in {sw.Elapsed.TotalSeconds:F1} s",
        };
        if (kept > 0) parts.Add($"{kept} edited by hand kept");
        if (tooSmall.Count > 0) parts.Add($"too small for a label: {Names(tooSmall)}");
        if (noLand.Count > 0) parts.Add($"no land of its colour: {Names(noLand)}");
        if (noColour.Count > 0) parts.Add($"no colour under the flag: {Names(noColour)}");
        return string.Join(". ", parts);
    }

    /// <summary>Flag menu: removes every label of this flag's nation (its colour) in its era. One undo step.</summary>
    public void RemoveNationLabels(FlagRef r)
    {
        if (r.Flag.Color is not { } c) { StatusMessage = "This flag has no territory colour, so it has no labels"; return; }
        var key = Hex(c);
        var era = EraOf(r.Node);
        var steps = new List<IUndoCommand>();
        var removed = 0;
        foreach (var n in LabelLayersIn(era).ToList())
        {
            if (n.IsLocked) continue;
            var before = LabelsCommand.Snapshot(n.Labels!);
            var k = n.Labels!.RemoveAll(l => l.Nation == key);
            if (k == 0) continue;
            removed += k;
            var node = n;
            steps.Add(new LabelsCommand("Remove Labels", n.Labels!, before, LabelsCommand.Snapshot(n.Labels!), () => LabelsUndone(node)));
            RenderLabels(n);
        }
        if (removed == 0) { StatusMessage = $"{FlagTitle(r.Flag)} has no labels"; return; }
        _labelId = null;
        Document.History.Push(steps.Count == 1 ? steps[0] : new CompositeCommand("Remove Labels", steps));
        AfterEdit($"Removed {removed} label{(removed == 1 ? "" : "s")} of {FlagTitle(r.Flag)}");
        UpdateLabelOverlay();
        RefreshNations();
    }

    // ---------------- By hand: fitting a label to a piece of land ----------------

    private Region? _fitPiece;      // the piece a label being typed is fitted to (refitted as its name grows)
    private string? _fitLabelId;
    private FitOptions? _fitOptions; // the naming run's options for the piece (labels may cross water)
    private (Region Region, FitOptions Options)? _queueFit; // set by the naming run around NewLabel

    /// <summary>The piece of the selection holding (x, y), else its largest piece.</summary>
    private static Region? SelectionPiece(SelectionMask sel, double x, double y)
    {
        var pieces = StateLabels.Components(sel, StateLabels.DefaultBridge);
        if (pieces.Count == 0) return null;
        return pieces.FirstOrDefault(p => p.Contains((int)x, (int)y)) ?? pieces[0];
    }

    /// <summary>A flag of the label's era standing on the piece, else one whose colour is the piece's colour.</summary>
    private PlacedFlag? FlagOnPiece(LayerNode? era, Region piece, SKColor? colour)
    {
        var flags = FlagLayersIn(era).SelectMany(n => n.PlacedFlags!).ToList();
        return flags.FirstOrDefault(f => piece.Contains(f.Rect.MidX, f.Rect.MidY))
            ?? (colour is { } c ? flags.FirstOrDefault(f => f.Color is { } fc && Near(fc, c)) : null);
        static bool Near(SKColor a, SKColor b) => Math.Abs(a.Red - b.Red) <= 2 && Math.Abs(a.Green - b.Green) <= 2 && Math.Abs(a.Blue - b.Blue) <= 2;
    }

    /// <summary>Puts a fit on a label (its curve and size).</summary>
    private static void ApplyFit(MapLabel l, LabelFit fit)
    {
        l.Curve = fit.Curve;
        l.X = (fit.Curve[0] + fit.Curve[4]) / 2;
        l.Y = (fit.Curve[1] + fit.Curve[5]) / 2;
        l.Scale = fit.Scale;
    }

    /// <summary>Fits a label to a piece for its current text (or a typical name while it has none). False when too small.</summary>
    private bool FitLabelTo(MapLabel l, Region piece, FitOptions? options = null)
    {
        var s = StyleOf(l.Group);
        var width = NameWidth(l.TextEn, l.TextAr, s);
        if (width <= 0) width = LabelRender.TextWidth("COUNTRY", s);
        var era = _labelNode != null ? EraOf(_labelNode) : ActiveEra;
        var obstacles = FlagLayersIn(era).SelectMany(n => n.PlacedFlags!).Select(f => FlagRender.Bounds(f, CurrentFlagLook)).ToList();
        var fit = StateLabels.Fit(piece, width, (float)s.Size, options ?? FitOptionsFor(s), obstacles);
        if (fit == null) return false;
        ApplyFit(l, fit);
        return true;
    }

    /// <summary>
    /// Text tool click inside a selection: the new label is fitted to that piece of the selection and takes the name of
    /// a flag on it. Called by <see cref="NewLabel"/> right after the label is made.
    /// </summary>
    private void FitNewLabelToSelection(MapLabel l, double x, double y)
    {
        _fitPiece = null; _fitLabelId = null; _fitOptions = null;
        Region? piece;
        FitOptions? options = null;
        if (_queueFit is { } q) { piece = q.Region; options = q.Options; }
        else
        {
            if (Selection is not { IsEmpty: false } sel || !sel.Get((int)x, (int)y)) return;
            piece = SelectionPiece(sel, x, y);
        }
        if (piece == null) return;
        var era = ActiveEra;
        var src = _labelNode != null ? NationSources(_labelNode) : [];
        var colour = src.Length > 0 ? StateLabels.PixelAt(src, DocWidth, DocHeight, Document.Background, (int)x, (int)y) : (SKColor?)null;
        if (FlagOnPiece(era, piece, colour) is { } f)
        {
            l.TextEn = f.NameEn.Trim(); l.TextAr = f.NameAr.Trim();
            if (f.Color is { } fc) l.Nation = Hex(fc);
        }
        else if (colour is { Alpha: >= 200 } c && !NationColor.Ignored(c, Document.Background)) l.Nation = Hex(c);
        l.Group = LabelGroup.States;
        if (!FitLabelTo(l, piece, options)) { StatusMessage = "This piece is too small for a fitted label: the label was placed as usual"; return; }
        _fitPiece = piece; _fitLabelId = l.Id; _fitOptions = options;
    }

    /// <summary>While a fitted label's name is typed, it is refitted to its piece.</summary>
    private void RefitWhileTyping(MapLabel l)
    {
        if (_fitPiece is { } p && _fitLabelId == l.Id) FitLabelTo(l, p, _fitOptions);
    }

    /// <summary>
    /// "Fit" (Text tool bar): the selected label is fitted to the selection (the piece under it, else the largest), or,
    /// with no selection, to the piece of land of its nation's colour (else the colour under it) where it sits.
    /// </summary>
    [RelayCommand]
    private async Task FitLabel()
    {
        if (IsBusy || SelectedLabel is not { } l || _labelNode is not { } node) { StatusMessage = "Select a label with the Text tool (T) first"; return; }
        if (node.IsLocked) { StatusMessage = $"Layer \"{node.Name}\" is locked"; return; }
        var at = l.Anchor;
        Region? piece;
        string? nation = null;
        if (Selection is { IsEmpty: false } sel) piece = SelectionPiece(sel, at.X, at.Y);
        else
        {
            var src = NationSources(node);
            if (src.Length == 0) { StatusMessage = "No map layer under this label to fit it to"; return; }
            SKColor colour;
            if (l.Nation != null && SKColor.TryParse(l.Nation, out var nc)) colour = nc;
            else
            {
                colour = StateLabels.PixelAt(src, DocWidth, DocHeight, Document.Background, (int)at.X, (int)at.Y);
                if (colour.Alpha < 200 || NationColor.Ignored(colour, Document.Background))
                { StatusMessage = "Fit: the label is not on a country's land (move it onto the country, or select the land first)"; return; }
            }
            IsBusy = true;
            StatusMessage = "Finding the land under the label...";
            int w = DocWidth, h = DocHeight; var bg = Document.Background;
            try
            {
                piece = await Task.Run(() => StateLabels.PieceAt(StateLabels.Components(StateLabels.ColorMasks(src, w, h, bg, [colour])[0], StateLabels.DefaultBridge), at.X, at.Y));
            }
            finally { IsBusy = false; }
            if (piece != null) nation = Hex(colour);
        }
        if (piece == null) { StatusMessage = "Fit: no land found for this label"; return; }
        var fitted = l.Copy();
        if (!FitLabelTo(fitted, piece)) { StatusMessage = "Fit: this piece of land is too small for the label"; return; }
        EditSelectedLabel("Fit Label", x => { x.Curve = fitted.Curve; x.X = fitted.X; x.Y = fitted.Y; x.Scale = fitted.Scale; x.Nation ??= nation; });
        StatusMessage = "Label fitted to the land: drag its 3 handles to adjust";
        SyncLabelBar();
    }
}
