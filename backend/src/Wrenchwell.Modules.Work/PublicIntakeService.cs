using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using L = Wrenchwell.Modules.Work.IntakeLinkService.Statuses;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The public intake (Run 3 R2a: WRQ-02, WRQ-03, WRQ-04, WRQ-12, MOB-03; Functional Spec Requests v1 sections 4.4 T1/T4, 7.1 to
/// 7.8; contract F21, F22, F25, F26, F29, F32, SF-19). Anonymous callers never read a tenant table directly: the link token,
/// the confirmation token and the status code-and-token pair are resolved by the SECURITY DEFINER functions of M033 into
/// (organization, id) and only then is that organization's tenant scope opened. Every failure to resolve answers one neutral
/// body. Every write, its audit event and the contact email of one call share one transaction; the email is sent last,
/// just before the commit. Limits are rule data of requests.intake (no literal limit here).
/// </summary>
public sealed class PublicIntakeService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    RuleLookup rules,
    IntakeFormTokens formTokens,
    IMalwareScanner scanner,
    IImageCleaner images,
    IFileService files,
    IClock clock,
    RequestCategoryService categories,
    RequestRouter router,
    RequestNotices notices,
    RequestComments comments,
    CommentViews commentViews,
    ILogger<PublicIntakeService> log)
{
    /// <summary>attached_to_type of a photo uploaded with a form token, before the form is submitted.</summary>
    public const string FormAttachmentType = "request_intake_form";

    /// <summary>F29: every status miss answers no sooner than this after the call started (one fixed small delay).</summary>
    private const int MissDelayMilliseconds = 400;

    private const string ContactKind = "contact";
    public const long BytesPerMegabyte = 1024 * 1024;

    private readonly RequestLocations locations = new(db);

    private sealed record Resolved(Guid OrgId, Guid Id);

    /// <summary>The longest contact email a resend looks up (RFC 5321 path limit); a longer one is a miss like any other.</summary>
    private const int ResendEmailMax = 320;

    private sealed class ResolvedRow
    {
        public Guid OrgId { get; set; }

        public Guid Id { get; set; }
    }

    public static DomainException Neutral() => new CodedException(404, RequestCodes.IntakeUnavailable, RequestCodes.NeutralText);

    private static DomainException StatusMiss() => new CodedException(404, RequestCodes.NotFound, RequestCodes.StatusNotFoundText);

    private static DomainException BotRefusal() => new CodedException(422, RequestCodes.FormTokenInvalid, "Could not send. Reload the page and try again.");

    // ------------------------------------------------------------------------------------------------ resolution (F21, F32)

    private async Task<Resolved?> ResolveAsync(FormattableString sql, CancellationToken ct)
    {
        using var _ = db.UnscopedRegistryRead();
        var row = await db.Database.SqlQuery<ResolvedRow>(sql).FirstOrDefaultAsync(ct);
        return row is null ? null : new Resolved(row.OrgId, row.Id);
    }

    private Task<Resolved?> ResolveLinkAsync(string token, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(token) ? Task.FromResult<Resolved?>(null)
            : ResolveAsync($"SELECT org_id AS \"OrgId\", link_id AS \"Id\" FROM platform.resolve_intake_link({RequestTokens.Hash(token)})", ct);

    /// <summary>Opens the organization's scope as the public intake actor (no person; no address in the audit trail, spec 4.5).</summary>
    private async Task BeginAsync(Guid orgId, CancellationToken ct)
    {
        actor.OrgId = orgId;
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.Contact; // R3a SF-20 (F46): audited as the contact, no actor id, source public
        actor.ActorName = "Requester (public page)";
        actor.Source = "public";
        actor.SourceAddress = null;
        await db.BeginTenantScopeAsync(orgId, ct);
    }

    private async Task<T> InScopeAsync<T>(Guid orgId, Func<Task<T>> work, CancellationToken ct)
    {
        await BeginAsync(orgId, ct);
        try
        {
            var result = await work();
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>The link of a token inside its scope, or the neutral answer (unknown, disabled, expired, retired without grace).</summary>
    private async Task<(Resolved Link, IntakeLink Row)> LinkAsync(string token, CancellationToken ct)
    {
        var resolved = await ResolveLinkAsync(token, ct) ?? throw Neutral();
        await BeginAsync(resolved.OrgId, ct);
        var row = await db.Set<IntakeLink>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == resolved.Id, ct);
        if (row is null || row.Status is not (L.Enabled or L.Retired)) throw Neutral();
        return (resolved, row);
    }

    private async Task<T> WithLinkAsync<T>(string token, Func<IntakeLink, Task<T>> work, CancellationToken ct)
    {
        try
        {
            var (_, link) = await LinkAsync(token, ct);
            var result = await work(link);
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    private Task<int> IntakeAsync(string key, CancellationToken ct) => rules.IntAsync(RuleSets.RequestsIntake, key, ct);

    /// <summary>The form overhead allowed on top of the photo itself in one upload body (Run 7 fix round 3 FR-R7-8).</summary>
    public const long UploadOverheadBytes = BytesPerMegabyte;

    /// <summary>The photo size used when no platform value can be read (the seeded default).</summary>
    private const int DefaultMaxPhotoMb = 10;

    /// <summary>
    /// Run 7 fix round 3 FR-R7-8 (CSE-R7-G4-09; review item 3): the largest anonymous upload body, known BEFORE the body is read: the link of
    /// the path token is resolved first (an unknown or closed link gets its usual refusal and nothing is read), and the bound is THAT
    /// organization's own intake.max_photo_mb in force (its override, else the platform default), capped at <see cref="UploadCeilingMb"/>,
    /// plus <see cref="UploadOverheadBytes"/>. The form token and the photo size are still checked after the body (AttachAsync).
    /// </summary>
    public Task<long> UploadBodyLimitAsync(string token, CancellationToken ct = default) => WithLinkAsync(token, async _ =>
        await MaxPhotoMbAsync(ct) * BytesPerMegabyte + UploadOverheadBytes, ct);

    /// <summary>
    /// Item B: the organization's intake.max_photo_mb in force as a whole number of megabytes: the value rounded UP (0.5 is 1), the platform
    /// default when the rule is missing or not positive (never an error before the body is read), and at most <see cref="UploadCeilingMb"/>.
    /// The same number bounds the body, the photo (AttachAsync) and what the form advertises (FormAsync).
    /// </summary>
    private async Task<long> MaxPhotoMbAsync(CancellationToken ct)
    {
        var value = await rules.TryGetAsync(RuleSets.RequestsIntake, "intake.max_photo_mb", null, ct);
        var mb = value?.Number is { } n && n > 0 ? (long)Math.Ceiling(n) : DefaultMaxPhotoMb;
        return Math.Min(UploadCeilingMb, mb);
    }

    /// <summary>The hard ceiling of the pre-read upload bound, whatever a rule says (review item 3).</summary>
    public const long UploadCeilingMb = 50;

    // ------------------------------------------------------------------------------------------------ form (7.1, 7.2)

    /// <summary>The form before submit: emergency notice, in-scope location labels, the site name only when the link says so, and a form token.</summary>
    public Task<PublicForm> FormAsync(string token, CancellationToken ct = default) => WithLinkAsync(token, async link =>
    {
        var places = await locations.SubtreeAsync(link.ScopeLocationId, ct);
        var site = link.ShowSiteName ? (await locations.OneAsync(link.SiteId, ct))?.SiteName : null;
        var lifetime = TimeSpan.FromMinutes(await IntakeAsync("intake.form_token_minutes", ct));
        return new PublicForm("open", link.EmergencyNotice, site, [.. places.Select(p => new PublicLocation(p.Id, p.Label))], scanner.IsConfigured,
            await IntakeAsync("intake.max_photos", ct), (int)await MaxPhotoMbAsync(ct), formTokens.Issue(link.Id, lifetime),
            await categories.ActiveForFormsAsync(anonymous: true, ct)); // R2b WRQ-11-AC3: only the fields visible to anonymous people
    }, ct);

    /// <summary>SF-19: an asset by short code or tag, only when it is inside the link's scope and not retired; otherwise one identical 404.</summary>
    public Task<PublicAsset> AssetAsync(string token, string code, CancellationToken ct = default) => WithLinkAsync(token, async link =>
    {
        var asset = await FindAssetAsync(link, code, ct) ?? throw new CodedException(404, RequestCodes.NotFound, "We could not find that code here.");
        // R3a WRQ-15-AC2 (R-2): only the capped text, only for an asset inside the link's scope
        var open = await db.Set<WorkRequest>().AsNoTracking().AnyAsync(r => r.AssetId == asset.AssetId && OpenForIndicator.Contains(r.Status), ct);
        return open ? asset with { OpenReports = RequestCodes.OpenReportsText } : asset;
    }, ct);

    private static readonly string[] OpenForIndicator = [S.New, S.InReview, S.NeedsInformation, S.PendingSecondReview, S.Held];

    private async Task<PublicAsset?> FindAssetAsync(IntakeLink link, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var upper = code.Trim().ToUpperInvariant();
        var tag = RequestRules.NormalizeTag(code);
        var candidates = await db.Set<Asset>().AsNoTracking().Where(a => a.ShortCode.ToUpper() == upper || a.TagNormalized == tag)
            .Select(a => new { a.Id, a.Name, a.LocationId, a.Status }).ToListAsync(ct);
        foreach (var a in candidates.Where(a => AssetStatuses.IsLive(a.Status)))
        {
            if (await locations.InSubtreeAsync(link.ScopeLocationId, a.LocationId, ct)) return new PublicAsset(a.Id, a.Name, a.LocationId);
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------ attachments (7.8, F26)

    /// <summary>
    /// A photo for a form not yet sent: refused (neutral 404) when no scanner is configured; JPEG or PNG by sniffing only;
    /// size, count and total caps from rule data; metadata stripped; stored pending_scan and attached to the form until the
    /// submission of the same form links it to the request.
    /// </summary>
    public Task<Guid> AttachAsync(string token, string? formToken, Stream content, CancellationToken ct = default) => WithLinkAsync(token, async link =>
    {
        if (!scanner.IsConfigured) throw Neutral();
        if (formTokens.Validate(formToken, link.Id, TimeSpan.Zero) != FormTokenResult.Valid) throw BotRefusal();
        var maxMb = await MaxPhotoMbAsync(ct); // item B: rounded up, default when missing, capped at 50 MB (as the body bound)
        var bytes = await ReadAtMostAsync(content, maxMb * BytesPerMegabyte, ct)
                    ?? throw new CodedException(422, RequestCodes.AttachmentTooLarge, $"Each photo can be at most {maxMb} MB. Choose a smaller photo.");
        var cleaned = bytes.Length == 0 ? null : images.Clean(bytes);
        if (cleaned is null)
        {
            throw new CodedException(422, RequestCodes.AttachmentTypeRefused, "Photos must be JPEG or PNG. On a phone, choose the most compatible format or take a screenshot of the photo.");
        }

        // Review fix round 2 (27): the antivirus scan runs BEFORE the per-link lock, so a slow scan never holds other uploads of the link;
        // the lock then covers only the short check-and-insert step (the per-form and per-link limits, the stored row and its audit event).
        // Gate 4 item 40: the same limits are checked first WITHOUT the lock (cheap reads), so an upload already over a limit is refused
        // before any scan; they are checked again under the lock after the scan (the decisive check).
        var formId = IntakeFormTokens.FormId(formToken!);
        await CheckFormLimitsAsync(formId, cleaned.Content.LongLength, ct);
        await CheckLinkUploadCeilingAsync(link, cleaned.Content.LongLength, ct);
        var verdict = await scanner.ScanAsync(cleaned.Content, cleaned.ContentType, ct);
        if (verdict == ScanVerdict.Infected) throw new CodedException(422, RequestCodes.AttachmentTypeRefused, "This photo was not accepted.");
        await LockLinkUploadsAsync(link, ct);
        await CheckFormLimitsAsync(formId, cleaned.Content.LongLength, ct);
        await CheckLinkUploadCeilingAsync(link, cleaned.Content.LongLength, ct);
        var name = cleaned.ContentType == "image/png" ? "photo.png" : "photo.jpg"; // the sender's file name is never kept
        var stored = await files.StoreAsync(name, cleaned.ContentType, cleaned.Content, FormAttachmentType, formId, ct);
        var row = await db.Set<FileObject>().SingleAsync(f => f.Id == stored.Id, ct);
        row.ScanStatus = verdict == ScanVerdict.Clean ? "clean" : "pending_scan";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.AttachmentAdded, RequestEntityTypes.Attachment, stored.Id, null,
            new { file_id = stored.Id, link_id = link.Id, sniffed_type = cleaned.ContentType, size_bytes = stored.SizeBytes, scan_status = row.ScanStatus, exif_stripped = true, added_by_kind = ContactKind },
            SiteId: link.SiteId), ct);
        return stored.Id;
    }, ct);

    private sealed class UploadTotals
    {
        public int Count { get; set; }

        public long Bytes { get; set; }
    }

    /// <summary>
    /// CO-R7-14 (CSE-20 b): a per-LINK ceiling on photos uploaded to forms not (yet) submitted, so a script cannot fill storage one fresh
    /// form at a time. Counted over the form token lifetime (intake.form_token_minutes, the rolling window: an older unsubmitted photo can
    /// no longer be submitted); limits intake.max_unsubmitted_photos_per_link and intake.max_unsubmitted_mb_per_link (rule data). The link
    /// of an unsubmitted photo is the link_id of its requests.attachment.added audit event (file_object carries no link; no migration).
    /// Over the ceiling: 429 intake_upload_limit, nothing stored. The purge of unsubmitted photos is carried (not here).
    /// </summary>
    /// <summary>
    /// Review fix round 1 (15), round 2 (27): two uploads to one link at once are checked and inserted one after the other (a transaction
    /// lock, released at commit). Taken after the scan; it serialises the per-form photo and size limits and the per-link ceiling.
    /// </summary>
    private Task LockLinkUploadsAsync(IntakeLink link, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"intake.link.uploads:" + link.Id}, 0))", ct);

    /// <summary>The per-form photo count and total size (rule data intake.max_photos, intake.max_request_mb); decisive under the link lock.</summary>
    private async Task CheckFormLimitsAsync(Guid formId, long adding, CancellationToken ct)
    {
        var earlier = await db.Set<FileObject>().AsNoTracking().Where(f => f.AttachedToType == FormAttachmentType && f.AttachedToId == formId).Select(f => f.SizeBytes).ToListAsync(ct);
        var maxPhotos = await IntakeAsync("intake.max_photos", ct);
        if (earlier.Count >= maxPhotos) throw new CodedException(422, RequestCodes.AttachmentLimit, $"You can add up to {maxPhotos} photos.");
        var maxTotalMb = await IntakeAsync("intake.max_request_mb", ct);
        if (earlier.Sum() + adding > maxTotalMb * BytesPerMegabyte)
        {
            throw new CodedException(422, RequestCodes.AttachmentTooLarge, $"The photos of one report can be at most {maxTotalMb} MB together.");
        }
    }

    /// <summary>A cheap read before the scan; decisive under <see cref="LockLinkUploadsAsync"/>.</summary>
    private async Task CheckLinkUploadCeilingAsync(IntakeLink link, long adding, CancellationToken ct)
    {
        var maxPhotos = await IntakeAsync("intake.max_unsubmitted_photos_per_link", ct);
        var maxMb = await IntakeAsync("intake.max_unsubmitted_mb_per_link", ct);
        var since = clock.UtcNow - TimeSpan.FromMinutes(await IntakeAsync("intake.form_token_minutes", ct));
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var linkText = link.Id.ToString();
        var totals = await db.Database.SqlQuery<UploadTotals>($"""
            SELECT count(*)::int AS "Count", coalesce(sum(f.size_bytes), 0)::bigint AS "Bytes"
            FROM app.file_object f
            WHERE f.org_id = {org} AND f.attached_to_type = {FormAttachmentType} AND f.created_at > {since}
              AND EXISTS (SELECT 1 FROM audit.audit_event e
                          WHERE e.org_id = f.org_id AND e.entity_type = {RequestEntityTypes.Attachment} AND e.entity_id = f.id
                            AND e.action = {RequestEvents.AttachmentAdded} AND e.new_value->>'link_id' = {linkText})
            """).SingleAsync(ct);
        if (totals.Count >= maxPhotos || totals.Bytes + adding > maxMb * BytesPerMegabyte)
        {
            throw new CodedException(429, RequestCodes.IntakeUploadLimit, "This form cannot take more photos right now. Send your report without photos, or try again later.");
        }
    }

    /// <summary>The stream's bytes, or null when it holds more than <paramref name="max"/> (read at most one chunk past the limit).</summary>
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

    // ------------------------------------------------------------------------------------------------ T1 submit (7.4, 7.5)

    /// <summary>
    /// T1: Awaiting confirmation (New at once when safety-flagged, R-13) and the confirmation email (F25). The form token is
    /// the idempotency key: the same token again answers the original reference and sends nothing (F22). Every bot signal
    /// (honeypot, too fast, another link's or a broken token) answers form_token_invalid and stores nothing; a refusal does
    /// not use the token up. Returns the stored reference code.
    /// </summary>
    public Task<string> SubmitAsync(string token, PublicSubmission req, string publicBase, CancellationToken ct = default) => WithLinkAsync(token, async link =>
    {
        var minFill = TimeSpan.FromSeconds(await IntakeAsync("intake.min_fill_seconds", ct));
        if (!string.IsNullOrEmpty(req.Website) || formTokens.Validate(req.FormToken, link.Id, minFill) != FormTokenResult.Valid) throw BotRefusal();
        var tokenHash = IntakeFormTokens.Hash(req.FormToken!);
        var replay = await db.Set<WorkRequest>().AsNoTracking().Where(r => r.SubmissionTokenHash == tokenHash).Select(r => r.ReferenceCode).FirstOrDefaultAsync(ct);
        if (replay is not null) return replay;

        // fields (spec 4.1, 4.3): specific messages for validation only
        var errors = new Dictionary<string, string[]>();
        var email = RequestRules.Clean(req.ContactEmail);
        if (email is null)
        {
            throw new CodedException(422, RequestCodes.ContactEmailRequired, "Enter an email address. A phone number alone is not accepted; we send the confirmation link by email.");
        }

        if (!RequestRules.IsEmail(email)) errors["contactEmail"] = ["Enter a valid email address."];
        var name = RequestRules.Clean(req.ContactName);
        if (name is null) errors["contactName"] = ["Enter your name."];
        else if (name.Length > RequestRules.ContactNameMax) errors["contactName"] = [$"Keep the name to {RequestRules.ContactNameMax} characters."];
        var phone = RequestRules.Clean(req.ContactPhone);
        if (phone is { Length: > RequestRules.ContactPhoneMax }) errors["contactPhone"] = [$"Keep the phone number to {RequestRules.ContactPhoneMax} characters."];
        if (req.LocationId is null) errors["locationId"] = ["Choose where the problem is."];
        var (description, urgency) = RequestRules.CheckWhat(req.Description, req.SuggestedUrgency, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        email = email.ToLowerInvariant();

        var place = await locations.OneAsync(req.LocationId!.Value, ct);
        if (place is null || place.IsSite || !place.Active || !await locations.InSubtreeAsync(link.ScopeLocationId, place.Id, ct))
        {
            throw new ValidationException("locationId", "Choose a place from the list.");
        }

        PublicAsset? asset = null;
        if (RequestRules.Clean(req.AssetCode) is { } code)
        {
            asset = await FindAssetAsync(link, code, ct) ?? throw new ValidationException("assetCode", "We could not find that code here. Leave it empty if you are not sure.");
        }

        var formId = IntakeFormTokens.FormId(req.FormToken!);
        var attachmentIds = (req.AttachmentIds ?? []).Distinct().ToList();
        var photos = await db.Set<FileObject>().Where(f => attachmentIds.Contains(f.Id) && f.AttachedToType == FormAttachmentType && f.AttachedToId == formId).ToListAsync(ct);
        if (photos.Count != attachmentIds.Count) throw new ValidationException("attachmentIds", "A photo could not be found. Add it again.");

        // R2b (F33): the category and the answers a visitor may give (only fields visible to anonymous people)
        var captured = await categories.ResolveForSubmitAsync(req.CategoryId, req.CustomValues, anonymous: true, ct);
        var safety = req.SafetyConcern ?? false;
        var now = clock.UtcNow;
        await CheckContactLimitsAsync(link, email, safety, now, ct);

        // duplicate guard (spec 7.4): the same contact, asset and text within the guard window answers the original reference, no second email
        var contentHash = SHA256.HashData(Encoding.UTF8.GetBytes($"{description!.Trim().ToLowerInvariant()}\n{asset?.AssetId}\n{email}"));
        var guard = TimeSpan.FromMinutes(await IntakeAsync("requests.duplicate_guard_minutes", ct));
        var since = now - guard;
        var duplicate = await db.Set<WorkRequest>().AsNoTracking()
            .Where(r => r.IntakeLinkId == link.Id && r.ContentHash == contentHash && r.SubmittedAt > since).Select(r => r.ReferenceCode).FirstOrDefaultAsync(ct);
        if (duplicate is not null) return duplicate;

        var r = new WorkRequest
        {
            // Run 13b R3 (HCF-46-AC2, RS-16): a category-derived flag is recorded at submit but keeps Awaiting confirmation (only the visitor's own
            // box makes a report New at once); its reviewers are alerted when the visitor confirms
            Id = Ids.New(), ReferenceCode = await RequestRules.NewReferenceCodeAsync(db, ct), Status = safety ? S.New : S.AwaitingConfirmation, Source = "link",
            SiteId = link.SiteId, LocationId = place.Id, AssetId = asset?.AssetId, Description = description, SubmittedDescription = description, SuggestedUrgency = RequestUrgencyFloor.Apply(urgency, captured.UrgencyFloor) ?? urgency, // review fix (FX3-1): the floor holds on the link too
            SafetyFlag = safety || captured.SetsSafetyFlag, RequesterKind = ContactKind, IntakeLinkId = link.Id, SubmissionTokenHash = tokenHash, ContentHash = contentHash, SubmittedAt = now, RecordedAt = now,
            CategoryId = captured.CategoryId, CategoryFormVersion = captured.Version, CustomValues = captured.CustomValues,
        };
        var contact = new RequestContact
        {
            Id = Ids.New(), RequestId = r.Id, ContactName = name!, ContactEmail = email, ContactPhone = phone, // F40: the confirmation token is issued when the email is sent
        };
        r.ContactId = contact.Id;
        db.Add(r);
        db.Add(contact);
        db.Add(RequestRules.History(r.Id, null, r.Status, RequestTransitions.SubmitPublic, ContactKind, null, null, now));
        var ordinal = 0;
        foreach (var f in attachmentIds.Select(id => photos.Single(p => p.Id == id)))
        {
            f.AttachedToType = RequestEntityTypes.Request;
            f.AttachedToId = r.Id;
            db.Add(new RequestAttachment
            {
                Id = Ids.New(), RequestId = r.Id, FileId = f.Id, SniffedType = f.ContentType, SizeBytes = f.SizeBytes, Ordinal = ++ordinal, AddedByKind = ContactKind, ExifStripped = true,
            });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.Submitted, RequestEntityTypes.Request, r.Id, null, new
        {
            request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, location_id = r.LocationId, asset_id = r.AssetId, status_from = (string?)null,
            status_to = r.Status, actor_kind = ContactKind, source = r.Source, link_id = link.Id, category_id = r.CategoryId, safety_flag = r.SafetyFlag,
            suggested_urgency = r.SuggestedUrgency, contact_email_hash = RequestTokens.EmailHashPrefix(email, await OrgIdentifierHashKey.CurrentAsync(db, ct)), attachments = ordinal, category_form_version = r.CategoryFormVersion,
        }, SiteId: r.SiteId), ct);
        if (r.Status == S.New) await router.RouteAsync(r, ct); // R2b F34: a safety-flagged report is New at once and routed now; others when confirmed
        if (r.SafetyFlag && r.Status == S.New) await notices.SafetyFlaggedAsync(r, ct); // R3a WRQ-09-AC1 / R-13: the designated reviewers at once (Run 13b R3: a New report only)

        // F40: queued in this transaction, sent by the Worker (ContactMailJobs); the confirmation token is issued at send time
        await notices.QueueContactAsync(r, ContactMailKinds.Confirm, new Dictionary<string, object?> { ["base"] = publicBase.TrimEnd('/') }, ct);
        log.LogInformation("Public request {RequestId} submitted through intake link {LinkId} (safety flag {SafetyFlag})", r.Id, link.Id, r.SafetyFlag);
        return r.ReferenceCode;
    }, ct);

    /// <summary>
    /// The per-contact limits counted from stored requests (spec 6: intake.per_contact_per_day; safety bypass per link per hour
    /// and per contact per day), with the link's own override first. Over a limit: 429 with Retry-After, nothing stored.
    /// </summary>
    private async Task CheckContactLimitsAsync(IntakeLink link, string email, bool safety, DateTimeOffset now, CancellationToken ct)
    {
        var day = now.AddDays(-1);
        var mine = from r in db.Set<WorkRequest>().AsNoTracking()
                   join c in db.Set<RequestContact>().AsNoTracking() on r.ContactId equals c.Id
                   where c.ContactEmail == email && r.SubmittedAt > day
                   select r;
        var perContact = link.RatePerContactDay ?? await IntakeAsync("intake.per_contact_per_day", ct);
        var count = await mine.CountAsync(ct);
        if (count >= perContact) throw new IntakeLimitException(await RetryAfterAsync(mine, TimeSpan.FromDays(1), now, ct));
        if (!safety) return;
        var safetyPerContact = link.SafetyBypassPerContactDay ?? await IntakeAsync("intake.safety_bypass_per_contact_per_day", ct);
        if (await mine.CountAsync(r => r.SafetyFlag, ct) >= safetyPerContact) throw new IntakeLimitException(await RetryAfterAsync(mine.Where(r => r.SafetyFlag), TimeSpan.FromDays(1), now, ct));
        var hour = now.AddHours(-1);
        var linkSafety = db.Set<WorkRequest>().AsNoTracking().Where(r => r.IntakeLinkId == link.Id && r.SafetyFlag && r.SubmittedAt > hour);
        var safetyPerLink = link.SafetyBypassPerLinkHour ?? await IntakeAsync("intake.safety_bypass_per_link_per_hour", ct);
        if (await linkSafety.CountAsync(ct) >= safetyPerLink) throw new IntakeLimitException(await RetryAfterAsync(linkSafety, TimeSpan.FromHours(1), now, ct));
    }

    private static async Task<TimeSpan> RetryAfterAsync(IQueryable<WorkRequest> counted, TimeSpan window, DateTimeOffset now, CancellationToken ct)
    {
        var oldest = await counted.MinAsync(r => (DateTimeOffset?)r.SubmittedAt, ct) ?? now;
        var wait = oldest + window - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }

    // ------------------------------------------------------------------------------------------------ T4 confirm (F25, F32)

    /// <summary>
    /// T4 by the single-use confirmation link: New, or Held when the contact is unknown and the link holds unknown contacts.
    /// A second use answers "already confirmed" and changes nothing. After the first confirmation the contact gets the status
    /// link (code and token, the token in the fragment). An unknown, expired or broken token answers a generic 404.
    /// </summary>
    public async Task<ConfirmResult> ConfirmAsync(string? token, string publicBase, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) throw StatusMiss();
        var resolved = await ResolveAsync($"SELECT org_id AS \"OrgId\", request_id AS \"Id\" FROM platform.resolve_request_confirm_token({RequestTokens.Hash(token.Trim())})", ct)
                       ?? throw StatusMiss();
        return await InScopeAsync(resolved.OrgId, async () =>
        {
            var r = await db.Set<WorkRequest>().SingleOrDefaultAsync(x => x.Id == resolved.Id, ct) ?? throw StatusMiss();
            var c = await db.Set<RequestContact>().SingleOrDefaultAsync(x => x.RequestId == r.Id && x.Id == r.ContactId, ct) ?? throw StatusMiss();
            var display = RequestReferenceCodes.Display(r.ReferenceCode);
            if (c.EmailVerifiedAt is not null || r.Status is S.Spam or S.Withdrawn)
            {
                return new ConfirmResult(display, r.Status == S.Held ? "held" : "received", true);
            }

            var now = clock.UtcNow;
            c.EmailVerifiedAt = now;
            var from = r.Status;
            var held = false;
            if (r.Status == S.AwaitingConfirmation)
            {
                var link = r.IntakeLinkId is { } lid ? await db.Set<IntakeLink>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == lid, ct) : null;
                held = link is { HoldUnknownContacts: true } && !await KnownContactAsync(r, c.ContactEmail, ct);
                r.Status = held ? S.Held : S.New;
                r.HeldReason = held ? "unknown_contact" : null;
                db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.Confirm, ContactKind, null, null, now));
            }

            await db.SaveChangesAsync(ct);
            var payload = new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = ContactKind };
            await audit.WriteAsync(new AuditEntry(RequestEvents.Confirmed, RequestEntityTypes.Request, r.Id, new { status = from }, payload, SiteId: r.SiteId), ct);
            if (held) await audit.WriteAsync(new AuditEntry(RequestEvents.Held, RequestEntityTypes.Request, r.Id, new { status = from }, new { payload.request_id, payload.reference_code, payload.site_id, status_from = from, status_to = r.Status, held_reason = r.HeldReason, actor_kind = ContactKind }, SiteId: r.SiteId), ct);
            if (from == S.AwaitingConfirmation) await router.RouteAsync(r, ct); // R2b F34: T1 is routed when it leaves Awaiting confirmation (New or Held)
            if (from == S.AwaitingConfirmation && r.SafetyFlag) await notices.SafetyFlaggedAsync(r, ct); // Run 13b R3 (HCF-46-AC2): the category flag's alert, once, at confirmation
            // F40: the status link (the status token is issued when the email is sent)
            await notices.QueueContactAsync(r, ContactMailKinds.StatusLink, new Dictionary<string, object?> { ["base"] = publicBase.TrimEnd('/') }, ct);
            return new ConfirmResult(display, held ? "held" : "received", false);
        }, ct);
    }

    /// <summary>Spec 4.4 T4: known = an earlier request of this link from this email that was confirmed and is not spam (or was converted).</summary>
    private Task<bool> KnownContactAsync(WorkRequest r, string email, CancellationToken ct) =>
        (from x in db.Set<WorkRequest>().AsNoTracking()
         join c in db.Set<RequestContact>().AsNoTracking() on x.ContactId equals c.Id
         where x.Id != r.Id && x.IntakeLinkId == r.IntakeLinkId && c.ContactEmail == email && c.EmailVerifiedAt != null
               && x.Status != S.Spam && x.Status != S.Held && x.Status != S.AwaitingConfirmation && x.Status != S.Withdrawn
         select x.Id).AnyAsync(ct);

    // ------------------------------------------------------------------------------------------------ status lookup (7.6, F29, F32)

    /// <summary>
    /// The requester view for the reference code AND the emailed status token of the same request. Every miss (unknown or
    /// wrong code or token, another organization's, spam) answers one identical 404 after the same fixed delay.
    /// </summary>
    public async Task<PublicStatusView> StatusAsync(string? code, string? token, CancellationToken ct = default)
    {
        var started = Stopwatch.StartNew();
        try
        {
            if (!RequestReferenceCodes.TryParse(code, out var bare) || string.IsNullOrWhiteSpace(token)) throw StatusMiss();
            var resolved = await ResolveAsync($"SELECT org_id AS \"OrgId\", request_id AS \"Id\" FROM platform.resolve_request_status({bare}, {RequestTokens.Hash(token.Trim())})", ct)
                           ?? throw StatusMiss();
            return await InScopeAsync(resolved.OrgId, async () =>
            {
                var r = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == resolved.Id, ct) ?? throw StatusMiss();
                if (r.Status == S.Spam) throw StatusMiss();
                return await PublicViewAsync(r, ct);
            }, ct);
        }
        catch (CodedException e) when (e.Code == RequestCodes.NotFound)
        {
            await MissDelayAsync(started, ct);
            throw;
        }
    }

    private static async Task MissDelayAsync(Stopwatch started, CancellationToken ct)
    {
        var wait = TimeSpan.FromMilliseconds(MissDelayMilliseconds) - started.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
    }

    /// <summary>
    /// Spec 7.6 / F45: the requester's fields only: the label (spec 11, with the order's status once converted), dates, place,
    /// own description, requester-visible comments ("You" or "Maintenance team", never a staff name), the decline reason when
    /// declined, and the actions the contact may take. Never internal comments, staff names, priority, assets, costs or numbers.
    /// </summary>
    private async Task<PublicStatusView> PublicViewAsync(WorkRequest r, CancellationToken ct)
    {
        var place = await locations.OneAsync(r.LocationId, ct);
        var last = await db.Set<RequestStatusHistory>().AsNoTracking().Where(h => h.RequestId == r.Id).MaxAsync(h => (DateTimeOffset?)h.RecordedAt, ct) ?? r.SubmittedAt;
        var wo = r.ConvertedWorkOrderId is { } w ? await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == w).Select(x => x.Status).SingleOrDefaultAsync(ct) : null;
        var thread = await db.Set<Comment>().AsNoTracking()
            .Where(c => c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == r.Id && c.Visibility == CommentValues.RequesterVisible && c.Status == CommentValues.Posted)
            .OrderBy(c => c.OccurredAt).ThenBy(c => c.Id).ToListAsync(ct);
        var shown = thread.Select(c => new PublicComment(c.Body, c.AuthorKind == CommentValues.AuthorContact ? "You" : "Maintenance team", c.OccurredAt)).ToList();
        await commentViews.StampShownAsync([.. thread.Select(c => c.Id)], ct); // R5b spec 10: first delivery on the status page
        string? reason = null;
        if (r.Status == S.Declined)
        {
            reason = !string.IsNullOrWhiteSpace(r.DeclinedReasonText) ? r.DeclinedReasonText
                : r.DeclinedReasonId is { } id ? await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == id).Select(v => v.Label).SingleOrDefaultAsync(ct) : null;
        }

        var actions = new List<string>();
        if (S.Open.Contains(r.Status) && r.Status != S.AwaitingConfirmation) actions.Add("reply");
        if (RequestTransitionGuards.Refusal(RequestTransitions.Withdraw, r.Status, r.SafetyFlag) is null) actions.Add("withdraw");
        return new PublicStatusView(RequestReferenceCodes.Display(r.ReferenceCode), r.Status, RequestStatusLabels.Requester(r.Status, wo), r.SubmittedAt, place?.Label ?? string.Empty,
            r.Description, last, shown, reason, actions);
    }

    /// <summary>The request of a code and status token in its organization's scope (tracked), or the one generic miss (spam included).</summary>
    private async Task<T> WithStatusAsync<T>(string? code, string? token, Func<WorkRequest, Task<T>> work, CancellationToken ct)
    {
        var started = Stopwatch.StartNew();
        try
        {
            if (!RequestReferenceCodes.TryParse(code, out var bare) || string.IsNullOrWhiteSpace(token)) throw StatusMiss();
            var resolved = await ResolveAsync($"SELECT org_id AS \"OrgId\", request_id AS \"Id\" FROM platform.resolve_request_status({bare}, {RequestTokens.Hash(token.Trim())})", ct)
                           ?? throw StatusMiss();
            return await InScopeAsync(resolved.OrgId, async () =>
            {
                var r = await db.Set<WorkRequest>().SingleOrDefaultAsync(x => x.Id == resolved.Id, ct) ?? throw StatusMiss();
                if (r.Status == S.Spam) throw StatusMiss();
                return await work(r);
            }, ct);
        }
        catch (CodedException e) when (e.Code == RequestCodes.NotFound)
        {
            await MissDelayAsync(started, ct);
            throw;
        }
    }

    /// <summary>
    /// F45 reply by code and token: while the request needs information it is the answer (T9: In review, info_provided by the
    /// contact, the asker told); otherwise a requester-visible comment. Rate limited per request and day
    /// (intake.status_reply_per_request_per_day: 429). A closed request takes no reply (409).
    /// </summary>
    public Task<PublicStatusView> ReplyAsync(PublicReplyBody? body, CancellationToken ct = default) => WithStatusAsync(body?.Code, body?.Token, async r =>
    {
        var text = RequestComments.Body(body?.Body);
        if (!S.Open.Contains(r.Status) || r.Status == S.AwaitingConfirmation)
        {
            throw new CodedException(409, RequestCodes.RequestNotOpen, "This report is closed, so it takes no more replies.");
        }

        var dayAgo = clock.UtcNow.AddDays(-1);
        var replies = await db.Set<Comment>().CountAsync(c => c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == r.Id && c.AuthorKind == CommentValues.AuthorContact
                                                             && c.OccurredAt > dayAgo, ct);
        if (replies >= await IntakeAsync("intake.status_reply_per_request_per_day", ct))
        {
            throw new CodedException(429, RequestCodes.RateLimited, "You have sent the most replies for today. Try again tomorrow.");
        }

        var comment = await comments.AddAsync(r, text, CommentValues.RequesterVisible, CommentValues.KindRequesterReply, r.ContactId, ct);
        if (r.Status == S.NeedsInformation) await comments.ProvidedAsync(r, ContactKind, null, comment.Id, ct);
        return await PublicViewAsync(r, ct);
    }, ct);

    /// <summary>F45 / T19 withdraw by code and token: not after conversion (or any closed state: 409 request_not_open).</summary>
    public Task<PublicStatusView> WithdrawAsync(StatusBody? body, CancellationToken ct = default) => WithStatusAsync(body?.Code, body?.Token, async r =>
    {
        if (RequestTransitionGuards.Refusal(RequestTransitions.Withdraw, r.Status, r.SafetyFlag) is { } refusal)
        {
            throw new CodedException(409, refusal, "This report can no longer be withdrawn.");
        }

        var from = r.Status;
        var now = clock.UtcNow;
        r.Status = S.Withdrawn;
        db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.Withdraw, ContactKind, null, null, now));
        await db.SaveChangesAsync(ct);
        var notified = await notices.SafetyWithdrawnAsync(r, ct); // Run 7 CO-R7-15 CSE-24: an unacknowledged safety concern tells its reviewers
        await audit.WriteAsync(new AuditEntry(RequestEvents.Withdrawn, RequestEntityTypes.Request, r.Id, new { status = from },
            new
            {
                request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = ContactKind,
                safety_flag = r.SafetyFlag, safety_acknowledged = r.SafetyAckAt is not null, reviewers_notified = notified,
            }, SiteId: r.SiteId), ct);
        return await PublicViewAsync(r, ct);
    }, ct);

    /// <summary>
    /// F40 / F45 "send me the link again" by the reference code AND the contact's email (R3b carry-in "RS tenant isolation").
    /// Always the same answer (the caller learns nothing). platform.resolve_request_resend (SECURITY DEFINER, M036) answers
    /// (org_id, request_id) only when the code and the verified contact email (trimmed, lower-cased) belong to the same non-spam
    /// request; codes are unique per organization only, so the same pair in two organizations answers a row for each, and each
    /// gets its own resend. When fewer than intake.notices_per_request_per_day re-sends were queued in the last day, the current
    /// status token is revoked and a resend email is queued (a new token is issued when it is sent); audited
    /// requests.request.status_link_resent by the contact. The org-by-org loop of R3a is gone.
    /// </summary>
    public async Task ResendAsync(ResendBody? body, string publicBase, CancellationToken ct = default)
    {
        var started = Stopwatch.StartNew();
        var email = body?.Email?.Trim();
        if (RequestReferenceCodes.TryParse(body?.Code, out var bare) && email is { Length: > 0 and <= ResendEmailMax })
        {
            List<ResolvedRow> hits;
            using (db.UnscopedRegistryRead())
            {
                hits = await db.Database.SqlQuery<ResolvedRow>(
                    $"SELECT org_id AS \"OrgId\", request_id AS \"Id\" FROM platform.resolve_request_resend({bare}, {email})").ToListAsync(ct);
            }

            foreach (var hit in hits)
            {
                await InScopeAsync(hit.OrgId, async () =>
                {
                    var r = await db.Set<WorkRequest>().SingleOrDefaultAsync(x => x.Id == hit.Id, ct);
                    if (r is null || r.Status == S.Spam || r.ContactId is not { } cid) return true;
                    var c = await db.Set<RequestContact>().SingleOrDefaultAsync(x => x.Id == cid, ct);
                    if (c?.EmailVerifiedAt is null) return true;
                    var dayAgo = clock.UtcNow.AddDays(-1);
                    var recent = await db.Set<ContactMailOutbox>().CountAsync(m => m.RequestId == r.Id && m.Kind == ContactMailKinds.Resend && m.CreatedAt > dayAgo, ct);
                    if (recent >= await IntakeAsync("intake.notices_per_request_per_day", ct)) return true;
                    c.StatusTokenHash = RequestTokens.Hash(RequestTokens.New(RequestTokens.StatusTokenBytes)); // the old link stops working now
                    await db.SaveChangesAsync(ct);
                    await notices.QueueContactAsync(r, ContactMailKinds.Resend, new Dictionary<string, object?> { ["base"] = publicBase.TrimEnd('/') }, ct);
                    await audit.WriteAsync(new AuditEntry(RequestEvents.StatusLinkResent, RequestEntityTypes.Request, r.Id, null,
                        new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, actor_kind = ContactKind }, SiteId: r.SiteId), ct);
                    return true;
                }, ct);
            }
        }

        await MissDelayAsync(started, ct);
    }

    // ------------------------------------------------------------------------------------------------ T20 expire_unconfirmed (job)

    /// <summary>
    /// T20 (fn-wrq-expiry): requests still awaiting confirmation after intake.unconfirmed_expiry_days become Withdrawn, audited
    /// requests.request.expired with the system as actor. A safety-flagged request is never here (it is New at once).
    /// Runs inside the organization's unit of work as the system job; idempotent.
    /// </summary>
    public async Task<int> ExpireUnconfirmedAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var cutoff = now.AddDays(-await IntakeAsync("intake.unconfirmed_expiry_days", ct));
        var due = await db.Set<WorkRequest>().Where(r => r.Status == S.AwaitingConfirmation && !r.SafetyFlag && r.SubmittedAt <= cutoff).ToListAsync(ct);
        foreach (var r in due)
        {
            r.Status = S.Withdrawn;
            db.Add(RequestRules.History(r.Id, S.AwaitingConfirmation, r.Status, RequestTransitions.ExpireUnconfirmed, "system", null, null, now));
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RequestEvents.Expired, RequestEntityTypes.Request, r.Id, new { status = S.AwaitingConfirmation },
                new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = S.AwaitingConfirmation, status_to = r.Status, actor_kind = "system" }, SiteId: r.SiteId), ct);
        }

        return due.Count;
    }
}
