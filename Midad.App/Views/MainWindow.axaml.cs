using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Midad.Models;
using Midad.ViewModels;

namespace Midad.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Navigator.Canvas = MapCanvas;
        // Tunnel so tool shortcuts work even when a child control has focus.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        // per the user: Enter in any one-line text box (names, numbers, search) commits it and leaves the box,
        // so the keys go back to the map; runs after the box's own Enter handling
        AddHandler(KeyDownEvent, LeaveTextBoxOnEnter, RoutingStrategies.Bubble, handledEventsToo: true);
        LayerTree.AddHandler(PointerPressedEvent, LayerTree_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        LayerTree.AddHandler(DoubleTappedEvent, LayerTree_DoubleTapped, RoutingStrategies.Tunnel);
        // the eye has its own right-click menu (groups), so the row menu must not open there too
        LayerTree.AddHandler(ContextRequestedEvent, (_, ev) =>
        {
            for (var v = ev.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
                if (v is ToggleButton t && t.Classes.Contains("eye")) { ev.Handled = true; return; }
        }, RoutingStrategies.Tunnel);
        LayerTree.AddHandler(PointerMovedEvent, LayerTree_PointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        LayerTree.AddHandler(PointerReleasedEvent, LayerTree_PointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        LayerTree.AddHandler(PointerCaptureLostEvent, (_, _) => EndLayerDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        Loaded += async (_, _) =>
        {
            ReassertSelection();
            _ = Task.Run(Midad.Platform.ThumbnailRegistration.Ensure);
            // a map double-clicked in Explorer (or dropped on Midad.exe)
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1]) && Vm is { } vm0)
                await vm0.OpenAsync(args[1]);
            _ = OfferRecovery();
        };
        MapCanvas.CursorMoved += p => Vm?.UpdateCursor(p?.X, p?.Y);
        MapCanvas.AltUsedWithMouse += () => _altUsedWithMouse = true;
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.FitRequested += () => MapCanvas.FitToScreen();
            vm.ActualSizeRequested += () => MapCanvas.ActualSize();
            vm.LabelTextFocusRequested += FocusLabelBox;
            vm.CenterRequested += (x, y) => MapCanvas.CenterOn(x, y);
            vm.FlyToRequested += r => MapCanvas.FlyTo(r.Left, r.Top, r.Width, r.Height);
            vm.FlagMenuRequested += n => Avalonia.Threading.Dispatcher.UIThread.Post(() => FlagMenu(n).Open(MapCanvas));
            vm.FlagNameFocusRequested += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var box = this.FindControl<TextBox>("FlagNameBox");
                box?.Focus();
                box?.SelectAll();
            }, Avalonia.Threading.DispatcherPriority.Input);
        };
    }

    private void LeaveTextBoxOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return) || e.Source is not Visual v) return;
        TextBox? box = null;
        for (Visual? x = v; x != null && x != this; x = x.GetVisualParent())
            if (x is TextBox t) { box = t; break; }
        if (box == null || box.AcceptsReturn) return;
        e.Handled = true;
        // naming countries: the name box stays for the next country (per the user)
        if (Vm is { IsNaming: true } && box.Name is "LabelEnBox" or "LabelArBox") return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (box.IsFocused || box.IsKeyboardFocusWithin) MapCanvas.Focus();
        }, Avalonia.Threading.DispatcherPriority.Input);
    }

    /// <summary>Mouse side buttons: Back = Undo, Forward = Redo (anywhere in the window).</summary>
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) _altUsedWithMouse = true;
        switch (e.GetCurrentPoint(this).Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.XButton1Pressed: vm.UndoCommand.Execute(null); e.Handled = true; break;
            case PointerUpdateKind.XButton2Pressed: vm.RedoCommand.Execute(null); e.Handled = true; break;
        }
    }

    private bool _altUsedWithMouse;

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) MapCanvas.SpaceHeld = false;
        // Alt+Wheel / Alt+click are tool shortcuts: releasing Alt afterwards must not open the menu bar.
        if (e.Key is Key.LeftAlt or Key.RightAlt && _altUsedWithMouse)
        {
            _altUsedWithMouse = false;
            e.Handled = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { MainMenu.Close(); MapCanvas.Focus(); });
        }
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>TreeView initialisation can leave the selection empty; put it back so Mode / Opacity stay filled.</summary>
    private void ReassertSelection()
    {
        if (Vm is not { } vm) return;
        var sel = vm.SelectedLayer ?? vm.CurrentLayers.FirstOrDefault();
        vm.SelectedLayer = null;
        vm.SelectedLayer = sel;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.D0 or Key.NumPad0: vm.FitToScreenCommand.Execute(null); e.Handled = true; break;
                case Key.D1 or Key.NumPad1: vm.ActualSizeCommand.Execute(null); e.Handled = true; break;
                case Key.Z when shift: vm.RedoCommand.Execute(null); e.Handled = true; break;
                case Key.Z: vm.UndoCommand.Execute(null); e.Handled = true; break;
                case Key.Y when !shift: vm.RedoCommand.Execute(null); e.Handled = true; break;
                case Key.O: _ = OpenFile(); e.Handled = true; break;
                case Key.S when e.KeyModifiers.HasFlag(KeyModifiers.Alt): vm.StretchToMapCommand.Execute(null); e.Handled = true; break;
                case Key.S when shift: _ = SaveFileAs(); e.Handled = true; break;
                case Key.S: _ = SaveFile(); e.Handled = true; break;
                case Key.E when shift && e.KeyModifiers.HasFlag(KeyModifiers.Alt): _ = BatchExport(); e.Handled = true; break;
                case Key.E when shift: _ = ExportFile(); e.Handled = true; break;
                case Key.N when shift: vm.NewLayerCommand.Execute(null); e.Handled = true; break;
                case Key.D when shift: vm.DuplicateLayerCommand.Execute(null); e.Handled = true; break;
                case Key.Y when shift: vm.CloneEraCommand.Execute(null); e.Handled = true; break;
                case Key.L when shift: vm.LabelNationsCommand.Execute(null); e.Handled = true; break;
                case Key.K when shift: vm.NameCountriesCommand.Execute(null); e.Handled = true; break;
                case Key.A when shift: vm.PinAlignCommand.Execute(null); e.Handled = true; break;
                case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Alt): vm.FitToMapCommand.Execute(null); e.Handled = true; break;
                case Key.C when e.KeyModifiers.HasFlag(KeyModifiers.Alt): vm.ResizeFromCentre = !vm.ResizeFromCentre; vm.StatusMessage = vm.ResizeFromCentre ? "Resize from the centre: on" : "Resize from the centre: off"; e.Handled = true; break;
                case Key.Delete when shift: vm.DeleteLayerCommand.Execute(null); e.Handled = true; break;
                case Key.E when !shift: vm.MergeLayerDownCommand.Execute(null); e.Handled = true; break;
                case Key.M: vm.MoveOutlineTool(); e.Handled = true; break;
                case Key.C when !shift && FocusManager?.GetFocusedElement() is not TextBox: _ = CopyToClipboard(false); e.Handled = true; break;
                case Key.X when FocusManager?.GetFocusedElement() is not TextBox: _ = CopyToClipboard(true); e.Handled = true; break;
                case Key.V when FocusManager?.GetFocusedElement() is not TextBox: _ = PasteFromClipboard(shift); e.Handled = true; break;
                case Key.D: vm.DeselectCommand.Execute(null); e.Handled = true; break;
                case Key.A when FocusManager?.GetFocusedElement() is not TextBox: vm.SelectAllCommand.Execute(null); e.Handled = true; break;
            }
            return;
        }

        // Single-key shortcuts are ignored while typing in a text box.
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        // Flag tool: arrow keys nudge the selected flag (Shift: 10 px)
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Shift))
        {
            var step = shift ? 10 : 1;
            var (dx, dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), _ => (0, step) };
            if (vm.NudgeFlag(dx, dy) || vm.NudgeLabel(dx, dy)) { e.Handled = true; return; }
        }
        if (e.KeyModifiers != KeyModifiers.None) return;

        switch (e.Key)
        {
            case Key.F5: vm.ToggleToolsPanelCommand.Execute(null); break;
            case Key.F6: ShowHistory(); break;
            case Key.F7: vm.ToggleLayersPanelCommand.Execute(null); break;
            case Key.F11: ToggleFullScreen(); break;
            case Key.Space: MapCanvas.SpaceHeld = true; break;
            case Key.Enter: vm.EnterPressed(); break;
            case Key.Escape: vm.CancelPending(); break;
            case Key.Delete or Key.Back: vm.DeletePressed(); break;
            case Key.B: vm.SelectToolByKey("B"); break;
            case Key.E: vm.SelectToolByKey("E"); break;
            case Key.F: vm.SelectToolByKey("F"); break;
            case Key.W: vm.SelectToolByKey("W"); break;
            case Key.S: vm.SelectToolByKey("S"); break;
            case Key.K: vm.SelectToolByKey("K"); break;
            case Key.L: vm.SelectToolByKey("L"); break;
            case Key.M: vm.SelectToolByKey("M"); break;
            case Key.T: vm.SelectToolByKey("T"); break;
            case Key.G: vm.SelectToolByKey("G"); break;
            case Key.P: vm.PinAlignCommand.Execute(null); break;
            case Key.X: vm.SwapColorsCommand.Execute(null); break;
            case >= Key.D1 and <= Key.D9: vm.SwapWithSwatch(e.Key - Key.D1); break;
            case >= Key.NumPad1 and <= Key.NumPad9: vm.SwapWithSwatch(e.Key - Key.NumPad1); break;
            case Key.OemOpenBrackets: vm.AdjustMainSetting(-1); break;
            case Key.OemCloseBrackets: vm.AdjustMainSetting(1); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---------------- Files ----------------

    private static readonly FilePickerFileType MidadType = new("Midad map") { Patterns = ["*.midad"] };
    private static readonly FilePickerFileType PngType = new("PNG image") { Patterns = ["*.png"], MimeTypes = ["image/png"] };

    private void Open_Click(object? sender, RoutedEventArgs e) => _ = OpenFile();
    private void Save_Click(object? sender, RoutedEventArgs e) => _ = SaveFile();
    private void SaveAs_Click(object? sender, RoutedEventArgs e) => _ = SaveFileAs();
    private void Export_Click(object? sender, RoutedEventArgs e) => _ = ExportFile();

    private async Task OpenFile()
    {
        if (Vm is not { IsBusy: false } vm) return;
        if (!await ConfirmDiscard("opening another map")) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a map",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Maps and images") { Patterns = ["*.midad", "*.pdn", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] },
                MidadType,
                new FilePickerFileType("Paint.NET image") { Patterns = ["*.pdn"] },
                PngType,
                new FilePickerFileType("JPEG image") { Patterns = ["*.jpg", "*.jpeg"] },
                new FilePickerFileType("Other images (WebP, BMP)") { Patterns = ["*.webp", "*.bmp"] },
            ],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await vm.OpenAsync(path);
    }

    private async Task SaveFile()
    {
        if (Vm is not { IsBusy: false } vm) return;
        if (vm.FilePath is { } path) await vm.SaveAsync(path);
        else await SaveFileAs();
    }

    private async Task SaveFileAs()
    {
        if (Vm is not { IsBusy: false } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save map",
            SuggestedFileName = vm.SuggestedName,
            DefaultExtension = "midad",
            FileTypeChoices = [MidadType],
        });
        if (file?.TryGetLocalPath() is { } path) await vm.SaveAsync(path);
    }

    private async Task ExportFile()
    {
        if (Vm is not { IsBusy: false } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export PNG",
            SuggestedFileName = vm.SuggestedName,
            DefaultExtension = "png",
            FileTypeChoices = [PngType],
        });
        if (file?.TryGetLocalPath() is { } path) await vm.ExportPngAsync(path);
    }

    private void BatchExport_Click(object? sender, RoutedEventArgs e) => _ = BatchExport();

    /// <summary>Tick eras and ENG / AR, pick a folder: one PNG per era and language (1939_ENG.png, 1939_AR.png, ...).</summary>
    private async Task BatchExport()
    {
        if (Vm is not { IsBusy: false } vm) return;
        var dlg = vm.NewBatchExport();
        if (await new BatchExportWindow(dlg).AskAsync(this)) await vm.BatchExportAsync(dlg);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    // ----- Copy / Cut / Paste -----

    private void Cut_Click(object? sender, RoutedEventArgs e) => _ = CopyToClipboard(true);
    private void Copy_Click(object? sender, RoutedEventArgs e) => _ = CopyToClipboard(false);
    private void Paste_Click(object? sender, RoutedEventArgs e) => _ = PasteFromClipboard(false);
    private void PasteNew_Click(object? sender, RoutedEventArgs e) => _ = PasteFromClipboard(true);

    private uint _ownClipboard; // clipboard sequence number right after Midad copied

    private async Task CopyToClipboard(bool cut)
    {
        if (Vm is not { IsBusy: false } vm) return;
        var png = vm.CopyPixels(cut);
        if (png == null || Clipboard is not { } cb) return;
        try
        {
            using var ms = new MemoryStream(png);
            await cb.SetBitmapAsync(new Avalonia.Media.Imaging.Bitmap(ms));
            _ownClipboard = OperatingSystem.IsWindows() ? Midad.Platform.WinClipboard.GetClipboardSequenceNumber() : 0;
        }
        catch (Exception ex) { vm.StatusMessage += $" (Windows clipboard: {ex.Message})"; }
    }

    /// <summary>
    /// Ctrl+V: Midad's own copy keeps its exact pixels and place. Anything else on the clipboard
    /// (a screenshot, a picture from a browser, an image file copied in Explorer) becomes a
    /// 50% Reference layer in the active era, centred on the view, ready to move / scale.
    /// </summary>
    private Task PasteFromClipboard(bool newLayer)
    {
        if (Vm is not { IsBusy: false } vm) return Task.CompletedTask;
        var ours = OperatingSystem.IsWindows() && Midad.Platform.WinClipboard.GetClipboardSequenceNumber() == _ownClipboard;
        if (ours && vm.HasCopy) { vm.PasteOwn(newLayer); return Task.CompletedTask; }
        using var image = Midad.Platform.WinClipboard.ReadImage(out var why);
        if (image != null)
        {
            var view = MapCanvas.VisibleDocRect;
            vm.PasteImage(image, view.Center.X, view.Center.Y);
        }
        else if (vm.HasCopy) vm.PasteOwn(newLayer);
        else vm.StatusMessage = why ?? "Nothing to paste";
        return Task.CompletedTask;
    }

    // ----- Unsaved changes and recovery -----

    private bool _closeConfirmed;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || Vm is not { } vm) { MainWindowViewModel.DeleteRecovery(); return; }
        if (vm.IsBusy) { e.Cancel = true; vm.StatusMessage = "Please wait until the current job finishes"; return; }
        if (!vm.IsDirty) { MainWindowViewModel.DeleteRecovery(); return; }
        e.Cancel = true;
        _ = CloseAfterAsking();
    }

    private async Task CloseAfterAsking()
    {
        if (!await ConfirmDiscard("closing Midad")) return;
        _closeConfirmed = true;
        Close();
    }

    /// <summary>Save / Don't Save / Cancel, like Paint.NET. True = go ahead.</summary>
    private async Task<bool> ConfirmDiscard(string doing)
    {
        if (Vm is not { IsDirty: true } vm) return true;
        var answer = await Ask("Unsaved changes", $"{vm.DocTitle} has changes that are not saved. Save them before {doing}?",
            "Save", "Don't Save", "Cancel");
        if (answer == "Save")
        {
            await SaveFile();
            return !vm.IsDirty;
        }
        return answer == "Don't Save";
    }

    /// <summary>A small dark dialog with buttons; returns the clicked button's text (null if closed).</summary>
    private async Task<string?> Ask(string title, string text, params string[] buttons)
    {
        string? result = null;
        var dlg = new Window
        {
            Title = title, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Icon = Icon,
            Background = (Avalonia.Media.IBrush?)this.FindResource("PanelBrush"),
        };
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        foreach (var b in buttons)
        {
            var btn = new Button { Content = b, MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            if (b == buttons[0]) btn.Classes.Add("accent");
            btn.Click += (_, _) => { result = b; dlg.Close(); };
            row.Children.Add(btn);
        }
        dlg.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 16,
            Children = { new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, row },
        };
        await dlg.ShowDialog(this);
        return result;
    }

    /// <summary>After a crash or power cut: offer the autosaved recovery copy.</summary>
    private async Task OfferRecovery()
    {
        if (MainWindowViewModel.FindRecovery() is not { } info || Vm is not { } vm) return;
        var answer = await Ask("Recover your map?",
            $"Midad was not closed normally. A recovery copy of {info.Title} from {info.SavedAt:g} was autosaved. Open it?",
            "Recover", "Discard");
        if (answer == "Recover") await vm.RecoverAsync(info);
        else MainWindowViewModel.DeleteRecovery();
    }

    // ----- Nations (placed flags) -----

    private void Nation_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: NationRow r } && Vm is { } vm) vm.GoToNation(r.Ref);
    }

    private void NationGroup_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: NationGroup g }) g.IsExpanded = !g.IsExpanded;
    }

    private void Nation_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: NationRow r } && Vm is { } vm) vm.RenameFlag(r.Ref);
    }

    private void Nation_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: NationRow r } c || Vm is not { } vm) return;
        vm.GoToNation(r.Ref);
        FlagMenu(r.Ref).Open(c);
        e.Handled = true;
    }

    /// <summary>
    /// The menu of a placed flag (right-click on the map with the Flag tool, or in the Nations list): rename, which
    /// name it shows (country, official state name, acronym, from its library entry), its territory colour, delete.
    /// </summary>
    private ContextMenu FlagMenu(FlagRef n)
    {
        var vm = Vm!;
        var f = n.Flag;
        var items = new List<object>();
        MenuItem Item(string header, Action act, bool enabled = true, string? tip = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => act();
            if (tip != null) ToolTip.SetTip(mi, tip);
            return mi;
        }
        items.Add(Item("Rename", () => vm.RenameFlag(n), tip: "Type the name shown above the flag (in the language shown, ENG | AR)"));
        var entry = vm.EntryOf(f);
        var names = new MenuItem { Header = "Name shown", IsEnabled = entry != null };
        if (entry == null) ToolTip.SetTip(names, "This flag is not in your flag library, so only Rename can change its name");
        else
        {
            var now = vm.NameKindOf(f);
            foreach (var (kind, label) in new[] { ("short", "Country name"), ("official", "Official state name"), ("acronym", "Acronym") })
            {
                var nm = MainWindowViewModel.NamesFor(entry, kind);
                var text = nm is { } v ? $"{label}: {(vm.IsArabic && v.Ar.Length > 0 ? v.Ar : v.En)}" : $"{label} (none in the library)";
                var mi = Item(text, () => vm.SetFlagNameKind(n, kind), nm != null);
                mi.ToggleType = MenuItemToggleType.Radio;
                mi.IsChecked = now == kind;
                names.Items.Add(mi);
            }
        }
        items.Add(names);
        if (MainWindowViewModel.FlagsYear(n.Node) is { } year && vm.FlagUpdateFor(f, year) is { } upd)
            items.Add(Item($"Update to the {year} flag ({upd.Year})", () => vm.UpdateFlags(n.Node, f),
                tip: $"This flag was not used in {year}: swap it for the one used then, same place and size"));
        items.Add(new Separator());
        var hex = f.Color is { } c ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" : null;
        items.Add(Item(hex != null ? $"Paint with its colour ({hex})" : "Paint with its colour (none found)", () => vm.UseNationColor(n), hex != null,
            "The territory colour under this flag becomes the paint colour"));
        items.Add(Item("Read its colour again", () => vm.RelearnNationColor(n), tip: "After repainting the map: read the territory colour under the flag again (borders, sea and empty pixels are skipped)"));
        items.Add(new Separator());
        var labels = f.Color is { } lc ? vm.NationLabelCount(MainWindowViewModel.EraOfNode(n.Node), lc) : 0;
        items.Add(Item(labels > 0 ? "Label its land again" : "Label its land", () => _ = vm.LabelNation(n), f.Color != null,
            "A curved name on this nation's land (all land of its colour in this era; big exclaves get their own). Labels you moved or bent stay"));
        items.Add(Item(labels > 0 ? $"Remove its labels ({labels})" : "Remove its labels", () => vm.RemoveNationLabels(n), labels > 0));
        items.Add(new Separator());
        items.Add(Item("Delete flag", () => vm.DeleteFlag(n)));
        return new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
    }

    // ----- Colors -----

    private void Primary_Pressed(object? sender, PointerPressedEventArgs e) => Vm?.EditPrimaryCommand.Execute(null);
    private void Secondary_Pressed(object? sender, PointerPressedEventArgs e) => Vm?.EditSecondaryCommand.Execute(null);

    private void Swatch_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: SwatchItem s } c && Vm is { } vm)
            vm.PickSwatch(s, e.GetCurrentPoint(c).Properties.IsRightButtonPressed);
    }

    private void LockColor_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: SwatchItem s } c && Vm is { } vm && e.GetCurrentPoint(c).Properties.IsRightButtonPressed)
        {
            vm.RemoveLockColor(s);
            e.Handled = true;
        }
    }

    private void GlowColor_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: SwatchItem s } c && Vm is { } vm && e.GetCurrentPoint(c).Properties.IsRightButtonPressed)
        {
            vm.RemoveGlowColor(s);
            e.Handled = true;
        }
    }

    private void Hex_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Vm?.CommitHex(); e.Handled = true; }
    }

    private void Hex_LostFocus(object? sender, RoutedEventArgs e) => Vm?.CommitHex();

    // ----- Layers -----

    private void LayerName_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: LayerNode n }) n.IsEditing = true;
    }

    private void Rename_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true } tb)
        {
            tb.Focus();
            tb.SelectAll();
        }
    }

    private void Rename_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape && sender is Control { DataContext: LayerNode n })
        {
            n.IsEditing = false;
            e.Handled = true;
        }
    }

    private void Rename_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LayerNode n }) n.IsEditing = false;
    }

    // ---------------- flag library (Phase 3) ----------------

    // Enter in the "Started in" box sets the picked flag's year
    private void PickedYear_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainWindowViewModel vm) return;
        e.Handled = true;
        vm.ApplyPickedYearCommand.Execute(null);
    }

    private void FlagReveal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FlagCard card } && Vm is { } vm) vm.RevealFlag(card);
    }

    private void FlagDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FlagCard card } && Vm is { } vm) vm.DeleteFlag(card);
    }

    // Text tool: Enter in a label box finishes the label and gives the keys back to the map
    private void LabelText_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || Vm is not { } vm) return;
        if (e.Key == Key.Escape && vm.IsNaming) vm.StopNaming();
        else vm.EnterPressed();
        e.Handled = true;
        if (vm.IsNaming && vm.HasSelectedLabel)
        {
            // the next country's name goes straight in: the name box of the language shown, its text selected (after the bar has updated)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var box = this.FindControl<TextBox>(vm.IsArabic ? "LabelArBox" : "LabelEnBox");
                box?.Focus();
                box?.SelectAll();
            }, Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        MapCanvas.Focus();
    }

    private void FocusLabelBox(bool arabic) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        var box = this.FindControl<TextBox>(arabic ? "LabelArBox" : "LabelEnBox");
        box?.Focus();
        box?.SelectAll();
    }, Avalonia.Threading.DispatcherPriority.Input);

    private Point? _cardDragStart;
    private bool _cardDragging;

    /// <summary>Where the pointer is over the map, in map pixels (null when it is not over the map).</summary>
    private Point? MapPointOf(PointerEventArgs e)
    {
        var p = e.GetPosition(MapCanvas);
        if (p.X < 0 || p.Y < 0 || p.X >= MapCanvas.Bounds.Width || p.Y >= MapCanvas.Bounds.Height) return null;
        return MapCanvas.ScreenToDoc(p);
    }

    // per the user: hold the left button on a library flag and drop it on the map
    private void FlagCard_Moved(object? sender, PointerEventArgs e)
    {
        if (_cardDragStart is not { } start || sender is not Control { DataContext: FlagCard card } c || Vm is not { } vm) return;
        if (!e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) { _cardDragStart = null; _cardDragging = false; return; }
        var p = e.GetPosition(this);
        if (!_cardDragging && Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) < 6) return;
        _cardDragging = true;
        var m = MapPointOf(e);
        vm.LibraryDragOver(card.Entry, m?.X ?? 0, m?.Y ?? 0, m != null);
    }

    private void FlagCard_Released(object? sender, PointerReleasedEventArgs e)
    {
        var dragging = _cardDragging;
        _cardDragStart = null;
        _cardDragging = false;
        if (!dragging || sender is not Control { DataContext: FlagCard card } || Vm is not { } vm) return;
        var m = MapPointOf(e);
        vm.LibraryDrop(card.Entry, m?.X ?? 0, m?.Y ?? 0, m != null);
        if (m != null) MapCanvas.Focus();
    }

    private void FlagCard_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: FlagCard card } c && e.GetCurrentPoint(c).Properties.IsLeftButtonPressed)
        {
            _cardDragStart = e.GetPosition(this);
            _cardDragging = false;
            e.Pointer.Capture(c);
        }
        if (sender is Control { DataContext: FlagCard card2 } && Vm is { } vm) vm.PickedFlag = card2;
    }

    private async void FlagFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var start = Directory.Exists(vm.LibraryFolder) ? await StorageProvider.TryGetFolderFromPathAsync(vm.LibraryFolder) : null;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Flag library folder", AllowMultiple = false, SuggestedStartLocation = start,
        });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) vm.SetLibraryFolder(path);
    }

    private FlagWorkspaceWindow? _flagWorkspace;

    private void FlagWorkspace_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (_flagWorkspace is { } open) { open.Activate(); return; }
        _flagWorkspace = new FlagWorkspaceWindow(new FlagWorkspaceViewModel(vm.Library, vm.AppSettings, vm.FlagSaved));
        _flagWorkspace.Closed += (_, _) => _flagWorkspace = null;
        _flagWorkspace.Show(this);
    }

    /// <summary>The wheel over the tool options scrolls them sideways when they do not fit.</summary>
    private void OptionsScroll_Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.Extent.Width <= sv.Viewport.Width) return;
        var d = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        sv.Offset = sv.Offset.WithX(Math.Clamp(sv.Offset.X - d * 60, 0, sv.Extent.Width - sv.Viewport.Width));
        e.Handled = true;
    }

    private void LayerMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: LayerNode n, Tag: string tag } || Vm is not { } vm) return;
        if (tag.StartsWith("mode:")) n.BlendMode = tag[5..];
        else if (tag.StartsWith("role:")) vm.SetLayerType(n, Enum.Parse<LayerRole>(tag[5..]));
        else if (tag.StartsWith("op:")) n.Opacity = double.Parse(tag[3..]);
        else switch (tag)
        {
            case "rename": n.IsEditing = true; break;
            case "duplicate": vm.DuplicateLayerCommand.Execute(n); break;
            case "clone": vm.CloneEraCommand.Execute(n); break;
            case "merge": vm.SelectedLayer = n; vm.MergeLayerDownCommand.Execute(null); break;
            case "pin": vm.SelectedLayer = n; vm.PinAlignCommand.Execute(null); break;
            case "linked": vm.GoToLinked(n); break;
            case "convert": vm.ConvertRoleCommand.Execute(n); break;
            case "delete": vm.DeleteLayerCommand.Execute(n); break;
            case "group": vm.MakeGroup(SelectedNodes(n)); break;
            case "folder": vm.GroupIntoFolder(SelectedNodes(n)); break;
            case "unfolder": vm.UngroupFolder(n); break;
            case "ungroup": vm.LeaveGroup(SelectedNodes(n)); break;
        }
    }

    // ----- History, full screen -----

    private void ShowHistory() => HistoryButton.Flyout?.ShowAt(HistoryButton);
    private void History_Click(object? sender, RoutedEventArgs e) => ShowHistory();

    private void HistoryList_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is StyledElement { DataContext: HistoryEntry h }) Vm?.JumpToHistory(h);
    }

    private WindowState _stateBeforeFullScreen = WindowState.Maximized;

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _stateBeforeFullScreen;
        else
        {
            _stateBeforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    private void FullScreen_Click(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    // ----- Layer panel: opacity box, mode tag, drag and drop -----

    private void LayerOpacityLabel_Pressed(object? sender, PointerPressedEventArgs e)
    {
        LayerOpacityBar.BeginEdit();
        e.Handled = true;
    }

    /// <summary>The update button on a Flags layer copied into another era: its flags become that year's.</summary>
    private void FlagUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LayerNode n } && Vm is { } vm) vm.UpdateFlags(n);
        e.Handled = true;
    }

    private void ModeTag_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: LayerNode n }) Vm?.ToggleMultiply(n);
        e.Handled = true;
    }

    private List<LayerNode> SelectedNodes(LayerNode clicked)
    {
        var list = LayerTree.SelectedItems?.OfType<LayerNode>().ToList() ?? [];
        if (!list.Contains(clicked)) list.Add(clicked);
        return list;
    }

    // per the user: eras / folders fold only from the arrow on their left, so the icon just selects
    private void LayerIcon_Tapped(object? sender, TappedEventArgs e) { }

    private static readonly (LayerRole Role, string Text)[] TypeChoices =
    [
        (LayerRole.EraMap, "Map (fills and borders)"),
        (LayerRole.Topography, "Topography (Multiply, goes to the Global Stack)"),
        (LayerRole.Base, "Base (under every era, goes to the Global Stack)"),
        (LayerRole.Glow, "Glow (goes to the Global Stack)"),
        (LayerRole.Reference, "Reference (50%)"),
        (LayerRole.Occupation, "Occupation stripes (goes to the Global Stack)"),
        (LayerRole.Cities, "Cities"),
        (LayerRole.Flags, "Flags"),
        (LayerRole.Labels, "Labels"),
    ];

    private void ShowEyeGroupMenu(Control eye, LayerNode n, MainWindowViewModel vm)
    {
        var picked = SelectedNodes(n);
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (g, brush, members) in vm.ExistingGroups().Where(x => x.Group != n.Group))
        {
            var item = new MenuItem
            {
                Header = $"Add to group {g} ({members})",
                Icon = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = brush },
            };
            item.Click += (_, _) => vm.AddToGroup(picked, g);
            flyout.Items.Add(item);
        }
        var make = new MenuItem { Header = "New group with the Ctrl+clicked layers (one shown at a time)" };
        make.Click += (_, _) => vm.MakeGroup(picked);
        flyout.Items.Add(make);
        if (n.Group != 0)
        {
            var leave = new MenuItem { Header = $"Leave group {n.Group}" };
            leave.Click += (_, _) => vm.LeaveGroup(picked);
            flyout.Items.Add(leave);
        }
        var solo = new MenuItem { Header = "Show only this (Shift+click)" };
        solo.Click += (_, _) => vm.SoloLayer(n);
        flyout.Items.Add(solo);
        flyout.ShowAt(eye);
    }

    /// <summary>Double-click on a layer's type icon: the list of types (per the user).</summary>
    private void LayerIcon_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: LayerNode { IsContainer: false } n } c) return;
        e.Handled = true;
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (role, text) in TypeChoices)
        {
            // per the user: each type's icon first, so a type is quick to find
            var item = new MenuItem
            {
                Header = text, Tag = "role:" + role, DataContext = n,
                Icon = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = LayerNode.IconFor(role) },
                ToggleType = MenuItemToggleType.Radio, IsChecked = n.Role == role,
            };
            item.Click += LayerMenu_Click;
            flyout.Items.Add(item);
        }
        flyout.ShowAt(c);
    }

    private LayerNode? _dragNode;
    private Point _dragStart;
    private bool _dragging;
    private (LayerNode Target, MainWindowViewModel.DropPlace Place)? _drop;

    private static Border? RowAt(Visual? v)
    {
        for (; v != null; v = v.GetVisualParent())
            if (v is Border b && b.Classes.Contains("row")) return b;
        return null;
    }

    /// <summary>The tree item whose header was hit outside its row (indent or fold arrow), else null.</summary>
    private static TreeViewItem? FoldAreaItem(Visual? v)
    {
        if (v == null || RowAt(v) != null) return null;
        for (; v != null; v = v.GetVisualParent())
        {
            if (v is Avalonia.Controls.Presenters.ItemsPresenter) return null; // the children area, not the header
            if (v is TreeViewItem tvi) return tvi;
        }
        return null;
    }

    /// <summary>
    /// A double-click anywhere on a row (eye, name, thumbnail, tags ...) never folds its era or folder
    /// (per the user: only the arrow on the left folds). The row's own double-click actions still run;
    /// the tree's built-in fold is undone right after.
    /// </summary>
    private void LayerTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        for (var v = e.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
            if (v is ToggleButton { Name: not "PART_ExpandCollapseChevron" }) { e.Handled = true; break; }
        if (RowAt(e.Source as Visual) is not { DataContext: LayerNode { IsContainer: true } n }) return;
        var was = n.IsExpanded;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (n.IsExpanded != was) n.IsExpanded = was; }, Avalonia.Threading.DispatcherPriority.Input);
    }

    /// <summary>Within this many px left of a row (its accent bar side) a click selects instead of folding.</summary>
    private const double SelectStrip = 12;

    private void LayerTree_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // per the user: a double-click on a row (name, eye, thumbnail ...) never folds it; the tree folds on the
        // second press, so its fold is undone right after
        if (e.ClickCount >= 2 && RowAt(e.Source as Visual) is { DataContext: LayerNode { IsContainer: true } dn })
        {
            var was = dn.IsExpanded;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (dn.IsExpanded != was) dn.IsExpanded = was; }, Avalonia.Threading.DispatcherPriority.Input);
        }
        // The fold area (per the user): everything left of a folder's row, arrow included.
        // Left-click opens / folds it, right-click opens the row's menu.
        if (FoldAreaItem(e.Source as Visual) is { DataContext: LayerNode folder } item)
        {
            var props = e.GetCurrentPoint(LayerTree).Properties;
            var headerRow = item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row") && b.DataContext == folder);
            // per the user: the strip right next to the blue bar only selects
            if (props.IsLeftButtonPressed && headerRow != null && e.GetPosition(headerRow).X > -SelectStrip)
            {
                if (Vm is { } svm) svm.SelectedLayer = folder;
                e.Handled = true;
                return;
            }
            if (props.IsLeftButtonPressed && folder.IsContainer) { folder.IsExpanded = !folder.IsExpanded; e.Handled = true; return; }
            if (props.IsRightButtonPressed)
            {
                var row = item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row") && b.DataContext == folder);
                if (row?.ContextMenu is { } menu) { menu.Open(row); e.Handled = true; }
                return;
            }
        }
        // Right-click on an eye: one-at-a-time groups (per the user: add it to an existing group).
        if (e.GetCurrentPoint(LayerTree).Properties.IsRightButtonPressed)
            for (var v = e.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
                if (v is ToggleButton { DataContext: LayerNode eyeNode } eye && eye.Classes.Contains("eye") && Vm is { } gvm)
                {
                    ShowEyeGroupMenu(eye, eyeNode, gvm);
                    e.Handled = true;
                    return;
                }
        if (!e.GetCurrentPoint(LayerTree).Properties.IsLeftButtonPressed) return;
        // Ctrl+click on an eye: step through its one-at-a-time group (per the user).
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.GetCurrentPoint(LayerTree).Properties.IsLeftButtonPressed)
            for (var v = e.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
                if (v is ToggleButton { DataContext: LayerNode cycleNode } ct && ct.Classes.Contains("eye"))
                {
                    Vm?.CycleGroup(cycleNode);
                    e.Handled = true;
                    return;
                }
        // Shift+click on an eye: show only this layer (again: everything back).
        for (var v = e.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
            if (v is ToggleButton { DataContext: LayerNode eyeNode } tb && tb.Classes.Contains("eye") && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                Vm?.SoloLayer(eyeNode);
                e.Handled = true;
                return;
            }
        // Not when pressing the eye / lock toggles or the name box.
        for (var v = e.Source as Visual; v != null && v != LayerTree; v = v.GetVisualParent())
            if (v is ToggleButton or TextBox) return;
        if (RowAt(e.Source as Visual) is { DataContext: LayerNode n })
        {
            _dragNode = n;
            _dragStart = e.GetPosition(LayerTree);
            _dragging = false;
        }
    }

    private void LayerTree_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragNode == null || Vm is not { } vm) return;
        if (!e.GetCurrentPoint(LayerTree).Properties.IsLeftButtonPressed) { EndLayerDrag(); return; }
        var pos = e.GetPosition(LayerTree);
        if (!_dragging)
        {
            if (Math.Abs(pos.Y - _dragStart.Y) < 6) return;
            _dragging = true;
            e.Pointer.Capture(LayerTree);
        }
        _drop = null;
        DropLine.IsVisible = DropBox.IsVisible = false;
        if (LayerTree.InputHitTest(pos) is Visual hit && RowAt(hit) is { DataContext: LayerNode target } row
            && row.TranslatePoint(new Point(0, 0), DropOverlay) is { } p)
        {
            var y = pos.Y - (row.TranslatePoint(new Point(0, 0), LayerTree)?.Y ?? 0);
            var h = row.Bounds.Height;
            var place = target.IsEra && !_dragNode.IsEra
                ? MainWindowViewModel.DropPlace.Into
                : target.IsFolder && y > h * 0.3 && y < h * 0.7 ? MainWindowViewModel.DropPlace.Into
                : y < h / 2 ? MainWindowViewModel.DropPlace.Before : MainWindowViewModel.DropPlace.After;
            if (vm.DropTarget(_dragNode, target, place) != null)
            {
                _drop = (target, place);
                if (place == MainWindowViewModel.DropPlace.Into)
                {
                    Canvas.SetLeft(DropBox, p.X); Canvas.SetTop(DropBox, p.Y);
                    DropBox.Width = row.Bounds.Width; DropBox.Height = h;
                    DropBox.IsVisible = true;
                }
                else
                {
                    Canvas.SetLeft(DropLine, p.X); Canvas.SetTop(DropLine, p.Y + (place == MainWindowViewModel.DropPlace.After ? h - 1 : -1));
                    DropLine.Width = row.Bounds.Width;
                    DropLine.IsVisible = true;
                }
            }
        }
        e.Handled = true;
    }

    private void LayerTree_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var wasDragging = _dragging;
        if (_dragging && _dragNode != null && _drop is { } d) Vm?.MoveNode(_dragNode, d.Target, d.Place);
        EndLayerDrag();
        if (wasDragging) e.Pointer.Capture(null);
    }

    private void EndLayerDrag()
    {
        _dragNode = null;
        _dragging = false;
        _drop = null;
        DropLine.IsVisible = DropBox.IsVisible = false;
    }
}
