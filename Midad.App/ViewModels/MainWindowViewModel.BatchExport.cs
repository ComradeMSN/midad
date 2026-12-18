using Midad.Engine;

namespace Midad.ViewModels;

/// <summary>Batch Export (Phase 4): ticked eras x ENG / AR, one PNG each, in the background.</summary>
public partial class MainWindowViewModel
{
    /// <summary>The dialog's starting state: the folder and languages used last time (else the map's own folder).</summary>
    public BatchExportViewModel NewBatchExport()
    {
        var folder = AppSettings.BatchExportFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            folder = FilePath != null ? Path.GetDirectoryName(FilePath)! : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return new BatchExportViewModel(Document, SuggestedName, folder, AppSettings.BatchEnglish, AppSettings.BatchArabic);
    }

    public async Task BatchExportAsync(BatchExportViewModel dlg)
    {
        if (IsBusy) return;
        var jobs = dlg.Jobs();
        if (jobs.Count == 0) return;
        AppSettings.BatchExportFolder = dlg.Folder.Trim();
        AppSettings.BatchEnglish = dlg.English;
        AppSettings.BatchArabic = dlg.Arabic;
        AppSettings.Save();

        DropPending();
        IsBusy = true;
        try
        {
            var doc = Document;
            var look = CurrentFlagLook;
            var styles = Styles;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<(int Index, double Fraction)>(p =>
            {
                var i = Math.Clamp(p.Index, 0, jobs.Count - 1);
                if (IsBusy) StatusMessage = ProgressText($"Exporting {Path.GetFileName(jobs[i].Path)} ({i + 1} of {jobs.Count})", p.Fraction, sw.Elapsed.TotalSeconds);
            });
            await Task.Run(() => BatchExport.Run(doc, jobs, look, styles, progress));
            var mb = jobs.Sum(j => new FileInfo(j.Path).Length) / (1024.0 * 1024);
            StatusMessage = $"Exported {jobs.Count} PNG{(jobs.Count == 1 ? "" : "s")} ({mb:0.0} MB) to {dlg.Folder.Trim()} in {sw.Elapsed.TotalSeconds:0.0} s";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Batch export stopped: {ex.Message}";
        }
        finally { IsBusy = false; }
    }
}
