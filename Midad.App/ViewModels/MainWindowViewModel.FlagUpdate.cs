using System.Text.RegularExpressions;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Updating flags to their era's year (per the user): a Flags layer copied from 1945 into the 2000 era gets
/// a small update button; clicking it swaps every flag that was not in use in 2000 for the same country's
/// flag of 2000 from the library (or its successor's, when the old flag was saved under the state that used it,
/// e.g. Rhodesia under Zimbabwe). Place, size, name kind and colour are kept. One undo step.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The year an era stands for: the number its name starts with ("1945", "2000 after the war").</summary>
    public static int? EraYear(LayerNode? era)
    {
        if (era == null) return null;
        var m = Regex.Match(era.Name, @"^\s*(\d{3,4})(?!\d)");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>The year a Flags layer's era stands for, or null (Global Stack, or an era not named by a year).</summary>
    public static int? FlagsYear(LayerNode layer) => EraYear(EraOf(layer));

    /// <summary>
    /// The library flag that should replace this one in <paramref name="year"/>: null when the flag was in use
    /// that year, is not from the library, or nothing in the library fits.
    /// </summary>
    public FlagEntry? FlagUpdateFor(PlacedFlag f, int year)
    {
        if (EntryOf(f) is not { } e || OutOfDate(e, year) == false) return null;
        FlagEntry? Best(IEnumerable<FlagEntry> pool) => pool
            .Where(c => c != e && c.Kind == e.Kind && !FlagLibrary.IsForm(c) && Library.InUse(c, year))
            .OrderByDescending(c => c.Year).FirstOrDefault();
        var same = Best(Library.Entries.Where(c => c.CountryKey == e.CountryKey));
        if (same != null) return same;
        // a flag saved under the state that used it (Rhodesia) names the country it was found under (Zimbabwe) in its tags
        var heirs = e.Tags.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant()).Where(t => t != e.CountryKey).ToHashSet();
        return heirs.Count == 0 ? null : Best(Library.Entries.Where(c => heirs.Contains(c.CountryKey)));
    }

    /// <summary>True when the flag was not in use that year (null: its years are unknown).</summary>
    private bool? OutOfDate(FlagEntry e, int year) => e.Year == null ? null : !Library.InUse(e, year);

    /// <summary>The flags of a layer that are out of date for its era (with a replacement, or null when none fits).</summary>
    public List<(PlacedFlag Flag, FlagEntry? With)> OutdatedFlags(LayerNode layer)
    {
        var list = new List<(PlacedFlag, FlagEntry?)>();
        if (layer.PlacedFlags is not { } flags || FlagsYear(layer) is not { } year) return list;
        foreach (var f in flags)
            if (EntryOf(f) is { } e && OutOfDate(e, year) == true) list.Add((f, FlagUpdateFor(f, year)));
        return list;
    }

    private CanvasDocument? _flagSyncDoc;
    private bool _flagSyncQueued;

    /// <summary>Watches era names and layer moves so Flags layer names and update buttons follow at once (per the user).</summary>
    private void HookFlagSync()
    {
        if (_flagSyncDoc != null) { _flagSyncDoc.TreeChanged -= QueueFlagSync; _flagSyncDoc.NodeChanged -= OnNodeChangedFlagSync; }
        _flagSyncDoc = Document;
        Document.TreeChanged += QueueFlagSync;
        Document.NodeChanged += OnNodeChangedFlagSync;
        SyncFlagLayers();
    }

    private void OnNodeChangedFlagSync(LayerNode n, string prop)
    {
        if (prop is nameof(LayerNode.Name) or nameof(LayerNode.Role)) QueueFlagSync();
    }

    private void QueueFlagSync()
    {
        if (_flagSyncQueued) return;
        _flagSyncQueued = true;
        // after the move / rename has finished (parents set), before the History step is written
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { _flagSyncQueued = false; SyncFlagLayers(); });
    }

    /// <summary>The name a Flags layer gets in an era (per the user): Flags_1945; plain "Flags" outside a year era.</summary>
    public static string FlagsLayerName(LayerNode? era) => EraYear(era) is { } y ? $"Flags_{y}" : "Flags";

    private static readonly Regex AutoFlagsName = new(@"^Flags(_\d{3,4})?( copy)*$", RegexOptions.IgnoreCase);

    /// <summary>Renames Flags layers that carry an automatic name after their era, then refreshes the update buttons.</summary>
    public void SyncFlagLayers()
    {
        foreach (var n in Document.AllNodes().ToList())
        {
            if (n.PlacedFlags == null || !AutoFlagsName.IsMatch(n.Name)) continue;
            var name = FlagsLayerName(EraOf(n));
            if (n.Name != name) n.Name = name;
        }
        RefreshFlagUpdates();
    }

    /// <summary>Shows or hides the update button on every Flags layer (after each change and on open).</summary>
    public void RefreshFlagUpdates()
    {
        foreach (var n in Document.AllNodes())
        {
            if (n.PlacedFlags == null) { n.FlagUpdateTip = null; continue; }
            var old = OutdatedFlags(n);
            var fix = old.Where(o => o.With != null).ToList();
            if (fix.Count == 0) { n.FlagUpdateTip = null; continue; }
            var year = FlagsYear(n);
            var names = string.Join(", ", fix.Take(6).Select(o => $"{Title(o.Flag)} {o.Flag.Year} to {o.With!.Year}")) + (fix.Count > 6 ? $" and {fix.Count - 6} more" : "");
            var stuck = old.Count - fix.Count;
            n.FlagUpdateTip = $"Update flags to {year}: {names}" +
                              (stuck > 0 ? $". {stuck} more {(stuck == 1 ? "has" : "have")} no {year} flag in your library and {(stuck == 1 ? "stays as it is" : "stay as they are")}" : "");
        }
    }

    private static string Title(PlacedFlag f) => f.NameEn.Length > 0 ? f.NameEn : Path.GetFileNameWithoutExtension(f.Source);

    /// <summary>Swaps out-of-date flags of a layer for their era's flags. One undo step; returns how many were swapped.</summary>
    public int UpdateFlags(LayerNode layer, PlacedFlag? only = null)
    {
        if (layer.PlacedFlags is not { } flags || layer.Pixels is not { } px || FlagsYear(layer) is not { } year) return 0;
        if (layer.IsLocked) { StatusMessage = $"Layer \"{layer.Name}\" is locked"; return 0; }
        var todo = OutdatedFlags(layer).Where(o => only == null || o.Flag == only).ToList();
        var pictures = new Dictionary<string, FlagPicture?>(StringComparer.OrdinalIgnoreCase);
        FlagPicture? PictureOf(FlagEntry e)
        {
            if (pictures.TryGetValue(e.File, out var p)) return p;
            try { p = new FlagPicture(File.ReadAllBytes(Library.PathOf(e))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { p = null; }
            return pictures[e.File] = p;
        }
        var after = flags.ToList();
        var swapped = new List<PlacedFlag>();
        var missing = new List<string>();
        foreach (var (f, with) in todo)
        {
            if (with == null || PictureOf(with) is not { } pic) { missing.Add(Title(f)); continue; }
            var kind = NameKindOf(f);
            var sameCountry = EntryOf(f)?.CountryKey == with.CountryKey;
            // the same kind of name as before; a name typed by hand stays when the country is the same
            var names = kind.Length > 0 ? NamesFor(with, kind) ?? NamesFor(with, "short")
                : sameCountry ? (f.NameEn, f.NameAr) : NamesFor(with, "short");
            var nf = new PlacedFlag(pic)
            {
                Rect = PlacedFlag.Around(pic, f.Rect.Left + f.Rect.Width / 2.0, f.Rect.Top + f.Rect.Height / 2.0, f.Rect.Height),
                Source = with.File, Year = with.Year, Color = f.Color,
                NameEn = names?.En ?? f.NameEn, NameAr = names?.Ar ?? f.NameAr,
            };
            after[after.IndexOf(f)] = nf;
            if (_flagSel == f) _flagSel = nf;
            if (_flagLetGo == f) _flagLetGo = nf;
            swapped.Add(nf);
        }
        if (swapped.Count > 0)
        {
            var name = swapped.Count == 1 ? $"Update Flag to {year}" : $"Update Flags to {year}";
            var cmd = new FlagListCommand(name, flags, px, flags.ToList(), after, () => CurrentFlagLook, FlagListChanged);
            cmd.Redo();
            Document.History.Push(cmd);
            AfterEdit(name);
            OnFlagSelectionChanged();
        }
        StatusMessage = (swapped.Count, missing.Count) switch
        {
            (0, 0) => $"The flags are already the ones used in {year}",
            (0, _) => $"No {year} flag in your library for {string.Join(", ", missing)}: get it with New flag",
            (_, 0) => $"Updated {swapped.Count} flag{(swapped.Count == 1 ? "" : "s")} to {year}",
            _ => $"Updated {swapped.Count} flag{(swapped.Count == 1 ? "" : "s")} to {year}. No {year} flag in your library for {string.Join(", ", missing)}",
        };
        return swapped.Count;
    }
}
