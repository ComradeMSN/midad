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

    /// <summary>Progress text with an estimated time left (per the user), once there is enough to judge.</summary>
    private Progress<double> ProgressFor(string verb)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        return new(f =>
        {
            if (IsBusy) StatusMessage = ProgressText(verb, f, sw.Elapsed.TotalSeconds);
        });
    }

    private static string ProgressText(string verb, double f, double secs)
    {
        var text = $"{verb}... {f:P0}";
        if (f > 0.03 && secs > 1)
        {
            var left = TimeSpan.FromSeconds(secs / f * (1 - f));
            text += left.TotalSeconds < 60 ? $"   Estimated time: {Math.Max(1, Math.Round(left.TotalSeconds))} s left"
                                           : $"   Estimated time: {(int)left.TotalMinutes} min {left.Seconds} s left";
        }
        else text += "   Estimated time: working it out...";
        return text;
    }

    public async Task OpenAsync(string path)
    {
        if (IsBusy) return;
        IsBusy = true;
        var name = Path.GetFileName(path);
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var progress = ProgressFor($"Opening {name}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string extra = "";
            CanvasDocument doc;
            if (ext == ".midad")
                doc = await Task.Run(() => DocumentIO.LoadMidad(path, progress));
            else if (ext == ".pdn")
            {
                var r = await Task.Run(() => PdnImport.Import(path, progress));
                doc = r.Document;
                extra = $", {r.Layers} Paint.NET layers" + (r.YearEras > 0 ? $", {r.YearEras} year layers became eras" : "")
                    + (r.Notes.Count > 0 ? $"; {r.Notes.Count} layer(s) use a blend mode drawn as Normal" : "");
            }
            else
                doc = await Task.Run(() => DocumentIO.ImportImage(path, progress));
            ReplaceDocument(doc);
            // An image becomes a new unsaved map; Save asks where to put the .midad.
            FilePath = ext == ".midad" ? path : null;
            _importedName = ext == ".midad" ? null : Path.GetFileNameWithoutExtension(path);
            OnPropertyChanged(nameof(DocTitle));
            OnPropertyChanged(nameof(SuggestedName));
            MarkSaved();
            StatusMessage = $"Opened {name}: {doc.Width} x {doc.Height}{extra} in {sw.Elapsed.TotalSeconds:0.0} s";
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
            MarkSaved();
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

    private string? _importedName;

    /// <summary>Default name for Save As / Export, from the current file name.</summary>
    public string SuggestedName => _importedName ?? Path.GetFileNameWithoutExtension(DocTitle);

    private void ReplaceDocument(CanvasDocument doc)
    {
        var old = Document;
        _live = null;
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
