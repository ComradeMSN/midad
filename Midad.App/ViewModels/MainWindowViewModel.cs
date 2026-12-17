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
        [ToolKind.Move] = ["MoveMode"],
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
            new(ToolKind.Move, "Move (M: pixels, M again or Ctrl+M: selection outline)", "M", Icons.Move),
            new(ToolKind.Text, "Text & Labels", "T", Icons.Text),
            new(ToolKind.Flag, "Flag Library", "G", Icons.Flag),
        };
        _selectedTool = Tools[0];
        Tools[0].IsSelected = true;
        _document = CanvasDocument.CreateDemo(16000, 8000);

        Swatches = new ObservableCollection<SwatchItem>(DefaultSwatches());

        foreach (var e in _document.Eras) e.IsExpanded = false;
        _selectedLayer = EraLayers[0].Children[0];
        SetActiveEra(EraLayers[0]);
        SyncEditorFromColor();
        StartThumbnails();
        WatchHistory();
        HookGroups();
        HookLayerUndo();
        WatchDirty();
        StartAutosave();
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
        OnPropertyChanged(nameof(ShowStripeOptions));
        OnPropertyChanged(nameof(ShowDashOptions));
        OnPropertyChanged(nameof(ShowBrushDash));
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
    public bool ShowMoveMode => Has("MoveMode");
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
    [ObservableProperty] private double _brushSize = 9;
    [ObservableProperty] private double _eraserSize = 9;
    [ObservableProperty] private double _lineSize = 9;
    [ObservableProperty] private int _shapeIndex;
    [ObservableProperty] private double _toolOpacity = 100;
    [ObservableProperty] private bool _hardEdge = true;
    [ObservableProperty] private bool _borderLock = true;
    [ObservableProperty] private int _patternIndex;
    [ObservableProperty] private double _tolerance = 0;
    [ObservableProperty] private bool _contiguous = true;
    [ObservableProperty] private double _gapJump = 0;
    [ObservableProperty] private int _selModeIndex;
    [ObservableProperty] private int _lassoTypeIndex;
    [ObservableProperty] private int _sampleIndex;
    [ObservableProperty] private bool _switchBack = true;
    [ObservableProperty] private int _lineTypeIndex; // 0 = Curvy, 1 = Sharp
    [ObservableProperty] private double _lineJoints = 3;
    [ObservableProperty] private int _lineStyleIndex;
    [ObservableProperty] private int _brushDash = 20;
    [ObservableProperty] private int _brushGap = 12;
    /// <summary>Occupation brush gaps: 0 = see-through, 1 = the other colour.</summary>
    [ObservableProperty] private int _brushGapIndex;
    [ObservableProperty] private int _dashLength = 18;
    [ObservableProperty] private int _dashGap;
    [ObservableProperty] private int _dashColorsIndex = 1;
    [ObservableProperty] private Color _dashColor2 = Color.Parse("#00A651");
    [ObservableProperty] private Color _dashColor3 = Color.Parse("#000000");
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
        // Paint.NET: M again switches between moving pixels and moving the selection outline.
        if (key == "M" && SelectedTool.Kind == ToolKind.Move) { DropPending(); MoveModeIndex = MoveModeIndex == 0 ? 1 : 0; return; }
        var t = Tools.FirstOrDefault(x => x.Key == key);
        if (t != null) SelectedTool = t;
        if (key == "M") MoveModeIndex = 0;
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

    private static IEnumerable<SwatchItem> DefaultSwatches() =>
    [
        new("Pure Black", Color.Parse("#000000"), 1),
        new("Frontline Red", Color.Parse("#FF0000"), 2),
        new("Base Land", Color.Parse("#ABA194"), 3),
        new("Ocean Slate", Color.Parse("#34587C"), 4),
        new("White", Color.Parse("#FFFFFF"), 5),
        new("Forest Green", Color.Parse("#4A6B4E"), 6),
        new("Imperial Gold", Color.Parse("#D4AF37"), 7),
    ];

    /// <summary>
    /// Keys 1 to 9 (per the user): swap the primary (left-click) colour with that palette slot;
    /// pressing the same key again swaps them back.
    /// </summary>
    public void SwapWithSwatch(int index)
    {
        if (index < 0 || index >= Swatches.Count) return;
        var s = Swatches[index];
        var old = PrimaryColor;
        Swatches[index] = new SwatchItem(s.Name == "Swapped" || s.Color != old ? "Swapped" : s.Name, old, index + 1);
        PrimaryColor = s.Color;
        StatusMessage = $"Key {index + 1}: paint colour #{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}, slot {index + 1} holds the old one. Press {index + 1} again to swap back";
    }

    [RelayCommand]
    private void ResetSwatches()
    {
        Swatches.Clear();
        foreach (var s in DefaultSwatches()) Swatches.Add(s);
        StatusMessage = "Palette reset to the default colours";
    }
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

    // H / S / V bars (Paint.NET's expanded colour panel): S = 0 gives greys, V picks darker / lighter shades.
    [ObservableProperty] private double _editH;
    [ObservableProperty] private double _editS;
    [ObservableProperty] private double _editV;
    private bool _hsvDriving;

    partial void OnEditHChanged(double value) => ApplyHsv();
    partial void OnEditSChanged(double value) => ApplyHsv();
    partial void OnEditVChanged(double value) => ApplyHsv();

    private void ApplyHsv()
    {
        if (_syncing) return;
        var (r, g, b) = HsvToRgb(EditH, EditS / 100, EditV / 100);
        _hsvDriving = true;
        var c = Color.FromArgb(Cb(EditA), r, g, b);
        if (EditingPrimary) PrimaryColor = c; else SecondaryColor = c;
        _hsvDriving = false;
        RaiseGradients();
    }

    public static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360 / 60;
        var i = (int)Math.Floor(h);
        var f = h - i;
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return (Cb(r * 255), Cb(g * 255), Cb(b * 255));
    }

    public static (double H, double S, double V) RgbToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max * 100, max * 100);
    }

    private Color Hsv(double h, double s, double v) { var (r, g, b) = HsvToRgb(h, s, v); return Color.FromRgb(r, g, b); }
    public Color SStart => Hsv(EditH, 0, EditV / 100);
    public Color SEnd => Hsv(EditH, 1, EditV / 100);
    public Color VStart => Colors.Black;
    public Color VEnd => Hsv(EditH, EditS / 100, 1);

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
        foreach (var n in new[] { nameof(RStart), nameof(REnd), nameof(GStart), nameof(GEnd), nameof(BStart), nameof(BEnd), nameof(AStart), nameof(AEnd),
                     nameof(SStart), nameof(SEnd), nameof(VEnd) })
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
        if (!_hsvDriving)
        {
            var (h, sat, v) = RgbToHsv(c);
            if (sat > 0 && v > 0) EditH = Math.Round(h); // greys keep the last hue
            if (v > 0) EditS = Math.Round(sat);
            EditV = Math.Round(v);
        }
        HexText = c.A == 255 ? $"{c.R:X2}{c.G:X2}{c.B:X2}" : $"{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        _syncing = false;
        RaiseGradients();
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
    public string MemoryText
    {
        get
        {
            var layers = Document.RasterLayers().ToList();
            return $"{layers.Count} layers, {layers.Sum(l => l.Pixels!.TileCount)} tiles, {layers.Sum(l => l.Pixels!.AllocatedBytes) / (1024 * 1024)} MB";
        }
    }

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
}
