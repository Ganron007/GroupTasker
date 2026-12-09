using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GroupTasker.Domain;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.IconExtraction;
using DomainGroup = GroupTasker.Domain.Entities.Group;
using DomainShortcut = GroupTasker.Domain.Entities.Shortcut;
using DomainShortcutType = GroupTasker.Domain.Entities.ShortcutType;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Windows implementation of <see cref="IShortcutService"/>. Handles launching, resolving,
/// temp-link creation, and taskbar pinning via the typed <c>IShellLinkW</c> COM interface
/// and (only as a fallback) <c>Shell.Application</c> verbs.
/// </summary>
public sealed class WindowsShortcutService : IShortcutService
{
    private readonly IconExtractor _extractor;
    private readonly IConfigPathProvider _paths;
    private readonly string _exePath;
    private readonly IAppActivator _activator;
    private readonly ILiveAppResolver _liveResolver;
    private readonly ILogger _logger;

    public WindowsShortcutService(
        IconExtractor extractor,
        IConfigPathProvider paths,
        string exePath,
        IAppActivator? activator = null,
        ILiveAppResolver? liveResolver = null,
        ILogger? logger = null)
    {
        _extractor = extractor;
        _paths = paths;
        _exePath = exePath;
        _activator = activator ?? new WindowsAppActivator();
        _liveResolver = liveResolver ?? new LiveAppResolver();
        _logger = logger ?? NullLogger.Instance;
    }

