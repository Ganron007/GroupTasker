using System.Diagnostics.CodeAnalysis;
using System.Collections.Concurrent;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;

namespace GroupTasker.Infrastructure.IconExtraction;

/// <summary>
/// Extracts icons from executables, shortcuts, folders, and Windows Store apps.
/// Thread-safe — the package-folder cache uses <see cref="ConcurrentDictionary{TKey,TValue}"/>
/// so concurrent calls during a bulk rebuild don't race.
/// </summary>
public sealed class IconExtractor
{
    private readonly ConcurrentDictionary<string, string> _packageDirCache = new();

    public Bitmap ExtractIcon(string sourcePath) => ExtractIcon(sourcePath, depth: 0);

    private Bitmap ExtractIcon(string sourcePath, int depth)
    {
        // A .lnk whose IconLocation points at itself (or a cycle of .lnks)
        // would otherwise recurse here until an uncatchable
        // StackOverflowException kills the tray process.
        if (depth > 4) return SafeExtract(sourcePath);

        try
        {
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();

            return ext switch
            {
                ".lnk" => ExtractFromLink(sourcePath, depth),
                ".exe" => ExtractFromExe(sourcePath),
                ".ico" => ExtractFromIco(sourcePath),
                ".url" => ExtractFromUrl(sourcePath),
                _ when IsStoreApp(sourcePath) => ExtractFromStoreApp(sourcePath),
                _ when Directory.Exists(sourcePath) => ExtractFromFolder(sourcePath),
                _ => ExtractFromExe(sourcePath)
            };
        }
        catch
        {
            return SafeExtract(sourcePath);
        }
    }

    private static Bitmap ExtractFromIco(string filePath)
    {
        try
        {
            // .ico files contain multiple icons; Icon.ExtractAssociatedIcon
            // returns the largest one. This is what Windows itself uses
            // when rendering the .ico for the Start Menu / taskbar.
            using var icon = Icon.ExtractAssociatedIcon(filePath);
            return icon?.ToBitmap() ?? SafeExtract(filePath);
        }
        catch
        {
            return SafeExtract(filePath);
        }
    }

    private Bitmap ExtractFromLink(string filePath, int depth = 0)
    {
        try
        {
            // Use typed IShellLinkW via ShellLinkInterop rather than late-bound WScript.Shell.
            var (target, _, _, iconLocation, _) = Shell.ShellLinkInterop.ReadShortcut(filePath);

            // If the .lnk has a custom icon location (.ico file or .exe with
            // a specific index), honour it. This is how installers like
            // Ollama, Claude, and Codex get their colourful icons.
            if (!string.IsNullOrEmpty(iconLocation))
            {
                var commaIdx = iconLocation.LastIndexOf(',');
                var iconPath = commaIdx > 0 ? iconLocation[..commaIdx] : iconLocation;
                if (File.Exists(iconPath))
                {
                    return ExtractIcon(iconPath, depth + 1);
                }
            }

            if (!string.IsNullOrEmpty(target))
            {
                var expandedTarget = Environment.ExpandEnvironmentVariables(target);
                var resolvedTarget = Path.IsPathRooted(expandedTarget)
                    ? Path.GetFullPath(expandedTarget)
                    : Path.GetFullPath(expandedTarget, Path.GetDirectoryName(filePath) ?? AppContext.BaseDirectory);
                if (File.Exists(resolvedTarget))
                {
                    using var icon = Icon.ExtractAssociatedIcon(resolvedTarget);
                    if (icon is not null) return icon.ToBitmap();
                }
            }

            return ExtractFromStoreApp(filePath);
        }
        catch
        {
            return SafeExtract(filePath);
        }
    }

