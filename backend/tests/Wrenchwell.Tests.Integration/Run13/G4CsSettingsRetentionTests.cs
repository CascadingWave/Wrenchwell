using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Gate 4 Compliance/Security pass (red first, STAGED: not compiled, not run). Synthetic data only.
/// CS13-16 a superseded, future-dated pack site setting comes back into force on its date (PackSiteSettingService.cs:102-111 supersedes every
///         approved row; PackSettingReads.cs:48-53 reads superseded rows and picks the latest effective_from).
/// CS13-18 the clock-slot retention anchor of a pack-record field date reads the raw fields (RetentionSlots.cs:97-99), not the date corrected by addendum.
/// CS13-19 (Low, DB hardening, included because it is cheap) app.pack_record.offline_unverified and client_hold_as_of are not write-once (M221 has no
///         trigger; M215:31 is the precedent).
/// </summary>
public sealed class G4CsSettingsRetentionTests(TestDatabase fx)
{
    [Fact] // CS13-16 (red): X second_certifier_review_first=false approved from 15 December, then Y=true approved from 1 December (X superseded): on 16 December the value in force is still true (today X comes back: false, with no approved decision in force)
    public async Task CS13_16_GivenSupersededFutureSetting_WhenItsDateArrives_ThenNotBackInForce()
    {
        var d = await DvirWorldAsync(fx, "g4cs16");
        await F2.MoveAsync(fx, d.W, At(11, 20, 9));
        await SettingAsync(d.W, SecondCertifier, false, d.North, R5.Iso(Date(12, 15)));
        await SettingAsync(d.W, SecondCertifier, true, d.North, R5.Iso(Date(12, 1)));
        await F2.MoveAsync(fx, d.W, At(12, 16, 9));
        var (value, _) = await InForceAsync(d.W.Dana, d.North, SecondCertifier);
        Assert.Equal("true", value);
    }

    [Fact] // CS13-18 (red; retention figure): a signed periodic report dated 10 January is corrected by addendum to 10 June; after the slot pass its periodic_inspection_report slot anchor is 10 June (today 10 January: retention ends five months early)
    public async Task CS13_18_GivenInspectionDateCorrected_WhenSlotsRun_ThenAnchorFollowsAddendum()
    {
        var p = await InspectionWorldAsync(fx, "g4cs18", At(1, 9, 8));
        var rec = await SignedReportAsync(fx, p, Date(1, 10), FourPass, title: "PIR-DATE");
        await F2.MoveAsync(fx, p.W, At(6, 12, 9));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Dana, rec, "inspection_date", R5.Iso(Date(6, 10)), "Date typed wrong on the form"), "inspection date corrected");
        await R9Calc.OkAsync(await p.Dana.PostAsync($"{F13.V1}/records/eligibility/run", new { }), "eligibility and slot pass");
        var anchors = await fx.AsAppAsync(p.Org, c => Sql.RowsAsync(c, "SELECT anchor_date::text FROM rules.retention_anchor_stamp WHERE record_id = @r", ("r", rec)));
        Assert.Contains(R5.Iso(Date(6, 10)), anchors);
        Assert.DoesNotContain(R5.Iso(Date(1, 10)), anchors);
    }

    [Fact] // CS13-19 (Low, red): as the application role, clearing offline_unverified or rewriting client_hold_as_of on a pack record is refused by the database
    public async Task CS13_19_GivenOfflineFlag_WhenAppRoleUpdates_ThenRefused()
    {
        var d = await DvirWorldAsync(fx, "g4cs19");
        var dvir = IdOf(await NoDefectReportAsync(d.Jamal, d.T114));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET offline_unverified = true, client_hold_as_of = now() WHERE id = @r", ("r", dvir));
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(d.Org, c => Sql.ExecAsync(c, "UPDATE app.pack_record SET offline_unverified = false WHERE id = @r", ("r", dvir))));
        Assert.NotNull(ex);
        var ex2 = await Record.ExceptionAsync(() => fx.AsAppAsync(d.Org, c => Sql.ExecAsync(c, "UPDATE app.pack_record SET client_hold_as_of = NULL WHERE id = @r", ("r", dvir))));
        Assert.NotNull(ex2);
    }
}
