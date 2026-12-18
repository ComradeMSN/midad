using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// The layer panel: Eras and Global Stack views of the document's layer tree. Every layer has its
/// own pixels; tools paint on the selected one. Adding, deleting, duplicating, moving and merging
/// layers are undo steps (like Paint.NET). Thumbnails refresh shortly after a layer changes.
/// </summary>
public partial class MainWindowViewModel
{
    public ObservableCollection<LayerNode> EraLayers => Document.Eras;
    public ObservableCollection<LayerNode> GlobalLayers => Document.Globals;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGlobalView), nameof(CurrentLayers), nameof(PanelTab))] private bool _isErasView = true;
    public bool IsGlobalView { get => !IsErasView; set => IsErasView = !value; }
    public ObservableCollection<LayerNode> CurrentLayers => IsErasView ? EraLayers : GlobalLayers;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedLayer))] private LayerNode? _selectedLayer;
    public bool HasSelectedLayer => SelectedLayer != null;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EraText))] private LayerNode? _activeEra;
    public string EraText => $"Era: {ActiveEra?.Name ?? "-"}";

    /// <summary>Blend modes offered in the Mode box (Paint.NET's names).</summary>
    public static string[] BlendModes { get; } =
        ["Normal", "Multiply", "Color Burn", "Color Dodge", "Reflect", "Glow", "Overlay", "Difference", "Negation", "Lighten", "Darken", "Screen", "Xor",
         "Hard Light", "Soft Light", "Color", "Luminosity", "Hue", "Saturation"];

    // the layer last worked on in each view (per the user: switching tabs brings it back)
    private LayerNode? _lastEraLayer, _lastGlobalLayer;

    private static bool InTree(IEnumerable<LayerNode> list, LayerNode n) => list.Any(x => x == n || InTree(x.Children, n));

    partial void OnIsErasViewChanged(bool value)
    {
        // Re-assert a selection so the Mode / Opacity controls never go blank.
        if (SelectedLayer != null && CurrentLayers.Contains(Root(SelectedLayer))) return;
        var remembered = value ? _lastEraLayer : _lastGlobalLayer;
        if (remembered != null && InTree(CurrentLayers, remembered)) { SelectedLayer = remembered; return; }
        SelectedLayer = value
            ? (ActiveEra?.Children.FirstOrDefault() ?? EraLayers.FirstOrDefault())
            : GlobalLayers.FirstOrDefault();
    }

    private LayerNode? _lastCycled;

    /// <summary>
    /// Ctrl+click on the eye of a layer in a one-at-a-time group (per the user): shows only that one;
    /// Ctrl+click again shows the next member that can be seen (members in a hidden folder are skipped),
    /// looping back to the first.
    /// </summary>
    public void CycleGroup(LayerNode n)
    {
        if (n.Group == 0) { StatusMessage = "Ctrl+click on an eye steps through a one-at-a-time group; this layer is not in one"; return; }
        var members = Document.AllNodes().Where(x => x.Group == n.Group).ToList();
        var target = n;
        var shown = members.Where(m => m.IsVisible).ToList();
        if (_lastCycled == n && shown.Count == 1)
        {
            var i = members.IndexOf(shown[0]);
            target = Enumerable.Range(1, members.Count).Select(k => members[(i + k) % members.Count]).FirstOrDefault(m => !m.HiddenByParent) ?? shown[0];
        }
        _lastCycled = n;
        foreach (var m in members) m.IsVisible = m == target;
        StatusMessage = $"Group {n.Group}: showing {target.Name} (Ctrl+click again for the next one)";
    }

    private static LayerNode Root(LayerNode n) { while (n.Parent != null) n = n.Parent; return n; }
    private static LayerNode? EraOf(LayerNode n) { for (LayerNode? p = n; p != null; p = p.Parent) if (p.IsEra) return p; return null; }

    partial void OnSelectedLayerChanged(LayerNode? value)
    {
        if (value != null) { if (EraLayers.Contains(Root(value))) _lastEraLayer = value; else if (GlobalLayers.Contains(Root(value))) _lastGlobalLayer = value; }
        SyncGlowPanel();
        LoadStripeOptions(value);
        UpdateLinkHighlights();
        OnFlagSelectionChanged();
        MarkCurrentNation();
        if (value == null) return;
        if ((value.Pixels ?? (value.IsContainer ? FolderPaintTarget(value)?.Pixels : null)) is { } px && px != Document.Layer)
        {
            DropPending(); // a line / live fill stays on the layer it was made on
            Document.Layer = px;
        }
        var era = EraOf(value);
        if (era != null && era != ActiveEra) SetActiveEra(era);
        IsErasView = EraLayers.Contains(Root(value));
        StatusMessage = value.Pixels != null ? $"Layer: {value.Name}{value.RoleSuffix}"
            : FolderPaintTarget(value) is { } t ? $"{(value.IsEra ? "Era" : "Folder")}: {value.Name} (painting goes to {t.Name})"
            : $"{(value.IsEra ? "Era" : "Folder")}: {value.Name}";
    }

    private CanvasDocument? _hookedDoc;

    partial void OnDocumentChanged(CanvasDocument value)
    {
        HookGroups();
        HookLayerUndo();
        HookGlow();
        WatchDirty();
        IgnoreLayerChangesThisTick();
        HookFlagSync();
        foreach (var e in value.Eras) e.IsExpanded = false; // per the user: eras start folded
        ApplyMapSettings(value);
        OnPropertyChanged(nameof(EraLayers));
        OnPropertyChanged(nameof(GlobalLayers));
        OnPropertyChanged(nameof(CurrentLayers));
        WatchHistory();
        var active = EraLayers.FirstOrDefault(e => e.IsActiveEra) ?? EraLayers.FirstOrDefault();
        if (active != null) SetActiveEra(active);
        SelectedLayer = active?.Children.FirstOrDefault(c => c.Pixels == value.Layer)
                        ?? value.RasterLayers().FirstOrDefault(l => l.Pixels == value.Layer)
                        ?? value.RasterLayers().FirstOrDefault();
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

    /// <summary>The list a node sits in (its folder's children, or a top-level list).</summary>
    private ObservableCollection<LayerNode> SiblingsOf(LayerNode n) =>
        n.Parent?.Children ?? (EraLayers.Contains(n) ? EraLayers : GlobalLayers);

    // ---------------- Undoable tree edits ----------------

    private void Insert(ObservableCollection<LayerNode> list, int index, LayerNode n)
    {
        list.Insert(Math.Clamp(index, 0, list.Count), n);
        if (n.Parent != null) n.Parent.IsExpanded = true;
    }

    /// <summary>Puts a node into the tree as one undo step and selects it.</summary>
    private void AddNode(ObservableCollection<LayerNode> list, int index, LayerNode n, string name)
    {
        DropPending();
        var before = SelectedLayer;
        Insert(list, index, n);
        SelectedLayer = n;
        Document.History.Push(new LayerCommand(name,
            () => { list.Remove(n); SelectedLayer = before != null && Attached(before) ? before : Document.RasterLayers().FirstOrDefault(); },
            () => { Insert(list, index, n); SelectedLayer = n; }));
        AfterEdit(name);
    }

    private bool Attached(LayerNode n) => Document.AllNodes().Contains(n);

    /// <summary>A new empty layer above the selected one (inside the selected era in the Eras view).</summary>
    [RelayCommand]
    private void NewLayer()
    {
        LayerNode? parent;
        ObservableCollection<LayerNode> list;
        int index;
        if (SelectedLayer is { IsFolder: true } folder)
        {
            parent = folder;
            list = folder.Children;
            index = 0;
        }
        else if (IsErasView)
        {
            parent = SelectedLayer?.IsEra == true ? SelectedLayer : SelectedLayer?.Parent ?? ActiveEra;
            if (parent == null) { NewEra(); return; }
            list = parent.Children;
            index = SelectedLayer != null && list.Contains(SelectedLayer) ? list.IndexOf(SelectedLayer) : 0;
        }
        else
        {
            parent = null;
            list = GlobalLayers;
            index = SelectedLayer != null && list.Contains(SelectedLayer) ? list.IndexOf(SelectedLayer) : 0;
        }
        var n = new LayerNode(NextLayerName(), LayerRole.EraMap, Colors.Transparent, parent) { Pixels = Document.NewBuffer() };
        AddNode(list, index, n, "Add New Layer");
    }

    private string NextLayerName()
    {
        var used = Document.AllNodes().Select(n => n.Name).ToHashSet();
        for (var i = 2; ; i++)
            if (!used.Contains($"Layer {i}")) return $"Layer {i}";
    }

    [RelayCommand]
    private void NewEra()
    {
        IsErasView = true;
        var era = new LayerNode("New Era", LayerRole.EraFolder, Color.Parse("#ABA194"));
        era.Children.Add(new LayerNode("Political Fills & Borders", LayerRole.EraMap, Colors.Transparent, era) { Pixels = Document.NewBuffer() });
        var index = ActiveEra != null ? EraLayers.IndexOf(ActiveEra) : 0;
        AddNode(EraLayers, Math.Max(0, index), era, "New Era");
        SetActiveEra(era);
        SelectedLayer = era.Children[0];
    }

    [RelayCommand]
    private void AddGlowFx()
    {
        var fx = new LayerNode("Border Glow", LayerRole.Glow, Colors.Transparent) { Pixels = Document.NewBuffer(), Glow = new GlowSettings() };
        AddNode(GlobalLayers, 0, fx, "Add Glow Layer");
        StatusMessage = "Added a live Border Glow: it follows the black and red borders. Its settings are under the layer list";
    }

    [RelayCommand]
    private void DuplicateLayer(LayerNode? n)
    {
        n ??= SelectedLayer;
        if (n == null) return;
        var list = SiblingsOf(n);
        var copy = n.Clone(n.Parent);
        AddNode(list, list.IndexOf(n), copy, n.IsEra ? "Duplicate Era" : "Duplicate Layer");
        if (copy.IsEra) SetActiveEra(copy);
    }

    /// <summary>
    /// Clone Era (per the user: a new year starts as a full copy of the map): copies the selected era
    /// with all its layers and pixels, puts it above, makes it the active era and starts renaming it
    /// so the new year can be typed straight away.
    /// </summary>
    [RelayCommand]
    private void CloneEra(LayerNode? n)
    {
        var era = n ?? SelectedLayer;
        if (era != null && !era.IsEra) era = era.Parent;
        era ??= ActiveEra;
        if (era == null) { StatusMessage = "There is no era to clone yet"; return; }
        var copy = era.Clone(null);
        copy.Name = NextYearName(era.Name);
        foreach (var c in copy.Children) c.Name = era.Children[copy.Children.IndexOf(c)].Name;
        copy.IsActiveEra = false;
        AddNode(EraLayers, EraLayers.IndexOf(era), copy, "Clone Era");
        CloneOccupations(era, copy);
        SetActiveEra(copy);
        SelectedLayer = copy.Children.FirstOrDefault(c => c.Pixels != null) ?? copy;
        copy.IsEditing = true;
        StatusMessage = $"Cloned {era.Name}: type the new era's name, then Enter";
    }

    /// <summary>The cloned era gets its own copies of the occupation layers of the era it came from (same undo step).</summary>
    private void CloneOccupations(LayerNode era, LayerNode copy)
    {
        static IEnumerable<LayerNode> Walk(LayerNode n) => n.Children.SelectMany(c => Walk(c).Prepend(c));
        var pairs = Walk(era).Zip(Walk(copy)).ToDictionary(p => p.First.Id, p => p.Second);
        var added = new List<(LayerNode Node, int Index)>();
        for (var i = GlobalLayers.Count - 1; i >= 0; i--)
        {
            var occ = GlobalLayers[i];
            if (occ.Role != LayerRole.Occupation || occ.LinkId is not { } id || !pairs.TryGetValue(id, out var map)) continue;
            var c = occ.Clone(null);
            c.LinkId = map.Id;
            c.Name = occ.Name.StartsWith(era.Name) ? copy.Name + occ.Name[era.Name.Length..] : occ.Name + " copy";
            added.Add((c, i));
        }
        if (added.Count == 0) return;
        void Do() { foreach (var (n, i) in added) GlobalLayers.Insert(Math.Min(i, GlobalLayers.Count), n); }
        void Undo() { foreach (var (n, _) in added) GlobalLayers.Remove(n); }
        Do();
        if (Document.History.Last is { } last)
            Document.History.ReplaceLast(last, new CompositeCommand(last.Name, [last, new LayerCommand("", Undo, Do)]));
    }

    /// <summary>"1914" gives "1915" (or the next year not used yet); other names get " copy".</summary>
    private string NextYearName(string name)
    {
        var used = EraLayers.Select(e => e.Name).ToHashSet();
        if (int.TryParse(name.Trim(), out var year))
        {
            for (var y = year + 1; y < year + 1000; y++)
                if (!used.Contains(y.ToString())) return y.ToString();
        }
        return name + " copy";
    }

    [RelayCommand] private void MoveLayerUp() => MoveSelected(-1);
    [RelayCommand] private void MoveLayerDown() => MoveSelected(+1);

    private void MoveSelected(int dir)
    {
        if (SelectedLayer is not { } n) return;
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        var j = i + dir;
        if (i < 0 || j < 0 || j >= list.Count) { StatusMessage = dir < 0 ? "Already at the top" : "Already at the bottom"; return; }
        DropPending();
        list.Move(i, j);
        SelectedLayer = n;
        Document.History.Push(new LayerCommand(dir < 0 ? "Move Layer Up" : "Move Layer Down",
            () => { list.Move(j, i); SelectedLayer = n; },
            () => { list.Move(i, j); SelectedLayer = n; }));
        AfterEdit(dir < 0 ? "Moved layer up" : "Moved layer down");
    }

    [RelayCommand]
    private void DeleteLayer(LayerNode? n)
    {
        n ??= SelectedLayer;
        if (n == null) return;
        if (n.Pixels != null && Document.RasterLayers().Count() == 1) { StatusMessage = "A map needs at least one layer"; return; }
        if (n.IsEra && EraLayers.Count == 1 && !Document.Globals.Any(g => g.Pixels != null)) { StatusMessage = "A map needs at least one era or global layer"; return; }
        DropPending();
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        var wasActive = n == ActiveEra;
        void Remove()
        {
            list.Remove(n);
            if (wasActive && EraLayers.Count > 0) SetActiveEra(EraLayers[Math.Clamp(i, 0, EraLayers.Count - 1)]);
            SelectedLayer = list.Count > 0 ? list[Math.Clamp(i, 0, list.Count - 1)] : n.Parent ?? CurrentLayers.FirstOrDefault() ?? Document.RasterLayers().FirstOrDefault();
            if (SelectedLayer is { IsEra: true } era && era.Children.FirstOrDefault(c => c.Pixels != null) is { } child) SelectedLayer = child;
        }
        Remove();
        Document.History.Push(new LayerCommand(n.IsEra ? "Delete Era" : "Delete Layer",
            () => { Insert(list, i, n); if (wasActive) SetActiveEra(n); SelectedLayer = n; },
            Remove));
        AfterEdit($"Deleted {(n.IsEra ? "era" : "layer")} \"{n.Name}\"");
    }

    /// <summary>Paint.NET's Merge Layer Down (Ctrl+E; Ctrl+M is Move Selection outline): the selected layer is drawn onto the one below, then removed.</summary>
    [RelayCommand]
    private void MergeLayerDown()
    {
        if (SelectedLayer is not { Pixels: { } top } n) { StatusMessage = "Select a layer to merge down"; return; }
        var list = SiblingsOf(n);
        var i = list.IndexOf(n);
        if (i + 1 >= list.Count || list[i + 1].Pixels is not { } below) { StatusMessage = "There is no layer below this one to merge into"; return; }
        var target = list[i + 1];
        if (target.IsLocked) { StatusMessage = $"Layer \"{target.Name}\" is locked"; return; }
        if (target.PlacedFlags != null) { StatusMessage = $"\"{target.Name}\" holds placed flags: nothing can be merged into it"; return; }
        if (target.Labels != null) { StatusMessage = $"\"{target.Name}\" holds labels: nothing can be merged into it"; return; }
        DropPending();
        var session = new TileEditSession(below);
        using (var paint = new SKPaint
               {
                   Color = new SKColor(255, 255, 255, (byte)Math.Round(n.Opacity * 2.55)),
                   BlendMode = LayerBlend.ToSkia(n.BlendMode),
               })
        {
            const int T = TileBuffer.TileSize;
            var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
            foreach (var (tx, ty) in top.Keys())
            {
                session.Touch(tx, ty);
                var tile = below.GetTile(tx, ty, true)!;
                lock (below.SyncRoot)
                using (var c = new SKCanvas(tile))
                    top.DrawTileUncached(c, tx, ty, SKRect.Create(0, 0, T, T), sampling, n.IsVisible ? paint : null);
                below.MarkDirty(tx, ty);
            }
        }
        var pixels = session.Commit("Merge Layer Down");
        void Remove() { list.Remove(n); SelectedLayer = target; }
        Remove();
        var parts = new List<IUndoCommand>();
        if (pixels != null) parts.Add(pixels);
        parts.Add(new LayerCommand("", () => { Insert(list, i, n); SelectedLayer = n; }, Remove));
        // Undo runs the parts backwards: the layer comes back, then the pixels below are restored.
        Document.History.Push(new CompositeCommand("Merge Layer Down", parts));
        AfterEdit($"Merged \"{n.Name}\" into \"{target.Name}\"");
    }

    /// <summary>Double-click on a layer's mode tag: Normal and Multiply swap (any other mode goes back to Normal).</summary>
    public void ToggleMultiply(LayerNode n)
    {
        if (n.Pixels == null) return;
        n.BlendMode = n.BlendMode == "Normal" ? "Multiply" : "Normal";
        StatusMessage = $"{n.Name}: {n.BlendMode}";
    }

    public enum DropPlace { Before, After, Into }

    /// <summary>Where a dragged layer would land if dropped on target, or null if it cannot go there.</summary>
    public (ObservableCollection<LayerNode> List, int Index, LayerNode? Parent)? DropTarget(LayerNode n, LayerNode target, DropPlace place)
    {
        if (n == target) return null;
        for (var p = target; p != null; p = p.Parent) if (p == n) return null; // not into itself
        if (n.IsEra)
        {
            var era = Root(target);
            if (!EraLayers.Contains(era)) return null;
            var idx = EraLayers.IndexOf(era) + (place == DropPlace.After ? 1 : 0);
            return (EraLayers, idx, null);
        }
        if (target.IsEra && (place == DropPlace.Into || place == DropPlace.After))
            return (target.Children, 0, target); // a layer dropped on an era goes to the top of it
        if (target.IsEra) return null; // layers cannot sit between era folders
        if (target.IsFolder && place == DropPlace.Into) return (target.Children, 0, target);
        var list = SiblingsOf(target);
        return (list, list.IndexOf(target) + (place == DropPlace.After ? 1 : 0), target.Parent);
    }

    /// <summary>Drag and drop in the layer panel: one undo step.</summary>
    public void MoveNode(LayerNode n, LayerNode target, DropPlace place)
    {
        if (DropTarget(n, target, place) is not { } to) return;
        var from = SiblingsOf(n);
        var fromIndex = from.IndexOf(n);
        var fromParent = n.Parent;
        var toIndex = to.Index;
        if (from == to.List && toIndex > fromIndex) toIndex--; // removing first shifts the later rows up
        if (from == to.List && toIndex == fromIndex) return;
        DropPending();
        void Place(ObservableCollection<LayerNode> a, ObservableCollection<LayerNode> b, int bi, LayerNode? parent)
        {
            a.Remove(n);
            n.Parent = parent;
            Insert(b, bi, n);
            SelectedLayer = n;
        }
        Place(from, to.List, toIndex, to.Parent);
        Document.History.Push(new LayerCommand("Move Layer",
            () => Place(to.List, from, fromIndex, fromParent),
            () => Place(from, to.List, toIndex, to.Parent)));
        AfterEdit($"Moved \"{n.Name}\"");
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

    // ---------------- Layer type, folders, list filter ----------------

    /// <summary>Types that belong to the whole map, not to one year: they go to the Global Stack (per the user).</summary>
    public static bool IsGlobalType(LayerRole r) => r is LayerRole.Topography or LayerRole.Base or LayerRole.Glow or LayerRole.Occupation;

    /// <summary>
    /// Layer Type (right-click, or double-click the type icon). Topography also sets Multiply,
    /// Reference 50%. Topography, Base and Glow leave the era for the Global Stack. One undo step.
    /// </summary>
    public void SetLayerType(LayerNode n, LayerRole role)
    {
        if (n.IsContainer) { StatusMessage = "A folder has no layer type; pick one of its layers"; return; }
        if (n.Role == role) return;
        DropPending();
        IgnoreLayerChangesThisTick();
        var changes = new List<PropChange>();
        void Change(string prop, object? v)
        {
            var old = Get(n, prop);
            if (Equals(old, v)) return;
            Set(n, prop, v);
            changes.Add(new PropChange(n, prop, old, v));
        }
        Change(nameof(LayerNode.Role), role);
        if (role == LayerRole.Topography && n.BlendMode == "Normal") Change(nameof(LayerNode.BlendMode), "Multiply");
        if (role == LayerRole.Reference && n.Opacity == 100) Change(nameof(LayerNode.Opacity), 50.0);
        var parts = new List<IUndoCommand> { new PropertyCommand("", changes) };
        var moved = false;
        if (IsGlobalType(role) && EraLayers.Contains(Root(n)))
        {
            var from = SiblingsOf(n);
            var fromIndex = from.IndexOf(n);
            var fromParent = n.Parent;
            var toIndex = role == LayerRole.Base ? GlobalLayers.Count : 0;
            // an occupation layer keeps belonging to the map layer it sat on (per the user)
            var oldLink = n.LinkId;
            var newLink = role == LayerRole.Occupation
                ? (from.Skip(fromIndex + 1).FirstOrDefault(c => c.Pixels != null && c.Role == LayerRole.EraMap)
                   ?? from.LastOrDefault(c => c.Pixels != null && c.Role == LayerRole.EraMap))?.Id
                : oldLink;
            void Go() { from.Remove(n); n.Parent = null; n.LinkId = newLink; Insert(GlobalLayers, toIndex, n); }
            void Back() { GlobalLayers.Remove(n); n.Parent = fromParent; n.LinkId = oldLink; Insert(from, fromIndex, n); }
            Go();
            parts.Add(new LayerCommand("", Back, Go));
            moved = true;
            // stay in the era (per the user: no clutter); select a layer that is still there
            if (fromParent != null && fromParent.Children.FirstOrDefault(c => c.Pixels != null) is { } stay) SelectedLayer = stay;
        }
        Document.History.Push(new CompositeCommand($"Layer Type: {n.RoleName}", parts));
        AfterEdit(moved ? $"{n.Name} is now a {n.RoleName} layer and moved to the Global Stack" : $"{n.Name} is now a {n.RoleName} layer");
    }

    private string NextFolderName()
    {
        var used = Document.AllNodes().Select(x => x.Name).ToHashSet();
        for (var i = 1; ; i++) if (!used.Contains($"Folder {i}")) return $"Folder {i}";
    }

    /// <summary>Right-click "Group into Folder": the selected layers (Ctrl+click) go into a new folder. One undo step.</summary>
    public void GroupIntoFolder(IReadOnlyList<LayerNode> picked)
    {
        var order = Document.AllNodes().ToList();
        // eras cannot go into a folder; a node whose folder is also picked moves with it
        var nodes = picked.Where(x => !x.IsEra && !picked.Any(o => o != x && IsInside(x, o))).Distinct().OrderBy(order.IndexOf).ToList();
        if (nodes.Count == 0) { StatusMessage = "Pick layers (Ctrl+click) to put into a folder; eras cannot go into folders"; return; }
        DropPending();
        var anchor = nodes[0];
        var list = SiblingsOf(anchor);
        var parent = anchor.Parent;
        var places = nodes.Select(x => (Node: x, List: SiblingsOf(x), Index: SiblingsOf(x).IndexOf(x), Parent: x.Parent)).ToList();
        var folderIndex = list.IndexOf(anchor);
        var folder = new LayerNode(NextFolderName(), LayerRole.Folder, Colors.Transparent, parent);
        void Do()
        {
            foreach (var p in places) p.List.Remove(p.Node);
            foreach (var x in nodes) { x.Parent = folder; folder.Children.Add(x); }
            folder.IsExpanded = true;
            Insert(list, folderIndex, folder);
            SelectedLayer = folder;
        }
        void Undo()
        {
            list.Remove(folder);
            folder.Children.Clear();
            // back at their old indexes, lowest first, so each lands where it was
            foreach (var p in places.OrderBy(p => p.Index)) { p.Node.Parent = p.Parent; Insert(p.List, p.Index, p.Node); }
            SelectedLayer = anchor;
        }
        Do();
        Document.History.Push(new LayerCommand("Group into Folder", Undo, Do));
        AfterEdit($"Put {nodes.Count} layer{(nodes.Count == 1 ? "" : "s")} into \"{folder.Name}\"");
    }

    private static bool IsInside(LayerNode n, LayerNode folder)
    {
        for (var p = n.Parent; p != null; p = p.Parent) if (p == folder) return true;
        return false;
    }

    /// <summary>Removes a folder but keeps its layers where it was. One undo step.</summary>
    public void UngroupFolder(LayerNode folder)
    {
        if (!folder.IsFolder) { StatusMessage = "Only a folder made with Group into Folder can be removed this way"; return; }
        DropPending();
        var list = SiblingsOf(folder);
        var index = list.IndexOf(folder);
        var kids = folder.Children.ToList();
        void Do()
        {
            list.Remove(folder);
            folder.Children.Clear();
            for (var i = 0; i < kids.Count; i++) { kids[i].Parent = folder.Parent; Insert(list, index + i, kids[i]); }
            if (kids.Count > 0) SelectedLayer = kids[0];
        }
        void Undo()
        {
            foreach (var k in kids) list.Remove(k);
            foreach (var k in kids) { k.Parent = folder; folder.Children.Add(k); }
            Insert(list, index, folder);
            SelectedLayer = folder;
        }
        Do();
        Document.History.Push(new LayerCommand("Remove Folder", Undo, Do));
        AfterEdit($"Removed the folder \"{folder.Name}\", its layers stay");
    }

    /// <summary>Lists only shown layers in the panel.</summary>
    [ObservableProperty] private bool _onlyShownLayers;

    partial void OnOnlyShownLayersChanged(bool value)
    {
        LayerNode.SetOnlyShown(value);
        foreach (var x in Document.AllNodes()) x.RaiseListed();
        RefreshNations();
        StatusMessage = value ? "Listing only shown layers" : "Listing every layer";
    }

    [RelayCommand] private void ToggleOnlyShown() => OnlyShownLayers = !OnlyShownLayers;

    // ---------------- One-at-a-time groups, solo ----------------

    private void HookGroups()
    {
        if (_hookedDoc != null) _hookedDoc.NodeChanged -= OnNodeChanged;
        _hookedDoc = Document;
        Document.NodeChanged += OnNodeChanged;
    }

    private void OnNodeChanged(LayerNode n, string prop)
    {
        if (prop != nameof(LayerNode.IsVisible) || !n.IsVisible || n.Group == 0) return;
        foreach (var other in Document.AllNodes().Where(o => o != n && o.Group == n.Group && o.IsVisible).ToList())
            other.IsVisible = false;
    }

    /// <summary>Right-click on several selected layers: only one of them shows at a time (one undo step).</summary>
    public void MakeGroup(IReadOnlyList<LayerNode> nodes)
    {
        var layers = nodes.Distinct().ToList();
        if (layers.Count < 2) { StatusMessage = "Ctrl+click two or more layers or eras first, then right-click one of them"; return; }
        var used = Document.AllNodes().Select(l => l.Group).ToHashSet();
        var g = 1;
        while (used.Contains(g)) g++;
        var before = layers.Select(l => (l, l.Group, l.IsVisible)).ToList();
        void Apply()
        {
            foreach (var l in layers) l.Group = g;
            var keep = layers.FirstOrDefault(l => l.IsVisible) ?? layers[0];
            foreach (var l in layers) l.IsVisible = l == keep;
        }
        Apply();
        Document.History.Push(new LayerCommand("Make Group",
            () => { foreach (var (l, grp, vis) in before) { l.Group = grp; l.IsVisible = vis; } },
            Apply));
        AfterEdit($"Group {g}: {layers.Count} layers, one shown at a time");
    }

    /// <summary>The one-at-a-time groups in the map: number, colour and member names (for the eye's right-click menu).</summary>
    public List<(int Group, IBrush Brush, string Members)> ExistingGroups() =>
        Document.AllNodes().Where(n => n.Group != 0).GroupBy(n => n.Group).OrderBy(g => g.Key)
            .Select(g => (g.Key, g.First().GroupBrush, string.Join(", ", g.Select(n => n.Name).Take(4)) + (g.Count() > 4 ? ", ..." : ""))).ToList();

    /// <summary>Right-click an eye: put the layer (and any Ctrl+clicked ones) into an existing group. One undo step.</summary>
    public void AddToGroup(IReadOnlyList<LayerNode> nodes, int group)
    {
        var layers = nodes.Where(n => n.Group != group).Distinct().ToList();
        if (layers.Count == 0) return;
        var before = layers.Select(l => (l, l.Group, l.IsVisible)).ToList();
        var othersShown = Document.AllNodes().Any(n => n.Group == group && n.IsVisible && !layers.Contains(n));
        void Apply()
        {
            foreach (var l in layers) l.Group = group;
            // still one at a time: a newcomer stays hidden when another of the group is shown
            if (othersShown) foreach (var l in layers) l.IsVisible = false;
            else { var keep = layers.FirstOrDefault(l => l.IsVisible) ?? layers[0]; foreach (var l in layers) l.IsVisible = l == keep; }
        }
        Apply();
        Document.History.Push(new LayerCommand("Add to Group",
            () => { foreach (var (l, grp, vis) in before) { l.Group = grp; l.IsVisible = vis; } },
            Apply));
        AfterEdit($"Added to group {group}: one shown at a time");
    }

    public void LeaveGroup(IReadOnlyList<LayerNode> nodes)
    {
        var layers = nodes.Where(n => n.Group != 0).Distinct().ToList();
        if (layers.Count == 0) { StatusMessage = "This layer is not in a group"; return; }
        var before = layers.Select(l => (l, l.Group)).ToList();
        foreach (var l in layers) l.Group = 0;
        Document.History.Push(new LayerCommand("Leave Group",
            () => { foreach (var (l, grp) in before) l.Group = grp; },
            () => { foreach (var l in layers) l.Group = 0; }));
        AfterEdit("Left the group");
    }

    private Dictionary<LayerNode, bool>? _soloSaved;
    private LayerNode? _soloNode;

    /// <summary>
    /// Shift+click on an eye (like GIMP): show only this layer (and its era), hide every other layer.
    /// Shift+click the same eye again brings the earlier visibility back.
    /// </summary>
    public void SoloLayer(LayerNode n)
    {
        if (_soloNode == n && _soloSaved != null)
        {
            foreach (var (node, vis) in _soloSaved) node.IsVisible = vis;
            _soloSaved = null;
            _soloNode = null;
            StatusMessage = "All layers back as they were";
            return;
        }
        _soloSaved = Document.AllNodes().ToDictionary(x => x, x => x.IsVisible);
        _soloNode = n;
        var era = n.IsEra ? n : n.Parent;
        if (era is { IsEra: true }) SetActiveEra(era);
        // Per the user: only the stack it is in (eras or Global Stack); topography and other global layers stay.
        static LayerNode Top(LayerNode x) { while (x.Parent != null) x = x.Parent; return x; }
        var inEras = Document.Eras.Contains(Top(n));
        foreach (var l in Document.RasterLayers().Where(l => Document.Eras.Contains(Top(l)) == inEras))
            l.IsVisible = n.IsEra ? l.Parent == n : l == n;
        n.IsVisible = true;
        StatusMessage = $"Showing only {n.Name}. Shift+click its eye again to bring the others back";
    }

    // ---------------- Thumbnails ----------------

    private DispatcherTimer? _thumbTimer;

    private void StartThumbnails()
    {
        if (Avalonia.Application.Current == null) return; // headless tests
        _thumbTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => RefreshThumbnails());
        _thumbTimer.Start();
    }

    /// <summary>Redraws the thumbnails of layers whose pixels changed (a few per tick, never while busy).</summary>
    public void RefreshThumbnails(int max = 3)
    {
        if (IsBusy || _stroke != null) return;
        foreach (var n in Document.RasterLayers().Where(l => l.ThumbVersion != l.Pixels!.Version).Take(max).ToList())
        {
            n.ThumbVersion = n.Pixels!.Version;
            n.Thumbnail = DrawThumbnail(n.Pixels);
        }
        // An era folder shows the thumbnail of its main (bottom) layer.
        foreach (var era in EraLayers)
        {
            var main = era.Children.LastOrDefault(c => c.Pixels != null);
            if (main?.Thumbnail != null && era.Thumbnail != main.Thumbnail) era.Thumbnail = main.Thumbnail;
        }
        // A folder shows all its shown layers together (per the user: it was empty).
        foreach (var folder in Document.AllNodes().Where(n => n.IsFolder).ToList())
        {
            var kids = Descendants(folder).Where(n => n.Pixels != null && n.IsVisible).Reverse().ToList();
            var stamp = kids.Aggregate(17, (h, k) => HashCode.Combine(h, k.Pixels!.Version, k.Pixels.GetHashCode()));
            if (folder.ThumbVersion == stamp && folder.Thumbnail != null) continue;
            folder.ThumbVersion = stamp;
            folder.Thumbnail = kids.Count == 0 ? null : DrawThumbnail(kids.Select(k => k.Pixels!).ToList());
        }
        OnPropertyChanged(nameof(MemoryText));
    }

    private static IEnumerable<LayerNode> Descendants(LayerNode n)
    {
        foreach (var c in n.Children)
        {
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    private static Bitmap DrawThumbnail(TileBuffer px) => DrawThumbnail([px]);

    // Big enough for the hover preview; the row shows it scaled down.
    private const int ThumbW = 240, ThumbH = 160;

    private static Bitmap DrawThumbnail(IReadOnlyList<TileBuffer> layers)
    {
        var px = layers[0];
        var k = Math.Min((double)ThumbW / px.Width, (double)ThumbH / px.Height);
        int w = Math.Max(1, (int)Math.Round(px.Width * k)), h = Math.Max(1, (int)Math.Round(px.Height * k));
        var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = wb.Lock())
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, fb.Address, fb.RowBytes);
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            const int T = TileBuffer.TileSize;
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            foreach (var layer in layers) // bottom first
            foreach (var (tx, ty) in layer.Keys())
                layer.DrawTileUncached(c, tx, ty, SKRect.Create((float)(tx * T * k), (float)(ty * T * k), (float)(T * k), (float)(T * k)), sampling);
            c.Flush();
        }
        return wb;
    }
}
