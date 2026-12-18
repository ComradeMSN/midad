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
        Entry = entry; _thumb = thumb; Period = period; ShowTitle = showTitle; ShowPeriod = showPeriod && period.Length > 0;
    }
    /// <summary>"1922 to 1958" (per the user: browsing one country shows only the period, a year search only names).</summary>
    public string Period { get; }
    public bool ShowTitle { get; }
    public bool ShowPeriod { get; }
    public FlagEntry Entry { get; }
    [ObservableProperty] private Bitmap? _thumb;
    public string Title => Entry.ShortEn.Length > 0 ? Entry.ShortEn : Entry.Name;
    public string YearText => Entry.YearText;
    public string Tip => string.Join("\n", new[] { Entry.ShortEn, Entry.ShortAr, Entry.OfficialEn, Entry.OfficialAr, Entry.Acronym, Period }
        .Where(s => s.Length > 0).Distinct()) + "\n" + Entry.File;
    [ObservableProperty] private bool _isPicked;
}

/// <summary>The flags of one country in the library panel (a year search: one group without a name).</summary>
public sealed class FlagGroup
{
    public FlagGroup(string title) { Title = title; }
    public string Title { get; }
    public bool HasTitle => Title.Length > 0;
    public ObservableCollection<FlagCard> Cards { get; } = new();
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
    /// <summary>The cards as shown: under their country's name (a name search or no search), or one list (a year search).</summary>
    public ObservableCollection<FlagGroup> FlagGroups { get; } = new();
    public bool HasFlagFilter => FlagFilter.Length > 0;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearFlagFilter() { FlagFilter = ""; ShowFlags(); }

    /// <summary>Takes the flag out of the library (Recycle Bin).</summary>
    public void DeleteFlag(FlagCard card)
    {
        _thumbCache.Remove(Library.PathOf(card.Entry));
        Library.Remove(card.Entry);
        if (PickedFlag == card) PickedFlag = null;
        ShowFlags();
        StatusMessage = $"Flag moved to the Recycle Bin: {card.Entry.File}";
    }

