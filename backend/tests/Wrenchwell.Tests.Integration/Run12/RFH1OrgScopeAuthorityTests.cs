using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster H, R4 delta item 1 (QA25, red first; head 9ffcec86): work\fixitems_r4b.txt "R4 delta review" item 1 (LOW-MEDIUM, RS
/// roles, scope of authority) under ruling F883. POST /packs/{id}/notices/confirm with siteId null and POST /packs/{id}/switch with scope
/// organization are routed by Requires(configuration.edit) at ANY site, and neither service checks an all-sites grant, so a person holding
/// configuration.edit at ONE site records an organization-wide applicability notice confirmation or switches a pack for the whole organization.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// H1a. Sam (configuration.view and configuration.edit at Plant 1 = x.South only) confirming the organization-wide notice (siteId null) is
///      refused 403 (code not asserted: the existing ForbiddenException code) with exactly ONE refusal audit row - the API pipeline's
///      security.access_denied - and no config.packnotice.confirmed row.
/// H1b. Sam switching the pack ON at organization scope (with the notice confirmed) is refused 403 with exactly one security.access_denied row:
///      no open organization switch row, no pack_switch.changed row.
/// H1c. Siblings (guards): administrator A (all sites) confirms the organization notice (200, one config.packnotice.confirmed with site null)
///      and switches at organization scope (200); Sam confirms the notice for Plant 1 (siteId x.South, 200) and switches the pack at Plant 1
///      (site scope, 200 - SAF-13 AC4 unchanged).
/// H1d. Cross-organization: Bravo's one-site administrator switching the same (platform) pack on at Bravo's organization scope is refused 403
///      and Alpha's switch rows and confirmations are unchanged.
/// Synthetic data only; the R1b notice fixture pack (fresh code per test, notice energy_control_applicability v1 from 2027-01-01, v2 from
/// 2027-06-01); fixed dates through R9Clk (America/Chicago sites).
/// </summary>
public sealed class RFH1OrgScopeAuthorityTests(TestDatabase fx)
{
    private const string AccessDenied = "security.access_denied";
    private static readonly string[] OneSiteVerbs = ["configuration.view", "configuration.edit"];

    private sealed record Org(R9Calc.Ctx X, string Pack, Guid PackId, R2Pack.Person Sam);

    /// <summary>A fresh organization on 2027-02-01 with the notice pack loaded (v1 and, when <paramref name="orgOn"/>, switched on org-wide by administrator A, then v2 loaded and Now 2027-06-02) and Sam (Plant 1 only).</summary>
    private async Task<Org> OrgAsync(string key, bool orgOn)
    {
        var pack = NewCode();
        await LoadedAsync("notice_v1.pack.json", pack);
        var x = await R12Pack.OrgAsync(fx, key, Utc(2027, 2, 1, 15, 15));
        var packId = await PackIdAsync(fx, pack);
        var sam = await R4P.PersonAsync(fx, x, "Sam", [x.South], OneSiteVerbs);
        if (orgOn)
        {
            await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", null, "Whole organization runs lockout (QA)", Confirmation(NoticeCode, 1)), "set-up: on at organization scope");
            await LoadedAsync("notice_v2.pack.json", pack);
            Now = Utc(2027, 6, 2, 15);
        }

        return new Org(x, pack, packId, sam);
    }

    private async Task OneDeniedAsync(Guid org, long seq, string what)
    {
        var rows = await R12Rec.AuditSinceAsync(fx, org, seq);
        Assert.True(rows.Count(r => r.StartsWith(AccessDenied + "|", StringComparison.Ordinal)) == 1, $"{what}: exactly one {AccessDenied} row: {string.Join(" || ", rows)}");
        Assert.DoesNotContain(rows, r => r.StartsWith(NoticeConfirmed + "|", StringComparison.Ordinal) || r.StartsWith(SwitchChanged + "|", StringComparison.Ordinal));
    }

    // ================================================================================= H1a, H1b (red)

    [Fact] // H1a (red): Sam (configuration.edit at Plant 1 only) confirms the organization-wide notice v2 (siteId null) -> 403, one security.access_denied row, no config.packnotice.confirmed (today 200 and a confirmation)
    public async Task H1_GivenOneSiteAdministrator_WhenOrganizationNoticeConfirmed_Then403OneRefusalRow()
    {
        var o = await OrgAsync("rfh1a", orgOn: true);
        var seq = await R12Rec.SeqAsync(fx, o.X.Org);
        await R9Calc.RefusedAsync(await ConfirmAsync(o.Sam.Client, o.PackId, NoticeCode, 2, null), 403, null, null, "a one-site administrator confirms the organization notice");
        await OneDeniedAsync(o.X.Org, seq, "organization notice confirmation");
        Assert.Empty(await AuditRowsAsync(fx, o.X.Org, NoticeConfirmed, o.PackId));
    }

    [Fact] // H1b (red): Sam switches the pack on at organization scope with the notice confirmed -> 403, one security.access_denied row, no organization row, no pack_switch.changed (today 200 and the pack on org-wide)
    public async Task H1_GivenOneSiteAdministrator_WhenOrganizationSwitchOn_Then403NothingWritten()
    {
        var o = await OrgAsync("rfh1b", orgOn: false);
        var seq = await R12Rec.SeqAsync(fx, o.X.Org);
        await R9Calc.RefusedAsync(await SwitchAsync(o.Sam.Client, o.PackId, "on", null, "Sam turns lockout on everywhere (QA)", Confirmation(NoticeCode, 1)), 403, null, null,
            "a one-site administrator switches at organization scope");
        await OneDeniedAsync(o.X.Org, seq, "organization switch");
        Assert.Empty(await OpenRowsAsync(fx, o.X.Org, o.PackId, null));
        Assert.Empty(await AuditRowsAsync(fx, o.X.Org, SwitchChanged, o.PackId));
    }

    [Fact] // H1b (red): with the pack on org-wide (administrator A), Sam switches it OFF at organization scope -> 403, one refusal row, the organization row still on
    public async Task H1_GivenOneSiteAdministrator_WhenOrganizationSwitchOff_Then403StaysOn()
    {
        var o = await OrgAsync("rfh1c", orgOn: true);
        var seq = await R12Rec.SeqAsync(fx, o.X.Org);
        await R9Calc.RefusedAsync(await SwitchAsync(o.Sam.Client, o.PackId, "off", null, "Sam turns lockout off everywhere (QA)"), 403, null, null, "a one-site administrator switches off org-wide");
        await OneDeniedAsync(o.X.Org, seq, "organization switch off");
        Assert.Contains("|on|", Assert.Single(await OpenRowsAsync(fx, o.X.Org, o.PackId, null)), StringComparison.Ordinal);
    }

    // ================================================================================= H1c siblings (guards)

    [Fact] // H1c sibling (guard): administrator A (all sites) confirms the organization notice v2 -> 200, one config.packnotice.confirmed with no site
    public async Task H1_Sibling_GivenAllSitesAdministrator_WhenOrganizationNoticeConfirmed_ThenConfirmed()
    {
        var o = await OrgAsync("rfh1s", orgOn: true);
        await R9Calc.OkAsync(await ConfirmAsync(o.X.AdminA, o.PackId, NoticeCode, 2, null), "administrator A confirms the organization notice");
        Assert.StartsWith("|", Assert.Single(await AuditRowsAsync(fx, o.X.Org, NoticeConfirmed, o.PackId)), StringComparison.Ordinal);
    }

    [Fact] // H1c sibling (guard): Sam confirms the notice v2 for Plant 1 (siteId x.South) -> 200; Sam switches a second fresh pack on at Plant 1 (site scope) -> 200 (SAF-13 AC4 unchanged)
    public async Task H1_Sibling_GivenOneSiteAdministrator_WhenOwnSiteConfirmedAndSwitched_ThenAccepted()
    {
        var o = await OrgAsync("rfh1t", orgOn: true);
        await R9Calc.OkAsync(await ConfirmAsync(o.Sam.Client, o.PackId, NoticeCode, 2, o.X.South), "Sam confirms for Plant 1");
        var second = NewCode();
        await LoadedAsync("notice_v1.pack.json", second);
        var secondId = await PackIdAsync(fx, second);
        await R9Calc.OkAsync(await SwitchAsync(o.Sam.Client, secondId, "on", o.X.South, "Plant 1 runs lockout (QA)", Confirmation(NoticeCode, 1)), "Sam switches at Plant 1");
        Assert.Contains("|on|", Assert.Single(await OpenRowsAsync(fx, o.X.Org, secondId, o.X.South)), StringComparison.Ordinal);
    }

    [Fact] // H1c sibling (guard): administrator A switches a fresh pack on at organization scope -> 200, the organization row on
    public async Task H1_Sibling_GivenAllSitesAdministrator_WhenOrganizationSwitchOn_ThenOn()
    {
        var o = await OrgAsync("rfh1u", orgOn: false);
        await R9Calc.OkAsync(await SwitchAsync(o.X.AdminA, o.PackId, "on", null, "Whole organization (QA)", Confirmation(NoticeCode, 1)), "administrator A switches org-wide");
        Assert.Contains("|on|", Assert.Single(await OpenRowsAsync(fx, o.X.Org, o.PackId, null)), StringComparison.Ordinal);
    }

    // ================================================================================= H1d cross-organization

    [Fact] // H1d cross-org (red): Bravo's one-site administrator switching the same pack on at Bravo's organization scope -> 403; Alpha's organization row and confirmations unchanged
    public async Task H1_CrossOrg_GivenBravoOneSiteAdministrator_WhenOrganizationSwitchOn_ThenRefusedAlphaUnchanged()
    {
        var o = await OrgAsync("rfh1x", orgOn: true);
        var alphaRows = await OpenRowsAsync(fx, o.X.Org, o.PackId, null);
        var alphaConfirmed = await AuditRowsAsync(fx, o.X.Org, NoticeConfirmed, o.PackId);
        var bravo = await R12Pack.OrgAsync(fx, "rfh1x-b", Now);
        var bSam = await R4P.PersonAsync(fx, bravo, "BSam", [bravo.South], OneSiteVerbs);
        await R9Calc.RefusedAsync(await SwitchAsync(bSam.Client, o.PackId, "on", null, "Bravo one-site admin (QA)", Confirmation(NoticeCode, 2)), 403, null, null,
            "Bravo's one-site administrator switches org-wide");
        Assert.Empty(await OpenRowsAsync(fx, bravo.Org, o.PackId, null));
        Assert.Equal(alphaRows, await OpenRowsAsync(fx, o.X.Org, o.PackId, null));
        Assert.Equal(alphaConfirmed, await AuditRowsAsync(fx, o.X.Org, NoticeConfirmed, o.PackId));
    }
}
