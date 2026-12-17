using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>One flag in the library folder: its picture file and the names it can show (English and Arabic).</summary>
public sealed class FlagEntry
{
    public string File { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The year the flag was first used (per the user: files are Country_StartYear.png).</summary>
    public int? Year { get; set; }
    /// <summary>The last year it was used; null = until the next flag of the same country, or still in use.</summary>
    public int? To { get; set; }
    /// <summary>Still in use today.</summary>
    public bool Current { get; set; }
    public string ShortEn { get; set; } = "";
    public string ShortAr { get; set; } = "";
    public string OfficialEn { get; set; } = "";
    public string OfficialAr { get; set; } = "";
    public string Acronym { get; set; } = "";
    /// <summary>Which name the map shows: "short", "official" or "acronym".</summary>
    public string Preferred { get; set; } = "short";
    public string? Qid { get; set; }
    public string? Source { get; set; }
    /// <summary>Other names to find it by (per the user: "Ba'athist", "monarchy"): the state and page section it came from.</summary>
    public string Tags { get; set; } = "";
    /// <summary>"" for a national flag, "province" (provinces, regions, peoples, separatist states) or "political".</summary>
    public string Kind { get; set; } = "";

    private string? _search;
    /// <summary>All its names and tags, lower case, without apostrophes or accents (built once, for fast search).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SearchText => _search ??= FlagLibrary.Norm(string.Join(" | ", Name, ShortEn, ShortAr, OfficialEn, OfficialAr, Acronym, Tags,
        FlagLibrary.Synonyms(OfficialEn + " " + Tags)));

    /// <summary>The name to draw on the map in this language.</summary>
    public string Display(bool arabic) => (Preferred, arabic) switch
    {
        ("official", false) when OfficialEn.Length > 0 => OfficialEn,
        ("official", true) when OfficialAr.Length > 0 => OfficialAr,
        ("acronym", false) when Acronym.Length > 0 => Acronym,
        (_, true) when ShortAr.Length > 0 => ShortAr,
        _ => ShortEn.Length > 0 ? ShortEn : Name,
    };

    public string YearText => Year?.ToString() ?? "";

    /// <summary>Same country (any of its names), for working out when a flag ended.</summary>
    public string CountryKey => (Name.Length > 0 ? Name : ShortEn).Trim().ToLowerInvariant();
}

/// <summary>
/// The user's flag library (per the user): a folder of PNGs named "Name_Year.png" that grows over time,
/// plus midad-flags.json with each flag's names. PNGs dropped in by hand show up with the name from the file name.
/// </summary>
public sealed class FlagLibrary
{
    public const string IndexFile = "midad-flags.json";
    private static readonly Regex FileName = new(@"^(?<name>.+?)(?:_(?<year>-?\d{1,4}))?$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Folder { get; }
    public List<FlagEntry> Entries { get; } = new();

    public FlagLibrary(string folder) { Folder = folder; Reload(); }

    /// <summary>Reads the index and picks up PNGs added to the folder by hand.</summary>
    public void Reload()
    {
        Entries.Clear();
        _starts = null;
        if (!Directory.Exists(Folder)) return;
        var index = Path.Combine(Folder, IndexFile);
        var known = new Dictionary<string, FlagEntry>(StringComparer.OrdinalIgnoreCase);
        if (System.IO.File.Exists(index))
        {
            try
            {
                foreach (var e in JsonSerializer.Deserialize<List<FlagEntry>>(System.IO.File.ReadAllText(index)) ?? [])
                    known[e.File] = e;
            }
            catch (JsonException) { }
        }
        // per the user: one folder per state (Egypt/Egypt_1984.png), provinces in its Provinces folder
        foreach (var path in Directory.EnumerateFiles(Folder, "*.png", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.GetRelativePath(Folder, path).Replace('\\', '/');
            if (!known.TryGetValue(file, out var e))
            {
                var m = FileName.Match(Path.GetFileNameWithoutExtension(path));
                var name = m.Groups["name"].Value.Replace('_', ' ').Trim();
                e = new FlagEntry
                {
                    File = file, Name = name, ShortEn = name,
                    Year = int.TryParse(m.Groups["year"].Value, out var y) ? y : null,
                };
            }
            Entries.Add(e);
        }
    }

    public string PathOf(FlagEntry e) => Path.Combine(Folder, e.File);

    private Dictionary<string, int[]>? _starts;
    /// <summary>Start years per country, sorted (rebuilt after the list changes).</summary>
    // forms of a flag (state flag, civil flag, vertical) do not end the main flag
    private static bool IsForm(FlagEntry e) => e.Source != null && WikiFlags.IsVariant(e.Source);

    private Dictionary<string, int[]> Starts => _starts ??= Entries.Where(e => e.Year != null && !IsForm(e)).GroupBy(e => e.CountryKey)
        .ToDictionary(g => g.Key, g => g.Select(e => e.Year!.Value).Distinct().OrderBy(y => y).ToArray());

    /// <summary>
    /// The last year a flag was used: its own end year, else the year before the next flag of the same country
    /// started, else today (a country's newest flag).
    /// </summary>
    public int? EndOf(FlagEntry e)
    {
        if (e.To != null) return e.To;
        if (e.Year is not { } y) return null;
        var next = Starts.TryGetValue(e.CountryKey, out var ys) ? ys.FirstOrDefault(v => v > y) : 0;
        return next != 0 ? next - 1 : DateTime.Now.Year;
    }

    private bool IsNewest(FlagEntry e) => e.Year is { } y && (!Starts.TryGetValue(e.CountryKey, out var ys) || ys[^1] <= y);

    /// <summary>"1922 to 1958", "1984 to now" (per the user: show the period, not the name, when browsing one country).</summary>
    public string PeriodOf(FlagEntry e)
    {
        if (e.Year == null) return "year unknown";
        var end = EndOf(e);
        // per the user: only today's flag is "to now"; an old flag saved as current ends when the next one began
        var now = e.To == null && IsNewest(e);
        return now ? $"{e.Year} to now" : end == null || end <= e.Year ? $"{e.Year}" : $"{e.Year} to {end}";
    }

    /// <summary>Used in that year (start year up to its end).</summary>
    public bool InUse(FlagEntry e, int year) => e.Year != null && e.Year <= year && (EndOf(e) ?? e.Year) >= year;

    /// <summary>Lower case, no apostrophes ("Ba'athist" = "baathist"), no accents, for searching.</summary>
    public static string Norm(string s)
    {
        var d = s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (c is '\'' or '’' or '‘' or 'ʼ' or 'ʻ' or '`' or '´') continue;
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark && c < 0x600) continue;
            sb.Append(c == '-' ? ' ' : c);
        }
        return sb.ToString();
    }

