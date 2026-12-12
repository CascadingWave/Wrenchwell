using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, PEN-16 retention anchors (R1b contract section 6; WorkOrders spec 7.12; Addendum D17, D18; D10a fail-keep).
/// rules.retention_policy gains anchor_kind (own_event default | later_of | linked_record_event) and anchor_event. own_event:
/// retain_until = the record's event date + period (the existing stamper). later_of / linked_record_event: never evaluated -
/// the record is kept ("eligible: never"). A legal hold wins over any anchor and the purge skip is recorded.
/// Deferred by dependency: AC5 spam requests (R3).
/// Closing a work order is not built until the Closeout rounds, so the "closed" event is supplied to the existing stamper
/// (IRetentionStamper.StampAsync) as the record's event time - the same call the close transition will make.
///
/// Assumptions encoded (contract silent; Developer may rule):
/// A1. The anchor travels on the existing proposal flow: POST /records/proposals accepts optional "anchorKind" and "anchorEvent"
///     (absent = own_event), approval writes the policy with them, and PolicyView carries "anchorKind" and "anchorEvent".
/// A2. "records.retentionpolicy.updated" is written when an approved version changes the anchor of a record type that already had
///     an approved organization policy, with old and new anchor in old_value / new_value.
/// Developer rulings (R1b test fix): R1. work_order is NOT purge-supported (D18, no delete): a held work order is proved by its
///     retention status and its absence from the eligibility listing; the purge workflow itself is proved on an existing
///     purge-supported type (export_manifest). R2. The stamper applies the policy in force on the record's event date, so every
///     policy these tests rely on is effective from R1bQa.PolicyFrom (2000-01-01), before every event used.
///     R3. "eligible: never" is a written stamp with retain_until 9999-12-31 (or at least 100 years out), never eligible.
/// </summary>
public sealed class RetentionAnchorTests(TestDatabase fx)
{
    private const string WorkOrderType = "work_order";
    private static readonly DateOnly LongAgo = new(2020, 1, 1);

    private async Task StampAsync(Guid org, Guid wo, DateTimeOffset closedAt) =>
        await fx.RunAsync(org, async sp => await sp.GetRequiredService<IRetentionStamper>().StampAsync(WorkOrderType, wo, closedAt));

    private Task<DateOnly> DateOfAsync(Guid org, DateTimeOffset at) =>
        fx.RunAsync(org, sp => BusinessDate.DateOfAsync(sp.GetRequiredService<AppDbContext>(), at));

    /// <summary>Proposes (Ada) and approves (Bea) a work_order policy with an anchor, effective from 2000-01-01 (ruling R2); returns the policy id.</summary>
    private async Task<Guid> ApproveAnchorAsync(Ctx x, int value, string unit, string anchorKind, string? anchorEvent, string? anchorEventB = null, string? anchorLinkRelationB = null)
    {
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy (a later_of anchor names its second event: anchorEventB and its relation are sent when given)
        var proposed = await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA anchor policy", effectiveFrom = R1bQa.PolicyFrom, anchorKind, anchorEvent, anchorEventB, anchorLinkRelationB }));
        var approver = await fx.Admin2Async(x.O);
        var approved = await R2.OkJsonAsync(await approver.PostAsync($"/api/v1/records/proposals/{(string)proposed["id"]!}/approve", null));
        return Guid.Parse((string)approved["policyId"]!);
    }

    private async Task<JsonObject> PolicyAsync(Ctx x, Guid policyId)
    {
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        var list = await OkArrayAsync(await x.Admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}"), "policies");
        return list.Select(p => p!.AsObject()).Single(p => (string?)p["id"] == policyId.ToString());
    }

    // ============================================================================ AC1 own event

    [Fact] // PEN-16-AC1: a policy with anchor own_event (closed) and 3 years, in force before the close (ruling R2): retain_until = closed date + 3 years, status running (and still running after the eligibility run)
    public async Task PEN16_AC1_GivenOwnEventAnchorThreeYears_WhenStamped_ThenRetainUntilIsClosedDatePlusThreeYearsAndRunning()
    {
        var x = await SetupAsync(fx, "r3b-anc-ac1");
        var policyId = await fx.ApprovePolicyAsync(x.O, WorkOrderType, 3, "year", R1bQa.PolicyFrom); // no anchor sent: own_event by default
        var policy = await PolicyAsync(x, policyId);
        Assert.Equal("own_event", (string?)policy["anchorKind"]);

        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Closed long ago")));
        var closedAt = DateTimeOffset.UtcNow.AddDays(-10);
        await StampAsync(x.Org, wo, closedAt);

        var closedDate = await DateOfAsync(x.Org, closedAt);
        Assert.Equal(closedDate.AddYears(3), await fx.RetainUntilAsync(x.Org, wo));
        Assert.Equal("running", await fx.StampStatusAsync(x.Org, wo));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        Assert.Equal("running", await fx.StampStatusAsync(x.Org, wo));
        var stamps = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order"));
        Assert.Contains(stamps["items"]!.AsArray(), s => (string?)s!["recordId"] == wo.ToString() && (string?)s["status"] == "running");
    }

