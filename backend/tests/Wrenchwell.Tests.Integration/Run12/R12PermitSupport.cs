using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b QA helpers (the permit engine: SAF-01, SAF-47, SAF-48, SAF-50, SAF-51; Functional Spec Safety R2 sections 2 to 5 and 9; Addendum
/// S17 (a) to (j), S27, S34, S37; forks F502, F503, F513, F525, F526, F527, F668), written red first. Synthetic data only. Reuses R12Pack
/// (loader, switch), R12Rec (role templates, services driven directly, database clock, audit marks), R5 (Run 9 permit routes, signing) and
/// R9Clk (ONE mutable API clock). QA seams assumed (each lives here once; the Developer honours them or raises them at Gate 4):
/// M1. Fixture pack permits_r2.pack.json (a fresh family pack per test, umbrella safety, no notice), loaded through IPackContentLoader and
///     switched on at South ("Plant 1", America/Chicago). Manifest key permit_templates: items {code, name, legally_required, citation, starter,
///     starter_label, selector? {group, flag_code, when_flag}, version {max_duration_minutes, duration_required, cancel_signer_role,
///     cancel_requires_signature, retention_months | retention_days, program_review_months?, offline_start_allowed, reminder_lead_minutes,
///     min_wait_minutes?, early_close?, anchor_field?, min_wait_condition? {field_key, in[] | equals}, fields[{key, label, type, required,
///     choices?, locked?, post_sign?, role_code?, required_when?, counts_entrants?, starter, starter_label}], signer_slots[{slot_no, meaning,
///     role_code, signer_field, required}]}}. Template codes cse_entry, hot_work_covered (hard stop, when_flag true), hot_work_internal (warn,
///     when_flag false), selector group hot_work, flag "&lt;pack&gt;.covered_process" (the fixture's stand-in for safety.hot_work_covered_process,
///     F513), role templates entry_supervisor, issuer, fire_watch. The shipped content (safety_confined_space / safety_hot_work) must use the
///     same keys, field keys and shapes, with empty choices where the spec says "admin list, empty by default".
/// M2. Materialization: at switch-on the PackContentMaterializer writes, per template code not yet in the organization, an app.permit_template
///     (pack_id = the fixture pack, pack_template_code = the code, legally_required, selector trio) and its version 1 in state DRAFT carrying the
///     version body (fields with their starter label in fieldsSchema[].starterLabel); one checklists.permittemplate.pack_loaded audit row per
///     template naming the code. A later content version materialized at a later switch-on keeps the existing template and its published
///     versions and adds a new DRAFT version only (never edits a published one, never changes legally_required or the selector).
/// M3. Publish: POST /checklists/permit-template-versions/{id}/publish {effectiveFrom: "yyyy-MM-dd" | null} (null = the publish day). The
///     publish day and "today" are the site-local date of IClock (R9Clk.Now), never the real date. GET of a version answers the new columns as
///     camelCase (effectiveFrom, anchorField, minWaitCondition, cancelSignerRole, durationRequired, offlineStartAllowed, offlineStalenessMinutes,
///     offlineReason, retentionDays, programReviewMonths) and fieldsSchema/signerSlots with the new keys (postSign, locked, requiredWhen,
///     roleCode, countsEntrants, starterLabel; slots roleCode, signerField). The draft body of POST .../versions and PUT accepts the same.
/// M4. Roles: a slot role_code, the version cancel_signer_role and a person field role_code are held by a user who has a role created from the
///     role template of that code (POST /role-templates/{code}/instances) at the permit's site (B-18: role.template_code at the site). A slot
///     with a signer_field is signed only by the user named in that field.
/// M5. Permits: POST /permits {permitTemplateVersionId | templateGroup, subjectKind, subjectId, permitNumber, fieldValues, requestedDurationMinutes}
///     (X-Client-Operation-Id) answers 201 the detail with status, permitTemplateId, permitTemplateVersionId, hardStop, requestedDurationMinutes,
///     durationSetBy, entries[], children[]. Drafts save with empty fields. POST /permits/{id}/entries {fieldKey, value, testerLabel, occurredAt}
///     answers 201 {id, fieldKey, entrySeq, value, testerLabel, enteredBy, enteredAt}; a replay of the same operation id answers 200 with the same
///     entry. POST /permits/{id}/cancel {reason, entries[{fieldKey, value, testerLabel}], childDecisions[{childPermitId, action cancel|keep,
///     reason}], overrideReason}. GET /permits/{id}/cancel-preview {children[{permitId, permitNumber, status, expiresAt}], atCancelFields[],
///     minimumWait{...}}. GET /permits/{id}/print {templateName, versionNo, fields, entries, signatures[{signerName, signedAt, signedAtLocal}],
///     expiresAtLocal, qrTarget "/permits/{id}"}; GET /labels/permits/{id} (QR label). The work-order path (F525): POST /work-orders/{id}/permits
///     {permitTemplateVersionId | templateGroup, fieldValues, requestedDurationMinutes} and PUT /work-orders/{id}/permits/{permitId} {status
///     cancelled, reason, overrideReason, childDecisions, entries, rowVersion} give the same codes as the permit routes.
/// M6. Time: R9Clk.Now drives the API (IClock) on the entries' 2027 dates; issued_at, expires_at, cancelled_at, entered_at and duration_set_at
///     are the DATABASE clock (Run 9 K749), so instants are compared with clock_timestamp() (R12Rec.IsDbClock) and durations by difference. A
///     work_ended_at value is the person's datetime; tests choose it relative to the database clock. A site-local time in a refusal is written
///     "h:mm AM CDT" (12-hour clock and the zone abbreviation, SAF-50 AC2 "10:30 AM CDT").
/// M7. Refusals of a non-person (F502): 403 regulated_action_person_only with exactly ONE records.regulatedaction.refused row (R12Rec E5) for issue
///     (create), sign, cancel and the work-order cancel; nothing changes.
/// </summary>
public static class R12Prm
{
    public const string V1 = "/api/v1";
    public const string Permits = V1 + "/permits";
    public const string Templates = V1 + "/checklists/permit-templates";
    public const string Versions = V1 + "/checklists/permit-template-versions";
    public const string Labels = V1 + "/labels/permits";
    public const string Fixture = "permits_r2.pack.json";
    public const string Marker = "starter, review by your safety person";

    public const string Cse = "cse_entry";
    public const string HotCovered = "hot_work_covered";
    public const string HotInternal = "hot_work_internal";
    public const string HotGroup = "hot_work";
    public const string RoleEntrySupervisor = "entry_supervisor";
    public const string RoleIssuer = "issuer";
    public const string RoleFireWatch = "fire_watch";
    public const string Combustibles = "Combustibles within 35 feet";

    // events (spec 7 minus actor_refused, F502)
    public const string FieldEntered = "workorders.permit.field_entered";
    public const string WorkEnded = "workorders.permit.work_ended";
    public const string DurationSet = "workorders.permit.duration_set";
    public const string AuthorityOverride = "workorders.permit.cancel_authority_override";
    public const string ChildKept = "workorders.permit.child_kept";
    public const string Printed = "workorders.permit.printed";
    public const string ModeSelected = "workorders.permit.mode_selected";
    public const string PackLoaded = "checklists.permittemplate.pack_loaded";
    public const string SelectorChanged = "checklists.permittemplate.selector_changed";
    public const string OfflineChanged = "checklists.permittemplate.offline_changed";
    public const string Cancelled = "workorders.permit.cancelled";
    public const string Expired = "workorders.permit.expired";
    public const string SlotSigned = "workorders.permit.slot_signed";
    public const string Activated = "workorders.permit.activated";
    public const string LinkEnded = "workorders.permit.link_ended";

    // codes (spec 5, entries)
    public const string FieldRequired = "permit_field_required";
    public const string FieldRequiredAtCancel = "permit_field_required_at_cancel";
    public const string SignerRoleMissing = "permit_signer_role_missing";
    public const string SignerNotNamed = "permit_signer_not_named";
    public const string PersonRoleMissing = "permit_person_role_missing";
    public const string LockedFieldMissing = "permit_locked_field_missing";
    public const string EffectiveFromPast = "effective_from_past";
    public const string SignedFieldsFrozen = "permit_signed_fields_frozen";
    public const string DurationExceeds = "permit_duration_exceeds_template";
    public const string DurationFixed = "permit_duration_fixed";
    public const string CancelNotAuthorized = "permit_cancel_not_authorized";
    public const string OverrideRequired = "override_reason_required";
    public const string AlreadyClosed = "permit_already_closed";
    public const string NotCurrent = "permit_not_current";
    public const string FieldInvalid = "permit_field_invalid";
    public const string ModeByAsset = "permit_mode_selected_by_asset";
    public const string MinWait = "permit_minimum_wait_not_reached";
    public const string AnchorMissing = "permit_anchor_missing";
    public const string AnchorSet = "anchor_already_set";
    public const string ChildrenOpen = "permit_children_open";
    public const string ChildDecisionInvalid = "child_decision_invalid";
    public const string LinkCycle = "permit_link_cycle";
    public const string PersonOnly = R12Rec.PersonOnly;

    /// <summary>2027-03-02 07:00 Chicago (CST): the entries' preparation day.</summary>
    public static readonly DateTimeOffset Mar2 = R5.Chi(2027, 3, 2, 7);

    // ------------------------------------------------------------------------------------------- the world (M1, M4)

    public sealed record World(R9Calc.Ctx X, string Pack, Guid PackId, R2Pack.Person Luis, R2Pack.Person Dana, R2Pack.Person Mei, R2Pack.Person Pat,
        R2Pack.Person Ivan, R2Pack.Person Sam, Guid Tank)
    {
        public string Flag => Pack + ".covered_process";
    }

    /// <summary>
    /// A fresh organization at <paramref name="at"/> (default 2027-03-02 07:00 Chicago) with the fixture permit pack loaded and switched on at
    /// South. People at South: Luis Ortiz (planner: work_orders view, edit, execute, sign; no permit role), Dana Reyes (view, execute, sign; role
    /// entry_supervisor), Mei Okafor (view, execute, sign, permits.administer; role entry_supervisor), Pat Neal (view, execute), Ivan Petrov
    /// (view, execute, sign; role issuer), Sam Lee (view, execute; role fire_watch). Asset "Tank T-4" at South.
    /// </summary>
    public static async Task<World> WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null)
    {
        var x = await R12Pack.OrgAsync(fx, "pm-" + key, at ?? Mar2);
        var pack = R12Pack.NewCode();
        await R12Pack.LoadedAsync(Fixture, pack);
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", x.South, "Plant 1 prepares confined-space and hot work permits (QA)"), "permit family on at Plant 1");
        string[] signer = ["work_orders.view", "work_orders.execute", "work_orders.sign"];
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "work_orders.view", "work_orders.edit", "work_orders.execute", "work_orders.sign");
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South], signer);
        var mei = await R4P.PersonAsync(fx, x, "Mei", [x.South], [.. signer, "permits.administer"]);
        var pat = await R4P.PersonAsync(fx, x, "Pat", [x.South], "work_orders.view", "work_orders.execute");
        var ivan = await R4P.PersonAsync(fx, x, "Ivan", [x.South], signer);
        var sam = await R4P.PersonAsync(fx, x, "Sam", [x.South], "work_orders.view", "work_orders.execute");
        await HoldRoleAsync(x, dana, RoleEntrySupervisor, x.South);
        await HoldRoleAsync(x, mei, RoleEntrySupervisor, x.South);
        await HoldRoleAsync(x, ivan, RoleIssuer, x.South);
        await HoldRoleAsync(x, sam, RoleFireWatch, x.South);
        var tank = await R2Pack.AssetAsync(fx, x, x.South, "Tank T-4", "TK");
        return new World(x, pack, packId, luis, dana, mei, pat, ivan, sam, tank);
    }

    /// <summary>M4: <paramref name="p"/> holds the permit role <paramref name="code"/> at <paramref name="site"/> (a role template instance).</summary>
    public static async Task HoldRoleAsync(R9Calc.Ctx x, R2Pack.Person p, string code, Guid site) =>
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(x.AdminA, code, p.Id, site, $"Holds the {code} permit role at Plant 1 (QA)"), $"{p.Name} holds {code}");

    // ------------------------------------------------------------------------------------------- templates and versions (M2, M3)

    public static async Task<Guid> TemplateIdAsync(TestDatabase fx, Guid org, string code)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.permit_template WHERE pack_template_code = @c", ("c", code)));
        Assert.True(ids.Count == 1, $"one permit template with pack_template_code {code} in the organization after switch-on (M2), got {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static async Task<Guid> VersionIdAsync(TestDatabase fx, Guid org, Guid template, int n)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.permit_template_version WHERE permit_template_id = @t AND version_no = @n", ("t", template), ("n", n)));
        Assert.True(ids.Count == 1, $"version {n} of template {template} exists");
        return Guid.Parse(ids[0]);
    }

    public static Task<HttpResponseMessage> PublishAsync(ApiClient admin, Guid version, string? effectiveFrom) =>
        R9Calc.OpPostAsync(admin, $"{Versions}/{version}/publish", new Dictionary<string, object?> { ["effectiveFrom"] = effectiveFrom });

    /// <summary>Version 1 of the pack template <paramref name="code"/> published by administrator A, effective from the IClock site day (or <paramref name="effectiveFrom"/>); its id.</summary>
    public static async Task<Guid> PublishedAsync(TestDatabase fx, World w, string code, string? effectiveFrom = null)
    {
        var template = await TemplateIdAsync(fx, w.X.Org, code);
        var v1 = await VersionIdAsync(fx, w.X.Org, template, 1);
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, v1, effectiveFrom ?? Day(Now)), $"publish {code} v1");
        return v1;
    }

    public static async Task<JsonObject> VersionViewAsync(ApiClient c, Guid version) => await R9Calc.OkAsync(await c.GetAsync($"{Versions}/{version}"), "GET permit template version");

    /// <summary>A draft body copied from a version view (every writable member as answered), changed by <paramref name="change"/>.</summary>
    public static JsonObject DraftBodyFrom(JsonObject view, Action<JsonObject>? change = null)
    {
        var body = (JsonNode.Parse(view.ToJsonString()) as JsonObject)!;
        foreach (var k in new[] { "id", "permitTemplateId", "versionNo", "state", "hardStop", "publishedAt", "retiredAt", "rowVersion", "effectiveFrom" }) body.Remove(k);
        change?.Invoke(body);
        return body;
    }

    /// <summary>POST /checklists/permit-templates/{id}/versions with a body copied from a view (M3).</summary>
    public static Task<HttpResponseMessage> DraftAsync(ApiClient admin, Guid template, JsonObject body) => R9Calc.OpPostAsync(admin, $"{Templates}/{template}/versions", body);

    public static JsonArray Fields(JsonObject versionOrBody) => versionOrBody["fieldsSchema"] as JsonArray ?? throw new InvalidOperationException("fieldsSchema: " + versionOrBody.ToJsonString());

    public static string Day(DateTimeOffset at) => SiteDay(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- permits (M5)

    /// <summary>Every required non-post-sign field of cse_entry filled (entry supervisor Dana), changed by <paramref name="change"/> (null removes a key).</summary>
    public static Dictionary<string, object?> CseValues(World w, Action<Dictionary<string, object?>>? change = null)
    {
        var v = new Dictionary<string, object?>
        {
            ["space"] = "Tank T-4 interior", ["purpose"] = "Inspect the agitator seal", ["entry_date"] = "2027-03-02", ["entrants"] = "R. Diaz, K. Holt",
            ["attendants"] = "J. Moreno", ["entry_supervisor"] = w.Dana.Id.ToString(), ["hazards"] = "Oxygen deficiency, residual product",
            ["isolation_measures"] = "Inlet and outlet blinded, agitator locked out", ["acceptable_conditions"] = "O2 19.5 to 23.5 percent, LEL below 10 percent",
            ["rescue_services"] = "Plant rescue team, radio channel 4", ["communication"] = "Voice and radio with the attendant", ["equipment"] = "Harness, tripod, 4-gas monitor",
            ["other_information"] = "none", ["additional_permits"] = "none",
        };
        change?.Invoke(v);
        return v.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Every required field of a hot work template filled (authorizer Ivan); fire watch basis and fire watch as given.</summary>
    public static Dictionary<string, object?> HotValues(World w, string? basis = Combustibles, Guid? fireWatch = null, Guid? authorizer = null)
    {
        var v = new Dictionary<string, object?>
        {
            ["location_object"] = "Pipe rack 3, flange 12", ["date_authorized"] = Day(Now), ["authorizer"] = (authorizer ?? w.Ivan.Id).ToString(), ["area_inspected"] = "yes",
            ["fire_prevention_confirmed"] = "yes",
        };
        if (basis is not null)
        {
            v["fire_watch_basis"] = basis;
            v["fire_watch"] = (fireWatch ?? w.Sam.Id).ToString();
        }

        return v;
    }

    public static Dictionary<string, object?> PermitBody(Guid? version, string kind, Guid subject, string number, Dictionary<string, object?> values, int? duration = null,
        string? group = null) => new()
    {
        ["permitTemplateVersionId"] = version, ["templateGroup"] = group, ["subjectKind"] = kind, ["subjectId"] = subject, ["permitNumber"] = number, ["fieldValues"] = values,
        ["requestedDurationMinutes"] = duration,
    };

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Permits, body, op);

    public static async Task<Guid> CreateOkAsync(ApiClient c, Dictionary<string, object?> body, string what) => R9Calc.Id(await R9Calc.OkAsync(await CreateAsync(c, body), what));

    /// <summary>A cse_entry permit on Tank T-4 prepared by Luis (240 minutes), all fields filled unless changed; its id.</summary>
    public static Task<Guid> CseAsync(World w, Guid version, string number, Action<Dictionary<string, object?>>? change = null, int duration = 240) =>
        CreateOkAsync(w.Luis.Client, PermitBody(version, "asset", w.Tank, number, CseValues(w, change), duration), $"prepare {number}");

    /// <summary>A current cse_entry permit (prepared by Luis, slot 1 signed by Dana); its id.</summary>
    public static async Task<Guid> CurrentCseAsync(TestDatabase fx, World w, Guid version, string number, int duration = 240)
    {
        var p = await CseAsync(w, version, number, duration: duration);
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), $"Dana signs slot 1 of {number}");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        return p;
    }

    /// <summary>A current hot work permit of <paramref name="version"/> on <paramref name="asset"/> (slot 1 signed by Ivan); its id.</summary>
    public static async Task<Guid> CurrentHotAsync(TestDatabase fx, World w, Guid version, Guid asset, string number, string? basis = Combustibles)
    {
        var p = await CreateOkAsync(w.Luis.Client, PermitBody(version, "asset", asset, number, HotValues(w, basis)), $"prepare {number}");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Ivan, p, 1), $"Ivan signs slot 1 of {number}");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        return p;
    }

    public static Task<HttpResponseMessage> PutAsync(ApiClient c, Guid permit, Dictionary<string, object?> body) => c.PutAsync($"{Permits}/{permit}", body);

    public static async Task<JsonObject> GetAsync(ApiClient c, Guid permit) => await R9Calc.OkAsync(await c.GetAsync($"{Permits}/{permit}"), "GET permit");

    public static Dictionary<string, object?> EntryBody(string key, string value, string? tester = null, DateTimeOffset? occurredAt = null) => new()
    {
        ["fieldKey"] = key, ["value"] = value, ["testerLabel"] = tester, ["occurredAt"] = occurredAt,
    };

    public static Task<HttpResponseMessage> EntryAsync(ApiClient c, Guid permit, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Permits}/{permit}/entries", body, op);

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>work_ended_at recorded by <paramref name="c"/> at <paramref name="ended"/>.</summary>
    public static Task<HttpResponseMessage> WorkEndedAsync(ApiClient c, Guid permit, DateTimeOffset ended, string? op = null) =>
        EntryAsync(c, permit, EntryBody("work_ended_at", Iso(ended)), op);

    public static Dictionary<string, object?> Decision(Guid child, string action, string? reason = null) => new() { ["childPermitId"] = child, ["action"] = action, ["reason"] = reason };

    public static Task<HttpResponseMessage> CancelAsync(ApiClient c, Guid permit, string? reason, object[]? entries = null, object[]? decisions = null, string? overrideReason = null,
        string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Permits}/{permit}/cancel", new Dictionary<string, object?>
        {
            ["reason"] = reason, ["entries"] = entries, ["childDecisions"] = decisions, ["overrideReason"] = overrideReason,
        }, op);

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, Guid permit) => c.GetAsync($"{Permits}/{permit}/cancel-preview");

    public static Task<HttpResponseMessage> DependsOnAsync(ApiClient c, Guid parent, Guid child) =>
        R9Calc.OpPostAsync(c, $"{Permits}/{parent}/links", new Dictionary<string, object?> { ["targetKind"] = "permit", ["targetId"] = child, ["linkKind"] = "depends_on" });

    // ------------------------------------------------------------------------------------------- the work-order path (F525)

    /// <summary>A draft work order on <paramref name="asset"/> at South (backdated, R12Proc pattern); its id.</summary>
    public static Task<Guid> OrderAsync(TestDatabase fx, World w, Guid asset, string title = "Inspect the agitator seal in Tank T-4") => R12Proc.OrderOnAsync(fx, w.X, asset, title);

    public static Task<HttpResponseMessage> WoAddAsync(ApiClient c, Guid wo, Guid? version, string number, Dictionary<string, object?> values, int? duration = null, string? group = null) =>
        R9Calc.OpPostAsync(c, $"{V1}/work-orders/{wo}/permits", new Dictionary<string, object?>
        {
            ["permitTemplateVersionId"] = version, ["templateGroup"] = group, ["permitNumber"] = number, ["fieldValues"] = values, ["requestedDurationMinutes"] = duration,
        });

    public static async Task<HttpResponseMessage> WoCancelAsync(TestDatabase fx, Guid org, ApiClient c, Guid wo, Guid permit, string? reason, string? overrideReason = null,
        object[]? decisions = null, object[]? entries = null)
    {
        var rv = await fx.AsAppAsync(org, conn => Sql.ScalarAsync<int>(conn, "SELECT row_version FROM app.work_order_permit WHERE id = @p", ("p", permit)));
        return await c.PutAsync($"{V1}/work-orders/{wo}/permits/{permit}", new Dictionary<string, object?>
        {
            ["status"] = "cancelled", ["reason"] = reason, ["overrideReason"] = overrideReason, ["childDecisions"] = decisions, ["entries"] = entries, ["rowVersion"] = rv,
        });
    }

    // ------------------------------------------------------------------------------------------- database truth

    public static Task<string> StatusAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order_permit WHERE id = @p", ("p", permit)));

    public static async Task<JsonObject> RowAsync(TestDatabase fx, Guid org, Guid permit) => (JsonNode.Parse(await R5.PermitRowAsync(fx, org, permit)) as JsonObject)!;

    public static DateTimeOffset? Ts(JsonObject row, string column) =>
        row[column] is JsonValue v && v.TryGetValue<string>(out var s) ? DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : null;

    public static Task<long> PermitsNumberedAsync(TestDatabase fx, Guid org, string number) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_permit WHERE permit_number = @n", ("n", number));

    /// <summary>The entries of a permit as "field_key|entry_seq|value text|tester_label|entered_by|row_version" ordered by field and seq.</summary>
    public static Task<List<string>> EntriesAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT field_key, entry_seq::text, value #>> '{}', coalesce(tester_label, ''), entered_by::text, row_version::text FROM app.permit_field_entry
            WHERE work_order_permit_id = @p ORDER BY field_key, entry_seq
            """, ("p", permit)));

    public static Task<long> EntryCountAsync(TestDatabase fx, Guid org, Guid permit, string? key = null) =>
        key is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.permit_field_entry WHERE work_order_permit_id = @p", ("p", permit))
            : fx.CountAsync(org, "SELECT count(*) FROM app.permit_field_entry WHERE work_order_permit_id = @p AND field_key = @k", ("p", permit), ("k", key));

    public static async Task<DateTimeOffset?> EnteredAtAsync(TestDatabase fx, Guid org, Guid permit, string key, int seq)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT to_char(entered_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') FROM app.permit_field_entry WHERE work_order_permit_id = @p AND field_key = @k AND entry_seq = @s
            """, ("p", permit), ("k", key), ("s", seq)));
        return rows.Count == 0 ? null : DateTimeOffset.Parse(rows[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }

    /// <summary>The minimum-wait clocks of a permit (subject_kind permit, S17i) as "earliest_close_at (UTC, minute)|work_order_id".</summary>
    public static Task<List<string>> ClocksAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(to_char(earliest_close_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI'), ''), coalesce(work_order_id::text, '') FROM app.work_order_clock
            WHERE subject_kind = 'permit' AND subject_id = @p ORDER BY created_at
            """, ("p", permit)));

    public static Task<long> SignaturesAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE work_order_permit_id = @p", ("p", permit));

    /// <summary>The retention stamps of a permit as "record type code|retain_until".</summary>
    public static Task<List<string>> StampsAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.code, s.retain_until::text FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = @p ORDER BY t.code
            """, ("p", permit)));

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    /// <summary>The audit rows of <paramref name="action"/> whose new value names <paramref name="text"/>.</summary>
    public static Task<long> AuditWithAsync(TestDatabase fx, Guid org, string action, string text) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @t || '%'", ("a", action), ("t", text));

    /// <summary>Runs <paramref name="work"/> while audit rows of <paramref name="action"/> about <paramref name="entity"/> cannot be written (the R9Calc C6 pattern, one entity).</summary>
    public static async Task<T> WithAuditRefusedForAsync<T>(TestDatabase fx, Guid org, string action, Guid entity, Func<Task<T>> work)
    {
        var name = "qa_r12_audit_fail_" + Hex(8);
        await fx.SuperExecAsync($"ALTER TABLE audit.audit_event ADD CONSTRAINT {name} CHECK (NOT (org_id = '{org}'::uuid AND action = '{action}' AND entity_id = '{entity}'::uuid)) NOT VALID");
        try
        {
            return await work();
        }
        finally
        {
            await fx.SuperExecAsync($"ALTER TABLE audit.audit_event DROP CONSTRAINT IF EXISTS {name}");
        }
    }

    // ------------------------------------------------------------------------------------------- time (M6)

    private static readonly Lazy<TimeZoneInfo> Zone = new(() => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveZone(Chicago));

    public static DateOnly SiteDay(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone.Value).DateTime);

    /// <summary>M6: "10:30 AM CDT" for an instant (Chicago, 12-hour clock, zone abbreviation).</summary>
    public static string LocalText(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, Zone.Value);
        return local.ToString("h:mm tt", CultureInfo.InvariantCulture) + " " + (Zone.Value.IsDaylightSavingTime(local.DateTime) ? "CDT" : "CST");
    }

    public static Task<DateTimeOffset> DbNowAsync(TestDatabase fx) => R12Rec.DbNowAsync(fx);

    /// <summary>Set-up SQL (the Run 9 K765 pattern): a current permit's issue and expiry relative to the DATABASE clock (minutes; negative = past).</summary>
    public static Task DbTimesAsync(TestDatabase fx, Guid org, Guid permit, int issuedMinutes, int expiresMinutes) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.work_order_permit SET issued_at = clock_timestamp() + make_interval(mins => @i), expires_at = clock_timestamp() + make_interval(mins => @e),
                   row_version = row_version + 1 WHERE id = @p
            """, ("i", issuedMinutes), ("e", expiresMinutes), ("p", permit)), commit: true);

    // ------------------------------------------------------------------------------------------- isolation

    public static async Task<string> UnknownPermitBodyAsync(ApiClient c) => await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{Guid.CreateVersion7()}"), "unknown permit id");

    /// <summary>An organization Bravo (another tenant) with its administrator, on the same clock.</summary>
    public static Task<R9Calc.Ctx> BravoAsync(TestDatabase fx, string key) => R12Pack.OrgAsync(fx, "pm-b-" + key, Now);

    /// <summary>Loads the permit service types so R12Rec.InvokeAsync finds them by name.</summary>
    public static readonly Type[] ServiceTypes = [typeof(PermitService), typeof(WorkOrderService), typeof(WorkOrderTemplateService)];

    public static bool Is2xx(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;
}
