using System.Diagnostics;
using Avalonia.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// Magic Wand and Paint Bucket work like Paint.NET 5: after a click the result stays "live".
/// Changing Tolerance, Contiguous, Gap Jump, Mode, Border-Lock, Opacity or the colour redoes it from
/// the same spot, and the handle at the clicked spot can be dragged to move it. Clicking somewhere
/// else, Enter, switching tools or any other edit finishes it; Esc removes it. Each change replaces
/// the previous result in the undo history, so Ctrl+Z always removes the whole thing in one step.
/// The work runs off the UI thread; quick slider moves are merged into one update.
/// </summary>
public partial class MainWindowViewModel
{
    private sealed class LiveFill
    {
        public required ToolKind Tool;
        public required double X, Y;
        public required bool ForceGlobal;          // Shift+click
        public required SelectionMode? ForcedMode; // Ctrl / Alt + click
        public required bool Secondary;            // right-click bucket
        public required SelectionMask? BaseSelection; // wand: selection before the click; bucket: the clip
        public required TileBuffer Layer;
        public IUndoCommand? Cmd;                  // the result currently in the history
        public bool Cancelled;                     // Esc while it was being worked out
        public LayerNode? StripeNode;              // the striped layer a stripes fill made
    }

    private static readonly HashSet<string> LiveProps =
        [nameof(Tolerance), nameof(Contiguous), nameof(GapJump), nameof(SelModeIndex), nameof(BorderLock),
         nameof(ToolOpacity), nameof(PrimaryColor), nameof(SecondaryColor), nameof(PatternIndex)];
    // (the stripe settings redo a live bucket fill from StripeOptionChanged)

    private LiveFill? _live;
    private bool _liveRunning, _liveAgain, _liveDragging;
    private SKPoint _liveDragPoint;

    private void LiveClick(double x, double y, bool secondary, KeyModifiers mods)
    {
        var p = new SKPoint((float)x, (float)y);
        if (_live != null && _live.Tool == SelectedTool.Kind && SKPoint.Distance(p, LiveHandle(_live)) * ViewScale <= 8)
        {
            _liveDragging = true; // drag the handle to move the clicked spot
            _liveDragPoint = p;
            return;
        }
        CommitLive();
        if (SelectedTool.Kind == ToolKind.Bucket && LayerLocked()) return;
        _live = new LiveFill
        {
            Tool = SelectedTool.Kind,
            X = x, Y = y,
            ForceGlobal = mods.HasFlag(KeyModifiers.Shift),
            ForcedMode = mods.HasFlag(KeyModifiers.Control) ? SelectionMode.Add : mods.HasFlag(KeyModifiers.Alt) ? SelectionMode.Subtract : null,
            Secondary = secondary,
            BaseSelection = _selection,
            Layer = Document.Layer,
        };
        ShowLiveHandle(p);
        RequestLiveUpdate();
    }

    private static SKPoint LiveHandle(LiveFill l) => new((float)(Math.Floor(l.X) + 0.5), (float)(Math.Floor(l.Y) + 0.5));

    private void ShowLiveHandle(SKPoint p)
    {
        Overlay = new ToolOverlay { Handles = [p] };
        CanvasInvalidated?.Invoke();
    }

    private void LiveDrag(double x, double y)
    {
        _liveDragPoint = new SKPoint((float)x, (float)y);
        ShowLiveHandle(_liveDragPoint);
    }

    private void LiveDragEnd()
    {
        _liveDragging = false;
        if (_live == null) return;
        _live.X = Math.Clamp(_liveDragPoint.X, 0, DocWidth - 1);
        _live.Y = Math.Clamp(_liveDragPoint.Y, 0, DocHeight - 1);
        ShowLiveHandle(LiveHandle(_live));
        RequestLiveUpdate();
    }

