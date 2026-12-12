using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1 QA helpers (Pack C HVAC and refrigerant, round R1: REF-01 to REF-10; Functional Spec Refrigerant R1; Addendum RR1 to RR30 and RC1
/// to RC17; Developer forks F1300 to F1355), written red first before the round exists: every new route is JSON over HTTP, every new column or
/// table is SQL text, so the classes compile against the code of 0f33db9a. Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions kept
/// to 2099), R9Calc (refusal matching, forced audit failure C6 = the failing-audit-writer precedent), R12Pack (loader, switch, notices),
/// R4P/R2Pack (people of custom roles), R5 (scenario year), F13 (pack copies, loader text). QA seams (each lives here once; the Developer
/// builds to them or raises them at Gate 4):
/// Q1. Time: scenario year Y = R5.Y; the entries' "2027-mm-dd" is DY(mm, dd). Plant 1 = x.South, Plant 2 = x.Main (both America/Chicago).
///     Dana Whitfield = administrator A (every refrigerant verb except the template-only sign and accept_history, RR27); Ines Okafor =
///     administrator B; Lena Hart = x.OutOfSite (administrator of Plant 2 only); Tomas Reyes = the Technician baseline at Plant 1 (assets
///     view and create, refrigerant view and create, RR27). REF-07's 2026 dates are scenario dates two years after Y (the shipped content's
///     full_charge_determination_date is earlier than every scenario date), see the REF-07 class.
/// Q2. Shipped content (RC1, F1304): backend/src/Wrenchwell.Packs.Content/hvac_refrigerant/hvac_refrigerant.pack.json, pack and content
///     version 1.0.0, loaded through IPackContentLoader.LoadFolderAsync and switched on per site with every notice of the file confirmed.
///     Tests that need a newer content version (adopt) load an hvac-shaped COPY under a fresh pack code "qa14" + 8 hex (never a second version
///     of the shared pack, the Fleet Q2 rule); a copy never re-ships ruleSets (rule-set names are unique platform-wide, uq_rule_set_version).
/// Q3. Rule values (spec 4.6): the advisory and the completeness late rule read the approved platform rule sets BY NAME
///     (refrigerant.rule.84_106.applicability, refrigerant.rule.82_157.applicability) in force on the as-of date, whichever pack provisioned the
///     appliance class. A newer rule-set version for an effective-date test is set-up SQL (owner pack hvac_refrigerant, version 900+, values
///     copied from the version in force with one key changed, effective in a far scenario year), never asserted.
/// Q4. Clocks of the request (F1346 and the PackRecordService precedent): the post's late and future checks use the API clock (IClock, the
///     test host's mutable clock); recorded_at is the database clock (stamp trigger). "Today" of the list and the late rule is the site-local
///     date of the API clock.
/// Q5. Appliance writes: POST /assets (existing CreateAsset body plus attributes[{code, value, effectiveFrom}] and reason), the attribute
///     routes POST /assets/{id}/attributes/{code} {value, effectiveFrom, editKind, reason} and /attributes/batch (existing). Values travel as
///     JSON strings ("18.5").
/// Q6. Refrigerant routes (spec 4.2, F1346): POST /refrigerant/transactions (X-Client-Operation-Id; 201 then 200 with the first body),
///     GET /refrigerant/transactions[?applianceId], GET /refrigerant/transactions/{id} (every value a string), GET /refrigerant/appliances
///     [?incomplete&amp;late&amp;siteId&amp;includeNone], GET /refrigerant/appliances/{id}/summary?on= and /advisory?on=, GET
///     /refrigerant/content-summary, GET /refrigerant/provisional-clocks, POST /refrigerant/provisional-clocks/{clockId}/decision, GET
///     /packs/{id}/content/adopt-preview?siteId&amp;toVersionId and POST /packs/{id}/content/adopt.
/// Q7. Non-person callers: an API key through X-Api-Key on the mutable host; a rule, an AI actor, an import and a sync source through a unit of
///     work whose ActorContext is set (<see cref="AsActorAsync"/>) calling AttributeValueService.SetAsync (the asset import has no attribute
///     columns on disk, Developer F1240, so an "import row" is the import actor on the attribute service). Refusal rows
///     assets.protectedfield.refused (attributes) and records.regulatedaction.refused (the post).
/// </summary>
public static class R14
{
    public const string V1 = "/api/v1";
    public const string Assets = V1 + "/assets";
    public const string PacksApi = V1 + "/packs";
    public const string Refr = V1 + "/refrigerant";
    public const string Transactions = Refr + "/transactions";
    public const string Appliances = Refr + "/appliances";
    public const string Provisional = Refr + "/provisional-clocks";
    public const string ContentSummary = Refr + "/content-summary";
    public const string Compliance = V1 + "/reports/compliance";
    public const string ReportsBase = V1 + "/reports";

    // pack content (RC1, F1304, spec 2.4, 5)
    public const string Pack = "hvac_refrigerant";
    public const string ContentVersion = "1.0.6"; // F1304 / RC1: the cumulative file is 1.0.1 from R2, 1.0.2 from R3, 1.0.3 from R4, 1.0.4 from R5, 1.0.5 from R6 and 1.0.6 from R7 (disclosed edits, Developer ruling; H13, H20, H25, H29, H32)
    public const string NoticeCode = "refrigerant_applicability";
    public const string ClassCode = "refrigerant_appliance";
    public const string RuleSet = "ref_rule_set";
    public const string Category = "ref_category";
    public const string RefType = "ref_refrigerant_type";
    public const string SubstanceClass = "ref_substance_class";
    public const string Gwp = "ref_gwp";
    public const string GwpSource = "ref_gwp_source";
    public const string Excluded = "ref_excluded_subsector";
    public const string FullCharge = "ref_full_charge";
    public const string ChargeMethod = "ref_charge_method";
    public const string RangeLow = "ref_charge_range_low";
    public const string RangeHigh = "ref_charge_range_high";

    public static readonly string[] ProtectedAttributes =
        [RuleSet, Category, RefType, SubstanceClass, Gwp, GwpSource, Excluded, FullCharge, ChargeMethod, RangeLow, RangeHigh];

    public const string Rule84 = "refrigerant.rule.84_106.applicability";
    public const string Rule82 = "refrigerant.rule.82_157.applicability";
    public const string ProvisionalTemplate = "ref.provisional";
    public const string ProvisionalReview = "ref.provisional_review";
    public const string RetrofitType = "refrigerant_retrofit";
    public const string IncompleteReport = "refrigerant_incomplete_register";
    public const string IncompleteTile = "refrigerant.incomplete_appliances";
    public const string DigestType = "refrigerant_provisional_daily";
    public const string PartsList = "refrigerant_serviced_parts";
    public const string ServiceTypes = "refrigerant_service_types";
    public const string StarterLabel = "starter, review by your refrigerant compliance person";

    // events (spec 7: nine new; reused)
    public const string Adopted = "config.pack_content.adopted";
    public const string AdoptRefused = "config.pack_content.adopt_refused";
    public const string ProvisionalStarted = "workorders.clock.provisional_started";
    public const string ProvisionalDecided = "workorders.clock.provisional_decided";
    public const string Posted = "refrigerant.transaction.posted";
    public const string LateEntry = "refrigerant.transaction.late_entry";
    public const string InlineCreated = "refrigerant.appliance.inline_created";
    public const string RetrofitApplied = "records.packrecord.attributes_applied"; // Developer F1357: the generic writer AttributeApplyRecordRules (spec 7 named refrigerant.retrofit.applied)
    public const string ChoicesAdded = "records.attribute.choices_added"; // Developer: the materializer appends choices on adopt
    public const string ScaleRaised = "inventory.unit.scale_raised";

    public static readonly string[] R1Events = [Adopted, AdoptRefused, ProvisionalStarted, ProvisionalDecided, Posted, LateEntry, InlineCreated, RetrofitApplied, ScaleRaised, ChoicesAdded];

    public const string ClassProvisioned = "assets.assetclass.pack_provisioned";
    public const string ClassConfigUpdated = "assets.assetclass.pack_config_updated";
    public const string AttrChanged = "records.attribute.changed";
    public const string AttrCorrected = "records.attribute.corrected";
    public const string ProtectedChanged = "assets.protectedfield.changed";
    public const string ProtectedRefused = "assets.protectedfield.refused";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string AssetCreated = "asset.created";
    public const string PackRecordCreated = "records.packrecord.created";

    // problem codes (spec 3, 4)
    public const string PackNotActive = "pack_not_active";
    public const string PersonOnly = "regulated_action_person_only";
    public const string AttrPersonOnly = "protected_attribute_person_only";
    public const string ProtectedActor = "attribute_protected_actor";
    public const string ValueInvalid = "value_invalid";
    public const string DateTaken = "attribute_effective_date_taken";
    public const string AlreadyCorrected = "attribute_already_corrected";
    public const string ReasonRequired = "reason_required";
    public const string QuantityNotExact = "quantity_not_exact";
    public const string QuantityInvalid = "quantity_invalid";
    public const string LateReasonRequired = "occurrence_late_reason_required";
    public const string FutureTime = "occurrence_future_time";
    public const string FullChargeUnknown = "full_charge_unknown";
    public const string PreviewStale = "preview_stale";
    public const string AlreadyOnVersion = "already_on_version";
    public const string VersionNotNewer = "version_not_newer";
    public const string AlreadyDecided = "provisional_already_decided";
    public const string NotLikelyCovered = "advisory_not_likely_covered";
    public const string SwitchBlocked = "pack_switch_blocked";
    public const string ClassRequiresFull = "class_requires_full_record";
    public const string ChooseParent = "Choose a parent asset.";
    public const string ChooseLocation = "Choose a location in your sites.";
    public const string NoRowStartsText = "No value of this attribute starts on this date; record a changed value instead.";

    // ------------------------------------------------------------------------------------------- time (Q1)

    public static DateTimeOffset At(int month, int day, int hour, int minute = 0, int yearOffset = 0) => R5.ChiY(month, day, hour, minute, yearOffset);

    public static string Dy(int month, int day, int yearOffset = 0) => R5.DY(month, day, yearOffset);

    public static DateOnly Date(int month, int day, int yearOffset = 0) => R5.DateY(month, day, yearOffset);

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- shipped content (Q2)

    public static string HvacFolder => Path.Combine(Path.GetDirectoryName(R12Pack.ShippedFolder)!, Pack);

    public static string HvacFile => Path.Combine(HvacFolder, Pack + ".pack.json");

    public static JsonObject HvacRoot()
    {
        Assert.True(File.Exists(HvacFile), $"RC1: the shipped HVAC and refrigerant content file exists: {HvacFile}");
        return (JsonNode.Parse(File.ReadAllText(HvacFile)) as JsonObject)!;
    }

    public static JsonObject Content(JsonObject root) => (root["content"] as JsonObject)!;

    public static JsonObject[] Items(JsonObject root, string key) => Content(root)[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the shipped HVAC file carries {key} item {code}");
        return hit!;
    }

    /// <summary>The choice code of ref_refrigerant_type whose letters and digits contain <paramref name="designation"/> ("404A" finds "R-404A" or "r_404a").</summary>
    public static string TypeChoice(string designation)
    {
        static string Norm(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        var def = Item(HvacRoot(), "attribute_definitions", RefType);
        var choices = (def["choices"] as JsonArray ?? []).Select(c => c is JsonObject o ? (string?)o["code"] : (string?)c).OfType<string>().ToList();
        var hit = choices.FirstOrDefault(c => Norm(c).Contains(Norm(designation), StringComparison.Ordinal));
        Assert.True(hit is not null, $"the starter refrigerant designations of {RefType} include {designation}: {string.Join(", ", choices)}");
        return hit!;
    }

    public static async Task<Guid> LoadShippedAsync(TestDatabase fx)
    {
        _ = HvacRoot();
        var report = await R12Pack.Loader().LoadFolderAsync(HvacFolder);
        Assert.True(report.Files.Count >= 1, "the hvac_refrigerant folder holds a pack file");
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped HVAC content loads: " + R12Pack.Show(f)));
        return await R12Pack.PackIdAsync(fx, Pack);
    }

    public static object[] Confirmations(JsonObject root) =>
        [.. Items(root, "notices").Select(n => R12Pack.Confirmation((string)n["code"]!, (int)n["version"]!))];

    /// <summary>The content keys a copy keeps by default (no platform-unique codes: no ruleSets, record types, reports, tiles, role templates).</summary>
    public static readonly string[] CopyKeys = ["notices", "attribute_definitions", "asset_classes", "config_lists", "clock_templates", "review_task_templates"];

    /// <summary>An hvac-shaped copy of the shipped file under <paramref name="code"/> (Q2): metadata kept, content <paramref name="version"/>, the <paramref name="keep"/> keys (never ruleSets), then <paramref name="change"/>.</summary>
    public static Task<PackFileOutcome> CopyAsync(string code, string version, string[]? keep = null, Action<JsonObject>? change = null, string? effectiveFrom = null)
    {
        var root = HvacRoot();
        root["pack"]!["code"] = code;
        root["pack"]!["name"] = "QA hvac-shaped copy " + code;
        root["pack"]!["version"] = version;
        var content = Content(root);
        content["version"] = version;
        if (effectiveFrom is not null)
        {
            content["effectiveFrom"] = effectiveFrom;
            content["releasedOn"] = effectiveFrom;
        }

        var kept = keep ?? CopyKeys;
        foreach (var key in content.Select(p => p.Key).ToList())
        {
            if (PackManifestKeys.Metadata.Contains(key) || (kept.Contains(key) && key != "ruleSets")) continue;
            content.Remove(key);
        }

        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        change?.Invoke(root);
        return F13.LoadTextAsync(code, root.ToJsonString());
    }

    public static string NewCode() => "qa14" + Hex(8);

    /// <summary>The class pack_config of the copy or shipped root (asset_classes item refrigerant_appliance).</summary>
    public static JsonObject ClassConfig(JsonObject root) => (Item(root, "asset_classes", ClassCode)["pack_config"] as JsonObject)!;

    // ------------------------------------------------------------------------------------------- the world (Q1)

    public sealed record W(R9Calc.Ctx X, Guid PackId, Guid ApplianceClass)
    {
        public Guid Org => X.Org;

        public Guid Plant1 => X.South;

        public Guid Plant2 => X.Main;

        public ApiClient Dana => X.AdminA;

        public Guid DanaId => X.AdminAId;

        public ApiClient Ines => X.AdminB;

        public ApiClient Lena => X.OutOfSite;
    }

    /// <summary>A fresh organization at <paramref name="at"/> with the shipped pack loaded and switched on at Plant 1 (and Plant 2 when asked).</summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, DateTimeOffset at, bool alsoPlant2 = false, bool packOn = true)
    {
        var x = await CtxAsync(fx, "r14-" + key, at);
        var packId = await LoadShippedAsync(fx);
        if (!packOn) return new W(x, packId, Guid.Empty);
        await SwitchOnAsync(x, packId, x.South, HvacRoot());
        if (alsoPlant2) await SwitchOnAsync(x, packId, x.Main, HvacRoot());
        return new W(x, packId, await ApplianceClassAsync(fx, x.Org));
    }

    /// <summary>A fresh organization with an hvac-shaped copy (content <paramref name="version"/>) loaded and on at Plant 1 (adopt worlds, Q2).</summary>
    public static async Task<(W W, string Code)> CopyWorldAsync(TestDatabase fx, string key, DateTimeOffset at, string version = "1.0.1", bool alsoPlant2 = false,
        Action<JsonObject>? change = null)
    {
        _ = await LoadShippedAsync(fx); // the rule sets the advisory reads by name (Q3)
        var code = NewCode();
        var o = await CopyAsync(code, version, change: change);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"the hvac-shaped copy {code} loads: {R12Pack.Show(o)}");
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r14c-" + key, at);
        var root = HvacRoot();
        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        await SwitchOnAsync(x, packId, x.South, root);
        if (alsoPlant2) await SwitchOnAsync(x, packId, x.Main, root);
        return (new W(x, packId, await ApplianceClassAsync(fx, x.Org)), code);
    }

    public static async Task SwitchOnAsync(R9Calc.Ctx x, Guid packId, Guid site, JsonObject root, string reason = "Walk-in coolers start Monday") =>
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", site, reason, Confirmations(root)), "the refrigerant pack on at the site");

    /// <summary>The organization's appliance class (pack_item_code refrigerant_appliance, provisioned once at switch-on).</summary>
    public static async Task<Guid> ApplianceClassAsync(TestDatabase fx, Guid org)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_class WHERE pack_item_code = @c", ("c", ClassCode)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the class {ClassCode} once for the organization, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>A Bravo organization's administrator on the same mutable host (cross-organization caller); Now is kept.</summary>
    public static async Task<R9Calc.Ctx> BravoAsync(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await CtxAsync(fx, "r14b-" + key, keep);
        Now = keep;
        return b;
    }

    /// <summary>A Bravo world with the shipped pack on at its Plant 1 (negative controls NC2); Now is kept.</summary>
    public static async Task<W> BravoWorldAsync(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await WorldAsync(fx, "b" + key, keep);
        Now = keep;
        return b;
    }

    // ------------------------------------------------------------------------------------------- people

    public static readonly string[] CoordinatorVerbs =
    [
        "refrigerant.view", "refrigerant.create", "refrigerant.edit", "refrigerant.approve", "refrigerant.administer", "assets.view", "assets.create", "assets.edit",
        "pack_records.view", "pack_records.create", "pack_records.edit", "reviews.view", "reviews.create", "reviews.approve",
    ];

    /// <summary>Tomas Reyes: the Technician baseline at Plant 1 (assets view and create, refrigerant view and create, RR27).</summary>
    public static Task<R2Pack.Person> TomasAsync(TestDatabase fx, W w, string who = "Tomas", Guid? site = null) =>
        R4P.BaselineAsync(fx, w.X, BaselineRoles.Technician, who, site ?? w.Plant1);

    /// <summary>Omar Haddad: the Operator and Driver baseline at Plant 1.</summary>
    public static Task<R2Pack.Person> OmarAsync(TestDatabase fx, W w) => R4P.BaselineAsync(fx, w.X, BaselineRoles.OperatorDriver, "Omar", w.Plant1);

    /// <summary>A coordinator (the refrigerant_coordinator verbs of spec 2.5) at <paramref name="sites"/> (default Plant 1).</summary>
    public static Task<R2Pack.Person> CoordinatorAsync(TestDatabase fx, W w, string who = "Coord", params Guid[] sites) =>
        R4P.PersonAsync(fx, w.X, who, sites.Length == 0 ? [w.Plant1] : sites, CoordinatorVerbs);

    /// <summary>QA fix after run 1: a person holding the pack role template <paramref name="template"/> at Plant 1 (the pack dashboard page reaches the home page only through a role template, PackDashboardPage.PageCodeAsync).</summary>
    public static Task<R2Pack.Person> TemplatePersonAsync(TestDatabase fx, W w, string who, string template, params string[] verbs) =>
        Run13.F2.TemplatePersonAsync(fx, new Run13.F13.W(w.X, w.PackId, w.ApplianceClass), who, template, w.Plant1, verbs);

    /// <summary>A user with refrigerant.view, refrigerant.edit, assets.view and assets.edit at Plant 1 (no administer).</summary>
    public static Task<R2Pack.Person> EditOnlyAsync(TestDatabase fx, W w) =>
        R4P.PersonAsync(fx, w.X, "Edith", [w.Plant1], "refrigerant.view", "refrigerant.edit", "assets.view", "assets.edit");

    // ------------------------------------------------------------------------------------------- equipment and appliances (Q5)

    public static Task<Guid> RoomAsync(TestDatabase fx, W w, Guid? site = null, string name = "Cooler") => fx.LocationAsync(w.Org, site ?? w.Plant1, name + " " + Hex(4));

    /// <summary>An ordinary equipment asset (an organization class such as HVAC-RTU) at a fresh location of the site; its id and location.</summary>
    public static async Task<(Guid Id, Guid Location)> EquipmentAsync(TestDatabase fx, W w, string name, Guid? site = null)
    {
        var cls = await fx.ClassAsync(w.Org, "HVAC-RTU " + Hex(4));
        var loc = await RoomAsync(fx, w, site);
        var id = await R4Assets.CreateAssetAsync(w.Dana, R4Assets.NewAsset(cls, loc, name, name.Replace(' ', '-').ToUpperInvariant() + "-" + Hex(4).ToUpperInvariant(), ack: F13.AckAll));
        return (id, loc);
    }

    public static object Attr(string code, string? value, string? effectiveFrom = null) => new Dictionary<string, object?> { ["code"] = code, ["value"] = value, ["effectiveFrom"] = effectiveFrom };

    /// <summary>A CreateAsset body of the appliance class (Q5) with optional attributes and reason.</summary>
    public static Dictionary<string, object?> ApplianceBody(W w, Guid location, string name, Guid? parent, bool quick = false, object[]? attributes = null, Guid? id = null,
        string? reason = null, DateOnly? install = null, string? serial = null) => new()
    {
        ["id"] = id, ["name"] = name, ["classId"] = w.ApplianceClass, ["locationId"] = location, ["parentAssetId"] = parent, ["tag"] = "AP-" + Hex(6).ToUpperInvariant(),
        ["description"] = null, ["manufacturer"] = null, ["model"] = null, ["serialNumber"] = serial, ["criticalityLevelId"] = null, ["safetyCritical"] = false,
        ["installDate"] = install?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["purchaseDate"] = null, ["purchaseCost"] = null, ["replacementValue"] = null,
        ["supplierName"] = null, ["catchAll"] = false, ["quickCreate"] = quick, ["acknowledgedWarnings"] = F13.AckAll, ["clientTime"] = null, ["deviceId"] = null,
        ["attributes"] = attributes ?? [], ["reason"] = reason,
    };

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Assets, body);

    /// <summary>An appliance (circuit) under <paramref name="parent"/> created by <paramref name="c"/> (default Dana); its id.</summary>
    public static async Task<Guid> ApplianceAsync(TestDatabase fx, W w, string name, Guid? parent = null, ApiClient? c = null, Guid? location = null, bool quick = false,
        DateOnly? install = null)
    {
        var loc = location ?? await RoomAsync(fx, w);
        var made = await R12Rec.CreatedAsync(await CreateAsync(c ?? w.Dana, ApplianceBody(w, loc, name, parent, quick, install: install)), $"create appliance {name}");
        return R9Calc.Id(made);
    }

    // ------------------------------------------------------------------------------------------- attributes (Q5)

    public static string AttrPath(Guid asset, string code) => $"{Assets}/{asset}/attributes/{code}";

    public static Task<HttpResponseMessage> SetAttrAsync(ApiClient c, Guid asset, string code, string? value, string? from, string kind = "changed", string? reason = "Set from the site survey") =>
        c.PostAsync(AttrPath(asset, code), new Dictionary<string, object?> { ["value"] = value, ["effectiveFrom"] = from, ["editKind"] = kind, ["reason"] = reason });

    public static async Task SetAttrOkAsync(ApiClient c, Guid asset, string code, string? value, string from, string kind = "changed", string? reason = "Set from the site survey") =>
        await R9Calc.OkAsync(await SetAttrAsync(c, asset, code, value, from, kind, reason), $"set {code} = {value} from {from}");

    public static Dictionary<string, object?> BatchBody(string effectiveFrom, string editKind, string? reason, params (string Code, string? Value)[] items) =>
        F13.BatchBody(effectiveFrom, editKind, reason, items);

    public static Task<HttpResponseMessage> BatchAsync(ApiClient c, Guid asset, Dictionary<string, object?> body) => F13.BatchAsync(c, asset, body);

    /// <summary>The "likely covered, rule set not chosen" appliance facts of REF-03-AC1 from <paramref name="from"/>: charge 20, GWP 2088 with its source, substitute, not in an excluded subsector.</summary>
    public static async Task LikelyCoveredAsync(W w, Guid asset, string from, string charge = "20")
    {
        await R9Calc.OkAsync(await BatchAsync(w.Dana, asset, BatchBody(from, "changed", "Nameplate and data sheet read on site",
            (FullCharge, charge), (Gwp, "2088"), (GwpSource, "Manufacturer data sheet"), (SubstanceClass, "substitute"), (Excluded, "false"))), "the likely-covered facts");
    }

    public static Task<List<string>> AttrRowsAsync(TestDatabase fx, Guid org, Guid asset, string code) => F13.AttrRowsAsync(fx, org, asset, code);

    public static Task<HttpResponseMessage> HistoryAsync(ApiClient c, Guid asset, string code) => c.GetAsync($"{Assets}/{asset}/attributes/{code}/history");

    // ------------------------------------------------------------------------------------------- refrigerant reads (Q6)

    public static Task<HttpResponseMessage> SummaryAsync(ApiClient c, Guid appliance, string? on = null) =>
        c.GetAsync($"{Appliances}/{appliance}/summary" + (on is null ? string.Empty : "?on=" + on));

    public static Task<HttpResponseMessage> AdvisoryAsync(ApiClient c, Guid appliance, string? on = null) =>
        c.GetAsync($"{Appliances}/{appliance}/advisory" + (on is null ? string.Empty : "?on=" + on));

    public static async Task<JsonObject> SummaryOkAsync(ApiClient c, Guid appliance, string? on = null) => await R9Calc.OkAsync(await SummaryAsync(c, appliance, on), $"summary of {appliance} on {on}");

    public static async Task<JsonObject> AdvisoryOkAsync(ApiClient c, Guid appliance, string? on = null) => await R9Calc.OkAsync(await AdvisoryAsync(c, appliance, on), $"advisory of {appliance} on {on}");

    /// <summary>The summary entry of an attribute: {state, value, effectiveFrom, editKind} (attributes[code] or attributes[{code}] or the camelCase key).</summary>
    public static JsonObject? SummaryAttr(JsonObject summary, string code)
    {
        var camel = string.Concat(code.Replace("ref_", string.Empty, StringComparison.Ordinal).Split('_').Select((s, i) => i == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]));
        if (summary["values"] is JsonObject values) return (values[code] ?? values[camel]) as JsonObject; // QA fix after run 1: the summary answers values{code: {state, value, effectiveFrom, editKind}}
        if (summary["attributes"] is JsonObject map) return (map[code] ?? map[camel]) as JsonObject;
        if (summary["attributes"] is JsonArray list) return list.OfType<JsonObject>().FirstOrDefault(a => R9Calc.S(a, "code") == code);
        return (summary[code] ?? summary[camel]) as JsonObject;
    }

    /// <summary>The value of a summary or list "{state, value}" object as "state|value".</summary>
    public static string StateValue(JsonNode? o) => $"{R9Calc.S(o, "state")}|{R9Calc.S(o, "value") ?? "null"}";

    public static JsonObject? Set(JsonObject advisory, string set) =>
        (advisory["sets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => (R9Calc.S(s, "set") ?? string.Empty).Contains(set, StringComparison.Ordinal));

    public static string? Check(JsonObject? set, string code) =>
        R9Calc.S((set?["checks"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => R9Calc.S(c, "code") == code), "state");

    public static JsonObject? CheckOf(JsonObject? set, string code) => (set?["checks"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => R9Calc.S(c, "code") == code);

    public static Task<JsonObject[]> AppliancesAsync(ApiClient c, string query = "") => R9Calc.ListAsync(c, Appliances + query);

    public static JsonObject? RowOf(JsonObject[] rows, Guid id) => rows.FirstOrDefault(r => R9Calc.G(r, "id") == id);

    public static string[] Missing(JsonObject? row) => row?["missing"] is JsonArray a ? [.. a.Select(x => (string?)x ?? x?.ToJsonString() ?? string.Empty)] : [];

    // ------------------------------------------------------------------------------------------- transactions (Q6)

    /// <summary>A post body (spec 4.2): applianceId or newAppliance, direction, quantity, type, optional extras.</summary>
    public static Dictionary<string, object?> TxBody(Guid? appliance, string? type, string? pounds = null, string? ounces = null, string? quantityPounds = null,
        DateTimeOffset? occurredAt = null, string direction = "add", Guid? performer = null, string? lateReason = null, object? newAppliance = null,
        Guid? workOrder = null, object[]? parts = null, string? occurredOn = null) => new()
    {
        ["applianceId"] = appliance, ["newAppliance"] = newAppliance, ["direction"] = direction, ["occurredAt"] = occurredAt is { } t ? Iso(t) : null, ["occurredOn"] = occurredOn,
        ["enteredPounds"] = pounds, ["enteredOunces"] = ounces, ["quantityPounds"] = quantityPounds, ["refrigerantType"] = type, ["parts"] = parts,
        ["performedByUserId"] = performer, ["workOrderId"] = workOrder, ["lateReason"] = lateReason, ["acknowledgedWarnings"] = null,
        // Run 14 R2 (disclosed test edit, F1373): an addition needs its reason code from R2 (spec R2 2.2); R1's scenarios are leak service additions
        ["reasonCode"] = direction == "add" ? "leak_service" : null,
    };

    public static object NewAppliance(string name, Guid location, Guid? parent, object[]? attributes = null) =>
        new Dictionary<string, object?> { ["name"] = name, ["locationId"] = location, ["parentAssetId"] = parent, ["tag"] = null, ["attributes"] = attributes };

    public static Task<HttpResponseMessage> PostAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Transactions, body, op);

    public static async Task<JsonObject> PostedAsync(ApiClient c, Dictionary<string, object?> body, string what, string? op = null) =>
        await R12Rec.CreatedAsync(await PostAsync(c, body, op), what);

    /// <summary>The transaction object of a post answer ({transaction, applianceCreated, warnings, calculation}).</summary>
    public static JsonObject Tx(JsonObject answer) => answer["transaction"] as JsonObject ?? answer;

    public static Guid TxId(JsonObject answer) => R9Calc.Id(Tx(answer));

    public static string[] Warnings(JsonObject answer) =>
        answer["warnings"] is JsonArray a ? [.. a.Select(x => x is JsonObject o ? R9Calc.S(o, "code") ?? o.ToJsonString() : (string?)x ?? string.Empty)] : [];

    /// <summary>Database truth: "quantity_lb|entered_pounds|entered_ounces|service_date|late_entry|full_charge_lb|source" of the appliance's rows (series order).</summary>
    public static Task<List<string>> TxRowsAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT quantity_lb::text, coalesce(entered_pounds::text, ''), coalesce(entered_ounces::text, ''), service_date::text, late_entry::text,
                   coalesce(full_charge_lb::text, 'null'), source
            FROM app.refrigerant_transaction WHERE appliance_asset_id = @a ORDER BY occurred_at, created_at, id
            """, ("a", appliance)));

    public static Task<long> TxCountAsync(TestDatabase fx, Guid org, Guid? appliance = null) =>
        appliance is { } a
            ? fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_transaction WHERE appliance_asset_id = @a", ("a", a))
            : fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_transaction");

    public static Task<string> TxColumnAsync(TestDatabase fx, Guid org, Guid tx, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce({column}::text, 'null') FROM app.refrigerant_transaction WHERE id = @t", ("t", tx)));

    public static Task<long> AppliancesNamedAsync(TestDatabase fx, Guid org, string name) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset WHERE name = @n", ("n", name));

    public static Task<HttpResponseMessage> TxGetAsync(ApiClient c, Guid tx) => c.GetAsync($"{Transactions}/{tx}");

    // ------------------------------------------------------------------------------------------- adopt (spec 4.2, 3.2)

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, Guid packId, Guid? site, Guid toVersionId) =>
        c.GetAsync($"{PacksApi}/{packId}/content/adopt-preview?" + (site is { } s ? $"siteId={s}&" : string.Empty) + $"toVersionId={toVersionId}");

    public static Dictionary<string, object?> AdoptBody(Guid? site, Guid toVersionId, string? hash, string reason = "Adopt June content", object[]? confirmations = null) => new()
    {
        ["scope"] = site is null ? "organization" : "site", ["siteId"] = site, ["toVersionId"] = toVersionId, ["previewHash"] = hash, ["reason"] = reason,
        ["noticeConfirmations"] = confirmations,
    };

    public static Task<HttpResponseMessage> AdoptAsync(ApiClient c, Guid packId, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PacksApi}/{packId}/content/adopt", body, op);

    /// <summary>Loads the newer copy version (content <paramref name="version"/>, effective <paramref name="from"/>) of the copy <paramref name="code"/>; its content version id.</summary>
    public static async Task<Guid> NewerCopyAsync(TestDatabase fx, string code, string version, string from, Action<JsonObject>? change = null)
    {
        // QA fix after run 1: a newer copy ships no notices (its notice v1 would take effect before the newer file effectiveFrom: pack_content_invalid)
        var o = await CopyAsync(code, version, [.. CopyKeys.Where(k => k != "notices")], change, from);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"the newer copy {code} {version} loads: {R12Pack.Show(o)}");
        return await R12Pack.ContentVersionIdAsync(fx, code, version);
    }

    // ------------------------------------------------------------------------------------------- audit

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid? about = null) => F13.AuditTextAsync(fx, org, action, about);

    public static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => Run5.Inv.NotFoundBodyAsync(res, what);

    /// <summary>The answer of <paramref name="other"/> is the 404 body of <paramref name="unknown"/> (traceId removed).</summary>
    public static async Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> other, string what) =>
        Assert.Equal(await NotFoundAsync(await unknown(), what + " (unknown id)"), await NotFoundAsync(await other(), what));

    // ------------------------------------------------------------------------------------------- machine clients and actors (Q7)

    public static async Task<HttpClient> KeyClientAsync(TestDatabase fx, W w, params string[] scopes)
    {
        var account = await R6.ServiceAccountAsync(w.Dana, w.DanaId, "QA refrigerant gateway " + Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(w.Dana, account, SiteDateMath.ToSiteLocalDate(Now, Chicago).AddDays(30), scopes))["key"]!;
        var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        return http;
    }

    public static Task<HttpResponseMessage> KeySendAsync(HttpClient http, HttpMethod method, string path, object body) =>
        http.SendAsync(new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) });

    public static readonly string[] KeyKinds = ["service_account", "api_key"];

    /// <summary>Runs <paramref name="work"/> in a unit of work of <paramref name="org"/> as <paramref name="kind"/> (actor, source); the exception thrown or null (Q7).</summary>
    public static async Task<Exception?> AsActorAsync(Guid org, ActorKind kind, Guid actorId, string source, Func<IServiceProvider, Task> work)
    {
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            await work(sp);
            return 0;
        }));
        return ex is System.Reflection.TargetInvocationException t ? t.InnerException : ex;
    }

    /// <summary>AttributeValueService.SetAsync as <paramref name="kind"/> from <paramref name="source"/> (an import row, a rule, AI, sync).</summary>
    public static Task<Exception?> AttrAsActorAsync(Guid org, ActorKind kind, Guid actorId, string source, Guid asset, string code, string value, string from, string? reason = "Imported from the asset register") =>
        AsActorAsync(org, kind, actorId, source, async sp =>
            await (sp.GetService<Wrenchwell.Modules.Assets.AttributeValueService>() ?? ActivatorUtilities.CreateInstance<Wrenchwell.Modules.Assets.AttributeValueService>(sp)).SetAsync(asset, code,
                new Wrenchwell.Modules.Assets.Contracts.SetAttributeValue(value, DateOnly.Parse(from, CultureInfo.InvariantCulture), "changed", reason), CancellationToken.None));

    public static bool Is403(Exception? ex, params string[] codes) => ex is CodedException { Status: 403 } c && (codes.Length == 0 || codes.Contains(c.Code));

    // ------------------------------------------------------------------------------------------- rule values (Q3)

    /// <summary>
    /// Set-up SQL (never asserted): a newer version <paramref name="version"/> of the platform rule set <paramref name="name"/> owned by the hvac
    /// pack, effective <paramref name="from"/>, with every value of the version in force on <paramref name="copyOn"/> and <paramref name="key"/>
    /// replaced (number or date). Idempotent (an existing version is kept).
    /// </summary>
    public static async Task RuleVersionAsync(TestDatabase fx, string name, int version, DateOnly from, DateOnly copyOn, string key, decimal? number = null, DateOnly? date = null)
    {
        _ = await LoadShippedAsync(fx);
        await using var super = await fx.OpenAsync(DbRole.Super);
        if (await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM rules.rule_set WHERE org_id IS NULL AND name = @n AND version = @v", ("n", name), ("v", version)) > 0) return;
        var source = await Sql.ScalarAsync<Guid>(super, """
            SELECT id FROM rules.rule_set WHERE org_id IS NULL AND name = @n AND status = 'approved' AND effective_from <= @d AND (effective_to IS NULL OR effective_to > @d)
            ORDER BY effective_from DESC, version DESC LIMIT 1
            """, ("n", name), ("d", copyOn));
        Assert.True(source != Guid.Empty, $"set-up: the shipped rule set {name} is in force on {copyOn:yyyy-MM-dd} (RC1 content)");
        await Sql.ExecAsync(super, "SET session_replication_role = replica");
        var id = Guid.CreateVersion7();
        await Sql.ExecAsync(super, """
            INSERT INTO rules.rule_set (org_id, id, name, owner_pack_id, version, source_citation, effective_from, effective_to, status, created_by, updated_by)
            SELECT NULL, @id, name, owner_pack_id, @v, source_citation, @f, NULL, 'approved', created_by, updated_by FROM rules.rule_set WHERE id = @s
            """, ("id", id), ("v", version), ("f", from), ("s", source));
        await Sql.ExecAsync(super, """
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, value_text, value_bool, value_date, value_json, unit, citation, effective_from, effective_to, created_by, updated_by)
            SELECT NULL, uuidv7(), @id, rule_key, value_kind,
                   CASE WHEN rule_key = @k AND @n::numeric IS NOT NULL THEN @n::numeric ELSE value_number END, value_text, value_bool,
                   CASE WHEN rule_key = @k AND @dt::date IS NOT NULL THEN @dt::date ELSE value_date END, value_json, unit, citation, @f, NULL, created_by, updated_by
            FROM rules.rule_value WHERE rule_set_id = @s
            """, ("id", id), ("k", key), ("n", (object?)number ?? DBNull.Value), ("dt", (object?)date ?? DBNull.Value), ("f", from), ("s", source));
        await Sql.ExecAsync(super, "SET session_replication_role = origin");
    }

    // ------------------------------------------------------------------------------------------- provisional clocks (spec 2.3, 4.3)

    /// <summary>"clock id|provisional_state|deadline_status|due_local_date|decision reason|review task state" of the organization's clocks of ref.provisional.</summary>
    public static Task<List<string>> ProvisionalClocksAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT k.id::text, coalesce(k.provisional_state, ''), coalesce(k.deadline_status, ''), coalesce(k.due_local_date::text, ''),
                   coalesce(k.provisional_decision_reason, ''), coalesce((SELECT string_agg(r.state, ',') FROM app.review_task r WHERE r.org_id = k.org_id AND r.clock_id = k.id), '')
            FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            WHERE t.code = @c ORDER BY k.created_at
            """, ("c", ProvisionalTemplate)));

    /// <summary>The organization's review tasks of ref.provisional_review.</summary>
    public static Task<long> ProvisionalTasksAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.review_task r JOIN app.review_task_template t ON t.org_id = r.org_id AND t.id = r.template_id WHERE t.code = @c",
            ("c", ProvisionalReview));

    public static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid clock, string decision, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Provisional}/{clock}/decision", new Dictionary<string, object?> { ["decision"] = decision, ["reason"] = reason }, op);

    // ------------------------------------------------------------------------------------------- misc

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    /// <summary>No claim word in a text the screen shows (RS content).</summary>
    public static void NoClaim(string text, string what, bool advisory = true)
    {
        // QA fix after run 2: "applies" is refused in the advisory (spec 4.6), not in the notice statements (which may say which rule set applies is for counsel)
        foreach (var word in new[] { "compliant", "certified", "approved by", "EPA approved" }.Concat(advisory ? new[] { "applies" } : Array.Empty<string>()))
            Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{what}: no \"{word}\" in the text: {text}");
    }

    public static Task<long> NoticesToAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R4P.NoticesAsync(fx, org, type, recipient);

    public static HttpStatusCode Status(HttpResponseMessage res) => res.StatusCode;
}
