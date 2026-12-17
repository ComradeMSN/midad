using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>A flag in the library panel.</summary>
public partial class FlagCard : ObservableObject
{
    public FlagCard(FlagEntry entry, Bitmap? thumb, string period, bool showTitle, bool showPeriod)
    {
        Entry = entry; Thumb = thumb; Period = period; ShowTitle = showTitle; ShowPeriod = showPeriod && period.Length > 0;
    }
    /// <summary>"1922 to 1958" (per the user: browsing one country shows only the period, a year search only names).</summary>
    public string Period { get; }
    public bool ShowTitle { get; }
    public bool ShowPeriod { get; }
    public FlagEntry Entry { get; }
    public Bitmap? Thumb { get; }
    public string Title => Entry.ShortEn.Length > 0 ? Entry.ShortEn : Entry.Name;
    public string YearText => Entry.YearText;
    public string Tip => string.Join("\n", new[] { Entry.ShortEn, Entry.ShortAr, Entry.OfficialEn, Entry.OfficialAr, Entry.Acronym, Period }
        .Where(s => s.Length > 0).Distinct()) + "\n" + Entry.File;
    [ObservableProperty] private bool _isPicked;
}

/// <summary>
/// Phase 3, flag library (per the user): a folder of Name_Year.png flags that grows over time. With the Flag tool
/// the library takes the place of the colour sliders: search by name or year, pick a flag; new flags come from the
/// Flags workspace (type a country, Enter, a year, Enter).
/// </summary>
public partial class MainWindowViewModel
{
    public AppSettings AppSettings { get; } = AppSettings.Load();
    private FlagLibrary? _library;
    private readonly Dictionary<string, (DateTime Stamp, Bitmap? Thumb)> _thumbCache = new();

    public FlagLibrary Library => _library ??= new FlagLibrary(LibraryFolder);

    public string LibraryFolder => AppSettings.FlagLibrary ?? AppSettings.DefaultFlagFolder();

    public ObservableCollection<FlagCard> FlagCards { get; } = new();

    [ObservableProperty] private string _flagFilter = "";
    [ObservableProperty] private FlagCard? _pickedFlag;

    public bool IsFlagTool => SelectedTool.Kind == ToolKind.Flag;
    public bool ShowColorSliders => !IsFlagTool && ColorsExpanded;

    /// <summary>Colors folded away (per the user: easier when working with flags); the library gets the room.</summary>
    [ObservableProperty] private bool _colorsExpanded = true;
    public double FlagListHeight => ColorsExpanded ? 380 : 640;

    partial void OnColorsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowColorSliders));
        OnPropertyChanged(nameof(FlagListHeight));
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleColors() => ColorsExpanded = !ColorsExpanded;
    public string FlagCountText => Library.Entries.Count == 0
        ? "No flags yet: press + New flag, or put PNGs named like Egypt_1922.png (country and the year the flag started) in the folder."
        : $"{FlagCards.Count} of {Library.Entries.Count} flags";

    partial void OnFlagFilterChanged(string value) => ShowFlags();

    partial void OnPickedFlagChanged(FlagCard? oldValue, FlagCard? newValue)
    {
        if (oldValue != null) oldValue.IsPicked = false;
        if (newValue != null) { newValue.IsPicked = true; StatusMessage = $"Flag: {newValue.Title} {newValue.Period}"; }
    }

    /// <summary>Re-reads the folder (flags added by hand appear) and shows the ones matching the search.</summary>
    public void RefreshFlags()
    {
        Library.Reload();
        ShowFlags();
    }

    private void ShowFlags()
    {
        var picked = PickedFlag?.Entry.File;
        FlagCards.Clear();
        var words = FlagFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hasYear = words.Any(w => int.TryParse(w, out _));
        var hasName = words.Any(w => !int.TryParse(w, out _));
        foreach (var e in Library.Filter(FlagFilter))
        {
            var card = new FlagCard(e, Thumb(e), Library.PeriodOf(e), showTitle: !hasName || hasYear, showPeriod: !hasYear || hasName);
            FlagCards.Add(card);
            if (e.File == picked) PickedFlag = card;
        }
        OnPropertyChanged(nameof(FlagCountText));
    }

    private Bitmap? Thumb(FlagEntry e)
    {
        var path = Library.PathOf(e);
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_thumbCache.TryGetValue(path, out var c) && c.Stamp == stamp) return c.Thumb;
            using var fs = File.OpenRead(path);
            var bmp = Bitmap.DecodeToHeight(fs, 48);
            _thumbCache[path] = (stamp, bmp);
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>Points the library at another folder (remembered for next time).</summary>
    public void SetLibraryFolder(string folder)
    {
        AppSettings.FlagLibrary = folder;
        AppSettings.Save();
        _library = new FlagLibrary(folder);
        OnPropertyChanged(nameof(LibraryFolder));
        OnPropertyChanged(nameof(Library));
        PickedFlag = null;
        ShowFlags();
        StatusMessage = $"Flag library: {folder}";
    }

    /// <summary>Called by the Flags workspace after it saved a flag.</summary>
    public void FlagSaved(FlagEntry e)
    {
        RefreshFlags();
        PickedFlag = FlagCards.FirstOrDefault(c => c.Entry.File == e.File);
        StatusMessage = $"Saved {e.File} in the flag library";
    }

    private void OnFlagToolChanged()
    {
        OnPropertyChanged(nameof(IsFlagTool));
        OnPropertyChanged(nameof(ShowColorSliders));
        if (IsFlagTool) RefreshFlags();
    }
}
