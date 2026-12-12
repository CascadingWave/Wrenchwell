using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-39 QR deep link (AC1, AC2, AC3, AC5; spec 7.10; F127): GET /work-orders/by-code/{code} resolves the opaque 12-character
/// code inside the caller's organization and sites; everything else is the same 404 qr_not_found (no existence oracle). Assumption H11
/// (R7aQa). AC4 (sign in, then land on the order) is the E2E's.
/// </summary>
public sealed class QrLinkTests(TestDatabase fx)
{
    [Fact] // WOM-39-AC1/AC2: the order's code resolves to that order; the code is opaque (12 URL-safe characters, never the number, title or organization)
    public async Task WOM39_AC1_AC2_GivenOrderCode_WhenResolved_ThenThatOrderAndCodeOpaque()
    {
        var x = await SetupAsync(fx, "r7a-qr-ac1");
        var (wo, view) = await OrderInAsync(fx, x, "approved");
        var code = (string)view["qrCode"]!;

        Assert.Matches(new Regex("^[A-Za-z0-9_-]{12}$"), code);
        var number = (string)view["number"]!;
        Assert.DoesNotContain(number, code, StringComparison.OrdinalIgnoreCase);
        // Run 7 CO-R7-4 (disclosed test fix): the one-digit check (the number's digits without leading zeros, "1" for WO-000001) was the flake
        // (a random code holds one given digit about 17 percent of the time); replaced by the structural check (full digit run, shape, org code)
        Wrenchwell.Tests.Integration.Run7.QrOpacity.AssertOpaque([(code, number)], x.O.Org.Code);
        Assert.DoesNotContain(x.O.Org.Code, code, StringComparison.OrdinalIgnoreCase);

        var hit = await OkAsync(await ByCodeAsync(x.Admin, code), "resolve by code");
        Assert.Equal(wo, Id(hit));
        Assert.Equal("approved", (string?)hit["status"]);
    }

    [Fact] // WOM-39-AC3: organization B, an out-of-site user, an unknown code and a malformed code all get the same 404 qr_not_found body
    public async Task WOM39_AC3_GivenOtherOrgOutOfSiteUnknownMalformed_WhenResolved_ThenSame404()
    {
        var x = await SetupAsync(fx, "r7a-qr-ac3");
        var b = await SetupAsync(fx, "r7a-qr-ac3-b");
        var (wo, view) = await OrderInAsync(fx, x, "approved", NewWo(x, type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var code = (string)view["qrCode"]!;
        var limited = await R3bQa.UserAsync(fx, x, "TEC", "r7aqrl", x.O.Org.SiteId);

        var bodies = new List<string>();
        foreach (var (client, text, what) in new[] { (b.Admin, code, "organization B"), (limited.Client, code, "out of site"), (x.Admin, "ZZZZZZZZZZZZ", "unknown"), (x.Admin, "WO-0001", "malformed") })
        {
            var json = await RefusedAsync(await ByCodeAsync(client, text), HttpStatusCode.NotFound, QrNotFound, what);
            var body = json?.ToJsonString() ?? string.Empty;
            Assert.DoesNotContain(wo.ToString(), body, StringComparison.Ordinal);
            Assert.DoesNotContain((string)view["number"]!, body, StringComparison.Ordinal);
            bodies.Add(Regex.Replace(body, "\"(traceId|requestId|reference|instance)\":\"[^\"]*\"", string.Empty));
        }

        Assert.Single(bodies.Distinct(StringComparer.Ordinal)); // no hint which case it was
    }

    [Fact] // WOM-39-AC3: a signed-in user without work_orders.view gets a refusal with no content (403), audited workorders.workorder.access_refused; no session 401
    public async Task WOM39_AC3_GivenNoView_WhenResolved_Then403AndAccessRefusedAudited()
    {
        var x = await SetupAsync(fx, "r7a-qr-noview");
        var (wo, view) = await OrderInAsync(fx, x, "approved");
        var requester = await R3bQa.UserAsync(fx, x, "REQ", "r7aqrq");
        var before = await OrgAuditAsync(fx, x.Org, AccessRefused);

        var res = await ByCodeAsync(requester.Client, (string)view["qrCode"]!);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var body = await BodyAsync(res);
        Assert.DoesNotContain((string)view["number"]!, body, StringComparison.Ordinal);
        Assert.DoesNotContain(wo.ToString(), body, StringComparison.Ordinal);
        Assert.Equal(before + 1, await OrgAuditAsync(fx, x.Org, AccessRefused));

        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Base}/by-code/{(string)view["qrCode"]!}")).StatusCode);
    }

    [Fact] // WOM-39-AC5 / spec 9.2 rule 8: a Closed order resolves with its Closed status and no execute transition; a Cancelled one likewise
    public async Task WOM39_AC5_GivenClosedAndCancelledOrders_WhenResolved_ThenStatusFirstAndNoExecute()
    {
        var c = await R6bQa.ClosedAsync(fx, "r7a-qr-ac5");
        var x = c.X;
        var (cancelled, cview) = await OrderInAsync(fx, x, "cancelled");

        foreach (var (wo, status) in new[] { (c.Wo, "closed"), (cancelled, "cancelled") })
        {
            var code = await QrCodeAsync(x.Admin, wo);
            var hit = await OkAsync(await ByCodeAsync(c.Tec.Client, code), $"resolve {status}");
            Assert.Equal(wo, Id(hit));
            Assert.Equal(status, (string?)hit["status"]);
            var full = await ViewAsync(c.Tec.Client, wo);
            Assert.DoesNotContain("start", Allowed(full));
            Assert.DoesNotContain("complete", Allowed(full));
        }
    }
}
