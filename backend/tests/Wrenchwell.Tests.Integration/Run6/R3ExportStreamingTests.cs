using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: every existing CSV export migrated to the streaming pipeline (CO-R6-6-AC2 to AC4, AC8; PLT-31-AC4; RPT-23-AC9; r3_contract.md
/// section 0 and 1). For each list export: the answer is chunked (no Content-Length), UTF-8 with BOM; exactly ONE audit event of the module's
/// export name per successful export; with the cap rule set to 1 and 2 rows it answers 422 export_too_large with rowCount 2 and maxRows 1
/// before any byte and writes no export event. The negative-override export loses its silent Take(5000) (5400 rows exported, a cap above it
/// refuses). The planning CSV keeps its truncate-with-header behaviour but streams. Exports without a practical 2-row fixture here (inspections,
/// PM, freeze break-ins, automation run log, the single PO CSV) are covered for streaming and one audit only (QA scope note).
/// Not here (owed or other layers): the client-abort test (TestServer cannot drop a connection mid-body; CsvStreamWriterTests proves the
/// writer side), the count-query interceptor (not observable over HTTP; the refusal writes nothing and no event is the proof), the Excel and
/// LibreOffice open check and the live 50 000-row memory run (owed human checks). Red until R3 exists.
/// </summary>
public sealed class R3ExportStreamingTests(TestDatabase fx)
{
    private const string A = "/api/v1";
    private const string WoExported = "workorders.workorder.exported";
    private const string RqExported = "requests.request.exported";
    private const string SchedulingExport = "scheduling.export.created";
    private const string RunLogExported = "automation.runlog.exported";

    public static TheoryData<string> CappedRoutes() =>
        new("parts", "stock", "ledger", "counts", "calibration", "overrides", "vendors", "orders", "requisitions", "receipts", "work-orders");

    /// <summary>A fresh organization with exactly two rows in the export of <paramref name="route"/>; returns (context, path, audit event).</summary>
    private async Task<(Ctx C, string Path, string Event)> TwoRowsAsync(string route)
    {
        var c = await CtxAsync(fx, "r3x-" + route);
        var x = c.I;
        switch (route)
        {
            case "parts":
                await Inv.PartAsync(x);
                await Inv.PartAsync(x);
                return (c, $"{A}/inventory/parts/export.csv", Inv.ExportCreated);
            case "stock":
            case "ledger":
            {
                var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
                await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 2m, x.Each, 3m);
                await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 2m, x.Each, 3m);
                return (c, $"{A}/inventory/{route}/export.csv", Inv.ExportCreated);
            }

            case "counts":
            {
                var (room, _) = await Inv.StoreroomAsync(fx, x, x.SiteA);
                await Inv.PlannedCountAsync(x.Admin, room, await Inv.PartAsync(x));
                await Inv.PlannedCountAsync(x.Admin, room, await Inv.PartAsync(x));
                return (c, $"{A}/inventory/counts/export.csv", Inv.ExportCreated);
            }

            case "calibration":
                await Inv.OkAsync(await Inv.SetInstrumentAsync(c.Admin, c.X.PlainAsset), "instrument 1");
                await Inv.OkAsync(await Inv.SetInstrumentAsync(c.Admin, c.X.Site2Asset), "instrument 2");
                return (c, $"{A}/inventory/calibration/export.csv", Inv.ExportCreated);
            case "overrides":
            {
                var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
                var tx = await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 2m, x.Each, 3m);
                await PlantOverridesAsync(fx, c.Org, tx, 2);
                return (c, $"{A}/inventory/reports/negative-overrides.csv", Inv.ExportCreated);
            }

            case "vendors":
                await Inv.VendorAsync(x);
                await Inv.VendorAsync(x);
                return (c, $"{A}/purchasing/vendors/export.csv", Inv.ExportCreatedPurchasing);
            case "orders":
            case "requisitions":
                await Inv.PoChainAsync(fx, x, 2m, 4m);
                await Inv.PoChainAsync(fx, x, 2m, 4m);
                return (c, $"{A}/purchasing/{route}/export.csv", Inv.ExportCreatedPurchasing);
            case "receipts":
                var receiver = await c.BaselineAsync(fx, "r3xrcv", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Storeroom);
                for (var i = 0; i < 2; i++)
                {
                    var chain = await Inv.PoChainAsync(fx, x, 2m, 4m);
                    await Inv.OkAsync(await Inv.PoReceiveAsync(receiver.Client, chain.Po, null, Inv.RcvLine(chain.PoLine, 2m, chain.Main)), "receive");
                }

                return (c, $"{A}/purchasing/receipts/export.csv", Inv.ExportCreatedPurchasing);
            case "work-orders":
                await WoQa.OrderInAsync(fx, c.X, "approved");
                await WoQa.OrderInAsync(fx, c.X, "approved");
                return (c, $"{A}/work-orders/export.csv", WoExported);
            default:
                throw new ArgumentOutOfRangeException(nameof(route));
        }
    }

    [Theory] // CO-R6-6-AC2 / PLT-31-AC4: each list export streams (no Content-Length) with one audit event; with the cap at 1 and 2 rows it is 422 export_too_large (rowCount 2, maxRows 1) before any byte and no event
    [MemberData(nameof(CappedRoutes))]
    public async Task CO_R6_6_AC2_GivenTwoRows_WhenExportedThenCappedAtOne_ThenStreamedOnceAuditedThenRefusedBeforeFirstByte(string route)
    {
        var (c, path, ev) = await TwoRowsAsync(route);

        var seq = await SeqAsync(fx, c.Org);
        var sheet = await StreamedCsvAsync(c.Admin, path);
        Assert.Equal(2, sheet.DataRows);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, ev, seq));

        await CapAllAsync(fx, c, 1);
        var seq2 = await SeqAsync(fx, c.Org);
        await TooLargeAsync(await c.Admin.GetAsync(path), 2, 1, $"{route} over the cap");
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, ev, seq2));
    }

    [Fact] // CO-R6-6-AC2 (requests): the request list export streams with one requests.request.exported; with the cap at 1 the two filtered rows are refused 422 before any byte and nothing is audited
    public async Task CO_R6_6_AC2_GivenTwoRequests_WhenExportedThenCapped_ThenStreamedThenRefused()
    {
        var r = await RqQa.SetupAsync(fx, "r3x-requests");
        var tag = "RQ" + R2Fix.Hex(8);
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, description: "Dripping tap " + tag));
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, description: "Door closer loose " + tag));
        var path = $"{A}/requests/export.csv?q={tag}";

        var seq = await Inv.MaxSeqAsync(fx, r.Org);
        var sheet = await StreamedCsvAsync(r.Admin, path);
        Assert.Equal(2, sheet.DataRows);
        Assert.Equal(1L, await Inv.AuditSinceAsync(fx, r.Org, RqExported, seq));

        await CapAllAsync(fx, r.Org, r.O.Admin2Id, r.O.Org.AdminId, 1);
        var seq2 = await Inv.MaxSeqAsync(fx, r.Org);
        await TooLargeAsync(await r.Admin.GetAsync(path), 2, 1, "requests over the cap");
        Assert.Equal(0L, await Inv.AuditSinceAsync(fx, r.Org, RqExported, seq2));
    }

    public static TheoryData<string> UncappedRoutes() => new("inspections", "pm", "breakins", "runlog", "po-csv");

    [Theory] // CO-R6-6 required behaviour 2 / contract section 0 (EVERY export migrated): the scheduling, automation and single-PO CSVs stream (no Content-Length) and write exactly one audit event
    [MemberData(nameof(UncappedRoutes))]
    public async Task CO_R6_6_AC9_GivenOtherCsvExports_WhenDownloaded_ThenStreamedWithOneAudit(string route)
    {
        var c = await CtxAsync(fx, "r3x-misc-" + route);
        var (path, ev) = route switch
        {
            "inspections" => ($"{A}/scheduling/inspections/export", SchedulingExport),
            "pm" => ($"{A}/scheduling/pm/export", SchedulingExport),
            "breakins" => ($"{A}/scheduling/freeze/breakins.csv?siteId={c.SiteA}", SchedulingExport),
            "runlog" => ($"{A}/automation/runs/export.csv", RunLogExported),
            _ => ($"{A}/purchasing/orders/{(await Inv.PoChainAsync(fx, c.I, 2m, 4m)).Po}/csv", Inv.ExportCreatedPurchasing),
        };
        var seq = await SeqAsync(fx, c.Org);

        await StreamedCsvAsync(c.Admin, path);

        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, ev, seq));
    }

    [Fact] // CO-R6-6-AC3: 5400 negative-override rows export as 5400 (no silent 5000 cut) with audit rowCount 5400; with the cap at 5000 the export answers 422 instead of dropping rows
    public async Task CO_R6_6_AC3_Given5400Overrides_WhenExported_ThenAllRowsAndCapRefusesInsteadOfTruncating()
    {
        var c = await CtxAsync(fx, "r3x-ovr5400");
        var x = c.I;
        var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        var tx = await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 2m, x.Each, 3m);
        await PlantOverridesAsync(fx, c.Org, tx, 5400);
        var path = $"{A}/inventory/reports/negative-overrides.csv";

        var seq = await SeqAsync(fx, c.Org);
        var sheet = await StreamedCsvAsync(c.Admin, path);
        Assert.Equal(5400, sheet.DataRows);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreated, seq));
        Assert.Contains("5400", await AuditTextAsync(fx, c.Org, Inv.ExportCreated, seq), StringComparison.Ordinal);

        await CapAllAsync(fx, c, 5000);
        var seq2 = await SeqAsync(fx, c.Org);
        await TooLargeAsync(await c.Admin.GetAsync(path), 5400, 5000, "override export over the cap");
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreated, seq2));
    }

    [Fact] // CO-R6-6-AC4: one inventory.export.created per ledger export with the costs flag and the row count, no cell value; the cost column is absent for the caller without view_costs
    public async Task CO_R6_6_AC4_GivenLedgerExportWithAndWithoutCosts_WhenExported_ThenOneEventEachCostFlagNoCells()
    {
        var c = await CtxAsync(fx, "r3x-ledger-cost");
        var x = c.I;
        var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        var part = await Inv.PartAsync(x);
        var number = S(await Inv.GetPartAsync(x.Admin, part), "partNumber")!;
        await Inv.ReceiveOkAsync(x.Admin, part, main, 2m, x.Each, 7.3456m);
        var plain = await c.PermsAsync(fx, "ledgerplain", [], "inventory.view", "inventory.export");
        var path = $"{A}/inventory/ledger/export.csv";

        var seq = await SeqAsync(fx, c.Org);
        var noCost = await StreamedCsvAsync(plain.Client, path);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreated, seq));
        var seq2 = await SeqAsync(fx, c.Org);
        var withCost = await StreamedCsvAsync(c.Admin, path);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreated, seq2));

        Assert.DoesNotContain("cost", noCost.Header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("7.3456", noCost.Text, StringComparison.Ordinal);
        Assert.Contains("cost", withCost.Header, StringComparison.OrdinalIgnoreCase);
        var payloads = await AuditTextAsync(fx, c.Org, Inv.ExportCreated, seq);
        Assert.Contains("cost", payloads, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(number, payloads, StringComparison.Ordinal);
        Assert.DoesNotContain("7.3456", payloads, StringComparison.Ordinal);
    }

    [Fact] // CO-R6-6-AC8 / PLT-31-AC7: another organization's site filter and a Site B filter of a Site A exporter answer 404 with no file and no event; an exporter without the export verb is 403
    public async Task CO_R6_6_AC8_GivenOtherOrgOrOutOfSiteFilterOrNoVerb_WhenExported_Then404Or403AndNothingWritten()
    {
        var c = await CtxAsync(fx, "r3x-scope-a");
        var b = await CtxAsync(fx, "r3x-scope-b");
        await Inv.PoChainAsync(fx, c.I, 2m, 4m);
        var siteA = await c.PermsAsync(fx, "posa", [c.SiteA], "purchasing.view", "purchasing.export");
        var viewer = await c.PermsAsync(fx, "poview", [], "purchasing.view");
        var seqA = await SeqAsync(fx, c.Org);
        var seqB = await SeqAsync(fx, b.Org);

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{A}/purchasing/orders/export.csv?siteId={c.SiteA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await siteA.Client.GetAsync($"{A}/purchasing/orders/export.csv?siteId={c.SiteB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"{A}/purchasing/orders/export.csv")).StatusCode);
        // test fix: the calibration call needs an inventory exporter at Site A ("posa" lacks inventory.export, so the route answered 403 first)
        var invA = await c.PermsAsync(fx, "invsitea", [c.SiteA], "inventory.view", "inventory.export");
        Assert.Equal(HttpStatusCode.NotFound, (await invA.Client.GetAsync($"{A}/inventory/calibration/export.csv?siteId={c.SiteB}")).StatusCode);

        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreatedPurchasing, seqA));
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, Inv.ExportCreated, seqA));
        Assert.Equal(0L, await AuditSinceAsync(fx, b.Org, Inv.ExportCreatedPurchasing, seqB));
        // negative control: the same exporter at its own site gets the file
        await StreamedCsvAsync(siteA.Client, $"{A}/purchasing/orders/export.csv?siteId={c.SiteA}");
    }

    [Fact] // K314 (amended): an UNKNOWN or OTHER-ORGANIZATION site id answers 404 on the work order and request exports with no file and no event; a same-organization site outside the caller's view keeps the existing behaviour (Run 3 WOM38_AC3: 200, empty) and is not asserted here
    public async Task K314_GivenOtherOrgOrUnknownSiteId_WhenWorkOrRequestExported_Then404AndNoEvent()
    {
        var c = await CtxAsync(fx, "r3x-k314-a");
        var b = await CtxAsync(fx, "r3x-k314-b");
        var seqB = await SeqAsync(fx, b.Org);

        foreach (var site in new[] { c.SiteA, Guid.CreateVersion7() })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{A}/work-orders/export.csv?siteId={site}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{A}/requests/export.csv?siteId={site}")).StatusCode);
        }

        Assert.Equal(0L, await AuditSinceAsync(fx, b.Org, WoExported, seqB));
        Assert.Equal(0L, await AuditSinceAsync(fx, b.Org, RqExported, seqB));
        // negative control: B's own site exports
        await StreamedCsvAsync(b.Admin, $"{A}/work-orders/export.csv?siteId={b.SiteA}");
    }

    [Fact] // contract section 0 (F-48 listed for Scott): the planning CSV keeps truncate-with-header (csv_max_rows 1, two rows: one row and X-Export-Notice) but now streams
    public async Task CO_R6_6_GivenPlanningCsvOverCsvMaxRows_WhenExported_ThenTruncatedWithNoticeAndStreamed()
    {
        var c = await R6a.CtxAsync(fx, "r3x-planning");
        var tue = R6a.NextWeekday(R6a.Today().AddDays(7), DayOfWeek.Tuesday);
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var w1 = await R6b.OrderAsync(c, title: "Replace seal (QA R3)", hours: 1m);
        var w2 = await R6b.OrderAsync(c, title: "Belt guard (QA R3)", hours: 1m);
        await R6a.ScheduleOkAsync(c.Admin, w1, R6a.At(tue, 8), assignee: ana.Id);
        await R6a.ScheduleOkAsync(c.Admin, w2, R6a.At(tue, 13), assignee: ana.Id);
        await R6b.OrgRulesAsync(fx, c, R6b.RsExport, ("csv_max_rows", 1), ("csv_stream_over_rows", 1000));

        var res = await R6b.PrintCsvAsync(c.Admin, c.Site, tue);
        var hasLength = res.Content.Headers.NonValidated.Contains("Content-Length");
        var body = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == HttpStatusCode.OK, $"planning CSV: {(int)res.StatusCode} {body}");
        Assert.False(hasLength, "the planning CSV streams through the writer (no Content-Length)");
        Assert.True(res.Headers.Contains("X-Export-Notice"), "the truncate-with-header behaviour is kept (X-Export-Notice)");
        var present = 0;
        foreach (var wo in new[] { w1, w2 }) if (body.Contains(await R6b.NumberAsync(fx, c.Org, wo), StringComparison.Ordinal)) present++;
        Assert.Equal(1, present);
    }
}
