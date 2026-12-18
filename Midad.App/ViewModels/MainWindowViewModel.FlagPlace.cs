using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// Phase 3, placing flags (Flag tool, G): pick a flag in the library, click the map, and it becomes
/// its own Flags layer at the top of the active era. With the Flag tool, a click on a flag selects it;
/// drag it to move, drag a corner to resize (its shape is kept), Delete removes it, arrow keys nudge it
/// (Shift: 10 px). New flags are as tall as the last flag placed or resized (per the user). Flags never
/// get a shadow.
/// </summary>
public partial class MainWindowViewModel
{
    private enum FlagDragKind { None, Move, Resize }

    private FlagDragKind _flagDrag;
    private int _flagCorner;
    private SKRectI _flagStart;
    private double _flagDownX, _flagDownY;
    private bool _flagJustPlaced;
    private bool _syncingFlagHeight;

    /// <summary>Height of new flags in map pixels; changing it resizes the selected flag.</summary>
    [ObservableProperty] private double _flagHeight = 120;

    /// <summary>The flag shown with handles: the selected layer, when it is a flag and the Flag tool is on.</summary>
    private LayerNode? SelectedFlag =>
        SelectedTool.Kind == ToolKind.Flag && SelectedLayer is { Flag: not null, Pixels: not null } n && n != _flagLetGo && n.IsVisible && !n.HiddenByParent && Attached(n) ? n : null;

    /// <summary>A flag let go with Enter or Ctrl+D: its layer stays selected, but it shows no handles until clicked again.</summary>
    private LayerNode? _flagLetGo;

    /// <summary>Enter / Ctrl+D (per the user): the placed flag loses its handles. True when there was one.</summary>
    private bool DeselectFlag()
    {
        if (SelectedFlag is not { } n) return false;
        _flagLetGo = n;
        OnFlagSelectionChanged();
        return true;
    }

    /// <summary>Per the user, the old flag maker's size: new flags are 120 px tall (smaller only on a tiny map).</summary>
    private int DefaultFlagHeight => Math.Clamp(Math.Min(120, Math.Min(DocWidth, DocHeight) / 4), 4, 120);

    private void ApplyFlagSettings(CanvasDocument doc)
    {
        _syncingFlagHeight = true;
        FlagHeight = doc.Settings.FlagHeight ?? DefaultFlagHeight;
        _syncingFlagHeight = false;
        LoadFlagLook();
        RenderAllFlags();
        _labelNode = null; _labelId = null; _labelIsNew = false; _pendingLayer = null;
        RenderAllLabels();
        LoadGroupStyle();
    }

    partial void OnFlagHeightChanged(double value)
    {
        var h = Math.Clamp((int)Math.Round(value), 1, 4000);
        Document.Settings.FlagHeight = h;
        if (_syncingFlagHeight || SelectedFlag is not { } n || n.Flag!.Rect.Height == h) return;
        if (n.IsLocked) { StatusMessage = $"Layer \"{n.Name}\" is locked"; return; }
        EditFlag(n, n.Flag.Resized(h), "Resize Flag", merge: true);
    }

