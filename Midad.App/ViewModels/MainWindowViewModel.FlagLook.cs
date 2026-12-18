using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// How placed flags look (per the user: a thin frame and the name above each flag, following ENG | AR), the
/// selected flag's name, and dragging a flag from the library straight onto the map.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Frame around every flag of the map, % of the flag's height (0 = none).</summary>
    [ObservableProperty] private double _flagFrame = 5;
    /// <summary>Names above the flags.</summary>
    [ObservableProperty] private bool _flagNames = true;
    /// <summary>Name size, % of the band above the flag.</summary>
    [ObservableProperty] private double _flagNameSize = 80;

    private bool _loadingFlagLook;

    public FlagLook CurrentFlagLook => new(
        Frame: Math.Clamp(FlagFrame, 0, 50),
        Names: FlagNames,
        NameSize: Math.Clamp(FlagNameSize, 5, 200),
        Arabic: IsArabic);

    private void LoadFlagLook()
    {
        var s = Document.Settings;
        _loadingFlagLook = true;
        FlagFrame = s.FlagFramePct ?? 5;
        FlagNames = s.FlagNames ?? true;
        FlagNameSize = s.FlagTextPct ?? 80;
        _loadingFlagLook = false;
        var look = CurrentFlagLook;
        _lookNow = new LookState(look.Frame, look.Names, look.NameSize);
    }

    /// <summary>Redraws every placed flag (look or language changed).</summary>
    public void RenderAllFlags()
    {
        var look = CurrentFlagLook;
        foreach (var n in Document.AllNodes())
            if (n is { PlacedFlags: { } flags, Pixels: { } px }) FlagRender.RenderAll(px, flags, look);
        UpdateFlagOverlay();
        CanvasInvalidated?.Invoke();
    }

    partial void OnIsEnglishChanged(bool value)
    {
        RenderAllFlags();
        RenderAllLabels();
        RefreshNations();
        OnPropertyChanged(nameof(FlagNameText));
        OnPropertyChanged(nameof(FlagNameLabel));
    }

    partial void OnFlagFrameChanged(double value) => LookChanged("Flag Frame");
    partial void OnFlagNamesChanged(bool value) => LookChanged(value ? "Show Flag Names" : "Hide Flag Names");
    partial void OnFlagNameSizeChanged(double value) => LookChanged("Flag Name Size");

    private sealed record LookState(double? Frame, bool? Names, double? Size);

    private sealed class FlagLookCommand(string name, LookState before, LookState after, Action<LookState> apply) : IUndoCommand
    {
        public string Name { get; } = name;
        public LookState Before { get; } = before;
        public LookState After { get; } = after;
        public DateTime Made { get; } = DateTime.UtcNow;
        public void Undo() => apply(Before);
        public void Redo() => apply(After);
    }

    private LookState _lookNow = new(5, true, 80);

    /// <summary>A change of the flag look: one undo step (repeated clicks within 1.5 s join it); every flag is redrawn.</summary>
    private void LookChanged(string name)
    {
        if (_loadingFlagLook) return;
        var look = CurrentFlagLook;
        var after = new LookState(look.Frame, look.Names, look.NameSize);
        var before = _lookNow;
        if (after == before) return;
        ApplyLookState(after, fromUndo: false);
        var last = Document.History.Last as FlagLookCommand;
        if (last != null && last.Name == name && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5 && last.After == before)
            Document.History.ReplaceLast(last, new FlagLookCommand(name, last.Before, after, s => ApplyLookState(s, fromUndo: true)));
        else
            Document.History.Push(new FlagLookCommand(name, before, after, s => ApplyLookState(s, fromUndo: true)));
        AfterEdit(name);
    }

    private void ApplyLookState(LookState s, bool fromUndo)
    {
        _lookNow = s;
        Document.Settings.FlagFramePct = s.Frame;
        Document.Settings.FlagNames = s.Names;
        Document.Settings.FlagTextPct = s.Size;
        if (fromUndo) LoadFlagLook();
        RenderAllFlags();
    }

    // ---------------- The selected flag's name ----------------

    public string FlagNameLabel => IsArabic ? "Name (AR)" : "Name";
    public bool HasSelectedFlag => SelectedFlag != null;

    /// <summary>The selected flag's name in the current language; typing changes it (one undo step per pause).</summary>
    public string FlagNameText
    {
        get => SelectedFlag?.Flag is { } f ? (IsArabic ? f.NameAr : f.NameEn) : "";
        set
        {
            if (SelectedFlag is not { } r) return;
            var f = r.Flag;
            var arabic = IsArabic;
            var before = arabic ? f.NameAr : f.NameEn;
            if (before == value) return;
            void Set(string v)
            {
                var look = CurrentFlagLook;
                var old = FlagRender.Bounds(f, look);
                if (arabic) f.NameAr = v; else f.NameEn = v;
                FlagRender.RenderAll(r.Pixels, r.List, look, SKRectI.Union(old, FlagRender.Bounds(f, look)));
                RefreshNations();
                OnPropertyChanged(nameof(FlagNameText));
                CanvasInvalidated?.Invoke();
            }
            Set(value);
            var last = Document.History.Last as FlagNameCommand;
            if (last != null && last.Flag == f && last.Arabic == arabic && (DateTime.UtcNow - last.Made).TotalSeconds < 1.5)
                Document.History.ReplaceLast(last, new FlagNameCommand(f, arabic, last.Before, value, Set));
            else
                Document.History.Push(new FlagNameCommand(f, arabic, before, value, Set));
            AfterEdit($"Flag name: {value}");
        }
    }

    private sealed class FlagNameCommand(PlacedFlag flag, bool arabic, string before, string after, Action<string> set) : IUndoCommand
    {
        public string Name => "Rename Flag";
        public PlacedFlag Flag { get; } = flag;
        public bool Arabic { get; } = arabic;
        public string Before { get; } = before;
        public DateTime Made { get; } = DateTime.UtcNow;
        public void Undo() => set(Before);
        public void Redo() => set(after);
    }

    // ---------------- Dragging from the library ----------------

    private (FlagEntry Entry, FlagPicture? Picture)? _libraryDrag;

    private FlagPicture? DragPicture(FlagEntry entry)
    {
        if (_libraryDrag is { } d && d.Entry == entry) return d.Picture;
        FlagPicture? p = null;
        try { p = new FlagPicture(File.ReadAllBytes(Library.PathOf(entry))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        _libraryDrag = (entry, p);
        return p;
    }

    /// <summary>A library flag dragged over the map (per the user: hold the left button on a card and drop it on the map).</summary>
    public void LibraryDragOver(FlagEntry entry, double x, double y, bool overMap)
    {
        if (!overMap || DragPicture(entry) is not { } pic)
        {
            if (Overlay?.Preview != null) { Overlay = null; CanvasInvalidated?.Invoke(); }
            UpdateFlagOverlay();
            return;
        }
        var r = PlacedFlag.Around(pic, x, y, Math.Clamp((int)Math.Round(FlagHeight), 1, 4000));
        var img = pic.Image;
        SKPoint[] corners = [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];
        Overlay = new ToolOverlay
        {
            Preview = img,
            PreviewMatrix = SKMatrix.CreateScale(r.Width / (float)img.Width, r.Height / (float)img.Height).PostConcat(SKMatrix.CreateTranslation(r.Left, r.Top)),
            PreviewOpacity = 0.85f,
            Frame = corners,
        };
        CanvasInvalidated?.Invoke();
    }

    /// <summary>The drag ended: over the map the flag is placed there (one undo step).</summary>
    public void LibraryDrop(FlagEntry entry, double x, double y, bool overMap)
    {
        _libraryDrag = null;
        Overlay = null;
        if (overMap && !IsBusy) PlaceFlag(entry, x, y);
        else UpdateFlagOverlay();
        CanvasInvalidated?.Invoke();
    }
}
