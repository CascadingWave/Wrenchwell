using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5): the one builder of the Food calibration rows, read by both consumers (the instrument packet and
/// the food_calibration section of the site file): every calibration record of the instruments with its occurred-at and recorded-at in site time,
/// the performer or the provider, the procedure, the reference standard and its certificate expiry, the environment, the result, the adjustment,
/// the state, the approver and the next due; the points with their stored run ids; the certificates by stored file name and hash. Facts as stored.
/// </summary>
internal static class FoodCalibrationRows
{
    public static readonly string[] CalibrationColumns =
        ["number", "record_kind", "state", "instrument", "occurred_at_site", "recorded_at_site", "performer", "procedure", "reference_standard", "result", "adjusted", "approved_by", "next_due"];

    public const string Statement = "This packet lists records as stored. It does not state that any record or practice meets a requirement.";

    /// <summary>The calibration records of <paramref name="assets"/> (or every instrument of <paramref name="site"/>), each as a row; site-local text with the zone.</summary>
    public static async Task<List<JsonObject>> CalibrationsAsync(AppDbContext db, Guid site, Guid? asset, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var lo = from ?? new DateOnly(1, 1, 1);
        var hi = to ?? new DateOnly(9999, 12, 31);
        return await RowsAsync(db, """
            SELECT jsonb_build_object('id', r.id, 'number', r.number, 'record_kind', r.record_kind, 'state', r.state, 'instrument', a.tag, 'instrument_id', a.id,
                     'occurred_at_site', to_char(coalesce(r.occurred_at, r.created_at) AT TIME ZONE s.time_zone, 'YYYY-MM-DD HH24:MI') || ' (' || s.time_zone || ')',
                     'recorded_at_site', to_char(r.created_at AT TIME ZONE s.time_zone, 'YYYY-MM-DD HH24:MI') || ' (' || s.time_zone || ')',
                     'performer', coalesce(pu.full_name, r.provider), 'procedure', r.procedure_text, 'reference_standard', coalesce(sa.tag, r.standard_used),
                     'reference_certificate_expiry', r.standard_cert_expiry, 'environment', r.environment_text, 'result', r.result, 'adjusted', r.adjustment_made,
                     'late_entry', r.late_entry, 'late_reason', r.late_reason, 'approved_by', au.full_name, 'approved_at', r.approved_at, 'next_due', r.next_due,
                     'follow_up_work_order_id', r.follow_up_work_order_id)::text AS "Value"
            FROM app.calibration_record r
            JOIN app.asset a ON a.org_id = r.org_id AND a.id = r.asset_id
            JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id AND lc.ancestor_id = {0}
            JOIN app.site s ON s.org_id = lc.org_id AND s.id = lc.ancestor_id
            LEFT JOIN app.asset sa ON sa.org_id = r.org_id AND sa.id = r.standard_asset_id
            LEFT JOIN app.app_user pu ON pu.org_id = r.org_id AND pu.id = r.performed_by_user_id
            LEFT JOIN app.app_user au ON au.org_id = r.org_id AND au.id = r.approved_by
            WHERE ({1}::uuid IS NULL OR r.asset_id = {1}::uuid) AND r.performed_on BETWEEN {2} AND {3}
            ORDER BY r.performed_on, r.number
            """, ct, site, asset, lo, hi);
    }

    public static Task<List<JsonObject>> PointsAsync(AppDbContext db, Guid[] records, CancellationToken ct) => RowsAsync(db, """
        SELECT jsonb_build_object('id', p.id, 'record', r.number, 'point_no', p.point_no, 'nominal', p.nominal_value, 'unit', p.unit, 'as_found', p.as_found_value,
                 'as_left', p.as_left_value, 'tolerance_mode', p.tolerance_mode, 'tolerance', p.tolerance_input, 'found_run_id', p.found_run_id, 'left_run_id', p.left_run_id,
                 'found_in_tolerance', p.found_in_tolerance, 'left_in_tolerance', p.left_in_tolerance)::text AS "Value"
        FROM app.calibration_point p JOIN app.calibration_record r ON r.org_id = p.org_id AND r.id = p.record_id
        WHERE p.record_id = ANY({0}) AND p.removed_at IS NULL ORDER BY r.number, p.point_no
        """, ct, records);

    public static Task<List<JsonObject>> CertificatesAsync(AppDbContext db, Guid[] records, CancellationToken ct) => RowsAsync(db, """
        SELECT jsonb_build_object('id', r.id, 'record', r.number, 'certificate_reference', r.standard_certificate_ref, 'certificate_date', r.certificate_date,
                 'certificate_expiry', r.certificate_expiry, 'file_name', f.original_name, 'file_sha256', f.sha256)::text AS "Value"
        FROM app.calibration_record r LEFT JOIN app.file_object f ON f.org_id = r.org_id AND f.id = r.certificate_file_id
        WHERE r.id = ANY({0}) AND (r.certificate_file_id IS NOT NULL OR r.standard_certificate_ref IS NOT NULL OR r.certificate_date IS NOT NULL)
        ORDER BY r.number
        """, ct, records);

    public static async Task<List<JsonObject>> RowsAsync(AppDbContext db, string sql, CancellationToken ct, params object?[] args)
    {
        var parameters = args.Select((a, i) => (object)new Npgsql.NpgsqlParameter("p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), a ?? DBNull.Value)).ToArray();
        var text = sql;
        for (var i = 0; i < args.Length; i++) text = text.Replace("{" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", "@p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var rows = await db.Database.SqlQueryRaw<string>(text, parameters).ToListAsync(ct);
        return [.. rows.Select(r => JsonNode.Parse(r) as JsonObject ?? [])];
    }

    public static IReadOnlyList<Guid> Ids(IEnumerable<JsonObject> rows) =>
        [.. rows.Select(r => Guid.TryParse((string?)r["id"], out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
}

/// <summary>
/// Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5, 4.4): the instrument packet's Food sections for the requester: calibrations, points, certificates
/// (inventory.view at the instrument's site), the readings taken with the instrument (work_orders.view), the impact lists (the stored limitation
/// text: records that do not name the instrument are not covered), the Food corrective actions and corrections linked to its calibration records
/// or naming it, and the review tasks of those records (pack_records.view and reviews.view). A section the requester may not see is left empty.
/// </summary>
public sealed class FoodInstrumentPacket(AppDbContext db, IAccessEvaluator access, IRecordVisibility visibility) : IInstrumentPacketSections
{
    public const string ImpactWarning =
        "The impact list names the work orders whose readings named the instrument and the closed orders that list it, since its last good calibration; records that do not name the instrument are not covered.";

    public IReadOnlyCollection<string> ClassCodes { get; } = [FoodPack.InstrumentClass];

    public async Task<IReadOnlyList<PacketSectionRows>> GatherAsync(InstrumentPacketRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Run 16 R4 (FX16-23, SA-R16-16): the packet is of an instrument OF the request's site (404 otherwise, kept as defence)
        if (await Wrenchwell.Data.R5Reads.SiteOfAssetAsync(db, request.AssetId, ct) != request.SiteId) throw new NotFoundException("Asset");
        var granted = await access.ForUserAsync(request.RequesterId, null, ct);
        var result = new List<PacketSectionRows>();
        var inventory = granted.HasForSite(Areas.Inventory, Actions.View, request.SiteId);
        var calibrations = inventory ? await FoodCalibrationRows.CalibrationsAsync(db, request.SiteId, request.AssetId, null, null, ct) : [];
        var ids = FoodCalibrationRows.Ids(calibrations).ToArray();
        result.Add(new PacketSectionRows("calibrations", "Calibrations", calibrations, FoodCalibrationRows.CalibrationColumns, ids));
        result.Add(new PacketSectionRows("points", "Points", ids.Length == 0 ? [] : await FoodCalibrationRows.PointsAsync(db, ids, ct),
            ["record", "point_no", "nominal", "unit", "as_found", "as_left", "tolerance_mode", "tolerance", "found_run_id", "left_run_id"], []));
        result.Add(new PacketSectionRows("certificates", "Certificates", ids.Length == 0 ? [] : await FoodCalibrationRows.CertificatesAsync(db, ids, ct),
            ["record", "certificate_reference", "certificate_date", "certificate_expiry", "file_name", "file_sha256"], []));

        var readings = granted.HasForSite(Areas.WorkOrders, Actions.View, request.SiteId)
            ? await FoodCalibrationRows.RowsAsync(db, """
                SELECT jsonb_build_object('id', s.id, 'work_order', w.number, 'step', s.label, 'result', s.result, 'reading', to_jsonb(s) -> 'value_number',
                         'unit', to_jsonb(s) ->> 'reading_unit', 'recorded_at', s.recorded_at)::text AS "Value"
                FROM app.work_order_step s JOIN app.work_order w ON w.org_id = s.org_id AND w.id = s.work_order_id
                WHERE s.instrument_asset_id = {0} AND w.site_id = {1} ORDER BY s.recorded_at NULLS LAST, s.id
                """, ct, request.AssetId, request.SiteId) /* Run 16 R4 (FX16-23): readings of work orders at the request's site only */
            : [];
        result.Add(new PacketSectionRows("readings_by_instrument", "Readings taken with the instrument", readings, ["work_order", "step", "result", "reading", "unit", "recorded_at"], []));
        var impact = calibrations.Where(c => (string?)c["result"] is "fail" or "adjusted")
            .Select(c => new JsonObject { ["record"] = c["number"]?.DeepClone(), ["follow_up_work_order_id"] = c["follow_up_work_order_id"]?.DeepClone(), ["limitation"] = ImpactWarning })
            .ToList();
        result.Add(new PacketSectionRows("impact_lists", "Impact lists", impact, ["record", "follow_up_work_order_id", "limitation"], []));

        var records = granted.HasForSite(Areas.PackRecords, Actions.View, request.SiteId);
        // Run 16 R4 (FX16-22): record types hidden from the requester (restricted record visibility) are left out of the packet
        var hiddenTypes = await visibility.HiddenTypesForAsync(request.RequesterId, ct);
        var actionTypes = FoodPack.ActionTypes.Where(t => !hiddenTypes.Contains(t)).ToArray();
        var actions = records && actionTypes.Length > 0
            ? await FoodCalibrationRows.RowsAsync(db, """
                SELECT jsonb_build_object('id', p.id, 'record_type', t.code, 'title', p.title, 'status', p.status, 'created_at', p.created_at, 'closed_at', p.closed_at)::text AS "Value"
                FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id
                WHERE t.code = ANY({0}) AND (p.asset_id = {1} OR EXISTS (SELECT 1 FROM app.pack_record_link l WHERE l.org_id = p.org_id AND l.pack_record_id = p.id
                                                                       AND l.target_id = ANY({2}) AND l.ended_at IS NULL))
                ORDER BY p.created_at, p.id
                """, ct, actionTypes, request.AssetId, ids)
            : [];
        result.Add(new PacketSectionRows("corrective_actions", "Corrective actions and corrections", actions, ["record_type", "title", "status", "created_at", "closed_at"],
            FoodCalibrationRows.Ids(actions)));
        var subjects = ids.Concat(FoodCalibrationRows.Ids(actions)).ToArray();
        var reviews = records && granted.HasForSite(Areas.Reviews, Actions.View, request.SiteId) && subjects.Length > 0
            ? await FoodCalibrationRows.RowsAsync(db, """
                SELECT jsonb_build_object('id', k.id, 'review', t.name, 'subject_kind', k.subject_kind, 'subject_id', k.subject_id, 'state', k.state, 'completed_at', k.completed_at,
                         'review_record_id', (SELECT p.id FROM app.pack_record p JOIN rules.record_type rt ON rt.id = p.record_type_id
                                              WHERE p.org_id = k.org_id AND rt.code = {2} AND p.fields ->> 'review_task_id' = k.id::text LIMIT 1))::text AS "Value"
                FROM app.review_task k JOIN app.review_task_template t ON t.org_id = k.org_id AND t.id = k.template_id
                WHERE k.subject_id = ANY({0}) AND t.pack_code = {1} ORDER BY k.created_at, k.id
                """, ct, subjects, FoodPack.Code, FoodPack.ReviewType)
            : [];
        result.Add(new PacketSectionRows("review_tasks", "Review tasks and their review records", reviews, ["review", "subject_kind", "state", "completed_at", "review_record_id"],
            FoodCalibrationRows.Ids(reviews)));
        return result;
    }
}

/// <summary>
/// Run 15 R8 (FDA-52, PD29; F1611; spec Pack D R8 3.5): the Food site-file sections the core cannot gather as pack records: food_calibration (the
/// calibration records of the site's instruments in the range, the same builder as the instrument packet) and food_sanitation (the sanitation work
/// orders of the site in the range: there is no sanitation record type, F1611). Asked when the site_file block names calibration_record or an
/// outside-record type; read for the requester (inventory.view, work_orders.view at the site).
/// </summary>
public sealed class FoodSiteFileSections(AppDbContext db, IAccessEvaluator access) : ISiteFilePacketSections
{
    public IReadOnlyCollection<string> RecordTypeCodes { get; } = ["calibration_record", "fda_outside_record"];

    public string? RequiredPermission => null;

    public async Task<IReadOnlyList<PacketSectionRows>> GatherAsync(SiteFilePacketRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var granted = await access.ForUserAsync(request.RequesterId, null, ct);
        var result = new List<PacketSectionRows>();
        if (granted.HasForSite(Areas.Inventory, Actions.View, request.SiteId))
        {
            var rows = await FoodCalibrationRows.CalibrationsAsync(db, request.SiteId, null, request.From, request.To, ct);
            result.Add(new PacketSectionRows("food_calibration", "Calibration records", rows, FoodCalibrationRows.CalibrationColumns, FoodCalibrationRows.Ids(rows)));
        }

        if (granted.HasForSite(Areas.WorkOrders, Actions.View, request.SiteId))
        {
            var lo = request.From ?? new DateOnly(1, 1, 1);
            var hi = request.To ?? new DateOnly(9999, 12, 31);
            var orders = await FoodCalibrationRows.RowsAsync(db, """
                SELECT jsonb_build_object('id', w.id, 'work_order', w.number, 'title', w.title, 'status', w.status, 'due_date', w.due_date, 'completed_at', w.first_completed_at,
                         'created_at', w.created_at)::text AS "Value"
                FROM app.work_order w JOIN app.config_list_value v ON v.org_id = w.org_id AND v.id = w.type_id
                JOIN app.site s ON s.org_id = w.org_id AND s.id = w.site_id
                WHERE v.code = {0} AND w.site_id = {1} AND (w.created_at AT TIME ZONE s.time_zone)::date BETWEEN {2} AND {3}
                ORDER BY w.created_at, w.id
                """, ct, FoodPack.SanitationType, request.SiteId, lo, hi);
            result.Add(new PacketSectionRows("food_sanitation", "Sanitation work orders", orders, ["work_order", "title", "status", "due_date", "completed_at"], FoodCalibrationRows.Ids(orders)));
        }

        return result;
    }
}
