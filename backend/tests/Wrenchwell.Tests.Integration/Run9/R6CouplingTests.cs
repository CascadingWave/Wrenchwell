using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-41 (changing coupling between assets: an effective-dated pair link; PK7, D19, D28 to D30), red first. Contract: R6Support.cs T1, T2.
/// The entries' March 2026 runs in March 2027 (Baton Rouge = South, America/Chicago; Shreveport = Main). The coupled events are meter readings on
/// the partner (T2: the coupled read applies to every timeline source). Isolation (AC4) is in Run9R6IsolationTests. Synthetic data only.
/// </summary>
public sealed class R6CouplingTests(TestDatabase fx)
{
    private sealed record C(R9Calc.Ctx X, AssetRef Tractor, AssetRef Trailer, AssetRef Reefer);

    private async Task<C> SetupAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, "r6c-" + key);
        Now = Mar(1, 9);
        var t = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var tr = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        var ru = await AssetAsync(fx, x, x.South, "Refrigeration unit RU-33", "RU-33");
        return new C(x, t, tr, ru);
    }

    private Task<Guid?> ParentAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, "SELECT parent_asset_id FROM app.asset WHERE id = @a", ("a", asset)));

    [Fact] // PEN-41-AC1: a coupling T-114/TR-208 2027-03-10..2027-03-15: T-114's timeline with coupled history shows TR-208's 2027-03-12 event "via TR-208" and not its 2027-03-20 event; TR-208 shows T-114's events of the period only; neither parent link changes
    public async Task PEN41_AC1_GivenCoupling_WhenTimelinesRead_ThenEachShowsOthersHistoryForThePeriodOnly()
    {
        var c = await SetupAsync("ac1");
        Now = Mar(21, 9);
        var trailerMeter = await MeterReadingAsync(fx, c.X, c.Trailer.Id, 1200m, Mar(12, 12));
        await MeterReadingAsync(fx, c.X, c.Trailer.Id, 1350m, Mar(20, 12), trailerMeter);
        var tractorMeter = await MeterReadingAsync(fx, c.X, c.Tractor.Id, 87500m, Mar(8, 12));
        await MeterReadingAsync(fx, c.X, c.Tractor.Id, 88000m, Mar(13, 12), tractorMeter);
        var coupling = await CoupleOkAsync(c.X.AdminA, c.Tractor.Id, c.Trailer.Id, "2027-03-10", "2027-03-15");

        var tractorView = await TimelineAsync(c.X.AdminA, c.Tractor.Id, coupled: true);
        var inPeriod = MeterDay(tractorView, trailerMeter, "2027-03-12");
        Assert.True(inPeriod is not null, "T-114's coupled timeline shows TR-208's 2027-03-12 event");
        Assert.Equal(c.Trailer.Tag, (string?)inPeriod!["viaCoupling"]);
        Assert.Null(MeterDay(tractorView, trailerMeter, "2027-03-20"));
        Assert.Null(MeterDay(await TimelineAsync(c.X.AdminA, c.Tractor.Id, coupled: false), trailerMeter, "2027-03-12")); // off: own history only

        var trailerView = await TimelineAsync(c.X.AdminA, c.Trailer.Id, coupled: true);
        Assert.Equal(c.Tractor.Tag, (string?)MeterDay(trailerView, tractorMeter, "2027-03-13")?["viaCoupling"]);
        Assert.Null(MeterDay(trailerView, tractorMeter, "2027-03-08"));
        Assert.Null(await ParentAsync(c.X.Org, c.Tractor.Id));
        Assert.Null(await ParentAsync(c.X.Org, c.Trailer.Id));
        Assert.Contains(await CouplingsAsync(c.X.AdminA, c.Trailer.Id), r => R9Calc.Id(r) == coupling); // either asset of the pair lists it
    }

    [Fact] // PEN-41-AC2: an open coupling from 2027-03-10; a second one the other way round from 2027-03-12 is 409 with the dates named and stores nothing; RU-33 coupled to TR-208 from 2027-03-10 is accepted (two partners at once, PK7)
    public async Task PEN41_AC2_GivenOpenCoupling_WhenSamePairAgainAndOtherPartner_ThenPairRefusedPartnerAccepted()
    {
        var c = await SetupAsync("ac2");
        Now = Mar(12, 9);
        await CoupleOkAsync(c.X.AdminA, c.Tractor.Id, c.Trailer.Id, "2027-03-10");
        await R9Calc.RefusedAsync(await CoupleAsync(c.X.AdminA, c.Trailer.Id, CouplingBody(c.Tractor.Id, "2027-03-12")), 409, CouplingOverlap, OverlapText("2027-03-10"), "the same pair, reversed");
        Assert.Equal(1L, await CouplingRowsAsync(fx, c.X.Org, c.Tractor.Id, c.Trailer.Id));
        await CoupleOkAsync(c.X.AdminA, c.Reefer.Id, c.Trailer.Id, "2027-03-10");
        Assert.Equal(2, (await CouplingsAsync(c.X.AdminA, c.Trailer.Id)).Length);
        Assert.Equal(2L, await AuditAsync(fx, c.X.Org, CouplingStarted));
    }

    [Fact] // PEN-41-AC3: self, a retired asset, an end before the start and a start later than the site date are refused 422 with the exact messages; nothing is stored
    public async Task PEN41_AC3_GivenInvalidInput_WhenCoupled_Then422ExactMessagesNothingStored()
    {
        var c = await SetupAsync("ac3");
        var retired = await AssetAsync(fx, c.X, c.X.South, "Trailer TR-100", "TR-100");
        Now = Chi(2027, 1, 31, 12);
        await RetireAsync(fx, c.X, retired.Id);
        Now = Mar(12, 9);
        await R9Calc.RefusedAsync(await CoupleAsync(c.X.AdminA, c.Tractor.Id, CouplingBody(c.Tractor.Id, "2027-03-10")), 422, CouplingSelf, SelfText, "self");
        await R9Calc.RefusedAsync(await CoupleAsync(c.X.AdminA, c.Tractor.Id, CouplingBody(retired.Id, "2027-03-10")), 422, NotCouplable, NotCouplableText, "retired partner");
        await R9Calc.RefusedAsync(await CoupleAsync(c.X.AdminA, c.Tractor.Id, CouplingBody(c.Trailer.Id, "2027-03-10", "2027-03-01")), 422, null, EndBeforeStartText, "end before start");
        await R9Calc.RefusedAsync(await CoupleAsync(c.X.AdminA, c.Tractor.Id, CouplingBody(c.Trailer.Id, "2027-03-13")), 422, StartInFuture, FutureText, "start tomorrow (site date 2027-03-12)");
        Assert.Equal(0L, await RowsAsync(fx, c.X.Org, "asset_coupling"));

        var ok = await CoupleOkAsync(c.X.AdminA, c.Tractor.Id, c.Trailer.Id, "2027-03-10");
        await R9Calc.RefusedAsync(await EndCouplingAsync(fx, c.X, c.X.AdminA, c.Tractor.Id, ok, "2027-03-01"), 422, null, EndBeforeStartText, "end route before the start");
        Assert.Null(await fx.AsAppAsync(c.X.Org, cn => Sql.ScalarAsync<DateOnly?>(cn, "SELECT ended_on FROM app.asset_coupling WHERE id = @i", ("i", ok))));
        await R9Calc.OkAsync(await CoupleAsync(c.X.AdminA, c.Reefer.Id, CouplingBody(c.Trailer.Id, "2027-03-12")), "start on the site date itself (boundary)");
    }

    [Fact] // PEN-41-AC5: the end with the audit writer failing rolls back (ended_on stays null); on success one started and one ended row with the pair, the dates and the actor; a correction of started_on to 2027-03-09 with a reason writes corrected with old and new values
    public async Task PEN41_AC5_GivenAuditFailure_WhenEnded_ThenRollbackAndOnSuccessEventsWithValues()
    {
        var c = await SetupAsync("ac5");
        Now = Mar(12, 9);
        var coupling = await CoupleOkAsync(c.X.AdminA, c.Tractor.Id, c.Trailer.Id, "2027-03-10");
        Now = Mar(15, 17);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, c.X.Org, CouplingEnded, () => EndCouplingAsync(fx, c.X, c.X.AdminA, c.Tractor.Id, coupling, "2027-03-15"));
        Assert.False(failed.IsSuccessStatusCode, $"the end fails with the audit writer refused: {(int)failed.StatusCode}");
        Assert.Null(await fx.AsAppAsync(c.X.Org, cn => Sql.ScalarAsync<DateOnly?>(cn, "SELECT ended_on FROM app.asset_coupling WHERE id = @i", ("i", coupling))));

        await R9Calc.OkAsync(await EndCouplingAsync(fx, c.X, c.X.AdminA, c.Tractor.Id, coupling, "2027-03-15"), "end the coupling");
        Assert.Equal(1L, await AuditNamingAsync(fx, c.X.Org, CouplingStarted, coupling));
        Assert.Equal(1L, await AuditNamingAsync(fx, c.X.Org, CouplingEnded, coupling));
        var ended = await AuditTextAsync(fx, c.X.Org, CouplingEnded, coupling);
        Assert.Contains("2027-03-15", ended, StringComparison.Ordinal);
        Assert.Contains(c.Trailer.Id.ToString(), await AuditTextAsync(fx, c.X.Org, CouplingStarted, coupling), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(c.X.AdminAId, await fx.AsAppAsync(c.X.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT actor_id FROM audit.audit_event WHERE action = @a AND (entity_id = @i OR new_value::text LIKE '%' || @t || '%') LIMIT 1",
            ("a", CouplingEnded), ("i", coupling), ("t", coupling.ToString()))));

        await R9Calc.RefusedAsync(await CorrectCouplingAsync(fx, c.X, c.Tractor.Id, coupling, "2027-03-09", "2027-03-15", null), 422, null, null, "a correction without a reason");
        await R9Calc.OkAsync(await CorrectCouplingAsync(fx, c.X, c.Tractor.Id, coupling, "2027-03-09", "2027-03-15", "entered from the wrong gate log"), "correct the start");
        var corrected = await AuditTextAsync(fx, c.X.Org, CouplingCorrected, coupling);
        foreach (var part in new[] { "2027-03-10", "2027-03-09", "entered from the wrong gate log" }) Assert.Contains(part, corrected, StringComparison.Ordinal);
    }

    [Fact] // PEN-41-AC6: two supervisors start the same pair for overlapping dates at the same instant: exactly one row, the other 409 coupling_overlap
    public async Task PEN41_AC6_GivenConcurrentStarts_WhenBothRun_ThenOneRowOther409()
    {
        var c = await SetupAsync("ac6");
        Now = Mar(12, 9);
        var s1 = await R4P.PersonAsync(fx, c.X, "Sup1", [c.X.South], "assets.view", "assets.edit");
        var s2 = await R4P.PersonAsync(fx, c.X, "Sup2", [c.X.South], "assets.view", "assets.edit");
        var answers = await Task.WhenAll(
            CoupleAsync(s1.Client, c.Tractor.Id, CouplingBody(c.Trailer.Id, "2027-03-10")),
            CoupleAsync(s2.Client, c.Trailer.Id, CouplingBody(c.Tractor.Id, "2027-03-11")));
        Assert.Equal(1, answers.Count(r => r.IsSuccessStatusCode));
        var refused = answers.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(refused, 409, CouplingOverlap, null, "the concurrent second start");
        Assert.Equal(1L, await CouplingRowsAsync(fx, c.X.Org, c.Tractor.Id, c.Trailer.Id));
    }

    [Fact] // PEN-41 design (no extension, K5 A3): the database is the arbiter: a direct insert of an overlapping pair as ww_app raises 23P01 (constraint trigger); a non-overlapping period of the same pair is accepted (control)
    public async Task PEN41_AC6_GivenDirectOverlapInsert_WhenInserted_ThenDatabaseRefuses23P01()
    {
        var c = await SetupAsync("db");
        Now = Mar(12, 9);
        await CoupleOkAsync(c.X.AdminA, c.Tractor.Id, c.Trailer.Id, "2027-03-10", "2027-03-11");
        var sql = await R9Calc.InsertCopySqlAsync(fx, "asset_coupling");
        var overlap = await R9Calc.RowCopyAsync(fx, c.X.Org, "asset_coupling", o => { o["started_on"] = "2027-03-11"; o["ended_on"] = null; });
        var ex = await fx.AsAppAsync(c.X.Org, cn => R9Calc.TryAsync(cn, sql, ("j", overlap)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.ExclusionViolation, $"overlap refused 23P01, got {ex?.SqlState} {ex?.MessageText}");
        var later = await R9Calc.RowCopyAsync(fx, c.X.Org, "asset_coupling", o => { o["started_on"] = "2027-03-12"; o["ended_on"] = null; });
        var ok = await fx.AsAppAsync(c.X.Org, cn => R9Calc.TryAsync(cn, sql, ("j", later)));
        Assert.True(ok is null, $"a later period of the same pair is accepted: {ok?.SqlState} {ok?.MessageText}");
        var self = await R9Calc.RowCopyAsync(fx, c.X.Org, "asset_coupling", o => { o["asset_hi_id"] = o["asset_lo_id"]!.ToString(); o["started_on"] = "2027-04-01"; });
        Assert.NotNull(await fx.AsAppAsync(c.X.Org, cn => R9Calc.TryAsync(cn, sql, ("j", self)))); // ck_asset_coupling_order
    }

    [Fact] // PEN-41 RS: a user without edit at the partner's site cannot couple to it (the same 404 as an unknown asset); parent_asset_id is never written by the coupling route
    public async Task PEN41_GivenPartnerAtOtherSite_WhenCallerLacksThatSite_ThenSameAsUnknown404()
    {
        var c = await SetupAsync("site");
        Now = Mar(12, 9);
        var shreveport = await AssetAsync(fx, c.X, c.X.Main, "Trailer TR-310", "TR-310");
        var br = await R4P.PersonAsync(fx, c.X, "Bree", [c.X.South], "assets.view", "assets.edit");
        var unknown = await CoupleAsync(br.Client, c.Tractor.Id, CouplingBody(Guid.CreateVersion7(), "2027-03-10"));
        var hidden = await CoupleAsync(br.Client, c.Tractor.Id, CouplingBody(shreveport.Id, "2027-03-10"));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(await NotFoundAsync(unknown, "unknown partner"), await NotFoundAsync(hidden, "Shreveport partner"));
        Assert.Equal(0L, await RowsAsync(fx, c.X.Org, "asset_coupling"));
    }
}