    /// <summary>The flag under (x, y), the one drawn on top first; only shown flags count.</summary>
    private LayerNode? FlagAt(double x, double y)
    {
        var order = Document.DrawOrder();
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var (n, _, vis) = order[i];
            if (!vis || n.Flag is not { } f) continue;
            var r = FlagRender.Bounds(f, CurrentFlagLook);
            if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return n;
        }
        return null;
    }

    private static SKPoint[] FlagCorners(SKRectI r) =>
        [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];

    /// <summary>Which corner handle of the selected flag is under (x, y), or -1.</summary>
    private int FlagCornerAt(LayerNode n, double x, double y)
    {
        var tol = 7 / Math.Max(ViewScale, 0.0001);
        var pts = FlagCorners(n.Flag!.Rect);
        for (var i = 0; i < 4; i++)
            if (Math.Abs(pts[i].X - x) <= tol && Math.Abs(pts[i].Y - y) <= tol) return i;
        return -1;
    }

    private string? FlagHoverCursor(double x, double y)
    {
        if (SelectedFlag is { } sel && FlagCornerAt(sel, x, y) is var c and >= 0) return c is 0 or 2 ? "nwse" : "nesw";
        return FlagAt(x, y) != null ? "move" : null;
    }

    /// <summary>Shows the selected flag's box and corner handles (or clears them).</summary>
    private void UpdateFlagOverlay()
    {
        if (SelectedTool.Kind == ToolKind.Text) return; // the Text tool draws its own handles
        if (SelectedTool.Kind != ToolKind.Flag)
        {
            if (SelectedTool.Kind != ToolKind.Move && _move == null && Overlay?.Frame != null) { Overlay = null; CanvasInvalidated?.Invoke(); }
            return;
        }
        if (SelectedFlag is { } n)
        {
            var corners = FlagCorners(n.Flag!.Rect);
            Overlay = new ToolOverlay { Frame = corners, FrameHandles = corners };
        }
        else if (Overlay?.Frame != null) Overlay = null;
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Called when the selected layer or the tool changes: the height box shows the selected flag's height.</summary>
    private void OnFlagSelectionChanged()
    {
        if (SelectedFlag is { } n)
        {
            _syncingFlagHeight = true;
            FlagHeight = n.Flag!.Rect.Height;
            _syncingFlagHeight = false;
        }
        OnPropertyChanged(nameof(FlagNameText));
        OnPropertyChanged(nameof(HasSelectedFlag));
        UpdateFlagOverlay();
    }

    private void FlagDown(double x, double y, bool rightButton)
    {
        _flagDrag = FlagDragKind.None;
        _flagJustPlaced = false;
        if (rightButton) { FlagMenuAt(x, y); return; }
        _flagDownX = x; _flagDownY = y;

        if (SelectedFlag is { } sel && FlagCornerAt(sel, x, y) is var corner and >= 0)
        {
            if (sel.IsLocked) { StatusMessage = $"Layer \"{sel.Name}\" is locked"; return; }
            _flagDrag = FlagDragKind.Resize;
            _flagCorner = corner;
            _flagStart = sel.Flag!.Rect;
            return;
        }
        if (FlagAt(x, y) is { } hit)
        {
            _flagLetGo = null;
            if (SelectedLayer != hit) SelectedLayer = hit;
            OnFlagSelectionChanged();
            if (hit.IsLocked) { StatusMessage = $"Layer \"{hit.Name}\" is locked"; return; }
            _flagDrag = FlagDragKind.Move;
            _flagStart = hit.Flag!.Rect;
            StatusMessage = $"Flag: {hit.Name} (drag to move, drag a corner to resize, Delete removes it)";
            return;
        }
        if (PickedFlag is not { } card)
        {
            StatusMessage = "Pick a flag in the library on the left, then click the map to place it";
            return;
        }
        if (PlaceFlag(card.Entry, x, y) is { } placed)
        {
            _flagDrag = FlagDragKind.Move;
            _flagJustPlaced = true;
            _flagStart = placed.Flag!.Rect;
        }
    }

    /// <summary>
    /// Puts a library flag on the map, centred on (x, y), as a new Flags layer at the top of the active
    /// era (the Global Stack when there is no era). One undo step.
    /// </summary>
    public LayerNode? PlaceFlag(FlagEntry entry, double x, double y)
    {
        FlagPicture picture;
        try { picture = new FlagPicture(File.ReadAllBytes(Library.PathOf(entry))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage = $"Could not read {entry.File}: {ex.Message}";
            return null;
        }
        var height = Math.Clamp((int)Math.Round(FlagHeight), 1, 4000);
        var title = entry.ShortEn.Length > 0 ? entry.ShortEn : entry.Name;
        var flag = new PlacedFlag(picture)
        {
            Rect = PlacedFlag.Around(picture, x, y, height),
            Source = entry.File, NameEn = title, NameAr = entry.ShortAr, Year = entry.Year,
        };
        var era = ActiveEra;
        var name = entry.Year is { } y0 ? $"{title} flag {y0}" : $"{title} flag";
        var node = new LayerNode(name, LayerRole.Flags, Colors.Transparent, era) { Pixels = Document.NewBuffer(), Flag = flag };
        LearnNationColor(node);
        FlagRender.Render(node.Pixels, flag, CurrentFlagLook);
        AddNode(era?.Children ?? GlobalLayers, 0, node, "Place Flag");
        OnFlagSelectionChanged();
        StatusMessage = $"Placed {name} in {(era != null ? $"era {era.Name}" : "the Global Stack")} (drag to move, drag a corner to resize)";
        return node;
    }

    private void FlagDrag(double x, double y)
    {
        if (_flagDrag == FlagDragKind.None || SelectedLayer is not { Flag: { } f, Pixels: { } px }) return;
        var r = _flagDrag == FlagDragKind.Move
            ? SKRectI.Create(_flagStart.Left + (int)Math.Round(x - _flagDownX), _flagStart.Top + (int)Math.Round(y - _flagDownY), _flagStart.Width, _flagStart.Height)
            : PlacedFlag.FromCorner(f.Picture, _flagStart, _flagCorner, x, y);
        if (r == f.Rect) return;
        f.Rect = r;
        FlagRender.Render(px, f, CurrentFlagLook);
        UpdateFlagOverlay();
    }

    private void FlagUp()
    {
        var kind = _flagDrag;
        _flagDrag = FlagDragKind.None;
        if (kind == FlagDragKind.None || SelectedLayer is not { Flag: { } f, Pixels: { } px } n) return;
        if (kind == FlagDragKind.Resize) { _syncingFlagHeight = true; FlagHeight = f.Rect.Height; _syncingFlagHeight = false; }
        if (f.Rect != _flagStart && LearnNationColor(n)) RefreshNations();
        // a flag dragged while it is placed stays one step ("Place Flag" keeps the flag as it ends up)
        if (_flagJustPlaced || f.Rect == _flagStart) { _flagJustPlaced = false; return; }
        var after = f.Rect;
        Document.History.Push(new FlagEditCommand(kind == FlagDragKind.Move ? "Move Flag" : "Resize Flag", px, f, _flagStart, after, () => CurrentFlagLook, FlagChangedByUndo));
        AfterEdit(kind == FlagDragKind.Move ? $"Moved {n.Name}" : $"Resized {n.Name} to {after.Width} x {after.Height} px");
        UpdateFlagOverlay();
    }

    private void FlagChangedByUndo()
    {
        OnFlagSelectionChanged();
        CanvasInvalidated?.Invoke();
    }

    /// <summary>
    /// Moves / resizes a flag as one undo step; with <paramref name="merge"/>, repeated changes within
    /// 1.5 s (height box clicks, arrow-key nudges) become one step.
    /// </summary>
    private void EditFlag(LayerNode n, SKRectI to, string name, bool merge)
    {
        if (n.Flag is not { } f || n.Pixels is not { } px || f.Rect == to) return;
        var before = f.Rect;
        var last = Document.History.Last as FlagEditCommand;
        var join = merge && last != null && last.Flag == f && last.Name == name && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5 && last.After == before;
        f.Rect = to;
        FlagRender.Render(px, f, CurrentFlagLook);
        LearnNationColor(n);
        var cmd = new FlagEditCommand(name, px, f, join ? last!.Before : before, to, () => CurrentFlagLook, FlagChangedByUndo);
        if (join) Document.History.ReplaceLast(last!, cmd); else Document.History.Push(cmd);
        AfterEdit($"{name}: {to.Width} x {to.Height} px at {to.Left}, {to.Top}");
        UpdateFlagOverlay();
    }

    /// <summary>Arrow keys with the Flag tool: nudge the selected flag (Shift: 10 px). False when there is none.</summary>
    public bool NudgeFlag(int dx, int dy)
    {
        if (SelectedFlag is not { } n) return false;
        if (n.IsLocked) { StatusMessage = $"Layer \"{n.Name}\" is locked"; return true; }
        var r = n.Flag!.Rect;
        EditFlag(n, SKRectI.Create(r.Left + dx, r.Top + dy, r.Width, r.Height), "Move Flag", merge: true);
        return true;
    }

    /// <summary>Delete with the Flag tool removes the selected flag (its layer); otherwise erases the selection.</summary>
    public void DeletePressed()
    {
        if (DeleteSelectedLabel()) return;
        if (SelectedFlag is { } n)
        {
            if (n.IsLocked) { StatusMessage = $"Layer \"{n.Name}\" is locked"; return; }
            DeleteLayerCommand.Execute(n);
            return;
        }
        EraseSelectionCommand.Execute(null);
    }

    /// <summary>Esc with the Flag tool: lets go of the picked library flag, so clicks only select.</summary>
    private bool CancelFlagPick()
    {
        if (SelectedTool.Kind != ToolKind.Flag || PickedFlag == null) return false;
        PickedFlag = null;
        StatusMessage = "No flag picked: clicks on the map now only select flags";
        return true;
    }
}
