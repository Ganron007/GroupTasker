using System.Runtime.InteropServices;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Best-effort COM RCW release for late-bound automation objects
/// (<c>Shell.Application</c> graphs). InvokeMember results are RCWs that
/// must be released explicitly; abandoning them leaks until finalization,
/// and a forced GC.Collect is not a substitute (it pauses the world and
/// may finalize on the wrong apartment).
/// </summary>
internal static class ComRelease
{
    public static void Release(object? comObject)
    {
        try
        {
            if (comObject is not null && Marshal.IsComObject(comObject))
                Marshal.FinalReleaseComObject(comObject);
        }
        catch
        {
            // Already disconnected: the finalizer path will clean up.
        }
    }
}
