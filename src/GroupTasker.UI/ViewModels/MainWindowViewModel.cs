using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GroupTasker.Application.Services;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.Shell;
using GroupTasker.UI;

namespace GroupTasker.UI.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly GroupService _groupService;
    private readonly GroupConfiguratorViewModelFactory _configuratorFactory;
    private readonly LauncherSettingsService _settingsService;
    private readonly IHotkeyService _hotkeyService;
    private readonly IGroupRepository _repository;
    private readonly ILogger _logger;
    private readonly Action? _onGroupsChanged;

    [ObservableProperty]
    private ObservableCollection<GroupCardViewModel> _groups = [];

    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>"v1.1.0" — bound by the header and the window title.</summary>
    public string VersionLabel => AppInfo.VersionLabel;

    /// <summary>"GroupTasker v1.1.0".</summary>
    public string TitleWithVersion => AppInfo.TitleWithVersion;

    public MainWindowViewModel(
        GroupService groupService,
        GroupConfiguratorViewModelFactory configuratorFactory,
        LauncherSettingsService settingsService,
        IHotkeyService hotkeyService,
        IGroupRepository repository,
        ILogger logger,
        Action? onGroupsChanged = null)
    {
        _groupService = groupService;
        _configuratorFactory = configuratorFactory;
        _settingsService = settingsService;
        _hotkeyService = hotkeyService;
        _repository = repository;
        _logger = logger;
        _onGroupsChanged = onGroupsChanged;
    }

    [RelayCommand]
    private async Task LoadGroups()
    {
        try
        {
            ErrorMessage = null;
            var all = await _groupService.GetAllGroupsAsync();
            Groups = new ObservableCollection<GroupCardViewModel>(
                all.Select(g => new GroupCardViewModel(g, _groupService)));
        }
        catch (Exception ex)
        {
            // Called from async-void Loaded handlers: never crash the app
            // (or leave a blank window) because one directory scan failed.
            _logger.Error(ex, "Failed to load groups");
            ErrorMessage = $"Failed to load groups: {ex.Message}";
            Groups = [];
        }

        // Keep the tray menu (names, primary checkmark, deletions) in sync.
        _onGroupsChanged?.Invoke();
    }

    [RelayCommand]
    private async Task AddGroup()
    {
        var owner = GetMainWindow();
        if (owner is null) return;

        var configVm = _configuratorFactory.CreateForNewGroup();
        var window = new Views.GroupConfiguratorWindow { DataContext = configVm };
        var result = await window.ShowDialog<bool>(owner);
        if (result && configVm.SavedGroup is not null)
        {
            Groups.Add(new GroupCardViewModel(configVm.SavedGroup, _groupService));
            _onGroupsChanged?.Invoke();
        }
    }

    [RelayCommand]
    private async Task EditGroup(GroupCardViewModel? card)
    {
        if (card is null) return;
        var owner = GetMainWindow();
        if (owner is null) return;

        var configVm = _configuratorFactory.CreateForExisting(card.DomainGroup);
        var window = new Views.GroupConfiguratorWindow { DataContext = configVm };
        var result = await window.ShowDialog<bool>(owner);
        if (result)
        {
            card.Refresh();
            _onGroupsChanged?.Invoke();
        }
        else
        {
            // Cancelled (or save failed after mutating the shared entity):
            // resync from disk instead of displaying unsaved values.
            await LoadGroups();
        }
    }

    [RelayCommand]
    private async Task DeleteGroup(GroupCardViewModel? card)
    {
        if (card is null) return;
        var owner = GetMainWindow();
        if (owner is null) return;

        var dialog = new Views.ConfirmDialog(
            "Delete Group",
            $"Are you sure you want to delete '{card.Name}'?");

        var result = await dialog.ShowDialog<bool>(owner);
        if (result)
        {
            await _groupService.DeleteGroupAsync(card.DomainGroup.Id);
            Groups.Remove(card);
            _onGroupsChanged?.Invoke();
        }
    }

    [RelayCommand]
    private async Task PinToTaskbar(GroupCardViewModel? card)
    {
        if (card is null) return;
        await card.PinToTaskbarAsync();
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        var owner = GetMainWindow();
        if (owner is null) return;

        var settingsVm = new SettingsViewModel(_settingsService, _hotkeyService, _repository, _logger, _onGroupsChanged);
        await Views.SettingsDialog.ShowAsync(owner, settingsVm);
    }

    [RelayCommand]
    private async Task ExportGroups()
    {
        var owner = GetMainWindow();
        if (owner is null) return;
        var topLevel = TopLevel.GetTopLevel(owner);
        if (topLevel is null) return;

        var options = new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export groups",
            DefaultExtension = "json",
            SuggestedFileName = "grouptasker-backup",
            FileTypeChoices =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("JSON") { Patterns = ["*.json"] }
            ]
        };

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(options);
        if (file is null) return;

        try
        {
            ErrorMessage = null;
            StatusMessage = null;
            await _groupService.ExportGroupsAsync(file.Path.LocalPath);
            StatusMessage = "Groups exported.";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Export failed");
            ErrorMessage = $"Export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportGroups()
    {
        var owner = GetMainWindow();
        if (owner is null) return;
        var topLevel = TopLevel.GetTopLevel(owner);
        if (topLevel is null) return;

        var options = new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Import groups",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("JSON") { Patterns = ["*.json"] }
            ]
        };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(options);
        if (files is null || files.Count == 0) return;

        try
        {
            ErrorMessage = null;
            StatusMessage = null;
            var count = await _groupService.ImportGroupsAsync(files[0].Path.LocalPath);
            StatusMessage = $"Imported {count} group(s).";
            await LoadGroups();
            StatusMessage = $"Imported {count} group(s).";
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Import failed");
            ErrorMessage = $"Import failed: {ex.Message}";
            await LoadGroups();
            ErrorMessage = $"Import failed: {ex.Message}";
        }
    }

    public async Task RefreshAll() => await LoadGroups();

    private static Window? GetMainWindow() =>
        Avalonia.Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
}
