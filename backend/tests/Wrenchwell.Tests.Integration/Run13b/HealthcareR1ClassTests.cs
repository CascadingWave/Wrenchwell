using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1, HCF-11 (life-safety classes: the parent group, six children with parent_class_id, the flag asked for through a missing_field
/// data-quality item, the shadowed class kept and reported by assets.packclass.kept_existing), HCF-13 (gas and water classes with one empty
/// starter inspection template each, nothing scheduled) and HCF-17 (the protected flag and class: every non-person path refused with one
/// assets.packflag.refused or assets.protectedfield.refused row; a person sets and clears, audited). Cross-organization negatives live in
/// HealthcareR1IsolationTests. HCF-17-AC3 (a PM import or AI changing a regulated life-safety PM) is pinned by the existing Run 7
/// PmProtectedAttributesTests and the HCF-15 proposal test of HealthcareR1PmTests.
/// </summary>
public sealed class HealthcareR1ClassTests(TestDatabase fx)
{
    private Task<List<string>> PackClassesAsync(W w) =>
        fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT c.pack_item_code || '|' || c.name || '|' || coalesce(p.pack_item_code, '') || '|' || coalesce(c.pack_config::text, '')
            FROM app.asset_class c LEFT JOIN app.asset_class p ON p.org_id = c.org_id AND p.id = c.parent_class_id
            WHERE c.pack_item_code LIKE 'hcf_%' ORDER BY c.pack_item_code
            """));

    // ============================================================================ HCF-11

    [Fact] // HCF-11-AC1: switch-on provisions one parent "Life-safety equipment" (no pack_config) and six children with parent_class_id set, each audited asset_class.created with the starter label; no fire alarm or generator class; a second switch-on makes no duplicate
    public async Task HCF11_AC1_GivenSwitchOn_WhenProvisioned_ThenGroupAndSixChildrenOnce()
    {
        var w = await WorldAsync(fx, "11a1");
        // QA alignment (R3, disclosed): content 1.0.2 adds the door class hcf_door (outside the life-safety group, HCF-30) and additive keys on every
        // child's pack_config (retire_guards, return_with_overdue: HCF-50, R3 contract K9); this test reads only the group (the parent and its
        // children) and checks the R1 keys (record_noun, required_fields, protected_fields, expected_flags, shutdown_prompt), never the whole text
        static List<string> Group(List<string> all) =>
            [.. all.Where(r => r.StartsWith(ParentClass + "|", StringComparison.Ordinal) || r.Split('|', 4)[2] == ParentClass)];
        var rows = Group(await PackClassesAsync(w));
        Assert.True(rows.Count == 7, "one parent and six children: " + string.Join(" || ", rows));
        var parent = Assert.Single(rows, r => r.StartsWith(ParentClass + "|", StringComparison.Ordinal)).Split('|', 4);
        Assert.Equal(ParentName, parent[1]);
        Assert.Equal(string.Empty, parent[2]);
        Assert.True(parent[3].Length == 0 || parent[3] == "null", "the parent carries no pack_config: " + parent[3]);
        foreach (var (code, name) in Children)
        {
            var p = Assert.Single(rows, r => r.StartsWith(code + "|", StringComparison.Ordinal)).Split('|', 4);
            Assert.Equal(name, p[1]);
            Assert.Equal(ParentClass, p[2]);
            var config = JsonNode.Parse(p[3])!;
            Assert.Contains(Flag, config["expected_flags"]!.AsArray().Select(x => (string?)x));
            Assert.Contains("flag:" + Flag, config["protected_fields"]!.AsArray().Select(x => (string?)x));
            Assert.Contains("class", config["protected_fields"]!.AsArray().Select(x => (string?)x));
            Assert.Empty(config["required_fields"]?.AsArray() ?? []);
            Assert.False(string.IsNullOrWhiteSpace((string?)config["record_noun"]), "the R1 key record_noun: " + p[3]);
            Assert.True(config["shutdown_prompt"] is JsonObject, "the R1 key shutdown_prompt (R2): " + p[3]);
            Assert.Equal(1L, await AuditAsync(fx, w, ClassCreated, await ClassAsync(fx, w, code)));
        }

        var described = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT coalesce(description, '') FROM app.asset_class WHERE pack_item_code LIKE 'hcf_%'"));
        Assert.All(described, d => Assert.Equal(StarterLabel, d));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_class WHERE pack_item_code LIKE 'hcf_%' AND (name ILIKE '%fire alarm%' OR name ILIKE '%generator%')"));

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, "Wing closed for refit"), "off");
        await SwitchOnAsync(w, w.Plant1, Root());
        Assert.Equal(7, Group(await PackClassesAsync(w)).Count);
    }

    [Fact] // HCF-11-AC2 (source acceptance): Tomas quick-creates "Sprinkler riser A" with no flag: 201, an open missing_field item naming healthcare.life_safety, listed by hcf_life_safety_unflagged
    public async Task HCF11_AC2_GivenNoFlag_WhenQuickCreated_ThenSavedAndAskedForFlag()
    {
        var w = await WorldAsync(fx, "11a2");
        var tomas = await TomasAsync(fx, w);
        var res = await CreateAssetAsync(tomas.Client, AssetBody(await ClassAsync(fx, w, SprinklerClass), await RoomAsync(fx, w, "Riser room"), "Sprinkler riser A", quick: true));
        var riser = R9Calc.Id(await R12Rec.CreatedAsync(res, "quick create Sprinkler riser A"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(1L, await FlagItemsAsync(fx, w, riser));
        var (_, rows) = await ReportAsync(w.Ines, UnflaggedReport, w.Plant1);
        var row = RowWith(rows, "assetId", riser.ToString());
        Assert.True(row is not null, "the unflagged report lists the riser: " + string.Join(", ", rows.Select(r => r.ToJsonString())));
        Assert.Equal("Sprinkler riser A", S(row, "name"));
    }

    [Fact] // HCF-11-AC3: Ines sets the flag: one asset.pack_flag_set and the flag item clears; an import row trying the same is refused with one assets.packflag.refused
    public async Task HCF11_AC3_GivenAsset_WhenPersonFlagsAndImportTries_ThenSetAndRefused()
    {
        var w = await WorldAsync(fx, "11a3");
        var riser = await AssetAsync(fx, w, SprinklerClass, "Sprinkler riser A");
        Assert.Equal(1L, await FlagItemsAsync(fx, w, riser));
        await R9Calc.OkAsync(await FlagAsync(w.Ines, riser), "Ines flags the riser");
        Assert.Equal(1L, await AuditAsync(fx, w, FlagSet, riser));
        Assert.Equal(0L, await FlagItemsAsync(fx, w, riser));

        var other = await AssetAsync(fx, w, SprinklerClass, "Sprinkler riser B");
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.User, w.DanaId, "import_batch", "AssetService", "SetPackFlagAsync", new { code = Flag, note = "Import row 14" }, [other]);
        Assert.True(ex is CodedException { Status: 403 }, "the import row is refused: " + R12Rec.Show(ex));
        Assert.Equal(1L, await AuditAsync(fx, w, FlagRefused, other));
        Assert.Equal(0L, await LiveFlagsAsync(fx, w, other));
    }

    [Fact] // HCF-11-AC4 (edge): a tenant class named "Sprinkler system" before switch-on is kept as is (no pack_config, no pack class of that code) and reported by assets.packclass.kept_existing; the flag can be set by hand on its assets
    public async Task HCF11_AC4_GivenTenantClassOfSameName_WhenSwitchedOn_ThenKeptAndReported()
    {
        var w = await WorldAsync(fx, "11a4", packOn: false);
        var own = await fx.ClassAsync(w.Org, "Sprinkler system");
        await SwitchOnAsync(w, w.Plant1, Root());
        Assert.Equal("null", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(pack_config::text, 'null') FROM app.asset_class WHERE id = @c", ("c", own))));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_class WHERE pack_item_code = @c", ("c", SprinklerClass)));
        var kept = await F13.AuditTextAsync(fx, w.Org, KeptExisting, own);
        Assert.Contains(SprinklerClass, kept, StringComparison.Ordinal);
        Assert.Contains(Pack, kept, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, w, KeptExisting, own));

        var loc = await RoomAsync(fx, w, "Riser room");
        var riser = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(w.Dana, AssetBody(own, loc, "Sprinkler riser A")), "an asset in the tenant class"));
        await R9Calc.OkAsync(await FlagAsync(w.Ines, riser), "the licensee adds the flag by hand");
    }

    [Fact] // HCF-11-AC6: a create sent three times with one operation key makes one asset and one flag item
    public async Task HCF11_AC6_GivenCreate_WhenReplayed_ThenOneAssetOneItem()
    {
        var w = await WorldAsync(fx, "11a6");
        var body = AssetBody(await ClassAsync(fx, w, LightingClass), await RoomAsync(fx, w, "Corridor"), "Exit light C2");
        var op = Guid.NewGuid().ToString();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add(R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(w.Dana, body, op), $"send {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE name = 'Exit light C2'"));
        Assert.Equal(1L, await FlagItemsAsync(fx, w, ids[0]));
    }

    // ============================================================================ HCF-13

    [Fact] // HCF-13-AC1: gas and water classes under the group, each with one empty starter inspection template (empty_allowed, starter label); nothing is scheduled
    public async Task HCF13_AC1_GivenSwitchOn_WhenProvisioned_ThenGasAndWaterWithEmptyTemplates()
    {
        var w = await WorldAsync(fx, "13a1");
        foreach (var cls in new[] { GasClass, WaterClass })
        {
            var parent = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, """
                SELECT coalesce(p.pack_item_code, '') FROM app.asset_class c LEFT JOIN app.asset_class p ON p.org_id = c.org_id AND p.id = c.parent_class_id WHERE c.pack_item_code = @c
                """, ("c", cls)));
            Assert.Equal(ParentClass, parent);
            var template = await F13.ChecklistAsync(fx, w.Org, TemplateOf(cls));
            Assert.Empty(await F13.StepsAsync(fx, w.Org, template));
            Assert.Equal("inspection|True|" + StarterLabel, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
                "SELECT kind || '|' || empty_allowed::text || '|' || coalesce(description, '') FROM app.checklist_template WHERE id = @t", ("t", template))), ignoreCase: true);
        }

        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule"));
    }

    [Fact] // HCF-13-AC3 (negative): "Cistern pump skid" and, by mistake, "Nurse call panel" in the water class both save; the product does not judge which belongs
    public async Task HCF13_AC3_GivenAnyAssetInWaterClass_WhenSaved_ThenBothSave()
    {
        var w = await WorldAsync(fx, "13a3");
        var skid = await AssetAsync(fx, w, WaterClass, "Cistern pump skid", w.Ines);
        var panel = await AssetAsync(fx, w, WaterClass, "Nurse call panel", w.Ines);
        Assert.NotEqual(skid, panel);
        var water = await ClassAsync(fx, w, WaterClass);
        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE asset_class_id = @c", ("c", water)));
    }

    [Fact] // HCF-13-AC4: a tenant class named "Emergency water supply" is kept as is, reported kept_existing, no duplicate
    public async Task HCF13_AC4_GivenTenantWaterClass_WhenSwitchedOn_ThenKeptNoDuplicate()
    {
        var w = await WorldAsync(fx, "13a4", packOn: false);
        var own = await fx.ClassAsync(w.Org, "Emergency water supply");
        await SwitchOnAsync(w, w.Plant1, Root());
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_class WHERE lower(name) = 'emergency water supply'"));
        Assert.Equal(1L, await AuditAsync(fx, w, KeptExisting, own));
    }

    // ============================================================================ HCF-17

    [Fact] // HCF-17-AC1: an import row, a rule, an API key, a sync replay and an AI actor setting healthcare.life_safety are each refused with one assets.packflag.refused row (actor kind recorded); the asset keeps no flag
    public async Task HCF17_AC1_GivenFiveNonPersonPaths_WhenSettingFlag_ThenEachRefusedOnce()
    {
        var w = await WorldAsync(fx, "17a1");
        var riser = await AssetAsync(fx, w, SprinklerClass, "Sprinkler riser A");
        (ActorKind Kind, string Source, string DbKind)[] paths =
            [(ActorKind.User, "import_batch", "user"), (ActorKind.Rule, "rule", "rule"), (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.User, "sync", "user"), (ActorKind.Ai, "ai", "ai")];
        foreach (var (kind, source, dbKind) in paths)
        {
            var before = await AuditAsync(fx, w, FlagRefused, riser);
            var ex = await R12Rec.InvokeAsync(w.Org, kind, kind == ActorKind.User ? w.DanaId : Guid.CreateVersion7(), source, "AssetService", "SetPackFlagAsync",
                new { code = Flag, note = "Set by " + source }, [riser]);
            Assert.True(ex is CodedException { Status: 403 }, $"{source} is refused: {R12Rec.Show(ex)}");
            Assert.Equal(before + 1, await AuditAsync(fx, w, FlagRefused, riser));
            Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_kind = @k", ("a", FlagRefused), ("e", riser), ("k", dbKind)) >= 1,
                $"the refusal names actor kind {dbKind}");
        }

        Assert.Equal(5L, await AuditAsync(fx, w, FlagRefused, riser));
        Assert.Equal(0L, await LiveFlagsAsync(fx, w, riser));
    }

    [Fact] // HCF-17-AC2: Ines sets then clears the flag with reasons: asset.pack_flag_set and asset.pack_flag_cleared by a person; the flag item clears, then comes back
    public async Task HCF17_AC2_GivenPerson_WhenSetsThenClears_ThenAuditedAndItemFollows()
    {
        var w = await WorldAsync(fx, "17a2");
        var riser = await AssetAsync(fx, w, SprinklerClass, "Sprinkler riser A");
        await R9Calc.OkAsync(await FlagAsync(w.Ines, riser), "set");
        Assert.Equal(0L, await FlagItemsAsync(fx, w, riser));
        await R9Calc.OkAsync(await ClearFlagAsync(w.Ines, riser), "clear");
        foreach (var action in new[] { FlagSet, FlagCleared })
        {
            Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_id = @u AND actor_kind IN ('user', 'human')",
                ("a", action), ("e", riser), ("u", w.InesId)));
        }

        Assert.Equal(1L, await FlagItemsAsync(fx, w, riser));
    }

    [Fact] // HCF-17-AC4: an API key moving life-safety assets to another class is refused for every asset (protected class); no asset changed; audited
    public async Task HCF17_AC4_GivenApiKey_WhenMovingClass_ThenRefusedForEach()
    {
        var w = await WorldAsync(fx, "17a4");
        var sprinkler = await ClassAsync(fx, w, SprinklerClass);
        var target = await fx.ClassAsync(w.Org, "Plumbing " + Hex(4));
        Guid[] assets = [await AssetAsync(fx, w, SprinklerClass, "Riser 1"), await AssetAsync(fx, w, SprinklerClass, "Riser 2")];
        // QA self-correction (item 7): a real API key (service account with assets.view and assets.edit) through X-Api-Key, so the key can see the
        // assets and the protected-class refusal (403 plus a refusal row) is what is tested, not the unknown-asset 404 of an actor without access
        string[] scopes = ["assets.view", "assets.edit"];
        var account = await R6.ServiceAccountAsync(w.Dana, w.DanaId, "QA life-safety feed " + Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(w.Dana, account, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30), scopes))["key"]!;
        using var http = Host(fx).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        foreach (var a in assets)
        {
            var body = await F13.UpdateBodyAsync(w.Dana, a, b => b["classId"] = target);
            var req = new HttpRequestMessage(HttpMethod.Put, $"{HR1.Assets}/{a}") { Content = System.Net.Http.Json.JsonContent.Create(body) };
            req.Headers.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
            var res = await http.SendAsync(req);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"the API key class move is refused 403: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            Assert.True(await AuditAsync(fx, w, "assets.protectedfield.refused", a) + await AuditAsync(fx, w, FlagRefused, a) >= 1, "the refusal is audited");
        }

        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE asset_class_id = @c AND id = ANY(@ids)", ("c", sprinkler), ("ids", assets)));
    }

    [Fact] // HCF-17-AC6: a flag set sent three times with one operation key writes one asset.pack_flag_set
    public async Task HCF17_AC6_GivenFlagSet_WhenReplayed_ThenOneRow()
    {
        var w = await WorldAsync(fx, "17a6");
        var riser = await AssetAsync(fx, w, SprinklerClass, "Sprinkler riser A");
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) Assert.True((await FlagAsync(w.Ines, riser, op)).IsSuccessStatusCode, $"send {i + 1}");
        Assert.Equal(1L, await AuditAsync(fx, w, FlagSet, riser));
        Assert.Equal(1L, await LiveFlagsAsync(fx, w, riser));
    }
}