    /// <summary>Plain words for kinds of state (per the user: "monarchy" finds the kingdoms, sultanates, ...).</summary>
    public static string Synonyms(string text)
    {
        var t = text.ToLowerInvariant();
        var extra = new List<string>();
        if (Regex.IsMatch(t, @"kingdom|king\b|sultan|emirate|emir\b|empire|imperial|khedivate|khedive|monarch|dynasty|shah|tsar|czar|principality|duchy|royal|caliphate|khanate|reich"))
            extra.Add("monarchy royal");
        if (t.Contains("republic")) extra.Add("republic");
        if (Regex.IsMatch(t, @"mandate|protectorate|colony|colonial|occupation|occupied|dominion|provisional authority")) extra.Add("colonial mandate occupation");
        if (Regex.IsMatch(t, @"soviet|socialist|communist|people's republic")) extra.Add("communist socialist");
        return string.Join(' ', extra);
    }

    public void Changed() => _starts = null;

    /// <summary>Takes a flag out of the library (its picture goes to the Recycle Bin).</summary>
    public void Remove(FlagEntry e)
    {
        var path = PathOf(e);
        if (System.IO.File.Exists(path))
        {
            if (OperatingSystem.IsWindows())
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else System.IO.File.Delete(path);
        }
        Entries.Remove(e);
        _starts = null;
        SaveIndex();
    }

    /// <summary>
    /// Search by country name and / or year, both in one box (per the user): "egypt" gives every Egyptian flag,
    /// newest first; "1930" gives the flags in use in 1930, one country after another; "egypt 1950" that one.
    /// Names, state names and tags match, in English or Arabic, apostrophes ignored ("baath" finds Ba'athist Iraq).
    /// </summary>
    public IEnumerable<FlagEntry> Filter(string? text)
    {
        var words = Norm(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var years = words.Select(w => int.TryParse(w, out var y) ? (int?)y : null).Where(y => y != null).Select(y => y!.Value).ToList();
        var names = words.Where(w => !int.TryParse(w, out _)).ToList();
        var hits = Entries.Where(e =>
            (years.Count == 0 || years.Any(y => InUse(e, y))) &&
            names.All(n => e.SearchText.Contains(n, StringComparison.Ordinal)));
        return names.Count > 0 && years.Count == 0
            ? hits.OrderBy(e => e.CountryKey).ThenByDescending(e => e.Year ?? int.MinValue)
            : hits.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Year ?? int.MinValue);
    }

