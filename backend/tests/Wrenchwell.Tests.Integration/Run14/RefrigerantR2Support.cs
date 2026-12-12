using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2 QA helpers (QA H8; Pack C round R2: REF-11 to 16, 18 to 21; Functional Spec Refrigerant R2; Addendum RR5, RR7, RR8, RC1 to RC17;
/// Developer forks F1317 to F1370), written red first before the round exists: every new route is JSON over HTTP and every new column or table
/// is SQL text, so the classes compile against the R1 head 6ad65c5a. Synthetic data only. Builds on R14 (worlds, people, clock, posts). QA
/// seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// P1. Time: every scenario date is the base date B = Y-01-02 plus a day offset (day arithmetic, never a calendar literal, so a leap year moves
///     nothing). A post at date d is made with the clock at d 10:05 site-local and occurredAt d 10:00 (never late) unless a test says otherwise.
///     The method (REF-21) is drafted by Dana and approved by Ines from B, attributes take effect from B - 1 day.
/// P2. Parameter sets (spec 2.7, F1319, F1327, RC15): switch-on materializes DRAFT sets coded refrigerant.&lt;84_106|82_157&gt;.&lt;category&gt;.
///     &lt;annualizing|rolling&gt;, refrigerant.undetermined.&lt;method&gt; and refrigerant.seasonal (system actor creator); Ines (an administrator,
///     calculations.approve and refrigerant.administer) approves them through POST /calculations/parameter-sets/{id}/approve. The shipped sets
///     are in force on every scenario date (effective from on or before 2026-01-01, the first_use_date). GET /calculations/parameter-sets takes
///     the additive filters packCode and status (spec 1 item 10).
/// P3. Post body (spec 5, F1322): the R1 body plus reasonCode, reasonText, confirmedSeasonChange, serviceEventRef, source ("contractor"),
///     contractorCompany, performedByName (the contractor technician), cylinderId. The answer's calculation is {state, stateReason, ratePercent,
///     runId} or null. Correction "new" carries occurredAt, quantity (also sent as quantityPounds), refrigerantType, applianceAssetId, reasonCode,
///     reasonText, serviceEventRef, cylinderId.
/// P4. Database truth for runs: app.calc_run of series_key 'appliance:&lt;id&gt;' (RC3); the current run of a transaction is the one no run supersedes,
///     found by inputs->>'transaction_id'.
/// P5. GET /refrigerant/transactions/{id}/calculation (F1346): {calculation, state, stateReason, results{}, inputs{}, parameterSetCode,
///     parameterSetVersion, runId, chain[{runId, supersededByRunId, actorKind, reason}]}; 404 when no run.
/// P6. Cylinders (spec 2.4, 2.5, 5): decimals travel as strings ("30.0000"); GET /refrigerant/cylinders/{id} answers {id, rowVersion, status,
///     balance{received, recoveredIn, addedOut, disposedOut, expectedOnHand, overdrawn}, events[]}.
/// P7. The reminder job (spec 4) is a type whose name contains ContractorDocumentation and ends in Job or Jobs, with a static
///     RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken), run on the mutable clock as the recompute job is (R9Calc.RecomputeAsync).
/// </summary>
public static class R14R2
{
    public const string Settings = Refr + "/settings";
    public const string Cylinders = Refr + "/cylinders";
    public const string Variances = Cylinders + "/variances";
    public const string SetsApi = R14.V1 + "/calculations/parameter-sets";
    public const string RunsApi = R14.V1 + "/calculations/runs";

    public static string ReversePath(Guid tx) => $"{Transactions}/{tx}/reverse";

    public static string CorrectPath(Guid tx) => $"{Transactions}/{tx}/correct";

    public static string DocPath(Guid tx) => $"{Transactions}/{tx}/documentation";

    public static string CalcPath(Guid tx) => $"{Transactions}/{tx}/calculation";

    public static string RefreshPath(Guid appliance) => $"{Appliances}/{appliance}/calculations/refresh";

    // calculations and parameter sets (spec 2.6, 2.7)
    public const string Annualized = "leak_rate_annualized";
    public const string Rolling = "leak_rate_rolling";
    public const string SeasonalCalc = "seasonal_variance_check";
    public const string MethodKey = "refrigerant.leak_rate_method";
    public const string ToleranceKey = "refrigerant.cylinder_tolerance_oz";
    public const string DocDaysKey = "refrigerant.contractor_documentation_days";
    public const string SeasonalSet = "refrigerant.seasonal";

    public static string SetCode(string rule, string category, string method) => $"refrigerant.{rule}.{category}.{(method == "rolling_average" ? "rolling" : method)}";

    public const string Comfort = "comfort_cooling";
    public const string Commercial = "commercial_refrigeration";

    // events (spec 6: 16 new; reused)
    public const string Reversed = "refrigerant.transaction.reversed";
    public const string Corrected = "refrigerant.transaction.corrected";
    public const string Recoded = "refrigerant.transaction.recoded";
    public const string Exempted = "refrigerant.transaction.exempted";
    public const string SeasonDowngraded = "refrigerant.transaction.season_downgraded";
    public const string Documented = "refrigerant.transaction.documented";
    public const string RateNotRun = "refrigerant.rate.not_run";
    public const string RateRefreshed = "refrigerant.rate.refreshed";
    public const string MethodLocked = "refrigerant.method.locked";
    public const string Reminded = "refrigerant.contractor.reminded";
    public const string CylRegistered = "refrigerant.cylinder.registered";
    public const string CylUpdated = "refrigerant.cylinder.updated";
    public const string CylRetired = "refrigerant.cylinder.retired";
    public const string CylEvent = "refrigerant.cylinder.event_recorded";
    public const string CylEventReversed = "refrigerant.cylinder.event_reversed";
    public const string VarianceFound = "refrigerant.cylinder.variance_found";
    public const string RunCompleted = "calculations.run.completed";
    public const string RunSuperseded = "calculations.run.superseded";
    public const string RunRefused = "calculations.run.refused";
    public const string EventEmitted = "calculations.event.emitted";
    public const string SetDrafted = "calculations.parameterset.drafted";
    public const string SetApproved = "calculations.parameterset.approved";
    public const string SettingDrafted = "config.packsetting.drafted";
    public const string SettingApproved = "config.packsetting.approved";
    public const string SettingRejected = "config.packsetting.rejected";

    // codes (spec 3, 5)
    public const string OpReused = "operation_key_reused";
    public const string AlreadyReversed = "already_reversed";
    public const string ReversalOfReversal = "reversal_of_reversal";
    public const string NotContractorRow = "not_a_contractor_row";
    public const string CylinderRetired = "cylinder_retired";
    public const string CylinderTypeMismatch = "cylinder_type_mismatch";
    public const string CylinderCodeExists = "cylinder_code_exists";
    public const string SettingLocked = "setting_locked";
    public const string ApproverMustDiffer = "approver_must_differ";
    public const string MethodNotChosen = "method_not_chosen";
    public const string ParametersNotApproved = "parameters_not_approved";
    public const string ActorNotPermitted = "actor_not_permitted";
    public const string CalcActorNotAllowed = "calculation_actor_not_allowed";

    // ------------------------------------------------------------------------------------------- time (P1)

    public static DateOnly B => Date(1, 2);

    public static DateOnly D(int offset) => B.AddDays(offset);

    public static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTimeOffset T(DateOnly d, int hour = 10, int minute = 0) => R5.Chi(d.Year, d.Month, d.Day, hour, minute);

    // ------------------------------------------------------------------------------------------- the leak-rate world (P1, P2)

    public sealed record LW(W W, Guid A, string Type)
    {
        public Guid Org => W.Org;

        public ApiClient Dana => W.Dana;

        public ApiClient Ines => W.Ines;
    }

    /// <summary>
    /// A world at B 09:00 with the pack on at Plant 1 (and Plant 2), the site method <paramref name="method"/> (null = not_chosen) approved from B,
    /// the sets <paramref name="approve"/> approved by Ines (default: the method's set for the category and refrigerant.seasonal), and one appliance
    /// with full charge <paramref name="charge"/> (null = none), rule set and category from B - 1.
    /// </summary>
    public static async Task<LW> LeakWorldAsync(TestDatabase fx, string key, string? method = "annualizing", string category = Comfort, string? charge = "100.000",
        string ruleSet = "rule_84_106", string[]? approve = null, bool alsoPlant2 = false, string? categoryValue = "")
    {
        var w = await WorldAsync(fx, "2" + key, T(B, 9), alsoPlant2);
        if (method is not null) await MethodOkAsync(w, w.Plant1, method, B);
        var codes = approve ?? (method is null ? [SeasonalSet] : [SetCode(ruleSet == "rule_82_157" ? "82_157" : "84_106", category, method), SeasonalSet]);
        await ApproveSetsAsync(w, codes);
        var a = await LeakApplianceAsync(fx, w, "WALKIN-3 circuit 1", charge, ruleSet, categoryValue == string.Empty ? category : categoryValue);
        return new LW(w, a, TypeChoice("404A"));
    }

    /// <summary>An appliance under a fresh equipment asset with the protected values from B - 1 (null leaves the attribute unset).</summary>
    public static async Task<Guid> LeakApplianceAsync(TestDatabase fx, W w, string name, string? charge = "100.000", string? ruleSet = "rule_84_106", string? category = Comfort,
        Guid? site = null)
    {
        var (eq, _) = await EquipmentAsync(fx, w, name.Split(' ')[0], site);
        var loc = await RoomAsync(fx, w, site);
        var a = await ApplianceAsync(fx, w, name, eq, location: loc);
        var from = Ds(B.AddDays(-1));
        if (charge is not null) await SetAttrOkAsync(w.Dana, a, FullCharge, charge, from);
        if (ruleSet is not null) await SetAttrOkAsync(w.Dana, a, RuleSet, ruleSet, from);
        if (category is not null) await SetAttrOkAsync(w.Dana, a, Category, category, from);
        return a;
    }

    /// <summary>The DRAFT sets of the pack (GET /calculations/parameter-sets?packCode=hvac_refrigerant&amp;status=...).</summary>
    public static Task<JsonObject[]> PackSetsAsync(ApiClient c, string status = "draft") => R9Calc.ListAsync(c, $"{SetsApi}?packCode={Pack}&status={status}");

    /// <summary>Ines approves each named materialized DRAFT set (P2).</summary>
    public static async Task ApproveSetsAsync(W w, params string[] codes)
    {
        var drafts = await PackSetsAsync(w.Dana);
        foreach (var code in codes.Distinct())
        {
            var set = drafts.FirstOrDefault(s => R9Calc.S(s, "code") == code);
            Assert.True(set is not null, $"spec 2.7: the switch-on materialized the DRAFT set {code} ({drafts.Length} drafts: {string.Join(", ", drafts.Select(s => R9Calc.S(s, "code")))})");
            await R9Calc.OkAsync(await R9Calc.ApproveAsync(w.Ines, R9Calc.Id(set)), $"Ines approves {code}");
        }
    }

    /// <summary>A new approved version of set <paramref name="code"/> effective <paramref name="from"/>: the in-force parameters with <paramref name="change"/> (drafted by Dana, approved by Ines).</summary>
    public static async Task<Guid> NewSetVersionAsync(W w, string code, DateOnly from, params (string Key, string Value)[] change)
    {
        var current = (await PackSetsAsync(w.Dana, "approved")).FirstOrDefault(s => R9Calc.S(s, "code") == code);
        Assert.True(current is not null, $"set-up: {code} is approved");
        var parameters = (current!["parameters"] as JsonObject ?? []).ToDictionary(p => p.Key, p => (object?)(string?)p.Value);
        foreach (var (k, v) in change) parameters[k] = v;
        var body = new Dictionary<string, object?>
        {
            ["code"] = code, ["calculation"] = R9Calc.S(current, "calculation"), ["calculationVersion"] = 1, ["parameters"] = parameters, ["citation"] = R9Calc.S(current, "citation"),
            ["effectiveFrom"] = Ds(from), ["effectiveTo"] = null, ["packCode"] = Pack,
        };
        var id = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(w.Dana, body), $"draft a new version of {code}"));
        await R9Calc.OkAsync(await R9Calc.ApproveAsync(w.Ines, id), $"approve the new version of {code}");
        return id;
    }

    // ------------------------------------------------------------------------------------------- settings (spec 2.8, 3.5)

    public static string SettingsPath(Guid? site) => Settings + (site is { } s ? "?siteId=" + s : string.Empty);

    public static Task<HttpResponseMessage> DraftSettingAsync(ApiClient c, string key, Guid? site, object? value, DateOnly from, string reason = "Site standard", string? op = null)
    {
        // FX13b-7: the operation id travels with this request only, never the shared Headers
        return c.PutAsync($"{Settings}/{key}", new Dictionary<string, object?> { ["siteId"] = site, ["value"] = value, ["reason"] = reason, ["effectiveFrom"] = Ds(from) },
            ApiClient.Op(op ?? Guid.NewGuid().ToString(), R9Calc.OpHeader));
    }

    public static Task<HttpResponseMessage> ApproveSettingAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, $"{Settings}/{id}/approve", new { });

    public static Task<HttpResponseMessage> WithdrawSettingAsync(ApiClient c, Guid id, string reason = "Drafted in error") =>
        R9Calc.OpPostAsync(c, $"{Settings}/{id}/withdraw", new Dictionary<string, object?> { ["reason"] = reason });

    /// <summary>Dana drafts the method for <paramref name="site"/> from <paramref name="from"/>, Ines approves (two people); the setting row id.</summary>
    public static async Task<Guid> MethodOkAsync(W w, Guid? site, string method, DateOnly from)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(w.Dana, MethodKey, site, method, from, "Site standard for leak rates"), $"draft method {method}"));
        await R9Calc.OkAsync(await ApproveSettingAsync(w.Ines, id), $"approve method {method}");
        return id;
    }

    public static async Task SettingOkAsync(W w, Guid? site, string key, object value, DateOnly from)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(w.Dana, key, site, value, from, "Practice control for the site"), $"draft {key}"));
        await R9Calc.OkAsync(await ApproveSettingAsync(w.Ines, id), $"approve {key}");
    }

    public static Task<long> SettingRowsAsync(TestDatabase fx, Guid org, string key, string? status = null) =>
        status is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.pack_site_setting WHERE setting_key = @k", ("k", key))
            : fx.CountAsync(org, "SELECT count(*) FROM app.pack_site_setting WHERE setting_key = @k AND status = @s", ("k", key), ("s", status));

    // ------------------------------------------------------------------------------------------- posts (P3)

    /// <summary>An addition body (P3) of <paramref name="lb"/> pounds at <paramref name="at"/> with the R2 fields.</summary>
    public static Dictionary<string, object?> AddBody(Guid appliance, string type, string lb, DateTimeOffset at, string? reason = "leak_service", string? text = null,
        string direction = "add", bool? confirmed = null, string? serviceEventRef = null, Guid? cylinder = null, string? lateReason = null)
    {
        var b = TxBody(appliance, type, quantityPounds: lb, occurredAt: at, direction: direction, lateReason: lateReason);
        b["reasonCode"] = reason;
        b["reasonText"] = text;
        b["confirmedSeasonChange"] = confirmed;
        b["serviceEventRef"] = serviceEventRef;
        b["cylinderId"] = cylinder;
        return b;
    }

    public static Dictionary<string, object?> Contractor(Dictionary<string, object?> body, string? company = "Northwind Refrigeration", string? tech = "Eli Vance")
    {
        body["source"] = "contractor";
        body["contractorCompany"] = company;
        body["performedByName"] = tech;
        return body;
    }

    /// <summary>Posts <paramref name="body"/> with the clock at its occurredAt + 5 minutes (P1) unless <paramref name="keepClock"/>.</summary>
    public static Task<HttpResponseMessage> PostAtAsync(ApiClient c, Dictionary<string, object?> body, string? op = null, bool keepClock = false)
    {
        if (!keepClock && body["occurredAt"] is string s) Now = DateTimeOffset.Parse(s, CultureInfo.InvariantCulture).AddMinutes(5);
        return PostAsync(c, body, op);
    }

    /// <summary>A leak_service (or <paramref name="reason"/>) addition of <paramref name="lb"/> on scenario date <paramref name="d"/>; the post answer.</summary>
    public static async Task<JsonObject> AddOkAsync(LW l, DateOnly d, string lb, string? reason = "leak_service", string? text = null, ApiClient? c = null, int hour = 10,
        Guid? appliance = null, bool? confirmed = null, string? serviceEventRef = null, Guid? cylinder = null, string direction = "add")
    {
        var body = AddBody(appliance ?? l.A, l.Type, lb, T(d, hour), reason, text ?? (reason is null or "leak_service" ? null : "Coded with the site log"), direction, confirmed, serviceEventRef, cylinder);
        return await R12Rec.CreatedAsync(await PostAtAsync(c ?? l.Dana, body), $"post {direction} {lb} lb ({reason}) on {Ds(d)}");
    }

    public static JsonObject? CalcOf(JsonObject answer) => answer["calculation"] as JsonObject;

    // ------------------------------------------------------------------------------------------- reversal and correction (spec 3.2)

    public static Task<HttpResponseMessage> ReverseAsync(ApiClient c, Guid tx, string? reason = "Entered on the wrong unit", string? op = null) =>
        R9Calc.OpPostAsync(c, ReversePath(tx), new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Dictionary<string, object?> NewEntry(Guid appliance, string type, string lb, DateTimeOffset at, string? reason = "leak_service", string? text = null,
        string? serviceEventRef = null, Guid? cylinder = null, string? lateReason = "Corrected from the site log") => new()
    {
        ["occurredAt"] = Iso(at), ["quantity"] = lb, ["quantityPounds"] = lb, ["refrigerantType"] = type, ["applianceAssetId"] = appliance, ["reasonCode"] = reason,
        ["reasonText"] = text, ["serviceEventRef"] = serviceEventRef, ["cylinderId"] = cylinder, ["lateReason"] = lateReason,
    };

    public static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid tx, string reason, Dictionary<string, object?> entry, string? op = null) =>
        R9Calc.OpPostAsync(c, CorrectPath(tx), new Dictionary<string, object?> { ["reason"] = reason, ["new"] = entry }, op);

    /// <summary>"id|quantity_lb|reverses_id|corrects_id|reason_code|reason_text" of the appliance's rows in series order.</summary>
    public static Task<List<string>> TxLinesAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, quantity_lb::text, coalesce(reverses_id::text, ''), coalesce(corrects_id::text, ''), coalesce(reason_code, ''), coalesce(reason_text, '')
            FROM app.refrigerant_transaction WHERE appliance_asset_id = @a ORDER BY occurred_at, created_at, id
            """, ("a", appliance)));

    public static Task<Guid> ReversalOfAsync(TestDatabase fx, Guid org, Guid tx) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT coalesce((SELECT id FROM app.refrigerant_transaction WHERE reverses_id = @t), '00000000-0000-0000-0000-000000000000'::uuid)", ("t", tx)));

    public static Task<Guid> CorrectionOfAsync(TestDatabase fx, Guid org, Guid tx) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT coalesce((SELECT id FROM app.refrigerant_transaction WHERE corrects_id = @t), '00000000-0000-0000-0000-000000000000'::uuid)", ("t", tx)));

    // ------------------------------------------------------------------------------------------- runs (P4, P5)

    /// <summary>"calculation|transaction_id|state|state_reason|rate_percent|exceeds_flag|current|voided|run id|reason_code|reason_code_requested" of the appliance's series.</summary>
    public static Task<List<string>> RunsAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.calculation_name, coalesce(r.inputs->>'transaction_id', ''), coalesce(r.results->>'state', ''), coalesce(r.results->>'state_reason', ''),
                   coalesce(r.results->>'rate_percent', '-'), coalesce(r.results->>'exceeds_flag', '-'),
                   (NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id))::text, coalesce(r.inputs->>'voided', 'false'),
                   r.id::text, coalesce(r.inputs->>'reason_code', ''), coalesce(r.inputs->>'reason_code_requested', '')
            FROM app.calc_run r WHERE r.series_key = @k ORDER BY r.occurred_at, r.created_at, r.id
            """, ("k", "appliance:" + appliance)));

    public static string[] Cells(string row) => row.Split('|');

    /// <summary>The current run rows (P4) of <paramref name="tx"/> for <paramref name="calc"/> (null = any calculation).</summary>
    public static async Task<List<string[]>> CurrentAsync(TestDatabase fx, Guid org, Guid appliance, Guid tx, string? calc = null) =>
        [.. (await RunsAsync(fx, org, appliance)).Select(Cells).Where(c => c[1] == tx.ToString() && c[6] == "true" && (calc is null || c[0] == calc))];

    public static async Task<string[]> OneCurrentAsync(TestDatabase fx, Guid org, Guid appliance, Guid tx, string calc)
    {
        var rows = await CurrentAsync(fx, org, appliance, tx, calc);
        Assert.True(rows.Count == 1, $"one current {calc} run for {tx}, found {rows.Count}: {string.Join(" || ", (await RunsAsync(fx, org, appliance)))}");
        return rows[0];
    }

    /// <summary>The results jsonb of a run as an object.</summary>
    public static async Task<JsonObject> ResultsAsync(TestDatabase fx, Guid org, Guid run) =>
        (JsonNode.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT results::text FROM app.calc_run WHERE id = @r", ("r", run)))) as JsonObject)!;

    public static async Task<JsonObject> InputsAsync(TestDatabase fx, Guid org, Guid run) =>
        (JsonNode.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT inputs::text FROM app.calc_run WHERE id = @r", ("r", run)))) as JsonObject)!;

    public static Task<long> RunCountAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_run WHERE series_key = @k", ("k", "appliance:" + appliance));

    public static Task<long> EmittedAsync(TestDatabase fx, Guid org, Guid run) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_run WHERE id = @r AND 'calc.limit_exceeded' = ANY(emitted_events)", ("r", run));

    public static Task<HttpResponseMessage> CalcReadAsync(ApiClient c, Guid tx) => c.GetAsync(CalcPath(tx));

    public static Task<HttpResponseMessage> RefreshAsync(ApiClient c, Guid appliance, string? op = null) => R9Calc.OpPostAsync(c, RefreshPath(appliance), new { }, op);

    /// <summary>The recompute job once (PEN-09) for the organization.</summary>
    public static Task RecomputeAsync(Guid org) => R9Calc.RecomputeAsync(org);

    // ------------------------------------------------------------------------------------------- documentation (spec 2.3, 3.3)

    public static Dictionary<string, object?> DocBody(Guid? document, string? receivedOn, string? certType = "Type II", string? certNo = "123456", Guid? supersedes = null,
        string? company = "Northwind Refrigeration", string? tech = "Eli Vance") => new()
    {
        ["contractorCompany"] = company, ["contractorTechnicianName"] = tech, ["certificationType"] = certType, ["certificationNumber"] = certNo, ["documentId"] = document,
        ["receivedOn"] = receivedOn, ["supersedesId"] = supersedes,
    };

    public static Task<HttpResponseMessage> DocAsync(ApiClient c, Guid tx, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, DocPath(tx), body, op);

    public static Task<long> AddendaAsync(TestDatabase fx, Guid org, Guid tx) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_transaction_addendum WHERE transaction_id = @t", ("t", tx));

    public static Task<Guid> DocumentAsync(TestDatabase fx, W w, Guid asset, string title = "Contractor service sheet") => R5.DocumentAsync(fx, w.X, asset, title + " " + Hex(4));

    // ------------------------------------------------------------------------------------------- cylinders (P6)

    public static Dictionary<string, object?> CylBody(Guid site, string code, string type, string size = "30.0000", string? tare = "8.0000", string condition = "virgin_purchased",
        string container = "refillable") => new()
    {
        ["id"] = null, ["siteId"] = site, ["cylinderCode"] = code, ["refrigerantType"] = type, ["condition"] = condition, ["containerClass"] = container, ["sizeLb"] = size,
        ["tareLb"] = tare, ["binId"] = null, ["notes"] = null,
    };

    public static Task<HttpResponseMessage> RegisterAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Cylinders, body, op);

    public static async Task<Guid> CylinderOkAsync(ApiClient c, Guid site, string code, string type, string size = "30.0000", string? tare = "8.0000", string condition = "virgin_purchased") =>
        R9Calc.Id(await R12Rec.CreatedAsync(await RegisterAsync(c, CylBody(site, code, type, size, tare, condition)), $"register cylinder {code}"));

    public static Dictionary<string, object?> EventBody(string kind, DateTimeOffset at, string? quantity = null, string? gross = null, string? tare = null, string? net = null,
        string? disposition = null, string? recipient = null, bool? reclaimer = null, string? disposedOn = null, bool? acknowledged = null, string? note = null,
        Guid? varianceOf = null, string? supplier = null, string? invoice = null) => new()
    {
        ["eventKind"] = kind, ["occurredAt"] = Iso(at), ["quantityLb"] = quantity, ["grossLb"] = gross, ["tareLb"] = tare, ["netLb"] = net, ["custodyUserId"] = null,
        ["supplierName"] = supplier, ["invoiceRef"] = invoice, ["dispositionCode"] = disposition, ["recipientName"] = recipient, ["recipientIsReclaimer"] = reclaimer,
        ["disposedOn"] = disposedOn, ["noticeAcknowledged"] = acknowledged, ["recoveryTransactionId"] = null, ["note"] = note, ["varianceOfId"] = varianceOf, ["lateReason"] = null,
    };

    public static Task<HttpResponseMessage> EventAsync(ApiClient c, Guid cylinder, Dictionary<string, object?> body, string? op = null, bool keepClock = false)
    {
        if (!keepClock && body["occurredAt"] is string s) Now = DateTimeOffset.Parse(s, CultureInfo.InvariantCulture).AddMinutes(5);
        return R9Calc.OpPostAsync(c, $"{Cylinders}/{cylinder}/events", body, op);
    }

    public static async Task<Guid> EventOkAsync(ApiClient c, Guid cylinder, Dictionary<string, object?> body, string what) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await EventAsync(c, cylinder, body), what));

    public static Task<HttpResponseMessage> EventReverseAsync(ApiClient c, Guid cylinder, Guid ev, string reason = "Recorded against the wrong cylinder", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Cylinders}/{cylinder}/events/{ev}/reverse", new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> RetireAsync(ApiClient c, Guid cylinder, string? reason = "Returned to supplier empty", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Cylinders}/{cylinder}/retire", new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static async Task RetireOkAsync(ApiClient c, Guid cylinder) => await R9Calc.OkAsync(await RetireAsync(c, cylinder), "retire the cylinder");

    /// <summary>The count events flagged and not yet explained (GET /refrigerant/cylinders/variances?siteId=).</summary>
    public static Task<JsonObject[]> VariancesAsync(ApiClient c, Guid site) => R9Calc.ListAsync(c, $"{Variances}?siteId={site}");

    public static bool Lists(JsonObject[] rows, Guid ev) => rows.Any(r => R9Calc.G(r, "id") == ev || R9Calc.G(r, "eventId") == ev);

    public static Task<HttpResponseMessage> CylGetAsync(ApiClient c, Guid cylinder) => c.GetAsync($"{Cylinders}/{cylinder}");

    /// <summary>The expected on hand of the cylinder read (balance.expectedOnHand) as scale-4 text.</summary>
    public static async Task<string> OnHandAsync(ApiClient c, Guid cylinder)
    {
        var view = await R9Calc.OkAsync(await CylGetAsync(c, cylinder), "GET the cylinder");
        var v = R9Calc.S(view["balance"], "expectedOnHand");
        Assert.True(v is not null, "the cylinder read carries balance.expectedOnHand: " + view.ToJsonString());
        return Lb4(v!);
    }

    public static string Lb4(string s) => decimal.Parse(s.Trim('"'), CultureInfo.InvariantCulture).ToString("0.0000", CultureInfo.InvariantCulture);

    public static Task<long> EventRowsAsync(TestDatabase fx, Guid org, Guid cylinder) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_cylinder_event WHERE cylinder_id = @c", ("c", cylinder));

    public static Task<string> EventColumnAsync(TestDatabase fx, Guid org, Guid ev, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce({column}::text, 'null') FROM app.refrigerant_cylinder_event WHERE id = @e", ("e", ev)));

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, string path, object body) => c.SendAsync(HttpMethod.Patch, path, body);

    // ------------------------------------------------------------------------------------------- reminder job (P7)

    public static async Task ReminderAsync(Guid org)
    {
        var types = new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Refrigerant" }.Select(n =>
        {
            try
            {
                return Assembly.Load(n);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }).OfType<Assembly>().SelectMany(a => a.GetTypes());
        var type = types.FirstOrDefault(t => t.IsClass && t.Name.Contains("ContractorDocumentation", StringComparison.Ordinal) && (t.Name.EndsWith("Job", StringComparison.Ordinal) || t.Name.EndsWith("Jobs", StringComparison.Ordinal)));
        Assert.True(type is not null, "spec 4: the daily Worker job refrigerant.contractor_documentation_reminder exists (a *ContractorDocumentation*Job type, P7)");
        var m = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(m is not null, $"{type.Name} has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
        await (Task)m!.Invoke(null, [JobServices.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None])!;
    }

    public static Task<long> NotificationsOfAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t", ("t", type));

    /// <summary>Superuser set-up (never asserted): the work order closed at <paramref name="at"/>.</summary>
    public static Task CloseOrderAtAsync(TestDatabase fx, Guid wo, DateTimeOffset at) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed', last_closed_at = @t, row_version = row_version + 1 WHERE id = @w", ("t", at), ("w", wo));

    // ------------------------------------------------------------------------------------------- people

    /// <summary>A person with <paramref name="verbs"/> at <paramref name="sites"/>.</summary>
    public static Task<R2Pack.Person> WithVerbsAsync(TestDatabase fx, W w, string who, Guid[] sites, params string[] verbs) => R4P.PersonAsync(fx, w.X, who, sites, verbs);

    /// <summary>Leo Marchetti: refrigerant view, create, edit (another person's rows) and calculations.create at Plant 1.</summary>
    public static Task<R2Pack.Person> LeoAsync(TestDatabase fx, W w) =>
        WithVerbsAsync(fx, w, "Leo", [w.Plant1], "refrigerant.view", "refrigerant.create", "refrigerant.edit", "assets.view", "calculations.view", "calculations.create");

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static void Is(HttpResponseMessage res, HttpStatusCode code, string what) =>
        Assert.True(res.StatusCode == code, $"{what}: expected {(int)code}, got {(int)res.StatusCode}: {res.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
}
