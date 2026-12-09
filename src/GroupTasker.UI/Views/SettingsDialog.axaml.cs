using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using GroupTasker.UI.ViewModels;

namespace GroupTasker.UI.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                try { await vm.LoadAsync(); }
                catch (Exception ex)
                {
                    vm.ErrorMessage = $"Failed to load settings: {ex.Message}";
                }
            }
        };
    }

    private void OnCloseClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    /// <summary>
    /// Show modally. The previous non-modal Show() could be orphaned when
    /// its owner hid to tray, leaving the caller's await hanging forever
    /// with the dialog unreachable.
    /// </summary>
    public static async Task ShowAsync(Window owner, SettingsViewModel vm)
    {
        var dialog = new SettingsDialog { DataContext = vm, Owner = owner };
        await dialog.ShowDialog(owner);
    }
}
