using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// What a formula builder may need beyond the parameters: the saved PM KPI definition text for pm.compliance (C-12); <see cref="HideCost"/>
/// builds the text for a reader without the cost right (a cost parameter's value never appears in it).
/// </summary>
public sealed record KpiTextContext(string? PmFormulaText, bool HideCost = false);

/// <summary>
/// One KPI code of the registry (RPT-08, Reporting spec 4.2): its declared parameter schema, the builder of its formula text, inclusion rules
/// and time basis FROM THE PARAMETERS (the PmKpi.FormulaText pattern: the displayed definition is built by the same code that computes, so a
/// figure can never be computed differently from its definition, a Tier 1 class), its data sources (area and verb, all required) and whether
/// a calculator exists this round.
/// </summary>
public sealed record KpiFormula(string Code, IReadOnlyList<KpiParam> Params, Func<KpiParameters, KpiTextContext, KpiTextView> Build, IReadOnlyList<ReportSource> Sources,
    Func<JsonObject, (string Field, string Message)?>? CrossCheck = null)
{
    public ReportSource Source => Sources[0];
}

/// <summary>
/// The compute registry (contract section 5): ALL 51 platform KPI codes (R2, K302: inv.scrap_cost) (digest R2.2 to R2.6) with a formula; calculators exist in R1 for
/// wo.backlog_open and wo.overdue_count only, the rest arrive with RPT-09 to RPT-12 (a KPI without one reads "Definition only, not yet
/// computed", never a zero). Deterministic: the same parameters always build the same text. No threshold literal: every number in a text
/// comes from the parameters.
/// </summary>
[RuleGoverned]
public static class KpiComputeRegistry
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------------------------------------ sources (contract 3, RPT-05 section 2)

    private static readonly ReportSource WorkOrders = new(Areas.WorkOrders, Actions.View);
    private static readonly ReportSource Requests = new(Areas.Requests, Actions.View);
    private static readonly ReportSource Assets = new(Areas.Assets, Actions.View);
    private static readonly ReportSource Scheduling = new(Areas.Scheduling, Actions.View);
    private static readonly ReportSource Clocks = new(Areas.Clocks, Actions.View);
    private static readonly ReportSource Inventory = new(Areas.Inventory, Actions.View);
    private static readonly ReportSource Purchasing = new(Areas.Purchasing, Actions.View);
    private static readonly ReportSource DataQuality = new(Areas.DataQuality, Actions.View);
    private static readonly ReportSource Qualifications = new(Areas.Qualifications, Actions.View);

    // ------------------------------------------------------------------------------------------------ parameter declarations

    private static readonly KpiParam IncludeImported = new("include_imported", KpiParamKind.Bool);

    private static KpiParam Days(string name, string maxRule) => new(name, KpiParamKind.Int, 1, null, maxRule);

    private static readonly string[] WorkOrderSources = ["request", "manual", "template", "failed_step", "pm", "follow_up", "import", "calibration"];

    // ------------------------------------------------------------------------------------------------ text pieces

    private const string VersionRule = " A period uses the definition version in force on its last day.";

    private const string PointInTime =
        "Counted at the end of each closed period in the site time zone (a site-local day, a week from Monday to Sunday, or a month); an organization-wide figure is the sum of the site-local periods." +
        VersionRule;

    private static string Flow(string what) =>
        $"{what} within each closed period in the site time zone (a site-local day, a week from Monday to Sunday, or a month); an organization-wide figure adds up the site-local parts." +
        VersionRule;

    /// <summary>K302 / CO-R6-1: how scrap rows are valued, named in every cost and inventory definition that touches scrap.</summary>
    private const string ScrapRule =
        "Scrap rows are valued at their booked unit cost (a work-order scrap at the issued cost since the CO-R6-1 fix); scrap rows booked before that fix may be valued at the " +
        "average cost and are counted as booked before the fix, never restated.";

    /// <summary>K307: how wo.schedule_compliance counts an outcome (its OWN parameters; absent = the D7 default, excluded and counted).</summary>
    private static KpiParam CycleCount(string name) => new(name, KpiParamKind.Choice, Nullable: true, Choices: ["excluded", "not_completed"]);

    private static string CycleRule(KpiParameters p, string name) =>
        (p.TextOrNull(name) ?? "excluded") == "excluded" ? "excluded and counted" : "counted as not completed";

    private const string OpenStatuses = "pending approval, approved, planned, scheduled, in progress or on hold";

    private static string Imported(KpiParameters p, string extra = "") =>
        (p.Bool(IncludeImported.Name)
            ? "Imported work orders are included (include_imported is on). Work orders marked excluded from KPIs are left out and counted."
            : "Imported work orders and work orders marked excluded from KPIs are left out and counted (for example \"12 imported orders excluded\").") +
        (extra.Length == 0 ? string.Empty : " " + extra);

    private static string N(int n) => n.ToString(Inv);

    private static string List(IReadOnlyList<int> values) => string.Join(", ", values.Select(N));

    private static string Words(IReadOnlyList<string> values) => values.Count == 0 ? "none" : string.Join(", ", values);

    private static string Usd(decimal? d) => d is { } v ? v.ToString("0.00", Inv) + " USD" : "not set";

    /// <summary>Run 12 R3b (F743): the cmp.clock_breaches parameter naming the clock subjects a version counts, and its values.</summary>
    public const string ClockSubjectsParam = "clock_subjects";
    public const string ClockSubjectWorkOrder = "work_order";
    public const string ClockSubjectReviewTask = "review_task";
    private static readonly string[] ClockSubjectChoices = [ClockSubjectWorkOrder, ClockSubjectReviewTask];

    private static KpiTextView T(string formula, string inclusion, string timeBasis) => new(formula, inclusion, timeBasis);

    private static KpiFormula F(string code, KpiParam[] ps, Func<KpiParameters, KpiTextContext, KpiTextView> build, params ReportSource[] sources) => new(code, ps, build, sources);

    // ------------------------------------------------------------------------------------------------ the 50 codes

    private static readonly KpiFormula[] All =
    [
        // ---- work (RPT-09, R 12.1)
        F("wo.backlog_open", [new("age_buckets_days", KpiParamKind.IntList, 1, null, KpiBounds.WindowDaysMax), IncludeImported], (p, _) => T(
            $"Open backlog = the number of work orders whose status at the end of the period is {OpenStatuses}. Drafts and completed, closed, cancelled or declined orders are not open. " +
            $"Ages are grouped by the bucket limits {List(p.Ints("age_buckets_days"))} days for the breakdown.",
            Imported(p, "Draft orders are never counted."), PointInTime), WorkOrders),
        F("wo.backlog_weeks", [Days("trailing_weeks", KpiBounds.WeeksMax), IncludeImported], (p, _) => T(
            "Ready backlog in weeks = estimated hours of work orders that are approved, planned or scheduled at the end of the period / the mean weekly hours of work orders completed " +
            $"in the trailing {N(p.Int("trailing_weeks"))} week(s).",
            Imported(p, "Orders without an estimate are left out and counted as not available."), PointInTime), WorkOrders),
        F("wo.aging", [IncludeImported], (p, _) => T(
            $"Average age of open work orders in days = the sum of the ages of orders open ({OpenStatuses}) at the end of the period / the number of those orders, by priority.",
            Imported(p, "Draft orders are never counted."), PointInTime), WorkOrders),
        F("wo.overdue_count", [new("grace_days", KpiParamKind.Int, 0, null, KpiBounds.GraceDaysMax), new("overdue_basis", KpiParamKind.Choice, Choices: ["due_date"]), IncludeImported],
            (p, _) => T(
                $"Overdue = open work orders ({OpenStatuses}) whose due date plus {N(p.Int("grace_days"))} grace day(s) is earlier than the date in the site time zone. " +
                "Basis: the due date of the order. Completed, closed, cancelled and declined orders are never overdue.",
                Imported(p, "Open orders without a due date are left out and counted as no due date."), PointInTime), WorkOrders),
        F("wo.cycle_time", [new("clock", KpiParamKind.Choice, Choices: ["calendar", "working"]), IncludeImported], (p, _) => T(
            $"Cycle time in hours = the sum of (completed at - requested at) / the number of work orders completed, by priority, measured in {p.Text("clock")} hours.",
            Imported(p), Flow("Work orders completed")), WorkOrders),
        F("wo.response_met", [IncludeImported], (p, _) => T(
            "Response met = work orders whose response was met no later than the response deadline / work orders with a response clock, as a percentage, by priority.",
            Imported(p, "Orders without a response clock are left out."), Flow("Response deadlines falling")), WorkOrders, Clocks),
        F("wo.schedule_compliance", [new("basis", KpiParamKind.Choice, Choices: ["count", "hours"]), IncludeImported, CycleCount(KpiCodes.CountCancelled),
            CycleCount(KpiCodes.CountConsolidated), CycleCount(KpiCodes.CountSkipped), CycleCount(KpiCodes.CountSuspended)], (p, _) => T(
            (p.Text("basis") == "hours"
                ? "Schedule compliance (hours basis) = the estimated hours of the PM cycles due in the period completed on time / the estimated hours of the PM cycles due, as a percentage. "
                : "Schedule compliance (count basis) = PM cycles due in the period completed on time / PM cycles due in the period, as a percentage. ") +
            "On time = late days not above the grace frozen on the cycle; a missed cycle counts as not on time; an open cycle is pending and counted. " +
            $"Cancelled cycles: {CycleRule(p, KpiCodes.CountCancelled)}; consolidated cycles: {CycleRule(p, KpiCodes.CountConsolidated)}; " +
            $"skipped cycles: {CycleRule(p, KpiCodes.CountSkipped)}; suspended cycles: {CycleRule(p, KpiCodes.CountSuspended)}.",
            Imported(p, p.Text("basis") == "hours" ? "Cycles whose order has no estimated hours are left out of the hours basis and counted." : string.Empty),
            Flow("PM cycles due")), WorkOrders),
        F("pm.compliance", [new("pm_kpi_definition_version", KpiParamKind.Int, 1, null, KpiBounds.CountMax), new("floating_label", KpiParamKind.Choice, Choices: ["fixed", "floating"])],
            (p, ctx) => T(
                ctx.PmFormulaText ?? $"PM compliance follows the PM KPI definition version {N(p.Int("pm_kpi_definition_version"))} of this organization.",
                $"Each cycle counts under the PM KPI definition version it was scheduled under (version {N(p.Int("pm_kpi_definition_version"))} when this definition version was written), " +
                "which decides how its skipped, suspended, cancelled and consolidated cycles count; a period names every version it applied with its cycle count; " +
                $"grace days and counting rules are edited on the PM KPI definition, not here. Label: {p.Text("floating_label")} schedules.",
                Flow("PM cycles due")), Scheduling),
        F("wo.planned_pct", [IncludeImported], (p, _) => T(
            "Planned work = work orders first completed with the planned work flag that did not break into the schedule / work orders first completed, as a percentage; " +
            "the planned orders generated from PM are shown as a sub-line.", Imported(p), Flow("Work orders first completed")), WorkOrders),
        F("wo.reactive_pct", [IncludeImported], (p, _) => T(
            "Reactive work = work orders first completed that are not planned (no planned work flag, or planned but broke into the schedule) / work orders first completed, " +
            "as a percentage.", Imported(p), Flow("Work orders first completed")), WorkOrders),
        F("wo.proactive_pct", [new("sources", KpiParamKind.TextList, Choices: WorkOrderSources), IncludeImported], (p, _) => T(
            $"Proactive work = work orders completed whose source is one of ({Words(p.Texts("sources"))}) or that carry the planned work flag / work orders completed, as a percentage.",
            Imported(p), Flow("Work orders completed")), WorkOrders),
        F("wo.reopen_rate", [IncludeImported], (p, _) => T(
            "Reopen rate = work orders first closed in the period that were reopened at least once / work orders first closed in the period, as a percentage. " +
            "The figure can change after the period ends when an order is reopened later.", Imported(p), Flow("Work orders first closed")), WorkOrders),
        F("wo.first_time_completion", [Days("window_days", KpiBounds.WindowDaysMax), IncludeImported], (p, _) => T(
            "First-time completion = work orders first closed in the period that were never reopened and had no closeout round returned / work orders first closed in the period, " +
            $"as a percentage. The figure can change after the period ends when an order is reopened later (the card looks back {N(p.Int("window_days"))} day(s)).",
            Imported(p), Flow("Work orders first closed")), WorkOrders),
        F("wo.request_volume", [], (_, _) => T(
            "Request volume = the number of work requests submitted, by site and category.", "Requests marked as spam are left out and counted.", Flow("Requests submitted")), Requests),
        F("wo.request_approval_time", [], (_, _) => T(
            "Request approval time in hours = the sum of (approved at - submitted at) / the number of requests approved.", "Requests not approved are left out.",
            Flow("Requests approved")), Requests),
        F("wo.decline_reasons", [], (_, _) => T(
            "Declined requests by reason = the number of requests declined, grouped by the decline reason.", "Requests marked as spam are left out and counted.",
            Flow("Requests declined")), Requests),
        F("wo.labor_utilization", [IncludeImported], (p, _) => T(
            "Labor utilization = hours booked on work order time entries / available hours of the people, as a percentage.",
            Imported(p, "People with no availability recorded are left out and counted."), Flow("Hours booked")), WorkOrders),

        // ---- asset and reliability (RPT-10, R 12.2)
        F("asset.downtime_hours", [new("include_planned", KpiParamKind.Bool), IncludeImported], (p, _) => T(
            "Downtime hours = the sum of the hours each downtime interval (manual, out of service or imported) overlaps the period, by site, asset and class.",
            (p.Bool("include_planned") ? "Planned downtime is included. " : "Planned downtime is left out and counted. ") +
            (p.Bool(IncludeImported.Name) ? "Imported intervals are included." : "Imported intervals are left out and counted."),
            Flow("Downtime overlapping")), Assets),
        F("asset.availability_pct", [new("scheduled_basis", KpiParamKind.Choice, Choices: ["calendar_24x7"])], (p, _) => T(
            $"Availability = (scheduled hours - downtime hours) / scheduled hours, as a percentage, with scheduled hours on the {p.Text("scheduled_basis")} basis.",
            "Assets not in service are left out.", Flow("Hours")), Assets),
        F("asset.mttr_hours", [IncludeImported], (p, _) => T(
            "Mean time to repair in hours = the sum of (closeout completed at - failure occurred at, or the request received time when no failure time is known) / the number of breakdown orders.",
            Imported(p, "Orders with an unknown failure time are left out and counted as failure_time_unknown."), Flow("Breakdown orders completed")), WorkOrders, Assets),
        F("asset.mtbf_hours", [new("min_failures", KpiParamKind.Int, 1, null, KpiBounds.CountMax)], (p, _) => T(
            "Mean time between failures in hours = operating hours (calendar hours in service - downtime hours) / the number of breakdowns, by asset and class; " +
            $"fewer than {N(p.Int("min_failures"))} failure(s) reads \"Not enough failures\".",
            "Planned downtime is left out of the downtime and counted.", Flow("Operating hours and breakdowns")), Assets, WorkOrders),
        F("asset.failures_by_mode", [IncludeImported], (p, _) => T(
            "Failures by mode = the number of breakdown orders, grouped by failure code (mode and cause).", Imported(p, "Orders with no failure code read \"No code\"."),
            Flow("Breakdown orders completed")), WorkOrders, Assets),
        F("asset.bad_actors", [Days("top_n", KpiBounds.TopNMax), new("rank_by", KpiParamKind.Choice, Choices: ["downtime", "failures", "cost"]), Days("window_days", KpiBounds.WindowDaysMax)],
            (p, _) => T(
                $"Bad actors = the top {N(p.Int("top_n"))} asset(s) ranked by {p.Text("rank_by")} over the trailing {N(p.Int("window_days"))} day(s). A live list, never snapshotted.",
                p.Text("rank_by") == "cost" ? "Ranking by cost needs the cost right at every site in scope." : "Planned downtime and imported records are left out and counted.",
                "Live, over the trailing window ending today in the site time zone."), Assets, WorkOrders),
        F("asset.out_of_service_hours", [], (_, _) => T(
            "Out-of-service hours = the sum of hours from each out-of-service start to its return to service, by site and asset.",
            "Episodes still open at the period end run to the period end and are flagged ongoing.", Flow("Out-of-service episodes overlapping")), Assets),
        F("pm.effectiveness", [Days("window_days", KpiBounds.WindowDaysMax)], (p, _) => T(
            $"PM effectiveness = PM completions with no breakdown of the same asset within {N(p.Int("window_days"))} day(s) / PM completions, as a percentage.",
            "Completions still inside the window are pending and counted.", Flow("PM completions")), Scheduling, WorkOrders),
        F("pm.coverage_critical", [new("critical_ranks", KpiParamKind.IntList, 1, null, KpiBounds.CountMax)], (p, _) => T(
            $"Critical PM coverage = critical assets (criticality rank {List(p.Ints("critical_ranks"))} on their scale, or flagged safety critical) with an active PM / critical assets, as a percentage.",
            "Retired assets are left out.", PointInTime), Scheduling, Assets),

        // ---- cost (RPT-11, R 12.3; every cost KPI needs the cost right)
        F("cost.by_type", [IncludeImported], (p, _) => T(
            "Cost by type = the sum of the frozen labor, parts and other (external and other) cost of work orders closed, in USD.",
            Imported(p, "Parts cost before the cutover is not available and counted as pre_cutover; orders with incomplete cost are counted. Scrap is its own figure " +
                        "(inv.scrap_cost): " + ScrapRule), Flow("Work orders closed")), WorkOrders),
        F("cost.per_wo", [IncludeImported], (p, _) => T(
            "Cost per work order = the total frozen cost of work orders closed / the number of those orders, in USD, by site and type.",
            Imported(p, "Parts cost before the cutover is not available and counted as pre_cutover."), Flow("Work orders closed")), WorkOrders),
        F("cost.planned_vs_reactive", [IncludeImported], (p, _) => T(
            "Planned cost share = the frozen total cost of planned work orders (planned work flag, did not break into the schedule) / the frozen total cost of all work orders " +
            "closed, as a percentage; the reactive cost is the rest.",
            Imported(p, "Parts cost before the cutover is not available and counted as pre_cutover."), Flow("Work orders closed")), WorkOrders),
        F("cost.per_asset", [Days("window_months", KpiBounds.MonthsMax)], (p, _) => T(
            $"Cost per asset = the sum of the frozen cost of work orders on the asset over the trailing {N(p.Int("window_months"))} month(s), in USD, by asset, class and site.",
            "Parts cost before the cutover is not available and counted, never zero.", Flow("Work orders closed")), WorkOrders, Assets),
        F("cost.downtime", [new("rate_source", KpiParamKind.Choice, Choices: ["asset_rate", "flat"]), new("flat_usd_per_hour", KpiParamKind.Decimal, 0, null, KpiBounds.UsdPerHourMax, Nullable: true, Cost: true)],
            (p, x) => T(
                p.Text("rate_source") == "flat"
                    ? x.HideCost
                        ? "Downtime cost = downtime hours x a flat rate per hour (the rate is shown only with the cost permission), in USD, by site and asset."
                        : $"Downtime cost = downtime hours x a flat rate of {Usd(p.Decimal("flat_usd_per_hour"))} per hour, in USD, by site and asset."
                    : "Downtime cost = downtime hours x the asset's downtime cost rate in force at the time (effective-dated rates), in USD, by site and asset.",
                p.Text("rate_source") == "flat" ? "Planned downtime is left out and counted." : "Downtime with no rate in force is not set up and counted; planned downtime is left out and counted.",
                Flow("Downtime overlapping")), WorkOrders, Assets) with
        {
            CrossCheck = o => o["rate_source"]?.GetValue<string>() == "flat" && o["flat_usd_per_hour"] is null
                ? ("flat_usd_per_hour", "Enter the flat rate in USD per hour when the rate source is flat.")
                : null,
        },
        F("cost.budget_vs_actual", [], (_, _) => T(
            "Budget against actual = the actual frozen cost of the site and month / the budget of the site and month, as a percentage, by category.",
            "A site and month with no budget is not set up.", Flow("Work orders closed")), WorkOrders),
        F("cost.pct_of_rav", [Days("window_months", KpiBounds.MonthsMax)], (p, _) => T(
            $"Maintenance cost as a percentage of replacement value = the frozen cost over the trailing {N(p.Int("window_months"))} month(s) / the replacement value of assets in service.",
            "Assets with no replacement value are left out and counted.", Flow("Work orders closed")), WorkOrders, Assets),

        // ---- inventory and purchasing (RPT-12, R 12.4)
        F("inv.stock_value", [], (_, _) => T(
            "Stock value = the sum of on-hand quantity x the valuation unit cost, in USD, by site and storeroom. The valuation unit cost is the average unit cost under the average method, and under FIFO for a part with no open cost layer; otherwise under FIFO it is the priced value of the open cost layers divided by their whole open quantity (an unpriced layer counts with no value). Limit: on-hand quantity not covered by open layers is valued at that same unit cost.", "Parts with no cost (no average, or FIFO open layers that are all unpriced) are left out and counted.", PointInTime), Inventory),
        F("inv.turns", [new("annualise", KpiParamKind.Bool)], (p, _) => T(
            "Inventory turns = net issue cost (issues minus restock returns, at their booked unit cost)" + (p.Bool("annualise") ? ", annualised by the days of the period," : string.Empty) +
            " / the average of the stored opening and closing stock value snapshots.",
            "Without a stored opening or closing stock value snapshot the figure is not available. Scrap, transfers, adjustments and opening balances are not issues; " +
            ScrapRule, Flow("Issues")), Inventory),
        F("inv.stockout_count", [], (_, _) => T(
            "Stockouts = the number of issue requests that found zero available stock (reservation based).", "Direct purchase lines are left out.", Flow("Issue requests")), Inventory),
        F("inv.stockout_rate", [], (_, _) => T(
            "Stockout rate = stockout events / issue requests, as a percentage (reservation based).", "Direct purchase lines are left out.", Flow("Issue requests")), Inventory),
        F("inv.fill_rate", [], (_, _) => T(
            "Fill rate = issue lines fully satisfied from stock / issue lines, as a percentage (reservation based, using the back-order quantity).",
            "Direct purchase lines are left out and counted.", Flow("Issue lines")), Inventory),
        F("inv.parts_available_at_start", [], (_, _) => T(
            "Parts available at start = work orders whose reserved parts were available when work started / work orders with parts, as a percentage.",
            "Orders without parts are left out.", Flow("Work orders started")), Inventory, WorkOrders),
        F("inv.stock_pct_of_rav", [], (_, _) => T(
            "Stock as a percentage of replacement value = the stock value / the replacement value of assets in service.", "Assets with no replacement value are left out and counted.",
            PointInTime), Inventory, Assets),
        F(KpiCodes.ScrapCost, [], (_, _) => T(
            "Scrap cost = the sum of the scrapped quantity x the unit cost booked on each scrap ledger row, in USD, by site and part.",
            "Rows of a work order excluded from KPIs or imported are left out and counted; a row without a unit cost is not available and counted, never zero. " + ScrapRule,
            Flow("Scrap rows recorded")), Inventory),
        F("inv.slow_movers", [new("no_issue_days", KpiParamKind.Int, 1, KpiBounds.SlowMoverDaysMin, KpiBounds.SlowMoverDaysMax)], (p, _) => T(
            $"Slow movers = the number of parts on hand with no issue in the last {N(p.Int("no_issue_days"))} day(s); their value is shown only with the cost right.",
            $"Parts created within the last {N(p.Int("no_issue_days"))} day(s) are left out.", PointInTime), Inventory),
        F("inv.count_accuracy", [], (_, _) => T(
            "Count accuracy = count lines within tolerance / count lines, as a percentage.", "A recounted line is counted once.", Flow("Count lines posted")), Inventory),
        F("po.cycle_time", [], (_, _) => T(
            "Purchase order cycle time in days = the sum of (closed at - created at) / the number of purchase orders closed.", "Cancelled orders are left out and counted.",
            Flow("Purchase orders closed")), Purchasing),
        F("vendor.lead_time_performance", [new("grace_days", KpiParamKind.Int, 0, null, KpiBounds.GraceDaysMax)], (p, _) => T(
            $"Vendor lead time performance = lines received no later than the expected date plus {N(p.Int("grace_days"))} grace day(s) / lines received, as a percentage, by vendor.",
            "Short-closed lines are counted.", Flow("Lines received")), Purchasing),

        // ---- data quality and compliance (R 12.5)
        F("dq.open_by_kind", [], (_, _) => T(
            "Open data-quality items = the number of open data-quality items, by kind.", "Resolved and dismissed items are left out.", PointInTime), DataQuality),
        F("dq.required_fields_pct", [new("placeholders", KpiParamKind.TextList)], (p, _) => T(
            "Required fields complete = work orders closed with every required field filled with a real value / work orders closed, as a percentage. " +
            $"Placeholder values that do not count as filled: {Words(p.Texts("placeholders"))}.",
            "Without the required-field guardrail (WOM-46) this reads \"Not set up\".", Flow("Work orders closed")), WorkOrders),
        F("cmp.inspections_overdue", [], (_, _) => T(
            "Inspections overdue = the number of regulated inspections past their due date in the site time zone.",
            "Inspections of a schedule not marked regulated are left out.", PointInTime), Scheduling),
        F("cmp.calibration_overdue", [], (_, _) => T(
            "Calibration overdue = the number of measuring instruments past their next calibration due date; instruments never calibrated are listed first.",
            "Instruments taken out of service are left out.", PointInTime), Inventory),
        F("cmp.certificates_expiring", [new("windows_days", KpiParamKind.IntList, 1, null, KpiBounds.WindowDaysMax)], (p, _) => T(
            $"Certificates expiring = the number of certificates and qualifications expiring within {List(p.Ints("windows_days"))} day(s).",
            "Without a qualification source this reads \"Not set up\".", PointInTime), Qualifications),
        // Run 12 R3b (F743): the clocks a version counts are its own parameter clock_subjects (data on the version, never a run or pack
        // branch); its text is built from it, so the displayed definition and the count always agree. Absent (null, every version stored
        // before R3) = work order clocks only, the pre-R3 definition and text; work_order + review_task (the platform default from R3,
        // system-seed.json) adds the review task clocks on pack records (F535). An existing organization gets the new definition as a
        // DRAFT a person approves (KpiDefinitionRevisions).
        F("cmp.clock_breaches", [new(ClockSubjectsParam, KpiParamKind.TextList, Nullable: true, Choices: ClockSubjectChoices)], (p, _) => T(
            p.TextsOrNull(ClockSubjectsParam)?.Contains(ClockSubjectReviewTask, StringComparer.Ordinal) == true
                ? "Clock breaches = the number of deadline clocks of the site that breached in the period: work order clocks and review task clocks (such as a procedure's periodic inspection). " +
                  "A permit's minimum-wait clock is not a deadline and is not counted."
                : "Clock breaches = the number of work orders with a breached deadline clock.",
            "Clocks stopped before their deadline are left out.", Flow("Deadlines falling")),
            Clocks, WorkOrders) with
        {
            CrossCheck = o => o[ClockSubjectsParam] is System.Text.Json.Nodes.JsonArray a && !a.Any(n => n?.GetValue<string>() == ClockSubjectWorkOrder)
                ? (ClockSubjectsParam, "The clocks counted always include the work order clocks.")
                : null,
        },
    ];

    private static readonly Dictionary<string, KpiFormula> ByCode = All.ToDictionary(f => f.Code, StringComparer.Ordinal);

    /// <summary>Every registered code (51).</summary>
    public static IReadOnlyCollection<string> Codes => ByCode.Keys;

    public static KpiFormula? Find(string? code) => code is not null && ByCode.TryGetValue(code, out var f) ? f : null;

    /// <summary>R2 contract 1: change set section 6, the codes that stay "Definition only, not yet computed" (no calculator; never a zero).</summary>
    public static readonly IReadOnlySet<string> Deferred = new HashSet<string>(StringComparer.Ordinal)
    {
        "wo.backlog_weeks", "wo.cycle_time", "wo.response_met", "wo.request_volume", "wo.labor_utilization",
        "asset.out_of_service_hours", "pm.effectiveness", "pm.coverage_critical",
        "inv.parts_available_at_start", "inv.stock_pct_of_rav", "inv.count_accuracy", "po.cycle_time", "vendor.lead_time_performance",
    };

    /// <summary>The codes that have a calculator (R2: every registered code outside the deferred set).</summary>
    public static bool IsComputed(string code) => ByCode.ContainsKey(code) && !Deferred.Contains(code);

    /// <summary>KPIs read live only, never snapshotted (asset.bad_actors: "A live list, never snapshotted").</summary>
    public static bool IsLiveOnly(string code) => code is KpiCodes.BadActors;

    private const string PmAppliedLead = "Each cycle counts under the PM KPI definition version it was scheduled under: ";

    /// <summary>
    /// CSE-R6-02 (K307 stands): the displayed definition of a pm.compliance PERIOD, built from the versions the calculator resolved per cycle
    /// (KpiResult.PmVersions: the cycles counted in the denominator; KpiResult.PmExcluded, R3_02: the cycles its rule excluded), e.g.
    /// "v1 3 cycles; v2 2 cycles excluded" (open cycles are counted nowhere); a stored period (the trend) names the versions its breakdown
    /// stores. Null when no cycle was counted or excluded (the version text of the library applies).
    /// </summary>
    public static string? PmAppliedText(IReadOnlyDictionary<int, int>? cycles, IReadOnlyDictionary<int, int>? excluded = null, IEnumerable<int>? versions = null)
    {
        static string Cycles(int n) => $"{N(n)} {(n == 1 ? "cycle" : "cycles")}";
        var keys = (cycles?.Keys ?? []).Concat(excluded?.Keys ?? []).Distinct().Order().ToList();
        if (keys.Count > 0)
        {
            return PmAppliedLead + string.Join("; ", keys.Select(v =>
            {
                var n = cycles?.GetValueOrDefault(v) ?? 0;
                var x = excluded?.GetValueOrDefault(v) ?? 0;
                return n == 0 && x == 0 ? $"v{N(v)} {Cycles(0)}" : n == 0 ? $"v{N(v)} {Cycles(x)} excluded" : x == 0 ? $"v{N(v)} {Cycles(n)}" : $"v{N(v)} {Cycles(n)}, {N(x)} excluded";
            })) + ".";
        }

        var list = versions?.Distinct().Order().ToList();
        return list is { Count: > 0 } ? PmAppliedLead + string.Join(", ", list.Select(v => "v" + N(v))) + "." : null;
    }

    /// <summary>
    /// Run 7 CO-R7-17 (L-A2): the counted and excluded cycles per version a stored breakdown holds (KpiResult.PmVersionCountsKey), or null for a
    /// row written before the key existed (its text stays version-only; rows are never rewritten).
    /// </summary>
    public static (Dictionary<int, int> Counted, Dictionary<int, int> Excluded)? PmCountsOf(JsonObject? breakdown)
    {
        if (breakdown?[KpiResult.PmVersionCountsKey] is not JsonArray a) return null;
        var counted = new Dictionary<int, int>();
        var excluded = new Dictionary<int, int>();
        foreach (var o in a.OfType<JsonObject>())
        {
            if (o["version"] is not JsonValue vv || !vv.TryGetValue<int>(out var v)) continue;
            // Review fix round 1 (21): a version with zero counts is kept, so the text still names it
            counted[v] = o["counted"] is JsonValue cv && cv.TryGetValue<int>(out var c) ? c : 0;
            if (o["excluded"] is JsonValue xv && xv.TryGetValue<int>(out var x) && x != 0) excluded[v] = x;
        }

        return (counted, excluded);
    }

    /// <summary>The PM KPI definition versions a stored breakdown names (KpiResult.PmVersionsKey), empty when none.</summary>
    public static IReadOnlyList<int> PmVersionsOf(JsonObject? breakdown) =>
        breakdown?[KpiResult.PmVersionsKey] is JsonArray a ? [.. a.Select(n => n is JsonValue v && v.TryGetValue<int>(out var i) ? (int?)i : null).Where(i => i is not null).Select(i => i!.Value)] : [];
}

