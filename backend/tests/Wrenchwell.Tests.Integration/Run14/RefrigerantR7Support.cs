using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7 QA helpers (QA H30; Pack C round R7: REF-67 to REF-73, FX14-1 to FX14-13, FXR6-1 to FXR6-6). Written red first against 904b126a
/// (the R6 close): every new route is JSON over HTTP, every new column or table is read through to_jsonb(row) after a to_regclass guard (a
/// missing table fails with the migration's name, never a 42P01), so the classes compile before the round exists. Synthetic data only.
/// QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// V1. Reports (REF-67, REF-68): the eight definitions ref.appliance_rates, ref.open_clocks, ref.overdue_items, ref.inspections_due_30_60_90,
///     ref.unknown_full_charge, ref.additions_by_period, ref.annual_loss, ref.exceedance_to_followup_time and ref.data_quality (FX14-12 step 9)
///     run through GET /reports/compliance/{code}?siteId= (ReportRunResult: columns[{key}], rows); the run and the list item carry formulaText and
///     rulesText (top level or under definition); CSV GET /reports/{code}/export.csv whose FIRST LINE begins "Formula:". Row state labels
///     exceeds | does_not_exceed | unknown | needs_review | not_required in column "state"; shadow rows method_label "shadow, not the record";
///     inspections bucket column "bucket" 30 | 60 | 90; data-quality columns kind, subject_label, site, owner, owner_source, age_days, basis_date, link.
///     Spec-accuracy: the entries name report codes with a dot (ref.appliance_rates); every shipped refrigerant definition uses underscores
///     (ref_ald_advisory, pack_clock_board): the dotted codes are used as written; pack_clock_board already serves ref.open_clocks's content (R4).
/// V2. Imports (REF-69): template kind refrigerant_history through POST /imports, /imports/{id}/dry-run and /commit (R5Imports); columns
///     appliance_code (the appliance tag), date, pounds, ounces, refrigerant_type, reason, cylinder_text, note. Staged rows in
///     app.imported_history_row (M280; state pending | accepted | rejected; asset_id, occurred_on, quantity_pounds, batch_id, row_hash).
///     Routes GET /refrigerant/imported-history?batchId= (rows {id, state, stateLabel, ...}), POST /refrigerant/imported-history/{id}/accept and
///     /reject {reason, expectedPendingCount?} with X-Client-Operation-Id. Recompute requests in app.calc_recompute_request (series_key appliance:id).
/// V3. Quick add (REF-71): GET /refrigerant/appliances/{id}/quick-add (refrigerant.create at the site): applianceName, location, refrigerantType,
///     fullCharge (or "unknown"), lastResultState, openCylinders[], reasons[], today.
/// V4. Content: pack and content version 1.0.6 (R6 shipped 1.0.5; one bump per round).
/// </summary>
public static class R14R7
{
    public const string ContentVersionR7 = "1.0.6";

    // ------------------------------------------------------------------------------------------- reports (V1)

    // H32 (disclosed alignment, Developer brief): the codes follow the shipped underscore convention (ref_ald_advisory, pack_clock_board); the entry's dotted codes are written with an underscore
    public const string AppliancesRates = "ref_appliance_rates";
    public const string OpenClocks = "ref_open_clocks";
    public const string OverdueItems = "ref_overdue_items";
    public const string InspectionsDue = "ref_inspections_due_30_60_90";
    public const string UnknownCharge = "ref_unknown_full_charge";
    public const string AdditionsByPeriod = "ref_additions_by_period";
    public const string AnnualLoss = "ref_annual_loss";
    public const string ExceedanceToFollowup = "ref_exceedance_to_followup_time";
    public const string DataQuality = "ref_data_quality";
    public static readonly string[] EightReports = [AppliancesRates, OpenClocks, OverdueItems, InspectionsDue, UnknownCharge, AdditionsByPeriod, AnnualLoss, ExceedanceToFollowup];
    public const string DataQualitySource = "pack_data_quality";
    public const string DataQualityTile = "refrigerant.data_quality_open";
    public const string ShadowLabel = "shadow, not the record";
    public const string NotYetAccepted = "not yet accepted for calculation";

