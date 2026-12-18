using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>One placed flag in the Nations list: its territory colour, a mini flag and its name.</summary>
public sealed partial class NationRow : ObservableObject
{
    public NationRow(FlagRef r, string name, string era, Bitmap? thumb)
    {
        Ref = r;
        Name = name;
        Era = era;
        Thumb = thumb;
        if (r.Flag.Color is { } c)
        {
            ColorBrush = new SolidColorBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
            Hex = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
        }
    }

    public FlagRef Ref { get; }
    public string Name { get; }
    public string Era { get; }
    public Bitmap? Thumb { get; }
    public IBrush? ColorBrush { get; }
    public bool HasColor => ColorBrush != null;
    public string Hex { get; } = "";
    /// <summary>Labels of this nation (its colour) in its era.</summary>
    public int LabelCount { get; init; }
    public string Tip => $"{Name}{(Era.Length > 0 ? $"  ({Era})" : "")}\n" +
        (HasColor ? $"Territory colour {Hex}" : "No territory colour found under this flag") +
        (LabelCount > 0 ? $"\nLabels on the map: {LabelCount}" : HasColor ? "\nNo label yet: right-click, Label its land" : "") +
        "\nClick: find it on the map. Double-click: rename. Right-click: more";
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>The flags of one era in the Nations tab (folds like an era folder).</summary>
public sealed partial class NationGroup : ObservableObject
{
    public NationGroup(LayerNode? era, string title, bool active, bool expanded)
    {
        Era = era; Title = title; IsActive = active; _isExpanded = expanded;
    }

    public LayerNode? Era { get; }
    public string Title { get; }
    public bool IsActive { get; }
    public ObservableCollection<NationRow> Rows { get; } = new();
    public string CountText => Rows.Count.ToString();
    [ObservableProperty] private bool _isExpanded;
    /// <summary>Remembers the fold state per era while Midad runs.</summary>
    public Action<bool>? Folded { get; set; }
    partial void OnIsExpandedChanged(bool value) => Folded?.Invoke(value);
}

/// <summary>
/// Nations (per the user: no swatch clutter in Colors, but a place to find and edit placed flags): the third tab of the
/// layer dock, [ Eras | Global Stack | Nations ], listing every placed flag under its era (folding like the era
/// folders; "only shown layers" lists only shown eras and flags). Each placed flag keeps the colour of the territory
/// under it (<see cref="NationColor"/>, borders, sea and see-through pixels ignored, the most common colour wins), so
/// Midad knows which colour is which nation. Right-click a flag (on the map with the Flag tool, or in the list) to
/// rename it, switch its name between country / official state name / acronym, paint with its colour, or delete it.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The Nations tab is shown instead of the layer list.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PanelTab))] private bool _showNations;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNationFilter))] private string _nationFilter = "";
    public bool HasNationFilter => NationFilter.Length > 0;
    public ObservableCollection<NationGroup> NationGroups { get; } = new();
    /// <summary>Every row of every group, in list order.</summary>
    public IEnumerable<NationRow> Nations => NationGroups.SelectMany(g => g.Rows);
    [ObservableProperty] private string _nationCount = "";
    private readonly Dictionary<LayerNode, bool> _nationFolds = new();
    private bool _nationGlobalFold = true;

    /// <summary>Layer dock tab: 0 Eras, 1 Global Stack, 2 Nations.</summary>
    public int PanelTab
    {
        get => ShowNations ? 2 : IsErasView ? 0 : 1;
        set
        {
            if (value == 2) { ShowNations = true; return; }
            ShowNations = false;
            IsErasView = value == 0;
        }
    }

    /// <summary>The map view should centre on this map point (the window does it).</summary>
    public event Action<double, double>? CenterRequested;
    /// <summary>A flag was right-clicked on the map: the window opens its menu.</summary>
    public event Action<FlagRef>? FlagMenuRequested;
    /// <summary>The selected flag's name box should get the keyboard.</summary>
    public event Action? FlagNameFocusRequested;

    private readonly Dictionary<string, Bitmap?> _nationThumbs = new();

    partial void OnShowNationsChanged(bool value)
    {
        if (!value) { NationGroups.Clear(); return; }
        LearnAllNationColors();
        RefreshNations();
    }

    partial void OnNationFilterChanged(string value) => RefreshNations();

