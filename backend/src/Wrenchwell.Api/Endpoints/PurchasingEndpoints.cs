using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Purchasing;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 5 R3 purchasing routes (INV-22, 23, 24, 18; Functional Spec Purchasing v1 sections 4-7 and 12; build contract r3_design.md
/// section 3). Every route declares its permission. Vendors, part links and prices are organization-wide: writes need the verb on ALL
/// sites (OnAllSites). Requisitions, orders and receipts are site-scoped in the services (404 outside the caller's sites). Every
/// state-changing POST REQUIRES X-Client-Operation-Id (the receipt's idempotency key). No DELETE route: vendors deactivate, contacts and
/// links are removed, requisitions and orders are cancelled, receipt lines are declined or returned. Wrenchwell sends nothing to a
/// vendor: "send" records who sent it, when and how.
/// </summary>
public static class PurchasingEndpoints
{
    public static void MapPurchasing(this RouteGroupBuilder api)
    {
        MapVendors(api);
        MapRequisitions(api);
        MapOrders(api);
        MapReceiving(api);
        MapInvoices(api);
    }

    private static void MapVendors(RouteGroupBuilder api)
    {
        api.MapGet("/purchasing/vendors", async (string? status, string? insurance, string? q, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(status, insurance, q, ct))).Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/vendors", async (VendorBody body, VendorService svc, CancellationToken ct) =>
        {
            var v = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/purchasing/vendors/{v.Id}", v);
        }).Requires(Areas.Purchasing, Actions.Create).OnAllSites().RequiresOperationId();
        api.MapGet("/purchasing/vendors/{id:guid}", async (Guid id, VendorService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPut("/purchasing/vendors/{id:guid}", async (Guid id, VendorBody body, VendorService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Purchasing, Actions.Edit).OnAllSites();
        api.MapPost("/purchasing/vendors/{id:guid}/deactivate", async (Guid id, ReasonBody body, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeactivateAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Administer).OnAllSites().RequiresOperationId();
        api.MapPost("/purchasing/vendors/{id:guid}/reactivate", async (Guid id, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReactivateAsync(id, ct))).Requires(Areas.Purchasing, Actions.Administer).OnAllSites().RequiresOperationId();

        // contacts
        api.MapPost("/purchasing/vendors/{id:guid}/contacts", async (Guid id, ContactBody body, VendorService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/purchasing/vendors/{id}", await svc.AddContactAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapPut("/purchasing/vendors/{id:guid}/contacts/{contactId:guid}", async (Guid id, Guid contactId, ContactBody body, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditContactAsync(id, contactId, body, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId(); // K238: R4 mutating route marker
        api.MapPost("/purchasing/vendors/{id:guid}/contacts/{contactId:guid}/remove", async (Guid id, Guid contactId, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveContactAsync(id, contactId, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();

        // insurance certificates: form upload "file", "insurer", "policyNumber", "effectiveOn", "expiresOn" (yyyy-MM-dd)
        api.MapPost("/purchasing/vendors/{id:guid}/certificates", async (Guid id, HttpContext http, VendorService svc, IFileService files, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the certificate as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose the certificate file.");
            var fields = await svc.CheckCertificateAsync(id, new CertificateFields(form["insurer"].ToString(), form["policyNumber"].ToString(),
                Date(form["effectiveOn"].ToString(), "effectiveOn"), Date(form["expiresOn"].ToString(), "expiresOn")), ct); // nothing is stored when the form is invalid
            await using var stream = f.OpenReadStream();
            var stored = await files.StoreUploadAsync(new FileUpload(f.FileName, f.ContentType, stream), PurchasingEntityTypes.InsuranceCertificate, id, "file", ct);
            return Results.Created($"/api/v1/purchasing/vendors/{id}", await svc.AddCertificateAsync(id, stored.Id, fields, ct));
        }).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapGet("/purchasing/vendors/{id:guid}/certificates/{certId:guid}/content", async (Guid id, Guid certId, HttpContext http, VendorService svc, IFileService files,
            CancellationToken ct) =>
        {
            var read = await files.ReadAsync(await svc.CertificateFileAsync(id, certId, ct), ct) ?? throw new NotFoundException("Certificate"); // a held file is not served
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(read.Content, read.File.ContentType, read.File.OriginalName);
        }).Requires(Areas.Purchasing, Actions.View);

        // part links and prices
        api.MapPost("/purchasing/vendors/{id:guid}/parts", async (Guid id, PartLinkBody body, VendorService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/purchasing/vendors/{id}", await svc.AddPartLinkAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapPost("/purchasing/vendors/{id:guid}/parts/{linkId:guid}/preferred", async (Guid id, Guid linkId, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.MakePreferredAsync(id, linkId, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapPost("/purchasing/vendors/{id:guid}/parts/{linkId:guid}/remove", async (Guid id, Guid linkId, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemovePartLinkAsync(id, linkId, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapGet("/purchasing/vendors/{id:guid}/prices", async (Guid id, Guid? partId, VendorService svc, CancellationToken ct) =>
            Results.Ok(await svc.PricesAsync(id, partId, ct))).Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/vendors/{id:guid}/prices", async (Guid id, PriceBody body, VendorService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/purchasing/vendors/{id}/prices", await svc.RecordPriceAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Edit).OnAllSites().RequiresOperationId();
        api.MapGet("/parts/{id:guid}/vendors", async (Guid id, VendorService svc, CancellationToken ct) => Results.Ok(await svc.PartVendorsAsync(id, ct)))
            .Requires(Areas.Purchasing, Actions.View);
    }

    private static void MapRequisitions(RouteGroupBuilder api)
    {
        api.MapGet("/purchasing/requisitions", async (string? state, string? kind, bool? mine, bool? awaitingMyApproval, Guid? siteId, Guid? vendorId, string? source, string? q,
            RequisitionService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(state, kind, mine, awaitingMyApproval, siteId, vendorId, source, q, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/requisitions", async (RequisitionBody body, RequisitionService svc, CancellationToken ct) =>
        {
            var v = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/purchasing/requisitions/{v.Id}", v);
        }).Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();
        api.MapGet("/purchasing/requisitions/{id:guid}", async (Guid id, RequisitionService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPut("/purchasing/requisitions/{id:guid}", async (Guid id, RequisitionBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Create);
        api.MapPost("/purchasing/requisitions/{id:guid}/submit", async (Guid id, SubmitBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.SubmitAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/approve", async (Guid id, ApproveBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Approve).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/reject", async (Guid id, ReasonBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Approve).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/change", async (Guid id, ChangeBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Approve).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/resubmit", async (Guid id, SubmitBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResubmitAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/edit", async (Guid id, RequisitionBody? body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditAfterApprovalAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/cancel", async (Guid id, ReasonBody body, RequisitionService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.View).RequiresOperationId(); // requester, edit or administer: checked in the service
        api.MapPost("/purchasing/requisitions/{id:guid}/copy", async (Guid id, RequisitionService svc, CancellationToken ct) =>
        {
            var v = await svc.CopyAsync(id, ct);
            return Results.Created($"/api/v1/purchasing/requisitions/{v.Id}", v);
        }).Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/record-purchase", async (Guid id, RecordPurchaseBody body, ReceivingService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordPurchaseAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/requisitions/{id:guid}/orders", async (Guid id, CreateOrdersBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(new CreatedOrders(await svc.CreateFromRequisitionAsync(id, body, ct)))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
    }

    private static void MapOrders(RouteGroupBuilder api)
    {
        api.MapGet("/purchasing/orders", async (string? state, Guid? vendorId, Guid? siteId, DateOnly? expectedFrom, DateOnly? expectedTo, bool? overdue, string? q,
            PurchaseOrderService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(state, vendorId, siteId, expectedFrom, expectedTo, overdue, q, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapGet("/purchasing/orders/{id:guid}", async (Guid id, PurchaseOrderService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPut("/purchasing/orders/{id:guid}", async (Guid id, PoEditBody body, PurchaseOrderService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Purchasing, Actions.Order);
        api.MapPost("/purchasing/orders/{id:guid}/approve", async (Guid id, PoApproveBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/orders/{id:guid}/send", async (Guid id, PoSendBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.SendAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/orders/{id:guid}/revise", async (Guid id, PoReviseBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReviseAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/orders/{id:guid}/short-close-line", async (Guid id, ShortCloseBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ShortCloseLineAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/orders/{id:guid}/close", async (Guid id, CloseBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.CloseAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapPost("/purchasing/orders/{id:guid}/cancel", async (Guid id, ReasonBody body, PurchaseOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        // the print view: a self-contained HTML document (text/html; charset=utf-8); prices only with purchasing.order
        api.MapGet("/purchasing/orders/{id:guid}/print", async (Guid id, PurchaseOrderService svc, CancellationToken ct) => { var doc = await svc.PrintAsync(id, ct); return Results.Content(doc.Content, doc.ContentType); })
            .Requires(Areas.Purchasing, Actions.View);
        api.MapGet("/purchasing/orders/{id:guid}/csv", async (Guid id, PurchaseOrderService svc, CancellationToken ct) =>
        {
            return new CsvStreamResult(await svc.CsvAsync(id, ct));
        }).Requires(Areas.Purchasing, Actions.View);
    }

    /// <summary>
    /// Run 16 R2 (INV-25, spec section 5): light vendor invoices against a purchase order, information only. Writes need purchasing.order at the
    /// order's site and a client operation id; reads need purchasing.view plus the order's prices at the site (checked in the service, RS2).
    /// </summary>
    private static void MapInvoices(RouteGroupBuilder api)
    {
        // literal segment before the parameterised routes of /purchasing/orders/{id}
        api.MapGet("/purchasing/invoices", async (Guid? vendorId, string? state, string? q, DateOnly? from, DateOnly? to, int? page, int? pageSize,
            PurchaseOrderInvoiceService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(vendorId, state, q, from, to, page ?? 1, pageSize ?? 0, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/orders/{id:guid}/invoices", async (Guid id, RecordInvoiceBody body, PurchaseOrderInvoiceService svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.RecordAsync(id, body, ct);
            return created ? Results.Created($"/api/v1/purchasing/orders/{id}/invoices/{view.Id}", view) : Results.Ok(view);
        }).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId().ReplayCreatedAsOk();
        api.MapGet("/purchasing/orders/{id:guid}/invoices", async (Guid id, PurchaseOrderInvoiceService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListForOrderAsync(id, ct))).Requires(Areas.Purchasing, Actions.View);
        api.MapGet("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}", async (Guid id, Guid invoiceId, PurchaseOrderInvoiceService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetAsync(id, invoiceId, ct))).Requires(Areas.Purchasing, Actions.View);
        // the document: form upload field "file", stored through IFileService exactly as the certificate route; checked BEFORE anything is stored
        api.MapPost("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/document", async (Guid id, Guid invoiceId, HttpContext http, PurchaseOrderInvoiceService svc,
            IFileService files, CancellationToken ct) =>
        {
            await svc.CheckDocumentAsync(id, invoiceId, ct);
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the invoice document as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose the invoice document.");
            await using var stream = f.OpenReadStream();
            var stored = await files.StoreUploadAsync(new FileUpload(f.FileName, f.ContentType, stream), PurchasingEntityTypes.Invoice, invoiceId, "file", ct);
            return Results.Ok(await svc.AttachDocumentAsync(id, invoiceId, new InvoiceDocument(stored.Id, stored.OriginalName, stored.ContentType, stored.SizeBytes), ct));
        }).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
        api.MapGet("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/document/content", async (Guid id, Guid invoiceId, HttpContext http, PurchaseOrderInvoiceService svc,
            IFileService files, CancellationToken ct) =>
        {
            var fileId = await svc.DocumentFileAsync(id, invoiceId, ct) ?? throw new NotFoundException("Invoice document");
            var read = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Invoice document"); // a held file is not served
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(read.Content, read.File.ContentType, read.File.OriginalName);
        }).Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/void", async (Guid id, Guid invoiceId, VoidInvoiceBody body, PurchaseOrderInvoiceService svc,
            CancellationToken ct) => Results.Ok(await svc.VoidAsync(id, invoiceId, body, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();
    }

    private static void MapReceiving(RouteGroupBuilder api)
    {
        api.MapPost("/purchasing/orders/{id:guid}/receipts", async (Guid id, ReceiptBody body, ReceivingService svc, CancellationToken ct) =>
        {
            var v = await svc.ReceiveAsync(id, body, ct);
            return Results.Created($"/api/v1/purchasing/receipts/{v.Id}", v);
        }).Requires(Areas.Purchasing, Actions.Receive).RequiresOperationId();
        api.MapGet("/purchasing/receipts", async (Guid? orderId, Guid? vendorId, bool? held, ReceivingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(orderId, vendorId, held, ct))).Requires(Areas.Purchasing, Actions.View);
        api.MapGet("/purchasing/receipts/held", async (ReceivingService svc, CancellationToken ct) => Results.Ok(await svc.HeldAsync(ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapGet("/purchasing/receipts/{id:guid}", async (Guid id, ReceivingService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Purchasing, Actions.View);
        api.MapPost("/purchasing/receipt-lines/{id:guid}/approve", async (Guid id, ReasonBody body, ReceivingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveHeldAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Approve).RequiresOperationId();
        api.MapPost("/purchasing/receipt-lines/{id:guid}/decline", async (Guid id, ReasonBody body, ReceivingService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeclineHeldAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Approve).RequiresOperationId();
        api.MapPost("/purchasing/receipt-lines/{id:guid}/return", async (Guid id, ReturnBody body, ReceivingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReturnAsync(id, body, ct))).Requires(Areas.Purchasing, Actions.Receive).RequiresOperationId();
    }

    private static DateOnly? Date(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d
            : throw new ValidationException(field, "Enter the date as yyyy-MM-dd.");
    }
}
