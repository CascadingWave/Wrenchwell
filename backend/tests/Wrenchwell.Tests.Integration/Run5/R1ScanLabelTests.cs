using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-08 (part and bin labels, scan resolve): GET /inventory/scan/resolve?code= answers a part (P-...) or a bin (B-...); unknown,
/// other-organization and no-permission codes answer 404 with the identical body; POST /inventory/labels renders self-contained HTML with a QR
/// SVG (aria-label "QR code") and a Code 128 SVG (aria-label "Barcode") carrying only the opaque short code (contract 4; no print record, F9).
/// Short codes are read from the database (app.part.short_code, app.stock_location.short_code). Red until the module exists.
/// </summary>
public sealed class R1ScanLabelTests(TestDatabase fx)
{
    private Task<Ctx> CtxAsync() => Inv.CtxAsync(fx, "scan");

    private Task<string> PartCodeAsync(Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT short_code FROM app.part WHERE id = @p", ("p", part)));

    private Task<string> BinCodeAsync(Guid org, Guid bin) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT short_code FROM app.stock_location WHERE id = @b", ("b", bin)));

    private static Task<HttpResponseMessage> ResolveAsync(ApiClient c, string code) => c.GetAsync($"{Scan}?code={Uri.EscapeDataString(code)}");

    [Fact] // INV-08-AC2/AC3: a P- code resolves to the part (kind part, id, partNumber); a B- code to the bin (kind bin, storeroom and bin code, site); repeatable read-only
    public async Task INV08_AC2_AC3_GivenPartAndBinCodes_WhenResolved_ThenPartAndBin()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var pCode = await PartCodeAsync(x.Org, part);
        var bCode = await BinCodeAsync(x.Org, bin);
        Assert.StartsWith("P-", pCode, StringComparison.Ordinal);
        Assert.StartsWith("B-", bCode, StringComparison.Ordinal);
        var store = await x.StoreroomAAsync(fx);

        var p = await OkAsync(await ResolveAsync(store.Client, pCode), "resolve part");
        Assert.Equal("part", (string?)p["kind"]);
        Assert.Equal(part, Id(p));
        Assert.Equal((string)(await GetPartAsync(x.Admin, part))["partNumber"]!, (string?)p["partNumber"]);
        var again = await OkAsync(await ResolveAsync(store.Client, pCode), "resolve part again");
        Assert.Equal(p.ToJsonString(), again.ToJsonString());

        var b = await OkAsync(await ResolveAsync(store.Client, bCode), "resolve bin");
        Assert.Equal("bin", (string?)b["kind"]);
        Assert.Equal(bin, Id(b));
        Assert.Equal("MAIN", ((string?)b["binCode"])?.ToUpperInvariant());
        Assert.Equal(x.SiteA.ToString(), (string?)b["siteId"]);
    }

    [Fact] // INV-08-AC4: a made-up code, another organization's code and a valid code by a user without inventory.view all answer 404 with the identical body
    public async Task INV08_AC4_GivenUnknownOtherOrgAndNoPermission_WhenResolved_ThenIdentical404()
    {
        var x = await CtxAsync();
        var y = await Inv.CtxAsync(fx, "scan-other");
        var mine = await PartAsync(x);
        var myCodes = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT short_code FROM app.part"))).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // a code of organization B that A does not also hold (both organizations number from P-000001)
        string? foreign = null;
        for (var i = 0; i < 40 && foreign is null; i++)
        {
            var code = await PartCodeAsync(y.Org, await PartAsync(y));
            if (!myCodes.Contains(code)) foreign = code;
        }

        Assert.NotNull(foreign);
        var noView = await x.RoleUserAsync(fx, "noinventory", "assets.view");

        var unknown = await NotFoundBodyAsync(await ResolveAsync(x.Admin, "P-987654"), "unknown code");
        Assert.Equal(unknown, await NotFoundBodyAsync(await ResolveAsync(x.Admin, foreign!), "other org code"));
        // INV-08-AC4 asks 404 for a caller without inventory.view; contract 4 puts .Requires(inventory, view) on the route (403 from the
        // permission filter). Both are accepted here (ambiguity flagged to the Developer); a 404 must then be the identical body.
        var noViewRes = await ResolveAsync(noView.Client, await PartCodeAsync(x.Org, mine));
        if (noViewRes.StatusCode == HttpStatusCode.Forbidden) Assert.DoesNotContain("partNumber", await noViewRes.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        else Assert.Equal(unknown, await NotFoundBodyAsync(noViewRes, "no inventory.view"));
        Assert.Equal(unknown, await NotFoundBodyAsync(await ResolveAsync(x.Admin, "B-987654"), "unknown bin code"));
    }

    [Fact] // INV-08-AC5: a Retired part's code still resolves (status retired)
    public async Task INV08_AC5_GivenRetiredPart_WhenResolved_ThenOpensWithRetiredStatus()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        await OkAsync(await TransitionAsync(x.Admin, part, "retire"), "retire");

        var p = await OkAsync(await ResolveAsync(x.Admin, await PartCodeAsync(x.Org, part)), "resolve retired");
        Assert.Equal("retired", (string?)p["status"]);
    }

