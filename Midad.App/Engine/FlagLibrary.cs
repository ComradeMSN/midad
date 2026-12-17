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
        foreach (var path in Directory.EnumerateFiles(Folder, "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.GetFileName(path);
            if (!known.TryGetValue(file, out var e))
            {
                var m = FileName.Match(Path.GetFileNameWithoutExtension(file));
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

    /// <summary>
    /// The last year a flag was used: its own end year, else the year before the next flag of the same country
    /// started, else today (a country's newest flag).
    /// </summary>
    public int? EndOf(FlagEntry e)
    {
        if (e.To != null) return e.To;
        if (e.Year == null) return null;
        if (e.Current) return DateTime.Now.Year;
        var next = Entries.Where(o => o.CountryKey == e.CountryKey && o.Year > e.Year).Min(o => o.Year);
        return next != null ? next - 1 : DateTime.Now.Year;
    }

    /// <summary>"1922 to 1958", "1984 to now" (per the user: show the period, not the name, when browsing one country).</summary>
    public string PeriodOf(FlagEntry e)
    {
        if (e.Year == null) return "";
        var end = EndOf(e);
        var now = e.Current || (e.To == null && end == DateTime.Now.Year && !Entries.Any(o => o.CountryKey == e.CountryKey && o.Year > e.Year));
        return now ? $"{e.Year} to now" : end == null || end <= e.Year ? $"{e.Year}" : $"{e.Year} to {end}";
    }

    /// <summary>Used in that year (start year up to its end).</summary>
    public bool InUse(FlagEntry e, int year) => e.Year != null && e.Year <= year && (EndOf(e) ?? e.Year) >= year;

    /// <summary>
    /// Search by country name and / or year, both in one box (per the user): "egypt" gives every Egyptian flag,
    /// newest first; "1930" gives the flags in use in 1930, one country after another; "egypt 1950" that one.
    /// Names match in English or Arabic.
    /// </summary>
    public IEnumerable<FlagEntry> Filter(string? text)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var years = words.Select(w => int.TryParse(w, out var y) ? (int?)y : null).Where(y => y != null).Select(y => y!.Value).ToList();
        var names = words.Where(w => !int.TryParse(w, out _)).ToList();
        var hits = Entries.Where(e =>
            (years.Count == 0 || years.Any(y => InUse(e, y))) &&
            names.All(n => new[] { e.Name, e.ShortEn, e.ShortAr, e.OfficialEn, e.OfficialAr, e.Acronym }
                .Any(s => s.Contains(n, StringComparison.OrdinalIgnoreCase))));
        return names.Count > 0 && years.Count == 0
            ? hits.OrderByDescending(e => e.Year ?? int.MinValue).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            : hits.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Year ?? int.MinValue);
    }

    /// <summary>The flag already saved from this web file, if any (per the user: hide flags already downloaded).</summary>
    public FlagEntry? FromSource(string fileTitle) =>
        Entries.FirstOrDefault(e => e.Source != null && e.Source.EndsWith(": " + fileTitle, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves a flag picture as "Country_StartYear.png" (a number is added when that file exists) and records its names.</summary>
    public FlagEntry Add(SKBitmap picture, FlagEntry entry)
    {
        Directory.CreateDirectory(Folder);
        Reload(); // another Midad (or a download running in the background) may have added flags since
        var stem = Safe(entry.ShortEn.Length > 0 ? entry.ShortEn : entry.Name) + (entry.Year is { } y ? "_" + y : "");
        var file = stem + ".png";
        for (var i = 2; System.IO.File.Exists(Path.Combine(Folder, file)); i++) file = $"{stem} ({i}).png";
        using (var data = picture.Encode(SKEncodedImageFormat.Png, 100))
        using (var fs = System.IO.File.Create(Path.Combine(Folder, file)))
            data.SaveTo(fs);
        entry.File = file;
        if (entry.Name.Length == 0) entry.Name = entry.ShortEn;
        Entries.Add(entry);
        SaveIndex();
        return entry;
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
