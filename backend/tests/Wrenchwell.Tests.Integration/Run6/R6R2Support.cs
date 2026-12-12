using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2 QA helpers (KPI sets RPT-09 to RPT-12, budgets RPT-27, data quality RPT-18, compliance RPT-15, CO-R6-5). Contract:
/// Runs/Run6/work/dev_scratch/r2_contract.md (section 0 binding; the entries' numbers win). Written before R2 exists: routes are JSON over HTTP,
/// tables are SQL text, no Reporting type is referenced, so the project compiles today and the tests fail at run time (red). Synthetic data only.
/// QA decisions (each lives here once; every one is reported to the Developer):
/// R2Q1. KPI codes are the SEEDED codes of system-seed.json kpi_defaults (asset.mttr_hours, cost.by_type, inv.fill_rate ...), not the entry
///       aliases (rel_mttr, cost_by_category, inv_fill_rate ...): the R1 library is the built truth.
/// R2Q2. The entries' November 2026 is still open on 2026-11-09 and a recompute of an open period is 422 snapshot_period_open, so the month
///       fixtures run in NOVEMBER 2025: the same 721-hour America/Chicago month (DST ended 2025-11-02), the entry's clock times shifted one year,
///       the entry's values unchanged. Values are read through POST /kpis/{code}/snapshots/recompute (periodKind month, siteId given), the
///       R1 route that computes a closed period on demand; excluded counts and the MTBF failure count are read from the stored row.
/// R2Q3. Fixture work orders are COPIES of one real completed order (created through the API) with the KPI columns set (superuser, triggers
///       off: RQ7, setup only); its asset lines and first closeout round are copied likewise. Reliability and cost fixtures run at a site of
///       their own (created per organization) so no other asset or order of the organization reaches the figure.
/// R2Q4. Status events are planted with the source/work_order_id pairing of M041 (out_of_service + order, or manual/import without one).
/// </summary>
public static class R2Fix
{
    // ------------------------------------------------------------------------------------------- KPI codes (seeded, R2Q1)

    public const string DowntimeHours = "asset.downtime_hours";
    public const string Availability = "asset.availability_pct";
    public const string Mttr = "asset.mttr_hours";
    public const string Mtbf = "asset.mtbf_hours";
    public const string FailuresByMode = "asset.failures_by_mode";
    public const string BadActors = "asset.bad_actors";
    public const string CostByType = "cost.by_type";
    public const string CostPerWo = "cost.per_wo";
    public const string CostPlannedVsReactive = "cost.planned_vs_reactive";
    public const string CostPerAsset = "cost.per_asset";
    public const string CostDowntime = "cost.downtime";
    public const string BudgetVsActual = "cost.budget_vs_actual";
    public const string CostPctRav = "cost.pct_of_rav";
    public const string StockValue = "inv.stock_value";
    public const string Turns = "inv.turns";
    public const string StockoutCount = "inv.stockout_count";
    public const string FillRate = "inv.fill_rate";
    public const string PlannedPct = "wo.planned_pct";
    public const string ReactivePct = "wo.reactive_pct";
    public const string ReopenRate = "wo.reopen_rate";
    public const string FirstTime = "wo.first_time_completion";
    public const string DqOpen = "dq.open_by_kind";

    /// <summary>Change set section 6: the definition-only codes (contract 1), mapped to the seeded codes.</summary>
    public static readonly string[] Deferred =
    [
        "wo.backlog_weeks", "wo.cycle_time", "wo.response_met", "wo.request_volume", "wo.labor_utilization",
        "asset.out_of_service_hours", "pm.effectiveness", "pm.coverage_critical",
        "inv.parts_available_at_start", "inv.stock_pct_of_rav", "inv.count_accuracy", "po.cycle_time", "vendor.lead_time_performance",
    ];

    // ------------------------------------------------------------------------------------------- routes (contract 2, 3, 4)

    public const string Budgets = Base + "/budgets";
    public const string VsActual = Budgets + "/vs-actual";
    public const string DataQuality = Base + "/data-quality";
    public const string ComplianceReports = Base + "/compliance";
    public const string Calibration = "/api/v1/inventory/calibration";

    public const string BudgetSet = "reporting.budget.set";
    public const string BudgetRetired = "reporting.budget.retired";
    public const string BudgetAmountInvalid = "budget_amount_invalid";
    public const string BudgetPeriodInvalid = "budget_period_invalid";
    public const string BudgetCategoryInvalid = "budget_category_invalid";
    public const string ReportNotAvailable = "report_not_available";

    // ------------------------------------------------------------------------------------------- time (R2Q2)

    public static readonly DateOnly Nov = new(2025, 11, 1);
    public static readonly DateOnly Oct = new(2025, 10, 1);

    public static readonly TimeZoneInfo Chicago = Zone("America/Chicago", "Central Standard Time");

