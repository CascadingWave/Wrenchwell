using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Labels;

/// <summary>
/// AST-24 (labels; scan opens the asset), AST-04 S5/S6 (scan from the browser), AST-05 S3/S4 (old label and old tag
/// still resolve) and PLT-38 (branding on printed labels), through the API with real sessions.
/// </summary>
public sealed class LabelPrintTests(TestDatabase fx)
{
    private static string[] Strings(JsonNode? array) => array!.AsArray().Select(x => (string)x!).ToArray();

    [Fact] // AST-24 S1: sheet print shows QR, code, tag, name, location and licensee name; one print record and one audit event per asset
    public async Task AST24_S1_GivenAssets_WhenAdministratorPrintsSheet_ThenLabelContentRecordsAndAuditPerAsset()
    {
        var o = await R2.OrgAsync(fx, "lbl-sheet");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var a1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Transfer pump 2", "TP-2"));
        var a2 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room2, "Coolant pump A", "CP-A"));
        var code1 = (string)(await R4Assets.DetailAsync(admin, a1))["shortCode"]!;
        var sheet = await R5Labels.FormatIdAsync(admin, "sheet", "qr");

        var preview = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/labels/preview", new { selection = new { assetIds = new[] { a1, a2 } }, formatId = sheet }));
        Assert.Equal(2, preview["labels"]!.AsArray().Count);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record")); // a preview writes nothing

        var auditBefore = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'label.printed'");
        var printed = await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [a1, a2], sheet));
        var html = (string)printed["content"]!;
        Assert.Equal("html", (string)printed["output"]!);
        foreach (var text in new[] { code1, "TP-2 - Transfer pump 2", "CP-A - Coolant pump A", "Room 1", "Room 2", "<svg", "@page{size:210mm 297mm" })
        {
            Assert.Contains(text, html, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        var licensee = (string)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/branding/print-header")))["licenseeDisplayName"]!;
        Assert.Contains(WebUtility.HtmlEncode(licensee), html, StringComparison.Ordinal);

        var ids = Strings(printed["recordIds"]);
        Assert.Equal(2, ids.Length);
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record WHERE asset_id = ANY(@a) AND reprint_reason IS NULL", ("a", new[] { a1, a2 })));
        Assert.Equal(auditBefore + 2, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'label.printed'"));
        foreach (var id in ids)
        {
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'label.printed' AND entity_type = 'label_print_record' AND entity_id = @id",
                ("id", Guid.Parse(id))));
        }

        // the asset detail Labels section lists the record; the record carries the code and tag as printed
        var rows = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/labels/assets/{a1}"));
        Assert.Equal(code1, (string)rows.Single()!["codePrinted"]!);
        Assert.Equal("TP-2", (string)rows.Single()!["tagPrinted"]!);
        Assert.False((bool)rows.Single()!["reprintRecommended"]!);
    }

    [Fact] // AST-24 S1 reprint: an asset printed before needs a reason; the reprint is its own record and a label.reprinted audit event carrying the reason
    public async Task AST24_S1_GivenPrintedAsset_WhenReprinting_ThenReasonRequiredAndAudited()
    {
        var o = await R2.OrgAsync(fx, "lbl-reprint");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Reprinted pump", "RP-1"));
        var sheet = await R5Labels.FormatIdAsync(admin, "sheet", "qr");
        await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [a], sheet));

        var refused = await R4Assets.ProblemAsync(await R5Labels.PrintAsync(admin, [a], sheet), (HttpStatusCode)422);
        Assert.Contains("Reprint with a reason", (string)refused["errors"]!["reprintReason"]![0]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record WHERE asset_id = @a", ("a", a)));

        var re = await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [a], sheet, reason: "Label damaged"));
        var rec = Guid.Parse(Strings(re["recordIds"]).Single());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record WHERE id = @id AND reprint_reason = 'Label damaged'", ("id", rec)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'label.reprinted' AND entity_id = @id AND reason = 'Label damaged'", ("id", rec)));

        // a print record is append-only: the application role cannot change it
        var pg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.label_print_record SET tag_printed = 'X' WHERE id = @id", ("id", rec)));
        Assert.NotNull(pg.SqlState);
    }

    [Fact] // AST-24 S2: label-printer format: print-ready pages at the exact label size, and ZPL for the printer; ZPL is refused for a sheet format
    public async Task AST24_S2_GivenLabelPrinterFormat_WhenPrinting_ThenExactSizePagesOrZpl()
    {
        var o = await R2.OrgAsync(fx, "lbl-printer");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Printer pump", "PP-1"));
        var b = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Printer pump 2", "PP-2"));
        var printerQr = await R5Labels.FormatIdAsync(admin, "label_printer", "qr");
        var printerBar = await R5Labels.FormatIdAsync(admin, "label_printer", "code128");
        var sheet = await R5Labels.FormatIdAsync(admin, "sheet", "qr");

        var html = await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [a], printerQr, copies: 2));
        Assert.Contains("@page{size:50mm 25mm;margin:0}", (string)html["content"]!, StringComparison.Ordinal);

        var zpl = await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [b], printerBar, output: "zpl"));
        Assert.Equal("zpl", (string)zpl["output"]!);
        Assert.EndsWith(".zpl", (string)zpl["fileName"]!, StringComparison.Ordinal);
        Assert.Contains("^BCN,", (string)zpl["content"]!, StringComparison.Ordinal);
        Assert.Contains("PP-2", (string)zpl["content"]!, StringComparison.Ordinal);

        var wrong = await R4Assets.ProblemAsync(await R5Labels.PrintAsync(admin, [a], sheet, reason: "x", output: "zpl"), (HttpStatusCode)422);
        Assert.NotNull(wrong["errors"]!["output"]);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record WHERE asset_id = @a", ("a", a)));

        // negative checklist: no selection, zero copies, unknown format
        await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/labels/print", new { selection = new { assetIds = Array.Empty<Guid>() }, formatId = sheet }), (HttpStatusCode)422);
        await R4Assets.ProblemAsync(await R5Labels.PrintAsync(admin, [a], sheet, reason: "x", copies: 0), (HttpStatusCode)422);
        await R4Assets.ProblemAsync(await R5Labels.PrintAsync(admin, [a], Ids.New(), reason: "x"), HttpStatusCode.NotFound);
        await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/labels/print", "not an object"), (HttpStatusCode)422);
    }

    [Fact] // AST-24 S1 from a location (R4 location detail link): the live assets of the subtree are the candidates and can all be printed
    public async Task AST24_GivenLocationSubtree_WhenListingCandidates_ThenLiveAssetsBelowAreOffered()
    {
        var o = await R2.OrgAsync(fx, "lbl-location");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Room pump", "RM-1"));
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room2, "Other room pump", "RM-2"));
        var below = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/labels/candidates?locationId={o.Org.SiteId}"));
        Assert.Equal(2, (int)below["total"]!);
        var room = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/labels/candidates?locationId={s.Room1}"));
        Assert.Equal(a.ToString(), (string)room["items"]!.AsArray().Single()!["assetId"]!);
        var sheet = await R5Labels.FormatIdAsync(admin, "sheet", "qr");
        var printed = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/labels/print", new { selection = new { locationId = s.Room1, includeBelow = true }, formatId = sheet, copies = 1 }));
        Assert.Single(printed["recordIds"]!.AsArray());
    }

    [Fact] // printing is for administrators and planners: a technician (labels.view only) is refused 403 and nothing is written
    public async Task AST24_GivenTechnician_WhenPrinting_Then403AndNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "lbl-denied");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var tech = await fx.TechAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Tech pump", "TC-1"));
        var sheet = await R5Labels.FormatIdAsync(tech, "sheet", "qr");
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await R5Labels.PrintAsync(tech, [a], sheet));
        await R2.OkJsonAsync(await tech.PostAsync("/api/v1/labels/preview", new { selection = new { assetIds = new[] { a } }, formatId = sheet }));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.label_print_record"));
        var anon = new ApiClient(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await R5Labels.PrintAsync(anon, [a], sheet));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/scan/resolve?code=X"));
    }

    [Fact] // AST-24 S3 / AST-04 S5: a label whose tag later changed opens the asset in one step, showing the current tag and 'reprint recommended'; AST-05 S4: the old tag finds it
    public async Task AST24_S3_GivenPrintedLabelThenTagChanged_WhenScanned_ThenCurrentTagAndReprintRecommended()
    {
        var o = await R2.OrgAsync(fx, "lbl-scan");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var tech = await fx.TechAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Scanned pump", "P-2"));
        var code = (string)(await R4Assets.DetailAsync(admin, a))["shortCode"]!;
        var sheet = await R5Labels.FormatIdAsync(admin, "sheet", "qr");
        await R2.OkJsonAsync(await R5Labels.PrintAsync(admin, [a], sheet));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{a}/tag", new { tag = "AST-P-2", reason = "Renumbered", rowVersion = await R4Assets.RowVersionAsync(admin, a) }));

        // the scanned payload is the label URL or the bare code; a technician resolves it (assets.view)
        foreach (var scanned in new[] { code, code.ToLowerInvariant(), $"https://cmms.example.test/a/{code}" })
        {
            var r = await R2.OkJsonAsync(await tech.GetAsync($"/api/v1/scan/resolve?code={Uri.EscapeDataString(scanned)}"));
            Assert.Equal(a.ToString(), (string)r["assetId"]!);
            Assert.Equal("AST-P-2", (string)r["tag"]!);
            Assert.Equal("short_code", (string)r["matchedBy"]!);
            Assert.True((bool)r["reprintRecommended"]!);
        }

        // typed: the current tag and the old tag (AST-05 S4) open the same asset
        Assert.Equal("tag", (string)(await R2.OkJsonAsync(await tech.GetAsync("/api/v1/scan/resolve?code=ast-p-2")))["matchedBy"]!);
        var old = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/scan/resolve?code=P-2"));
        Assert.Equal(("old_tag", a.ToString(), "AST-P-2"), ((string)old["matchedBy"]!, (string)old["assetId"]!, (string)old["tag"]!));

        // the print records now recommend a reprint (asset detail Labels section)
        Assert.True((bool)(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/labels/assets/{a}"))).First()!["reprintRecommended"]!);

        // negative: an empty or unknown code
        await R4Assets.ProblemAsync(await tech.GetAsync("/api/v1/scan/resolve?code=%20"), (HttpStatusCode)422);
        await R4Assets.ProblemAsync(await tech.GetAsync("/api/v1/scan/resolve?code=NO-SUCH-CODE"), HttpStatusCode.NotFound);
    }

    [Fact] // AST-05 S3: P-101 held only by a retired asset is taken by a new asset; the old label (short code) still resolves to the retired one, the typed tag to the new one
    public async Task AST05_S3_GivenTagReusedAfterRetire_WhenOldLabelScanned_ThenResolvesBySystemCode()
    {
        var o = await R2.OrgAsync(fx, "lbl-reuse");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var first = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Old pump", "P-101"));
        var oldCode = (string)(await R4Assets.DetailAsync(admin, first))["shortCode"]!;
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "replaced");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{first}/retire", new { reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(admin, first) }));
        var second = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "New pump", "P-101"));

        var byLabel = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/scan/resolve?code={oldCode}"));
        Assert.Equal((first.ToString(), "retired"), ((string)byLabel["assetId"]!, (string)byLabel["status"]!));
        var byTag = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/scan/resolve?code=P-101"));
        Assert.Equal(second.ToString(), (string)byTag["assetId"]!);
    }

    [Fact] // AST-04 S6 / AST-24 S5: B's code scanned or typed at A is 404 'not found' identical to a code that never existed; nothing of B is disclosed
    public async Task AST04_S6_GivenOrgBLabel_WhenOrgAScansOrTypes_Then404WithNoDisclosure()
    {
        var a = await R2.OrgAsync(fx, "lbl-scan-a");
        var b = await R2.OrgAsync(fx, "lbl-scan-b");
        await fx.StructureAsync(a);
        var sb = await fx.StructureAsync(b);
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var assetB = await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(sb.PumpClass, sb.Room1, "Bravo secret pump", "B-SECRET-1"));
        var codeB = (string)(await R4Assets.DetailAsync(adminB, assetB))["shortCode"]!;

        // control: B resolves its own code
        Assert.Equal(assetB.ToString(), (string)(await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/scan/resolve?code={codeB}")))["assetId"]!);

        foreach (var code in new[] { codeB, "B-SECRET-1", $"https://cmms.example.test/a/{codeB}" })
        {
            var cross = await adminA.GetAsync($"/api/v1/scan/resolve?code={Uri.EscapeDataString(code)}");
            var never = await adminA.GetAsync("/api/v1/scan/resolve?code=ZZ-NEVER-EXISTED");
            Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
            var body = await cross.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Bravo", body, StringComparison.Ordinal);
            Assert.DoesNotContain(assetB.ToString(), body, StringComparison.Ordinal);
            var c = (JsonNode.Parse(body) as JsonObject)!;
            var n = (JsonNode.Parse(await never.Content.ReadAsStringAsync()) as JsonObject)!;
            c.Remove("traceId");
            n.Remove("traceId");
            Assert.Equal(n.ToJsonString(), c.ToJsonString());
        }
    }

    [Fact] // PLT-38 AC1/AC2/AC4: A's labels carry A's name and logo (once uploaded) and never B's; without a logo the name alone prints and nothing fails
    public async Task PLT38_GivenOrgBranding_WhenLabelsPrinted_ThenOwnNameAndLogoOnly()
    {
        var a = await R2.OrgAsync(fx, "lbl-brand-a");
        var b = await R2.OrgAsync(fx, "lbl-brand-b");
        var sa = await fx.StructureAsync(a);
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var asset = await R4Assets.CreateAssetAsync(adminA, R4Assets.NewAsset(sa.PumpClass, sa.Room1, "Branded pump", "BR-1"));
        var sheet = await R5Labels.FormatIdAsync(adminA, "sheet", "qr");

        // AC2: no logo yet -> name only, no error
        var noLogo = (string)(await R2.OkJsonAsync(await adminA.PostAsync("/api/v1/labels/preview", new { selection = new { assetIds = new[] { asset } }, formatId = sheet })))["branding"]!["licenseeName"]!;
        Assert.False(string.IsNullOrEmpty(noLogo));

        // B uploads a logo; A's printed labels never carry it
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];
        var rvB = (int)(await R2.OkJsonAsync(await adminB.GetAsync("/api/v1/settings")))["rowVersion"]!;
        await R2.OkJsonAsync(await adminB.PostAsync("/api/v1/settings/branding/logo", new { fileName = "b.png", contentType = "image/png", dataBase64 = Convert.ToBase64String(png), rowVersion = rvB }));
        var htmlA = (string)(await R2.OkJsonAsync(await R5Labels.PrintAsync(adminA, [asset], sheet)))["content"]!;
        Assert.DoesNotContain("<img", htmlA, StringComparison.Ordinal);
        Assert.DoesNotContain("QA lbl-brand-b", htmlA, StringComparison.Ordinal);
        Assert.Contains("QA lbl-brand-a", htmlA, StringComparison.Ordinal);

        // AC1: A uploads its own logo -> name and logo on the label
        var rvA = (int)(await R2.OkJsonAsync(await adminA.GetAsync("/api/v1/settings")))["rowVersion"]!;
        await R2.OkJsonAsync(await adminA.PostAsync("/api/v1/settings/branding/logo", new { fileName = "a.png", contentType = "image/png", dataBase64 = Convert.ToBase64String(png), rowVersion = rvA }));
        var withLogo = (string)(await R2.OkJsonAsync(await R5Labels.PrintAsync(adminA, [asset], sheet, reason: "Logo added")))["content"]!;
        Assert.Contains("<img alt=\"\" src=\"data:image/png;base64,", withLogo, StringComparison.Ordinal);
        Assert.Contains("QA lbl-brand-a", withLogo, StringComparison.Ordinal);
    }

    [Fact] // PLT-38 AC1/AC2 on the printable asset record (readable single-record export): the licensee name always, the logo once uploaded
    public async Task PLT38_GivenAssetRecordExport_WhenReadableViewProduced_ThenBrandingShown()
    {
        var o = await R2.OrgAsync(fx, "lbl-brand-export");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Exported pump", "EX-1"));
        async Task<string> ReadableAsync()
        {
            var res = await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { "readable" } });
            var files = await R2.DownloadExportAsync(admin, Guid.Parse((string)(await R2.OkJsonAsync(res))["id"]!));
            return System.Text.Encoding.UTF8.GetString(files["readable.html"]);
        }

        var plain = await ReadableAsync();
        Assert.Contains("<div class=\"brand\"><span>QA lbl-brand-export Facilities</span></div>", plain, StringComparison.Ordinal);
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];
        var rv = (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings")))["rowVersion"]!;
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/branding/logo", new { fileName = "a.png", contentType = "image/png", dataBase64 = Convert.ToBase64String(png), rowVersion = rv }));
        Assert.Contains("<img alt=\"\" src=\"data:image/png;base64,", await ReadableAsync(), StringComparison.Ordinal);
    }

    [Fact] // performance floor (qa-engineer.md): the candidate list for a location with 150 assets answers within 3 seconds
    public async Task AST24_GivenManyAssets_WhenListingCandidates_ThenWithinThreshold()
    {
        var o = await R2.OrgAsync(fx, "lbl-volume");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var cls = s.PumpClass;
        await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Wrenchwell.Modules.Assets.AssetService>(sp);
            for (var i = 0; i < 150; i++)
            {
                await svc.CreateAsync(new Wrenchwell.Modules.Assets.Contracts.CreateAsset(null, $"Volume pump {i}", cls, s.Room2, null, $"VOL-{i:D3}", null, null, null, null, null, false,
                    null, null, null, null, null, false, false,
                    [.. new[] { "similar_name", "naming_convention", "duplicate_serial", "tag_reuse", "parent_other_location", "purchase_after_install" }], null, null));
            }

            return true;
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var page = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/labels/candidates?locationId={s.Room2}"));
        watch.Stop();
        Assert.Equal(150, (int)page["total"]!);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"candidates took {watch.Elapsed.TotalMilliseconds} ms");
    }
}
