using System.Globalization;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 1 (QA31; head 280d968f): code_review_r1_280d968f.json finding 6 under the Developer disposition CR1-6
/// (nit). Re-read on disk at the head: ExportService.ListAsync (:554-569) skips the "audit packet requested by me" SQL filter for an all-sites
/// exporter, BUT every listed manifest then passes VisibleAsync (:565), which answers an audit packet to its requester only (:301). The review's
/// scenario (a colleague's packet listed, then a 404 on open) is therefore NOT reproduced: these cases are guards that pin the rule the fix
/// keeps. (Residual noted, not pinned: the SQL Take(200) runs before the VisibleAsync filter, so 200 newer colleague packets would push the
/// caller's own older exports off the list - a list-completeness effect, not a disclosure; reported to the Developer.)
/// QA contract:
/// X6a. (guard, the review's scenario) Bea (Administrator, records.export on all sites) requests an audit packet; Alex (Administrator, all sites)
///      lists GET /exports: Bea's packet is absent; its detail and download answer the unknown-export 404 body.
/// X6b. (guard, sibling) Bea lists her own packet; filtered by kind=audit_packet too.
/// X6c. (guard, cross-org) Bravo's administrator lists no Alpha packet and gets the unknown-export 404 on its id.
/// Synthetic data; R12Pack.OrgAsync organization at 2027-03-01 (fixed on R9Clk).
/// </summary>
public sealed class CR1ExportListTests(TestDatabase fx)
{
    private static Task<HttpResponseMessage> PacketAsync(ApiClient c) =>
        R9Calc.OpPostAsync(c, R2Pack.Exports, new
        {
            kind = "audit_packet", from = Now.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            formats = new[] { "electronic" },
        });

    private static async Task<string> ListTextAsync(ApiClient c, string who, string? kind = null)
    {
        var res = await c.GetAsync(kind is null ? R2Pack.Exports : $"{R2Pack.Exports}?kind={kind}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{who}: GET /exports answers 200 (set-up premise): {(int)res.StatusCode} {text}");
        return text;
    }

    private static async Task<Guid> BeaPacketAsync(R9Calc.Ctx x) => R9Calc.Id(await R9Calc.OkAsync(await PacketAsync(x.AdminB), "Bea requests an audit packet"));

    [Fact] // X6a (guard, review scenario not reproduced): Alex (all-sites exporter) does not list Bea's audit packet; detail and download are the unknown-export 404
    public async Task CR1_6_GivenColleaguesAuditPacket_WhenAllSitesExporterLists_ThenAbsentAnd404()
    {
        var x = await R12Pack.OrgAsync(fx, "cr16a", R12Rec.Mar1);
        var packet = await BeaPacketAsync(x);
        Assert.DoesNotContain(packet.ToString(), await ListTextAsync(x.AdminA, "Alex"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(packet.ToString(), await ListTextAsync(x.AdminA, "Alex (kind audit_packet)", "audit_packet"), StringComparison.OrdinalIgnoreCase);
        var random = Guid.CreateVersion7();
        Assert.Equal(await R12Rec.NotFoundAsync(await x.AdminA.GetAsync($"{R2Pack.Exports}/{random}"), "detail of a random export"),
            await R12Rec.NotFoundAsync(await x.AdminA.GetAsync($"{R2Pack.Exports}/{packet}"), "detail of Bea's packet"));
        Assert.Equal(await R12Rec.NotFoundAsync(await x.AdminA.GetAsync($"{R2Pack.Exports}/{random}/download"), "download of a random export"),
            await R12Rec.NotFoundAsync(await x.AdminA.GetAsync($"{R2Pack.Exports}/{packet}/download"), "download of Bea's packet"));
    }

    [Fact] // X6b (guard, sibling): Bea lists her own audit packet (all kinds and kind=audit_packet)
    public async Task CR1_6_Sibling_GivenOwnAuditPacket_WhenRequesterLists_ThenListed()
    {
        var x = await R12Pack.OrgAsync(fx, "cr16b", R12Rec.Mar1);
        var packet = await BeaPacketAsync(x);
        Assert.Contains(packet.ToString(), await ListTextAsync(x.AdminB, "Bea"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(packet.ToString(), await ListTextAsync(x.AdminB, "Bea (kind audit_packet)", "audit_packet"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X6c (guard, cross-org): Bravo's administrator lists no Alpha packet and gets the unknown-export 404 on its id
    public async Task CR1_6_CrossOrg_GivenAlphaPacket_WhenBravoLists_ThenAbsentAnd404()
    {
        var x = await R12Pack.OrgAsync(fx, "cr16x", R12Rec.Mar1);
        var packet = await BeaPacketAsync(x);
        var b = await R12Pack.OrgAsync(fx, "cr16x-b", R12Rec.Mar1);
        Assert.DoesNotContain(packet.ToString(), await ListTextAsync(b.AdminA, "Bravo"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{R2Pack.Exports}/{Guid.CreateVersion7()}"), "Bravo: a random export"),
            await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{R2Pack.Exports}/{packet}"), "Bravo: Alpha's packet"));
    }
}
