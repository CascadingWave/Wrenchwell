using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Reporting.Col;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The compliance reports (RPT-15; Addendum D14; contract section 4; K299): typed catalog definitions over EXISTING records, run through the
/// one runner (ReportAccess inside). These are record-keeping aids: rows say on time, overdue, expires, held; never compliant, certified or
/// legal. Every list is LIVE and "today" is the SITE's calendar day. Sources that are not built (the Safety-pack permit register, the Module K
/// hold workflow) are "Not set up" with the module and reason: never a count, a zero or a green state. The calibration report is built from
/// the status function (IInstrumentCalibration, Contracts only), never from the capped calibration list.
/// </summary>
public sealed class ComplianceReports(AppDbContext db, ReportRunner runner, KpiSnapshotService kpis, IInstrumentCalibration calibration, RuleLookup rules,
    Wrenchwell.Modules.Config.Contracts.IDeclaredReports declared, IClock clock, ReportAccess gate, IRecordVisibility visibility,
    Wrenchwell.Modules.Audit.Contracts.IAuditWriter audit, PackSourceReports packSources)
{
    public const string Family = "compliance";
    public const string Pm = "cmp_pm";
    public const string Inspections = "cmp_inspections";
    public const string Calibration = "cmp_calibration";
    public const string ClockBreaches = "cmp_clock_breaches";
    public const string Qualifications = "cmp_qualifications";
    public const string PermitRegister = "cmp_permit_register";
    public const string LockoutInspections = "cmp_lockout_inspections"; // Run 12 R3 (SAF-33, RPT-16): source pack_review_register
    public const string Permits = "cmp_permits";
    public const string OutOfService = "cmp_oos_log";
    public const string LegalHolds = "cmp_legal_holds";
    public const string HoldWorkflow = "cmp_hold_workflow";

    /// <summary>Run 13 R2 (FLT-29 AC6): the repair-unnecessary certifications by certifier and group (pack-provided, source pack_certifications).</summary>
    public const string RepairUnnecessaryByCertifier = "fleet_repair_unnecessary_by_certifier";

    private static readonly ReportColumn[] CertifierColumns =
        [T("siteName", "Site"), T("certifier", "Certifier"), T("group", "Group"), N("count", "Repair unnecessary"), N("exceptionCount", "Small-fleet exceptions")];
    public const string ComplianceRules = "reporting.compliance";
    public const string PermitExpiringHours = "permit_expiring_hours";
    public const string IdentityRules = "platform.identity_defaults";
    public const string QualificationExpiringDays = "qualification.expiring_days";

    private static readonly ReportSource SchedulingView = new(Areas.Scheduling, Actions.View);
    private static readonly ReportSource InventoryView = new(Areas.Inventory, Actions.View);
    private static readonly ReportSource WorkOrdersView = new(Areas.WorkOrders, Actions.View);
    private static readonly ReportSource QualificationsView = new(Areas.Qualifications, Actions.View);
    private static readonly ReportSource AssetsView = new(Areas.Assets, Actions.View);
    private static readonly ReportSource RecordsView = new(Areas.Records, Actions.View);
    private static readonly ReportSource PackRecordsView = new(Areas.PackRecords, Actions.View);

    /// <summary>The compliance catalog, in the order the page lists it (the Safety-pack register next to the work-order permits it is not).</summary>
    public static readonly IReadOnlyList<ReportDefinition> All =
    [
        new(Pm, "PM schedule performance", Family,
            [T("pmNumber", "PM"), T("pmName", "Schedule"), T("assetTag", "Asset"), T("siteName", "Site"), D("dueDate", "Due"), D("completedDate", "Completed"), T("outcome", "Outcome"),
             N("lateDays", "Days late"), N("graceDays", "Grace days"), B("regulated", "Regulated"), N("definitionVersion", "Recorded under version")],
            SchedulingView, "q.\"dueDate\" DESC, q.\"pmNumber\", q.\"id\""),
        new(Inspections, "Regulated inspections due and overdue", Family,
            [T("number", "Inspection"), T("assetTag", "Asset"), T("assetName", "Asset name"), T("siteName", "Site"), T("requirement", "Requirement"), T("authority", "Authority"),
             T("citation", "Citation"), T("state", "State"), D("dueDate", "Due"), D("hardMaxDate", "Hard maximum"), T("status", "Status")],
            SchedulingView, "q.\"rank\", q.\"dueDate\", q.\"number\""),
        new(Calibration, "Calibration due and overdue", Family,
            [T("assetTag", "Instrument tag"), T("assetName", "Instrument"), T("siteName", "Site"), T("status", "Calibration status"), D("nextDue", "Next due"),
             D("lastPerformedOn", "Last calibrated"), T("latestResult", "Latest result")], // Run 15 R8 (FDA-54): latestResult appended
            InventoryView, "rank, next due, tag"),
        new(ClockBreaches, "Clock breaches", Family,
            [T("workOrderNumber", "Work order"), T("workOrderTitle", "Title"), T("siteName", "Site"), T("ruleType", "Clock"), B("regulated", "Regulated"), Dt("breachedAt", "Breached"),
             D("dueDate", "Due"), Dt("satisfiedAt", "Met late"), T("deadlineStatus", "Deadline status"), N("pendingExtensions", "Extension requests pending"),
             B("kpiExcluded", "Excluded from KPIs"), T("subjectKind", "Subject kind"), T("subjectLabel", "Subject")],
            WorkOrdersView, "q.\"breachedAt\" DESC, q.\"workOrderNumber\", q.\"id\""),
        new(Qualifications, "Certificate and qualification expiry", Family,
            [T("person", "Person"), T("qualification", "Qualification"), T("certificateNumber", "Certificate"), D("issuedOn", "Issued"), D("expiresOn", "Expires"), T("status", "Status")],
            QualificationsView, "q.\"rank\", q.\"expiresOn\" NULLS LAST, q.\"person\", q.\"id\"", AllSites: true, OrgWide: true),
        new(PermitRegister, "Permit register (Safety pack)", Family, [], WorkOrdersView, "none", Available: false,
            Reason: "the Safety pack permit register is not built; only work-order permits exist (see Work-order permit expiry).", Module: "Safety pack (Module K/F1)"),
        new(LockoutInspections, "Lockout inspection certificates", Family, [], PackRecordsView, "none", Available: false,
            Reason: "the energy control pack is not on for this organization.", Module: "Safety pack (Module K/F1)"),
        new(Permits, "Work-order permit expiry", Family,
            [T("permitNumber", "Permit"), T("permitType", "Permit type"), B("legallyRequired", "Legally required"), T("workOrderNumber", "Work order"), T("siteName", "Site"),
             Dt("issuedAt", "Issued"), Dt("expiresAt", "Expires"), T("state", "State"), T("cancelReason", "Cancel reason")],
            WorkOrdersView, "q.\"rank\", q.\"expiresAt\", q.\"permitNumber\", q.\"id\""),
        new(OutOfService, "Out-of-service log with return-to-service sign-offs", Family,
            [T("assetTag", "Asset"), T("assetName", "Asset name"), T("siteName", "Site"), Dt("outOfServiceAt", "Out of service"), Dt("returnedAt", "Returned to service"),
             T("reason", "Reason"), T("signoff", "Sign-off"), I("signoffRef", "Sign-off reference"), T("source", "Source")],
            AssetsView, "q.\"outOfServiceAt\" DESC, q.\"assetTag\", q.\"id\""),
        new(LegalHolds, "Records on legal hold", Family,
            [T("state", "State"), T("scopeKind", "Scope"), T("recordType", "Record type"), I("recordId", "Record"), D("dateFrom", "From"), D("dateTo", "To"), T("reason", "Reason"),
             T("placedBy", "Placed by"), Dt("placedAt", "Placed"), T("releasedBy", "Released by"), Dt("releasedAt", "Released"), T("releaseReason", "Release reason")],
            RecordsView, "q.\"placedAt\" DESC, q.\"id\"", AllSites: true, OrgWide: true), // Run 7 CO-R7-7 (S1, ruling RS): records.view at every site, as the legal-holds dataset (RS1)
        new(HoldWorkflow, "Hold workflow items (Module K)", Family, [], RecordsView, "none", Available: false,
            Reason: "custodian notices and release approvals belong to the Module K hold workflow, which is not built; the holds themselves are listed in Records on legal hold.",
            Module: "Module K"),
    ];

    /// <summary>
    /// Run 12 R2c (SAF-49, S25, F508): a report a pack ships (manifest report_definitions) is "Not set up" until a pack that declares it is on
    /// for the organization or one of its sites; then this definition serves it (the permit register of the Safety pack's permit templates).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, ReportDefinition> PackProvided = new Dictionary<string, ReportDefinition>(StringComparer.Ordinal)
    {
        [PermitRegister] = new(PermitRegister, "Permit register (Safety pack)", Family,
            [T("permitNumber", "Permit"), T("permitType", "Permit template"), T("subject", "For"), T("siteName", "Site"), Dt("issuedAt", "Issued"), Dt("expiresAt", "Ends"),
             Dt("cancelledAt", "Cancelled"), T("state", "State"), B("problemsNoted", "Problems noted")],
            WorkOrdersView, "q.\"issuedAt\" DESC, q.\"permitNumber\", q.\"id\"", Module: "Safety pack (Module K/F1)"),
        // Run 12 R3 (SAF-33, RPT-16): the lockout inspection register over the procedure inspection clocks (status from InspectionRegisterRules)
        [LockoutInspections] = new(LockoutInspections, "Lockout inspection certificates", Family,
            // Run 12 R6 (SAF-70 AC6, F917): the machine the procedure covers (asset name; several joined)
            [T("procedureIdentifier", "Procedure"), T("machine", "Machine"), T("siteName", "Site"), T("status", "Status"), D("lastInspectionDate", "Last inspection"), T("nextDue", "Next due"),
             D("hardMaximumDate", "Hard maximum"), T("inspector", "Inspector"), N("openDeviations", "Open deviations")],
            PackRecordsView, "status rank, procedure", Module: "Safety pack (Module K/F1)"),
        // Run 13 R2 (FLT-29 AC6): the certifications of a pack certification type with outcome repair_unnecessary, per certifier and defect group
        [RepairUnnecessaryByCertifier] = new(RepairUnnecessaryByCertifier, "Repair unnecessary by certifier and group", Family, CertifierColumns, PackRecordsView,
            "q.\"certifier\", q.\"group\", q.\"id\"", Module: "Fleet pack"),
    };

    /// <summary>
    /// Run 15 Gate 4 (D20, FDA-54-AC1; spec R8 3.6, RR25): the formula text and definition version a CORE compliance report states, shown in the
    /// list item and the run answer (and opening the CSV export) the way a pack definition's are. The text says what is counted, in plain words,
    /// from the code that counts it (CalibrationAsync and the status function InstrumentCalibrationStatus); no regulation text and no verdict.
    /// Only reports whose rule can be stated from the code carry one; the others stay null (a later definition change bumps the version).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string Formula, string Version)> CoreTexts = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        [Calibration] = (
            "One row per measuring instrument (not disposed) at the sites you can read. Calibration status comes from the instrument's approved "
            + "calibration records: never calibrated when it has none; overdue when the latest approved record of either kind (calibration or accuracy "
            + "check) has the result fail, when the latest approved calibration has no next due date, or when that next due date is before the site's "
            + "today; due soon when the next due date is within the warning days of the rule inventory.calibration warn_days; current otherwise. "
            + "Next due and latest result (pass, fail or adjusted) are read from the latest approved record; last calibrated is the latest performed "
            + "date of an approved record. The counts cover every instrument in scope, not only the rows shown.",
            "1"),
    };

    /// <summary>Run 15 Gate 4 (D20): a core report's run answer with the formula text and definition version it states (unchanged when none).</summary>
    private static ReportRunResult WithCoreTexts(ReportRunResult result) =>
        CoreTexts.TryGetValue(result.Code, out var t) ? result with { FormulaText = t.Formula, DefinitionVersion = t.Version } : result;

    /// <summary>The definition in force for the organization: a pack-provided report becomes available while a pack declaring it is on.</summary>
    /// <remarks>Run 12 R3 (RPT-06-AC6): the declared codes come from the Config module (IDeclaredReports); Reporting reads no switch itself.</remarks>
    private async Task<ReportDefinition> InForceAsync(ReportDefinition d, CancellationToken ct)
    {
        if (d.Available || !PackProvided.TryGetValue(d.Code, out var provided)) return d;
        return (await declared.CodesAsync(ct)).Contains(d.Code) ? provided : d;
    }

    /// <summary>The allow-listed queries (constant text; site-local "today" from @now and the record's zone).</summary>
    private static readonly Dictionary<string, ReportSql> Queries = new(StringComparer.Ordinal)
    {
        [Pm] = new("""
            SELECT c.id AS "id", i.site_id AS "siteId", s.name AS "siteName", ps.number AS "pmNumber", ps.name AS "pmName", a.tag AS "assetTag",
                   c.due_local_date AS "dueDate", c.completed_local_date AS "completedDate", c.outcome AS "outcome", c.late_days AS "lateDays",
                   c.grace_days_applied AS "graceDays", c.regulated AS "regulated", c.kpi_definition_version AS "definitionVersion"
            FROM app.pm_cycle c
            JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
            JOIN app.pm_schedule ps ON ps.org_id = c.org_id AND ps.id = c.pm_schedule_id
            LEFT JOIN app.asset a ON a.org_id = i.org_id AND a.id = i.asset_id
            LEFT JOIN app.location_node s ON s.org_id = i.org_id AND s.id = i.site_id
            WHERE (@from IS NULL OR c.due_local_date >= @from) AND (@to IS NULL OR c.due_local_date <= @to)
            """,
            """jsonb_build_object('cycles', count(*), 'regulated', count(*) FILTER (WHERE q."regulated"), 'late', count(*) FILTER (WHERE q."lateDays" > 0))"""),
        [Inspections] = new("""
            SELECT ii.id AS "id", ii.site_id AS "siteId", s.name AS "siteName", ii.number AS "number", a.tag AS "assetTag", a.name AS "assetName",
                   ii.requirement_name AS "requirement", ii.authority AS "authority", ii.citation AS "citation", ii.state AS "state", ii.due_local_date AS "dueDate",
                   ii.hard_max_local_date AS "hardMaxDate",
                   CASE WHEN ii.hard_max_local_date < (@now AT TIME ZONE ii.site_tz_id)::date THEN 'overdue, past hard maximum'
                        WHEN ii.due_local_date < (@now AT TIME ZONE ii.site_tz_id)::date THEN 'overdue'
                        WHEN ii.due_local_date = (@now AT TIME ZONE ii.site_tz_id)::date THEN 'due today'
                        ELSE 'upcoming' END AS "status",
                   CASE WHEN ii.due_local_date < (@now AT TIME ZONE ii.site_tz_id)::date THEN 0
                        WHEN ii.due_local_date = (@now AT TIME ZONE ii.site_tz_id)::date THEN 1 ELSE 2 END AS "rank"
            FROM app.inspection_instance ii
            LEFT JOIN app.asset a ON a.org_id = ii.org_id AND a.id = ii.asset_id
            LEFT JOIN app.location_node s ON s.org_id = ii.org_id AND s.id = ii.site_id
            WHERE ii.state IN ('due', 'scheduled')
              AND (@from IS NULL OR ii.due_local_date >= @from) AND (@to IS NULL OR ii.due_local_date <= @to)
            """,
            """
            jsonb_build_object(
              'overdue', count(*) FILTER (WHERE q."state" IN ('due', 'scheduled') AND q."due" < q."today"),
              'pastHardMaximum', count(*) FILTER (WHERE q."state" IN ('due', 'scheduled') AND q."hardMax" < q."today"),
              'dueToday', count(*) FILTER (WHERE q."state" IN ('due', 'scheduled') AND q."due" = q."today"),
              'upcoming', count(*) FILTER (WHERE q."state" IN ('due', 'scheduled') AND q."due" > q."today"),
              'passed', count(*) FILTER (WHERE q."state" = 'passed'),
              'failed', count(*) FILTER (WHERE q."state" = 'failed'))
            """,
            """
            SELECT ii.site_id AS "siteId", ii.state AS "state", ii.due_local_date AS "due", ii.hard_max_local_date AS "hardMax",
                   (@now AT TIME ZONE ii.site_tz_id)::date AS "today"
            FROM app.inspection_instance ii
            WHERE (@from IS NULL OR ii.due_local_date >= @from) AND (@to IS NULL OR ii.due_local_date <= @to)
            """),
        // Run 12 RF D (r3 item 1, RS scope): a pack-record clock row only for pack_records.view at its site and a visible record type (PackRecordRowScope)
        [ClockBreaches] = new("""
            SELECT k.id AS "id", coalesce(w.site_id, pr.site_id) AS "siteId", s.name AS "siteName", w.number AS "workOrderNumber", w.title AS "workOrderTitle", k.rule_type AS "ruleType",
                   k.regulated AS "regulated", k.breached_at AS "breachedAt", k.due_local_date AS "dueDate", k.satisfied_at AS "satisfiedAt",
                   k.deadline_status AS "deadlineStatus",
                   (SELECT count(*) FROM app.work_order_clock_extension x WHERE x.org_id = k.org_id AND x.clock_id = k.id AND x.status = 'requested')::int AS "pendingExtensions",
                   coalesce(w.kpi_excluded, false) AS "kpiExcluded",
                   CASE WHEN w.id IS NOT NULL THEN 'work_order' ELSE k.subject_kind END AS "subjectKind",
                   coalesce(w.number, pr.fields ->> 'identifier', pr.title) AS "subjectLabel"
            FROM app.work_order_clock k
            LEFT JOIN app.work_order w ON w.org_id = k.org_id AND w.id = k.work_order_id
            LEFT JOIN app.review_task rt ON rt.org_id = k.org_id AND k.subject_kind = 'review_task' AND rt.id = k.subject_id
            LEFT JOIN app.pack_record pr ON pr.org_id = k.org_id AND rt.subject_kind = 'pack_record' AND pr.id = rt.subject_id
            LEFT JOIN app.location_node s ON s.org_id = k.org_id AND s.id = coalesce(w.site_id, pr.site_id)
            WHERE k.breached_at IS NOT NULL AND (w.id IS NOT NULL OR pr.id IS NOT NULL)
              AND (pr.id IS NULL OR ((@pr_all OR pr.site_id = ANY(@pr_sites))
                   AND NOT EXISTS (SELECT 1 FROM rules.record_type prt WHERE prt.id = pr.record_type_id AND prt.code = ANY(@pr_hidden))))
              AND (@from IS NULL OR (k.breached_at AT TIME ZONE coalesce(k.site_tz_id, 'UTC'))::date >= @from)
              AND (@to IS NULL OR (k.breached_at AT TIME ZONE coalesce(k.site_tz_id, 'UTC'))::date <= @to)
            """,
            """
            jsonb_build_object('breaches', count(*), 'regulated', count(*) FILTER (WHERE q."regulated"), 'metLate', count(*) FILTER (WHERE q."satisfiedAt" IS NOT NULL),
              'pendingExtensions', coalesce(sum(q."pendingExtensions"), 0), 'excluded', count(*) FILTER (WHERE q."kpiExcluded"))
            """),
        [Qualifications] = new("""
            SELECT ql.id AS "id", NULL::uuid AS "siteId", u.full_name AS "person", t.name AS "qualification", ql.certificate_number AS "certificateNumber",
                   ql.issued_on AS "issuedOn", ql.expires_on AS "expiresOn",
                   CASE WHEN ql.status = 'revoked' THEN 'revoked' WHEN ql.expires_on < @today THEN 'expired' ELSE 'expiring' END AS "status",
                   CASE WHEN ql.status = 'revoked' THEN 2 WHEN ql.expires_on < @today THEN 0 ELSE 1 END AS "rank"
            FROM app.qualification ql
            JOIN app.app_user u ON u.org_id = ql.org_id AND u.id = ql.user_id
            JOIN app.qualification_type t ON t.org_id = ql.org_id AND t.id = ql.qualification_type_id
            WHERE ql.status = 'revoked' OR (ql.expires_on IS NOT NULL AND ql.expires_on <= @today + @window)
            """,
            """
            jsonb_build_object('expired', count(*) FILTER (WHERE q."status" = 'expired'), 'expiring', count(*) FILTER (WHERE q."status" = 'expiring'),
              'revoked', count(*) FILTER (WHERE q."status" = 'revoked'))
            """),
        [Permits] = new("""
            SELECT p.id AS "id", coalesce(w.site_id, p.site_id) AS "siteId", s.name AS "siteName", p.permit_number AS "permitNumber", t.name AS "permitType", t.legally_required AS "legallyRequired",
                   w.number AS "workOrderNumber", p.issued_at AS "issuedAt", p.expires_at AS "expiresAt",
                   CASE WHEN p.status = 'current' THEN 'expiring within the window'
                        WHEN p.status = 'expired' AND w.status = 'in_progress' THEN 'expired while in progress'
                        WHEN p.status = 'expired' THEN 'expired' ELSE 'cancelled' END AS "state",
                   CASE WHEN p.status = 'current' THEN 0 WHEN p.status = 'expired' THEN 1 ELSE 2 END AS "rank",
                   p.cancel_reason AS "cancelReason"
            FROM app.work_order_permit p
            LEFT JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id -- Run 9 R5 (K533): a permit without a work order is listed by its own site
            JOIN app.permit_template t ON t.org_id = p.org_id AND t.id = p.permit_template_id
            LEFT JOIN app.location_node s ON s.org_id = p.org_id AND s.id = coalesce(w.site_id, p.site_id)
            WHERE (p.status = 'current' AND p.expires_at <= @now + make_interval(hours => @hours)) OR p.status IN ('expired', 'cancelled')
            """,
            """
            jsonb_build_object('expiring', count(*) FILTER (WHERE q."rank" = 0), 'expiredInProgress', count(*) FILTER (WHERE q."state" = 'expired while in progress'),
              'expired', count(*) FILTER (WHERE q."rank" = 1), 'cancelled', count(*) FILTER (WHERE q."rank" = 2))
            """),
        // Run 12 R2c (SAF-49, S25): the permits of the Safety pack's permit templates (issued), with problems noted (problems_noted entries)
        [PermitRegister] = new("""
            SELECT p.id AS "id", coalesce(w.site_id, p.site_id) AS "siteId", s.name AS "siteName", p.permit_number AS "permitNumber", t.name AS "permitType",
                   coalesce(w.number, a.name, ln.name) AS "subject", p.issued_at AS "issuedAt", p.expires_at AS "expiresAt", p.cancelled_at AS "cancelledAt", p.status AS "state",
                   EXISTS (SELECT 1 FROM app.permit_field_entry e WHERE e.org_id = p.org_id AND e.work_order_permit_id = p.id AND e.field_key = 'problems_noted') AS "problemsNoted"
            FROM app.work_order_permit p
            JOIN app.permit_template t ON t.org_id = p.org_id AND t.id = p.permit_template_id
            LEFT JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id
            LEFT JOIN app.asset a ON a.org_id = p.org_id AND p.subject_kind = 'asset' AND a.id = p.subject_id
            LEFT JOIN app.location_node ln ON ln.org_id = p.org_id AND p.subject_kind = 'location_node' AND ln.id = p.subject_id
            LEFT JOIN app.location_node s ON s.org_id = p.org_id AND s.id = coalesce(w.site_id, p.site_id)
            WHERE t.pack_id IS NOT NULL AND p.issued_at IS NOT NULL
            """,
            """jsonb_build_object('permits', count(*), 'problems', count(*) FILTER (WHERE q."problemsNoted"), 'cancelled', count(*) FILTER (WHERE q."state" = 'cancelled'))"""),
        // Run 13 R2 (FLT-29 AC6): per certifier and group (the defect entry of the certified hold), within from..to of the site-local certification date
        [RepairUnnecessaryByCertifier] = new("""
            SELECT min(c.id::text)::uuid AS "id", c.site_id AS "siteId", sn.name AS "siteName", u.full_name AS "certifier", c.certifier_user_id AS "certifierUserId",
                   e.fields ->> 'group_code' AS "group", count(*)::int AS "count",
                   count(*) FILTER (WHERE EXISTS (SELECT 1 FROM audit.audit_event a WHERE a.org_id = c.org_id AND a.entity_id = e.id
                     AND a.new_value ->> 'certification_id' = c.id::text AND a.new_value ->> 'small_fleet_exception' = 'true'))::int AS "exceptionCount"
            FROM app.certification c
            JOIN app.hold h ON h.org_id = c.org_id AND h.id = c.subject_id AND c.subject_type = 'hold'
            JOIN app.pack_record_entry e ON e.org_id = h.org_id AND e.id = h.source_ref_id AND e.entry_kind = 'defect'
            JOIN app.app_user u ON u.org_id = c.org_id AND u.id = c.certifier_user_id
            JOIN app.site st ON st.org_id = c.org_id AND st.id = c.site_id
            LEFT JOIN app.location_node sn ON sn.org_id = c.org_id AND sn.id = c.site_id
            WHERE c.outcome = 'repair_unnecessary'
              AND (@from::date IS NULL OR (c.certified_at AT TIME ZONE st.time_zone)::date >= @from::date)
              AND (@to::date IS NULL OR (c.certified_at AT TIME ZONE st.time_zone)::date <= @to::date)
            GROUP BY c.site_id, sn.name, u.full_name, c.certifier_user_id, e.fields ->> 'group_code'
            """,
            """jsonb_build_object('rows', count(*), 'certifications', coalesce(sum(q."count"), 0))"""),
        [OutOfService] = new("""
            SELECT e.id AS "id", st.site_id AS "siteId", sn.name AS "siteName", a.tag AS "assetTag", a.name AS "assetName", e.effective_at AS "outOfServiceAt",
                   r.effective_at AS "returnedAt", e.reason_text AS "reason", r.signoff_ref AS "signoffRef",
                   CASE WHEN r.id IS NULL THEN 'still out of service' WHEN r.signoff_ref IS NULL THEN 'no sign-off recorded' ELSE 'sign-off recorded' END AS "signoff",
                   e.source AS "source", e.work_order_id AS "workOrderId"
            FROM app.asset_status_event e
            JOIN app.asset a ON a.org_id = e.org_id AND a.id = e.asset_id
            LEFT JOIN LATERAL (
              SELECT n.id, n.effective_at, n.signoff_ref FROM app.asset_status_event n
              WHERE n.org_id = e.org_id AND n.asset_id = e.asset_id AND n.from_status = 'out_of_service' AND n.effective_at > e.effective_at
                AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = n.org_id AND x.supersedes_event_id = n.id)
              ORDER BY n.effective_at LIMIT 1) r ON true
            LEFT JOIN LATERAL (
              SELECT c.ancestor_id AS site_id FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
              WHERE c.org_id = e.org_id AND c.descendant_id = coalesce(e.location_id_at_time, a.location_id)
              ORDER BY c.depth LIMIT 1) st ON true
            LEFT JOIN app.location_node sn ON sn.org_id = e.org_id AND sn.id = st.site_id
            WHERE e.to_status = 'out_of_service'
              AND NOT EXISTS (SELECT 1 FROM app.asset_status_event x WHERE x.org_id = e.org_id AND x.supersedes_event_id = e.id)
              AND (@from IS NULL OR e.effective_at >= @from) AND (@to IS NULL OR e.effective_at < @to + 1)
            """,
            """
            jsonb_build_object('intervals', count(*), 'open', count(*) FILTER (WHERE q."returnedAt" IS NULL),
              'noSignoff', count(*) FILTER (WHERE q."signoff" = 'no sign-off recorded'))
            """),
        [LegalHolds] = new("""
            SELECT h.id AS "id", NULL::uuid AS "siteId", CASE WHEN h.released_at IS NULL THEN 'active' ELSE 'released' END AS "state", h.scope_kind AS "scopeKind",
                   rt.name AS "recordType", h.scope_record_id AS "recordId", h.date_from AS "dateFrom", h.date_to AS "dateTo", h.reason AS "reason",
                   pu.full_name AS "placedBy", h.placed_at AS "placedAt", ru.full_name AS "releasedBy", h.released_at AS "releasedAt", h.release_reason AS "releaseReason"
            FROM rules.legal_hold h
            LEFT JOIN rules.record_type rt ON rt.id = h.scope_record_type_id
            LEFT JOIN app.app_user pu ON pu.org_id = h.org_id AND pu.id = h.placed_by
            LEFT JOIN app.app_user ru ON ru.org_id = h.org_id AND ru.id = h.released_by
            """,
            """jsonb_build_object('active', count(*) FILTER (WHERE q."state" = 'active'), 'released', count(*) FILTER (WHERE q."state" = 'released'))"""),
    };

    // ------------------------------------------------------------------------------------------------ list and run

    /// <summary>GET /reports/compliance: the definitions whose source verb the caller holds (every site for a personal-data report).</summary>
    public async Task<IReadOnlyList<ComplianceReportListItem>> ListAsync(CancellationToken ct)
    {
        await runner.VisibleAsync(All[0], ct); // warms the caller's access
        var list = new List<ComplianceReportListItem>();
        foreach (var listed in All)
        {
            var d = await InForceAsync(listed, ct);
            if (!await runner.VisibleAsync(d, ct)) continue;
            var core = CoreTexts.TryGetValue(d.Code, out var t) ? t : default((string Formula, string Version)?);
            list.Add(new ComplianceReportListItem(d.Code, d.Title, d.Available, d.Available ? null : "Not set up: " + d.Reason, d.Module, d.SourceArea, d.SourceVerb)
            {
                FormulaText = core?.Formula, DefinitionVersion = core?.Version, // Run 15 Gate 4 (D20, FDA-54-AC1)
            });
        }

        // Run 13 R3 (FLT-18, FLT-40): the pack definitions served by source (their code and title are pack data) while their pack is on
        foreach (var (d, source) in await packSources.DefinitionPairsAsync(ct))
        {
            // Run 14 R7 (REF-67): the list item carries the formula and the rules the pack states
            var (formula, rules) = PackSourceReports.TextsOf(source);
            if (await runner.VisibleAsync(d, ct))
                list.Add(new ComplianceReportListItem(d.Code, d.Title, true, null, d.Module, d.SourceArea, d.SourceVerb)
                {
                    FormulaText = formula, RulesText = rules, DefinitionVersion = PackSourceReports.VersionOf(source), // Run 15 R8 (FDA-54): the definition version beside the formula
                });
        }

        return list;
    }

    /// <summary>Run 12 R6 (SAF-70 AC6, D12): whether <paramref name="code"/> is a compliance report (served by /reports/{code}/rows and export.csv too).</summary>
    public static bool Knows(string code) => All.Any(d => d.Code == code) || PackOnly.Contains(code);

    /// <summary>Run 13 R3 (FLT-18, FLT-40): a compliance report code, a pack definition served by source included.</summary>
    public async Task<bool> KnowsAsync(string code, CancellationToken ct) => Knows(code) || await packSources.DefinitionAsync(code, ct) is not null;

    /// <summary>Run 13 R2 (FLT-29 AC6): pack-provided reports kept out of the compliance catalog list (served by code while a pack that declares them is on).</summary>
    private static readonly string[] PackOnly = [RepairUnnecessaryByCertifier];

    /// <summary>
    /// Run 12 R6 (SAF-70 AC6, D12): GET /reports/{code}/export.csv of a compliance report: every row of the live run (the same access, site
    /// scope and row cap as the screen: the pages of <see cref="RunAsync"/> read to the end), the visible columns as the header, and one
    /// reporting.export.created (report code, row count, format csv) before the file streams. "Not set up" and refusals answer as the run.
    /// </summary>
    public async Task<CsvStream> ExportAsync(string code, Guid? siteId, CancellationToken ct, DateOnly? from = null, DateOnly? to = null)
    {
        await packSources.EnsureExportAsync(code, siteId, ct); // Run 13b R2 (HCF-28-AC3): a source's own export verb
        const int pageSize = int.MaxValue; // the runner caps a page at its maximum page size
        var first = await RunAsync(code, new ReportQuery(siteId, from, to, 1, pageSize), ct);
        if (!first.Available) throw new CodedException(422, ReportingErrors.ReportNotAvailable, first.Notice ?? "Not set up.");
        var rows = new List<JsonObject>(first.Rows);
        for (var page = 2; rows.Count < Math.Min(first.Total, first.MaxRows) && first.Rows.Count > 0; page++)
        {
            var next = await RunAsync(code, new ReportQuery(siteId, from, to, page, pageSize), ct);
            if (next.Rows.Count == 0) break;
            rows.AddRange(next.Rows);
        }

        await audit.WriteAsync(new Wrenchwell.Modules.Audit.Contracts.AuditEntry(ReportingEvents.ExportCreated, ReportingEntityTypes.Export, Ids.New(), null,
            new { report_code = first.Code, dataset = Family, filter = new JsonObject { ["siteId"] = siteId?.ToString() }.ToJsonString(), row_count = rows.Count, format = "csv" }), ct);
        var columns = first.Columns;
        var lines = rows.Select(r => (IReadOnlyList<object?>)[.. columns.Select(c => Cell(r[c.Key]))]).ToList();
        return new CsvStream($"{first.Code}-{clock.UtcNow.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)}", [.. columns.Select(c => c.Label)],
            CsvStream.FromList(lines), first.Truncated ? "The export holds the first rows up to the row cap." : null)
        {
            // Run 14 R7 (REF-67): a definition that states its formula and rules opens the file with them (the first line begins "Formula:")
            Preamble = first.FormulaText is null && first.RulesText is null ? null
                : [.. new[] { first.FormulaText is { } f ? "Formula: " + f : null, first.RulesText is { } r ? "Rules: " + r : null }.OfType<string>()],
        };
    }

    private static object? Cell(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<decimal>(out var d) => d,
        JsonValue v when v.TryGetValue<Guid>(out var g) => g.ToString(),
        JsonValue v when v.TryGetValue<DateOnly>(out var day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<DateTimeOffset>(out var at) => at.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        _ => node.ToJsonString(),
    };

    public async Task<ReportRunResult> RunAsync(string code, ReportQuery q, CancellationToken ct)
    {
        // Run 13 R3 (FLT-18, FLT-40): a pack definition served by source
        if (!Knows(code) && await packSources.DefinitionAsync(code, ct) is { } pack) return await packSources.RunAsync(pack.Definition, pack.Declared, q, ct);
        var def = PackOnly.Contains(code)
            ? ((await declared.CodesAsync(ct)).Contains(code) ? PackProvided[code] : throw new NotFoundException("Report"))
            : await InForceAsync(All.FirstOrDefault(d => d.Code == code) ?? throw new NotFoundException("Report"), ct);
        DatasetScope scope;
        try
        {
            scope = await runner.AuthorizeAsync(def, q.SiteId, ct, catalogRule: !PackProvided.ContainsKey(def.Code));
        }
        catch (DomainException e) when ((e is ForbiddenException || e is CodedException { Status: 403 }) && PackOnly.Contains(def.Code) && q.SiteId is not null)
        {
            // Run 13 R2 (FLT-29 AC6, RS isolation): a site the caller cannot read the report's source at is the unknown site
            throw new NotFoundException("Site");
        }
        if (def.Code == Calibration) return WithCoreTexts(await CalibrationAsync(def, q, scope, ct)); // Run 15 Gate 4 (D20, FDA-54-AC1)
        if (def.Code == LockoutInspections) return await InspectionRegisterAsync(def, q, scope, ct);
        var extra = new Dictionary<string, object?>();
        if (def.Code == Qualifications)
        {
            extra["today"] = await BusinessDate.TodayAsync(db, ct);
            extra["window"] = await rules.IntAsync(IdentityRules, QualificationExpiringDays, ct);
        }
        else if (def.Code == Permits)
        {
            extra["hours"] = await rules.IntAsync(ComplianceRules, PermitExpiringHours, ct);
        }
        else if (def.Code == ClockBreaches)
        {
            // Run 12 RF D (r3 item 1, RS scope): a pack-record clock row only for pack_records.view at its site and a visible record type
            foreach (var (k, v) in PackRecordRowScope.Values(await PackRecordRowScope.OfAsync(gate, visibility, ct))) extra[k] = v;
        }

        var result = await runner.RunSqlAsync(def, Queries[def.Code], q, scope, extra, ct);
        if (def.Code == Pm) result = result with { Summary = await PmSummaryAsync(result.Summary, q.SiteId, ct) };
        return result;
    }

    /// <summary>
    /// The PM schedule performance percentage is the pm.compliance KPI (RPT-09: the same fact) under the definition version in force, read
    /// LIVE through the KPI service (no second derivation here); absent with the reason when the KPI is not computable for the caller.
    /// </summary>
    private async Task<JsonObject?> PmSummaryAsync(JsonObject? counts, Guid? siteId, CancellationToken ct)
    {
        var summary = counts ?? [];
        try
        {
            var live = await kpis.LiveAsync(KpiCodes.PmCompliance, siteId, ct);
            summary["kpi"] = KpiCodes.PmCompliance;
            summary["percent"] = live.Value;
            summary["reasonCode"] = live.ReasonCode;
            summary["versionNo"] = live.VersionNo;
            summary["excluded"] = live.Excluded.DeepClone();
            summary["live"] = true;
        }
        catch (DomainException ex)
        {
            summary["kpi"] = KpiCodes.PmCompliance;
            summary["percent"] = null;
            summary["reasonCode"] = Run6ReportingValues.ReasonNotAvailable;
            summary["reason"] = ex.Message;
        }

        return summary;
    }

    /// <summary>
    /// Calibration due and overdue (RPT-15 report 3): one row per measuring instrument in scope with its status from the status function (the
    /// same source as the asset detail), never-calibrated first, then overdue, due soon and current (D24, RS11), then next due and tag. The
    /// counts are of every instrument in scope (independent of the screen list's cap).
    /// </summary>
    private async Task<ReportRunResult> CalibrationAsync(ReportDefinition def, ReportQuery q, DatasetScope scope, CancellationToken ct)
    {
        var all = scope.Sites is null;
        var siteIds = scope.Sites?.ToArray() ?? [];
        var instruments = await db.Database.SqlQuery<InstrumentFact>($"""
            SELECT a.id AS "Id", a.tag AS "Tag", a.name AS "Name", st.site_id AS "SiteId", sn.name AS "SiteName",
                   (SELECT r.next_due FROM app.calibration_record r WHERE r.org_id = a.org_id AND r.asset_id = a.id AND r.state = 'approved'
                    ORDER BY r.performed_on DESC, r.approved_at DESC LIMIT 1) AS "NextDue",
                   (SELECT max(r.performed_on) FROM app.calibration_record r WHERE r.org_id = a.org_id AND r.asset_id = a.id AND r.state = 'approved') AS "LastPerformedOn",
                   (SELECT r.result FROM app.calibration_record r WHERE r.org_id = a.org_id AND r.asset_id = a.id AND r.state = 'approved'
                    ORDER BY r.performed_on DESC, r.approved_at DESC LIMIT 1) AS "LatestResult"
            FROM app.asset a
            JOIN LATERAL (
              SELECT c.ancestor_id AS site_id FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
              WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id ORDER BY c.depth LIMIT 1) st ON true
            LEFT JOIN app.location_node sn ON sn.org_id = a.org_id AND sn.id = st.site_id
            WHERE a.measuring_instrument AND a.status <> 'disposed'
              AND ({all} OR st.site_id = ANY({siteIds}))
            """).ToListAsync(ct);
        if (q.SiteId is { } only) instruments = instruments.Where(i => i.SiteId == only).ToList();
        var statuses = await calibration.StatusAsync(instruments.Select(i => i.Id).ToList(), ct);
        int Rank(string s) => s switch
        {
            CalibrationStatuses.Never => 0,
            CalibrationStatuses.Overdue => 1,
            CalibrationStatuses.DueSoon => 2,
            _ => 3,
        };

        var rows = instruments.Select(i => (i, Status: statuses.GetValueOrDefault(i.Id, CalibrationStatuses.Never)))
            .OrderBy(x => Rank(x.Status)).ThenBy(x => x.i.NextDue is not null).ThenBy(x => x.i.NextDue).ThenBy(x => x.i.Tag, StringComparer.Ordinal)
            .Select(x => new JsonObject
            {
                ["id"] = x.i.Id, ["siteId"] = x.i.SiteId, ["assetTag"] = x.i.Tag, ["assetName"] = x.i.Name, ["siteName"] = x.i.SiteName, ["status"] = x.Status.Replace('_', ' '),
                ["nextDue"] = x.i.NextDue?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["lastPerformedOn"] = x.i.LastPerformedOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["latestResult"] = x.i.LatestResult, // Run 15 R8 (FDA-54, spec 3.6 report 1): the latest approved result (pass, fail, adjusted), additive
            }).ToList();
        // Run 15 R8 (FDA-54): the additive result filter (text column; an unknown value lists nothing)
        if (q.Filters?.GetValueOrDefault("result") is { Length: > 0 } wanted) rows = [.. rows.Where(r => (string?)r["latestResult"] == wanted)];
        var summary = new JsonObject
        {
            ["never"] = statuses.Values.Count(s => s == CalibrationStatuses.Never) + instruments.Count(i => !statuses.ContainsKey(i.Id)),
            ["overdue"] = statuses.Values.Count(s => s == CalibrationStatuses.Overdue),
            ["dueSoon"] = statuses.Values.Count(s => s == CalibrationStatuses.DueSoon),
            ["current"] = statuses.Values.Count(s => s == CalibrationStatuses.Current),
        };
        return await runner.RunRowsAsync(def, q, scope, rows, summary, ct);
    }

    /// <summary>
    /// Run 12 R3 (SAF-33-AC1, RPT-16; spec 3.6): one row per procedure with an inspection clock (the open review task of the clock template
    /// safety.proc_inspection on a header of the procedure) in the caller's site scope: its status from <see cref="InspectionRegisterRules"/>
    /// (the one derivation, evaluated on the site's calendar), the last certified inspection's date and inspector, the next due (for a marked
    /// procedure "when used, maximum" the hard maximum), the hard maximum and the open deviations; overdue first, then the precedence order.
    /// </summary>
    private async Task<ReportRunResult> InspectionRegisterAsync(ReportDefinition def, ReportQuery q, DatasetScope scope, CancellationToken ct)
    {
        var all = scope.Sites is null;
        var siteIds = scope.Sites?.ToArray() ?? [];
        var clockCode = InspectionRegisterCodes.ClockTemplate;
        var useCode = InspectionRegisterCodes.UseTemplate;
        var tasks = await db.Database.SqlQuery<RegisterTask>($"""
            SELECT t.id AS "TaskId", t.site_id AS "SiteId", rl.target_id AS "RevisionId", r.document_id AS "DocumentId", tt.code AS "TemplateCode", k.due_local_date AS "Due",
                   coalesce(k.site_tz_id, st.time_zone, 'UTC') AS "Zone", coalesce((SELECT max(x) FROM unnest(v.warn_lead_days) x), 0) AS "Lead", sn.name AS "SiteName"
            FROM app.review_task t
            JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            JOIN app.work_order_clock k ON k.org_id = t.org_id AND k.id = t.clock_id
            LEFT JOIN app.clock_template_version v ON v.org_id = k.org_id AND v.id = k.clock_template_version_id
            JOIN app.pack_record_link rl ON rl.org_id = t.org_id AND rl.pack_record_id = t.subject_id AND rl.link_kind = 'document_revision'
            JOIN app.document_revision r ON r.org_id = rl.org_id AND r.id = rl.target_id
            LEFT JOIN app.site st ON st.org_id = t.org_id AND st.id = t.site_id
            LEFT JOIN app.location_node sn ON sn.org_id = t.org_id AND sn.id = t.site_id
            WHERE t.state = 'open' AND t.subject_kind = 'pack_record' AND tt.clock_template_code = {clockCode} AND k.due_local_date IS NOT NULL
              AND ({all} OR t.site_id = ANY({siteIds}))
            """).ToListAsync(ct);
        if (q.SiteId is { } requested) tasks = tasks.Where(t => t.SiteId == requested).ToList();
        var docs = tasks.Select(t => t.DocumentId).Distinct().ToList();
        var identifiers = await R12Procedures.IdentifiersAsync(db, docs, ct);
        // Run 12 R6 (SAF-70 AC6, F917): the machine column: the assets each procedure covers (open document links to an asset, and the
        // document's own asset), names in order
        var machines = (await (from l in db.Set<DocumentLink>().AsNoTracking()
                               join a in db.Set<Asset>().AsNoTracking() on l.TargetId equals a.Id
                               where docs.Contains(l.DocumentId) && l.TargetKind == "asset" && l.EndedAt == null
                               select new { l.DocumentId, a.Name })
                .Concat(from d in db.Set<Document>().AsNoTracking()
                        join a in db.Set<Asset>().AsNoTracking() on d.AssetId equals (Guid?)a.Id
                        where docs.Contains(d.Id)
                        select new { DocumentId = d.Id, a.Name }).ToListAsync(ct))
            .GroupBy(m => m.DocumentId)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(m => m.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)));
        // Run 12 RF D (r3 item 2, RS scope): the inspections, markers and open deviations are read in SQL only at the caller's sites and the
        // requested site, and each row takes them only from its own site (never another site's date, inspector or deviation count)
        var only = q.SiteId;
        var inspections = await (from p in db.Set<PackRecord>().AsNoTracking()
                                 join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                 where t.Code == InspectionRegisterCodes.InspectionType && (all || siteIds.Contains(p.SiteId)) && (only == null || p.SiteId == only)
                                 select new { p.Id, p.SiteId, p.Fields, p.LockedAt }).ToListAsync(ct);
        var markers = await (from p in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                             where t.Code == InspectionRegisterCodes.MarkerType && p.Status == "active" && (all || siteIds.Contains(p.SiteId)) && (only == null || p.SiteId == only)
                             select new { p.SiteId, p.Fields }).ToListAsync(ct);
        var inspectionIds = inspections.Select(i => i.Id).ToList();
        var openDeviations = await db.Set<PackRecordEntry>().AsNoTracking()
            .Where(e => e.EntryKind == InspectionRegisterCodes.DeviationKind && e.Status == "open" && inspectionIds.Contains(e.PackRecordId))
            .GroupBy(e => e.PackRecordId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        static string? Field(string json, string key) => System.Text.Json.Nodes.JsonNode.Parse(json)?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var byDoc = inspections.Select(i => (i.Id, i.SiteId, Doc: Field(i.Fields, InspectionRegisterCodes.FieldProcedure), i.Fields, i.LockedAt)).ToList();
        var marked = markers.Select(m => (m.SiteId, Doc: Field(m.Fields, InspectionRegisterCodes.FieldProcedure))).Where(m => m.Doc is not null).ToHashSet();
        var people = byDoc.Select(i => Field(i.Fields, InspectionRegisterCodes.FieldPerformedBy)).OfType<string>().Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var rows = new List<(int Rank, string Identifier, JsonObject Row)>();
        foreach (var g in tasks.GroupBy(t => (t.DocumentId, t.SiteId)))
        {
            var main = g.FirstOrDefault(t => t.TemplateCode != useCode) ?? g.First();
            var doc = g.Key.DocumentId.ToString();
            var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, main.Zone);
            var certified = byDoc.Where(i => i.Doc == doc && i.SiteId == g.Key.SiteId && i.LockedAt != null)
                .Select(i => (i.Id, i.Fields, At: DateTimeOffset.TryParse(Field(i.Fields, InspectionRegisterCodes.FieldOccurredAt), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : (DateTimeOffset?)null))
                .Where(i => i.At is not null).OrderByDescending(i => i.At).ToList();
            var last = certified.FirstOrDefault();
            var hasMarker = marked.Contains((g.Key.SiteId, doc));
            var useOpen = g.Any(t => t.TemplateCode == useCode);
            var status = InspectionRegisterRules.Status(new InspectionRegisterFacts(today, main.Due, certified.Count > 0, hasMarker, useOpen, main.Lead));
            var due = main.Due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var inspector = last.Fields is { } lf && Guid.TryParse(Field(lf, InspectionRegisterCodes.FieldPerformedBy), out var pid) ? names.GetValueOrDefault(pid) : null;
            var deviations = byDoc.Where(i => i.Doc == doc && i.SiteId == g.Key.SiteId).Sum(i => openDeviations.GetValueOrDefault(i.Id));
            var identifier = identifiers.GetValueOrDefault(g.Key.DocumentId) ?? string.Empty;
            rows.Add((InspectionRegisterRules.Rank(status), identifier, new JsonObject
            {
                ["id"] = g.Key.DocumentId, ["siteId"] = g.Key.SiteId, ["siteName"] = main.SiteName, ["procedureIdentifier"] = identifier,
                ["machine"] = machines.GetValueOrDefault(g.Key.DocumentId), ["status"] = status,
                ["lastInspectionDate"] = last.At is { } la ? SiteDateMath.ToSiteLocalDate(la, main.Zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null,
                ["nextDue"] = status == InspectionRegisterStatuses.EventTriggered ? $"when used, maximum {due}" : due, ["hardMaximumDate"] = due, ["inspector"] = inspector,
                ["openDeviations"] = deviations,
            }));
        }

        var ordered = rows.OrderBy(r => r.Rank).ThenBy(r => r.Identifier, StringComparer.Ordinal).Select(r => r.Row).ToList();
        var summary = new JsonObject
        {
            ["overdue"] = ordered.Count(r => (string?)r["status"] == InspectionRegisterStatuses.Overdue),
            ["neverInspected"] = ordered.Count(r => (string?)r["status"] == InspectionRegisterStatuses.NeverInspected),
            ["dueSoon"] = ordered.Count(r => (string?)r["status"] == InspectionRegisterStatuses.DueSoon),
            ["eventTriggered"] = ordered.Count(r => (string?)r["status"] == InspectionRegisterStatuses.EventTriggered),
            ["current"] = ordered.Count(r => (string?)r["status"] == InspectionRegisterStatuses.Current),
            ["openDeviations"] = ordered.Sum(r => (int?)r["openDeviations"] ?? 0),
        };
        return await runner.RunRowsAsync(def, q, scope, ordered, summary, ct);
    }

    private sealed class RegisterTask
    {
        public Guid TaskId { get; set; }
        public Guid SiteId { get; set; }
        public Guid RevisionId { get; set; }
        public Guid DocumentId { get; set; }
        public string TemplateCode { get; set; } = default!;
        public DateOnly Due { get; set; }
        public string Zone { get; set; } = "UTC";
        public int Lead { get; set; }
        public string? SiteName { get; set; }
    }

    private sealed class InstrumentFact
    {
        public Guid Id { get; set; }
        public string Tag { get; set; } = default!;
        public string Name { get; set; } = default!;
        public Guid SiteId { get; set; }
        public string? SiteName { get; set; }
        public DateOnly? NextDue { get; set; }
        public DateOnly? LastPerformedOn { get; set; }

        public string? LatestResult { get; set; }
    }
}
