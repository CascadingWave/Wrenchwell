using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-19 (retention: back-stamp wording and the legal-hold existence check). Ruling RS: wording fix only; the
/// engine (RetentionService.BackStampAsync, RetentionStamper.StampAsync / LongestApplicableAsync) is unchanged and is PINNED here
/// (AC2); one new audit event is written by the approval (AC3); the hold existence check is already built and is pinned per scope
/// kind (AC4, AC5). Reached through HTTP, SQL text and the public RetentionService, so the file compiles before the event exists.
///
/// Assumptions encoded (QA; each lives here once):
/// B1. POST /records/proposals/{id}/approve writes ONE audit row 'records.retentionpolicy.backstamped' (entity retention_policy,
///     entity_id = the new policy id) in the approval's unit of work, right after the back-stamp, with new_value exactly
///     {record_type (code), policy_id, stamped (count stamped now), not_stamped_no_policy (count the stamper returned false for),
///     supported (false when the trigger event has no back-stamp column)}: ids and counts only.
/// B2. Setup that no API path writes (a record created before the policy's effective date, a record of a supported type that has no
///     stamp although a policy is in force) is one superuser statement with triggers off (R2.SuperExecWithoutTriggersAsync), the
///     existing pattern of RetentionTests; it never asserts product behaviour by itself.
/// B3. export_manifest (trigger created, column created_at) is the supported type; location (trigger closed) is the unsupported one.
/// B4. Hold refusals answer as the code reads today (RetentionService.PlaceHoldAsync): record and asset 404, user and
///     record_type_range 422; none writes a hold or a legal_hold.placed row.
/// </summary>
public sealed class R2bRetentionBackStampTests(TestDatabase fx)
{
    private const string BackStamped = "records.retentionpolicy.backstamped";
    private static readonly DateTimeOffset LongAgo = new(2020, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private Task<long> CountAsync(Guid org, string sql, params (string, object?)[] p) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    private Task<long> ManifestStampsAsync(Guid org, Guid id) =>
        CountAsync(org, "SELECT count(*) FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = 'export_manifest' AND s.record_id = @r", ("r", id));

    private Task<long> BackStampedRowsAsync(Guid org) => CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", BackStamped));

    private static async Task<Guid> ProposeAsync(ApiClient admin, Guid typeId, int value, string unit) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA R7 R2b back-stamp", effectiveFrom = (DateOnly?)null })))["id"]!);

    private static async Task<Guid> ApproveAsync(ApiClient approver, Guid proposal) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await approver.PostAsync($"/api/v1/records/proposals/{proposal}/approve", null)))["policyId"]!);

    private sealed record Three(ApprovalOrg O, Guid Before, Guid After, Guid Stamped, DateOnly? StampedUntil, Guid TypeId, Guid Proposal);

    /// <summary>
    /// A fresh organization and three export manifests: Before (created 2020, before every version's effective date, no default
    /// covers it), After (created today, no stamp yet) and Stamped (stamped under a 1-day v1). The v2 proposal (10 years, effective
    /// today) is returned NOT approved.
    /// </summary>
    private async Task<Three> ThreeRecordsAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        var typeId = await fx.RecordTypeIdAsync(org, RecordTypes.ExportManifest);

        var before = await R2.ExportUserAsync(admin, o.Org.TechId);
        var after = await R2.ExportUserAsync(admin, o.Org.TechId);
        var stamped = await R2.ExportUserAsync(admin, o.Org.TechId);
        Assert.Equal(0L, await ManifestStampsAsync(org, before)); // precondition: no policy yet, no stamp (D32)
        await fx.SuperExecWithoutTriggersAsync("UPDATE audit.export_manifest SET created_at = @t, requested_at = @t WHERE org_id = @o AND id = @id",
            ("t", LongAgo), ("o", org), ("id", before));

        await ApproveAsync(approver, await ProposeAsync(admin, typeId, 1, "day")); // v1 back-stamps After and Stamped, never Before
        Assert.Equal(0L, await ManifestStampsAsync(org, before)); // precondition: nothing covers a 2020 record
        Assert.Equal(1L, await ManifestStampsAsync(org, stamped));
        // setup (B2): After is a supported record with no stamp yet although a version is in force
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM rules.retention_stamp WHERE org_id = @o AND record_id = @r", ("o", org), ("r", after));
        Assert.Equal(0L, await ManifestStampsAsync(org, after));

        var proposal = await ProposeAsync(admin, typeId, 10, "year");
        return new Three(o, before, after, stamped, await fx.RetainUntilAsync(org, stamped), typeId, proposal);
    }

    // ================================================================================================ AC2 engine pinned

    [Fact] // CO-R7-19-AC2 (pin, engine unchanged by ruling): approving a LONGER override leaves a record older than the effective date unstamped and kept, stamps the unstamped newer one under the new version, and neither lengthens nor shortens an existing stamp
    public async Task CO_R7_19_AC2_GivenThreeRecords_WhenLongerOverrideApproved_ThenOnlyUnstampedNewerOneStamped()
    {
        var x = await ThreeRecordsAsync("r7-r2b-bs-ac2");
        var org = x.O.Org.OrgId;
        var today = await fx.TodayAsync(org);

        var policy = await ApproveAsync(await fx.Admin2Async(x.O), x.Proposal);

        Assert.Equal(0L, await ManifestStampsAsync(org, x.Before));
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @i", ("i", x.Before))); // kept, never deleted
        Assert.Equal(today.AddYears(10), await fx.RetainUntilAsync(org, x.After));
        Assert.Equal("2", (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT policy_version FROM rules.retention_stamp WHERE record_id = @r", ("r", x.After))))[0]);
        Assert.Equal(policy.ToString(), (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT policy_id FROM rules.retention_stamp WHERE record_id = @r", ("r", x.After))))[0]);
        Assert.Equal(x.StampedUntil, await fx.RetainUntilAsync(org, x.Stamped)); // not lengthened, not shortened
    }

    [Fact] // CO-R7-19-AC2 (pin): a record type with trigger 'closed' (location) is not back-stamped at all: approving its override adds no stamp, even for a closed location
    public async Task CO_R7_19_AC2_GivenClosedTriggerType_WhenOverrideApproved_ThenNoStampsAdded()
    {
        var (o, room) = await ClosedLocationAsync("r7-r2b-bs-closed");
        var org = o.Org.OrgId;
        var before = await LocationStampsAsync(org);

        await ApproveAsync(await fx.Admin2Async(o), await ProposeAsync(await fx.AdminAsync(o), await fx.RecordTypeIdAsync(org, "location"), 5, "year"));

        Assert.Equal(before, await LocationStampsAsync(org));
        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r", ("r", room)));
    }

    private Task<long> LocationStampsAsync(Guid org) =>
        CountAsync(org, "SELECT count(*) FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = 'location'");

    /// <summary>A fresh organization with one location (room) closed through the API while no location policy exists (so it has no stamp).</summary>
    private async Task<(ApprovalOrg O, Guid Room)> ClosedLocationAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await fx.StructureAsync(o, " " + Guid.NewGuid().ToString("N")[..4]);
        var admin = await fx.AdminAsync(o);
        var node = await R4.GetNodeAsync(admin, s.Room2);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{s.Room2}/close", new { reason = "Room vacated (R7 R2b)", rowVersion = (int)node["rowVersion"]! }));
        return (o, s.Room2);
    }

    // ================================================================================================ AC3 the approval audits what it stamped

    private async Task<JsonObject> BackStampedPayloadAsync(Guid org, Guid policy)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(new_value::text, '') FROM audit.audit_event
            WHERE action = @a AND (entity_id = @p OR new_value->>'policy_id' = @ps)
            """, ("a", BackStamped), ("p", policy), ("ps", policy.ToString())));
        Assert.True(rows.Count == 1, $"expected exactly one {BackStamped} row for policy {policy}, found {rows.Count} (RED today: the approval writes none)");
        return (JsonNode.Parse(rows[0]) as JsonObject)!;
    }

    private static void AssertIdsAndCountsOnly(JsonObject payload) =>
        Assert.Equal(["not_stamped_no_policy", "policy_id", "record_type", "stamped", "supported"], payload.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());

    [Fact] // CO-R7-19-AC3 (red): approving the override of a supported type writes one records.retentionpolicy.backstamped row with stamped 1, not_stamped_no_policy 1, supported true; ids and counts only
    public async Task CO_R7_19_AC3_GivenThreeRecords_WhenOverrideApproved_ThenBackStampedRowWithCounts()
    {
        var x = await ThreeRecordsAsync("r7-r2b-bs-ac3");
        var org = x.O.Org.OrgId;

        var policy = await ApproveAsync(await fx.Admin2Async(x.O), x.Proposal);

        var payload = await BackStampedPayloadAsync(org, policy);
        Assert.Equal(RecordTypes.ExportManifest, (string?)payload["record_type"]);
        Assert.Equal(policy.ToString(), (string?)payload["policy_id"]);
        Assert.Equal(1, (int)payload["stamped"]!);
        Assert.Equal(1, (int)payload["not_stamped_no_policy"]!);
        Assert.True((bool)payload["supported"]!);
        AssertIdsAndCountsOnly(payload);
    }

    [Fact] // CO-R7-19-AC3 (red): approving the override of a 'closed'-trigger type (location) writes one row with supported false and stamped 0
    public async Task CO_R7_19_AC3_GivenClosedTriggerType_WhenOverrideApproved_ThenBackStampedRowNotSupported()
    {
        var (o, _) = await ClosedLocationAsync("r7-r2b-bs-ac3c");
        var org = o.Org.OrgId;

        var policy = await ApproveAsync(await fx.Admin2Async(o), await ProposeAsync(await fx.AdminAsync(o), await fx.RecordTypeIdAsync(org, "location"), 5, "year"));

        var payload = await BackStampedPayloadAsync(org, policy);
        Assert.Equal("location", (string?)payload["record_type"]);
        Assert.False((bool)payload["supported"]!);
        Assert.Equal(0, (int)payload["stamped"]!);
        AssertIdsAndCountsOnly(payload);
    }

    [Fact] // CO-R7-19-AC3: a forced failure after the back-stamp rolls back the stamps, the new version and the audit row together (one unit of work); the proposal stays pending and approves normally afterwards
    public async Task CO_R7_19_AC3_GivenForcedFailureAfterStamp_WhenApproving_ThenStampsAndRowRolledBack()
    {
        var x = await ThreeRecordsAsync("r7-r2b-bs-roll");
        var org = x.O.Org.OrgId;
        var rows = await BackStampedRowsAsync(org);
        var versions = await CountAsync(org, "SELECT count(*) FROM rules.retention_policy WHERE record_type_id = @t AND scope = 'org_override'", ("t", x.TypeId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fx.RunAsync<bool>(org, async sp =>
        {
            await sp.GetRequiredService<RetentionService>().ApproveProposalAsync(x.Proposal);
            throw new InvalidOperationException("QA forced failure after the back-stamp");
        }));

        Assert.Equal(0L, await ManifestStampsAsync(org, x.After));
        Assert.Equal(rows, await BackStampedRowsAsync(org));
        Assert.Equal(versions, await CountAsync(org, "SELECT count(*) FROM rules.retention_policy WHERE record_type_id = @t AND scope = 'org_override'", ("t", x.TypeId)));

        // control: the same proposal approves through the API afterwards and writes its row then
        var policy = await ApproveAsync(await fx.Admin2Async(x.O), x.Proposal);
        Assert.Equal(1L, await ManifestStampsAsync(org, x.After));
        Assert.Equal(1, (int)(await BackStampedPayloadAsync(org, policy))["stamped"]!);
    }

    // ================================================================================================ AC4 a hold names a record of the caller's organization (pins)

    private sealed record Holds(ApprovalOrg A, ApprovalOrg B, ApiClient AdminA, Guid RecordA, Guid RecordB, Guid AssetA, Guid AssetB);

    private static readonly SemaphoreSlim HoldGate = new(1, 1);
    private static Holds? _holds;

    private async Task<Holds> HoldsAsync()
    {
        await HoldGate.WaitAsync();
        try
        {
            if (_holds is not null) return _holds;
            var a = await R2.OrgAsync(fx, "r7-r2b-hold-a");
            var b = await R2.OrgAsync(fx, "r7-r2b-hold-b");
            var adminA = await fx.AdminAsync(a);
            var sa = await fx.StructureAsync(a, " " + Guid.NewGuid().ToString("N")[..4]);
            var sb = await fx.StructureAsync(b, " " + Guid.NewGuid().ToString("N")[..4]);
            _holds = new Holds(a, b, adminA,
                await R2.ExportUserAsync(adminA, a.Org.TechId), await R2.ExportUserAsync(await fx.AdminAsync(b), b.Org.TechId),
                await fx.AssetAsync(a.Org.OrgId, sa.PumpClass, sa.Room1, "R2B-HOLD-A"), await fx.AssetAsync(b.Org.OrgId, sb.PumpClass, sb.Room1, "R2B-HOLD-B"));
            return _holds;
        }
        finally
        {
            HoldGate.Release();
        }
    }

    private Task<long> HoldRowsAsync(Guid org) => CountAsync(org, "SELECT count(*) FROM rules.legal_hold");

    private Task<long> PlacedRowsAsync(Guid org) => CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'legal_hold.placed'");

    private static object Hold(string kind, Guid? record = null, Guid? type = null) =>
        new { scopeKind = kind, scopeRecordId = record, scopeRecordTypeId = type, dateFrom = (DateOnly?)null, dateTo = (DateOnly?)null, reason = "QA R7 R2b hold existence" };

    public static TheoryData<string, string, int> Refused => new()
    {
        { "record", "foreign", 404 }, { "record", "random", 404 },
        { "asset", "foreign", 404 }, { "asset", "random", 404 },
        { "user", "foreign", 422 }, { "user", "random", 422 },
        { "record_type_range", "random", 422 },
    };

    [Theory] // CO-R7-19-AC4 (pin; E8/F119 built in Run 3 R6b, WOM-49 AC4): A's hold naming B's record, asset or user, or an unknown id or record type, is refused (404 or 422 as the code reads today), writes no hold and no legal_hold.placed row, and B's data is unchanged
    [MemberData(nameof(Refused))]
    public async Task CO_R7_19_AC4_GivenForeignOrUnknownTarget_WhenOrgAPlacesHold_ThenRefusedAndNothingWritten(string kind, string target, int status)
    {
        var x = await HoldsAsync();
        var (a, b) = (x.A.Org.OrgId, x.B.Org.OrgId);
        Guid? id = (kind, target) switch
        {
            ("record", "foreign") => x.RecordB,
            ("asset", "foreign") => x.AssetB,
            ("user", "foreign") => x.B.Org.TechId,
            _ => Guid.CreateVersion7(),
        };
        var body = kind == "record_type_range" ? Hold(kind, type: id) : Hold(kind, record: id);
        var (holdsA, placedA, holdsB) = (await HoldRowsAsync(a), await PlacedRowsAsync(a), await HoldRowsAsync(b));

        await R2.AssertStatusAsync((HttpStatusCode)status, await x.AdminA.PostAsync("/api/v1/records/holds", body));

        Assert.Equal(holdsA, await HoldRowsAsync(a));
        Assert.Equal(placedA, await PlacedRowsAsync(a));
        Assert.Equal(holdsB, await HoldRowsAsync(b));
    }

    public static TheoryData<string> Own => new() { "record", "asset", "user", "record_type_range" };

    [Theory] // CO-R7-19-AC4 control: A's own record, asset, user and a real record type are held (200) with one legal_hold.placed row each
    [MemberData(nameof(Own))]
    public async Task CO_R7_19_AC4_GivenOwnTarget_WhenOrgAPlacesHold_ThenPlacedAndAudited(string kind)
    {
        var x = await HoldsAsync();
        var a = x.A.Org.OrgId;
        var body = kind switch
        {
            "record" => Hold(kind, record: x.RecordA),
            "asset" => Hold(kind, record: x.AssetA),
            "user" => Hold(kind, record: x.A.Org.TechId),
            _ => Hold(kind, type: await fx.RecordTypeIdAsync(a, RecordTypes.ExportManifest)),
        };
        var placed = await PlacedRowsAsync(a);

        var id = Guid.Parse((string)(await R2.OkJsonAsync(await x.AdminA.PostAsync("/api/v1/records/holds", body)))["id"]!);

        Assert.Equal(placed + 1, await PlacedRowsAsync(a));
        Assert.Equal(1L, await CountAsync(a, "SELECT count(*) FROM audit.audit_event WHERE action = 'legal_hold.placed' AND entity_id = @h", ("h", id)));
    }

    // ================================================================================================ AC5 a hold still blocks purge; release is audited (sibling)

    [Fact] // CO-R7-19-AC5 (sibling pin): a record hold keeps a spam request through an executed purge; after the hold is released (by another person, with a reason) the next purge deletes it; legal_hold.placed and legal_hold.released carry the reasons
    public async Task CO_R7_19_AC5_GivenHeldSpamRequest_WhenPurgedThenReleasedAndPurgedAgain_ThenKeptThenDeleted()
    {
        await using var sink = new SmtpSink();
        var t = await Tq.SetupAsync(fx, "r7-r2b-hold-purge");
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        await Tq.ActOkAsync(t.Admin, k.Id, "spam", new { reason = "Bot text (R7 R2b)" });
        await fx.BackdateStampAsync(t.Org, k.Id, new DateOnly(2020, 1, 1));
        var hold = Guid.Parse((string)(await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/holds",
            new { scopeKind = "record", scopeRecordId = k.Id, reason = "QA claim about this request (R7)" })))["id"]!);

        await PurgeAsync(t, k.Id);
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", k.Id)));

        var view = await R2.OkJsonAsync(await t.Admin.GetAsync($"/api/v1/records/holds/{hold}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await t.Admin2.PostAsync($"/api/v1/records/holds/{hold}/release",
            new { reason = "Claim settled (R7)", rowVersion = (int)view["rowVersion"]! }));
        await PurgeAsync(t, k.Id);
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", k.Id)));

        Assert.Equal("QA claim about this request (R7)", (await fx.AsAppAsync(t.Org, c => Sql.RowsAsync(c,
            "SELECT reason FROM audit.audit_event WHERE action = 'legal_hold.placed' AND entity_id = @h", ("h", hold))))[0]);
        Assert.Equal("Claim settled (R7)", (await fx.AsAppAsync(t.Org, c => Sql.RowsAsync(c,
            "SELECT reason FROM audit.audit_event WHERE action = 'legal_hold.released' AND entity_id = @h", ("h", hold))))[0]);
    }

    /// <summary>The R3a purge flow (CommentRetentionTests.PurgeAsync): eligibility, a purge policy of the request's stamp type, dry run, second-person approval, execute.</summary>
    private async Task PurgeAsync(Tq.Ctx t, Guid request)
    {
        await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        var typeId = await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT record_type_id FROM rules.retention_stamp WHERE record_id = @r ORDER BY retain_until LIMIT 1", ("r", request)));
        // Developer R2b (disclosed test fix): one live purge policy per record type (CreatePurgePolicyAsync answers 409 "Open it instead"), so the
        // second purge of this test reuses the approved policy: run its preview again and execute
        var existing = await fx.AsAppAsync(t.Org, c => Sql.RowsAsync(c, "SELECT id::text || '|' || status FROM rules.purge_policy WHERE record_type_id = @t AND status <> 'withdrawn'", ("t", typeId)));
        if (existing.Count == 1 && existing[0].EndsWith("|approved", StringComparison.Ordinal))
        {
            var approvedId = existing[0].Split('|')[0];
            await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{approvedId}/preview", null));
            await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{approvedId}/execute", null));
            return;
        }

        var policyId = (string)(await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        var draft = await R2.OkJsonAsync(await t.Admin2.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await t.Admin2.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));
    }
}
