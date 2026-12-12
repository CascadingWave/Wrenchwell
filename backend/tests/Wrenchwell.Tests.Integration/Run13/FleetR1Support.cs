using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1 QA helpers (Pack B Fleet, vehicle record and foundations: FLT-08, 09, 10, 12 to 17, 56, 57; Functional Spec Fleet R1; Addendum FL1
/// to FL36; build contract r1_contract.md items 1 to 21), written red first before the round exists: every new route is JSON over HTTP, every
/// new column or table is SQL text, so the classes compile against today's code. Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions
/// kept to 2099), R9Calc (refusal matching, forced audit failure C6), R12Pack (loader, switch, notices, job rows), R12Rec (non-person actors
/// driven through the services), R2Pack and R4P (people of custom roles, pack records), R5 (scenario year, holds), R4Assets. QA seams (each
/// lives here once; the Developer builds to them or raises them at Gate 4):
/// Q1. Time: scenario year Y = R5.Y (the real Chicago year plus one, FX13-1); every instant is R5.ChiY / DateY / DY of that year, never a literal
///     year and never the weekday of the run date. The entries' "2027-mm-dd" is DY(mm, dd). Depot North = x.South (America/Chicago), Depot South
///     = x.Main (America/Chicago); Dana Whitfield = administrator A; Olga (x.OutOfSite) is the Alpha administrator limited to Depot South.
/// Q2. Shipped content: backend/src/Wrenchwell.Packs.Content/fleet/fleet.pack.json (contract 1), pack code "fleet", content version "1.0.1",
///     loaded through IPackContentLoader.LoadFolderAsync (idempotent: loaded or unchanged) and switched on per site with every notice of the file
///     confirmed. Tests that need another content version (a later notice, a changed clearance rule, verified status, a refusal) load a
///     FLEET-SHAPED COPY under a fresh pack code "qa13" + 8 hex (<see cref="CopyAsync"/>), never a second version of the shared "fleet" pack.
/// Q3. Vehicle class: the organization's app.asset_class with pack_item_code "vehicle" (M127), its pack_config copied at switch-on (M211).
///     Attribute codes (contract 2): fleet_year (integer), fleet_marked (bool), fleet_company_number (text), fleet_ownership (choice: carrier_owned,
///     leased, rented, driver_owned, other), fleet_owner_name (text); values travel as JSON strings ("2019", "true").
/// Q4. Asset writes (spec 5): POST /assets and PUT /assets/{id} take the existing body plus "attributes": [{code, value, effectiveFrom?}] and
///     "reason" (10 to 500 characters; required by a person for a protected field change, contract 5). Validation is the standard 422 problem
///     with errors{field: [message]} (serialNumber, manufacturer, year, companyNumber, ownerName). Quick create (quickCreate true) into a class
///     with required_fields is 422 class_requires_full_record.
/// Q5. Batch attributes: POST /assets/{id}/attributes/batch {effectiveFrom, editKind changed|correction, reason?, items[{code, value}]}
///     (X-Client-Operation-Id sent; harmless if unused) answers 200 (or 201) the values in force; all or none.
/// Q6. Couplings (contract 6): GET /assets/{id}/couplings?on=yyyy-MM-dd answers {asOf, items[{partnerAssetId, partnerTag, startedOn, endedOn,
///     couplingKindValueId, changeoverDay, ...}]}; start POST /assets/{id}/couplings (existing), end PUT .../couplings/{cid}/end (existing; the
///     entry's "POST .../end" is the existing PUT route). Coupling kind values are found by label in the organization's list fleet_coupling_kinds.
/// Q7. Disposal (contract 13): POST /assets/{id}/dispose (existing body DisposeAsset; reasonValueId from list fleet_disposal_reasons by value
///     code) answers 409 disposal_blocked {blockers:[{kind hold|clock|out_of_service, id, label, acceptsDecision}]}; POST
///     /assets/{id}/disposal-decisions {blockerKind, blockerId, decision, reason} answers 201 {id, ...}; GET answers {items}.
/// Q8. Test pack (contract 15): a fresh pack code per test with record type "&lt;pack&gt;_vehicle_note" and a layout whose fields are summary,
///     occurred_at (datetime: the record's occurred-at field), asset_tag (prefill_from asset.tag), serial_number (asset.serial_number),
///     company_number (attribute:fleet_company_number), owner_name (attribute:fleet_owner_name) and odometer (decimal, meter_code odometer);
///     lock_on_signing with one required slot (meaning reported). The create answer carries snapshotGaps[].
/// Q9. Regulated clock of a vehicle: a regulated clock template started on a work order, then its subject moved to the asset by set-up SQL
///     (subject_kind asset, subject_id the vehicle; never asserted). The OpenRegulatedClockGuard is assumed to list open (not stopped) clock
///     instances of a regulated template whose subject is the asset.
/// Q10. Non-person callers: an API key (service account with the scopes named) through the X-Api-Key header on the mutable host; a rule and
///     an AI actor through R12Rec.InvokeAsync on AssetService.UpdateAsync; an import run by a person through POST /imports (source import).
///     Refusal rows: assets.protectedfield.refused with actor_kind service_account (or api_key), rule, ai, or user with source import.
/// Q11. Role templates (contract 9, 10): GET /role-templates?siteId= lists the templates of the packs on at that site; POST
///     /role-templates/{code}/instances at a site where the template's pack is off is 422 pack_not_active; a duplicate is 409
///     template_instance_exists.
/// </summary>
public static class F13
{
    public const string V1 = "/api/v1";
    public const string Assets = V1 + "/assets";
    public const string RoleTemplates = V1 + "/role-templates";
    public const string Holds = V1 + "/holds";
    public const string Checklists = V1 + "/checklists/templates";

    // pack content (contract 1, 2, 3, 10, 13; spec 2.1)
    public const string Pack = "fleet";
    public const string ContentVersion = "1.0.7"; // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): R5 raises the shipped content to 1.0.6 (Fleet notices, DVIR layout 2 no_addendum, bus test layout 2 vehicle; 1.0.5 never changed in place); // Developer fix (R4, contract item 12): R4 raises the shipped content to 1.0.5 (1.0.4 never changed in place); // Developer fix (R3 close): the R3 close changes (F1280 template edit, F1281 asset_record_types) raise the content to 1.0.4, never changed in place under 1.0.3; // Developer fix after green run 1: Run 13 R3 raises the shipped Fleet content to 1.0.3 (R3 keys, same effectiveFrom; QA-listed disclosed edit)
    public const string NoticeCode = "fleet_applicability";
    public const string ClassCode = "vehicle";
    public const string Year = "fleet_year";
    public const string Marked = "fleet_marked";
    public const string CompanyNumber = "fleet_company_number";
    public const string Ownership = "fleet_ownership";
    public const string OwnerName = "fleet_owner_name";
    public const string BusFlag = "fleet_bus";
    public const string PublicRoadFlag = "fleet_public_road";
    public const string DisposalReasons = "fleet_disposal_reasons";
    public const string CouplingKinds = "fleet_coupling_kinds";
    public const string DvirStarter = "fleet_dvir_starter";
    public const string PeriodicTemplate = "fleet_periodic_inspection";
    public const string BrakeTemplate = "fleet_brake_inspection";
    public const string VehicleEditor = "fleet_vehicle_editor";
    public const string Disposer = "fleet_disposer";
    public const string StarterLabel = "starter, review by your fleet manager";
    public const string SafetyStarterLabel = "starter, review by your safety person";
    public const string NoDecideLine = "Wrenchwell records information and does not decide applicability.";

    public static readonly string[] RoleTemplateCodes =
        ["fleet_vehicle_editor", "fleet_disposer", "fleet_manager", "shop_lead", "fleet_dvir_certifier", "fleet_periodic_inspector", "fleet_oos_recorder"];

    public static readonly string[] StarterSteps =
    [
        "service brakes including trailer brake connections", "parking (hand) brake", "steering mechanism", "lighting devices and reflectors", "tires", "horn",
        "windshield wipers", "rear-vision mirrors", "coupling devices", "wheels and rims", "emergency equipment", "other",
    ];

    // events: the ten R1 events (contract 19) and the reused ones
    public const string ClassProvisioned = "assets.assetclass.pack_provisioned";
    public const string ClassConfigUpdated = "assets.assetclass.pack_config_updated";
    public const string IdentificationChanged = "assets.vehicle.identification_changed";
    public const string OwnershipChanged = "assets.vehicle.ownership_changed";
    public const string ProtectedChanged = "assets.protectedfield.changed";
    public const string ProtectedRefused = "assets.protectedfield.refused";
    public const string DisposalBlockedEvent = "assets.disposal.blocked";
    public const string DecisionRecorded = "assets.disposal.decision_recorded";
    public const string MeterProvisioned = "assets.meter.class_provisioned";
    public const string ReadingFromRecord = "meters.reading.recorded_from_record";

    public static readonly string[] R1Events =
    [
        ClassProvisioned, ClassConfigUpdated, IdentificationChanged, OwnershipChanged, ProtectedChanged, ProtectedRefused, DisposalBlockedEvent, DecisionRecorded,
        MeterProvisioned, ReadingFromRecord,
    ];

    public const string AssetDisposed = "asset.disposed";
    public const string CouplingStarted = "assets.coupling.started";
    public const string CouplingEnded = "assets.coupling.ended";
    public const string TemplateInstantiated = R12Rec.TemplateInstantiated;
    public const string PackRecordCreated = R2Pack.PackRecordCreated;
    public const string AddendumAdded = R2Pack.PackAddendumAdded;
    public const string TemplatePublished = "checklists.template.published";

    // codes and texts (contract 4, 9, 13, 14, 17; entries)
    public const string AttributePersonOnly = "protected_attribute_person_only";
    public const string ActionPersonOnly = "regulated_action_person_only";
    public const string DisposalBlocked = "disposal_blocked";
    public const string DecisionNotAllowed = "decision_not_allowed";
    public const string ClassRequiresFull = "class_requires_full_record";
    public const string TemplateEmpty = "template_empty";
    public const string PackNotActive = "pack_not_active";
    public const string InstanceExists = "template_instance_exists";
    public const string RecordLocked = R12Rec.RecordLocked;
    public const string ChangedInPlace = R12Pack.ChangedInPlace;
    public const string ConfirmationRequired = R12Pack.ConfirmationRequired;
    public const string VersionStale = R12Pack.VersionStale;
    public const string OverrideNotAllowed = "hold_clearance_override_not_allowed";
    public const string SerialRequiredText = "Serial number is required for class Vehicle.";
    public const string CompanyRequiredText = "Company number is required when the vehicle is marked.";
    public const string OwnerRequiredText = "Owner or person furnishing the vehicle is required when ownership is not carrier-owned.";
    public const string TemplateEmptyText = "This template has no components yet. Add the components your fleet inspects under Checklist templates.";
    public const string ImportOwnershipText = "Ownership of a fleet vehicle cannot change by import";
    public const string ImportClassOwnershipText = "Class and ownership of a fleet vehicle cannot change by import";
    public const string ImportClassText = "Class of a fleet vehicle cannot change by import"; // Developer F1240
    public const string RangeText = "Reading is outside the plausible range 0 to 2,000,000";

    public static string YearRangeText(int maxYear) => $"Year must be between 1900 and {maxYear.ToString(CultureInfo.InvariantCulture)}.";

    // ------------------------------------------------------------------------------------------- time (Q1)

    public static DateTimeOffset At(int month, int day, int hour, int minute = 0, int yearOffset = 0) => R5.ChiY(month, day, hour, minute, yearOffset);

    public static string D(int month, int day, int yearOffset = 0) => R5.DY(month, day, yearOffset);

    public static DateOnly Date(int month, int day, int yearOffset = 0) => R5.DateY(month, day, yearOffset);

    /// <summary>An instant as the API takes it (ISO 8601, UTC).</summary>
    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- shipped content (Q2)

    public static string FleetFolder => Path.Combine(Path.GetDirectoryName(R12Pack.ShippedFolder)!, "fleet");

    public static string FleetFile => Path.Combine(FleetFolder, "fleet.pack.json");

    /// <summary>The shipped Fleet file (asserted present: contract 1).</summary>
    public static JsonObject FleetRoot()
    {
        Assert.True(File.Exists(FleetFile), $"contract 1: the shipped Fleet content file exists: {FleetFile}");
        return (JsonNode.Parse(File.ReadAllText(FleetFile)) as JsonObject)!;
    }

    public static JsonObject Content(JsonObject root) => (root["content"] as JsonObject)!;

    public static JsonObject[] Items(JsonObject root, string key) => Content(root)[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject Item(JsonObject root, string key, string code)
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i["code"] == code);
        Assert.True(hit is not null, $"the shipped Fleet file carries {key} item {code}");
        return hit!;
    }

    /// <summary>The shipped Fleet folder loaded (loaded or unchanged); the platform pack id of "fleet".</summary>
    public static async Task<Guid> LoadShippedAsync(TestDatabase fx)
    {
        _ = FleetRoot();
        var report = await R12Pack.Loader().LoadFolderAsync(FleetFolder);
        Assert.True(report.Files.Count >= 1, "the Fleet folder holds at least one pack file");
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped Fleet content loads: " + R12Pack.Show(f)));
        return await R12Pack.PackIdAsync(fx, Pack);
    }

    /// <summary>The notice confirmations of a manifest (every notice item, its code and version).</summary>
    public static object[] Confirmations(JsonObject root) =>
        [.. Items(root, "notices").Select(n => R12Pack.Confirmation((string)n["code"]!, (int)n["version"]!))];

    /// <summary>
    /// A fleet-shaped copy of the shipped file under <paramref name="code"/> (Q2): header and metadata kept, content version
    /// <paramref name="version"/>, only the content keys in <paramref name="keep"/> kept (notices re-pointed at the copy's pack), then
    /// <paramref name="change"/>. Written to a fresh folder and loaded; the outcome.
    /// </summary>
    public static async Task<PackFileOutcome> CopyAsync(string code, string version, string[] keep, Action<JsonObject>? change = null, string? effectiveFrom = null)
    {
        var root = FleetRoot();
        root["pack"]!["code"] = code;
        root["pack"]!["name"] = "QA fleet-shaped copy " + code;
        var content = Content(root);
        content["version"] = version;
        if (effectiveFrom is not null)
        {
            content["effectiveFrom"] = effectiveFrom;
            content["releasedOn"] = effectiveFrom;
        }

        foreach (var key in content.Select(p => p.Key).ToList())
        {
            if (PackManifestKeys.Metadata.Contains(key) || keep.Contains(key)) continue;
            content.Remove(key);
        }

        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        change?.Invoke(root);
        return await LoadTextAsync(code, root.ToJsonString());
    }

    /// <summary>Writes <paramref name="json"/> as &lt;folder&gt;/&lt;code&gt;.pack.json in a fresh QA folder and loads it; the single outcome.</summary>
    public static async Task<PackFileOutcome> LoadTextAsync(string code, string json, IServiceProvider? services = null)
    {
        var dir = R12Pack.NewFolder("r13-" + code);
        await File.WriteAllBytesAsync(Path.Combine(dir, code + ".pack.json"), new UTF8Encoding(false).GetBytes(json));
        var report = await R12Pack.Loader(services).LoadFolderAsync(dir);
        Assert.True(report.Files.Count == 1, "one outcome per file");
        return report.Files[0];
    }

    public static async Task<PackFileOutcome> LoadedTextAsync(string code, string json)
    {
        var o = await LoadTextAsync(code, json);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{code} loads: {R12Pack.Show(o)}");
        return o;
    }

    public static string NewCode() => "qa13" + Hex(8);

    // ------------------------------------------------------------------------------------------- the world (Q1, Q3)

    public sealed record W(R9Calc.Ctx X, Guid PackId, Guid VehicleClass)
    {
        public Guid Org => X.Org;

        /// <summary>Depot North (America/Chicago): the site the pack is on at.</summary>
        public Guid North => X.South;

        /// <summary>Depot South (America/Chicago).</summary>
        public Guid South => X.Main;

        public ApiClient Dana => X.AdminA;
    }

    /// <summary>A fresh organization at <paramref name="at"/> with the shipped Fleet pack loaded and switched on at Depot North (and Depot South when asked).</summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, DateTimeOffset at, bool alsoSouth = false, bool packOn = true)
    {
        var x = await CtxAsync(fx, "f13-" + key, at);
        var packId = await LoadShippedAsync(fx);
        if (!packOn) return new W(x, packId, Guid.Empty);
        await SwitchOnAsync(x, packId, x.South);
        if (alsoSouth) await SwitchOnAsync(x, packId, x.Main);
        return new W(x, packId, await VehicleClassAsync(fx, x.Org));
    }

    public static async Task SwitchOnAsync(R9Calc.Ctx x, Guid packId, Guid site, string reason = "Depot North runs 14 trucks and 20 trailers") =>
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", site, reason, Confirmations(FleetRoot())), "fleet on at the site");

    /// <summary>The organization's vehicle class (pack_item_code vehicle, Q3).</summary>
    public static async Task<Guid> VehicleClassAsync(TestDatabase fx, Guid org)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_class WHERE pack_item_code = @c", ("c", ClassCode)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the vehicle class once for the organization, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>A Bravo organization's administrator on the same mutable host (cross-organization caller); Now is kept.</summary>
    public static async Task<R9Calc.Ctx> BravoAsync(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await CtxAsync(fx, "f13b-" + key, keep);
        Now = keep;
        return b;
    }

    // ------------------------------------------------------------------------------------------- people

    public static readonly string[] HannahVerbs =
    [
        "assets.view", "assets.create", "assets.edit", "fleet.view", "fleet.edit", "fleet.approve", "meters.view", "meters.create", "meters.edit",
        "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign",
    ];

    /// <summary>Hannah Pruitt: the vehicle clerk verbs (assets, fleet view/edit/approve, meters, pack records) at <paramref name="sites"/> (default Depot North).</summary>
    public static Task<R2Pack.Person> HannahAsync(TestDatabase fx, W w, params Guid[] sites) =>
        R4P.PersonAsync(fx, w.X, "Hannah", sites.Length == 0 ? [w.North] : sites, HannahVerbs);

    /// <summary>Luis Ortega: assets.view and assets.edit at Depot North, no fleet verb.</summary>
    public static Task<R2Pack.Person> LuisAsync(TestDatabase fx, W w) => R4P.PersonAsync(fx, w.X, "Luis", [w.North], "assets.view", "assets.edit", "meters.view");

    /// <summary>Omar Haddad: the baseline Operator and Driver at Depot North.</summary>
    public static Task<R2Pack.Person> OmarAsync(TestDatabase fx, W w) => R4P.BaselineAsync(fx, w.X, BaselineRoles.OperatorDriver, "Omar", w.North);

    /// <summary>A driver who enters pack records: pack_records view, create, sign and assets.view at Depot North.</summary>
    public static Task<R2Pack.Person> DriverAsync(TestDatabase fx, W w, string who = "Driver") =>
        R4P.PersonAsync(fx, w.X, who, [w.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.sign", "meters.view");

    // ------------------------------------------------------------------------------------------- vehicles (Q4)

    public static object Attr(string code, string? value, string? effectiveFrom = null) => new Dictionary<string, object?> { ["code"] = code, ["value"] = value, ["effectiveFrom"] = effectiveFrom };

    public static readonly string[] AckAll =
    [
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.SimilarName, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.DuplicateSerial,
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.NamingConvention, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.ParentInOtherLocation,
    ];

    /// <summary>A create body of the existing CreateAsset shape plus attributes (Q4).</summary>
    public static Dictionary<string, object?> VehicleBody(Guid cls, Guid location, string tag, string? make, string? serial, object[] attributes, string? model = null,
        bool quick = false, bool safety = false) => new()
    {
        ["id"] = null, ["name"] = "Vehicle " + tag, ["classId"] = cls, ["locationId"] = location, ["parentAssetId"] = null, ["tag"] = tag, ["description"] = null,
        ["manufacturer"] = make, ["model"] = model, ["serialNumber"] = serial, ["criticalityLevelId"] = null, ["safetyCritical"] = safety, ["installDate"] = null,
        ["purchaseDate"] = null, ["purchaseCost"] = null, ["replacementValue"] = null, ["supplierName"] = null, ["catchAll"] = false, ["quickCreate"] = quick,
        ["acknowledgedWarnings"] = AckAll, ["clientTime"] = null, ["deviceId"] = null, ["attributes"] = attributes,
    };

    /// <summary>The attributes of a complete vehicle (year, carrier-owned, not marked).</summary>
    public static object[] Complete(string year = "2019", string ownership = "carrier_owned", bool marked = false, string? company = null, string? owner = null)
    {
        var list = new List<object> { Attr(Year, year), Attr(Ownership, ownership), Attr(Marked, marked ? "true" : "false") };
        if (company is not null) list.Add(Attr(CompanyNumber, company));
        if (owner is not null) list.Add(Attr(OwnerName, owner));
        return [.. list];
    }

    public static Task<Guid> YardAsync(TestDatabase fx, W w, Guid? site = null) => fx.LocationAsync(w.Org, site ?? w.North, "Yard " + Hex(4));

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Assets, body);

    /// <summary>A complete vehicle created by <paramref name="c"/> (default Dana) at <paramref name="site"/> (default Depot North); its id.</summary>
    public static async Task<Guid> VehicleAsync(TestDatabase fx, W w, string tag, ApiClient? c = null, Guid? site = null, string serial = "1FUJGLDR5KLTEST01",
        string make = "Freightliner", object[]? attributes = null)
    {
        var body = VehicleBody(w.VehicleClass, await YardAsync(fx, w, site), tag, make, serial + (tag == "T-101" ? string.Empty : "-" + tag), attributes ?? Complete(), "Cascadia");
        var made = await R12Rec.CreatedAsync(await CreateAsync(c ?? w.Dana, body), $"create vehicle {tag}");
        return R9Calc.Id(made);
    }

    public static async Task<JsonObject> DetailAsync(ApiClient c, Guid asset) => await R9Calc.OkAsync(await c.GetAsync($"{Assets}/{asset}"), $"GET asset {asset}");

    /// <summary>A PUT body built from the asset detail as <paramref name="reader"/> reads it (the UpdateAsset shape), then <paramref name="change"/>.</summary>
    public static async Task<Dictionary<string, object?>> UpdateBodyAsync(ApiClient reader, Guid asset, Action<Dictionary<string, object?>>? change = null)
    {
        var d = await DetailAsync(reader, asset);
        var body = new Dictionary<string, object?>
        {
            ["name"] = R9Calc.S(d, "name"), ["classId"] = R9Calc.G(d, "classId"), ["parentAssetId"] = R9Calc.G(d["parent"], "id"), ["description"] = R9Calc.S(d, "description"),
            ["manufacturer"] = R9Calc.S(d, "manufacturer"), ["model"] = R9Calc.S(d, "model"), ["serialNumber"] = R9Calc.S(d, "serialNumber"),
            ["criticalityLevelId"] = R9Calc.G(d, "criticalityLevelId"), ["safetyCritical"] = (bool?)d["safetyCritical"] ?? false, ["installDate"] = R9Calc.S(d, "installDate"),
            ["purchaseDate"] = R9Calc.S(d, "purchaseDate"), ["purchaseCost"] = d["purchaseCost"]?.DeepClone(), ["replacementValue"] = d["replacementValue"]?.DeepClone(),
            ["supplierName"] = R9Calc.S(d, "supplierName"), ["markComplete"] = false, ["acknowledgedWarnings"] = AckAll, ["rowVersion"] = (int)d["rowVersion"]!,
        };
        change?.Invoke(body);
        return body;
    }

    public static Task<HttpResponseMessage> PutAsync(ApiClient c, Guid asset, Dictionary<string, object?> body) => c.PutAsync($"{Assets}/{asset}", body);

    /// <summary>Reads the asset as Dana, changes the body, PUTs it as <paramref name="c"/>.</summary>
    public static async Task<HttpResponseMessage> EditAsync(W w, ApiClient c, Guid asset, Action<Dictionary<string, object?>> change) =>
        await PutAsync(c, asset, await UpdateBodyAsync(w.Dana, asset, change));

    /// <summary>The 422 field errors of a validation answer: field -&gt; messages (camelCase keys, Q4).</summary>
    public static async Task<Dictionary<string, string[]>> ErrorsAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"{what}: expected 422, got {(int)res.StatusCode}: {text}");
        var errors = (JsonNode.Parse(text) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null, $"{what}: the answer names the fields (errors): {text}");
        return errors!.ToDictionary(p => p.Key, p => p.Value is JsonArray a ? [.. a.Select(v => (string?)v ?? string.Empty)] : new[] { p.Value?.ToString() ?? string.Empty },
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>"column" values of the asset row (owner context of the organization).</summary>
    public static Task<string> AssetColumnAsync(TestDatabase fx, Guid org, Guid asset, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce({column}::text, '') FROM app.asset WHERE id = @a", ("a", asset)));

    public static Task<long> AssetsTaggedAsync(TestDatabase fx, Guid org, string tag) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset WHERE tag = @t", ("t", tag));

    // ------------------------------------------------------------------------------------------- attributes (Q5)

    public static Dictionary<string, object?> BatchBody(string effectiveFrom, string editKind, string? reason, params (string Code, string? Value)[] items) => new()
    {
        ["effectiveFrom"] = effectiveFrom, ["editKind"] = editKind, ["reason"] = reason,
        ["items"] = items.Select(i => new Dictionary<string, object?> { ["code"] = i.Code, ["value"] = i.Value }).ToArray(),
    };

    public static string BatchPath(Guid asset) => $"{Assets}/{asset}/attributes/batch";

    public static Task<HttpResponseMessage> BatchAsync(ApiClient c, Guid asset, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, BatchPath(asset), body);

    public static Task<HttpResponseMessage> AttributesAsync(ApiClient c, Guid asset, string? asOf = null) =>
        c.GetAsync($"{Assets}/{asset}/attributes" + (asOf is null ? string.Empty : "?asOf=" + asOf));

    /// <summary>The value in force of <paramref name="code"/> (GET /assets/{id}/attributes?asOf=).</summary>
    public static async Task<string?> AttrValueAsync(ApiClient c, Guid asset, string code, string? asOf = null)
    {
        var res = await AttributesAsync(c, asset, asOf);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET attributes: {(int)res.StatusCode} {text}");
        var row = R9Calc.Items(JsonNode.Parse(text)).FirstOrDefault(i => R9Calc.S(i, "code") == code);
        return row is null ? null : R9Calc.S(row, "value");
    }

    /// <summary>Database truth: "value|effective_from|edit_kind|supersedes" of the attribute's history rows (oldest first).</summary>
    public static Task<List<string>> AttrRowsAsync(TestDatabase fx, Guid org, Guid asset, string code) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT value #>> '{}', effective_from::text, edit_kind, coalesce(supersedes_id::text, '') FROM app.attribute_value_history
            WHERE subject_kind = 'asset' AND subject_id = @a AND attribute_code = @c ORDER BY recorded_at, created_at, id
            """, ("a", asset), ("c", code)));

    public static Task<long> AttrCountAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_kind = 'asset' AND subject_id = @a", ("a", asset));

    // ------------------------------------------------------------------------------------------- audit

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    /// <summary>Audit rows of <paramref name="action"/> whose entity is <paramref name="id"/> or whose payload names it.</summary>
    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    /// <summary>"actor_kind source old new reason actor" of the rows of <paramref name="action"/> (about <paramref name="about"/> when given), one string.</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid? about = null) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(actor_kind, '') || ' ' || coalesce(source, '') || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '')
                   || ' ' || coalesce(reason, '') || ' ' || coalesce(actor_id::text, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event
            WHERE action = @a AND (@e::uuid IS NULL OR entity_id = @e::uuid OR new_value::text LIKE '%' || @t || '%')
            """, ("a", action), ("e", (object?)about ?? DBNull.Value), ("t", about?.ToString() ?? "-")));

    /// <summary>Refusal rows of the organization with <paramref name="actorKinds"/> (any of them) in the actor_kind column, about the asset.</summary>
    public static Task<long> RefusalsAsync(TestDatabase fx, Guid org, Guid asset, params string[] actorKinds) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = ANY(@k)
            AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')
            """, ("a", ProtectedRefused), ("k", actorKinds), ("e", asset), ("t", asset.ToString()));

    // ------------------------------------------------------------------------------------------- the 404 parity check

    public static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => Run5.Inv.NotFoundBodyAsync(res, what);

    public static async Task<string> UnknownAssetGetAsync(ApiClient c) => await NotFoundAsync(await c.GetAsync($"{Assets}/{Guid.CreateVersion7()}"), "unknown asset");

    // ------------------------------------------------------------------------------------------- machine clients (Q10)

    /// <summary>An API key (service account) with <paramref name="scopes"/>; a client that sends it (and an operation id) on the mutable host.</summary>
    public static async Task<HttpClient> KeyClientAsync(TestDatabase fx, W w, params string[] scopes)
    {
        var account = await R6.ServiceAccountAsync(w.Dana, w.X.AdminAId, "QA fleet gateway " + Hex(4), scopes);
        // QA fix after green run 4: the key expiry is checked against the scenario clock (ck_api_key_expiry): the site date of R9Clk.Now plus 30 days
        var key = (string)(await R6.KeyAsync(w.Dana, account, SiteDateMath.ToSiteLocalDate(Now, Chicago).AddDays(30), scopes))["key"]!;
        var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        return http;
    }

    public static Task<HttpResponseMessage> KeySendAsync(HttpClient http, HttpMethod method, string path, object body) =>
        http.SendAsync(new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) });

    /// <summary>The service actor kinds the audit may record for an API key (Q10).</summary>
    public static readonly string[] KeyKinds = ["service_account", "api_key"];

    // ------------------------------------------------------------------------------------------- config lists

    /// <summary>The value id of <paramref name="valueCode"/> in the organization's list with code <paramref name="listCode"/> (pack lists, M006 code column).</summary>
    public static async Task<Guid> PackListValueAsync(TestDatabase fx, Guid org, string listCode, string valueCode)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.id::text FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.code = @l AND v.code = @v
            """, ("l", listCode), ("v", valueCode)));
        Assert.True(ids.Count == 1, $"the organization's list {listCode} has value {valueCode} (switch-on provisioned the pack list), found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The value id of the label <paramref name="label"/> in the pack list <paramref name="listCode"/> (case-insensitive).</summary>
    public static async Task<Guid> PackListLabelAsync(TestDatabase fx, Guid org, string listCode, string label)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.id::text FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.code = @l AND lower(v.label) = lower(@b)
            """, ("l", listCode), ("b", label)));
        Assert.True(ids.Count == 1, $"the organization's list {listCode} has the value \"{label}\", found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    // ------------------------------------------------------------------------------------------- couplings (Q6)

    // QA fix after green run 1: the coupling start route RequiresOperationId (X-Client-Operation-Id, a new id per call)
    public static Task<HttpResponseMessage> CoupleAsync(ApiClient c, Guid asset, Guid partner, string startedOn, string? endedOn, Guid? kind) =>
        R9Calc.OpPostAsync(c, $"{Assets}/{asset}/couplings", new Dictionary<string, object?>
        {
            ["partnerAssetId"] = partner, ["startedOn"] = startedOn, ["endedOn"] = endedOn, ["couplingKindValueId"] = kind, ["note"] = "QA coupling (Run 13 R1)",
        }, Guid.CreateVersion7().ToString());

    public static async Task<Guid> CoupledAsync(ApiClient c, Guid asset, Guid partner, string startedOn, string? endedOn, Guid? kind) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CoupleAsync(c, asset, partner, startedOn, endedOn, kind), "start coupling"));

    public static Task<HttpResponseMessage> CouplingsOnAsync(ApiClient c, Guid asset, string on) => c.GetAsync($"{Assets}/{asset}/couplings?on={on}");

    /// <summary>The partner tags of the as-of read with their changeoverDay flag ("TAG|true").</summary>
    public static async Task<(string AsOf, List<string> Units)> UnitsOnAsync(ApiClient c, Guid asset, string on)
    {
        var view = await R9Calc.OkAsync(await CouplingsOnAsync(c, asset, on), $"couplings on {on}");
        // QA fix after green run 1: the as-of read answers the units of that date in "units" (items keep every coupling, as built)
        var units = R9Calc.Items(view["units"] ?? view).Select(u => $"{R9Calc.S(u, "partnerTag") ?? R9Calc.S(u, "tag")}|{(R9Calc.S(u, "changeoverDay") ?? "false").ToLowerInvariant()}").Order().ToList();
        return (R9Calc.S(view, "asOf") ?? string.Empty, units);
    }

    // ------------------------------------------------------------------------------------------- disposal (Q7)

    public static Dictionary<string, object?> DisposeBody(string? date, Guid? reason, int rowVersion, string? method = "Sold at auction") => new()
    {
        ["disposalDate"] = date, ["disposalMethod"] = method, ["disposalValue"] = null, ["reasonValueId"] = reason, ["reasonText"] = null, ["rowVersion"] = rowVersion,
    };

    public static async Task<HttpResponseMessage> DisposeAsync(ApiClient c, ApiClient reader, Guid asset, string? date, Guid? reason, string? method = "Sold at auction") =>
        await c.PostAsync($"{Assets}/{asset}/dispose", DisposeBody(date, reason, await R4Assets.RowVersionAsync(reader, asset), method));

    /// <summary>QA fix after green run 1: a real site-local (America/Chicago) date: dispose dates are checked against the database clock's business date.</summary>
    public static string RealDay(int offsetDays = 0) => R5.Iso(ServerToday().AddDays(offsetDays));

    public static Task<Guid> ReasonAsync(TestDatabase fx, W w, string code) => PackListValueAsync(fx, w.Org, DisposalReasons, code);

    public static string DecisionsPath(Guid asset) => $"{Assets}/{asset}/disposal-decisions";

    public static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid asset, string kind, Guid blocker, string? reason, string decision = "closed_with_reason") =>
        R9Calc.OpPostAsync(c, DecisionsPath(asset), new Dictionary<string, object?> { ["blockerKind"] = kind, ["blockerId"] = blocker, ["decision"] = decision, ["reason"] = reason });

    /// <summary>The blockers of a 409 disposal_blocked answer (Q7).</summary>
    public static async Task<JsonObject[]> BlockersAsync(HttpResponseMessage res, string what)
    {
        var text = await R9Calc.RefusedAsync(res, 409, DisposalBlocked, null, what);
        var blockers = (JsonNode.Parse(text) as JsonObject)?["blockers"] as JsonArray;
        Assert.True(blockers is not null, $"{what}: the answer lists the blockers: {text}");
        return [.. blockers!.OfType<JsonObject>()];
    }

    public static Task<long> DecisionRowsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_disposal_decision WHERE asset_id = @a", ("a", asset));

    // ------------------------------------------------------------------------------------------- holds and status episodes

    /// <summary>A hold reason without a clearance rule (restore clears it at once): the "DVIR defect awaiting certification" stand-in.</summary>
    public static Task<Guid> DefectReasonAsync(TestDatabase fx, W w) => R5.ListValueAsync(fx, w.X, "Hold reason", "qa13_dvir_defect", "DVIR defect awaiting certification");

    public static async Task<Guid> HoldOnAsync(TestDatabase fx, W w, Guid asset, Guid? reason = null) =>
        await R5.HoldAsync(w.Dana, R5.HoldBody("asset", asset, reason ?? await DefectReasonAsync(fx, w), "Brake chamber leak reported on the DVIR"));

    /// <summary>Restores a hold whose reason has no clearance rule: it is cleared at once (the hold no longer blocks).</summary>
    public static async Task LiftAsync(ApiClient c, Guid hold) => await R9Calc.OkAsync(await R5.RestoreAsync(c, hold), "the hold is lifted");

    public static async Task OutOfServiceAsync(TestDatabase fx, W w, Guid asset) =>
        await R9Calc.OkAsync(await R5.StatusAsync(w.Dana, asset, new Dictionary<string, object?>
        {
            ["status"] = "out_of_service", ["reasonValueId"] = await fx.ListValueAsync(w.Org, "Out-of-service reason", "breakdown"), ["reasonText"] = "Roadside out-of-service order",
        }), "set out of service");

    // ------------------------------------------------------------------------------------------- the regulated clock of a vehicle (Q9)

    /// <summary>An open regulated clock instance whose subject is the vehicle (set-up SQL moves the subject); its id.</summary>
    public static async Task<Guid> RegulatedClockAsync(TestDatabase fx, W w, Guid asset)
    {
        var template = R9Calc.Id(await TemplateAsync(w.Dana, Version(90), regulated: true));
        var wo = await OrderAsync(fx, w.X, w.North, "Periodic report owed on the vehicle");
        var view = await StartOkAsync(w.Dana, wo, template, Now.AddHours(-1));
        var clock = R9Calc.G(view, "id") ?? R9Calc.G(view, "clockId") ?? throw new InvalidOperationException("the clock start answer carries the clock id: " + view.ToJsonString());
        // QA fix after green run 1: ck_work_order_clock_subject (M085) needs exactly one subject; an asset clock has no work order and carries its site
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_clock SET subject_kind = 'asset', subject_id = @a, work_order_id = NULL, site_id = @s WHERE id = @c",
            ("a", asset), ("s", w.North), ("c", clock));
        return clock;
    }

    // QA fix after green run 4: a deadline clock keeps state not_started; its end is deadline_status closed with closed_reason_text and stopped_at
    public static Task<string> ClockStateAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(deadline_status, '') FROM app.work_order_clock WHERE id = @c", ("c", clock)));

    /// <summary>"closed_reason_text|stopped_at set" of a clock instance.</summary>
    public static Task<string> ClockCloseAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(closed_reason_text, '') || '|' || (stopped_at IS NOT NULL)::text FROM app.work_order_clock WHERE id = @c", ("c", clock)));

    // ------------------------------------------------------------------------------------------- the test pack (Q8)

    public sealed record TestPack(string Code, Guid PackId)
    {
        public string Rt => Code + "_vehicle_note";
    }

    /// <summary>The fields of the Q8 test layout (index 0 to 6); <paramref name="extra"/> appended (a layout version 2 adds a note field).</summary>
    public static JsonArray LayoutFields(bool withNote = false)
    {
        var a = new JsonArray
        {
            new JsonObject { ["code"] = "summary", ["label"] = "Summary", ["kind"] = "text", ["required"] = false, ["max_length"] = 200 },
            new JsonObject { ["code"] = "occurred_at", ["label"] = "Occurred at", ["kind"] = "datetime" },
            new JsonObject { ["code"] = "asset_tag", ["label"] = "Unit tag", ["kind"] = "text", ["prefill_from"] = "asset.tag" },
            new JsonObject { ["code"] = "serial_number", ["label"] = "Serial number", ["kind"] = "text", ["prefill_from"] = "asset.serial_number" },
            new JsonObject { ["code"] = "company_number", ["label"] = "Company number", ["kind"] = "text", ["prefill_from"] = "attribute:" + CompanyNumber },
            new JsonObject { ["code"] = "owner_name", ["label"] = "Owner", ["kind"] = "text", ["prefill_from"] = "attribute:" + OwnerName },
            new JsonObject { ["code"] = "odometer", ["label"] = "Odometer", ["kind"] = "decimal", ["scale"] = 0, ["meter_code"] = "odometer" },
        };
        if (withNote) a.Add(new JsonObject { ["code"] = "note", ["label"] = "Note", ["kind"] = "text", ["max_length"] = 200 });
        return a;
    }

    /// <summary>The Q8 test pack file (new shape, structure only) for <paramref name="code"/>, content <paramref name="version"/>, effective <paramref name="from"/>.</summary>
    public static string TestPackJson(string code, string version, string from, int layoutVersion = 1, JsonArray? fields = null)
    {
        var rt = code + "_vehicle_note";
        var root = new JsonObject
        {
            ["pack"] = new JsonObject { ["code"] = code, ["name"] = "QA fleet test layout " + code, ["version"] = "1.0.0" },
            ["content"] = new JsonObject
            {
                ["version"] = version, ["citation"] = "none stated", ["effectiveFrom"] = from, ["releasedOn"] = from, ["summary"] = "QA test layout: snapshot and meter fields",
                ["signature_meanings"] = new JsonArray { new JsonObject { ["code"] = "reported", ["label"] = "Reported" } },
                ["record_types"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["code"] = rt, ["name"] = "Vehicle note (QA " + code + ")", ["module"] = "records", ["table"] = "app.pack_record", ["event"] = "closed", ["purge"] = false,
                        ["regulated"] = true, ["pack_code"] = code, ["signature_level"] = "simple",
                        ["status_list"] = new JsonArray
                        {
                            new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false }, new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true },
                        },
                        ["retention"] = "none stated",
                    },
                },
                ["record_layouts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["record_type_code"] = rt, ["layout_version"] = layoutVersion, ["citation"] = "none stated", ["fields"] = fields ?? LayoutFields(layoutVersion > 1),
                        ["statuses"] = new JsonArray
                        {
                            new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false, ["requires_verb"] = null },
                            new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true, ["requires_verb"] = null },
                        },
                        ["lock_on_signing"] = true,
                    },
                },
                ["signature_slot_rules"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["record_type"] = rt, ["slot_no"] = 1, ["label"] = "Reported by", ["meaning"] = "reported", ["signer_role"] = "completer", ["required"] = true,
                        ["signer_mode"] = "single", ["excluded_sets"] = new JsonArray(),
                    },
                },
            },
        };
        return root.ToJsonString();
    }

    /// <summary>The Q8 test pack loaded (content 1.0.1, effective 15 January of Y) and switched on at Depot North.</summary>
    public static async Task<TestPack> TestPackAsync(TestDatabase fx, W w)
    {
        var code = NewCode();
        await LoadedTextAsync(code, TestPackJson(code, "1.0.1", D(1, 15)));
        var packId = await R12Pack.PackIdAsync(fx, code);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, "Vehicle notes at Depot North (QA)"), "test pack on at Depot North");
        return new TestPack(code, packId);
    }

    public static Dictionary<string, object?> NoteFields(DateTimeOffset? occurredAt, string? odometer = null, string summary = "Pre-trip note (QA)")
    {
        var f = new Dictionary<string, object?> { ["summary"] = summary };
        if (occurredAt is { } t) f["occurred_at"] = Iso(t);
        if (odometer is not null) f["odometer"] = odometer;
        return f;
    }

    public static Task<HttpResponseMessage> NoteAsync(ApiClient c, TestPack p, Guid site, Guid asset, string title, Dictionary<string, object?> fields) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(p.Rt, site, title, fields, asset));

    public static async Task<JsonObject> NoteOkAsync(ApiClient c, TestPack p, Guid site, Guid asset, string title, Dictionary<string, object?> fields) =>
        await R12Rec.CreatedAsync(await NoteAsync(c, p, site, asset, title, fields), $"create record {title}");

    /// <summary>The stored field values of a pack record (database truth: app.pack_record.fields).</summary>
    public static async Task<JsonObject> StoredFieldsAsync(TestDatabase fx, Guid org, Guid record)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(fields::text, '{}') FROM app.pack_record WHERE id = @r", ("r", record)));
        return (JsonNode.Parse(text) as JsonObject) ?? [];
    }

    public static string? Str(JsonObject o, string key) => R9Calc.S(o, key);

    public static Task<long> RecordsTitledAsync(TestDatabase fx, Guid org, string title) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record WHERE title = @t", ("t", title));

    // ------------------------------------------------------------------------------------------- tag history and meters

    /// <summary>Set-up (never asserted): the vehicle's tag changed to <paramref name="newTag"/> through the API, then the history boundary moved to <paramref name="from"/>.</summary>
    public static async Task RetagAsync(TestDatabase fx, W w, Guid asset, string oldTag, string newTag, DateTimeOffset from)
    {
        await R9Calc.OkAsync(await w.Dana.PostAsync($"{Assets}/{asset}/tag",
            new { tag = newTag, reason = "Unit renumbered by the fleet manager", rowVersion = await R4Assets.RowVersionAsync(w.Dana, asset) }), $"retag {oldTag} to {newTag}");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_tag_history SET valid_to = @t WHERE asset_id = @a AND tag = @o", ("t", from), ("a", asset), ("o", oldTag));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_tag_history SET valid_from = @t WHERE asset_id = @a AND tag = @n", ("t", from), ("a", asset), ("n", newTag));
    }

    /// <summary>Set-up: the first tag row of the vehicle starts on 1 January of Y (so a record of the scenario year reads it).</summary>
    public static Task<int> TagFromYearStartAsync(TestDatabase fx, Guid asset, string tag) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_tag_history SET valid_from = @t WHERE asset_id = @a AND tag = @g", ("t", At(1, 1, 0)), ("a", asset), ("g", tag));

    /// <summary>"id|name|code|plausible_min|plausible_max|current_epoch_no" of the asset's meters with a code (M211).</summary>
    public static Task<List<string>> CodedMetersAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, name, coalesce(code, ''), coalesce(plausible_min::numeric(20,0)::text, ''), coalesce(plausible_max::numeric(20,0)::text, ''), current_epoch_no::text
            FROM app.meter WHERE asset_id = @a AND code IS NOT NULL ORDER BY code
            """, ("a", asset)));

    public static async Task<Guid> OdometerAsync(TestDatabase fx, Guid org, Guid asset)
    {
        var rows = (await CodedMetersAsync(fx, org, asset)).Where(r => r.Split('|')[2] == "odometer").ToList();
        Assert.True(rows.Count == 1, $"the vehicle has exactly one odometer meter (code odometer), found {rows.Count}");
        return Guid.Parse(rows[0].Split('|')[0]);
    }

    public static Task<HttpResponseMessage> ReadingAsync(ApiClient c, Guid meter, decimal value, DateTimeOffset at) =>
        c.PostAsync($"{V1}/meters/{meter}/readings", R5Meters.Reading(value, at));

    /// <summary>The current (counted) value of the meter as its detail answers it.</summary>
    public static async Task<decimal?> CurrentAsync(ApiClient c, Guid meter)
    {
        var d = await R9Calc.OkAsync(await c.GetAsync($"{V1}/meters/{meter}"), "GET meter");
        return R5Meters.Num(d["meter"]?["current"]?["value"]);
    }

    // ------------------------------------------------------------------------------------------- role templates (Q11)

    public static Task<HttpResponseMessage> InstantiateAsync(ApiClient c, string template, Guid user, Guid site, string? reason = "Fleet clerk at North") =>
        R12Rec.InstantiateAsync(c, template, user, site, reason);

    public static Task<JsonObject[]> TemplatesAtAsync(ApiClient c, Guid site) => R9Calc.ListAsync(c, $"{RoleTemplates}?siteId={site}");

    // ------------------------------------------------------------------------------------------- checklist templates

    /// <summary>The organization's checklist template materialized from the Fleet template <paramref name="code"/> (pack_item_code, M127).</summary>
    public static async Task<Guid> ChecklistAsync(TestDatabase fx, Guid org, string code)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.checklist_template WHERE pack_item_code = @c", ("c", code)));
        Assert.True(ids.Count == 1, $"the switch-on materialized checklist template {code} once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>"label|step_type" of the steps of the template's version <paramref name="versionNo"/> (default: the current version), in order.</summary>
    public static Task<List<string>> StepsAsync(TestDatabase fx, Guid org, Guid template, int? versionNo = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT s.label, s.step_type FROM app.checklist_template_step s JOIN app.checklist_template_version v ON v.id = s.version_id
            JOIN app.checklist_template t ON t.id = v.template_id
            WHERE t.id = @t AND s.removed_at IS NULL AND ((@n::int IS NULL AND v.id = t.current_version_id) OR v.version_no = @n::int) ORDER BY s.sequence
            """, ("t", template), ("n", (object?)versionNo ?? DBNull.Value)));

    /// <summary>"Start an inspection" (QA seam): an inspection PM of <paramref name="template"/> on the asset created and activated; the first refusal or the activation answer.</summary>
    public static async Task<HttpResponseMessage> StartInspectionAsync(TestDatabase fx, W w, ApiClient c, Guid template, Guid asset)
    {
        var e = new R12Eq.Eq(w.X, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
        var input = await R12Eq.PmInputAsync(fx, e, "Fleet periodic inspection", "inspection_periodic", template, [asset], Date(3, 1), "months", 12);
        var created = await R12Eq.CreatePmAsync(c, input);
        if (!created.IsSuccessStatusCode) return created;
        var pm = R9Calc.Id(await R9Calc.OkAsync(created, "create the inspection PM"));
        return await Wrenchwell.Tests.Integration.Run4.R2Pm.ActivateAsync(c, pm);
    }

    public static Task<long> InspectionInstancesAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.inspection_instance WHERE to_jsonb(inspection_instance)::text LIKE '%' || @a || '%'", ("a", asset.ToString()));

    // ------------------------------------------------------------------------------------------- loader job rows

    public static Task<long> JobsAsync(TestDatabase fx, string kind, string code) => R12Pack.JobsAsync(fx, kind, code);

    public static async Task<JsonObject?> ContentRowAsync(ApiClient c, string code, string version)
    {
        // QA fix after green run 1: GET /packs/content answers packs {code, ..., versions:[{version, contentStatus, unverifiedReason}]}: pack code, then the version
        var packs = await R9Calc.ListAsync(c, R12Pack.PacksApi + "/content");
        var pack = packs.FirstOrDefault(p => R9Calc.S(p, "code") == code);
        return (pack?["versions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(v => R9Calc.S(v, "version") == version);
    }
}
