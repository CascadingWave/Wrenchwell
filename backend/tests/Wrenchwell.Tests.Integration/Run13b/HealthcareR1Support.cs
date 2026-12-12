using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1 QA helpers (Pack B2 Healthcare facilities, round R1: HCF-06 to HCF-18; Functional Spec Healthcare R1 section 5; Addendum HR1 to
/// HR30, RC1 to RC14; build contract of the round), written red first before the round exists: every new route is JSON over HTTP, every new
/// column or table is SQL text, so the classes compile against the code of d1c00d90. Synthetic data only. Reuses R9Clk (ONE mutable clock),
/// R9Calc (refusal matching), R12Pack (loader, switch, notices), R12Rec (non-person actors through the services), R2Pack and R4P (people,
/// pack records, flags), R3Sig (slot signing), R5 (scenario year), F13 (loader text, checklist rows, audit text). QA seams (each lives here
/// once; the Developer builds to them or raises them at Gate 4):
/// H1. Time: scenario year Y = R5.Y (the real Chicago year plus one); the entries' "2026-mm-dd" is Dy(mm, dd), never a literal year and never the
///     weekday of the run date. Plant 1 = x.South, Plant 2 = x.Main (both America/Chicago). Dana = administrator A, Ines Okafor = administrator
///     B (the entries' administrator), Lena Hart = x.OutOfSite (administrator of Plant 2 only).
/// H2. Shipped content: backend/src/Wrenchwell.Packs.Content/healthcare/healthcare.pack.json, pack and content version 1.0.0, loaded through
///     IPackContentLoader.LoadFolderAsync, switched on per site with every notice of the file confirmed. Tests needing another content version
///     load a HEALTHCARE-SHAPED COPY under a fresh pack code "qa13b" + 8 hex in which every platform-unique code is renamed (text "healthcare",
///     "hcf_" and "hcf." replaced by the copy code), never a second version of the shared pack.
/// H3. Pack records: the generic routes POST /pack-records {recordTypeCode, siteId, assetId?, locationNodeId?, title, fields} (X-Client-
///     Operation-Id). Field values travel as JSON strings (ids as strings, dates yyyy-MM-dd, datetimes ISO with Z); the list field battery_lamps
///     travels as a JSON array of asset id strings; the location of hcf_emergency_supply is sent both as locationNodeId and as field location.
///     The late-entry reason field of hcf_outside_party_test is late_reason. Slot 1 "Accepted by" signs through POST /pack-records/{id}/signatures.
/// H4. Reports: GET /reports/{code}/rows?siteId=&amp;asOf=yyyy-MM-dd answers {items[...]} with the contract's columns (camelCase).
/// H5. The life-safety flag is set through POST /assets/{id}/flags {code, note}; the asset create is the existing POST /assets body.
/// </summary>
public static class HR1
{
    public const string V1 = "/api/v1";
    public const string Assets = V1 + "/assets";
    public const string PacksApi = V1 + "/packs";
    public const string Reports = V1 + "/reports";
    public const string PackRecords = V1 + "/pack-records";

    // pack content (contract)
    public const string Pack = "healthcare";
    // Developer alignment (R2, disclosed, the Run 14 F1374 precedent): the file is cumulative, one version per round from 1.0.0 (RC2, F1502);
    // the shipped version is read from the file rather than pinned
    public static string ContentVersion => (string?)Root()["content"]?["version"] ?? "1.0.0";
    public const string NoticeCode = "healthcare_applicability";
    public const string Flag = "healthcare.life_safety";
    public const string StarterLabel = "starter, review by your life-safety officer";

    public const string ParentClass = "hcf_life_safety_equipment";
    public const string ParentName = "Life-safety equipment";

    public static readonly (string Code, string Name)[] Children =
    [
        ("hcf_emergency_power_source", "Emergency power source"), ("hcf_emergency_lighting", "Emergency lighting"), ("hcf_battery_lamp", "Battery lamp"),
        ("hcf_emergency_gas_supply", "Emergency gas supply"), ("hcf_emergency_water_supply", "Emergency water supply"), ("hcf_sprinkler_system", "Sprinkler system"),
    ];

    public const string PowerClass = "hcf_emergency_power_source";
    public const string LightingClass = "hcf_emergency_lighting";
    public const string LampClass = "hcf_battery_lamp";
    public const string GasClass = "hcf_emergency_gas_supply";
    public const string WaterClass = "hcf_emergency_water_supply";
    public const string SprinklerClass = "hcf_sprinkler_system";

    /// <summary>The empty inspection template code of a child class (hcf_&lt;class code without hcf_&gt;_test).</summary>
    public static string TemplateOf(string classCode) => "hcf_" + classCode["hcf_".Length..] + "_test";

    // record types (contract)
    public const string Edition = "hcf_code_edition";
    public const string Waiver = "hcf_waiver";
    public const string Supply = "hcf_emergency_supply";
    public const string Outside = "hcf_outside_party_test";
    public const string WaiverClock = "hcf.waiver_review";
    public const string WaiverTask = "hcf.waiver_review";

    // reports (contract)
    public const string EditionsReport = "hcf_code_editions";
    public const string WaiversReport = "hcf_waivers";
    public const string SupplyReport = "hcf_emergency_supply";
    public const string UnflaggedReport = "hcf_life_safety_unflagged";

    // events
    public const string RecordCreated = "records.packrecord.created";
    public const string RecordClosed = "records.packrecord.closed";
    public const string AddendumAdded = "records.packaddendum.added";
    public const string SignatureSigned = "records.signature.signed";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string KeptExisting = "assets.packclass.kept_existing";
    public const string ClassCreated = "asset_class.created";
    public const string FlagSet = "asset.pack_flag_set";
    public const string FlagCleared = "asset.pack_flag_cleared";
    public const string FlagRefused = "assets.packflag.refused";
    public const string Adopted = "config.pack_content.adopted";

    // codes
    public const string PackNotActive = "pack_not_active";
    public const string PersonOnly = "regulated_action_person_only";
    public const string RecordExists = "record_exists";
    public const string ChangedInPlace = "pack_content_changed_in_place";

    public static readonly string[] ClaimWords = ["compliant", "complies", "compliance status", "passed survey"];

    // ------------------------------------------------------------------------------------------- time (H1)

    public static DateTimeOffset At(int month, int day, int hour, int minute = 0, int yearOffset = 0) => R5.ChiY(month, day, hour, minute, yearOffset);

    public static string Dy(int month, int day, int yearOffset = 0) => R5.DY(month, day, yearOffset);

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- shipped content (H2)

    public static string Folder => Path.Combine(Path.GetDirectoryName(R12Pack.ShippedFolder)!, Pack);

    public static string File_ => Path.Combine(Folder, Pack + ".pack.json");

    public static string Text()
    {
        Assert.True(File.Exists(File_), $"HCF-07: the shipped healthcare content file exists: {File_}");
        return File.ReadAllText(File_);
    }

    public static JsonObject Root() => (JsonNode.Parse(Text()) as JsonObject)!;

    public static JsonObject Content(JsonObject root) => (root["content"] as JsonObject)!;

    public static JsonObject[] Items(JsonObject root, string key) => Content(root)[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the shipped healthcare file carries {key} item {code}");
        return hit!;
    }

    public static async Task<Guid> LoadShippedAsync(TestDatabase fx)
    {
        _ = Root();
        var report = await R12Pack.Loader().LoadFolderAsync(Folder);
        Assert.True(report.Files.Count >= 1, "the healthcare folder holds a pack file");
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped healthcare content loads: " + R12Pack.Show(f)));
        return await R12Pack.PackIdAsync(fx, Pack);
    }

    public static object[] Confirmations(JsonObject root) =>
        [.. Items(root, "notices").Select(n => R12Pack.Confirmation((string)n["code"]!, (int)n["version"]!))];

    public static string NewCode() => "qa13b" + Hex(8);

    /// <summary>H2: the shipped text with every platform-unique code renamed to <paramref name="code"/>, at content and pack <paramref name="version"/>, then <paramref name="change"/>.</summary>
    public static JsonObject CopyRoot(string code, string version, Action<JsonObject>? change = null, string? effectiveFrom = null)
    {
        var text = Text().Replace("hcf_", code + "_", StringComparison.Ordinal).Replace("hcf.", code + ".", StringComparison.Ordinal)
            .Replace("\"healthcare\"", "\"" + code + "\"", StringComparison.Ordinal).Replace("healthcare.", code + ".", StringComparison.Ordinal)
            .Replace("healthcare_", code + "_", StringComparison.Ordinal);
        // Developer alignment (R2, disclosed): the permission area, its verbs and the code-registered report sources are release names, not
        // platform-unique pack codes: they keep their spelling in the copy (a copy cannot register new areas or sources)
        text = text.Replace("\"area\": \"" + code + "\"", "\"area\": \"healthcare\"", StringComparison.Ordinal)
            .Replace("\"verb\": \"" + code + ".", "\"verb\": \"healthcare.", StringComparison.Ordinal)
            .Replace("\"source\": \"pack_" + code + "_", "\"source\": \"pack_hcf_", StringComparison.Ordinal);
        var root = (JsonNode.Parse(text) as JsonObject)!;
        root["pack"]!["code"] = code;
        root["pack"]!["name"] = "QA healthcare-shaped copy " + code;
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

    public static Task<PackFileOutcome> LoadCopyAsync(string code, string version, Action<JsonObject>? change = null, string? effectiveFrom = null) =>
        F13.LoadTextAsync(code, CopyRoot(code, version, change, effectiveFrom).ToJsonString());

    // ------------------------------------------------------------------------------------------- the world (H1)

    public sealed record W(R9Calc.Ctx X, Guid PackId, string Code)
    {
        public Guid Org => X.Org;

        public Guid Plant1 => X.South;

        public Guid Plant2 => X.Main;

        public ApiClient Dana => X.AdminA;

        public Guid DanaId => X.AdminAId;

        public ApiClient Ines => X.AdminB;

        public Guid InesId => X.O.Admin2Id;

        public ApiClient Lena => X.OutOfSite;
    }

    /// <summary>A fresh organization at <paramref name="at"/> with the shipped pack loaded and (unless <paramref name="packOn"/> is false) on at Plant 1.</summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool alsoPlant2 = false, bool packOn = true)
    {
        var x = await CtxAsync(fx, "r13b-" + key, at ?? At(3, 2, 9));
        var packId = await LoadShippedAsync(fx);
        var w = new W(x, packId, Pack);
        if (!packOn) return w;
        await SwitchOnAsync(w, w.Plant1, Root());
        if (alsoPlant2) await SwitchOnAsync(w, w.Plant2, Root());
        return w;
    }

    /// <summary>A fresh organization with a healthcare-shaped copy (content <paramref name="version"/>) loaded and on at Plant 1 (H2).</summary>
    public static async Task<W> CopyWorldAsync(TestDatabase fx, string key, string version = "1.0.0", DateTimeOffset? at = null, Action<JsonObject>? change = null)
    {
        var code = NewCode();
        var o = await LoadCopyAsync(code, version, change);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"the healthcare-shaped copy {code} loads: {R12Pack.Show(o)}");
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r13bc-" + key, at ?? At(3, 2, 9));
        var w = new W(x, packId, code);
        await SwitchOnAsync(w, w.Plant1, CopyRoot(code, version, change));
        return w;
    }

    public static async Task SwitchOnAsync(W w, Guid site, JsonObject root, string reason = "Hospital wing live") =>
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "on", site, reason, Confirmations(root)), "the healthcare pack on at the site");

    /// <summary>A Bravo world with the shipped pack on at its Plant 1 (cross-organization caller); Now is kept.</summary>
    public static async Task<W> BravoWorldAsync(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await WorldAsync(fx, "b" + key, keep);
        Now = keep;
        return b;
    }

    // ------------------------------------------------------------------------------------------- people

    public static readonly string[] RecorderVerbs = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view", "reports.view"];

    public static Task<R2Pack.Person> PersonAsync(TestDatabase fx, W w, string who, params string[] verbs) =>
        R4P.PersonAsync(fx, w.X, who, [w.Plant1], verbs.Length == 0 ? RecorderVerbs : verbs);

    public static Task<R2Pack.Person> AdminPersonAsync(TestDatabase fx, W w, string who, Guid? site = null) =>
        R4P.BaselineAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, who, site ?? w.Plant1);

    public static Task<R2Pack.Person> TomasAsync(TestDatabase fx, W w) =>
        R4P.BaselineAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician, "Tomas", w.Plant1);

    // ------------------------------------------------------------------------------------------- classes and assets (H5)

    /// <summary>The organization's class provisioned from <paramref name="itemCode"/> (pack_item_code; the copy's renamed code on a copy world).</summary>
    public static async Task<Guid> ClassAsync(TestDatabase fx, W w, string itemCode)
    {
        var code = w.Code == Pack ? itemCode : itemCode.Replace("hcf_", w.Code + "_", StringComparison.Ordinal);
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_class WHERE pack_item_code = @c", ("c", code)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the class {code} once for the organization, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static Task<Guid> RoomAsync(TestDatabase fx, W w, string name, Guid? site = null) => fx.LocationAsync(w.Org, site ?? w.Plant1, name + " " + Hex(4));

    public static object AssetBody(Guid cls, Guid location, string name, bool quick = false) =>
        R4Assets.NewAsset(cls, location, name, name.Replace(' ', '-').ToUpperInvariant() + "-" + Hex(4).ToUpperInvariant(), ack: F13.AckAll, quick: quick);

    public static Task<HttpResponseMessage> CreateAssetAsync(ApiClient c, object body, string? op = null) => R9Calc.OpPostAsync(c, Assets, body, op);

    /// <summary>An asset named <paramref name="name"/> in the pack class <paramref name="itemCode"/> at a fresh Plant 1 room, created by <paramref name="c"/> (default Dana).</summary>
    public static async Task<Guid> AssetAsync(TestDatabase fx, W w, string itemCode, string name, ApiClient? c = null, bool quick = false, Guid? site = null)
    {
        var cls = await ClassAsync(fx, w, itemCode);
        var loc = await RoomAsync(fx, w, "Room", site);
        return R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(c ?? w.Dana, AssetBody(cls, loc, name, quick)), $"create asset {name}"));
    }

    public static Task<HttpResponseMessage> FlagAsync(ApiClient c, Guid asset, string? op = null, string note = "Confirmed life-safety equipment by the life-safety officer") =>
        R9Calc.OpPostAsync(c, $"{Assets}/{asset}/flags", new { code = Flag, note }, op);

    public static Task<HttpResponseMessage> ClearFlagAsync(ApiClient c, Guid asset) => R9Calc.OpPostAsync(c, $"{Assets}/{asset}/flags/{Flag}/clear", new { note = "Not life-safety equipment after review" });

    public static Task<long> LiveFlagsAsync(TestDatabase fx, W w, Guid asset) => R4P.LiveAssetFlagsAsync(fx, w.Org, asset, w.Code == Pack ? Flag : Flag.Replace("healthcare.", w.Code + ".", StringComparison.Ordinal));

    /// <summary>The open missing_field data-quality items of the asset whose detail names the life-safety flag.</summary>
    public static Task<long> FlagItemsAsync(TestDatabase fx, W w, Guid asset) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @a AND status <> 'resolved' AND detail::text LIKE '%' || @f || '%'",
            ("a", asset), ("f", w.Code == Pack ? Flag : w.Code + ".life_safety"));

    // ------------------------------------------------------------------------------------------- documents and pack records (H3)

    public static async Task<Guid> DocumentAsync(TestDatabase fx, W w, string title)
    {
        var holder = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Document holder " + Hex(4), "DH" + Hex(4).ToUpperInvariant());
        var doc = await R5Records.AddDocumentAsync(w.Dana, holder, await fx.CategoryAsync(w.Org), title, title + " rev 1");
        return Guid.Parse((string)doc["id"]!);
    }

    public static Dictionary<string, object?> Body(string type, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null, Guid? location = null) =>
        R2Pack.RecordBody(type, site, title, fields, asset, location);

    public static Task<HttpResponseMessage> CreateRecordAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R2Pack.CreateAsync(c, body, op);

    public static async Task<Guid> RecordAsync(ApiClient c, Dictionary<string, object?> body, string what, string? op = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(c, body, op), what));

    public static Dictionary<string, object?> EditionFields(Guid site, string code, string year, Guid? document, string? from, string? amendments = null) => new()
    {
        ["code"] = code, ["edition_year"] = year, ["interim_amendments"] = amendments, ["document"] = document?.ToString(), ["effective_from"] = from,
        ["note"] = null,
    };

    public static Dictionary<string, object?> WaiverFields(Guid site, Guid? document, string reviewDate) => new()
    {
        ["kind"] = "cms_waiver", ["provision_affected"] = "Corridor door hardware, east wing", ["granted_by"] = "CMS regional office",
        ["granted_on"] = Dy(3, 1), ["period_start"] = Dy(3, 1), ["period_end"] = Dy(3, 1, 1), ["scope_kind"] = "portion", ["scope_text"] = "East wing level 2",
        ["document"] = document?.ToString(), ["review_date"] = reviewDate,
    };

    public static Dictionary<string, object?> SupplyFields(Guid location, string? supply, Guid? source = null, Guid[]? lamps = null) => new()
    {
        ["supply"] = supply, ["source_asset"] = source?.ToString(),
        // Developer alignment (F1529, disclosed): the layout field kinds have no asset list, so the marking names ONE battery lamp (battery_lamp)
        ["battery_lamp"] = lamps is null || lamps.Length == 0 ? null : lamps[0].ToString(), ["note"] = null,
    };

    public static Dictionary<string, object?> OutsideFields(Guid asset, string? result, Guid? report, DateTimeOffset performedAt, string? lateReason = null) => new()
    {
        ["asset"] = asset.ToString(), ["company"] = "Northline Power", ["person"] = "R. Dube", ["performed_at"] = Iso(performedAt), ["result"] = result,
        ["report"] = report?.ToString(), ["note"] = null, ["late_reason"] = lateReason,
    };

    public static string RecordType(W w, string type) => w.Code == Pack ? type : type.Replace("hcf_", w.Code + "_", StringComparison.Ordinal);

    public static Task<JsonObject> GetRecordAsync(ApiClient c, Guid id) => R2Pack.GetAsync(c, id);

    public static Task<long> RecordsOfTypeAsync(TestDatabase fx, W w, string type) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c", ("c", RecordType(w, type)));

    public static Task<long> AuditAsync(TestDatabase fx, W w, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, w.Org, action, entity);

    public static Task<long> WaiverClocksAsync(TestDatabase fx, W w) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id WHERE t.code = @c",
            ("c", w.Code == Pack ? WaiverClock : WaiverClock.Replace("hcf.", w.Code + ".", StringComparison.Ordinal)));

    public static Task<long> LinksAsync(TestDatabase fx, W w, Guid record, string kindLike) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind LIKE @k AND ended_at IS NULL", ("r", record), ("k", kindLike));

    // ------------------------------------------------------------------------------------------- reports (H4)

    public static string ReportPath(string code, Guid? site, string? asOf = null) =>
        $"{Reports}/{code}/rows?" + (site is { } s ? $"siteId={s}&" : string.Empty) + (asOf is null ? string.Empty : $"asOf={asOf}&") + "pageSize=500";

    public static async Task<(JsonObject Body, JsonObject[] Rows)> ReportAsync(ApiClient c, string code, Guid? site, string? asOf = null)
    {
        var body = await R9Calc.OkAsync(await c.GetAsync(ReportPath(code, site, asOf)), $"report {code} at {site} as of {asOf}");
        return (body, R9Calc.Items(body["items"]));
    }

    public static string? S(JsonNode? o, string key) => R9Calc.S(o, key);

    public static JsonObject? RowWith(JsonObject[] rows, string key, string value) => rows.FirstOrDefault(r => S(r, key) == value);

    // ------------------------------------------------------------------------------------------- misc

    public static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => Run5.Inv.NotFoundBodyAsync(res, what);

    /// <summary>The answer of <paramref name="other"/> is the 404 body of <paramref name="unknown"/> (traceId removed).</summary>
    public static async Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> other, string what) =>
        Assert.Equal(await NotFoundAsync(await unknown(), what + " (unknown id)"), await NotFoundAsync(await other(), what));

    public static void NoClaim(string text, string what)
    {
        foreach (var word in ClaimWords) Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{what}: no \"{word}\" in: {text}");
    }

    public static HttpStatusCode Status(HttpResponseMessage res) => res.StatusCode;
}