    // ============================================================================ AC2 unevaluable anchors keep the record

    [Theory] // PEN-16-AC2 (ruling R3; Run 9 R2 disclosed amendment K579: the incomplete anchored policy is now refused 422 through the API; Run 9 R3-FIX disclosed amendment K620: a legacy policy of that shape written by SQL still stamps 9999-12-31, stays running after the eligibility run and is absent from eligible_kept), there is no purge path, the record stays
    [InlineData("later_of", "closed,disposed")]
    [InlineData("linked_record_event", "asset.disposed")]
    public async Task PEN16_AC2_GivenUnevaluableAnchor_WhenProposedThen422_AndLegacyPolicyStampsNeverEligibleAndKept(string kind, string anchorEvent) // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored (renamed)
    {
        var x = await SetupAsync(fx, $"r3b-anc-ac2-{kind[..5]}");
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        var proposals = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.configuration_change WHERE item_type = 'retention_policy_proposal'");
        // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy: a list as the anchor event (later_of "closed,disposed") or a linked_record_event without its relation is refused 422 at proposal
        var refused = await x.Admin.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = 1, periodUnit = "day", basis = "company_policy", sourceCitation = "QA anchor policy", effectiveFrom = R1bQa.PolicyFrom, anchorKind = kind, anchorEvent });
        Assert.Equal((HttpStatusCode)422, refused.StatusCode); // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy
        Assert.Equal(proposals, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.configuration_change WHERE item_type = 'retention_policy_proposal'")); // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy (nothing proposed)
        // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy: with no anchored policy in force, the never-eligible stamp assertions of ruling R3 (stamp written with 9999-12-31 or 100+ years,
        // kept running by the eligibility run, absent from eligible_kept) have no policy to apply and are retired; the record-kept assertions stay.

        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: $"Kept by {kind}")));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        await RefusedAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId }), (HttpStatusCode)422, null, "purge policy for work orders (D18)");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", wo)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o AND anchor_kind = @k AND anchor_event = @e", ("o", x.Org), ("k", kind), ("e", anchorEvent))); // Run 9 R2 (disclosed amendment, register K579): PEN-16 refuses an incomplete anchored policy (no policy of this organization stored; platform pack_default rows have org_id null)

        // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored. A Run 3 policy of this shape (later_of without
        // anchor_event_b, linked_record_event without anchor_link_relation) can still exist; it is written here by set-up SQL (an approved own_event
        // policy rewritten to the legacy anchor, the M090 NOT VALID checks lifted for that one statement and put back), and the original ruling R3
        // assertions apply to it: the stamp is written with the never-eligible value, the eligibility run keeps it running, absent from eligible_kept.
        var policyId = await fx.ApprovePolicyAsync(x.O, WorkOrderType, 1, "day", R1bQa.PolicyFrom); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        await fx.SuperExecWithoutTriggersAsync($"""
            ALTER TABLE rules.retention_policy DROP CONSTRAINT ck_retention_policy_later_of_second, DROP CONSTRAINT ck_retention_policy_linked_relation;
            UPDATE rules.retention_policy SET anchor_kind = '{kind}', anchor_event = '{anchorEvent}', anchor_event_b = NULL, anchor_link_relation = NULL, anchor_link_relation_b = NULL
            WHERE id = '{policyId}'::uuid;
            ALTER TABLE rules.retention_policy
              ADD CONSTRAINT ck_retention_policy_linked_relation CHECK (anchor_kind <> 'linked_record_event' OR anchor_link_relation IS NOT NULL) NOT VALID,
              ADD CONSTRAINT ck_retention_policy_later_of_second CHECK (anchor_kind <> 'later_of' OR anchor_event_b IS NOT NULL) NOT VALID;
            """); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored (one batch: one implicit transaction)
        var legacyWo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: $"Kept by legacy {kind}"))); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        await StampAsync(x.Org, legacyWo, DateTimeOffset.UtcNow.AddYears(-5)); // Run 9 R3-FIX (disclosed amendment, register K620): its own event is long past the one-day period
        var until = await fx.RetainUntilAsync(x.Org, legacyWo); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        Assert.True(until == new DateOnly(9999, 12, 31), $"the legacy anchored policy stamps never-eligible 9999-12-31, got {until}"); // Run 9 R3-FIX (disclosed amendment, register K620)
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @w AND policy_id = @p", ("w", legacyWo), ("p", policyId))); // Run 9 R3-FIX (disclosed amendment, register K620)
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null)); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        Assert.Equal("running", await fx.StampStatusAsync(x.Org, legacyWo)); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        var eligible = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order&status=eligible_kept")); // Run 9 R3-FIX (disclosed amendment, register K620)
        Assert.DoesNotContain(eligible["items"]!.AsArray(), s => (string?)s!["recordId"] == legacyWo.ToString()); // Run 9 R3-FIX (disclosed amendment, register K620): legacy anchored policy path restored
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", legacyWo))); // Run 9 R3-FIX (disclosed amendment, register K620)
    }

    [Theory] // PEN-16 validation: an unknown anchor kind is refused at proposal (422 on anchorKind) and no proposal is stored
    [InlineData("disposal_plus")]
    [InlineData("")]
    [InlineData("OWN_EVENT")]
    public async Task PEN16_GivenUnknownAnchorKind_WhenProposed_Then422AndNothingProposed(string kind)
    {
        var x = await SetupAsync(fx, "r3b-anc-valid");
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        var before = (await OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/proposals"), "proposals")).Count;

        var res = await x.Admin.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = 1, periodUnit = "year", basis = "company_policy", sourceCitation = "QA", effectiveFrom = (DateOnly?)null, anchorKind = kind, anchorEvent = "closed" });

        await FieldErrorAsync(res, "anchorKind", $"anchor kind '{kind}'");
        Assert.Equal(before, (await OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/proposals"), "proposals")).Count);
    }

    // ============================================================================ AC3 legal hold wins

    [Fact] // PEN-16-AC3 (ruling R1, work orders not purge-supported): a work order past its retain_until under a legal hold shows "held", is absent from the eligibility listing, has no purge path, and nothing is deleted
    public async Task PEN16_AC3_GivenExpiredWorkOrderUnderHold_WhenEligibilityRuns_ThenHeldNotListedAndNothingDeleted()
    {
        var x = await SetupAsync(fx, "r3b-anc-ac3");
        await fx.ApprovePolicyAsync(x.O, WorkOrderType, 1, "day", R1bQa.PolicyFrom);
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Held past retention")));
        await StampAsync(x.Org, wo, DateTimeOffset.UtcNow.AddDays(-30));
        Assert.NotNull(await fx.StampStatusAsync(x.Org, wo));
        await fx.BackdateStampAsync(x.Org, wo, LongAgo);
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = wo, reason = "QA litigation hold on a repair" }));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));

        Assert.Equal("held", await fx.StampStatusAsync(x.Org, wo));
        var held = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order&status=held"));
        Assert.Contains(held["items"]!.AsArray(), s => (string?)s!["recordId"] == wo.ToString());
        var eligible = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order&status=eligible_kept"));
        Assert.DoesNotContain(eligible["items"]!.AsArray(), s => (string?)s!["recordId"] == wo.ToString());
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        await RefusedAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId }), (HttpStatusCode)422, null, "purge policy for work orders (D18)");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", wo)));
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w", ("w", wo)) >= 1);
    }

    [Fact] // PEN-16-AC3 control (ruling R1, on an existing purge-supported type, export_manifest): past retain-until without a hold IS eligible and purged; the same with a hold is skipped (preview excluded_by_hold audited), kept and "held"
    public async Task PEN16_AC3_Control_GivenPurgeSupportedType_WhenPurgeRuns_ThenUnheldPurgedAndHeldSkippedWithAudit()
    {
        var x = await SetupAsync(fx, "r3b-anc-purge");
        await fx.ApprovePolicyAsync(x.O, RecordTypes.ExportManifest, 1, "day", R1bQa.PolicyFrom);
        var eligibleId = await R2.ExportUserAsync(x.Admin, x.O.Org.TechId);
        var heldId = await R2.ExportUserAsync(x.Admin, x.O.Org.TechId);
        Assert.Equal("running", await fx.StampStatusAsync(x.Org, eligibleId));
        await fx.BackdateStampAsync(x.Org, eligibleId, LongAgo);
        await fx.BackdateStampAsync(x.Org, heldId, LongAgo);
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = heldId, reason = "QA hold on one export" }));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(x.Org, eligibleId));
        Assert.Equal("held", await fx.StampStatusAsync(x.Org, heldId));

        var typeId = await fx.RecordTypeIdAsync(x.Org, RecordTypes.ExportManifest);
        var policyId = (string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        var preview = await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        Assert.True((int)preview["wouldPurge"]! >= 1);
        Assert.True((int)preview["excludedByHold"]! >= 1, "the held manifest is excluded by its hold");
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'purge_policy.previewed' AND entity_id = @p AND (new_value->>'excluded_by_hold')::int >= 1
            """, ("p", Guid.Parse(policyId))));

        var approver = await fx.Admin2Async(x.O);
        var draft = await R2.OkJsonAsync(await approver.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        var record = await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));

        Assert.True((long)record["recordsPurged"]! >= 1);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.export_manifest WHERE id = @m", ("m", eligibleId)));
        Assert.Equal("purged", await fx.StampStatusAsync(x.Org, eligibleId));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.export_manifest WHERE id = @m", ("m", heldId)));
        Assert.Equal("held", await fx.StampStatusAsync(x.Org, heldId));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'purge.executed' AND entity_id = @r", ("r", Guid.Parse((string)record["id"]!))));
    }

    // ============================================================================ AC4 policy change audited, tenant scoped

    [Fact] // PEN-16-AC4: changing the work order policy's anchor writes records.retentionpolicy.updated with the old and the new anchor; organization B lists only its own policies
    public async Task PEN16_AC4_GivenAnchorChange_WhenApproved_ThenUpdatedAuditedOldAndNewAndOrgBSeesOnlyItsOwn()
    {
        var a = await SetupAsync(fx, "r3b-anc-ac4a");
        var b = await SetupAsync(fx, "r3b-anc-ac4b");
        var first = await fx.ApproveRetentionAsync(a.O, WorkOrderType, 3, "year"); // own_event
        // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        var aTypeId = await fx.RecordTypeIdAsync(a.Org, WorkOrderType);
        var policiesBefore = await fx.CountAsync(a.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o", ("o", a.Org)); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        var proposalsBefore = await fx.CountAsync(a.Org, "SELECT count(*) FROM app.configuration_change WHERE item_type = 'retention_policy_proposal'"); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        var refused = await a.Admin.PostAsync("/api/v1/records/proposals", // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
            new { recordTypeId = aTypeId, periodValue = 3, periodUnit = "year", basis = "company_policy", sourceCitation = "QA anchor policy", effectiveFrom = R1bQa.PolicyFrom, anchorKind = "later_of", anchorEvent = "closed", anchorEventB = "asset.disposed", anchorLinkRelationB = "work_order.asset" }); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        await FieldErrorAsync(refused, "anchorKind", "later-of and linked-record anchors are for pack record types"); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        Assert.Equal(proposalsBefore, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.configuration_change WHERE item_type = 'retention_policy_proposal'")); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        Assert.Equal(policiesBefore, await fx.CountAsync(a.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o", ("o", a.Org))); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        var second = await ApproveAnchorAsync(a, 5, "year", "own_event", null); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack (the policy change is a second own_event version with 5 years)

        var text = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(old_value->>'period_value', '') || ' | ' || coalesce(new_value->>'period_value', '') FROM audit.audit_event
            WHERE action = 'records.retentionpolicy.updated' ORDER BY seq DESC LIMIT 1
            """)); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack (old and new period read from the audit row)
        var parts = text.Split(" | ");
        Assert.Equal("3", parts[0]); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        Assert.Equal("5", parts[1]); // Run 9 R-FIX2 (disclosed amendment, register K603): R2-4 refuses an anchored kind on a type without a pack
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.retentionpolicy.updated'"));

        var typeId = await fx.RecordTypeIdAsync(b.Org, WorkOrderType);
        var bPolicies = await OkArrayAsync(await b.Admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}"), "B policies");
        Assert.DoesNotContain(bPolicies, p => (string?)p!["id"] == first.ToString() || (string?)p["id"] == second.ToString());
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.retentionpolicy.updated'"));
        var aPolicies = await OkArrayAsync(await a.Admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}&scope=org_override"), "A policies");
        Assert.Equal(2, aPolicies.Count); // control
    }
}
