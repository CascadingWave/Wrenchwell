using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Order-level files and photos (Run 3 R5a: WOM-23; spec 4.2, 7.5; D6; contract F71). Photos are JPEG or PNG by content sniffing,
/// with EXIF and other metadata stripped (the R2a cleaner) and the sender's file name not kept; HEIC and WebP are refused with
/// "Photos must be JPEG or PNG. Set the phone camera to Most Compatible."; a photo whose content is not an image is refused with
/// its own message. Other files go through the file service's upload rules (types, size, storage limit). Each upload is its own
/// call with its own answer (several at a time from the screen), idempotent by the client file id (X-Client-Operation-Id), with a
/// before/after/none label. Attaching needs work_orders.execute or work_orders.edit at the order's site; a Closed order answers
/// 409 use_addendum until R6. Downloads are always attachments (the endpoint sets the headers) and each one is audited.
/// </summary>
public sealed class WorkOrderFileService(
    AppDbContext db,
    IAuditWriter audit,
    WorkOrderService orders,
    IFileService files,
    IImageCleaner images,
    ILogger<WorkOrderFileService> log)
{
    private const string AttachmentEntity = "Attachment";
    private const string AttachedToType = "work_order";
    private const string Jpeg = "image/jpeg";
    private const string Png = "image/png";
    private static readonly string[] PhotoExtensions = [".jpg", ".jpeg", ".png"];
    private static readonly string[] RefusedExtensions = [".heic", ".heif", ".webp"];
    private static readonly string[] RefusedTypes = ["image/heic", "image/heif", "image/heic-sequence", "image/heif-sequence", "image/webp"];
    private static readonly string[] HeifBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis", "hevm", "hevs", "mif1", "msf1"];

    public async Task<(WorkOrderAttachmentView View, bool Replayed)> AttachAsync(Guid workOrderId, FileUpload upload, string? label, Guid? clientFileId = null,
        CancellationToken ct = default)
    {
        ClientIds.EnsureV7(clientFileId);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.EnsureExecuteOrEditAsync(w, "You cannot add files to work orders at this site.", ct);
        var chosen = string.IsNullOrWhiteSpace(label) ? AttachmentLabels.None : label.Trim().ToLowerInvariant();
        if (!AttachmentLabels.All.Contains(chosen, StringComparer.Ordinal)) throw new ValidationException("label", "Choose before, after or no label.");
        WorkOrderService.EnsureTakesExecutionData(w);

        // Run 8 MR8-10 (G10): a retried upload with the same client file id answers the original attachment (uq_file_object_client_id)
        if (clientFileId is { } cid && await db.Set<FileObject>().AsNoTracking().SingleOrDefaultAsync(f => f.ClientFileId == cid, ct) is { } priorFile)
        {
            var link = await db.Set<WorkOrderAttachment>().AsNoTracking().SingleOrDefaultAsync(a => a.FileId == priorFile.Id && a.WorkOrderId == w.Id, ct)
                ?? throw ClientIds.Conflict("file");
            return ((await ViewsAsync([link], ct))[0], true);
        }

        return (await StoreAsync(w, upload, chosen, null, ct, clientFileId), false);
    }

    /// <summary>
    /// Run 3 R6b (WOM-23 AC3, F106): a photo or file added after close is an addendum's attachment - POST
    /// /work-orders/{id}/addenda/{addendumId}/attachments by a holder of work_orders.correct at the site; the same upload rules, stored as a
    /// work_order_attachment row with addendum_id (the one attachment insert a Closed order accepts). The R5a route keeps 409 use_addendum.
    /// </summary>
    public async Task<WorkOrderAttachmentView> AttachToAddendumAsync(Guid workOrderId, Guid addendumId, FileUpload upload, string? label, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.Access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w.SiteId,
            "You cannot add files to addenda at this site.", ct);
        var addendum = await db.Set<WorkOrderAddendum>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == addendumId && a.WorkOrderId == w.Id, ct)
                       ?? throw new NotFoundException("Addendum");
        var chosen = string.IsNullOrWhiteSpace(label) ? AttachmentLabels.None : label.Trim().ToLowerInvariant();
        if (!AttachmentLabels.All.Contains(chosen, StringComparer.Ordinal)) throw new ValidationException("label", "Choose before, after or no label.");
        return await StoreAsync(w, upload, chosen, addendum.Id, ct);
    }

    private async Task<WorkOrderAttachmentView> StoreAsync(WorkOrder w, FileUpload upload, string chosen, Guid? addendumId, CancellationToken ct, Guid? clientFileId = null)
    {
        var rules = await files.UploadRulesAsync(ct);
        var bytes = await ReadAtMostAsync(upload.Content, rules.MaxBytes, ct) ?? throw new ValidationException("file", "This file is too large.");
        if (bytes.Length == 0) throw new ValidationException("file", "Choose a file.");
        var name = upload.FileName ?? string.Empty;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var declared = (upload.ContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (IsRefusedPhotoType(name, upload.ContentType, bytes))
        {
            throw new CodedException(422, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
        }

        StoredFile stored;
        var photo = declared.StartsWith("image/", StringComparison.Ordinal) || PhotoExtensions.Contains(extension);
        if (photo)
        {
            if (declared is not ("" or Jpeg or Png or "image/jpg" or "image/pjpeg") && !PhotoExtensions.Contains(extension))
            {
                throw new CodedException(422, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
            }

            var cleaned = images.Clean(bytes) ?? throw new ValidationException("file", "This file is not a JPEG or PNG image: its content does not match its name or type.");
            var stem = cleaned.ContentType == Png ? "photo.png" : "photo.jpg"; // the sender's file name is never kept (D6)
            stored = await files.StoreAsync(stem, cleaned.ContentType, cleaned.Content, AttachedToType, w.Id, ct);
        }
        else
        {
            stored = await files.StoreUploadAsync(new FileUpload(upload.FileName, upload.ContentType, new MemoryStream(bytes, false)), AttachedToType, w.Id, "file", ct);
        }

        // Run 8 MR8-10 (G10): the client file id lands on app.file_object so uq_file_object_client_id recognises a retry
        if (clientFileId is { } cfid)
        {
            var row = await db.Set<FileObject>().SingleAsync(f => f.Id == stored.Id, ct);
            row.ClientFileId = cfid;
        }

        var link = new WorkOrderAttachment { Id = Ids.New(), WorkOrderId = w.Id, FileId = stored.Id, Label = chosen, AddendumId = addendumId };
        db.Add(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && clientFileId is not null)
        {
            throw ClientIds.Conflict("file"); // the same client file id arrived twice at once
        }
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.AttachmentAdded, ExecutionEntityTypes.Attachment, link.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, file_id = stored.Id, label = chosen, content_type = stored.ContentType, size_bytes = stored.SizeBytes, photo,
                exif_stripped = photo, addendum_id = addendumId,
            }, SiteId: w.SiteId), ct);
        log.LogInformation("File {FileId} attached to work order {WorkOrderId} (addendum {AddendumId})", stored.Id, w.Id, addendumId);
        return (await ViewsAsync([link], ct))[0];
    }

    /// <summary>The order-level files (not the photos of checklist steps, which the steps list).</summary>
    public async Task<IReadOnlyList<WorkOrderAttachmentView>> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        return await ViewsAsync(await OrderFilesAsync([w.Id], ct), ct);
    }

    /// <summary>
    /// Run 8 R5b (MOB-06-AC2): <see cref="ListAsync"/> for a page of orders (the mobile feed) - the same visibility rule, rows and
    /// order, in a fixed number of queries. An order the caller may not see is absent.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WorkOrderAttachmentView>>> ListForOrdersAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct = default)
    {
        var visible = (await orders.VisibleOrdersAsync(workOrderIds, ct)).Select(w => w.Id).ToList();
        var views = await ViewsAsync(await OrderFilesAsync(visible, ct), ct);
        return visible.ToDictionary(id => id, id => (IReadOnlyList<WorkOrderAttachmentView>)[.. views.Where(v => v.WorkOrderId == id)]);
    }

    /// <summary>The order-level files (not a step's) of the given orders, oldest first.</summary>
    private Task<List<WorkOrderAttachment>> OrderFilesAsync(List<Guid> workOrderIds, CancellationToken ct) =>
        workOrderIds.Count == 0 ? Task.FromResult(new List<WorkOrderAttachment>())
            : db.Set<WorkOrderAttachment>().AsNoTracking().Where(a => workOrderIds.Contains(a.WorkOrderId) && a.StepId == null)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(ct);

    /// <summary>The bytes of one file of the order (404 outside the caller's sites, like another organization's); each download is audited.</summary>
    public async Task<WorkOrderAttachmentFile> DownloadAsync(Guid workOrderId, Guid attachmentId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var link = await db.Set<WorkOrderAttachment>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId && a.WorkOrderId == w.Id, ct)
            ?? throw new NotFoundException(AttachmentEntity);
        var file = await files.ReadAsync(link.FileId, ct) ?? throw new NotFoundException(AttachmentEntity);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.AttachmentDownloaded, ExecutionEntityTypes.Attachment, link.Id, null,
            new { work_order_id = w.Id, number = w.Number, file_id = link.FileId, size_bytes = file.File.SizeBytes }, SiteId: w.SiteId), ct);
        return new WorkOrderAttachmentFile(file.File.OriginalName, file.File.ContentType, file.Content);
    }

    private async Task<List<WorkOrderAttachmentView>> ViewsAsync(IReadOnlyList<WorkOrderAttachment> links, CancellationToken ct)
    {
        if (links.Count == 0) return [];
        var fileIds = links.Select(l => l.FileId).ToList();
        var fileRows = await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var names = await orders.NamesAsync(links.Select(l => l.CreatedBy), ct);
        return [.. links.Select(l =>
        {
            var f = fileRows.GetValueOrDefault(l.FileId);
            var type = f?.ContentType ?? string.Empty;
            var held = f is not null && FileScan.IsHeld(f.ScanStatus); // CSE-1 (F143): the server decides; the client renders from it
            return new WorkOrderAttachmentView(l.Id, l.WorkOrderId, l.FileId, f?.OriginalName ?? string.Empty, type, f?.SizeBytes ?? 0L, l.Label, type is Jpeg or Png,
                l.CreatedBy, names.GetValueOrDefault(l.CreatedBy), l.CreatedAt, l.AddendumId, held, !held && type is Jpeg or Png);
        })];
    }

    /// <summary>
    /// D6: HEIC/HEIF or WebP by extension, declared type or content - refused with <see cref="ChecklistCodes.PhotoTypeRefused"/>. Shared with
    /// the staff request photo route (Run 8 W3b, RequestService.AttachAsync).
    /// </summary>
    internal static bool IsRefusedPhotoType(string? fileName, string? contentType, byte[] bytes)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        var declared = (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        return RefusedExtensions.Contains(extension) || RefusedTypes.Contains(declared) || IsHeicOrWebP(bytes);
    }

    /// <summary>HEIC/HEIF (ISO base media "ftyp" with a HEIF brand) or WebP ("RIFF" ... "WEBP"), recognised so they are refused with the D6 message.</summary>
    internal static bool IsHeicOrWebP(byte[] data)
    {
        if (data.Length < 12) return false;
        if (data.AsSpan(4, 4).SequenceEqual("ftyp"u8) && HeifBrands.Contains(Encoding.ASCII.GetString(data, 8, 4))) return true;
        return data.AsSpan(0, 4).SequenceEqual("RIFF"u8) && data.AsSpan(8, 4).SequenceEqual("WEBP"u8);
    }

    internal static async Task<byte[]?> ReadAtMostAsync(Stream s, long max, CancellationToken ct)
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
