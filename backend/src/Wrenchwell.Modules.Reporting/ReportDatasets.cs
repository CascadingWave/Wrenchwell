using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// One column of a dataset (spec 11.1): <see cref="Kind"/> text | int | num | usd | date | ts | bool | enum | ref. <see cref="Expr"/> is
/// CONSTANT SQL owned by the catalog (never client text); a ref column shows a name or number and filters by <see cref="IdExpr"/> (an id,
/// joined inside the dataset so the client never joins). <see cref="Cost"/> [C] columns are absent without work_orders.view_costs at every
/// site in scope; <see cref="Price"/> [P] columns without purchasing.order or approve at every site in scope (K250).
/// </summary>
public sealed record DatasetColumn(string Code, string Label, string Kind, string Expr, string? IdExpr = null, bool Cost = false, bool Price = false,
    IReadOnlyList<string>? Values = null)
{
    public bool Numeric => Kind is DatasetKinds.Int or DatasetKinds.Num or DatasetKinds.Usd;

    /// <summary>The R2 ReportColumn type of the answer.</summary>
    public string OutputType => Kind switch
    {
        DatasetKinds.Int or DatasetKinds.Num or DatasetKinds.Usd => Col.Number,
        DatasetKinds.Date => Col.Date,
        DatasetKinds.Ts => Col.DateTime,
        DatasetKinds.Bool => Col.Bool,
        _ => Col.Text,
    };

    /// <summary>The typed operators of spec 8.3.</summary>
    public IReadOnlyList<string> Operators => Kind switch
    {
        DatasetKinds.Text => ["eq", "ne", "contains", "starts_with", "in"],
        DatasetKinds.Int or DatasetKinds.Num or DatasetKinds.Usd => ["eq", "ne", "lt", "lte", "gt", "gte", "between"],
        DatasetKinds.Date or DatasetKinds.Ts => ["eq", "before", "after", "between", "last_n_days"],
        DatasetKinds.Bool => ["is_true", "is_false"],
        _ => ["eq", "in"],
    };
}

public static class DatasetKinds
{
    public const string Text = "text";
    public const string Int = "int";
    public const string Num = "num";
    public const string Usd = "usd";
    public const string Date = "date";
    public const string Ts = "ts";
    public const string Bool = "bool";
    public const string Enum = "enum";
    public const string Ref = "ref";
}

/// <summary>
/// A dataset of the allow-list (spec section 11; K312: constant SQL over the app tables instead of reporting.v_* views, K299). <see cref="From"/>
/// is the FROM ... [WHERE ...] text; <see cref="SiteExpr"/> the row's site (null for an organization-wide dataset); <see cref="KeyExpr"/> a
/// stable key for the deterministic order. <see cref="Sources"/> are the verbs a caller needs at a site (with reports.view); the rows are those
/// of the sites where all are held. <see cref="CostOnly"/> datasets are hidden entirely without the cost right (ds_work_order_costs);
/// <see cref="AllSites"/> needs the source at every site (legal holds, RS1). Named parameters a fragment may read: @now (timestamptz),
/// @today (the organization's date), @grace (the overdue grace days of wo.overdue_count in force), @qual_window (the qualification expiring
/// window), @kpi_scope and @kpi_cost (the KPI snapshot gate, text arrays), @pr_all, @pr_sites and @pr_hidden (Run 12 RF D: PackRecordRowScope).
/// </summary>
public sealed record ReportDataset(string Code, string Title, IReadOnlyList<ReportSource> Sources, string From, string SiteExpr, string KeyExpr, IReadOnlyList<DatasetColumn> Columns,
    bool CostOnly = false, bool AllSites = false, bool OrgWide = false)
{
    public ReportSource Source => Sources[0];

    public DatasetColumn? Find(string? code) => code is null ? null : Columns.FirstOrDefault(c => c.Code == code);
}

/// <summary>The dataset allow-list (spec 11; BR-RPT-45: a column not listed here is not reachable by any client text).</summary>
public static class ReportDatasets
{
    public const string WorkOrders = "ds_work_orders";
    public const string WorkOrderCosts = "ds_work_order_costs";
    public const string WorkRequests = "ds_work_requests";
    public const string Assets = "ds_assets";
    public const string Downtime = "ds_downtime";
    public const string PmCycles = "ds_pm_cycles";
    public const string Inspections = "ds_inspections";
    public const string ClockBreaches = "ds_clock_breaches";
    public const string Stock = "ds_stock";
    public const string StockMovements = "ds_stock_movements";
    public const string Calibration = "ds_calibration";
    public const string PurchaseOrders = "ds_purchase_orders";
    public const string Requisitions = "ds_requisitions";
    public const string Receipts = "ds_receipts";
    public const string LegalHolds = "ds_legal_holds";
    public const string DataQuality = "ds_data_quality";
    public const string Qualifications = "ds_qualifications";
    public const string KpiSnapshots = "ds_kpi_snapshots";

    /// <summary>Run 12 R6 (SAF-64 AC3): the safety data sheet reads (inventory.sds.opened audit rows of the organization).</summary>
    public const string SdsAccess = "ds_sds_access";

    private static readonly ReportSource WoView = new(Areas.WorkOrders, Actions.View);
    private static readonly ReportSource WoCost = new(Areas.WorkOrders, Actions.ViewCosts, NeedsCost: true);
    private static readonly ReportSource RequestsView = new(Areas.Requests, Actions.View);
    private static readonly ReportSource AssetsView = new(Areas.Assets, Actions.View);
    private static readonly ReportSource SchedulingView = new(Areas.Scheduling, Actions.View);
    private static readonly ReportSource InventoryView = new(Areas.Inventory, Actions.View);
    private static readonly ReportSource PurchasingView = new(Areas.Purchasing, Actions.View);
    private static readonly ReportSource RecordsView = new(Areas.Records, Actions.View);
    private static readonly ReportSource DataQualityView = new(Areas.DataQuality, Actions.View);
    private static readonly ReportSource QualificationsView = new(Areas.Qualifications, Actions.View);
    private static readonly ReportSource ReportsView = new(Areas.Reports, Actions.View);

    // ------------------------------------------------------------------------------------------------ constant SQL helpers

