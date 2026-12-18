using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// Text tool (T), Phase 3: bilingual labels. Click the map to start a label and type its English and Arabic
/// text in the top bar (both share one place, angle and curve; ENG | AR picks the one shown). Click a label to
/// select it: drag to move, drag a corner to resize it; curved labels show 3 handles (start, middle, end).
/// Font, size, bold, italic, spacing, outline, shadow and colour belong to the label's group (States, Regions,
/// Cities, Seas, YearStamp) and change every label of that group. Labels live in a "Labels" layer at the top
/// of the active era (made on first use); its pixels are always redrawn from the labels.
/// </summary>
public partial class MainWindowViewModel
{
    // group style shown in the bar (of the selected label's group, else of the Group box)
    [ObservableProperty] private int _textPathIndex;
    [ObservableProperty] private int _textGroupIndex;
    [ObservableProperty] private string _fontName = "Segoe UI";
    [ObservableProperty] private double _fontSize = 40;
    [ObservableProperty] private bool _fontBold = true;
    [ObservableProperty] private bool _fontItalic;
    [ObservableProperty] private double _letterSpacing = 6;
    [ObservableProperty] private bool _textOutline = true;
    [ObservableProperty] private double _outlineWidth = 3;
    [ObservableProperty] private bool _textShadow;
    [ObservableProperty] private Color _labelColor = Colors.Black;
    [ObservableProperty] private Color _outlineColor = Colors.White;
    [ObservableProperty] private bool _nationTint;

    /// <summary>The Path toggle: on = curved label.</summary>
    public bool TextCurved
    {
        get => TextPathIndex == 1;
        set => TextPathIndex = value ? 1 : 0;
    }

    private static IReadOnlyList<string>? _fontFamilies;
    /// <summary>The fonts installed on this computer, for the Font box.</summary>
    public IReadOnlyList<string> FontFamilies => _fontFamilies ??= SKFontManager.Default.FontFamilies.Distinct().OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    private LayerNode? _labelNode;
    private string? _labelId;
    private bool _labelIsNew;          // started by a click, not in the history until text is typed
    private bool _syncingLabelBar;

    private enum LabelDragKind { None, Move, Scale, Handle }
    private LabelDragKind _labelDrag;
    private int _labelHandle;
    private MapLabel? _labelStart;
    private List<MapLabel>? _labelListStart;
    private double _labelDownX, _labelDownY;

    /// <summary>Raised when the text box should take the keyboard (a new label was started).</summary>
    public event Action<bool>? LabelTextFocusRequested;

    private IReadOnlyDictionary<LabelGroup, LabelStyle>? Styles => Document.Settings.LabelStyles;
    private LabelStyle StyleOf(LabelGroup g) => LabelRender.StyleOf(Styles, g);

    public MapLabel? SelectedLabel =>
        _labelNode?.Labels is { } list && _labelId != null && Attached(_labelNode) ? list.FirstOrDefault(l => l.Id == _labelId) : null;
    public bool HasSelectedLabel => SelectedLabel != null && SelectedTool.Kind == ToolKind.Text;

    // ---------------- Layers ----------------

    /// <summary>Every shown Labels layer, top first.</summary>
    private IEnumerable<LayerNode> ShownLabelLayers()
    {
        var order = Document.DrawOrder();
        for (var i = order.Count - 1; i >= 0; i--)
            if (order[i].Visible && order[i].Node.Labels != null) yield return order[i].Node;
    }

    private void RenderLabels(LayerNode n, SKRectI? area = null)
    {
        if (n is { Labels: { } list, Pixels: { } px }) LabelRender.Render(px, list, Styles, IsArabic, area);
        CanvasInvalidated?.Invoke();
    }

    public void RenderAllLabels()
    {
        foreach (var n in Document.AllNodes()) if (n.Labels != null) RenderLabels(n);
        UpdateLabelOverlay();
    }

    // ---------------- Pointer ----------------

