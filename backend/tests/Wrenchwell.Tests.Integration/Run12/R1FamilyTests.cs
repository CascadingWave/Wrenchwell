using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): rule families chosen per site, never decided by the product (SAF-13 AC1 to AC6; Addendum S3; PEN-52). Contract:
/// R12PackSupport.cs L1 to L6. The ten family rows are the real catalog rows (system-seed, umbrella_code safety); behaviour on records uses a fresh
/// QA fixture family pack per test (umbrella safety, no notice) so no notice confirmation is involved; AC3's PEN-52 surfacing reuses the Run 9
/// test_pack set-up (an open permit and a pending signature, R7Support). "Plant 1" = x.South, "Plant 2" = x.Main; Dana Whitfield = administrator A.
/// QA reading of AC3 "and that records are kept": the 409 body says so (any field); the Run 9 PEN-52 message sentence itself stays exact
/// (R7PackSwitchTests asserts it), so the Developer adds the records-kept sentence without changing that one or amends R7 with a disclosure.
/// Synthetic data only.
/// </summary>
public sealed class R1FamilyTests(TestDatabase fx)
{
    private async Task<JsonObject> SwitchEntryAsync(ApiClient c, string code)
    {
        var list = await R9Calc.ListAsync(c, $"{PacksApi}/switches");
        var entry = list.SingleOrDefault(p => R7.S(p, "code") == code);
        Assert.True(entry is not null, $"{code} is listed by GET /packs/switches");
        return entry!;
    }

    private static bool EffectiveAt(JsonObject entry, Guid site) =>
        R7.Arr(entry, "sites").FirstOrDefault(s => R7.S(s, "site_id") == site.ToString()) is { } s && R7.S(s, "effective") == "true";

    [Fact] // SAF-13 / S3: the ten family packs are catalog rows under the umbrella safety; the umbrella row itself has no umbrella
    public async Task SAF13_AC1_GivenCatalog_WhenRead_ThenTenFamiliesUnderSafety()
    {
        var rows = await OwnerRowsAsync(fx, "SELECT code || '|' || coalesce(umbrella_code, '') FROM platform.pack WHERE umbrella_code = 'safety' OR code = 'safety' ORDER BY code");
        foreach (var f in Families) Assert.Contains($"{f}|safety", rows);
        Assert.Contains("safety|", rows);
        var x = await OrgAsync(fx, "f-cat", Utc(2027, 2, 1, 15));
        foreach (var f in Families) await SwitchEntryAsync(x.AdminA, f);
    }

