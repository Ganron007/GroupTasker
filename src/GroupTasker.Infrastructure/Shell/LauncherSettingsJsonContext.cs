using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using GroupTasker.Infrastructure.Configuration;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Trimming-safe serializer context for <c>launcher.json</c> (camelCase +
/// the hotkey-binding string converter).
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    Converters = new[] { typeof(HotkeyBindingJsonConverter) })]
[JsonSerializable(typeof(LauncherSettings))]
[JsonSerializable(typeof(Dictionary<string, SavedPosition>))]
internal partial class LauncherSettingsJsonContext : JsonSerializerContext;
