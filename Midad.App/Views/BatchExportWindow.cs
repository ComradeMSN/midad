using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Midad.ViewModels;

namespace Midad.Views;

/// <summary>Batch Export dialog: era checkboxes, ENG / AR, folder, summary; returns true when Export was clicked.</summary>
public sealed class BatchExportWindow : Window
{
    private readonly BatchExportViewModel _vm;
    private bool _ok;

    public BatchExportWindow() : this(null!) { }

    public BatchExportWindow(BatchExportViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        Title = "Batch Export Eras x Languages";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (vm == null) return;

        IBrush? Res(string key) => Application.Current?.FindResource(key) as IBrush;
        Background = Res("PanelBrush");
        TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        Button Small(string text, string command, string tip)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 1), MinHeight = 0, FontSize = 12, [!Button.CommandProperty] = new Binding(command) };
            ToolTip.SetTip(b, tip);
            return b;
        }

        // eras
        var eraHeader = new DockPanel { LastChildFill = false };
        eraHeader.Children.Add(Head("Eras"));
        var allNone = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        allNone.Children.Add(Small("All", nameof(BatchExportViewModel.AllErasCommand), "Tick every era"));
        allNone.Children.Add(Small("None", nameof(BatchExportViewModel.NoErasCommand), "Untick every era"));
        DockPanel.SetDock(allNone, Dock.Right);
        eraHeader.Children.Add(allNone);

        var eraList = new ItemsControl
        {
            ItemsSource = vm.Eras,
            ItemTemplate = new FuncDataTemplate<BatchEraItem>((_, _) => new CheckBox
            {
                Classes = { "compact" }, Margin = new Thickness(6, 0), Height = 28, VerticalContentAlignment = VerticalAlignment.Center,
                [!ContentControl.ContentProperty] = new Binding(nameof(BatchEraItem.Name)),
                [!CheckBox.IsCheckedProperty] = new Binding(nameof(BatchEraItem.IsChecked)) { Mode = BindingMode.TwoWay },
            }),
        };
        var eraBox = new Border
        {
            BorderBrush = Res("EdgeBrush"), BorderThickness = new Thickness(1), Background = Res("PanelAltBrush"),
            Child = new ScrollViewer { MaxHeight = 280, Content = eraList, Padding = new Thickness(0, 4) },
        };

        // languages
        var langs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        langs.Children.Add(new CheckBox { Content = "ENG", Classes = { "compact" }, [!CheckBox.IsCheckedProperty] = new Binding(nameof(BatchExportViewModel.English)) { Mode = BindingMode.TwoWay } });
        langs.Children.Add(new CheckBox { Content = "AR", Classes = { "compact" }, [!CheckBox.IsCheckedProperty] = new Binding(nameof(BatchExportViewModel.Arabic)) { Mode = BindingMode.TwoWay } });

        // folder
        var folderBox = new TextBox { [!TextBox.TextProperty] = new Binding(nameof(BatchExportViewModel.Folder)) { Mode = BindingMode.TwoWay } };
        var browse = new Button { Content = "Browse...", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
        browse.Click += async (_, _) =>
        {
            var start = Directory.Exists(vm.Folder) ? await StorageProvider.TryGetFolderFromPathAsync(vm.Folder) : null;
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Folder for the exported PNGs", AllowMultiple = false, SuggestedStartLocation = start,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) vm.Folder = path;
        };
        var folderRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(folderBox);

        var summary = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Res("DimTextBrush"), FontSize = 12,
            [!TextBlock.TextProperty] = new Binding(nameof(BatchExportViewModel.Summary)),
        };

        var export = new Button
        {
            Content = "Export", MinWidth = 90, Classes = { "accent" }, HorizontalContentAlignment = HorizontalAlignment.Center,
            [!IsEnabledProperty] = new Binding(nameof(BatchExportViewModel.CanExport)),
        };
        export.Click += (_, _) => { _ok = true; Close(); };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { export, cancel } };

        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 8,
            Children =
            {
                eraHeader, eraBox,
                Head("Languages"), langs,
                Head("Folder"), folderRow,
                summary, buttons,
            },
        };
    }

    /// <summary>Shows the dialog; true = Export was clicked.</summary>
    public async Task<bool> AskAsync(Window owner)
    {
        Icon = owner.Icon;
        await ShowDialog(owner);
        return _ok;
    }
}