    /// <summary>The flag already saved from this web file, if any (per the user: hide flags already downloaded).</summary>
    public FlagEntry? FromSource(string fileTitle, string? country = null) =>
        Entries.FirstOrDefault(e => e.Source != null && e.Source.EndsWith(": " + fileTitle, StringComparison.OrdinalIgnoreCase)
            && (country == null || e.Name.Equals(country, StringComparison.OrdinalIgnoreCase) || e.ShortEn.Equals(country, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The folder a flag goes in: its state's (Egypt), or the country's Provinces / Political folder.</summary>
    public static string FolderFor(FlagEntry e, string? country = null) =>
        e.Kind switch
        {
            "province" => Safe(country ?? e.Name) + "/Provinces",
            "political" => Safe(country ?? e.Name) + "/Political",
            _ => Safe(e.Name.Length > 0 ? e.Name : e.ShortEn),
        };

    /// <summary>
    /// Saves a flag picture as "Folder/Country_StartYear.png" (a number is added when that file exists) and records its
    /// names. Folder: see FolderFor.
    /// </summary>
    public FlagEntry Add(SKBitmap picture, FlagEntry entry, string? folder = null)
    {
        Reload(); // another Midad (or a download running in the background) may have added flags since
        if (entry.Name.Length == 0) entry.Name = entry.ShortEn;
        folder ??= FolderFor(entry);
        Directory.CreateDirectory(Path.Combine(Folder, folder));
        var stem = folder + "/" + Safe(entry.ShortEn.Length > 0 ? entry.ShortEn : entry.Name) + (entry.Year is { } y ? "_" + y : "");
        var file = stem + ".png";
        for (var i = 2; System.IO.File.Exists(Path.Combine(Folder, file)); i++) file = $"{stem} ({i}).png";
        using (var data = picture.Encode(SKEncodedImageFormat.Png, 100))
        using (var fs = System.IO.File.Create(Path.Combine(Folder, file)))
            data.SaveTo(fs);
        entry.File = file;
        Entries.Add(entry);
        _starts = null;
        SaveIndex();
        return entry;
    }

    /// <summary>Changes the start year and renames the file to match (Country_StartYear.png).</summary>
    public void SetYear(FlagEntry e, int? year)
    {
        e.Year = year;
        var dir = Path.GetDirectoryName(e.File)?.Replace('\\', '/') ?? "";
        var stem = (dir.Length > 0 ? dir + "/" : "") + Safe(e.ShortEn.Length > 0 ? e.ShortEn : e.Name) + (year is { } y ? "_" + y : "");
        var file = stem + ".png";
        for (var i = 2; !file.Equals(e.File, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(Path.Combine(Folder, file)); i++) file = $"{stem} ({i}).png";
        if (!file.Equals(e.File, StringComparison.OrdinalIgnoreCase))
        {
            System.IO.File.Move(Path.Combine(Folder, e.File), Path.Combine(Folder, file));
            e.File = file;
        }
        _starts = null;
        SaveIndex();
    }

    /// <summary>Moves flags lying loose in the library folder into their state's folder (Egypt_1984.png to Egypt/).</summary>
    public int Organize()
    {
        var moved = 0;
        foreach (var e in Entries.Where(e => !e.File.Contains('/')).ToList())
        {
            var dir = FolderFor(e);
            var target = dir + "/" + e.File;
            if (System.IO.File.Exists(Path.Combine(Folder, target))) continue;
            Directory.CreateDirectory(Path.Combine(Folder, dir));
            System.IO.File.Move(Path.Combine(Folder, e.File), Path.Combine(Folder, target));
            e.File = target;
            moved++;
        }
        if (moved > 0) SaveIndex();
        return moved;
    }

    public void SaveIndex()
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, IndexFile);
        System.IO.File.WriteAllText(path + ".part", JsonSerializer.Serialize(Entries, Json));
        System.IO.File.Move(path + ".part", path, true);
    }

    private static string Safe(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, ' ');
        return s.Replace('_', ' ').Trim();
    }

    /// <summary>
    /// Trims see-through margins (alpha above 15, plus 2 px), so a country-shaped picture is measured by its shape;
    /// a rectangular flag stays as it is.
    /// </summary>
    public static SKBitmap TrimMargins(SKBitmap src)
    {
        int minX = src.Width, minY = src.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < src.Height; y++)
        for (var x = 0; x < src.Width; x++)
            if (src.GetPixel(x, y).Alpha > 15)
            {
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        if (maxX < 0) return src.Copy();
        minX = Math.Max(0, minX - 2); minY = Math.Max(0, minY - 2);
        maxX = Math.Min(src.Width - 1, maxX + 2); maxY = Math.Min(src.Height - 1, maxY + 2);
        var dst = new SKBitmap(maxX - minX + 1, maxY - minY + 1, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var c = new SKCanvas(dst);
        c.Clear(SKColors.Transparent);
        c.DrawBitmap(src, -minX, -minY);
        return dst;
    }
}