/// <summary>
/// CSE-R6-01 / CSE-R6-06: whether a KPI's figures (value, target, list) need the cost right: a needs_cost KPI, or asset.bad_actors when the
/// version in force ranks by cost (the ranking orders assets by their maintenance cost: a relative cost disclosure).
/// </summary>
public static class KpiCostRule
{
    public static bool NeedsCost(KpiDefinition d, KpiParameters? inForce) =>
        d.NeedsCost || (d.ComputeKey == KpiCodes.BadActors && inForce?.TextOrNull("rank_by") == "cost");
}

/// <summary>The KPI codes the module names in code (settings owners, calculators).</summary>
public static class KpiCodes
{
    public const string BacklogOpen = "wo.backlog_open";
    public const string OverdueCount = "wo.overdue_count";
    public const string ScheduleCompliance = "wo.schedule_compliance";
    public const string PmCompliance = "pm.compliance";
    public const string DowntimeCost = "cost.downtime";
    public const string SlowMovers = "inv.slow_movers";
    public const string ScrapCost = "inv.scrap_cost";

    // K307: the outcome counting parameters of wo.schedule_compliance
    public const string CountCancelled = "count_cancelled";
    public const string CountConsolidated = "count_consolidated";
    public const string CountSkipped = "count_skipped";
    public const string CountSuspended = "count_suspended";
    public const string BadActors = "asset.bad_actors";
}
