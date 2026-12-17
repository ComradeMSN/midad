using System.Text.Json;
using Avalonia.Threading;
using Midad.Engine;

namespace Midad.ViewModels;

/// <summary>
/// Unsaved changes (a * in the title, a question before closing or opening another map) and
/// autosave: every few minutes a recovery copy is written to %LOCALAPPDATA%\Midad\Autosave and
/// offered the next time Midad starts if it was not closed normally.
/// </summary>
public partial class MainWindowViewModel
{
    private IUndoCommand? _savedAt;
    private int _savedDepth;
    private UndoHistory? _dirtyHooked;
    private DateTime _lastEdit = DateTime.MinValue;
    private DispatcherTimer? _autosaveTimer;

    public static TimeSpan AutosaveEvery { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>Where recovery copies go (tests point this at a scratch folder).</summary>
    public static string AutosaveDir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midad", "Autosave");
    private static string AutosaveFile => Path.Combine(AutosaveDir, "recovery.midad");
    private static string AutosaveInfo => Path.Combine(AutosaveDir, "recovery.json");

    /// <summary>Changes since the map was opened or last saved.</summary>
    public bool IsDirty => Document.History.Last != _savedAt || Document.History.Done.Count != _savedDepth;

    public string WindowTitle => $"{(IsDirty ? "*" : "")}{DocTitle} - Midad";
    public string TabTitle => (IsDirty ? "*" : "") + DocTitle;

    private void WatchDirty()
    {
        if (_dirtyHooked != null) _dirtyHooked.Changed -= OnHistoryChangedDirty;
        _dirtyHooked = Document.History;
        Document.History.Changed += OnHistoryChangedDirty;
        MarkSaved();
    }

    private void OnHistoryChangedDirty()
    {
        _lastEdit = DateTime.UtcNow;
        RaiseDirty();
    }

    /// <summary>The current state is what is on disk.</summary>
    public void MarkSaved()
    {
        _savedAt = Document.History.Last;
        _savedDepth = Document.History.Done.Count;
        RaiseDirty();
    }

    private void RaiseDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(TabTitle));
    }

    partial void OnFilePathChanged(string? value) => RaiseDirty();

    // ---------------- Autosave ----------------

    private void StartAutosave()
    {
        _autosaveTimer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => _ = AutosaveTick());
        _autosaveTimer.Start();
    }

    private DateTime _lastAutosave = DateTime.UtcNow;

    private async Task AutosaveTick()
    {
        // Only when there is something new, nothing is running, and the user paused for 20 s.
        if (!IsDirty || IsBusy || _stroke != null || DateTime.UtcNow - _lastAutosave < AutosaveEvery
            || DateTime.UtcNow - _lastEdit < TimeSpan.FromSeconds(20)) return;
        await AutosaveNow();
    }

    /// <summary>Writes the recovery copy (painting waits while it is written).</summary>
    public async Task AutosaveNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            Directory.CreateDirectory(AutosaveDir);
            var doc = Document;
            await Task.Run(() => DocumentIO.SaveMidad(doc, AutosaveFile, ProgressFor("Autosaving a recovery copy")));
            await File.WriteAllTextAsync(AutosaveInfo, JsonSerializer.Serialize(new RecoveryInfo(FilePath, DocTitle, DateTime.Now)));
            _lastAutosave = DateTime.UtcNow;
            StatusMessage = $"Autosaved a recovery copy at {DateTime.Now:HH:mm}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Autosave failed: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    public sealed record RecoveryInfo(string? OriginalPath, string Title, DateTime SavedAt);

    /// <summary>A recovery copy left by a session that did not close normally, if any.</summary>
    public static RecoveryInfo? FindRecovery()
    {
        try
        {
            if (!File.Exists(AutosaveFile) || !File.Exists(AutosaveInfo)) return null;
            return JsonSerializer.Deserialize<RecoveryInfo>(File.ReadAllText(AutosaveInfo));
        }
        catch { return null; }
    }

    /// <summary>Opens the recovery copy as an unsaved map that keeps the original file name.</summary>
    public async Task RecoverAsync(RecoveryInfo info)
    {
        await OpenAsync(AutosaveFile);
        FilePath = info.OriginalPath;
        _importedName = info.OriginalPath == null ? Path.GetFileNameWithoutExtension(info.Title) : null;
        _savedAt = new LayerCommand("recovered", () => { }, () => { }); // never equal: shows as unsaved
        OnPropertyChanged(nameof(DocTitle));
        RaiseDirty();
        StatusMessage = $"Recovered {info.Title} from {info.SavedAt:g}. Save it to keep it";
    }

    /// <summary>Removes the recovery copy (after a normal close or when the user declines it).</summary>
    public static void DeleteRecovery()
    {
        try
        {
            if (File.Exists(AutosaveFile)) File.Delete(AutosaveFile);
            if (File.Exists(AutosaveInfo)) File.Delete(AutosaveInfo);
        }
        catch { /* not important */ }
    }
}