    [RelayCommand]
    private void ClearNationFilter() => NationFilter = "";

    // ---------------- Territory colour ----------------

    private static bool ShownWithin(LayerNode n, LayerNode era)
    {
        for (LayerNode? p = n; p != null && p != era; p = p.Parent)
            if (!p.IsVisible) return false;
        return true;
    }

    /// <summary>
    /// The map layers a flag's colour is read from: the shown Base layers and the shown map layers of the flag's own
    /// era (even when that era is hidden, so every era's flags keep their own colours).
    /// </summary>
    private RenderLayer[] NationSources(LayerNode flagNode)
    {
        var era = EraOf(flagNode);
        return Document.DrawOrder()
            .Where(l => l.Node.Pixels != null && l.Opacity > 0 && l.Node.Role is LayerRole.Base or LayerRole.EraMap
                        && (era == null || EraOf(l.Node) is not { } e ? l.Visible : e == era && ShownWithin(l.Node, era)))
            .Select(l => new RenderLayer(l.Node.Pixels!, (byte)Math.Clamp(Math.Round(l.Opacity * 255), 0, 255), LayerBlend.ToSkia(l.Node.BlendMode)))
            .ToArray();
    }

    /// <summary>Reads the territory colour under a flag (its picture's box). True when it changed.</summary>
    public bool LearnNationColor(FlagRef r)
    {
        var f = r.Flag;
        var c = NationColor.Learn(NationSources(r.Node), Document.Width, Document.Height, f.Rect, Document.Background);
        if (c == f.Color) return false;
        f.Color = c;
        return true;
    }

    private void LearnAllNationColors()
    {
        foreach (var r in AllFlags()) LearnNationColor(r);
    }

    // ---------------- The list ----------------

    private Bitmap? NationThumb(PlacedFlag f)
    {
        var key = f.Picture.Key;
        if (_nationThumbs.TryGetValue(key, out var b)) return b;
        try { b = Bitmap.DecodeToHeight(new MemoryStream(f.Picture.Png), 36); }
        catch (Exception) { b = null; }
        return _nationThumbs[key] = b;
    }

    private string FlagTitle(PlacedFlag f) =>
        (IsArabic && f.NameAr.Trim().Length > 0 ? f.NameAr : f.NameEn.Trim().Length > 0 ? f.NameEn : f.NameAr).Trim();

    private static bool ShownInPanel(LayerNode n)
    {
        for (LayerNode? p = n; p != null; p = p.Parent)
            if (!p.IsVisible) return false;
        return true;
    }

    /// <summary>
    /// Rebuilds the Nations tab: one group per era in panel order (then the Global Stack), names A to Z within it.
    /// With "only shown layers" on, hidden eras and hidden flag layers are left out.
    /// </summary>
    public void RefreshNations()
    {
        if (!ShowNations) return;
        var words = FlagLibrary.Norm(NationFilter).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var total = 0;
        var shown = 0;
        var groups = new List<NationGroup>();
        NationGroup? Group(LayerNode? era)
        {
            var g = groups.FirstOrDefault(x => x.Era == era);
            if (g != null) return g;
            var expanded = era == null ? _nationGlobalFold : _nationFolds.GetValueOrDefault(era, true);
            g = new NationGroup(era, era?.Name ?? "Global Stack", era != null && era == ActiveEra, expanded || words.Length > 0);
            g.Folded = v => { if (era == null) _nationGlobalFold = v; else _nationFolds[era] = v; };
            groups.Add(g);
            return g;
        }
        var flags = AllFlags().ToList();
        foreach (var era in EraLayers) if (flags.Any(r => EraOf(r.Node) == era)) Group(era);
        foreach (var r in flags)
        {
            total++;
            if (OnlyShownLayers && !ShownInPanel(r.Node)) continue;
            var f = r.Flag;
            var era = EraOf(r.Node);
            var name = FlagTitle(f);
            if (name.Length == 0) name = r.Node.Name;
            var hex = f.Color is { } c ? $"{c.Red:x2}{c.Green:x2}{c.Blue:x2}" : "";
            var text = FlagLibrary.Norm($"{f.NameEn} {f.NameAr} {era?.Name} {f.Year} {hex}");
            if (!words.All(text.Contains)) continue;
            shown++;
            Group(era)!.Rows.Add(new NationRow(r, name, era?.Name ?? "Global", NationThumb(f))
            {
                IsCurrent = IsSelectedFlag(r), LabelCount = f.Color is { } lc ? NationLabelCount(era, lc) : 0,
            });
        }
        NationGroups.Clear();
        foreach (var g in groups.Where(g => g.Rows.Count > 0))
        {
            var sorted = g.Rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            g.Rows.Clear();
            foreach (var r in sorted) g.Rows.Add(r);
            NationGroups.Add(g);
        }
        NationCount = total == 0 ? "No flags placed yet. Use the Flag tool (G) to place one."
            : shown == total ? $"{total} flag{(total == 1 ? "" : "s")}" : $"{shown} of {total} flags";
    }

