using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-33 RPT-16 "Lockout inspection certificates" over the pack_review_register dataset, and the RPT-15 left join
/// (Functional Spec Safety R3 3.6; Addendum S11, S25; F535, F541). One shared seed (I1 dates moved one year; as of 2028-03-10 Chicago):
/// ECP-014 inspected 2027-03-31 (due 2028-03-31, within 60 days: due_soon), ECP-020 inspected 2027-12-01 (current), ECP-031 inspected
/// 2027-09-01 then marked rarely used with no use (maximum 2028-09-01 outside the lead: event_triggered), ECP-040 approved 2027-08-01 never
/// inspected (never_inspected), ECP-050 inspected 2027-02-01 (due 2028-02-01: overdue), ECP-060 inspected 2027-12-15 by Bao with two open
/// deviations (current, 2). QA reading: the entry's ECP-031 (maximum 2027-03-31, as of 2027-03-10, i.e. inside the lead) contradicts the spec
/// precedence due_soon &gt; event_triggered; the seed puts its maximum outside the lead so both read event_triggered (assumption A-12).
/// The four tiles are definitions only in R3 (F541; structural Z6); "not set up" and the counts are R6's dashboard. The compliance report has
/// no CSV export route today (SAF-33-AC5 left to the catalog export, not asserted here). Contract: R12InspSupport.cs I8.
/// </summary>
public sealed class R3RegisterTests(TestDatabase fx)
{
    private sealed record Seed(World W, Dictionary<string, Guid> Docs);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    public static readonly DateTimeOffset AsOf = Chi(2028, 3, 10, 9);

    private static async Task<Seed> SeedAsync(TestDatabase fx)
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var w = await WorldAsync(fx, "g-register");
            var docs = new Dictionary<string, Guid> { ["ECP-014"] = w.Doc };
            var hour = 10;
            foreach (var id in new[] { "ECP-020", "ECP-031", "ECP-050", "ECP-060" })
                docs[id] = (await ProcedureAsync(fx, w, id, Chi(2027, 1, 5, hour++))).Doc;
            foreach (var id in new[] { "ECP-020", "ECP-031", "ECP-050", "ECP-060" })
                await R12Proc.ScopedAsync(fx, w.L, w.Alice.Id, docs[id], 1, "authorized", "2027-01-05");

