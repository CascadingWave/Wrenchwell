using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.comment (M035, Run 3 R3a fork F39; Functional Spec Comments v1 section 3.1): a comment on a request or a work order.
    /// <see cref="Visibility"/> internal (default) or requester, one-way (tg_comment_visibility_one_way, WW001);
    /// <see cref="Kind"/> info_request and requester_reply are always requester (ck_comment_requester_kind). A
    /// contact author only replies (ck_comment_author). The body changes only as an edit (edit_count + 1) and never
    /// when hidden (tg_comment_body_guard, WW001). The subject must exist in the organization (23503) and a requester-visible
    /// comment needs a subject with a requester (23514; tg_comment_subject_check). Retention follows the request (record type
    /// comment follows work_request on subject_id): DELETE only inside a retention purge (WW002 otherwise).
    /// </summary>
    public partial class Comment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7; the client may generate it (the id is the idempotency key of a post).</summary>
        public Guid Id { get; set; }

        /// <summary>request or work_order (<see cref="CommentValues"/>).</summary>
        public string SubjectType { get; set; } = default!;

        public Guid SubjectId { get; set; }

        /// <summary>Snapshot of the subject's site (scope).</summary>
        public Guid SiteId { get; set; }

        /// <summary>user or contact (the anonymous requester).</summary>
        public string AuthorKind { get; set; } = default!;

        public Guid? AuthorUserId { get; set; }

        /// <summary>The request contact, for a reply through the public status page.</summary>
        public Guid? AuthorContactId { get; set; }

        /// <summary>Plain text, 1 to 4000 characters.</summary>
        public string Body { get; set; } = default!;

        /// <summary>internal (default) or requester.</summary>
        public string Visibility { get; set; } = CommentValues.Internal;

        public DateTimeOffset? VisibilityChangedAt { get; set; }
        public DateTimeOffset? FirstShownToRequesterAt { get; set; }

        /// <summary>comment, info_request or requester_reply.</summary>
        public string Kind { get; set; } = CommentValues.KindComment;

        /// <summary>posted or hidden.</summary>
        public string Status { get; set; } = CommentValues.Posted;

        public DateTimeOffset? HiddenAt { get; set; }
        public Guid? HiddenBy { get; set; }
        public string? HideReason { get; set; }
        public DateTimeOffset? EditedAt { get; set; }
        public int EditCount { get; set; }
        public bool AfterSeal { get; set; }

        /// <summary>The request comment this one was copied from at conversion (visibility unchanged).</summary>
        public Guid? OriginCommentId { get; set; }

        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>The CHECK values of app.comment (M035).</summary>
    public static class CommentValues
    {
        public const string SubjectRequest = "request";
        public const string SubjectWorkOrder = "work_order";
        public const string AuthorUser = "user";
        public const string AuthorContact = "contact";
        public const string Internal = "internal";
        public const string RequesterVisible = "requester";
        public const string KindComment = "comment";
        public const string KindInfoRequest = "info_request";
        public const string KindRequesterReply = "requester_reply";
        public const string Posted = "posted";
        public const string Hidden = "hidden";
    }

    /// <summary>
    /// app.contact_mail_outbox (M035, fork F40): one email to a request's anonymous contact, enqueued in the request's
    /// transaction and sent by the Worker with retry and backoff (rule set requests.triage). No address and no message text:
    /// the address is read from request_contact at send time; <see cref="Payload"/> holds ids and codes only
    /// (ck_contact_mail_outbox_payload refuses description, submitted_description, email, contact_email, address, recipient,
    /// internal_text and internal_note as top-level keys). Retention follows the request: DELETE only inside a retention purge.
    /// </summary>
    public partial class ContactMailOutbox : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequestId { get; set; }

        /// <summary>The request's own contact (fk on (org_id, contact_id, request_id)).</summary>
        public Guid ContactId { get; set; }

        /// <summary>confirm, status_link, notice, info_requested, resend or digest.</summary>
        public string Kind { get; set; } = default!;

        /// <summary>jsonb object of ids and codes (never the description, internal text or the address).</summary>
        public string Payload { get; set; } = "{}";

        /// <summary>Set only for kind digest: one digest row per request and day.</summary>
        public DateOnly? DigestDate { get; set; }

        public int Attempts { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }
        public DateTimeOffset? SentAt { get; set; }
        public DateTimeOffset? FailedAt { get; set; }

        /// <summary>Lower-case code (for example smtp.timeout); never a message text or an address.</summary>
        public string? LastErrorClass { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>The kind values of app.contact_mail_outbox (M035).</summary>
    public static class ContactMailKinds
    {
        public const string Confirm = "confirm";
        public const string StatusLink = "status_link";
        public const string Notice = "notice";
        public const string InfoRequested = "info_requested";
        public const string Resend = "resend";
        public const string Digest = "digest";
    }

    /// <summary>
    /// app.work_order_attachment (M035, fork F41; Functional Spec Work Orders v1 section 4.2): a stored file linked to a work
    /// order. <see cref="RequestAttachmentId"/> names the request attachment a conversion linked (the same file, not a copy).
    /// One link per order and file. Never deleted (WW002, no DELETE grant); no insert or update while the order is closed
    /// (tg_work_order_child_sealed, WW001).
    /// </summary>
    public partial class WorkOrderAttachment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid FileId { get; set; }

        /// <summary>before, after or none (default).</summary>
        public string Label { get; set; } = "none";

        /// <summary>No foreign key until the checklist step table exists.</summary>
        public Guid? StepId { get; set; }

        /// <summary>An addendum of the same order (M042, fk_work_order_attachment_addendum_id; immutable). A row with this set is the
        /// one attachment insert a Closed order accepts (WOM-23 AC3).</summary>
        public Guid? AddendumId { get; set; }

        public Guid? RequestAttachmentId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>Configuration lists of the requests area (seeded by the Config baseline, Run 3 R3a).</summary>
    public static class RequestLists
    {
        /// <summary>The owning area of the request lists.</summary>
        public const string Area = "requests";

        /// <summary>Kind reason: duplicate, not_maintenance, out_of_scope, already_fixed, other (kept apart from the work order Decline reason list).</summary>
        public const string DeclineReason = "Request decline reason";

        /// <summary>The system-defined reason code that cannot be retired.</summary>
        public const string OtherCode = "other";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M035 tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelTriage
    {
        private static void Common<T>(EntityTypeBuilder<T> e, string table)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            e.ToTable(table, "app");
            e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
            e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Comment>(e =>
            {
                Common(e, "comment");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SubjectType).HasColumnName("subject_type").HasColumnType("text");
                e.Property(x => x.SubjectId).HasColumnName("subject_id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.AuthorKind).HasColumnName("author_kind").HasColumnType("text");
                e.Property(x => x.AuthorUserId).HasColumnName("author_user_id").HasColumnType("uuid");
                e.Property(x => x.AuthorContactId).HasColumnName("author_contact_id").HasColumnType("uuid");
                e.Property(x => x.Body).HasColumnName("body").HasColumnType("text");
                e.Property(x => x.Visibility).HasColumnName("visibility").HasColumnType("text");
                e.Property(x => x.VisibilityChangedAt).HasColumnName("visibility_changed_at").HasColumnType("timestamptz");
                e.Property(x => x.FirstShownToRequesterAt).HasColumnName("first_shown_to_requester_at").HasColumnType("timestamptz");
                e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.HiddenAt).HasColumnName("hidden_at").HasColumnType("timestamptz");
                e.Property(x => x.HiddenBy).HasColumnName("hidden_by").HasColumnType("uuid");
                e.Property(x => x.HideReason).HasColumnName("hide_reason").HasColumnType("text");
                e.Property(x => x.EditedAt).HasColumnName("edited_at").HasColumnType("timestamptz");
                e.Property(x => x.EditCount).HasColumnName("edit_count").HasColumnType("integer");
                e.Property(x => x.AfterSeal).HasColumnName("after_seal").HasColumnType("boolean");
                e.Property(x => x.OriginCommentId).HasColumnName("origin_comment_id").HasColumnType("uuid");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.SubjectType, x.SubjectId, x.OccurredAt }).HasDatabaseName("ix_comment_subject");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.AuthorUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.HiddenBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Comment>().WithMany().HasForeignKey(x => new { x.OrgId, x.OriginCommentId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                // fk_comment_author_contact_id is DEFERRABLE and deliberately not mapped (as fk_work_request_contact_id in M033)
            });

            modelBuilder.Entity<ContactMailOutbox>(e =>
            {
                Common(e, "contact_mail_outbox");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
                e.Property(x => x.ContactId).HasColumnName("contact_id").HasColumnType("uuid");
                e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
                e.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb");
                e.Property(x => x.DigestDate).HasColumnName("digest_date").HasColumnType("date");
                e.Property(x => x.Attempts).HasColumnName("attempts").HasColumnType("integer");
                e.Property(x => x.NextAttemptAt).HasColumnName("next_attempt_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("timestamptz");
                e.Property(x => x.FailedAt).HasColumnName("failed_at").HasColumnType("timestamptz");
                e.Property(x => x.LastErrorClass).HasColumnName("last_error_class").HasColumnType("text");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.RequestId, x.CreatedAt }).HasDatabaseName("ix_contact_mail_outbox_request");
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                // fk_contact_mail_outbox_contact_id (org_id, contact_id, request_id) is DEFERRABLE and deliberately not mapped
            });

            modelBuilder.Entity<WorkOrderAttachment>(e =>
            {
                Common(e, "work_order_attachment");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.FileId).HasColumnName("file_id").HasColumnType("uuid");
                e.Property(x => x.Label).HasColumnName("label").HasColumnType("text");
                e.Property(x => x.StepId).HasColumnName("step_id").HasColumnType("uuid");
                e.Property(x => x.AddendumId).HasColumnName("addendum_id").HasColumnType("uuid");
                e.Property(x => x.RequestAttachmentId).HasColumnName("request_attachment_id").HasColumnType("uuid");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.FileId }).IsUnique().HasDatabaseName("uq_work_order_attachment_file");
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<FileObject>().WithMany().HasForeignKey(x => new { x.OrgId, x.FileId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<RequestAttachment>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestAttachmentId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
