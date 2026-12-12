using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 12 R1, M113 to M117 (Pack A Safety foundation, S5b, S5c, S5f, F504): the pack record links and repeating entries. The new columns of
    // existing entities (pack_record lock, record_type layouts, record_signature.document_revision_id, document_revision waiver, document kind,
    // document_link type and location, review_task.assignee_user_id, role.template_code, pack umbrella, flag family, content hash) are mapped
    // by the round that writes them (the platform entities also need the PlatformDbContext mapping). No regulatory number is a literal here.

    /// <summary>app.pack_record_link (M113, S5b): a pack record names another record by kind and id; ended once with a reason; never deleted.</summary>
    public partial class PackRecordLink : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PackRecordId { get; set; }

        /// <summary>work_order, asset, permit, document, document_revision, pack_record, inspection, incident or review_task (<see cref="Run12SafetyValues.LinkKinds"/>).</summary>
        public string LinkKind { get; set; } = default!;

        public Guid TargetId { get; set; }
        public int? TargetRevisionNo { get; set; }
        public string? Role { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public Guid? EndedBy { get; set; }
        public string? EndedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.pack_record_entry (M113, S5c, F504): a repeating row of a pack record; fields immutable, only the status moves; a person only.</summary>
    public partial class PackRecordEntry : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PackRecordId { get; set; }
        public string EntryKind { get; set; } = default!;
        public int Seq { get; set; }

        /// <summary>JSON object text of the entry's field values (each a JSON string, D3).</summary>
        public string Fields { get; set; } = "{}";

        public string Status { get; set; } = default!;

        /// <summary>Another entry of the same pack record (composite FK), or null.</summary>
        public Guid? RefEntryId { get; set; }

        /// <summary>The layout's post_lock flag of the entry kind, copied at insert (the parent-lock trigger reads it).</summary>
        public bool PostLock { get; set; }

        public Guid ActorUserId { get; set; }
        public string ActorKind { get; set; } = Run9RecordValues.HumanActor;
        public DateTimeOffset OccurredAt { get; set; }

        /// <summary>The database clock of the insert (the trigger sets it when null).</summary>
        public DateTimeOffset? RecordedAt { get; set; }

        public DateTimeOffset? StatusChangedAt { get; set; }
        public Guid? StatusChangedBy { get; set; }

        /// <summary>The person-given time of the status event (for example a device removed earlier than recorded), or null.</summary>
        public DateTimeOffset? StatusOccurredAt { get; set; }

        public string? StatusReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Run 12 R1b (M114, S5d): the layout a pack record was made under (stamped at create, write-once); null for a record made before layouts.</summary>
    public partial class PackRecord
    {
        public int? LayoutVersion { get; set; }

        /// <summary>Run 12 R1c (M114, S5f, F501): the database clock of the locking by the final signature (write-once), or null.</summary>
        public DateTimeOffset? LockedAt { get; set; }

        /// <summary>Run 12 R1c (M114): the signature that locked the record (a signature of this record), or null.</summary>
        public Guid? LockedBySignatureId { get; set; }
    }

    /// <summary>Run 12 R1c (M115, S6, F515): the approval signature of a document revision of a regulated kind (subject_kind document_revision).</summary>
    public partial class RecordSignature
    {
        public Guid? DocumentRevisionId { get; set; }
    }

    /// <summary>Run 12 R1c (M115, F517): the manifest document kind of a document (for example energy_control_procedure), write-once; null for every other document.</summary>
    public partial class Document
    {
        public string? DocumentKindCode { get; set; }
    }

    /// <summary>Run 12 R1c (M117, S22): the role template a role was instantiated from (write-once); null for every other role.</summary>
    public partial class Role
    {
        public string? TemplateCode { get; set; }
    }

    /// <summary>Run 12 R1b (M114, S1): the versioned layouts of a record type (JSON array text, append-only; the loader writes it as ww_owner).</summary>
    public partial class RecordType
    {
        public string? Layouts { get; set; }

        public int? CurrentLayoutVersion { get; set; }
    }

    /// <summary>Values and constraint names of M113 to M117 the services read (map a WW001 by its constraint name to the service code).</summary>
    public static class Run12SafetyValues
    {
        public const string LinkWorkOrder = "work_order";
        public const string LinkAsset = "asset";
        public const string LinkPermit = "permit";
        public const string LinkDocument = "document";
        public const string LinkDocumentRevision = "document_revision";
        public const string LinkPackRecord = "pack_record";
        public const string LinkInspection = "inspection";
        public const string LinkIncident = "incident";
        public const string LinkReviewTask = "review_task";

        public static readonly string[] LinkKinds = [LinkWorkOrder, LinkAsset, LinkPermit, LinkDocument, LinkDocumentRevision, LinkPackRecord, LinkInspection, LinkIncident, LinkReviewTask, Run13FleetR4Values.LinkQualification,
            Run15R7Values.LinkCalibrationRecord, Run15R7Values.LinkWorkOrderStep]; // Run 13 R4 (M219): qualification; Run 15 R7 (M279): calibration_record, work_order_step

        /// <summary>23505: one open link per record, kind and target (409 link_exists).</summary>
        public const string LinkOpenUnique = "ux_pack_record_link_open";

        /// <summary>23505: one entry per record and seq.</summary>
        public const string EntrySeqUnique = "uq_pack_record_entry_seq";

        /// <summary>WW001: an entry's fields or keys changed (422 entry_immutable).</summary>
        public const string EntryImmutable = "ck_pack_record_entry_immutable";

        /// <summary>WW001: a status change without its person, or a new entry carrying a status change.</summary>
        public const string EntryStatusChange = "ck_pack_record_entry_status_change";

        /// <summary>WW001: an entry insert or status change on a locked or closed record whose kind is not post_lock (409 record_locked).</summary>
        public const string EntryParentClosed = "ck_pack_record_entry_parent_closed";

        /// <summary>WW001: an edit of a locked record's fields, title or asset, or of its lock columns (409 record_locked, F501).</summary>
        public const string PackRecordLocked = "ck_pack_record_locked";

        /// <summary>WW001: a record type layout edited or removed, a duplicate layout_version, or a current layout not in the list.</summary>
        public const string LayoutsAppendOnly = "ck_record_type_layouts_append_only";

        /// <summary>23505: one approval signature per document revision.</summary>
        public const string RevisionSignatureUnique = "ux_record_signature_document_revision";

        public const string SubjectDocumentRevision = "document_revision";
        public const string LockedStatus = "locked";

        /// <summary>The entity types of the R1c link and entry audit events (the child id is the entity id; the record id is in the payload).</summary>
        public const string LinkEntityType = "pack_record_link";

        public const string EntryEntityType = "pack_record_entry";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M113 tables (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun12SafetyR1
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string schema, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, schema);
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<PackRecordLink>(modelBuilder, "app", "pack_record_link", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.PackRecordId, x.LinkKind, x.TargetId }).IsUnique().HasFilter("ended_at IS NULL").HasDatabaseName(Run12SafetyValues.LinkOpenUnique);
                Fk<PackRecordLink, PackRecord>(e, nameof(PackRecordLink.PackRecordId));
                Fk<PackRecordLink, AppUser>(e, nameof(PackRecordLink.EndedBy));
            });
            // Run 12 R1b: app.pack_record.layout_version is mapped by the Run 9 table mapping (every property of PackRecord); the record_type columns here
            modelBuilder.Entity<RecordType>(e =>
            {
                e.Property(x => x.Layouts).HasColumnName("layouts").HasColumnType("jsonb");
                e.Property(x => x.CurrentLayoutVersion).HasColumnName("current_layout_version").HasColumnType("integer");
            });
            // Run 12 R1c: pack_record.locked_at / locked_by_signature_id and record_signature.document_revision_id are mapped by the Run 9 table
            // mappings (every property of the entity, snake_case); the two generated entities need their column here
            modelBuilder.Entity<Document>(e => e.Property(x => x.DocumentKindCode).HasColumnName("document_kind_code").HasColumnType("text"));
            modelBuilder.Entity<Role>(e => e.Property(x => x.TemplateCode).HasColumnName("template_code").HasColumnType("text"));
            Table<PackRecordEntry>(modelBuilder, "app", "pack_record_entry", e =>
            {
                e.Property(x => x.Fields).HasColumnType("jsonb");
                e.Property(x => x.ActorKind).HasDefaultValue(Run9RecordValues.HumanActor);
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("clock_timestamp()");
                e.HasIndex(x => new { x.OrgId, x.PackRecordId, x.Seq }).IsUnique().HasDatabaseName(Run12SafetyValues.EntrySeqUnique);
                Fk<PackRecordEntry, PackRecord>(e, nameof(PackRecordEntry.PackRecordId));
                Fk<PackRecordEntry, AppUser>(e, nameof(PackRecordEntry.ActorUserId));
                Fk<PackRecordEntry, AppUser>(e, nameof(PackRecordEntry.StatusChangedBy));
            });
        }
    }
}
