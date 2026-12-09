using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// COM interop wrappers for Windows Shell Link (<c>IShellLinkW</c>), Property Store, and PROPVARIANT.
/// Ported from the original TaskbarGroups <c>ShellLink.cs</c>, modernised with explicit marshalling.
/// </summary>
public static class ShellLinkInterop
{
    /// <summary>Create a .lnk shortcut file with AppUserModelID for taskbar non-stacking behaviour.</summary>
    public static void CreateShortcut(
        string targetPath,
        string appUserModelId,
        string description,
        string workingDirectory,
        string iconLocation,
        string savePath,
        string? arguments = null)
    {
        var shortcut = (IShellLinkW)new CShellLink();
        try
        {
            shortcut.SetPath(targetPath);
            shortcut.SetDescription(description);
            shortcut.SetWorkingDirectory(workingDirectory);
            shortcut.SetIconLocation(iconLocation, 0);

            if (arguments is not null)
                shortcut.SetArguments(arguments);

            var propertyStore = (IPropertyStore)shortcut;
            using var propVariant = new PropVariant(appUserModelId);
            var key = PropertyKey.AppUserModelId;
            propertyStore.SetValue(ref key, ref propVariant.Value);
            propertyStore.Commit();

            var persistFile = (IPersistFile)shortcut;
            persistFile.Save(savePath, true);
        }
        finally
        {
            ReleaseComObject(shortcut);
        }
    }

    /// <summary>
    /// Read a .lnk's target / arguments / working directory / icon location
    /// via <c>IShellLinkW</c>. Replaces the old <c>dynamic</c>/WScript.Shell
    /// automation path.
    /// </summary>
    public static (string TargetPath, string Arguments, string WorkingDirectory, string IconLocation, int IconIndex)
        ReadShortcut(string lnkPath)
    {
        var shortcut = (IShellLinkW)new CShellLink();
        try
        {
            var persist = (IPersistFile)shortcut;
            persist.Load(lnkPath, 0);

            var pathBuf = new StringBuilder(MAX_PATH);
            shortcut.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, 0);

            var argsBuf = new StringBuilder(MAX_PATH);
            shortcut.GetArguments(argsBuf, argsBuf.Capacity);

            var dirBuf = new StringBuilder(MAX_PATH);
            shortcut.GetWorkingDirectory(dirBuf, dirBuf.Capacity);

            var iconBuf = new StringBuilder(MAX_PATH);
            int iconIndex = 0;
            shortcut.GetIconLocation(iconBuf, iconBuf.Capacity, out iconIndex);

            return (
                pathBuf.ToString(),
                argsBuf.ToString(),
                dirBuf.ToString(),
                iconBuf.ToString(),
                iconIndex);
        }
        finally
        {
            ReleaseComObject(shortcut);
        }
    }

    // 1024, not MAX_PATH(260): long targets/icon locations must not truncate.
    private const int MAX_PATH = 1024;

    /// <summary>
    /// Set the AppUserModelId of a single window. The taskbar groups a window
    /// under the pinned icon whose AUMID matches, so each group's flyout must
    /// carry its own group AUMID even though every flyout is hosted by the same
    /// (tray) process — otherwise the active-window indicator always points at
    /// whichever group launched the process first.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2050", Justification = "IPropertyStore is our own COM interface rooted by this call site; BuiltInComInteropSupport marshals it at runtime.")]
    public static void SetWindowAppUserModelId(IntPtr hwnd, string appUserModelId)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(appUserModelId)) return;

        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) < 0 || store is null)
                return;

            var key = PropertyKey.AppUserModelId;
            using var propVariant = new PropVariant(appUserModelId);
            store.SetValue(ref key, ref propVariant.Value);
            store.Commit();
        }
        catch
        {
            // Non-fatal: the window just keeps the process-default AUMID.
        }
        finally
        {
            if (store is not null) ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(
        IntPtr hwnd,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);

    /// <summary>
    /// Read the target URL of a URL-based .lnk (steam://rungameid/…,
    /// link2ea://…, battle.net://…). <c>IShellLinkW.GetPath</c> returns an
    /// empty string for these, so the URL must come from the property store
    /// (<c>PKEY_Link_TargetUrl</c>).
    /// </summary>
    public static string? TryReadTargetUrl(string lnkPath)
    {
        IShellLinkW? shortcut = null;
        var pv = default(PropVariantStruct);
        try
        {
            shortcut = (IShellLinkW)new CShellLink();
            var persist = (IPersistFile)shortcut;
            persist.Load(lnkPath, 0);

            var propertyStore = (IPropertyStore)shortcut;
            var key = new PropertyKey
            {
                fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                pid = 2 // PKEY_Link_TargetUrl
            };
            propertyStore.GetValue(ref key, out pv);

            if (pv.vt != (ushort)VarEnum.VT_LPWSTR || pv.unionmember == IntPtr.Zero)
                return null;

            return Marshal.PtrToStringUni(pv.unionmember);
        }
        catch
        {
            return null;
        }
        finally
        {
            // The PROPVARIANT string is CoTaskMem-owned: it must be cleared
            // explicitly or every URL-.lnk scan leaks it until exit.
            PropVariantClear(ref pv);
            if (shortcut is not null) ReleaseComObject(shortcut);
        }
    }

    private static void ReleaseComObject(object comObject)
    {
        try
        {
            if (Marshal.IsComObject(comObject))
                Marshal.FinalReleaseComObject(comObject);
        }
        catch
        {
            // Best effort: a disconnected RCW releases via the GC/finalizer.
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariantStruct pv);

    #region COM Interfaces

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotKey(out short wHotKey);
        void SetHotKey(short wHotKey);
        void GetShowCmd(out uint iShowCmd);
        void SetShowCmd(uint iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int iIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetCurFile([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, long dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint propertyCount);
        void GetAt(uint propertyIndex, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariantStruct pv);
        void SetValue(ref PropertyKey key, ref PropVariantStruct pv);
        void Commit();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
    private class CShellLink { }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariantStruct
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr unionmember;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;

        public static readonly PropertyKey AppUserModelId =
            new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
    }

    private sealed class PropVariant : IDisposable
    {
        private PropVariantStruct _variant;
        public ref PropVariantStruct Value => ref _variant;

        public PropVariant(string value)
        {
            _variant.vt = (ushort)VarEnum.VT_LPWSTR;
            _variant.unionmember = Marshal.StringToCoTaskMemUni(value);
        }

        public void Dispose()
        {
            if (_variant.unionmember != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(_variant.unionmember);
                _variant.unionmember = IntPtr.Zero;
            }
        }
    }

    #endregion
}
