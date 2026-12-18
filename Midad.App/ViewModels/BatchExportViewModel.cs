using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>One era in the Batch Export list (Node null = the whole map, for a map without eras).</summary>
public partial class BatchEraItem : ObservableObject
{
    public BatchEraItem(LayerNode? node, string name, bool isChecked) { Node = node; Name = name; _isChecked = isChecked; }
    public LayerNode? Node { get; }
    public string Name { get; }
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Batch Export dialog (spec 6.7): tick eras and ENG / AR, pick a folder; one PNG per era and language.</summary>
public partial class BatchExportViewModel : ObservableObject
{
    private readonly string _mapName;

    public BatchExportViewModel(CanvasDocument doc, string mapName, string folder, bool english, bool arabic)
    {
        _mapName = mapName;
        var eras = doc.Eras.Where(e => e.IsEra).ToList();
        if (eras.Count == 0) Eras.Add(new BatchEraItem(null, mapName + " (the map as shown)", true));
        else foreach (var e in eras) Eras.Add(new BatchEraItem(e, e.Name, true));
        foreach (var e in Eras) e.PropertyChanged += (_, _) => Changed();
        _folder = folder;
        _english = english;
        _arabic = arabic;
        Changed();
    }

    public ObservableCollection<BatchEraItem> Eras { get; } = new();
    [ObservableProperty] private bool _english;
    [ObservableProperty] private bool _arabic;
    [ObservableProperty] private string _folder;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _canExport;

    partial void OnEnglishChanged(bool value) => Changed();
    partial void OnArabicChanged(bool value) => Changed();
    partial void OnFolderChanged(string value) => Changed();

    [RelayCommand] private void AllEras() { foreach (var e in Eras) e.IsChecked = true; }
    [RelayCommand] private void NoEras() { foreach (var e in Eras) e.IsChecked = false; }

    public List<BatchJob> Jobs() =>
        BatchExport.Plan(Eras.Where(e => e.IsChecked).Select(e => e.Node), English, Arabic, Folder.Trim(), _mapName);

    private void Changed()
    {
        var jobs = Jobs();
        if (!English && !Arabic) { Summary = "Tick ENG, AR or both."; CanExport = false; return; }
        if (jobs.Count == 0) { Summary = "Tick at least one era."; CanExport = false; return; }
        if (string.IsNullOrWhiteSpace(Folder)) { Summary = "Choose a folder for the pictures."; CanExport = false; return; }
        var names = jobs.Select(j => Path.GetFileName(j.Path)).ToList();
        var list = names.Count <= 4 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + $" ... {names[^1]}";
        var existing = jobs.Count(j => File.Exists(j.Path));
        Summary = $"{jobs.Count} PNG{(jobs.Count == 1 ? "" : "s")}: {list}"
                  + (existing > 0 ? $"\n{existing} already in the folder will be replaced." : "")
                  + "\nReference layers are left out.";
        CanExport = true;
    }
}
