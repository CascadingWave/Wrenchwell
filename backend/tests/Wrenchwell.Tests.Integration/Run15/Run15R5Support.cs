using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R5 QA helpers (Pack D Food F2: FDA-01 to FDA-11; Functional Spec PackD R5; rc_R5; Addendum PD22, PD24, PD25, PD32, RC4), written
/// red first: every new route is JSON over HTTP, every new column SQL text, every new service found by name, so the project compiles before the
/// round exists. Synthetic data only; fixed calendar dates only (2027). The Developer's G3.2/G3.3 forks win over the R5 spec where they differ
/// (SA23-SA26, SA30, SA31, F1601, F1607, F1609, F1610, F1612, F1613, F1615, F1617, F1625). Reuses R9Clk (ONE mutable clock), R9Calc (refusal
/// matching), R12Pack/F13 (loader, switch, notices), R14 (adopt preview and adopt), R4P (flags, machine keys, non-person actors), R6Q (assets,
/// orders, parts, part checks), Inv (Run 5 inventory), R4aQa (steps, closeout), R2Pack (pack records). QA contracts (each lives here once; the
/// Developer honours them or raises them at Gate 4):
/// E1. World (fixed dates): Prairie Foods = organization Alpha built by R9Clk.CtxAsync at 2027-03-02 09:00 America/Chicago; Plant 1 = x.South,
///     Plant 2 = x.Main. Priya Nair = administrator A (all sites), Dana Ortiz = administrator B (all sites; the executing person), Ravi Menon =
///     x.OutOfSite (administrator of Plant 2 only), the technician without inventory.override = x.SouthTech (Plant 1). Nadia Cole = administrator
///     A of a second organization Bravo with the shipped Food pack on at its own Plant 1. Amara Okafor = the food safety role holder: a role
///     NAMED food_safety (the notifier's second rule, D9; never a role template instance QA builds) holding assets.view, assigned at Plant 1.
/// E2. Content (F1607): ONE file backend/src/Wrenchwell.Packs.Content/food/food.pack.json, pack code food, versions READ FROM THE FILE (1.0.0 at R5),
///     loaded through IPackContentLoader.LoadFolderAsync and switched on per site with every notice of the file confirmed. A test needing another
///     content version loads a FOOD-SHAPED COPY under a fresh code "qa15f" + 8 hex: every "food." / "food_" code prefix and the pack code "food"
///     renamed, the part attribute food_grade, the permission area food (F1609) and its verbs and the pack_food_* report sources (F1612) kept.
/// E3. Flags (spec 4.2, FDA-05, FDA-06): POST /assets/{id}/flags {code, note} and POST /assets/{id}/flags/{code}/clear {note?}. reason_required
///     true (content key of the three food flags): a note of 3 to 500 characters on set AND clear, else 422 flag_reason_required; a second value of
///     the group 409 flag_family_conflict naming the live flag; the pack off at the site 422; another organization or an invisible site the
///     unknown-id 404 body. A non-person is refused 403 with the BUILT code protected_attribute_person_only (the entries' regulated_action_person_only
///     is accepted too: either code passes) and one assets.packflag.refused row. The clear audit row asset.pack_flag_cleared carries the note.
///     Display: a read-only list packFlags [{code, label}] (live flags only) on GET /scan/resolve?code={tag} and on the work order asset line
///     (GET /work-orders/{id}); found anywhere in the answer by its key.
/// E4. Notices: the shipped notification types food_flag_changed_open_work, food_step_skipped, food_part_warning, food_broken_part (audience role
///     food_safety, else the site Administrators); counted as app.notification rows of the type per recipient. Open work order = an order moved
///     to In progress (approve, start) here, so the open-status reading (spec O2) never decides a case. Audit: food.flag.change_noticed,
///     workorders.checklist.skip_noticed, inventory.partcheck.noticed, food.brokenpart.recorded (one per effect).
/// E5. Reports (F1612): GET /reports/{code}/rows?siteId=&amp;pageSize=500 {items}; codes food.unclassified_assets, food.part_warnings,
///     food.part_approvals; a row is matched by the asset tag (asset number) or the part text it carries; a warnings row of a free-text line
///     carries kind (or evaluation) "not_evaluated" / "not evaluated" and never a food-grade verdict. A site the caller cannot see is the 404 body.
/// E6. food_grade (F1617 over spec 4.5): PUT /parts/{id} with a CHANGED foodGrade answers 422 food_grade_protected, stores nothing and writes one
///     inventory.part.foodgrade_refused row naming the part (the same value or an omitted key is no change and passes); POST
///     /api/v1/parts/{id}/food-grade {value true|false|null, reason, rowVersion} (X-Client-Operation-Id) is the only change path: person only (a
///     machine key 403, one inventory.part.foodgrade_refused row), reason 3 to 500 (else 422), a stale rowVersion 409, one
///     inventory.part.foodgrade_changed row with old and new value, actor kind and reason; POST /parts with foodGrade still sets the initial value.
///     The service seam for the non-person theory is PartService.SetFoodGradeAsync(Guid partId, {value, reason, rowVersion}).
/// E7. Broken part (spec 4.7): POST /api/v1/food/broken-parts {siteId, assetId, part, kind broken|missing, workOrderId?, note?, occurredAt?,
///     clientRecordKey?} (X-Client-Operation-Id) answers 201 (a replay 200) {id, recordTypeCode food_broken_part, ..., offers:[{kind
///     corrective_action_draft, requires_confirm|requiresConfirm true, available}]}; GET /food/broken-parts and /food/broken-parts/{id}; the record
///     is a pack record (GET /pack-records/{id} reads it). An asset with no live food flag answers 422; the pack off 404. The service seam for the
///     non-person theory is FoodBrokenPartService.RecordAsync({...}).
/// E8. Checklists (spec 3.3, 3.5, 4.3; F1625): the switch-on provisions the two shells (found by pack_item_code food.hygiene_design_review and
///     food.lubricant_and_removed_parts); a work order created on an asset with a live contact flag (food.food_contact_surface or
///     food.food_area_no_contact) gets the lubricant template once; the hygiene review is attached by the licensee (checklistTemplateIds on the
///     create body here). A pick_list step is answered result "done" with choiceValue = the value of the choice whose label is the shipped text.
/// E9. Part checks (spec 3.7, 4.6): the switch-on provisions ONE app.part_flag_check row with pack_code food and pack_item_code
///     food.non_food_grade_on_contact (target food.food_contact_surface, on issue) and notice_type_code food_part_warning; the asset-target
///     warning text for an unknown grade is <see cref="AssetUnknownText"/>.
/// </summary>
public static class R15e
{
    public const string V1 = "/api/v1";
    public const string AssetsApi = V1 + "/assets";
    public const string Parts = V1 + "/parts";
    public const string Reports = V1 + "/reports";
    public const string BrokenParts = V1 + "/food/broken-parts";
    public const string WorkOrders = V1 + "/work-orders";
    public const string Problem404 = R2Pack.Problem404;

