using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-39 pack flags are person-only protected attributes (AC1 to AC5; AC4 is structural, Run9RoundR4Tests), AM-14-AC2 and the K528
/// added acceptance (D40: the asset import ignores a safety_critical column with a reported warning; a file can never set it). D18: the guard
/// ProtectedAttributeGuard.EnsurePerson refuses every actor kind other than a person (table-driven over ActorKind, new kinds refused by default)
/// with 403 protected_attribute_person_only "Pack flags can only be set or cleared by a person." and the refusal audited as
/// assets.packflag.refused naming the actor kind. Fixture flags: R4P S6 (life_safety applies to assets). The entries' 2026-12-03 runs on
/// 2027-02-03; site Houma is x.South, Raceland a second site with test_pack switched off.
/// </summary>
public sealed class R4PackFlagTests(TestDatabase fx)
{
    private sealed record Setup(R9Calc.Ctx X, Guid Raceland, Guid Press, Guid RacelandAsset);

    private async Task<Setup> SetupAsync(string key)
    {
        await EnsureFlagsAsync(fx);
        var x = await OrgAsync(fx, key);
        var raceland = await SiteAsync(fx, x, "Raceland", "RC");
        await R2Pack.SwitchAsync(x.AdminA, "off", raceland, "Raceland does not run the safety programme (QA)");
        Now = Feb(3, 9);
        var press = await R2Pack.AssetAsync(fx, x, x.South, "Press 4", "PR4");
        var rcAsset = await R2Pack.AssetAsync(fx, x, raceland, "Press 9", "PR9");
        return new Setup(x, raceland, press, rcAsset);
    }

    public static TheoryData<ActorKind> NonPersonKinds()
    {
        var data = new TheoryData<ActorKind>();
        foreach (var k in Enum.GetValues<ActorKind>().Where(k => k != ActorKind.User)) data.Add(k);
        return data;
    }

    // ============================================================================ AC1