    [Fact] // SAF-13-AC1: Dana switches safety_confined_space on for Plant 1 with the reason: on at Plant 1, off at Plant 2; GET /packs/active for Plant 2 does not list it; the switch list shows who, when and why; the other nine families stay off
    public async Task SAF13_AC1_GivenTenFamiliesOff_WhenOneSwitchedOnForPlant1_ThenOnlyThere()
    {
        var x = await OrgAsync(fx, "f-ac1", Utc(2027, 2, 1, 15));
        var confined = await PackIdAsync(fx, "safety_confined_space");
        const string reason = "Plant 1 has two permit-required spaces (tank T-4, pit P-2)";
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, confined, "on", x.South, reason), "confined space on at Plant 1");

        var entry = await SwitchEntryAsync(x.AdminA, "safety_confined_space");
        Assert.True(EffectiveAt(entry, x.South), "on at Plant 1: " + entry.ToJsonString());
        Assert.False(EffectiveAt(entry, x.Main), "off at Plant 2: " + entry.ToJsonString());
        Assert.Contains(reason, entry.ToJsonString(), StringComparison.Ordinal); // why (the site row's reason is in the list)
        var adminName = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT full_name FROM app.app_user WHERE id = @u", ("u", x.AdminAId)));
        Assert.Contains(adminName, entry.ToJsonString(), StringComparison.Ordinal); // who
        Assert.Contains("2027-02-01", entry.ToJsonString(), StringComparison.Ordinal); // when

        Assert.DoesNotContain("safety_confined_space", await ActiveTextAsync(x.AdminA, x.Main), StringComparison.Ordinal);
        Assert.Contains("safety_confined_space", await ActiveTextAsync(x.AdminA, x.South), StringComparison.Ordinal);
        foreach (var f in Families.Where(f => f != "safety_confined_space"))
        {
            var other = await SwitchEntryAsync(x.AdminA, f);
            Assert.False(EffectiveAt(other, x.South) || EffectiveAt(other, x.Main), $"{f} stays off");
        }
    }

    [Fact] // SAF-13 (GET /packs/active): an unknown site answers 404; no session answers 401
    public async Task SAF13_AC1_GivenUnknownSiteOrNoSession_WhenActiveRead_ThenRefused()
    {
        var x = await OrgAsync(fx, "f-active", Utc(2027, 2, 1, 15));
        await R9Calc.RefusedAsync(await ActiveAsync(x.AdminA, Guid.CreateVersion7()), 404, null, null, "active packs of an unknown site");
        await R9Calc.RefusedAsync(await ActiveAsync(new ApiClient(Host(fx)), x.South), 401, null, null, "active packs without a session");
    }

    [Fact] // SAF-13-AC2: a family on at Plant 1 with a record; switching it off on 2027-09-01 ("Site closed the press line") hides its entry points: GET /packs/active drops it and creating a record of its type answers the unknown-type 404, while the existing record still reads 200
    public async Task SAF13_AC2_GivenFamilyWithRecord_WhenSwitchedOff_ThenEntryHiddenRecordKept()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack);
        var x = await OrgAsync(fx, "f-ac2", Utc(2027, 2, 1, 15));
        var packId = await PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", x.South, "Plant 1 tracks energy control (QA)"), "family on at Plant 1");
        var clerk = await R2Pack.ClerkAsync(fx, x, "Dana", [x.South]);
        Now = Utc(2027, 3, 1, 15);
        var record = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, x.South, "LOTO-PRESS-3"), "create LOTO-PRESS-3"));

        Now = Utc(2027, 9, 1, 15);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "off", x.South, "Site closed the press line"), "family off at Plant 1");
        Assert.DoesNotContain(pack, await ActiveTextAsync(x.AdminA, x.South), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await clerk.Client.GetAsync($"{R2Pack.PackRecords}/{record}")).StatusCode);
        var unknown = await R2Pack.UnknownTypeCreateBodyAsync(clerk.Client, x.South);
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await R2Pack.CreateAsync(clerk.Client, ExceptionBody(pack, x.South, "LOTO-PRESS-4")), "create of the switched-off family"));
    }

    [Fact] // SAF-13-AC3: the pack on at Plant 1 with one open permit and one pending signature: switching it off answers 409 listing "1 open permit, 1 pending signature" and saying records are kept; config.pack_switch.blocked is audited; the switch stays on
    public async Task SAF13_AC3_GivenOpenPermitAndPendingSignature_WhenSwitchedOff_Then409CountsAndRecordsKept()
    {
        var x = await R2Pack.OrgAsync(fx, "f-ac3");
        Now = Utc(2027, 5, 4, 15);
        var packId = await R7.PackIdAsync(fx, R2Pack.PackCode);
        var pump = await R6Q.AssetAsync(fx, x, x.South, "Press 3", "PR-3");
        var (_, version) = await R7.PackPermitTemplateAsync(fx, x, R2Pack.PackCode, "Lockout permit (QA R12)");
        await R7.OpenPermitAsync(x.AdminA, version, pump.Id, "LOTO-1201");
        await R7.PendingSignatureAsync(fx, x, "LOTO-PRESS-3 pending");
        var rows = await R7.SwitchRowsAsync(fx, x.Org, packId);

        var body = await R9Calc.RefusedAsync(await SwitchAsync(x.AdminA, packId, "off", null, "Site closed the press line"), 409, R7.Blocked, "1 open permit, 1 pending signature",
            "switch-off with an open permit and a pending signature");
        Assert.Contains("kept", body, StringComparison.OrdinalIgnoreCase); // the admin message says records are kept (SAF-13b)
        Assert.Equal(1L, await R7.AuditAsync(fx, x.Org, SwitchBlocked));
        Assert.Equal(rows, await R7.SwitchRowsAsync(fx, x.Org, packId));
    }

    [Fact] // SAF-13-AC4: Luis with configuration.view only switching a family on, and an administrator with configuration.edit at Plant 2 only switching it on for Plant 1, both get 403; no app.pack_switch row is written
    public async Task SAF13_AC4_GivenNoVerbOrOtherSite_WhenSwitching_Then403NoRow()
    {
        var x = await OrgAsync(fx, "f-ac4", Utc(2027, 2, 1, 15));
        var hot = await PackIdAsync(fx, "safety_hot_work");
        var viewRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Config viewer", "configuration.view");
        var (_, luis) = await RoleUserAsync(fx, x, viewRole, "Luis", x.South, x.Main);
        await R9Calc.RefusedAsync(await SwitchAsync(luis, hot, "on", x.South, "Luis tries (QA)"), 403, null, null, "configuration.view only");
        // x.OutOfSite: an administrator granted at Plant 2 (Main) only
        await R9Calc.RefusedAsync(await SwitchAsync(x.OutOfSite, hot, "on", x.South, "Plant 2 administrator tries Plant 1 (QA)"), 403, null, null, "edit at Plant 2 only, switching Plant 1");
        Assert.Empty(await R7.SwitchRowsAsync(fx, x.Org, hot));
        Assert.Empty(await AuditRowsAsync(fx, x.Org, SwitchChanged, hot));
    }

    [Fact] // SAF-13-AC5: Bravo's administrator lists switches and sees no Alpha row; switching for Alpha's site id answers the unknown-site 404; NC1 Alpha lists its own row; NC2 Alpha switches (200)
    public async Task SAF13_AC5_GivenOtherOrganization_WhenListingAndSwitching_ThenOnlyOwnRowsWithControls()
    {
        var alpha = await OrgAsync(fx, "f-ac5a", Utc(2027, 2, 1, 15));
        var bravo = await OrgAsync(fx, "f-ac5b", Utc(2027, 2, 1, 15));
        var ppe = await PackIdAsync(fx, "safety_ppe");
        const string reason = "Alpha Plant 1 assesses PPE (QA R12 isolation)";
        await R9Calc.OkAsync(await SwitchAsync(alpha.AdminA, ppe, "on", alpha.South, reason), "Alpha switches PPE on (NC2)");
        Assert.Contains(reason, (await SwitchEntryAsync(alpha.AdminA, "safety_ppe")).ToJsonString(), StringComparison.Ordinal); // NC1
        var bravoList = await (await bravo.AdminA.GetAsync($"{PacksApi}/switches")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(reason, bravoList, StringComparison.Ordinal);
        Assert.DoesNotContain(alpha.South.ToString(), bravoList, StringComparison.OrdinalIgnoreCase);

        var unknown = await Run5.Inv.NotFoundBodyAsync(await SwitchAsync(bravo.AdminA, ppe, "on", Guid.CreateVersion7(), "Bravo, unknown site (QA)"), "switch for an unknown site");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await SwitchAsync(bravo.AdminA, ppe, "on", alpha.South, "Bravo tries Alpha's site (QA)"), "switch for Alpha's site id"));
        Assert.Empty(await R7.SwitchRowsAsync(fx, bravo.Org, ppe));
        Assert.Single(await R7.SwitchRowsAsync(fx, alpha.Org, ppe));
    }

    [Fact] // SAF-13-AC6: a switch change writes exactly one pack_switch.changed row in the same transaction with the user, the reason, the site and the family code, plus the pinned content version (spec 7 extended payload)
    public async Task SAF13_AC6_GivenSwitchChange_WhenSaved_ThenOneAuditRowWithUserReasonSiteFamilyAndContentVersion()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack);
        var v1 = await ContentVersionIdAsync(fx, pack, "1");
        var x = await OrgAsync(fx, "f-ac6", Utc(2027, 2, 1, 15));
        var packId = await PackIdAsync(fx, pack);
        const string reason = "Plant 1 starts the energy control programme (QA)";
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", x.South, reason), "family on");
        var row = Assert.Single(await AuditRowsAsync(fx, x.Org, SwitchChanged, packId));
        Assert.StartsWith($"{x.South}|{x.AdminAId}|", row, StringComparison.Ordinal);
        Assert.Contains(pack, row, StringComparison.Ordinal);
        Assert.Contains(reason, row, StringComparison.Ordinal);
        Assert.Contains(v1.ToString(), row, StringComparison.OrdinalIgnoreCase);

        var rows = await R7.SwitchRowsAsync(fx, x.Org, packId);
        Now = Utc(2027, 3, 1, 15);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, SwitchChanged, () => SwitchAsync(x.AdminA, packId, "off", x.South, "Rolled back (QA)"));
        Assert.False(res.IsSuccessStatusCode, "the change fails when its audit row cannot be written");
        Assert.Equal(rows, await R7.SwitchRowsAsync(fx, x.Org, packId));
    }

    [Fact] // A1 concurrency: two administrators switch the same family on for Plant 1 at once: one open row on, one pack_switch.changed, never a server error
    public async Task SAF13_Concurrency_GivenTwoSwitchOns_WhenSimultaneous_ThenOneRowOneAudit()
    {
        var x = await OrgAsync(fx, "f-conc", Utc(2027, 2, 1, 15));
        var cranes = await PackIdAsync(fx, "safety_overhead_cranes");
        var results = await Task.WhenAll(
            Task.Run(() => SwitchAsync(x.AdminA, cranes, "on", x.South, "Plant 1 cranes (QA A)")),
            Task.Run(() => SwitchAsync(x.AdminB, cranes, "on", x.South, "Plant 1 cranes (QA B)")));
        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"never a server error: {(int)r.StatusCode}"));
        Assert.Contains("|on|", Assert.Single(await OpenRowsAsync(fx, x.Org, cranes, x.South)), StringComparison.Ordinal);
        Assert.Single(await AuditRowsAsync(fx, x.Org, SwitchChanged, cranes));
    }
}
