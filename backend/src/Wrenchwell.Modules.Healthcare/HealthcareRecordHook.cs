using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R1 (HCF-12, HCF-18; F1526): the record rules of the Healthcare pack types, through the generic record hook (core never names a
/// record type):
/// <list type="bullet">
/// <item>hcf_emergency_supply: a location is required and has at most ONE open marking (409 record_exists, the second user adds an addendum);
/// the check runs under a transaction advisory lock of (organization, location) so two people at once get one record (HCF-12-AC6). The source
/// asset, when given, is an asset of a Healthcare pack class or carries a Healthcare pack flag (an id the caller cannot see is the unknown 404).</item>
/// <item>hcf_outside_party_test: a failed result opens one follow-up work order from the pack template on the record's asset, linked to the
/// record (HCF-18-AC4); the "Accepted by" signature needs the report attached (422 report, HCF-18-AC3).</item>
/// </list>
/// </summary>
public sealed class HealthcareRecordHook(AppDbContext db, HealthcarePackIdentity pack, IServiceProvider services, RemoteSignContext remote) : IPackRecordTypeHook
{
    public bool Handles(string recordTypeCode) => recordTypeCode is HcfCodes.EmergencySupply or HcfCodes.OutsidePartyTest or HcfR2Codes.Impairment;

    public async Task<string?> PrepareCreateAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(fields);
        // review fix (FX1-4): a failed outside-party test needs the asset tested (its follow-up order) BEFORE the insert work
        if (c.RecordTypeCode == HcfCodes.OutsidePartyTest)
        {
            if (string.Equals(Text(fields, "result"), "fail", StringComparison.Ordinal) && c.AssetId is null && !Guid.TryParse(Text(fields, "asset"), out _))
                throw new ValidationException("assetId", "A failed test needs the asset tested, so its follow-up work order can be opened.");
            return null;
        }

        if (c.RecordTypeCode != HcfCodes.EmergencySupply) return null;
        if (c.LocationNodeId is not { } location) throw new ValidationException("locationNodeId", "Choose the location this marking is for.");
        if (Text(fields, "source_asset") is { } sourceText)
        {
            if (!Guid.TryParse(sourceText, out var sourceAsset) || !await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == sourceAsset, ct)) throw new NotFoundException("Asset");
            if (!await LifeSafetyAssetAsync(sourceAsset, ct))
                throw new CodedException(422, HcfErrorCodes.NotLifeSafetyAsset, "The source must be a life-safety asset (a class of the pack or an asset carrying the pack's flag).",
                    new Dictionary<string, object?> { ["field"] = "source_asset" });
        }

        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // one open marking per location: the lock orders two creates of the same location; the second sees the first and is refused
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"hcf_supply:" + org.ToString("N") + ":" + location.ToString("N")}, 0))", ct);
        var open = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == HcfCodes.EmergencySupply && r.LocationNodeId == location && r.ClosedAt == null
                          select (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (open is { } existing)
            throw new CodedException(409, HcfErrorCodes.RecordExists, "This location already has an open marking. Add an addendum to it instead.",
                new Dictionary<string, object?> { ["record_id"] = existing });
        return null;
    }

    public async Task CreatedAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.RecordTypeCode != HcfCodes.OutsidePartyTest || c.RecordId is not { } recordId) return;
        if (!string.Equals(Text(c.Fields, "result"), "fail", StringComparison.Ordinal)) return;
        var assetId = c.AssetId ?? Guid.Parse(Text(c.Fields, "asset")!); // checked in PrepareCreateAsync (FX1-4)
        var orders = services.GetService(typeof(IPackWorkOrders)) as IPackWorkOrders ?? throw new InvalidOperationException("IPackWorkOrders is not registered.");
        var keyed = services.GetService(typeof(IKeyedPackRecords)) as IKeyedPackRecords ?? throw new InvalidOperationException("IKeyedPackRecords is not registered.");
        var order = await orders.CreateFromTemplateAsync(pack.PackCode, HcfCodes.OutsideTestFollowUpTemplate, assetId, null, Ids.New(), ct);
        await keyed.LinkAsync(recordId, "work_order", order.Id, "follow_up", ct);
    }

    public async Task<IReadOnlyDictionary<string, string?>?> PrepareFinalSignAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.RecordTypeCode == HcfR2Codes.Impairment) return await ImpairmentFinalSignAsync(c, ct);
        if (c.RecordTypeCode == HcfCodes.OutsidePartyTest && Text(c.Fields, "report") is null)
            throw new CodedException(422, "fields_invalid", "Attach the outside party's report before accepting it.",
                new Dictionary<string, object?> { ["field"] = "report", ["errors"] = new Dictionary<string, string[]> { ["report"] = ["Attach the report before accepting."] } });
        return null;
    }

    /// <summary>
    /// Run 13b R2 (HCF-24-AC4, spec 4.3): the sign-off preconditions of an impairment (status restored; a restoration_test link to an inspection
    /// record or a closed pack record), then the final derived facts written from the STORED instants (never receipt time) into the record
    /// before it locks, and healthcare.impairment.restoration_signed and closed in the signing transaction.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string?>?> ImpairmentFinalSignAsync(PackRecordHookContext c, CancellationToken ct)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == c.RecordId, ct);
        if (row.Status != HcfR2Codes.StatusRestored)
            throw new CodedException(422, HcfR2Errors.PreconditionFailed, "The restoration is recorded before the sign-off.", new Dictionary<string, object?> { ["precondition"] = "restored" });
        var links = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.Role == HcfR2Codes.LinkRestorationTest && l.EndedAt == null)
            .Select(l => new { l.LinkKind, l.TargetId }).ToListAsync(ct);
        var linked = false;
        // the restoration entry's recording instant (database clock, the same clock as the test record's created_at): a test recorded before it cannot verify it
        DateTimeOffset? restoredAt = await db.Set<PackRecordEntry>().AsNoTracking()
            .Where(e => e.PackRecordId == row.Id && e.EntryKind == HcfR2Codes.EntryRestoration && e.Status == "recorded").OrderByDescending(e => e.Seq)
            .Select(e => (DateTimeOffset?)e.CreatedAt).FirstOrDefaultAsync(ct);
        foreach (var l in links)
        {
            // review fix (FX2 nit): the target exists, is a test or check (an outside-party test record, closed; or an inspection record), and was
            // made at or after the restoration (a test before it cannot verify it)
            if (l.LinkKind == "pack_record")
            {
                linked |= await (from r in db.Set<PackRecord>().AsNoTracking()
                                 join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                 where r.Id == l.TargetId && r.ClosedAt != null && t.Code == HcfCodes.OutsidePartyTest && (restoredAt == null || r.CreatedAt >= restoredAt)
                                       // Gate 4 fix (CSE-14): the test concerns the impaired system: its asset, or (no asset named) the same site
                                       && (row.AssetId != null ? r.AssetId == row.AssetId : r.SiteId == row.SiteId)
                                 select r.Id).AnyAsync(ct);
            }
            else if (l.LinkKind == "inspection")
            {
                var since = restoredAt ?? new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
                linked |= await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT 1 FROM app.inspection_record i JOIN app.work_order w ON w.org_id = i.org_id AND w.id = i.work_order_id
                                   WHERE i.id = {l.TargetId} AND i.created_at >= {since}
                                     AND (({row.AssetId}::uuid IS NOT NULL AND i.asset_id = {row.AssetId}) OR ({row.AssetId}::uuid IS NULL AND w.site_id = {row.SiteId}))) AS "Value"
                    """).SingleAsync(ct);
            }
        }

        if (!linked)
            throw new CodedException(422, HcfR2Errors.PreconditionFailed, "Link the test or check of the restored system (role restoration_test) before the sign-off.",
                new Dictionary<string, object?> { ["precondition"] = "restoration_test" });
        var f = c.Fields;
        if (ImpairmentService.Instant(f.GetValueOrDefault("start_at")) is not { } start)
            throw new CodedException(422, HcfR2Errors.PreconditionFailed, "The record has no shutdown time.", new Dictionary<string, object?> { ["precondition"] = "start_at" });
        var restored = ImpairmentService.Instant(f.GetValueOrDefault("restored_at")) ?? start;
        var limit = ImpairmentService.Int(f.GetValueOrDefault("limit_hours_applied")) ?? 0;
        var writes = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (limit > 0)
        {
            var e = Wrenchwell.Modules.Calculations.ImpairmentElapsedMath.Compute(start, restored, restored, limit);
            // Gate 4 fix (CSE-6): a record already over the limit (the breached clock at restoration) stays over it at the sign-off
            if (f.GetValueOrDefault("over_limit") == "true") e = e with { OverLimit = true };
            var responded = await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(x => x.PackRecordId == row.Id && x.EntryKind == HcfR2Codes.EntryResponse && x.Status == "recorded", ct);
            writes["elapsed_seconds"] = e.ElapsedSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            writes["over_limit"] = e.OverLimit ? "true" : "false";
            writes["limit_passed_no_response"] = e.OverLimit && !responded ? "true" : "false";
            if (!responded && !e.OverLimit) writes["response_value"] = HcfR2Codes.DerivedNotRequired;
        }

        return writes; // no audit row here: FinalSignedAsync writes them once the signature is stored (REF-48-AC3)
    }

    /// <summary>
    /// HCF-24 (D3), HCF-25: after the final signature of an impairment: the sign-off with its mode (slot, or remote_on_call with the method,
    /// reason and instant of the remote route), then the close with the derived values as signed.
    /// </summary>
    public async Task FinalSignedAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.RecordTypeCode != HcfR2Codes.Impairment || c.RecordId is not { } recordId) return;
        var audit = services.GetService(typeof(Wrenchwell.Modules.Audit.Contracts.IAuditWriter)) as Wrenchwell.Modules.Audit.Contracts.IAuditWriter
                    ?? throw new InvalidOperationException("IAuditWriter is not registered.");
        var f = c.Fields;
        var derived = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var k in new[] { "elapsed_seconds", "over_limit", "limit_passed_no_response", "response_value" })
            if (f.GetValueOrDefault(k) is { } v) derived[k] = v;
        await audit.WriteAsync(new Wrenchwell.Modules.Audit.Contracts.AuditEntry(HcfR2Events.RestorationSigned, "pack_record", recordId, null,
            new { verification_mode = remote.Method is null ? "slot" : "remote_on_call", signer = c.ActorId, method = remote.Method, at = remote.At }, remote.Reason,
            SiteId: c.SiteId), ct);
        await audit.WriteAsync(new Wrenchwell.Modules.Audit.Contracts.AuditEntry(HcfR2Events.Closed, "pack_record", recordId, new { status = HcfR2Codes.StatusRestored },
            new { status = HcfR2Codes.StatusClosed, signer = c.ActorId, derived }, null, SiteId: c.SiteId), ct);
    }

    /// <summary>An asset of a class the pack provisioned, or one carrying a live flag of the pack.</summary>
    private async Task<bool> LifeSafetyAssetAsync(Guid assetId, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == pack.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return false;
        var inClass = await (from x in db.Set<Asset>().AsNoTracking()
                             join cl in db.Set<AssetClass>().AsNoTracking() on x.AssetClassId equals cl.Id
                             where x.Id == assetId && cl.PackId == packId
                             select x.Id).AnyAsync(ct);
        if (inClass) return true;
        return await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                      join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                      where f.AssetId == assetId && f.ClearedAt == null && d.PackId == packId
                      select f.Id).AnyAsync(ct);
    }

    internal static string? Text(IReadOnlyDictionary<string, string?> fields, string code) =>
        fields.GetValueOrDefault(code)?.Trim() is { Length: > 0 } v ? v : null;
}
