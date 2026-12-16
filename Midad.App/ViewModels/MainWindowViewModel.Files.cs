using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;

namespace Midad.ViewModels;

/// <summary>Open (.midad / .png), Save (.midad) and Export PNG. The heavy work runs off the UI thread.</summary>
public partial class MainWindowViewModel
{
    /// <summary>The .midad file this map was opened from or saved to (null = never saved).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DocTitle))] private string? _filePath;

    /// <summary>True while a file is being read or written; painting and undo wait.</summary>
    [ObservableProperty] private bool _isBusy;

    private Progress<double> ProgressFor(string verb) => new(f => { if (IsBusy) StatusMessage = $"{verb}... {f:P0}"; });

    public async Task OpenAsync(string path)
    {
        if (IsBusy) return;
        IsBusy = true;
        var name = Path.GetFileName(path);
        try
        {
            var isPng = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            var progress = ProgressFor($"Opening {name}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var doc = await Task.Run(() => isPng ? DocumentIO.ImportPng(path, progress) : DocumentIO.LoadMidad(path, progress));
            ReplaceDocument(doc);
            // A PNG becomes a new unsaved map; Save asks where to put the .midad.
            FilePath = isPng ? null : path;
            StatusMessage = $"Opened {name}: {doc.Width} x {doc.Height}, {doc.Layer.TileCount} tiles in {sw.Elapsed.TotalSeconds:0.0} s";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open {name}: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    public async Task SaveAsync(string path)
    {
        if (IsBusy) return;
        DropPending();
        IsBusy = true;
        var name = Path.GetFileName(path);
        try
        {
            var doc = Document;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await Task.Run(() => DocumentIO.SaveMidad(doc, path, ProgressFor($"Saving {name}")));
            FilePath = path;
            StatusMessage = $"Saved {name} ({new FileInfo(path).Length / (1024.0 * 1024):0.0} MB) in {sw.Elapsed.TotalSeconds:0.0} s";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save {name}: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    public async Task ExportPngAsync(string path)
    {
        if (IsBusy) return;
        DropPending();
        IsBusy = true;
        var name = Path.GetFileName(path);
        try
        {
            var doc = Document;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await Task.Run(() => DocumentIO.ExportPng(doc, path, ProgressFor($"Exporting {name}")));
            StatusMessage = $"Exported {name} ({new FileInfo(path).Length / (1024.0 * 1024):0.0} MB) in {sw.Elapsed.TotalSeconds:0.0} s";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not export {name}: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Default name for Save As / Export, from the current file name.</summary>
    public string SuggestedName => Path.GetFileNameWithoutExtension(DocTitle);

    private void ReplaceDocument(CanvasDocument doc)
    {
        var old = Document;
        _line = null;
        _lineCmd = null;
        _lasso = null;
        Overlay = null;
        ApplySelection(null);
        Document = doc;
        AfterEdit(StatusMessage);
        // The renderer may still be drawing the old map this frame; free it a moment later.
        _ = Task.Delay(3000).ContinueWith(_ => old.Dispose());
    }
}
