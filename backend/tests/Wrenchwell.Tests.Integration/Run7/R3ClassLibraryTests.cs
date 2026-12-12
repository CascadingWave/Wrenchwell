using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-2 starter asset class library (read-only shipped data, opt-in add through AssetClassService.CreateAsync, never
/// overwrites), red first. Seams: GET /asset-classes/library answers {version, groups:[{name, entries:[{code, name, description,
/// namingConvention, state}]}]} with state available | present | retired (compared without case); POST /asset-classes/library/add {codes}
/// answers {added:[{code, classId}], skipped:[{code, reason}]} with reason present | retired | unknown_code; one
/// catalog.assetclass.library_added per add; each created class audits asset_class.created with source class_library and the entry code.
/// The shipped library is assumed to hold entries named Pump, Motor and Conveyor (spec 3.4 groups "rotating equipment" and "material
/// handling"; the entry list is an orchestrator default). The UI route is /assets/classes (Gate 3); the API group stays /asset-classes.
/// </summary>
public sealed class R3ClassLibraryTests(TestDatabase fx)
{
    private const string Added = "catalog.assetclass.library_added";

    private static IEnumerable<JsonObject> Entries(JsonObject library) => Objects(library["groups"]).Where(e => S(e, "code") is not null && S(e, "name") is not null);

    private static JsonObject Entry(JsonObject library, string name) =>
        Entries(library).FirstOrDefault(e => string.Equals(S(e, "name"), name, StringComparison.OrdinalIgnoreCase))
        ?? throw new Xunit.Sdk.XunitException($"the library holds an entry named {name}: {library.ToJsonString()[..Math.Min(400, library.ToJsonString().Length)]}");

    private static async Task<JsonObject> LibraryAsync(ApiClient c) => await OkAsync(await c.GetAsync(Library), "GET the class library");

    private static Task<HttpResponseMessage> AddAsync(ApiClient c, string[] codes, string? op = null) => OpPostAsync(c, $"{Library}/add", new { codes }, op);

    private static string[] Codes(JsonNode? list) => [.. Objects(list).Select(x => S(x, "code") ?? string.Empty)];

    private Task<string> ClassRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.asset_class t WHERE id = @i", ("i", id)));

    [Fact] // ONB-R7-2-AC1 (red): active Pump, retired Motor: the library shows Pump present, Motor retired, Conveyor available; adding the three adds only Conveyor (library naming convention, asset_class.created with source class_library and the code), Pump and Motor are byte-for-byte unchanged, one library_added event
    public async Task ONB_R7_2_AC1_GivenPresentAndRetired_WhenAddingThree_ThenOnlyAvailableAdded()
    {
        var (o, admin) = await OrgAsync(fx, "r3cl-ac1");
        var org = o.Org.OrgId;
        var pump = await fx.ClassAsync(org, "Pump");
        var motor = await fx.ClassAsync(org, "Motor", status: "retired");
        var pumpBefore = await ClassRowAsync(org, pump);
        var motorBefore = await ClassRowAsync(org, motor);

        var lib = await LibraryAsync(admin);
        var (ePump, eMotor, eConv) = (Entry(lib, "Pump"), Entry(lib, "Motor"), Entry(lib, "Conveyor"));
        Assert.Equal("present", S(ePump, "state")?.ToLowerInvariant());
        Assert.Equal("retired", S(eMotor, "state")?.ToLowerInvariant());
        Assert.Equal("available", S(eConv, "state")?.ToLowerInvariant());

        var seq = await SeqAsync(fx, org);
        var result = await OkAsync(await AddAsync(admin, [S(ePump, "code")!, S(eMotor, "code")!, S(eConv, "code")!]), "add three");

        Assert.Equal(new[] { S(eConv, "code")! }, Codes(result["added"]));
        var skipped = Objects(result["skipped"]).ToDictionary(x => S(x, "code")!, x => S(x, "reason"));
        Assert.Equal("present", skipped[S(ePump, "code")!]);
        Assert.Equal("retired", skipped[S(eMotor, "code")!]);
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class WHERE name_normalized = 'conveyor'"));
        var naming = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT naming_convention FROM app.asset_class WHERE name_normalized = 'conveyor'"));
        Assert.Equal(S(eConv, "namingConvention"), naming);
        var created = await PayloadsSinceAsync(fx, org, "asset_class.created", seq);
        var one = Assert.Single(created);
        Assert.Contains("class_library", one, StringComparison.Ordinal);
        Assert.Contains(S(eConv, "code")!, one, StringComparison.Ordinal);
        Assert.Equal(pumpBefore, await ClassRowAsync(org, pump));
        Assert.Equal(motorBefore, await ClassRowAsync(org, motor));
        Assert.Equal(1L, await AuditSinceAsync(fx, org, Added, seq));
    }

    [Fact] // ONB-R7-2-AC2 (red): a fresh organization has no class from the library; opening the library writes nothing (no class, field, rate or audit row)
    public async Task ONB_R7_2_AC2_GivenFreshOrganization_WhenLibraryOpened_ThenNothingAppears()
    {
        var (o, admin) = await OrgAsync(fx, "r3cl-ac2");
        var org = o.Org.OrgId;
        var classes = await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class");
        var seq = await SeqAsync(fx, org);

        var lib = await LibraryAsync(admin);

        Assert.NotEmpty(Entries(lib));
        Assert.All(Entries(lib), e => Assert.Equal("available", S(e, "state")?.ToLowerInvariant()));
        Assert.Equal(0L, classes);
        Assert.Equal(classes, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class"));
        Assert.Equal(seq, await SeqAsync(fx, org));
    }

    [Fact] // ONB-R7-2-AC3 (red): asset_classes.view reads the library but add is 403 with nothing created; asset_classes.create adds; a person with neither verb gets 403 on both
    public async Task ONB_R7_2_AC3_GivenVerbs_WhenListAndAdd_ThenViewReadsCreateAdds()
    {
        var (o, admin) = await OrgAsync(fx, "r3cl-ac3");
        var org = o.Org.OrgId;
        var viewer = await PersonAsync(fx, o, admin, "r3clview", [], "asset_classes.view");
        var creator = await PersonAsync(fx, o, admin, "r3clmake", [], "asset_classes.view", "asset_classes.create");
        var neither = await PersonAsync(fx, o, admin, "r3clnone", [], "assets.view");
        var conveyor = S(Entry(await LibraryAsync(viewer.Client), "Conveyor"), "code")!;

        await StatusAsync(await AddAsync(viewer.Client, [conveyor]), HttpStatusCode.Forbidden, "viewer adds");
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class WHERE name_normalized = 'conveyor'"));
        await StatusAsync(await neither.Client.GetAsync(Library), HttpStatusCode.Forbidden, "neither verb lists");
        await StatusAsync(await AddAsync(neither.Client, [conveyor]), HttpStatusCode.Forbidden, "neither verb adds");
        await OkAsync(await AddAsync(creator.Client, [conveyor]), "creator adds");
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class WHERE name_normalized = 'conveyor'"));
    }

    [Fact] // ONB-R7-2-AC4 (red): 0 codes is 422 library_nothing_selected, 61 codes is 422 library_too_many, an unknown code is skipped as unknown_code while the others are added, and a replay with the same X-Client-Operation-Id returns the first result with one audit event
    public async Task ONB_R7_2_AC4_GivenBadInputAndReplay_WhenPosted_ThenRefusedSkippedAndIdempotent()
    {
        var (o, admin) = await OrgAsync(fx, "r3cl-ac4");
        var org = o.Org.OrgId;
        var seq0 = await SeqAsync(fx, org);
        await RefusedAsync(await AddAsync(admin, []), 422, "library_nothing_selected", "0 codes");
        await RefusedAsync(await AddAsync(admin, [.. Enumerable.Range(1, 61).Select(i => "QA-" + i)]), 422, "library_too_many", "61 codes");
        Assert.Equal(0L, await AuditSinceAsync(fx, org, Added, seq0));

        var conveyor = S(Entry(await LibraryAsync(admin), "Conveyor"), "code")!;
        var op = Guid.NewGuid().ToString();
        var seq = await SeqAsync(fx, org);
        var first = await OkAsync(await AddAsync(admin, [conveyor, "QA-NO-SUCH-CODE"], op), "add with an unknown code");
        Assert.Equal(new[] { conveyor }, Codes(first["added"]));
        Assert.Equal("unknown_code", S(Objects(first["skipped"]).Single(x => S(x, "code") == "QA-NO-SUCH-CODE"), "reason"));

        var replay = await AddAsync(admin, [conveyor, "QA-NO-SUCH-CODE"], op);
        var again = await OkAsync(replay, "replay");
        Assert.Equal(first["added"]?.ToJsonString(), again["added"]?.ToJsonString());
        Assert.Equal(1L, await AuditSinceAsync(fx, org, Added, seq));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class WHERE name_normalized = 'conveyor'"));
    }

    [Fact] // ONB-R7-2-AC5 (red): a class added from the library is ordinary: it retires through the normal route, the library then marks it Retired, a second add skips it as retired and nothing is revived or overwritten
    public async Task ONB_R7_2_AC5_GivenAddedClass_WhenRetired_ThenLibraryRetiredAndNeverRevived()
    {
        var (o, admin) = await OrgAsync(fx, "r3cl-ac5");
        var org = o.Org.OrgId;
        var conveyor = S(Entry(await LibraryAsync(admin), "Conveyor"), "code")!;
        var added = await OkAsync(await AddAsync(admin, [conveyor]), "add");
        var id = Guid.Parse(S(Objects(added["added"]).Single(), "classId")!);
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"{ApiV1}/asset-classes/{id}"));
        await R2.OkJsonAsync(await admin.PostAsync($"{ApiV1}/asset-classes/{id}/retire", new { reason = "Merged into Belt conveyor (QA R3)", rowVersion = (int)detail["rowVersion"]! }));

        Assert.Equal("retired", S(Entry(await LibraryAsync(admin), "Conveyor"), "state")?.ToLowerInvariant());
        var before = await ClassRowAsync(org, id);
        var again = await OkAsync(await AddAsync(admin, [conveyor]), "add again");
        Assert.Empty(Codes(again["added"]));
        Assert.Equal("retired", S(Objects(again["skipped"]).Single(), "reason"));
        Assert.Equal(before, await ClassRowAsync(org, id));
    }

    [Fact] // ONB-R7-2-AC6 (red): A added Conveyor, B did not: B's library shows Conveyor available, B sees no A event, and A's class id answers 404 for B
    public async Task ONB_R7_2_AC6_GivenOrganizationAAdded_WhenBReads_ThenAvailableAnd404()
    {
        var (a, adminA) = await OrgAsync(fx, "r3cl-ac6-a");
        var (b, adminB) = await OrgAsync(fx, "r3cl-ac6-b");
        var conveyor = S(Entry(await LibraryAsync(adminA), "Conveyor"), "code")!;
        var seqB = await SeqAsync(fx, b.Org.OrgId);
        var added = await OkAsync(await AddAsync(adminA, [conveyor]), "A adds");
        var id = Guid.Parse(S(Objects(added["added"]).Single(), "classId")!);

        Assert.Equal("available", S(Entry(await LibraryAsync(adminB), "Conveyor"), "state")?.ToLowerInvariant());
        Assert.Equal(0L, await AuditSinceAsync(fx, b.Org.OrgId, Added, seqB));
        await StatusAsync(await adminB.GetAsync($"{ApiV1}/asset-classes/{id}"), HttpStatusCode.NotFound, "B reads A's class");
        _ = a;
    }

    [Fact] // NC1_ (negative control for AC6): A reads its own added class (200), so B's 404 is isolation
    public async Task NC1_ONB_R7_2_AC6_GivenOwnOrganization_WhenReadingAddedClass_Then200()
    {
        var (_, adminA) = await OrgAsync(fx, "r3cl-nc1");
        var conveyor = S(Entry(await LibraryAsync(adminA), "Conveyor"), "code")!;
        var id = Guid.Parse(S(Objects((await OkAsync(await AddAsync(adminA, [conveyor]), "A adds"))["added"]).Single(), "classId")!);
        await StatusAsync(await adminA.GetAsync($"{ApiV1}/asset-classes/{id}"), HttpStatusCode.OK, "A reads its class");
    }
}
