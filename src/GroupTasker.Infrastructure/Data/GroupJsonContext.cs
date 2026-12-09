using System.Text.Json;
using System.Text.Json.Serialization;
using GroupTasker.Domain.Entities;

namespace GroupTasker.Infrastructure.Data;

/// <summary>
/// Trimming-safe serializer context for group persistence (camelCase +
/// string enums, matching the on-disk <c>group.json</c> format). Source
/// generation replaces reflection-based serialization, which the trimmer
/// cannot prove safe.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    Converters = new[] { typeof(JsonStringEnumConverter<GroupTasker.Domain.Entities.ShortcutType>) })]
[JsonSerializable(typeof(Group))]
internal partial class GroupJsonContext : JsonSerializerContext;
