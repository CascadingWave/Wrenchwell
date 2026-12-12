using System.Text.Json.Nodes;

namespace Wrenchwell.Data;

/// <summary>
/// Run 16 R5 (FX16-38, F1725): object-safe reads of pack content text. The explicit (string?) cast of a JsonNode throws when the node is a
/// number, an array or an object, and the indexer of a JsonNode throws when the node is not an object (InvalidOperationException); content is
/// data a pack author writes, so a wrong kind reads as "not given" (null), never as a 500.
/// </summary>
public static class JsonText
{
    /// <summary>The string of a JSON string value; null for null, a missing node or any other kind.</summary>
    public static string? StringOrNull(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>The string member <paramref name="key"/> of an object; null when the parent is not an object or the member is not a string.</summary>
    public static string? StringOrNull(JsonNode? parent, string key) => parent is JsonObject o ? StringOrNull(o[key]) : null;

    /// <summary>The member <paramref name="key"/> of an object, or null when the parent is not an object (an indexer that never throws).</summary>
    public static JsonNode? Member(JsonNode? parent, string key) => parent is JsonObject o ? o[key] : null;
}
