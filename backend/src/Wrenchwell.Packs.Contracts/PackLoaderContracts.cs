using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;

namespace Wrenchwell.Packs.Contracts;

// Run 12 R1b (SAF-12 to SAF-15; Addendum S1, S2, S33; forks F523, F546, F552). The shapes were written red first by the QA Engineer (the
// tests in Wrenchwell.Tests.Unit/Run12 and Wrenchwell.Tests.Integration/Run12); the Developer implemented the members. This assembly still
// references nothing beyond the BCL (System.Data.Common, System.Text.Json, System.Security.Cryptography).

/// <summary>One problem of a pack file: the file name, the JSON path (for example <c>record_layouts[0].fields[2].kind</c>) and the message.</summary>
public sealed record PackProblem(string File, string Path, string Message)
{
    public override string ToString() => $"{File}: {Path} {Message}";
}

/// <summary>Where a pack file comes from: the shipped folder (unsigned, tripwires apply) or a signed import (installed mode only).</summary>
public enum PackSource
{
    Folder,
    SignedImport,
}

/// <summary>The manifest keys a build knows (<see cref="Keys"/>) and those it has a handler for (<see cref="HandledKeys"/>).</summary>
public sealed record PackManifestSchema(IReadOnlySet<string> Keys, IReadOnlySet<string> HandledKeys);

/// <summary>The result of validating one pack file: identity, the content keys it uses, the SHA-256 (lower hex) of its exact bytes and every problem found.</summary>
public sealed record PackManifestResult(string? PackCode, string? Version, string? Sha256, IReadOnlyList<string> Keys, IReadOnlyList<PackProblem> Problems)
{
    public bool Valid => Problems.Count == 0;
}

/// <summary>The manifest keys declared by the build (spec R1 section 2.1, S1, S33): the 11 existing keys and the 17 new ones, handled or not.</summary>
public static class PackManifestKeys
{
    /// <summary>The 11 manifest keys that existed before Run 12 (their shapes are kept; the loader handles them itself).</summary>
    public static IReadOnlyList<string> Existing { get; } =
    [
        "ruleSets", "record_types", "packet_required_items", "attribute_definitions", "transaction_types", "signature_meanings", "identity_verification_methods",
        "certification_types", "signature_slot_rules", "status_clearance_rules", "identity",
    ];

    /// <summary>The 17 keys Run 12 adds (S1, S33): R1 builds the handlers of the first seven; the others are declared before their round lands.</summary>
    public static IReadOnlyList<string> Added { get; } =
    [
        "notices", "flag_definitions", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates",
        "permit_templates", "clock_templates", "review_task_templates", "checklist_templates", "asset_classes", "pm_definitions", "visibility_rules",
        "dashboard_tiles", "report_definitions", "config_lists",
        // Run 13 R2 (FL10, FL11, FL33; F1217): the protected per-site settings of a pack and the request intake targets (content-held)
        "pack_settings", "request_intake_targets",
        // Run 13 R3 (FL6, FL7, FL36; FLT-19, FLT-21): the work order custom fields a pack provisions and the retention policies it adds to registered types
        "custom_fields", "retention_policies",
        // Run 14 R2 (RR7, RR10, F1328; spec R2 2.7): the DRAFT calculation parameter sets a switch-on materializes and the shipped test vectors of
        // the calculations (read by the unit tests and the self-test); shapes checked here, calculation names by the handler (no Calculations reference)
        "calculation_parameter_sets", "calculation_test_vectors",
        // Run 14 R4 (RR15; spec R4 2.1, 4.9): the pack work order types and templates (provisioned at switch-on and adopt by the Work provisioner)
        "work_order_types", "work_order_templates",
        // Run 14 R6 (REF-62, RR23): the exclusive flag groups a pack declares (at most one flag of a group per asset; the list of flags may be empty)
        "flag_exclusive_groups",
        // Run 14 R7 (REF-69, spec R7 7): the help text and starter label a pack gives an import template (content-held, read by the template)
        "import_templates",
        // Run 13b R3 (HR21, HCF-46): the request categories a pack provisions (the life-safety concern; flag, urgency floor, no fields)
        "request_categories",
        // Run 13b R4 (HCF-40): the site file packet's section to record type codes (content-held, read by the packet engine)
        "site_file",
        // Run 15 R1 (REC-02, REC-09; spec Pack D R1 3.3): the signing statements (placeholder or supplied text, read through SigningStatementResolver)
        // and the signature level suggestions of the regulated records pack (advice only, nothing materialized); content-held
        "signing_statements", "signature_level_suggestions",
        // Run 15 R5 (FDA-10, spec Pack D R5 3.7): the part checks a switched-on pack provisions (one app.part_flag_check per item, found by its code)
        "part_checks",
        // Run 15 R6 (FDA-24 to FDA-28, spec Pack D R6 3.2): the generic calibration profile of a pack (one object; content-held, read by
        // CalibrationProfileReads; core code names no pack)
        "calibration_profile",
    ];

