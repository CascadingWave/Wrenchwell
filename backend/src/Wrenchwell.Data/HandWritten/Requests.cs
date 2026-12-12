using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.intake_link (M033, Run 3 R2a; Functional Spec Requests v1 section 5.1): a public reporting link of one site. Only
    /// the SHA-256 of the link token is stored (<see cref="TokenHash"/>, unique across organizations); the plain token exists
    /// only in the create or rotate response. Anonymous callers resolve a hash through platform.resolve_intake_link (F21),
    /// never through this table. Never deleted (WW002); a retired link is terminal (tg_intake_link_retired_freeze, WW001:
    /// only <see cref="GraceUntil"/> and <see cref="GraceReason"/> may change). <see cref="SiteId"/>, <see cref="TokenHash"/>
    /// and <see cref="RotatedFromId"/> are immutable (WW003).
    /// </summary>
    public partial class IntakeLink : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }

        /// <summary>Admin-facing name, 1 to 100 characters.</summary>
        public string Label { get; set; } = default!;

        /// <summary>SHA-256 (32 bytes) of the 192-bit link token.</summary>
        public byte[] TokenHash { get; set; } = default!;

        /// <summary>disabled (default), enabled, expired or retired.</summary>
        public string Status { get; set; } = "disabled";

        public DateTimeOffset? ExpiresAt { get; set; }

        /// <summary>Root of the location subtree offered on the form.</summary>
        public Guid ScopeLocationId { get; set; }

        public bool ShowSiteName { get; set; }

        /// <summary>1 to 500 characters; required before enabling (service rule, spec 5.2).</summary>
        public string? EmergencyNotice { get; set; }

        public bool HoldUnknownContacts { get; set; } = true;

        /// <summary>Per-link override of the requests.intake limit; null = the rule set value.</summary>
        public int? RatePerIpHour { get; set; }

        /// <summary>Per-link override; null = the rule set value.</summary>
        public int? RatePerLinkHour { get; set; }

        /// <summary>Per-link override; null = the rule set value.</summary>
        public int? RatePerContactDay { get; set; }

        /// <summary>Per-link override; null = the rule set value.</summary>
        public int? SafetyBypassPerLinkHour { get; set; }

        /// <summary>Per-link override; null = the rule set value.</summary>
        public int? SafetyBypassPerContactDay { get; set; }

        public bool ProofOfWork { get; set; }

        /// <summary>Admin intent; effective only when a scanner is configured (F26).</summary>
        public bool AttachmentsEnabled { get; set; }

        /// <summary>The link this one replaced at rotation (L4); at most one successor per link.</summary>
        public Guid? RotatedFromId { get; set; }

        /// <summary>Set exactly when <see cref="Status"/> is retired (ck_intake_link_retired).</summary>
        public DateTimeOffset? RetiredAt { get; set; }

        /// <summary>Only on a retired link (ck_intake_link_grace); null by default (R-4).</summary>
        public DateTimeOffset? GraceUntil { get; set; }

        public string? GraceReason { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.intake_reviewer (M033; spec 4.3, 5.2): a designated or fallback reviewer of an intake link. Unique per (link, user,
    /// kind); replaced reviewers are deactivated (<see cref="Active"/> false), never deleted.
    /// </summary>
    public partial class IntakeReviewer : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid LinkId { get; set; }
        public Guid UserId { get; set; }

        /// <summary>designated or fallback.</summary>
        public string Kind { get; set; } = default!;

        public bool Active { get; set; } = true;

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.work_request (M033; spec 4.1, 4.2): a maintenance request. Never deleted (WW002). tg_request_snapshot_freeze
    /// (WW001): <see cref="SubmittedDescription"/>, <see cref="SubmittedAt"/>, <see cref="ReferenceCode"/>, <see cref="Source"/>,
    /// <see cref="ContactId"/> and <see cref="IntakeLinkId"/> never change; a terminal request (converted, declined, duplicate,
    /// withdrawn, spam) changes only by unmerge, restore or reopen, or in its duplicate link columns.
    /// <see cref="ContactId"/> references the request's own contact through a deferred foreign key that EF does not map
    /// (fk_work_request_contact_id, checked at commit), so the request and its contact are added in one SaveChanges.
    /// </summary>
    public partial class WorkRequest : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>8 characters [0-9A-Z], stored without the display hyphen; unique per organization.</summary>
        public string ReferenceCode { get; set; } = default!;

        /// <summary>awaiting_confirmation, held, new, in_review, needs_information, pending_second_review, converted, declined, duplicate, spam or withdrawn.</summary>
        public string Status { get; set; } = default!;

        /// <summary>signed_in, staff_entered, link or qr.</summary>
        public string Source { get; set; } = default!;

        public Guid SiteId { get; set; }
        public Guid LocationId { get; set; }
        public Guid? AssetId { get; set; }

        /// <summary>app.request_category (fk_work_request_category_id, M034); null = no category chosen.</summary>
        public Guid? CategoryId { get; set; }

        /// <summary>
        /// The category form version the request was captured under (M034: fk_work_request_category_version to
        /// request_category_version (category_id, version); ck_work_request_category_version: set exactly when
        /// <see cref="CategoryId"/> is set).
        /// </summary>
        public int? CategoryFormVersion { get; set; }

        /// <summary>jsonb object (ck_work_request_custom_values).</summary>
        public string CustomValues { get; set; } = "{}";

        /// <summary>1 to 2000 characters; staff edits change this column only.</summary>
        public string Description { get; set; } = default!;

        /// <summary>The description as submitted; frozen.</summary>
        public string SubmittedDescription { get; set; } = default!;

        /// <summary>low, normal (default) or urgent.</summary>
        public string SuggestedUrgency { get; set; } = "normal";

        public bool SafetyFlag { get; set; }
        public DateTimeOffset? SafetyAckAt { get; set; }
        public Guid? SafetyAckBy { get; set; }
        public int SafetyEscalatedLevel { get; set; }

        /// <summary>user or contact.</summary>
        public string RequesterKind { get; set; } = default!;

        public Guid? RequesterUserId { get; set; }
        public Guid? ContactId { get; set; }

        /// <summary>Required when <see cref="Source"/> is link or qr (ck_work_request_anonymous_source).</summary>
        public Guid? IntakeLinkId { get; set; }

        public Guid? RoutedTeamId { get; set; }

        /// <summary>M034 (F34): why the request was routed as it was (rule, default queue, retired team fallback, unrouted), 1 to 200 characters.</summary>
        public string? RoutingReason { get; set; }

        /// <summary>unknown_contact; required while held.</summary>
        public string? HeldReason { get; set; }

        public Guid? DuplicateOfRequestId { get; set; }
        public Guid? DuplicateOfWorkOrderId { get; set; }

        /// <summary>Unique per organization (a request converts once).</summary>
        public Guid? ConvertedWorkOrderId { get; set; }

        public Guid? DeclinedReasonId { get; set; }
        public string? DeclinedReasonText { get; set; }
        public Guid? DeclineProposedBy { get; set; }

        /// <summary>SHA-256 of the anonymous form token; unique per organization (anonymous idempotency, F22).</summary>
        public byte[]? SubmissionTokenHash { get; set; }

        /// <summary>SHA-256 for the duplicate guard.</summary>
        public byte[]? ContentHash { get; set; }

        /// <summary>HMAC of the source address (16 to 64 bytes); abuse tracing only, never shown.</summary>
        public byte[]? SourceIpHash { get; set; }

        public string? UserAgentClass { get; set; }

        /// <summary>When the requester submitted (occurred at); frozen.</summary>
        public DateTimeOffset SubmittedAt { get; set; }

        /// <summary>Server clock when recorded.</summary>
        public DateTimeOffset RecordedAt { get; set; }

        public DateTimeOffset? NeedsInfoSince { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_contact (M033; spec 4.3): the anonymous requester of one request (unique per request). Personal data: the
    /// retention of the request applies. Email stored lower-case; tokens stored only as SHA-256 hashes, unique per
    /// organization. Never deleted (WW002).
    /// </summary>
    public partial class RequestContact : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequestId { get; set; }

        /// <summary>1 to 100 characters.</summary>
        public string ContactName { get; set; } = default!;

        /// <summary>Lower-case (ck_request_contact_email), 3 to 254 characters.</summary>
        public string ContactEmail { get; set; } = default!;

        public string? ContactPhone { get; set; }

        /// <summary>Set when the confirmation link was used (T4).</summary>
        public DateTimeOffset? EmailVerifiedAt { get; set; }

        public byte[]? ConfirmTokenHash { get; set; }

        /// <summary>Set together with <see cref="ConfirmTokenHash"/> (ck_request_contact_confirm_token).</summary>
        public DateTimeOffset? ConfirmTokenExpiresAt { get; set; }

        public byte[]? StatusTokenHash { get; set; }
        public DateTimeOffset? StatusTokenExpiresAt { get; set; }
        public int NoticeCountToday { get; set; }

        /// <summary>The day <see cref="NoticeCountToday"/> counts.</summary>
        public DateOnly? NoticeCountOn { get; set; }

        public DateTimeOffset? UnsubscribedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_attachment (M033; spec 4.3): a stored file linked to a request. The scan verdict is file_object.scan_status
    /// (Files owns it; 'pending_scan' added by M033). <see cref="LinkedWorkOrderId"/> marks the second link row a conversion
    /// adds to the same stored file. Never deleted (WW002).
    /// </summary>
    public partial class RequestAttachment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequestId { get; set; }
        public Guid FileId { get; set; }

        /// <summary>The content type found by sniffing the bytes (never the extension).</summary>
        public string SniffedType { get; set; } = default!;

        public long SizeBytes { get; set; }

        /// <summary>1-based; unique per request among the request's own rows.</summary>
        public int Ordinal { get; set; }

        /// <summary>contact or user.</summary>
        public string AddedByKind { get; set; } = default!;

        /// <summary>Required when <see cref="AddedByKind"/> is user.</summary>
        public Guid? AddedByUserId { get; set; }

        public bool ExifStripped { get; set; }
        public Guid? LinkedWorkOrderId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_status_history (M033; spec 4.3): one row per transition. Append-only: ww_app holds SELECT and INSERT only
    /// and tg_reject_update stops an update by any role (WW001).
    /// </summary>
    public partial class RequestStatusHistory : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequestId { get; set; }

        /// <summary>Null for the submit transitions.</summary>
        public string? FromStatus { get; set; }

        public string ToStatus { get; set; } = default!;

        /// <summary>The spec 4.4 transition code (submit_public, submit_signed_in, submit_staff, confirm, ... reopen).</summary>
        public string Transition { get; set; } = default!;

        /// <summary>user, contact or system.</summary>
        public string ActorKind { get; set; } = default!;

        /// <summary>Required when <see cref="ActorKind"/> is user.</summary>
        public Guid? ActorUserId { get; set; }

        public string? Reason { get; set; }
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
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M033 request tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelRequests
    {
        /// <summary>The F21 resolver: SELECT org_id, link_id FROM platform.resolve_intake_link(@hash) (EXECUTE granted to ww_app only).</summary>
        public const string ResolveIntakeLinkFunction = "platform.resolve_intake_link";

        /// <summary>F32: SELECT org_id, request_id FROM platform.resolve_request_confirm_token(@hash) (unexpired confirmation token; a used one still resolves).</summary>
        public const string ResolveRequestConfirmTokenFunction = "platform.resolve_request_confirm_token";

        /// <summary>F32: SELECT org_id, request_id FROM platform.resolve_request_status(@code, @hash) (reference code AND status token of the same request, unexpired).</summary>
        public const string ResolveRequestStatusFunction = "platform.resolve_request_status";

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
            modelBuilder.Entity<IntakeLink>(e =>
            {
                Common(e, "intake_link");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.Label).HasColumnName("label").HasColumnType("text");
                e.Property(x => x.TokenHash).HasColumnName("token_hash").HasColumnType("bytea");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
                e.Property(x => x.ScopeLocationId).HasColumnName("scope_location_id").HasColumnType("uuid");
                e.Property(x => x.ShowSiteName).HasColumnName("show_site_name").HasColumnType("boolean");
                e.Property(x => x.EmergencyNotice).HasColumnName("emergency_notice").HasColumnType("text");
                e.Property(x => x.HoldUnknownContacts).HasColumnName("hold_unknown_contacts").HasColumnType("boolean");
                e.Property(x => x.RatePerIpHour).HasColumnName("rate_per_ip_hour").HasColumnType("integer");
                e.Property(x => x.RatePerLinkHour).HasColumnName("rate_per_link_hour").HasColumnType("integer");
                e.Property(x => x.RatePerContactDay).HasColumnName("rate_per_contact_day").HasColumnType("integer");
                e.Property(x => x.SafetyBypassPerLinkHour).HasColumnName("safety_bypass_per_link_hour").HasColumnType("integer");
                e.Property(x => x.SafetyBypassPerContactDay).HasColumnName("safety_bypass_per_contact_day").HasColumnType("integer");
                e.Property(x => x.ProofOfWork).HasColumnName("proof_of_work").HasColumnType("boolean");
                e.Property(x => x.AttachmentsEnabled).HasColumnName("attachments_enabled").HasColumnType("boolean");
                e.Property(x => x.RotatedFromId).HasColumnName("rotated_from_id").HasColumnType("uuid");
                e.Property(x => x.RetiredAt).HasColumnName("retired_at").HasColumnType("timestamptz");
                e.Property(x => x.GraceUntil).HasColumnName("grace_until").HasColumnType("timestamptz");
                e.Property(x => x.GraceReason).HasColumnName("grace_reason").HasColumnType("text");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("uq_intake_link_token_hash");
                e.HasIndex(x => new { x.OrgId, x.SiteId, x.Status }).HasDatabaseName("ix_intake_link_site_status");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<LocationNode>().WithMany().HasForeignKey(x => new { x.OrgId, x.ScopeLocationId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<IntakeLink>().WithMany().HasForeignKey(x => new { x.OrgId, x.RotatedFromId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<IntakeReviewer>(e =>
            {
                Common(e, "intake_reviewer");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.LinkId).HasColumnName("link_id").HasColumnType("uuid");
                e.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
                e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
                e.Property(x => x.Active).HasColumnName("active").HasColumnType("boolean");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.LinkId, x.UserId, x.Kind }).IsUnique().HasDatabaseName("uq_intake_reviewer");
                e.HasOne<IntakeLink>().WithMany().HasForeignKey(x => new { x.OrgId, x.LinkId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkRequest>(e =>
            {
                Common(e, "work_request");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.ReferenceCode).HasColumnName("reference_code").HasColumnType("text");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.Source).HasColumnName("source").HasColumnType("text");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.LocationId).HasColumnName("location_id").HasColumnType("uuid");
                e.Property(x => x.AssetId).HasColumnName("asset_id").HasColumnType("uuid");
                e.Property(x => x.CategoryId).HasColumnName("category_id").HasColumnType("uuid");
                e.Property(x => x.CategoryFormVersion).HasColumnName("category_form_version").HasColumnType("integer");
                e.Property(x => x.CustomValues).HasColumnName("custom_values").HasColumnType("jsonb");
                e.Property(x => x.Description).HasColumnName("description").HasColumnType("text");
                e.Property(x => x.SubmittedDescription).HasColumnName("submitted_description").HasColumnType("text");
                e.Property(x => x.SuggestedUrgency).HasColumnName("suggested_urgency").HasColumnType("text");
                e.Property(x => x.SafetyFlag).HasColumnName("safety_flag").HasColumnType("boolean");
                e.Property(x => x.SafetyAckAt).HasColumnName("safety_ack_at").HasColumnType("timestamptz");
                e.Property(x => x.SafetyAckBy).HasColumnName("safety_ack_by").HasColumnType("uuid");
                e.Property(x => x.SafetyEscalatedLevel).HasColumnName("safety_escalated_level").HasColumnType("integer");
                e.Property(x => x.RequesterKind).HasColumnName("requester_kind").HasColumnType("text");
                e.Property(x => x.RequesterUserId).HasColumnName("requester_user_id").HasColumnType("uuid");
                e.Property(x => x.ContactId).HasColumnName("contact_id").HasColumnType("uuid");
                e.Property(x => x.IntakeLinkId).HasColumnName("intake_link_id").HasColumnType("uuid");
                e.Property(x => x.RoutedTeamId).HasColumnName("routed_team_id").HasColumnType("uuid");
                e.Property(x => x.RoutingReason).HasColumnName("routing_reason").HasColumnType("text");
                e.Property(x => x.HeldReason).HasColumnName("held_reason").HasColumnType("text");
                e.Property(x => x.DuplicateOfRequestId).HasColumnName("duplicate_of_request_id").HasColumnType("uuid");
                e.Property(x => x.DuplicateOfWorkOrderId).HasColumnName("duplicate_of_work_order_id").HasColumnType("uuid");
                e.Property(x => x.ConvertedWorkOrderId).HasColumnName("converted_work_order_id").HasColumnType("uuid");
                e.Property(x => x.DeclinedReasonId).HasColumnName("declined_reason_id").HasColumnType("uuid");
                e.Property(x => x.DeclinedReasonText).HasColumnName("declined_reason_text").HasColumnType("text");
                e.Property(x => x.DeclineProposedBy).HasColumnName("decline_proposed_by").HasColumnType("uuid");
                e.Property(x => x.SubmissionTokenHash).HasColumnName("submission_token_hash").HasColumnType("bytea");
                e.Property(x => x.ContentHash).HasColumnName("content_hash").HasColumnType("bytea");
                e.Property(x => x.SourceIpHash).HasColumnName("source_ip_hash").HasColumnType("bytea");
                e.Property(x => x.UserAgentClass).HasColumnName("user_agent_class").HasColumnType("text");
                e.Property(x => x.SubmittedAt).HasColumnName("submitted_at").HasColumnType("timestamptz");
                e.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.NeedsInfoSince).HasColumnName("needs_info_since").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.ReferenceCode }).IsUnique().HasDatabaseName("uq_work_request_reference_code");
                e.HasIndex(x => new { x.OrgId, x.SiteId, x.Status }).HasDatabaseName("ix_work_request_site_status");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<LocationNode>().WithMany().HasForeignKey(x => new { x.OrgId, x.LocationId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Asset>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssetId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.SafetyAckBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequesterUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeclineProposedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<IntakeLink>().WithMany().HasForeignKey(x => new { x.OrgId, x.IntakeLinkId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.RoutedTeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.DuplicateOfRequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.DuplicateOfWorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.ConvertedWorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeclinedReasonId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                // fk_work_request_contact_id (org_id, contact_id, id) -> request_contact (org_id, id, request_id) is DEFERRABLE and
                // deliberately not mapped: EF orders the request before its contact (RequestContact.RequestId below), the
                // database checks the pair at commit.
            });

            modelBuilder.Entity<RequestContact>(e =>
            {
                Common(e, "request_contact");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
                e.Property(x => x.ContactName).HasColumnName("contact_name").HasColumnType("text");
                e.Property(x => x.ContactEmail).HasColumnName("contact_email").HasColumnType("text");
                e.Property(x => x.ContactPhone).HasColumnName("contact_phone").HasColumnType("text");
                e.Property(x => x.EmailVerifiedAt).HasColumnName("email_verified_at").HasColumnType("timestamptz");
                e.Property(x => x.ConfirmTokenHash).HasColumnName("confirm_token_hash").HasColumnType("bytea");
                e.Property(x => x.ConfirmTokenExpiresAt).HasColumnName("confirm_token_expires_at").HasColumnType("timestamptz");
                e.Property(x => x.StatusTokenHash).HasColumnName("status_token_hash").HasColumnType("bytea");
                e.Property(x => x.StatusTokenExpiresAt).HasColumnName("status_token_expires_at").HasColumnType("timestamptz");
                e.Property(x => x.NoticeCountToday).HasColumnName("notice_count_today").HasColumnType("integer");
                e.Property(x => x.NoticeCountOn).HasColumnName("notice_count_on").HasColumnType("date");
                e.Property(x => x.UnsubscribedAt).HasColumnName("unsubscribed_at").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.RequestId }).IsUnique().HasDatabaseName("uq_request_contact_request");
                e.HasIndex(x => new { x.OrgId, x.ContactEmail }).HasDatabaseName("ix_request_contact_email");
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<RequestAttachment>(e =>
            {
                Common(e, "request_attachment");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
                e.Property(x => x.FileId).HasColumnName("file_id").HasColumnType("uuid");
                e.Property(x => x.SniffedType).HasColumnName("sniffed_type").HasColumnType("text");
                e.Property(x => x.SizeBytes).HasColumnName("size_bytes").HasColumnType("bigint");
                e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("integer");
                e.Property(x => x.AddedByKind).HasColumnName("added_by_kind").HasColumnType("text");
                e.Property(x => x.AddedByUserId).HasColumnName("added_by_user_id").HasColumnType("uuid");
                e.Property(x => x.ExifStripped).HasColumnName("exif_stripped").HasColumnType("boolean");
                e.Property(x => x.LinkedWorkOrderId).HasColumnName("linked_work_order_id").HasColumnType("uuid");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<FileObject>().WithMany().HasForeignKey(x => new { x.OrgId, x.FileId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.AddedByUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.LinkedWorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<RequestStatusHistory>(e =>
            {
                Common(e, "request_status_history");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
                e.Property(x => x.FromStatus).HasColumnName("from_status").HasColumnType("text");
                e.Property(x => x.ToStatus).HasColumnName("to_status").HasColumnType("text");
                e.Property(x => x.Transition).HasColumnName("transition").HasColumnType("text");
                e.Property(x => x.ActorKind).HasColumnName("actor_kind").HasColumnType("text");
                e.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid");
                e.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.RequestId, x.RecordedAt }).IsDescending(false, false, true).HasDatabaseName("ix_request_status_history_request");
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ActorUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            // M033: the work order's request and requester contact now have their foreign keys (fk_work_order_request_id,
            // fk_work_order_requester_contact_id), so EF orders a new request before an order that points at it
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.HasOne<WorkRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<RequestContact>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequesterContactId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
