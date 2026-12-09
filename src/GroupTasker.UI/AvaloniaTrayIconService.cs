using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;

namespace GroupTasker.UI;

/// <summary>
/// Tray icon backed by Avalonia's <see cref="TrayIcon"/> (P/Invoke
/// <c>Shell_NotifyIcon</c> under the hood). Replaces the WinForms
/// <c>NotifyIcon</c> implementation, which dragged the entire
/// WindowsDesktop framework into every publish and blocked trimming.
/// All events fire on the Avalonia UI thread, so no dedicated STA
/// message-pump thread is needed anymore.
/// </summary>
public sealed class AvaloniaTrayIconService : ITrayIconService
{
    private readonly ILogger _logger;
    private readonly TrayIcon _trayIcon;
    private readonly DispatcherTimer _clickTimer;
    private NativeMenu? _menu;
    private long _pendingClickStamp = -1;
    private bool _disposed;

    /// <summary>
    /// How long a lone left-click waits for a second click before it is
    /// treated as a single click. Mirrors the user's OS double-click time
    /// (a hard-coded short delay turned legitimate slower double-clicks
    /// into two single-clicks).
    /// </summary>
    private readonly int _doubleClickDelayMs = ResolveDoubleClickDelayMs();

    public AvaloniaTrayIconService(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;

        _trayIcon = new TrayIcon
        {
            Icon = LoadAppIcon(),
            ToolTipText = "GroupTasker",
            IsVisible = false
        };
        _trayIcon.Clicked += OnTrayClicked;

        _clickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_doubleClickDelayMs) };
        _clickTimer.Tick += OnClickTimerTick;
    }

    public event Action? IconClicked;
    public event Action? IconDoubleClicked;
    public event Action<string>? MenuAction;

    public void Show(string tooltipText)
    {
        if (_disposed) return;
        var safe = tooltipText ?? "GroupTasker";
        _trayIcon.ToolTipText = safe.Length > 63 ? safe[..63] : safe;
        _trayIcon.IsVisible = true;
    }

    public void Hide()
    {
        if (_disposed) return;
        _trayIcon.IsVisible = false;
    }

    public void SetTooltip(string tooltipText) => Show(tooltipText);

    public void SetMenu(IReadOnlyList<TrayMenuItem> items)
    {
        if (_disposed) return;

        var menu = new NativeMenu();
        foreach (var item in items)
        {
            if (item.IsSeparator)
            {
                menu.Items.Add(new NativeMenuItemSeparator());
                continue;
            }

            var key = item.ActionKey;
            var menuItem = new NativeMenuItem
            {
                Header = item.Label,
                IsChecked = item.IsChecked,
                ToggleType = item.IsChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None
            };
            menuItem.Click += (_, _) => FireMenuAction(key);
            menu.Items.Add(menuItem);
        }

        var old = _menu;
        _menu = menu;
        _trayIcon.Menu = menu;
        (old as IDisposable)?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _clickTimer.Stop();
        _clickTimer.Tick -= OnClickTimerTick;
        _trayIcon.Clicked -= OnTrayClicked;
        _trayIcon.IsVisible = false;
        (_menu as IDisposable)?.Dispose();
        _menu = null;
        _trayIcon.Dispose();
    }

    // Avalonia raises only Clicked (no DoubleClicked), so single vs double
    // is disambiguated here on the UI thread with the OS double-click time.
    private void OnTrayClicked(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        if (_pendingClickStamp >= 0 &&
            Stopwatch.GetElapsedTime(_pendingClickStamp, now) < TimeSpan.FromMilliseconds(_doubleClickDelayMs))
        {
            _pendingClickStamp = -1;
            _clickTimer.Stop();
            Fire(IconDoubleClicked);
            return;
        }

        _pendingClickStamp = now;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private void OnClickTimerTick(object? sender, EventArgs e)
    {
        _clickTimer.Stop();
        _pendingClickStamp = -1;
        Fire(IconClicked);
    }

    private void Fire(Action? action)
    {
        if (action is null) return;
        try { action(); }
        catch (Exception ex) { _logger.Error(ex, "Tray icon handler threw"); }
    }

    private void FireMenuAction(string key)
    {
        try { MenuAction?.Invoke(key); }
        catch (Exception ex) { _logger.Error(ex, "Tray menu handler threw"); }
    }

    private static WindowIcon? LoadAppIcon()
    {
        try
        {
            var uri = new Uri("avares://GroupTasker.App/Assets/grouptasker.ico");
            using var stream = AssetLoader.Open(uri);
            return new WindowIcon(stream);
        }
        catch
        {
            return null; // Avalonia falls back to a default icon
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private static int ResolveDoubleClickDelayMs()
    {
        var osTime = (int)GetDoubleClickTime(); // 500ms by default
        return osTime is <= 0 ? 500 : Math.Clamp(osTime, 200, 2000);
    }
}
