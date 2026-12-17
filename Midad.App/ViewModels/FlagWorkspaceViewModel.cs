using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>A flag found on the web, with its small picture.</summary>
public partial class FlagResult : ObservableObject
{
    public FlagResult(WikiFlag f) { Flag = f; }
    public WikiFlag Flag { get; }
    /// <summary>"1922 to 1958": the period is the title (per the user: you know the country, the years tell them apart).</summary>
    public string Title => Flag.Period.Length > 0 ? Flag.Period : "years unknown";
    public string Subtitle => Flag.State;
    public string Tip => $"{Flag.FileTitle}\n{Flag.Caption}".Trim();
    public string KindText => Flag.Kind switch { FlagKind.Subdivision => "province / city", FlagKind.Other => "other flag", _ => "" };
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
    [ObservableProperty] private bool _showOther;

    public ObservableCollection<FlagResult> Results { get; } = new();
    public ObservableCollection<FlagName> NameChoices { get; } = new();
    public bool HasResult => SelectedResult != null;

    partial void OnPreferOfficialChanged(bool value) { _settings.PreferOfficialNames = value; _settings.Save(); }
    partial void OnHideProvincesChanged(bool value) => ApplyFilter();
    partial void OnHideOwnedChanged(bool value) => ApplyFilter();
    partial void OnShowOtherChanged(bool value) => ApplyFilter();
    partial void OnYearChanged(string value) => ApplyFilter();

    partial void OnSelectedResultChanged(FlagResult? value)
    {
        OnPropertyChanged(nameof(HasResult));
        _ = FillNames(value);
    }

    partial void OnSelectedNameChanged(FlagName? value)
    {
        if (value == null) return;
        NameEn = value.En;
        NameAr = value.Ar;
    }

    /// <summary>The list as the boxes ask: provinces / other flags / flags already saved hidden, a year keeps the flags used then.</summary>
    public void ApplyFilter()
    {
        int? year = int.TryParse(Year.Trim(), out var y) ? y : null;
        var keep = SelectedResult;
        Results.Clear();
        foreach (var r in _all)
        {
            r.InLibrary = _library.FromSource(r.Flag.FileTitle) != null;
            if (HideOwned && r.InLibrary) continue;
            if (HideProvinces && r.Flag.Kind == FlagKind.Subdivision) continue;
            if (!ShowOther && r.Flag.Kind == FlagKind.Other) continue;
            if (year != null && !(r.Flag.From <= year && (r.Flag.To ?? (r.Flag.Current ? DateTime.Now.Year : r.Flag.From)) >= year)) continue;
            Results.Add(r);
        }
        SelectedResult = keep != null && Results.Contains(keep) ? keep : Results.FirstOrDefault();
        var hidden = _all.Count - Results.Count;
        if (_all.Count > 0 && !IsBusy)
            Status = $"{Results.Count} flags of {_countryEn}, newest first" + (hidden > 0 ? $" ({hidden} hidden by the boxes below)" : "") + ". Click one, pick its name, Save.";
    }

    [RelayCommand]
    public async Task Search()
    {
        var name = Country.Trim();
        if (name.Length == 0) { Status = "Type a country first."; return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _all.Clear();
        Results.Clear();
        SelectedResult = null;
        IsBusy = true;
        Progress = 5;
        ProgressText = "Reading Wikipedia...";
        Status = $"Looking for the flags of {name}...";
        try
        {
            var (country, flags) = await WikiFlags.FetchAsync(name, ct);
            if (ct.IsCancellationRequested) return;
            if (flags.Count == 0)
            {
                Status = $"Wikipedia has no \"Flag of {name}\" page. Try the English name or another spelling (Soviet Union, Ottoman Empire).";
                return;
            }
            _countryEn = country;
            _countryAr = "";
            _acronyms = [];
            foreach (var f in flags) _all.Add(new FlagResult(f));
            Progress = 20;
            ProgressText = "Arabic names...";
            var n = await NamesOf(country, ct);
            _countryEn = Pretty(n.En, country);
            _countryAr = n.Ar;
            _acronyms = n.Acr;
            IsBusy = false;
            ApplyFilter();
            IsBusy = true;
            // pictures: the shown ones first, then the hidden ones
            var order = Results.Concat(_all.Except(Results)).ToList();
            for (var i = 0; i < order.Count; i++)
            {
                Progress = 25 + 75.0 * i / order.Count;
                ProgressText = $"Pictures {i + 1} of {order.Count}";
                try
                {
                    var bytes = await WikiFlags.PictureAsync(order[i].Flag, 250, ct);
                    using var ms = new MemoryStream(bytes);
                    order[i].Preview = Bitmap.DecodeToHeight(ms, 80);
                }
                catch (Exception ex) when (ex is HttpRequestException or ArgumentException or InvalidOperationException or IOException) { }
            }
        }
        catch (OperationCanceledException) { return; }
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
    private async Task FillNames(FlagResult? r)
    {
        NameChoices.Clear();
        if (r == null) return;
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
            _library.Add(bmp, entry);
            _saved(entry);
            Status = $"Saved {entry.File} ({bmp.Width} x {bmp.Height}).";
            ApplyFilter();
        }
        catch (HttpRequestException) { Status = "The download failed (no internet?). Try again."; }
        catch (IOException ex) { Status = "Could not write to the library folder: " + ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>The library record: Country_StartYear, every name option kept, the chosen one (as edited) shown on the map.</summary>
    public FlagEntry MakeEntry(WikiFlag f)
    {
        var state = NameChoices.FirstOrDefault(n => n.Kind == "State name");
        var acronym = NameChoices.FirstOrDefault(n => n.Kind == "Acronym");
        var e = new FlagEntry
        {
            Name = _countryEn, ShortEn = _countryEn, ShortAr = _countryAr,
            OfficialEn = state?.En ?? "", OfficialAr = state?.Ar ?? "",
            Acronym = acronym?.En ?? "",
            Year = f.From, To = f.Current ? null : f.To, Current = f.Current,
            Source = "Wikimedia Commons: " + f.FileTitle,
        };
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
