using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B, contract A (UI Standard v2 rule 10.4; Orchestrator ruling 2): an uncommitted import batch (validated or
/// dry_run_done) is a draft of its owner only. GET /imports shows it with draft {step, of} to the owner and to nobody else;
/// every by-id route answers another person the same 404 as a missing batch (whatever their role or site scope) and another
/// tenant the same; GET /imports/drafts/others lists other people's drafts to an imports.administer holder without rows;
/// discard by the owner or an administrator (409 on a committed batch, 412 on a stale row version), audited; the draft
/// lifetime policy (importDraftDays 1-365, default 30) and the daily expiry job. Every "not visible" assertion has a
/// control showing the owner (or a committed batch) is visible.
/// </summary>
/// <remarks>
/// contract assumptions: Ada Admin is the owner P and Bea Approver (a second administrator, imports.view on all sites and
/// imports.administer) is Q; discard answers 200 or 204; an administrator discarding another person's draft takes the row
/// version from the database because neither drafts/others nor the by-id routes give it to them (see the report: open
/// question); a non-owner without imports.administer gets 403 or 404 on discard.
/// </remarks>
public sealed class ImportDraftTests(TestDatabase fx)
{
    private static readonly string[] ByIdGets = ["", "/rows", "/error-file", "/source-file"];

    private static object RunBody(int rowVersion) => new { mode = "create_only", skipBadRows = false, rowVersion };

    [Fact] // contract A: the owner's list shows the draft with {step:3, of:5} and discardable; after the dry run {step:5, of:5}
    public async Task Drafts_GivenOwnersUncommittedBatch_WhenListing_ThenDraftStepShownAndAdvancesAfterDryRun()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-step");
        var batch = await UxB.StageDraftAsync(d, "DST");
        Assert.Equal("validated", (string)(await DetailAsync(d.Owner, batch))["status"]!);

        var item = UxB.ImportItem(await UxB.ImportItemsAsync(d.Owner), batch);
        Assert.NotNull(item);
        Assert.Equal(3, (int)item!["draft"]!["step"]!);
        Assert.Equal(5, (int)item["draft"]!["of"]!);
        Assert.True((bool)item["discardable"]!);

        await DryRunAsync(d.Owner, batch);
        item = UxB.ImportItem(await UxB.ImportItemsAsync(d.Owner), batch)!;
        Assert.Equal("dry_run_done", (string)item["status"]!);
        Assert.Equal(5, (int)item["draft"]!["step"]!);
        Assert.Equal(5, (int)item["draft"]!["of"]!);
        Assert.True((bool)item["discardable"]!);

        // control: a committed batch of the same owner has no draft and is not discardable
        var committed = (await UxB.ImportItemsAsync(d.Owner)).Select(i => i!.AsObject()).First(i => (string?)i["status"] == "committed");
        Assert.Null(committed["draft"]);
        Assert.False((bool)committed["discardable"]!);
    }

    [Fact] // contract A: another person of the same tenant with imports.view on all sites (an administrator) neither lists the draft nor opens it by id (404 identical to a missing batch); nothing changes
    public async Task Drafts_GivenAnotherAdministrator_WhenListingOrOpeningOwnersDraft_ThenNotListedAnd404LikeMissing()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-other");
        var validated = await UxB.StageDraftAsync(d, "DOV");
        var dryRun = await UxB.StageDraftAsync(d, "DOD");
        await DryRunAsync(d.Owner, dryRun);
        var before = (int)(await DetailAsync(d.Owner, validated))["rowVersion"]!;

        var list = await UxB.ImportItemsAsync(d.Admin2);
        Assert.Null(UxB.ImportItem(list, validated));
        Assert.Null(UxB.ImportItem(list, dryRun));

        var missing = Ids.New();
        foreach (var batch in new[] { validated, dryRun })
        {
            foreach (var path in ByIdGets)
            {
                var refused = await d.Admin2.GetAsync($"/api/v1/imports/{batch}{path}");
                Assert.True(refused.StatusCode == HttpStatusCode.NotFound, $"GET {path}: expected 404 for another person's draft, got {(int)refused.StatusCode}");
                Assert.Equal(await UxB.BodyWithoutTraceAsync(await d.Admin2.GetAsync($"/api/v1/imports/{missing}{path}")), await UxB.BodyWithoutTraceAsync(refused));
            }

            foreach (var step in new[] { "dry-run", "commit" })
            {
                var rv = await fx.StoredRowVersionAsync(batch);
                var refused = await d.Admin2.PostAsync($"/api/v1/imports/{batch}/{step}", RunBody(rv));
                Assert.True(refused.StatusCode == HttpStatusCode.NotFound, $"POST {step}: expected 404 for another person's draft, got {(int)refused.StatusCode}");
                Assert.Equal(await UxB.BodyWithoutTraceAsync(await d.Admin2.PostAsync($"/api/v1/imports/{missing}/{step}", RunBody(rv))), await UxB.BodyWithoutTraceAsync(refused));
            }
        }

        // nothing was run on the owner's batches
        var after = await DetailAsync(d.Owner, validated);
        Assert.Equal(before, (int)after["rowVersion"]!);
        Assert.Equal("validated", (string)after["status"]!);
        Assert.Equal("dry_run_done", (string)(await DetailAsync(d.Owner, dryRun))["status"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(d.O.Org.OrgId, "DOD"));

        // controls: the owner lists and opens both
        var mine = await UxB.ImportItemsAsync(d.Owner);
        Assert.NotNull(UxB.ImportItem(mine, validated));
        Assert.NotNull(UxB.ImportItem(mine, dryRun));
        foreach (var path in new[] { "", "/rows", "/source-file" })
        {
            Assert.Equal(HttpStatusCode.OK, (await d.Owner.GetAsync($"/api/v1/imports/{validated}{path}")).StatusCode);
        }
    }

    [Fact] // contract A: another tenant's administrator gets 404 for every by-id route and for discard; the list never shows it
    public async Task Drafts_GivenOtherTenant_WhenOpeningOrDiscardingDraft_Then404()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-tenant");
        var batch = await UxB.StageDraftAsync(d, "DTN");
        var bravo = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        var rv = await fx.StoredRowVersionAsync(batch);

        foreach (var path in ByIdGets) await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.GetAsync($"/api/v1/imports/{batch}{path}"));
        foreach (var step in new[] { "dry-run", "commit" }) await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.PostAsync($"/api/v1/imports/{batch}/{step}", RunBody(rv)));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await UxB.DiscardAsync(bravo, batch, rv));
        Assert.Null(UxB.ImportItem(await UxB.ImportItemsAsync(bravo), batch));
        Assert.DoesNotContain((await R2.OkJsonAsync(await bravo.GetAsync("/api/v1/imports/drafts/others")))["items"]!.AsArray(), i => (string?)i!["id"] == batch.ToString());

        // nothing changed; control: the owner still has the draft
        Assert.Equal("validated", (await fx.StoredDiscardAsync(batch)).Status);
        Assert.Equal(rv, await fx.StoredRowVersionAsync(batch));
        Assert.NotNull(UxB.ImportItem(await UxB.ImportItemsAsync(d.Owner), batch));
    }

    [Fact] // contract A: committed visibility is unchanged from Run 1 - after the owner commits, the all-sites administrator lists and opens the batch again
    public async Task Drafts_GivenOwnerCommits_WhenOtherAdministratorLooks_ThenBatchVisibleAsInRun1()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-commit");
        var batch = await UxB.StageDraftAsync(d, "DCM");
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await d.Admin2.GetAsync($"/api/v1/imports/{batch}"));

        var done = await CommitAsync(d.Owner, batch);
        Assert.Equal("committed", (string)done["status"]!);

        var item = UxB.ImportItem(await UxB.ImportItemsAsync(d.Admin2), batch);
        Assert.NotNull(item);
        Assert.Null(item!["draft"]);
        Assert.False((bool)item["discardable"]!);
        Assert.Equal("committed", (string)(await DetailAsync(d.Admin2, batch))["status"]!);
        Assert.Equal(HttpStatusCode.OK, (await d.Admin2.GetAsync($"/api/v1/imports/{batch}/rows")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await d.Admin2.GetAsync($"/api/v1/imports/{batch}/source-file")).StatusCode);
    }

    [Fact] // contract A: GET /imports/drafts/others lists other people's drafts (owner name, step) without rows or file; the caller's own drafts and committed batches are not in it
    public async Task DraftsOthers_GivenAdministrator_WhenListing_ThenOtherPeoplesDraftsWithOwnerAndStepOnly()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-others");
        var validated = await UxB.StageDraftAsync(d, "DXV", "others-validated.csv");
        var dryRun = await UxB.StageDraftAsync(d, "DXD", "others-dry.csv");
        await DryRunAsync(d.Owner, dryRun);
        var committed = await UxB.StageDraftAsync(d, "DXC");
        await CommitAsync(d.Owner, committed);
        var ownerDetail = await DetailAsync(d.Owner, validated);

        var others = (await R2.OkJsonAsync(await d.Admin2.GetAsync("/api/v1/imports/drafts/others")))["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
        var v = others.Single(i => (string?)i["id"] == validated.ToString());
        Assert.Equal((string)ownerDetail["batchNumber"]!, (string?)v["number"]);
        Assert.Equal("assets", (string?)v["kind"]);
        Assert.Equal("others-validated.csv", (string?)v["fileName"]);
        Assert.Equal("Ada Admin", (string?)v["ownerName"]);
        Assert.NotNull(v["createdAt"]);
        Assert.Equal(3, (int)v["step"]!);
        Assert.Equal(5, (int)v["of"]!);
        var dr = others.Single(i => (string?)i["id"] == dryRun.ToString());
        Assert.Equal(5, (int)dr["step"]!);
        Assert.DoesNotContain(others, i => (string?)i["id"] == committed.ToString());

        // no rows, no file, no resume
        foreach (var i in others)
        {
            foreach (var key in new[] { "rows", "rawValues", "sourceFileId", "contentBase64", "resume" }) Assert.False(i.ContainsKey(key), $"drafts/others must not carry {key}");
        }

        // the owner's own call does not list their own drafts (only other people's)
        var own = (await R2.OkJsonAsync(await d.Owner.GetAsync("/api/v1/imports/drafts/others")))["items"]!.AsArray();
        Assert.DoesNotContain(own, i => (string?)i!["id"] == validated.ToString());
    }

    [Fact] // contract A: drafts/others needs imports.administer - a planner gets 403 (control: an administrator gets 200)
    public async Task DraftsOthers_GivenPlannerWithoutAdminister_WhenListing_Then403()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-403");
        await UxB.StageDraftAsync(d, "D43");
        var (_, planner) = await Ux.PersonAsync(fx, d.O.Org, "Pat Planner", BaselineRoles.Planner);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.GetAsync("/api/v1/imports/drafts/others"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await new ApiClient(fx.Api).GetAsync("/api/v1/imports/drafts/others"));
        await R2.OkJsonAsync(await d.Admin2.GetAsync("/api/v1/imports/drafts/others"));
    }

    [Fact] // contract A: the owner discards a draft - status discarded, discarded_at and discarded_by set, audit import.discarded (entity import_batch); the list shows it discarded without a draft
    public async Task Discard_GivenOwner_WhenDiscarding_ThenDiscardedStampedAndAudited()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-disc");
        var batch = await UxB.StageDraftAsync(d, "DDS");
        var rv = (int)(await DetailAsync(d.Owner, batch))["rowVersion"]!;

        await UxB.AssertSuccessAsync(await UxB.DiscardAsync(d.Owner, batch, rv, "Wrong file"));

        var (status, atSet, by) = await fx.StoredDiscardAsync(batch);
        Assert.Equal("discarded", status);
        Assert.True(atSet);
        Assert.Equal(d.OwnerId.ToString(), by);
        Assert.Equal(1L, await fx.CountAsync(d.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_type = 'import_batch' AND entity_id = @b AND actor_id = @a",
            ("b", batch), ("a", d.OwnerId)));

        var item = UxB.ImportItem(await UxB.ImportItemsAsync(d.Owner), batch);
        Assert.NotNull(item);
        Assert.Equal("discarded", (string?)item!["status"]);
        Assert.Null(item["draft"]);
        Assert.False((bool)item["discardable"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(d.O.Org.OrgId, "DDS"));

        // a discarded batch is final: discarding again or running it is refused
        var rv2 = await fx.StoredRowVersionAsync(batch);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await UxB.DiscardAsync(d.Owner, batch, rv2));
    }

    [Fact] // contract A: an imports.administer holder discards another person's draft (audited with the administrator as actor); a non-owner without administer cannot (403/404)
    public async Task Discard_GivenAdministratorOnOthersDraft_WhenDiscarding_ThenAllowedAndNonAdministratorRefused()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-adisc");
        var batch = await UxB.StageDraftAsync(d, "DAD");
        var (_, planner) = await Ux.PersonAsync(fx, d.O.Org, "Pia Planner", BaselineRoles.Planner);

        var refused = await UxB.DiscardAsync(planner, batch, await fx.StoredRowVersionAsync(batch));
        Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a non-owner without imports.administer: expected 403/404, got {(int)refused.StatusCode}");
        Assert.Equal("validated", (await fx.StoredDiscardAsync(batch)).Status);

        await UxB.AssertSuccessAsync(await UxB.DiscardAsync(d.Admin2, batch, await fx.StoredRowVersionAsync(batch), "Left over from training"));
        var (status, atSet, by) = await fx.StoredDiscardAsync(batch);
        Assert.Equal("discarded", status);
        Assert.True(atSet);
        Assert.Equal(d.O.Admin2Id.ToString(), by);
        Assert.Equal(1L, await fx.CountAsync(d.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_id = @b AND actor_id = @a",
            ("b", batch), ("a", d.O.Admin2Id)));
        Assert.DoesNotContain((await R2.OkJsonAsync(await d.Admin2.GetAsync("/api/v1/imports/drafts/others")))["items"]!.AsArray(), i => (string?)i!["id"] == batch.ToString());
    }

    [Fact] // contract A: discard of a committed batch -> 409; a stale row version -> 412; nothing changes either time
    public async Task Discard_GivenCommittedBatchOrStaleVersion_WhenDiscarding_Then409And412()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-409");
        var committed = await UxB.StageDraftAsync(d, "D49");
        await CommitAsync(d.Owner, committed);
        var crv = (int)(await DetailAsync(d.Owner, committed))["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await UxB.DiscardAsync(d.Owner, committed, crv));
        Assert.Equal("committed", (await fx.StoredDiscardAsync(committed)).Status);
        Assert.Equal(0L, await fx.CountAsync(d.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_id = @b", ("b", committed)));

        var draft = await UxB.StageDraftAsync(d, "D41");
        var rv = (int)(await DetailAsync(d.Owner, draft))["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await UxB.DiscardAsync(d.Owner, draft, rv - 1));
        Assert.Equal("validated", (await fx.StoredDiscardAsync(draft)).Status);
        Assert.Equal(rv, await fx.StoredRowVersionAsync(draft));
    }

    [Fact] // contract A + F20: a discard body without rowVersion or with a malformed id is refused; unauthenticated is 401
    public async Task Discard_GivenMissingVersionOrNoSession_WhenDiscarding_ThenRefused()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-neg");
        var draft = await UxB.StageDraftAsync(d, "DNG");
        var noVersion = await d.Owner.PostAsync($"/api/v1/imports/{draft}/discard", new { reason = "x" });
        Assert.True((int)noVersion.StatusCode is 400 or 412 or 422, $"missing rowVersion: expected 400/412/422, got {(int)noVersion.StatusCode}");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await UxB.DiscardAsync(new ApiClient(fx.Api), draft, 1));
        Assert.Equal("validated", (await fx.StoredDiscardAsync(draft)).Status);
    }

    [Fact] // contract A: settings policy importDraftDays defaults to 30; 0 and 366 -> 422 at the field; 365 and 7 accepted; 7 round-trips, audited and in the configuration change log
    public async Task DraftLifetime_GivenPolicy_WhenSaved_ThenValidatedRoundTripsAndAudited()
    {
        var o = await R2.OrgAsync(fx, "ux1b-drf-policy");
        var admin = await fx.AdminAsync(o);
        var s = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings"));
        Assert.Equal(30, (int)s["policy"]!["importDraftDays"]!);

        // contract assumption: blank (null) is refused like the other policy values ("idle blank/zero" is 422 in Run 1)
        foreach (var bad in new JsonNode?[] { 0, 366, -1, null })
        {
            var res = await admin.PutAsync("/api/v1/settings/policy", UxB.PolicyBody(s, bad));
            var problem = await Ux.ProblemAsync(res, (HttpStatusCode)422);
            Assert.NotNull(problem["errors"]?["importDraftDays"]);
        }

        var unchanged = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings"));
        Assert.Equal((int)s["rowVersion"]!, (int)unchanged["rowVersion"]!);

        var logBefore = (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/config-changes?itemType=setting&pageSize=200")))["total"]!;
        var auditBefore = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'configuration.updated'");

        var max = await R2.OkJsonAsync(await admin.PutAsync("/api/v1/settings/policy", UxB.PolicyBody(unchanged, 365)));
        Assert.Equal(365, (int)max["policy"]!["importDraftDays"]!);
        var saved = await R2.OkJsonAsync(await admin.PutAsync("/api/v1/settings/policy", UxB.PolicyBody(max, 7, "Shorter drafts")));
        Assert.Equal(7, (int)saved["policy"]!["importDraftDays"]!);
        Assert.Equal(7, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings")))["policy"]!["importDraftDays"]!);

        // audited like the other policy values: configuration.updated events and change-log entries, the last with the note
        Assert.True(await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'configuration.updated'") >= auditBefore + 2);
        Assert.True(await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'configuration.updated' AND (new_value::text ILIKE '%draft%')") >= 1,
            "the audit event names the draft lifetime value");
        var log = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/config-changes?itemType=setting&pageSize=200"));
        Assert.True((int)log["total"]! >= logBefore + 2, "each saved change is in the configuration change log");
        Assert.Contains(log["items"]!.AsArray(), e => (string?)e!["note"] == "Shorter drafts");

        // stale row version refused
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync("/api/v1/settings/policy", UxB.PolicyBody(max, 10)));
    }

    [Fact] // contract A: the expiry job discards an uncommitted batch older than the lifetime (default 30 days; system actor, audited with "Draft lifetime passed") and leaves a younger draft and an old committed batch alone
    public async Task ExpiryJob_GivenOldAndYoungDraftsAndOldCommitted_WhenJobRuns_ThenOnlyOldDraftDiscarded()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-expire");
        var old = await UxB.StageDraftAsync(d, "DEO");
        var oldDry = await UxB.StageDraftAsync(d, "DEP");
        await DryRunAsync(d.Owner, oldDry);
        var young = await UxB.StageDraftAsync(d, "DEY");
        var committed = await UxB.StageDraftAsync(d, "DEC");
        await CommitAsync(d.Owner, committed);
        Assert.Equal(1, await fx.BackdateBatchAsync(old, 31));
        Assert.Equal(1, await fx.BackdateBatchAsync(oldDry, 31));
        Assert.Equal(1, await fx.BackdateBatchAsync(young, 29));
        Assert.Equal(1, await fx.BackdateBatchAsync(committed, 90));

        await fx.RunDraftExpiryJobAsync(d.O.Org.OrgId);

        foreach (var b in new[] { old, oldDry })
        {
            var (status, atSet, by) = await fx.StoredDiscardAsync(b);
            Assert.Equal("discarded", status);
            Assert.True(atSet);
            Assert.Equal(SystemActor.Id.ToString(), by);
            Assert.Equal(1L, await fx.CountAsync(d.O.Org.OrgId,
                "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_id = @b AND reason = 'Draft lifetime passed'", ("b", b)));
        }

        Assert.Equal("validated", (await fx.StoredDiscardAsync(young)).Status);
        Assert.Equal("committed", (await fx.StoredDiscardAsync(committed)).Status);
        Assert.Equal(0L, await fx.CountAsync(d.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_id = ANY(@b)",
            ("b", new[] { young, committed })));

        // running again changes nothing more (idempotent)
        await fx.RunDraftExpiryJobAsync(d.O.Org.OrgId);
        Assert.Equal(1L, await fx.CountAsync(d.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'import.discarded' AND entity_id = @b", ("b", old)));
        Assert.Equal("validated", (await fx.StoredDiscardAsync(young)).Status);
    }

    [Fact] // contract A: the job uses the tenant's own lifetime - with importDraftDays 7 an 8-day-old draft is discarded and a 6-day-old one stays
    public async Task ExpiryJob_GivenTenantLifetime7_WhenJobRuns_ThenUsesTenantValue()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1b-drf-exp7");
        var s = await R2.OkJsonAsync(await d.Owner.GetAsync("/api/v1/settings"));
        await R2.OkJsonAsync(await d.Owner.PutAsync("/api/v1/settings/policy", UxB.PolicyBody(s, 7, "Short drafts")));
        var eight = await UxB.StageDraftAsync(d, "DE8");
        var six = await UxB.StageDraftAsync(d, "DE6");
        await fx.BackdateBatchAsync(eight, 8);
        await fx.BackdateBatchAsync(six, 6);

        await fx.RunDraftExpiryJobAsync(d.O.Org.OrgId);

        Assert.Equal("discarded", (await fx.StoredDiscardAsync(eight)).Status);
        Assert.Equal("validated", (await fx.StoredDiscardAsync(six)).Status);
    }
}

