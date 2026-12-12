using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): the applicability notice at pack switch-on (SAF-12 AC1, AC2, AC4, AC5, AC6 and the API half of AC3; Addendum S4,
/// S30). Contract: R12PackSupport.cs L1 to L6. The entries' pack "safety_energy_control" is a fresh QA fixture family pack per test whose content
/// version 1 carries notice energy_control_applicability version 1 (effective 2027-01-01: placeholder body, the five exclusions, the two
/// statements, each counsel_to_confirm; citation "29 CFR 1910.147(a)(1)(ii)(A) to (E), (a)(2)(ii); counsel to confirm"); version 2 carries
/// notice version 2 effective 2027-06-01. "Plant 1" = x.South, "Plant 2" = x.Main (America/Chicago); Dana Whitfield = administrator A. QA
/// reading of AC1's "time 2027-02-01T15:15Z": the switch row's effective_from (the audit row's own occurred_at is the database time of writing).
/// Synthetic data only.
/// </summary>
public sealed class R1NoticeSwitchTests(TestDatabase fx)
{
    private const string Plant1Reason = "Plant 1 runs lockout on presses";

    private async Task<(R9Calc.Ctx X, string Pack, Guid PackId)> NoticePackAsync(string key, DateTimeOffset at, bool withVersion2 = false)
    {
        var pack = NewCode();
        await LoadedAsync("notice_v1.pack.json", pack);
        if (withVersion2) await LoadedAsync("notice_v2.pack.json", pack);
        var x = await OrgAsync(fx, key, at);
        return (x, pack, await PackIdAsync(fx, pack));
    }

    private static async Task OnAtPlant1Async(R9Calc.Ctx x, Guid packId, int version = 1) =>
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", x.South, Plant1Reason, Confirmation(NoticeCode, version)), "switch on at Plant 1 with the notice confirmed");

    [Fact] // SAF-12-AC1: Dana switches the pack on at Plant 1 on 2027-02-01 09:15 (Chicago) with the notice confirmed (version 1): 200, on at Plant 1; the pack_switch.changed row carries Dana, the confirmed code and version 1; the switch takes effect 2027-02-01T15:15Z; GET /packs/notices returns the notice with its five exclusions and citation
    public async Task SAF12_AC1_GivenNoticeInForce_WhenSwitchedOnWithConfirmation_ThenOnAndConfirmationLogged()
    {
        var (x, _, packId) = await NoticePackAsync("ac1", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(x, packId);

        var row = Assert.Single(await OpenRowsAsync(fx, x.Org, packId, x.South));
        Assert.Contains("|on|", row, StringComparison.Ordinal);
        Assert.Equal(Utc(2027, 2, 1, 15, 15).UtcDateTime, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c,
            "SELECT effective_from FROM app.pack_switch WHERE pack_id = @p AND site_id = @s AND effective_to IS NULL", ("p", packId), ("s", x.South))));

        var audit = Assert.Single(await AuditRowsAsync(fx, x.Org, SwitchChanged, packId));
        Assert.StartsWith($"{x.South}|{x.AdminAId}|", audit, StringComparison.Ordinal);
        Assert.Contains(NoticeCode, audit, StringComparison.Ordinal);
        Assert.Matches("\"version\"\\s*:\\s*1\\b", audit);
        Assert.Contains(Plant1Reason, audit, StringComparison.Ordinal);

        var notice = await NoticeAsync(x.AdminA, x.South);
        Assert.Equal("1", R7.S(notice, "version"));
        Assert.Equal("29 CFR 1910.147(a)(1)(ii)(A) to (E), (a)(2)(ii); counsel to confirm", R7.S(notice, "citation"));
        Assert.Equal("placeholder", R7.S(notice, "text_status"));
        Assert.Equal("Notice text supplied by the licensee or counsel.", R7.S(notice, "body"));
        var statements = R7.Arr(notice, "statements");
        foreach (var code in Exclusions) Assert.Contains(statements, s => R7.S(s, "code") == code);
        Assert.Contains(statements, s => R7.S(s, "code") == "records_not_certify");
        Assert.All(statements, s => Assert.Equal("true", R7.S(s, "counsel_to_confirm")));
        Assert.Equal("2027-01-01", R7.S(notice, "effective_from")?[..10]);
    }

    [Fact] // SAF-12-AC2: switch-on at Plant 2 with no confirmation answers 422 notice_confirmation_required (exact text), with version 0 422 notice_version_stale; the switch stays off; no pack_switch.changed row for Plant 2; the notice check comes before the reason check; an organization switch-on needs it too
    public async Task SAF12_AC2_GivenNoOrStaleConfirmation_WhenSwitchedOn_Then422AndStaysOff()
    {
        var (x, _, packId) = await NoticePackAsync("ac2", Utc(2027, 2, 1, 15, 15));
        await R9Calc.RefusedAsync(await SwitchAsync(x.AdminA, packId, "on", x.Main, "Plant 2 starts lockout"), 422, ConfirmationRequired,
            "Confirm the applicability notice (version 1) before turning this pack on.", "switch-on without a confirmation");
        await R9Calc.RefusedAsync(await SwitchAsync(x.AdminA, packId, "on", x.Main, "Plant 2 starts lockout", Confirmation(NoticeCode, 0)), 422, VersionStale, null,
            "switch-on confirming version 0");
        await R9Calc.RefusedAsync(await SwitchAsync(x.AdminA, packId, "on", x.Main, string.Empty), 422, ConfirmationRequired, null, "no confirmation and no reason: the notice is checked first");
        await R9Calc.RefusedAsync(await SwitchAsync(x.AdminA, packId, "on", null, "Whole organization starts lockout"), 422, ConfirmationRequired, null, "organization switch-on without a confirmation");

        Assert.Empty(await OpenRowsAsync(fx, x.Org, packId, x.Main));
        Assert.Empty(await OpenRowsAsync(fx, x.Org, packId, null));
        Assert.Empty(await AuditRowsAsync(fx, x.Org, SwitchChanged, packId));
    }

    [Fact] // SAF-12 design: switching off needs no notice confirmation
    public async Task SAF12_AC2_GivenPackOn_WhenSwitchedOffWithoutConfirmation_ThenAccepted()
    {
        var (x, _, packId) = await NoticePackAsync("ac2off", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(x, packId);
        Now = Utc(2027, 3, 1, 15);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "off", x.South, "Press line stopped (QA)"), "switch off without a confirmation");
        Assert.Contains("|off|", Assert.Single(await OpenRowsAsync(fx, x.Org, packId, x.South)), StringComparison.Ordinal);
    }

    [Fact] // SAF-12-AC3 (API half): the notice endpoint answers the notice at Plant 1 (pack on) and 404 at Plant 2 (pack off), with the same body as an unknown site
    public async Task SAF12_AC3_GivenPackOnlyAtPlant1_WhenNoticesRead_ThenPlant1AnswersPlant2NotFound()
    {
        var (x, _, packId) = await NoticePackAsync("ac3", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(x, packId);
        Assert.Equal("1", R7.S(await NoticeAsync(x.AdminA, x.South), "version"));
        var unknown = await Run5.Inv.NotFoundBodyAsync(await NoticesAsync(x.AdminA, Guid.CreateVersion7()), "notices of an unknown site");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await NoticesAsync(x.AdminA, x.Main), "notices at Plant 2 (pack off)"));
        await R9Calc.RefusedAsync(await NoticesAsync(new ApiClient(Host(fx)), x.South), 401, null, null, "notices without a session");
    }

    [Fact] // SAF-12-AC4: with the pack_switch.changed audit row forced to fail the switch-on fails and app.pack_switch is unchanged; on success exactly one pack_switch.changed row exists
    public async Task SAF12_AC4_GivenAuditWriterFails_WhenSwitchedOn_ThenRolledBackThenOneRow()
    {
        var (x, _, packId) = await NoticePackAsync("ac4", Utc(2027, 2, 1, 15, 15));
        var rows = await R7.SwitchRowsAsync(fx, x.Org, packId);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, SwitchChanged,
            () => SwitchAsync(x.AdminA, packId, "on", x.South, Plant1Reason, Confirmation(NoticeCode, 1)));
        Assert.False(res.IsSuccessStatusCode, "the switch-on fails when its audit row cannot be written");
        Assert.Equal(rows, await R7.SwitchRowsAsync(fx, x.Org, packId));
        Now = Utc(2027, 2, 1, 15, 20);
        await OnAtPlant1Async(x, packId);
        Assert.Single(await AuditRowsAsync(fx, x.Org, SwitchChanged, packId));
    }

    [Fact] // SAF-12-AC5: Bravo's administrator confirming for Alpha's switch id (and for the pack, off at Bravo) answers the unknown-id 404; an Alpha user without Plant 2 reads the Plant 2 notices as the unknown-site 404; NC1 Alpha's administrator confirms (200), NC2 the Alpha user reads Plant 1's notice (200)
    public async Task SAF12_AC5_GivenOtherOrganizationAndOutOfSiteUser_WhenConfirmingOrReading_ThenNotFoundWithControls()
    {
        var (alpha, pack, packId) = await NoticePackAsync("ac5a", Utc(2027, 2, 1, 15, 15));
        var bravo = await OrgAsync(fx, "ac5b", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(alpha, packId);
        await R9Calc.OkAsync(await SwitchAsync(alpha.AdminA, packId, "on", alpha.Main, "Plant 2 too (QA)", Confirmation(NoticeCode, 1)), "Plant 2 on");
        var alphaSwitch = Guid.Parse(Assert.Single(await OpenRowsAsync(fx, alpha.Org, packId, alpha.South)).Split('|')[0]);
        await LoadedAsync("notice_v2.pack.json", pack);
        Now = Utc(2027, 6, 2, 15);

        var unknown = await Run5.Inv.NotFoundBodyAsync(await ConfirmAsync(bravo.AdminA, Guid.CreateVersion7(), NoticeCode, 2, bravo.South), "confirm for an unknown id");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await ConfirmAsync(bravo.AdminA, alphaSwitch, NoticeCode, 2, alpha.South), "Bravo confirms for Alpha's switch id"));
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await ConfirmAsync(bravo.AdminA, packId, NoticeCode, 2, bravo.South), "Bravo confirms a pack that is off at Bravo"));
        Assert.Empty(await AuditByActionAsync(fx, bravo.Org, NoticeConfirmed));

        // SouthTech has Plant 1 (South) only: Plant 2's notices are the unknown-site 404; NC2: Plant 1 reads 200
        var unknownSite = await Run5.Inv.NotFoundBodyAsync(await NoticesAsync(alpha.SouthTech, Guid.CreateVersion7()), "notices of an unknown site");
        Assert.Equal(unknownSite, await Run5.Inv.NotFoundBodyAsync(await NoticesAsync(alpha.SouthTech, alpha.Main), "Plant 2 notices read without Plant 2"));
        Assert.Equal("2", R7.S(await NoticeAsync(alpha.SouthTech, alpha.South), "version"));
        // NC1
        await R9Calc.OkAsync(await ConfirmAsync(alpha.AdminA, packId, NoticeCode, 2, alpha.South), "Alpha confirms version 2 (NC1)");
    }

    [Fact] // SAF-12-AC6: pack on since 2027-02-01; content version 2 brings notice version 2 effective 2027-06-01: on 2027-05-31 (Chicago) version 1 is still in force; on 2027-06-02 version 2 is answered, the pack is still active (never blocks); Dana confirms: one config.packnotice.confirmed naming version 2; the same confirmation again adds nothing; confirming the old version is stale
    public async Task SAF12_AC6_GivenNewerNoticeVersion_WhenEffective_ThenReconfirmNeverBlocks()
    {
        var (x, pack, packId) = await NoticePackAsync("ac6", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(x, packId);
        await LoadedAsync("notice_v2.pack.json", pack);

        Now = Utc(2027, 6, 1, 4, 59); // 2027-05-31 23:59 CDT
        Assert.Equal("1", R7.S(await NoticeAsync(x.AdminA, x.South), "version"));
        Now = Utc(2027, 6, 2, 14);
        Assert.Equal("2", R7.S(await NoticeAsync(x.AdminA, x.South), "version"));
        Assert.Contains(pack, await ActiveTextAsync(x.AdminA, x.South), StringComparison.Ordinal); // never blocks use of the pack

        await R9Calc.RefusedAsync(await ConfirmAsync(x.AdminA, packId, NoticeCode, 1, x.South), 422, VersionStale, null, "confirming the old version");
        await R9Calc.OkAsync(await ConfirmAsync(x.AdminA, packId, NoticeCode, 2, x.South), "Dana confirms version 2");
        var confirmed = Assert.Single(await AuditRowsAsync(fx, x.Org, NoticeConfirmed, packId));
        Assert.Matches("\"version\"\\s*:\\s*2\\b", confirmed);
        Assert.Contains($"|{x.AdminAId}|", confirmed, StringComparison.Ordinal);
        await R9Calc.OkAsync(await ConfirmAsync(x.AdminA, packId, NoticeCode, 2, x.South), "the same confirmation again (replay)");
        Assert.Single(await AuditRowsAsync(fx, x.Org, NoticeConfirmed, packId));
    }

    [Fact] // SAF-12-AC6 checklist: confirm without the verb (configuration.edit) is 403; without a session 401; a missing code or version is 422; a notice code the pack does not have answers 404 (unknown-pack body)
    public async Task SAF12_AC6_GivenBadConfirmRequests_WhenSent_ThenRefused()
    {
        var (x, pack, packId) = await NoticePackAsync("ac6neg", Utc(2027, 2, 1, 15, 15));
        await OnAtPlant1Async(x, packId);
        await LoadedAsync("notice_v2.pack.json", pack);
        Now = Utc(2027, 6, 2, 15);
        await R9Calc.RefusedAsync(await ConfirmAsync(x.SouthTech, packId, NoticeCode, 2, x.South), 403, null, null, "a technician confirms");
        await R9Calc.RefusedAsync(await ConfirmAsync(new ApiClient(Host(fx)), packId, NoticeCode, 2, x.South), 401, null, null, "no session");
        await R9Calc.RefusedAsync(await x.AdminA.PostAsync($"{PacksApi}/{packId}/notices/confirm", new { siteId = x.South }), 422, null, null, "no code or version");
        Assert.Equal(await Run5.Inv.NotFoundBodyAsync(await ConfirmAsync(x.AdminA, Guid.CreateVersion7(), NoticeCode, 2, x.South), "unknown pack"),
            await Run5.Inv.NotFoundBodyAsync(await ConfirmAsync(x.AdminA, packId, "no_such_notice", 2, x.South), "unknown notice code"));
        Assert.Empty(await AuditRowsAsync(fx, x.Org, NoticeConfirmed, packId));
    }

    [Fact] // A1 concurrency: two administrators switch the pack on at Plant 1 at the same instant with the confirmation: one open row on, one pack_switch.changed, never a server error
    public async Task SAF12_Concurrency_GivenTwoSwitchOns_WhenSimultaneous_ThenOneRowOneAudit()
    {
        var (x, _, packId) = await NoticePackAsync("conc", Utc(2027, 2, 1, 15, 15));
        var results = await Task.WhenAll(
            Task.Run(() => SwitchAsync(x.AdminA, packId, "on", x.South, Plant1Reason, Confirmation(NoticeCode, 1))),
            Task.Run(() => SwitchAsync(x.AdminB, packId, "on", x.South, "Plant 1 runs lockout on presses (second admin)", Confirmation(NoticeCode, 1))));
        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"never a server error: {(int)r.StatusCode}"));
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Contains("|on|", Assert.Single(await OpenRowsAsync(fx, x.Org, packId, x.South)), StringComparison.Ordinal);
        Assert.Single(await AuditRowsAsync(fx, x.Org, SwitchChanged, packId));
    }
}
