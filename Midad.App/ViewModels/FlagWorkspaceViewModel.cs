using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>A flag found on the web, with its small picture.</summary>
public partial class FlagResult : ObservableObject
{
    public FlagResult(WikiFlag f) { Flag = f; }
    public WikiFlag Flag { get; }
    /// <summary>"1922 to 1958": the period is the title (per the user: you know the country, the years tell them apart).</summary>
    public string Title => Flag.Period.Length > 0 ? Flag.Period : "year unknown: type it below";
    public string Subtitle => Flag.Owner.Length > 0 ? "Flag of " + Flag.Owner : Flag.State.Length > 0 ? Flag.State : Flag.Found == "Wikidata" ? "(from Wikidata)" : "";
    public string Tip => $"{Flag.FileTitle}\n{Flag.Caption}".Trim();
    public string KindText => Flag.Kind switch { FlagKind.Subdivision => "province / region", FlagKind.Political => "political", FlagKind.Other => "other flag", _ => "" };
    [ObservableProperty] private Bitmap? _preview;
    [ObservableProperty] private bool _inLibrary;
}

/// <summary>
/// The Flags workspace (per the user): type the country and press Enter. Midad reads the history part of Wikipedia's
/// "Flag of ..." page (the gallery the user picks flags from by hand), lists every flag newest first with its years,
/// hides province flags and flags already in the library, and saves the chosen one as Country_StartYear.png.
/// A year (optional) narrows the list to the flags in use that year.
/// </summary>
public partial class FlagWorkspaceViewModel : ObservableObject
{
    private readonly FlagLibrary _library;
    private readonly AppSettings _settings;
    private readonly Action<FlagEntry> _saved;
    private CancellationTokenSource? _cts;
    private readonly List<FlagResult> _all = new();
    private string _countryEn = "", _countryAr = "";
    private string[] _acronyms = [];
    private readonly Dictionary<string, (string En, string Ar, string[] Acr)> _names = new(StringComparer.OrdinalIgnoreCase);

    public FlagWorkspaceViewModel(FlagLibrary library, AppSettings settings, Action<FlagEntry> saved)
    {
        _library = library;
        _settings = settings;
        _saved = saved;
        _preferOfficial = settings.PreferOfficialNames;
        _webContact = settings.WebContact ?? "";
        WikiFlags.Contact = settings.WebContact;
    }

    /// <summary>The user's email or website for Wikipedia (optional): 200 downloads a minute instead of 10.</summary>
    [ObservableProperty] private string _webContact = "";

    partial void OnWebContactChanged(string value)
    {
        _settings.WebContact = value.Trim().Length > 0 ? value.Trim() : null;
        _settings.Save();
        WikiFlags.Contact = _settings.WebContact;
    }

    [ObservableProperty] private string _country = "";
    [ObservableProperty] private string _year = "";
    [ObservableProperty] private string _status = "Type a country and press Enter: all its flags, newest first. A year narrows the list to the flags used that year.";
    [ObservableProperty] private bool _isBusy;
    /// <summary>0 to 100 while searching (per the user: show that it is working, not frozen).</summary>
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private FlagResult? _selectedResult;
    [ObservableProperty] private FlagName? _selectedName;
    [ObservableProperty] private string _nameEn = "";
    [ObservableProperty] private string _nameAr = "";
    [ObservableProperty] private bool _preferOfficial;
    [ObservableProperty] private bool _hideProvinces = true;
    [ObservableProperty] private bool _hideOwned = true;
    /// <summary>Political flags (parties, movements, rebels; per the user: there when asked for).</summary>
    [ObservableProperty] private bool _showPolitical;
    /// <summary>National flags (per the user: on by default, off to see only provinces).</summary>
    [ObservableProperty] private bool _showNational = true;
    /// <summary>Only flags in use today (per the user: mostly for provinces).</summary>
    [ObservableProperty] private bool _modernOnly;
    partial void OnShowNationalChanged(bool value) => ApplyFilter();
    partial void OnModernOnlyChanged(bool value) => ApplyFilter();
    private string? _qid;
    private bool _regionsLoaded;

