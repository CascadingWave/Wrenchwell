using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2b, CO-R7-17 (Run 6 Low subset; no RS ruling), red first. AC1 and AC2 are frontend (pm-form and budgets specs); this file holds the
/// server side of AC3-AC8. Everything new is reached through HTTP, SQL or a service call so the file compiles before the fix.
/// Seams assumed (QA):
/// Q1. AC3: GET /inventory/calibration answers X-Row-Cap = CalibrationService.ScreenCap (2000) beside X-Total-Rows and X-Truncated.
/// Q2. AC4: the definitions query (app.kpi_definition WHERE retired_at IS NULL ORDER BY family, code: KpiStore.DefinitionsAsync) runs ONCE per
///     GET /api/v1/kpis; commands are counted through the EF Core DiagnosticListener (CommandExecuting) while the in-process host serves the call.
/// Q3. AC5: ds_downtime gains the boolean column no_cost_definition (no cost.downtime version in force on the start day) and rate_missing is true
///     only when a version is in force and no rate resolves; read through POST /reports/builder/run.
/// Q4. AC6: a pm.compliance breakdown stores pm_kpi_definition_version_counts ([{version, counted, excluded}]) and the month trend point names
///     "v1 n cycles"; a stored row without that key keeps the version-only text.
/// Q5. AC7: IStockService.PostAsync of a scrap leg (source work_order_part_line, a unit cost) with no paired return in the same operation throws
///     a coded 409 scrap_restore_missing and books nothing; a manual scrap (no cost) still posts.
/// Q6. AC8: the four C-16 path-token routes answer Deprecation: @&lt;unix seconds&gt; (RFC 9745 structured date) of one named constant; when a
///     public static DateTimeOffset member exists on Wrenchwell.Api.Endpoints.LinkTokenDeprecation the seconds must equal it.
/// Synthetic data only.
/// </summary>
public sealed class R2bRun6LowsTests(TestDatabase fx)
{
    private static string Key(string t) => $"r7r2b-co17-{t}";

    private static string Txt(JsonNode? n) => n?.ToJsonString() ?? string.Empty;

    // ================================================================================================ AC3 X-Row-Cap

