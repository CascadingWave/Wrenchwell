using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 15 R3 (REC-36, REC-37; spec Pack D R3 4.5; fork F1624): the signatures of pack records as an inspection copy carries them, each with its
/// verify result from the ONE classifier of R1 (SignatureVerifier.Classify over RecordSignatureLive, the input RecordSignatureService.VerifyAsync
/// builds; no audit row: a copy is not a verify request). The caller has decided the records are readable by the requester; this reads no
/// visibility itself. Used by the single-record export (Exports) and the inspection_set packet (Reporting).
/// </summary>
public interface ISignatureCopy
{
    /// <summary>The signatures of <paramref name="packRecordIds"/> (signed_at, id order), with the stored hash check and the live result.</summary>
    Task<IReadOnlyList<SignatureCopyRow>> ForRecordsAsync(IReadOnlyCollection<Guid> packRecordIds, CancellationToken ct = default);
}

/// <summary>One signature of an inspection copy (verify.json row, signatures.csv line). <see cref="SignedContent"/> is the stored text, masked by the caller.</summary>
public sealed record SignatureCopyRow(Guid SignatureId, Guid RecordId, Guid SignerUserId, string SignerNamePrinted, string Meaning, DateTimeOffset SignedAt, string Level,
    string HashAlg, int RecordVersion, bool StoredHashOk, string LiveResult, string? SignedContent);

/// <summary>Run 15 R3 (REC-36, REC-37): the inspection copy events (three segments; payloads carry ids, codes and counts only).</summary>
public static class InspectionCopyEvents
{
    /// <summary>The inspection_set job built its ZIP (counts, packet hash).</summary>
    public const string Built = "records.inspectioncopy.built";

    /// <summary>An inspection_set refused (packet_too_large), written in its own unit.</summary>
    public const string Refused = "records.inspectioncopy.refused";
}

/// <summary>Run 15 R3 (REC-37, PD16): the completeness block of every manifest: counts, partial and the reason codes (codes only, never an id or a name).</summary>
public static class CopyCompleteness
{
    public const string NoExportPermissionAtSite = "no_export_permission_at_site";
    public const string RecordTypeHidden = "record_type_hidden";
    public const string RecordUnreadable = "record_unreadable";
    public const string FilesWithheld = "files_withheld";
    public const string TrailRowsMasked = "trail_rows_masked";

    /// <summary>The reason codes in their documented order.</summary>
    public static readonly IReadOnlyList<string> Reasons = [NoExportPermissionAtSite, RecordTypeHidden, RecordUnreadable, FilesWithheld, TrailRowsMasked];

    /// <summary>The manifest schema version of the exports and packets that carry the completeness block and the signature files (RC9).</summary>
    public const string SchemaVersion = "1.1";

    /// <summary>The manifest keys {counts {records_included, records_excluded, signatures_included}, partial, excluded_reasons} (reasons in the documented order).</summary>
    public static JsonObject Block(int recordsIncluded, int recordsExcluded, int signaturesIncluded, IEnumerable<string> reasons)
    {
        var set = reasons.ToHashSet(StringComparer.Ordinal);
        var ordered = Reasons.Where(set.Contains).ToList();
        return new JsonObject
        {
            ["counts"] = new JsonObject { ["records_included"] = recordsIncluded, ["records_excluded"] = recordsExcluded, ["signatures_included"] = signaturesIncluded },
            ["partial"] = ordered.Count > 0 || recordsExcluded > 0,
            ["excluded_reasons"] = new JsonArray([.. ordered.Select(r => (JsonNode)JsonValue.Create(r)!)]),
        };
    }
}

/// <summary>
/// Run 15 R3 (REC-36; docs/api/export-schema-v1.md): the electronic and readable forms of the signatures of a copy: verify.json (an array of
/// rows), signatures.csv (RFC 4180, the same column names as header) and the readable table; one column list for all three.
/// </summary>
public static class SignatureCopyFiles
{
    public const string VerifyJson = "verify.json";
    public const string SignaturesCsv = "signatures.csv";

    /// <summary>The columns of verify.json and signatures.csv, in order.</summary>
    public static readonly IReadOnlyList<string> Columns =
        ["signature_id", "record_id", "signer_user_id", "signer_name_printed", "meaning", "signed_at", "level", "hash_alg", "record_version", "stored_hash_ok", "live_result"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The UTC instant as written in every form (ISO 8601, microseconds, Z).</summary>
    public static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    public static JsonObject Row(SignatureCopyRow r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new JsonObject
        {
            ["signature_id"] = r.SignatureId.ToString(), ["record_id"] = r.RecordId.ToString(), ["signer_user_id"] = r.SignerUserId.ToString(),
            ["signer_name_printed"] = r.SignerNamePrinted, ["meaning"] = r.Meaning, ["signed_at"] = Utc(r.SignedAt), ["level"] = r.Level, ["hash_alg"] = r.HashAlg,
            ["record_version"] = r.RecordVersion, ["stored_hash_ok"] = r.StoredHashOk, ["live_result"] = r.LiveResult,
        };
    }

    public static byte[] Json(IEnumerable<SignatureCopyRow> rows) =>
        Encoding.UTF8.GetBytes(new JsonArray([.. rows.Select(r => (JsonNode)Row(r))]).ToJsonString(Indented));

    public static byte[] Csv(IEnumerable<SignatureCopyRow> rows) =>
        CsvText.Write(Columns, rows.Select(r => (IReadOnlyList<object?>)
        [
            r.SignatureId.ToString(), r.RecordId.ToString(), r.SignerUserId.ToString(), r.SignerNamePrinted, r.Meaning, Utc(r.SignedAt), r.Level, r.HashAlg, r.RecordVersion,
            r.StoredHashOk, r.LiveResult,
        ]));

    /// <summary>The readable Signatures table (printed-name snapshot, meaning, UTC time, level, hash_alg, record version, verify result).</summary>
    public static void AppendHtml(StringBuilder sb, IReadOnlyList<SignatureCopyRow> rows, string heading = "Signatures")
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(rows);
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        sb.Append("<h2>").Append(E(heading)).Append(" (").Append(rows.Count.ToString(CultureInfo.InvariantCulture)).Append(")</h2>");
        if (rows.Count == 0)
        {
            sb.Append("<p>No signatures.</p>");
            return;
        }

        sb.Append("<table><thead><tr><th>Signed by (printed name)</th><th>Meaning</th><th>Signed at (UTC)</th><th>Level</th><th>Hash algorithm</th><th>Record version</th>")
          .Append("<th>Stored content hash</th><th>Verify result</th></tr></thead><tbody>");
        foreach (var r in rows)
        {
            sb.Append("<tr><td>").Append(E(r.SignerNamePrinted)).Append("</td><td>").Append(E(r.Meaning)).Append("</td><td>").Append(E(Utc(r.SignedAt))).Append("</td><td>")
              .Append(E(r.Level)).Append("</td><td>").Append(E(r.HashAlg)).Append("</td><td>").Append(r.RecordVersion.ToString(CultureInfo.InvariantCulture)).Append("</td><td>")
              .Append(r.StoredHashOk ? "matches" : "does not match").Append("</td><td>").Append(E(r.LiveResult)).Append("</td></tr>");
        }

        sb.Append("</tbody></table>");
    }
}