    // content (E2)
    public const string Pack = "food";
    public const string NoticeCode = "food_applicability";
    public const string StarterLabel = "starter, review by your food safety person";
    public const string FlagContact = "food.food_contact_surface";
    public const string FlagArea = "food.food_area_no_contact";
    public const string FlagNot = "food.not_food_area";
    public const string Group = "food_contact_class";
    public const string RoleTemplate = "food_safety";
    public const string HygieneTemplate = "food.hygiene_design_review";
    public const string LubeTemplate = "food.lubricant_and_removed_parts";
    public const string HygieneStep1 = "Can the equipment be cleaned and maintained?";
    public const string HygieneStep2 = "Can adjacent spaces be reached?";
    public const string HygieneStep3 = "Do materials and seams suit the use?";
    public const string HygieneStep4 = "Can a closed system be kept clean?";
    public const string LubeStep = "Lubricant, grease, fluid, adhesive or sealant used";
    public const string AccountedStep = "Tools, fasteners and removed parts accounted for";
    public const string NoneUsed = "None used";
    public const string UsedIssued = "Used: recorded as a part issued to this work order";
    public const string BrokenType = "food_broken_part";
    public const string PartCheckCode = "food.non_food_grade_on_contact";

    // notices (E4)
    public const string FlagChangedNotice = "food_flag_changed_open_work";
    public const string StepSkippedNotice = "food_step_skipped";
    public const string PartWarningNotice = "food_part_warning";
    public const string BrokenNotice = "food_broken_part";

