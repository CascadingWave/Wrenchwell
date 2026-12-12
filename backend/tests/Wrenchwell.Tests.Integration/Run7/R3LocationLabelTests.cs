using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Labels;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-3 location labels (shrunk: assets, parts and bins already print), red first. Seams: POST /labels/locations/preview
/// {locationIds, formatId} answers {labels:[...]} (one per printable location, each carrying name, path, shortCode and the QR payload) and
/// lists a location a Code 128 format cannot print with the reason "No short code"; POST /labels/locations/print {locationIds, formatId,
/// copies, output html | zpl} answers {contentType, fileName, content}; one labels.location.printed audit row per print (ids and counts,
/// never names); no print-record row; copies 1 to 20 and at most 500 ids answer 422 (ValidationException style, Gate 3). The QR payload
/// is {PublicBaseUrl}/locations/{id}; the base URL is set on a dedicated host (LabelOptions post-configured) because the default test host
/// has none. Synthetic data only.
/// </summary>
public sealed class R3LocationLabelTests(TestDatabase fx)
{
    private const string Printed = "labels.location.printed";
    private const string Base = "https://cmms.r3-labels.example.test";

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _withBase;
    private static WebApplicationFactory<Program>? _noBase;

    private WebApplicationFactory<Program> Host(bool withBase)
    {
        lock (HostGate)
        {
            _ = fx.Api;
            if (withBase)
            {
                return _withBase ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.PostConfigure<LabelOptions>(o => o.PublicBaseUrl = Base)));
            }

