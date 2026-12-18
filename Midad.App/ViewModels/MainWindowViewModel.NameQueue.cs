using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// "Name countries" (per the user): every unlabelled country of the active era is queued, biggest first. Each one in
/// turn is selected, the view glides to it, and a label fitted to it waits for its name (filled in when a flag stands on
/// it). Type the name (Tab for Arabic), Enter: the label stays, the country's big exclaves get the same name, and the
/// next country comes. Enter with no name skips; Esc (or another tool) stops.
/// </summary>
public partial class MainWindowViewModel
{
    private sealed record NameItem(SKColor Color, PieceGroup Main, List<PieceGroup> Others, Func<int, int, bool> OtherLand);

    private List<NameItem>? _nameQueue;
    private int _nameIndex;
    private int _namedCount;

    [ObservableProperty] private bool _isNaming;
    [ObservableProperty] private string _namingText = "";
    /// <summary>"Full bar" while naming: every Text option shown (off: only the name boxes, Skip and Stop).</summary>
    [ObservableProperty] private bool _namingFullBar;

    /// <summary>Naming with the short bar (per the user: no scrolling through options to reach the name boxes).</summary>
    public bool NamingMinimal => IsNaming && !NamingFullBar;
    public bool ShowLabelExtras => !NamingMinimal;

    partial void OnIsNamingChanged(bool value) => NamingBarChanged();
    partial void OnNamingFullBarChanged(bool value) => NamingBarChanged();

    private void NamingBarChanged()
    {
        OnPropertyChanged(nameof(NamingMinimal));
        OnPropertyChanged(nameof(ShowLabelExtras));
        foreach (var name in AllOptionNames) OnPropertyChanged("Show" + name);
    }

    /// <summary>The view should glide to show this map area (the window animates it).</summary>
    public event Action<SKRect>? FlyToRequested;

    [RelayCommand]
    private async Task NameCountries()
    {
        if (IsBusy) return;
        if (IsNaming) StopNaming();
        var era = ActiveEra;
        var anchor = era ?? GlobalLayers.FirstOrDefault();
        if (anchor == null) { StatusMessage = "Nothing to name: the map has no layers"; return; }
        var src = NationSources(anchor);
        if (src.Length == 0) { StatusMessage = "Name countries: the era has no shown map layer"; return; }
        var labelled = LabelLayersIn(era).SelectMany(n => n.Labels!).ToList();
        var style = StyleOf(LabelGroup.States);
        var width = LabelRender.TextWidth("COUNTRY", style);
        var opts = FitOptionsFor(style);
        var share = ExclaveShare / 100.0;
        int w = DocWidth, h = DocHeight; var bg = Document.Background;
        var notCountries = (Document.Settings.NotCountries ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IsBusy = true;
        StatusMessage = "Finding the countries...";
        List<NameItem> queue;
        try
        {
            queue = await Task.Run(() =>
            {
                var colours = LandColours(src, w, h, bg).Where(c => !notCountries.Contains(Hex(c))).ToList();
                var masks = StateLabels.ColorMasks(src, w, h, bg, colours);
                var land = Classify(masks, colours, share, w, h, out var pieceLists, out var partLists, out var notLand);
                var items = new List<NameItem>();
                for (var i = 0; i < colours.Count; i++)
                {
                    var key = Hex(colours[i]);
                    var pieces = pieceLists[i];
                    if (pieces.Count == 0 || notLand[i]) continue;
                    var mask = masks[i];
                    bool Other(int x, int y) => land.Get(x, y) && !mask.Get(x, y);
                    var groups = StateLabels.JoinAcrossWater(pieces, Other, partLists[i]);
                    var main = groups[0];
                    // already named: a label of this colour, or any label sitting on its land
                    if (labelled.Any(l => l.Nation == key || main.Region.Contains((int)l.Anchor.X, (int)l.Anchor.Y))) continue;
                    if (StateLabels.Fit(main.Region, width, (float)style.Size, main.Options(opts, Other)) == null) continue; // too small for a label
                    items.Add(new NameItem(colours[i], main, groups.Skip(1).ToList(), Other));
                }
                return items.OrderByDescending(x => x.Main.Region.Area).ToList();
            });
        }
        finally { IsBusy = false; }
        if (queue.Count == 0) { StatusMessage = "Every country big enough for a label is named already"; return; }
        _nameQueue = queue;
        _nameIndex = 0;
        _namedCount = 0;
        IsNaming = true;
        if (SelectedTool.Kind != ToolKind.Text) SelectToolByKey("T");
        ShowNameItem();
    }

    /// <summary>The land colours of the map (borders, sea and see-through left out), commonest first.</summary>
    private static List<SKColor> LandColours(RenderLayer[] src, int w, int h, SKColor bg)
    {
        const int T = TileBuffer.TileSize;
        var step = Math.Max(1, (int)Math.Sqrt((double)w * h / 4_000_000));
        var counts = new Dictionary<uint, int>();
        using var bmp = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        for (var ty = 0; ty < (h + T - 1) / T; ty++)
        for (var tx = 0; tx < (w + T - 1) / T; tx++)
        {
            if (bg.Alpha == 0 && !src.Any(l => l.Buffer.HasTile(tx, ty))) continue;
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(bg);
                CanvasDocument.CompositeTile(c, src, tx, ty, SKRect.Create(0, 0, T, T), new SKSamplingOptions(SKFilterMode.Nearest));
            }
            for (var y = 0; y < Math.Min(T, h - ty * T); y += step)
            for (var x = 0; x < Math.Min(T, w - tx * T); x += step)
            {
                var p = bmp.GetPixel(x, y);
                if (NationColor.Ignored(p, bg)) continue;
                var k = (uint)p;
                counts[k] = counts.TryGetValue(k, out var n) ? n + 1 : 1;
            }
        }
        // a colour needs about 400 px of land to be a country worth a label
        var min = Math.Max(1, 400 / (step * step));
        return counts.Where(kv => kv.Value >= min).OrderByDescending(kv => kv.Value).Take(600)
            .Select(kv => { var c = new SKColor(kv.Key); return new SKColor(c.Red, c.Green, c.Blue); }).ToList();
    }