    /// <summary>Redo the live result with the current options (merged if one is already running).</summary>
    private async void RequestLiveUpdate()
    {
        if (_live == null) return;
        if (_liveRunning) { _liveAgain = true; return; }
        _liveRunning = true;
        IsBusy = true;
        try
        {
            do
            {
                _liveAgain = false;
                var live = _live;
                if (live == null || live.Layer != Document.Layer) break;
                if (live.Tool == ToolKind.Wand) await RunWand(live);
                else await RunBucket(live);
            } while (_liveAgain && _live != null);
        }
        catch (Exception ex) { StatusMessage = $"{SelectedTool.Name} failed: {ex.Message}"; }
        finally
        {
            _liveRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>Takes the live result back out of the history (only if it is still the last step).</summary>
    private void TakeLiveOff(LiveFill live)
    {
        if (live.Cmd != null && Document.History.Last == live.Cmd) Document.History.Undo();
        live.Cmd = null;
    }

    private async Task RunWand(LiveFill live)
    {
        var global = live.ForceGlobal || !Contiguous;
        var mode = live.ForcedMode ?? (SelectionMode)SelModeIndex;
        double tol = Tolerance; var gap = (int)GapJump; var lockB = BorderLock;
        int px = (int)Math.Floor(live.X), py = (int)Math.Floor(live.Y);
        var layer = live.Layer;
        var baseSel = live.BaseSelection;
        StatusMessage = "Selecting...";
        var sw = Stopwatch.StartNew();
        var (combined, count) = await Task.Run(() =>
        {
            var found = FloodFill.Find(layer, px, py, tol, !global, gap, lockBorders: lockB);
            var c = SelectionMask.Combine(baseSel, found, mode);
            if (!c.IsEmpty) OutlinesFor(c);
            return (c, found.CountPixels());
        });
        if (live.Cancelled) return;
        TakeLiveOff(live);
        var before = Document.History.Last;
        SetSelection(combined, null, "Magic Wand");
        live.Cmd = Document.History.Last != before ? Document.History.Last : null;
        if (_live != live) return;
        StatusMessage = $"Magic Wand ({(global ? "global" : "contiguous")}, {mode}, {tol:0}%): {count:N0} pixels in {sw.ElapsedMilliseconds} ms. "
            + "Change Tolerance or the options to adjust it, drag the handle to move it, Enter or click elsewhere to finish";
    }

    private async Task RunBucket(LiveFill live)
    {
        var global = live.ForceGlobal || !Contiguous;
        var color = ToSk(live.Secondary ? SecondaryColor : PrimaryColor);
        // per the user: no Opacity on the Bucket (the layer opacity is there for that)
        double tol = Tolerance, opacity = 1.0; var gap = (int)GapJump; var lockB = BorderLock;
        int px = (int)Math.Floor(live.X), py = (int)Math.Floor(live.Y);
        var layer = live.Layer;
        var clip = live.BaseSelection;
        // The region must be found on the pixels as they were before this fill.
        TakeLiveOff(live);
        if (PatternIndex == 2) { await RunAnnexBucket(live, global, tol, gap, lockB, px, py, clip); return; }
        if (PatternIndex == 1) { await RunStripeBucket(live, global, color, tol, opacity, gap, lockB, px, py, clip); return; }
        StatusMessage = "Filling...";
        var sw = Stopwatch.StartNew();
        var session = await Task.Run(() =>
        {
            var region = FloodFill.Find(layer, px, py, tol, !global, gap, lockB);
            if (clip != null) region = SelectionMask.Combine(clip, region, SelectionMode.Intersect);
            if (region.IsEmpty) return null;
            var sess = new TileEditSession(layer);
            PaintEngine.FillMask(layer, region, color, opacity, erase: false, sess);
            return sess;
        });
        if (live.Cancelled) { session?.Commit("Fill")?.Undo(); AfterEdit("Fill cancelled"); return; }
        if (session == null) { AfterEdit("Nothing to fill there"); return; }
        live.Cmd = PushEdit(session, global ? "Global Fill" : "Fill");
        if (_live != live) return;
        StatusMessage += $" ({tol:0}%) in {sw.ElapsedMilliseconds} ms. Change Tolerance or the options to adjust it, Enter or click elsewhere to finish"
            ;
    }

    /// <summary>Bucket with Pattern: Stripes: the region of the map layer, painted flat into the striped layer above it.</summary>
    private async Task RunStripeBucket(LiveFill live, bool global, SKColor color, double tol, double opacity, int gap, bool lockB, int px, int py, SelectionMask? clip)
    {
        if (StripeTarget(live.StripeNode) is not { } t) { AfterEdit("Pick a layer first"); return; }
        var (source, target, created) = t;
        if (created != null) live.StripeNode = target;
        var parts = new List<IUndoCommand>();
        if (created != null) parts.Add(created);
        if (RestyleStripes(target) is { } restyle) parts.Add(restyle);
        StatusMessage = "Filling stripes...";
        var sw = Stopwatch.StartNew();
        var dst = target.Pixels!;
        var session = await Task.Run(() =>
        {
            var region = FloodFill.Find(source, px, py, tol, !global, gap, lockB);
            if (clip != null) region = SelectionMask.Combine(clip, region, SelectionMode.Intersect);
            if (region.IsEmpty) return null;
            var sess = new TileEditSession(dst);
            PaintEngine.FillMask(dst, region, color, opacity, erase: false, sess);
            return sess;
        });
        var fill = session?.Commit("Fill");
        if (fill != null) parts.Add(fill);
        if (live.Cancelled || fill == null)
        {
            for (var i = parts.Count - 1; i >= 0; i--) parts[i].Undo();
            AfterEdit(live.Cancelled ? "Fill cancelled" : "Nothing to fill there");
            return;
        }
        live.Cmd = new CompositeCommand(global ? "Global Stripes Fill" : "Stripes Fill", parts);
        Document.History.Push(live.Cmd);
        AfterEdit($"Stripes into {target.Name} ({tol:0}%) in {sw.ElapsedMilliseconds} ms. Change the stripe width, gap, angle or colours to adjust it, Enter or click elsewhere to finish");
    }

    /// <summary>Keeps the live result as it is and stops following option changes.</summary>
    private void CommitLive()
    {
        if (_live == null) return;
        _live = null;
        _liveDragging = false;
        if (Overlay is { Stroke: null, Lasso: null }) Overlay = null;
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Esc: removes the live result.</summary>
    private void CancelLive()
    {
        if (_live is not { } live) return;
        _live = null;
        _liveDragging = false;
        live.Cancelled = true;
        TakeLiveOff(live);
        Overlay = null;
        AfterEdit(live.Tool == ToolKind.Wand ? "Selection cancelled" : "Fill cancelled");
    }
}
