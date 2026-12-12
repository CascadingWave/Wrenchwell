using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run2.CustodyQa;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round E, AST-30 / INV-29 custody through the API (FunctionalSpec_Wrenchwell_Custody_v1 sections 4 to 9 and the
/// verification list section 11 items 1, 3, 6 (API half) and 7; item 2 (freeze trigger) and item 5 (table isolation) are the
/// Database Engineer's CustodyRecordIsolationTests; item 4 (overdue job) is <see cref="CustodyJobTests"/>).
/// Contract (Developer's, Round E brief): routes of spec section 9 under /api/v1; refusals carry the stable top-level "code"
/// of spec "Error codes"; check-out answers 201 with the record view; the default due-back is now + custody.default_due_hours
/// (24) rounded up to the next quarter hour; the maximum is custody.max_due_days (90) from the original check-out.
/// Grants (spec 4.7): ADM all, PLN view/create/edit, SUP all, TEC view/create (self only), AUD view, DRV none.
/// Audit payload value checks look for the ids and the short code in new_value as text (id key names are not fixed by the
/// spec); the named fields of spec 4.5 are checked by key: due_back_at, condition_out, condition_in, duration,
/// out_of_service_set, return_reason; due_changed carries the old and new due-back either as old_value/new_value due_back_at
/// or as new_value old_due_back_at/new_due_back_at.
/// Red until M028 (table, is_portable, custody permissions and grants, seeds) and the custody service exist.
/// </summary>
public sealed class CustodyTests(TestDatabase fx)
{
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(2);

    private const string SnapshotSql =
        "SELECT status || '|' || location_id::text || '|' || asset_class_id::text || '|' || row_version::text FROM app.asset WHERE id = @id";

    private Task<string> SnapshotAsync(Guid org, Guid id) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, SnapshotSql, ("id", id)));

    // =========================================================================================== T1 check-out

    [Fact] // AST-30 T1 / spec 6.1: self check-out with defaults: 201, holder = me, condition good, due = now + 24 h rounded up to a quarter hour; record view fields; one audit event
    public async Task Custody_T1_GivenPortableAsset_WhenAdminChecksOutToSelfWithDefaults_Then201WithDefaultsAndOneAuditEvent()
    {
        var x = await SetupAsync(fx, "r2e-t1");
        var before = DateTimeOffset.UtcNow;

        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));

        var id = Id(rec);
        Assert.Equal(x.Asset, Guid.Parse((string)rec["assetId"]!));
        Assert.Equal(x.O.Org.AdminId, Guid.Parse((string)rec["holderUserId"]!));
        Assert.Equal(x.O.Org.AdminId, Guid.Parse((string)rec["checkedOutBy"]!));
        Assert.Equal("Ada Admin", (string?)rec["holderName"]);
        Assert.Equal("Ada Admin", (string?)rec["checkedOutByName"]);
        Assert.Equal("Torque wrench", (string?)rec["assetName"]);
        Assert.StartsWith("Hand tools", (string?)rec["className"]);
        Assert.Equal(x.O.Org.SiteId, Guid.Parse((string)rec["siteId"]!));
        Assert.Equal("Main Plant", (string?)rec["siteName"]);
        Assert.Equal("good", (string?)rec["conditionOut"]);
        Assert.Equal("out", (string?)rec["status"]);
        Assert.False((bool)rec["overdue"]!);
        Assert.Null(rec["checkedInAt"]?.GetValue<string>());
        Assert.True(rec["assetTag"] is not null, "the record view names the asset's tag");
        var outAt = (DateTimeOffset)rec["checkedOutAt"]!;
        Assert.InRange(outAt, before - Slack, DateTimeOffset.UtcNow + Slack);
        var due = (DateTimeOffset)rec["dueBackAt"]!;
        Assert.InRange(due - outAt, TimeSpan.FromHours(24), TimeSpan.FromHours(24) + TimeSpan.FromMinutes(15)); // custody.default_due_hours = 24, rounded up
        Assert.Equal(0, due.ToUniversalTime().Minute % 15);
        Assert.Equal(0, due.ToUniversalTime().Second);

        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(1L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.checked_out", id));
        var payload = await fx.AuditPayloadAsync(x.O.Org.OrgId, "assets.custody.checked_out", id);
        foreach (var v in new[] { x.Asset.ToString(), x.ShortCode, x.O.Org.AdminId.ToString(), x.O.Org.SiteId.ToString() }) Assert.Contains(v, payload, StringComparison.OrdinalIgnoreCase);
        Assert.True(await fx.AuditHasKeyAsync(x.O.Org.OrgId, "assets.custody.checked_out", id, "due_back_at"));
        Assert.True(await fx.AuditHasKeyAsync(x.O.Org.OrgId, "assets.custody.checked_out", id, "condition_out"));
        Assert.Equal(0L, await fx.NotesAboutAsync(x.O.Org.OrgId, "custody_checked_out_for_you", id)); // self check-out: nobody is told

        // GET /custody/{id} answers the same record
        var got = await RecordAsync(x.Admin, id);
        Assert.Equal(Rv(rec), Rv(got));
        Assert.Equal("out", (string?)got["status"]);
    }

    [Fact] // AST-30 checkout acceptance 4: checking out for another person: the holder receives custody_checked_out_for_you; the audit event shows both people
    public async Task Custody_T1_GivenHolderDifferentFromCaller_WhenCheckedOut_ThenHolderNotifiedAndAuditShowsBoth()
    {
        var x = await SetupAsync(fx, "r2e-t1b");
        var due = DateTimeOffset.UtcNow.AddDays(3);

        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId, due: due, condition: "fair", note: "Case is scratched"));

        var id = Id(rec);
        Assert.Equal(x.O.Org.TechId, Guid.Parse((string)rec["holderUserId"]!));
        Assert.Equal("Theo Tech", (string?)rec["holderName"]);
        Assert.Equal(x.O.Org.AdminId, Guid.Parse((string)rec["checkedOutBy"]!));
        Assert.Equal("fair", (string?)rec["conditionOut"]);
        Assert.Equal("Case is scratched", (string?)rec["conditionOutNote"]);
        Assert.InRange((DateTimeOffset)rec["dueBackAt"]!, due - TimeSpan.FromSeconds(1), due + TimeSpan.FromSeconds(1));
        Assert.Equal(1L, await fx.NotesAsync(x.O.Org.OrgId, "custody_checked_out_for_you", x.O.Org.TechId, id));
        Assert.Equal(0L, await fx.NotesAsync(x.O.Org.OrgId, "custody_checked_out_for_you", x.O.Org.AdminId, id));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.checked_out' AND entity_id = @e AND actor_id = @admin AND new_value::text LIKE @tech",
            ("e", id), ("admin", x.O.Org.AdminId), ("tech", $"%{x.O.Org.TechId}%")));
    }

    [Fact] // spec 11 item 1 / 4.2.1: two parallel check-outs of one asset: one 201, one 409 custody_already_out; exactly one open row
    public async Task Custody_T1_GivenTwoParallelCheckOuts_WhenBothRun_ThenOne201One409AndOneOpenRow()
    {
        var x = await SetupAsync(fx, "r2e-par");
        var admin2 = await fx.Admin2Async(x.O);

        var results = await Task.WhenAll(x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset)), admin2.PostAsync($"{Base}/check-out", CheckOut(x.Asset)));

        var codes = results.Select(r => r.StatusCode).OrderBy(c => (int)c).ToList();
        var texts = await Task.WhenAll(results.Select(r => r.Content.ReadAsStringAsync()));
        Assert.True(codes.SequenceEqual([HttpStatusCode.Created, HttpStatusCode.Conflict]), $"expected one 201 and one 409: {string.Join(" | ", texts)}");
        var loser = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        await RefusedAsync(loser, HttpStatusCode.Conflict, "custody_already_out", "second parallel check-out");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(1L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // checkout acceptance 2: an asset already out is refused with the current holder and the time (caller may see them)
    public async Task Custody_T1_GivenAssetAlreadyOut_WhenCheckingOutAgain_Then409NamingHolder()
    {
        var x = await SetupAsync(fx, "r2e-dup");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var admin2 = await fx.Admin2Async(x.O);

        var problem = await RefusedAsync(await admin2.PostAsync($"{Base}/check-out", CheckOut(x.Asset)), HttpStatusCode.Conflict, "custody_already_out", "already out");

        Assert.Contains("Theo Tech", problem!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // T1 guard: a class not flagged portable: 422 custody_not_portable, nothing written
    public async Task Custody_T1_GivenNonPortableClass_WhenCheckingOut_Then422NotPortable()
    {
        var x = await SetupAsync(fx, "r2e-np");
        var pump = await AssetInAsync(x.Admin, x.S.PumpClass, x.S.Room1, "Booster pump");

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(pump)), (HttpStatusCode)422, "custody_not_portable", "not portable");

        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, pump));
    }

    [Theory] // T1 guard: out of service, retired and disposed assets are refused with 409 custody_asset_unavailable; standby is allowed
    [InlineData("out_of_service")]
    [InlineData("retired")]
    [InlineData("disposed")]
    public async Task Custody_T1_GivenUnavailableAsset_WhenCheckingOut_Then409Unavailable(string state)
    {
        var x = await SetupAsync(fx, "r2e-unav");
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Retirement reason", "end_of_life");
        switch (state)
        {
            case "out_of_service":
                await SetStatusAsync(fx, x.Admin, x.O.Org.OrgId, x.Asset, "out_of_service");
                break;
            case "retired":
                await OkAsync(await x.Admin.PostAsync($"/api/v1/assets/{x.Asset}/retire", new { reasonValueId = reason, children = "block", rowVersion = await R4Assets.RowVersionAsync(x.Admin, x.Asset) }), "retire");
                break;
            default:
                await OkAsync(await x.Admin.PostAsync($"/api/v1/assets/{x.Asset}/dispose", new
                {
                    disposalDate = await fx.TodayAsync(x.O.Org.OrgId), disposalMethod = "Scrap", disposalValue = 0m, reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(x.Admin, x.Asset),
                }), "dispose");
                break;
        }

        Assert.Equal(state, await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset)); // control: the setup took effect

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset)), HttpStatusCode.Conflict, "custody_asset_unavailable", state);
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // T1 guard: standby is a live operating status: check-out allowed
    public async Task Custody_T1_GivenStandbyAsset_WhenCheckingOut_Then201()
    {
        var x = await SetupAsync(fx, "r2e-stby");
        await SetStatusAsync(fx, x.Admin, x.O.Org.OrgId, x.Asset, "standby");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Theory] // spec 6.1: due-back in the past: 422 custody_due_in_past; beyond custody.max_due_days (90): 422 custody_due_too_far; 89 days is accepted (boundary)
    [InlineData(-60, "custody_due_in_past")]
    [InlineData(-1, "custody_due_in_past")]
    [InlineData(91 * 24 * 60, "custody_due_too_far")]
    [InlineData(89 * 24 * 60, null)]
    public async Task Custody_T1_GivenDueBackOutsideRange_WhenCheckingOut_Then422WithRangeCode(int minutesFromNow, string? code)
    {
        var x = await SetupAsync(fx, "r2e-due");
        var res = await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, due: DateTimeOffset.UtcNow.AddMinutes(minutesFromNow)));
        if (code is null)
        {
            await RefusedAsync(res, HttpStatusCode.Created, null, "89 days");
            Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
            return;
        }

        await RefusedAsync(res, (HttpStatusCode)422, code, $"due {minutesFromNow} min");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Theory] // T1 / 5: a condition that is not an active value of custody_condition: 422 custody_condition_invalid
    [InlineData("excellent")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Custody_T1_GivenInvalidCondition_WhenCheckingOut_Then422ConditionInvalid(string condition)
    {
        var x = await SetupAsync(fx, "r2e-cond");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, condition: condition)), (HttpStatusCode)422, "custody_condition_invalid", $"condition '{condition}'");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // 4.1 condition_out_note up to 500 characters: 501 is refused (422), 500 accepted
    public async Task Custody_T1_GivenNoteOf501Characters_WhenCheckingOut_Then422AndNothingWritten()
    {
        var x = await SetupAsync(fx, "r2e-note");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, note: new string('n', 501))), (HttpStatusCode)422, null, "note 501");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, note: new string('n', 500)));
    }

    [Fact] // missing/malformed: no asset id, an unknown asset id: refused, nothing written
    public async Task Custody_T1_GivenMissingOrUnknownAsset_WhenCheckingOut_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2e-miss");
        var missing = await x.Admin.PostAsync($"{Base}/check-out", new { holderUserId = (Guid?)null });
        Assert.True(missing.StatusCode is (HttpStatusCode)422 or HttpStatusCode.BadRequest, $"no asset id: {(int)missing.StatusCode} {await missing.Content.ReadAsStringAsync()}");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(Guid.NewGuid())), HttpStatusCode.NotFound, null, "unknown asset");
        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE checked_out_by = @u AND asset_id <> @a", ("u", x.O.Org.AdminId), ("a", x.Asset)));
    }

    [Fact] // T1 guard: holder inactive, unknown, or without access to the asset's site: 422 custody_holder_invalid
    public async Task Custody_T1_GivenInvalidHolder_WhenCheckingOut_Then422HolderInvalid()
    {
        var x = await SetupAsync(fx, "r2e-hold");
        var s2Only = await fx.UserAsync(x.O, BaselineRoles.Technician, "tech2", x.S.Site2); // no access to S1, where the asset is

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, holder: s2Only.Id)), (HttpStatusCode)422, "custody_holder_invalid", "holder without the site");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, holder: Guid.NewGuid())), (HttpStatusCode)422, "custody_holder_invalid", "unknown holder");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, holder: Wrenchwell.SharedKernel.SystemActor.Id)), (HttpStatusCode)422, "custody_holder_invalid", "deactivated system actor");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // spec 4.7: TEC checks out to self (201); to someone else needs custody.edit: 403 custody_forbidden
    public async Task Custody_Grants_GivenTechnician_WhenCheckingOutToSelfAndToOther_ThenSelf201Other403()
    {
        var x = await SetupAsync(fx, "r2e-tec");
        var second = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room2, "Multimeter");
        var tech = await fx.TechAsync(x.O);

        await RefusedAsync(await tech.PostAsync($"{Base}/check-out", CheckOut(second, holder: x.O.Org.AdminId)), HttpStatusCode.Forbidden, "custody_forbidden", "tech for another");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, second));

        var rec = await CheckOutOkAsync(tech, CheckOut(x.Asset));
        Assert.Equal(x.O.Org.TechId, Guid.Parse((string)rec["holderUserId"]!));
        var explicitSelf = await CheckOutOkAsync(tech, CheckOut(second, holder: x.O.Org.TechId));
        Assert.Equal("out", (string?)explicitSelf["status"]);
    }

    [Fact] // spec 4.7: DRV has no custody access (403 on list and check-out); AUD views (200) but cannot check out (403)
    public async Task Custody_Grants_GivenDriverAndAuditor_WhenCallingCustody_ThenDriverDeniedAuditorViewsOnly()
    {
        var x = await SetupAsync(fx, "r2e-roles");
        var driver = await fx.UserAsync(x.O, BaselineRoles.OperatorDriver, "drv");
        var auditor = await fx.UserAsync(x.O, BaselineRoles.Auditor, "aud");

        await RefusedAsync(await driver.Client.GetAsync($"{Base}?status=out"), HttpStatusCode.Forbidden, null, "driver list");
        await RefusedAsync(await driver.Client.PostAsync($"{Base}/check-out", CheckOut(x.Asset)), HttpStatusCode.Forbidden, null, "driver check-out");
        await OkAsync(await auditor.Client.GetAsync($"{Base}?status=out"), "auditor list");
        await RefusedAsync(await auditor.Client.PostAsync($"{Base}/check-out", CheckOut(x.Asset)), HttpStatusCode.Forbidden, null, "auditor check-out");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // spec 11 item 7: a user without the asset's site cannot check it out, look it up, read its record or see it in the list
    public async Task Custody_SiteScope_GivenUserWithoutSite_WhenCheckingOutOrReading_ThenRefusedAndNotListed()
    {
        var x = await SetupAsync(fx, "r2e-site");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var other = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room2, "Ladder");
        var planner = await fx.UserAsync(x.O, BaselineRoles.Planner, "plan", x.S.Site2);

        var res = await planner.Client.PostAsync($"{Base}/check-out", CheckOut(other));
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"check-out outside scope: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, other));

        var read = await planner.Client.GetAsync($"{Base}/{Id(rec)}");
        Assert.True(read.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"record outside scope: {(int)read.StatusCode}");
        Assert.DoesNotContain("Theo Tech", await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var look = await planner.Client.GetAsync($"{Base}/lookup?assetId={x.Asset}");
        Assert.True(look.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"lookup outside scope: {(int)look.StatusCode}");
        Assert.DoesNotContain("Theo Tech", await look.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var list = await OkAsync(await planner.Client.GetAsync($"{Base}?status=out"), "S2 planner list");
        Assert.DoesNotContain(list["items"]!.AsArray(), i => (string?)i!["id"] == Id(rec).ToString());
        var check = await planner.Client.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec)));
        Assert.True(check.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"check-in outside scope: {(int)check.StatusCode}");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // common behaviour 1: another organization's record and asset are answered 404 (no hint), on read, lookup, check-out, check-in and due change
    public async Task Custody_Isolation_GivenAnotherOrganization_WhenAddressingRecordOrAsset_Then404()
    {
        var a = await SetupAsync(fx, "r2e-orga");
        var rec = await CheckOutOkAsync(a.Admin, CheckOut(a.Asset));
        var b = await SetupAsync(fx, "r2e-orgb");

        await RefusedAsync(await b.Admin.GetAsync($"{Base}/{Id(rec)}"), HttpStatusCode.NotFound, null, "read A's record");
        await RefusedAsync(await b.Admin.GetAsync($"{Base}/lookup?assetId={a.Asset}"), HttpStatusCode.NotFound, null, "lookup A's asset");
        await RefusedAsync(await b.Admin.GetAsync($"/api/v1/assets/{a.Asset}/custody"), HttpStatusCode.NotFound, null, "A's asset custody");
        await RefusedAsync(await b.Admin.PostAsync($"{Base}/check-out", CheckOut(a.Asset)), HttpStatusCode.NotFound, null, "check out A's asset");
        await RefusedAsync(await b.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), HttpStatusCode.NotFound, null, "check in A's record");
        await RefusedAsync(await b.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(2), Rv(rec))), HttpStatusCode.NotFound, null, "due on A's record");
        var listB = await OkAsync(await b.Admin.GetAsync($"{Base}?status=out"), "B list");
        Assert.DoesNotContain(listB["items"]!.AsArray(), i => (string?)i!["id"] == Id(rec).ToString());
        Assert.Equal("out", (string?)(await RecordAsync(a.Admin, Id(rec)))["status"]);
    }

    // =========================================================================================== lookup (scan landing)

    [Fact] // spec 9 lookup: by short code: asset summary, portable, available, no open record, default due-back; after check-out: unavailable with the open record
    public async Task Custody_Lookup_GivenShortCode_WhenLookingUpBeforeAndAfterCheckOut_ThenAvailabilityAndOpenRecord()
    {
        var x = await SetupAsync(fx, "r2e-look");
        var before = DateTimeOffset.UtcNow;

        var look = await OkAsync(await x.Admin.GetAsync($"{Base}/lookup?code={Uri.EscapeDataString(x.ShortCode)}"), "lookup");

        var asset = look["asset"]!.AsObject();
        Assert.Equal(x.Asset, Guid.Parse((string)asset["id"]!));
        Assert.Equal("Torque wrench", (string?)asset["name"]);
        Assert.StartsWith("Hand tools", (string?)asset["className"]);
        Assert.Equal(x.O.Org.SiteId, Guid.Parse((string)asset["siteId"]!));
        Assert.Equal("in_service", (string?)asset["status"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)asset["locationName"]));
        Assert.True((bool)look["portable"]!);
        Assert.True((bool)look["available"]!);
        Assert.Null(look["reason"]?.GetValue<string>());
        Assert.Null(look["openRecord"]);
        var dflt = (DateTimeOffset)look["defaultDueBackAt"]!;
        Assert.InRange(dflt - before, TimeSpan.FromHours(24) - Slack, TimeSpan.FromHours(24) + TimeSpan.FromMinutes(15) + Slack);

        // lower-case code resolves too (label scans are case-insensitive, LabelService)
        await OkAsync(await x.Admin.GetAsync($"{Base}/lookup?code={Uri.EscapeDataString(x.ShortCode.ToLowerInvariant())}"), "lookup lower case");

        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var after = await OkAsync(await x.Admin.GetAsync($"{Base}/lookup?assetId={x.Asset}"), "lookup after");
        Assert.False((bool)after["available"]!);
        Assert.Equal("custody_already_out", (string?)after["reason"]);
        Assert.Equal("Theo Tech", (string?)after["openRecord"]!["holderName"]);
    }

    [Fact] // lookup: non-portable asset -> portable false, reason custody_not_portable; out of service -> custody_asset_unavailable; unknown code -> 404
    public async Task Custody_Lookup_GivenNotPortableOutOfServiceOrUnknown_WhenLookingUp_ThenReasonOr404()
    {
        var x = await SetupAsync(fx, "r2e-look2");
        var pump = await AssetInAsync(x.Admin, x.S.PumpClass, x.S.Room1, "Feed pump");

        var np = await OkAsync(await x.Admin.GetAsync($"{Base}/lookup?assetId={pump}"), "lookup pump");
        Assert.False((bool)np["portable"]!);
        Assert.False((bool)np["available"]!);
        Assert.Equal("custody_not_portable", (string?)np["reason"]);

        await SetStatusAsync(fx, x.Admin, x.O.Org.OrgId, x.Asset, "out_of_service");
        var oos = await OkAsync(await x.Admin.GetAsync($"{Base}/lookup?assetId={x.Asset}"), "lookup oos");
        Assert.True((bool)oos["portable"]!);
        Assert.False((bool)oos["available"]!);
        Assert.Equal("custody_asset_unavailable", (string?)oos["reason"]);

        await RefusedAsync(await x.Admin.GetAsync($"{Base}/lookup?code=NO-SUCH-CODE-{Guid.NewGuid():N}"[..40]), HttpStatusCode.NotFound, null, "unknown code");
    }

    // =========================================================================================== T4 check-in

    [Fact] // checkin acceptance 1: the holder checks in with a condition: returned, asset available again, one audit event with condition, duration, out_of_service_set false
    public async Task Custody_T4_GivenOpenRecord_WhenHolderChecksIn_ThenReturnedAvailableAndAudited()
    {
        var x = await SetupAsync(fx, "r2e-in");
        var tech = await fx.TechAsync(x.O);
        var rec = await CheckOutOkAsync(tech, CheckOut(x.Asset));

        var back = await OkAsync(await tech.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("worn", Rv(rec), note: "Grip tape worn")), "check-in");

        Assert.Equal("returned", (string?)back["status"]);
        Assert.Equal("worn", (string?)back["conditionIn"]);
        Assert.Equal("Grip tape worn", (string?)back["conditionInNote"]);
        Assert.Equal(x.O.Org.TechId, Guid.Parse((string)back["checkedInBy"]!));
        Assert.Equal("Theo Tech", (string?)back["checkedInByName"]);
        Assert.InRange((DateTimeOffset)back["checkedInAt"]!, DateTimeOffset.UtcNow - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.False((bool?)back["outOfServiceSet"] ?? false);
        Assert.Equal(0L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal("in_service", await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset));

        Assert.Equal(1L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.checked_in", Id(rec)));
        foreach (var key in new[] { "condition_in", "duration", "out_of_service_set" }) Assert.True(await fx.AuditHasKeyAsync(x.O.Org.OrgId, "assets.custody.checked_in", Id(rec), key), key);
        var payload = await fx.AuditPayloadAsync(x.O.Org.OrgId, "assets.custody.checked_in", Id(rec));
        foreach (var v in new[] { x.Asset.ToString(), x.ShortCode, x.O.Org.TechId.ToString(), x.O.Org.SiteId.ToString() }) Assert.Contains(v, payload, StringComparison.OrdinalIgnoreCase);

        var look = await OkAsync(await tech.GetAsync($"{Base}/lookup?assetId={x.Asset}"), "lookup after return");
        Assert.True((bool)look["available"]!);
        await CheckOutOkAsync(tech, CheckOut(x.Asset)); // a new record after the return (index allows it)
        Assert.Equal(2L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // checkin acceptance 2: condition damaged + setOutOfService: the asset is out of service in the same unit of work, with its own asset.status_changed event
    public async Task Custody_T4_GivenDamagedAndSetOutOfService_WhenCheckedIn_ThenAssetOutOfServiceWithStatusEvent()
    {
        var x = await SetupAsync(fx, "r2e-dmg");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var statusEvents = await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.status_changed' AND entity_id = @a", ("a", x.Asset));

        var back = await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("damaged", Rv(rec), setOutOfService: true, note: "Cracked housing")), "damaged check-in");

        Assert.Equal("returned", (string?)back["status"]);
        Assert.True((bool)back["outOfServiceSet"]!);
        Assert.Equal("out_of_service", await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(statusEvents + 1, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.status_changed' AND entity_id = @a", ("a", x.Asset)));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.checked_in' AND entity_id = @e AND new_value->>'out_of_service_set' = 'true'", ("e", Id(rec))));
        var detail = await R4Assets.DetailAsync(x.Admin, x.Asset);
        Assert.Equal("out_of_service", (string?)detail["status"]);
    }

    [Fact] // check-in damaged + setOutOfService by a caller without assets.edit at the site (TEC holder): 403 custody_forbidden; nothing changes (Developer default)
    public async Task Custody_T4_GivenHolderWithoutAssetsEdit_WhenSetOutOfService_Then403AndNothingChanges()
    {
        var x = await SetupAsync(fx, "r2e-dmg2");
        var tech = await fx.TechAsync(x.O);
        var rec = await CheckOutOkAsync(tech, CheckOut(x.Asset));

        await RefusedAsync(await tech.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("damaged", Rv(rec), setOutOfService: true)), HttpStatusCode.Forbidden, "custody_forbidden", "tech set oos");

        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal("in_service", await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(0L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.checked_in", Id(rec)));
        // without the option the same holder checks in damaged (200)
        var back = await OkAsync(await tech.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("damaged", Rv(rec), note: "Bent")), "tech damaged without oos");
        Assert.Equal("returned", (string?)back["status"]);
        Assert.Equal("in_service", await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // T4 who: a custody.edit holder who is neither holder nor checker (Bea) checks in without a reason (200; 4.4 lists custody.edit holders apart from the administrator path)
    public async Task Custody_T4_GivenCustodyEditThirdParty_WhenCheckingInWithoutReason_Then200()
    {
        var x = await SetupAsync(fx, "r2e-edit");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var admin2 = await fx.Admin2Async(x.O);
        var back = await OkAsync(await admin2.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), "custody.edit third party");
        Assert.Equal("returned", (string?)back["status"]);
        Assert.Equal(x.O.Admin2Id, Guid.Parse((string)back["checkedInBy"]!));
    }

    [Fact] // checkin acceptance 3 (administrator path): custody.administer without custody.edit, not holder nor checker: no reason -> 422 custody_reason_required; with reason -> 200, reason audited
    public async Task Custody_T4_GivenAdministratorPath_WhenCheckingInWithoutAndWithReason_Then422Then200WithReasonAudited()
    {
        var x = await SetupAsync(fx, "r2e-adm");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var role = await CustomRoleAsync(x.Admin, "QA custody admin", "assets.view", "custody.view", "custody.administer");
        var email = $"cadm.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        var cadmId = await fx.CreateUserWithRoleAsync(x.O.Org.OrgId, "Cody Custodian", email, role);
        var cadm = await fx.SessionAsync(x.O.Org.Code, email);

        await RefusedAsync(await cadm.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), (HttpStatusCode)422, "custody_reason_required", "no reason");
        await RefusedAsync(await cadm.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec), reason: "   ")), (HttpStatusCode)422, "custody_reason_required", "blank reason");
        await RefusedAsync(await cadm.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec), reason: new string('r', 501))), (HttpStatusCode)422, null, "reason 501");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));

        var back = await OkAsync(await cadm.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec), reason: "Holder left the site; found in the van")), "with reason");
        Assert.Equal("returned", (string?)back["status"]);
        Assert.Equal("Holder left the site; found in the van", (string?)back["returnReason"]);
        Assert.Equal(cadmId, Guid.Parse((string)back["checkedInBy"]!));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.checked_in' AND entity_id = @e AND new_value->>'return_reason' = 'Holder left the site; found in the van'", ("e", Id(rec))));
    }

    [Fact] // T4 who: a technician who is neither holder nor checker (no custody.edit) cannot check in someone else's record: 403 custody_forbidden
    public async Task Custody_T4_GivenOtherTechnician_WhenCheckingInSomeoneElsesRecord_Then403()
    {
        var x = await SetupAsync(fx, "r2e-oth");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var tech = await fx.TechAsync(x.O);
        await RefusedAsync(await tech.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec), reason: "Found it")), HttpStatusCode.Forbidden, "custody_forbidden", "other tech");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // checkin acceptance 4 / spec 4.3: a returned record: check-in again -> 409 custody_not_open; due change -> 409 custody_not_open; the record is unchanged
    public async Task Custody_T4_GivenReturnedRecord_WhenCheckingInOrChangingDue_Then409NotOpenAndUnchanged()
    {
        var x = await SetupAsync(fx, "r2e-twice");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var back = await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), "first check-in");

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("damaged", Rv(back))), HttpStatusCode.Conflict, "custody_not_open", "second check-in");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(2), Rv(back))), HttpStatusCode.Conflict, "custody_not_open", "due on returned");

        var now = await RecordAsync(x.Admin, Id(rec));
        Assert.Equal("good", (string?)now["conditionIn"]);
        Assert.Equal(Rv(back), Rv(now));
        Assert.Equal(1L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.checked_in", Id(rec)));
    }

    [Fact] // spec 9 concurrency: a stale rowVersion on check-in and on due change -> 412; nothing changes
    public async Task Custody_Concurrency_GivenStaleRowVersion_WhenCheckingInOrChangingDue_Then412()
    {
        var x = await SetupAsync(fx, "r2e-412");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var moved = await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(3), Rv(rec))), "first due change");
        Assert.NotEqual(Rv(rec), Rv(moved));

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), HttpStatusCode.PreconditionFailed, null, "stale check-in");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(5), Rv(rec))), HttpStatusCode.PreconditionFailed, null, "stale due");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(Rv(moved), Rv(await RecordAsync(x.Admin, Id(rec))));
    }

    [Theory] // T4 / 5: check-in with no condition or an inactive condition: 422 custody_condition_invalid
    [InlineData(null)]
    [InlineData("excellent")]
    public async Task Custody_T4_GivenMissingOrInvalidCondition_WhenCheckingIn_Then422(string? condition)
    {
        var x = await SetupAsync(fx, "r2e-incond");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var res = await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn(condition, Rv(rec)));
        await RefusedAsync(res, (HttpStatusCode)422, "custody_condition_invalid", $"condition {condition ?? "null"}");
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset));
    }

    // =========================================================================================== T2 change due

    [Fact] // T2: the holder moves the due date: 200, audit due_changed with old and new due-back; no notification to the holder (not a third party)
    public async Task Custody_T2_GivenHolder_WhenChangingDue_Then200AuditedOldAndNew()
    {
        var x = await SetupAsync(fx, "r2e-t2");
        var tech = await fx.TechAsync(x.O);
        var rec = await CheckOutOkAsync(tech, CheckOut(x.Asset));
        var newDue = DateTimeOffset.UtcNow.AddDays(4);

        var moved = await OkAsync(await tech.PostAsync($"{Base}/{Id(rec)}/due", Due(newDue, Rv(rec))), "holder due change");

        Assert.InRange((DateTimeOffset)moved["dueBackAt"]!, newDue - TimeSpan.FromSeconds(1), newDue + TimeSpan.FromSeconds(1));
        Assert.Equal(1L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.due_changed", Id(rec)));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.due_changed' AND entity_id = @e AND ((old_value ? 'due_back_at' AND new_value ? 'due_back_at') OR (new_value ? 'old_due_back_at' AND new_value ? 'new_due_back_at'))",
            ("e", Id(rec))));
        Assert.Equal(0L, await fx.NotesAboutAsync(x.O.Org.OrgId, "custody_due_changed", Id(rec)));
    }

    [Fact] // T2: a third party with custody.edit: reason required (422 custody_reason_required); with reason 200 and the holder gets custody_due_changed
    public async Task Custody_T2_GivenThirdParty_WhenChangingDueWithoutAndWithReason_Then422Then200AndHolderNotified()
    {
        var x = await SetupAsync(fx, "r2e-t2b");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var admin2 = await fx.Admin2Async(x.O);
        var newDue = DateTimeOffset.UtcNow.AddDays(6);

        await RefusedAsync(await admin2.PostAsync($"{Base}/{Id(rec)}/due", Due(newDue, Rv(rec))), (HttpStatusCode)422, "custody_reason_required", "third party no reason");
        var moved = await OkAsync(await admin2.PostAsync($"{Base}/{Id(rec)}/due", Due(newDue, Rv(rec), "Job extended")), "third party with reason");

        Assert.InRange((DateTimeOffset)moved["dueBackAt"]!, newDue - TimeSpan.FromSeconds(1), newDue + TimeSpan.FromSeconds(1));
        Assert.Equal(1L, await fx.NotesAsync(x.O.Org.OrgId, "custody_due_changed", x.O.Org.TechId, Id(rec)));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.due_changed' AND entity_id = @e AND (new_value->>'reason' = 'Job extended' OR reason = 'Job extended')", ("e", Id(rec))));
    }

    [Fact] // T2: the checker (not holder) changes the due date without a reason (200); another technician without custody.edit: 403 custody_forbidden
    public async Task Custody_T2_GivenCheckerAndOutsider_WhenChangingDue_ThenChecker200Outsider403()
    {
        var x = await SetupAsync(fx, "r2e-t2c");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var moved = await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(2), Rv(rec))), "checker");
        var other = await fx.UserAsync(x.O, BaselineRoles.Technician, "tec2");
        await RefusedAsync(await other.Client.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddDays(3), Rv(moved), "please")), HttpStatusCode.Forbidden, "custody_forbidden", "outsider tech");
    }

    [Theory] // spec 6.3: the new due-back must be after now and within custody.max_due_days of the ORIGINAL check-out
    [InlineData(-5, "custody_due_in_past")]
    [InlineData(91 * 24 * 60, "custody_due_too_far")]
    public async Task Custody_T2_GivenDueOutsideRange_WhenChangingDue_Then422(int minutesFromNow, string code)
    {
        var x = await SetupAsync(fx, "r2e-t2d");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(DateTimeOffset.UtcNow.AddMinutes(minutesFromNow), Rv(rec))), (HttpStatusCode)422, code, $"due {minutesFromNow}");
        Assert.Equal(0L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.due_changed", Id(rec)));
    }

    [Fact] // spec 6.3: the 90-day maximum counts from the original check-out, not from the last due date: two moves of 60 days each, the second (to day 120) is refused
    public async Task Custody_T2_GivenRepeatedExtensions_WhenBeyond90DaysFromOriginal_Then422TooFar()
    {
        var x = await SetupAsync(fx, "r2e-t2e");
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var outAt = (DateTimeOffset)rec["checkedOutAt"]!;
        var first = await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(outAt.AddDays(60), Rv(rec))), "day 60");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(outAt.AddDays(120), Rv(first))), (HttpStatusCode)422, "custody_due_too_far", "day 120");
        await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/due", Due(outAt.AddDays(89), Rv(first))), "day 89");
    }

    // =========================================================================================== list, asset custody, asset detail and list markers

    [Fact] // list acceptance 1 and 2: Out now lists open records (overdue first, marked); Overdue lists only flagged; Mine shows my open records and my history; History lists returned
    public async Task Custody_List_GivenOpenOverdueAndReturned_WhenListingByStatusAndMine_ThenScopedAndOverdueFirst()
    {
        var x = await SetupAsync(fx, "r2e-list");
        var tech = await fx.TechAsync(x.O);
        var a2 = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, "Impact driver");
        var a3 = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room2, "Laser level");
        var onTime = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, due: DateTimeOffset.UtcNow.AddHours(2)));
        var late = await CheckOutOkAsync(x.Admin, CheckOut(a2, holder: x.O.Org.TechId, due: DateTimeOffset.UtcNow.AddDays(5)));
        var done = await CheckOutOkAsync(tech, CheckOut(a3));
        await OkAsync(await tech.PostAsync($"{Base}/{Id(done)}/check-in", CheckIn("good", Rv(done))), "return a3");
        // persisted edge state (test setup, superuser, triggers off for this session): the second record is overdue and flagged
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.custody_record SET checked_out_at = now() - interval '4 days', due_back_at = now() - interval '2 days', overdue_flagged_at = now() - interval '1 day' WHERE id = @id",
            ("id", Id(late)));

        var outNow = await OkAsync(await x.Admin.GetAsync($"{Base}?status=out&siteId={x.O.Org.SiteId}&pageSize=100"), "out now");
        var ids = outNow["items"]!.AsArray().Select(i => (string)i!["id"]!).Where(i => i == Id(onTime).ToString() || i == Id(late).ToString()).ToList();
        Assert.Equal([Id(late).ToString(), Id(onTime).ToString()], ids); // overdue first
        Assert.DoesNotContain(outNow["items"]!.AsArray(), i => (string?)i!["id"] == Id(done).ToString());
        Assert.True((int)outNow["total"]! >= 2);
        var lateItem = outNow["items"]!.AsArray().Single(i => (string?)i!["id"] == Id(late).ToString())!;
        Assert.True((bool)lateItem["overdue"]!);
        Assert.True((int)lateItem["daysOverdue"]! >= 2);

        var overdue = await OkAsync(await x.Admin.GetAsync($"{Base}?status=overdue&pageSize=100"), "overdue");
        Assert.Contains(overdue["items"]!.AsArray(), i => (string?)i!["id"] == Id(late).ToString());
        Assert.DoesNotContain(overdue["items"]!.AsArray(), i => (string?)i!["id"] == Id(onTime).ToString());

        var mineOpen = await OkAsync(await tech.GetAsync($"{Base}?status=out&mine=true&pageSize=100"), "mine open");
        Assert.All(mineOpen["items"]!.AsArray(), i => Assert.Equal(x.O.Org.TechId.ToString(), (string?)i!["holderUserId"]));
        Assert.Contains(mineOpen["items"]!.AsArray(), i => (string?)i!["id"] == Id(late).ToString());
        var mineHistory = await OkAsync(await tech.GetAsync($"{Base}?status=returned&mine=true&pageSize=100"), "mine history");
        Assert.Contains(mineHistory["items"]!.AsArray(), i => (string?)i!["id"] == Id(done).ToString());

        var byHolder = await OkAsync(await x.Admin.GetAsync($"{Base}?status=out&holderId={x.O.Org.TechId}&pageSize=100"), "holder filter");
        Assert.All(byHolder["items"]!.AsArray(), i => Assert.Equal(x.O.Org.TechId.ToString(), (string?)i!["holderUserId"]));
        var byAsset = await OkAsync(await x.Admin.GetAsync($"{Base}?assetId={x.Asset}"), "asset filter");
        Assert.All(byAsset["items"]!.AsArray(), i => Assert.Equal(x.Asset.ToString(), (string?)i!["assetId"]));
        var tools = await OkAsync(await x.Admin.GetAsync($"{Base}?status=out&toolsOnly=true&classId={x.ToolClass}&pageSize=100"), "tools only");
        Assert.True(tools["items"]!.AsArray().Count >= 2);
    }

    [Fact] // list acceptance 4: a list of more than one page pages on the server (pageSize, total)
    public async Task Custody_List_GivenThreeOpenRecords_WhenPageSizeTwo_ThenTwoItemsAndTotalThree()
    {
        var x = await SetupAsync(fx, "r2e-page");
        var cls = x.ToolClass;
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        await CheckOutOkAsync(x.Admin, CheckOut(await AssetInAsync(x.Admin, cls, x.S.Room1, "Saw")));
        await CheckOutOkAsync(x.Admin, CheckOut(await AssetInAsync(x.Admin, cls, x.S.Room1, "Clamp")));

        var p1 = await OkAsync(await x.Admin.GetAsync($"{Base}?status=out&classId={cls}&page=1&pageSize=2&sort=dueBack"), "page 1");
        var p2 = await OkAsync(await x.Admin.GetAsync($"{Base}?status=out&classId={cls}&page=2&pageSize=2&sort=dueBack"), "page 2");
        Assert.Equal(2, p1["items"]!.AsArray().Count);
        Assert.Single(p2["items"]!.AsArray());
        Assert.Equal(3, (int)p1["total"]!);
    }

    [Fact] // spec 9: GET /assets/{id}/custody: portable, current record, history newest first
    public async Task Custody_AssetCustody_GivenTwoCycles_WhenReading_ThenCurrentAndHistoryNewestFirst()
    {
        var x = await SetupAsync(fx, "r2e-hist");
        var first = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(first)}/check-in", CheckIn("good", Rv(first))), "return 1");
        var second = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));

        var view = await OkAsync(await x.Admin.GetAsync($"/api/v1/assets/{x.Asset}/custody"), "asset custody");

        Assert.True((bool)view["portable"]!);
        Assert.Equal(Id(second).ToString(), (string?)view["current"]!["id"]);
        var history = view["history"]!.AsArray().Select(h => (string)h!["id"]!).ToList();
        Assert.Equal([Id(second).ToString(), Id(first).ToString()], history);

        var pump = await AssetInAsync(x.Admin, x.S.PumpClass, x.S.Room1, "Pump no custody");
        var np = await OkAsync(await x.Admin.GetAsync($"/api/v1/assets/{pump}/custody"), "non-portable");
        Assert.False((bool)np["portable"]!);
        Assert.Null(np["current"]);
        Assert.Empty(np["history"]!.AsArray());
    }

    [Fact] // spec 4.7 / detail panel: the asset detail carries isPortable and the Out marker; the holder's name only with custody.view (a Requester sees the marker without the name)
    public async Task Custody_AssetDetail_GivenOutAsset_WhenViewedWithAndWithoutCustodyView_ThenMarkerAndHolderOnlyWithView()
    {
        var x = await SetupAsync(fx, "r2e-det");
        var before = await R4Assets.DetailAsync(x.Admin, x.Asset);
        Assert.True((bool)before["isPortable"]!);
        Assert.Null(before["custody"]);

        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var withView = await R4Assets.DetailAsync(x.Admin, x.Asset);
        var marker = withView["custody"]!.AsObject();
        Assert.True((bool)marker["checkedOut"]!);
        Assert.False((bool)marker["overdue"]!);
        Assert.Equal("Theo Tech", (string?)marker["holderName"]);
        Assert.NotNull(marker["dueBackAt"]);
        Assert.NotNull(marker["checkedOutAt"]);

        var requester = await fx.UserAsync(x.O, BaselineRoles.Requester, "req"); // assets.view, no custody.view
        var noView = await R4Assets.DetailAsync(requester.Client, x.Asset);
        Assert.True((bool)noView["custody"]!["checkedOut"]!);
        Assert.Null(noView["custody"]!["holderName"]?.GetValue<string>());
        Assert.DoesNotContain("Theo Tech", noView.ToJsonString(), StringComparison.Ordinal);

        var pump = await AssetInAsync(x.Admin, x.S.PumpClass, x.S.Room1, "Pump detail");
        Assert.False((bool)(await R4Assets.DetailAsync(x.Admin, pump))["isPortable"]!);
    }

    [Fact] // asset list (changed): items carry checkedOut and custodyOverdue; filter checkedOut=true lists only assets that are out
    public async Task Custody_AssetList_GivenOneOutOneIn_WhenFilteringCheckedOut_ThenOnlyTheOutAsset()
    {
        var x = await SetupAsync(fx, "r2e-alist");
        var idle = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, "Idle drill");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));

        var all = await OkAsync(await x.Admin.GetAsync($"/api/v1/assets?classId={x.ToolClass}&pageSize=100"), "list");
        var outItem = all["items"]!.AsArray().Single(i => (string?)i!["id"] == x.Asset.ToString())!;
        var idleItem = all["items"]!.AsArray().Single(i => (string?)i!["id"] == idle.ToString())!;
        Assert.True((bool)outItem["checkedOut"]!);
        Assert.False((bool)outItem["custodyOverdue"]!);
        Assert.False((bool)idleItem["checkedOut"]!);

        var filtered = await OkAsync(await x.Admin.GetAsync($"/api/v1/assets?classId={x.ToolClass}&checkedOut=true&pageSize=100"), "checkedOut filter");
        var ids = filtered["items"]!.AsArray().Select(i => (string)i!["id"]!).ToList();
        Assert.Contains(x.Asset.ToString(), ids);
        Assert.DoesNotContain(idle.ToString(), ids);
    }

    [Fact] // class form (changed): isPortable on the class view and PUT; clearing it with an open record -> 409 class_has_open_custody; after return it clears
    public async Task Custody_Class_GivenOpenRecord_WhenClearingPortable_Then409ThenAllowedAfterReturn()
    {
        var x = await SetupAsync(fx, "r2e-cls");
        var view = await OkAsync(await x.Admin.GetAsync($"/api/v1/asset-classes/{x.ToolClass}"), "class view");
        Assert.True((bool)view["isPortable"]!);
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));

        await RefusedAsync(await x.Admin.PutAsync($"/api/v1/asset-classes/{x.ToolClass}", ClassBody(view, false)), HttpStatusCode.Conflict, "class_has_open_custody", "clear portable while out");
        Assert.True((bool)(await OkAsync(await x.Admin.GetAsync($"/api/v1/asset-classes/{x.ToolClass}"), "class after refusal"))["isPortable"]!);

        await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(rec)}/check-in", CheckIn("good", Rv(rec))), "return");
        var fresh = await OkAsync(await x.Admin.GetAsync($"/api/v1/asset-classes/{x.ToolClass}"), "class fresh");
        var cleared = await OkAsync(await x.Admin.PutAsync($"/api/v1/asset-classes/{x.ToolClass}", ClassBody(fresh, false)), "clear portable");
        Assert.False((bool)cleared["isPortable"]!);

        // setting it on the Pump class through PUT makes its assets portable
        var pump = await OkAsync(await x.Admin.GetAsync($"/api/v1/asset-classes/{x.S.PumpClass}"), "pump class");
        Assert.False((bool)pump["isPortable"]!);
        Assert.True((bool)(await OkAsync(await x.Admin.PutAsync($"/api/v1/asset-classes/{x.S.PumpClass}", ClassBody(pump, true)), "set portable"))["isPortable"]!);
    }

    private static object ClassBody(JsonObject v, bool isPortable) => new
    {
        name = (string?)v["name"], description = (string?)v["description"], parentClassId = (string?)v["parentClassId"], namingConvention = (string?)v["namingConvention"],
        defaultCriticalityLevelId = (string?)v["defaultCriticalityLevelId"], downtimeRatePerHour = (decimal?)v["currentRate"]?["ratePerHour"], defaultFields = Array.Empty<object>(),
        rowVersion = (int)v["rowVersion"]!, note = "QA custody", isPortable,
    };

    // =========================================================================================== fn-ast-custody-guard (spec 4.6)

    [Theory] // spec 11 item 3: retire (modes block/retire/detach) and dispose of an out asset -> 409 asset_checked_out; nothing changed, no asset audit
    [InlineData("retire-block")]
    [InlineData("dispose")]
    public async Task Custody_Guard_GivenOutAsset_WhenRetiringOrDisposing_Then409AssetCheckedOutAndNothingChanged(string action)
    {
        var x = await SetupAsync(fx, "r2e-grd");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Retirement reason", "end_of_life");
        var before = await SnapshotAsync(x.O.Org.OrgId, x.Asset);
        var rv = await R4Assets.RowVersionAsync(x.Admin, x.Asset);

        var res = action == "dispose"
            ? await x.Admin.PostAsync($"/api/v1/assets/{x.Asset}/dispose", new { disposalDate = await fx.TodayAsync(x.O.Org.OrgId), disposalMethod = "Scrap", disposalValue = 0m, reasonValueId = reason, rowVersion = rv })
            : await x.Admin.PostAsync($"/api/v1/assets/{x.Asset}/retire", new { reasonValueId = reason, children = "block", rowVersion = rv });

        var problem = await RefusedAsync(res, HttpStatusCode.Conflict, "asset_checked_out", action);
        Assert.Contains("Theo Tech", (string?)problem!["detail"] ?? problem.ToJsonString(), StringComparison.Ordinal); // "This asset is checked out to <holder> until it is checked in."
        Assert.Equal(before, await SnapshotAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @a AND action IN ('asset.retired','asset.disposed')", ("a", x.Asset)));
    }

    [Fact] // spec 4.6: transfer request of an out asset -> 409 asset_checked_out, no transfer row
    public async Task Custody_Guard_GivenOutAsset_WhenRequestingTransfer_Then409AndNoTransferRow()
    {
        var x = await SetupAsync(fx, "r2e-trq");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");

        await RefusedAsync(await x.Admin.PostAsync("/api/v1/transfers", new { assetId = x.Asset, toLocationId = x.S.Room2, reasonValueId = reason, childrenFollow = false }),
            HttpStatusCode.Conflict, "asset_checked_out", "transfer request");

        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = @a", ("a", x.Asset)));
    }

    [Fact] // spec 4.6: an approved transfer whose asset was checked out meanwhile cannot be completed: 409 asset_checked_out; transfer stays approved, asset not moved
    public async Task Custody_Guard_GivenApprovedTransferAndAssetCheckedOutSince_WhenCompleting_Then409AndNotMoved()
    {
        var x = await SetupAsync(fx, "r2e-tcp");
        var admin2 = await fx.Admin2Async(x.O);
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");
        var created = await R3.CreatedJsonAsync(await x.Admin.PostAsync("/api/v1/transfers", new { assetId = x.Asset, toLocationId = x.S.Room2, reasonValueId = reason, childrenFollow = false }));
        var tid = (string)created["id"]!;
        var mine = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/transfers/{tid}"));
        var approved = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/approve", new { rowVersion = (int)mine["rowVersion"]! }));
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var before = await SnapshotAsync(x.O.Org.OrgId, x.Asset);

        await RefusedAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/complete", new { rowVersion = (int)approved["rowVersion"]! }), HttpStatusCode.Conflict, "asset_checked_out", "complete");

        Assert.Equal("approved", (string?)(await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/transfers/{tid}")))["status"]);
        Assert.Equal(before, await SnapshotAsync(x.O.Org.OrgId, x.Asset));
    }

    [Fact] // spec 4.6 + R3: a parent (not portable) whose following child is out: retire with children "retire" and a children-follow transfer are refused whole; nothing changed
    public async Task Custody_Guard_GivenParentWithChildOut_WhenRetiringWithChildrenOrTransferringWithChildren_Then409AndNothingChanged()
    {
        var x = await SetupAsync(fx, "r2e-par2");
        var parent = await AssetInAsync(x.Admin, x.S.PumpClass, x.S.Room1, "Pump skid");
        var child = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, "Skid service kit", parent: parent);
        await CheckOutOkAsync(x.Admin, CheckOut(child));
        var retireReason = await fx.ListValueAsync(x.O.Org.OrgId, "Retirement reason", "end_of_life");
        var transferReason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");
        var beforeP = await SnapshotAsync(x.O.Org.OrgId, parent);
        var beforeC = await SnapshotAsync(x.O.Org.OrgId, child);

        await RefusedAsync(await x.Admin.PostAsync($"/api/v1/assets/{parent}/retire", new { reasonValueId = retireReason, children = "retire", rowVersion = await R4Assets.RowVersionAsync(x.Admin, parent) }),
            HttpStatusCode.Conflict, "asset_checked_out", "retire parent with children");
        await RefusedAsync(await x.Admin.PostAsync("/api/v1/transfers", new { assetId = parent, toLocationId = x.S.Room2, reasonValueId = transferReason, childrenFollow = true }),
            HttpStatusCode.Conflict, "asset_checked_out", "transfer parent with children");

        Assert.Equal(beforeP, await SnapshotAsync(x.O.Org.OrgId, parent));
        Assert.Equal(beforeC, await SnapshotAsync(x.O.Org.OrgId, child));
        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = ANY(@ids)", ("ids", new[] { parent, child })));
        // control: detach mode leaves the child alone, so the parent alone retires (the out child is not part of the action)
        var detached = await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{parent}/retire", new { reasonValueId = retireReason, children = "detach", rowVersion = await R4Assets.RowVersionAsync(x.Admin, parent) }));
        Assert.Equal("retired", (string?)detached["status"]);
    }

    [Fact] // spec 4.6: class change of an out asset to a non-portable class -> 409 asset_checked_out; to another portable class is allowed; setting out of service while out is allowed
    public async Task Custody_Guard_GivenOutAsset_WhenChangingClassOrStatus_ThenNonPortable409PortableAndOutOfServiceAllowed()
    {
        var x = await SetupAsync(fx, "r2e-clsch");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset));
        var otherTools = await fx.ClassAsync(x.O.Org.OrgId, "Meters" + Suffix());
        await fx.MakePortableAsync(x.O.Org.OrgId, otherTools);

        await RefusedAsync(await x.Admin.PutAsync($"/api/v1/assets/{x.Asset}", UpdateBody(await R4Assets.DetailAsync(x.Admin, x.Asset), x.S.PumpClass)), HttpStatusCode.Conflict, "asset_checked_out", "to pump class");
        Assert.Equal(x.ToolClass.ToString(), (string?)(await R4Assets.DetailAsync(x.Admin, x.Asset))["classId"]);

        var moved = await OkAsync(await x.Admin.PutAsync($"/api/v1/assets/{x.Asset}", UpdateBody(await R4Assets.DetailAsync(x.Admin, x.Asset), otherTools)), "to another portable class");
        Assert.Equal(otherTools.ToString(), (string?)moved["classId"]);

        await SetStatusAsync(fx, x.Admin, x.O.Org.OrgId, x.Asset, "out_of_service");
        Assert.Equal("out_of_service", await fx.AssetStatusAsync(x.O.Org.OrgId, x.Asset));
        Assert.Equal(1L, await fx.OpenRowsAsync(x.O.Org.OrgId, x.Asset)); // still out: out of service does not return it
    }

    private static object UpdateBody(JsonObject d, Guid classId) => new
    {
        name = (string?)d["name"], classId, parentAssetId = (string?)d["parent"]?["id"], description = (string?)d["description"], manufacturer = (string?)d["manufacturer"],
        model = (string?)d["model"], serialNumber = (string?)d["serialNumber"], criticalityLevelId = (string?)d["criticalityLevelId"], safetyCritical = (bool)d["safetyCritical"]!,
        installDate = (string?)d["installDate"], purchaseDate = (string?)d["purchaseDate"], purchaseCost = (decimal?)d["purchaseCost"], replacementValue = (decimal?)d["replacementValue"],
        supplierName = (string?)d["supplierName"], markComplete = false, acknowledgedWarnings = new[] { AssetWarningCodes.NamingConvention, AssetWarningCodes.SimilarName }, rowVersion = (int)d["rowVersion"]!,
    };

    [Fact] // conditions: GET /custody/conditions answers the active values good, fair, worn, damaged
    public async Task Custody_Conditions_GivenSeededList_WhenReading_ThenFourDefaultValues()
    {
        var x = await SetupAsync(fx, "r2e-conds");
        var res = await x.Admin.GetAsync($"{Base}/conditions");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"conditions: {(int)res.StatusCode} {text}");
        var node = JsonNode.Parse(text)!;
        var items = node is JsonArray arr ? arr : node["items"]!.AsArray();
        var codes = items.Select(i => (string?)i!["code"]).ToList();
        foreach (var c in new[] { "good", "fair", "worn", "damaged" }) Assert.Contains(c, codes);
    }

    // =========================================================================================== Gate 4 (Compliance/Security findings)

    [Fact] // CSE-R2-02: a user with assets.edit (and transfers.create) but no custody.view at the site retires / requests a transfer of an out asset: 409 asset_checked_out whose detail does NOT name the holder; a custody.view holder still sees "checked out to <name>"
    public async Task CSE_R2_02_GivenEditorWithoutCustodyView_WhenRetiringOrTransferringOutAsset_Then409WithoutHolderName()
    {
        var x = await SetupAsync(fx, "cse02-guard");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));
        var role = await CustomRoleAsync(x.Admin, "QA asset editor", "assets.view", "assets.edit", "locations.view", "transfers.view", "transfers.create");
        var email = $"aed.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(x.O.Org.OrgId, "Eddie Editor", email, role);
        var editor = await fx.SessionAsync(x.O.Org.Code, email);
        var retireReason = await fx.ListValueAsync(x.O.Org.OrgId, "Retirement reason", "end_of_life");
        var transferReason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");
        const string Neutral = "This asset is checked out and must be checked in first.";

        var retire = await RefusedAsync(await editor.PostAsync($"/api/v1/assets/{x.Asset}/retire", new { reasonValueId = retireReason, children = "block", rowVersion = await R4Assets.RowVersionAsync(x.Admin, x.Asset) }),
            HttpStatusCode.Conflict, "asset_checked_out", "editor retire");
        Assert.Equal(Neutral, (string?)retire!["detail"]);
        Assert.DoesNotContain("Theo Tech", retire.ToJsonString(), StringComparison.Ordinal);

        var transfer = await RefusedAsync(await editor.PostAsync("/api/v1/transfers", new { assetId = x.Asset, toLocationId = x.S.Room2, reasonValueId = transferReason, childrenFollow = false }),
            HttpStatusCode.Conflict, "asset_checked_out", "editor transfer request");
        Assert.Equal(Neutral, (string?)transfer!["detail"]);
        Assert.DoesNotContain("Theo Tech", transfer.ToJsonString(), StringComparison.Ordinal);

        // control: the administrator (custody.view at the site) is told who has it
        var adminRetire = await RefusedAsync(await x.Admin.PostAsync($"/api/v1/assets/{x.Asset}/retire", new { reasonValueId = retireReason, children = "block", rowVersion = await R4Assets.RowVersionAsync(x.Admin, x.Asset) }),
            HttpStatusCode.Conflict, "asset_checked_out", "admin retire");
        Assert.Contains("checked out to Theo Tech", (string?)adminRetire!["detail"] ?? string.Empty, StringComparison.Ordinal);
    }

    // =========================================================================================== Gate 4 /code-review (CR-02, CR-04, CR-09)

    [Fact] // CR-02: the asset timeline names the holder only to custody.view holders at the site; an assets.view-only reader sees "Checked out" without the name
    public async Task CR_02_GivenOutAsset_WhenTimelineReadWithAndWithoutCustodyView_ThenHolderNameOnlyWithCustodyView()
    {
        var x = await SetupAsync(fx, "cr02-timeline");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId));

        var withView = await x.Admin.GetAsync($"/api/v1/timeline/assets/{x.Asset}");
        var withText = await withView.Content.ReadAsStringAsync();
        Assert.True(withView.StatusCode == HttpStatusCode.OK, $"admin timeline: {(int)withView.StatusCode} {withText}");
        Assert.Contains("Checked out to Theo Tech", withText, StringComparison.Ordinal); // control: the custody event is on the timeline

        var requester = await fx.UserAsync(x.O, BaselineRoles.Requester, "reqtl"); // assets.view, no custody.view
        var noView = await requester.Client.GetAsync($"/api/v1/timeline/assets/{x.Asset}");
        var noText = await noView.Content.ReadAsStringAsync();
        Assert.True(noView.StatusCode == HttpStatusCode.OK, $"requester timeline: {(int)noView.StatusCode} {noText}");
        Assert.Contains("Checked out", noText, StringComparison.Ordinal);
        Assert.DoesNotContain("Theo Tech", noText, StringComparison.Ordinal);
    }

    [Theory] // CR-04: the holder must hold custody.view at the site (else they could not see or return the item): a Requester or Driver (assets.view only) -> 422 custody_holder_invalid; a Technician is accepted
    [InlineData(BaselineRoles.Requester)]
    [InlineData(BaselineRoles.OperatorDriver)]
    public async Task CR_04_GivenHolderWithoutCustodyView_WhenCheckingOutToThem_Then422HolderInvalid(string role)
    {
        var x = await SetupAsync(fx, "cr04-holder");
        var email = $"h.{Guid.NewGuid():N}"[..14] + $"@{x.O.Org.Code}.test";
        var holder = await fx.CreateUserAsync(x.O.Org.OrgId, "Hal Holder", email, role);

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/check-out", CheckOut(x.Asset, holder: holder)), (HttpStatusCode)422, "custody_holder_invalid", $"holder {role}");
        Assert.Equal(0L, await fx.AllRowsAsync(x.O.Org.OrgId, x.Asset));

        var ok = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId)); // control: a Technician holds custody.view
        Assert.Equal(x.O.Org.TechId, Guid.Parse((string)ok["holderUserId"]!));
    }

    /// <summary>IClock = real time plus a shift (CR-09). One host for the class; the shift is 0 except inside a test step.</summary>
    private sealed class ShiftClock : Wrenchwell.SharedKernel.IClock
    {
        public TimeSpan Shift { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Shift;
    }

    private static readonly ShiftClock Shifted = new();
    private static readonly object ShiftGate = new();
    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? _shiftHost;

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> ShiftHost
    {
        get
        {
            lock (ShiftGate)
            {
                _ = fx.Api;
                return _shiftHost ??= fx.Api.WithWebHostBuilder(b => Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(b,
                    s => s.AddSingleton<Wrenchwell.SharedKernel.IClock>(Shifted)));
            }
        }
    }

    [Fact] // CR-09: the asset list's custodyOverdue follows the injected IClock like the asset detail marker: with the clock past due-back (job not run) both say overdue; before it, both say not
    public async Task CR_09_GivenOpenRecord_WhenHostClockBeforeAndAfterDueBack_ThenListOverdueMatchesDetailMarker()
    {
        var x = await SetupAsync(fx, "cr09-clock");
        await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, due: DateTimeOffset.UtcNow.AddMinutes(2)));
        var email = $"clk.{Guid.NewGuid():N}"[..16] + $"@{x.O.Org.Code}.test";
        await fx.CreateUserAsync(x.O.Org.OrgId, "Cal Clock", email, BaselineRoles.Administrator);
        Shifted.Shift = TimeSpan.Zero;
        var viewer = await ApiClient.SignInWithEnrolmentAsync(ShiftHost, x.O.Org.Code, email, fx.Password);

        async Task<(bool List, bool Detail)> ReadAsync()
        {
            var list = await OkAsync(await viewer.GetAsync($"/api/v1/assets?classId={x.ToolClass}&pageSize=100"), "asset list");
            var item = list["items"]!.AsArray().Single(i => (string?)i!["id"] == x.Asset.ToString())!;
            var detail = await R4Assets.DetailAsync(viewer, x.Asset);
            return ((bool)item["custodyOverdue"]!, (bool)detail["custody"]!["overdue"]!);
        }

        try
        {
            var before = await ReadAsync();
            Assert.Equal((false, false), before); // clock before due-back

            Shifted.Shift = TimeSpan.FromMinutes(5); // due-back now in the past for the host; the overdue job has not run
            var after = await ReadAsync();
            Assert.True(after.Detail, "control: the detail marker follows the host clock");
            Assert.True(after.List, "the asset list's custodyOverdue follows the same clock as the detail marker");
        }
        finally
        {
            Shifted.Shift = TimeSpan.Zero;
        }
    }
}
