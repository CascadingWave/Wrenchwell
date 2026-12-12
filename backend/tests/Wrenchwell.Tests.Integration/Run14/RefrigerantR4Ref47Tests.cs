using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-47 (red first, PARTIAL, Should; spec 4.5): OriginalPeriodReader on the detail (originalPeriodExceptions[{leakEntryId, kind,
/// originalDue, missedOn}]) and the report source pack_original_period_exceptions (U11: GET /reports/compliance/pack_original_period_exceptions,
/// a definition coded like its source) and the tile refrigerant.original_period_exceptions: a leak flagged significant_contributor AND
/// no_more_time_needed is an exception when repaired, verified or still unrepaired after the ORIGINAL repair due (a recorded extension does not
/// move it); the flags are a person's input; site scope and isolation. A read: no write path, no audit row.
/// </summary>
public sealed class RefrigerantR4Ref47Tests(TestDatabase fx)
{
    private static Dictionary<string, object?> Flagged(string location = "Condenser coil, row 3 return bend") =>
        LeakFields(location, "condenser", Date(3, 2), significant: true, noMoreTime: true);

    private static async Task<JsonExceptions> ExceptionsAsync(ApiClient c, Guid record) => new(Arr(await DetailAsync(c, record), "originalPeriodExceptions"));

    private sealed record JsonExceptions(System.Text.Json.Nodes.JsonObject[] Rows)
    {
        public System.Text.Json.Nodes.JsonObject? Of(Guid leak) => Rows.FirstOrDefault(r => R9Calc.G(r, "leakEntryId") == leak);
    }

    [Fact] // REF-47-AC1: a flagged leak repaired on 5 Apr (day 35): the detail lists it "outside the initial period" kind repaired_late with original due 31 Mar; the tile and the report source list it
    public async Task REF47_AC1_GivenFlaggedLateRepair_WhenRead_ThenRepairedLate()
    {
        var c = await ChainWorldAsync(fx, "47a1");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged());
        Now = T(Date(4, 5), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(4, 5));
        var row = (await ExceptionsAsync(c.L.Dana, c.Record)).Of(leak);
        Assert.True(row is not null, "the leak is outside the initial period");
        Assert.Equal(["repaired_late", Ds(Date(3, 31)), Ds(Date(4, 5))], [R9Calc.S(row, "kind"), R9Calc.S(row, "originalDue"), R9Calc.S(row, "missedOn")]);
        Assert.Contains(leak.ToString(), await ComplianceRowsAsync(c.L.Dana, OriginalPeriodSource), StringComparison.Ordinal);
        var coordinator = await TemplatePersonAsync(fx, c.L.W, "ElenaT", "refrigerant_coordinator", "refrigerant.view", "assets.view", "reports.view", "clocks.view");
        R6Dash.Figure(await R6Dash.HomeAsync(coordinator.Client, "Elena"), OriginalPeriodTile, 1m);
    }

    [Fact] // REF-47-AC2: the same flags, repaired 20 Mar and a held initial test on 22 Mar: not listed, the tile does not count it
    public async Task REF47_AC2_GivenInsidePeriod_WhenRead_ThenNotListed()
    {
        var c = await ChainWorldAsync(fx, "47a2");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged());
        Now = T(Date(3, 20), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 20));
        Now = T(Date(3, 22), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 22), leak);
        Now = T(Date(4, 10), 10);
        Assert.Empty((await ExceptionsAsync(c.L.Dana, c.Record)).Rows);
        Assert.DoesNotContain(leak.ToString(), await ComplianceRowsAsync(c.L.Dana, OriginalPeriodSource), StringComparison.Ordinal);
    }

    [Fact] // REF-47-AC3: the repair due moved to 15 Jun by a recorded extension and a flagged leak repaired 20 Apr: listed against the original due 31 Mar (the clock view shows both dates); an unflagged leak repaired 20 Apr is not listed
    public async Task REF47_AC3_GivenRecordedExtension_WhenRead_ThenOriginalDueKept()
    {
        var c = await ChainWorldAsync(fx, "47a3");
        var flagged = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged());
        var plain = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), LeakFields("Liquid line, north wall sleeve", null, Date(3, 2)));
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 20), Date(6, 15)), "to 15 Jun");
        Now = T(Date(4, 20), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, flagged, Date(4, 20));
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, plain, Date(4, 20));
        var ex = await ExceptionsAsync(c.L.Dana, c.Record);
        Assert.Equal(Ds(Date(3, 31)), R9Calc.S(ex.Of(flagged), "originalDue"));
        Assert.Null(ex.Of(plain));
        var view = ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair)!.ToJsonString();
        Assert.Contains(Ds(Date(3, 31)), view, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(6, 15)), view, StringComparison.Ordinal);
    }

    [Fact] // REF-47-AC4: a flagged leak repaired 25 Mar whose first held test is 2 Apr appears from 2 Apr as verified_late; a second flagged leak still identified on 1 Apr appears on 1 Apr as not_repaired_by_due
    public async Task REF47_AC4_GivenLateVerificationAndUnrepaired_WhenRead_ThenKinds()
    {
        var c = await ChainWorldAsync(fx, "47a4");
        var a = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged());
        var b = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged("Suction line at the evaporator"));
        Now = T(Date(3, 25), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, a, Date(3, 25));
        Now = T(Date(4, 1), 10);
        var on1 = await ExceptionsAsync(c.L.Dana, c.Record);
        Assert.Null(on1.Of(a));
        Assert.Equal("not_repaired_by_due", R9Calc.S(on1.Of(b), "kind"));
        Now = T(Date(4, 2), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(4, 2), a);
        Now = T(Date(4, 3), 10);
        Assert.Equal("verified_late", R9Calc.S((await ExceptionsAsync(c.L.Dana, c.Record)).Of(a), "kind"));
    }

    [Fact] // REF-47-AC5: a leak with neither flag and a late repair is not listed; a rule or an import setting the flags is refused (entries are human only); Marcus's later change of the flags lists it with his name as the setter
    public async Task REF47_AC5_GivenFlagsPersonInput_WhenRuleOrPerson_ThenOnlyPerson()
    {
        var c = await ChainWorldAsync(fx, "47a5");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(4, 5), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(4, 5));
        Assert.Empty((await ExceptionsAsync(c.L.Dana, c.Record)).Rows);
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.SystemJob, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(c.L.Org, kind, Guid.CreateVersion7(), source, "PackRecordEntryService", "ChangeStatusAsync",
                new { status = "repaired", reason = "Flags set by the import", fields = new { significant_contributor = true, no_more_time_needed = true } }, [c.Record, leak]);
            Assert.True(R12Rec.IsPersonOnly(ex) || Is403(ex, PersonOnly), $"{kind} cannot set the flags: {R12Rec.Show(ex)}");
        }

        Assert.Empty((await ExceptionsAsync(c.L.Dana, c.Record)).Rows);
        var marcus = await MarcusAsync(fx, c.L);
        await R9Calc.OkAsync(await LeakStatusAsync(marcus.Client, fx, c.L.Org, c.Record, leak, "repaired", "Flags set after the root cause review",
            new() { ["repaired_on"] = Ds(Date(4, 5)), ["significant_contributor"] = true, ["no_more_time_needed"] = true }), "Marcus sets the flags");
        var row = (await ExceptionsAsync(c.L.Dana, c.Record)).Of(leak);
        Assert.True(row is not null, "listed after Marcus's change");
        Assert.Contains(marcus.Id.ToString(), row!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-47-AC6: Ravi (Depot South only) and Nadia (Bravo) see zero rows in the report source and 404 for the record; NC1 Elena at Harbor sees the row; NC2 Bravo's own exception shows only to Bravo
    public async Task REF47_AC6_GivenOtherSiteAndOrg_WhenReading_ThenScoped()
    {
        var c = await ChainWorldAsync(fx, "47a6", alsoPlant2: true);
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), Flagged());
        Now = T(Date(4, 5), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(4, 5));
        var b = await ChainWorldAsync(fx, "47a6b");
        var bleak = await LeakOkAsync(b.L.Dana, b.Record, Date(3, 2), Flagged());
        Now = T(Date(4, 5), 10);
        await RepairedOkAsync(b.L.Dana, fx, b.L.Org, b.Record, bleak, Date(4, 5));
        // QA H18 (disclosed set-up fix): the AC has Ravi open the report source and see zero rows (site scope), so he holds reports.view, which
        // GET /reports/compliance requires; his verbs are otherwise RaviAsync's. Product question raised: the shipped refrigerant_coordinator role
        // template carries no reports.view, so a coordinator as shipped cannot open this source at all
        var ravi = await WithVerbsAsync(fx, c.L.W, "Ravi", [c.L.W.Plant2],
            [.. CoordinatorVerbs, "clocks.view", "clocks.administer", "work_orders.view", "work_orders.create", "reports.view"]);
        var raviRows = await ComplianceRowsAsync(ravi.Client, OriginalPeriodSource);
        Assert.DoesNotContain(leak.ToString(), raviRows, StringComparison.Ordinal);
        var bravoRows = await ComplianceRowsAsync(b.L.Dana, OriginalPeriodSource);
        Assert.DoesNotContain(leak.ToString(), bravoRows, StringComparison.Ordinal);
        Assert.Contains(bleak.ToString(), bravoRows, StringComparison.Ordinal); // NC2
        await SameNotFoundAsync(() => ravi.Client.GetAsync(ExPath(Guid.CreateVersion7())), () => ravi.Client.GetAsync(ExPath(c.Record)), "Ravi reads the record");
        await SameNotFoundAsync(() => b.L.Dana.GetAsync(ExPath(Guid.CreateVersion7())), () => b.L.Dana.GetAsync(ExPath(c.Record)), "Nadia reads the record");
        var elena = await ElenaAsync(fx, c.L);
        Assert.NotNull((await ExceptionsAsync(elena.Client, c.Record)).Of(leak)); // NC1
        Assert.DoesNotContain(bleak.ToString(), await ComplianceRowsAsync(c.L.Dana, OriginalPeriodSource), StringComparison.Ordinal);
    }
}