    public DomainShortcut Resolve(string sourcePath)
    {
        var shortcut = new DomainShortcut { SourcePath = sourcePath };

        try
        {
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();

            switch (ext)
            {
                case ".lnk":
                    return ResolveLink(shortcut, sourcePath);
                case ".exe":
                    shortcut.Type = DomainShortcutType.Application;
                    shortcut.TargetPath = sourcePath;
                    shortcut.DisplayName = Path.GetFileNameWithoutExtension(sourcePath);
                    break;
                case ".url":
                    // Internet shortcuts (steam://rungameid/…, com.epicgames.launcher://…)
                    // that game launchers create for their titles. ShellExecute
                    // resolves the protocol at launch time, so the .url itself
                    // is the launch target.
                    shortcut.Type = DomainShortcutType.Link;
                    shortcut.TargetPath = sourcePath;
                    shortcut.DisplayName = Path.GetFileNameWithoutExtension(sourcePath);
                    break;
                case ".appref-ms":
                case ".website":
                case ".bat":
                case ".cmd":
                case ".vbs":
                case ".ps1":
                case ".msc":
                    // ClickOnce shortcuts, pinned-site shortcuts, and scripts:
                    // everything Windows can shell-execute. The file itself is
                    // the launch target — Windows resolves it like Explorer does.
                    shortcut.Type = DomainShortcutType.Link;
                    shortcut.TargetPath = sourcePath;
                    shortcut.DisplayName = Path.GetFileNameWithoutExtension(sourcePath);
                    break;
                default:
                    if (Directory.Exists(sourcePath))
                    {
                        shortcut.Type = DomainShortcutType.Folder;
                        shortcut.TargetPath = sourcePath;
                        shortcut.WorkingDirectory = sourcePath;
                        shortcut.DisplayName = new DirectoryInfo(sourcePath).Name;
                    }
                    else if (LooksLikeAumi(sourcePath))
                    {
                        // AUMI — possibly pasted from Explorer as "shell:AppsFolder\<AUMI>".
                        var id = StripShellAppsPrefix(sourcePath);
                        shortcut.Type = DomainShortcutType.StoreApp;
                        shortcut.TargetPath = id;
                        shortcut.DisplayName = _extractor.GetStoreAppName(id);
                    }
                    else if (ShellUri.LooksLikeUri(sourcePath))
                    {
                        // Typed-in protocol URI (steam://rungameid/730, ms-settings:…, mailto:…)
                        shortcut.Type = DomainShortcutType.Link;
                        shortcut.TargetPath = sourcePath;
                        shortcut.DisplayName = sourcePath;
                    }
                    else
                    {
                        shortcut.Type = DomainShortcutType.Unknown;
                        shortcut.DisplayName = Path.GetFileNameWithoutExtension(sourcePath);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to resolve shortcut {SourcePath}", sourcePath);
            shortcut.Type = DomainShortcutType.Unknown;
            shortcut.DisplayName = Path.GetFileNameWithoutExtension(sourcePath);
        }

        return shortcut;
    }

    /// <summary>
    /// Strip a <c>shell:AppsFolder\</c> prefix from an AUMI pasted out of
    /// Explorer, leaving just <c>Publisher.App!AppId</c>.
    /// </summary>
    /// <summary>
    /// An AUMI is <c>PackageFamily!AppId</c> with no directory separators.
    /// A bare <c>Contains('!')</c> test misclassifies real paths such as
    /// <c>C:\Games!\tool</c> ('!' is legal in NTFS names) as Store apps,
    /// which then launch via <c>explorer shell:appsFolder\…</c> and fail.
    /// </summary>
    private static bool LooksLikeAumi(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (File.Exists(value) || Directory.Exists(value)) return false;

        var id = StripShellAppsPrefix(value);
        return id.Contains('!')
            && !Path.IsPathRooted(id)
            && id.IndexOfAny(new[] { '\\', '/' }) < 0;
    }

    private static string StripShellAppsPrefix(string value)
    {
        var id = value;
        if (id.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            id = id["shell:".Length..];
        if (id.StartsWith("appsFolder", StringComparison.OrdinalIgnoreCase))
            id = id["appsFolder".Length..].TrimStart('\\', '/');
        return id;
    }

    private DomainShortcut ResolveLink(DomainShortcut shortcut, string lnkPath)
    {
        try
        {
            var (target, args, workDir, iconLocation, _) = ShellLinkInterop.ReadShortcut(lnkPath);

            shortcut.Arguments = string.IsNullOrEmpty(args) ? null : args;
            shortcut.WorkingDirectory = string.IsNullOrEmpty(workDir) ? null : workDir;

            // Store the icon location from the .lnk metadata. Many installers
            // (Ollama, Claude, Codex) point the shortcut at a separate .ico
            // file (e.g. app.ico) rather than the .exe itself, so we must
            // honour that reference. Format: "C:\path\to\file.ico,0" where
            // ",0" is the icon index. The trailing index is stripped because
            // .ico files contain multiple icons and we just want the largest.
            if (!string.IsNullOrEmpty(iconLocation))
            {
                var commaIdx = iconLocation.LastIndexOf(',');
                shortcut.IconSourcePath = commaIdx > 0
                    ? iconLocation[..commaIdx]
                    : iconLocation;
            }

            if (string.IsNullOrEmpty(target))
            {
                // Some installers (e.g. Ollama) create desktop shortcuts whose
                // resolved target path is empty when read via Shell COM.
                // Categorize as a plain Link and keep the .lnk itself as the
                // launch target — Windows will resolve the shortcut at launch
                // time via UseShellExecute. This used to be miscategorised as
                // StoreApp, which caused GroupTasker to launch
                // `explorer.exe shell:appsFolder\` (empty AUMI) — opening the
                // user's Documents folder instead of the app.
                shortcut.Type = DomainShortcutType.Link;
                shortcut.TargetPath = lnkPath;
                shortcut.DisplayName = Path.GetFileNameWithoutExtension(lnkPath);
                return shortcut;
            }

            if (ShellUri.LooksLikeUri(target))
            {
                // URI-targeted .lnk (ms-settings:, steam:, shell:…). Path.GetFullPath
                // would garble the URI into a fake file path. Launch the .lnk itself
                // so Windows resolves the URI exactly as Explorer does.
                shortcut.Type = DomainShortcutType.Link;
                shortcut.TargetPath = lnkPath;
                shortcut.DisplayName = Path.GetFileNameWithoutExtension(lnkPath);
                return shortcut;
            }

            if (LooksLikeAumi(target))
            {
                // Store-app .lnk: GetPath returns the bare AUMI. Check before
                // GetFullPath turns it into a fake path under the process CWD,
                // and require AUMI shape so a real "C:\Games!\tool" target
                // is not misclassified.
                shortcut.Type = DomainShortcutType.StoreApp;
                shortcut.TargetPath = StripShellAppsPrefix(target);
                shortcut.DisplayName = Path.GetFileNameWithoutExtension(lnkPath);
                return shortcut;
            }

            // Relative targets resolve against the .lnk's folder, not the
            // (launch-dependent) process working directory.
            var expandedTarget = Environment.ExpandEnvironmentVariables(target);
            var resolvedPath = Path.IsPathRooted(expandedTarget)
                ? Path.GetFullPath(expandedTarget)
                : Path.GetFullPath(expandedTarget, Path.GetDirectoryName(lnkPath) ?? AppContext.BaseDirectory);
            shortcut.TargetPath = resolvedPath;

            if (resolvedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                shortcut.Type = DomainShortcutType.Application;
                shortcut.DisplayName = Path.GetFileNameWithoutExtension(resolvedPath);
            }
            else
            {
                shortcut.Type = DomainShortcutType.Link;
                shortcut.DisplayName = Path.GetFileNameWithoutExtension(lnkPath);
            }

            return shortcut;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to resolve .lnk {LinkPath}", lnkPath);
            shortcut.Type = DomainShortcutType.Unknown;
            shortcut.DisplayName = Path.GetFileNameWithoutExtension(lnkPath);
            return shortcut;
        }
    }

    public void Launch(DomainShortcut shortcut)
    {
        var target = shortcut.TargetPath ?? shortcut.SourcePath;
        _logger.Information("Launching shortcut {ShortcutName} ({ShortcutType}) from {Target}", shortcut.DisplayName, shortcut.Type, target);

        switch (shortcut.Type)
        {
            case DomainShortcutType.Application:
            case DomainShortcutType.Link:
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };

                // When the target is the .lnk itself (empty/URI target case in
                // ResolveLink), Windows applies the link's stored arguments —
                // forwarding shortcut.Arguments would apply them twice.
                var launchingLinkItself =
                    target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(target, shortcut.SourcePath, StringComparison.OrdinalIgnoreCase);
                psi.Arguments = launchingLinkItself ? "" : shortcut.Arguments ?? "";

                // Only pass a working directory that exists. The fallback
                // Path.GetDirectoryName(target) turns a protocol URI target
                // (steam://rungameid/730) into the bogus "steam:\rungameid".
                var workDir = shortcut.WorkingDirectory;
                if (string.IsNullOrEmpty(workDir))
                {
                    var dir = target is null ? null : Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) workDir = dir;
                }
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                    psi.WorkingDirectory = workDir;

                using var _ = Process.Start(psi);
                break;
            }

            case DomainShortcutType.Folder:
                using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true })) { }
                break;

            case DomainShortcutType.StoreApp:
                using (Process.Start(new ProcessStartInfo("explorer.exe", $"shell:appsFolder\\{target}") { UseShellExecute = true })) { }
                break;

            case DomainShortcutType.LiveApplication:
                LaunchLiveApplication(shortcut);
                break;

            default:
                using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { }
                break;
        }
    }

    /// <summary>
    /// Launch a LiveApplication shortcut. Tries AUMI first (most reliable),
    /// then falls back to resolving the current .exe and starting it.
    /// </summary>
    private void LaunchLiveApplication(DomainShortcut shortcut)
    {
        var source = shortcut.SourcePath ?? "";
        var aumi = shortcut.TargetPath ?? source;

        // 1) If we have a valid AUMI (contains "!"), try to activate by AUMI
        if (aumi.Contains('!') && _activator.ActivateByAumi(aumi)) return;

        // 2) Try to resolve the current .exe path
        var resolved = _liveResolver.Resolve(source);
        if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
        {
            Process.Start(new ProcessStartInfo(resolved)
            {
                UseShellExecute = true
            });
            return;
        }

        // 3) Last-ditch: shell-execute the source string
        Process.Start(new ProcessStartInfo(source) { UseShellExecute = true });
    }

    /// <summary>
    /// Build a <see cref="DomainShortcutType.LiveApplication"/> from a discovered
    /// app (pinned taskbar item or running window). Stores the AUMI when known,
    /// the process name as a fallback.
    /// </summary>
    public static DomainShortcut FromDiscoveredApp(DiscoveredApp app)
    {
        var launchKey = app.Aumi ?? app.ProcessName ?? app.ExecutablePath ?? app.DisplayName;
        return new DomainShortcut
        {
            SourcePath = launchKey,
            TargetPath = app.Aumi,
            Type = DomainShortcutType.LiveApplication,
            DisplayName = app.DisplayName,
            IconPath = app.ExecutablePath
        };
    }

    public string CreateGroupLauncherLink(DomainGroup group, string iconPath)
    {
        Directory.CreateDirectory(_paths.ShortcutFolder);
        // Include the group Id: names that differ only by invalid characters
        // (e.g. "A:B" vs "AB") sanitize identically and would otherwise
        // overwrite each other's pinned .lnk.
        var linkPath = Path.Combine(_paths.ShortcutFolder, $"{FileNameSanitizer.Sanitize(group.Name)}.{group.Id:N}.lnk");

        // If the user set a custom icon, use it instead of the auto-generated composite.
        var effectiveIcon = !string.IsNullOrEmpty(group.CustomIconPath) && File.Exists(group.CustomIconPath)
            ? group.CustomIconPath
            : iconPath;

        ShellLinkInterop.CreateShortcut(
            targetPath: _exePath,
            appUserModelId: $"grouptasker.local.group.{group.Id:N}",
            description: $"GroupTasker — {group.Name}",
            workingDirectory: Path.GetDirectoryName(_exePath) ?? "",
            iconLocation: effectiveIcon,
            savePath: linkPath,
            // Pass the stable group Id, not the name: renaming a group (or
            // two groups sharing a name) previously broke/duplicated its
            // pin, because the receiver looked the group up by name.
            // Receivers fall back to name lookup for legacy pins.
            arguments: $"\"{group.Id:N}\"");

        return linkPath;
    }

    /// <summary>
    /// Try Windows' "Pin to taskbar" verb. Removed in Win10/11 in many SKUs, so callers must
    /// handle the <c>false</c> path gracefully (the .lnk is still on disk, just not pinned).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Shell.Application coclass is activated from the COM registry by ProgID at runtime, not trimmer-visible managed code.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members are resolved by the COM runtime, not reflection over trimmed managed assemblies.")]
    public bool PinToTaskbar(DomainGroup group, string launcherPath)
    {
        object? shellApp = null, folder = null, items = null, item = null, verbs = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return false;

            shellApp = Activator.CreateInstance(shellType);
            if (shellApp is null) return false;

            // Late-binding via Type.InvokeMember keeps us off the DLR (more AOT-friendly than dynamic).
            folder = shellType.InvokeMember("NameSpace",
                System.Reflection.BindingFlags.InvokeMethod, null, shellApp,
                new object[] { Path.GetDirectoryName(launcherPath)! });
            if (folder is null) return false;

            items = folder.GetType().InvokeMember("Items",
                System.Reflection.BindingFlags.InvokeMethod, null, folder, null);
            if (items is null) return false;

            item = items.GetType().InvokeMember("Item",
                System.Reflection.BindingFlags.InvokeMethod, null, items,
                new object[] { Path.GetFileName(launcherPath) });
            if (item is null) return false;

            verbs = item.GetType().InvokeMember("Verbs",
                System.Reflection.BindingFlags.InvokeMethod, null, item, null);
            if (verbs is null) return false;

            var count = (int)verbs.GetType().InvokeMember("Count",
                System.Reflection.BindingFlags.GetProperty, null, verbs, null)!;

            for (int i = 0; i < count; i++)
            {
                object? verb = null;
                try
                {
                    verb = verbs.GetType().InvokeMember("Item",
                        System.Reflection.BindingFlags.InvokeMethod, null, verbs, new object[] { i });
                    if (verb is null) continue;

                    var name = (string?)verb.GetType().InvokeMember("Name",
                        System.Reflection.BindingFlags.GetProperty, null, verb, null);
                    if (name is null) continue;

                    if (name.Replace("&", "").Contains("pin to taskbar", StringComparison.OrdinalIgnoreCase))
                    {
                        verb.GetType().InvokeMember("DoIt",
                            System.Reflection.BindingFlags.InvokeMethod, null, verb, null);
                        return true;
                    }
                }
                finally
                {
                    ComRelease.Release(verb);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Taskbar pinning failed for {LauncherPath}", launcherPath);
            // Taskbar pinning not available or failed — caller decides what to tell the user.
        }
        finally
        {
            // Release the whole automation graph in reverse order. (The old
            // GC.Collect + WaitForPendingFinalizers here paused the process
            // on every pin attempt and still left RCWs to finalize later.)
            ComRelease.Release(verbs);
            ComRelease.Release(item);
            ComRelease.Release(items);
            ComRelease.Release(folder);
            ComRelease.Release(shellApp);
        }

        return false;
    }
}