    /// <summary>Every key the build declares: a declared key without a handler is "no handler in this build", never "not a manifest key".</summary>
    public static IReadOnlyList<string> Declared { get; } = [.. Existing, .. Added];

    /// <summary>The content metadata of a file (never manifest keys).</summary>
    public static IReadOnlyList<string> Metadata { get; } =
    [
        "version", "citation", "effectiveFrom", "effectiveTo", "releasedOn", "summary",
        // Run 13 R1 (FL14, FL26, F1201): the content status and its gate record, strict citations and the pack's own starter label
        "contentStatus", "unverifiedReason", "gateRecord", "strictCitations", "starterLabel",
        // Run 14 R3 (REF-26, RR10, F1328): the SHA-256 of the canonical calculation_test_vectors, checked at load (PackVectorSets) and by the self-test
        "vectorSetSha256",
    ];
}

/// <summary>Validates a pack file before anything is written (spec R1 sections 2.1 to 2.3): parse, schema, item shapes, layout graph, tripwires.</summary>
public static class PackManifestValidator
{
    /// <summary>The exact starter label (SAF-15) of a file that states no <c>starterLabel</c> of its own (Run 13 FL14: the label is pack data).</summary>
    public const string StarterLabel = "starter, review by your safety person";

    /// <summary>All problems of the file at once (never the first only); nothing is written by this call.</summary>
    public static PackManifestResult Validate(string fileName, byte[] fileBytes, PackManifestSchema schema, PackSource source) =>
        PackManifestValidation.Run(fileName, fileBytes, schema, source);
}

/// <summary>A licensee public key for signed import (configuration Packs:SignedImport:Keys[{key_id, spki_base64}]).</summary>
public sealed record PackImportKey(string KeyId, string SpkiBase64);

/// <summary>The verdict on a detached signature: accepted with the key id, or refused with the code and message.</summary>
public sealed record SignedPackVerdict(bool Accepted, string? Code, string? Message, string? KeyId);

/// <summary>
/// Offline verification of a detached signature (S2, spec 2.3.7): JSON {alg "ECDSA-P256-SHA256", key_id, signature (base64 IEEE P1363 r||s)}
/// over the exact file bytes, built-in .NET ECDsa only, installed mode only, no network.
/// </summary>
public static class SignedPackVerifier
{
    public const string Algorithm = "ECDSA-P256-SHA256";
    public const string SignatureInvalid = "pack_signature_invalid";
    public const string NoKey = "pack_import_no_key";
    public const string UnknownKey = "pack_import_unknown_key";

    /// <summary>QA naming (not in the spec): the refusal of a signed import outside installed mode.</summary>
    public const string InstalledOnly = "pack_import_installed_only";

    /// <summary>The deployment mode in which a signed import is accepted (platform installation profile / organization deployment_mode).</summary>
    public const string InstalledMode = "installed";

    private const string Mismatch = "The signature does not match this file.";

    /// <summary>
    /// Verifies the detached signature over the exact bytes; every malformed input is <see cref="SignatureInvalid"/>, never an exception. Order:
    /// installed mode, a configured key, the signature file shape and algorithm, the key id, the signature itself. No network access.
    /// </summary>
    public static SignedPackVerdict Verify(byte[] fileBytes, string signatureJson, IReadOnlyList<PackImportKey> keys, string deploymentMode)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);
        ArgumentNullException.ThrowIfNull(keys);
        if (!string.Equals(deploymentMode, InstalledMode, StringComparison.Ordinal))
            return new SignedPackVerdict(false, InstalledOnly, "A signed pack file is imported only in an installed deployment.", null);
        if (keys.Count == 0) return new SignedPackVerdict(false, NoKey, "No public key is configured for signed import.", null);

        string? alg, keyId, signature;
        try
        {
            using var doc = JsonDocument.Parse(signatureJson ?? string.Empty);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Invalid();
            alg = Text(root, "alg");
            keyId = Text(root, "key_id");
            signature = Text(root, "signature");
        }
        catch (JsonException)
        {
            return Invalid();
        }

        if (!string.Equals(alg, Algorithm, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(signature)) return Invalid();
        var key = keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal));
        if (key is null) return new SignedPackVerdict(false, UnknownKey, $"No public key with id {keyId} is configured for signed import.", null);

        byte[] sig;
        try
        {
            sig = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return Invalid();
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            var spki = Convert.FromBase64String(key.SpkiBase64);
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            // Run 12 Gate 4 (CSE-29, S2): the curve is P-256 by its OID (1.2.840.10045.3.1.7) in the key's algorithm identifier, not only by the
            // key size (brainpoolP256r1 and secp256k1 are 256-bit too)
            if (ecdsa.KeySize != 256 || !IsP256(spki)) return Invalid();
            // built-in .NET ECDSA only (S2): P-256, SHA-256, IEEE P1363 r||s over the exact file bytes; a DER-encoded signature does not verify
            return ecdsa.VerifyData(fileBytes, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? new SignedPackVerdict(true, null, null, key.KeyId)
                : Invalid();
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return Invalid();
        }

        static SignedPackVerdict Invalid() => new(false, SignatureInvalid, Mismatch, null);

        static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-29): the SubjectPublicKeyInfo names id-ecPublicKey on the named curve prime256v1 (P-256): its AlgorithmIdentifier
    /// SEQUENCE { 1.2.840.10045.2.1, 1.2.840.10045.3.1.7 } (DER) follows the outer SEQUENCE header.
    /// </summary>
    private static bool IsP256(byte[] spki)
    {
        ReadOnlySpan<byte> algorithm = [0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07];
        if (spki.Length < 2 || spki[0] != 0x30) return false;
        var header = (spki[1] & 0x80) == 0 ? 2 : 2 + (spki[1] & 0x7F);
        return spki.Length >= header + algorithm.Length && spki.AsSpan(header, algorithm.Length).SequenceEqual(algorithm);
    }
}

