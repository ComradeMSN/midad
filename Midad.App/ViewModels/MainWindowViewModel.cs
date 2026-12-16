using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    // Option groups shown in the dynamic tool options bar, per tool.
    private static readonly Dictionary<ToolKind, string[]> ToolOptions = new()
    {
        [ToolKind.Brush] = ["Size", "Shape", "Opacity", "HardEdge", "BorderLock", "Pattern"],
        [ToolKind.Eraser] = ["Size", "Shape", "Opacity", "HardEdge", "BorderLock"],
        [ToolKind.Bucket] = ["Opacity", "Tolerance", "Contiguous", "GapJump", "BorderLock", "Pattern"],
        [ToolKind.Wand] = ["SelMode", "Tolerance", "Contiguous", "GapJump"],
        [ToolKind.Lasso] = ["SelMode", "LassoType"],
        [ToolKind.Picker] = ["Sample", "SwitchBack"],
        [ToolKind.Line] = ["Size", "Opacity", "LineType", "LineStyle", "HardEdge"],
        [ToolKind.Move] = ["Sampling", "LockAspect"],
        [ToolKind.Text] = ["TextPath", "TextGroup", "Font", "Outline", "Shadow"],
        [ToolKind.Flag] = ["FlagScale", "AutoLearn", "Library"],
    };

    public MainWindowViewModel()
    {
        Tools = new ObservableCollection<ToolItem>
        {
            new(ToolKind.Brush, "Hard Brush", "B", Icons.Brush),
            new(ToolKind.Eraser, "Eraser", "E", Icons.Eraser),
            new(ToolKind.Bucket, "Paint Bucket", "F", Icons.Bucket),
            new(ToolKind.Wand, "Magic Wand", "W", Icons.Wand),
            new(ToolKind.Lasso, "Lasso Select", "S", Icons.Lasso),
            new(ToolKind.Picker, "Color Picker", "K", Icons.Picker),
            new(ToolKind.Line, "Line / Curve", "L", Icons.Curve),
            new(ToolKind.Move, "Move / Transform", "M", Icons.Move),
            new(ToolKind.Text, "Text & Labels", "T", Icons.Text),
            new(ToolKind.Flag, "Flag Library", "G", Icons.Flag),
        };
        _selectedTool = Tools[0];
        Tools[0].IsSelected = true;
        _document = CanvasDocument.CreateDemo(16000, 8000);

        Swatches = new ObservableCollection<SwatchItem>
        {
            new("Pure Black", Color.Parse("#000000")),
            new("Frontline Red", Color.Parse("#FF0000")),
            new("Base Land", Color.Parse("#ABA194")),
            new("Ocean Slate", Color.Parse("#34587C")),
            new("White", Color.Parse("#FFFFFF")),
            new("Forest Green", Color.Parse("#4A6B4E")),
            new("Imperial Gold", Color.Parse("#D4AF37")),
        };

        BuildSampleLayers();
        _selectedLayer = EraLayers[0].Children[0];
        SetActiveEra(EraLayers[0]);
        SyncEditorFromColor();
    }

    // ---------------- Tools ----------------

    public ObservableCollection<ToolItem> Tools { get; }

    [ObservableProperty] private ToolItem _selectedTool;

    [RelayCommand]
    private void SelectTool(ToolItem t) => SelectedTool = t;

    partial void OnSelectedToolChanged(ToolItem value)
    {
        foreach (var t in Tools) t.IsSelected = t == value;
        foreach (var name in AllOptionNames) OnPropertyChanged("Show" + name);
        OnPropertyChanged(nameof(SizeMax));
        OnPropertyChanged(nameof(ActiveSize));
        StatusMessage = $"{value.Name} tool";
    }

    private static readonly string[] AllOptionNames = ToolOptions.Values.SelectMany(x => x).Distinct().ToArray();
    private bool Has(string opt) => ToolOptions[SelectedTool.Kind].Contains(opt);

    public bool ShowSize => Has("Size");
    public bool ShowShape => Has("Shape");
    public bool ShowOpacity => Has("Opacity");
    public bool ShowHardEdge => Has("HardEdge");
    public bool ShowBorderLock => Has("BorderLock");
    public bool ShowPattern => Has("Pattern");
    public bool ShowTolerance => Has("Tolerance");
    public bool ShowContiguous => Has("Contiguous");
    public bool ShowGapJump => Has("GapJump");
    public bool ShowSelMode => Has("SelMode");
    public bool ShowLassoType => Has("LassoType");
    public bool ShowSample => Has("Sample");
    public bool ShowSwitchBack => Has("SwitchBack");
    public bool ShowLineType => Has("LineType");
    public bool ShowLineStyle => Has("LineStyle");
    public bool ShowSampling => Has("Sampling");
    public bool ShowLockAspect => Has("LockAspect");
    public bool ShowTextPath => Has("TextPath");
    public bool ShowTextGroup => Has("TextGroup");
    public bool ShowFont => Has("Font");
    public bool ShowOutline => Has("Outline");
    public bool ShowShadow => Has("Shadow");
    public bool ShowFlagScale => Has("FlagScale");
    public bool ShowAutoLearn => Has("AutoLearn");
    public bool ShowLibrary => Has("Library");

    // Tool option values (UI only in Step 1.1; the engines arrive in later steps).
    [ObservableProperty] private double _brushSize = 3;
    [ObservableProperty] private double _eraserSize = 9;
    [ObservableProperty] private double _lineSize = 2;
    [ObservableProperty] private int _shapeIndex;
    [ObservableProperty] private double _toolOpacity = 100;
    [ObservableProperty] private bool _hardEdge = true;
    [ObservableProperty] private bool _borderLock = true;
    [ObservableProperty] private int _patternIndex;
    [ObservableProperty] private double _tolerance = 0;
    [ObservableProperty] private bool _contiguous = true;
    [ObservableProperty] private double _gapJump = 1;
    [ObservableProperty] private int _selModeIndex;
    [ObservableProperty] private int _lassoTypeIndex;
    [ObservableProperty] private int _sampleIndex;
    [ObservableProperty] private bool _switchBack = true;
    [ObservableProperty] private int _lineTypeIndex; // 0 = Curvy, 1 = Sharp
    [ObservableProperty] private double _lineJoints = 3;
    [ObservableProperty] private int _lineStyleIndex;
    [ObservableProperty] private int _samplingIndex;
    [ObservableProperty] private bool _lockAspect = true;
    [ObservableProperty] private int _textPathIndex;
    [ObservableProperty] private int _textGroupIndex;
    [ObservableProperty] private string _fontName = "Inter";
    [ObservableProperty] private double _fontSize = 24;
    [ObservableProperty] private bool _fontBold;
    [ObservableProperty] private bool _fontItalic;
    [ObservableProperty] private double _letterSpacing;
    [ObservableProperty] private bool _textOutline = true;
    [ObservableProperty] private bool _textShadow;
    [ObservableProperty] private double _flagScale = 100;
    [ObservableProperty] private bool _autoLearn = true;
    [ObservableProperty] private string _libraryFolder = "(not set)";

    public double SizeMax => SelectedTool.Kind == ToolKind.Line ? 50 : 200;

    /// <summary>Size of whichever sized tool is active (Brush / Eraser / Line).</summary>
    public double ActiveSize
    {
        get => SelectedTool.Kind switch { ToolKind.Eraser => EraserSize, ToolKind.Line => LineSize, _ => BrushSize };
        set
        {
            value = Math.Clamp(Math.Round(value), 1, SizeMax);
            switch (SelectedTool.Kind)
            {
                case ToolKind.Eraser: EraserSize = value; break;
                case ToolKind.Line: LineSize = value; break;
                default: BrushSize = value; break;
            }
            OnPropertyChanged();
        }
    }

    public void SelectToolByKey(string key)
    {
        var t = Tools.FirstOrDefault(x => x.Key == key);
        if (t != null) SelectedTool = t;
    }

    public void NudgeSize(int dir)
    {
        if (!ShowSize) return;
        var step = ActiveSize < 10 ? 1 : ActiveSize < 50 ? 2 : 5;
        ActiveSize += dir * step;
        StatusMessage = $"{SelectedTool.Name} size: {ActiveSize:0}px";
    }

    // ---------------- Colors ----------------

    public ObservableCollection<SwatchItem> Swatches { get; }
    public ObservableCollection<SwatchItem> NationSwatches { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PrimaryBrush))] private Color _primaryColor = Color.Parse("#000000");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SecondaryBrush))] private Color _secondaryColor = Color.Parse("#ABA194");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EditingSecondary))] private bool _editingPrimary = true;

    public bool EditingSecondary => !EditingPrimary;
    public IBrush PrimaryBrush => new SolidColorBrush(PrimaryColor);
    public IBrush SecondaryBrush => new SolidColorBrush(SecondaryColor);

    // R/G/B/A editor bound to whichever color is being edited.
    [ObservableProperty] private double _editR;
    [ObservableProperty] private double _editG;
    [ObservableProperty] private double _editB;
    [ObservableProperty] private double _editA = 255;
    [ObservableProperty] private string _hexText = "000000";
    private bool _syncing;

    partial void OnEditRChanged(double value) { ApplyEditor(); RaiseGradients(); }
    partial void OnEditGChanged(double value) { ApplyEditor(); RaiseGradients(); }
    partial void OnEditBChanged(double value) { ApplyEditor(); RaiseGradients(); }
    partial void OnEditAChanged(double value) { ApplyEditor(); RaiseGradients(); }

    // Gradient ends for each channel bar: the current color with that channel at 0 and at 255.
    private static byte Cb(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
    public Color RStart => Color.FromRgb(0, Cb(EditG), Cb(EditB));
    public Color REnd => Color.FromRgb(255, Cb(EditG), Cb(EditB));
    public Color GStart => Color.FromRgb(Cb(EditR), 0, Cb(EditB));
    public Color GEnd => Color.FromRgb(Cb(EditR), 255, Cb(EditB));
    public Color BStart => Color.FromRgb(Cb(EditR), Cb(EditG), 0);
    public Color BEnd => Color.FromRgb(Cb(EditR), Cb(EditG), 255);
    public Color AStart => Color.FromArgb(0, Cb(EditR), Cb(EditG), Cb(EditB));
    public Color AEnd => Color.FromArgb(255, Cb(EditR), Cb(EditG), Cb(EditB));

    private void RaiseGradients()
    {
        foreach (var n in new[] { nameof(RStart), nameof(REnd), nameof(GStart), nameof(GEnd), nameof(BStart), nameof(BEnd), nameof(AStart), nameof(AEnd) })
            OnPropertyChanged(n);
    }
    partial void OnPrimaryColorChanged(Color value) { if (EditingPrimary) SyncEditorFromColor(); }
    partial void OnSecondaryColorChanged(Color value) { if (!EditingPrimary) SyncEditorFromColor(); }
    partial void OnEditingPrimaryChanged(bool value) => SyncEditorFromColor();

    private Color EditedColor => EditingPrimary ? PrimaryColor : SecondaryColor;

    private void ApplyEditor()
    {
        if (_syncing) return;
        var c = Color.FromArgb(B(EditA), B(EditR), B(EditG), B(EditB));
        if (EditingPrimary) PrimaryColor = c; else SecondaryColor = c;
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
    }

    private void SyncEditorFromColor()
    {
        _syncing = true;
        var c = EditedColor;
        EditR = c.R; EditG = c.G; EditB = c.B; EditA = c.A;
        HexText = c.A == 255 ? $"{c.R:X2}{c.G:X2}{c.B:X2}" : $"{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        _syncing = false;
    }

    /// <summary>Commit the Hex box: accepts RRGGBB or AARRGGBB, with or without '#'.</summary>
    public void CommitHex()
    {
        var t = (HexText ?? "").Trim().TrimStart('#');
        if ((t.Length == 6 || t.Length == 8) && uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
        {
            var c = t.Length == 6
                ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)
                : Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
            if (EditingPrimary) PrimaryColor = c; else SecondaryColor = c;
        }
        SyncEditorFromColor();
    }

    [RelayCommand]
    private void SwapColors()
    {
        (PrimaryColor, SecondaryColor) = (SecondaryColor, PrimaryColor);
        SyncEditorFromColor();
    }

    [RelayCommand] private void EditPrimary() => EditingPrimary = true;
    [RelayCommand] private void EditSecondary() => EditingPrimary = false;

    public void PickSwatch(SwatchItem s, bool secondary)
    {
        if (secondary) SecondaryColor = s.Color; else PrimaryColor = s.Color;
        StatusMessage = $"{(secondary ? "Secondary" : "Primary")} color: {s.Tip}";
    }

    // ---------------- Language ----------------

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsArabic), nameof(LanguageTag))] private bool _isEnglish = true;
    public bool IsArabic { get => !IsEnglish; set => IsEnglish = !value; }
    public string LanguageTag => IsEnglish ? "ENG" : "AR";

    // ---------------- Document / canvas ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocWidth), nameof(DocHeight), nameof(DocSizeText), nameof(MemoryText))]
    private CanvasDocument _document;
    public int DocWidth => Document.Width;
    public int DocHeight => Document.Height;
    public string MemoryText => $"{Document.Layer.TileCount} of {Document.Layer.TilesX * Document.Layer.TilesY} tiles, {Document.Layer.AllocatedBytes / (1024 * 1024)} MB";

    /// <summary>Raised for view commands the canvas control must carry out itself.</summary>
    public event Action? FitRequested;
    public event Action? ActualSizeRequested;
    public string DocSizeText => $"{DocWidth} x {DocHeight}";
    public string DocTitle => FilePath != null ? Path.GetFileName(FilePath) : _importedName != null ? _importedName + ".midad" : "Untitled.midad";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ZoomText))] private double _zoom = 100;
    public string ZoomText => Zoom < 10 ? $"{Zoom:0.#}%" : $"{Zoom:0}%";
    [ObservableProperty] private string _cursorText = "X: -, Y: -";
    [ObservableProperty] private string _statusMessage = "Ready";

    partial void OnZoomChanged(double value)
    {
        var clamped = Math.Clamp(value, 5, 1600);
        if (clamped != value) Zoom = clamped;
    }

    public void UpdateCursor(int? x, int? y) => CursorText = x is null ? "X: -, Y: -" : $"X: {x}, Y: {y}";

    private static readonly double[] ZoomSteps = [5, 10, 12.5, 16.7, 25, 33, 50, 66.7, 100, 150, 200, 300, 400, 600, 800, 1200, 1600];

    [RelayCommand]
    private void ZoomIn() => Zoom = ZoomSteps.FirstOrDefault(z => z > Zoom * 1.01, 1600);

    [RelayCommand]
    private void ZoomOut() => Zoom = ZoomSteps.LastOrDefault(z => z < Zoom * 0.99, 5);

    [RelayCommand]
    private void ActualSize() { ActualSizeRequested?.Invoke(); StatusMessage = "Actual size (100%)"; }

    [RelayCommand]
    private void FitToScreen() { FitRequested?.Invoke(); StatusMessage = "Fit to screen"; }

    /// <summary>Placeholder for menu items whose engine is not built yet.</summary>
    [RelayCommand]
    private void NotYet(string? what) => StatusMessage = $"{what ?? "This feature"} is not built yet (see roadmap)";

    // ---------------- Layers ----------------

    public ObservableCollection<LayerNode> EraLayers { get; } = new();
    public ObservableCollection<LayerNode> GlobalLayers { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGlobalView), nameof(CurrentLayers))] private bool _isErasView = true;
    public bool IsGlobalView { get => !IsErasView; set => IsErasView = !value; }
    public ObservableCollection<LayerNode> CurrentLayers => IsErasView ? EraLayers : GlobalLayers;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedLayer))] private LayerNode? _selectedLayer;
    public bool HasSelectedLayer => SelectedLayer != null;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EraText))] private LayerNode? _activeEra;
    public string EraText => $"Era: {ActiveEra?.Name ?? "-"}";

    public static string[] BlendModes { get; } = ["Normal", "Multiply", "Overlay"];

    partial void OnIsErasViewChanged(bool value)
    {
        // Re-assert a selection so the Mode / Opacity controls never go blank.
        SelectedLayer = value
            ? (ActiveEra?.Children.FirstOrDefault() ?? EraLayers.FirstOrDefault())
            : GlobalLayers.FirstOrDefault();
    }

    partial void OnSelectedLayerChanged(LayerNode? value)
    {
        if (value == null) return;
        var era = value.IsEra ? value : value.Parent is { IsEra: true } p ? p : null;
        if (era != null && era != ActiveEra) SetActiveEra(era);
        StatusMessage = $"Layer: {value.Name}{value.RoleSuffix}";
    }

    /// <summary>Make an era active and solo it (hide its sibling eras).</summary>
    public void SetActiveEra(LayerNode era)
    {
        foreach (var e in EraLayers)
        {
            e.IsActiveEra = e == era;
            e.IsVisible = e == era;
        }
        ActiveEra = era;
    }

    private void BuildSampleLayers()
    {
        var land = Color.Parse("#ABA194");
        var red = Color.Parse("#FF0000");
        foreach (var year in new[] { "1945", "1939", "1920" })
        {
            var era = new LayerNode(year, LayerRole.EraFolder, land);
            era.Children.Add(new LayerNode("Labels", LayerRole.Labels, Color.Parse("#FFFFFF"), era));
            era.Children.Add(new LayerNode("Flags", LayerRole.Flags, Color.Parse("#D4AF37"), era));
            era.Children.Add(new LayerNode("Occupation Stripes", LayerRole.Occupation, red, era));
            era.Children.Add(new LayerNode("Political Fills & Borders", LayerRole.EraMap, land, era));
            if (year == "1945")
                era.Children.Add(new LayerNode("Reference scan", LayerRole.Reference, Color.Parse("#808080"), era));
            EraLayers.Add(era);
        }
        GlobalLayers.Add(new LayerNode("Cities & GeoJSON", LayerRole.Cities, Color.Parse("#FFFFFF")));
        GlobalLayers.Add(new LayerNode("Border Glow", LayerRole.Glow, Color.Parse("#000000")));
        GlobalLayers.Add(new LayerNode("Topography", LayerRole.Topography, Color.Parse("#7A7A7A")));
        GlobalLayers.Add(new LayerNode("Base Ocean / Base Land", LayerRole.Base, Color.Parse("#34587C")));
    }

    private ObservableCollection<LayerNode> SiblingsOf(LayerNode n) =>
        n.Parent?.Children ?? (EraLayers.Contains(n) ? EraLayers : GlobalLayers);

    [RelayCommand]
    private void NewLayer()
    {
        var parent = IsErasView ? (SelectedLayer?.IsEra == true ? SelectedLayer : SelectedLayer?.Parent ?? ActiveEra) : null;
        var layer = new LayerNode("New Layer", LayerRole.EraMap, Color.Parse("#ABA194"), parent);
        var list = parent?.Children ?? GlobalLayers;
        var idx = SelectedLayer != null && list.Contains(SelectedLayer) ? list.IndexOf(SelectedLayer) : 0;
        list.Insert(idx, layer);
        if (parent != null) parent.IsExpanded = true;
        SelectedLayer = layer;
    }

    [RelayCommand]
    private void NewEra()
    {
        IsErasView = true;
        var era = new LayerNode("New Era", LayerRole.EraFolder, Color.Parse("#ABA194"));
        era.Children.Add(new LayerNode("Political Fills & Borders", LayerRole.EraMap, Color.Parse("#ABA194"), era));
        EraLayers.Insert(0, era);
        SetActiveEra(era);
        SelectedLayer = era;
    }

    [RelayCommand]
    private void AddGlowFx()
    {
        IsErasView = false;
        var fx = new LayerNode("Border Glow", LayerRole.Glow, Color.Parse("#000000"));
        GlobalLayers.Insert(0, fx);
        SelectedLayer = fx;
    }

    [RelayCommand]
    private void DuplicateLayer(LayerNode? n)
    {
        n ??= SelectedLayer;
        if (n == null) return;
        var list = SiblingsOf(n);
        var copy = n.Clone(n.Parent);
        list.Insert(list.IndexOf(n), copy);
        SelectedLayer = copy;
    }

    [RelayCommand]
    private void MoveLayerUp()
    {
        if (SelectedLayer is not { } n) return;
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        if (i > 0) list.Move(i, i - 1);
        SelectedLayer = n;
    }

    [RelayCommand]
    private void MoveLayerDown()
    {
        if (SelectedLayer is not { } n) return;
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        if (i >= 0 && i < list.Count - 1) list.Move(i, i + 1);
        SelectedLayer = n;
    }

    [RelayCommand]
    private void DeleteLayer(LayerNode? n)
    {
        n ??= SelectedLayer;
        if (n == null) return;
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        list.Remove(n);
        if (n == ActiveEra && EraLayers.Count > 0) SetActiveEra(EraLayers[0]);
        SelectedLayer = list.Count > 0 ? list[Math.Clamp(i, 0, list.Count - 1)] : n.Parent ?? CurrentLayers.FirstOrDefault();
    }

    [RelayCommand] private void RenameLayer(LayerNode? n) { if ((n ?? SelectedLayer) is { } l) l.IsEditing = true; }
    [RelayCommand] private void SetModeNormal(LayerNode? n) => SetMode(n, "Normal");
    [RelayCommand] private void SetModeMultiply(LayerNode? n) => SetMode(n, "Multiply");
    [RelayCommand] private void SetModeOverlay(LayerNode? n) => SetMode(n, "Overlay");
    private void SetMode(LayerNode? n, string m) { if ((n ?? SelectedLayer) is { } l) l.BlendMode = m; }

    [RelayCommand] private void SetOpacity25(LayerNode? n) => SetOp(n, 25);
    [RelayCommand] private void SetOpacity50(LayerNode? n) => SetOp(n, 50);
    [RelayCommand] private void SetOpacity75(LayerNode? n) => SetOp(n, 75);
    [RelayCommand] private void SetOpacity100(LayerNode? n) => SetOp(n, 100);
    private void SetOp(LayerNode? n, double v) { if ((n ?? SelectedLayer) is { } l) l.Opacity = v; }

    [RelayCommand]
    private void ConvertRole(LayerNode? n)
    {
        n ??= SelectedLayer;
        if (n == null || n.IsEra) return;
        n.Role = n.Role == LayerRole.Reference ? LayerRole.EraMap : LayerRole.Reference;
        if (n.Role == LayerRole.Reference) n.Opacity = 50;
        StatusMessage = $"{n.Name} is now {(n.Role == LayerRole.Reference ? "a Reference (.ref)" : "an Era Map Layer")}";
    }
}
