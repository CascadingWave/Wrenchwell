using System.Net;
using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25a (spec 4.2; RC2, RC6; SA-R16-5): one document per invoice through IFileService (pdf, png, jpeg, csv, txt; 25 MB; the
/// certificate upload pattern): the first attach sets file_object_id and is audited purchasing.invoice.document_attached; a second attach is 409
/// invoice_document_exists and stores nothing new; the download returns the bytes as an attachment with nosniff, the sandbox CSP and
/// private, no-store; a voided invoice refuses an attach (409 invoice_voided); a held file (scan_status pending_scan) is 404; another
/// organization's invoice document is 404 with the missing body; an invoice id not on the order stores nothing (404); a type IFileService refuses
/// is 422 and leaves the invoice without a document; two concurrent attaches link exactly one file and move the row version once. Red first.
/// </summary>
public sealed class Run16RoundR2DocumentTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-doc");

    private Task<long> FilesOfAsync(Guid org, Guid inv) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE attached_to_id = @i", ("i", inv));

    private async Task<(Ctx X, Chain Chain, Guid Inv)> InvoiceAsync()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        return (x, chain, await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m));
    }

    [Fact] // INV-25a-AC1: the first upload sets the document (view hasDocument, documentName), audits document_attached (file id, name, size, content type); the second is 409 invoice_document_exists and stores no new file
    public async Task INV25a_AC1_GivenInvoice_WhenAttachedTwice_ThenOnceAnd409()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var seq = await MaxSeqAsync(fx, x.Org);

        var first = await OkAsync(await AttachAsync(x.Admin, chain.Po, inv, Pdf("NS-1 page 1 (synthetic)"), "NS-1 scan.pdf"), "attach");
        Assert.True((bool?)first["hasDocument"] == true, first.ToJsonString());
        Assert.Equal("NS-1 scan.pdf", (string?)first["documentName"]);
        var file = await FileIdAsync(fx, x.Org, inv);
        Assert.NotNull(file);
        var audit = await AuditTextSinceAsync(fx, x.Org, DocumentAttached, seq);
        Assert.Contains(file!.Value.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NS-1 scan.pdf", audit, StringComparison.Ordinal);
        Assert.Contains("application/pdf", audit, StringComparison.Ordinal);
        Assert.Equal(1L, await FilesOfAsync(x.Org, inv));

        await RefusedAsync(await AttachAsync(x.Admin, chain.Po, inv, Pdf("NS-1 second copy (synthetic)"), "second.pdf"), 409, "invoice_document_exists", "second attach");
        Assert.Equal(file, await FileIdAsync(fx, x.Org, inv));
        Assert.Equal(1L, await FilesOfAsync(x.Org, inv));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, DocumentAttached, seq));
    }

    [Fact] // INV-25a-AC1 / spec 4.2: the download returns the stored bytes as an attachment named as uploaded, with X-Content-Type-Options nosniff, Content-Security-Policy default-src 'none'; sandbox and Cache-Control private, no-store
    public async Task INV25a_AC1_GivenAttachedDocument_WhenDownloaded_ThenBytesAndSafeHeaders()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var bytes = Pdf("NS-2 download check (synthetic)");
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv, bytes, "ns-2.pdf"), "attach");

        var res = await x.Admin.GetAsync(Content(chain.Po, inv));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(bytes, await res.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", string.Join(",", res.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; sandbox", string.Join(",", res.Headers.GetValues("Content-Security-Policy")));
        var cache = res.Headers.CacheControl!;
        Assert.True(cache.Private && cache.NoStore, $"Cache-Control private, no-store: {cache}");
        Assert.Equal("application/pdf", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("ns-2.pdf", res.Content.Headers.ContentDisposition?.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // INV-25a-AC2: a voided invoice refuses an attach (409 invoice_voided); no file is linked
    public async Task INV25a_AC2_GivenVoidedInvoice_WhenAttached_Then409Voided()
    {
        var (x, chain, inv) = await InvoiceAsync();
        await VoidOkAsync(x.Admin, chain.Po, inv);
        await RefusedAsync(await AttachAsync(x.Admin, chain.Po, inv), 409, "invoice_voided", "attach to a voided invoice");
        Assert.Null(await FileIdAsync(fx, x.Org, inv));
    }

    [Fact] // INV-25a-AC2 / CSE-1: a held file (scan_status pending_scan) is not served: 404; the control (clean) is served
    public async Task INV25a_AC2_GivenHeldFile_WhenDownloaded_Then404()
    {
        var (x, chain, inv) = await InvoiceAsync();
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv), "attach");
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync(Content(chain.Po, inv))).StatusCode); // control
        var file = (await FileIdAsync(fx, x.Org, inv))!.Value;
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", file));
        try
        {
            Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(Content(chain.Po, inv))).StatusCode);
        }
        finally
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'clean' WHERE id = @f", ("f", file));
        }
    }

    [Fact] // INV-25a-AC2 / spec 8: another organization's administrator downloading or attaching to this invoice gets the missing-record 404; nothing is stored or linked
    public async Task INV25a_AC2_GivenOtherOrganization_WhenDownloadOrAttach_Then404()
    {
        var (x, chain, inv) = await InvoiceAsync();
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv), "attach");
        var file = await FileIdAsync(fx, x.Org, inv);
        var beta = await CtxAsync(fx, "r16-r2-doc-beta");

        var missing = await NotFoundBodyAsync(await beta.Admin.GetAsync(Content(Guid.CreateVersion7(), Guid.CreateVersion7())), "missing");
        Assert.Equal(missing, await NotFoundBodyAsync(await beta.Admin.GetAsync(Content(chain.Po, inv)), "Beta downloads Alpha's document"));
        Assert.Equal(missing, await NotFoundBodyAsync(await AttachAsync(beta.Admin, chain.Po, inv), "Beta attaches to Alpha's invoice"));
        Assert.Equal(file, await FileIdAsync(fx, x.Org, inv));
        Assert.Equal(0L, await FilesOfAsync(beta.Org, inv));
    }

    [Fact] // spec 4.2: an invoice id of ANOTHER order of the same organization is 404 on attach and download; nothing is stored for it
    public async Task INV25a_GivenInvoiceOfAnotherOrder_WhenAttached_Then404AndNothingStored()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var other = await ReceivedPoAsync(fx, x, 2m, 5.00m, 2m);
        Assert.Equal(HttpStatusCode.NotFound, (await AttachAsync(x.Admin, other.Po, inv)).StatusCode);
        Assert.Null(await FileIdAsync(fx, x.Org, inv));
        Assert.Equal(0L, await FilesOfAsync(x.Org, inv));
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(Content(other.Po, inv))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(Content(chain.Po, inv))).StatusCode); // no document yet: 404
    }

    [Fact] // SA-R16-5: the limits and types are IFileService's: an HTML page sent as text/html is 422 naming "file" and the invoice keeps no document; a small text file is accepted
    public async Task INV25a_GivenRefusedType_WhenAttached_Then422AndNoDocument()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var html = await StatusAsync(await AttachAsync(x.Admin, chain.Po, inv, Encoding.UTF8.GetBytes("<html><body>invoice</body></html>"), "invoice.html", "text/html"),
            HttpStatusCode.UnprocessableEntity, "html upload");
        Assert.True(html["errors"]?["file"] is not null, html.ToJsonString());
        Assert.Null(await FileIdAsync(fx, x.Org, inv));
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv, Encoding.UTF8.GetBytes("Invoice NS total 40.00 USD (synthetic)\n"), "invoice.txt", "text/plain"), "text attach");
        Assert.NotNull(await FileIdAsync(fx, x.Org, inv));
    }

    [Fact] // INV-25a-AC3 / spec 9.4: two attaches at once: exactly one file is linked, the other answers 409 invoice_document_exists, the row version moves once
    public async Task INV25a_AC3_GivenTwoAttachesAtOnce_ThenOneLinked()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var results = await Task.WhenAll(
            AttachAsync(x.Admin, chain.Po, inv, Pdf("copy A (synthetic)"), "a.pdf"),
            AttachAsync(x.Admin2, chain.Po, inv, Pdf("copy B (synthetic)"), "b.pdf"));

        Assert.Single(results, r => r.IsSuccessStatusCode);
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await RefusedAsync(loser, 409, "invoice_document_exists", "the second attach");
        Assert.NotNull(await FileIdAsync(fx, x.Org, inv));
        Assert.EndsWith("|true|null|null|2", await InvoiceRowAsync(fx, x.Org, inv));
    }
}