    /// <summary>In use today: marked current, or ended this year or last; a province flag without years unless it is under a historical heading.</summary>
    public static bool IsModern(WikiFlag f) =>
        f.Current || f.To >= DateTime.Now.Year - 1
        || f.From == null && f.To == null && f.Kind != FlagKind.National
           && !System.Text.RegularExpressions.Regex.IsMatch(f.Section + " " + f.Caption, @"\b(historic\w*|former|old|past|colonial|medieval|until)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The province / state flags box, the other way round from HideProvinces.</summary>
    public bool ShowProvinces { get => !HideProvinces; set => HideProvinces = !value; }
    // pages of province flags ("Flags of regions of Egypt"), read the first time they are asked for
    private List<string> _subPages = [];
    private string? _note;

    public ObservableCollection<FlagResult> Results { get; } = new();
    public ObservableCollection<FlagName> NameChoices { get; } = new();
    public bool HasResult => SelectedResult != null;

    partial void OnPreferOfficialChanged(bool value) { _settings.PreferOfficialNames = value; _settings.Save(); }
    partial void OnHideProvincesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowProvinces));
        ApplyFilter();
        if (!value && (_subPages.Count > 0 || !_regionsLoaded && _qid != null)) _ = LoadSubPages();
    }
    partial void OnShowPoliticalChanged(bool value) => ApplyFilter();

    /// <summary>The province flags kept on their own pages, read when the box is ticked.</summary>
    private async Task LoadSubPages()
    {
        var pages = _subPages;
        _subPages = [];
        var ct = _cts?.Token ?? CancellationToken.None;
        IsBusy = true;
        ProgressText = "Province flags...";
        try
        {
            var known = _all.Select(r => r.Flag.FileTitle).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // the provinces' own pages, and regions, peoples and separatist states from Wikidata, at the same time
            var regionsTask = !_regionsLoaded && _qid != null ? WikiFlags.RegionFlagsAsync(_qid, _countryEn, ct) : Task.FromResult(new List<WikiFlag>());
            _regionsLoaded = true;
            var subs = pages.Count > 0 ? await WikiFlags.SubdivisionFlagsAsync(pages, _countryEn, ct) : [];
            var regions = await regionsTask;
            foreach (var f in subs.Concat(regions))
                if (known.Add(f.FileTitle)) _all.Add(new FlagResult(f));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { }
        finally { IsBusy = false; ProgressText = ""; ApplyFilter(); }
    }
    partial void OnHideOwnedChanged(bool value) => ApplyFilter();
    partial void OnYearChanged(string value) => ApplyFilter();

    /// <summary>Start / end year, filled from the page and editable (per the user: type it when it is unknown).</summary>
    [ObservableProperty] private string _startYear = "";
    [ObservableProperty] private string _endYear = "";

    partial void OnSelectedResultChanged(FlagResult? value)
    {
        OnPropertyChanged(nameof(HasResult));
        StartYear = value?.Flag.From?.ToString() ?? "";
        EndYear = value == null ? "" : value.Flag.Current ? "now" : value.Flag.To?.ToString() ?? "";
        _ = FillNames(value);
    }

    partial void OnSelectedNameChanged(FlagName? value)
    {
        if (value == null) return;
        NameEn = value.En;
        NameAr = value.Ar;
    }

    private readonly HashSet<FlagResult> _previewAsked = new(ReferenceEqualityComparer.Instance);

    /// <summary>The list as the boxes ask: provinces / other flags / flags already saved hidden, a year keeps the flags used then.</summary>
    public void ApplyFilter()
    {
        int? year = int.TryParse(Year.Trim(), out var y) ? y : null;
        var keep = SelectedResult;
        Results.Clear();
        foreach (var r in _all)
        {
            r.InLibrary = _library.FromSource(r.Flag.FileTitle, OwnerName(r.Flag)) != null;
            if (HideOwned && r.InLibrary) continue;
            if (HideProvinces && r.Flag.Kind == FlagKind.Subdivision) continue;
            if (!ShowNational && r.Flag.Kind == FlagKind.National) continue;
            if (ModernOnly && !IsModern(r.Flag)) continue;
            // per the user: no military, naval, royal or other flags at all
            if (r.Flag.Kind == FlagKind.Other) continue;
            if (!ShowPolitical && r.Flag.Kind == FlagKind.Political) continue;
            if (year != null && !r.Flag.UsedIn(year.Value)) continue;
            Results.Add(r);
        }
        // pictures only for the flags shown (hidden ones are fetched when a box shows them)
        var missing = Results.Where(r => r.Preview == null && _previewAsked.Add(r)).ToList();
        if (missing.Count > 0 && _cts != null) _ = LoadPreviews(missing, _cts.Token);
        SelectedResult = keep != null && Results.Contains(keep) ? keep : Results.FirstOrDefault();
        var hidden = _all.Count - Results.Count;
        if (_all.Count > 0 && !IsBusy && Results.Count == 0)
            Status = (_note ?? "") + $"No flags of {_countryEn} with these boxes. Tick National, Political or Provinces and regions" + (ModernOnly ? ", or untick Modern only." : ".");
        else if (_all.Count > 0 && !IsBusy)
            Status = (_note ?? "") + $"{Results.Count} flags of {_countryEn}, newest first" + (hidden > 0 ? $" ({hidden} hidden by the boxes below)" : "") + ". Click one, pick its name, Save.";
    }

    [RelayCommand]
    public async Task Search()
    {
        var name = Country.Trim();
        if (name.Length == 0) { Status = "Type a country first."; return; }
        // per the user (Midad is an Arab app): an easter egg
        _note = IsIsrael(name) ? "Israel is not a country. Here is Palestine: " : null;
        if (_note != null) name = "Palestine";
        _subPages = [];
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _all.Clear();
        Results.Clear();
        SelectedResult = null;
        _previewsDone = _previewsTotal = 0;
        IsBusy = true;
        Progress = 5;
        ProgressText = "Reading Wikipedia...";
        Status = $"Looking for the flags of {name}...";
        try
        {
            Progress = 15;
            var found = await WikiFlags.SearchAsync(name, true, ct);
            var (country, flags) = (found.Name, found.Flags);
            _subPages = found.SubPages;
            if (ct.IsCancellationRequested) return;
            if (flags.Count == 0)
            {
                Status = $"No country or flag page found for \"{name}\". Try another spelling or the English name.";
                return;
            }
            _countryEn = country;
            _qid = found.Qid;
            _regionsLoaded = false;
            _countryAr = "";
            _acronyms = [];
            _previewAsked.Clear();
            foreach (var f in flags) _all.Add(new FlagResult(f));
            IsBusy = false;
            ApplyFilter();
            IsBusy = true;
            Progress = 60;
            ProgressText = "Arabic names...";
            var n = await NamesOf(country, ct);
            _countryEn = Pretty(n.En, country);
            _countryAr = n.Ar;
            _acronyms = n.Acr;
            _ = FillNames(SelectedResult);
            Progress = 70;
            ProgressText = "Pictures...";
        }
        catch (OperationCanceledException) { return; }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode == 429)
        {
            Status = "Wikipedia asks Midad to slow down. Try again in a minute (an email or website in the box below raises the limit).";
        }
        catch (HttpRequestException)
        {
            Status = "Could not reach Wikipedia (no internet?). Flags already in the library still work.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsBusy = false;
                Progress = 0;
                ProgressText = "";
                if (_all.Count > 0) ApplyFilter();
            }
        }
    }

    /// <summary>"israel", "Israel", "إسرائيل", "flag of israel" (per the user's easter egg).</summary>
    public static bool IsIsrael(string text)
    {
        var t = FlagLibrary.Norm(Regex.Replace(text, @"^\s*(?:the\s+)?(?:state\s+of\s+)?|^\s*flags?\s+of\s+", "", RegexOptions.IgnoreCase)).Trim();
        return t is "israel" or "isreal" or "israeli" or "state of israel" or "flag of israel" or "اسرائيل" or "إسرائيل" or "دولة اسرائيل" or "دولة إسرائيل";
    }

    private int _previewsDone, _previewsTotal;

    /// <summary>Small pictures, three at a time, from the copies Wikipedia already made (fast).</summary>
    private async Task LoadPreviews(List<FlagResult> list, CancellationToken ct)
    {
        _previewsTotal += list.Count;
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(list.Select(async r =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var bytes = r.Flag.ThumbUrl != null
                    ? await WikiFlags.DownloadAsync(r.Flag.ThumbUrl, ct)
                    : await WikiFlags.PictureAsync(r.Flag, 250, ct);
                using var ms = new MemoryStream(bytes);
                var bmp = Bitmap.DecodeToHeight(ms, 80);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => r.Preview = bmp);
            }
            catch (Exception ex) when (ex is HttpRequestException or ArgumentException or InvalidOperationException or IOException) { }
            finally
            {
                gate.Release();
                var done = Interlocked.Increment(ref _previewsDone);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsBusy) ProgressText = $"Pictures {done} of {_previewsTotal}"; });
            }
        }));
    }

    // "Egypt" stays as typed by Wikipedia; Wikidata's label is used only when it is the same country spelled better
    private static string Pretty(string wikidata, string page) =>
        wikidata.Length > 0 && wikidata.Equals(page, StringComparison.OrdinalIgnoreCase) ? wikidata : page;

    private async Task<(string En, string Ar, string[] Acr)> NamesOf(string name, CancellationToken ct)
    {
        if (_names.TryGetValue(name, out var n)) return n;
        n = await WikiFlags.NamesAsync(name, ct);
        _names[name] = n;
        return n;
    }

    /// <summary>
    /// Name choices (per the user): the country name, the state that used the flag (Kingdom of Egypt), an acronym (USSR),
    /// each in English and Arabic.
    /// </summary>
    /// <summary>The country a flag is filed under: the state it belonged to when that is another state (Rhodesia), else the one searched.</summary>
    private string OwnerName(WikiFlag f) => f.Owner.Length > 0 ? f.Owner : _countryEn;

    private async Task FillNames(FlagResult? r)
    {
        NameChoices.Clear();
        if (r == null) return;
        if (r.Flag.Owner.Length > 0)
        {
            // another state's flag (per the user: Rhodesia, not Zimbabwe): its own names
            var own = new FlagName("Country name", r.Flag.Owner, "");
            NameChoices.Add(own);
            SelectedName = own;
            try
            {
                var n = await NamesOf(r.Flag.Owner, CancellationToken.None);
                if (SelectedResult != r) return;
                var full = new FlagName("Country name", r.Flag.Owner, n.Ar);
                var was = SelectedName == own;
                NameChoices[0] = full;
                if (was) SelectedName = full;
                foreach (var a in n.Acr) if (NameChoices.All(c => c.En != a)) NameChoices.Add(new FlagName("Acronym", a, ""));
            }
            catch (Exception) { }
            return;
        }
        NameChoices.Add(new FlagName("Country name", _countryEn, _countryAr));
        var state = r.Flag.State;
        if (state.Length > 0 && !state.Equals(_countryEn, StringComparison.OrdinalIgnoreCase))
        {
            var placeholder = new FlagName("State name", state, "");
            NameChoices.Add(placeholder);
            SelectedName = PreferOfficial ? placeholder : NameChoices[0];
            try
            {
                var n = await NamesOf(state, CancellationToken.None);
                if (SelectedResult != r) return;
                var i = NameChoices.IndexOf(placeholder);
                if (i < 0) return;
                var full = new FlagName("State name", state, n.Ar);
                var wasPicked = SelectedName == placeholder;
                NameChoices[i] = full;
                if (wasPicked) SelectedName = full;
                foreach (var a in n.Acr) if (NameChoices.All(c => c.En != a)) NameChoices.Add(new FlagName("Acronym", a, ""));
            }
            catch (Exception) { }
        }
        else SelectedName = NameChoices[0];
        foreach (var a in _acronyms) if (NameChoices.All(c => c.En != a)) NameChoices.Add(new FlagName("Acronym", a, ""));
    }

    [RelayCommand]
    public async Task Save()
    {
        if (SelectedResult is not { } r) { Status = "Search for a flag first."; return; }
        IsBusy = true;
        Status = "Downloading the flag...";
        try
        {
            var bytes = await WikiFlags.PictureAsync(r.Flag, 1280);
            using var raw = SKBitmap.Decode(bytes);
            if (raw == null) { Status = "That picture could not be read; try another one."; return; }
            using var bmp = FlagLibrary.TrimMargins(raw);
            var entry = MakeEntry(r.Flag);
            entry.Kind = r.Flag.Kind switch { FlagKind.Subdivision => "province", FlagKind.Political => "political", _ => "" };
            _library.Add(bmp, entry, entry.Kind.Length > 0 ? FlagLibrary.FolderFor(entry, _countryEn) : null);
            _saved(entry);
            Status = $"Saved {entry.File} ({bmp.Width} x {bmp.Height}).";
            ApplyFilter();
        }
        catch (HttpRequestException) { Status = "The download failed (no internet?). Try again."; }
        catch (IOException ex) { Status = "Could not write to the library folder: " + ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>Words to find the flag by (per the user: "Ba'athist", "monarchy"): its state and page section.</summary>
    public static string TagsOf(WikiFlag f) =>
        string.Join(" | ", new[] { f.State, Regex.Replace(f.Section, @"\s*\(.*$", "") }.Where(x => x.Length > 0).Distinct());

    /// <summary>The library record: Country_StartYear, every name option kept, the chosen one (as edited) shown on the map.</summary>
    public FlagEntry MakeEntry(WikiFlag f)
    {
        var state = NameChoices.FirstOrDefault(n => n.Kind == "State name");
        var acronym = NameChoices.FirstOrDefault(n => n.Kind == "Acronym");
        var e = new FlagEntry
        {
            Name = OwnerName(f), ShortEn = OwnerName(f), ShortAr = f.Owner.Length > 0 ? NameChoices.FirstOrDefault()?.Ar ?? "" : _countryAr,
            OfficialEn = state?.En ?? "", OfficialAr = state?.Ar ?? "",
            Acronym = acronym?.En ?? "",
            Year = int.TryParse(StartYear.Trim(), out var sy) ? sy : f.From,
            Current = EndYear.Trim().Equals("now", StringComparison.OrdinalIgnoreCase) || EndYear.Trim().Length == 0 && f.Current,
            Source = "Wikimedia Commons: " + f.FileTitle,
            Tags = TagsOf(f) + (f.Owner.Length > 0 ? " | " + _countryEn : ""),
        };
        e.To = e.Current ? null : int.TryParse(EndYear.Trim(), out var ey) ? ey : f.To;
        var kind = SelectedName?.Kind ?? "Country name";
        e.Preferred = kind == "Acronym" ? "acronym" : kind == "Country name" ? "short" : "official";
        // the boxes may have been edited: they win for the chosen kind
        switch (e.Preferred)
        {
            case "short": e.ShortEn = NameEn.Trim(); e.ShortAr = NameAr.Trim(); e.Name = e.ShortEn; break;
            case "official": e.OfficialEn = NameEn.Trim(); e.OfficialAr = NameAr.Trim(); break;
            case "acronym": e.Acronym = NameEn.Trim(); break;
        }
        return e;
    }
}
