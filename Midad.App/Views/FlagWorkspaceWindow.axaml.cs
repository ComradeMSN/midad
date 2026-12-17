using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Midad.ViewModels;

namespace Midad.Views;

public partial class FlagWorkspaceWindow : Window
{
    public FlagWorkspaceWindow() => InitializeComponent();

    public FlagWorkspaceWindow(FlagWorkspaceViewModel vm) : this()
    {
        DataContext = vm;
        Opened += (_, _) => this.FindControl<TextBox>("CountryBox")?.Focus();
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; await vm.Save(); this.FindControl<TextBox>("CountryBox")?.Focus(); }
            else if (e.Key == Key.Escape) Close();
        };
    }

    private FlagWorkspaceViewModel? Vm => DataContext as FlagWorkspaceViewModel;

    // Enter in the country box looks up all its flags (the year box then narrows the list as you type)
    private async void Country_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Vm is not { } vm) return;
        e.Handled = true;
        await vm.Search();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