    [Fact] // PEN-39-AC1: a person sets life_safety on Press 4 at Houma: live, asset.pack_flag_set once; at Raceland (pack off) the same call answers 422 "This flag's pack is not switched on for this site."
    public async Task PEN39_AC1_GivenPackOnAtHouma_WhenPersonSets_ThenLiveAndOffSiteRefused()
    {
        var s = await SetupAsync("p39-ac1");
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "set life_safety");
        Assert.Equal(1L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, AssetFlagSet, s.Press));
        await R9Calc.RefusedAsync(await AssetFlagAsync(s.X.AdminA, s.RacelandAsset, LifeSafety), 422, null, PackOffText, "pack off at Raceland");
        Assert.Equal(0L, await LiveAssetFlagsAsync(fx, s.X.Org, s.RacelandAsset, LifeSafety));
    }

    [Fact] // PEN-39-AC1 (same transaction): with asset.pack_flag_set refused by the database the set fails and leaves no flag row
    public async Task PEN39_AC1_GivenAuditRefused_WhenSet_ThenNoFlagRow()
    {
        var s = await SetupAsync("p39-ac1tx");
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.X.Org, AssetFlagSet, () => AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety));
        Assert.False(res.IsSuccessStatusCode, $"set with its audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
    }

    // ============================================================================ AC2

    [Fact] // PEN-39-AC2: an API key of a service account holding assets.edit sets and clears life_safety: 403 protected_attribute_person_only with the sentence, no flag row changes, assets.packflag.refused names the service account kind
    public async Task PEN39_AC2_GivenServiceAccountKey_WhenSettingOrClearing_Then403PersonOnly()
    {
        var s = await SetupAsync("p39-ac2key");
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "a person sets the flag first");
        var key = await MachineKeyAsync(s.X, "assets.view", "assets.edit");
        Assert.True(key is not null, "assets.edit is a machine scope (the key holds the flag permission)");
        using var http = Machine(fx, key!);
        var set = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, $"{V1}/assets/{s.RacelandAsset}/flags", new { code = LifeSafety, note = "from the feed" });
        var clear = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, $"{V1}/assets/{s.Press}/flags/{LifeSafety}/clear", new { });
        foreach (var res in new[] { set, clear }) await R9Calc.RefusedAsync(res, 403, PersonOnly, PersonOnlyText, "service account key");
        Assert.Equal(1L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", s.Press)));
        var text = (await AuditTextAsync(fx, s.X.Org, AssetFlagRefused)).Replace("_", string.Empty, StringComparison.Ordinal);
        Assert.Contains("serviceaccount", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LifeSafety.Replace("_", string.Empty, StringComparison.Ordinal), text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory] // PEN-39-AC2 (table-driven over ActorKind; a kind added later is refused by default): every non-person actor setting and clearing life_safety through the service gets 403 protected_attribute_person_only; no flag row changes; assets.packflag.refused names the kind
    [MemberData(nameof(NonPersonKinds))]
    public async Task PEN39_AC2_GivenNonPersonActor_WhenSettingOrClearing_ThenPersonOnly(ActorKind kind)
    {
        var s = await SetupAsync("p39-ac2-" + kind);
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "a person sets the flag first");
        var source = kind == ActorKind.SystemJob ? "import_batch" : "qa_" + kind.ToString().ToLowerInvariant();
        var set = await AsActorAsync(s.X.Org, kind, source, "AssetService", "SetPackFlagAsync", s.RacelandAsset, new { code = LifeSafety, note = "machine" });
        var clear = await AsActorAsync(s.X.Org, kind, source, "AssetService", "ClearPackFlagAsync", s.Press, LifeSafety);
        Assert.True(IsPersonOnly(set), $"{kind} set: {set?.GetType().Name} {set?.Message}");
        Assert.True(IsPersonOnly(clear), $"{kind} clear: {clear?.GetType().Name} {clear?.Message}");
        Assert.Equal(1L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
        Assert.Equal(0L, await LiveAssetFlagsAsync(fx, s.X.Org, s.RacelandAsset, LifeSafety));
        var text = (await AuditTextAsync(fx, s.X.Org, AssetFlagRefused)).Replace("_", string.Empty, StringComparison.Ordinal);
        Assert.True(await AuditAsync(fx, s.X.Org, AssetFlagRefused) >= 2, $"{kind}: both refusals audited");
        Assert.Contains(kind.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PEN-39-AC2 (imports): an asset import file with a life_safety column is accepted only with a warning naming the column and never sets a flag
    public async Task PEN39_AC2_GivenImportWithFlagColumn_WhenCommitted_ThenWarnedAndNoFlag()
    {
        await EnsureFlagsAsync(fx);
        var (o, admin, location, cls) = await ImportOrgAsync("r4-p39-imp");
        var csv = AssetsCsv("LS", cls, location, 1).Replace(",catch_all\n", ",catch_all,life_safety\n", StringComparison.Ordinal).Replace(",no\n", ",no,yes\n", StringComparison.Ordinal);
        var batch = await StageAsync(admin, "assets", csv);
        Assert.Contains(batch["warnings"]!.AsArray(), w => ((string?)w ?? string.Empty).Contains(LifeSafety, StringComparison.Ordinal));
        await CommitAsync(admin, Id(batch));
        var asset = await fx.AssetIdAsync(o.Org.OrgId, "LS-00001");
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", asset)));
    }

    // ============================================================================ AC3

    [Fact] // PEN-39-AC3: a second set of a live flag answers 409 (never 500); the clear stamps cleared_at and writes asset.pack_flag_cleared; a third set creates a new live row
    public async Task PEN39_AC3_GivenLiveFlag_WhenSetAgainClearedAndSet_Then409ThenNewRow()
    {
        var s = await SetupAsync("p39-ac3");
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "first set");
        Assert.Equal(409, (int)(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety)).StatusCode);
        await R9Calc.OkAsync(await AssetFlagClearAsync(s.X.AdminA, s.Press, LifeSafety), "clear");
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a AND cleared_at IS NOT NULL", ("a", s.Press)));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, AssetFlagCleared, s.Press));
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "third set");
        Assert.Equal(1L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
        Assert.Equal(2L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", s.Press)));
    }

    [Fact] // PEN-39-AC3 (concurrency): two people set life_safety on Press 4 at the same moment: one 200, one 409 (the unique live index, never 500); one live row
    public async Task PEN39_AC3_GivenConcurrentSets_WhenBothRun_ThenOneRowOne409()
    {
        var s = await SetupAsync("p39-ac3c");
        var results = await Task.WhenAll(AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), AssetFlagAsync(s.X.AdminB, s.Press, LifeSafety));
        Assert.Single(results, r => r.IsSuccessStatusCode);
        Assert.Single(results, r => (int)r.StatusCode == 409);
        Assert.Equal(1L, await LiveAssetFlagsAsync(fx, s.X.Org, s.Press, LifeSafety));
    }

    // ============================================================================ AC5

    [Fact] // PEN-39-AC5: B's person with the flag permission posts a flag on A's asset: the unknown-id 404 and no row in A; an A administrator limited to Main Plant gets the same 404 for the Houma asset; NC: A's person succeeds
    public async Task PEN39_AC5_GivenOtherOrganizationOrSite_WhenSetting_Then404NoRow()
    {
        var a = await SetupAsync("p39-ac5a");
        var b = await SetupAsync("p39-ac5b");
        var unknown = await Inv.NotFoundBodyAsync(await AssetFlagAsync(b.X.AdminA, Guid.CreateVersion7(), LifeSafety), "unknown asset");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await AssetFlagAsync(b.X.AdminA, a.Press, LifeSafety), "B flags A's asset"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await AssetFlagAsync(a.X.OutOfSite, Guid.CreateVersion7(), LifeSafety), "unknown (out of site caller)"),
            await Inv.NotFoundBodyAsync(await AssetFlagAsync(a.X.OutOfSite, a.Press, LifeSafety), "out-of-site caller"));
        Assert.Equal(0L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", a.Press)));
        await R9Calc.OkAsync(await AssetFlagAsync(a.X.AdminA, a.Press, LifeSafety), "NC: A's person");
    }

    // ============================================================================ AM-14-AC2

    [Fact] // AM-14-AC2: with test_pack on at Houma and off at Raceland, a person sets life_safety at Houma, a service account key gets 403 protected_attribute_person_only and a person at Raceland 422 (proved with PEN-39-AC1/AC2)
    public async Task AM14_AC2_GivenPackOnAndOff_WhenPersonKeyAndOffSite_ThenMustWhenOn()
    {
        var s = await SetupAsync("am14-ac2");
        await R9Calc.OkAsync(await AssetFlagAsync(s.X.AdminA, s.Press, LifeSafety), "person at Houma");
        var key = await MachineKeyAsync(s.X, "assets.view", "assets.edit");
        Assert.True(key is not null, "machine key with assets.edit");
        using var http = Machine(fx, key!);
        var other = await R2Pack.AssetAsync(fx, s.X, s.X.South, "Press 5", "PR5");
        await R9Calc.RefusedAsync(await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, $"{V1}/assets/{other}/flags", new { code = LifeSafety, note = "feed" }), 403, PersonOnly, null, "key");
        await R9Calc.RefusedAsync(await AssetFlagAsync(s.X.AdminA, s.RacelandAsset, LifeSafety), 422, null, PackOffText, "Raceland");
    }

    // ============================================================================ K528 (D40, the added PEN-39 acceptance)

    private async Task<(ApprovalOrg O, ApiClient Admin, string Location, string ClassName)> ImportOrgAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key + "-" + Hex(4));
        var admin = await fx.AdminAsync(o);
        var cls = "Pumps " + key;
        await fx.LocationsAsync(o, admin, "A");
        await fx.ClassAsync(o.Org.OrgId, cls);
        return (o, admin, "LOC-A-1", cls);
    }

    [Fact] // K528 / D40 (PEN-39 added AC): an asset import row with safety_critical "yes" creates the asset with the flag off and the batch reports a warning naming safety_critical; the assets template no longer offers the column
    public async Task K528_GivenSafetyCriticalColumn_WhenImported_ThenIgnoredWithWarning()
    {
        var (o, admin, location, cls) = await ImportOrgAsync("r4-k528");
        // K624 extended: the fixture no longer writes the column, so this file adds it back (header and value) to ask for safety_critical yes
        var csv = AssetsCsv("SC", cls, location, 1).Replace("criticality,install_date", "criticality,safety_critical,install_date", StringComparison.Ordinal)
            .Replace(",NF-200,,,2024-01-15", ",NF-200,,,yes,2024-01-15", StringComparison.Ordinal);
        Assert.Contains("safety_critical", csv.Split('\n')[0], StringComparison.Ordinal); // set-up control: the header carries the column
        Assert.Contains(",NF-200,,,yes,2024-01-15", csv, StringComparison.Ordinal); // set-up control: the row asks for yes
        var batch = await StageAsync(admin, "assets", csv);
        var warnings = string.Join(" | ", batch["warnings"]?.AsArray().Select(w => (string?)w) ?? []) + " " + (await DryRunAsync(admin, Id(batch)))["warnings"]?.ToJsonString();
        Assert.Contains("safety_critical", warnings, StringComparison.Ordinal);
        Assert.Equal("committed", (string?)(await CommitAsync(admin, Id(batch)))["status"]);
        Assert.False(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<bool>(c, "SELECT safety_critical FROM app.asset WHERE external_key = 'SC-00001'")), "the import never sets safety_critical");

        var template = await (await admin.GetAsync("/api/v1/imports/templates/assets/csv")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("safety_critical", template.Split("\r\n")[0], StringComparison.Ordinal);
    }

    [Fact] // K528 / D40: an update import with safety_critical "no" leaves a safety-critical asset (set by a person) safety-critical
    public async Task K528_GivenSafetyCriticalAsset_WhenUpdateImportSaysNo_ThenUnchanged()
    {
        var (o, admin, location, cls) = await ImportOrgAsync("r4-k528u");
        var csv = AssetsCsv("SU", cls, location, 1);
        await CommitAsync(admin, Id(await StageAsync(admin, "assets", csv)));
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, "UPDATE app.asset SET safety_critical = true, row_version = row_version + 1 WHERE external_key = 'SU-00001'"), commit: true);
        var update = csv.Replace("Imported pump SU 1", "Imported pump SU 1 renamed", StringComparison.Ordinal);
        await CommitAsync(admin, Id(await StageAsync(admin, "assets", update)), mode: "update");
        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<bool>(c, "SELECT safety_critical FROM app.asset WHERE external_key = 'SU-00001'")), "an import never clears it either");
    }
}
