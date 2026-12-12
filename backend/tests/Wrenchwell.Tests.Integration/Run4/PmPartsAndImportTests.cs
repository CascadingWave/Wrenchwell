using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4, PM part lines and the parts demand forecast (PMS-17; spec 4.2 S6, 7.10, 12; Addendum D22; fork K60) and CSV export/import
/// (PMS-18, PMS-13 AC6 through CSV; spec 7.12, 8; forks K61, K63). Assumptions G1-G6, B1-B5, R1-R5; also:
/// P1. Part lines are PmScheduleInput.PartLines (id null = new line; a live line omitted from a PUT is retired, never deleted); the view's
///     partLines lists the live lines with line numbers from 1.
/// P2. The parts forecast counts the look-ahead cycles of ACTIVE PMs in the window (class expansion, suspended excluded, season respected)
///     times each line's quantity, grouped by item code; it writes nothing.
/// P3. Export follows the PM list filters (q, state) and the caller's sites; the header always holds number and name (K63); a cell starting
///     with = + - @ tab or CR is written with a leading apostrophe; the audit payload holds the filter and the row count ("rowCount" or
///     "row_count").
/// P4. Import rows: number empty = a new PM (natural key then name + site); assets by tag; a file whose preview has errors cannot be
///     committed (any 4xx, nothing written). Created PMs carry pm_schedule.import_batch_id and created_actor_kind 'import' (M049); the audit
///     row keeps the committing user as actor (M049 header: audit actor_kind is not widened) and names the batch id in its payload.
/// Red until the round exists.
/// </summary>
public sealed class PmPartsAndImportTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static string Code(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static List<Dictionary<string, object?>> Lines(params Dictionary<string, object?>[] lines) => [.. lines];

    private static JsonObject[] PartLines(JsonObject view) => R1b.Items(view, "partLines");

    private static JsonObject? ItemOf(JsonObject forecast, string code) => R1b.Items(forecast).SingleOrDefault(i => (string?)i["itemCode"] == code);

    // ============================================================================ PMS-17 part lines on the PM API

    [Fact] // PMS-17 / K60 / P1: part lines are saved with the PM (line numbers 1, 2; item code optional) and read back; an edit keeping line 1, dropping line 2 and adding a new one leaves two live lines while the dropped line is retired (row kept, retired_at set)
    public async Task PMS17_GivenPartLines_WhenSavedAndEdited_ThenReadBackAndRemovedLineRetired()
    {
        var c = await CtxAsync(fx, "r4r4-parts-lines");
        var code = Code("BLT");
        var body = Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(20)), lead: 7);
        body["partLines"] = Lines(R4Pm.PartLine("Drive belt B-88", 2m, "each", code), R4Pm.PartLine("Grease cartridge", 0.5m, "kg"));

        var view = await R2Pm.CreateOkAsync(c.Admin, body);

        var lines = PartLines(view);
        Assert.Equal([1, 2], lines.Select(l => (int)l["lineNo"]!).Order());
        var belt = lines.Single(l => (int)l["lineNo"]! == 1);
        Assert.Equal(code, (string?)belt["itemCode"]);
        Assert.Equal("Drive belt B-88", (string?)belt["description"]);
        Assert.Equal(2m, R4Pm.Dec(belt["quantity"]));
        Assert.Equal("each", (string?)belt["unit"]);
        Assert.Null(lines.Single(l => (int)l["lineNo"]! == 2)["itemCode"]);
        var pm = R1b.Id(view);

        var edited = await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, pm, i => i["partLines"] = Lines(
            R4Pm.PartLine("Drive belt B-88", 3m, "each", code, R1b.Id(belt)), R4Pm.PartLine("Filter element F-12", 1m, "each", Code("FLT")))), "edit part lines");

        var live = PartLines(edited);
        Assert.Equal(2, live.Length);
        Assert.Equal(3m, R4Pm.Dec(live.Single(l => (string?)l["id"] == (string?)belt["id"])["quantity"]));
        Assert.DoesNotContain(live, l => (string?)l["description"] == "Grease cartridge");
        var rows = await R4Pm.PartLineRowsAsync(fx, c.Org, pm);
        Assert.Equal(3, rows.Length);
        var retired = Assert.Single(rows, r => r["retired_at"] is not null);
        Assert.Equal("Grease cartridge", S(retired, "description"));
    }

    [Fact] // PMS-17 / K60 negative (checklist): quantity 0 or negative, blank or 201-character description, blank unit, 65-character item code each answer 422 on that field of the line; nothing saved
    public async Task PMS17_GivenInvalidPartLine_WhenSaved_Then422OnTheField()
    {
        var c = await CtxAsync(fx, "r4r4-parts-invalid");
        var asset = await NewAssetAsync(c);

        async Task RefusedAsync(string what, Dictionary<string, object?> line, string field)
        {
            var body = Body(c, asset, R2Pm.Monthly(T.AddDays(20)), lead: 7);
            body["partLines"] = Lines(line);
            await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, body), what, field);
            Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)body["name"]!));
        }

        await RefusedAsync("quantity 0", R4Pm.PartLine("Drive belt", 0m, "each"), "quantity");
        await RefusedAsync("negative quantity", R4Pm.PartLine("Drive belt", -1m, "each"), "quantity");
        await RefusedAsync("blank description", R4Pm.PartLine("   ", 1m, "each"), "description");
        await RefusedAsync("description too long", R4Pm.PartLine(new string('d', 201), 1m, "each"), "description");
        await RefusedAsync("blank unit", R4Pm.PartLine("Drive belt", 1m, " "), "unit");
        await RefusedAsync("item code too long", R4Pm.PartLine("Drive belt", 1m, "each", new string('C', 65)), "itemCode");
    }

    [Fact] // PMS-17-AC4 / K60: a cycle beyond its lead window has no order and no placeholder part line; at generation the lines are copied onto the order (source pm, pm_part_line_id) and PartsPlanned fires ONCE with both lines; a repeat sweep copies nothing more
    public async Task PMS17_AC4_GivenCycleBeyondLeadWindow_WhenSweptBeforeAndAtWindow_ThenLinesCopiedOnlyAtGeneration()
    {
        var c = await CtxAsync(fx, "r4r4-parts-copy");
        var due = T.AddDays(30);
        var body = Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 7);
        body["partLines"] = Lines(R4Pm.PartLine("Drive belt B-88", 2m, "each", Code("BLT")), R4Pm.PartLine("Grease cartridge", 0.5m, "kg"));
        var pm = R1b.Id(await ActivateAsync(fx, c, body));

        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
        Assert.Equal(0L, await R4Pm.PmOrderPartLineCountAsync(fx, c.Org, pm));
        Assert.Empty(R4Pm.Planned(pm));

        await R4Pm.SweepAsync(c.Org, Morning(due.AddDays(-7)));

        var wo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        var copied = await R4Pm.OrderPartLinesAsync(fx, c.Org, wo);
        Assert.Equal(2, copied.Length);
        Assert.All(copied, l =>
        {
            Assert.Equal("pm", S(l, "source"));
            Assert.NotNull(l["pm_part_line_id"]);
        });
        Assert.Equal(new[] { "Drive belt B-88", "Grease cartridge" }, copied.Select(l => S(l, "description")!).Order(StringComparer.Ordinal));
        var planned = Assert.Single(R4Pm.Planned(pm));
        Assert.Equal(wo, planned.WorkOrderId);
        Assert.Equal(2, planned.Lines.Count);

        await R4Pm.SweepAsync(c.Org, Morning(due.AddDays(-7)).AddHours(2));

        Assert.Single(R4Pm.Planned(pm));
        Assert.Equal(2, (await R4Pm.OrderPartLinesAsync(fx, c.Org, wo)).Length);
    }

    // ============================================================================ PMS-17 parts forecast

    [Fact] // PMS-17-AC1/AC2/AC3 / K60 / P2: a class PM over 3 assets (monthly from today + 10, 2 belts a cycle): 30 days = 3 cycles / 6 belts, 90 days = 9 cycles / 18 belts, first due today + 10; a suspended PM's item and an out-of-season PM's item are absent; stock is "not_tracked"; days 45 is refused; nothing is written (no order, no part line)
    public async Task PMS17_AC1_GivenClassAndExcludedPms_WhenForecastRead_ThenDemandByItemWithExclusionsAndNoWrites()
    {
        var c = await CtxAsync(fx, "r4r4-parts-forecast");
        var (cls, _) = await R2Pm.ClassWithAssetsAsync(fx, c, 3, c.X.S.Room1);
        var belt = Code("BLT");
        var first = T.AddDays(10);
        var classBody = R2Pm.Input(c, targets: [R2Pm.ClassTarget(cls, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(first))]);
        classBody["leadTimeDays"] = 3;
        classBody["partLines"] = Lines(R4Pm.PartLine("Drive belt B-88", 2m, "each", belt));
        var classPm = R1b.Id(await R2Pm.ActiveAsync(c, classBody));

        var suspendedCode = Code("SUS");
        var suspendedBody = Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(12)), lead: 3);
        suspendedBody["partLines"] = Lines(R4Pm.PartLine("Seal kit", 1m, "each", suspendedCode));
        var suspended = R1b.Id(await R2Pm.ActiveAsync(c, suspendedBody));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, suspended), "suspend");

        var seasonCode = Code("SEA");
        var seasonBody = Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(12)), lead: 3, season: [T.AddMonths(5).Month]);
        seasonBody["partLines"] = Lines(R4Pm.PartLine("Antifreeze", 5m, "l", seasonCode));
        await R2Pm.ActiveAsync(c, seasonBody);

        var f30 = await R4Pm.PartsForecastOkAsync(c.Admin, 30);
        var f90 = await R4Pm.PartsForecastOkAsync(c.Admin, 90);

        var i30 = ItemOf(f30, belt);
        Assert.NotNull(i30);
        Assert.Equal(3, (int)i30!["cycles"]!);
        Assert.Equal(6m, R4Pm.Dec(i30["quantity"]));
        var i90 = ItemOf(f90, belt);
        Assert.NotNull(i90);
        Assert.Equal(9, (int)i90!["cycles"]!);
        Assert.Equal(18m, R4Pm.Dec(i90["quantity"]));
        Assert.Equal(first, R1b.ParseDay(i90["firstDue"]));
        Assert.Equal("each", (string?)i90["unit"]);
        Assert.Equal("Drive belt B-88", (string?)i90["description"]);
        Assert.Null(ItemOf(f90, suspendedCode));
        Assert.Null(ItemOf(f90, seasonCode));
        Assert.Equal("not_tracked", (string?)f90["stock"]);
        Assert.Equal(90, (int?)f90["days"]);

        var bad = await R4Pm.PartsForecastAsync(c.Admin, 45);
        Assert.True(bad.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"days 45: expected 400/422, got {(int)bad.StatusCode}");
        Assert.Empty(await OrdersAsync(fx, c.Org, classPm));
        Assert.Equal(0L, await R4Pm.PmOrderPartLineCountAsync(fx, c.Org, classPm));
    }

    [Fact] // PMS-17-AC5: a Site-A-only Planner's forecast holds no Site B demand (control: the administrator sees it); another organization sees none of it; an anonymous call answers 401
    public async Task PMS17_AC5_GivenSitesAndOrganizations_WhenForecastRead_ThenOnlyInScopeDemand()
    {
        var c = await CtxAsync(fx, "r4r4-parts-scope");
        var siteA = Code("SA");
        var siteB = Code("SB");
        var aBody = Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 3);
        aBody["partLines"] = Lines(R4Pm.PartLine("Site A belt", 1m, "each", siteA));
        await R2Pm.ActiveAsync(c, aBody);
        var bBody = Body(c, c.X.Site2Asset, R2Pm.Monthly(T.AddDays(10)), lead: 3, site: c.Site2);
        bBody["partLines"] = Lines(R4Pm.PartLine("Site B belt", 1m, "each", siteB));
        await R2Pm.ActiveAsync(c, bBody);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "partsscope", c.Site);
        var other = await CtxAsync(fx, "r4r4-parts-scope-b");

        var mine = await R4Pm.PartsForecastOkAsync(planner.Client, 30);
        Assert.NotNull(ItemOf(mine, siteA));
        Assert.Null(ItemOf(mine, siteB));
        var all = await R4Pm.PartsForecastOkAsync(c.Admin, 30);
        Assert.NotNull(ItemOf(all, siteB));
        var theirs = await R4Pm.PartsForecastOkAsync(other.Admin, 30);
        Assert.Null(ItemOf(theirs, siteA));
        Assert.Null(ItemOf(theirs, siteB));
        Assert.Equal(HttpStatusCode.Unauthorized, (await R4Pm.PartsForecastAsync(new ApiClient(fx.Api), 30)).StatusCode);
    }

    // ============================================================================ PMS-18 export

    /// <summary>A unique name prefix and two active PMs carrying it: a plain one and one whose name starts with "=" (formula); returns the prefix and the PM ids.</summary>
    private async Task<(string Prefix, Guid Plain, Guid Formula)> TwoPmsAsync(R2Pm.Ctx c)
    {
        var prefix = "QAX" + Guid.NewGuid().ToString("N")[..8];
        var plain = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: prefix + " belt check", targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)])));
        var formula = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: "=HYPERLINK " + prefix, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)])));
        return (prefix, plain, formula);
    }

    [Fact] // PMS-18-AC4 / K61 / P3: GET export?q=prefix answers text/csv with the header (number, name) and exactly the 2 matching PMs; the name starting with "=" is neutralised with a leading apostrophe; scheduling.export.created is audited once with the filter and the row count 2; a Planner (no scheduling.export) gets 403 and an anonymous call 401, neither audited
    public async Task PMS18_AC4_GivenFilteredExport_WhenDownloaded_ThenCsvNeutralisedAndAuditedWithFilterAndCount()
    {
        var c = await CtxAsync(fx, "r4r4-csv-export");
        var (prefix, _, _) = await TwoPmsAsync(c);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "csvexp", c.Site);
        var before = (await R4Pm.ExportAuditAsync(fx, c.Org)).Count;

        var rows = Csv.Parse(await R4Pm.ExportOkAsync(c.Admin, q: prefix));

        var header = rows[0];
        var name = Csv.Col(header, R4Pm.ColName);
        Csv.Col(header, R4Pm.ColNumber);
        var data = rows.Skip(1).Where(r => r.Length > 1).ToArray();
        Assert.Equal(2, data.Length);
        Assert.Contains(data, r => r[name] == prefix + " belt check");
        Assert.Contains(data, r => r[name] == "'=HYPERLINK " + prefix);
        Assert.DoesNotContain(data, r => r[name].StartsWith('='));
        var (count, _) = await R4Pm.ExportAuditAsync(fx, c.Org);
        Assert.Equal(before + 1, count);
        var payload = await R4Pm.LastExportAuditAsync(fx, c.Org);
        Assert.Contains(prefix, payload, StringComparison.Ordinal);
        Assert.Matches(new Regex("row_?count\"\\s*:\\s*2\\b", RegexOptions.IgnoreCase), payload);

        await R2Pm.ForbiddenAsync(await R4Pm.ExportAsync(planner.Client, q: prefix), "export without scheduling.export");
        Assert.Equal(HttpStatusCode.Unauthorized, (await R4Pm.ExportAsync(new ApiClient(fx.Api), q: prefix)).StatusCode);
        Assert.Equal(before + 1, (await R4Pm.ExportAuditAsync(fx, c.Org)).Count);
    }

    [Fact] // PMS-18 / spec 7.12 "export follows site scope": a Site-A-only Auditor's export holds the Site A PM and not the Site B one (control: the administrator's holds both); another organization's export holds neither
    public async Task PMS18_GivenSiteScopedUser_WhenExporting_ThenOnlyInScopeRows()
    {
        var c = await CtxAsync(fx, "r4r4-csv-export-scope");
        var prefix = "QAS" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: prefix + " site A", targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]));
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: prefix + " site B", targets: [R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)]));
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "csvscope", c.Site);
        var other = await CtxAsync(fx, "r4r4-csv-export-scope-b");

        string[] Names(string csv)
        {
            var rows = Csv.Parse(csv);
            var col = Csv.Col(rows[0], R4Pm.ColName);
            return [.. rows.Skip(1).Where(r => r.Length > col).Select(r => r[col])];
        }

        Assert.Equal(new[] { prefix + " site A" }, Names(await R4Pm.ExportOkAsync(auditor.Client, q: prefix)));
        Assert.Equal(2, Names(await R4Pm.ExportOkAsync(c.Admin, q: prefix)).Length);
        Assert.Empty(Names(await R4Pm.ExportOkAsync(other.Admin, q: prefix)));
    }

    // ============================================================================ PMS-18 import

    /// <summary>The export of one PM (by its unique name as q): the header and that PM's row.</summary>
    private static async Task<(string[] Header, string[] Row)> ExportOneAsync(ApiClient c, string name)
    {
        var rows = Csv.Parse(await R4Pm.ExportOkAsync(c, q: name));
        var data = rows.Skip(1).Where(r => r.Length > 1).ToArray();
        return (rows[0], Assert.Single(data));
    }

    /// <summary>A copy of <paramref name="row"/> as a NEW PM (number empty) named <paramref name="name"/>, then <paramref name="change"/> applied.</summary>
    private static string[] NewRow(string[] header, string[] row, string name, Action<string[]>? change = null)
    {
        var copy = (string[])row.Clone();
        copy[Csv.Col(header, R4Pm.ColNumber)] = string.Empty;
        copy[Csv.Col(header, R4Pm.ColName)] = name;
        change?.Invoke(copy);
        return copy;
    }

    [Fact] // PMS-18-AC1 / K61: a preview of one good row and 3 bad rows (unknown asset tag, interval -3, no trigger interval) reports the 3 errors with their CSV line (3, 4, 5) and a reason, creates 1; it writes NOTHING but the batch row (state previewed, row count 4): no PM, no pmschedule.created audit; committing that batch is refused and still writes nothing
    public async Task PMS18_AC1_GivenThreeBadRows_WhenPreviewed_ThenErrorsByLineAndNothingWrittenButTheBatch()
    {
        var c = await CtxAsync(fx, "r4r4-csv-preview");
        var source = "QAP" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: source, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]));
        var (header, row) = await ExportOneAsync(c.Admin, source);
        var interval = Csv.Col(header, R4Pm.ColInterval);
        var tag = Csv.Col(header, R4Pm.ColAssetTag);
        var kind = Csv.TryCol(header, R4Pm.ColTriggerKind);
        var csv = Csv.Write([
            header,
            NewRow(header, row, source + " new"),
            NewRow(header, row, source + " bad tag", r => r[tag] = "NO-SUCH-TAG-QA"),
            NewRow(header, row, source + " bad interval", r => r[interval] = "-3"),
            NewRow(header, row, source + " no trigger", r =>
            {
                r[interval] = string.Empty;
                if (kind is { } k) r[k] = string.Empty;
            }),
        ]);
        var createdBefore = await R4Pm.PmAuditCountAsync(fx, c.Org, SchedulingEvents.PmCreated);

        var report = await R4Pm.PreviewOkAsync(c.Admin, csv);

        var errors = R4Pm.Errors(report);
        Assert.Equal(new[] { 3, 4, 5 }, errors.Select(e => (int)e["line"]!).Distinct().Order());
        Assert.All(errors, e => Assert.False(string.IsNullOrWhiteSpace((string?)e["reason"])));
        Assert.Equal(1, R4Pm.N(report, "creates"));
        Assert.Equal(4, R4Pm.N(report, "rows"));
        var batch = R4Pm.BatchId(report);
        var row0 = Assert.Single(await R4Pm.ImportBatchAsync(fx, c.Org, batch));
        Assert.Equal("previewed", S(row0, "state"));
        Assert.Equal(4, (int)row0["row_count"]!);
        Assert.Equal(1L, await R4Pm.SchedulesByNamePrefixAsync(fx, c.Org, source)); // only the source PM
        Assert.Equal(createdBefore, await R4Pm.PmAuditCountAsync(fx, c.Org, SchedulingEvents.PmCreated));

        var commit = await R4Pm.CommitAsync(c.Admin, batch);
        Assert.False(commit.IsSuccessStatusCode, $"a batch with errors cannot be committed, got {(int)commit.StatusCode}");
        Assert.Equal(1L, await R4Pm.SchedulesByNamePrefixAsync(fx, c.Org, source));
        Assert.Equal(createdBefore, await R4Pm.PmAuditCountAsync(fx, c.Org, SchedulingEvents.PmCreated));
    }

    [Fact] // PMS-18-AC2 / K61 / P4: a clean file of 2 new rows committed by a scheduling.create holder: state committed, creates 2; each PM carries import_batch_id = the batch and created_actor_kind import, its pmschedule.created audit names the batch; a second commit of the batch answers 409; re-importing the same file previews zero changes
    public async Task PMS18_AC2_GivenCleanFile_WhenCommitted_ThenBatchIdAndImportActorAndNoDoubleCommit()
    {
        var c = await CtxAsync(fx, "r4r4-csv-commit");
        var source = "QAC" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: source, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]));
        var (header, row) = await ExportOneAsync(c.Admin, source);
        var names = new[] { source + " imported one", source + " imported two" };
        var csv = Csv.Write([header, NewRow(header, row, names[0]), NewRow(header, row, names[1])]);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "csvcommit", c.Site);

        var preview = await R4Pm.PreviewOkAsync(planner.Client, csv);
        Assert.Empty(R4Pm.Errors(preview));
        Assert.Equal(2, R4Pm.N(preview, "creates"));
        var batch = R4Pm.BatchId(preview);

        var committed = await R4Pm.CommitOkAsync(planner.Client, batch);

        Assert.Equal("committed", (string?)committed["state"]);
        Assert.Equal(2, R4Pm.N(committed, "creates"));
        var batchRow = Assert.Single(await R4Pm.ImportBatchAsync(fx, c.Org, batch));
        Assert.Equal("committed", S(batchRow, "state"));
        Assert.Equal(planner.Id.ToString(), S(batchRow, "committed_by"));
        foreach (var n in names)
        {
            var pm = Assert.Single(await R4Pm.SchedulesByNameAsync(fx, c.Org, n));
            Assert.Equal(batch.ToString(), S(pm, "import_batch_id"));
            Assert.Equal("import", S(pm, "created_actor_kind"));
            var id = Gid(pm, "id");
            Assert.Equal(1L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmCreated, id));
            Assert.Contains(batch.ToString(), await R2Pm.AuditTextAsync(fx, c.Org, SchedulingEvents.PmCreated, id), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await R4Pm.CommitAsync(planner.Client, batch)).StatusCode);
        foreach (var n in names) Assert.Single(await R4Pm.SchedulesByNameAsync(fx, c.Org, n));

        var again = await R4Pm.PreviewOkAsync(planner.Client, csv);
        Assert.Empty(R4Pm.Errors(again));
        Assert.Equal((0, 0, 0), (R4Pm.N(again, "creates"), R4Pm.N(again, "updates"), R4Pm.N(again, "proposals")));
        Assert.Equal(2, R4Pm.N(again, "unchanged"));
    }

    [Fact] // PMS-18-AC4 / K61: export then import of the same file (including the neutralised "=" name) previews ZERO changes: no create, update or proposal, every row unchanged, no error
    public async Task PMS18_AC4_GivenExportedFile_WhenReimported_ThenZeroChanges()
    {
        var c = await CtxAsync(fx, "r4r4-csv-roundtrip");
        var (prefix, _, _) = await TwoPmsAsync(c);
        var csv = await R4Pm.ExportOkAsync(c.Admin, q: prefix);

        var report = await R4Pm.PreviewOkAsync(c.Admin, csv, "roundtrip.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.Equal((0, 0, 0), (R4Pm.N(report, "creates"), R4Pm.N(report, "updates"), R4Pm.N(report, "proposals")));
        Assert.Equal(2, R4Pm.N(report, "unchanged"));
        Assert.Equal(2, R4Pm.N(report, "rows"));
    }

    [Fact] // PMS-18-AC3 / PMS-13-AC6 / spec 4.3 E17: a row raising a regulated PM's hard maximum (12 -> 18) is previewed as a proposal "pending approval"; committed it changes nothing on the PM (maximum still 12) and creates ONE proposed pm_change_proposal created by the committing user with actor kind import and the batch id; version_proposed audited once
    public async Task PMS18_AC3_GivenRowRaisingRegulatedHardMax_WhenCommitted_ThenProposalPendingAndMaximumUnchanged()
    {
        var c = await CtxAsync(fx, "r4r4-csv-protected");
        var name = "QAR" + Guid.NewGuid().ToString("N")[..8] + " regulated";
        var pm = R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]))));
        var (header, row) = await ExportOneAsync(c.Admin, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColHardMax)] = "18";
        var csv = Csv.Write([header, changed]);

        var preview = await R4Pm.PreviewOkAsync(c.Admin, csv);
        Assert.Empty(R4Pm.Errors(preview));
        Assert.Equal(1, R4Pm.N(preview, "proposals"));
        Assert.Equal(0, R4Pm.N(preview, "updates"));
        Assert.True((preview["pendingApproval"] as JsonArray)?.Count > 0, $"the row is reported pending approval: {preview.ToJsonString()}");

        var committed = await R4Pm.CommitOkAsync(c.Admin, R4Pm.BatchId(preview));

        Assert.Equal(1, R4Pm.N(committed, "proposals"));
        Assert.Equal(12, (int)(await R2Pm.PmRowAsync(fx, c.Org, pm))["hard_max_value"]!);
        var proposal = Assert.Single(await R4Pm.ProposalsOfAsync(fx, c.Org, pm));
        Assert.Equal(PmProposalStates.Proposed, S(proposal, "state"));
        Assert.Equal(R2Pm.AdminId(c).ToString(), S(proposal, "proposed_by") ?? S(proposal, "created_by"));
        Assert.Equal("import", S(proposal, "created_actor_kind"));
        Assert.Equal(R4Pm.BatchId(preview).ToString(), S(proposal, "import_batch_id"));
        Assert.Equal(1L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, pm));
    }

    [Fact] // PMS-18 / spec 11 import_max_rows: a file of import_max_rows + 1 data rows (rule data) is refused (4xx) and nothing is created
    public async Task PMS18_GivenFileOverMaxRows_WhenPreviewed_ThenRefusedAndNothingCreated()
    {
        var c = await CtxAsync(fx, "r4r4-csv-maxrows");
        var source = "QAM" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: source, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]));
        var max = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.ImportMaxRows);
        Assert.True(max is >= 10 and <= 100_000, $"import_max_rows {max} (rule data scheduling.pm v3)");
        var (header, row) = await ExportOneAsync(c.Admin, source);
        var rows = new List<string[]> { header };
        for (var i = 0; i <= max; i++) rows.Add(NewRow(header, row, $"{source} bulk {i}"));

        var res = await R4Pm.PreviewAsync(c.Admin, Csv.Write(rows), "too-big.csv");

        Assert.True((int)res.StatusCode is >= 400 and < 500, $"over import_max_rows: expected 4xx, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await R4Pm.SchedulesByNamePrefixAsync(fx, c.Org, source));
    }

    [Fact] // PMS-18-AC5 / negative paths: a Site-A-only Planner's row naming a Site B asset is rejected as an error on that line; an Auditor (no scheduling.create) gets 403; an anonymous preview 401; a preview without a file 400/422; another organization gets 404 committing A's batch (control: A commits it)
    public async Task PMS18_AC5_GivenOutOfScopeCallers_WhenPreviewingOrCommitting_ThenRejectedOr404()
    {
        var c = await CtxAsync(fx, "r4r4-csv-scope");
        var siteB = "QAB" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: siteB, targets: [R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)]));
        var (header, row) = await ExportOneAsync(c.Admin, siteB);
        var csv = Csv.Write([header, NewRow(header, row, siteB + " copy")]);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "csvscope", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "csvscopeaud", c.Site);
        var other = await CtxAsync(fx, "r4r4-csv-scope-b");

        var scoped = await R4Pm.PreviewOkAsync(planner.Client, csv);
        Assert.Contains(R4Pm.Errors(scoped), e => (int)e["line"]! == 2);
        Assert.Equal(0, R4Pm.N(scoped, "creates"));

        await R2Pm.ForbiddenAsync(await R4Pm.PreviewAsync(auditor.Client, csv), "preview without scheduling.create");
        Assert.Equal(HttpStatusCode.Unauthorized, (await R4Pm.PreviewAsync(new ApiClient(fx.Api), csv)).StatusCode);
        var empty = await c.Admin.PostAsync($"{R4Pm.Pm}/import/preview", new MultipartFormDataContent());
        Assert.True(empty.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"preview without a file: expected 400/422, got {(int)empty.StatusCode}");

        var mine = await R4Pm.PreviewOkAsync(c.Admin, csv);
        Assert.Empty(R4Pm.Errors(mine));
        var batch = R4Pm.BatchId(mine);
        await R2Pm.NotFoundAsync(await R4Pm.CommitAsync(other.Admin, batch), "other organization commits A's batch");
        Assert.Equal("previewed", S(Assert.Single(await R4Pm.ImportBatchAsync(fx, c.Org, batch)), "state"));
        await R4Pm.CommitOkAsync(c.Admin, batch);
        Assert.Single(await R4Pm.SchedulesByNameAsync(fx, c.Org, siteB + " copy"));
    }
}
