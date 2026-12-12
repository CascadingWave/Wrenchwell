using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 5 R2 catalogue context and transfer routes (INV-02 alternates, INV-03 suitability, INV-04 attachments and hazard, INV-13 transfers;
/// Functional Spec Inventory v1 sections 5.2, 5.6, 10; build contract r2_design.md section 7). The part context is organization-wide:
/// writes need inventory.edit on all sites. Transfers are site-scoped in the service (inventory.transfer at the source, at the destination
/// for receive and at both ends across sites, RS6; 404 when neither end is visible). Ship, receive and cancel post stock and REQUIRE
/// X-Client-Operation-Id. Attachment bytes go through the file service (upload rules, scan hold) and are never served from a public URL.
/// No DELETE route: pairs, rows and attachments are removed by POST .../remove or .../clear, a transfer is cancelled.
/// </summary>
public static class InventoryCatalogEndpoints
{
    public static void MapInventoryCatalogue(this RouteGroupBuilder api)
    {
        // the catalogue context of a part (scr-prt-detail tabs "Alternates and suitability", "Attachments")
        api.MapGet("/parts/{id:guid}/context", async (Guid id, CatalogueService svc, CancellationToken ct) => Results.Ok(await svc.ContextAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);

        // alternates (INV-02, D8)
        api.MapPost("/parts/{id:guid}/alternates", async (Guid id, AlternateBody body, CatalogueService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/parts/{id}/context", await svc.AddAlternateAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/alternates/{altId:guid}/approve", async (Guid id, Guid altId, CatalogueService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAlternateAsync(id, altId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/alternates/{altId:guid}/remove", async (Guid id, Guid altId, CatalogueService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveAlternateAsync(id, altId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();

        // suitability (INV-03)
        api.MapPut("/parts/{id:guid}/suitability", async (Guid id, SuitabilityBody body, CatalogueService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetSuitabilityAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/suitability/{rowId:guid}/clear", async (Guid id, Guid rowId, CatalogueService svc, CancellationToken ct) =>
            Results.Ok(await svc.ClearSuitabilityAsync(id, rowId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();

        // attachments (INV-04, D9): form upload "file", "kind" photo|sds|other, "title", "isPrimary"
        api.MapPost("/parts/{id:guid}/attachments", async (Guid id, HttpContext http, CatalogueService svc, IFileService files, IImageCleaner images, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the file as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a file.");
            var (kind, title) = await svc.CheckAttachmentAsync(id, form["kind"].ToString(), form["title"].ToString(), ct); // nothing stored when the form is invalid
            var isPrimary = bool.TryParse(form["isPrimary"].ToString(), out var p) && p;
            await using var stream = f.OpenReadStream();
            StoredFile stored;
            if (kind == CatalogueService.KindPhoto)
            {
                // a photo is JPEG or PNG by content, stored with its metadata (EXIF location) removed and without the sender's file name (as work order photos, D6)
                var rules = await files.UploadRulesAsync(ct);
                var bytes = await ReadAtMostAsync(stream, rules.MaxBytes, ct) ?? throw new ValidationException("file", "This file is too large.");
                if (bytes.Length == 0) throw new ValidationException("file", "Choose a file.");
                var cleaned = images.Clean(bytes) ?? throw new ValidationException("file", "A photo must be a JPEG or PNG image.");
                stored = await files.StoreAsync(cleaned.ContentType == "image/png" ? "photo.png" : "photo.jpg", cleaned.ContentType, cleaned.Content,
                    CatalogueService.AttachedToType, id, ct);
            }
            else
            {
                stored = await files.StoreUploadAsync(new FileUpload(f.FileName, f.ContentType, stream), CatalogueService.AttachedToType, id, "file", ct);
            }

            return Results.Created($"/api/v1/parts/{id}/context", await svc.AddAttachmentAsync(id, stored.Id, kind, title, isPrimary, ct));
        }).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/attachments/{attId:guid}/remove", async (Guid id, Guid attId, CatalogueService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveAttachmentAsync(id, attId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapGet("/parts/{id:guid}/attachments/{attId:guid}/content", async (Guid id, Guid attId, string? surface, HttpContext http, CatalogueService svc, SdsService sds,
            IFileService files, CancellationToken ct) =>
        {
            var fileId = await svc.AttachmentFileAsync(id, attId, ct);
            var read = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Attachment"); // a held (unscanned or infected) file is not served
            // Run 12 R6 (SAF-64, K-SDS5): a safety data sheet read is audited inventory.sds.opened before the bytes (surface parts_panel, or area_list)
            // Run 12 review fix J4 (fixitems_r6a 4): the route decides its surface; the caller may only say the read came from the area list
            // (safety_panel is the work order route's own surface, never claimed here)
            await sds.OpenedAsync(attId, surface == SdsService.SurfaceArea ? SdsService.SurfaceArea : SdsService.SurfacePart, null, ct);
            // never rendered inline: attachment, no sniffing, and a sandbox if a browser opens it anyway
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(read.Content, read.File.ContentType, read.File.OriginalName);
        }).Requires(Areas.Inventory, Actions.View);

        // transfers (INV-13, spec 10)
        api.MapGet("/inventory/transfers", async (string? state, Guid? siteId, Guid? partId, TransferService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(state, siteId, partId, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/transfers", async (TransferBody body, TransferService svc, CancellationToken ct) =>
        {
            var v = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/inventory/transfers/{v.Id}", v);
        }).Requires(Areas.Inventory, Actions.Transfer);
        api.MapGet("/inventory/transfers/{id:guid}", async (Guid id, TransferService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPut("/inventory/transfers/{id:guid}", async (Guid id, TransferBody body, TransferService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Transfer);
        api.MapPost("/inventory/transfers/{id:guid}/ship", async (Guid id, TransferService svc, CancellationToken ct) => Results.Ok(await svc.ShipAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Transfer).RequiresOperationId();
        api.MapPost("/inventory/transfers/{id:guid}/receive", async (Guid id, ReceiveBody body, TransferService svc, CancellationToken ct) => Results.Ok(await svc.ReceiveAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Transfer).RequiresOperationId();
        api.MapPost("/inventory/transfers/{id:guid}/cancel", async (Guid id, CancelTransferBody body, TransferService svc, CancellationToken ct) => Results.Ok(await svc.CancelAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Transfer).RequiresOperationId();
    }

    private static async Task<byte[]?> ReadAtMostAsync(Stream s, long max, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[ushort.MaxValue];
        int read;
        while ((read = await s.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > max) return null;
        }

        return buffer.ToArray();
    }
}