    /// <summary>
    /// Sorts the colours: each one's significant pieces, and whether it is no country at all (per the user: lines,
    /// rivers and coloured borders are thin; lakes are many blue pieces inside other countries). Returns the countries'
    /// land in one mask: what a label may never cross (lines and lakes may be crossed).
    /// </summary>
    private static SelectionMask Classify(SelectionMask[] masks, IReadOnlyList<SKColor> colours, double share, int w, int h,
        out List<Region>[] pieces, out List<Region>[] parts, out bool[] notLand)
    {
        var all = LandOf(masks, w, h);
        pieces = new List<Region>[colours.Count];
        parts = new List<Region>[colours.Count];
        notLand = new bool[colours.Count];
        var countries = new List<SelectionMask>();
        for (var i = 0; i < colours.Count; i++)
        {
            parts[i] = StateLabels.Components(masks[i], StateLabels.DefaultBridge);
            pieces[i] = StateLabels.Significant(parts[i], share);
            notLand[i] = pieces[i].Count == 0 || pieces[i][0].Thickness < 6 || IsLakeColour(colours[i], parts[i], all, masks[i], w, h);
            if (!notLand[i]) countries.Add(masks[i]);
        }
        return LandOf(countries.ToArray(), w, h);
    }

    /// <summary>Every land colour's pixels in one mask.</summary>
    private static SelectionMask LandOf(SelectionMask[] masks, int w, int h)
    {
        var land = new SelectionMask(w, h);
        foreach (var m in masks) land = SelectionMask.Combine(land, m, SelectionMode.Add);
        return land;
    }

    /// <summary>
    /// Lakes (per the user: water is not a country): a blue colour in several pieces that mostly sit inside other
    /// countries' land. Islands of a blue country sit in the sea, so they never count.
    /// </summary>
    private static bool IsLakeColour(SKColor c, List<Region> pieces, SelectionMask land, SelectionMask self, int w, int h)
    {
        c.ToHsl(out var hue, out var sat, out _);
        if (hue < 170 || hue > 250 || sat < 8) return false;
        var big = pieces.Where(p => p.Area >= 40).Take(40).ToList();
        if (big.Count < 3) return false;
        int landSides = 0, total = 0;
        foreach (var p in big)
        {
            // look out from each piece's left and right ends, a few rows apart, past any coastline
            for (var k = 0; k < p.Runs.Count; k += Math.Max(1, p.Runs.Count / 8))
            {
                var (y, x0, x1) = p.Runs[k];
                foreach (var (sx, dx) in new[] { (x0 - 1, -1), (x1, 1) })
                {
                    total++;
                    for (var d = 0; d < 12; d++)
                    {
                        var x = sx + dx * d;
                        if (x < 0 || x >= w) break;
                        if (land.Get(x, y)) { if (!self.Get(x, y)) landSides++; break; }
                    }
                }
            }
        }
        return total > 0 && landSides >= total * 0.6;
    }

    private static SelectionMask MaskOf(Region r, int w, int h)
    {
        var m = new SelectionMask(w, h);
        foreach (var (y, x0, x1) in r.Runs) m.SetSpan(x0, x1 - 1, y);
        return m;
    }