/// <summary>A versioned item (layout or notice) with its effective date.</summary>
public sealed record PackDatedVersion(int Version, DateOnly EffectiveFrom);

/// <summary>As-of rule (spec 2.3.5): the version in force is the one with the latest effective_from not after the site's local date of the instant.</summary>
public static class LayoutVersionResolver
{
    public static int? InForce(IEnumerable<PackDatedVersion> versions, DateTimeOffset instant, string siteTimeZoneId) =>
        InForce(versions, LocalDate(instant, siteTimeZoneId));

    /// <summary>The local calendar date of an instant in an IANA zone (ICU is off: the runtime, then the IANA to Windows map).</summary>
    public static DateOnly LocalDate(DateTimeOffset instant, string siteTimeZoneId) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, PackZones.Resolve(siteTimeZoneId)).DateTime);

    /// <summary>Run 12 R5: the zone of an IANA id without ICU (the same resolution as <see cref="LocalDate"/>); an unknown zone throws.</summary>
    public static TimeZoneInfo Zone(string siteTimeZoneId) => PackZones.Resolve(siteTimeZoneId);

    /// <summary>The version in force on a site-local date the caller computed; two versions on the same date: the higher one.</summary>
    public static int? InForce(IEnumerable<PackDatedVersion> versions, DateOnly siteDate)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Where(v => v.EffectiveFrom <= siteDate).OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.Version)
            .Select(v => (int?)v.Version).FirstOrDefault();
    }
}

/// <summary>A retention floor (period value and unit day, month or year).</summary>
public sealed record RetentionFloor(int Value, string Unit);

/// <summary>The verdict of the floor rule; refused carries <c>retention_floor_lowered</c> and the message naming the current floor.</summary>
public sealed record RetentionFloorVerdict(bool Allowed, string? Code, string? Message);

/// <summary>Versioned upsert of a pack_default retention policy (S1, S23, F542): a floor may be raised, never lowered or removed.</summary>
public static class RetentionFloorRule
{
    public const string Lowered = "retention_floor_lowered";

    /// <summary>
    /// Months and years compare exactly (1 year = 12 months), days with days. Across days and months the proposal must be at least as long on
    /// every calendar (a proposed month counts 28 days, a current month 31 days). Removing a floor lowers it; a type without a floor may get one.
    /// </summary>
    public static RetentionFloorVerdict Check(RetentionFloor? current, RetentionFloor? proposed)
    {
        if (current is null) return new RetentionFloorVerdict(true, null, null);
        return proposed is not null && AtLeast(proposed, current)
            ? new RetentionFloorVerdict(true, null, null)
            : new RetentionFloorVerdict(false, Lowered, $"A newer version cannot lower the retention floor of a retained record type ({Name(current)})");
    }

    private static bool AtLeast(RetentionFloor p, RetentionFloor c)
    {
        static int? Months(RetentionFloor f) => f.Unit switch { "month" => f.Value, "year" => f.Value * 12, _ => null };
        if (Months(p) is { } pm && Months(c) is { } cm) return pm >= cm;
        if (p.Unit == "day" && c.Unit == "day") return p.Value >= c.Value;
        if (p.Unit == "day" && Months(c) is { } currentMonths) return p.Value >= currentMonths * 31;
        if (c.Unit == "day" && Months(p) is { } proposedMonths) return proposedMonths * 28 >= c.Value;
        return false;
    }

