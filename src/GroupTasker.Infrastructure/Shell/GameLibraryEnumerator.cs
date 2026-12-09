using System.Text.Json;
using System.Text.RegularExpressions;
using GroupTasker.Domain.Interfaces;
using Microsoft.Win32;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Discovers installed games from all major launchers and stores:
/// <list type="bullet">
/// <item><b>Start Menu scan</b> (generic, covers the long tail): every launcher —
/// EA app, Ubisoft Connect, Rockstar Games Launcher, Battle.net, Riot, Amazon
/// Games, itch.io, … — registers its installed games and its own launcher as
/// Start Menu shortcuts. Those .lnk files carry the correct launch arguments /
/// protocol URL, so they are kept as the launch target.</item>
/// <item><b>Steam</b>: parses <c>libraryfolders.vdf</c> for every library and
/// finds each game's exe under <c>steamapps\common</c> (Steam Start Menu
/// shortcuts are skipped here because this scan is more complete).</item>
/// <item><b>Epic</b>: parses the launcher's <c>Manifests\*.item</c> JSON
/// (Epic shortcuts are disabled by default, so the Start Menu scan misses them).</item>
/// <item><b>GOG</b>: reads the <c>GOG.com\Games</c> registry install records.</item>
/// </list>
/// Never throws — every source is defensive and returns what it can.
/// </summary>
public sealed class GameLibraryEnumerator : IGameLibraryEnumerator
{
    // Start Menu folder segments that identify a game shortcut. A segment matches
    // when it equals the marker or starts with "marker " (so "ea" matches
    // "EA app" but not "EaseUS").
    private static readonly string[] GameFolderMarkers =
    [
        "epic", "electronic arts", "ea games", "ea sports", "ea",
        "ubisoft", "ubisoft connect", "uplay", "rockstar", "rockstar games",
        "battle.net", "blizzard", "blizzard entertainment", "activision",
        "riot games", "riot", "amazon games", "amazon", "gog", "gog galaxy",
        "gog.com", "itch", "itch.io", "bethesda", "2k games", "2k", "sega",
        "xbox games", "xbox", "paradox", "paradox interactive", "capcom",
        "square enix", "bandai namco", "games"
    ];

    // Folders whose shortcuts are intentionally skipped in the Start Menu scan:
    // Steam and Epic get a dedicated, more complete library scan instead.
    private static readonly string[] SkippedStartMenuFolders = ["steam", "epic games"];

    // .lnk files (in any folder) that ARE the launcher itself — these are always
    // included, so users can add the launchers to groups too.
    private static readonly string[] LauncherLnkNames =
    [
        "steam", "epic games launcher", "ea app", "ea", "origin", "ubisoft connect",
        "uplay", "rockstar games launcher", "battle.net", "gog galaxy",
        "amazon games", "itch", "itch.io", "riot client", "riot games launcher",
        "xbox", "minecraft launcher"
    ];

    // Launcher helper shortcuts that live in game folders but are not games
    // or launchers (updaters, error reporters, uninstallers).
    private static readonly string[] NonGameLnkNames =
    [
        "uninstall", "uninstaller", "updater", "error reporter", "app recovery",
        "repair", "check for updates", "reinstall", "remove"
    ];

    // Start Menu .lnk targets under these paths are treated as games even when
    // the shortcut sits outside a recognisable launcher folder.
    private static readonly string[] TargetPathMarkers =
    [
        "steamapps", "epic games", "ea games", "electronic arts", "ubisoft",
        "rockstar games", "battle.net", "riot games", "gog games", "amazon games"
    ];

    // URL protocols used by game launchers (steam://, com.epicgames.launcher://, …).
    private static readonly string[] GameProtocols =
    [
        "steam://", "com.epicgames.launcher://", "uplay://", "ubisoftconnect://",
        "battle.net://", "ealink://", "link2ea://", "origin2://",
        "rockstarlauncher://", "com.riotgames://"
    ];

