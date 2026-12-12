using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations;

/// <summary>
/// Run 15 R3 (REC-44; spec Pack D R3 4.10; addendum PD17; fork F1624): the four checks the install and upgrade self-check appends, all read-only
/// inside the caller's savepoint (whatever the signature verify writes, its run row and its audit row, is rolled back with the savepoint):
/// signature_integrity (the one bulk verify, ISignatureIntegrity.VerifyAllAsync with trigger self_check, over at most selfcheck.signature_rows_max
/// rows), permission_smoke (the stored baseline-role grants against the shipped defaults, and a synthetic no-grant person asked about up to
/// selfcheck.permission_sample_size of them), pack_content_integrity (the stored content of each shipped pack version against the file of the
/// same version embedded in this assembly) and credential_policy (the regulated_records periodic review mode without an access review interval).
/// The two limits are rule values of platform.security_defaults (rule data, never literals here).
/// </summary>
public sealed class InstallSelfChecksR3(AppDbContext db, ISignatureIntegrity integrity, IAccessEvaluator access, IBaselineRoleDefaults defaults, RuleLookup rules,
    IClock clock)
{
    public const string SignatureRowsMaxKey = "selfcheck.signature_rows_max";
    public const string PermissionSampleKey = "selfcheck.permission_sample_size";
    public const string RegulatedRecords = "regulated_records";
    public const string PeriodicKey = "regulated_records.credential_review_periodic";
    public const string AccessReviewIntervalKey = "regulated_records.access_review_interval_days";
    public const string NotCheckedImported = "not_checked_imported";

    /// <summary>The embedded shipped pack files (Wrenchwell.Packs.Content/**/*.pack.json, see the project file).</summary>
    public const string PackResourcePrefix = "Wrenchwell.Packs.Content/";

    private const int NamedMax = 10;

    public async Task AppendAsync(JsonArray checks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(checks);
        checks.Add(await SignatureIntegrityAsync(ct));
        checks.Add(await PermissionSmokeAsync(ct));
        checks.Add(await PackContentIntegrityAsync(ct));
        checks.Add(await CredentialPolicyAsync(ct));
        checks.Add(await AuditPartitionsAsync(ct)); // Run 16 R4 (FX16-14)
    }

    /// <summary>
    /// Run 16 R4 (FX16-14, C7): audit_partitions: the organization's audit rows whose month partition was skipped (they sit in audit_event_default;
    /// read through the parent under RLS): warn naming each month, pass otherwise; never fail (rows stay, append-only).
    /// </summary>
    private async Task<JsonObject> AuditPartitionsAsync(CancellationToken ct)
    {
        var months = await db.Database.SqlQuery<AuditDefaultMonthRow>($"""
            SELECT to_char(date_trunc('month', occurred_at AT TIME ZONE 'UTC'), 'YYYY-MM') AS "Month", count(*) AS "Rows"
            FROM audit.audit_event WHERE tableoid = 'audit.audit_event_default'::regclass GROUP BY 1 ORDER BY 1
            """).ToListAsync(ct);
        return months.Count == 0
            ? Check("audit_partitions", "pass", "Every audit row is in its month's partition.")
            : Check("audit_partitions", "warn", string.Join(" ", months.Select(m => $"{m.Rows} audit rows of {m.Month} are in the default partition (the month's partition was skipped).")));
    }

    private sealed class AuditDefaultMonthRow
    {
        public string Month { get; set; } = "";
        public long Rows { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ signature_integrity

    private async Task<JsonObject> SignatureIntegrityAsync(CancellationToken ct)
    {
        var cap = await rules.IntAsync(RuleSets.Security, SignatureRowsMaxKey, ct);
        var total = await db.Database.SqlQuery<long>($"SELECT (SELECT count(*) FROM app.record_signature) + (SELECT count(*) FROM app.signature) AS \"Value\"").SingleAsync(ct);
        var run = await integrity.VerifyAllAsync(Run15RecordsR1Values.TriggerSelfCheck, Math.Max(0, cap), ct);
        if (run.MismatchCount > 0)
        {
            var first = run.FirstMismatch;
            var named = first is { SignatureId: not null }
                ? $"the first mismatch is signature {first.SignatureId} of record {first.RecordId} ({first.Store}, {first.Result})"
                : $"the first mismatch is {SignatureIntegrityValues.HiddenNote}";
            return Check("signature_integrity", "fail", $"{run.MismatchCount} of {run.Checked} signatures do not verify: {named}.");
        }

        if (total > run.Checked)
            return Check("signature_integrity", "warn", $"Sampled: the first {run.Checked} of {total} signatures verify (the self-check reads at most {cap}; the nightly verify reads every row).");
        return Check("signature_integrity", "pass", run.Checked == 0 ? "No signatures are stored." : $"All {run.Checked} signatures verify.");
    }

    // ------------------------------------------------------------------------------------------------ permission_smoke

    private async Task<JsonObject> PermissionSmokeAsync(CancellationToken ct)
    {
        var sample = Math.Max(0, await rules.IntAsync(RuleSets.Security, PermissionSampleKey, ct));
        var now = clock.UtcNow;
        var catalog = (await db.Set<Permission>().AsNoTracking().Select(p => new { p.Area, p.Action }).ToListAsync(ct)).Select(p => $"{p.Area}.{p.Action}").ToHashSet(StringComparer.Ordinal);
        var roles = await db.Set<Role>().AsNoTracking().Where(r => r.Baseline).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        var stored = await (from rp in db.Set<RolePermission>().AsNoTracking()
                            join r in db.Set<Role>().AsNoTracking() on rp.RoleId equals r.Id
                            join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                            where r.Baseline && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                            select new { r.Name, p.Area, p.Action }).ToListAsync(ct);
        var byRole = stored.GroupBy(s => s.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => $"{s.Area}.{s.Action}").ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var missing = new List<string>();
        var extra = new List<string>();
        foreach (var (role, expectedAll) in defaults.DefaultGrants().OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (!roles.Any(r => r.Name == role))
            {
                missing.Add($"{role} (baseline role missing)");
                continue;
            }

            var expected = expectedAll.Where(catalog.Contains).ToHashSet(StringComparer.Ordinal);
            var have = byRole.GetValueOrDefault(role) ?? [];
            missing.AddRange(expected.Except(have).Order(StringComparer.Ordinal).Select(k => $"{role} {k}"));
            extra.AddRange(have.Except(expected).Order(StringComparer.Ordinal).Select(k => $"{role} {k}"));
        }

        // a synthetic person with no role, team or delegation must be denied every sampled permission
        var probe = stored.Select(s => $"{s.Area}.{s.Action}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(sample).ToList();
        var nobody = await access.ForUserAsync(Ids.New(), null, ct);
        var allowed = probe.Where(k => nobody.Has(k[..k.IndexOf('.', StringComparison.Ordinal)], k[(k.IndexOf('.', StringComparison.Ordinal) + 1)..])).ToList();

        if (missing.Count + extra.Count + allowed.Count == 0)
            return Check("permission_smoke", "pass", $"The baseline roles hold their {stored.Count} default grants; a person with no grant is denied the {probe.Count} sampled permissions.");
        var parts = new List<string>();
        if (missing.Count > 0) parts.Add($"missing {missing.Count}: {Named(missing)}");
        if (extra.Count > 0) parts.Add($"extra {extra.Count}: {Named(extra)}");
        if (allowed.Count > 0) parts.Add($"allowed to a person with no grant {allowed.Count}: {Named(allowed)}");
        return Check("permission_smoke", "fail", "Baseline role grants differ from the shipped defaults: " + string.Join("; ", parts) + ".");
    }

    private static string Named(IReadOnlyList<string> items) =>
        string.Join(", ", items.Take(NamedMax)) + (items.Count > NamedMax ? $" and {items.Count - NamedMax} more" : string.Empty);

    // ------------------------------------------------------------------------------------------------ pack_content_integrity

    private sealed record Shipped(string Resource, string PackCode, string Version, string ContentHash);

    private static readonly Lazy<IReadOnlyList<Shipped>> ShippedFiles = new(LoadShipped);

    private static IReadOnlyList<Shipped> LoadShipped()
    {
        var asm = typeof(InstallSelfChecksR3).Assembly;
        var list = new List<Shipped>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(PackResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var s = asm.GetManifestResourceStream(name);
            if (s is null) continue;
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            if (!root.TryGetProperty("pack", out var pack) || !pack.TryGetProperty("code", out var code) || !root.TryGetProperty("content", out var content)
                || !content.TryGetProperty("version", out var version)) continue;
            list.Add(new Shipped(name, code.GetString()!, version.GetString()!, Hash(CanonicalJson.Serialize(content))));
        }

        return list;
    }

    private static string Hash(string canonical) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    /// <summary>The SHA-256 of the canonical stored content without the keys the loader adds (pack_code, signed_key_id).</summary>
    public static string StoredContentHash(string storedContent)
    {
        var node = JsonNode.Parse(storedContent) as JsonObject ?? throw new JsonException("The stored pack content is not an object.");
        node.Remove("pack_code");
        node.Remove("signed_key_id");
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return Hash(CanonicalJson.Serialize(doc.RootElement));
    }

    private async Task<JsonObject> PackContentIntegrityAsync(CancellationToken ct)
    {
        var shipped = ShippedFiles.Value;
        var codes = shipped.Select(s => s.PackCode).Distinct().ToList();
        var rows = await (from v in db.Set<PackContentVersion>().AsNoTracking()
                          join p in db.Set<Pack>().AsNoTracking() on v.PackId equals p.Id
                          where codes.Contains(p.Code) && v.Content != null
                          select new { p.Code, v.Version, v.Content }).ToListAsync(ct);
        var checkedCount = 0;
        var mismatched = new List<string>();
        var imported = new List<string>();
        foreach (var row in rows.OrderBy(r => r.Code, StringComparer.Ordinal).ThenBy(r => r.Version, StringComparer.Ordinal))
        {
            var file = shipped.FirstOrDefault(s => s.PackCode == row.Code && s.Version == row.Version);
            if (file is null) continue; // a version this release does not ship (an earlier or a licensee version)
            var label = $"{row.Code} {row.Version}";
            if (JsonNode.Parse(row.Content!) is JsonObject o && o.ContainsKey("signed_key_id"))
            {
                imported.Add(label);
                continue;
            }

            checkedCount++;
            if (!string.Equals(StoredContentHash(row.Content!), file.ContentHash, StringComparison.Ordinal)) mismatched.Add(label);
        }

        var importedNote = imported.Count > 0 ? $" Imported from a signed file ({NotCheckedImported}): {Named(imported)}." : string.Empty;
        var result = mismatched.Count > 0
            ? Check("pack_content_integrity", "fail", $"The stored content differs from the shipped file of the same version: {Named(mismatched)}.{importedNote}")
            : Check("pack_content_integrity", "pass", (checkedCount == 0 ? "No shipped pack content version is loaded." : $"The stored content of {checkedCount} shipped pack version(s) matches the shipped files.") + importedNote);
        if (imported.Count > 0) result[NotCheckedImported] = new JsonArray([.. imported.Select(i => (JsonNode)JsonValue.Create(i)!)]);
        return result;
    }

    // ------------------------------------------------------------------------------------------------ credential_policy

    private async Task<JsonObject> CredentialPolicyAsync(CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == RegulatedRecords).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (packId is not { } id || !(await PackSwitchInForce.OnPackIdsAsync(db, today, ct)).Contains(id))
            return Check("credential_policy", "pass", "The regulated records pack is off; no credential review policy applies.");
        var periodic = await PackSettingReads.ResolveAsync(db, RegulatedRecords, null, PeriodicKey, today, ct);
        if (!periodic.Bool) return Check("credential_policy", "pass", "The periodic credential review mode is off.");
        var interval = await PackSettingReads.ResolveAsync(db, RegulatedRecords, null, AccessReviewIntervalKey, today, ct);
        return interval.Int is > 0
            ? Check("credential_policy", "pass", $"The periodic credential review mode is on with an access review every {interval.Int} days.")
            : Check("credential_policy", "warn", "The periodic credential review mode is on but no access review interval is set (regulated_records.access_review_interval_days).");
    }

    private static JsonObject Check(string code, string outcome, string detail) => new() { ["code"] = code, ["outcome"] = outcome, ["detail"] = detail };
}
