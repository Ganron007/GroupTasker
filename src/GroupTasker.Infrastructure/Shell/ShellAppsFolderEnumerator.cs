using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Interfaces;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Discovers installed apps by enumerating the Windows shell
/// <c>shell:AppsFolder</c> virtual folder. This is the exact same source
/// Windows uses for the Start menu search, the "All apps" list, and the
/// taskbar's installed-apps view. It returns every Microsoft Store / MSIX
/// app the user has installed plus shell-registered traditional apps.
/// <para>
/// For each item, the AUMI comes from the <c>System.AppUserModel.ID</c>
/// extended property (or the <c>Path</c> field, which is the same value).
/// MSIX apps expose no <c>.lnk</c> in <c>User Pinned\TaskBar</c> for the
/// Store installs — they live in <c>shell:AppsFolder</c> and are pinned by
/// AUMI, which is why the Start-Menu/.lnk approach misses them.
/// </para>
/// </summary>
public sealed class ShellAppsFolderEnumerator : IStoreAppEnumerator
{
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Shell.Application coclass is activated from the COM registry by ProgID at runtime.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    public IReadOnlyList<DiscoveredApp> Enumerate()
    {
        var results = new List<DiscoveredApp>();
        object? shellApp = null, folder = null, items = null;

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return results;

            shellApp = Activator.CreateInstance(shellType);
            if (shellApp is null) return results;

            folder = shellType.InvokeMember(
                "NameSpace",
                BindingFlags.InvokeMethod,
                null,
                shellApp,
                new object[] { "shell:AppsFolder" });
            if (folder is null) return results;

            items = folder.GetType().InvokeMember(
                "Items",
                BindingFlags.InvokeMethod,
                null,
                folder,
                null);
            if (items is null) return results;

            // Read each item, then release it immediately: ~307 FolderItems
            // must not all stay alive for the whole scan (the old code
            // claimed to release via Marshal.ReleaseComObject but never did).
            foreach (var item in EnumerateCom(items))
            {
                try
                {
                    var app = TryReadItem(item);
                    if (app is not null) results.Add(app);
                }
                finally
                {
                    ComRelease.Release(item);
                }
            }

            return results;
        }
        catch
        {
            return results;
        }
        finally
        {
            ComRelease.Release(items);
            ComRelease.Release(folder);
            ComRelease.Release(shellApp);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    private static DiscoveredApp? TryReadItem(object item)
    {
        try
        {
            var itemType = item.GetType();
            var name = itemType.InvokeMember(
                "Name", BindingFlags.GetProperty, null, item, null) as string;
            if (string.IsNullOrWhiteSpace(name)) return null;

            // System.AppUserModel.ID is the canonical AUMI; fall back to
            // Path which is the same value for AppsFolder items.
            var aumi = itemType.InvokeMember(
                "ExtendedProperty",
                BindingFlags.InvokeMethod,
                null,
                item,
                new object[] { "System.AppUserModel.ID" }) as string;
            if (string.IsNullOrWhiteSpace(aumi))
            {
                aumi = itemType.InvokeMember(
                    "Path", BindingFlags.GetProperty, null, item, null) as string;
            }
            if (string.IsNullOrWhiteSpace(aumi)) return null;

            return new DiscoveredApp
            {
                DisplayName = name,
                Aumi = aumi,
                // Some AppsFolder items (Steam-pinned games) expose a launcher
                // protocol URL (steam://rungameid/…) instead of a real AUMI.
                // Carry it so duplicates from other sources can merge on it.
                TargetUrl = aumi.Contains("://", StringComparison.Ordinal)
                    ? aumi
                    : null,
                ProcessName = name,
                ExecutablePath = null,
                Source = DiscoveredAppSource.StoreApp
            };
        }
        catch
        {
            // Skip unreadable / permission-denied entries
            return null;
        }
    }

    /// <summary>
    /// Iterate a COM collection (Shell.FolderItems) by index. Callers own
    /// releasing each yielded item (see ComRelease).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "IDispatch automation over COM objects; members resolved by the COM runtime.")]
    private static IEnumerable<object> EnumerateCom(object items)
    {
        var itemsType = items.GetType();

        int count;
        try
        {
            var countObj = itemsType.InvokeMember(
                "Count", BindingFlags.GetProperty, null, items, null);
            if (countObj is null) yield break;
            count = (int)countObj;
        }
        catch
        {
            yield break;
        }

        for (var i = 0; i < count; i++)
        {
            object? item = null;
            try
            {
                item = itemsType.InvokeMember(
                    "Item",
                    BindingFlags.InvokeMethod,
                    null,
                    items,
                    new object[] { i });
            }
            catch
            {
                // Skip unreadable entries
            }

            if (item is not null) yield return item;
        }
    }
}
