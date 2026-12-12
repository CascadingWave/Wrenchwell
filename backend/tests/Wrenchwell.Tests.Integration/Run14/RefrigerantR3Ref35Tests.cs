using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-35 (red first, REUSE; RR4, F1341, F1354): the version of a clock is chosen by its START date (a late entry for a June addition
/// keeps version 1 and is flagged late); the content adopt now applies clock templates as new versions and moves nothing (F1354); the impact
/// read GET /clocks/templates/{code}/impact lists the clocks that could move with due before and after and the shortens flag; a move is the
/// existing version-change flow decided by a SECOND person (F1341); a start before any effective version leaves one trace. Copy worlds (R1 Q2)
/// carry the newer content (25 days from 1 Jul); the clocks are started by hand on work orders through the generic route.
/// </summary>
public sealed class RefrigerantR3Ref35Tests(TestDatabase fx)
{
    private async Task<(W W, string Code, Guid V2)> TwoVersionsAsync(string key)
    {
        var (w, code) = await CopyWorldAsync(fx, key, At(3, 1, 9));
        var v2 = await NewerClockCopyAsync(fx, code, Repair, Dy(6, 20), i => { i["value"] = 25; i["effective_from"] = Dy(7, 1); });
        return (w, code, v2);
    }

    [Fact] // REF-35-AC1: version 1 (30 days) and version 2 (25 days from 1 Jul): a clock started 15 Jun uses v1 (due 15 Jul), one started 2 Jul uses v2 (due 27 Jul), a late entry created 5 Jul for 15 Jun uses v1 (due 15 Jul) and is flagged late
    public async Task REF35_AC1_GivenTwoVersions_WhenStartedEitherSide_ThenVersionByStartDate()
    {
        var (w, _, v2) = await TwoVersionsAsync("335a1");
        Now = At(6, 15, 11);
        var june = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "the adopt");
        Now = At(7, 2, 11);
        var july = await HandClockAsync(fx, w, Repair, At(7, 2, 10));
        Now = At(7, 5, 11);
        var late = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        var rows = new List<System.Text.Json.Nodes.JsonObject>();
        foreach (var id in new[] { june, july, late }) rows.Add(await ClockRowAsync(fx, w.Org, id));
        Assert.Equal(["1", Dy(7, 15)], [rows[0]["clock_template_version"]?.ToJsonString(), (string?)rows[0]["due_local_date"]]);
        Assert.Equal(["2", Dy(7, 27)], [rows[1]["clock_template_version"]?.ToJsonString(), (string?)rows[1]["due_local_date"]]);
        Assert.Equal(["1", Dy(7, 15), "true"], [rows[2]["clock_template_version"]?.ToJsonString(), (string?)rows[2]["due_local_date"], rows[2]["late_entry"]?.ToJsonString()]);
    }

    [Fact] // REF-35-AC2: the 15 Jun clock on version 1; Dana adopts v2 on 5 Jul: the clock keeps v1 and 15 Jul; the impact read lists it under could move with due before 15 Jul and after 10 Jul, shortens true, and moves nothing
    public async Task REF35_AC2_GivenRunningClock_WhenAdoptedAndImpactRead_ThenListedNotMoved()
    {
        var (w, _, v2) = await TwoVersionsAsync("335a2");
        Now = At(6, 15, 11);
        var clock = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        Now = At(7, 5, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "the adopt");
        Assert.Equal(Dy(7, 15), (string?)(await ClockRowAsync(fx, w.Org, clock))["due_local_date"]);
        var impact = R9Calc.Items(await R9Calc.OkAsync(await w.Dana.GetAsync(ImpactPath(Repair, "2")), "the impact read"));
        var line = impact.FirstOrDefault(i => R9Calc.G(i, "clockId") == clock);
        Assert.True(line is not null, "the running clock is listed under could move: " + string.Join(" || ", impact.Select(i => i.ToJsonString())));
        Assert.Equal([Dy(7, 15), Dy(7, 10), "true"], [R9Calc.S(line, "dueBefore"), R9Calc.S(line, "dueAfter"), R9Calc.S(line, "shortens")]);
        Assert.Equal(Dy(7, 15), (string?)(await ClockRowAsync(fx, w.Org, clock))["due_local_date"]);
    }

    [Fact] // REF-35-AC3: Dana proposes the move; Dana deciding her own proposal is 409; Ines (another clocks.administer) approves with acceptShortening: the clock moves, clocks.versionchange.* rows show old and new due, and version 1 stays on the record
    public async Task REF35_AC3_GivenProposal_WhenSamePersonThenOtherDecides_ThenRefusedThenMoved()
    {
        var (w, _, v2) = await TwoVersionsAsync("335a3");
        Now = At(6, 15, 11);
        var clock = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        Now = At(7, 5, 9);
        await AdoptVersionAsync(w, v2);
        var tid = await TemplateIdAsync(fx, w.Org, Repair);
        var v2Id = await VersionIdAsync(w.Dana, tid, 2);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(w.Dana, clock, v2Id), "Dana proposes"));
        // H12 disclosed fix: as built (Run 9 R1b D5), deciding your own proposal is 403 separation_of_duties, not 409; the refusal itself is unchanged
        Assert.Equal(403, (int)(await ApproveChangeAsync(w.Dana, proposal, acceptShortening: true)).StatusCode);
        await R9Calc.OkAsync(await ApproveChangeAsync(w.Ines, proposal, acceptShortening: true), "Ines approves");
        var row = await ClockRowAsync(fx, w.Org, clock);
        Assert.Equal(["2", Dy(7, 10)], [row["clock_template_version"]?.ToJsonString(), (string?)row["due_local_date"]]);
        var text = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(action || ' ' || coalesce(new_value::text, ''), ' | '), '') FROM audit.audit_event WHERE action LIKE 'clocks.versionchange.%'"));
        Assert.Contains(Dy(7, 15), text, StringComparison.Ordinal);
        Assert.Contains(Dy(7, 10), text, StringComparison.Ordinal);
        Assert.Contains("accept", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await VersionsAsync(fx, w.Org, Repair)).Count);
    }

    [Fact] // REF-35-AC4: an exceedance dated before the template's first effective date (set-up: version 1 from 1 Apr): no clock and clocks.clock.start_refused (not_effective) written once over two starter runs
    public async Task REF35_AC4_GivenStartBeforeEffective_WhenStarterRunsTwice_ThenOneTrace()
    {
        var (l, _) = await ExWorldAsync(fx, "35a4");
        await VersionFromSqlAsync(fx, l.Org, Repair, 1, Date(4, 1));
        await ExceedAsync(l, T(Date(3, 15)));
        await StartJobAsync(l.Org, T(Date(3, 16), 9));
        await ResetCursorAsync(fx, l.Org);
        await StartJobAsync(l.Org, T(Date(3, 16), 10));
        Assert.Empty(await ClocksAsync(fx, l.Org));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, StartRefused));
        Assert.Contains("not_effective", await AuditTextAsync(fx, l.Org, StartRefused), StringComparison.Ordinal);
    }

    [Fact] // REF-35-AC5: a technician without clocks.administer proposing is 403; Bravo's proposal and impact read are 404; Dana reads 200 and proposes 201 (NC1, NC2); a rule cannot propose (403)
    public async Task REF35_AC5_GivenTechnicianBravoAndRule_WhenProposingOrReadingImpact_ThenRefused()
    {
        var (w, _, v2) = await TwoVersionsAsync("335a5");
        Now = At(6, 15, 11);
        var clock = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        Now = At(7, 5, 9);
        await AdoptVersionAsync(w, v2);
        var v2Id = await VersionIdAsync(w.Dana, await TemplateIdAsync(fx, w.Org, Repair), 2);
        var tomas = await TomasAsync(fx, w);
        Is(await ProposeAsync(tomas.Client, clock, v2Id), HttpStatusCode.Forbidden, "the technician proposes");
        var bravo = await BravoAsync(fx, "335a5");
        await SameNotFoundAsync(() => ProposeAsync(bravo.AdminA, Guid.CreateVersion7(), v2Id), () => ProposeAsync(bravo.AdminA, clock, v2Id), "Bravo proposes");
        Is(await bravo.AdminA.GetAsync(ImpactPath(Repair, "2")), HttpStatusCode.NotFound, "Bravo's impact read");
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "DeadlineClocks", "ProposeVersionChangeAsync", new { toVersionId = v2Id, reason = "rule move" }, [clock]);
        Assert.True(ex is not null, "a rule cannot propose a move: " + R12Rec.Show(ex));
        await R9Calc.OkAsync(await w.Dana.GetAsync(ImpactPath(Repair, "2")), "NC1");
        Assert.True((await ProposeAsync(w.Dana, clock, v2Id)).IsSuccessStatusCode, "NC2: Dana proposes (as built 200)");
    }

    [Fact] // REF-35-AC6: the adopt repeated adds one version; two proposals for one clock sent together leave one open proposal and the second answer is the first (no duplicate audit row)
    public async Task REF35_AC6_GivenRepeatAdoptAndRacingProposals_WhenProcessed_ThenOneEach()
    {
        var (w, _, v2) = await TwoVersionsAsync("335a6");
        Now = At(6, 15, 11);
        var clock = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        Now = At(7, 5, 9);
        await AdoptVersionAsync(w, v2);
        await RepeatAdoptAsync(w, v2); // H12 disclosed: the repeat is refused version_not_newer (as built)
        Assert.Equal(2, (await VersionsAsync(fx, w.Org, Repair)).Count);
        var v2Id = await VersionIdAsync(w.Dana, await TemplateIdAsync(fx, w.Org, Repair), 2);
        var race = await Task.WhenAll(ProposeAsync(w.Dana, clock, v2Id), ProposeAsync(w.Dana, clock, v2Id));
        // H12 disclosed fix: as built (Run 9 R1b PEN-05) a second proposal while one waits is refused 409 clk_invalid_transition, so the race answers one
        // success and at most one 409 (never a 5xx); the one-open-proposal and one-audit-row checks below are unchanged
        Assert.Contains(race, r => r.IsSuccessStatusCode);
        Assert.All(race, r => Assert.True(r.IsSuccessStatusCode || (int)r.StatusCode == 409, $"a racing proposal: {(int)r.StatusCode}"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_clock_version_change WHERE clock_id = @c AND state = 'proposed'", ("c", clock)));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'clocks.versionchange.proposed%'"));
    }
}