    // reports (E5)
    public const string RepUnclassified = "food.unclassified_assets";
    public const string RepWarnings = "food.part_warnings";
    public const string RepApprovals = "food.part_approvals";

    // events
    public const string FlagSet = "asset.pack_flag_set";
    public const string FlagCleared = "asset.pack_flag_cleared";
    public const string FlagRefused = "assets.packflag.refused";
    public const string FlagNoticed = "food.flag.change_noticed";
    public const string SkipNoticed = "workorders.checklist.skip_noticed";
    public const string PartCheckNoticed = "inventory.partcheck.noticed";
    public const string PartCheckProvisioned = "inventory.partcheck.provisioned";
    public const string PartCheckWarned = "inventory.partcheck.warned";
    public const string PartCheckRetired = "inventory.partcheck.retired";
    public const string FoodGradeChanged = "inventory.part.foodgrade_changed";
    public const string FoodGradeRefused = "inventory.part.foodgrade_refused";
    public const string BrokenRecorded = "food.brokenpart.recorded";
    public const string BrokenRefused = "food.brokenpart.refused";
    public const string Adopted = "config.pack_content.adopted";
    public const string AdoptRefused = "config.pack_content.adopt_refused";
    public const string AttachedByFlag = "workorders.checklist.attached_by_flag";

    // codes
    public const string FlagReasonRequired = "flag_reason_required";
    public const string FamilyConflict = "flag_family_conflict";
    public const string FoodGradeProtected = "food_grade_protected";
    public const string ProtectedPersonOnly = "protected_attribute_person_only";
    public const string RegulatedPersonOnly = "regulated_action_person_only";
    public const string WarningReasonRequired = "warning_reason_required";
    public const string PreviewStale = "preview_stale";
    public const string AlreadyOnVersion = "already_on_version";
    public const string NotSuitable = "part_not_suitable_for_class";
    public const string CloseoutMissing = "closeout_missing";
    public const string AlternateNotApproved = "alternate_not_approved";
    public const string AssetUnknownText = "Food-grade is not recorded for this part and the asset is a food-contact surface";

    // ------------------------------------------------------------------------------------------- time (E1)

    public static DateTimeOffset At(int month, int day, int hour, int minute = 0) => R5.Chi(2027, month, day, hour, minute);