    private static string Name(string org, string id) => $"(SELECT n.name FROM app.location_node n WHERE n.org_id = {org} AND n.id = {id})";

    private static string Label(string org, string id) => $"(SELECT v.label FROM app.config_list_value v WHERE v.org_id = {org} AND v.id = {id})";

    private static string Person(string org, string id) => $"(SELECT u.full_name FROM app.app_user u WHERE u.org_id = {org} AND u.id = {id})";

    private static string Tag(string org, string id) => $"(SELECT x.tag FROM app.asset x WHERE x.org_id = {org} AND x.id = {id})";

    private static string Failure(string org, string id) => $"(SELECT f.label FROM app.failure_code f WHERE f.org_id = {org} AND f.id = {id})";

    private static string Part(string org, string id) => $"(SELECT p.part_number || ' ' || p.description FROM app.part p WHERE p.org_id = {org} AND p.id = {id})";

    private static string Bin(string org, string id) => $"(SELECT b.code FROM app.stock_location b WHERE b.org_id = {org} AND b.id = {id})";

    private static string Wo(string org, string id) => $"(SELECT o.number FROM app.work_order o WHERE o.org_id = {org} AND o.id = {id})";

    private static string Today(string tz) => $"(@now AT TIME ZONE coalesce({tz}, 'UTC'))::date";

    private const string DowntimeCosted = "(e.source IS DISTINCT FROM 'import' AND NOT coalesce(dtw.planned_work AND dtw.broke_into_schedule IS NOT TRUE, false))";

    private static string Hours(string from, string to) => $"round((extract(epoch FROM ({to} - {from})) / 3600)::numeric, 2)";

    /// <summary>The nearest site ancestor of an asset's location (location_closure).</summary>
    private static string AssetSite(string asset, string location, string alias) => $"""
        LEFT JOIN LATERAL (SELECT c.ancestor_id AS site_id, s.time_zone FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
                           WHERE c.org_id = {asset}.org_id AND c.descendant_id = {location} ORDER BY c.depth LIMIT 1) {alias} ON true
        """;

    private static DatasetColumn T(string code, string label, string expr) => new(code, label, DatasetKinds.Text, expr);

    private static DatasetColumn I(string code, string label, string expr) => new(code, label, DatasetKinds.Int, expr);

    private static DatasetColumn N(string code, string label, string expr) => new(code, label, DatasetKinds.Num, expr);

    private static DatasetColumn Usd(string code, string label, string expr, bool price = false) => new(code, label, DatasetKinds.Usd, expr, Cost: !price, Price: price);

    private static DatasetColumn D(string code, string label, string expr) => new(code, label, DatasetKinds.Date, expr);

    private static DatasetColumn Ts(string code, string label, string expr) => new(code, label, DatasetKinds.Ts, expr);

    private static DatasetColumn B(string code, string label, string expr) => new(code, label, DatasetKinds.Bool, expr);

    private static DatasetColumn E(string code, string label, string expr, params string[] values) => new(code, label, DatasetKinds.Enum, expr, Values: values.Length == 0 ? null : values);

    private static DatasetColumn R(string code, string label, string expr, string? id) => new(code, label, DatasetKinds.Ref, expr, id);

    /// <remarks>ds_work_orders leaves cancelled orders out (they are outside every work population, RPT-09 rule 2; B3 fork for the Orchestrator).</remarks>
    public static readonly IReadOnlyList<string> WorkOrderStatuses =
        ["draft", "pending_approval", "approved", "planned", "scheduled", "in_progress", "on_hold", "completed", "closed", "cancelled"];

    /// <summary>The open statuses of the backlog and overdue KPIs (WorkOrderStates.Open: drafts and terminal statuses never count).</summary>
    public static readonly IReadOnlyList<string> OpenStatuses = ["pending_approval", "approved", "planned", "scheduled", "in_progress", "on_hold"];

    private const string WoOpen = "w.status IN ('pending_approval','approved','planned','scheduled','in_progress','on_hold')";

    // ------------------------------------------------------------------------------------------------ the datasets

