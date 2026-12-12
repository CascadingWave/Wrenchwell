using System.Text.Json;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 15 R1 (REC-10, REC-12, PD3, PD4): the one input of the signature classifier shared by the pack-record verify, the work-order verify and the
/// bulk run. <paramref name="LiveForSchema"/> rebuilds the live content for a stored content schema ("v1" when the stored text has no
/// content_schema key, "v2" otherwise) and returns null when no live rebuild applies (a superseded signature is checked stored-only).
/// <paramref name="LockedStatus"/> is the status a lock sets on the record ("locked") when the record is locked at the signed version, else null:
/// the live status may then equal the stored status or the locked status (PD3).
/// </summary>
public sealed record SignatureVerifyInput(
    string? StoredContent,
    byte[] RecordHash,
    Guid SubjectId,
    string? SubjectKey,
    Func<string, JsonElement?>? LiveForSchema,
    string? LockedStatus,
    Func<JsonElement, byte[]> Hash);

/// <summary>Run 15 R1: the single owner of the verify result (pure; no database, no clock).</summary>
public static class SignatureVerifier
{
    public const string SchemaKey = "content_schema";
    public const string SchemaV2 = "v2";

    /// <summary>
    /// Order: no stored content = content_not_stored; an unknown content_schema = content_schema_unsupported; stored text that does not hash to
    /// the record hash = stored_content_altered; the stored subject key differs from the signature's subject = signature_subject_mismatch; no live
    /// rebuild = superseded_stored_only; the live rebuild (with the locked-status rule) hashes equal = verified; else changed_after_signing.
    /// </summary>
    public static string Classify(SignatureVerifyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.StoredContent is null) return VerifyResults.ContentNotStored;
        JsonElement stored;
        try
        {
            using var doc = JsonDocument.Parse(input.StoredContent);
            stored = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return VerifyResults.StoredContentAltered; // stored text that is not JSON cannot hash to what was signed
        }

        var schema = SchemaOf(stored);
        if (schema is null) return VerifyResults.ContentSchemaUnsupported;
        if (!input.Hash(stored).AsSpan().SequenceEqual(input.RecordHash)) return VerifyResults.StoredContentAltered;
        if (input.SubjectKey is { } key && !SubjectMatches(stored, key, input.SubjectId)) return VerifyResults.SignatureSubjectMismatch;
        if (input.LiveForSchema?.Invoke(schema) is not { } live) return VerifyResults.SupersededStoredOnly;
        if (input.Hash(live).AsSpan().SequenceEqual(input.RecordHash)) return VerifyResults.Verified;
        // PD3: a record locked at the signed version may carry the locked status where the signer saw another one; every other key must match
        if (input.LockedStatus is { } lockedStatus && live.ValueKind == JsonValueKind.Object && stored.ValueKind == JsonValueKind.Object
            && live.TryGetProperty(StatusKey, out var liveStatus) && liveStatus.ValueKind == JsonValueKind.String && liveStatus.GetString() == lockedStatus
            && stored.TryGetProperty(StatusKey, out var storedStatus) && System.Text.Json.Nodes.JsonNode.Parse(live.GetRawText()) is System.Text.Json.Nodes.JsonObject copy)
        {
            copy[StatusKey] = System.Text.Json.Nodes.JsonNode.Parse(storedStatus.GetRawText());
            using var swapped = JsonDocument.Parse(copy.ToJsonString());
            if (input.Hash(swapped.RootElement).AsSpan().SequenceEqual(input.RecordHash)) return VerifyResults.Verified;
        }

        return VerifyResults.ChangedAfterSigning;
    }

    /// <summary>The key of the record status inside the content (the pack record builders).</summary>
    public const string StatusKey = "status";

    /// <summary>"v1" when the stored content has no content_schema key, "v2" for the v2 shape, "addendum_v1" for a signed pack addendum, else null (a schema this build does not know).</summary>
    public static string? SchemaOf(JsonElement stored)
    {
        if (stored.ValueKind != JsonValueKind.Object || !stored.TryGetProperty(SchemaKey, out var s)) return SchemaV1;
        if (s.ValueKind != JsonValueKind.String) return null;
        // Run 15 R4 (REC-50, RC11): the content of a signed pack addendum (the frozen addendum row)
        return s.GetString() switch { SchemaV2 => SchemaV2, SchemaAddendumV1 => SchemaAddendumV1, _ => null };
    }

    /// <summary>Run 15 R4 (REC-50, RC11): the content schema of a pack addendum signature.</summary>
    public const string SchemaAddendumV1 = "addendum_v1";

    public const string SchemaV1 = "v1";

    private static bool SubjectMatches(JsonElement stored, string key, Guid subject) =>
        stored.ValueKind == JsonValueKind.Object && stored.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
        && Guid.TryParse(v.GetString(), out var id) && id == subject;
}
