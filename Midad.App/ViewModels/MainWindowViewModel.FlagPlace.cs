using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>A placed flag and the Flags layer that holds it.</summary>
public sealed record FlagRef(LayerNode Node, PlacedFlag Flag)
{
    public List<PlacedFlag> List => Node.PlacedFlags!;
    public TileBuffer Pixels => Node.Pixels!;
}

/// <summary>
/// Phase 3, placing flags (Flag tool, G): pick a flag in the library, click the map, and it goes into the
/// active era's Flags layer (per the user: one Flags layer per era holds all its flags; made at the top of the era
/// with the first flag). With the Flag tool, a click on a flag selects it;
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

    /// <summary>The flag picked inside the selected Flags layer.</summary>
    private PlacedFlag? _flagSel;

    /// <summary>The flag shown with handles: the picked flag of the selected Flags layer, while the Flag tool is on.</summary>
    private FlagRef? SelectedFlag =>
        SelectedTool.Kind == ToolKind.Flag && SelectedLayer is { PlacedFlags: { } list, Pixels: not null } n && _flagSel is { } f
        && list.Contains(f) && f != _flagLetGo && n.IsVisible && !n.HiddenByParent && Attached(n) ? new FlagRef(n, f) : null;

    /// <summary>The flag picked in the selected Flags layer (whatever the tool), or null.</summary>
    public FlagRef? CurrentFlag => SelectedLayer is { PlacedFlags: { } list, Pixels: not null } n && _flagSel is { } f && list.Contains(f) ? new FlagRef(n, f) : null;

    /// <summary>A flag let go with Enter or Ctrl+D: its layer stays selected, but it shows no handles until clicked again.</summary>
    private PlacedFlag? _flagLetGo;

    /// <summary>Enter / Ctrl+D (per the user): the placed flag loses its handles. True when there was one.</summary>
    private bool DeselectFlag()
    {
        if (SelectedFlag is not { } r) return false;
        _flagLetGo = r.Flag;
        OnFlagSelectionChanged();
        return true;
    }

    /// <summary>Selects a flag: its layer becomes the selected layer and the flag gets its handles.</summary>
    private void SelectFlag(FlagRef r)
    {
        _flagSel = r.Flag;
        _flagLetGo = null;
        if (SelectedLayer != r.Node) SelectedLayer = r.Node;
        OnFlagSelectionChanged();
    }

    /// <summary>Per the user, the old flag maker's size: new flags are 120 px tall (smaller only on a tiny map).</summary>
    private int DefaultFlagHeight => Math.Clamp(Math.Min(120, Math.Min(DocWidth, DocHeight) / 4), 4, 120);

    private void ApplyFlagSettings(CanvasDocument doc)
    {
        _syncingFlagHeight = true;
        FlagHeight = doc.Settings.FlagHeight ?? DefaultFlagHeight;
        _syncingFlagHeight = false;
        _flagSel = null; _flagLetGo = null;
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
        if (_syncingFlagHeight || SelectedFlag is not { } r || r.Flag.Rect.Height == h) return;
        if (r.Node.IsLocked) { StatusMessage = $"Layer \"{r.Node.Name}\" is locked"; return; }
        EditFlag(r, r.Flag.Resized(h), "Resize Flag", merge: true);
    }

    /// <summary>Every placed flag of the map with its layer, as drawn (bottom first; hidden ones included).</summary>
    public IEnumerable<FlagRef> AllFlags() =>
        Document.AllNodes().Where(n => n.PlacedFlags != null && n.Pixels != null).SelectMany(n => n.PlacedFlags!.Select(f => new FlagRef(n, f)));

    /// <summary>The flag under (x, y), the one drawn on top first; only shown flags count.</summary>
    private FlagRef? FlagAt(double x, double y)
    {
        var order = Document.DrawOrder();
        var look = CurrentFlagLook;
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var (n, _, vis) = order[i];
            if (!vis || n.PlacedFlags is not { } list) continue;
            for (var k = list.Count - 1; k >= 0; k--)
            {
                var r = FlagRender.Bounds(list[k], look);
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return new FlagRef(n, list[k]);
            }
        }
        return null;
    }

    private static SKPoint[] FlagCorners(SKRectI r) =>
        [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];

    /// <summary>Which corner handle of the selected flag is under (x, y), or -1.</summary>
    private int FlagCornerAt(PlacedFlag f, double x, double y)
    {
        var tol = 7 / Math.Max(ViewScale, 0.0001);
        var pts = FlagCorners(f.Rect);
        for (var i = 0; i < 4; i++)
            if (Math.Abs(pts[i].X - x) <= tol && Math.Abs(pts[i].Y - y) <= tol) return i;
        return -1;
    }

    private string? FlagHoverCursor(double x, double y)
    {
        if (SelectedFlag is { } sel && FlagCornerAt(sel.Flag, x, y) is var c and >= 0) return c is 0 or 2 ? "nwse" : "nesw";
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
        if (SelectedFlag is { } r)
        {
            var corners = FlagCorners(r.Flag.Rect);
            Overlay = new ToolOverlay { Frame = corners, FrameHandles = corners };
        }
        else if (Overlay?.Frame != null) Overlay = null;
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Called when the selected layer, flag or tool changes: the height box shows the selected flag's height.</summary>
    private void OnFlagSelectionChanged()
    {
        if (SelectedFlag is { } r)
        {
            _syncingFlagHeight = true;
            FlagHeight = r.Flag.Rect.Height;
            _syncingFlagHeight = false;
        }
        OnPropertyChanged(nameof(FlagNameText));
        OnPropertyChanged(nameof(HasSelectedFlag));
        UpdateFlagOverlay();
        MarkCurrentNation();
    }

    private void FlagDown(double x, double y, bool rightButton)
    {
        _flagDrag = FlagDragKind.None;
        _flagJustPlaced = false;
        if (rightButton) { FlagMenuAt(x, y); return; }
        _flagDownX = x; _flagDownY = y;

        if (SelectedFlag is { } sel && FlagCornerAt(sel.Flag, x, y) is var corner and >= 0)
        {
            if (sel.Node.IsLocked) { StatusMessage = $"Layer \"{sel.Node.Name}\" is locked"; return; }
            _flagDrag = FlagDragKind.Resize;
            _flagCorner = corner;
            _flagStart = sel.Flag.Rect;
            return;
        }
        if (FlagAt(x, y) is { } hit)
        {
            SelectFlag(hit);
            if (hit.Node.IsLocked) { StatusMessage = $"Layer \"{hit.Node.Name}\" is locked"; return; }
            _flagDrag = FlagDragKind.Move;
            _flagStart = hit.Flag.Rect;
            StatusMessage = $"Flag: {FlagTitle(hit.Flag)} (drag to move, drag a corner to resize, Delete removes it)";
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
            _flagStart = placed.Flag.Rect;
        }
    }

    /// <summary>The Flags layer of an era (or of the Global Stack when there is no era): the top one directly inside it.</summary>
    private LayerNode? FlagsLayerOf(LayerNode? era) =>
        (era?.Children ?? GlobalLayers).FirstOrDefault(n => n.PlacedFlags != null && n.Pixels != null);

    /// <summary>
    /// Puts a library flag on the map, centred on (x, y), into the active era's Flags layer (made at the top of the
    /// era with its first flag; the Global Stack when there is no era). One undo step.
    /// </summary>
    public FlagRef? PlaceFlag(FlagEntry entry, double x, double y)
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
        var look = CurrentFlagLook;
        FlagRef placed;
        if (FlagsLayerOf(era) is { } layer)
        {
            if (layer.IsLocked) { StatusMessage = $"Layer \"{layer.Name}\" is locked"; return null; }
            placed = new FlagRef(layer, flag);
            LearnNationColor(placed);
            var before = layer.PlacedFlags!.ToList();
            var cmd = new FlagListCommand("Place Flag", layer.PlacedFlags!, layer.Pixels!, before, [.. before, flag], () => CurrentFlagLook, FlagListChanged);
            cmd.Redo();
            Document.History.Push(cmd);
            _flagSel = flag; _flagLetGo = null;
            if (SelectedLayer != layer) SelectedLayer = layer;
            AfterEdit("Place Flag");
        }
        else
        {
            var node = new LayerNode(FlagsLayerName(era), LayerRole.Flags, Colors.Transparent, era) { Pixels = Document.NewBuffer(), PlacedFlags = [flag] };
            placed = new FlagRef(node, flag);
            LearnNationColor(placed);
            FlagRender.RenderAll(node.Pixels, node.PlacedFlags, look);
            _flagSel = flag; _flagLetGo = null;
            AddNode(era?.Children ?? GlobalLayers, 0, node, "Place Flag");
        }
        OnFlagSelectionChanged();
        RefreshNations();
        StatusMessage = $"Placed {title}{(entry.Year is { } y0 ? $" {y0}" : "")} in {(era != null ? $"era {era.Name}" : "the Global Stack")} (drag to move, drag a corner to resize)";
        return placed;
    }

    private void FlagListChanged()
    {
        OnFlagSelectionChanged();
        RefreshNations();
        CanvasInvalidated?.Invoke();
    }

    private void FlagDrag(double x, double y)
    {
        if (_flagDrag == FlagDragKind.None || SelectedFlag is not { } r) return;
        var f = r.Flag;
        var to = _flagDrag == FlagDragKind.Move
            ? SKRectI.Create(_flagStart.Left + (int)Math.Round(x - _flagDownX), _flagStart.Top + (int)Math.Round(y - _flagDownY), _flagStart.Width, _flagStart.Height)
            : PlacedFlag.FromCorner(f.Picture, _flagStart, _flagCorner, x, y);
        if (to == f.Rect) return;
        var look = CurrentFlagLook;
        var old = FlagRender.Bounds(f, look);
        f.Rect = to;
        FlagRender.RenderAll(r.Pixels, r.List, look, SKRectI.Union(old, FlagRender.Bounds(f, look)));
        UpdateFlagOverlay();
    }

    private void FlagUp()
    {
        var kind = _flagDrag;
        _flagDrag = FlagDragKind.None;
        if (kind == FlagDragKind.None || SelectedFlag is not { } r) return;
        var f = r.Flag;
        if (kind == FlagDragKind.Resize) { _syncingFlagHeight = true; FlagHeight = f.Rect.Height; _syncingFlagHeight = false; }
        if (f.Rect != _flagStart && LearnNationColor(r)) RefreshNations();
        // a flag dragged while it is placed stays one step ("Place Flag" keeps the flag as it ends up)
        if (_flagJustPlaced || f.Rect == _flagStart) { _flagJustPlaced = false; return; }
        var after = f.Rect;
        Document.History.Push(new FlagEditCommand(kind == FlagDragKind.Move ? "Move Flag" : "Resize Flag", r.Pixels, r.List, f, _flagStart, after, () => CurrentFlagLook, FlagChangedByUndo));
        AfterEdit(kind == FlagDragKind.Move ? $"Moved {FlagTitle(f)}" : $"Resized {FlagTitle(f)} to {after.Width} x {after.Height} px");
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
    private void EditFlag(FlagRef r, SKRectI to, string name, bool merge)
    {
        var f = r.Flag;
        if (f.Rect == to) return;
        var before = f.Rect;
        var last = Document.History.Last as FlagEditCommand;
        var join = merge && last != null && last.Flag == f && last.Name == name && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5 && last.After == before;
        var cmd = new FlagEditCommand(name, r.Pixels, r.List, f, join ? last!.Before : before, to, () => CurrentFlagLook, FlagChangedByUndo);
        var look = CurrentFlagLook;
        var old = FlagRender.Bounds(f, look);
        f.Rect = to;
        FlagRender.RenderAll(r.Pixels, r.List, look, SKRectI.Union(old, FlagRender.Bounds(f, look)));
        LearnNationColor(r);
        if (join) Document.History.ReplaceLast(last!, cmd); else Document.History.Push(cmd);
        AfterEdit($"{name}: {to.Width} x {to.Height} px at {to.Left}, {to.Top}");
        UpdateFlagOverlay();
    }

    /// <summary>Arrow keys with the Flag tool: nudge the selected flag (Shift: 10 px). False when there is none.</summary>
    public bool NudgeFlag(int dx, int dy)
    {
        if (SelectedFlag is not { } r) return false;
        if (r.Node.IsLocked) { StatusMessage = $"Layer \"{r.Node.Name}\" is locked"; return true; }
        var rc = r.Flag.Rect;
        EditFlag(r, SKRectI.Create(rc.Left + dx, rc.Top + dy, rc.Width, rc.Height), "Move Flag", merge: true);
        return true;
    }

    /// <summary>Delete with the Flag tool removes the selected flag; otherwise erases the selection.</summary>
    public void DeletePressed()
    {
        if (DeleteSelectedLabel()) return;
        if (SelectedFlag is { } r)
        {
            DeleteFlag(r);
            return;
        }
        EraseSelectionCommand.Execute(null);
    }

    /// <summary>Removes a placed flag from its Flags layer (the layer stays). One undo step.</summary>
    public void DeleteFlag(FlagRef r)
    {
        if (r.Node.IsLocked) { StatusMessage = $"Layer \"{r.Node.Name}\" is locked"; return; }
        if (!r.List.Contains(r.Flag)) return;
        var before = r.List.ToList();
        var cmd = new FlagListCommand("Delete Flag", r.List, r.Pixels, before, before.Where(f => f != r.Flag).ToList(), () => CurrentFlagLook, FlagListChanged);
        cmd.Redo();
        Document.History.Push(cmd);
        AfterEdit($"Deleted {FlagTitle(r.Flag)}");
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
