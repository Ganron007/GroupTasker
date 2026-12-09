using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Enumerates Windows taskbar items by reading the pinned-taskbar .lnk folder
/// and the running-window list. Built for the "Add from running apps" UI that
/// lets users include auto-updating apps (Claude Desktop, Codex, etc.) in a
/// group without needing a stable desktop shortcut.
/// </summary>
public sealed class TaskbarEnumerator : ITaskbarEnumerator
{
    private readonly IStoreAppEnumerator _storeApps;
    private readonly IGameLibraryEnumerator _gameLibraries;
    private readonly ILogger _logger;

    // Matches a WindowsApps package folder: {Name}_{Version}_{Arch}__{FamilyName}
    private static readonly Regex WindowsAppsPackagePattern = new(
        @"\\WindowsApps\\[^\\]+__(?<family>[A-Za-z0-9]+)\\",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public TaskbarEnumerator(
        IStoreAppEnumerator storeApps,
        IGameLibraryEnumerator gameLibraries,
        ILogger? logger = null)
    {
        _storeApps = storeApps;
        _gameLibraries = gameLibraries;
        _logger = logger ?? NullLogger.Instance;
    }

    public IReadOnlyList<DiscoveredApp> Enumerate()
    {
        // Order matters: store apps are the most authoritative source because
        // they carry AUMIs. They go in first so dedup picks them over plain
        // running-process entries. Each source is isolated: one failing
        // source (e.g. a COM error in AppsFolder) must not wipe out the rest.
        var results = new List<DiscoveredApp>();
        AddSource(results, "store apps", () => _storeApps.Enumerate());
        AddSource(results, "pinned taskbar items", EnumeratePinnedTaskbarItems);
        AddSource(results, "game libraries", () => _gameLibraries.Enumerate());
        AddSource(results, "running windows", EnumerateRunningWindows);
        AddSource(results, "running processes", EnumerateAllRunningProcesses);

        // De-dup. Preference: real MSIX AUMI first (most launchable), then
        // shortcut-backed entries (they carry the correct launcher arguments),
        // then store mirrors, pins, and the most complete remaining entry.
        var deduped = results
            .GroupBy(a => DedupKey(a))
            .Select(g => g
                .OrderByDescending(a => a.Aumi is not null && a.Aumi.Contains('!'))
                .ThenByDescending(a => a.LnkPath is not null)
                .ThenByDescending(a => a.Source == DiscoveredAppSource.StoreApp)
                .ThenByDescending(a => a.Source == DiscoveredAppSource.PinnedTaskbar)
                .ThenByDescending(a => a.Source == DiscoveredAppSource.GameLibrary)
                .ThenByDescending(a => !string.IsNullOrEmpty(a.ExecutablePath))
                .First())
            .ToList();

        return deduped
            .Where(a => !IsRedundantDerivedAumi(a, deduped))
            .OrderBy(a => SourceRank(a.Source))
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void AddSource(List<DiscoveredApp> results, string sourceName, Func<IEnumerable<DiscoveredApp>> enumerate)
    {
        try { results.AddRange(enumerate()); }
        catch (Exception ex) { _logger.Error(ex, "Discovery source '{Source}' failed", sourceName); }
    }

    /// <summary>
    /// Running-process entries carry a *derived* AUMI ({family}!App) guessed
    /// from the WindowsApps path. When a real store AUMI for the same family
    /// (different AppId) is also present, the derived entry is a duplicate
    /// of that app — drop it. Real store entries are never dropped here.
    /// </summary>
    private static bool IsRedundantDerivedAumi(DiscoveredApp candidate, List<DiscoveredApp> all)
    {
        if (candidate.Source != DiscoveredAppSource.RunningWindow) return false;
        if (string.IsNullOrEmpty(candidate.Aumi) || !candidate.Aumi.EndsWith("!App", StringComparison.OrdinalIgnoreCase))
            return false;

        var family = candidate.Aumi.Split('!')[0];
        return all.Any(a => !ReferenceEquals(a, candidate)
            && !string.IsNullOrEmpty(a.Aumi)
            && a.Aumi.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)
            && !a.Aumi.Equals(candidate.Aumi, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Visual order in the picker: games/launchers first (the most requested),
    /// then taskbar pins, store apps, and running processes.
    /// </summary>
    private static int SourceRank(DiscoveredAppSource source) => source switch
    {
        DiscoveredAppSource.GameLibrary => 0,
        DiscoveredAppSource.PinnedTaskbar => 1,
        DiscoveredAppSource.StoreApp => 2,
        _ => 3
    };

    /// <summary>
    /// Normalise the dedup key. We lower-case paths so
    /// "C:\foo\Bar.exe" and "c:\foo\bar.exe" don't show up twice. AUMIs key
    /// exactly (family-only keys collapsed distinct apps of multi-app MSIX
    /// packages); derived "{family}!App" running entries are merged against
    /// real AUMIs afterwards by <see cref="IsRedundantDerivedAumi"/>.
    /// <para>
    /// Pinned taskbar items key on their .lnk path: every pinned Steam/Epic
    /// game shares the same launcher exe (steam.exe / EpicGamesLauncher.exe)
    /// and differs only in the .lnk's arguments — deduping on the exe would
    /// collapse all of them into one entry. Game-library shortcuts key on
    /// their resolved exe (when it isn't a launcher) so they merge with the
    /// exe-based library scans.
    /// </para>
    /// </summary>
    private static string DedupKey(DiscoveredApp a)
    {
        // Known launchers merge across sources: desktop .lnk, Start Menu .lnk,
        // AppsFolder entry, and taskbar pin all refer to the same app.
        if (GameLibraryEnumerator.IsLauncherName(a.DisplayName))
            return $"name:{NormalizeDedupName(a.DisplayName)}";

        // Launcher protocol URLs identify the game: merge a desktop .url, the
        // AppsFolder steam:// entry, and the Steam-library scan into one item.
        if (!string.IsNullOrEmpty(a.TargetUrl)) return $"url:{a.TargetUrl.ToLowerInvariant()}";

        if (!string.IsNullOrEmpty(a.LnkPath))
        {
            if (a.Source != DiscoveredAppSource.PinnedTaskbar)
            {
                if (!string.IsNullOrEmpty(a.ExecutablePath))
                {
                    if (!GameLibraryEnumerator.IsLauncherExe(a.ExecutablePath))
                    {
                        return $"exe:{a.ExecutablePath.ToLowerInvariant()}";
                    }
                    // Launcher-targeted game shortcuts (VALORANT → RiotClientServices.exe,
                    // Diablo → Battle.net Launcher.exe): the identity is the shortcut's
                    // name + arguments, so key by name. This also merges with an
                    // AppsFolder mirror of the same shortcut.
                    return $"name:{NormalizeDedupName(a.DisplayName)}";
                }
            }
            return $"lnk:{a.LnkPath.ToLowerInvariant()}";
        }
        if (!string.IsNullOrEmpty(a.Aumi))
        {
            var family = a.Aumi.Split('!')[0];
            // "Microsoft.AutoGenerated.{GUID}" entries are AppsFolder mirrors of
            // plain Start Menu shortcuts — merge them by name with the
            // GameLibrary entry for the same shortcut.
            if (family.StartsWith("microsoft.autogenerated.", StringComparison.OrdinalIgnoreCase))
                return $"name:{NormalizeDedupName(a.DisplayName)}";
            // Exact AUMI: collapsing by family merged distinct apps from
            // multi-app packages (Word/Excel/PowerPoint) into one arbitrary
            // entry. Derived "{family}!App" running entries are deduped
            // against real AUMIs separately (IsRedundantDerivedAumi).
            return $"aumi:{a.Aumi.ToLowerInvariant()}";
        }
        if (!string.IsNullOrEmpty(a.ExecutablePath)) return $"exe:{a.ExecutablePath.ToLowerInvariant()}";
        if (!string.IsNullOrEmpty(a.ProcessName)) return $"proc:{a.ProcessName.ToLowerInvariant()}";
        return $"name:{NormalizeDedupName(a.DisplayName)}";
    }

    /// <summary>
    /// Normalise a display name for dedup: trim, lower-case, and strip
    /// Windows' duplicate-shortcut suffixes so "Xbox (2)" merges with "Xbox".
    /// </summary>
    private static string NormalizeDedupName(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        var m = Regex.Match(n, @"^(.*)\s+\(\d+\)$");
        return m.Success ? m.Groups[1].Value : n;
    }

    private IEnumerable<DiscoveredApp> EnumeratePinnedTaskbarItems()
    {
        var pinnedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        if (!Directory.Exists(pinnedDir)) yield break;

        foreach (var lnk in Directory.EnumerateFiles(pinnedDir, "*.lnk"))
        {
            DiscoveredApp? app = null;
            try
            {
                // One Shell.Application traversal reads both the AUMI and
                // the target (previously two traversals per pinned item).
                var (aumi, exe) = TryReadPinnedLink(lnk);
                var name = Path.GetFileNameWithoutExtension(lnk);

                // Skip stale pinned items whose target no longer exists on disk.
                // These are leftover .lnk files from apps the user has since
                // uninstalled. Including them only clutters the picker.
                if (!string.IsNullOrEmpty(exe) && !File.Exists(exe) && string.IsNullOrEmpty(aumi))
                    continue;

                app = new DiscoveredApp
                {
                    DisplayName = name,
                    Aumi = aumi,
                    ProcessName = exe is null ? null : Path.GetFileNameWithoutExtension(exe),
                    ExecutablePath = exe,
                    LnkPath = lnk,
                    Source = DiscoveredAppSource.PinnedTaskbar
                };
            }
            catch
            {
                // skip unreadable .lnk
            }

            if (app is not null) yield return app;
        }
    }

    private IEnumerable<DiscoveredApp> EnumerateRunningWindows()
    {
        // Snapshot window list once via EnumWindows. We deliberately do NOT
        // filter by IsWindowVisible here — many UWP / Electron apps (Claude
        // Desktop, Codex, Discord, Slack, VS Code) keep their top-level window
        // hidden when minimised to the tray or when first launched.
        var windows = new List<IntPtr>();
        EnumWindows((hWnd, _) =>
        {
            var owner = GetWindow(hWnd, GW_OWNER);
            // Skip windows owned by other top-level windows (we only want top-level)
            if (owner != IntPtr.Zero) return true;
            windows.Add(hWnd);
            return true;
        }, IntPtr.Zero);

        foreach (var hWnd in windows)
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0) continue;

            DiscoveredApp? app = null;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                var exe = proc.MainModule?.FileName;
                if (string.IsNullOrEmpty(exe)) continue;

                var length = GetWindowTextLength(hWnd);
                string title = "";
                if (length > 0)
                {
                    var sb = new StringBuilder(length + 1);
                    GetWindowText(hWnd, sb, sb.Capacity);
                    title = sb.ToString();
                }
                var displayName = !string.IsNullOrWhiteSpace(title) ? title : proc.ProcessName;

                app = new DiscoveredApp
                {
                    DisplayName = displayName,
                    Aumi = TryDeriveAumiFromWindowsAppsPath(exe),
                    ProcessName = proc.ProcessName,
                    ExecutablePath = exe,
                    WindowHandle = hWnd,
                    Source = DiscoveredAppSource.RunningWindow
                };
            }
            catch
            {
                // access denied / system process — skip
            }

            if (app is not null) yield return app;
        }
    }

    /// <summary>
    /// Fallback: enumerate every process on the system. Catches background
    /// apps that don't have a top-level window (background workers, system
    /// tray apps, services) but might still be the target the user wants to
    /// add. We dedup with the running-windows list and the pinned folder so
    /// each process only shows up once.
    /// </summary>
    private IEnumerable<DiscoveredApp> EnumerateAllRunningProcesses()
    {
        Process[] all;
        try
        {
            all = Process.GetProcesses();
        }
        catch
        {
            yield break;
        }

        foreach (var proc in all)
        {
            DiscoveredApp? app = null;
            try
            {
                var exe = proc.MainModule?.FileName;
                if (string.IsNullOrEmpty(exe)) continue;

                if (IsSystemProcess(proc.ProcessName)) continue;

                app = new DiscoveredApp
                {
                    DisplayName = proc.ProcessName,
                    Aumi = TryDeriveAumiFromWindowsAppsPath(exe),
                    ProcessName = proc.ProcessName,
                    ExecutablePath = exe,
                    Source = DiscoveredAppSource.RunningWindow
                };
            }
            catch
            {
                // access denied / system process
            }
            finally
            {
                proc.Dispose();
            }

            if (app is not null) yield return app;
        }
    }

    /// <summary>
    /// If the executable lives under <c>C:\Program Files\WindowsApps\{Name}_*__{Family}\</c>
    /// we can derive the AUMI's package family name from the path. The
    /// ApplicationId is <c>App</c> by convention for single-app packages but
    /// may be a custom name (e.g. <c>Claude</c>). We return just the family
    /// for now — if a more specific AUMI is needed at launch time, the
    /// <see cref="WindowsAppActivator"/> uses an "App" suffix as a fallback.
    /// </summary>
    private static string? TryDeriveAumiFromWindowsAppsPath(string exePath)
    {
        var match = WindowsAppsPackagePattern.Match(exePath);
        if (!match.Success) return null;
        var family = match.Groups["family"].Value;
        return string.IsNullOrEmpty(family) ? null : $"{family}!App";
    }

    private static bool IsSystemProcess(string name)
    {
        return name.Equals("svchost", StringComparison.OrdinalIgnoreCase)
            || name.Equals("csrss", StringComparison.OrdinalIgnoreCase)
            || name.Equals("lsass", StringComparison.OrdinalIgnoreCase)
            || name.Equals("wininit", StringComparison.OrdinalIgnoreCase)
            || name.Equals("services", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)
            || name.Equals("dwm", StringComparison.OrdinalIgnoreCase)
            || name.Equals("fontdrvhost", StringComparison.OrdinalIgnoreCase)
            || name.Equals("WmiPrvSe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Read a pinned .lnk's AUMI and target exe in a single
    /// <c>Shell.Application</c> traversal, releasing every COM object.
    /// (Replaces separate TryGetAumiFromLink + TryReadShortcutTarget passes
    /// that each created a Shell.Application and leaked its object graph.)
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Shell.Application coclass is activated from the COM registry by ProgID at runtime.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    private static (string? Aumi, string? ExePath) TryReadPinnedLink(string lnkPath)
    {
        object? shellApp = null, folder = null, items = null, item = null, link = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return (null, null);
            shellApp = Activator.CreateInstance(shellType);
            if (shellApp is null) return (null, null);

            folder = shellType.InvokeMember(
                "NameSpace",
                BindingFlags.InvokeMethod,
                null,
                shellApp,
                new object[] { Path.GetDirectoryName(lnkPath) ?? "" });
            if (folder is null) return (null, null);

            items = folder.GetType().InvokeMember(
                "Items",
                BindingFlags.InvokeMethod,
                null,
                folder,
                null);
            if (items is null) return (null, null);

            item = items.GetType().InvokeMember(
                "Item",
                BindingFlags.InvokeMethod,
                null,
                items,
                new object[] { Path.GetFileName(lnkPath) });
            if (item is null) return (null, null);

            var aumi = item.GetType().InvokeMember(
                "ExtendedProperty",
                BindingFlags.InvokeMethod,
                null,
                item,
                new object[] { "System.AppUserModel.ID" }) as string;

            link = item.GetType().InvokeMember(
                "GetLink",
                BindingFlags.GetProperty,
                null,
                item,
                null);
            if (link is null) return (string.IsNullOrWhiteSpace(aumi) ? null : aumi, null);

            var exe = link.GetType().InvokeMember(
                "Path",
                BindingFlags.GetProperty,
                null,
                link,
                null) as string;

            return (
                string.IsNullOrWhiteSpace(aumi) ? null : aumi,
                string.IsNullOrEmpty(exe) ? null : exe);
        }
        catch
        {
            return (null, null);
        }
        finally
        {
            ComRelease.Release(link);
            ComRelease.Release(item);
            ComRelease.Release(items);
            ComRelease.Release(folder);
            ComRelease.Release(shellApp);
        }
    }

    // --- Win32 imports ---

    private const uint GW_OWNER = 4;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