    public static readonly IReadOnlyList<ReportDataset> All =
    [
        new(WorkOrders, "Work orders", [WoView], """
            FROM app.work_order w
            LEFT JOIN app.site wst ON wst.org_id = w.org_id AND wst.id = w.site_id
            LEFT JOIN LATERAL (SELECT wa.asset_id, wa.failure_occurred_at, wa.failure_time_unknown, wa.observed_failure_id, wa.cause_id FROM app.work_order_asset wa
                               WHERE wa.org_id = w.org_id AND wa.work_order_id = w.id AND wa.removed_at IS NULL ORDER BY wa.sequence LIMIT 1) wa ON true
            WHERE w.status <> 'cancelled'
            """, "w.site_id", "w.id",
        [
            T("number", "Number", "w.number"), T("title", "Title", "w.title"), R("site", "Site", Name("w.org_id", "w.site_id"), "w.site_id"),
            R("location", "Location", Name("w.org_id", "w.location_id"), "w.location_id"), R("asset", "Asset", Tag("w.org_id", "wa.asset_id"), "wa.asset_id"),
            R("type", "Type", Label("w.org_id", "w.type_id"), "w.type_id"), R("priority", "Priority", Label("w.org_id", "w.priority_id"), "w.priority_id"),
            E("status", "Status", "w.status", [.. WorkOrderStatuses.Where(x => x != "cancelled")]),
            E("closeout_level", "Closeout level", "w.closeout_level", "routine", "breakdown", "safety_critical", "regulated_inspection"),
            E("source", "Source", "w.source", "request", "manual", "template", "failed_step", "pm", "follow_up", "import", "rule", "calibration"),
            B("planned_work", "Planned work", "w.planned_work"), B("broke_into_schedule", "Broke into the schedule", "coalesce(w.broke_into_schedule, false)"),
            B("planned", "Planned (planned work that did not break into the schedule)", "(w.planned_work AND coalesce(w.broke_into_schedule, false) = false)"),
            B("is_pm", "From a PM schedule", "(w.pm_schedule_id IS NOT NULL)"), B("imported", "Imported", "w.imported"), B("kpi_excluded", "Excluded from KPIs", "w.kpi_excluded"),
            Ts("requested_at", "Requested", "coalesce((SELECT r.submitted_at FROM app.work_request r WHERE r.org_id = w.org_id AND r.id = w.request_id), w.created_at)"),
            D("due_date", "Due", "w.due_date"), Ts("first_completed_at", "First completed", "w.first_completed_at"), Ts("last_closed_at", "Closed", "w.last_closed_at"),
            I("age_days", "Age (days)", $"({Today("wst.time_zone")} - (w.created_at AT TIME ZONE coalesce(wst.time_zone, 'UTC'))::date)"),
            B("overdue", "Overdue", $"({WoOpen} AND w.due_date IS NOT NULL AND w.due_date + @grace < {Today("wst.time_zone")})"),
            I("days_overdue", "Days overdue", $"CASE WHEN {WoOpen} AND w.due_date IS NOT NULL AND w.due_date + @grace < {Today("wst.time_zone")} THEN {Today("wst.time_zone")} - w.due_date END"),
            I("reopen_count", "Times reopened", "w.reopen_count"),
            N("cycle_hours", "Hours from created to closed", $"CASE WHEN w.last_closed_at IS NOT NULL THEN {Hours("w.created_at", "w.last_closed_at")} END"),
            Ts("failure_occurred_at", "Failure occurred", "wa.failure_occurred_at"), B("failure_time_unknown", "Failure time unknown", "coalesce(wa.failure_time_unknown, false)"),
            R("failure_mode", "Failure mode", Failure("w.org_id", "wa.observed_failure_id"), "wa.observed_failure_id"),
            R("failure_cause", "Failure cause", Failure("w.org_id", "wa.cause_id"), "wa.cause_id"),
            R("project", "Project", "(SELECT pj.name FROM app.project pj WHERE pj.org_id = w.org_id AND pj.id = w.project_id)", "w.project_id"),
            R("assigned_to", "Assigned to", """
                (SELECT string_agg(coalesce(u.full_name, t.name), ', ' ORDER BY coalesce(u.full_name, t.name)) FROM app.work_order_assignment asg
                 LEFT JOIN app.app_user u ON u.org_id = asg.org_id AND u.id = asg.assignee_user_id LEFT JOIN app.team t ON t.org_id = asg.org_id AND t.id = asg.assignee_team_id
                 WHERE asg.org_id = w.org_id AND asg.work_order_id = w.id AND asg.released_at IS NULL AND asg.superseded_at IS NULL)
                """, null),
            N("estimated_hours", "Estimated hours", "w.estimated_hours"), B("safety_flag", "Safety", "w.safety_flag"),
        ]),
        new(WorkOrderCosts, "Work order costs", [WoView, WoCost], """
            FROM app.work_order w
            LEFT JOIN LATERAL (SELECT wa.asset_id FROM app.work_order_asset wa WHERE wa.org_id = w.org_id AND wa.work_order_id = w.id AND wa.removed_at IS NULL
                               ORDER BY wa.sequence LIMIT 1) wa ON true
            LEFT JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM app.work_order_part_line pl WHERE pl.org_id = w.org_id AND pl.work_order_id = w.id
                                                AND pl.state IN ('used','issued','returned')) AS has_parts) pl ON true
            WHERE w.cost_frozen_at IS NOT NULL
            """, "w.site_id", "w.id",
        [
            T("order_number", "Order", "w.number"), R("site", "Site", Name("w.org_id", "w.site_id"), "w.site_id"), R("asset", "Asset", Tag("w.org_id", "wa.asset_id"), "wa.asset_id"),
            R("asset_class", "Asset class", "(SELECT ac.name FROM app.asset x JOIN app.asset_class ac ON ac.org_id = x.org_id AND ac.id = x.asset_class_id WHERE x.org_id = w.org_id AND x.id = wa.asset_id)",
                "(SELECT x.asset_class_id FROM app.asset x WHERE x.org_id = w.org_id AND x.id = wa.asset_id)"),
            Ts("closed_at", "Closed", "w.last_closed_at"), Usd("labor_cost", "Labor cost (USD)", "w.labor_cost"), Usd("parts_cost", "Parts cost (USD)", "w.parts_cost"),
            Usd("other_cost", "Other cost (USD)", "w.other_cost"), Usd("total_cost", "Total cost (USD)", "w.total_cost"), Ts("cost_frozen_at", "Frozen", "w.cost_frozen_at"),
            B("incomplete_cost", "Incomplete", "(w.total_cost IS NULL OR (w.parts_cost IS NULL AND pl.has_parts))"),
            B("pre_cutover", "Parts figure before the cutover", "(w.parts_cost IS NULL AND pl.has_parts)"),
            E("parts_cost_status", "Parts figure", "CASE WHEN w.parts_cost IS NOT NULL THEN 'known' WHEN pl.has_parts THEN 'pre_cutover' ELSE 'incomplete' END",
                "known", "pre_cutover", "incomplete"),
            B("planned_work", "Planned work", "w.planned_work"),
            E("source", "Source", "w.source", "request", "manual", "template", "failed_step", "pm", "follow_up", "import", "rule", "calibration"),
        ], CostOnly: true),
        new(WorkRequests, "Work requests", [RequestsView], """
            FROM app.work_request r
            LEFT JOIN LATERAL (SELECT min(x.occurred_at) FILTER (WHERE x.to_status = 'in_review') AS triaged_at,
                                      min(x.occurred_at) FILTER (WHERE x.to_status = 'converted') AS approved_at
                               FROM app.request_status_history x WHERE x.org_id = r.org_id AND x.request_id = r.id) h ON true
            """, "r.site_id", "r.id",
        [
            T("number", "Number", "r.reference_code"), R("site", "Site", Name("r.org_id", "r.site_id"), "r.site_id"),
            R("category", "Category", "(SELECT c.name FROM app.request_category c WHERE c.org_id = r.org_id AND c.id = r.category_id)", "r.category_id"),
            E("status", "Status", "r.status", "awaiting_confirmation", "held", "new", "in_review", "needs_information", "pending_second_review", "converted", "declined", "duplicate", "spam",
                "withdrawn"),
            E("source", "Source", "r.source", "signed_in", "staff_entered", "link", "qr"), Ts("submitted_at", "Submitted", "r.submitted_at"),
            Ts("triaged_at", "Triaged", "h.triaged_at"), Ts("approved_at", "Approved", "h.approved_at"),
            R("declined_reason", "Decline reason", Label("r.org_id", "r.declined_reason_id"), "r.declined_reason_id"),
            R("converted_order", "Work order", Wo("r.org_id", "r.converted_work_order_id"), "r.converted_work_order_id"), B("safety_flag", "Safety", "r.safety_flag"),
            N("hours_to_approve", "Hours to approve", $"CASE WHEN h.approved_at IS NOT NULL THEN {Hours("r.submitted_at", "h.approved_at")} END"),
        ]),
        new(Assets, "Assets", [AssetsView], $"""
            FROM app.asset a
            {AssetSite("a", "a.location_id", "ast")}
            """, "ast.site_id", "a.id",
        [
            T("asset_number", "Asset", "a.tag"), T("name", "Name", "a.name"),
            R("class", "Class", "(SELECT ac.name FROM app.asset_class ac WHERE ac.org_id = a.org_id AND ac.id = a.asset_class_id)", "a.asset_class_id"),
            R("site", "Site", Name("a.org_id", "ast.site_id"), "ast.site_id"), R("location", "Location", Name("a.org_id", "a.location_id"), "a.location_id"),
            E("status", "Status", "a.status", "in_service", "out_of_service", "standby", "mothballed", "retired", "disposed"), // K322: the M008 CHECK vocabulary (Run 9 R5 M099: mothballed), so an unknown value answers filter_value_invalid
            R("criticality", "Criticality", "(SELECT cl.label FROM app.criticality_level cl WHERE cl.org_id = a.org_id AND cl.id = a.criticality_level_id)", "a.criticality_level_id"),
            B("safety_critical", "Safety critical", "a.safety_critical"), D("install_date", "Installed", "a.install_date"), Ts("retired_at", "Retired", "a.retired_at"),
            Usd("replacement_value", "Replacement value (USD)", "a.replacement_value"), Usd("purchase_cost", "Purchase cost (USD)", "a.purchase_cost"),
            B("has_active_pm", "Has an active PM", """
                EXISTS (SELECT 1 FROM app.pm_instance i JOIN app.pm_schedule ps ON ps.org_id = i.org_id AND ps.id = i.pm_schedule_id
                        WHERE i.org_id = a.org_id AND i.asset_id = a.id AND ps.state = 'active')
                """),
            B("measuring_instrument", "Measuring instrument", "a.measuring_instrument"),
            D("last_pm_completed_date", "Last PM completed", """
                (SELECT max(c.completed_local_date) FROM app.pm_cycle c JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
                 WHERE c.org_id = a.org_id AND i.asset_id = a.id)
                """),
        ]),
        new(Downtime, "Downtime intervals", [AssetsView], $"""
            FROM app.asset_status_event e
            JOIN app.asset a ON a.org_id = e.org_id AND a.id = e.asset_id
            LEFT JOIN LATERAL (
              SELECT n.id, n.effective_at, n.signoff_ref, n.created_by FROM app.asset_status_event n
              WHERE n.org_id = e.org_id AND n.asset_id = e.asset_id AND n.from_status = 'out_of_service' AND n.effective_at > e.effective_at
                AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = n.org_id AND x.supersedes_event_id = n.id)
              ORDER BY n.effective_at LIMIT 1) rt ON true
            {AssetSite("e", "coalesce(e.location_id_at_time, a.location_id)", "ast")}
            LEFT JOIN LATERAL (
              SELECT v.flat, v.rate, v.ver FROM unnest(@dt_from, @dt_to, @dt_flat, @dt_rate, @dt_ver) WITH ORDINALITY AS v(f, t, flat, rate, ver, n)
              WHERE (v.f <= (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date
                     AND (v.t IS NULL OR v.t >= (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date))
                 OR (v.n = @dt_first AND (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date < v.f)
              ORDER BY (v.f <= (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date) DESC, v.n LIMIT 1) dtv ON true
            LEFT JOIN LATERAL (
              WITH RECURSIVE up(id, depth) AS (
                SELECT a.asset_class_id, 0 WHERE a.asset_class_id IS NOT NULL
                UNION ALL
                SELECT c.parent_class_id, up.depth + 1 FROM up JOIN app.asset_class c ON c.org_id = a.org_id AND c.id = up.id WHERE c.parent_class_id IS NOT NULL
              ) CYCLE id SET is_cycle USING path
              /* R4_01: no cost.downtime version in force on the start day = no cost (never the asset or class rates by default) */
              SELECT CASE WHEN dtv.ver IS NULL THEN NULL WHEN dtv.flat THEN dtv.rate ELSE (
                SELECT r.rate_per_hour FROM app.downtime_cost_rate r
                LEFT JOIN up cls ON NOT cls.is_cycle AND r.applies_to = 'asset_class' AND r.asset_class_id = cls.id
                WHERE r.org_id = e.org_id AND ((r.applies_to = 'asset' AND r.asset_id = a.id) OR cls.id IS NOT NULL)
                  AND r.effective_from <= (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date
                  AND (r.effective_to IS NULL OR r.effective_to > (e.effective_at AT TIME ZONE coalesce(ast.time_zone, 'UTC'))::date)
                ORDER BY (r.applies_to <> 'asset'), cls.depth, r.effective_from DESC LIMIT 1) END AS rate_per_hour) rate ON true
            LEFT JOIN app.work_order dtw ON dtw.org_id = e.org_id AND dtw.id = e.work_order_id
            WHERE e.to_status = 'out_of_service'
              AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = e.org_id AND x.supersedes_event_id = e.id)
            """, "ast.site_id", "e.id",
        [
            R("asset", "Asset", "a.tag", "a.id"), R("site", "Site", Name("e.org_id", "ast.site_id"), "ast.site_id"), Ts("started_at", "Started", "e.effective_at"),
            Ts("ended_at", "Ended", "rt.effective_at"), N("hours", "Hours", Hours("e.effective_at", "coalesce(rt.effective_at, @now)")),
            E("source", "Source", "e.source"), R("order", "Work order", Wo("e.org_id", "e.work_order_id"), "e.work_order_id"),
            R("cause", "Cause", $"coalesce({Label("e.org_id", "e.reason_value_id")}, e.reason_text)", "e.reason_value_id"),
            R("return_signed_off_by", "Return signed off by", $"CASE WHEN rt.signoff_ref IS NOT NULL THEN {Person("e.org_id", "rt.created_by")} END", null),
            Ts("return_signed_off_at", "Return signed off", "CASE WHEN rt.signoff_ref IS NOT NULL THEN rt.effective_at END"),
            // CSE-R6-08: the cost.downtime rule in force (flat rate, or the asset rate then the class rates up the class tree); planned
            // downtime (planned order that did not break into the schedule) and imported intervals carry no cost, as the KPI leaves them out
            Usd("downtime_cost", "Downtime cost (USD)", $"CASE WHEN rt.effective_at IS NOT NULL AND rate.rate_per_hour IS NOT NULL AND {DowntimeCosted} THEN round({Hours("e.effective_at", "rt.effective_at")} * rate.rate_per_hour, 2) END"),
            // Run 7 CO-R7-17 (F7): the RATE is missing only when a cost.downtime version is in force; with none, no_cost_definition says so
            B("rate_missing", "Rate missing", $"(dtv.ver IS NOT NULL AND rate.rate_per_hour IS NULL AND {DowntimeCosted})"),
            B("no_cost_definition", "No costing version in force", $"(dtv.ver IS NULL AND {DowntimeCosted})"),
            I("cost_definition_version", "Costed under cost.downtime version", "dtv.ver"), // R2_02: the version in force on the interval's start day
        ]),
        new(PmCycles, "PM cycles", [SchedulingView], """
            FROM app.pm_cycle c
            JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
            JOIN app.pm_schedule ps ON ps.org_id = c.org_id AND ps.id = c.pm_schedule_id
            LEFT JOIN app.asset a ON a.org_id = i.org_id AND a.id = i.asset_id
            """, "i.site_id", "c.id",
        [
            R("schedule", "Schedule", "ps.number || ' ' || ps.name", "c.pm_schedule_id"), R("asset", "Asset", "a.tag", "i.asset_id"),
            R("asset_class", "Asset class", "(SELECT ac.name FROM app.asset_class ac WHERE ac.org_id = a.org_id AND ac.id = a.asset_class_id)", "a.asset_class_id"),
            R("site", "Site", Name("c.org_id", "i.site_id"), "i.site_id"), D("due_local_date", "Due", "c.due_local_date"), D("completed_local_date", "Completed", "c.completed_local_date"),
            E("outcome", "Outcome", "c.outcome", "open", "completed", "skipped", "cancelled", "consolidated", "suppressed", "missed", "suspended_excluded"),
            I("late_days", "Days late", "c.late_days"), B("late_or_missed", "Late or missed", "(coalesce(c.late_days, 0) > 0 OR c.outcome = 'missed')"), I("grace_days_applied", "Grace days", "c.grace_days_applied"),
            B("planned_flag", "Planned", "c.planned_flag"), B("regulated", "Regulated", "c.regulated"), B("frozen_flag", "Frozen", "c.frozen_flag"),
            B("break_in_flag", "Break-in", "c.break_in_flag"), T("cancel_cause", "Cancel cause", "c.cancel_cause"), I("kpi_definition_version", "Recorded under version", "c.kpi_definition_version"),
            Ts("hard_max_breached_at", "Hard maximum breached", "c.hard_max_breached_at"),
        ]),
        new(Inspections, "Inspections", [SchedulingView], """
            FROM app.inspection_instance ii
            LEFT JOIN app.asset a ON a.org_id = ii.org_id AND a.id = ii.asset_id
            """, "ii.site_id", "ii.id",
        [
            // G4: requirement_name is nullable; the number always shows
            R("inspection", "Inspection", "ii.number || coalesce(' ' || ii.requirement_name, '')", "ii.id"), R("asset", "Asset", "a.tag", "ii.asset_id"),
            R("site", "Site", Name("ii.org_id", "ii.site_id"), "ii.site_id"), D("due_date", "Due", "ii.due_local_date"), D("completed_date", "Performed", "ii.performed_local_date"),
            E("result", "Result", "ii.result"), B("regulated", "Regulated", "coalesce((SELECT ps.regulated FROM app.pm_schedule ps WHERE ps.org_id = ii.org_id AND ps.id = ii.pm_schedule_id), false)"),
            B("overdue", "Overdue", $"(ii.performed_local_date IS NULL AND ii.due_local_date < {Today("ii.site_tz_id")})"),
            I("days_overdue", "Days overdue", $"CASE WHEN ii.performed_local_date IS NULL AND ii.due_local_date < {Today("ii.site_tz_id")} THEN {Today("ii.site_tz_id")} - ii.due_local_date END"),
            E("state", "State", "ii.state"),
        ]),
        // Run 12 R3 (SAF-33-AC2, S11, F535): a review task's clock on a pack record (the procedure inspection) is a breach too: left join, the site coalesced
        // Run 12 RF D (r3 item 1, RS scope): a pack-record row only for pack_records.view at its site and a visible record type (PackRecordRowScope)
        new(ClockBreaches, "Clock breaches", [WoView], """
            FROM app.work_order_clock k
            LEFT JOIN app.work_order w ON w.org_id = k.org_id AND w.id = k.work_order_id
            LEFT JOIN app.review_task rt ON rt.org_id = k.org_id AND k.subject_kind = 'review_task' AND rt.id = k.subject_id
            LEFT JOIN app.pack_record pr ON pr.org_id = k.org_id AND rt.subject_kind = 'pack_record' AND pr.id = rt.subject_id
            WHERE k.breached_at IS NOT NULL AND (w.id IS NOT NULL OR pr.id IS NOT NULL)
              AND (pr.id IS NULL OR ((@pr_all OR pr.site_id = ANY(@pr_sites))
                   AND NOT EXISTS (SELECT 1 FROM rules.record_type prt WHERE prt.id = pr.record_type_id AND prt.code = ANY(@pr_hidden))))
            """, "coalesce(w.site_id, pr.site_id)", "k.id",
        [
            T("order_number", "Order", "w.number"), R("site", "Site", Name("k.org_id", "coalesce(w.site_id, pr.site_id)"), "coalesce(w.site_id, pr.site_id)"),
            E("rule_type", "Clock", "k.rule_type"),
            Ts("started_at", "Started", "k.started_at"), D("due_local_date", "Due", "k.due_local_date"), Ts("breached_at", "Breached", "k.breached_at"),
            Ts("response_met_at", "Met", "coalesce(k.satisfied_at, k.response_met_at)"), E("deadline_status", "Deadline status", "k.deadline_status"),
            B("regulated", "Regulated", "k.regulated"), I("counted_minutes", "Counted minutes", "round(k.counted_minutes)::int"),
        ]),
        new(Stock, "Stock on hand", [InventoryView], """
            FROM app.stock_balance sb
            JOIN app.stock_location bin ON bin.org_id = sb.org_id AND bin.id = sb.bin_id
            LEFT JOIN app.stock_location room ON room.org_id = bin.org_id AND room.id = bin.parent_id
            JOIN app.part p ON p.org_id = sb.org_id AND p.id = sb.part_id
            LEFT JOIN app.part_cost pc ON pc.org_id = sb.org_id AND pc.part_id = sb.part_id
            LEFT JOIN app.part_valuation pv ON pv.org_id = sb.org_id AND pv.part_id = sb.part_id
            WHERE sb.on_hand <> 0
            """, "bin.site_id", "sb.id",
        [
            R("part", "Part", "p.part_number || ' ' || p.description", "sb.part_id"), R("category", "Category", Label("p.org_id", "p.category_id"), "p.category_id"),
            R("site", "Site", Name("sb.org_id", "bin.site_id"), "bin.site_id"), R("storeroom", "Storeroom", "room.code", "room.id"), R("bin", "Bin", "bin.code", "bin.id"),
            N("on_hand", "On hand", "sb.on_hand"), R("base_unit", "Unit", "(SELECT um.code FROM app.unit_of_measure um WHERE um.org_id = p.org_id AND um.id = p.base_unit_id)", "p.base_unit_id"),
            N("reorder_point", "Reorder point (minimum)", """
                (SELECT rp.min_quantity FROM app.part_storeroom_setting rp WHERE rp.org_id = sb.org_id AND rp.part_id = sb.part_id AND rp.storeroom_id = room.id)
                """),
            T("criticality", "Criticality", "coalesce(p.criticality_override, p.criticality_derived)"), T("count_tier", "Cycle-count class", "p.count_tier"),
            D("last_issue_date", "Last issue", """
                (SELECT (max(t.recorded_at) AT TIME ZONE 'UTC')::date FROM app.stock_transaction t WHERE t.org_id = sb.org_id AND t.part_id = sb.part_id AND t.bin_id = sb.bin_id AND t.kind = 'issue')
                """),
            I("days_since_issue", "Days since last issue", """
                (@today - (SELECT (max(t.recorded_at) AT TIME ZONE 'UTC')::date FROM app.stock_transaction t WHERE t.org_id = sb.org_id AND t.part_id = sb.part_id AND t.bin_id = sb.bin_id AND t.kind = 'issue'))
                """),
            Usd("average_unit_cost", "Average unit cost (USD)", "pc.average_unit_cost_usd"),
            // Run 16 R1 (INV-14c, spec 4.8): the value reads app.part_valuation (the average under the average method: same figure as before)
            Usd("valuation_unit_cost", "Valuation unit cost (USD)", "pv.valuation_unit_cost_usd"),
            new("costing_method", "Costing method", DatasetKinds.Text, "coalesce(pv.method, 'average')", Cost: true), // OR7: a cost column (work_orders.view_costs), as the USD columns
            Usd("stock_value", "Stock value (USD)", "round(sb.on_hand * pv.valuation_unit_cost_usd, 2)"),
            B("below_reorder", "Below reorder point", """
                coalesce(sb.on_hand < (SELECT rp.min_quantity FROM app.part_storeroom_setting rp WHERE rp.org_id = sb.org_id AND rp.part_id = sb.part_id AND rp.storeroom_id = room.id), false)
                """),
        ]),
        new(StockMovements, "Stock movements", [InventoryView], """
            FROM app.stock_transaction t
            """, "t.site_id", "t.id",
        [
            Ts("occurred_at", "Recorded", "t.recorded_at"), E("kind", "Kind", "t.kind"), R("part", "Part", Part("t.org_id", "t.part_id"), "t.part_id"),
            R("site", "Site", Name("t.org_id", "t.site_id"), "t.site_id"), R("bin", "Bin", Bin("t.org_id", "t.bin_id"), "t.bin_id"), N("quantity_base", "Quantity (base unit)", "t.quantity_base"),
            R("work_order", "Work order", Wo("t.org_id", "t.work_order_id"), "t.work_order_id"), R("asset", "Asset", Tag("t.org_id", "t.asset_id"), "t.asset_id"),
            R("reason", "Reason", $"coalesce({Label("t.org_id", "t.reason_code_id")}, t.reason_text)", "t.reason_code_id"), B("negative_override", "Negative override", "t.negative_override"),
            Usd("unit_cost", "Unit cost (USD)", "t.unit_cost_usd"), Usd("line_cost", "Line cost (USD)", "round(abs(t.quantity_base) * t.unit_cost_usd, 2)"),
            new("costing_method", "Costing method", DatasetKinds.Text, "t.costing_method", Cost: true), // OR7: gated like the unit cost // Run 16 R1 (INV-14c): the method the row was costed under (null = before Run 16, average)
        ]),
        new(Calibration, "Calibration", [InventoryView], $"""
            FROM app.asset a
            {AssetSite("a", "a.location_id", "ast")}
            LEFT JOIN LATERAL (SELECT r.performed_on, r.next_due, r.result FROM app.calibration_record r WHERE r.org_id = a.org_id AND r.asset_id = a.id AND r.state = 'approved'
                               ORDER BY r.performed_on DESC, r.approved_at DESC LIMIT 1) cr ON true
            WHERE a.measuring_instrument AND a.status <> 'disposed'
            """, "ast.site_id", "a.id",
        [
            R("instrument", "Instrument", "a.tag || ' ' || a.name", "a.id"), R("site", "Site", Name("a.org_id", "ast.site_id"), "ast.site_id"),
            D("last_calibrated_on", "Last calibrated", "cr.performed_on"), D("next_due", "Next due", "cr.next_due"), E("result", "Result", "cr.result"),
            I("days_overdue", "Days overdue", $"CASE WHEN cr.next_due < {Today("ast.time_zone")} THEN {Today("ast.time_zone")} - cr.next_due END"),
            B("never_calibrated", "Never calibrated", "(cr.performed_on IS NULL)"),
        ]),
        new(PurchaseOrders, "Purchase orders", [PurchasingView], """
            FROM app.purchase_order po
            LEFT JOIN LATERAL (SELECT count(*) FILTER (WHERE NOT l.cancelled) AS lines, count(*) FILTER (WHERE NOT l.cancelled AND l.received_qty + l.short_closed_qty < l.quantity_ordered) AS open_lines,
                                      count(*) FILTER (WHERE l.short_closed_qty > 0) AS short_closed
                               FROM app.purchase_order_line l WHERE l.org_id = po.org_id AND l.purchase_order_id = po.id) ln ON true
            LEFT JOIN LATERAL (SELECT min(r.received_at) AS first_received_at FROM app.po_receipt r WHERE r.org_id = po.org_id AND r.purchase_order_id = po.id) rc ON true
            """, "po.site_id", "po.id",
        [
            T("po_number", "Purchase order", "po.number"), R("vendor", "Vendor", "(SELECT v.name FROM app.vendor v WHERE v.org_id = po.org_id AND v.id = po.vendor_id)", "po.vendor_id"),
            R("site", "Site", Name("po.org_id", "po.site_id"), "po.site_id"),
            E("state", "State", "po.state", "draft", "approved", "sent", "partially_received", "received", "closed", "cancelled"),
            Ts("created_at", "Created", "po.created_at"), Ts("approved_at", "Approved", "po.approved_at"), Ts("sent_at", "Sent", "po.sent_at"),
            D("expected_date", "Expected", "po.expected_date"), Ts("first_received_at", "First received", "rc.first_received_at"), Ts("closed_at", "Closed", "po.closed_at"),
            I("line_count", "Lines", "ln.lines::int"), I("open_lines", "Lines open", "ln.open_lines::int"), I("short_closed_lines", "Short-closed lines", "ln.short_closed::int"),
            I("lead_time_days", "Lead time (days)", "CASE WHEN rc.first_received_at IS NOT NULL AND po.sent_at IS NOT NULL THEN ((rc.first_received_at AT TIME ZONE 'UTC')::date - (po.sent_at AT TIME ZONE 'UTC')::date) END"),
            B("on_time", "Received by the expected date", "CASE WHEN rc.first_received_at IS NOT NULL AND po.expected_date IS NOT NULL THEN (rc.first_received_at AT TIME ZONE 'UTC')::date <= po.expected_date END"),
            Usd("total_usd", "Total (USD)", "po.total_usd", price: true), Usd("approved_total_usd", "Approved total (USD)", "po.approved_total_usd", price: true),
        ]),
        new(Requisitions, "Requisitions", [PurchasingView], """
            FROM app.requisition rq
            """, "rq.site_id", "rq.id",
        [
            T("req_number", "Requisition", "rq.number"), R("site", "Site", Name("rq.org_id", "rq.site_id"), "rq.site_id"), E("kind", "Kind", "rq.kind", "standard", "direct"),
            E("state", "State", "rq.state", "draft", "submitted", "approved", "rejected", "changed", "ordered", "cancelled"), Ts("submitted_at", "Submitted", "rq.submitted_at"),
            Ts("approved_at", "Approved", "rq.approved_at"), Ts("ordered_at", "Ordered", "rq.ordered_at"),
            N("hours_to_approve", "Hours to approve", $"CASE WHEN rq.approved_at IS NOT NULL AND rq.submitted_at IS NOT NULL THEN {Hours("rq.submitted_at", "rq.approved_at")} END"),
            Usd("total_usd", "Total (USD)", "rq.total_usd", price: true),
        ]),
        new(Receipts, "Receipt lines", [PurchasingView], """
            FROM app.po_receipt_line rl
            JOIN app.po_receipt r ON r.org_id = rl.org_id AND r.id = rl.po_receipt_id
            LEFT JOIN app.purchase_order po ON po.org_id = r.org_id AND po.id = r.purchase_order_id
            """, "coalesce(po.site_id, r.site_id)", "rl.id",
        [
            T("receipt_number", "Receipt", "r.number"), T("po_number", "Purchase order", "po.number"), R("site", "Site", Name("r.org_id", "coalesce(po.site_id, r.site_id)"), "coalesce(po.site_id, r.site_id)"),
            Ts("received_at", "Received", "r.received_at"), E("state", "State", "rl.state", "held", "accepted", "returned"), B("over_receipt", "Over receipt", "rl.over_receipt"),
            new("price_variance_pct", "Price variance (%)", DatasetKinds.Num, "rl.price_variance_pct", Price: true), N("base_quantity", "Quantity (base unit)", "rl.base_quantity"),
        ]),
        new(LegalHolds, "Records on legal hold", [RecordsView], """
            FROM rules.legal_hold h
            LEFT JOIN rules.record_type rt ON rt.id = h.scope_record_type_id
            """, "NULL::uuid", "h.id",
        [
            T("record_type", "Record type", "coalesce(rt.name, h.scope_kind)"), R("record", "Record", "h.scope_record_id::text", "h.scope_record_id"),
            Ts("placed_at", "Placed", "h.placed_at"), R("placed_by", "Placed by", Person("h.org_id", "h.placed_by"), "h.placed_by"),
            T("reason_code", "Scope", "h.scope_kind"), Ts("released_at", "Released", "h.released_at"),
        ], AllSites: true, OrgWide: true),
        new(DataQuality, "Data-quality items", [DataQualityView], """
            FROM reporting.v_data_quality_facts f
            """, "f.site_id", "f.id",
        [
            E("kind", "Kind", "f.kind", "duplicate_serial", "similar_name", "catch_all_asset", "tag_reuse", "missing_field", "import_warning", "meter_decrease", "naming_convention",
                "date_order", "meter_outlier"),
            R("site", "Site", Name("f.org_id", "f.site_id"), "f.site_id"), R("record", "Record", "coalesce(" + Tag("f.org_id", "f.asset_id") + ", f.subject_type)", "f.subject_id"),
            Ts("opened_at", "Opened", "f.detected_at"), I("age_days", "Age (days)", $"({Today("f.time_zone")} - f.detected_local_date)"),
            E("status", "Status", "f.status", "open", "acknowledged"),
            T("fix_link", "Fix", "CASE WHEN f.asset_id IS NOT NULL THEN '/assets/' || f.asset_id::text ELSE '/assets/data-quality' END"),
        ]),
        new(Qualifications, "Qualifications", [QualificationsView], """
            FROM app.qualification ql
            JOIN app.app_user u ON u.org_id = ql.org_id AND u.id = ql.user_id
            JOIN app.qualification_type qt ON qt.org_id = ql.org_id AND qt.id = ql.qualification_type_id
            WHERE ql.status <> 'revoked'
            """, "u.primary_site_id", "ql.id",
        [
            R("person", "Person", "u.full_name", "ql.user_id"), R("qualification", "Qualification", "qt.name", "ql.qualification_type_id"),
            R("site", "Site", Name("u.org_id", "u.primary_site_id"), "u.primary_site_id"), D("expires_on", "Expires", "ql.expires_on"),
            I("days_to_expiry", "Days to expiry", "(ql.expires_on - @today)"),
            E("status", "Status", "CASE WHEN ql.expires_on IS NULL OR ql.expires_on > @today + @qual_window THEN 'current' WHEN ql.expires_on < @today THEN 'expired' ELSE 'expiring' END",
                "current", "expiring", "expired"),
        ], AllSites: true),
        // Run 12 R6 (SAF-64 AC3): one row per safety data sheet read; the time in the site's zone (the zone named); a read without a site
        // (from the part detail) is visible to an all-sites reader only. Reports source: reports.view to read, reports.export to export.
        new(SdsAccess, "Safety data sheet access", [ReportsView], """
            FROM audit.audit_event e
            LEFT JOIN app.site st ON st.org_id = e.org_id AND st.id = e.site_id
            WHERE e.action = 'inventory.sds.opened'
            """, "e.site_id", "e.id",
        [
            R("reader", "Read by", Person("e.org_id", "e.actor_id"), "e.actor_id"),
            T("opened_at", "Opened (site time)", "to_char(e.occurred_at AT TIME ZONE coalesce(st.time_zone, 'UTC'), 'YYYY-MM-DD HH24:MI')"),
            T("time_zone", "Time zone", "coalesce(st.time_zone, 'UTC')"),
            D("opened_on", "Opened on", "(e.occurred_at AT TIME ZONE coalesce(st.time_zone, 'UTC'))::date"),
            R("part", "Chemical", Part("e.org_id", "(e.new_value->>'part_id')::uuid"), "(e.new_value->>'part_id')::uuid"),
            T("revision_label", "Revision", "e.new_value->>'revision_label'"),
            R("work_order", "Work order", Wo("e.org_id", "(e.new_value->>'work_order_id')::uuid"), "(e.new_value->>'work_order_id')::uuid"),
            T("work_order_id", "Work order id", "e.new_value->>'work_order_id'"),
            E("surface", "Opened from", "e.new_value->>'surface'", "safety_panel", "parts_panel", "area_list"),
            R("site", "Site", Name("e.org_id", "e.site_id"), "e.site_id"),
        ]),
        new(KpiSnapshots, "KPI values and history", [ReportsView], """
            FROM app.kpi_snapshot k
            JOIN app.kpi_definition d ON d.org_id = k.org_id AND d.id = k.kpi_definition_id
            JOIN app.kpi_definition_version v ON v.org_id = k.org_id AND v.id = k.kpi_definition_version_id
            WHERE NOT EXISTS (SELECT 1 FROM app.kpi_snapshot x WHERE x.org_id = k.org_id AND x.supersedes_id = k.id)
              AND ((d.code || '|*') = ANY(@kpi_scope) OR (k.site_id IS NOT NULL AND (d.code || '|' || k.site_id::text) = ANY(@kpi_scope)))
            """, "k.site_id", "k.id",
        [
            T("kpi_code", "KPI", "d.code"), T("kpi_name", "KPI name", "d.name"), I("version_no", "Version", "v.version_no"),
            E("scope", "Scope", "CASE WHEN k.site_id IS NULL THEN 'all' ELSE 'site' END", "site", "all"), R("site", "Site", Name("k.org_id", "k.site_id"), "k.site_id"),
            E("period_kind", "Period", "k.period_kind", "day", "week", "month"), D("period_start", "Period start", "k.period_start"), D("period_end", "Period end", "k.period_end"),
            N("numerator", "Numerator", "CASE WHEN d.needs_cost AND NOT (d.code = ANY(@kpi_cost)) THEN NULL ELSE k.numerator END"),
            N("denominator", "Denominator", "CASE WHEN d.needs_cost AND NOT (d.code = ANY(@kpi_cost)) THEN NULL ELSE k.denominator END"),
            N("value", "Value", "CASE WHEN d.needs_cost AND NOT (d.code = ANY(@kpi_cost)) THEN NULL ELSE k.value END"), E("unit", "Unit", "d.unit"),
            E("reason_code", "Reason", "CASE WHEN d.needs_cost AND NOT (d.code = ANY(@kpi_cost)) THEN 'restricted' ELSE k.reason_code END"),
            I("excluded_count", "Excluded", "k.excluded_count"), I("not_available_count", "Not available", "k.not_available_count"), Ts("computed_at", "As of", "k.computed_at"),
        ]),
    ];

    private static readonly Dictionary<string, ReportDataset> ByCode = All.ToDictionary(d => d.Code, StringComparer.Ordinal);

    public static ReportDataset? Find(string? code) => code is not null && ByCode.TryGetValue(code, out var d) ? d : null;
}