    [Fact] // INV-08-AC1/AC6: labels for a part (3 copies) and a bin: self-contained HTML with QR and Code 128 SVGs, the part number and the short codes; no UUID or org id; no external call
    public async Task INV08_AC1_AC6_GivenPartAndBin_WhenLabelsRendered_ThenQrAndCode128WithShortCodesOnly()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var number = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;
        var pCode = await PartCodeAsync(x.Org, part);
        var bCode = await BinCodeAsync(x.Org, bin);

        var body = await OkAsync(await x.Admin.PostAsync(Inv.Labels, new { partIds = new[] { part }, binIds = new[] { bin }, formatId = (Guid?)null, copies = 3 }), "labels");
        Assert.StartsWith("text/html", (string?)body["contentType"], StringComparison.Ordinal);
        var html = (string?)body["content"] ?? string.Empty;

        Assert.Contains("aria-label=\"QR code\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Barcode\"", html, StringComparison.Ordinal);
        Assert.Contains(number, html, StringComparison.Ordinal);
        Assert.Contains(pCode, html, StringComparison.Ordinal);
        Assert.Contains(bCode, html, StringComparison.Ordinal);
        Assert.DoesNotContain(part.ToString(), html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.Org.ToString(), html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("(?i)(src|href)=\"https?://", html);
        Assert.False(string.IsNullOrEmpty((string?)body["zpl"]), "a ZPL rendering is returned");
    }

    [Fact] // contract 4: a label request with nothing selected is 422 nothing_selected
    public async Task INV08_AC1_GivenNothingSelected_WhenLabelsRequested_Then422NothingSelected()
    {
        var x = await CtxAsync();
        await RefusedAsync(await x.Admin.PostAsync(Inv.Labels, new { partIds = Array.Empty<Guid>(), binIds = Array.Empty<Guid>(), formatId = (Guid?)null, copies = 1 }),
            422, "nothing_selected", "nothing selected");
    }

    [Fact] // INV-08-AC8: a user without inventory.view gets 403 for the label print view
    public async Task INV08_AC8_GivenNoInventoryView_WhenLabelsRequested_Then403()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var noView = await x.RoleUserAsync(fx, "noinventory", "assets.view");
        await StatusAsync(await noView.Client.PostAsync(Inv.Labels, new { partIds = new[] { part }, binIds = Array.Empty<Guid>(), formatId = (Guid?)null, copies = 1 }),
            HttpStatusCode.Forbidden, "labels without inventory.view");
    }

    [Fact] // INV-08-AC6: two organizations may hold the same part number with different opaque codes; codes are unique per organization
    public async Task INV08_AC6_GivenSamePartNumberInTwoOrgs_WhenCodesRead_ThenOpaqueAndUniquePerOrg()
    {
        var x = await CtxAsync();
        var y = await Inv.CtxAsync(fx, "scan-other");
        var number = Unique("SHARED");
        var a = await PartAsync(x, number: number);
        var b = await PartAsync(y, number: number);

        var ca = await PartCodeAsync(x.Org, a);
        var cb = await PartCodeAsync(y.Org, b);
        Assert.DoesNotContain(number, ca, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("^P-[0-9A-Z]+$", ca);
        Assert.Matches("^P-[0-9A-Z]+$", cb);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) - count(DISTINCT short_code) FROM app.part"));
    }
}
