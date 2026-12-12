using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2 QA helpers (Pack B Fleet, DVIR: FLT-23 to FLT-31, FLT-33, FLT-34, FLT-56-AC4; Functional Spec Fleet R2 DVIR v1; Addendum FL8 to
/// FL13, FL23, FL31 to FL35; build contract r2_contract.md items 1 to 11, which win over the entries and the spec), written red first before
/// the round exists: every new route is JSON over HTTP, every new column or table is SQL text, so the classes compile against today's code.
/// Builds on F13 (FleetR1Support.cs). Synthetic data only. QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// D1. Content: the shipped fleet.pack.json raised to content 1.0.2 (same effectiveFrom) carries record type "dvir" (contract 1), its layout v1
///     with occurrence {field occurred_at, late_margin_minutes 60, future_tolerance_minutes 2, reason_field late_reason} and refuse_when_hold true,
///     the entry kinds group_result, defect, driver_review, certification type dvir_repair (certifier_role_templates [fleet_dvir_certifier]),
///     pack_settings (the seven keys), the three notification types and request_intake_targets (target code "dvir"). Group codes are the R1
///     starter step codes (F1216): service_brakes, parking_brake, steering, lighting, tires, horn, wipers, mirrors, coupling, wheels_rims,
///     emergency_equipment, other; review first: service_brakes, parking_brake, steering, tires, coupling, wheels_rims. The starter label is the
///     R1 Fleet label "starter, review by your fleet manager" (F1216; the entries' "fleet person" wording is superseded).
/// D2. POST /fleet/dvir body (camelCase, X-Client-Operation-Id): {assetId, occurredAt (ISO UTC, optional = now), checkKind defects_found |
///     no_defect, groups [{groupCode, result ok|defect}], defects [{groupCode, item, description, unitAssetId?, photoFileId?}], meterReading
///     (decimal string, optional), lateReason, signature {pin?, confirm}}. 201 answers {id, status, occurredAt, recordedAt, lateEntry,
///     usedBeforeReport, checkKind, defects [{id, groupCode, reviewFirst, status, workOrderId?}], holds [{id}], workOrders [{id, number}],
///     nextAction}; a replay of the same operation id answers 200 or 201 with the same id. recordedAt is the application clock (IClock, the
///     scenario clock of these tests), never a body value; the late and future rules compare occurredAt with that clock.
/// D3. GET /fleet/dvir/start/{assetId}: {vehicle {id, name, tag}, holds [{id, reason, startedAt, contactText}], lastReport {id, occurredAt,
///     certifications [...]}?, reviewRequired, noDefectAllowed, lateMarginMinutes, groups [{code, label, starterLabel, reviewFirst}],
///     reportedByOthers {open}, pinHelp?}. GET /fleet/dvir/mine?siteId=&amp;date= answers {items [{id, vehicleName, occurredAt, recordedAt,
///     checkKind, defectCount, holdsActive, lateEntry}]} (page of 50). GET /fleet/dvir/{id} (driver limited view) answers the report with
///     defects, certifications and reviews [{driverUserId, status, recordedAt}]. GET /fleet/dvir?siteId=&amp;lateEntry= (pack_records.view) answers
///     {items [{id, lateEntry, held, awaitingSecondCertifier, ...}]}.
/// D4. POST /fleet/dvir/{id}/reviews {status acknowledged | unit_not_in_combination, defectEntryIds?, pin} answers 201 {id (the entry)}.
/// D5. POST /fleet/dvir/{id}/certifications {scope defect|report, defectEntryIds, outcome certified|repair_unnecessary|not_certified, reason,
///     overrideReason?, workOrderId?, supersedesId?, signature {confirm}} answers 201 {certifications [{id, holdId, outcome}]}.
/// D6. Settings (contract 3): GET /fleet/settings?siteId= {items [{key, value, source site|organization|pack_default, drafts [...]}]}; PUT
///     /fleet/settings/{key} {siteId?, value, reason, effectiveFrom} answers 2xx {id, status draft}; POST /fleet/settings/{id}/approve and
///     /withdraw {reason}. "Not in the past" and "in force" use the site-local date of the application clock (IClock).
/// D7. Requests (FL11, contract 9): POST /requests takes the existing body plus defectReport (bool) and defectGroupCode; POST
///     /requests/{id}/convert-to-record {targetCode "dvir", defects [{groupCode, item, description}]} needs requests.triage at the site.
/// D8. People: a badge driver is an Operator and Driver user (IsOperatorDriver, the baseline role only, limited to one site) with an issued badge,
///     signed in by badge on the mutable host (a badge session is a shared-device session: every signature needs the signer's own PIN). A
///     certifier holds a custom role (assets.view, work_orders.view, pack_records.view at the named sites) and the fleet_dvir_certifier template
///     instance (contract 4). The shop lead and the fleet manager hold the shop_lead and fleet_manager templates (audience roles, contract 6).
/// D9. Set-up SQL is never asserted: a work order moved to in_progress or completed, its steps recorded by a person (WorkOrderReturnFacts.Doers).
/// </summary>
public static class F2
{
    // ------------------------------------------------------------------------------------------- routes
    public const string Dvir = F13.V1 + "/fleet/dvir";
    public const string Settings = F13.V1 + "/fleet/settings";
    public const string Requests = F13.V1 + "/requests";

    public static string StartPath(Guid asset) => $"{Dvir}/start/{asset}";

    public static string MinePath(Guid? site = null, string? date = null)
    {
        var q = new List<string>();
        if (site is { } s) q.Add("siteId=" + s);
        if (date is not null) q.Add("date=" + date);
        return $"{Dvir}/mine" + (q.Count == 0 ? string.Empty : "?" + string.Join("&", q));
    }

    public static string ReportPath(Guid id) => $"{Dvir}/{id}";

    public static string ReviewsPath(Guid id) => $"{Dvir}/{id}/reviews";

    public static string CertsPath(Guid id) => $"{Dvir}/{id}/certifications";

    public static string ShopListPath(Guid site, bool? late = null) => $"{Dvir}?siteId={site}" + (late is { } l ? "&lateEntry=" + (l ? "true" : "false") : string.Empty);

    public static string SettingsPath(Guid? site) => Settings + (site is { } s ? "?siteId=" + s : string.Empty);

    public static string SettingPath(string key) => $"{Settings}/{key}";

    public static string ApprovePath(Guid id) => $"{Settings}/{id}/approve";

    public static string WithdrawPath(Guid id) => $"{Settings}/{id}/withdraw";

    public static string ConvertPath(Guid request) => $"{Requests}/{request}/convert-to-record";

    public static string HoldStatusPath(Guid asset) => $"{F13.V1}/assets/{asset}/hold-status";

    // ------------------------------------------------------------------------------------------- content (D1)
    public const string Rt = "dvir";
    public const string ContentR2 = "1.0.7"; // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): R5 raises the shipped content to 1.0.6; // Developer fix (R4, contract item 12): R4 raises the shipped content to 1.0.5; // Developer fix (R3 close): the R3 close changes (F1280 template edit, F1281 asset_record_types) raise the content to 1.0.4, never changed in place under 1.0.3; // Developer fix after green run 1: Run 13 R3 raises the shipped content the R2 tests read to 1.0.3 (QA-listed disclosed edit)
    public const string CertType = "dvir_repair";
    public const string CertifierTemplate = "fleet_dvir_certifier";
    public const string ShopLeadTemplate = "shop_lead";
    public const string FleetManagerTemplate = "fleet_manager";
    public const string IntakeTarget = "dvir";

    public static readonly string[] GroupCodes =
        ["service_brakes", "parking_brake", "steering", "lighting", "tires", "horn", "wipers", "mirrors", "coupling", "wheels_rims", "emergency_equipment", "other"];

    public static readonly string[] ReviewFirstGroups = ["service_brakes", "parking_brake", "steering", "tires", "coupling", "wheels_rims"];

    // settings keys (contract 3; spec 2)
    public const string NoDefectCheck = "fleet.dvir.no_defect_check";
    public const string LateMargin = "fleet.dvir.late_margin_minutes";
    public const string WorkOrderMode = "fleet.dvir.work_order_mode";
    public const string SecondCertifier = "fleet.dvir.second_certifier_review_first";
    public const string SmallFleet = "fleet.dvir.small_fleet_exception";
    public const string HoldContact = "fleet.dvir.hold_contact_text";
    public const string AutoConvert = "fleet.dvir.request_auto_convert";

    public static readonly string[] SettingKeys = [NoDefectCheck, LateMargin, WorkOrderMode, SecondCertifier, SmallFleet, HoldContact, AutoConvert];

    // ------------------------------------------------------------------------------------------- events (contract 2, F1221)
    public const string Reported = "records.dvir.reported";
    public const string LateEntered = "records.dvir.late_entered";
    public const string LateAfterUse = "records.dvir.late_after_use_flagged";
    public const string CertificationRefused = "records.dvir.certification_refused";
    public const string DriverReviewed = "records.dvir.driver_reviewed";
    public const string ReportedByRecorded = "records.dvir.reported_by_recorded";
    public const string WorkOrderCreated = "records.dvirdefect.work_order_created";
    public const string DefectCertified = "records.dvirdefect.certified";
    public const string SettingDrafted = "config.packsetting.drafted";
    public const string SettingApproved = "config.packsetting.approved";
    public const string SettingRejected = "config.packsetting.rejected";
    public const string ConvertedToRecord = "requests.request.converted_to_record";

    public static readonly string[] R2Events =
    [
        Reported, LateEntered, LateAfterUse, CertificationRefused, DriverReviewed, ReportedByRecorded, WorkOrderCreated, DefectCertified, SettingDrafted, SettingApproved,
        SettingRejected, ConvertedToRecord,
    ];

    // reused events
    public const string PackRecordClosed = R2Pack.PackRecordClosed;
    public const string PackSignatureSigned = R2Pack.PackSignatureSigned;
    public const string SignatureRefused = "records.signature.refused";
    public const string CertificationRecorded = "records.certification.recorded";
    public const string SeparationOverridden = "records.separation.overridden";
    public const string HoldPlaced = R5.HoldPlaced;
    public const string HoldCleared = R5.HoldCleared;
    public const string HoldAcknowledged = R5.HoldAcknowledged;
    public const string PinReset = "badge.pin_reset";

    // ------------------------------------------------------------------------------------------- codes (contract 5)
    public const string PinRequired = "pin_required";
    public const string PinInvalid = "pin_invalid";
    public const string PinNotAllowed = "pin_not_allowed";
    public const string LateReasonRequired = "fleet_dvir_late_reason_required";
    public const string FutureTime = "fleet_dvir_future_time";
    public const string OtherDescription = "fleet_dvir_other_description_required";
    public const string NoDefectOff = "fleet_dvir_no_defect_check_off";
    public const string VehicleHeld = "fleet_dvir_vehicle_held";
    public const string HoldUnverified = "fleet_dvir_hold_unverified";
    public const string Separation = "certification_separation";
    public const string WoNotCompleted = "certification_work_order_not_completed";
    public const string Irreversible = "certification_irreversible";
    public const string UnitInCombination = "fleet_unit_in_combination";
    public const string ReviewAlready = "fleet_review_already_recorded";
    public const string RequestAlready = "request_already_converted";
    public const string ApproverMustDiffer = "approver_must_differ";
    public const string SettingNotDraft = "setting_not_draft";
    public const string ReasonRequired = "reason_required";
    public const string PersonOnly = "regulated_action_person_only";
    public const string HoldAlreadyCleared = R5.AlreadyCleared;
    public const string CertRequired = R5.CertRequired;

    // notification types (contract 6)
    public const string DefectNotice = "fleet_dvir_defect";
    public const string LateAfterUseNotice = "fleet_dvir_late_after_use";
    public const string SmallFleetNotice = "fleet_dvir_small_fleet_exception";

    // texts
    public const string HeldBanner = "Held: defect awaiting certification";
    public const string AskAdministrator = "Ask an administrator to reset your PIN";
    public const string AnotherVehicle = "another_vehicle_prompt";
    public const string JamalPin = "4821";
    public const string AmaraPin = "7395";
    public const string ContactText = "Shop lead Sofia Lindqvist, ext 214";

    // ------------------------------------------------------------------------------------------- time

    /// <summary>Moves the scenario clock and keeps every session of the organization open (K1).</summary>
    public static async Task MoveAsync(TestDatabase fx, W w, DateTimeOffset to)
    {
        Now = to;
        await KeepSessionsAsync(fx, w.Org);
    }


    // ------------------------------------------------------------------------------------------- the world

    /// <summary>The DVIR world: an organization on 1 March of Y with Fleet on at Depot North (and Depot South when asked), tractor T-114 and badge driver Jamal.</summary>
    public sealed record Dv(W W, Guid T114, Driver Jamal)
    {
        public Guid Org => W.Org;

        public Guid North => W.North;

        public Guid South => W.South;

        public ApiClient Dana => W.Dana;
    }

    public static async Task<Dv> DvirWorldAsync(TestDatabase fx, string key, bool alsoSouth = false, bool safety = false)
    {
        var w = await WorldAsync(fx, "r2" + key, At(3, 1, 8), alsoSouth);
        var t114 = await TruckAsync(fx, w, "T-114", safety: safety);
        var jamal = await BadgeDriverAsync(fx, w.X, w.Dana, "Jamal", w.North, JamalPin);
        return new Dv(w, t114, jamal);
    }

    /// <summary>A complete vehicle (leased, marked, company number, owner "Alpha Freight LLC"), optionally safety-critical; its id.</summary>
    public static async Task<Guid> TruckAsync(TestDatabase fx, W w, string tag, Guid? site = null, bool safety = false, string company = "AF-114", string owner = "Alpha Freight LLC")
    {
        var body = VehicleBody(w.VehicleClass, await YardAsync(fx, w, site), tag, "Freightliner", "1FUJGLDR5CLBP8834-" + tag,
            Complete(ownership: "leased", marked: true, company: company, owner: owner), "Cascadia", safety: safety);
        return R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Dana, body), $"create vehicle {tag}"));
    }

    // ------------------------------------------------------------------------------------------- people (D8)

    public sealed record Driver(Guid Id, string Name, ApiClient Client, string Pin, string Badge, string Device);

    /// <summary>An Operator and Driver user at <paramref name="site"/> only (badge eligible), with a badge and PIN, signed in by badge on the mutable host.</summary>
    public static async Task<Driver> BadgeDriverAsync(TestDatabase fx, R9Calc.Ctx x, ApiClient admin, string who, Guid site, string pin, string? device = null)
    {
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var id = await fx.RunAsync(x.Org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var role = await sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(BaselineRoles.OperatorDriver);
            var invited = await sp.GetRequiredService<UserService>().InviteAsync(
                new InviteUserRequest(name, email, null, role, false, [site], "Test fixture (Run 13 R2 badge driver)", site, IsOperatorDriver: true));
            var user = await db.Set<AppUser>().SingleAsync(u => u.Id == invited.UserId);
            user.Status = "active";
            (await db.Set<Invitation>().SingleAsync(i => i.Id == invited.InvitationId)).Status = "accepted";
            await db.SaveChangesAsync();
            return user.Id;
        });
        var code = await R5Labels.IssueBadgeAsync(admin, id, pin);
        var d = await BadgeSignInAsync(fx, x, name, id, code, pin, device ?? "qa-r13-" + Hex(6));
        return d;
    }

    /// <summary>A badge sign-in of an existing badge on <paramref name="device"/> (a shared tablet keeps its device id).</summary>
    public static async Task<Driver> BadgeSignInAsync(TestDatabase fx, R9Calc.Ctx x, string name, Guid id, string code, string pin, string device)
    {
        var client = new ApiClient(Host(fx));
        var res = await client.PostAsync("/api/v1/auth/badge/sign-in", new { organization = x.O.Org.Code, code, pin, deviceId = device });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"badge sign-in {name}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await KeepSessionsAsync(fx, x.Org);
        return new Driver(id, name, client, pin, code, device);
    }

    /// <summary>A person of a custom role (assets.view, work_orders.view, pack_records.view plus <paramref name="extra"/>) at <paramref name="sites"/>, with the certifier template at <paramref name="templateSites"/>.</summary>
    public static async Task<R2Pack.Person> CertifierAsync(TestDatabase fx, W w, string who, Guid[] sites, Guid[] templateSites, params string[] extra)
    {
        var p = await R4P.PersonAsync(fx, w.X, who, sites, ["assets.view", "work_orders.view", "pack_records.view", .. extra]);
        foreach (var s in templateSites)
            await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, CertifierTemplate, p.Id, s, "Certifies DVIR repairs at the depot"), $"{who}: certifier template");
        return p;
    }

    /// <summary>Sofia Lindqvist: certifier at Depot North (person verbs and template), plus <paramref name="extra"/>.</summary>
    public static Task<R2Pack.Person> SofiaAsync(TestDatabase fx, W w, params string[] extra) => CertifierAsync(fx, w, "Sofia", [w.North], [w.North], extra);

    public static async Task<R2Pack.Person> TemplatePersonAsync(TestDatabase fx, W w, string who, string template, Guid site, params string[] verbs)
    {
        var p = await R4P.PersonAsync(fx, w.X, who, [site], verbs.Length == 0 ? ["assets.view"] : verbs);
        await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, template, p.Id, site, $"{template} at the depot"), $"{who}: {template}");
        return p;
    }

    public static Task<R2Pack.Person> ShopLeadAsync(TestDatabase fx, W w, string who = "SofiaLead", params string[] verbs) =>
        TemplatePersonAsync(fx, w, who, ShopLeadTemplate, w.North, verbs.Length == 0 ? ["assets.view", "work_orders.view", "pack_records.view"] : verbs);

    public static Task<R2Pack.Person> FleetManagerAsync(TestDatabase fx, W w, string who = "Harriet", params string[] verbs) =>
        TemplatePersonAsync(fx, w, who, FleetManagerTemplate, w.North, verbs.Length == 0 ? ["assets.view", "pack_records.view", "reports.view"] : verbs);

    /// <summary>A Bravo organization with Fleet on at its Depot North (so a 404 is the lookup, not pack_not_active).</summary>
    public static async Task<R9Calc.Ctx> BravoFleetAsync(TestDatabase fx, W w, string key)
    {
        var b = await BravoAsync(fx, "r2" + key);
        await SwitchOnAsync(b, w.PackId, b.South);
        return b;
    }

    // ------------------------------------------------------------------------------------------- the DVIR post (D2)

    public sealed record Df(string Group, string Item, string Description, Guid? Unit = null);

    public static Dictionary<string, object?> Sig(string? pin, bool confirm = true) => new() { ["pin"] = pin, ["confirm"] = confirm };

    public static Dictionary<string, object?> DvirBody(Guid asset, DateTimeOffset? occurredAt, Df[]? defects, string? pin, string? checkKind = null, string? meter = null,
        string? lateReason = null, Action<Dictionary<string, object?>>? change = null)
    {
        var list = defects ?? [];
        var body = new Dictionary<string, object?>
        {
            ["assetId"] = asset, ["occurredAt"] = occurredAt is { } t ? Iso(t) : null, ["checkKind"] = checkKind ?? (list.Length == 0 ? "no_defect" : "defects_found"),
            ["groups"] = GroupCodes.Select(g => new Dictionary<string, object?> { ["groupCode"] = g, ["result"] = list.Any(d => d.Group == g) ? "defect" : "ok" }).ToArray(),
            ["defects"] = list.Select(d => new Dictionary<string, object?>
            {
                ["groupCode"] = d.Group, ["item"] = d.Item, ["description"] = d.Description, ["unitAssetId"] = d.Unit, ["photoFileId"] = null,
            }).ToArray(),
            ["meterReading"] = meter, ["lateReason"] = lateReason, ["signature"] = Sig(pin),
        };
        change?.Invoke(body);
        return body;
    }

    public static Task<HttpResponseMessage> PostAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Dvir, body, op);

    /// <summary>A signed report posted by <paramref name="c"/> (201 expected); the answer.</summary>
    public static async Task<JsonObject> PostedAsync(ApiClient c, Dictionary<string, object?> body, string what, string? op = null) =>
        await R12Rec.CreatedAsync(await PostAsync(c, body, op), what);

    public static Guid IdOf(JsonObject answer) =>
        R9Calc.G(answer, "id") ?? R9Calc.G(answer, "reportId") ?? throw new Xunit.Sdk.XunitException("the DVIR answer names its id: " + answer.ToJsonString());

    /// <summary>A defect report on <paramref name="asset"/> by <paramref name="d"/> at the current clock (occurred now): the answer.</summary>
    public static Task<JsonObject> DefectReportAsync(Driver d, Guid asset, params Df[] defects) =>
        PostedAsync(d.Client, DvirBody(asset, Now, defects, d.Pin), $"{d.Name} reports {defects.Length} defect(s)");

    public static Task<JsonObject> NoDefectReportAsync(Driver d, Guid asset) => PostedAsync(d.Client, DvirBody(asset, Now, null, d.Pin), $"{d.Name} reports no defect");

    public static readonly Df TireBulge = new("tires", "Left front tire", "left front tire sidewall bulge");
    public static readonly Df MarkerLamp = new("lighting", "Right marker lamp", "right marker lamp out");
    public static readonly Df HornDead = new("horn", "Horn", "horn does not sound");
    public static readonly Df BrakeLeak = new("service_brakes", "Brake chamber", "service brake chamber air leak");
    public static readonly Df FifthWheel = new("coupling", "Fifth wheel lock", "Fifth wheel lock looks cracked");

    // ------------------------------------------------------------------------------------------- database truth

    private const string DvirOf = "SELECT p.id FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = 'dvir'";

    public static Task<long> DvirCountAsync(TestDatabase fx, Guid org, Guid? asset = null) =>
        fx.CountAsync(org, $"SELECT count(*) FROM ({DvirOf} AND (@a::uuid IS NULL OR p.asset_id = @a::uuid)) q", ("a", (object?)asset ?? DBNull.Value));

    /// <summary>"status|late_entry|late_reason|created_by|closed|asset_id" of a DVIR row.</summary>
    public static async Task<string> RecordRowAsync(TestDatabase fx, Guid org, Guid record)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT status, late_entry::text, coalesce(late_reason, ''), created_by::text, (closed_at IS NOT NULL)::text, coalesce(asset_id::text, '')
            FROM app.pack_record WHERE id = @r
            """, ("r", record)));
        Assert.True(rows.Count == 1, $"the DVIR row {record} exists once, found {rows.Count}");
        return rows[0];
    }

    public static async Task<DateTimeOffset?> OccurredAtAsync(TestDatabase fx, Guid org, Guid record)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'), '') FROM app.pack_record WHERE id = @r", ("r", record)));
        return string.IsNullOrEmpty(text) ? null : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }

    /// <summary>"id|status|group_code|review_first|unit_asset_id" of the defect entries of a record, in entry order.</summary>
    public static Task<List<string>> DefectRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, status, coalesce(fields->>'group_code', ''), coalesce(fields->>'review_first', 'false'), coalesce(fields->>'unit_asset_id', '')
            FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'defect' ORDER BY seq
            """, ("r", record)));

    public static async Task<Guid[]> DefectIdsAsync(TestDatabase fx, Guid org, Guid record) =>
        [.. (await DefectRowsAsync(fx, org, record)).Select(r => Guid.Parse(r.Split('|')[0]))];

    public static Task<long> EntriesAsync(TestDatabase fx, Guid org, Guid record, string kind) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = @k", ("r", record), ("k", kind));

    /// <summary>"id|state|source|source_ref_id|counts_as_downtime|clear_certification_id" of the holds of an asset (oldest first).</summary>
    public static Task<List<string>> HoldRowsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, state, source, coalesce(source_ref_id::text, ''), counts_as_downtime::text, coalesce(clear_certification_id::text, '')
            FROM app.hold WHERE target_kind = 'asset' AND target_id = @a ORDER BY started_at, created_at, id
            """, ("a", asset)));

    public static Task<long> ActiveHoldsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.hold WHERE target_kind = 'asset' AND target_id = @a AND state IN ('active', 'restored_awaiting_signoff')", ("a", asset));

    /// <summary>The hold placed for a defect entry (source defect_report, source_ref_id the entry).</summary>
    public static async Task<Guid> HoldOfDefectAsync(TestDatabase fx, Guid org, Guid defect)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.hold WHERE source = 'defect_report' AND source_ref_id = @d", ("d", defect)));
        Assert.True(ids.Count == 1, $"one defect_report hold for the defect entry {defect}, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The work orders linked to a record (pack_record_link kind work_order, not ended).</summary>
    public static async Task<Guid[]> WorkOrdersOfAsync(TestDatabase fx, Guid org, Guid record) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT target_id::text FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind = 'work_order' AND ended_at IS NULL ORDER BY created_at, id", ("r", record))))
            .Select(Guid.Parse)];

    public static Task<long> WorkOrdersOnAssetAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(DISTINCT work_order_id) FROM app.work_order_asset WHERE asset_id = @a", ("a", asset));

    /// <summary>"status|safety_flag|source|type_id|priority_id|number" of a work order.</summary>
    public static async Task<string> WorkOrderRowAsync(TestDatabase fx, Guid org, Guid wo)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT status, safety_flag::text, source, type_id::text, priority_id::text, coalesce(to_jsonb(w) ->> 'number', '') FROM app.work_order w WHERE id = @w", ("w", wo)));
        Assert.Single(rows);
        return rows[0];
    }

    public static Task<long> OrderStepsAsync(TestDatabase fx, Guid org, Guid wo) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w", ("w", wo));

    /// <summary>D9 set-up: the work order in <paramref name="status"/> (completed sets the completion stamps).</summary>
    public static Task<int> OrderStatusAsync(TestDatabase fx, Guid wo, string status) =>
        status == "completed"
            ? fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'completed', first_completed_at = coalesce(first_completed_at, now()), last_completed_at = now() WHERE id = @w", ("w", wo))
            : fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = @s WHERE id = @w", ("s", status), ("w", wo));

    /// <summary>D9 set-up: every step of the work order recorded done by <paramref name="user"/> (the doer of WorkOrderReturnFacts).</summary>
    public static Task<int> StepsDoneByAsync(TestDatabase fx, Guid wo, Guid user) =>
        fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.work_order_step SET result = 'done', completed_by = @u, recorded_at = now(), occurred_at = now() WHERE work_order_id = @w", ("u", user), ("w", wo));

    /// <summary>"id|outcome|certifier_user_id|linked_work_order_id|reason" of the dvir_repair certifications of the organization (oldest first).</summary>
    public static Task<List<string>> CertRowsAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, outcome, certifier_user_id::text, coalesce(to_jsonb(x) ->> 'linked_work_order_id', ''), coalesce(reason, '')
            FROM app.certification x WHERE certification_type_code = 'dvir_repair' ORDER BY certified_at, created_at, id
            """));

    public static Task<long> CertCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.certification WHERE certification_type_code = 'dvir_repair'");

    /// <summary>"auth_method|signer_user_id|meaning" of the record signatures of a record.</summary>
    public static Task<List<string>> SignatureRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT auth_method, signer_user_id::text, meaning FROM app.record_signature WHERE pack_record_id = @r ORDER BY signed_at", ("r", record)));

    /// <summary>"status|site_id|value|approved_by|drafted_by" of the pack_site_setting rows of a key (oldest first).</summary>
    public static Task<List<string>> SettingRowsAsync(TestDatabase fx, Guid org, string key) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT status, coalesce(site_id::text, ''), value::text, coalesce(approved_by::text, ''), coalesce(drafted_by::text, '')
            FROM app.pack_site_setting WHERE setting_key = @k ORDER BY drafted_at, id
            """, ("k", key)));

    public static Task<long> SettingCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.pack_site_setting");

    public static Task<int> FailedPinsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT coalesce(max(failed_pin_attempts), 0)::int FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", user)));

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    /// <summary>Audit rows of <paramref name="action"/> naming <paramref name="id"/> (entity or payload).</summary>
    public static Task<long> AuditAboutAsync(TestDatabase fx, Guid org, string action, Guid id) => AuditNamingAsync(fx, org, action, id);

    /// <summary>The payloads (new_value text) of <paramref name="action"/> rows naming <paramref name="id"/>, one string.</summary>
    public static Task<string> PayloadAsync(TestDatabase fx, Guid org, string action, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || coalesce(actor_id::text, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')
            """, ("a", action), ("e", id), ("t", id.ToString())));

    // ------------------------------------------------------------------------------------------- forced writer failure (FLT-27-AC6, FLT-34-AC6)

    /// <summary>Runs <paramref name="work"/> while new rows of app.<paramref name="table"/> for <paramref name="org"/> cannot be written (a NOT VALID CHECK, dropped after).</summary>
    public static async Task<T> WithInsertRefusedAsync<T>(TestDatabase fx, string table, Guid org, Func<Task<T>> work)
    {
        var name = "qa_r13_refuse_" + Hex(8);
        await fx.SuperExecAsync($"ALTER TABLE app.{table} ADD CONSTRAINT {name} CHECK (org_id <> '{org}'::uuid) NOT VALID");
        try
        {
            return await work();
        }
        finally
        {
            await fx.SuperExecAsync($"ALTER TABLE app.{table} DROP CONSTRAINT IF EXISTS {name}");
        }
    }

    // ------------------------------------------------------------------------------------------- settings (D6)

    public static Task<HttpResponseMessage> DraftAsync(ApiClient c, string key, Guid? site, object? value, string? reason, string effectiveFrom) =>
        c.PutAsync(SettingPath(key), new Dictionary<string, object?> { ["siteId"] = site, ["value"] = value, ["reason"] = reason, ["effectiveFrom"] = effectiveFrom });

    public static async Task<Guid> DraftedAsync(ApiClient c, string key, Guid? site, object? value, string reason, string effectiveFrom) =>
        R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(c, key, site, value, reason, effectiveFrom), $"draft {key}"));

    public static Task<HttpResponseMessage> ApproveSettingAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, ApprovePath(id), new { });

    public static Task<HttpResponseMessage> WithdrawSettingAsync(ApiClient c, Guid id, string? reason) => R9Calc.OpPostAsync(c, WithdrawPath(id), new { reason });

    /// <summary>Dana drafts <paramref name="value"/> for <paramref name="key"/> at <paramref name="site"/> (null = organization) from <paramref name="from"/> (default today), administrator B approves.</summary>
    public static async Task<Guid> SettingAsync(W w, string key, object value, Guid? site, string? from = null, string reason = "Depot decision recorded by the fleet manager")
    {
        var id = await DraftedAsync(w.Dana, key, site, value, reason, from ?? Today());
        await R9Calc.OkAsync(await ApproveSettingAsync(w.X.AdminB, id), $"approve {key}");
        return id;
    }

    /// <summary>The site-local (America/Chicago) date of the scenario clock.</summary>
    public static string Today() => R5.Iso(SiteDateMath.ToSiteLocalDate(Now, Chicago));

    /// <summary>The value in force of <paramref name="key"/> at <paramref name="site"/> as GET /fleet/settings answers it (JSON text) and its source.</summary>
    public static async Task<(string? Value, string? Source)> InForceAsync(ApiClient c, Guid site, string key)
    {
        var items = await R9Calc.ListAsync(c, SettingsPath(site));
        var row = items.FirstOrDefault(i => R9Calc.S(i, "key") == key);
        Assert.True(row is not null, $"GET /fleet/settings lists {key}: {string.Join(", ", items.Select(i => R9Calc.S(i, "key")))}");
        return (row!["value"]?.ToJsonString(), R9Calc.S(row, "source"));
    }

    // ------------------------------------------------------------------------------------------- certifications (D5) and reviews (D4)

    public static Dictionary<string, object?> CertBody(string outcome, Guid[] defects, string? reason = null, Guid? workOrder = null, string scope = "defect",
        string? overrideReason = null, Guid? supersedes = null) => new()
    {
        ["scope"] = scope, ["defectEntryIds"] = defects, ["outcome"] = outcome, ["reason"] = reason, ["workOrderId"] = workOrder, ["overrideReason"] = overrideReason,
        ["supersedesId"] = supersedes, ["signature"] = Sig(null),
    };

    public static Task<HttpResponseMessage> CertifyAsync(ApiClient c, Guid report, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, CertsPath(report), body, op);

    public static async Task<JsonObject> CertifiedAsync(ApiClient c, Guid report, Dictionary<string, object?> body, string what) =>
        await R12Rec.CreatedAsync(await CertifyAsync(c, report, body), what);

    public static Dictionary<string, object?> ReviewBody(string status, Guid[]? defects, string? pin) => new()
    {
        ["status"] = status, ["defectEntryIds"] = defects, ["pin"] = pin, ["signature"] = Sig(pin),
    };

    public static Task<HttpResponseMessage> ReviewAsync(ApiClient c, Guid report, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, ReviewsPath(report), body, op);

    // ------------------------------------------------------------------------------------------- reads

    public static async Task<JsonObject> StartAsync(ApiClient c, Guid asset) => await R9Calc.OkAsync(await c.GetAsync(StartPath(asset)), "GET /fleet/dvir/start");

    public static async Task<JsonObject[]> MineAsync(ApiClient c, Guid? site, string? date) => await R9Calc.ListAsync(c, MinePath(site, date));

    /// <summary>The 404 bodies (trace id removed) of <paramref name="actual"/> and <paramref name="unknown"/> are equal (no existence oracle); the calls run one after the other.</summary>
    public static async Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> actual, string what)
    {
        var expected = await NotFoundAsync(await unknown(), what + " (unknown id)");
        Assert.Equal(expected, await NotFoundAsync(await actual(), what));
    }

    public static bool Has(JsonNode? node, string text) => (node?.ToJsonString() ?? string.Empty).Contains(text, StringComparison.Ordinal);

    // ------------------------------------------------------------------------------------------- requests (D7)

    public static async Task<HttpResponseMessage> RequestAsync(TestDatabase fx, ApiClient c, Guid org, Guid site, Guid asset, string description, bool defectReport, string? group = null,
        bool safety = false)
    {
        var location = Guid.Parse(await fx.AsAppAsync(org, x => Sql.ScalarAsync<string>(x, "SELECT location_id::text FROM app.asset WHERE id = @a", ("a", asset))));
        return await R9Calc.OpPostAsync(c, Requests, new Dictionary<string, object?>
        {
            ["siteId"] = site, ["locationId"] = location, ["assetId"] = asset, ["description"] = description, ["suggestedUrgency"] = "normal", ["safetyConcern"] = safety,
            ["defectReport"] = defectReport, ["defectGroupCode"] = group,
        });
    }

    public static Dictionary<string, object?> ConvertBody(params Df[] defects) => new()
    {
        ["targetCode"] = IntakeTarget,
        ["defects"] = defects.Select(d => new Dictionary<string, object?> { ["groupCode"] = d.Group, ["item"] = d.Item, ["description"] = d.Description }).ToArray(),
    };

    public static Task<HttpResponseMessage> ConvertAsync(ApiClient c, Guid request, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, ConvertPath(request), body, op);

    /// <summary>"status|converted_pack_record_id" of a request.</summary>
    public static async Task<string> RequestRowAsync(TestDatabase fx, Guid org, Guid request)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT status, coalesce(converted_pack_record_id::text, '') FROM app.work_request WHERE id = @r", ("r", request)));
        Assert.Single(rows);
        return rows[0];
    }

    /// <summary>The reviewer of the requests at <paramref name="sites"/> (requests view and triage, pack records view and create, work orders view).</summary>
    /// <remarks>Run 13 R5 (H20, disclosed existing-test change; ruling F1289): converting a request into a regulated record also needs pack_records.create at the site.</remarks>
    public static Task<R2Pack.Person> ReviewerAsync(TestDatabase fx, R9Calc.Ctx x, string who, params Guid[] sites) =>
        R4P.PersonAsync(fx, x, who, sites, "requests.view", "requests.create", "requests.triage", "work_orders.view", "pack_records.view", "pack_records.create", "assets.view");
}