    [Fact] // CO-R7-17-AC3: GET /inventory/calibration carries X-Row-Cap equal to CalibrationService.ScreenCap (2000) beside X-Total-Rows and X-Truncated (RED today: no such header)
    public async Task CO_R7_17_AC3_GivenCalibrationList_WhenRead_ThenXRowCapIsTheServerCap()
    {
        var w = await Inv.WoAsync(fx, Key("cal"));
        var res = await w.Admin.GetAsync("/api/v1/inventory/calibration");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.Contains("X-Total-Rows") && res.Headers.Contains("X-Truncated"), "the existing headers stay");
        Assert.True(res.Headers.TryGetValues("X-Row-Cap", out var cap), "X-Row-Cap is sent");
        var cs = typeof(Wrenchwell.Modules.Inventory.CalibrationService).GetField("ScreenCap")!.GetRawConstantValue()!.ToString();
        Assert.Equal(cs, cap!.Single());
    }

    // ================================================================================================ AC4 F10 one definitions query

    private sealed class CommandSpy : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subs = [];
        private readonly IDisposable all;
        public readonly List<string> Commands = [];
        public volatile bool On;

        public CommandSpy() => all = DiagnosticListener.AllListeners.Subscribe(this);

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name) lock (subs) subs.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (On && value.Key == RelationalEventId.CommandExecuting.Name && value.Value is CommandEventData d) lock (Commands) Commands.Add(d.Command.CommandText);
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose()
        {
            all.Dispose();
            lock (subs) foreach (var s in subs) s.Dispose();
        }
    }

    private static bool IsDefinitionsQuery(string sql)
    {
        var s = sql.Replace("\"", string.Empty, StringComparison.Ordinal);
        return Regex.IsMatch(s, @"FROM\s+app\.kpi_definition\s+AS\s+\w+", RegexOptions.IgnoreCase) && Regex.IsMatch(s, @"retired_at\s+IS\s+NULL", RegexOptions.IgnoreCase)
            && Regex.IsMatch(s, @"ORDER\s+BY\s+\w+\.family", RegexOptions.IgnoreCase);
    }

    [Fact] // CO-R7-17-AC4 (F10): GET /api/v1/kpis (a person with catalog rights) runs the definitions query once per call (RED today: twice, once inside KpiLibraryService.ListAsync and once in KpiApiReads.ListAsync)
    public async Task CO_R7_17_AC4_GivenKpiApiList_WhenCalled_ThenDefinitionsQueriedOnce()
    {
        var c = await CtxAsync(fx, Key("f10"));
        Assert.Equal(HttpStatusCode.OK, (await c.Admin.GetAsync("/api/v1/kpis")).StatusCode); // warm-up (lazy version rows)
        using var spy = new CommandSpy();
        spy.On = true;
        var res = await c.Admin.GetAsync("/api/v1/kpis");
        spy.On = false;
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        string[] hits;
        lock (spy.Commands) hits = [.. spy.Commands.Where(IsDefinitionsQuery)];
        Assert.True(spy.Commands.Count > 0, "the spy saw the call's commands (EF Core DiagnosticListener)");
        Assert.True(hits.Length == 1, $"definitions SELECTs per GET /kpis: expected 1, got {hits.Length}: {string.Join(" || ", hits)}");
    }

    // ================================================================================================ AC5 F7 rate_missing in a version gap

    private static JsonObject RowOf(JsonObject run, string tag) =>
        R3Fix.RunRows(run).Single(r => Txt(r).Contains(tag, StringComparison.Ordinal));

    private static bool? Bool(JsonObject row, string key) => row[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    [Fact] // CO-R7-17-AC5 (F7): three intervals: started on a day with NO cost.downtime version in force (rated asset), with a version but no rate, fully costed: rate_missing false / true / false (RED today: the first is true), no_cost_definition true / false / false, the third has a cost; R4_01 stays green (regression net)
    public async Task CO_R7_17_AC5_GivenVersionGapNoRateAndCosted_WhenDowntimeDatasetRead_ThenRateMissingMeansRateOnly()
    {
        var f = await FixtureAsync(fx, Key("f7"));
        var (gap, gapTag) = await AssetAsync(fx, f, "Rated pump in a version gap (R7)");
        var (norate, norateTag) = await AssetAsync(fx, f, "Unrated pump (R7)");
        var (costed, costedTag) = await AssetAsync(fx, f, "Rated pump costed (R7)");
        foreach (var a in new[] { gap, costed })
        {
            await InsertAsync(fx, "downtime_cost_rate", new JsonObject
            {
                ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["applies_to"] = "asset", ["asset_id"] = a, ["asset_class_id"] = null, ["rate_per_hour"] = 85.00m,
                ["effective_from"] = "2025-01-01", ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
            });
        }

        await IntervalAsync(fx, f, gap, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 8));
        await IntervalAsync(fx, f, norate, Chi(2025, 10, 10, 6), Chi(2025, 10, 10, 8));
        await IntervalAsync(fx, f, costed, Chi(2025, 10, 12, 6), Chi(2025, 10, 12, 8));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-01-01', effective_to = DATE '2025-10-31' WHERE org_id = @o AND id = @v",
            ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, 1))); // set-up: the only version ends before the first interval

        var old = await Inv.OkAsync(await R3Fix.BuildAsync(f.Admin, R3Fix.Spec("ds_downtime", ["asset", "started_at", "downtime_cost", "rate_missing", "cost_definition_version"])), "builder run (existing columns)");
        Assert.True(Bool(RowOf(old, gapTag), "rate_missing") == false, "no costing version in force: the RATE is not what is missing (F7): " + Txt(RowOf(old, gapTag)));
        Assert.True(Bool(RowOf(old, norateTag), "rate_missing") == true, "a version but no rate: rate_missing: " + Txt(RowOf(old, norateTag)));
        Assert.True(Bool(RowOf(old, costedTag), "rate_missing") == false, "costed: " + Txt(RowOf(old, costedTag)));
        Assert.True(RowOf(old, costedTag)["downtime_cost"] is not null, "the costed interval has a cost");

        var run = await Inv.OkAsync(await R3Fix.BuildAsync(f.Admin, R3Fix.Spec("ds_downtime", ["asset", "rate_missing", "no_cost_definition"])), "builder run with no_cost_definition");
        Assert.True(Bool(RowOf(run, gapTag), "no_cost_definition") == true, "no costing version in force on the start day: " + Txt(RowOf(run, gapTag)));
        Assert.True(Bool(RowOf(run, norateTag), "no_cost_definition") == false, Txt(RowOf(run, norateTag)));
        Assert.True(Bool(RowOf(run, costedTag), "no_cost_definition") == false, Txt(RowOf(run, costedTag)));
    }

    // ================================================================================================ AC6 L-A2 trend counts

    private async Task<(Guid Schedule, Guid Instance)> PmAsync(Fx f)
    {
        var (asset, _) = await AssetAsync(fx, f, "PM pump (R7 L-A2)");
        var schedule = Guid.CreateVersion7();
        var instance = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, 'Monthly pump service (QA R7)', 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", f.Org), ("id", schedule), ("num", "PM-" + Hex(8)), ("type", f.C.X.TypeRoutinePm), ("prio", f.C.X.PrioRoutine), ("a", f.C.AdminId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
            VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
            """, ("o", f.Org), ("id", instance), ("p", schedule), ("asset", asset), ("site", f.Site), ("a", f.C.AdminId));
        return (schedule, instance);
    }

    private async Task CycleAsync(Fx f, (Guid Schedule, Guid Instance) pm, DateOnly due, string outcome, int pmKpiVersion)
    {
        var done = outcome == "completed";
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, completed_at, completed_local_date, outcome,
                                      regulated, grace_days_applied, late_days, kpi_definition_version, site_tz_id, created_by, updated_by)
            VALUES (@o, @id, @i, @p, @key, 'calendar', @due, @cat, @cd, @out, false, 1, @late, @ver, 'America/Chicago', @a, @a)
            """, ("o", f.Org), ("id", Guid.CreateVersion7()), ("i", pm.Instance), ("p", pm.Schedule), ("key", "r7-" + Hex(10)), ("due", due),
            ("cat", done ? (object)Chi(due.Year, due.Month, due.Day, 12) : null), ("cd", done ? (object)due : null), ("out", outcome),
            ("late", done ? (object)0 : null), ("ver", pmKpiVersion), ("a", f.C.AdminId));
    }

    [Fact] // CO-R7-17-AC6 (L-A2): October: v1 3 completed, v2 (excludes skipped, from 2025-10-15) 2 completed and 1 skipped: the month trend point names "v1 3 cycles" and "v2 2 cycles, 1 excluded" (RED today: "v1, v2"), the value is unchanged (5 of 5); September's stored row stripped of the counts key (an older row) still reads the version-only text
    public async Task CO_R7_17_AC6_GivenTwoVersionPeriod_WhenTrendRead_ThenPointNamesCountsAndOldRowKeepsVersionText()
    {
        var f = await FixtureAsync(fx, Key("la2"));
        var pm = await PmAsync(f);
        await Inv.OkAsync(await f.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions (creates version 1)");
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                               count_consolidated, effective_from, formula_text, reason, created_by, updated_by)
            SELECT org_id, uuidv7(), 2, grace_days_regulated, grace_days_nonregulated, 'excluded', 'excluded', count_suspended, count_consolidated,
                   DATE '2025-10-15', 'Version 2 (QA R7): skipped and cancelled cycles excluded.', 'Scheduling review (QA R7)', created_by, updated_by
            FROM app.pm_kpi_definition WHERE org_id = @o AND version = 1
            """, ("o", f.Org)));
        var sep = Oct.AddMonths(-1);
        await CycleAsync(f, pm, sep.AddDays(4), "completed", 1);
        for (var i = 0; i < 3; i++) await CycleAsync(f, pm, Oct.AddDays(3 + i), "completed", 1);
        for (var i = 0; i < 2; i++) await CycleAsync(f, pm, Oct.AddDays(20 + i), "completed", 2);
        await CycleAsync(f, pm, Oct.AddDays(23), "skipped", 2);

        var september = await ComputeAsync(f.Admin, PmCompliance, f.Site, sep);
        var october = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);
        Value(october, 5m, 5m, 100.0m, 1, "five on time of five counted (the skipped v2 cycle excluded)");
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_snapshot SET breakdown = breakdown - 'pm_kpi_definition_version_counts' WHERE id = @id",
            ("id", Inv.Id(september)))); // set-up: September stands for a row written before the change (no counts key)

        var trend = await TrendOkAsync(f.Admin, PmCompliance, f.Site, "month", 24);
        var point = Point(trend, Oct);
        Assert.True(point is not null, "the October point: " + Txt(trend));
        var shown = Txt(point);
        Assert.True(Regex.IsMatch(shown, @"\bv1\D{0,3}3 cycles\b"), "the trend point names v1 with 3 cycles (L-A2): " + shown);
        Assert.True(Regex.IsMatch(shown, @"\bv2\D{0,3}2 cycles, 1 excluded\b"), "and v2 with 2 cycles, 1 excluded: " + shown);
        Assert.Equal(100.0m, Math.Round((decimal)point!["value"]!, 1));
        var old = Txt(Point(trend, sep));
        Assert.True(Regex.IsMatch(old, @"\bv1\b") && !Regex.IsMatch(old, @"\bv1\D{0,3}\d+ cycle"), "an older row keeps the version-only text: " + old);
    }

    // ================================================================================================ AC7 R4-7 orphan scrap leg

    [Fact] // CO-R7-17-AC7 (R4-7): a scrap leg for a work order part line with a unit cost and NO paired return in the operation answers 409 scrap_restore_missing and books nothing (RED today: it books at the given cost and silently skips the restore); a manual scrap (no cost) still posts; the paired case stays pinned by Run5 RF2ReviewFixTests D1 (regression net)
    public async Task CO_R7_17_AC7_GivenOrphanCostedScrapLeg_WhenPosted_Then409ScrapRestoreMissingAndNothingBooked()
    {
        var w = await Inv.WoAsync(fx, Key("r47"));
        var (part, room, main) = await Inv.StockedAsync(fx, w.I, w.I.SiteA, 5m, cost: 10m);
        var wo = await Inv.OrderAsync(fx, w);
        var line = await Inv.CatalogueLineAsync(w.Admin, wo, part, 1m, room);
        var averageBefore = await Inv.AverageCostAsync(fx, w.Org, part);
        var onHandBefore = await Inv.OnHandAsync(fx, w.Org, part, main);

        var thrown = await Record.ExceptionAsync(() => fx.RunAsync(w.Org, sp => sp.GetRequiredService<IStockService>().PostAsync(
            new StockPost(LedgerKinds.Scrap, part, main, 1m, w.I.Each, LedgerSources.WorkOrderPartLine, line, 15m, ReasonText: "Orphan scrap leg (QA R7)", WorkOrderId: wo),
            "r7-orphan-" + Guid.NewGuid().ToString("N"))));

        Assert.True(thrown is DomainException { Status: 409, Code: "scrap_restore_missing" }, "an orphan costed scrap leg is refused 409 scrap_restore_missing: " + (thrown?.ToString() ?? "it was booked"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND kind = 'scrap'", ("p", part)));
        Assert.Equal(onHandBefore, await Inv.OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(averageBefore, await Inv.AverageCostAsync(fx, w.Org, part));
    }

    [Fact] // CO-R7-17-AC7 sibling: a manual scrap (source manual, no cost) through the same service still posts (one scrap row, on hand down by one)
    public async Task CO_R7_17_AC7_GivenManualScrap_WhenPosted_ThenBooked()
    {
        var w = await Inv.WoAsync(fx, Key("r47-manual"));
        var (part, _, main) = await Inv.StockedAsync(fx, w.I, w.I.SiteA, 5m, cost: 10m);

        await fx.RunAsync(w.Org, sp => sp.GetRequiredService<IStockService>().PostAsync(
            new StockPost(LedgerKinds.Scrap, part, main, 1m, w.I.Each, LedgerSources.Manual, ReasonText: "Damaged in the storeroom (QA R7)"), "r7-manual-" + Guid.NewGuid().ToString("N")));

        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND kind = 'scrap'", ("p", part)));
        Assert.Equal(4m, await Inv.OnHandAsync(fx, w.Org, part, main));
    }

    // ================================================================================================ AC8 Deprecation header value

    private static long? NamedInstantSeconds()
    {
        var t = typeof(Wrenchwell.Api.Endpoints.LinkTokenDeprecation);
        const System.Reflection.BindingFlags S = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var v = t.GetFields(S).Where(x => x.FieldType == typeof(DateTimeOffset)).Select(x => (DateTimeOffset?)x.GetValue(null))
            .Concat(t.GetProperties(S).Where(x => x.PropertyType == typeof(DateTimeOffset)).Select(x => (DateTimeOffset?)x.GetValue(null))).FirstOrDefault();
        return v?.ToUnixTimeSeconds();
    }

    [Fact] // CO-R7-17-AC8: the four C-16 path-token routes (GET and POST /auth/invitations/{token}, GET and POST /auth/password-reset/{token}, POST /operator/auth/setup/{token}) answer Deprecation: @<unix seconds> of the one named constant (RED today: "true"); the fragment-token route POST /auth/invitations/peek carries no Deprecation header
    public async Task CO_R7_17_AC8_GivenPathTokenRoutes_WhenCalled_ThenDeprecationIsStructuredDate()
    {
        var anon = new ApiClient(fx.Api);
        var calls = new (string What, Func<Task<HttpResponseMessage>> Call)[]
        {
            ("GET /auth/invitations/{token}", () => anon.GetAsync("/api/v1/auth/invitations/not-a-token")),
            ("POST /auth/invitations/{token}", () => anon.PostAsync("/api/v1/auth/invitations/not-a-token", new { password = fx.Password })),
            ("GET /auth/password-reset/{token}", () => anon.GetAsync("/api/v1/auth/password-reset/not-a-token")),
            ("POST /auth/password-reset/{token}", () => anon.PostAsync("/api/v1/auth/password-reset/not-a-token", new { password = fx.Password })),
            ("POST /operator/auth/setup/{token}", () => anon.PostAsync("/api/v1/operator/auth/setup/not-a-token", new { password = Ops.NewPassword() })),
        };
        var named = NamedInstantSeconds();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (what, call) in calls)
        {
            using var res = await call();
            Assert.True(res.Headers.TryGetValues("Deprecation", out var values), $"{what}: a Deprecation header ({(int)res.StatusCode})");
            var value = values!.Single().Trim();
            Assert.Matches(@"^@\d{9,11}$", value);
            if (named is { } n) Assert.Equal("@" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), value);
            seen.Add(value);
        }

        Assert.Single(seen); // one named constant for every route
        using var peek = await anon.PostAsync("/api/v1/auth/invitations/peek", new { token = "not-a-token" });
        Assert.False(peek.Headers.Contains("Deprecation"), "the fragment-token route carries no Deprecation header");
    }
}
