using System.Text.Json;

namespace Midad.Engine;

/// <summary>Midad's own settings (not per map): %LOCALAPPDATA%\Midad\settings.json.</summary>
public sealed class AppSettings
{
    public string? FlagLibrary { get; set; }
    /// <summary>New flags show their official state name by default (per the user: an option when adding flags).</summary>
    public bool PreferOfficialNames { get; set; }
    /// <summary>Email or website sent to Wikipedia with flag downloads (optional; makes them about 20 times faster).</summary>
    public string? WebContact { get; set; }
    /// <summary>The flag library's year box follows the active era ("1990" shows the flags of 1990).</summary>
    public bool FlagYearFollowsEra { get; set; }
    /// <summary>Where Batch Export wrote its PNGs last time.</summary>
    public string? BatchExportFolder { get; set; }
    /// <summary>Batch Export languages ticked last time.</summary>
    public bool BatchEnglish { get; set; } = true;
    public bool BatchArabic { get; set; } = true;

    public static string Dir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midad");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The flag folder when none was chosen (per the user: inside Midad's own folder, so the library goes along
    /// when Midad is given to someone): midad\flags; a copy of Midad elsewhere uses the "flags" folder found
    /// walking up from the program, else one next to the program.
    /// </summary>
    public static string DefaultFlagFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (d.Name.Equals("midad", StringComparison.OrdinalIgnoreCase) || Directory.Exists(Path.Combine(d.FullName, "flags")))
                return Path.Combine(d.FullName, "flags");
        return Path.Combine(AppContext.BaseDirectory, "flags");
    }
}