    private bool IsSelectedFlag(FlagRef r) => SelectedLayer == r.Node && _flagSel == r.Flag;

    private void MarkCurrentNation()
    {
        foreach (var r in Nations) r.IsCurrent = IsSelectedFlag(r.Ref);
    }

    /// <summary>Click in the list: the flag is selected with the Flag tool, its era made active, and the view centred on it.</summary>
    public void GoToNation(FlagRef r)
    {
        if (!Attached(r.Node) || !r.List.Contains(r.Flag)) return;
        if (SelectedTool.Kind != ToolKind.Flag) SelectToolByKey("G");
        if (!r.Node.IsVisible) r.Node.IsVisible = true;
        SelectFlag(r);
        var f = r.Flag;
        CenterRequested?.Invoke(f.Rect.Left + f.Rect.Width / 2.0, f.Rect.Top + f.Rect.Height / 2.0);
        StatusMessage = $"{FlagTitle(f)}{(EraOf(r.Node) is { } e ? $" ({e.Name})" : "")}: drag to move, right-click for more";
    }

    /// <summary>Rename (menu or double-click): the flag is selected and its name box gets the keyboard.</summary>
    public void RenameFlag(FlagRef r)
    {
        GoToNation(r);
        FlagNameFocusRequested?.Invoke();
    }

    /// <summary>Right-click on the map with the Flag tool: a flag under the pointer is selected and its menu opens.</summary>
    private bool FlagMenuAt(double x, double y)
    {
        if (FlagAt(x, y) is not { } hit) return false;
        SelectFlag(hit);
        FlagMenuRequested?.Invoke(hit);
        return true;
    }

    // ---------------- Names: country / official / acronym ----------------

    /// <summary>The library flag a placed flag came from (null when it is not in this library).</summary>
    public FlagEntry? EntryOf(PlacedFlag f) =>
        f.Source.Length == 0 ? null : Library.Entries.FirstOrDefault(e => string.Equals(e.File, f.Source, StringComparison.OrdinalIgnoreCase));

    /// <summary>The names (EN, AR) a flag shows for a kind of name ("short", "official", "acronym"), or null when it has none.</summary>
    public static (string En, string Ar)? NamesFor(FlagEntry e, string kind) => kind switch
    {
        "short" => (e.ShortEn.Length > 0 ? e.ShortEn : e.Name, e.ShortAr),
        "official" when e.OfficialEn.Length > 0 || e.OfficialAr.Length > 0 =>
            (e.OfficialEn.Length > 0 ? e.OfficialEn : e.ShortEn.Length > 0 ? e.ShortEn : e.Name, e.OfficialAr.Length > 0 ? e.OfficialAr : e.ShortAr),
        "acronym" when e.Acronym.Length > 0 => (e.Acronym, e.ShortAr),
        _ => null,
    };

    /// <summary>Which kind of name a flag shows now ("short", "official", "acronym"), or "" when it was typed by hand.</summary>
    public string NameKindOf(PlacedFlag f)
    {
        if (EntryOf(f) is not { } e) return "";
        foreach (var kind in new[] { "short", "official", "acronym" })
            if (NamesFor(e, kind) is { } nm && nm.En == f.NameEn && nm.Ar == f.NameAr) return kind;
        return "";
    }

    /// <summary>Shows the flag's country name, official state name or acronym (from its library entry). One undo step.</summary>
    public void SetFlagNameKind(FlagRef r, string kind)
    {
        if (EntryOf(r.Flag) is not { } e || NamesFor(e, kind) is not { } nm) return;
        RenameFlags([(r, nm.En, nm.Ar)], kind == "official" ? "Official Name" : kind == "acronym" ? "Acronym Name" : "Country Name");
    }

