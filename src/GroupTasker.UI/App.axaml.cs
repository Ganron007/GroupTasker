using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GroupTasker.Application.Services;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Infrastructure.Configuration;
using GroupTasker.Infrastructure.Data;
using GroupTasker.Infrastructure.IconExtraction;
using GroupTasker.Infrastructure.Logging;
using GroupTasker.Infrastructure.Shell;
using GroupTasker.UI.ViewModels;
using GroupTasker.UI.Views;
using Microsoft.Extensions.DependencyInjection;

namespace GroupTasker.UI;

public partial class App : Avalonia.Application
{
    /// <summary>
    /// Composition root. Exposed only as a fall-back for the XAML-instantiated
    /// designer data context; production code receives its dependencies via the constructor.
    /// </summary>
    internal static IServiceProvider? Services { get; private set; }

    private SingleInstanceService? _singleInstance;
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private LauncherSettingsService? _settingsService;
    private IHotkeyService? _hotkeyService;
    private ITrayIconService? _trayService;
    private readonly Dictionary<Guid, LauncherWindow> _flyouts = [];
    private readonly Dictionary<string, LauncherWindow> _unresolvedFlyouts = new(StringComparer.OrdinalIgnoreCase);
    private Window? _configuratorWindow;
    private IServiceProvider? _provider;
    private bool _trayMode;
    private bool _hotkeySubscribed;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        _provider = BuildServiceProvider();
        Services = _provider;

        var crashLogger = _provider.GetRequiredService<ILogger>();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                crashLogger.Error(ex, "Unhandled AppDomain exception — application terminating");
            else
                crashLogger.Error("Unhandled AppDomain exception (non-Exception object of type {ObjectType})", e.ExceptionObject?.GetType().Name ?? "null");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            crashLogger.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = Environment.GetCommandLineArgs();
            _trayMode = args.Length > 1 && args[1] == "--tray";
            // --no-tray: spawn a configurator from the tray without making it add its own
            // tray icon. Prevents the "click Open Configurator → two tray icons" loop.
            var noTray = args.Length > 1 && args[1] == "--no-tray";
            var launcherArg = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null;

            if (launcherArg is not null)
                HandleLauncherMode(desktop, launcherArg, _provider);
            else if (_trayMode)
                HandleTrayMode(desktop, _provider);
            else
                HandleConfiguratorMode(desktop, _provider);

            RegisterHotkeyIfConfigured();
            if (!noTray) SetupTrayIcon();