            return _noBase ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.PostConfigure<LabelOptions>(o => o.PublicBaseUrl = null)));
        }
    }

    private sealed record Fx(ApprovalOrg O, ApiClient Admin, Guid Coded, Guid Plain1, Guid Plain2, Guid SiteBRoom, string Code);

    private async Task<Fx> SetupAsync(string key, bool withBase = true)
    {
        var o = await R2.OrgAsync(fx, key + "-" + Hex());
        var admin = await ApiClient.SignInWithEnrolmentAsync(Host(withBase), o.Org.Code, o.Org.AdminEmail, fx.Password);
        var org = o.Org.OrgId;
        var code = "BLDG-A";
        var coded = await fx.LocationAsync(org, o.Org.SiteId, "Building A " + Hex(4));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET short_code = @c WHERE org_id = @o AND id = @i", ("c", code), ("o", org), ("i", coded)); // setup: the short code
        var plain1 = await fx.LocationAsync(org, o.Org.SiteId, "Yard north " + Hex(4));
        var plain2 = await fx.LocationAsync(org, o.Org.SiteId, "Yard south " + Hex(4));
        var siteB = await fx.CreateSiteAsync(org, "R3 Label Depot " + Hex(4), "LB" + Hex(3).ToUpperInvariant());
        var room = await fx.LocationAsync(org, siteB, "Depot room " + Hex(4));
        return new Fx(o, admin, coded, plain1, plain2, room, code);
    }

    private static Task<HttpResponseMessage> PreviewAsync(ApiClient c, IEnumerable<Guid> ids, Guid format) =>
        c.PostAsync($"{LocationLabels}/preview", new { locationIds = ids.ToArray(), formatId = format });

    private static Task<HttpResponseMessage> PrintAsync(ApiClient c, IEnumerable<Guid> ids, Guid format, int copies = 1, string output = "html") =>
        c.PostAsync($"{LocationLabels}/print", new { locationIds = ids.ToArray(), formatId = format, copies, output });

    private Task<string> NameAsync(Guid org, Guid id) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.location_node WHERE id = @i", ("i", id)));

    [Fact] // ONB-R7-3-AC1 (red): three locations (one with short code BLDG-A), base URL set: preview and print (HTML and ZPL, label-printer QR) carry name, path, the full /locations/{id} QR and the short code; ZPL has one block per label times copies; one labels.location.printed per print with the ids and no names; no print record
    public async Task ONB_R7_3_AC1_GivenThreeLocations_WhenPreviewAndPrint_ThenQrTextAndOneEvent()
    {
        var f = await SetupAsync("r3lb-ac1");
        var org = f.O.Org.OrgId;
        var ids = new[] { f.Coded, f.Plain1, f.Plain2 };
        var qr = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "qr");
        var records = await fx.CountAsync(org, "SELECT count(*) FROM app.label_print_record");
        var seq = await SeqAsync(fx, org);

        var preview = await OkAsync(await PreviewAsync(f.Admin, ids, qr), "preview");
        Assert.Equal(3, (preview["labels"] as JsonArray)?.Count);
        var text = preview.ToJsonString();
        foreach (var id in ids)
        {
            Assert.Contains($"{Base}/locations/{id}", text, StringComparison.Ordinal);
            Assert.Contains(await NameAsync(org, id), text, StringComparison.Ordinal);
        }

        Assert.Contains(f.Code, text, StringComparison.Ordinal);
        Assert.Equal(seq, await SeqAsync(fx, org)); // a preview writes nothing

        var html = await OkAsync(await PrintAsync(f.Admin, ids, qr), "print html");
        var content = (string?)html["content"] ?? string.Empty;
        Assert.Contains(await NameAsync(org, f.Plain1), content, StringComparison.Ordinal);
        Assert.Contains(f.Code, content, StringComparison.Ordinal);

        var zpl = await OkAsync(await PrintAsync(f.Admin, ids, qr, copies: 2, output: "zpl"), "print zpl");
        var z = (string?)zpl["content"] ?? string.Empty;
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(z, @"\^XA").Count);
        foreach (var id in ids) Assert.Contains($"{Base}/locations/{id}", z, StringComparison.Ordinal);

        var events = await PayloadsSinceAsync(fx, org, Printed, seq);
        Assert.Equal(2, events.Count);
        foreach (var e in events)
        {
            foreach (var id in ids) Assert.Contains(id.ToString(), e, StringComparison.OrdinalIgnoreCase);
            foreach (var id in ids) Assert.DoesNotContain(await NameAsync(org, id), e, StringComparison.Ordinal);
        }

        Assert.Equal(records, await fx.CountAsync(org, "SELECT count(*) FROM app.label_print_record"));
    }

    [Fact] // ONB-R7-3-AC2 (red): Code 128 format: the location with a short code gets the barcode, the two without are listed "No short code" (not dropped); a print where none can print is 422 labels_none_selected
    public async Task ONB_R7_3_AC2_GivenCode128_WhenPreviewed_ThenNoShortCodeListedAndNoneRefused()
    {
        var f = await SetupAsync("r3lb-ac2");
        var code128 = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "code128");
        var preview = await OkAsync(await PreviewAsync(f.Admin, [f.Coded, f.Plain1, f.Plain2], code128), "preview code 128");
        Assert.Equal(1, (preview["labels"] as JsonArray)?.Count);
        var text = preview.ToJsonString();
        Assert.Contains("No short code", text, StringComparison.Ordinal);
        Assert.Contains(f.Plain1.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(f.Plain2.ToString(), text, StringComparison.OrdinalIgnoreCase);

        var seq = await SeqAsync(fx, f.O.Org.OrgId);
        await RefusedAsync(await PrintAsync(f.Admin, [f.Plain1, f.Plain2], code128), 422, "labels_none_selected", "code 128 print with no short codes");
        Assert.Equal(0L, await AuditSinceAsync(fx, f.O.Org.OrgId, Printed, seq));
    }

    [Fact] // ONB-R7-3-AC3 (red): no base URL: a QR format prints name, path and short code text only, a notice names the missing setting, and no bare id or relative /locations path is encoded
    public async Task ONB_R7_3_AC3_GivenNoBaseUrl_WhenQrFormatUsed_ThenTextOnlyAndNotice()
    {
        var f = await SetupAsync("r3lb-ac3", withBase: false);
        var qr = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "qr");
        var preview = await OkAsync(await PreviewAsync(f.Admin, [f.Coded, f.Plain1], qr), "preview without base URL");
        var text = preview.ToJsonString();
        Assert.Contains(f.Code, text, StringComparison.Ordinal);
        Assert.Contains("PublicBaseUrl", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/locations/", text, StringComparison.Ordinal);
        foreach (var payload in Objects(preview["labels"]).Select(l => S(l, "payload")).Where(p => p is not null))
        {
            Assert.False(Guid.TryParse(payload, out _), "no bare id is encoded: " + payload);
        }

        var zpl = (string?)(await OkAsync(await PrintAsync(f.Admin, [f.Coded, f.Plain1], qr, output: "zpl"), "zpl without base URL"))["content"] ?? string.Empty;
        Assert.DoesNotContain(f.Coded.ToString(), zpl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/locations/", zpl, StringComparison.Ordinal);
    }

    [Fact] // ONB-R7-3-AC4 (red): a Site A user with labels.create and locations.view at Site A previewing or printing a list holding a Site B location gets the same 404 as a missing id, nothing audited; labels.view only is 403 on print
    public async Task ONB_R7_3_AC4_GivenSiteBLocation_WhenSiteAUserPrints_ThenSame404AndViewOnly403()
    {
        var f = await SetupAsync("r3lb-ac4");
        var org = f.O.Org.OrgId;
        var qr = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "qr");
        var siteA = await PersonAsync(fx, f.O, f.Admin, "r3lbsitea", [f.O.Org.SiteId], "labels.view", "labels.create", "locations.view");
        var viewOnly = await PersonAsync(fx, f.O, f.Admin, "r3lbview", [], "labels.view", "locations.view");
        var seq = await SeqAsync(fx, org);

        var outside = await Inv.NotFoundBodyAsync(await PreviewAsync(siteA.Client, [f.Coded, f.SiteBRoom], qr), "preview with a Site B location");
        var missing = await Inv.NotFoundBodyAsync(await PreviewAsync(siteA.Client, [f.Coded, Guid.CreateVersion7()], qr), "preview with a missing id");
        Assert.Equal(missing, outside);
        await StatusAsync(await PrintAsync(siteA.Client, [f.Coded, f.SiteBRoom], qr), HttpStatusCode.NotFound, "print with a Site B location");
        await StatusAsync(await PrintAsync(viewOnly.Client, [f.Coded], qr), HttpStatusCode.Forbidden, "labels.view only prints");
        Assert.Equal(0L, await AuditSinceAsync(fx, org, Printed, seq));
    }

    [Fact] // NC2_ (negative control for AC4): the same Site A user prints the Site A location alone (200, one event), so the 404 is the site scope
    public async Task NC2_ONB_R7_3_AC4_GivenSiteALocation_WhenSiteAUserPrints_Then200()
    {
        var f = await SetupAsync("r3lb-nc2");
        var qr = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "qr");
        var siteA = await PersonAsync(fx, f.O, f.Admin, "r3lbsitea2", [f.O.Org.SiteId], "labels.view", "labels.create", "locations.view");
        await OkAsync(await PrintAsync(siteA.Client, [f.Coded], qr), "Site A prints its own location");
    }

    [Theory] // ONB-R7-3-AC5 (red): 501 ids, copies 0 and copies 21 each answer 422 with the field message (500 labels, copies 1 to 20); nothing audited
    [InlineData(501, 1, "500")]
    [InlineData(1, 0, "20")]
    [InlineData(1, 21, "20")]
    public async Task ONB_R7_3_AC5_GivenLimits_WhenPrinted_Then422(int count, int copies, string named)
    {
        var f = await SetupAsync("r3lb-ac5-" + count + "-" + copies);
        var qr = await R5Labels.FormatIdAsync(f.Admin, "label_printer", "qr");
        var ids = count == 1 ? new[] { f.Coded } : Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7()).ToArray();
        var seq = await SeqAsync(fx, f.O.Org.OrgId);
        var res = await PrintAsync(f.Admin, ids, qr, copies: copies);
        var body = await BodyAsync(res);
        Assert.True((int)res.StatusCode == 422, $"expected 422, got {(int)res.StatusCode}: {body}");
        Assert.Contains(named, body, StringComparison.Ordinal);
        Assert.Contains("\"errors\"", body, StringComparison.Ordinal);
        Assert.Equal(0L, await AuditSinceAsync(fx, f.O.Org.OrgId, Printed, seq));
    }

    [Fact] // ONB-R7-3-AC7 (red): organization B previewing or printing A's location ids answers 404 with no label rendered
    public async Task ONB_R7_3_AC7_GivenOtherOrganization_WhenUsingAIds_Then404()
    {
        var a = await SetupAsync("r3lb-ac7-a");
        var b = await SetupAsync("r3lb-ac7-b");
        var qr = await R5Labels.FormatIdAsync(b.Admin, "label_printer", "qr");
        await StatusAsync(await PreviewAsync(b.Admin, [a.Coded], qr), HttpStatusCode.NotFound, "B previews A's location");
        await StatusAsync(await PrintAsync(b.Admin, [a.Coded], qr), HttpStatusCode.NotFound, "B prints A's location");
        Assert.Equal(0L, await fx.CountAsync(b.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Printed)));
    }

    [Fact] // NC1_ (negative control for AC7): B previews its own location (200)
    public async Task NC1_ONB_R7_3_AC7_GivenOwnOrganization_WhenPreviewing_Then200()
    {
        var b = await SetupAsync("r3lb-nc1");
        var qr = await R5Labels.FormatIdAsync(b.Admin, "label_printer", "qr");
        await OkAsync(await PreviewAsync(b.Admin, [b.Coded], qr), "B previews its own location");
    }
}