    public static string RunPath(string code, Guid? site = null) => $"{Compliance}/{code}" + (site is { } s ? "?siteId=" + s : string.Empty);

    public static string CsvPath(string code, Guid? site = null) => $"{ReportsBase}/{code}/export.csv" + (site is { } s ? "?siteId=" + s : string.Empty);

    public static Task<HttpResponseMessage> RunAsync(ApiClient c, string code, Guid? site = null) => c.GetAsync(RunPath(code, site));

    public static async Task<JsonObject> RunOkAsync(ApiClient c, string code, Guid? site = null) => await R9Calc.OkAsync(await RunAsync(c, code, site), $"run the report {code}");

    public static JsonObject[] Rows(JsonObject run) => run["rows"] is JsonArray a ? [.. a.OfType<JsonObject>()] : run["items"] is JsonArray b ? [.. b.OfType<JsonObject>()] : [];

    public static string[] Columns(JsonObject run) => run["columns"] is JsonArray a ? [.. a.OfType<JsonObject>().Select(c => R9Calc.S(c, "key") ?? string.Empty)] : [];

    /// <summary>A cell of a row: rows are objects keyed by column key (or {cells}/{values} objects).</summary>
    public static string? Cell(JsonObject row, string key) =>
        R9Calc.S(row, key) ?? R9Calc.S(row["cells"], key) ?? R9Calc.S(row["values"], key);

    /// <summary>The rows of <paramref name="run"/> whose text names <paramref name="id"/> (an appliance or record id, or its link).</summary>
    public static JsonObject[] RowsNaming(JsonObject run, Guid id) => [.. Rows(run).Where(r => r.ToJsonString().Contains(id.ToString(), StringComparison.OrdinalIgnoreCase))];

    /// <summary>formulaText and rulesText of a run or definition (top level, under definition, or snake case).</summary>
    public static (string? Formula, string? Rules) FormulaOf(JsonObject j) =>
        (R9Calc.S(j, "formulaText") ?? R9Calc.S(j["definition"], "formulaText") ?? R9Calc.S(j, "formula_text"),
         R9Calc.S(j, "rulesText") ?? R9Calc.S(j["definition"], "rulesText") ?? R9Calc.S(j, "rules_text"));

    public static readonly string[] Claims = ["world-class", "world class", "best", "compliant", "certified"];

    public static readonly string[] RankWords = ["rank", "score", "ranking", "position"];

    // ------------------------------------------------------------------------------------------- imports (V2)

    public const string ImportKind = "refrigerant_history";
    public const string ImportedHistory = Refr + "/imported-history";
    public const string HistoryHeader = "appliance_code,date,pounds,ounces,refrigerant_type,reason,cylinder_text,note";
    public const string AcceptVerb = "refrigerant.accept_history";
    public const string ImportCommitted = "refrigerant.import.committed";
    public const string ImportAccepted = "refrigerant.import.accepted";
    public const string ImportRejected = "refrigerant.import.rejected";
    public const string RowDecided = "import_row_decided";

    public static string AcceptPath(Guid row) => $"{ImportedHistory}/{row}/accept";

    public static string RejectPath(Guid row) => $"{ImportedHistory}/{row}/reject";