            desktop.Exit += async (_, _) =>
            {
                _trayService?.Dispose();
                _hotkeyService?.Dispose();
                if (_singleInstance is not null)
                    await _singleInstance.DisposeAsync();
                try { if (_ownsInstanceMutex) _instanceMutex?.ReleaseMutex(); } catch { /* not owned */ }
                _instanceMutex?.Dispose();
                try { (_provider?.GetService<ILogger>() as IDisposable)?.Dispose(); } catch { /* flush best effort */ }
                (_provider as IDisposable)?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private IServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();

        // Resolve the directory the .exe actually lives in. The old code did
        // Path.GetDirectoryName(exePath) and fell back to AppContext.BaseDirectory
        // (which is a directory, not a file) — yielding the *parent* folder.
        var exePath = Environment.ProcessPath;
        var exeDir = !string.IsNullOrEmpty(exePath)
            ? Path.GetDirectoryName(exePath)!
            : AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

        var logger = SerilogBootstrap.CreateLogger();
        services.AddSingleton<ILogger>(logger);
        logger.Information("GroupTasker starting up");

        services.AddSingleton<IConfigPathProvider>(new ConfigPathProvider(exeDir));
        services.AddSingleton<IShellGateway, WindowsShellGateway>();
        services.AddSingleton<IconExtractor>();
        services.AddSingleton<IAppActivator, WindowsAppActivator>();
        services.AddSingleton<ILiveAppResolver, LiveAppResolver>();
        services.AddSingleton<IStoreAppEnumerator, ShellAppsFolderEnumerator>();
        services.AddSingleton<IGameLibraryEnumerator, GameLibraryEnumerator>();
        services.AddSingleton<ITaskbarEnumerator>(sp => new TaskbarEnumerator(
            sp.GetRequiredService<IStoreAppEnumerator>(),
            sp.GetRequiredService<IGameLibraryEnumerator>(),
            sp.GetRequiredService<ILogger>()));
        services.AddSingleton<IIconCacheService>(sp => new IconCacheService(
            sp.GetRequiredService<IconExtractor>(),
            sp.GetRequiredService<ILiveAppResolver>(),
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<IGroupRepository>(sp =>
            new JsonGroupRepository(
                sp.GetRequiredService<IConfigPathProvider>(),
                sp.GetRequiredService<ILogger>()));

        services.AddSingleton<IShortcutService>(sp => new WindowsShortcutService(
            sp.GetRequiredService<IconExtractor>(),
            sp.GetRequiredService<IConfigPathProvider>(),
            exePath ?? Path.Combine(exeDir, "GroupTasker.App.exe"),
            sp.GetRequiredService<IAppActivator>(),
            sp.GetRequiredService<ILiveAppResolver>(),
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<LauncherSettingsService>(sp =>
            new LauncherSettingsService(
                sp.GetRequiredService<IConfigPathProvider>(),
                sp.GetRequiredService<ILogger>()));

        services.AddSingleton<IHotkeyService>(sp => new HotkeyService(
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<ITrayIconService>(sp => new AvaloniaTrayIconService(
            sp.GetRequiredService<ILogger>()));

        services.AddSingleton<GroupService>(sp => new GroupService(
            sp.GetRequiredService<IGroupRepository>(),
            sp.GetRequiredService<IIconCacheService>(),
            sp.GetRequiredService<IShortcutService>(),
            sp.GetRequiredService<IConfigPathProvider>(),
            sp.GetRequiredService<IShellGateway>(),
            sp.GetRequiredService<ILogger>()));

        // VMs are constructor-injected so production code never needs to reach into
        // App.Services. The string-arg LauncherViewModel uses a delegate-factory so
        // the group name can be supplied at runtime.
        services.AddTransient<MainWindowViewModel>(sp => new MainWindowViewModel(
            sp.GetRequiredService<GroupService>(),
            sp.GetRequiredService<GroupConfiguratorViewModelFactory>(),
            sp.GetRequiredService<LauncherSettingsService>(),
            sp.GetRequiredService<IHotkeyService>(),
            sp.GetRequiredService<IGroupRepository>(),
            sp.GetRequiredService<ILogger>(),
            RefreshRuntimeTrayState));
        services.AddTransient<GroupConfiguratorViewModelFactory>();
        services.AddTransient<Func<string, LauncherViewModel>>(sp =>
            name => new LauncherViewModel(
                name,
                sp.GetRequiredService<GroupService>(),
                sp.GetRequiredService<IShortcutService>(),
                sp.GetRequiredService<IShellGateway>(),
                // In-process configurator: spawning a second exe created a
                // duplicate tray icon + hotkey registration in that process.
                () => Dispatcher.UIThread.Post(ShowConfiguratorWindow)));

        return services.BuildServiceProvider();
    }

    private void HandleConfiguratorMode(IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider provider)
    {
        // No CLI arg = configurator mode. The launcher pipe is *launcher-only*; we don't
        // try to single-instance the configurator (multiple editor sessions are rare and
        // both go through the same atomic repository now).
        // Assign settings here too, or flyout positions are never loaded/saved in this mode.
        _settingsService = provider.GetRequiredService<LauncherSettingsService>();
        _configuratorWindow = new MainWindow
        {
            DataContext = provider.GetRequiredService<MainWindowViewModel>()
        };
        desktop.MainWindow = _configuratorWindow;
    }

    /// <summary>
    /// Claim the per-user instance mutex. Only the owner may listen on the
    /// pipe, show the tray icon, or register the hotkey — without this, two
    /// near-simultaneous launches both became servers (the pipe allows
    /// multiple instances), leaving duplicate tray icons and a dead hotkey
    /// in one of the processes. Held for the process lifetime; the OS
    /// releases it on exit (and a crashed owner surfaces as abandoned).
    /// </summary>
    private bool TryAcquireInstanceMutex()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "anon";
        _instanceMutex = new Mutex(initiallyOwned: false, @"Local\GroupTasker-" + sid);
        try
        {
            _ownsInstanceMutex = _instanceMutex.WaitOne(0);
            return _ownsInstanceMutex;
        }
        catch (AbandonedMutexException)
        {
            // Previous owner died holding it; acquiring succeeded.
            _ownsInstanceMutex = true;
            return true;
        }
    }

    private void HandleTrayMode(IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider provider)
    {
        if (!TryAcquireInstanceMutex())
        {
            // An instance is already running (e.g. duplicate auto-start).
            provider.GetRequiredService<ILogger>()
                .Warning("Another GroupTasker instance owns the tray; exiting duplicate --tray launch");
            Environment.Exit(0);
            return;
        }

        // --tray mode: no configurator window. The app lives in the tray.
        // The tray icon (set up by SetupTrayIcon) provides the entry point.
        // A hidden dummy window keeps the app alive without a visible main window.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Remember settings so flyouts opened from this process honour the saved position.
        _settingsService = provider.GetRequiredService<LauncherSettingsService>();

        // Become the single-instance server. This is the whole point of auto-start:
        // when the user later clicks a pinned group shortcut, that secondary process
        // finds THIS already-warm tray instance via the named pipe and hands off to it,
        // so the flyout appears instantly instead of cold-starting a duplicate process.
        StartSingleInstanceServer(provider);
    }

    /// <summary>
    /// Start the named-pipe single-instance server (once) so secondary invocations —
    /// e.g. clicking a pinned group shortcut — hand off to THIS process via
    /// <see cref="SingleInstanceService.TryActivate"/> instead of spawning a cold one.
    /// </summary>
    private void StartSingleInstanceServer(IServiceProvider provider)
    {
        if (_singleInstance is not null) return;

        var logger = provider.GetRequiredService<ILogger>();
        _singleInstance = new SingleInstanceService(logger);
        _singleInstance.OnShowGroup += n => _ = ShowFlyout(n, provider);
        _singleInstance.Start();
    }

    private void SetupTrayIcon()
    {
        if (_provider is null) return;

        var settings = _provider.GetRequiredService<LauncherSettingsService>().Load();
        // Default: show in tray unless explicitly disabled.
        var showInTray = settings.ShowInTray ?? true;
        if (!showInTray) return;

        _trayService = _provider.GetRequiredService<ITrayIconService>();
        // Single left-click = the shortcut group flyout (the fast path, what the
        // pinned taskbar shortcut does). Double-click = open the GroupTasker app
        // itself, so the editor is always reachable without hunting the taskbar.
        _trayService.IconClicked += () => OpenPrimaryGroupFlyout();
        _trayService.IconDoubleClicked += () =>
            Dispatcher.UIThread.Post(ShowConfiguratorWindow);
        _trayService.MenuAction += OnTrayMenuAction;
        _trayService.Show("GroupTasker");
        RefreshTrayMenu();
    }

    /// <summary>
    /// Reconcile tray visibility + menu with current settings/groups.
    /// Invoked after group mutations and Settings saves so changes apply
    /// immediately instead of at restart (menu was previously built once).
    /// </summary>
    private void RefreshRuntimeTrayState()
    {
        if (_trayService is null)
        {
            // Service was never created (started with tray disabled):
            // SetupTrayIcon re-reads settings and no-ops if still disabled.
            SetupTrayIcon();
            return;
        }

        try
        {
            var settings = _provider?.GetRequiredService<LauncherSettingsService>().Load();
            var showInTray = settings?.ShowInTray ?? true;
            if (showInTray)
            {
                _trayService.Show("GroupTasker");
                RefreshTrayMenu();
            }
            else
            {
                _trayService.Hide();
            }
        }
        catch (Exception ex)
        {
            try { _provider?.GetRequiredService<ILogger>().Error(ex, "Failed to refresh runtime tray state"); }
            catch { /* swallow */ }
        }
    }

    private async void RefreshTrayMenu()
    {
        if (_trayService is null || _provider is null) return;

        try
        {
            var groups = await _provider.GetRequiredService<IGroupRepository>().GetAllAsync();
            var settings = _provider.GetRequiredService<LauncherSettingsService>().Load();
            var primaryId = settings.PrimaryGroupId;

            var items = new List<TrayMenuItem>();
            foreach (var g in groups)
            {
                var isChecked = g.Id == primaryId;
                items.Add(new TrayMenuItem(g.Name, "group:" + g.Id) { IsChecked = isChecked });
            }
            if (items.Count > 0)
                items.Add(new TrayMenuItem("", "")); // separator
            items.Add(new TrayMenuItem("Open", "open-configurator"));
            items.Add(new TrayMenuItem("Exit", "quit"));

            _trayService.SetMenu(items);
        }
        catch (Exception ex)
        {
            // async void: never let a menu refresh take the app down.
            try { _provider.GetRequiredService<ILogger>().Error(ex, "Failed to refresh tray menu"); }
            catch { /* logger unavailable; swallow */ }
        }
    }

    private void OnTrayMenuAction(string actionKey)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (actionKey == "open-configurator")
            {
                ShowConfiguratorWindow();
            }
            else if (actionKey == "quit")
            {
                // The configurator's Closing handler hides to tray when
                // CloseHidesToTray is set, which would swallow Shutdown.
                if (_configuratorWindow is Views.MainWindow mw)
                    mw.CloseHidesToTray = false;
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            }
            else if (actionKey.StartsWith("group:"))
            {
                var groupId = actionKey["group:".Length..];
                if (Guid.TryParse(groupId, out var id) && _provider is not null)
                {
                    _ = ShowGroupFlyoutById(id);
                }
            }
        });
    }

    /// <summary>
    /// Show the configurator window. In tray mode we create + show it in the
    /// CURRENT process (standard tray-app pattern: no duplicate process, no
    /// duplicate tray icon). In configurator mode the window already exists
    /// from startup, so this just brings it to the foreground.
    /// </summary>
    private void ShowConfiguratorWindow()
    {
        if (_provider is null) return;
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        if (_configuratorWindow is null)
        {
            var mainWindow = new MainWindow
            {
                DataContext = _provider.GetRequiredService<MainWindowViewModel>()
            };
            // In tray mode, closing the window should hide to tray, not exit the app.
            // In configurator mode (the user started the app with no args), the
            // window closes the app as usual.
            mainWindow.CloseHidesToTray = _trayMode;
            _configuratorWindow = mainWindow;
            // In tray mode the ShutdownMode is OnExplicitShutdown, so closing the
            // window won't exit the app — the user has to click Exit on the tray.
            // We just need to make sure the window is the active MainWindow so it
            // shows up and is correctly restored.
            desktop.MainWindow = _configuratorWindow;
        }
        else
        {
            // A flyout may currently be MainWindow (see ShowFlyout); always
            // re-claim it so dialogs opened from the configurator get the
            // right owner instead of a closed flyout.
            desktop.MainWindow = _configuratorWindow;
        }

        if (!_configuratorWindow.IsVisible)
            _configuratorWindow.Show();
        _configuratorWindow.Activate();
        if (_configuratorWindow.WindowState == WindowState.Minimized)
            _configuratorWindow.WindowState = WindowState.Normal;
    }

    private async Task ShowGroupFlyoutById(Guid groupId)
    {
        if (_provider is null) return;
        var group = await _provider.GetRequiredService<IGroupRepository>().GetByIdAsync(groupId);
        if (group is not null)
            await ShowFlyout(group.Id.ToString("N"), _provider);
    }

    private void RegisterHotkeyIfConfigured()
    {
        if (_provider is null) return;

        // Subscribe exactly once, unconditionally. Previously the handler
        // was attached only after a successful startup registration, so a
        // hotkey first configured in Settings (or whose startup combo was
        // contested) registered with Win32 but had no subscriber: pressing
        // it did nothing until restart.
        _hotkeyService ??= _provider.GetRequiredService<IHotkeyService>();
        if (!_hotkeySubscribed)
        {
            _hotkeyService.HotkeyPressed += () => OpenPrimaryGroupFlyout();
            _hotkeySubscribed = true;
        }

        var settings = _provider.GetRequiredService<LauncherSettingsService>().Load();
        if (settings.PrimaryGroupHotkey is not null)
            _hotkeyService.TryRegister(settings.PrimaryGroupHotkey);
    }

    private void OpenPrimaryGroupFlyout()
    {
        if (_provider is null) return;
        Dispatcher.UIThread.Post(async () =>
        {
            var settings = _provider.GetRequiredService<LauncherSettingsService>().Load();
            var groups = await _provider.GetRequiredService<IGroupRepository>().GetAllAsync();
            var primaryId = settings.PrimaryGroupId;
            var group = primaryId is { } id
                ? groups.FirstOrDefault(g => g.Id == id) ?? groups.FirstOrDefault()
                : groups.FirstOrDefault();
            if (group is not null)
                await ShowFlyout(group.Id.ToString("N"), _provider);
        });
    }

    private void HandleLauncherMode(
        IClassicDesktopStyleApplicationLifetime desktop,
        string groupName,
        IServiceProvider provider)
    {
        var logger = provider.GetRequiredService<ILogger>();

        // Retry briefly: the warm instance may still be starting (pipe not
        // created yet), which previously made this process a second server.
        var delivered = false;
        for (var attempt = 0; attempt < 6 && !delivered; attempt++)
        {
            delivered = SingleInstanceService.TryActivate(groupName, logger, connectTimeoutMs: 300);
            if (!delivered) Thread.Sleep(120);
        }

        if (delivered)
        {
            // A warmer instance (typically the auto-started tray process) already
            // owns the pipe and will show the flyout — no need to cold-start this one.
            Environment.Exit(0);
            return;
        }

        if (!TryAcquireInstanceMutex())
        {
            // Another instance owns the mutex but delivery still failed
            // (owner starting up or wedged). One last full-timeout try,
            // then exit rather than becoming a duplicate server.
            if (SingleInstanceService.TryActivate(groupName, logger))
            {
                Environment.Exit(0);
                return;
            }
            logger.Error("Another GroupTasker instance is running but did not accept the group request; exiting duplicate launcher");
            Environment.Exit(0);
            return;
        }

        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _settingsService = provider.GetRequiredService<LauncherSettingsService>();
        // No running instance answered, so this process becomes the server and shows
        // the flyout itself. Later invocations will hand off to it.
        StartSingleInstanceServer(provider);

        _ = ShowFlyout(groupName, provider);
    }

    /// <summary>
    /// Show the flyout for a group. One flyout per group at a time (re-clicking
    /// the same group focuses its existing flyout); different groups can be open
    /// side by side. Each flyout carries the group's AUMID so the taskbar shows
    /// the active window under the correct pinned icon, and remembers its own
    /// position across launches.
    /// </summary>
    /// <summary>
    /// Safety wrapper: flyout requests are fire-and-forget from tray,
    /// hotkey, and pipe handlers, so failures must be logged here rather
    /// than swallowed as unobserved task exceptions (silent dead clicks).
    /// </summary>
    private async Task ShowFlyout(string groupName, IServiceProvider provider)
    {
        try
        {
            await ShowFlyoutCore(groupName, provider);
        }
        catch (Exception ex)
        {
            try { provider.GetRequiredService<ILogger>().Error(ex, "Failed to show flyout for '{GroupRequest}'", groupName); }
            catch { /* logger unavailable */ }
        }
    }

    private async Task ShowFlyoutCore(string groupName, IServiceProvider provider)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => _ = ShowFlyout(groupName, provider));
            return;
        }

