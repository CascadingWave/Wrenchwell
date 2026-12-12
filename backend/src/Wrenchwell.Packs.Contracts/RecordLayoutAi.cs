using System.Text.Json;

namespace Wrenchwell.Packs.Contracts;

/// <summary>
/// Run 14 R7 (REF-70-AC2; AIF-08, AIF-12, DI4, PLT-58): the additive record layout key ai_draft. No AI feature exists (AIF-14 not built); the key
/// makes a future closeout or drafting assistant fail closed: it may offer a draft only when the layout says ai_draft true AND the record type is
/// not regulated (the loader refuses true on a regulated type, <see cref="PackManifestValidation"/>). Absent, malformed or false: no draft.
/// </summary>
public static class RecordLayoutAi
{
    public const string Key = "ai_draft";

    /// <summary>Whether an AI draft control may be offered on a record of this layout (false for every regulated type, whatever the layout says).</summary>
    public static bool DraftAllowed(JsonElement layout, bool regulated) =>
        !regulated && layout.ValueKind == JsonValueKind.Object && layout.TryGetProperty(Key, out var v) && v.ValueKind == JsonValueKind.True;
}
