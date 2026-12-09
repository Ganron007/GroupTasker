using System.Collections.Generic;
using System.Text.Json.Serialization;
using GroupTasker.Domain.Entities;

namespace GroupTasker.Application.Services;

/// <summary>Source-generated context for group export (PascalCase, indented).</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    Converters = new[] { typeof(JsonStringEnumConverter<GroupTasker.Domain.Entities.ShortcutType>) })]
[JsonSerializable(typeof(List<Group>))]
internal partial class ExportJsonContext : JsonSerializerContext;

/// <summary>
/// Source-generated context for group import. Case-insensitive so both
/// PascalCase exports and camelCase repository-style backups import
/// correctly instead of silently deserializing to empty defaults.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    Converters = new[] { typeof(JsonStringEnumConverter<GroupTasker.Domain.Entities.ShortcutType>) })]
[JsonSerializable(typeof(List<Group>))]
internal partial class ImportJsonContext : JsonSerializerContext;