    /// <summary>The appliance's tag (the appliance code of the history file).</summary>
    public static Task<string> TagAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT tag FROM app.asset WHERE id = @a), '')", ("a", asset)));

    public static string HistoryCsv(params (string Code, DateOnly On, int Lb, int Oz, string Type, string Reason, string? Note)[] rows)
    {
        var sb = new StringBuilder(HistoryHeader).Append('\n');
        foreach (var r in rows) sb.Append(CultureInfo.InvariantCulture, $"{r.Code},{Ds(r.On)},{r.Lb},{r.Oz},{r.Type},{r.Reason},,{r.Note ?? string.Empty}\n");
        return sb.ToString();
    }

    /// <summary>Uploads the history file; the batch id (asserted 201).</summary>
    public static async Task<Guid> StageHistoryAsync(ApiClient c, string csv)
    {
        var res = await R5Imports.UploadAsync(c, ImportKind, csv, "refrigerant-history.csv");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"REF-69 / V2: the refrigerant_history template takes the file: {(int)res.StatusCode} {text}");
        return Guid.Parse((string)JsonNode.Parse(text)!["id"]!);
    }

    public static Task<HttpResponseMessage> StepAsync(ApiClient c, Guid batch, string step) => R5Imports.RunAsync(c, batch, step);

    /// <summary>Stages and commits the file; the batch id.</summary>
    public static async Task<Guid> CommittedAsync(ApiClient c, string csv)
    {
        var batch = await StageHistoryAsync(c, csv);
        await R9Calc.OkAsync(await StepAsync(c, batch, "commit"), "commit the history file");
        return batch;
    }

    private static async Task TableAsync(TestDatabase fx, Guid org)
    {
        var t = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(to_regclass('app.imported_history_row')::text, '')"));
        Assert.True(t.Length > 0, "REF-69 / M280: the staging table app.imported_history_row exists");
    }

    /// <summary>"id|state|quantity_pounds|occurred_on|batch_id" of the staged rows of the appliance (V2). H32 (disclosed alignment): the column is quantity_lb (spec R7 2.1), read when quantity_pounds is absent.</summary>
    public static async Task<List<string>> StagedAsync(TestDatabase fx, Guid org, Guid appliance)
    {
        await TableAsync(fx, org);
        return await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(j->>'id', '') || '|' || coalesce(j->>'state', '') || '|' || coalesce(j->>'quantity_pounds', j->>'quantity_lb', '') || '|' || coalesce(j->>'occurred_on', '') || '|' || coalesce(j->>'batch_id', '')
            FROM (SELECT to_jsonb(r) j FROM app.imported_history_row r) x WHERE coalesce(j->>'appliance_asset_id', j->>'asset_id') = @a::text ORDER BY j->>'occurred_on', j->>'id'
            """, ("a", appliance)));
    }

    public static async Task<long> StagedCountAsync(TestDatabase fx, Guid org, string? state = null)
    {
        await TableAsync(fx, org);
        return await fx.CountAsync(org, "SELECT count(*) FROM (SELECT to_jsonb(r) j FROM app.imported_history_row r) x WHERE @s::text IS NULL OR j->>'state' = @s", ("s", state));
    }

    public static Guid RowId(string staged) => Guid.Parse(staged.Split('|')[0]);

    public static Task<HttpResponseMessage> AcceptAsync(ApiClient c, Guid row, string? reason = "Matches invoice 4471", string? op = null, int? expected = null) =>
        R9Calc.OpPostAsync(c, AcceptPath(row), new Dictionary<string, object?> { ["reason"] = reason, ["expectedPendingCount"] = expected }, op);

    public static Task<HttpResponseMessage> RejectAsync(ApiClient c, Guid row, string? reason = "Duplicate of the paper log line", string? op = null) =>
        R9Calc.OpPostAsync(c, RejectPath(row), new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Task<long> RecomputeRequestsAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_recompute_request WHERE series_key = @k", ("k", "appliance:" + appliance));

    public static Task<HttpResponseMessage> ListHistoryAsync(ApiClient c, Guid batch) => c.GetAsync($"{ImportedHistory}?batchId={batch}");

    // ------------------------------------------------------------------------------------------- quick add (V3)

    public static string QuickAddPath(Guid appliance) => $"{Appliances}/{appliance}/quick-add";

    // ------------------------------------------------------------------------------------------- shared

    /// <summary>The display name the users read gives <paramref name="user"/> (displayName, name or fullName).</summary>
    public static async Task<string> NameOfAsync(ApiClient admin, Guid user)
    {
        var rows = await R9Calc.ListAsync(admin, R14.V1 + "/users?pageSize=200");
        var row = rows.FirstOrDefault(r => R9Calc.G(r, "id") == user);
        return R9Calc.S(row, "displayName") ?? R9Calc.S(row, "name") ?? R9Calc.S(row, "fullName") ?? string.Empty;
    }

    public static async Task<string> DbTodayAsync(TestDatabase fx, Guid org) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT (now() AT TIME ZONE 'America/Chicago')::date::text"));

    public static void IsNot(HttpResponseMessage res, HttpStatusCode code, string what) => Assert.True(res.StatusCode != code, $"{what}: not {(int)code}");
}