    public static string Day(int month, int day) => new DateOnly(2027, month, day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- shipped content (E2)

    public static string Folder => Path.Combine(Path.GetDirectoryName(R12Pack.ShippedFolder)!, Pack);

    public static string File_ => Path.Combine(Folder, Pack + ".pack.json");

    public static string Text()
    {
        Assert.True(File.Exists(File_), $"FDA-02 (spec 3.1, F1607): the shipped food content file exists: {File_}");
        return File.ReadAllText(File_);
    }

    public static JsonObject Root() => (JsonNode.Parse(Text()) as JsonObject)!;

    public static JsonObject Content(JsonObject root) => (root["content"] as JsonObject)!;

    public static JsonObject[] Items(JsonObject root, string key) => Content(root)[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the shipped food file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i[codeKey]))}");
        return hit!;
    }

    /// <summary>The shipped content version (read from the file, F1607; 1.0.0 at R5).</summary>
    public static string ContentVersion => (string?)Root()["content"]?["version"] ?? "1.0.0";

    public static object[] Confirmations(JsonObject root) =>
        [.. Items(root, "notices").Select(n => R12Pack.Confirmation((string)n["code"]!, (int?)n["version"] ?? 1))];

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<Guid> LoadShippedAsync(TestDatabase fx)
    {
        _ = Root();
        await Gate.WaitAsync();
        try
        {
            var report = await R12Pack.Loader().LoadFolderAsync(Folder);
            Assert.True(report.Files.Count >= 1, "the food folder holds a pack file");
            Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "FDA-02: the shipped food content loads: " + R12Pack.Show(f)));
        }
        finally
        {
            Gate.Release();
        }

        return await R12Pack.PackIdAsync(fx, Pack);
    }

    public static string NewCode() => "qa15f" + Hex(8);

    /// <summary>E2: the shipped text with every platform-unique code renamed to <paramref name="code"/>, at content and pack <paramref name="version"/>, then <paramref name="change"/>.</summary>
    public static JsonObject CopyRoot(string code, string version, Action<JsonObject>? change = null, string? effectiveFrom = null)
    {
        var text = Regex.Replace(Text(), @"\bfood([._])(?=[a-z])", code + "$1");
        text = text.Replace(code + "_grade", "food_grade", StringComparison.Ordinal).Replace("\"food\"", "\"" + code + "\"", StringComparison.Ordinal);
        // Run 15 R7 (disclosed amendment, F1697): the R7 record types fda_* are platform-unique codes too; a food-shaped copy renames them, so the
        // copy never re-registers (and is refused on) the shipped fda_* types
        text = Regex.Replace(text, @"\bfda_(?=[a-z])", code + "_fda_");
        var root = (JsonNode.Parse(text) as JsonObject)!;
        Keep(root, code);
        root["pack"]!["code"] = code;
        root["pack"]!["name"] = "QA food-shaped copy " + code;
        root["pack"]!["version"] = version;
        Content(root)["version"] = version;
        if (effectiveFrom is not null)
        {
            Content(root)["effectiveFrom"] = effectiveFrom;
            Content(root)["releasedOn"] = effectiveFrom;
        }

        change?.Invoke(root);
        return root;
    }

    /// <summary>The release names a copy cannot re-register keep their spelling: the permission area food and its verbs (F1609), the pack_food_* sources (F1612).</summary>
    private static void Keep(JsonNode? n, string code)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                {
                    if (key == "site_file" && o[key] is JsonObject siteFile)
                    {
                        o[key] = SiteFileKeys(siteFile, code);
                        continue;
                    }

                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        if (key == "area" && s == code) o[key] = Pack;
                        else if (key == "verb" && s.StartsWith(code + ".", StringComparison.Ordinal)) o[key] = Pack + s[code.Length..];
                        else if (key == "source" && s.StartsWith("pack_" + code + "_", StringComparison.Ordinal)) o[key] = "pack_food_" + s[("pack_" + code + "_").Length..];
                    }
                    else Keep(o[key], code);
                }

                break;
            case JsonArray a:
                foreach (var e in a) Keep(e, code);
                break;
        }
    }

    /// <summary>The closed list of site file section codes PD29 keeps in core (PackR6Rules.SiteFileSections; FDA-52).</summary>
    private static readonly string[] SiteFileFoodSections = ["food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews"];

    /// <summary>
    /// Run 15 R8 (disclosed amendment, F1707): the site_file section keys are core section codes (a closed list, PD29) a copy cannot rename, so they
    /// keep their spelling as F1697 kept other release names; the record type codes listed under them stay the copy's.
    /// </summary>
    private static JsonObject SiteFileKeys(JsonObject siteFile, string code)
    {
        var kept = new JsonObject();
        foreach (var (k, v) in siteFile.ToList())
        {
            siteFile.Remove(k);
            var original = k.StartsWith(code + "_", StringComparison.Ordinal) ? Pack + "_" + k[(code.Length + 1)..] : k;
            kept[SiteFileFoodSections.Contains(original, StringComparer.Ordinal) ? original : k] = v;
        }

        return kept;
    }

    public static Task<PackFileOutcome> LoadCopyAsync(string code, string version, Action<JsonObject>? change = null, string? effectiveFrom = null) =>
        F13.LoadTextAsync(code, CopyRoot(code, version, change, effectiveFrom).ToJsonString());

    /// <summary>The code of a shipped item in a world (the copy's renamed code on a copy world).</summary>
    public static string C(W w, string code) => w.Code == Pack ? code : Regex.Replace(code, @"\bfood([._])(?=[a-z])", w.Code + "$1");

    // ------------------------------------------------------------------------------------------- the world (E1)

    public sealed record W(R9Calc.Ctx X, Guid PackId, string Code)
    {
        public Guid Org => X.Org;

        public Guid Plant1 => X.South;

        public Guid Plant2 => X.Main;

        public ApiClient Priya => X.AdminA;

        public Guid PriyaId => X.AdminAId;

        public ApiClient Dana => X.AdminB;

        public Guid DanaId => X.O.Admin2Id;

        public ApiClient Ravi => X.OutOfSite;

        public ApiClient Tech => X.SouthTech;
    }

    /// <summary>A fresh Alpha at <paramref name="at"/> (default 2027-03-02 09:00) with the shipped food pack loaded and (unless <paramref name="packOn"/> is false) on at Plant 1.</summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool packOn = true, bool alsoPlant2 = false)
    {
        var x = await CtxAsync(fx, "r15e-" + key, at ?? At(3, 2, 9));
        var packId = await LoadShippedAsync(fx);
        var w = new W(x, packId, Pack);
        if (!packOn) return w;
        await SwitchOnAsync(w, w.Plant1, Root());
        if (alsoPlant2) await SwitchOnAsync(w, w.Plant2, Root());
        return w;
    }

    /// <summary>A fresh Alpha with a food-shaped copy (content <paramref name="version"/>) loaded and on at Plant 1 (E2).</summary>
    public static async Task<W> CopyWorldAsync(TestDatabase fx, string key, string version = "1.0.0", Action<JsonObject>? change = null)
    {
        var code = NewCode();
        var o = await LoadCopyAsync(code, version, change);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"the food-shaped copy {code} loads: {R12Pack.Show(o)}");
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r15ec-" + key, At(3, 2, 9));
        var w = new W(x, packId, code);
        await SwitchOnAsync(w, w.Plant1, CopyRoot(code, version, change));
        return w;
    }

    public static async Task SwitchOnAsync(W w, Guid? site, JsonObject root, string reason = "Plant 1 food lines in scope") =>
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "on", site, reason, Confirmations(root)), "the food pack on");

    /// <summary>Bravo (Nadia Cole = its administrator A) with the shipped pack on at its own Plant 1; <see cref="Now"/> is kept.</summary>
    public static async Task<W> BravoAsync(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await WorldAsync(fx, "b" + key, keep);
        Now = keep;
        return b;
    }

    // ------------------------------------------------------------------------------------------- people (E1)

    /// <summary>Amara Okafor: the holder of a role named food_safety (assets.view) at <paramref name="site"/> (default Plant 1).</summary>
    public static async Task<(Guid Id, ApiClient Client)> FoodSafetyAsync(TestDatabase fx, W w, string who = "Amara", Guid? site = null)
    {
        var res = await w.Priya.PostAsync(V1 + "/roles", new
        {
            name = RoleTemplate, description = "Food safety notice audience (QA, D9)", sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "assets.view" }, rowVersion = (int?)null,
        });
        var role = R9Calc.Id(await R9Calc.OkAsync(res, "create the food_safety role"));
        return await RoleUserAsync(fx, w.X, role, who, site ?? w.Plant1);
    }

    // ------------------------------------------------------------------------------------------- assets and flags (E3)

    public static Task<R6Q.AssetRef> AssetAsync(TestDatabase fx, W w, string name, string tag, Guid? site = null, Guid? cls = null) =>
        R6Q.AssetAsync(fx, w.X, site ?? w.Plant1, name, tag, cls);

    public static Task<HttpResponseMessage> SetFlagAsync(ApiClient c, Guid asset, string code, string? note = "Product path, per line walk", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/flags", new Dictionary<string, object?> { ["code"] = code, ["note"] = note }, op);

    public static Task<HttpResponseMessage> ClearFlagAsync(ApiClient c, Guid asset, string code, string? note = "Reclassified after the line walk", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/flags/{code}/clear", note is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { ["note"] = note }, op);

    public static async Task FlagOkAsync(ApiClient c, Guid asset, string code, string note = "Product path, per line walk") =>
        await R9Calc.OkAsync(await SetFlagAsync(c, asset, code, note), $"set {code}");

    public static Task<long> LiveAsync(TestDatabase fx, W w, Guid asset, string code) => R4P.LiveAssetFlagsAsync(fx, w.Org, asset, C(w, code));

    public static Task<long> AssignmentsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", asset));

    /// <summary>The first array under the key packFlags anywhere in <paramref name="n"/> (E3), or null.</summary>
    public static JsonArray? PackFlags(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                if (o["packFlags"] is JsonArray direct) return direct;
                foreach (var p in o)
                    if (PackFlags(p.Value) is { } hit) return hit;
                return null;
            case JsonArray a:
                foreach (var e in a)
                    if (PackFlags(e) is { } hit) return hit;
                return null;
            default:
                return null;
        }
    }

    /// <summary>A 403 person-only refusal (either the built protected_attribute_person_only or the entries' regulated_action_person_only, E3).</summary>
    public static async Task<string> PersonOnlyAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{what}: expected 403, got {(int)res.StatusCode}: {text}");
        Assert.True(text.Contains(ProtectedPersonOnly, StringComparison.Ordinal) || text.Contains(RegulatedPersonOnly, StringComparison.Ordinal), $"{what}: a person-only code: {text}");
        return text;
    }

    // ------------------------------------------------------------------------------------------- work orders and checklists (E8)

    public static Task<Guid> OrderAsync(TestDatabase fx, W w, R6Q.AssetRef asset, ApiClient? c = null, string type = "corrective", string title = "Corrective work (R15 R5 QA)") =>
        R6Q.OrderOnAsync(fx, w.X, [asset], c ?? w.Priya, type: type, title: title);

    /// <summary>An order on <paramref name="asset"/> moved to In progress (an open work order, E4).</summary>
    public static async Task<Guid> OpenOrderAsync(TestDatabase fx, W w, R6Q.AssetRef asset)
    {
        var wo = await OrderAsync(fx, w, asset);
        await R6Q.StartAsync(w.Priya, wo);
        return wo;
    }

    /// <summary>An order on <paramref name="asset"/> with <paramref name="templates"/> attached by the licensee (checklistTemplateIds), moved to In progress.</summary>
    public static async Task<Guid> OrderWithAsync(TestDatabase fx, W w, R6Q.AssetRef asset, params Guid[] templates)
    {
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [asset], title: "Install review (R15 R5 QA)"), templates);
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, WorkOrders, body), "create the order with the review attached"));
        await R6Q.StartAsync(w.Priya, wo);
        return wo;
    }

    public static async Task<Guid> TemplateIdAsync(TestDatabase fx, W w, string itemCode)
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.checklist_template WHERE pack_item_code = @c", ("c", C(w, itemCode))));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the checklist template {C(w, itemCode)} once, found {ids.Count} (spec 3.5, 4.3)");
        return Guid.Parse(ids[0]);
    }

    public static Task<long> TemplatesAsync(TestDatabase fx, W w, string itemCode) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.checklist_template WHERE pack_item_code = @c", ("c", C(w, itemCode)));

    public static Task<long> StepsLabelledAsync(TestDatabase fx, W w, Guid wo, string label) => R6Q.StepsLabelledAsync(fx, w.Org, wo, label);

    /// <summary>The choice value of the pick_list step <paramref name="step"/> whose label is <paramref name="label"/>.</summary>
    public static string ChoiceValue(JsonObject step, string label)
    {
        var choices = (step["choices"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var hit = choices.FirstOrDefault(c => (string?)c["label"] == label);
        Assert.True(hit is not null, $"the step {(string?)step["label"]} offers the choice \"{label}\": {step.ToJsonString()}");
        return R9Calc.S(hit, "value") ?? label;
    }

    public static Task<HttpResponseMessage> SkipAsync(ApiClient c, Guid wo, Guid step, string? reason, string? op = null) =>
        R4aQa.RecordAsync(c, wo, step, "skipped", skipReason: reason, op: op);

    public static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid wo) => R4aQa.CompleteAsync(c, wo);

    // ------------------------------------------------------------------------------------------- notices and audit (E4)

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    public static Task<long> NoticesOfTypeAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t", ("t", type));

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R2Pack.AuditTextAsync(fx, org, action, entity);

    /// <summary>"actor_kind|site_id|new_value|reason" of each row of <paramref name="action"/> (on <paramref name="entity"/> when given), in order.</summary>
    public static Task<List<string>> AuditRowsAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT actor_kind || '|' || coalesce(site_id::text, '') || '|' || coalesce(new_value::text, '') || '|' || coalesce(reason, '') FROM audit.audit_event
            WHERE action = @a AND (@e::uuid IS NULL OR entity_id = @e::uuid) ORDER BY seq
            """, ("a", action), ("e", entity)));

    // ------------------------------------------------------------------------------------------- reports (E5)

    public static string ReportPath(string code, Guid? site) => $"{Reports}/{code}/rows?" + (site is { } s ? $"siteId={s}&" : string.Empty) + "pageSize=500";

    public static async Task<(JsonObject Body, JsonObject[] Rows)> ReportAsync(ApiClient c, string code, Guid? site)
    {
        var body = await R9Calc.OkAsync(await c.GetAsync(ReportPath(code, site)), $"report {code} at {site}");
        return (body, R9Calc.Items(body["items"]));
    }

    public static int RowsNaming(JsonObject[] rows, string text) => rows.Count(r => r.ToJsonString().Contains(text, StringComparison.Ordinal));

    // ------------------------------------------------------------------------------------------- parts (E6, E9)

    public sealed record Store(Inv.Ctx I, Guid Room, Guid Bin);

    public static async Task<Store> StoreAsync(TestDatabase fx, W w)
    {
        var inv = await R6Q.InvAsync(w.X);
        var (room, bin) = await Inv.StoreroomAsync(fx, inv, w.Plant1);
        return new Store(inv, room, bin);
    }

    /// <summary>A part (food grade <paramref name="foodGrade"/>, set at create, F1617) with 10 units received into the store; its id.</summary>
    public static async Task<Guid> StockedPartAsync(W w, Store s, string description, bool? foodGrade)
    {
        var part = await R6Q.PartAsync(w.Priya, s.I.Lb, description, foodGrade);
        await Inv.ReceiveOkAsync(w.Priya, part, s.Bin, 10m, s.I.Lb, 4.5m);
        return part;
    }

    public static Task<HttpResponseMessage> FoodGradeAsync(ApiClient c, Guid part, bool? value, string? reason, int? rowVersion, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Parts}/{part}/food-grade", new Dictionary<string, object?> { ["value"] = value, ["reason"] = reason, ["rowVersion"] = rowVersion }, op);

    public static async Task<int> PartRvAsync(ApiClient c, Guid part) => (int)(await Inv.GetPartAsync(c, part))["rowVersion"]!;

    public static Task<bool?> StoredFoodGradeAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool?>(c, "SELECT food_grade FROM app.part WHERE id = @p", ("p", part)));

    public static Task<long> PackChecksAsync(TestDatabase fx, W w, bool activeOnly = false) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_flag_check WHERE pack_item_code = @c" + (activeOnly ? " AND retired_at IS NULL" : string.Empty), ("c", C(w, PartCheckCode)));

    public static async Task<Guid> PackCheckIdAsync(TestDatabase fx, W w)
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.part_flag_check WHERE pack_item_code = @c", ("c", C(w, PartCheckCode))));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the part check {C(w, PartCheckCode)} once (spec 3.7, M301), found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static async Task<(Guid Wo, Guid Line)> IssueLineAsync(TestDatabase fx, W w, Store s, R6Q.AssetRef asset, Guid part, decimal qty = 2m)
    {
        var wo = await OpenOrderAsync(fx, w, asset);
        return (wo, await Inv.CatalogueLineAsync(w.Priya, wo, part, qty, s.Room));
    }

    public static Task<HttpResponseMessage> IssueAsync(ApiClient c, Guid wo, Guid line, Guid bin, decimal quantity, string? reason, string? op = null) =>
        R6Q.IssueAsync(c, wo, line, bin, quantity, reason, op);

    // ------------------------------------------------------------------------------------------- broken parts (E7)

    public static Dictionary<string, object?> BrokenBody(Guid site, Guid asset, string part = "Impeller bolt M8", string kind = "missing", Guid? workOrder = null, string? key = null,
        string? note = null) => new()
    {
        ["siteId"] = site, ["assetId"] = asset, ["part"] = part, ["kind"] = kind, ["workOrderId"] = workOrder, ["note"] = note, ["occurredAt"] = null, ["clientRecordKey"] = key,
    };

    public static Task<HttpResponseMessage> BrokenAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, BrokenParts, body, op);

    public static Task<long> BrokenRecordsAsync(TestDatabase fx, W w) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c", ("c", C(w, BrokenType)));

    // ------------------------------------------------------------------------------------------- misc

    public static async Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> other, string what) =>
        Assert.Equal(await Inv.NotFoundBodyAsync(await unknown(), what + " (unknown id)"), await Inv.NotFoundBodyAsync(await other(), what));

    public static bool Is2xx(HttpResponseMessage r) => (int)r.StatusCode is >= 200 and < 300;

    public static async Task<string> BodyAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();
}