        // Resolve the group so we know its id (AUMID + saved position).
        // New pins pass the group Id (rename/duplicate-proof); legacy pins
        // still pass the name, which keeps working as a fallback.
        var repo = provider.GetRequiredService<IGroupRepository>();
        var groups = await repo.GetAllAsync();
        var group = Guid.TryParse(groupName, out var requestedId)
            ? groups.FirstOrDefault(g => g.Id == requestedId)
            : groups.FirstOrDefault(g =>
                g.Name.Equals(groupName, StringComparison.OrdinalIgnoreCase));

        if (group is not null && _flyouts.TryGetValue(group.Id, out var open))
        {
            open.Activate();
            if (open.WindowState == WindowState.Minimized)
                open.WindowState = WindowState.Normal;
            return;
        }

        // Unresolved requests (deleted group) previously stacked a new
        // "(not found)" flyout on every click because they were never
        // tracked. Focus the existing one instead.
        if (group is null && _unresolvedFlyouts.TryGetValue(groupName, out var openUnresolved))
        {
            openUnresolved.Activate();
            return;
        }

        var factory = provider.GetRequiredService<Func<string, LauncherViewModel>>();
        var vm = factory(groupName);
        var flyout = new LauncherWindow { DataContext = vm };
        vm.CloseRequested += (_, _) => flyout.Close();

