using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-31 (red first): the driver review (FL13; D4). A driver_review entry (post_lock, own actor and time, status acknowledged or
/// unit_not_in_combination) with the driver's own PIN signature; reviewRequired on the start read; "unit not in this combination" only for a unit
/// that is not in the vehicle's current combination (422 fleet_unit_in_combination); one review per driver and scope (409
/// fleet_review_already_recorded); records.dvir.driver_reviewed and, for a held-then-certified vehicle, assets.hold.review_acknowledged (F1221).
/// </summary>
public sealed class FleetR2Flt31Tests(TestDatabase fx)
{
    private sealed record Reviewed(Dv D, Driver Amara, Guid Report, Guid Defect);

    /// <summary>T-114's report of 8 March (one lighting defect, by Jamal), certified repaired by Sofia on 9 March 14:40 against its completed order; Amara (badge) at Depot North.</summary>
    private async Task<Reviewed> CertifiedReportAsync(string key)
    {
        var d = await DvirWorldAsync(fx, key);
        var sofia = await SofiaAsync(fx, d.W);
        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var wo = (await WorkOrdersOfAsync(fx, d.Org, id)).Single();
        await MoveAsync(fx, d.W, At(3, 9, 14, 30));
        await OrderStatusAsync(fx, wo, "completed");
        await MoveAsync(fx, d.W, At(3, 9, 14, 40));
        await CertifiedAsync(sofia.Client, id, CertBody("certified", [defect], workOrder: wo), "Sofia certifies repaired");
        return new Reviewed(d, amara, id, defect);
    }

    [Fact] // FLT-31-AC1: on 10 March 05:55 Amara's start read has reviewRequired true with the report and its certification; her review with her own PIN adds one driver_review entry (acknowledged, Amara, server time), a pin signature, records.dvir.driver_reviewed and assets.hold.review_acknowledged
    public async Task FLT31_AC1_GivenCertifiedReport_WhenAmaraReviewsWithPin_ThenEntrySignatureAndAudits()
    {
        var r = await CertifiedReportAsync("31a1");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        var start = await StartAsync(r.Amara.Client, r.D.T114);
        Assert.Equal(true, (bool?)start["reviewRequired"]);
        Assert.Equal(r.Report, R9Calc.G(start["lastReport"], "id"));
        Assert.NotEmpty(R9Calc.Items(start["lastReport"]?["certifications"]));
        var signaturesBefore = (await SignatureRowsAsync(fx, r.D.Org, r.Report)).Count;

        await R12Rec.CreatedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)), "Amara reviews");
        var entry = await fx.AsAppAsync(r.D.Org, c => Sql.RowsAsync(c, """
            SELECT status, actor_user_id::text, post_lock::text, to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')
            FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'driver_review'
            """, ("r", r.Report)));
        Assert.Equal(["acknowledged|" + r.Amara.Id + "|true|" + Iso(At(3, 10, 5, 55))], entry);
        var sigs = await SignatureRowsAsync(fx, r.D.Org, r.Report);
        Assert.Equal(signaturesBefore + 1, sigs.Count);
        Assert.Contains("pin|" + r.Amara.Id + "|driver_review", sigs);
        Assert.Equal(1L, await AuditAboutAsync(fx, r.D.Org, DriverReviewed, r.Report));
        Assert.Equal(1L, await AuditAboutAsync(fx, r.D.Org, HoldAcknowledged, await HoldOfDefectAsync(fx, r.D.Org, r.Defect)));
        Assert.Equal(false, (bool?)(await StartAsync(r.Amara.Client, r.D.T114))["reviewRequired"]);
    }

    [Fact] // FLT-31-AC2: TR-27 coupled to T-114 until 9 March, then TR-31: Amara marks the TR-27 defect of the 8 March report unit_not_in_combination (stored); the same mark on a TR-31 defect is 422 fleet_unit_in_combination and nothing is stored
    public async Task FLT31_AC2_GivenUncoupledAndCoupledTrailers_WhenMarkedNotInCombination_ThenStoredThen422()
    {
        var d = await DvirWorldAsync(fx, "31a2");
        var hannah = await HannahAsync(fx, d.W);
        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin);
        var tr27 = await TruckAsync(fx, d.W, "TR-27", company: "AF-T27");
        var tr31 = await TruckAsync(fx, d.W, "TR-31", company: "AF-T31");
        var kind = await PackListLabelAsync(fx, d.Org, CouplingKinds, "Tractor and semitrailer");
        await CoupledAsync(hannah.Client, d.T114, tr27, D(3, 1), D(3, 9), kind);
        // Developer fix after green run 3: a coupling cannot start in the future (coupling_start_in_future); the clock moves to 9 March first
        await MoveAsync(fx, d.W, At(3, 9, 8));
        await CoupledAsync(hannah.Client, d.T114, tr31, D(3, 9), null, kind);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var first = IdOf(await DefectReportAsync(d.Jamal, d.T114, new Df("lighting", "Trailer marker lamp", "TR-27 left marker lamp out", tr27)));
        await MoveAsync(fx, d.W, At(3, 9, 18, 20));
        var second = IdOf(await DefectReportAsync(d.Jamal, d.T114, new Df("lighting", "Trailer marker lamp", "TR-31 left marker lamp out", tr31)));

        await MoveAsync(fx, d.W, At(3, 10, 5, 55));
        var d27 = (await DefectIdsAsync(fx, d.Org, first)).Single();
        var d31 = (await DefectIdsAsync(fx, d.Org, second)).Single();
        await R12Rec.CreatedAsync(await ReviewAsync(amara.Client, first, ReviewBody("unit_not_in_combination", [d27], amara.Pin)), "TR-27 is not in the combination");
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'driver_review' AND status = 'unit_not_in_combination'",
            ("r", first)));
        await R9Calc.RefusedAsync(await ReviewAsync(amara.Client, second, ReviewBody("unit_not_in_combination", [d31], amara.Pin)), 422, UnitInCombination, null, "TR-31 is in the combination");
        Assert.Equal(0L, await EntriesAsync(fx, d.Org, second, "driver_review"));
    }

    [Fact] // FLT-31-AC3 (negative): Amara confirms with a wrong PIN, then with Jamal's PIN: both 403, no entry and no signature, the badge lockout counts the failures, records.signature.refused
    public async Task FLT31_AC3_GivenWrongAndOthersPin_WhenReviewing_Then403AndCounted()
    {
        var r = await CertifiedReportAsync("31a3");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        var signatures = (await SignatureRowsAsync(fx, r.D.Org, r.Report)).Count;
        var seq = await R12Rec.SeqAsync(fx, r.D.Org);
        await R9Calc.RefusedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, "0000")), 403, PinInvalid, null, "a wrong PIN");
        await R9Calc.RefusedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, JamalPin)), 403, PinInvalid, null, "Jamal's PIN");
        Assert.Equal(0L, await EntriesAsync(fx, r.D.Org, r.Report, "driver_review"));
        Assert.Equal(signatures, (await SignatureRowsAsync(fx, r.D.Org, r.Report)).Count);
        Assert.True(await FailedPinsAsync(fx, r.D.Org, r.Amara.Id) >= 2, "the badge lockout counts both failures");
        Assert.True((await R12Rec.AuditSinceAsync(fx, r.D.Org, seq)).Count(a => a.StartsWith(SignatureRefused + "|", StringComparison.Ordinal)) >= 1, "records.signature.refused");
    }

    [Fact] // FLT-31-AC4: Amara reviews on 10 March and Jamal on 11 March: two entries; Amara's second review is 409 fleet_review_already_recorded; the report lists both drivers with times
    public async Task FLT31_AC4_GivenTwoDrivers_WhenReviewingOverDays_ThenTwoEntriesAndRepeat409()
    {
        var r = await CertifiedReportAsync("31a4");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        await R12Rec.CreatedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)), "Amara");
        await MoveAsync(fx, r.D.W, At(3, 11, 6, 5));
        await R12Rec.CreatedAsync(await ReviewAsync(r.D.Jamal.Client, r.Report, ReviewBody("acknowledged", null, r.D.Jamal.Pin)), "Jamal");
        await R9Calc.RefusedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)), 409, ReviewAlready, null, "Amara again");
        Assert.Equal(2L, await EntriesAsync(fx, r.D.Org, r.Report, "driver_review"));
        var view = await R9Calc.OkAsync(await r.Amara.Client.GetAsync(ReportPath(r.Report)), "the report");
        var reviewers = R9Calc.Items(view["reviews"]).Select(x => R9Calc.G(x, "driverUserId")).ToList();
        Assert.Contains(r.Amara.Id, reviewers);
        Assert.Contains(r.D.Jamal.Id, reviewers);
        Assert.All(R9Calc.Items(view["reviews"]), x => Assert.NotNull(R9Calc.S(x, "recordedAt")));
    }

    [Fact] // FLT-31-AC4 (concurrency): two review posts of Amara at the same moment: one 201, the other 409 fleet_review_already_recorded, one entry
    public async Task FLT31_AC4_GivenSameDriver_WhenReviewingTwiceAtOnce_ThenOneEntry()
    {
        var r = await CertifiedReportAsync("31a4c");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        var both = await Task.WhenAll(ReviewAsync(r.Amara.Client.Clone(Host(fx)), r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)),
            ReviewAsync(r.Amara.Client.Clone(Host(fx)), r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)));
        Assert.Equal(1, both.Count(x => x.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(x => !x.IsSuccessStatusCode), 409, ReviewAlready, null, "the second at once");
        Assert.Equal(1L, await EntriesAsync(fx, r.D.Org, r.Report, "driver_review"));
    }

    [Fact] // FLT-31-AC5: Bravo's badge driver and an Alpha driver at Depot South only posting a review for Alpha's report get the unknown-id 404 body and nothing is stored
    public async Task FLT31_AC5_GivenBravoAndOutOfSiteDrivers_WhenReviewing_ThenSame404()
    {
        var r = await CertifiedReportAsync("31a5");
        var bravo = await BravoFleetAsync(fx, r.D.W, "31a5");
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        await SwitchOnAsync(r.D.W.X, r.D.W.PackId, r.D.South);
        var south = await BadgeDriverAsync(fx, r.D.W.X, r.D.Dana, "Southie", r.D.South, "2468");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        foreach (var who in new[] { colin, south })
            await SameNotFoundAsync(() => ReviewAsync(who.Client, Guid.CreateVersion7(), ReviewBody("acknowledged", null, who.Pin)),
                () => ReviewAsync(who.Client, r.Report, ReviewBody("acknowledged", null, who.Pin)), who.Name + " reviews");
        Assert.Equal(0L, await EntriesAsync(fx, r.D.Org, r.Report, "driver_review"));
    }

    [Fact] // FLT-31-AC5 NC1/NC2: Amara at Depot North reviews (201) and reads the report with her entry
    public async Task NC2_FLT31_AC5_GivenAmara_WhenReviewingAndReading_ThenServed()
    {
        var r = await CertifiedReportAsync("31a5n");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        await R12Rec.CreatedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)), "NC1: Amara reviews");
        var view = await R9Calc.OkAsync(await r.Amara.Client.GetAsync(ReportPath(r.Report)), "NC2: Amara reads the report");
        Assert.Contains(R9Calc.Items(view["reviews"]), x => R9Calc.G(x, "driverUserId") == r.Amara.Id);
    }

    [Fact] // FLT-31-AC6: the review entry cannot be edited or deleted (PATCH status and DELETE answer 405, or 409 entry_append_only / entry_immutable); the entry is unchanged
    public async Task FLT31_AC6_GivenReviewEntry_WhenPatchedOrDeleted_ThenRefusedAndUnchanged()
    {
        var r = await CertifiedReportAsync("31a6");
        await MoveAsync(fx, r.D.W, At(3, 10, 5, 55));
        await R12Rec.CreatedAsync(await ReviewAsync(r.Amara.Client, r.Report, ReviewBody("acknowledged", null, r.Amara.Pin)), "Amara reviews");
        var entry = Guid.Parse(await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT id::text FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'driver_review'", ("r", r.Report))));
        var before = await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(e)::text FROM app.pack_record_entry e WHERE id = @e", ("e", entry)));
        foreach (var res in new[]
                 {
                     await R12Rec.EntryStatusAsync(r.D.Dana, r.Report, entry, new { toStatus = "unit_not_in_combination", reason = "Changed later by the office" }),
                     await r.D.Dana.SendAsync(HttpMethod.Delete, $"{R12Rec.EntriesPath(r.Report)}/{entry}", null),
                 })
        {
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound
                || (res.StatusCode == HttpStatusCode.Conflict && (text.Contains("entry_append_only", StringComparison.Ordinal) || text.Contains(R12Rec.EntryImmutable, StringComparison.Ordinal))),
                $"the review entry refuses the change: {(int)res.StatusCode} {text}");
        }

        Assert.Equal(before, await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(e)::text FROM app.pack_record_entry e WHERE id = @e", ("e", entry))));
    }
}
