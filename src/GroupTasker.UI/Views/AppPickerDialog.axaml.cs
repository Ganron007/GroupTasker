using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using GroupTasker.Domain.Interfaces;
using GroupTasker.UI.ViewModels;

namespace GroupTasker.UI.Views;

public partial class AppPickerDialog : Window
{
    public AppPickerDialog()
    {
        InitializeComponent();
    }

    /// <summary>Right-click: select the clicked row first, so the context menu
    /// acts on that app — not on whatever happened to be selected before
    /// (which could close the wrong running app).</summary>
    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not AppPickerViewModel vm) return;
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;

        if (e.Source is Visual source
            && source.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { } item
            && item.Content is DiscoveredAppViewModel picked)
        {
            vm.SelectedApp = picked;
        }
    }

    /// <summary>Double-click on an app in the list: add it to the group (same as the Add button).</summary>
    private void OnAppDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is AppPickerViewModel vm && vm.SelectedApp is not null)
            vm.AddCommand.Execute(null);
    }

    /// <summary>
    /// Show the dialog and return the selected <see cref="DiscoveredApp"/>s
    /// (or null if the user cancelled).
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredApp>?> ShowPickerAsync(Window owner)
    {
        var vm = (AppPickerViewModel)DataContext!;
        var tcs = new TaskCompletionSource<IReadOnlyList<DiscoveredApp>?>();

        void OnCloseRequested(object? sender, bool accepted)
        {
            tcs.TrySetResult(accepted ? vm.DialogResults : null);
            Close(accepted);
        }

        vm.CloseRequested += OnCloseRequested;
        // Closing via the window X button never raises CloseRequested, and
        // ShowDialog would complete leaving tcs.Task hanging forever (the
        // caller's AsyncRelayCommand never finishes). Complete as cancelled.
        void OnClosed(object? sender, EventArgs e) => tcs.TrySetResult(null);
        Closed += OnClosed;
        try
        {
            await ShowDialog(owner);
        }
        finally
        {
            vm.CloseRequested -= OnCloseRequested;
            Closed -= OnClosed;
        }
        return await tcs.Task;
    }
}