    public static TimeZoneInfo Zone(params string[] ids)
    {
        foreach (var id in ids)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new InvalidOperationException("No time zone for " + string.Join("/", ids));
    }

    /// <summary>The UTC instant of a Chicago wall-clock time (never an ambiguous hour in the fixtures).</summary>
    public static DateTimeOffset Chi(int y, int mo, int d, int h, int mi = 0)
    {
        var local = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Chicago.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly LocalDate(DateTimeOffset utc, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, zone).DateTime);

    public static string Hex(int n) => Guid.NewGuid().ToString("N")[..n].ToUpperInvariant();

    // ------------------------------------------------------------------------------------------- fixture context (R2Q3)

    /// <summary>One organization, the site the fixture rows live at (its own site, or Site A), a location there and the template order.</summary>
    public sealed record Fx(Ctx C, Guid Site, Guid Loc, Guid Template, Guid TemplateLine, Guid? TemplateCloseout)
    {
        public Guid Org => C.Org;
        public ApiClient Admin => C.Admin;
    }

    /// <summary>The fixture context (per key: one organization each). <paramref name="ownSite"/> adds a fresh America/Chicago site.</summary>
    public static async Task<Fx> FixtureAsync(TestDatabase fx, string key, bool ownSite = true)
    {
        var c = await CtxAsync(fx, "r2-" + key);
        var (tpl, _) = await WoQa.OrderInAsync(fx, c.X, "completed", WoQa.NewWo(c.X, title: "R2 template order (QA)", type: c.X.TypeCorrective));
        var line = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.work_order_asset WHERE work_order_id = @t ORDER BY sequence LIMIT 1", ("t", tpl)));
        var closeout = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid?>(cn, "SELECT id FROM app.work_order_closeout WHERE work_order_id = @t ORDER BY round_no LIMIT 1", ("t", tpl)));
        // the template leaves every population: cancelled orders are outside every KPI (RPT-09 rule 2) and are not exclusions
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'cancelled' WHERE org_id = @o AND id = @t", ("o", c.Org), ("t", tpl));
        Guid site = c.SiteA, loc = c.X.S.Room1;
        if (ownSite)
        {
            var h = Hex(4);
            site = await fx.CreateSiteAsync(c.Org, "R2 Plant " + h, "R2" + h);
            loc = await fx.LocationAsync(c.Org, site, "Bay " + h);
        }