    private (MapLabel Label, LayerNode Node)? LabelAt(double x, double y)
    {
        foreach (var n in ShownLabelLayers())
            for (var i = n.Labels!.Count - 1; i >= 0; i--)
            {
                var l = n.Labels[i];
                var b = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
                if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) return (l, n);
            }
        return null;
    }

    private SKPoint[] CurveHandles(MapLabel l) => l.Curve is { Length: 6 } c ? [new(c[0], c[1]), new(c[2], c[3]), new(c[4], c[5])] : [];

    private SKPoint[]? LabelCorners(MapLabel l) => l.IsCurved ? null : LabelRender.Frame(l, StyleOf(l.Group), IsArabic);

    private int NearPoint(IReadOnlyList<SKPoint> pts, double x, double y)
    {
        var tol = 7 / Math.Max(ViewScale, 0.0001);
        for (var i = 0; i < pts.Count; i++)
            if (Math.Abs(pts[i].X - x) <= tol && Math.Abs(pts[i].Y - y) <= tol) return i;
        return -1;
    }

    private string? LabelHoverCursor(double x, double y)
    {
        if (SelectedLabel is { } sel)
        {
            if (sel.IsCurved && NearPoint(CurveHandles(sel), x, y) >= 0) return "move";
            if (LabelCorners(sel) is { } c && NearPoint(c, x, y) is var i and >= 0) return i is 0 or 2 ? "nwse" : "nesw";
        }
        return LabelAt(x, y) != null ? "move" : null;
    }

    private void LabelDown(double x, double y, bool rightButton)
    {
        _labelDrag = LabelDragKind.None;
        if (rightButton) return;
        _labelDownX = x; _labelDownY = y;
        if (SelectedLabel is { } sel && _labelNode is { } node)
        {
            if (node.IsLocked) { StatusMessage = $"Layer \"{node.Name}\" is locked"; return; }
            if (sel.IsCurved && NearPoint(CurveHandles(sel), x, y) is var h and >= 0) { StartLabelDrag(LabelDragKind.Handle, h); return; }
            if (LabelCorners(sel) is { } c && NearPoint(c, x, y) >= 0) { StartLabelDrag(LabelDragKind.Scale, 0); return; }
        }
        if (LabelAt(x, y) is { } hit)
        {
            SelectLabel(hit.Node, hit.Label);
            if (hit.Node.IsLocked) { StatusMessage = $"Layer \"{hit.Node.Name}\" is locked"; return; }
            StartLabelDrag(LabelDragKind.Move, 0);
            return;
        }
        NewLabel(x, y);
    }

    private void StartLabelDrag(LabelDragKind kind, int handle)
    {
        _labelDrag = kind;
        _labelHandle = handle;
        _labelStart = SelectedLabel!.Copy();
        _labelStartLength = CurveLength(_labelStart);
        _labelListStart = LabelsCommand.Snapshot(_labelNode!.Labels!);
    }

    private float _labelStartLength;

    /// <summary>Length of a curved label's path (0 when straight).</summary>
    private static float CurveLength(MapLabel l)
    {
        using var path = l.CurvePath();
        if (path == null) return 0;
        using var m = new SKPathMeasure(path, false);
        return m.Length;
    }

    private void LabelDrag(double x, double y)
    {
        if (_labelDrag == LabelDragKind.None || SelectedLabel is not { } l || _labelStart is not { } s0) return;
        var before = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        float dx = (float)(x - _labelDownX), dy = (float)(y - _labelDownY);
        switch (_labelDrag)
        {
            case LabelDragKind.Move:
                l.X = s0.X; l.Y = s0.Y; l.Curve = s0.Curve?.ToArray();
                l.Offset(MathF.Round(dx), MathF.Round(dy));
                break;
            case LabelDragKind.Handle when l.Curve != null && s0.Curve != null:
                l.Curve[_labelHandle * 2] = s0.Curve[_labelHandle * 2] + dx;
                l.Curve[_labelHandle * 2 + 1] = s0.Curve[_labelHandle * 2 + 1] + dy;
                l.X = (l.Curve[0] + l.Curve[4]) / 2; l.Y = (l.Curve[1] + l.Curve[5]) / 2;
                // the text grows and shrinks with its curve (per the user), filling it as before
                if (_labelStartLength > 1 && CurveLength(l) is var len and > 1)
                    l.Scale = (float)Math.Clamp(Math.Round(s0.Scale * len / _labelStartLength, 1), 5, 2000);
                break;
            case LabelDragKind.Scale:
                var d0 = Math.Max(1, Math.Sqrt(Math.Pow(_labelDownX - s0.X, 2) + Math.Pow(_labelDownY - s0.Y, 2)));
                var d1 = Math.Sqrt(Math.Pow(x - s0.X, 2) + Math.Pow(y - s0.Y, 2));
                l.Scale = (float)Math.Clamp(Math.Round(s0.Scale * d1 / d0), 5, 2000);
                break;
        }
        var after = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        RenderLabels(_labelNode!, Union(before, after));
        UpdateLabelOverlay();
    }

    private static SKRectI Union(SKRectI a, SKRectI b) => SKRectI.Create(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top),
        Math.Max(a.Right, b.Right) - Math.Min(a.Left, b.Left), Math.Max(a.Bottom, b.Bottom) - Math.Min(a.Top, b.Top));

    private void LabelUp()
    {
        var kind = _labelDrag;
        _labelDrag = LabelDragKind.None;
        if (kind == LabelDragKind.None || _labelNode is not { Labels: { } list } node || _labelListStart is not { } start) return;
        var now = LabelsCommand.Snapshot(list);
        if (SameLabels(start, now)) return;
        if (SelectedLabel is { } moved) { moved.Auto = false; now = LabelsCommand.Snapshot(list); }
        _fitLabelId = null; // moved / bent by hand: typing no longer refits it
        if (_labelIsNew) return; // not in the history yet: the first letters typed make it one step
        var name = kind switch { LabelDragKind.Move => "Move Label", LabelDragKind.Scale => "Resize Label", _ => "Bend Label" };
        Document.History.Push(new LabelsCommand(name, list, start, now, () => LabelsUndone(node)));
        AfterEdit(name);
        SyncLabelBar();
    }

    private static bool SameLabels(List<MapLabel> a, List<MapLabel> b) =>
        a.Count == b.Count && a.Zip(b).All(p => System.Text.Json.JsonSerializer.Serialize(p.First) == System.Text.Json.JsonSerializer.Serialize(p.Second));

    private void LabelsUndone(LayerNode node)
    {
        RenderLabels(node);
        if (SelectedLabel == null) { _labelId = null; _labelIsNew = false; }
        SyncLabelBar();
        UpdateLabelOverlay();
    }

    // ---------------- Selecting / creating ----------------

    private void SelectLabel(LayerNode? node, MapLabel? l)
    {
        if (l?.Id != _labelId) { DropEmptyNewLabel(); _fitLabelId = null; }
        _labelNode = node;
        _labelId = l?.Id;
        if (node != null && SelectedLayer != node) SelectedLayer = node;
        SyncLabelBar();
        UpdateLabelOverlay();
    }

    /// <summary>A label started by a click but left without any text disappears (it was never a step).</summary>
    private void DropEmptyNewLabel()
    {
        if (!_labelIsNew || SelectedLabel is not { } l || _labelNode is not { Labels: { } list } node) { _labelIsNew = false; return; }
        _labelIsNew = false;
        if (l.TextEn.Trim().Length > 0 || l.TextAr.Trim().Length > 0) return;
        var b = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        list.Remove(l);
        _labelId = null;
        RenderLabels(node, b);
    }

    /// <summary>The active era's Labels layer; made (not yet in the history) when there is none.</summary>
    private (LayerNode Node, bool Made) LabelsLayer()
    {
        var era = ActiveEra;
        var where = era?.Children ?? GlobalLayers;
        if (where.FirstOrDefault(n => n.Labels != null) is { } found) return (found, false);
        var node = new LayerNode("Labels", LayerRole.Labels, Colors.Transparent, era) { Pixels = Document.NewBuffer(), Labels = [] };
        return (node, true);
    }

    private LayerNode? _pendingLayer;   // a Labels layer made for a new label, put into the tree with its first step

    private void NewLabel(double x, double y)
    {
        DropEmptyNewLabel();
        var (node, made) = LabelsLayer();
        if (node.IsLocked) { StatusMessage = $"Layer \"{node.Name}\" is locked"; return; }
        var group = (LabelGroup)Math.Clamp(TextGroupIndex, 0, 4);
        var style = StyleOf(group);
        var l = new MapLabel { Group = group, X = (float)Math.Round(x), Y = (float)Math.Round(y) };
        if (TextPathIndex == 1) l.Curve = MapLabel.DefaultCurve(l.X, l.Y, (float)style.Size * 6);
        if (made)
        {
            // shown right away, so the label can be seen while typing; it becomes a step with the first letter
            Insert(ActiveEra?.Children ?? GlobalLayers, 0, node);
            _pendingLayer = node;
        }
        node.Labels!.Add(l);
        _labelIsNew = true;
        _labelNode = node;
        _labelId = l.Id;
        if (SelectedLayer != node) SelectedLayer = node;
        // inside a selection (per the user: wand a country or an exclave, then click it): fitted to that piece
        FitNewLabelToSelection(l, x, y);
        var fitted = _fitLabelId == l.Id;
        if (fitted && (l.TextEn.Length > 0 || l.TextAr.Length > 0))
        {
            // named from the flag on that land: it is a step right away (typing still renames it)
            string en = l.TextEn, ar = l.TextAr;
            l.TextEn = l.TextAr = "";
            if (en.Length > 0) SetLabelText(en, arabic: false);
            if (ar.Length > 0) SetLabelText(ar, arabic: true);
            SyncLabelBar();
            UpdateLabelOverlay();
            StatusMessage = $"Label {l.TextFor(IsArabic)} fitted to the selected land (named from its flag): drag its handles to adjust, or type to rename";
            LabelTextFocusRequested?.Invoke(IsArabic);
            return;
        }
        RenderLabels(node, LabelRender.Bounds(l, StyleOf(l.Group), IsArabic));
        SyncLabelBar();
        UpdateLabelOverlay();
        StatusMessage = fitted ? "New label fitted to the selected land: type its name in the top bar (it keeps fitting while you type), then Enter"
            : "New label: type its name in the top bar (English and Arabic), then Enter";
        LabelTextFocusRequested?.Invoke(IsArabic);
    }

    // ---------------- Text ----------------

    public string LabelTextEn { get => SelectedLabel?.TextEn ?? ""; set => SetLabelText(value, arabic: false); }
    public string LabelTextAr { get => SelectedLabel?.TextAr ?? ""; set => SetLabelText(value, arabic: true); }

    private void SetLabelText(string value, bool arabic)
    {
        if (SelectedLabel is not { } l || _labelNode is not { Labels: { } list } node) return;
        if ((arabic ? l.TextAr : l.TextEn) == value) return;
        var startList = LabelsCommand.Snapshot(list);
        if (_labelIsNew) startList.RemoveAll(x => x.Id == l.Id);
        var before = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        if (arabic) l.TextAr = value; else l.TextEn = value;
        l.Auto = false;
        RefitWhileTyping(l);
        RenderLabels(node, Union(before, LabelRender.Bounds(l, StyleOf(l.Group), IsArabic)));
        var now = LabelsCommand.Snapshot(list);
        if (_labelIsNew)
        {
            _labelIsNew = false;
            var add = new LabelsCommand("Add Label", list, startList, now, () => LabelsUndone(node));
            LayerCommand? layerCmd = null;
            if (_pendingLayer == node)
            {
                var where = node.Parent?.Children ?? GlobalLayers;
                layerCmd = new LayerCommand("Add Labels Layer",
                    () => { where.Remove(node); if (SelectedLayer == node) SelectedLayer = node.Parent?.Children.FirstOrDefault() ?? Document.RasterLayers().FirstOrDefault(); },
                    () => Insert(where, 0, node));
            }
            _pendingLayer = null;
            _addStep = (WrapAdd(add, layerCmd), add, layerCmd, DateTime.UtcNow);
            Document.History.Push(_addStep.Value.Cmd);
        }
        else if (_addStep is { } st && Document.History.Last == st.Cmd && st.Add.Target == list && (DateTime.UtcNow - st.At).TotalSeconds < 1.5)
        {
            // typing the rest of a new label's name stays in its "Add Label" step
            var add = new LabelsCommand("Add Label", list, st.Add.Before, now, () => LabelsUndone(node));
            _addStep = (WrapAdd(add, st.Layer), add, st.Layer, DateTime.UtcNow);
            Document.History.ReplaceLast(st.Cmd, _addStep.Value.Cmd);
        }
        else MergeLabelStep("Edit Label Text", list, node, startList, now);
        AfterEdit($"Label: {value}");
        UpdateLabelOverlay();
    }

    private (IUndoCommand Cmd, LabelsCommand Add, LayerCommand? Layer, DateTime At)? _addStep;
    private static IUndoCommand WrapAdd(LabelsCommand add, LayerCommand? layer) => layer == null ? add : new CompositeCommand("Add Label", [layer, add]);

    /// <summary>Pushes a label change, joining the previous step of the same kind made less than 1.5 s ago.</summary>
    private void MergeLabelStep(string name, List<MapLabel> list, LayerNode node, List<MapLabel> before, List<MapLabel> now)
    {
        if (Document.History.Last is LabelsCommand last && last.Target == list && last.Name == name && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5)
            Document.History.ReplaceLast(last, new LabelsCommand(name, list, last.Before, now, () => LabelsUndone(node)));
        else
            Document.History.Push(new LabelsCommand(name, list, before, now, () => LabelsUndone(node)));
    }

    /// <summary>Changes the selected label (scale, angle, group, path) as an undo step.</summary>
    private void EditSelectedLabel(string name, Action<MapLabel> change)
    {
        if (_syncingLabelBar || SelectedLabel is not { } l || _labelNode is not { Labels: { } list } node) return;
        if (node.IsLocked) { StatusMessage = $"Layer \"{node.Name}\" is locked"; return; }
        var startList = LabelsCommand.Snapshot(list);
        var before = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        change(l);
        l.Auto = false;
        RenderLabels(node, Union(before, LabelRender.Bounds(l, StyleOf(l.Group), IsArabic)));
        if (!_labelIsNew) MergeLabelStep(name, list, node, startList, LabelsCommand.Snapshot(list));
        AfterEdit(name);
        UpdateLabelOverlay();
    }

    [ObservableProperty] private double _labelScale = 100;
    [ObservableProperty] private double _labelAngle;
    partial void OnLabelScaleChanged(double value) => EditSelectedLabel("Resize Label", l => l.Scale = (float)Math.Clamp(value, 5, 2000));
    partial void OnLabelAngleChanged(double value) => EditSelectedLabel("Turn Label", l => l.Angle = (float)value);

    partial void OnTextGroupIndexChanged(int value)
    {
        if (!_syncingLabelBar && SelectedLabel != null) EditSelectedLabel("Label Group", l => l.Group = (LabelGroup)Math.Clamp(value, 0, 4));
        LoadGroupStyle();
    }

    partial void OnTextPathIndexChanged(int value)
    {
        OnPropertyChanged(nameof(TextCurved));
        EditSelectedLabel(value == 1 ? "Curve Label" : "Straighten Label", l =>
        {
            if (value == 1 && !l.IsCurved)
            {
                var w = Math.Max(40, LabelRender.Bounds(l, StyleOf(l.Group), IsArabic).Width);
                l.Curve = MapLabel.DefaultCurve(l.X, l.Y, w, l.Angle);
            }
            else if (value == 0 && l.IsCurved)
            {
                var c = l.Curve!;
                l.X = (c[0] + c[4]) / 2; l.Y = (c[1] + c[5]) / 2;
                l.Angle = (float)(Math.Atan2(c[5] - c[1], c[4] - c[0]) * 180 / Math.PI);
                if (l.Angle > 90) l.Angle -= 180; else if (l.Angle < -90) l.Angle += 180;
                l.Curve = null;
            }
        });
    }

    // ---------------- Group style ----------------

    private LabelGroup BarGroup => SelectedLabel?.Group ?? (LabelGroup)Math.Clamp(TextGroupIndex, 0, 4);

    /// <summary>Shows the group's style in the bar.</summary>
    private void LoadGroupStyle()
    {
        var s = StyleOf(BarGroup);
        _syncingLabelBar = true;
        FontName = s.Font; FontSize = s.Size; FontBold = s.Bold; FontItalic = s.Italic; LetterSpacing = s.Spacing;
        TextOutline = s.Outline; OutlineWidth = s.OutlineWidth; TextShadow = s.Shadow;
        var c = LabelStyle.Parse(s.Color, SKColors.Black);
        LabelColor = Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
        var oc = LabelStyle.Parse(s.OutlineColor, SKColors.White);
        OutlineColor = Color.FromArgb(oc.Alpha, oc.Red, oc.Green, oc.Blue);
        NationTint = s.NationTint;
        _syncingLabelBar = false;
    }

    /// <summary>Puts the selected label's own values (text, group, path, scale, angle) and its group's style into the bar.</summary>
    private void SyncLabelBar()
    {
        _syncingLabelBar = true;
        if (SelectedLabel is { } l)
        {
            TextGroupIndex = (int)l.Group;
            TextPathIndex = l.IsCurved ? 1 : 0;
            LabelScale = l.Scale;
            LabelAngle = l.Angle;
        }
        _syncingLabelBar = false;
        LoadGroupStyle();
        OnPropertyChanged(nameof(LabelTextEn));
        OnPropertyChanged(nameof(LabelTextAr));
        OnPropertyChanged(nameof(HasSelectedLabel));
    }

    partial void OnFontNameChanged(string value) => StyleChanged("Label Font", s => s with { Font = value });
    partial void OnFontSizeChanged(double value) => StyleChanged("Label Size", s => s with { Size = Math.Clamp(value, 2, 2000) });
    partial void OnFontBoldChanged(bool value) => StyleChanged(value ? "Bold Labels" : "Regular Labels", s => s with { Bold = value });
    partial void OnFontItalicChanged(bool value) => StyleChanged(value ? "Italic Labels" : "Upright Labels", s => s with { Italic = value });
    partial void OnLetterSpacingChanged(double value) => StyleChanged("Letter Spacing", s => s with { Spacing = value });
    partial void OnTextOutlineChanged(bool value) => StyleChanged(value ? "Label Outline On" : "Label Outline Off", s => s with { Outline = value });
    partial void OnOutlineWidthChanged(double value) => StyleChanged("Outline Width", s => s with { OutlineWidth = Math.Clamp(value, 0, 50) });
    partial void OnNationTintChanged(bool value) => StyleChanged(value ? "Nation Colour Text" : "One Text Colour", s => s with { NationTint = value });
    partial void OnTextShadowChanged(bool value) => StyleChanged(value ? "Label Shadow On" : "Label Shadow Off", s => s with { Shadow = value });

    /// <summary>The label colour button: the group takes the primary colour.</summary>
    [RelayCommand]
    private void UsePrimaryForLabels()
    {
        var c = PrimaryColor;
        StyleChanged("Label Colour", s => s with { Color = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" });
        LabelColor = c;
    }

    /// <summary>The outline colour button: the group's outline takes the primary colour (alpha included: a see-through colour is a soft halo).</summary>
    [RelayCommand]
    private void UsePrimaryForOutline()
    {
        var c = PrimaryColor;
        StyleChanged("Outline Colour", s => s with { OutlineColor = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}", Outline = true });
        OutlineColor = c;
    }

    private sealed class LabelStyleCommand(string name, LabelGroup group, LabelStyle? before, LabelStyle after, Action<LabelGroup, LabelStyle?> apply) : IUndoCommand
    {
        public string Name { get; } = name;
        public LabelGroup Group { get; } = group;
        public LabelStyle? Before { get; } = before;
        public LabelStyle After { get; } = after;
        public DateTime Made { get; } = DateTime.UtcNow;
        public void Undo() => apply(Group, Before);
        public void Redo() => apply(Group, After);
    }

    /// <summary>A group style change: every label of the group is redrawn; one undo step (quick repeats join).</summary>
    private void StyleChanged(string name, Func<LabelStyle, LabelStyle> change)
    {
        if (_syncingLabelBar) return;
        var g = BarGroup;
        var styles = Document.Settings.LabelStyles ??= new();
        LabelStyle? before = styles.TryGetValue(g, out var b) ? b : null;
        var after = change(before ?? LabelStyle.DefaultFor(g));
        if (after == (before ?? LabelStyle.DefaultFor(g))) return;
        ApplyStyle(g, after);
        if (Document.History.Last is LabelStyleCommand last && last.Group == g && last.Name == name && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5)
            Document.History.ReplaceLast(last, new LabelStyleCommand(name, g, last.Before, after, ApplyStyle));
        else
            Document.History.Push(new LabelStyleCommand(name, g, before, after, ApplyStyle));
        AfterEdit($"{name} ({g})");
    }

    private void ApplyStyle(LabelGroup g, LabelStyle? s)
    {
        var styles = Document.Settings.LabelStyles ??= new();
        if (s == null) styles.Remove(g); else styles[g] = s;
        RenderAllLabels();
        if (Document.History.IsApplying) LoadGroupStyle();
    }

    // ---------------- Overlay, keys ----------------

    private void UpdateLabelOverlay()
    {
        if (SelectedTool.Kind != ToolKind.Text) return;
        if (SelectedLabel is not { } l) { if (Overlay != null) { Overlay = null; CanvasInvalidated?.Invoke(); } return; }
        if (l.CurvePath() is { } path)
            Overlay = new ToolOverlay
            {
                Stroke = path, StrokeColor = new SKColor(0x5B, 0x9B, 0xD5, 200), StrokeWidth = (float)(1.5 / Math.Max(ViewScale, 0.0001)), StrokeAntialias = true,
                Handles = CurveHandles(l),
            };
        else if (LabelCorners(l) is { } c)
            Overlay = new ToolOverlay { Frame = c, FrameHandles = c };
        else
        {
            // no text yet: a small box where the label starts
            var h = (float)(StyleOf(l.Group).Size * l.Scale / 100 / 2);
            SKPoint[] box = [new(l.X - h, l.Y - h), new(l.X + h, l.Y - h), new(l.X + h, l.Y + h), new(l.X - h, l.Y + h)];
            Overlay = new ToolOverlay { Frame = box };
        }
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Called when the tool or the selected layer changes.</summary>
    private void OnLabelToolChanged()
    {
        if (SelectedTool.Kind != ToolKind.Text)
        {
            if (IsNaming) StopNaming();
            DropEmptyNewLabel();
            if (_labelId != null && Overlay != null && _move == null && SelectedTool.Kind is not (ToolKind.Move or ToolKind.Flag)) { Overlay = null; CanvasInvalidated?.Invoke(); }
        }
        else UpdateLabelOverlay();
        OnPropertyChanged(nameof(HasSelectedLabel));
    }

    public bool NudgeLabel(int dx, int dy)
    {
        if (SelectedTool.Kind != ToolKind.Text || SelectedLabel == null) return false;
        EditSelectedLabel("Move Label", l => l.Offset(dx, dy));
        return true;
    }

    /// <summary>Delete with the Text tool removes the selected label.</summary>
    public bool DeleteSelectedLabel()
    {
        if (SelectedTool.Kind != ToolKind.Text || SelectedLabel is not { } l || _labelNode is not { Labels: { } list } node) return false;
        if (node.IsLocked) { StatusMessage = $"Layer \"{node.Name}\" is locked"; return true; }
        if (_labelIsNew) { l.TextEn = l.TextAr = ""; DropEmptyNewLabel(); UpdateLabelOverlay(); return true; }
        var start = LabelsCommand.Snapshot(list);
        var b = LabelRender.Bounds(l, StyleOf(l.Group), IsArabic);
        list.Remove(l);
        _labelId = null;
        RenderLabels(node, b);
        Document.History.Push(new LabelsCommand("Delete Label", list, start, LabelsCommand.Snapshot(list), () => LabelsUndone(node)));
        AfterEdit("Deleted the label");
        SyncLabelBar();
        UpdateLabelOverlay();
        return true;
    }

    /// <summary>Esc with the Text tool: lets go of the selected label.</summary>
    private bool DeselectLabel()
    {
        if (SelectedTool.Kind != ToolKind.Text || _labelId == null) return false;
        SelectLabel(null, null);
        return true;
    }
}
