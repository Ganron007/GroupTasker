namespace GroupTasker.Domain;

/// <summary>
/// Single source of truth for file-name sanitisation. Replaces the two near-identical
/// implementations that used to live in <c>WindowsShortcutService</c> and <c>IconCacheService</c>.
/// </summary>
public static class FileNameSanitizer
{
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    // Reserved DOS device names cannot be created as files on Windows, even
    // though they contain no invalid characters.
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "_";

        var cleaned = string.Concat(name.Where(c => Array.IndexOf(InvalidChars, c) < 0));

        // A name of only-invalid characters (e.g. "///") sanitizes to "" —
        // callers building filenames would otherwise produce ".lnk".
        if (cleaned.Length == 0) return "_";

        var baseName = cleaned.Split('.')[0];
        if (ReservedDeviceNames.Contains(baseName))
            return "_" + cleaned;

        return cleaned;
    }
}