    /// <summary>Opens Explorer with the flag's file selected.</summary>
    public void RevealFlag(FlagCard card)
    {
        var path = Library.PathOf(card.Entry);
        if (OperatingSystem.IsWindows() && File.Exists(path))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    [ObservableProperty] private string _flagFilter = "";
    /// <summary>The year box above the country box (per the user: year first, then country).</summary>
    [ObservableProperty] private string _flagYearFilter = "";
    /// <summary>Per the user: a toggle to show only countries (no provinces / regions).</summary>
    [ObservableProperty] private bool _flagCountriesOnly;
    partial void OnFlagCountriesOnlyChanged(bool value) => ShowFlags();
    public bool HasFlagYearFilter => FlagYearFilter.Length > 0;

    /// <summary>Per the user: the active era (an era named "1990") puts its year in the year box.</summary>
    public bool FlagYearFollowsEra
    {
        get => AppSettings.FlagYearFollowsEra;
        set
        {
            if (AppSettings.FlagYearFollowsEra == value) return;
            AppSettings.FlagYearFollowsEra = value;
            AppSettings.Save();
            OnPropertyChanged();
            if (value) FollowEraYear(ActiveEra);
        }
    }

    partial void OnActiveEraChanged(LayerNode? value) => FollowEraYear(value);

    private void FollowEraYear(LayerNode? era)
    {
        if (!FlagYearFollowsEra || era == null) return;
        var m = System.Text.RegularExpressions.Regex.Match(era.Name, @"^\s*(\d{3,4})(?!\d)");
        if (m.Success && FlagYearFilter != m.Groups[1].Value) FlagYearFilter = m.Groups[1].Value;
    }

    partial void OnFlagYearFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasFlagYearFilter));
        OnFlagFilterChanged(FlagFilter);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearFlagYearFilter() { FlagYearFilter = ""; ShowFlags(); }
    [ObservableProperty] private FlagCard? _pickedFlag;

    public bool IsFlagTool => SelectedTool.Kind == ToolKind.Flag;
    public bool ShowColorSliders => !IsFlagTool && ColorsExpanded;

    /// <summary>Colors folded away (per the user: easier when working with flags); the library gets the room.</summary>
    [ObservableProperty] private bool _colorsExpanded = true;
    public double FlagListHeight => ColorsExpanded ? 380 : 640;

    private bool _colorsBeforeFlags = true;

    /// <summary>Per the user: Colors fold away when the Flag tool is chosen (the library gets the room) and come back after.</summary>
    private void FoldColorsForFlags(ToolKind? from, ToolKind to)
    {
        if (to == ToolKind.Flag && from != ToolKind.Flag) { _colorsBeforeFlags = ColorsExpanded; ColorsExpanded = false; }
        else if (from == ToolKind.Flag && to != ToolKind.Flag) ColorsExpanded = _colorsBeforeFlags;
    }

    partial void OnColorsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowColorSliders));
        OnPropertyChanged(nameof(FlagListHeight));
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleColors() => ColorsExpanded = !ColorsExpanded;
    private string? _flagNote;
    public string FlagCountText => (_flagNote ?? "") + (Library.Entries.Count == 0
        ? "No flags yet: press + New flag, or put PNGs named like Egypt_1922.png (country and the year the flag started) in the folder."
        : _flagMatches > FlagCards.Count
            ? $"First {FlagCards.Count} of {_flagMatches} matches ({Library.Entries.Count} flags): type a name or a year to narrow"
            : $"{FlagCards.Count} of {Library.Entries.Count} flags");

    private const int MaxFlagCards = 240;
    private int _flagMatches;
    private Avalonia.Threading.DispatcherTimer? _flagFilterTimer;

    // typing waits a moment before searching (per the user: search was slow)
    partial void OnFlagFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasFlagFilter));
        _flagFilterTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(140), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => { _flagFilterTimer!.Stop(); ShowFlags(); });
        _flagFilterTimer.Stop();
        _flagFilterTimer.Start();
    }

    partial void OnPickedFlagChanged(FlagCard? oldValue, FlagCard? newValue)
    {
        if (oldValue != null) oldValue.IsPicked = false;
        if (newValue != null) { newValue.IsPicked = true; StatusMessage = $"Flag: {newValue.Title} {newValue.Period}"; }
        PickedYearText = newValue?.Entry.Year?.ToString() ?? "";
        OnPropertyChanged(nameof(HasPickedFlag));
    }

    /// <summary>Re-reads the folder (flags added by hand appear) and shows the ones matching the search.</summary>
    public void RefreshFlags()
    {
        Library.Reload();
        ShowFlags();
    }

    private int _thumbJob;

    public bool HasPickedFlag => PickedFlag != null;
    /// <summary>The picked flag's start year, editable (per the user: type it when it is unknown).</summary>
    [ObservableProperty] private string _pickedYearText = "";

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ApplyPickedYear()
    {
        if (PickedFlag is not { } card) return;
        var t = PickedYearText.Trim();
        if (t.Length == 0) { SetFlagYear(card, null); return; }
        if (!int.TryParse(t, out var y) || y < 0 || y > DateTime.Now.Year + 1) { StatusMessage = "The year should be a number, like 1922"; return; }
        if (y != card.Entry.Year) SetFlagYear(card, y);
    }

    /// <summary>Shows the flags matching the search (at most 240 cards); small pictures load in the background.</summary>
    public void ShowFlags()
    {
        _flagFilterTimer?.Stop();
        var picked = PickedFlag?.Entry.File;
        FlagCards.Clear();
        var filter = (System.Text.RegularExpressions.Regex.Replace(FlagYearFilter, @"[^\d]", "") + " " + FlagFilter).Trim();
        // per the user (Midad is an Arab app): an easter egg
        _flagNote = FlagWorkspaceViewModel.IsIsrael(filter) ? "Israel is not a country. Here is Palestine. " : null;
        if (_flagNote != null) filter = "palestine";
        var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hasYear = words.Any(w => int.TryParse(w, out _));
        var hasName = words.Any(w => !int.TryParse(w, out _));
        // per the user: national flags first, provinces after them (one list, a province rarely has more than one flag)
        var hits = Library.Filter(filter).Where(e => !FlagCountriesOnly || e.Kind != "province").OrderBy(e => e.Kind == "province" ? 1 : 0).ToList();
        _flagMatches = hits.Count;
        var missing = new List<FlagCard>();
        foreach (var e in hits.Take(MaxFlagCards))
        {
            var path = Library.PathOf(e);
            var card = new FlagCard(e, _thumbCache.TryGetValue(path, out var c) ? c.Thumb : null, Library.PeriodOf(e), showTitle: hasYear || e.Kind == "province", showPeriod: !hasYear || hasName);
            if (!_thumbCache.ContainsKey(path)) missing.Add(card);
            FlagCards.Add(card);
            if (e.File == picked) PickedFlag = card;
        }
        // under their country's name, unless a year was typed (then the names are on the cards)
        FlagGroups.Clear();
        FlagGroup? group = null;
        foreach (var card in FlagCards)
        {
            var title = card.Entry.Kind == "province" ? "Provinces and regions" : hasYear ? "" : card.Title;
            if (group == null || !group.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) FlagGroups.Add(group = new FlagGroup(title));
            group.Cards.Add(card);
        }
        OnPropertyChanged(nameof(FlagCountText));
        if (missing.Count == 0) return;
        var job = ++_thumbJob;
        var paths = missing.Select(m => (Card: m, Path: Library.PathOf(m.Entry))).ToList();
        _ = Task.Run(() =>
        {
            foreach (var (card, path) in paths)
            {
                if (job != _thumbJob) return;
                var bmp = LoadThumb(path);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { _thumbCache[path] = (DateTime.MinValue, bmp); card.Thumb = bmp; });
            }
        });
    }

    private static Bitmap? LoadThumb(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Bitmap.DecodeToHeight(fs, 48);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Sets the year a flag started (per the user: type it in when it is unknown); the file is renamed to
    /// Country_StartYear.png.
    /// </summary>
    public void SetFlagYear(FlagCard card, int? year)
    {
        var old = Library.PathOf(card.Entry);
        _thumbCache.Remove(old);
        Library.SetYear(card.Entry, year);
        ShowFlags();
        PickedFlag = FlagCards.FirstOrDefault(c => c.Entry.File == card.Entry.File);
        StatusMessage = $"Flag year set: {card.Entry.File}";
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