        return new Fx(c, site, loc, tpl, line, closeout);
    }

    /// <summary>An asset at the fixture location (pump class), created through the API and back-dated to 2025-01-01 (it existed all of 2025).</summary>
    public static async Task<(Guid Id, string Tag)> AssetAsync(TestDatabase fx, Fx f, string name, Guid? location = null)
    {
        var tag = "R2-" + Hex(8);
        var id = await R4Assets.CreateAssetAsync(f.Admin, R4Assets.NewAsset(f.C.X.S.PumpClass, location ?? f.Loc, name, tag));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", id));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_status_event SET effective_at = TIMESTAMPTZ '2025-01-01 06:00:00+00', created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND asset_id = @a",
            ("o", f.Org), ("a", id));
        return (id, tag);
    }

    // ------------------------------------------------------------------------------------------- generic SQL setup

    private static readonly Dictionary<string, string[]> Columns = [];
    private static readonly SemaphoreSlim ColumnsGate = new(1, 1);

    private static async Task<string[]> ColumnsAsync(TestDatabase fx, string table)
    {
        await ColumnsGate.WaitAsync();
        try
        {
            if (Columns.TryGetValue(table, out var hit)) return hit;
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            var cols = (await Sql.RowsAsync(owner, """
                SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
                """, ("t", table))).Select(x => x.Trim('"')).ToArray();
            Assert.NotEmpty(cols);
            Columns[table] = cols;
            return cols;
        }
        finally
        {
            ColumnsGate.Release();
        }
    }

    /// <summary>Copies one row of app.<paramref name="table"/> with <paramref name="patch"/> applied (superuser, triggers off; RQ7).</summary>
    public static async Task CloneAsync(TestDatabase fx, string table, Guid org, Guid sourceId, JsonObject patch)
    {
        var list = string.Join(", ", await ColumnsAsync(fx, table));
        var n = await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.{table} ({list})
            SELECT {list} FROM jsonb_populate_record(NULL::app.{table}, (SELECT to_jsonb(s) FROM app.{table} s WHERE s.org_id = @o AND s.id = @s) || @p::jsonb)
            """, ("o", org), ("s", sourceId), ("p", patch.ToJsonString()));
        Assert.Equal(1, n);
    }

    /// <summary>Inserts one row of app.<paramref name="table"/> with exactly the keys of <paramref name="row"/> (defaults for the rest).</summary>
    public static async Task InsertAsync(TestDatabase fx, string table, JsonObject row)
    {
        var list = string.Join(", ", row.Select(kv => kv.Key));
        var n = await fx.SuperExecWithoutTriggersAsync($"INSERT INTO app.{table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{table}, @p::jsonb)",
            ("p", row.ToJsonString()));
        Assert.Equal(1, n);
    }

    public static JsonObject Merge(JsonObject a, JsonObject? b)
    {
        var o = Clone(a);
        if (b is not null)
            foreach (var (k, v) in b) o[k] = v?.DeepClone();
        return o;
    }

    // ------------------------------------------------------------------------------------------- work orders (R2Q3)

    /// <summary>
    /// A fixture order at the fixture site (status closed, not planned, no costs, no flags unless <paramref name="patch"/> says so) with one
    /// asset line per <paramref name="lines"/> entry (each a patch of the template line; asset_id required). When first_completed_at is set the
    /// template's first closeout round is copied with completed_at and level of the order. Returns the order id.
    /// </summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, Fx f, JsonObject? patch, params JsonObject[] lines)
    {
        var id = Guid.CreateVersion7();
        var p = Merge(new JsonObject
        {
            ["id"] = id, ["number"] = "R2-" + Hex(10), ["qr_code"] = Hex(12), ["site_id"] = f.Site, ["location_id"] = f.Loc, ["status"] = "closed",
            ["prior_status"] = null, ["closeout_level"] = "routine", ["kpi_excluded"] = false, ["imported"] = false, ["planned_work"] = false, ["broke_into_schedule"] = null,
            ["source"] = "manual", ["request_id"] = null, ["reopen_count"] = 0, ["due_date"] = null, ["estimated_hours"] = null,
            ["labor_cost"] = null, ["parts_cost"] = null, ["other_cost"] = null, ["total_cost"] = null, ["cost_frozen_at"] = null,
            ["first_completed_at"] = null, ["last_completed_at"] = null, ["first_closed_at"] = null, ["last_closed_at"] = null,
            ["created_at"] = "2025-01-02T12:00:00+00:00",
        }, patch);
        if (p["first_completed_at"] is not null && p["last_completed_at"] is null) p["last_completed_at"] = p["first_completed_at"]!.DeepClone();
        if (p["first_closed_at"] is not null && p["last_closed_at"] is null) p["last_closed_at"] = p["first_closed_at"]!.DeepClone();
        await CloneAsync(fx, "work_order", f.Org, f.Template, p);

        for (var i = 0; i < lines.Length; i++)
        {
            var line = Clone(lines[i]);
            if (line["removed_at"] is not null && line["removed_by"] is null) line["removed_by"] = f.C.AdminId; // ck_work_order_asset_removed: who and when
            await CloneAsync(fx, "work_order_asset", f.Org, f.TemplateLine, Merge(new JsonObject
            {
                ["id"] = Guid.CreateVersion7(), ["work_order_id"] = id, ["sequence"] = i + 1, ["failure_occurred_at"] = null, ["failure_time_unknown"] = false,
                ["removed_at"] = null, ["removed_by"] = null, ["removal_reason"] = null, ["observed_failure_id"] = null, ["cause_id"] = null, ["mechanism_id"] = null,
                ["outcome"] = null,
            }, line));
        }

        if (p["first_completed_at"] is not null && f.TemplateCloseout is { } co)
        {
            await CloneAsync(fx, "work_order_closeout", f.Org, co, new JsonObject
            {
                ["id"] = Guid.CreateVersion7(), ["work_order_id"] = id, ["round_no"] = 1, ["completed_at"] = p["first_completed_at"]!.DeepClone(),
                ["completed_recorded_at"] = p["first_completed_at"]!.DeepClone(), ["level"] = p["closeout_level"]!.DeepClone(), ["returned_at"] = null, ["returned_by"] = null,
                ["return_reason"] = null, ["superseded_at"] = null,
                // the KPIs read the order's frozen columns (RPT-11); the round carries no cost (ck_work_order_closeout_cost: all null)
                ["cost_frozen_at"] = null, ["labor_cost"] = null, ["parts_cost"] = null, ["other_cost"] = null, ["total_cost"] = null, ["rate_missing_count"] = null,
                ["incomplete_cost"] = false,
            });
        }

        return id;
    }

    public static JsonObject Line(Guid asset, DateTimeOffset? failure = null, bool unknown = false, Guid? cause = null, Guid? mechanism = null, DateTimeOffset? removed = null)
    {
        var l = new JsonObject { ["asset_id"] = asset, ["failure_time_unknown"] = unknown };
        if (failure is { } fa) l["failure_occurred_at"] = fa;
        if (cause is { } c) l["cause_id"] = c;
        if (mechanism is { } m) l["mechanism_id"] = m;
        if (removed is { } r)
        {
            l["removed_at"] = r;
            l["removal_reason"] = "Added to the wrong order (QA)";
        }

        return l;
    }

    /// <summary>A breakdown order completed (and closed) at <paramref name="completed"/>.</summary>
    public static Task<Guid> BreakdownAsync(TestDatabase fx, Fx f, DateTimeOffset completed, JsonObject? extra, params JsonObject[] lines) =>
        OrderAsync(fx, f, Merge(new JsonObject
        {
            ["closeout_level"] = "breakdown", ["first_completed_at"] = completed, ["first_closed_at"] = completed.AddHours(1),
        }, extra), lines);

    /// <summary>A converted work request submitted at <paramref name="submitted"/> for <paramref name="order"/> (the MTTR fallback start).</summary>
    public static async Task<Guid> RequestAsync(TestDatabase fx, Fx f, Guid order, DateTimeOffset submitted)
    {
        var id = Guid.CreateVersion7();
        await InsertAsync(fx, "work_request", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = id, ["reference_code"] = Hex(8), ["status"] = "converted", ["source"] = "staff_entered", ["site_id"] = f.Site,
            ["location_id"] = f.Loc, ["description"] = "Pump noisy (QA)", ["submitted_description"] = "Pump noisy (QA)", ["requester_kind"] = "user",
            ["requester_user_id"] = f.C.AdminId, ["converted_work_order_id"] = order, ["submitted_at"] = submitted, ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET request_id = @r, source = 'request' WHERE org_id = @o AND id = @w", ("r", id), ("o", f.Org), ("w", order));
        return id;
    }

    // ------------------------------------------------------------------------------------------- downtime intervals (R2Q4)

    /// <summary>
    /// An out-of-service interval of <paramref name="asset"/> from <paramref name="start"/> to <paramref name="end"/> (null = still out):
    /// with <paramref name="order"/> the pair is source out_of_service / work_order with the order id; else <paramref name="source"/> (manual or import).
    /// </summary>
    public static async Task IntervalAsync(TestDatabase fx, Fx f, Guid asset, DateTimeOffset start, DateTimeOffset? end, Guid? order = null, string source = "manual", Guid? location = null)
    {
        JsonObject Ev(string from, string to, DateTimeOffset at, string src) => new()
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["asset_id"] = asset, ["from_status"] = from, ["to_status"] = to, ["reason_text"] = "Seal leak (QA)",
            ["effective_at"] = at, ["location_id_at_time"] = location ?? f.Loc, ["source"] = src, ["work_order_id"] = order,
            ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId, ["created_at"] = at,
        };

        await InsertAsync(fx, "asset_status_event", Ev("in_service", "out_of_service", start, order is null ? source : "out_of_service"));
        if (end is { } e) await InsertAsync(fx, "asset_status_event", Ev("out_of_service", "in_service", e, order is null ? source : "work_order"));
    }

    // ------------------------------------------------------------------------------------------- reading a computed period (R2Q2)

    /// <summary>Computes <paramref name="code"/> for the closed period through the recompute route as <paramref name="admin"/>; returns the snapshot view.</summary>
    public static async Task<JsonObject> ComputeAsync(ApiClient admin, string code, Guid? site, DateOnly periodStart, string periodKind = "month") =>
        await Inv.StatusAsync(await RecomputeAsync(admin, code, site, periodStart, "QA fixture period (R2)", periodKind), HttpStatusCode.OK, $"compute {code} {Day(periodStart)}");

    /// <summary>The stored excluded counts (jsonb, by reason key) of a snapshot row.</summary>
    public static async Task<JsonObject> ExcludedAsync(TestDatabase fx, Guid org, JsonObject snapshot)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(excluded::text, '{}') FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(snapshot))));
        return (JsonNode.Parse(text) as JsonObject) ?? [];
    }

    public static int Count(JsonObject excluded, string key) => I(excluded, key) ?? 0;

    public static void Value(JsonObject snap, decimal? numerator, decimal? denominator, decimal value, int decimals, string what)
    {
        Assert.True(snap["value"] is not null, $"{what}: a value, no reason code: {snap.ToJsonString()}");
        if (numerator is { } n) Assert.True(N(snap, "numerator") == n, $"{what}: numerator {n}: {snap.ToJsonString()}");
        if (denominator is { } d) Assert.True(N(snap, "denominator") == d, $"{what}: denominator {d}: {snap.ToJsonString()}");
        Assert.True(Math.Round(N(snap, "value")!.Value, decimals, MidpointRounding.AwayFromZero) == value, $"{what}: value {value}: {snap.ToJsonString()}");
    }

    public static void NoFigure(JsonObject snap, string reason, string what)
    {
        Assert.True(snap["value"] is null, $"{what}: no value (never 0): {snap.ToJsonString()}");
        Assert.Equal(reason, S(snap, "reasonCode"));
    }

    public static string Money(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);
}
