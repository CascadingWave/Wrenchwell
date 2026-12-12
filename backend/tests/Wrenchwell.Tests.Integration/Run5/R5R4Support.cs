using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4 QA helpers (counts INV-28, calibration INV-30, imports and exports INV-33, jobs and reminders INV-01 / INV-10 / INV-15 / INV-16,
/// carry-overs CO-R5-2, retention K239). Contract: Runs/Run5/work/dev_scratch/r4_design.md (forks K227-K240 and the API in section 5 are
/// binding). Written before any R4 code: routes are JSON over HTTP, tables are SQL text, jobs and new contract members are found by
/// reflection BY NAME, so the project compiles before the round exists (red). Assumptions where the contract names no field (on top of
/// Q1-Q23; each lives here once):
/// Q24. Count sheet view {id, number CNT-, state, blind, lines: [{id, partId, binId, round, countedQuantity, recountRequested, ...}]}; every
///      mutating count call (plan, start, line PUT, submit, approve, reject, recount, post, cancel) sends X-Client-Operation-Id. An ad hoc
///      sheet with partIds makes one line per (part, bin with a balance row) of the storeroom at Start. "Expected", "snapshot" and "variance"
///      keys are matched case-insensitively by substring (snapshot, expected, variance, systemQuantity).
/// Q25. The approver is the second administrator (counted no line); the post is sent by the approver (K231 "the approver or another count
///      holder"). An over-threshold approve without waiveNote is refused with 409 or 422 (the code is not fixed by the contract).
/// Q26. Calibration create answers {id, number CAL-, state, result, points}; points are {nominalValue, unit, asFoundValue, asLeftValue,
///      tolerancePlus, toleranceMinus}; the record (draft) PUT resends the create body with rowVersion; the impact list is any array in the
///      detail whose items name the closed order's id. The recorder is the caller; the performer is performedByUserId.
/// Q27. Import templates are read from GET /imports/templates (kind, columns[].name), so the CSV header is always the template's; a cell
///      not given is empty. Row errors name their code in the message text (storeroom_not_found ...).
/// Q28. Job classes (Wrenchwell.Hosting, else the module): InventoryCountPlanJob(s), InventoryBalanceCheckJob(s), and the daily sweep that
///      ages reservations (name not fixed by K236: the first Hosting type whose name starts with "Inventory" and contains "Daily", "Aging" or
///      "Sweep", other than the reorder, count plan and balance check jobs), each with RunForOrganizationAsync(Guid[, bool], CancellationToken).
///      Run with the shared R1bQa.Shifted clock when an instant matters (count plan at period start), else with the host provider.
/// Q29. Notification type codes are matched by suffix (inventory.stock_expiring or stock_expiring).
/// Synthetic data only.
/// </summary>
public static partial class Inv
{
    public const string Counts = Api + "/inventory/counts";
    public const string Calibration = Api + "/inventory/calibration";
    public const string Consistency = Api + "/inventory/consistency";

    // ------------------------------------------------------------------------------------------- R4 audit names (InventoryEvents, K231-K236)

    public const string CountPlannedEv = "inventory.count.planned";
    public const string CountStartedEv = "inventory.count.started";
    public const string CountApprovedEv = "inventory.count.approved";
    public const string CountRejectedEv = "inventory.count.rejected";
    public const string CountPostedEv = "inventory.count.posted";
    public const string CalibrationRecordedEv = "inventory.calibration.recorded";
    public const string CalibrationApprovedEv = "inventory.calibration.approved";
    public const string StockOpenedEv = "inventory.stock.opened";
    public const string ReservationAgedEv = "inventory.reservation.flagged_aged";
    public const string ImportCommittedInv = "inventory.import.committed";
    public const string ImportCommittedPur = "purchasing.import.committed";

    private static readonly string[] SystemQuantityWords = ["snapshot", "expected", "variance", "systemquantity", "systemqty"];

    /// <summary>Every key of the JSON that names a system quantity (Q24).</summary>
    public static string[] SystemQuantityKeys(JsonNode? node) =>
        [.. AllKeys(node).Where(k => SystemQuantityWords.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.Ordinal)];

    // ------------------------------------------------------------------------------------------- users

    /// <summary>A user with a custom role holding exactly <paramref name="permissions"/>, limited to <paramref name="sites"/> (empty = all sites).</summary>
    public static async Task<U> SiteRoleUserAsync(TestDatabase fx, Ctx x, string key, Guid[] sites, params string[] permissions)
    {
        var role = await OkAsync(await x.Admin.PostAsync($"{Api}/roles",
            new { name = $"QA R5R4 {key} {Guid.NewGuid():N}"[..28], description = "R5 R4 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{x.Code}.test";
        var name = $"{key} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, Id(role), sites.Length == 0 ? null : sites);
        return new U(id, await fx.SessionAsync(x.Code, email), name, email);
    }

    // ------------------------------------------------------------------------------------------- counts (Q24, Q25)

    public static Task<HttpResponseMessage> PlanCountAsync(ApiClient c, Guid storeroom, string tier = "adhoc", Guid[]? parts = null, bool? blind = true, string? op = null) =>
        OpPostAsync(c, Counts, new Dictionary<string, object?>
        {
            ["storeroomId"] = storeroom, ["tier"] = tier, ["partIds"] = parts?.ToList(), ["blind"] = blind, ["scheduledDate"] = Day(Today), ["note"] = "QA count (synthetic)",
        }, op);

    public static async Task<Guid> PlannedCountAsync(ApiClient c, Guid storeroom, params Guid[] parts) =>
        Id(await StatusAsync(await PlanCountAsync(c, storeroom, parts: parts), HttpStatusCode.Created, "plan count"));

    public static async Task<JsonObject> CountViewAsync(ApiClient c, Guid sheet) => await StatusAsync(await c.GetAsync($"{Counts}/{sheet}"), HttpStatusCode.OK, "GET count sheet");

    public static Task<HttpResponseMessage> CountActionAsync(ApiClient c, Guid sheet, string action, Dictionary<string, object?>? body = null, string? op = null) =>
        OpPostAsync(c, $"{Counts}/{sheet}/{action}", body ?? new Dictionary<string, object?>(), op);

    public static Task<HttpResponseMessage> CountLineAsync(ApiClient c, Guid sheet, Guid line, decimal counted, string? op = null) =>
        OpPutAsync(c, $"{Counts}/{sheet}/lines/{line}", new Dictionary<string, object?> { ["countedQuantity"] = counted }, op);

    public static Task<HttpResponseMessage> CountReviewAsync(ApiClient c, Guid sheet) => c.GetAsync($"{Counts}/{sheet}/review");

    public static Task<HttpResponseMessage> ApproveCountAsync(ApiClient c, Guid sheet, string? waiveNote = null, string? op = null) =>
        CountActionAsync(c, sheet, "approve", new Dictionary<string, object?> { ["waiveNote"] = waiveNote }, op);

    public static Task<HttpResponseMessage> RejectCountAsync(ApiClient c, Guid sheet, string? reason, params Guid[] recount) =>
        CountActionAsync(c, sheet, "reject", new Dictionary<string, object?> { ["reason"] = reason, ["recountLineIds"] = recount.ToList() });

    public static Task<HttpResponseMessage> PostCountAsync(ApiClient c, Guid sheet, string? op = null) => CountActionAsync(c, sheet, "post", null, op);

    public static async Task<JsonObject[]> CountLinesAsync(ApiClient c, Guid sheet) => Items((await CountViewAsync(c, sheet))["lines"]);

    public static Task<string> CountStateAsync(TestDatabase fx, Guid org, Guid sheet) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.count_sheet WHERE id = @s", ("s", sheet)));

    /// <summary>Adjust rows posted from the sheet's lines (source count_line).</summary>
    public static async Task<string[]> CountAdjustsAsync(TestDatabase fx, Guid org, Guid sheet) =>
        [.. await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.quantity_base::text FROM app.stock_transaction t JOIN app.count_line l ON l.org_id = t.org_id AND l.id = t.source_id
            WHERE t.source_type = 'count_line' AND t.kind = 'adjust' AND l.sheet_id = @s ORDER BY t.recorded_at
            """, ("s", sheet)))];

    /// <summary>Plan (ad hoc, blind) for <paramref name="parts"/>, start, count every line with <paramref name="counted"/> (by part) as <paramref name="counter"/>, submit.</summary>
    public static async Task<(Guid Sheet, JsonObject[] Lines)> SubmittedCountAsync(ApiClient counter, Guid storeroom, Func<Guid, decimal> counted, params Guid[] parts)
    {
        var sheet = await PlannedCountAsync(counter, storeroom, parts);
        await OkAsync(await CountActionAsync(counter, sheet, "start"), "start count");
        var lines = await CountLinesAsync(counter, sheet);
        Assert.NotEmpty(lines);
        foreach (var l in lines) await OkAsync(await CountLineAsync(counter, sheet, Id(l), counted(Guid.Parse(S(l, "partId")!))), "count line");
        await OkAsync(await CountActionAsync(counter, sheet, "submit"), "submit count");
        return (sheet, lines);
    }

    // ------------------------------------------------------------------------------------------- calibration (Q26)

    public static Task<HttpResponseMessage> SetInstrumentAsync(ApiClient c, Guid asset, bool on = true) =>
        OpPutAsync(c, $"{Api}/assets/{asset}/measuring-instrument", new Dictionary<string, object?> { ["measuringInstrument"] = on });

    public static Dictionary<string, object?> CalPoint(decimal asFound, decimal? asLeft = null, decimal nominal = 10.00m, decimal? plus = 0.05m, decimal? minus = 0.05m) => new()
    {
        ["nominalValue"] = nominal, ["unit"] = "bar", ["asFoundValue"] = asFound, ["asLeftValue"] = asLeft, ["tolerancePlus"] = plus, ["toleranceMinus"] = minus,
    };

    // review fix round 1: performedOn defaults to yesterday (UTC), never in the future at any site; the UTC date is "tomorrow" for a Chicago site after 00:00 UTC
    public static Dictionary<string, object?> CalBody(Guid asset, Guid? performer, DateOnly? performedOn = null, DateOnly? nextDue = default, bool noNextDue = false,
        params Dictionary<string, object?>[] points) => new()
    {
        ["assetId"] = asset, ["performedOn"] = Day(performedOn ?? Today.AddDays(-1)), ["performedByUserId"] = performer, ["provider"] = performer is null ? "QA Metrology Ltd (synthetic)" : null,
        ["standardUsed"] = "Dead-weight tester DW-7 (synthetic)", ["standardCertificateRef"] = "STD-7781", ["certificateFileId"] = null,
        ["nextDue"] = noNextDue ? null : Day(nextDue ?? Today.AddDays(180)), ["note"] = null, ["correctsRecordId"] = null, ["points"] = points.ToList(),
    };

    public static Task<HttpResponseMessage> RecordCalAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, Calibration, body, op);

    public static async Task<JsonObject> RecordCalOkAsync(ApiClient c, Dictionary<string, object?> body) => await StatusAsync(await RecordCalAsync(c, body), HttpStatusCode.Created, "record calibration");

    public static Task<HttpResponseMessage> ApproveCalAsync(ApiClient c, Guid record, string? op = null) => OpPostAsync(c, $"{Calibration}/{record}/approve", new Dictionary<string, object?>(), op);

    public static async Task<JsonObject> CalViewAsync(ApiClient c, Guid record) => await StatusAsync(await c.GetAsync($"{Calibration}/{record}"), HttpStatusCode.OK, "GET calibration record");

    // ------------------------------------------------------------------------------------------- jobs (Q28)

    public static Type? FindJob(Func<string, bool> name)
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Inventory" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.IsClass && !x.IsAbstract && name(x.Name)
                    && x.GetMethods(BindingFlags.Public | BindingFlags.Instance).Any(m => m.Name == "RunForOrganizationAsync"));
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    public static Type CountPlanJob => FindJob(n => n is "InventoryCountPlanJob" or "InventoryCountPlanJobs") ?? throw new Xunit.Sdk.XunitException("InventoryCountPlanJob does not exist yet (K232)");

    public static Type BalanceCheckJob => FindJob(n => n is "InventoryBalanceCheckJob" or "InventoryBalanceCheckJobs") ?? throw new Xunit.Sdk.XunitException("InventoryBalanceCheckJob does not exist yet (K235)");

    public static Type DailySweepJob => FindJob(n => n.StartsWith("Inventory", StringComparison.Ordinal)
                                                     && (n.Contains("Daily", StringComparison.Ordinal) || n.Contains("Aging", StringComparison.Ordinal) || n.Contains("Sweep", StringComparison.Ordinal))
                                                     && !n.Contains("Reorder", StringComparison.Ordinal) && !n.Contains("CountPlan", StringComparison.Ordinal) && !n.Contains("BalanceCheck", StringComparison.Ordinal))
                                        ?? throw new Xunit.Sdk.XunitException("the daily inventory sweep (reservation aging, K236) does not exist yet");

    private static readonly object JobGate = new();
    private static ServiceProvider? _shiftedJobs;

    private static ServiceProvider ShiftedJobs
    {
        get
        {
            lock (JobGate)
            {
                if (_shiftedJobs is not null) return _shiftedJobs;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r5r4-jobs");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(R1bQa.Shifted);
                _shiftedJobs = services.BuildServiceProvider();
                return _shiftedJobs;
            }
        }
    }

    /// <summary>One run of <paramref name="type"/> for one organization (force when the method takes it); <paramref name="at"/> moves the shared clock for the run.</summary>
    public static async Task<object?> RunJobAsync(TestDatabase fx, Type type, Guid org, DateTimeOffset? at = null) =>
        (await RunJobsAsync(fx, type, org, at, 1))[0];

    /// <summary><paramref name="times"/> runs of <paramref name="type"/> at the same moment (two workers), under one clock shift.</summary>
    public static async Task<object?[]> RunJobsAsync(TestDatabase fx, Type type, Guid org, DateTimeOffset? at, int times)
    {
        object[] args = [org, true, CancellationToken.None];
        var method = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
        if (method is null)
        {
            method = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            args = [org, CancellationToken.None];
        }

        Assert.True(method is not null, $"{type.Name} has no RunForOrganizationAsync(Guid[, bool], CancellationToken)");
        var provider = at is null ? fx.Services : ShiftedJobs;
        R1bQa.Shifted.Shift = at is { } a ? a - DateTimeOffset.UtcNow : TimeSpan.Zero;
        try
        {
            async Task<object?> One()
            {
                await using var scope = provider.CreateAsyncScope();
                var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                var task = (Task)method!.Invoke(job, args)!;
                await task;
                return task.GetType().IsGenericType ? task.GetType().GetProperty("Result")?.GetValue(task) : null;
            }

            return await Task.WhenAll(Enumerable.Range(0, times).Select(_ => One()));
        }
        finally
        {
            R1bQa.Shifted.Shift = TimeSpan.Zero;
        }
    }

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string codeSuffix) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @c OR t.code LIKE '%.' || @c
            """, ("c", codeSuffix));

    // ------------------------------------------------------------------------------------------- imports (Q27)

    public static async Task<string[]> TemplateColumnsAsync(ApiClient c, string kind)
    {
        var all = await ListAsync(c, $"{Api}/imports/templates");
        var t = all.SingleOrDefault(x => S(x, "kind") == kind);
        Assert.True(t is not null, $"import template {kind} is installed (K233)");
        return [.. Items(t!["columns"]).Select(col => S(col, "name")!)];
    }

    private static string Q(string? v) => v is null ? string.Empty : v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;

    /// <summary>A CSV with the template header and one line per row (cells by column name; columns not given are empty).</summary>
    public static async Task<string> TemplateCsvAsync(ApiClient c, string kind, params Dictionary<string, string?>[] rows)
    {
        var cols = await TemplateColumnsAsync(c, kind);
        foreach (var r in rows)
            foreach (var k in r.Keys)
                Assert.Contains(k, cols);
        var sb = new StringBuilder().Append(string.Join(",", cols)).Append("\r\n");
        foreach (var r in rows) sb.Append(string.Join(",", cols.Select(col => Q(r.GetValueOrDefault(col))))).Append("\r\n");
        return sb.ToString();
    }

    public static Dictionary<string, string?> Cells(params (string Col, string? Value)[] cells) => cells.ToDictionary(p => p.Col, p => p.Value);

    /// <summary>Stage, dry-run and commit a file; returns the batch id and the commit answer.</summary>
    public static async Task<(Guid Batch, JsonObject Commit)> ImportOkAsync(ApiClient c, string kind, string csv)
    {
        var batch = R5Imports.Id(await R5Imports.StageAsync(c, kind, csv, kind + ".csv"));
        await R5Imports.DryRunAsync(c, batch);
        return (batch, await R5Imports.CommitAsync(c, batch));
    }

    public static async Task<JsonObject[]> ImportRowsAsync(ApiClient c, Guid batch) => [.. await R5Imports.RowsAsync(c, batch)];

    public static string MessagesOf(JsonObject row) => string.Join(" | ", Items(row["messages"]).Select(m => S(m, "text")));

    public static async Task<HttpResponseMessage> UndoImportAsync(ApiClient c, Guid batch) =>
        await c.PostAsync($"{Api}/imports/{batch}/undo", new { reason = "Loaded the wrong file (QA)", rowVersion = (int)(await R5Imports.DetailAsync(c, batch))["rowVersion"]! });

    // ------------------------------------------------------------------------------------------- exports

    public sealed record CsvAnswer(HttpStatusCode Status, string? MediaType, byte[] Bytes, string Text)
    {
        public string Header => Text.Split('\n')[0];
    }

    public static async Task<CsvAnswer> CsvAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        return new CsvAnswer(res.StatusCode, res.Content.Headers.ContentType?.MediaType, bytes, text);
    }

    public static bool HasBom(byte[] bytes) => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    public static Task<string> AuditPayloadsSinceAsync(TestDatabase fx, Guid org, string action, long seq) => AuditTextSinceAsync(fx, org, action, seq);
}
