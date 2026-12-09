using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GroupTasker.Application.Services;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.Configuration;
using GroupTasker.Infrastructure.Shell;

namespace GroupTasker.UI.ViewModels;

/// <summary>
/// Backs the launcher settings dialog. Lets the user pick a primary group and
/// bind a global hotkey to it.
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly LauncherSettingsService _settingsService;
    private readonly IHotkeyService _hotkeyService;
    private readonly IGroupRepository _repository;
    private readonly ILogger _logger;
    private readonly Action? _trayStateChanged;

    [ObservableProperty] private string? _primaryGroupId;
    [ObservableProperty] private string _hotkeyText = string.Empty;
    [ObservableProperty] private bool _showInTray = true;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private ObservableCollection<GroupOption> _availableGroups = [];

    public SettingsViewModel(
        LauncherSettingsService settingsService,
        IHotkeyService hotkeyService,
        IGroupRepository repository,
        ILogger logger,
        Action? trayStateChanged = null)
    {
        _settingsService = settingsService;
        _hotkeyService = hotkeyService;
        _repository = repository;
        _logger = logger;
        _trayStateChanged = trayStateChanged;
    }

    /// <summary>Load current settings + populate the group dropdown. Call once when the dialog opens.</summary>
    public async Task LoadAsync()
    {
        try
        {
            var settings = _settingsService.Load();
            PrimaryGroupId = settings.PrimaryGroupId?.ToString();
            HotkeyText = settings.PrimaryGroupHotkey?.ToString() ?? string.Empty;
            ShowInTray = settings.ShowInTray ?? true;
            // Registry is the truth for auto-start; the settings file has
            // historically been saved claiming a state the registry write
            // never achieved.
            StartWithWindows = StartupService.IsAutoStartEnabled();

            var groups = await _repository.GetAllAsync();
            AvailableGroups = new ObservableCollection<GroupOption>(
                groups.Select(g => new GroupOption(g.Id.ToString(), g.Name)));
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to load settings");
            ErrorMessage = $"Failed to load settings: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = null;
        StatusMessage = null;

        var settings = _settingsService.Load();

        // Parse primary group id
        Guid? primaryId = null;
        if (!string.IsNullOrWhiteSpace(PrimaryGroupId) && Guid.TryParse(PrimaryGroupId, out var parsed))
            primaryId = parsed;
        settings.PrimaryGroupId = primaryId;

        // Parse hotkey (empty = disabled)
        HotkeyBinding? newHotkey = null;
        var hotkeyTextTrim = HotkeyText?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(hotkeyTextTrim))
        {
            if (!HotkeyBinding.TryParse(hotkeyTextTrim, out var parsedHotkey))
            {
                ErrorMessage = $"Invalid hotkey format: '{hotkeyTextTrim}'. Use e.g. 'Ctrl+Alt+G' (one or more modifiers + one key).";
                return;
            }
            newHotkey = parsedHotkey;
        }
        settings.PrimaryGroupHotkey = newHotkey;

        // Tray + auto-start. previousAutoStart is the persisted value —
        // only touch the registry when the user actually changed the
        // toggle, and never persist a state the registry rejected.
        var previousAutoStart = settings.StartWithWindows ?? false;
        settings.ShowInTray = ShowInTray;
        settings.StartWithWindows = StartWithWindows;

        string? autoStartError = null;
        if (previousAutoStart != StartWithWindows && !StartupService.SetAutoStart(StartWithWindows))
        {
            settings.StartWithWindows = previousAutoStart;
            autoStartError = StartWithWindows
                ? "Settings saved, but failed to enable Start with Windows. The registry write was blocked — try running as administrator or check the registry permissions."
                : "Settings saved, but failed to disable Start with Windows. The registry write was blocked — you may need to remove the HKCU entry manually.";
        }

        // Persist
        _settingsService.Save(settings);
        _logger.Information("Settings updated: PrimaryGroupId={PrimaryGroupId}, Hotkey={Hotkey}, ShowInTray={ShowInTray}, StartWithWindows={StartWithWindows}",
            primaryId, newHotkey?.ToString() ?? "(none)", ShowInTray, settings.StartWithWindows);

        // Re-register hotkey on the running service — attempted even when
        // the auto-start write failed, so the on-disk and active hotkeys
        // don't silently diverge.
        string? hotkeyError = null;
        _hotkeyService.Unregister();
        if (newHotkey is not null && !_hotkeyService.TryRegister(newHotkey))
        {
            hotkeyError = $"Saved, but could not register hotkey '{newHotkey}' — it may be in use by another app. Disable it there and try again.";
        }

        // Apply tray visibility + primary-group menu state immediately
        // instead of waiting for a restart.
        _trayStateChanged?.Invoke();

        ErrorMessage = hotkeyError is not null && autoStartError is not null
            ? hotkeyError + " " + autoStartError
            : hotkeyError ?? autoStartError;

        if (ErrorMessage is null)
            StatusMessage = "Settings saved.";
    }
}

public sealed record GroupOption(string Id, string Name);
