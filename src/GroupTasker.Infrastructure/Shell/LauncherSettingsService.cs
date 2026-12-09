using System.Text.Json;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.Configuration;

namespace GroupTasker.Infrastructure.Shell;

public sealed class LauncherSettingsService
{
    // Serialization via the source-generated LauncherSettingsJsonContext
    // (camelCase + hotkey converter), trimming-safe.

    private readonly string _filePath;
    private readonly ILogger _logger;
    private readonly object _writeLock = new();

    public LauncherSettingsService(IConfigPathProvider paths, ILogger? logger = null)
    {
        _filePath = Path.Combine(paths.ConfigRoot, "launcher.json");
        _logger = logger ?? NullLogger.Instance;
    }

    public string FilePath => _filePath;

    public LauncherSettings Load()
    {
        // Retry sharing violations briefly: silently falling back to
        // defaults here is dangerous because the next Save() would then
        // persist those defaults over the real settings.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    return JsonSerializer.Deserialize(json, LauncherSettingsJsonContext.Default.LauncherSettings)
                           ?? new LauncherSettings();
                }
                return new LauncherSettings();
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 2)
            {
                System.Threading.Thread.Sleep(30 * (attempt + 1));
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to read launcher settings from {FilePath}", _filePath);
                return new LauncherSettings();
            }
        }
    }

    public void Save(LauncherSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (dir is not null)
                Directory.CreateDirectory(dir);

            // Atomic write so a crash mid-save can't corrupt launcher.json.
            // Unique tmp name: the per-instance lock cannot stop two
            // processes (tray + editor) interleaving on a fixed ".tmp".
            lock (_writeLock)
            {
                var tmp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var json = JsonSerializer.Serialize(settings, LauncherSettingsJsonContext.Default.LauncherSettings);
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, _filePath, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to save launcher settings to {FilePath}", _filePath);
        }
    }
}