    // Exes that are launchers, not games. When a shortcut resolves to one of
    // these the game identity lives in the shortcut (its arguments / URL), so
    // the shortcut is kept as the launch target and deduped by its own path.
    private static readonly HashSet<string> LauncherExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "epicgameslauncher.exe", "eadesktop.exe", "ealauncher.exe",
        "origin.exe", "upc.exe", "ubisoftconnect.exe", "rockstargameslauncher.exe",
        "launcher.exe", "battle.net.exe", "battle.net launcher.exe",
        "goggalaxy.exe", "galaxyclient.exe", "amazongames.exe", "riotclient.exe",
        "riotclientservices.exe"
    };

    private static readonly string[] JunkExeNames =
    [
        "unins", "crashhandler", "crashreporter", "crashreport", "redist",
        "dxsetup", "dotnet", "report", "cefprocess", "vconsole", "console"
    ];

    private static readonly string[] JunkDirPrefixes =
    [
        "redist", "_commonredist", "directx", "dotnet", "vcredist", "crashhandler"
    ];

    public IReadOnlyList<DiscoveredApp> Enumerate()
    {
        var results = new List<DiscoveredApp>();
        try { results.AddRange(EnumerateStartMenuGames()); } catch { /* never throw */ }
        try { results.AddRange(EnumerateDesktopShortcuts()); } catch { /* never throw */ }
        try { results.AddRange(EnumerateSteamGames()); } catch { /* never throw */ }
        try { results.AddRange(EnumerateEpicGames()); } catch { /* never throw */ }
        try { results.AddRange(EnumerateGogGames()); } catch { /* never throw */ }
        return results;
    }

    /// <summary>True when the exe is a game launcher rather than a game itself.</summary>
    public static bool IsLauncherExe(string exePath)
    {
        var name = Path.GetFileName(exePath);
        return !string.IsNullOrEmpty(name) && LauncherExes.Contains(name);
    }

    /// <summary>True when the display name is a known launcher (Steam, EA app, …).</summary>
    public static bool IsLauncherName(string? name) =>
        !string.IsNullOrEmpty(name) &&
        LauncherLnkNames.Any(l => name.Equals(l, StringComparison.OrdinalIgnoreCase));

    // ── Start Menu scan ──────────────────────────────────────────────

    private static IEnumerable<DiscoveredApp> EnumerateStartMenuGames()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
        }
        .Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

        foreach (var root in roots)
        {
            foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var entry = TryBuildStartMenuEntry(root, lnk);
                if (entry is not null) yield return entry;
            }
        }
    }

    private static DiscoveredApp? TryBuildStartMenuEntry(string root, string lnk)
    {
        string name;
        string[] segments;
        try
        {
            name = Path.GetFileNameWithoutExtension(lnk);
            var relDir = Path.GetDirectoryName(Path.GetRelativePath(root, lnk)) ?? "";
            segments = relDir.Split(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return null;
        }

        var isLauncher = LauncherLnkNames.Any(l => name.Equals(l, StringComparison.OrdinalIgnoreCase));
        var inSkippedFolder = segments.Any(s =>
            SkippedStartMenuFolders.Any(f => s.Equals(f, StringComparison.OrdinalIgnoreCase)));
        if (inSkippedFolder && !isLauncher) return null;

        // Drop launcher helper shortcuts (updaters, error reporters, …) that
        // live inside game folders but are not games.
        if (!isLauncher && NonGameLnkNames.Any(j =>
            name.Contains(j, StringComparison.OrdinalIgnoreCase))) return null;

        var inGameFolder = segments.Any(s => GameFolderMarkers.Any(m =>
            s.Equals(m, StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase)));

        string? exe = null;
        string? url = null;
        if (!isLauncher)
        {
            string target;
            try
            {
                (target, _, _, _, _) = ShellLinkInterop.ReadShortcut(lnk);
            }
            catch
            {
                target = "";
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                try
                {
                    var full = ResolveTargetPath(target, lnk);
                    if (File.Exists(full)) exe = full;
                }
                catch { /* unreadable target — keep exe null */ }
            }
            else
            {
                url = ShellLinkInterop.TryReadTargetUrl(lnk);
            }

            if (!inGameFolder)
            {
                var exeIsGame = exe is not null &&
                    TargetPathMarkers.Any(m => exe.Contains(m, StringComparison.OrdinalIgnoreCase));
                var urlIsGame = url is not null &&
                    GameProtocols.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (!exeIsGame && !urlIsGame) return null;
            }
        }

        return new DiscoveredApp
        {
            DisplayName = name,
            ProcessName = exe is null ? null : Path.GetFileNameWithoutExtension(exe),
            ExecutablePath = exe,
            LnkPath = lnk,
            TargetUrl = url,
            Source = DiscoveredAppSource.GameLibrary
        };
    }

    // ── Desktop scan ────────────────────────────────────────────────

    private static IEnumerable<DiscoveredApp> EnumerateDesktopShortcuts()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            // On OneDrive-redirected systems the physical Desktop folder can
            // still hold shortcuts; scan it too (Distinct() dedups overlaps).
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop")
        }
        .Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

        foreach (var root in roots)
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".lnk" or ".url")) continue;

                var entry = TryBuildDesktopEntry(file);
                if (entry is not null) yield return entry;
            }
        }
    }

    /// <summary>
    /// Classify a desktop shortcut as a game / launcher. The desktop has no
    /// folder structure, so we rely on the shortcut's name (known launchers),
    /// the resolved target path (installed under a launcher folder), or a
    /// launcher protocol URL.
    /// </summary>
    private static DiscoveredApp? TryBuildDesktopEntry(string path)
    {
        string name;
        try
        {
            name = Path.GetFileNameWithoutExtension(path);
        }
        catch
        {
            return null;
        }

        var isLauncher = LauncherLnkNames.Any(l => name.Equals(l, StringComparison.OrdinalIgnoreCase));

        string? exe = null;
        string? url = null;

        if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string target;
            try
            {
                (target, _, _, _, _) = ShellLinkInterop.ReadShortcut(path);
            }
            catch
            {
                target = "";
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                try
                {
                    var full = ResolveTargetPath(target, path);
                    if (File.Exists(full)) exe = full;
                }
                catch { /* unreadable target — keep exe null */ }
            }
            else
            {
                url = ShellLinkInterop.TryReadTargetUrl(path);
            }
        }
        else
        {
            // .url: read the URL= line from the INI text
            try
            {
                foreach (var rawLine in File.ReadLines(path))
                {
                    var line = rawLine.Trim();
                    var sep = line.IndexOf('=');
                    if (sep <= 0) continue;
                    if (line[..sep].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase))
                    {
                        url = line[(sep + 1)..].Trim();
                        break;
                    }
                }
            }
            catch { /* unreadable .url */ }
        }

        var exeIsGame = exe is not null &&
            TargetPathMarkers.Any(m => exe.Contains(m, StringComparison.OrdinalIgnoreCase));
        var urlIsGame = url is not null &&
            GameProtocols.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        if (!isLauncher && !exeIsGame && !urlIsGame) return null;

        return new DiscoveredApp
        {
            DisplayName = name,
            ProcessName = exe is null ? null : Path.GetFileNameWithoutExtension(exe),
            ExecutablePath = exe,
            LnkPath = path,
            TargetUrl = url,
            Source = DiscoveredAppSource.GameLibrary
        };
    }

    /// <summary>Resolve a .lnk target: relative paths are relative to the
    /// .lnk's folder (Windows semantics), not the process CWD.</summary>
    private static string ResolveTargetPath(string target, string lnkPath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(target);
        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(expanded, Path.GetDirectoryName(lnkPath) ?? AppContext.BaseDirectory);
    }

    /// <summary>First token of a command string, quote-aware:
    /// <c>"C:\my game\game.exe" -arg</c> -> <c>C:\my game\game.exe</c>.</summary>
    private static string FirstCommandToken(string command)
    {
        var s = command.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : s.Trim('"');
        }
        var ws = s.IndexOfAny(new[] { ' ', '\t' });
        return ws >= 0 ? s[..ws] : s;
    }

    // ── Steam ───────────────────────────────────────────────────────

    /// <summary>Steam install roots from the registry (HKCU SteamPath is the
    /// canonical location for per-user installs, e.g. D:\Steam).</summary>
    private static IEnumerable<string> GetSteamRootsFromRegistry()
    {
        var roots = new List<string>();
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (hkcu?.GetValue("SteamPath") is string p && !string.IsNullOrWhiteSpace(p))
                roots.Add(p);
        }
        catch { /* registry unavailable - Program Files probes still apply */ }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(@"Software\WOW6432Node\Valve\Steam");
            if (hklm?.GetValue("InstallPath") is string p && !string.IsNullOrWhiteSpace(p))
                roots.Add(p);
        }
        catch { /* ignore */ }

        return roots;
    }

    private static IEnumerable<DiscoveredApp> EnumerateSteamGames()
    {
        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Registry SteamPath is canonical (Steam can live on D:\Steam etc.);
        // the Program Files probes below miss custom installs entirely.
        var roots = new List<string>();
        foreach (var steamRoot in GetSteamRootsFromRegistry())
            roots.Add(Path.Combine(steamRoot, "steamapps"));
        roots.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps"));
        roots.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "steamapps"));
        string[] steamSteamapps = roots.ToArray();

        foreach (var root in steamSteamapps)
        {
            if (!Directory.Exists(root)) continue;
            libraryRoots.Add(root);

            // libraryfolders.vdf lists every extra library location (D:\Games, …)
            var vdfPath = Path.Combine(root, "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;

            try
            {
                foreach (Match m in Regex.Matches(
                    File.ReadAllText(vdfPath), "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    var lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    var candidate = Path.Combine(lib, "steamapps");
                    if (Directory.Exists(candidate)) libraryRoots.Add(candidate);
                }
            }
            catch { /* unreadable vdf — keep default roots */ }
        }

        // appmanifest_<id>.acf maps "installdir" (common\<folder>) to "name".
        // The appid is kept too, so the entry can be tagged with
        // steam://rungameid/<id> and merge with desktop .url / AppsFolder copies.
        var namesByInstallDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var appIdByInstallDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in libraryRoots)
        {
            try
            {
                foreach (var acf in Directory.EnumerateFiles(root, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(acf);
                        var n = Regex.Match(text, "\"name\"\\s+\"([^\"]*)\"").Groups[1].Value;
                        var d = Regex.Match(text, "\"installdir\"\\s+\"([^\"]*)\"").Groups[1].Value;
                        var id = Path.GetFileNameWithoutExtension(acf)["appmanifest_".Length..];
                        if (!string.IsNullOrEmpty(d))
                        {
                            namesByInstallDir[d] = n;
                            appIdByInstallDir[d] = id;
                        }
                    }
                    catch { /* one unreadable manifest must not drop the rest */ }
                }
            }
            catch { /* skip library */ }
        }

        foreach (var root in libraryRoots)
        {
            var common = Path.Combine(root, "common");
            if (!Directory.Exists(common)) continue;

            foreach (var gameDir in Directory.EnumerateDirectories(common))
            {
                var folderName = Path.GetFileName(gameDir);
                if (folderName.Equals("Steamworks Shared", StringComparison.OrdinalIgnoreCase))
                    continue;

                var exe = FindGameExe(gameDir);
                if (exe is null) continue;

                var displayName = namesByInstallDir.TryGetValue(folderName, out var n) &&
                                  !string.IsNullOrWhiteSpace(n)
                    ? n
                    : folderName;

                var targetUrl = appIdByInstallDir.TryGetValue(folderName, out var appId)
                    ? $"steam://rungameid/{appId}"
                    : null;

                yield return new DiscoveredApp
                {
                    DisplayName = displayName,
                    ProcessName = Path.GetFileNameWithoutExtension(exe),
                    ExecutablePath = exe,
                    TargetUrl = targetUrl,
                    Source = DiscoveredAppSource.GameLibrary
                };
            }
        }
    }

    /// <summary>
    /// Pick the game's main executable inside its install folder. Recursively
    /// lists *.exe, drops launcher/redistributable junk, and keeps the largest
    /// remaining file — the main game binary is almost always the biggest.
    /// </summary>
    private static string? FindGameExe(string gameDir)
    {
        try
        {
            string? best = null;
            long bestSize = -1;

            // IgnoreInaccessible: one locked subfolder must not abort the
            // whole scan (and discard an already-found best candidate).
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true
            };
            foreach (var exe in Directory.EnumerateFiles(gameDir, "*.exe", enumOptions))
            {
                var rel = Path.GetRelativePath(gameDir, exe);
                if (JunkDirPrefixes.Any(d =>
                    rel.StartsWith(d, StringComparison.OrdinalIgnoreCase))) continue;

                var name = Path.GetFileNameWithoutExtension(exe);
                if (JunkExeNames.Any(j => name.Contains(j, StringComparison.OrdinalIgnoreCase))) continue;

                long size;
                try { size = new FileInfo(exe).Length; } catch { size = 0; }
                if (size > bestSize)
                {
                    bestSize = size;
                    best = exe;
                }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    // ── Epic ────────────────────────────────────────────────────────

    private static IEnumerable<DiscoveredApp> EnumerateEpicGames()
    {
        var manifestsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        if (!Directory.Exists(manifestsDir)) yield break;

        foreach (var item in Directory.EnumerateFiles(manifestsDir, "*.item"))
        {
            EpicManifest? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize(File.ReadAllText(item), EpicManifestJsonContext.Default.EpicManifest);
            }
            catch
            {
                manifest = null;
            }

            if (manifest is null) continue;
            if (string.IsNullOrWhiteSpace(manifest.InstallLocation) ||
                string.IsNullOrWhiteSpace(manifest.LaunchExecutable) ||
                string.IsNullOrWhiteSpace(manifest.DisplayName)) continue;

            string exe;
            try
            {
                // LaunchExecutable can be a command string ("...\game.exe" -arg).
                var launchExe = FirstCommandToken(manifest.LaunchExecutable);
                exe = Path.IsPathRooted(launchExe)
                    ? launchExe
                    : Path.GetFullPath(Path.Combine(manifest.InstallLocation, launchExe));
            }
            catch
            {
                continue;
            }
            if (!File.Exists(exe)) continue;

            yield return new DiscoveredApp
            {
                DisplayName = manifest.DisplayName,
                ProcessName = Path.GetFileNameWithoutExtension(exe),
                ExecutablePath = exe,
                Source = DiscoveredAppSource.GameLibrary
            };
        }
    }



    // ── GOG ─────────────────────────────────────────────────────────

    private static IEnumerable<DiscoveredApp> EnumerateGogGames()
    {
        foreach (var baseKey in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games", @"SOFTWARE\GOG.com\Games" })
        {
            using var games = Registry.LocalMachine.OpenSubKey(baseKey);
            if (games is null) continue;

            foreach (var gameId in games.GetSubKeyNames())
            {
                // Per-game isolation: one throwing registry read must not
                // abort every subsequent GOG game.
                DiscoveredApp? app = null;
                try
                {
                    using var game = games.OpenSubKey(gameId);
                    if (game is null) continue;

                    var name = game.GetValue("gamename") as string;
                    var install = game.GetValue("path") as string;
                    var exe = game.GetValue("exe") as string ?? game.GetValue("launchCommand") as string;
                    if (string.IsNullOrWhiteSpace(install) || string.IsNullOrWhiteSpace(exe)) continue;

                    // launchCommand may be `"C:\game.exe" -arg`: Trim('"')
                    // left `C:\game.exe" -arg`, which never exists on disk.
                    exe = FirstCommandToken(exe);
                    var full = Path.IsPathRooted(exe)
                        ? exe
                        : Path.GetFullPath(Path.Combine(install, exe));
                    if (!File.Exists(full)) continue;

                    app = new DiscoveredApp
                    {
                        DisplayName = string.IsNullOrWhiteSpace(name)
                            ? Path.GetFileNameWithoutExtension(full)
                            : name,
                        ProcessName = Path.GetFileNameWithoutExtension(full),
                        ExecutablePath = full,
                        Source = DiscoveredAppSource.GameLibrary
                    };
                }
                catch
                {
                    continue;
                }

                if (app is not null) yield return app;
            }
        }
    }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(EpicManifest))]
internal partial class EpicManifestJsonContext : System.Text.Json.Serialization.JsonSerializerContext;

internal sealed class EpicManifest
{
    public string? DisplayName { get; set; }
    public string? InstallLocation { get; set; }
    public string? LaunchExecutable { get; set; }
}