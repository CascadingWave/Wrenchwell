using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2 permissions (spec 7, 4.5; RS1, RS2; K250): record, attach and void need purchasing.order at the PO's site (404 outside
/// purchasing.view sites, 403 inside them without the verb); reads need purchasing.view plus order prices at the site (purchasing.order or
/// purchasing.approve), otherwise 403 invoice_not_visible (the PO itself is visible, so nothing leaks); an administrator limited to another
/// site gets 404 on every invoice route and the cross-order list shows nothing of that order; an approver reads and cannot record. The
/// structural half (every route .Requires, none .Public) is Run16RoundR2Tests. Red until the round exists.
/// </summary>
public sealed class Run16RoundR2PermissionTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-perm");

    private async Task<(Ctx X, Chain Chain, Guid Inv)> InvoiceAsync()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv), "attach");
        return (x, chain, inv);
    }

    [Fact] // INV-25b-AC3 / spec 7: a purchasing viewer (view only) gets 403 on record, attach and void (nothing written) and 403 invoice_not_visible on the order's invoice list, one invoice and its document; the cross-order list shows it nothing
    public async Task INV25_GivenViewOnly_WhenWritingOrReading_Then403()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var viewer = (await x.RoleUserAsync(fx, "r2pviewer", "purchasing.view")).Client;
        var rowBefore = await InvoiceRowAsync(fx, x.Org, inv);

        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(viewer, chain.Po, GoodsBody(Number(), 5.00m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await VoidAsync(viewer, chain.Po, inv)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AttachAsync(viewer, chain.Po, inv)).StatusCode);
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(rowBefore, await InvoiceRowAsync(fx, x.Org, inv));

        await RefusedAsync(await viewer.GetAsync(Invoices(chain.Po)), 403, "invoice_not_visible", "viewer lists the order's invoices");
        await RefusedAsync(await GetInvoiceAsync(viewer, chain.Po, inv), 403, "invoice_not_visible", "viewer reads the invoice");
        await RefusedAsync(await viewer.GetAsync(Content(chain.Po, inv)), 403, "invoice_not_visible", "viewer downloads the document");
        Assert.DoesNotContain(await ListAsync(viewer, $"{AllInvoices}?vendorId={chain.Vendor}"), r => Id(r) == inv);
        // the PO itself stays visible to the viewer (nothing leaks through a 404)
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(Order(chain.Po))).StatusCode);
    }

    [Fact] // spec 7 / RS2: an approver (view + approve, prices at the site) reads the list, the invoice and the document, and cannot record or void (403)
    public async Task INV25_GivenApproveOnly_WhenReadingAndWriting_ThenReadsAnd403()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var approver = (await x.RoleUserAsync(fx, "r2papprover", "purchasing.view", "purchasing.approve")).Client;

        Assert.Contains(await OrderInvoicesAsync(approver, chain.Po), r => Id(r) == inv);
        await InvoiceViewAsync(approver, chain.Po, inv);
        Assert.Equal(HttpStatusCode.OK, (await approver.GetAsync(Content(chain.Po, inv))).StatusCode);
        Assert.Contains(await ListAsync(approver, $"{AllInvoices}?vendorId={chain.Vendor}"), r => Id(r) == inv);

        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(approver, chain.Po, GoodsBody(Number(), 5.00m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await VoidAsync(approver, chain.Po, inv)).StatusCode);
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.StartsWith("recorded|", await InvoiceRowAsync(fx, x.Org, inv));
    }

    [Fact] // spec 7 / RS2: a receiver (view + receive, no order prices) is 403 invoice_not_visible on the reads
    public async Task INV25_GivenReceiver_WhenReading_Then403NotVisible()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var receiver = (await x.RoleUserAsync(fx, "r2preceiver", "purchasing.view", "purchasing.receive")).Client;
        await RefusedAsync(await GetInvoiceAsync(receiver, chain.Po, inv), 403, "invoice_not_visible", "receiver reads");
        await RefusedAsync(await receiver.GetAsync(Invoices(chain.Po)), 403, "invoice_not_visible", "receiver lists");
    }

    [Fact] // spec 7: purchasing.order WITHOUT purchasing.view cannot record (404 or 403, never 2xx) and writes nothing; when the role model refuses that combination the refusal itself is the control
    public async Task INV25_GivenOrderWithoutView_WhenRecording_ThenRefused()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var (user, roleStatus) = await TryRoleUserAsync(fx, x, "r2porderonly", "purchasing.order");
        if (user is null)
        {
            Assert.True((int)roleStatus is 400 or 409 or 422, $"the role model refuses order without view: {(int)roleStatus}");
            return;
        }

        var res = await RecordAsync(user.Client, chain.Po, GoodsBody(Number(), 5.00m));
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"order without view: {(int)res.StatusCode}");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // spec 7, 8 (site isolation): an administrator limited to another site gets the missing-order 404 on all seven routes; nothing is written; the cross-order list returns nothing of the order
    public async Task INV25_GivenOutOfSiteAdministrator_WhenAnyRoute_Then404()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var outside = (await SiteAdminAsync(fx, x, x.SiteB, "r2psiteb")).Client;
        var rowBefore = await InvoiceRowAsync(fx, x.Org, inv);
        var missing = await NotFoundBodyAsync(await RecordAsync(outside, Guid.CreateVersion7(), GoodsBody(Number(), 5.00m)), "missing order");

        Assert.Equal(missing, await NotFoundBodyAsync(await RecordAsync(outside, chain.Po, GoodsBody(Number(), 5.00m)), "record"));
        Assert.Equal(missing, await NotFoundBodyAsync(await outside.GetAsync(Invoices(chain.Po)), "list"));
        Assert.Equal(missing, await NotFoundBodyAsync(await GetInvoiceAsync(outside, chain.Po, inv), "read"));
        Assert.Equal(missing, await NotFoundBodyAsync(await AttachAsync(outside, chain.Po, inv), "attach"));
        Assert.Equal(missing, await NotFoundBodyAsync(await outside.GetAsync(Content(chain.Po, inv)), "download"));
        Assert.Equal(missing, await NotFoundBodyAsync(await VoidAsync(outside, chain.Po, inv), "void"));
        Assert.DoesNotContain(await ListAsync(outside, AllInvoices), r => Id(r) == inv);
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(rowBefore, await InvoiceRowAsync(fx, x.Org, inv));
    }

    [Fact] // spec 4.5: an invoice id of another order of the same organization is 404 on read and void (the order is visible; the invoice is not on it)
    public async Task INV25_GivenInvoiceOfAnotherOrder_WhenReadOrVoided_Then404()
    {
        var (x, chain, inv) = await InvoiceAsync();
        var other = await ReceivedPoAsync(fx, x, 2m, 5.00m, 2m);
        Assert.Equal(HttpStatusCode.NotFound, (await GetInvoiceAsync(x.Admin, other.Po, inv)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await VoidAsync(x.Admin, other.Po, inv)).StatusCode);
        Assert.StartsWith("recorded|", await InvoiceRowAsync(fx, x.Org, inv));
        Assert.DoesNotContain(await OrderInvoicesAsync(x.Admin, other.Po), r => Id(r) == inv);
    }

    [Fact] // spec 5: unauthenticated calls to the invoice routes are refused 401
    public async Task INV25_GivenNoSession_WhenAnyRoute_Then401()
    {
        var (_, chain, inv) = await InvoiceAsync();
        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Invoices(chain.Po))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(AllInvoices)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Content(chain.Po, inv))).StatusCode);
    }
}
