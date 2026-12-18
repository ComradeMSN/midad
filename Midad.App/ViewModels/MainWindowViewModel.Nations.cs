using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>One placed flag in the Nations list: its territory colour, a mini flag, its name and its era.</summary>
public sealed partial class NationRow : ObservableObject
{
    public NationRow(LayerNode node, string name, string era, Bitmap? thumb)
    {
        Node = node;
        Name = name;
        Era = era;
        Thumb = thumb;
        if (node.Flag?.Color is { } c)
        {
            ColorBrush = new SolidColorBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
            Hex = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
        }
    }

    public LayerNode Node { get; }
    public string Name { get; }
    public string Era { get; }
    public Bitmap? Thumb { get; }
    public IBrush? ColorBrush { get; }
    public bool HasColor => ColorBrush != null;
    public string Hex { get; } = "";
    public string Tip => $"{Name}{(Era.Length > 0 ? $"  ({Era})" : "")}\n" +
        (HasColor ? $"Territory colour {Hex}" : "No territory colour found under this flag") +
        "\nClick: find it on the map. Double-click: rename. Right-click: more";
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>
/// Nations (per the user: no swatch clutter in Colors, but a list to find and edit placed flags): a list hidden behind
/// a flag button in the layer dock header. Each placed flag keeps the colour of the territory under it
/// (<see cref="NationColor"/>, borders, sea and see-through pixels ignored, the most common colour wins), so Midad
/// knows which colour is which nation. Right-click a flag (on the map with the Flag tool, or in the list) to rename
/// it, switch its name between country / official state name / acronym, paint with its colour, or delete it.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The Nations list replaces the layer list in the right dock.</summary>
    [ObservableProperty] private bool _showNations;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNationFilter))] private string _nationFilter = "";
    public bool HasNationFilter => NationFilter.Length > 0;
    public ObservableCollection<NationRow> Nations { get; } = new();
    [ObservableProperty] private string _nationCount = "";

    /// <summary>The map view should centre on this map point (the window does it).</summary>
    public event Action<double, double>? CenterRequested;
    /// <summary>A flag was right-clicked on the map: the window opens its menu.</summary>
    public event Action<LayerNode>? FlagMenuRequested;
    /// <summary>The selected flag's name box should get the keyboard.</summary>
    public event Action? FlagNameFocusRequested;

    private readonly Dictionary<string, Bitmap?> _nationThumbs = new();

    partial void OnShowNationsChanged(bool value)
    {
        if (!value) return;
        LearnAllNationColors();
        RefreshNations();
    }

    partial void OnNationFilterChanged(string value) => RefreshNations();

    [RelayCommand]
    private void ClearNationFilter() => NationFilter = "";

    [RelayCommand]
    private void ToggleNations() => ShowNations = !ShowNations;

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
    public bool LearnNationColor(LayerNode n)
    {
        if (n.Flag is not { } f) return false;
        var c = NationColor.Learn(NationSources(n), Document.Width, Document.Height, f.Rect, Document.Background);
        if (c == f.Color) return false;
        f.Color = c;
        return true;
    }

    private void LearnAllNationColors()
    {
        foreach (var n in Document.AllNodes())
            if (n.Flag != null) LearnNationColor(n);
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

    /// <summary>Rebuilds the Nations list (eras top to bottom as in the panel, names A to Z within an era).</summary>
    public void RefreshNations()
    {
        if (!ShowNations) return;
        var words = FlagLibrary.Norm(NationFilter).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var eraOrder = EraLayers.Select((e, i) => (e, i)).ToDictionary(x => x.e, x => x.i);
        var rows = new List<(int Era, string Name, NationRow Row)>();
        var total = 0;
        foreach (var n in Document.AllNodes())
        {
            if (n.Flag is not { } f) continue;
            total++;
            var era = EraOf(n);
            var name = FlagTitle(f);
            if (name.Length == 0) name = n.Name;
            var hex = f.Color is { } c ? $"{c.Red:x2}{c.Green:x2}{c.Blue:x2}" : "";
            var text = FlagLibrary.Norm($"{f.NameEn} {f.NameAr} {era?.Name} {f.Year} {hex}");
            if (!words.All(text.Contains)) continue;
            rows.Add((era != null && eraOrder.TryGetValue(era, out var k) ? k : int.MaxValue, name,
                new NationRow(n, name, era?.Name ?? "Global", NationThumb(f)) { IsCurrent = n == SelectedLayer }));
        }
        Nations.Clear();
        foreach (var r in rows.OrderBy(r => r.Era).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)) Nations.Add(r.Row);
        NationCount = total == 0 ? "No flags placed yet. Use the Flag tool (G) to place one."
            : rows.Count == total ? $"{total} flag{(total == 1 ? "" : "s")}" : $"{rows.Count} of {total} flags";
    }

    private void MarkCurrentNation()
    {
        foreach (var r in Nations) r.IsCurrent = r.Node == SelectedLayer;
    }

    /// <summary>Click in the list: the flag is selected with the Flag tool, its era made active, and the view centred on it.</summary>
    public void GoToNation(LayerNode n)
    {
        if (n.Flag is not { } f || !Attached(n)) return;
        if (SelectedTool.Kind != ToolKind.Flag) SelectToolByKey("G");
        if (!n.IsVisible) n.IsVisible = true;
        _flagLetGo = null;
        SelectedLayer = n;
        OnFlagSelectionChanged();
        MarkCurrentNation();
        CenterRequested?.Invoke(f.Rect.Left + f.Rect.Width / 2.0, f.Rect.Top + f.Rect.Height / 2.0);
        StatusMessage = $"{FlagTitle(f)}{(EraOf(n) is { } e ? $" ({e.Name})" : "")}: drag to move, right-click for more";
    }

    /// <summary>Rename (menu or double-click): the flag is selected and its name box gets the keyboard.</summary>
    public void RenameFlag(LayerNode n)
    {
        GoToNation(n);
        FlagNameFocusRequested?.Invoke();
    }

    /// <summary>Right-click on the map with the Flag tool: a flag under the pointer is selected and its menu opens.</summary>
    private bool FlagMenuAt(double x, double y)
    {
        if (FlagAt(x, y) is not { } hit) return false;
        _flagLetGo = null;
        if (SelectedLayer != hit) SelectedLayer = hit;
        OnFlagSelectionChanged();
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
    public void SetFlagNameKind(LayerNode n, string kind)
    {
        if (n.Flag is not { } f || EntryOf(f) is not { } e || NamesFor(e, kind) is not { } nm) return;
        RenameFlags([(n, nm.En, nm.Ar)], kind == "official" ? "Official Name" : kind == "acronym" ? "Acronym Name" : "Country Name");
    }

    /// <summary>
    /// Every flag of the map shows its official state names (or country names). Flags whose library entry has no such
    /// name, or that are not in the library, keep theirs. One undo step.
    /// </summary>
    [RelayCommand]
    private void AllNamesKind(string kind)
    {
        var changes = new List<(LayerNode, string, string)>();
        var skipped = 0;
        foreach (var n in Document.AllNodes())
        {
            if (n.Flag is not { } f) continue;
            if (EntryOf(f) is { } e && NamesFor(e, kind) is { } nm) changes.Add((n, nm.En, nm.Ar));
            else skipped++;
        }
        var what = kind == "official" ? "official state names" : "country names";
        var changed = RenameFlags(changes, kind == "official" ? "Official Names" : "Country Names");
        StatusMessage = changed == 0 && skipped == 0 ? "No flags placed yet"
            : $"{changed} flag{(changed == 1 ? "" : "s")} now show{(changed == 1 ? "s" : "")} {what}" +
              (skipped > 0 ? $"; {skipped} kept their names (no {(kind == "official" ? "official name" : "entry")} in the library)" : "");
    }

    /// <summary>Renames flags (both languages) as one undo step. Returns how many changed.</summary>
    private int RenameFlags(IEnumerable<(LayerNode Node, string En, string Ar)> changes, string stepName)
    {
        var items = changes
            .Where(c => c.Node is { Flag: { } f, Pixels: not null } && (f.NameEn != c.En || f.NameAr != c.Ar))
            .Select(c => new FlagNamesCommand.Item(c.Node.Flag!, c.Node.Pixels!, c.Node.Flag!.NameEn, c.Node.Flag.NameAr, c.En, c.Ar))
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
    public void UseNationColor(LayerNode n)
    {
        if (n.Flag?.Color is not { } c) return;
        PrimaryColor = Color.FromRgb(c.Red, c.Green, c.Blue);
        StatusMessage = $"Paint colour: {FlagTitle(n.Flag)} #{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
    }

    /// <summary>Reads the territory colour under a flag again (after the map was repainted).</summary>
    public void RelearnNationColor(LayerNode n)
    {
        if (n.Flag is not { } f) return;
        LearnNationColor(n);
        StatusMessage = f.Color is { } c ? $"{FlagTitle(f)}: territory colour #{c.Red:X2}{c.Green:X2}{c.Blue:X2}"
            : $"{FlagTitle(f)}: no territory colour under this flag (only borders, sea or empty map)";
        RefreshNations();
    }

    public void DeleteFlag(LayerNode n)
    {
        if (n.Flag == null) return;
        if (n.IsLocked) { StatusMessage = $"Layer \"{n.Name}\" is locked"; return; }
        DeleteLayerCommand.Execute(n);
    }
}

/// <summary>One undo step that changes the names (EN and AR) of one or more placed flags.</summary>
public sealed class FlagNamesCommand(string name, IReadOnlyList<FlagNamesCommand.Item> items, Func<FlagLook> look, Action changed) : IUndoCommand
{
    public sealed record Item(PlacedFlag Flag, TileBuffer Pixels, string BeforeEn, string BeforeAr, string AfterEn, string AfterAr);

    public string Name { get; } = name;
    public void Undo() => Apply(false);
    public void Redo() => Apply(true);

    private void Apply(bool after)
    {
        var l = look();
        foreach (var i in items)
        {
            i.Flag.NameEn = after ? i.AfterEn : i.BeforeEn;
            i.Flag.NameAr = after ? i.AfterAr : i.BeforeAr;
            FlagRender.Render(i.Pixels, i.Flag, l);
        }
        changed();
    }
}
