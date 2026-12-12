using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4, calibration (INV-30, CL1-CL3; r4_design.md K227-K229 and section 5): the asset must be a measuring instrument (422
/// not_an_instrument), point / tolerance / next_due / performed_on_in_future errors, the server-computed result pass | adjusted | fail, approval
/// by a person who is neither the performer nor the recorder (409 approver_is_performer), the record sealed after approval (API 409 and the
/// database trigger), ONE follow-up corrective work order (source calibration, replay safe) on an out-of-tolerance approval with the impact
/// list, and isolation. Tolerance 10.00 +/- 0.05 bar. The administrator records, a separate performer is named, the second administrator
/// approves. Assumption Q26 (R5R4Support). Red until R4 exists.
/// </summary>
public sealed class R4CalibrationTests(TestDatabase fx)
{
    private sealed record Cal(R2Pm.Ctx C, Ctx I, Guid Asset, U Performer);

    private async Task<Cal> InstrumentAsync(string key = "r5r4-cal", bool flag = true)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var inv = await ForWoAsync(fx, c.X);
        var asset = await R3Pm.NewAssetAsync(c);
        if (flag) await OkAsync(await SetInstrumentAsync(c.Admin, asset), "flag the instrument");
        var performer = await inv.RoleUserAsync(fx, "calperformer", "inventory.view", "inventory.create", "inventory.edit", "assets.view");
        return new Cal(c, inv, asset, performer);
    }

    private static Task<long> FollowUpsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE source = 'calibration'");

    [Fact] // INV-30-AC1 / AC2 / CL1: an unflagged asset is refused 422 not_an_instrument; once flagged (read back on the asset) a record as-found 10.08 / as-left 10.01 is a Draft CAL- with result adjusted, exact decimals stored, calibration.recorded audited
    public async Task INV30_AC2_GivenInstrument_WhenRecorded_ThenDraftAdjustedExactDecimals()
    {
        var k = await InstrumentAsync(flag: false);
        var body = CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.08m, 10.01m));
        await RefusedAsync(await RecordCalAsync(k.C.Admin, body), 422, "not_an_instrument", "not an instrument");
        await OkAsync(await SetInstrumentAsync(k.C.Admin, k.Asset), "flag");
        Assert.True((bool?)(await StatusAsync(await k.C.Admin.GetAsync($"{Inv.Api}/assets/{k.Asset}"), HttpStatusCode.OK, "GET asset"))["measuringInstrument"] ?? false);
        var seq = await MaxSeqAsync(fx, k.C.Org);

        var rec = await RecordCalOkAsync(k.C.Admin, body);

        Assert.StartsWith("CAL-", S(rec, "number"), StringComparison.Ordinal);
        Assert.Equal("draft|adjusted", S(rec, "state") + "|" + S(rec, "result"));
        var point = await fx.AsAppAsync(k.C.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT as_found_value::text || '|' || as_left_value::text || '|' || found_in_tolerance || '|' || left_in_tolerance FROM app.calibration_point WHERE record_id = @r", ("r", Id(rec))));
        Assert.Equal("10.080000|10.010000|false|true", point);
        Assert.Equal(1L, await AuditSinceAsync(fx, k.C.Org, CalibrationRecordedEv, seq));
    }

    [Theory] // INV-30 result rule: pass when every as-found is in tolerance; adjusted when an out point is left in tolerance; fail otherwise
    [InlineData("10.02", null, "pass")]
    [InlineData("9.96", null, "pass")]
    [InlineData("10.08", "10.01", "adjusted")]
    [InlineData("10.08", "10.07", "fail")]
    public async Task INV30_Result_GivenPoints_WhenRecorded_ThenServerComputesResult(string asFound, string? asLeft, string expected)
    {
        var k = await InstrumentAsync();
        var found = decimal.Parse(asFound, System.Globalization.CultureInfo.InvariantCulture);
        decimal? left = asLeft is null ? null : decimal.Parse(asLeft, System.Globalization.CultureInfo.InvariantCulture);

        var rec = await RecordCalOkAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, noNextDue: expected == "fail", points: CalPoint(found, left)));

        Assert.Equal(expected, S(rec, "result"));
    }

    [Fact] // INV-30 errors (422): no point -> point_required; no tolerance -> tolerance_required; a pass without next due -> next_due_required; performed tomorrow -> performed_on_in_future; nothing stored
    public async Task INV30_Errors_GivenInvalidRecords_WhenRecorded_Then422Codes()
    {
        var k = await InstrumentAsync();
        var before = await fx.CountAsync(k.C.Org, "SELECT count(*) FROM app.calibration_record");

        await RefusedAsync(await RecordCalAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id)), 422, "point_required", "no point");
        await RefusedAsync(await RecordCalAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.01m, plus: null))), 422, "tolerance_required", "no tolerance");
        await RefusedAsync(await RecordCalAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, noNextDue: true, points: CalPoint(10.01m))), 422, "next_due_required", "no next due");
        await RefusedAsync(await RecordCalAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, Today.AddDays(1), points: CalPoint(10.01m))), 422, "performed_on_in_future", "tomorrow");

        Assert.Equal(before, await fx.CountAsync(k.C.Org, "SELECT count(*) FROM app.calibration_record"));
    }

    [Fact] // INV-30-AC4 / K228: the performer and the recorder approving are both 409 approver_is_performer; the record stays Draft
    public async Task INV30_AC4_GivenPerformerOrRecorder_WhenApproving_Then409ApproverIsPerformer()
    {
        var k = await InstrumentAsync();
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.01m))));

        await RefusedAsync(await ApproveCalAsync(k.Performer.Client, rec), 409, "approver_is_performer", "performer approves");
        await RefusedAsync(await ApproveCalAsync(k.C.Admin, rec), 409, "approver_is_performer", "recorder approves");

        Assert.Equal("draft", S(await RowAsync(fx, k.C.Org, "calibration_record", rec), "state"));
    }

    [Fact] // INV-30-AC3 / CL3: another person approves (Approved, calibration.approved audited, no follow-up for a pass); a later PUT is 409 calibration_sealed; ww_app UPDATE of the record and its points is refused by the database
    public async Task INV30_AC3_GivenApproved_WhenEditedThroughApiOrDatabase_ThenSealed()
    {
        var k = await InstrumentAsync();
        var body = CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.01m));
        var rec = Id(await RecordCalOkAsync(k.C.Admin, body));
        var seq = await MaxSeqAsync(fx, k.C.Org);

        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve");

        var row = await RowAsync(fx, k.C.Org, "calibration_record", rec);
        Assert.Equal("approved|" + k.C.X.O.Admin2Id, S(row, "state") + "|" + S(row, "approved_by"));
        Assert.Null(S(row, "follow_up_work_order_id"));
        Assert.Equal(1L, await AuditSinceAsync(fx, k.C.Org, CalibrationApprovedEv, seq));
        body["note"] = "tamper (QA)";
        body["rowVersion"] = (int?)row["row_version"];
        await RefusedAsync(await OpPutAsync(k.C.Admin, $"{Calibration}/{rec}", body), 409, "calibration_sealed", "edit a sealed record");
        foreach (var sql in new[] { "UPDATE app.calibration_record SET note = 'tamper' WHERE id = @r", "UPDATE app.calibration_point SET as_found_value = 10 WHERE record_id = @r" })
        {
            var ex = await fx.AsAppAsync(k.C.Org, c => Sql.RaisesAsync(c, sql, ("r", rec)));
            Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege || ex.SqlState.StartsWith("WW", StringComparison.Ordinal), $"{sql}: {ex.SqlState} {ex.MessageText}");
        }
    }

    [Fact] // INV-30-AC5 / AC9 / K229: an out-of-tolerance record approved creates ONE corrective follow-up order (source calibration, id stored); the approve retried with the same operation id answers the stored order; a second approve is refused and still one order; the impact list names the order closed on the instrument since the last passing record
    public async Task INV30_AC5_GivenFailApproved_WhenRetried_ThenOneFollowUpAndImpactList()
    {
        var k = await InstrumentAsync("r5r4-cal-fail");
        var closed = await R8.OrderAsync(k.C, asset: k.Asset, title: "Pressure loop check before calibration (QA)");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed', last_closed_at = now() - interval '1 day' WHERE id = @w", ("w", closed));
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(k.Asset, k.Performer.Id, noNextDue: true, points: CalPoint(10.08m, 10.07m)))); // review fix C1: a fail sets no next due
        var op = Guid.NewGuid().ToString();

        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec, op), "approve the fail");
        Assert.True((await ApproveCalAsync(k.I.Admin2, rec, op)).IsSuccessStatusCode, "the retried approve answers the first result");
        var again = await ApproveCalAsync(k.I.Admin2, rec);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        Assert.Equal(1L, await FollowUpsAsync(fx, k.C.Org));
        var followUp = await fx.AsAppAsync(k.C.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE source = 'calibration'"));
        Assert.Equal(followUp.ToString(), S(await RowAsync(fx, k.C.Org, "calibration_record", rec), "follow_up_work_order_id"));
        var detail = await CalViewAsync(k.C.Admin, rec);
        Assert.Equal(followUp.ToString(), S(detail, "followUpWorkOrderId"));
        Assert.Contains(closed.ToString(), detail.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("closed", await fx.DbStatusAsync(k.C.Org, closed));
    }

    [Fact] // INV-30-AC8: another organization and a Site A user read a Site B instrument's record as 404 like a missing one; a user without inventory.view is 403 on the list
    public async Task INV30_AC8_GivenOtherOrgOutOfSiteOrNoVerb_WhenRequested_Then404And403()
    {
        var k = await InstrumentAsync("r5r4-cal-iso");
        var assetB = k.C.X.Site2Asset;
        await OkAsync(await SetInstrumentAsync(k.C.Admin, assetB), "flag the Site B instrument");
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(assetB, k.Performer.Id, points: CalPoint(10.01m))));
        var other = await R3Pm.CtxAsync(fx, "r5r4-cal-iso-b");
        var siteA = await SiteRoleUserAsync(fx, k.I, "r4calA", [k.C.Site], "inventory.view", "inventory.create", "inventory.edit");
        var none = await k.I.RoleUserAsync(fx, "r4calnone", "assets.view");
        var missing = await NotFoundBodyAsync(await siteA.Client.GetAsync($"{Calibration}/{Guid.CreateVersion7()}"), "missing");

        Assert.Equal(missing, await NotFoundBodyAsync(await siteA.Client.GetAsync($"{Calibration}/{rec}"), "out of site"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{Calibration}/{rec}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.Client.GetAsync(Calibration)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveCalAsync(siteA.Client, rec)).StatusCode);
        Assert.Equal("draft", S(await RowAsync(fx, k.C.Org, "calibration_record", rec), "state"));
    }
}