    private static Bitmap ExtractFromExe(string filePath)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(Path.GetFullPath(filePath));
            return icon?.ToBitmap() ?? SafeExtract(filePath);
        }
        catch
        {
            return SafeExtract(filePath);
        }
    }

    /// <summary>
    /// Icon for a .url internet shortcut (steam://rungameid/…, epicgames://…).
    /// The .url INI format can carry <c>IconFile=</c>/<c>IconIndex=</c> entries —
    /// launchers often point them at the game's own .exe — so honour those first,
    /// then fall back to the shell's associated icon for the protocol.
    /// </summary>
    private static Bitmap ExtractFromUrl(string filePath)
    {
        try
        {
            foreach (var rawLine in File.ReadLines(filePath))
            {
                var line = rawLine.Trim();
                var sep = line.IndexOf('=');
                if (sep <= 0) continue;
                var key = line[..sep].Trim();
                if (!key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)) continue;

                var value = line[(sep + 1)..].Trim().Trim('"');
                if (File.Exists(value))
                {
                    using var icon = Icon.ExtractAssociatedIcon(value);
                    if (icon is not null) return icon.ToBitmap();
                }
            }

            using var associated = Icon.ExtractAssociatedIcon(filePath);
            return associated?.ToBitmap() ?? SafeExtract(filePath);
        }
        catch
        {
            return SafeExtract(filePath);
        }
    }

    private static Bitmap ExtractFromFolder(string folderPath)
    {
        var flags = SHGFI_ICON | SHGFI_LARGEICON;
        var shfi = new SHFILEINFO();
        var res = SHGetFileInfo(folderPath, FILE_ATTRIBUTE_DIRECTORY, out shfi,
            (uint)Marshal.SizeOf<SHFILEINFO>(), flags);

        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return SafeExtract(folderPath);

        try
        {
            using var icon = (Icon)Icon.FromHandle(shfi.hIcon).Clone();
            return icon.ToBitmap();
        }
        finally
        {
            DestroyIcon(shfi.hIcon);
        }
    }

    public Bitmap ExtractFromStoreApp(string appId)
    {
        try
        {
            var name = appId.Contains('!') ? appId : ResolveStoreLinkTarget(appId);
            var subAppName = name.Split('!')[0];
            var appPath = FindPackageFolder(subAppName);

            if (string.IsNullOrEmpty(appPath) || !File.Exists(Path.Combine(appPath, "AppxManifest.xml")))
                return SafeExtract(appId);

            var manifest = LoadManifestSafe(Path.Combine(appPath, "AppxManifest.xml"));

            var nsmgr = new XmlNamespaceManager(new NameTable());
            nsmgr.AddNamespace("sm", "http://schemas.microsoft.com/appx/manifest/foundation/windows10");

            var logoNode = manifest.SelectSingleNode("/sm:Package/sm:Properties/sm:Logo", nsmgr);
            if (logoNode is null) return SafeExtract(appId);

            var logoRelPath = logoNode.InnerText.Replace('\\', Path.DirectorySeparatorChar);
            var logoDir = Path.GetDirectoryName(logoRelPath) ?? "";
            var logoDirFull = Path.GetFullPath(Path.Combine(appPath, logoDir));

            if (!Directory.Exists(logoDirFull)) return SafeExtract(appId);

            var dir = new DirectoryInfo(logoDirFull);
            var files = FindLogoFiles(dir, "StoreLogo") ?? FindLogoFiles(dir, "scale-200");

            if (files is { Length: > 0 })
            {
                var logoPath = files[^1].FullName;
                using var ms = new MemoryStream(File.ReadAllBytes(logoPath));
                using var srcBitmap = new Bitmap(ms);
                return IconFactory.ResizeImage(srcBitmap, 64, 64);
            }

            return SafeExtract(appId);
        }
        catch
        {
            return SafeExtract(appId);
        }
    }

    public string GetStoreAppName(string appId)
    {
        try
        {
            var subAppName = appId.Split('!')[0];
            var appPath = FindPackageFolder(subAppName);

            if (string.IsNullOrEmpty(appPath)) return subAppName;

            var manifest = LoadManifestSafe(Path.Combine(appPath, "AppxManifest.xml"));

            var nsmgr = new XmlNamespaceManager(new NameTable());
            nsmgr.AddNamespace("sm", "http://schemas.microsoft.com/appx/manifest/foundation/windows10");
            nsmgr.AddNamespace("uap", "http://schemas.microsoft.com/appx/manifest/uap/windows10");

            var node = manifest.SelectSingleNode(
                "/sm:Package/sm:Applications/sm:Application/uap:VisualElements", nsmgr);
            var visual = node?.Attributes?["DisplayName"]?.InnerText;
            if (!string.IsNullOrEmpty(visual)) return visual;

            var propsNode = manifest.SelectSingleNode("/sm:Package/sm:Properties/sm:DisplayName", nsmgr);
            return propsNode?.InnerText ?? subAppName;
        }
        catch
        {
            return appId;
        }
    }

    private static XmlDocument LoadManifestSafe(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
        using var reader = XmlReader.Create(path, settings);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(reader);
        return doc;
    }

    private static Bitmap SafeExtract(string _)
    {
        try { return SystemIcons.Application.ToBitmap(); }
        catch { return new Bitmap(64, 64); }
    }

    private string FindPackageFolder(string subAppName)
    {
        // Don't cache failures or stale paths for the process lifetime:
        // a transient permissions error (or an app update deleting the old
        // package folder) previously poisoned the cache permanently in the
        // long-lived tray process.
        if (_packageDirCache.TryGetValue(subAppName, out var cached) && Directory.Exists(cached))
            return cached;

        var computed = ComputePackageFolder(subAppName);
        if (!string.IsNullOrEmpty(computed))
            _packageDirCache[subAppName] = computed;
        return computed;
    }

    private static string ComputePackageFolder(string key)
    {
        try
        {
            var winApps = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");

            if (!Directory.Exists(winApps)) return "";

            var dir = new DirectoryInfo(winApps);
            // Highest parsed version wins: FirstOrDefault over coexisting
            // versions (mid-update) picked an arbitrary one, possibly the
            // soon-to-be-deleted old folder.
            var match = dir.GetDirectories($"{key}_*", SearchOption.TopDirectoryOnly)
                .OrderByDescending(d => ParsePackageVersion(d.Name, key))
                .FirstOrDefault();

            return match?.FullName ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Parse "{key}_{Version}_..." folder names; unparseable sorts lowest.</summary>
    private static Version ParsePackageVersion(string folderName, string key)
    {
        var rest = folderName.Length > key.Length ? folderName[(key.Length + 1)..] : folderName;
        var token = rest.Split('_')[0];
        return Version.TryParse(token, out var v) ? v : new Version(0, 0);
    }

    private static FileInfo[]? FindLogoFiles(DirectoryInfo dir, string pattern)
    {
        try
        {
            var files = dir.GetFiles($"*{pattern}*.*", SearchOption.AllDirectories);
            return files.Length > 0 ? files : null;
        }
        catch { return null; }
    }

    private static bool IsStoreApp(string path) =>
        path.Contains('!', StringComparison.Ordinal) ||
        path.StartsWith("shell:appsFolder", StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolve a store app .lnk to its AppUserModelId-style path via late-bound Shell.Application.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Shell.Application coclass is activated from the COM registry by ProgID at runtime.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    private static string ResolveStoreLinkTarget(string lnkPath)
    {
        object? shellApp = null, folder = null, items = null, item = null, link = null, targetObj = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return lnkPath;

            shellApp = Activator.CreateInstance(shellType);
            if (shellApp is null) return lnkPath;

            var fullPath = Path.GetFullPath(lnkPath);
            folder = Invoke(shellApp, "NameSpace", Path.GetDirectoryName(fullPath)!);
            if (folder is null) return lnkPath;

            items = Invoke(folder, "Items");
            item = items is null ? null : Invoke(items, "Item", Path.GetFileName(fullPath));
            link = item is null ? null : item.GetType().InvokeMember("GetLink",
                BindingFlags.GetProperty, null, item, null);
            if (link is null) return lnkPath;

            targetObj = link.GetType().InvokeMember("Target",
                BindingFlags.GetProperty, null, link, null);
            if (targetObj is null) return lnkPath;

            var path = targetObj.GetType().InvokeMember("Path",
                BindingFlags.GetProperty, null, targetObj, null) as string;
            return string.IsNullOrEmpty(path) ? lnkPath : path;
        }
        catch
        {
            return lnkPath;
        }
        finally
        {
            Shell.ComRelease.Release(targetObj);
            Shell.ComRelease.Release(link);
            Shell.ComRelease.Release(item);
            Shell.ComRelease.Release(items);
            Shell.ComRelease.Release(folder);
            Shell.ComRelease.Release(shellApp);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    private static object? Invoke(object target, string method, params object[] args) =>
        target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args);

    // --- Shell32 folder icon interop ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;

        public SHFILEINFO()
        {
            szDisplayName = "";
            szTypeName = "";
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
        out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
}
