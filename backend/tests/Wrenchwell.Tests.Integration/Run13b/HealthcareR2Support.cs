using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2 QA helpers (Pack B2 Healthcare facilities, round R2 impairments and clocks: HCF-19 to HCF-26, HCF-28, HCF-29; Functional Spec
/// Healthcare R2 sections 3 to 9; Addendum HR5 to HR15, RC4 to RC6; the round's build contract), written red first before the round exists:
/// every new route is JSON over HTTP, every new column is read through to_jsonb(row) (a missing column reads null, never a 42703), the new
/// service and jobs are found by name, so the classes compile against R1 (07d172fe). Synthetic data only; reuses HR1 (worlds, the shipped
/// content, assets, reports), R9Clk (ONE mutable clock, hour sweep), R12Rec (non-person actors, links, audit marks), R3Sig (slot signing),
/// R6Q (timed entry job and rows). QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// J1. Content 1.0.1 (contract): record types hcf_impairment (regulated) and hcf_impairment_prompt_dismissal, clock healthcare.impairment_limit
///     (value 10 hours, breach_strict), settings healthcare.*, board / history sources. Tests read the 10 from the shipped clock template item
///     (<see cref="LimitHours"/>), never type it as a source number.
/// J2. Open body (flat, camelCase): {siteId, locationNodeId, assetId?, systemLabel?, reason, startAt, lateReason?, clientRecordKey?,
///     clientCapturedAt?} with X-Client-Operation-Id; 201 then 200 on replay with the same record. The view (GET /healthcare/impairments/{id})
///     answers the record id, status, assetId, locationNodeId, occurredAt, lateEntry, lateReason and the derived values; a derived value is read
///     from the view top level (camelCase), from "fields" (snake_case) or from "derived" (either), whichever carries it (<see cref="V"/>).
/// J3. Response body {choice, decidedBy, carriedOutBy, occurredAt, lateReason?, clientCapturedAt?, refEntryId?, reason?}; restoration body
///     {occurredAt, testNote, lateReason?, clientCapturedAt?} (the instant is occurredAt; restored_at is derived and refused); sign-remote
///     {method, reason, at, signature{meaning, credential, password, secondFactor}}; fire watch entries {slotNo, occurredAt, note, area,
///     clientCapturedAt?}, addendum {slotNo, occurredAt, note, area, reason}, end and renew {reason}. Entries are app.pack_record_entry rows
///     (kinds response and restoration, statuses recorded and superseded).
/// J4. Slot 1 (restoration_verified) is signed through the R1 slot route POST /pack-records/{id}/signatures (R3Sig), as R1 signs "Accepted by".
/// J5. Settings: PUT /healthcare/settings/{key} {siteId, value, reason, effectiveFrom} then POST /healthcare/settings/{id}/approve by a second
///     administrator (the Run 14 /refrigerant/settings shape; the contract names no route, QA assumption).
/// J6. Named roles: an organization role whose name is the role code (life_safety_officer, engineering_manager) holds the healthcare verbs; the
///     sweep resolves the codes of healthcare.warn_roles / healthcare.escalation_roles to its active holders at the site.
/// J7. The impairment's clock is the deadline clock of template healthcare.impairment_limit whose subject (directly or through its review task)
///     is the record; warnings and escalations are app.reminder_log claims of item types clock_hours_warning / clock_escalation on that clock.
/// J8. Non-person actors call the service HcfImpairmentService (method chosen by name: Open|Create, Respon, Restor, Remote, Accept, Dismiss)
///     through the R12Rec unit-of-work pattern; the generic sign through RecordSignatureService.SignAsync and status through
///     PackRecordService.ChangeStatusAsync.
/// J9. Reads are at the test clock (IClock, R9Clk.Now), never the database clock, so open elapsed values are deterministic.
/// </summary>
public static class HR2
{
    // ------------------------------------------------------------------------------------------- routes (spec 5)

    public const string Hc = HR1.V1 + "/healthcare";
    public const string Impairments = Hc + "/impairments";
    public const string Board = Impairments + "/board";
    public const string History = Impairments + "/history";
    public const string Accept = Hc + "/prompts/accept";
    public const string Dismiss = Hc + "/prompts/dismiss";
    public const string Dismissals = Hc + "/prompt-dismissals";
    public const string Settings = Hc + "/settings";
    public const string WorkOrders = HR1.V1 + "/work-orders";

    public static string ImpPath(Guid id) => $"{Impairments}/{id}";

    // ------------------------------------------------------------------------------------------- content (spec 3.1, contract)

    public const string ContentVersionR2 = "1.0.1";
    public const string ImpType = "hcf_impairment";
    public const string DismissalType = "hcf_impairment_prompt_dismissal";
    public const string LimitClock = "healthcare.impairment_limit";
    public const string ReviewTemplate = "hcf.impairment_clock";
    public const string BoardSource = "pack_hcf_impairment_board";
    public const string HistorySource = "pack_hcf_impairment_history";
    public const string DismissalSource = "pack_hcf_prompt_dismissals";
    /// <summary>The report definition code whose source is the board source (the contract names healthcare.impairment_board; read from the shipped content so either spelling serves).</summary>
    public static string BoardReport => ReportOf(BoardSource);
    public static string HistoryReport => ReportOf(HistorySource);

    public static string ReportOf(string source) =>
        (string?)Items(Root(), "report_definitions").FirstOrDefault(r => (string?)r["source"] == source)?["code"] ?? throw new InvalidOperationException("no report definition with source " + source);

    /// <summary>The meaning of slot 1 of hcf_impairment in the shipped content (the contract names restoration_verified).</summary>
    public static string SlotMeaning() =>
        (string?)Items(Root(), "signature_slot_rules").FirstOrDefault(r => (string?)r["record_type"] == ImpType && (int?)r["slot_no"] == 1)?["meaning"] ?? "restoration_verified";

    public const string WarnLeadKey = "healthcare.warn_lead_hours";
    public const string WarnRolesKey = "healthcare.warn_roles";
    public const string EscalationRolesKey = "healthcare.escalation_roles";
    public const string InternalLimitKey = "healthcare.internal_limit_hours";
    public const string LateMarginKey = "healthcare.late_margin_minutes";
    public const string FireWatchKey = "healthcare.fire_watch_interval_minutes";
    public const string DismissRolesKey = "healthcare.prompt_dismiss_notify_roles";

    public const string WarningNotice = "hcf_impairment_warning";
    public const string OverLimitNotice = "hcf_impairment_over_limit";
    public const string InternalNotice = "hcf_impairment_internal_limit";
    public const string DismissedNotice = "hcf_prompt_dismissed";

    public const string LifeSafetyOfficer = "life_safety_officer";
    public const string EngineeringManager = "engineering_manager";

    public const string Evacuated = "evacuated";
    public const string FireWatch = "fire_watch_established";
    public const string NotRequired = "not_required_restored_within_limit"; // F1542: the stored code (the screen shows "Not required: restored within the limit")

    /// <summary>A short key part of an actor source (the AI source "ai" is two characters; QA self-correction of the Substring fixture).</summary>
    public static string K(string source) => source.Length > 3 ? source[..3] : source;

    // events (spec 6)
    public const string Opened = "healthcare.impairment.opened";
    public const string ResponseRecorded = "healthcare.impairment.response_recorded";
    public const string ResponseSuperseded = "healthcare.impairment.response_superseded";
    public const string RestorationRecorded = "healthcare.impairment.restoration_recorded";
    public const string RestorationSigned = "healthcare.impairment.restoration_signed";
    public const string Closed = "healthcare.impairment.closed";
    public const string InternalPassed = "healthcare.impairment.internal_limit_passed";
    public const string ActionRefused = "healthcare.impairment.action_refused";
    public const string SignRefused = "healthcare.impairment.sign_refused";
    public const string PlanStarted = "healthcare.firewatch.plan_started";
    public const string FwEntryRecorded = "healthcare.firewatch.entry_recorded";
    public const string PlanEnded = "healthcare.firewatch.plan_ended";
    public const string PromptAccepted = "healthcare.prompt.accepted";
    public const string PromptDismissed = "healthcare.prompt.dismissed";

    // codes (contract)
    public const string SeparationOfDuties = "separation_of_duties";
    public const string VerifierAvailable = "verifier_available";
    public const string SlotTaken = "timed_entry_slot_taken";
    public const string CapturedInFuture = "captured_in_future";
    public const string ServiceName = "HcfImpairmentService";

    public static readonly string[] DerivedFields =
        ["restored_at", "elapsed_seconds", "over_limit", "internal_limit_passed", "response_value", "limit_passed_no_response", "calc_run_id", "delivery_state"];

    // ------------------------------------------------------------------------------------------- content reads (J1)

    /// <summary>The limit value of the shipped clock template item healthcare.impairment_limit (the one owner of the number, HR6).</summary>
    public static int LimitHours()
    {
        var item = Item(Root(), "clock_templates", LimitClock);
        var v = item["value"] ?? item["version"]?["length"] ?? item["length"];
        Assert.True(v is not null, "the shipped clock template carries its value: " + item.ToJsonString());
        return int.Parse(v!.ToString(), CultureInfo.InvariantCulture);
    }

    public static long LimitSeconds() => LimitHours() * 3600L;

    // ------------------------------------------------------------------------------------------- time (H1 of R1)

    /// <summary>The site-local fall-back Sunday (first Sunday of November) of the scenario year (2027-11-07 when Y is 2027).</summary>
    public static (int Month, int Day) FallBack() => (11, FirstSunday(R5.Y, 11, 1));

    /// <summary>The spring-forward Sunday (second Sunday of March) of the scenario year (2027-03-14 when Y is 2027).</summary>
    public static (int Month, int Day) SpringForward() => (3, FirstSunday(R5.Y, 3, 8));

    private static int FirstSunday(int year, int month, int fromDay)
    {
        var d = new DateOnly(year, month, fromDay);
        while (d.DayOfWeek != DayOfWeek.Sunday) d = d.AddDays(1);
        return d.Day;
    }

    // ------------------------------------------------------------------------------------------- the world

    public static readonly string[] DanaVerbs =
    [
        "healthcare.view", "healthcare.create", "pack_records.view", "pack_records.create", "pack_records.edit", "assets.view", "assets.edit", "work_orders.view",
        "work_orders.edit", "reports.view",
    ];

    public static readonly string[] OfficerVerbs =
        ["healthcare.view", "healthcare.sign", "healthcare.export", "pack_records.view", "pack_records.sign", "reports.view", "reports.export", "assets.view"];

    public static readonly string[] ManagerVerbs = ["healthcare.view", "healthcare.sign", "pack_records.view", "pack_records.sign", "reports.view", "assets.view"];

    /// <summary>
    /// An impairment world: W (R1, the shipped pack on at Plant 1 = "North Campus"), building East Wing with East Wing level 3, sprinkler asset
    /// SP-E3 there; Dana Ortiz (technician verbs), Ravi Menon (role life_safety_officer, sign), Tom Becker (role engineering_manager, sign).
    /// </summary>
    public sealed record IW(W W, R2Pack.Person Dana, R2Pack.Person Ravi, R2Pack.Person Tom, Guid EastWing, Guid Level3, Guid Sprinkler, Guid OfficerRole, Guid ManagerRole)
    {
        public Guid Org => W.Org;

        public Guid Site => W.Plant1;

        public ApiClient Admin => W.Dana;
    }

    public static async Task<IW> ImpWorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool alsoPlant2 = false)
    {
        var w = await WorldAsync(fx, "i2" + key, at ?? At(6, 15, 7), alsoPlant2);
        var eastWing = await fx.LocationAsync(w.Org, w.Plant1, "East Wing " + Hex(4));
        var level3 = await fx.LocationAsync(w.Org, eastWing, "East Wing level 3 " + Hex(4));
        var sprinkler = await SystemAsync(fx, w, level3, "SP-E3");
        var officer = await NamedRoleAsync(w.Dana, LifeSafetyOfficer, OfficerVerbs);
        var manager = await NamedRoleAsync(w.Dana, EngineeringManager, ManagerVerbs);
        var dana = await R4P.PersonAsync(fx, w.X, "Dana", [w.Plant1], DanaVerbs);
        var ravi = await R2Pack.PersonAsync(fx, w.X, officer, "Ravi", w.Plant1);
        var tom = await R2Pack.PersonAsync(fx, w.X, manager, "Tom", w.Plant1);
        return new IW(w, dana, ravi, tom, eastWing, level3, sprinkler, officer, manager);
    }

    /// <summary>A sprinkler-system asset (pack class hcf_sprinkler_system) named <paramref name="name"/> at <paramref name="location"/>.</summary>
    public static async Task<Guid> SystemAsync(TestDatabase fx, W w, Guid location, string name, string classCode = SprinklerClass) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(w.Dana, AssetBody(await ClassAsync(fx, w, classCode), location, name)), "create system " + name));

    /// <summary>An organization role named exactly <paramref name="name"/> (J6) with <paramref name="permissions"/>.</summary>
    public static async Task<Guid> NamedRoleAsync(ApiClient admin, string name, params string[] permissions) =>
        R9Calc.Id(await R9Calc.OkAsync(await admin.PostAsync(HR1.V1 + "/roles",
            new { name, description = "QA healthcare named role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role " + name));

    public static Task<R2Pack.Person> PersonWithAsync(TestDatabase fx, IW i, Guid role, string who, Guid? site = null) => R2Pack.PersonAsync(fx, i.W.X, role, who, site ?? i.Site);

    public static Task<R2Pack.Person> VerbPersonAsync(TestDatabase fx, IW i, string who, Guid site, params string[] verbs) => R4P.PersonAsync(fx, i.W.X, who, [site], verbs);

    /// <summary>Deactivates users (set-up SQL, never asserted; the Run 14 REF-09 pattern) so they are not "another eligible signer".</summary>
    public static async Task DeactivateAsync(TestDatabase fx, params Guid[] users)
    {
        foreach (var u in users)
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET status = 'deactivated', deactivated_at = now() WHERE id = @u", ("u", u));
    }

    // ------------------------------------------------------------------------------------------- settings (J5)

    public static Task<HttpResponseMessage> DraftSettingAsync(ApiClient c, string key, Guid? site, object? value, string? reason = "Licensee written procedure", string? op = null)
    {
        // FX13b-7: the operation id travels with this request only, never the shared Headers
        return c.PutAsync($"{Settings}/{key}", new Dictionary<string, object?> { ["siteId"] = site, ["value"] = value, ["reason"] = reason,
            ["effectiveFrom"] = Day(Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(Now, Chicago)) }, ApiClient.Op(op ?? Guid.NewGuid().ToString(), R9Calc.OpHeader));
    }

    public static Task<HttpResponseMessage> ApproveSettingAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, $"{Settings}/{id}/approve", new { });

    /// <summary>Administrator A drafts <paramref name="key"/> for Plant 1, administrator B approves (two people).</summary>
    public static async Task<Guid> SettingOkAsync(IW i, string key, object value, string reason = "Licensee written procedure")
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(i.Admin, key, i.Site, value, reason), $"draft {key}"));
        await R9Calc.OkAsync(await ApproveSettingAsync(i.W.Ines, id), $"approve {key}");
        return id;
    }

    // ------------------------------------------------------------------------------------------- bodies (J2, J3)

    public static Dictionary<string, object?> OpenBody(IW i, DateTimeOffset startAt, string? reason = "Zone valve closed for pipe repair", string? lateReason = null,
        string? key = null, DateTimeOffset? captured = null, Guid? asset = null, bool noAsset = false, Guid? location = null, string? systemLabel = null, Guid? site = null) => new()
    {
        ["siteId"] = site ?? i.Site, ["locationNodeId"] = location ?? i.Level3, ["assetId"] = noAsset ? null : asset ?? i.Sprinkler,
        ["systemAssetId"] = noAsset ? null : asset ?? i.Sprinkler, ["systemLabel"] = systemLabel,
        ["reason"] = reason, ["startAt"] = startAt, ["lateReason"] = lateReason, ["clientRecordKey"] = key, ["clientCapturedAt"] = captured,
    };

    public static Dictionary<string, object?> ResponseBody(string? choice, Guid? decidedBy, Guid? carriedOutBy, DateTimeOffset? occurredAt, string? lateReason = null,
        Guid? refEntry = null, string? reason = null, DateTimeOffset? captured = null) => new()
    {
        ["choice"] = choice, ["decidedBy"] = decidedBy, ["carriedOutBy"] = carriedOutBy, ["occurredAt"] = occurredAt, ["lateReason"] = lateReason, ["refEntryId"] = refEntry,
        ["reason"] = reason, ["clientCapturedAt"] = captured,
    };

    public static Dictionary<string, object?> RestoreBody(DateTimeOffset? occurredAt, string? testNote = "Flow switch test after the valve reopened", string? lateReason = null,
        DateTimeOffset? captured = null) => new()
    {
        ["occurredAt"] = occurredAt, ["restoredAt"] = occurredAt, ["testNote"] = testNote, ["lateReason"] = lateReason, ["clientCapturedAt"] = captured,
    };

    public static Dictionary<string, object?> RemoteBody(TestDatabase fx, string? method, string? reason, DateTimeOffset? at) => new()
    {
        ["method"] = method, ["reason"] = reason, ["at"] = at, ["password"] = fx.Password, ["credential"] = fx.Password, ["secondFactorCode"] = null,
        ["signature"] = new Dictionary<string, object?> { ["meaning"] = SlotMeaning(), ["credential"] = fx.Password, ["password"] = fx.Password, ["secondFactor"] = null },
    };

    /// <summary>
    /// QA alignment (R2 review fix item D, F1545 revised, disclosed): the remote sign body names the record version it signs (recordVersion, from
    /// the impairment view as <paramref name="reader"/> reads it); a missing version is 422 errors.recordVersion.
    /// </summary>
    public static async Task<Dictionary<string, object?>> VersionedAsync(ApiClient reader, Guid id, Dictionary<string, object?> body)
    {
        body["recordVersion"] = (int?)(await ViewAsync(reader, id))["recordVersion"] ?? 0;
        return body;
    }

    public static Dictionary<string, object?> FwEntryBody(int? slot, DateTimeOffset? occurredAt, string? note = "No smoke, doors latched", string? area = "East Wing level 3 corridor",
        DateTimeOffset? captured = null) => new()
    {
        ["slotNo"] = slot, ["occurredAt"] = occurredAt, ["note"] = note, ["area"] = area, ["clientCapturedAt"] = captured,
    };

    // ------------------------------------------------------------------------------------------- calls

    public static Task<HttpResponseMessage> OpenAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Impairments, body, op);

    public static async Task<Guid> OpenOkAsync(ApiClient c, Dictionary<string, object?> body, string what = "open the impairment", string? op = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await OpenAsync(c, body, op), what));

    public static Task<HttpResponseMessage> GetImpAsync(ApiClient c, Guid id) => c.GetAsync(ImpPath(id));

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await GetImpAsync(c, id), $"GET impairment {id}");

    public static Task<HttpResponseMessage> RespondAsync(ApiClient c, Guid id, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/responses", body, op);

    public static Task<HttpResponseMessage> RestoreAsync(ApiClient c, Guid id, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/restoration", body, op);

    public static Task<HttpResponseMessage> SignRemoteAsync(ApiClient c, Guid id, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/sign-remote", body, op);

    public static Task<HttpResponseMessage> FwStartAsync(ApiClient c, Guid id, string? op = null) => R9Calc.OpPostAsync(c, $"{ImpPath(id)}/fire-watch", new { }, op);

    public static Task<HttpResponseMessage> FwEntryAsync(ApiClient c, Guid id, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/fire-watch/entries", body, op);

    public static Task<HttpResponseMessage> FwAddendumAsync(ApiClient c, Guid id, int slot, DateTimeOffset occurredAt, string note, string? reason, string? area = null) =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/fire-watch/addendum", new Dictionary<string, object?>
        {
            ["slotNo"] = slot, ["occurredAt"] = occurredAt, ["note"] = note, ["area"] = area, ["reason"] = reason,
        });

    public static Task<HttpResponseMessage> FwEndAsync(ApiClient c, Guid id, string? reason = "Watch no longer needed") =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/fire-watch/end", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> FwRenewAsync(ApiClient c, Guid id, string? reason = "Plan slots used up; watch continues") =>
        R9Calc.OpPostAsync(c, $"{ImpPath(id)}/fire-watch/renew", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> ElapsedAsync(ApiClient c, Guid id) => c.GetAsync($"{ImpPath(id)}/elapsed");

    public static async Task<JsonObject> ElapsedOkAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await ElapsedAsync(c, id), "GET elapsed");

    public static string Query(string path, Guid? site = null, Guid? building = null, Guid? system = null, string? from = null, string? to = null, bool? overLimit = null,
        bool? noResponse = null)
    {
        var q = new List<string>();
        if (site is { } s) q.Add("siteId=" + s);
        if (building is { } b) q.Add("buildingId=" + b);
        if (system is { } y) q.Add("systemAssetId=" + y);
        if (from is not null) q.Add("from=" + from);
        if (to is not null) q.Add("to=" + to);
        if (overLimit is { } o) q.Add("overLimit=" + (o ? "true" : "false"));
        if (noResponse is { } n) q.Add("noResponse=" + (n ? "true" : "false"));
        return q.Count == 0 ? path : path + "?" + string.Join("&", q);
    }

    public static async Task<JsonObject[]> RowsAsync(ApiClient c, string path) =>
        R9Calc.Items((await R9Calc.OkAsync(await c.GetAsync(path), "GET " + path))["items"]);

    public static JsonObject? RowOf(JsonObject[] rows, Guid record) =>
        rows.FirstOrDefault(r => R9Calc.S(r, "id") == record.ToString() || R9Calc.S(r, "recordId") == record.ToString());

    public static Task<HttpResponseMessage> AcceptAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Accept, body, op);

    public static Task<HttpResponseMessage> DismissAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Dismiss, body, op);

    public static Dictionary<string, object?> AcceptBody(IW i, Guid asset, DateTimeOffset startAt, Guid? workOrder = null, Guid? statusEvent = null,
        string? reason = "Zone valve closed for pipe repair") => new()
    {
        ["siteId"] = i.Site, ["assetId"] = asset, ["workOrderId"] = workOrder, ["statusEventId"] = statusEvent, ["locationNodeId"] = i.Level3, ["startAt"] = startAt,
        ["reason"] = reason,
    };

    public static Dictionary<string, object?> DismissBody(Guid asset, string? reason, Guid? workOrder = null, Guid? statusEvent = null) => new()
    {
        ["assetId"] = asset, ["workOrderId"] = workOrder, ["statusEventId"] = statusEvent, ["reason"] = reason,
    };

    // ------------------------------------------------------------------------------------------- reading the view (J2)

    private static string Camel(string snake)
    {
        var parts = snake.Split('_');
        return parts[0] + string.Concat(parts.Skip(1).Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    /// <summary>A value of the view: top level camelCase, then fields.snake, then derived.camel / derived.snake; null when absent or JSON null.</summary>
    public static string? V(JsonNode? view, string snake)
    {
        foreach (var node in new[] { view?[Camel(snake)], view?[snake], view?["fields"]?[snake], view?["fields"]?[Camel(snake)], view?["derived"]?[Camel(snake)], view?["derived"]?[snake] })
        {
            if (node is null) continue;
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            var text = node.ToJsonString();
            if (text != "null") return text.Trim('"');
        }

        return null;
    }

    public static bool? B(JsonNode? view, string snake) => V(view, snake) is { } s ? s.Equals("true", StringComparison.OrdinalIgnoreCase) : null;

    public static long? L(JsonNode? view, string snake) => V(view, snake) is { } s && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (long)d : null;

    // ------------------------------------------------------------------------------------------- database truth

    public static Task<long> ImpairmentsAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c", ("c", ImpType));

    public static Task<long> DismissalRecordsAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c", ("c", DismissalType));

    /// <summary>"status|occurred_at (UTC iso)|late_entry|late_reason|source_ref|fields" of a pack record (owner context).</summary>
    public static async Task<(string Status, string OccurredAt, bool Late, string LateReason, string SourceRef, JsonObject Fields)> RowAsync(TestDatabase fx, Guid org, Guid record)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.status, coalesce(to_char(r.occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), ''), coalesce(r.late_entry, false)::text, coalesce(r.late_reason, ''),
                   coalesce(to_jsonb(r)->>'source_ref', ''), coalesce(r.fields::text, '{}')
            FROM app.pack_record r WHERE r.id = @r
            """, ("r", record)));
        Assert.True(rows.Count == 1, $"pack record {record} exists");
        var p = rows[0].Split('|', 6);
        return (p[0], p[1], p[2] == "true", p[3], p[4], (JsonNode.Parse(p[5]) as JsonObject) ?? []);
    }

    public static string? F(JsonObject fields, string key) => fields[key] is { } n ? (n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString()) : null;

    /// <summary>The deadline clocks of the impairment (J7) as "id|deadline_status|satisfied_at iso|due_at iso".</summary>
    public static Task<List<string>> ClockRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT k.id::text, coalesce(k.deadline_status, ''), coalesce(to_char(k.satisfied_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), ''),
                   coalesce(to_char((to_jsonb(k)->>'due_at')::timestamptz AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), '')
            FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            LEFT JOIN app.review_task r ON r.org_id = k.org_id AND r.clock_id = k.id
            WHERE t.code = @code AND (k.subject_id = @r OR r.subject_id = @r) ORDER BY k.created_at
            """, ("code", LimitClock), ("r", record)));

    public static async Task<(Guid Id, string Status, string SatisfiedAt, string DueAt)> ClockAsync(TestDatabase fx, Guid org, Guid record)
    {
        var rows = await ClockRowsAsync(fx, org, record);
        Assert.True(rows.Count == 1, $"the impairment {record} has exactly one {LimitClock} clock, found {rows.Count}: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|');
        return (Guid.Parse(p[0]), p[1], p[2], p[3]);
    }

    public static Task<long> ClaimsAsync(TestDatabase fx, Guid org, Guid clock, string itemType, Guid? user = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c AND item_type = @t AND (@u::uuid IS NULL OR recipient_user_id = @u::uuid)",
            ("c", clock), ("t", itemType), ("u", user));

    public static Task<long> ClaimsToAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE recipient_user_id = @u AND item_type IN ('clock_hours_warning', 'clock_escalation')", ("u", user));

    public const string WarningItem = "clock_hours_warning";
    public const string EscalationItem = "clock_escalation";

    /// <summary>Entries of the record as "id|entry_kind|status|ref_entry_id|fields".</summary>
    public static Task<List<string>> EntryRowsAsync(TestDatabase fx, Guid org, Guid record, string? kind = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, entry_kind, status, coalesce(ref_entry_id::text, ''), fields::text FROM app.pack_record_entry
            WHERE pack_record_id = @r AND (@k::text IS NULL OR entry_kind = @k::text) ORDER BY seq
            """, ("r", record), ("k", kind)));

    public static Task<long> CalcRunsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_run WHERE calculation_name = 'impairment_elapsed' AND (subject_id = @r OR inputs::text LIKE '%' || @t || '%')",
            ("r", record), ("t", record.ToString()));

    /// <summary>
    /// F1537 (Developer ruling, disclosed): no calc_run is written at restoration; the stored elapsed_seconds and over_limit must equal the
    /// whole-second arithmetic of the stored start_at and restored_at against the snapshotted limit (computed here independently). Returns the seconds.
    /// </summary>
    public static async Task<long> StoredElapsedMatchesAsync(TestDatabase fx, Guid org, Guid record)
    {
        var f = (await RowAsync(fx, org, record)).Fields;
        static DateTimeOffset I(string? s) => DateTimeOffset.Parse(s!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        Assert.False(string.IsNullOrEmpty(F(f, "restored_at")), "restored_at is stored: " + f.ToJsonString());
        var seconds = (I(F(f, "restored_at")).UtcTicks - I(F(f, "start_at")).UtcTicks) / TimeSpan.TicksPerSecond;
        var limit = long.Parse(F(f, "limit_hours_applied") ?? LimitHours().ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        Assert.Equal(seconds.ToString(CultureInfo.InvariantCulture), F(f, "elapsed_seconds"));
        Assert.Equal(seconds > limit * 3600 ? "true" : "false", F(f, "over_limit"));
        return seconds;
    }

    /// <summary>The fire watch plans of the record as "id|state|interval_minutes|end_reason".</summary>
    public static Task<List<string>> PlansAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, state, coalesce(to_jsonb(p)->>'interval_minutes', ''), coalesce(to_jsonb(p)->>'end_reason', '') FROM app.timed_entry_plan p
            WHERE parent_id = @r ORDER BY created_at
            """, ("r", record)));

    public static Task<long> AuditAboutAsync(TestDatabase fx, Guid org, string action, Guid record) => R3Sig.AuditAboutAsync(fx, org, action, record);

    public static Task<long> AuditAnyAsync(TestDatabase fx, Guid org, string action) => R9Calc.AuditAsync(fx, org, action);

    /// <summary>The audit rows of <paramref name="action"/> after <paramref name="seq"/> as "actor_kind|new_value".</summary>
    public static Task<List<string>> AuditRowsSinceAsync(TestDatabase fx, Guid org, string action, long seq) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(actor_kind, ''), coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND seq > @s ORDER BY seq",
            ("a", action), ("s", seq)));

    // ------------------------------------------------------------------------------------------- the signing chain

    /// <summary>
    /// A closed test record to link as restoration_test: an hcf_outside_party_test by a recorder, accepted (slot 1) by an administrator, on
    /// <paramref name="asset"/> when given (else a new fire pump asset). QA alignment (Gate 4 CSE-14, disclosed): the restoration test must concern
    /// the impaired system asset, so callers whose impairment names one pass it.
    /// </summary>
    public static async Task<Guid> ClosedTestAsync(TestDatabase fx, IW i, Guid? asset = null)
    {
        var w = i.W;
        var marcus = await PersonAsync(fx, w, "Marcus");
        var ines = await AdminPersonAsync(fx, w, "Ines");
        var gen = asset ?? await AssetAsync(fx, w, PowerClass, "Fire pump " + Hex(3));
        var report = await DocumentAsync(fx, w, "Flow switch test report");
        var test = await RecordAsync(marcus.Client, Body(Outside, w.Plant1, "Flow switch test", OutsideFields(gen, "pass", report, Now.AddMinutes(-20)), asset: gen), "the flow test");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, ines, test, 1), "the flow test is accepted");
        return test;
    }

    public static Task<HttpResponseMessage> LinkTestAsync(ApiClient c, Guid record, Guid test) => R12Rec.LinkAsync(c, record, "pack_record", test, role: "restoration_test");

    /// <summary>Open at <paramref name="start"/> (Dana), restore at <paramref name="restored"/> (by <paramref name="restorer"/>, default Dana), link a closed test.</summary>
    public static async Task<Guid> RestoredAsync(TestDatabase fx, IW i, DateTimeOffset start, DateTimeOffset restored, R2Pack.Person? restorer = null, bool link = true,
        Dictionary<string, object?>? open = null)
    {
        Now = start.AddMinutes(2);
        var id = await OpenOkAsync(i.Dana.Client, open ?? OpenBody(i, start));
        Now = restored.AddMinutes(2);
        await R9Calc.OkAsync(await RestoreAsync((restorer ?? i.Dana).Client, id, RestoreBody(restored)), "record the restoration");
        // CSE-14 alignment: the test is of the impairment's system asset (the open body's assetId; the default body names i.Sprinkler)
        var system = (open ?? OpenBody(i, start))["assetId"] as Guid?;
        if (link) await R9Calc.OkAsync(await LinkTestAsync(i.Admin, id, await ClosedTestAsync(fx, i, system)), "link the restoration test");
        return id;
    }

    // ------------------------------------------------------------------------------------------- non-person actors (J8)

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Calls the first public method of <see cref="ServiceName"/> whose name contains one of <paramref name="keywords"/> (most parameters wins)
    /// in a unit of work of <paramref name="org"/> as the actor, Guid parameters from <paramref name="ids"/> in order, the request from
    /// <paramref name="request"/> (camelCase). The exception thrown, or null (the R12Rec.InvokeAsync pattern).
    /// </summary>
    public static Task<Exception?> InvokeHcAsync(Guid org, ActorKind kind, Guid actorId, string source, string[] keywords, object? request = null, Guid[]? ids = null)
    {
        try
        {
            Assembly.Load("Wrenchwell.Modules.Healthcare");
        }
        catch (FileNotFoundException)
        {
        }

        // J8: the contract's HcfImpairmentService, or the as-built ImpairmentService / ImpairmentPrompts (accept, dismiss), whichever has the method
        var name = HcServiceNames.FirstOrDefault(n => R3Sig.TypeNamed(n) is { } t && t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Any(x => keywords.Any(k => x.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))) ?? ServiceName;
        return InvokeServiceAsync(org, kind, actorId, source, name, keywords, request, ids);
    }

    public static readonly string[] HcServiceNames = [ServiceName, "ImpairmentService", "ImpairmentPrompts", "HcfImpairmentPrompts"];

    /// <summary>The general form of <see cref="InvokeHcAsync"/>: string parameters take <paramref name="strings"/> in order (null after them).</summary>
    public static async Task<Exception?> InvokeServiceAsync(Guid org, ActorKind kind, Guid actorId, string source, string typeName, string[] keywords, object? request = null,
        Guid[]? ids = null, string[]? strings = null, string[]? scopes = null)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Healthcare", "Wrenchwell.Modules.Config", "Wrenchwell.Modules.Retention" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = R3Sig.TypeNamed(typeName);
        Assert.True(type is not null, $"the service {typeName} exists (J8)");
        // the first keyword that names a method wins (so PrepareRemote is preferred to Remote), then the overload with the most parameters
        var m = keywords.Select(k => type!.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(x => typeof(Task).IsAssignableFrom(x.ReturnType) && x.Name.Contains(k, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.GetParameters().Length).FirstOrDefault())
            .FirstOrDefault(x => x is not null);
        Assert.True(m is not null, $"{typeName} has a method named with one of {string.Join(", ", keywords)}");
        var json = JsonSerializer.Serialize(request ?? new { }, Web);
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            if (scopes is not null) actor.CredentialScopes = scopes; // D7 ruling: an API key that can see the record (its scopes, all sites)
            var svc = sp.GetService(type) ?? ActivatorUtilities.CreateInstance(sp, type);
            var g = 0;
            var s = 0;
            var args = m!.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? (ids is { } a && g < a.Length ? a[g++] : Guid.Empty)
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : p.ParameterType == typeof(string) ? (strings is { } sv && s < sv.Length ? sv[s++] : null)
                : JsonSerializer.Deserialize(json, p.ParameterType, Web)).ToArray();
            await (Task)m.Invoke(svc, args)!;
            return 0;
        }));
        return ex is TargetInvocationException t ? t.InnerException : ex;
    }

    public static readonly string[] OpenWords = ["Open", "Create"];
    public static readonly string[] ResponseWords = ["Respon"];
    public static readonly string[] RestoreWords = ["Restor"];
    public static readonly string[] RemoteWords = ["SignRemote", "PrepareRemote", "Remote"];
    public static readonly string[] AcceptWords = ["Accept"];
    public static readonly string[] DismissWords = ["Dismiss"];

    /// <summary>The non-person actors of the contract (kind, source, DB actor_kind): rule, import_batch, sync, ai, system, API key.</summary>
    public static IEnumerable<object[]> NonPersons() =>
    [
        [ActorKind.Rule, "rule", "rule"], [ActorKind.User, "import_batch", "user"], [ActorKind.User, "sync", "user"], [ActorKind.Ai, "ai", "ai"],
        [ActorKind.SystemJob, "job", "system_job"], [ActorKind.ServiceAccount, "api", "service_account"],
    ];

    public static Guid ActorIdFor(ActorKind kind, IW i) => kind == ActorKind.User ? i.Dana.Id : Guid.CreateVersion7();

    public static void IsPersonOnly(Exception? ex, string what) =>
        Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, $"{what}: refused 403 {PersonOnly}: {R12Rec.Show(ex)}");

    /// <summary>One refusal row survived the rolled-back unit: records.regulatedaction.refused or healthcare.impairment.action_refused with the actor kind.</summary>
    public static async Task OneHcRefusalAsync(TestDatabase fx, Guid org, long seq, string dbKind, string what)
    {
        var all = await R12Rec.AuditSinceAsync(fx, org, seq);
        var rows = all.Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1, $"{what}: exactly one audit row for the refused attempt, got {rows.Count}: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|', 5);
        Assert.True((p[0] == RegulatedRefused || p[0] == ActionRefused) && p[1] == dbKind, $"{what}: one refusal row with actor_kind {dbKind}: {rows[0]}");
    }

    // ------------------------------------------------------------------------------------------- jobs

    /// <summary>Runs the first Worker type whose name contains <paramref name="part"/> and has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken).</summary>
    public static async Task NamedJobAsync(string part, Guid org, DateTimeOffset at, int times = 1)
    {
        try
        {
            Assembly.Load("Wrenchwell.Modules.Healthcare");
        }
        catch (FileNotFoundException)
        {
        }

        var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.OfType<Type>();
                }
            })
            .FirstOrDefault(t => t.IsClass && t.Name.Contains(part, StringComparison.Ordinal)
                && t.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]) is not null);
        Assert.True(type is not null, $"a Worker job named *{part}* with a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken) exists");
        var run = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)])!;
        Now = at;
        var scopes = JobServices.GetRequiredService<IServiceScopeFactory>();
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)run.Invoke(null, [scopes, org, CancellationToken.None])!)));
    }

    public static Task InternalLimitJobAsync(Guid org, DateTimeOffset at, int times = 1) => NamedJobAsync("ImpairmentInternalLimit", org, at, times);

    // ------------------------------------------------------------------------------------------- work orders and status (HCF-26)

    /// <summary>A corrective work order on <paramref name="asset"/> created by administrator A (backdated 800 days, Run 4 A4).</summary>
    public static async Task<Guid> OrderOnAsync(TestDatabase fx, IW i, Guid asset, Guid location)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = "Zone valve repair " + Hex(3), ["description"] = "Synthetic QA order (Run 13b R2)",
            ["typeId"] = await fx.ListValueAsync(i.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(i.Org, "Work order priority", "routine"),
            ["locationId"] = location, ["assetIds"] = new[] { asset }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
            ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        };
        var wo = R9Calc.Id(await R9Calc.OkAsync(await i.Admin.PostAsync(WorkOrders, body), "create the work order on the system"));
        await Wrenchwell.Tests.Integration.Run4.R1b.BackdateOrderAsync(fx, wo, 800);
        return wo;
    }

    public static async Task<HttpResponseMessage> MoveAsync(ApiClient c, Guid wo, string transition)
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{WorkOrders}/{wo}"), "GET work order"))["rowVersion"]!;
        return await R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/transitions", new Dictionary<string, object?>
        {
            ["transition"] = transition, ["rowVersion"] = rv, ["reasonId"] = null, ["reasonText"] = null, ["occurredAt"] = null, ["lateReason"] = null,
            ["scheduledStart"] = null, ["gateReason"] = null,
        });
    }

    /// <summary>Approve (administrator A), acknowledge the safety panel (answer ignored), start (administrator A); the start answer.</summary>
    public static async Task<HttpResponseMessage> StartOrderAsync(ApiClient c, Guid wo)
    {
        await R9Calc.OkAsync(await MoveAsync(c, wo, "approve"), "approve the order");
        _ = await R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/safety-ack", new Dictionary<string, object?> { ["occurredAt"] = null });
        return await MoveAsync(c, wo, "start");
    }

    public static async Task<HttpResponseMessage> OutOfServiceAsync(TestDatabase fx, IW i, Guid asset)
    {
        var breakdown = await fx.ListValueAsync(i.Org, "Out-of-service reason", "breakdown");
        return await R5.StatusAsync(i.Admin, asset, new() { ["status"] = "out_of_service", ["reasonValueId"] = breakdown, ["confirmations"] = Array.Empty<string>() });
    }

    /// <summary>The prompts of an answer (work order view or status answer), "prompts" at the top level or under "view".</summary>
    public static JsonObject[] Prompts(JsonNode? answer) => R9Calc.Items(answer?["prompts"] ?? answer?["view"]?["prompts"]);

    public static bool HasPrompt(JsonNode? answer, Guid asset) =>
        Prompts(answer).Any(p => R9Calc.S(p, "code") == "open_impairment" && (R9Calc.S(p, "assetId") is null || R9Calc.S(p, "assetId") == asset.ToString()));

    public static async Task<string> TextOf(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static HttpStatusCode Code(HttpResponseMessage res) => res.StatusCode;
}