    /// <summary>Selects the current country, glides to it and starts its fitted label.</summary>
    private void ShowNameItem()
    {
        if (_nameQueue is not { } q || _nameIndex >= q.Count) { FinishNaming(); return; }
        var item = q[_nameIndex];
        ApplySelection(MaskOf(item.Main.Region, DocWidth, DocHeight));
        var b = item.Main.Region.Box;
        FlyToRequested?.Invoke(new SKRect(b.Left, b.Top, b.Right, b.Bottom));
        // a point of the country: the middle of its middle row
        var run = item.Main.Region.Runs[item.Main.Region.Runs.Count / 2];
        var st = StyleOf(LabelGroup.States);
        _queueFit = (item.Main.Region, item.Main.Options(FitOptionsFor(st), item.OtherLand));
        try { NewLabel((run.X0 + run.X1) / 2.0, run.Y + 0.5); }
        finally { _queueFit = null; }
        if (SelectedLabel is { } l) l.Nation ??= Hex(item.Color);
        NamingText = $"Country {_nameIndex + 1} of {q.Count}";
        StatusMessage = SelectedLabel is { } named && named.TextFor(IsArabic).Length > 0
            ? $"{NamingText}: named {named.TextFor(IsArabic)} from its flag. Enter: next. Type to rename. Esc: stop"
            : $"{NamingText}: type its name (Tab for Arabic), Enter: next. Enter with no name: skip. Esc: stop";
    }

    /// <summary>Enter while naming: keeps the label (and names the exclaves), then the next country.</summary>
    private bool NameEnter()
    {
        if (!IsNaming || _nameQueue is not { } q || _nameIndex >= q.Count) return false;
        var item = q[_nameIndex];
        if (SelectedLabel is { } l && _labelNode is { Labels: { } list } node && (l.TextEn.Trim().Length > 0 || l.TextAr.Trim().Length > 0))
        {
            var nation = l.Nation ?? Hex(item.Color);
            _namedCount++;
            // the exclaves get the same name, one undo step
            if (item.Others.Count > 0)
            {
                var before = LabelsCommand.Snapshot(list);
                var s = StyleOf(LabelGroup.States);
                var opts = FitOptionsFor(s);
                var width = NameWidth(l.TextEn, l.TextAr, s);
                var obstacles = FlagLayersIn(EraOf(node)).SelectMany(n => n.PlacedFlags!).Select(f => FlagRender.Bounds(f, CurrentFlagLook)).ToList();
                var added = 0;
                foreach (var p in item.Others)
                {
                    if (StateLabels.Fit(p.Region, width, (float)s.Size, p.Options(opts, item.OtherLand), obstacles) is not { } fit) continue;
                    var c = fit.Curve;
                    list.Add(new MapLabel
                    {
                        TextEn = l.TextEn, TextAr = l.TextAr, Group = LabelGroup.States, Curve = c, X = (c[0] + c[4]) / 2, Y = (c[1] + c[5]) / 2,
                        Scale = fit.Scale, Nation = nation,
                    });
                    added++;
                }
                if (added > 0)
                {
                    Document.History.Push(new LabelsCommand("Label Exclaves", list, before, LabelsCommand.Snapshot(list), () => LabelsUndone(node)));
                    RenderLabels(node);
                }
            }
        }
        DeselectLabel(); // an empty label is dropped (skipped)
        _nameIndex++;
        ShowNameItem();
        return true;
    }

    [RelayCommand]
    private void NamingSkip()
    {
        if (!IsNaming) return;
        if (_labelIsNew && SelectedLabel is { } l) { l.TextEn = l.TextAr = ""; DropEmptyNewLabel(); }
        else if (SelectedLabel != null) DeleteSelectedLabel(); // named from a flag: taken off again
        DeselectLabel();
        _nameIndex++;
        ShowNameItem();
    }

    /// <summary>
    /// "Not a country" while naming: the colour is a lake, river or line. It is remembered with the map and never
    /// queued again; on to the next country.
    /// </summary>
    [RelayCommand]
    private void NotACountry()
    {
        if (!IsNaming || _nameQueue is not { } q || _nameIndex >= q.Count) return;
        var key = Hex(q[_nameIndex].Color);
        var list = Document.Settings.NotCountries ??= [];
        if (!list.Contains(key, StringComparer.OrdinalIgnoreCase)) list.Add(key);
        // the same colour may come again further on (its other pieces): drop those too
        for (var i = q.Count - 1; i > _nameIndex; i--) if (Hex(q[i].Color) == key) q.RemoveAt(i);
        NamingSkip();
    }

    [RelayCommand]
    public void StopNaming()
    {
        if (!IsNaming) return;
        IsNaming = false;
        _nameQueue = null;
        DeselectLabel();
        ApplySelection(null);
        StatusMessage = $"Named {_namedCount} countr{(_namedCount == 1 ? "y" : "ies")}";
        RefreshNations();
    }

    private void FinishNaming()
    {
        var n = _namedCount;
        StopNaming();
        StatusMessage = $"All countries done: named {n}";
    }
}