    /// <summary>
    /// Every flag of the map shows its official state names (or country names). Flags whose library entry has no such
    /// name, or that are not in the library, keep theirs. One undo step.
    /// </summary>
    [RelayCommand]
    private void AllNamesKind(string kind)
    {
        var changes = new List<(FlagRef, string, string)>();
        var skipped = 0;
        foreach (var r in AllFlags())
        {
            if (EntryOf(r.Flag) is { } e && NamesFor(e, kind) is { } nm) changes.Add((r, nm.En, nm.Ar));
            else skipped++;
        }
        var what = kind == "official" ? "official state names" : "country names";
        var changed = RenameFlags(changes, kind == "official" ? "Official Names" : "Country Names");
        StatusMessage = changed == 0 && skipped == 0 ? "No flags placed yet"
            : $"{changed} flag{(changed == 1 ? "" : "s")} now show{(changed == 1 ? "s" : "")} {what}" +
              (skipped > 0 ? $"; {skipped} kept their names (no {(kind == "official" ? "official name" : "entry")} in the library)" : "");
    }

    /// <summary>Renames flags (both languages) as one undo step. Returns how many changed.</summary>
    private int RenameFlags(IEnumerable<(FlagRef Ref, string En, string Ar)> changes, string stepName)
    {
        var items = changes
            .Where(c => c.Ref.Flag.NameEn != c.En || c.Ref.Flag.NameAr != c.Ar)
            .Select(c => new FlagNamesCommand.Item(c.Ref.Flag, c.Ref.Pixels, c.Ref.List, c.Ref.Flag.NameEn, c.Ref.Flag.NameAr, c.En, c.Ar))
            .ToList();
        if (items.Count == 0) return 0;
        var cmd = new FlagNamesCommand(stepName, items, () => CurrentFlagLook, FlagNamesChanged);
        cmd.Redo();
        Document.History.Push(cmd);
        AfterEdit(items.Count == 1 ? $"Flag name: {FlagTitle(items[0].Flag)}" : $"{stepName}: {items.Count} flags");
        return items.Count;
    }

    private void FlagNamesChanged()
    {
        OnPropertyChanged(nameof(FlagNameText));
        RefreshNations();
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Paint with the territory colour under a flag (it becomes the primary colour).</summary>
    public void UseNationColor(FlagRef r)
    {
        if (r.Flag.Color is not { } c) return;
        PrimaryColor = Color.FromRgb(c.Red, c.Green, c.Blue);
        StatusMessage = $"Paint colour: {FlagTitle(r.Flag)} #{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
    }

    /// <summary>Reads the territory colour under a flag again (after the map was repainted).</summary>
    public void RelearnNationColor(FlagRef r)
    {
        var f = r.Flag;
        LearnNationColor(r);
        StatusMessage = f.Color is { } c ? $"{FlagTitle(f)}: territory colour #{c.Red:X2}{c.Green:X2}{c.Blue:X2}"
            : $"{FlagTitle(f)}: no territory colour under this flag (only borders, sea or empty map)";
        RefreshNations();
    }
}

/// <summary>One undo step that changes the names (EN and AR) of one or more placed flags.</summary>
public sealed class FlagNamesCommand(string name, IReadOnlyList<FlagNamesCommand.Item> items, Func<FlagLook> look, Action changed) : IUndoCommand
{
    public sealed record Item(PlacedFlag Flag, TileBuffer Pixels, IReadOnlyList<PlacedFlag> All, string BeforeEn, string BeforeAr, string AfterEn, string AfterAr);

    public string Name { get; } = name;
    public void Undo() => Apply(false);
    public void Redo() => Apply(true);

    private void Apply(bool after)
    {
        var l = look();
        foreach (var g in items.GroupBy(i => i.Pixels))
        {
            SKRectI? dirty = null;
            foreach (var i in g)
            {
                var old = FlagRender.Bounds(i.Flag, l);
                i.Flag.NameEn = after ? i.AfterEn : i.BeforeEn;
                i.Flag.NameAr = after ? i.AfterAr : i.BeforeAr;
                var box = SKRectI.Union(old, FlagRender.Bounds(i.Flag, l));
                dirty = dirty is { } d ? SKRectI.Union(d, box) : box;
            }
            FlagRender.RenderAll(g.Key, g.First().All, l, dirty);
        }
        changed();
    }
}
