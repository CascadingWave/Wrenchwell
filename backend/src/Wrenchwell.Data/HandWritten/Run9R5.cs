using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R5, M099 (PEN-34 to PEN-38, PEN-31-AC8/AC9; D15 to D17; forks K532 to K537, K545): permit template versions, permits without a
    // work order and their links, permit slot signatures, document approval, links, pins and the controlled register, holds and their
    // acknowledgments, the mothballed review interval.

    /// <summary>app.permit_template_version (M099, D15): a version of a permit template; a published version is frozen (tg_a_permit_template_version_frozen).</summary>
    public partial class PermitTemplateVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PermitTemplateId { get; set; }
        public int VersionNo { get; set; }
        public string State { get; set; } = R5Values.VersionDraft;

        /// <summary>JSON array text of {key, label, type, required, choices?}.</summary>
        public string FieldsSchema { get; set; } = "[]";

        /// <summary>JSON array text of {slotNo, meaning, signerRole, required}.</summary>
        public string SignerSlots { get; set; } = "[]";

        public int MaxDurationMinutes { get; set; }
        public int? MinWaitMinutes { get; set; }
        public string? EarlyClose { get; set; }
        public bool CancelRequiresSignature { get; set; }
        public int[] ReminderLeadMinutes { get; set; } = [];
        public int? RetentionMonths { get; set; }
        public bool? HardStop { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public Guid? PublishedBy { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>D15, K532 (M099): the version, field values and subject of a permit; a permit without a work order names its subject and site.</summary>
    public partial class WorkOrderPermit
    {
        public Guid? PermitTemplateVersionId { get; set; }

        /// <summary>JSON object text of the version's field values, or null.</summary>
        public string? FieldValues { get; set; }

        public string? SubjectKind { get; set; }
        public Guid? SubjectId { get; set; }
        public Guid? SiteId { get; set; }
    }

    /// <summary>app.permit_link (M099, D15): a permit counted for a work order or another permit while the link is open; ended, never deleted.</summary>
    public partial class PermitLink : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PermitId { get; set; }
        public string TargetKind { get; set; } = default!;
        public Guid? TargetWorkOrderId { get; set; }
        public Guid? TargetPermitId { get; set; }
        public string LinkKind { get; set; } = "covers";
        public DateTimeOffset? EndedAt { get; set; }
        public Guid? EndedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M099: a permit slot signature (subject_kind work_order_permit).</summary>
    public partial class RecordSignature
    {
        public Guid? WorkOrderPermitId { get; set; }
    }

    /// <summary>D16 (M099): whether a revision of the document needs a second person's approval.</summary>
    public partial class Document
    {
        public bool ApprovalRequired { get; set; }
    }

    /// <summary>D16 (M099, PEN-35): the state and approver of a revision; frozen by tg_document_revision_frozen once approved.</summary>
    public partial class DocumentRevision
    {
        public string State { get; set; } = R5Values.RevisionApproved;
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
    }

    /// <summary>app.document_link (M099, D16, PEN-35-AC4): a document shown on another asset, location or asset class; ended, never deleted.</summary>
    public partial class DocumentLink : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DocumentId { get; set; }
        public string TargetKind { get; set; } = default!;
        public Guid TargetId { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public Guid? EndedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.document_pin (M099, D16, PEN-35-AC1): a work order's pinned revision of a document; released with a reason, never deleted.</summary>
    public partial class DocumentPin : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid DocumentId { get; set; }
        public Guid DocumentRevisionId { get; set; }
        public int RevisionNo { get; set; }
        public DateTimeOffset? ReleasedAt { get; set; }
        public Guid? ReleasedBy { get; set; }
        public string? ReleasedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.controlled_document (M099, D16, PEN-36): a register row of a non-asset document with its owner and review date.</summary>
    public partial class ControlledDocument : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DocumentId { get; set; }
        public Guid DocumentTypeValueId { get; set; }
        public Guid? SiteId { get; set; }
        public Guid OwnerUserId { get; set; }
        public int ReviewIntervalMonths { get; set; }
        public DateOnly ReviewDueOn { get; set; }
        public DateOnly? LastReviewedOn { get; set; }
        public Guid? LastReviewedBy { get; set; }
        public string Status { get; set; } = R5Values.RegisterActive;
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.hold (M099, D17, PEN-37): a light hold on an asset or a location; never an asset status change; frozen once cleared.</summary>
    public partial class Hold : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string TargetKind { get; set; } = default!;
        public Guid TargetId { get; set; }
        public Guid SiteId { get; set; }
        public Guid ReasonValueId { get; set; }
        public string ReasonCode { get; set; } = default!;
        public string? ReasonNote { get; set; }
        public string Source { get; set; } = R5Values.SourceManual;
        public Guid? SourceRefId { get; set; }
        public string? PackCode { get; set; }
        public DateOnly? ExpectedEndOn { get; set; }
        public bool CountsAsDowntime { get; set; }
        public string State { get; set; } = R5Values.HoldActive;
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? RestoredAt { get; set; }
        public Guid? RestoredBy { get; set; }
        public DateTimeOffset? ClearedAt { get; set; }
        public Guid? ClearedBy { get; set; }
        public Guid? ClearCertificationId { get; set; }
        public string? OverrideReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.hold_acknowledgment (M099, PEN-31-AC9): a person acknowledged the review of a hold; one per person and hold; append-only.</summary>
    public partial class HoldAcknowledgment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid HoldId { get; set; }
        public Guid UserId { get; set; }
        public DateTimeOffset AcknowledgedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>PEN-38 (M099): the review interval of a move to mothballed.</summary>
    public partial class AssetStatusEvent
    {
        public int? MothballIntervalDays { get; set; }
    }

    /// <summary>The R5 database vocabularies (M099 CHECKs and constraint names).</summary>
    public static class R5Values
    {
        public const string VersionDraft = "draft";
        public const string VersionPublished = "published";
        public const string VersionRetired = "retired";
        public const string VersionNoUnique = "uq_permit_template_version_no";
        public const string PermitPending = "pending";
        public const string SubjectAsset = "asset";
        public const string SubjectLocation = "location_node";
        public const string LinkWorkOrder = "work_order";
        public const string LinkPermit = "permit";
        public const string PermitLinkOpenUnique = "uq_permit_link_open";
        public const string PermitSlotUnique = "ux_record_signature_permit_slot";
        public const string SubjectWorkOrderPermit = "work_order_permit";
        public const string RevisionDraft = "draft";
        public const string RevisionApproved = "approved";
        public const string RevisionSuperseded = "superseded";
        public const string OwnerRegister = "register";
        public const string DocumentLinkOpenUnique = "uq_document_link_open";
        public const string DocumentPinLiveUnique = "uq_document_pin_live";
        public const string RegisterActive = "active";
        public const string RegisterRetired = "retired";
        public const string HoldActive = "active";
        public const string HoldRestored = "restored_awaiting_signoff";
        public const string HoldCleared = "cleared";
        public const string SourceManual = "manual";
        public const string HoldAckUnique = "uq_hold_acknowledgment_person";
        public static readonly string[] HoldSources = [SourceManual, "inspection", "work_order", "request", "defect_report"];
        public static readonly string[] HoldOpenStates = [HoldActive, HoldRestored];
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M099 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9R5
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<PermitTemplateVersion>(modelBuilder, "permit_template_version", e =>
            {
                e.Property(x => x.FieldsSchema).HasColumnType("jsonb");
                e.Property(x => x.SignerSlots).HasColumnType("jsonb");
                e.Property(x => x.ReminderLeadMinutes).HasColumnType("integer[]");
                e.Property(x => x.State).HasDefaultValue(R5Values.VersionDraft);
            });
            modelBuilder.Entity<WorkOrderPermit>(e =>
            {
                e.Property(x => x.PermitTemplateVersionId).HasColumnName("permit_template_version_id").HasColumnType("uuid");
                e.Property(x => x.FieldValues).HasColumnName("field_values").HasColumnType("jsonb");
                e.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasColumnType("text");
                e.Property(x => x.SubjectId).HasColumnName("subject_id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
            });
            Table<PermitLink>(modelBuilder, "permit_link");
            modelBuilder.Entity<RecordSignature>(e => e.Property(x => x.WorkOrderPermitId).HasColumnName("work_order_permit_id").HasColumnType("uuid"));
            modelBuilder.Entity<Document>(e => e.Property(x => x.ApprovalRequired).HasColumnName("approval_required").HasColumnType("boolean"));
            modelBuilder.Entity<DocumentRevision>(e =>
            {
                e.Property(x => x.State).HasColumnName("state").HasColumnType("text");
                e.Property(x => x.ApprovedBy).HasColumnName("approved_by").HasColumnType("uuid");
                e.Property(x => x.ApprovedAt).HasColumnName("approved_at").HasColumnType("timestamptz");
            });
            Table<DocumentLink>(modelBuilder, "document_link");
            Table<DocumentPin>(modelBuilder, "document_pin");
            Table<ControlledDocument>(modelBuilder, "controlled_document", e => e.Property(x => x.Status).HasDefaultValue(R5Values.RegisterActive));
            Table<Hold>(modelBuilder, "hold", e => e.Property(x => x.State).HasDefaultValue(R5Values.HoldActive));
            Table<HoldAcknowledgment>(modelBuilder, "hold_acknowledgment");
            modelBuilder.Entity<AssetStatusEvent>(e => e.Property(x => x.MothballIntervalDays).HasColumnName("mothball_interval_days").HasColumnType("integer"));
        }
    }
}