    /// <summary>"36 months", "3 years", "1 year", "30 days": a floor in its own unit.</summary>
    public static string Name(RetentionFloor floor)
    {
        ArgumentNullException.ThrowIfNull(floor);
        return $"{floor.Value} {floor.Unit}{(floor.Value == 1 ? string.Empty : "s")}";
    }
}

/// <summary>A manifest key the schema knows (a later round's key declared before its handler lands, or a test fixture key, F546).</summary>
public interface IPackManifestKeyDeclaration
{
    string Key { get; }
}

/// <summary>What a handler is given inside the loader's one transaction (ww_owner connection).</summary>
public sealed record PackApplyContext(DbConnection Connection, DbTransaction Transaction, string FileName, string PackCode, Guid PackId, Guid ContentVersionId,
    string Version, DateOnly EffectiveFrom, Guid Actor);

/// <summary>The handler of one manifest key (spec section 4), implemented in the module that owns the target; run in a fixed order.</summary>
public interface IPackContentHandler : IPackManifestKeyDeclaration
{
    int Order { get; }

    IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value);

    Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct);
}

/// <summary>One file's outcome: loaded (written), unchanged (same version and hash: a no-op) or refused (code and problems; nothing written).</summary>
public sealed record PackFileOutcome(string File, string? PackCode, string? Version, string Outcome, string? Code, IReadOnlyList<PackProblem> Problems, string? Sha256)
{
    public const string Loaded = "loaded";
    public const string Unchanged = "unchanged";
    public const string Refused = "refused";
}

public sealed record PackLoadReport(IReadOnlyList<PackFileOutcome> Files);

/// <summary>A signed import as the Tools import-pack command passes it: the file, its .sig, the configured keys and the deployment mode.</summary>
public sealed record PackImportRequest(string FilePath, string SignatureFilePath, IReadOnlyList<PackImportKey> Keys, string DeploymentMode);

/// <summary>
/// The one production loader path (F523; spec 2.3): verify (import only), parse, validate everything, then in one transaction write the content
/// version (content and content_sha256), run the key handlers and register the legacy keys; a refusal is recorded in its own transaction.
/// Registered by AddWrenchwell so the Tools commands (load-packs, import-pack) and the tests resolve the same service.
/// </summary>
public interface IPackContentLoader
{
    PackManifestSchema Schema { get; }

    Task<PackLoadReport> LoadFolderAsync(string folder, CancellationToken ct = default);

    Task<PackFileOutcome> ImportSignedAsync(PackImportRequest request, CancellationToken ct = default);
}

/// <summary>
/// A handler or the loader refuses the file with a named code (for example <c>retention_floor_lowered</c>, <c>layout_kind_changed</c>) inside
/// the load transaction: everything rolls back and the refusal is recorded with the code in its own transaction.
/// </summary>
public sealed class PackContentRefusedException(string code, string message, IReadOnlyList<PackProblem>? problems = null) : Exception(message)
{
    public string Code { get; } = code;

    public IReadOnlyList<PackProblem> Problems { get; } = problems ?? [];
}

/// <summary>
/// Run 14 R3 (REF-26, RR10, F1328; spec R3 2.5, 3.4): the hash of a shipped test vector set. A file carrying content.calculation_test_vectors states
/// content.vectorSetSha256, the lower-hex SHA-256 of the RFC 8785 canonical JSON of that array; the validator refuses a file whose stated hash is
/// not the computed one (the hash is fixed at load), and the self-test compares the stored set against it (vector_set_changed). One implementation,
/// used by the loader and the self-test.
/// </summary>
public static class PackVectorSets
{
    public const string Key = "calculation_test_vectors";
    public const string HashKey = "vectorSetSha256";

    /// <summary>The lower-hex SHA-256 of the canonical JSON (RFC 8785: members sorted by UTF-16 code units, no whitespace, minimal escaping).</summary>
    public static string Hash(JsonElement vectors)
    {
        var sb = new System.Text.StringBuilder();
        Write(sb, vectors);
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static void Write(System.Text.StringBuilder sb, JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                foreach (var p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Text(sb, p.Name);
                    sb.Append(':');
                    Write(sb, p.Value);
                }

                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                var i = 0;
                foreach (var item in e.EnumerateArray())
                {
                    if (i++ > 0) sb.Append(',');
                    Write(sb, item);
                }

                sb.Append(']');
                break;
            case JsonValueKind.String:
                Text(sb, e.GetString()!);
                break;
            case JsonValueKind.Number:
                // test vectors carry whole numbers only (version); any other number keeps its source text
                sb.Append(e.TryGetInt64(out var n) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : e.GetRawText());
                break;
            case JsonValueKind.True:
                sb.Append("true");
                break;
            case JsonValueKind.False:
                sb.Append("false");
                break;
            default:
                sb.Append("null");
                break;
        }
    }

    private static void Text(System.Text.StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }

        sb.Append('"');
    }
}