            await CertifiedAsync(fx, w, Chi(2027, 2, 1, 10), docs["ECP-050"]);
            await CertifiedAsync(fx, w, Chi(2027, 3, 31, 10), docs["ECP-014"]);
            docs["ECP-040"] = (await ProcedureAsync(fx, w, "ECP-040", Chi(2027, 8, 1, 9))).Doc;
            await CertifiedAsync(fx, w, Chi(2027, 9, 1, 10), docs["ECP-031"]);
            var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
            Now = Chi(2027, 9, 10, 9);
            var marker = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, new()
            {
                ["procedure"] = docs["ECP-031"].ToString(), ["marker_kind"] = "rarely_used", ["reason"] = "Seasonal line, run twice a year at most", ["approver"] = w.Priti.Id.ToString(),
                ["effective_on"] = "2027-09-11",
            }, "MRK-ECP-031", type: Marker), "ECP-031 marker"));
            Now = Chi(2027, 9, 11, 9);
            await R3Sig.SignOkAsync(fx, w.Priti, marker, 1, what: "Priti approves the marker");
            await CertifiedAsync(fx, w, Chi(2027, 12, 1, 10), docs["ECP-020"]);

            var r60 = await RecordAsync(w, Chi(2027, 12, 15, 10), f =>
            {
                f["deviations_found"] = "yes";
                f["result"] = "deviations_found";
            }, docs["ECP-060"]);
            foreach (var d in new[] { "Guard interlock bypass found on Press 4", "Step 3 isolation valve label missing" })
                await R12Rec.CreatedAsync(await DeviationAsync(w.Bao.Client, r60, d), "ECP-060 deviation");
            await R3Sig.SignOkAsync(fx, w.Alice, r60, 1, what: "Alice acknowledges ECP-060");
            Now = Chi(2027, 12, 15, 11);
            await R3Sig.SignOkAsync(fx, w.Bao, r60, 2, what: "Bao certifies ECP-060 with two deviations open");

            await DailyBreachAsync(w.Org, AsOf);
            _seed = new Seed(w, docs);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Status(JsonObject[] rows, string id) => R9Calc.S(RowOf(rows, id) ?? throw new InvalidOperationException($"{id} is in the register"), "status")!;

    [Fact] // SAF-33-AC1: the five statuses as listed, the open deviation count, last date, next due and inspector; the overdue row first
    public async Task SAF33_AC1_GivenSixProcedures_WhenRegisterRun_ThenStatusesAndOverdueFirst()
    {
        var s = await SeedAsync(fx);
        Now = AsOf;
        var code = await ReportCodeAsync(s.W.Priti.Client);
        var rows = await RowsAsync(s.W.Priti.Client, code, s.W.X.South);
        Assert.Equal("due_soon", Status(rows, "ECP-014"));
        Assert.Equal("current", Status(rows, "ECP-020"));
        Assert.Equal("event_triggered", Status(rows, "ECP-031"));
        Assert.Equal("never_inspected", Status(rows, "ECP-040"));
        Assert.Equal("overdue", Status(rows, "ECP-050"));
        Assert.Equal("current", Status(rows, "ECP-060"));
        var r60 = RowOf(rows, "ECP-060")!;
        Assert.Equal("2", R9Calc.S(r60, "openDeviations"));
        Assert.Contains(s.W.Bao.Name, R9Calc.S(r60, "inspector") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("2027-12-15", R9Calc.S(r60, "lastInspectionDate"));
        Assert.Equal("2028-12-15", R9Calc.S(r60, "nextDue"));
        Assert.Contains("when used, maximum 2028-09-01", R9Calc.S(RowOf(rows, "ECP-031"), "nextDue") ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(R9Calc.S(RowOf(rows, "ECP-040"), "lastInspectionDate"));
        Assert.Equal("ECP-050", R9Calc.S(rows[0], "procedureIdentifier"));
    }

    [Fact] // SAF-33-AC2: RPT-15 (cmp_clock_breaches) shows the overdue ECP-050 review-task clock with subjectKind review_task and the procedure as its label
    public async Task SAF33_AC2_GivenOverdueProcedureClock_WhenClockBreachesRun_ThenReviewTaskRow()
    {
        var s = await SeedAsync(fx);
        Now = AsOf;
        // Run 12 R3 (disclosed amendment, F740): RPT-15 is a catalog-rule report (reports.view plus another reports verb, and work_orders.view), so
        // it is run by administrator A instead of the coordinator; access is not relaxed and every row assertion is kept
        var rows = await RowsAsync(s.W.X.AdminA, "cmp_clock_breaches", s.W.X.South);
        var row = rows.SingleOrDefault(r => R9Calc.S(r, "subjectLabel")?.Contains("ECP-050", StringComparison.Ordinal) == true);
        Assert.True(row is not null, "the ECP-050 clock breach is listed: " + new JsonArray([.. rows.Select(r => r.DeepClone())]).ToJsonString());
        Assert.Equal("review_task", R9Calc.S(row, "subjectKind"));
        Assert.Equal(s.W.X.South, R9Calc.G(row, "siteId"));
        Assert.Null(R9Calc.S(row, "workOrderNumber"));
    }

    [Fact] // SAF-33-AC3: Bravo (pack off) is refused and sees no row; a user without reports.view 403; the Main Plant user sees no Plant 1 row in RPT-16 nor ECP-050 in RPT-15; NC1 Priti sees six
    public async Task SAF33_AC3_GivenPackOffNoRightOtherSite_WhenRun_ThenRefusedOrEmpty()
    {
        var s = await SeedAsync(fx);
        Now = AsOf;
        var code = await ReportCodeAsync(s.W.Priti.Client);
        var bravo = await R12Pack.OrgAsync(fx, "g-ac3-bravo", Now);
        var b = await bravo.AdminA.GetAsync($"{Compliance}/{code}?page=1&pageSize=50");
        var bt = await b.Content.ReadAsStringAsync();
        Assert.True((int)b.StatusCode is 404 or 422, $"Bravo (pack off): {(int)b.StatusCode} {bt}");
        Assert.DoesNotContain("ECP-0", bt, StringComparison.Ordinal);

        Assert.Equal(403, (int)(await s.W.Bao.Client.GetAsync($"{Compliance}/{code}?page=1&pageSize=50")).StatusCode);

        var other = await RowsAsync(s.W.X.OutOfSite, code);
        Assert.DoesNotContain(other, r => R9Calc.G(r, "siteId") == s.W.X.South);
        var breaches = await RowsAsync(s.W.X.OutOfSite, "cmp_clock_breaches");
        Assert.DoesNotContain(breaches, r => R9Calc.S(r, "subjectLabel")?.Contains("ECP-050", StringComparison.Ordinal) == true);

        var all = await RowsAsync(s.W.Priti.Client, code, s.W.X.South);
        foreach (var id in new[] { "ECP-014", "ECP-020", "ECP-031", "ECP-040", "ECP-050", "ECP-060" }) Assert.NotNull(RowOf(all, id));
    }

    [Fact] // SAF-33-AC6: a report definition naming a dataset that is not registered is refused (report_definition_invalid, the entry text) and registers nothing
    public async Task SAF33_AC6_GivenUnregisteredSource_WhenLoaded_ThenRefusedNothingRegistered()
    {
        var pack = R12Pack.NewCode();
        var o = await R12Pack.LoadAsync("r3_report_unregistered.pack.json", pack);
        var text = R12Pack.Show(o);
        Assert.True(o.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Refused, "refused: " + text);
        Assert.Contains("The report source is not registered.", text, StringComparison.Ordinal);
        Assert.True(o.Code == "report_definition_invalid" || text.Contains("report_definition_invalid", StringComparison.Ordinal), "code report_definition_invalid: " + text);
        Assert.Equal(0L, await R12Pack.ContentVersionsAsync(fx, pack));
    }
}