        var groupId = group?.Id;
        var groupKey = groupId?.ToString("N");

        // Position: this group's saved spot, else a staggered default so two
        // groups never stack on top of each other.
        var settings = _settingsService?.Load();
        PixelPoint? chosen = null;
        if (groupKey is not null &&
            settings?.GroupPositions is { } positions &&
            positions.TryGetValue(groupKey, out var savedPos))
        {
            chosen = new PixelPoint(savedPos.X, savedPos.Y);
        }

        var (defX, defY) = TaskbarHelper.GetDefaultPosition(320, 200);
        chosen ??= new PixelPoint(defX + _flyouts.Count * 32, defY + _flyouts.Count * 32);

        // A saved/staggered point can be off-screen after a monitor or
        // resolution change; fall back to the clamped default.
        flyout.Position = IsOnAnyScreen(chosen.Value, flyout)
            ? chosen.Value
            : new PixelPoint(defX, defY);

        if (groupId is not null)
        {
            var aumid = $"grouptasker.local.group.{groupId:N}";
            // Apply the group's AUMID to the window as soon as its handle exists,
            // so the taskbar indicator follows THIS group's pinned icon even
            // though the tray process hosts every flyout.
            flyout.Opened += (_, _) =>
            {
                var handle = flyout.TryGetPlatformHandle();
                if (handle is not null)
                    ShellLinkInterop.SetWindowAppUserModelId(handle.Handle, aumid);
            };

            // Per-group position — preserve other settings when persisting.
            flyout.Closing += (_, _) =>
            {
                var current = _settingsService?.Load() ?? new LauncherSettings();
                current.GroupPositions ??= new Dictionary<string, SavedPosition>();
                current.GroupPositions[groupKey!] = new SavedPosition
                {
                    X = flyout.Position.X,
                    Y = flyout.Position.Y
                };
                _settingsService?.Save(current);
            };
        }

        if (groupId is not null)
            _flyouts[groupId.Value] = flyout;
        else
            _unresolvedFlyouts[groupName] = flyout;

        flyout.Closed += (_, _) =>
        {
            if (groupId is not null)
                _flyouts.Remove(groupId.Value);
            else
                _unresolvedFlyouts.Remove(groupName);

            // Never leave a closed flyout as MainWindow: configurator
            // dialogs use MainWindow as their owner and would break.
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lt
                && lt.MainWindow == flyout)
            {
                lt.MainWindow = _configuratorWindow;
            }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lt2)
            lt2.MainWindow = flyout;

        flyout.Show();
    }

    private static bool IsOnAnyScreen(PixelPoint point, Window window)
    {
        foreach (var screen in window.Screens.All)
        {
            var b = screen.Bounds;
            if (point.X >= b.X && point.Y >= b.Y && point.X < b.X + b.Width && point.Y < b.Y + b.Height)
                return true;
        }
        return false;
    }
}
