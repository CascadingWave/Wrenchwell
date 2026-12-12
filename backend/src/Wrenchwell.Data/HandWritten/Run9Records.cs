using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R2, M089 to M093 (PEN-13 to PEN-18): pack records, their addenda and signatures, the retention floor acknowledgment, the
    // signature level per record type, attributes, pack transaction types, and the new columns of existing entities. No regulatory number
    // is a literal here: periods, floors, levels and attribute definitions are data a pack registers.

    /// <summary>app.pack_record (M089, PEN-13): one record of a registered pack type at a site. Never deleted; a closed regulated record never changes.</summary>
    public partial class PackRecord : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordTypeId { get; set; }
        public Guid SiteId { get; set; }
        public Guid? AssetId { get; set; }
        public Guid? LocationNodeId { get; set; }
        public string Title { get; set; } = default!;
        public string Status { get; set; } = default!;

        /// <summary>JSON object text of field values (each a JSON string, D3).</summary>
        public string Fields { get; set; } = "{}";

        public int RecordVersion { get; set; } = 1;
        public DateTimeOffset? ClosedAt { get; set; }
        public Guid? ClosedBy { get; set; }
        public bool SealedRegulated { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.pack_record_addendum (M089, PEN-13): a dated correction of a pack record; insert-only.</summary>
    public partial class PackRecordAddendum : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PackRecordId { get; set; }
        public int Seq { get; set; }
        public string Kind { get; set; } = default!;
        public string? FieldCode { get; set; }

        /// <summary>JSON text (a JSON string value), or null.</summary>
        public string? OldValue { get; set; }

        /// <summary>JSON text (a JSON string value), or null.</summary>
        public string? NewValue { get; set; }

        public string Reason { get; set; } = default!;
        public Guid? CalcRunId { get; set; }
        public Guid? SignatureId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.record_signature (M089, PEN-13, D9, K520): a signature of a pack record version; fully immutable; a person only.</summary>
    public partial class RecordSignature : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>The signed pack record; null for a certification signature (Run 9 R3, M095 subject_kind certification).</summary>
        public Guid? PackRecordId { get; set; }

        public int RecordVersion { get; set; }
        public Guid SignerUserId { get; set; }
        public string SignerNamePrinted { get; set; } = default!;
        public string Meaning { get; set; } = default!;
        public DateTimeOffset SignedAt { get; set; }
        public string Level { get; set; } = default!;
        public string AuthMethod { get; set; } = default!;
        public byte[] RecordHash { get; set; } = [];
        public string HashAlg { get; set; } = Run9RecordValues.HashAlg;

        /// <summary>JSON object text of the content as signed (R3 verifies it), or null.</summary>
        public string? SignedContent { get; set; }

        public string ActorKind { get; set; } = Run9RecordValues.HumanActor;
        public Guid? SessionId { get; set; }
        public int? SlotNo { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>rules.retention_acknowledgment (M090, PEN-15): an override shorter than a source floor, acknowledged (who, why, when).</summary>
    public partial class RetentionAcknowledgment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        /// <summary>Run 12 R6 (M129, F913): null while a holder's acknowledgment waits for the proposal that joins it.</summary>
        public Guid? ProposalId { get; set; }
        public Guid? PolicyId { get; set; }
        public Guid FloorPolicyId { get; set; }
        public Guid RecordTypeId { get; set; }
        public int FloorValue { get; set; }
        public string FloorUnit { get; set; } = default!;
        public int SetValue { get; set; }
        public string SetUnit { get; set; } = default!;
        public string Reason { get; set; } = default!;
        public Guid AcknowledgedBy { get; set; }
        public DateTimeOffset AcknowledgedAt { get; set; }
        public DateOnly? EffectiveFrom { get; set; }

        /// <summary>pending, applied or withdrawn.</summary>
        public string Status { get; set; } = "pending";

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.record_type_signature_level (M091, PEN-14): the level of a record type from a date; a lowering waits for a second administrator.</summary>
    public partial class RecordTypeSignatureLevel : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordTypeId { get; set; }
        public string Level { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public string? Reason { get; set; }
        public Guid ProposedBy { get; set; }
        public DateTimeOffset ProposedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.attribute_definition (M092, PEN-17): an attribute a pack defines for a subject kind (tenant reference data).</summary>
    public partial class AttributeDefinition : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string? PackCode { get; set; }
        public string Code { get; set; } = default!;
        public string SubjectKind { get; set; } = default!;
        public string Label { get; set; } = default!;
        public string ValueType { get; set; } = default!;
        public short? Scale { get; set; }

        /// <summary>JSON array text of the choices, or null.</summary>
        public string? Choices { get; set; }

        public bool Protected { get; set; }
        public bool EffectiveDated { get; set; } = true;
        public bool Active { get; set; } = true;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.attribute_value_history (M092, PEN-17): effective-dated values; a correction supersedes a row once. Append-only except recompute_status.</summary>
    public partial class AttributeValueHistory : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string SubjectKind { get; set; } = default!;
        public Guid SubjectId { get; set; }
        public string AttributeCode { get; set; } = default!;

        /// <summary>JSON text of a JSON string value (D3).</summary>
        public string Value { get; set; } = default!;

        public DateOnly EffectiveFrom { get; set; }
        public string EditKind { get; set; } = default!;
        public string? Reason { get; set; }
        public Guid? SupersedesId { get; set; }
        public string? RecomputeStatus { get; set; }
        public Guid RecordedBy { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public string ActorKind { get; set; } = Run9RecordValues.HumanActor;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.pack_transaction_type (M093, PEN-18): a pack's named stock transaction over a built-in base kind (tenant reference data).</summary>
    public partial class PackTransactionType : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string PackCode { get; set; } = default!;
        public string Code { get; set; } = default!;
        public string Label { get; set; } = default!;
        public string BaseKind { get; set; } = default!;
        public string TargetKind { get; set; } = default!;
        public bool RequiresReason { get; set; } = true;
        public bool ReversalAllowed { get; set; }
        public string ReversalVerb { get; set; } = "adjust";
        public bool AllowImport { get; set; }
        public bool Active { get; set; } = true;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M089 columns of rules.record_type (PEN-13): the pack form, statuses, default signature level and owning pack.</summary>
    public partial class RecordType
    {
        /// <summary>JSON array text of the field definitions, or null (core types).</summary>
        public string? FieldsSchema { get; set; }

        /// <summary>JSON array text of {code, label, closing}, or null (core types).</summary>
        public string? StatusList { get; set; }

        public string? SignatureLevel { get; set; }
        public string? PackCode { get; set; }
    }

    /// <summary>M090 columns of rules.retention_policy (PEN-15 source floor, PEN-16 anchors).</summary>
    public partial class RetentionPolicy
    {
        public int? SourceFloorValue { get; set; }
        public string? SourceFloorUnit { get; set; }
        public string? AnchorEventB { get; set; }
        public string? AnchorLinkRelation { get; set; }
        public string? AnchorLinkRelationB { get; set; }
    }

    /// <summary>M089 column of platform.pack_content_version: the registered manifest (JSON object text), or null.</summary>
    public partial class PackContentVersion
    {
        public string? Content { get; set; }
    }

    /// <summary>M092 column of app.site_timezone_history (PEN-17): changed or correction.</summary>
    public partial class SiteTimeZoneHistory
    {
        public string EditKind { get; set; } = Run9RecordValues.EditChanged;
    }

    /// <summary>M092 column of app.calc_run (PEN-17): the structured sources of inputs taken from attributes (JSON object text), or null.</summary>
    public partial class CalcRun
    {
        public string? InputSources { get; set; }
    }

    /// <summary>M093 column of app.stock_transaction (PEN-18): the pack transaction type of a typed row.</summary>
    public partial class StockTransaction
    {
        public Guid? PackTransactionTypeId { get; set; }
    }

    /// <summary>Values and constraint names of M089 to M093 the services read.</summary>
    public static class Run9RecordValues
    {
        public const string HashAlg = "sha256-jcs";
        public const string HumanActor = "human";
        public const string EditChanged = "changed";
        public const string EditCorrection = "correction";
        public const string AddendumSeqUnique = "uq_pack_record_addendum_seq";
        public const string LevelDateUnique = "uq_record_type_signature_level_date";
        public const string AcknowledgmentPendingUnique = "ux_retention_acknowledgment_pending";
        public const string AttributeChangedUnique = "ux_attribute_value_history_changed";
        public const string AttributeSupersedesUnique = "uq_attribute_value_history_supersedes";
        public const string ZoneFromUnique = "uq_site_timezone_history_from";

        /// <summary>K518: the queued background job kind of a correction's recompute (an attribute or a site time zone correction).</summary>
        public const string AttributeRecomputeJobKind = "attribute.recompute";
        public const string RelatedAttribute = "attribute_value_history";
        public const string RelatedZone = "site_timezone_history";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M089 to M093 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9Records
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
            Table<PackRecord>(modelBuilder, "app", "pack_record", e =>
            {
                e.Property(x => x.Fields).HasColumnType("jsonb");
                Fk<PackRecord, Site>(e, nameof(PackRecord.SiteId));
                Fk<PackRecord, Asset>(e, nameof(PackRecord.AssetId));
                Fk<PackRecord, LocationNode>(e, nameof(PackRecord.LocationNodeId));
                Fk<PackRecord, AppUser>(e, nameof(PackRecord.ClosedBy));
            });
            Table<PackRecordAddendum>(modelBuilder, "app", "pack_record_addendum", e =>
            {
                e.Property(x => x.OldValue).HasColumnType("jsonb");
                e.Property(x => x.NewValue).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.PackRecordId, x.Seq }).IsUnique().HasDatabaseName(Run9RecordValues.AddendumSeqUnique);
                Fk<PackRecordAddendum, PackRecord>(e, nameof(PackRecordAddendum.PackRecordId));
                Fk<PackRecordAddendum, CalcRun>(e, nameof(PackRecordAddendum.CalcRunId));
            });
            Table<RecordSignature>(modelBuilder, "app", "record_signature", e =>
            {
                e.Property(x => x.RecordHash).HasColumnType("bytea");
                e.Property(x => x.SignedContent).HasColumnType("jsonb");
                e.Property(x => x.HashAlg).HasDefaultValue(Run9RecordValues.HashAlg);
                e.Property(x => x.ActorKind).HasDefaultValue(Run9RecordValues.HumanActor);
                Fk<RecordSignature, PackRecord>(e, nameof(RecordSignature.PackRecordId));
                Fk<RecordSignature, AppUser>(e, nameof(RecordSignature.SignerUserId));
            });
            Table<RetentionAcknowledgment>(modelBuilder, "rules", "retention_acknowledgment", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.RecordTypeId }).IsUnique().HasFilter("status = 'pending'").HasDatabaseName(Run9RecordValues.AcknowledgmentPendingUnique);
                Fk<RetentionAcknowledgment, AppUser>(e, nameof(RetentionAcknowledgment.AcknowledgedBy));
            });
            Table<RecordTypeSignatureLevel>(modelBuilder, "app", "record_type_signature_level", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.RecordTypeId, x.EffectiveFrom }).IsUnique().HasDatabaseName(Run9RecordValues.LevelDateUnique);
                Fk<RecordTypeSignatureLevel, AppUser>(e, nameof(RecordTypeSignatureLevel.ProposedBy));
                Fk<RecordTypeSignatureLevel, AppUser>(e, nameof(RecordTypeSignatureLevel.ApprovedBy));
            });
            Table<AttributeDefinition>(modelBuilder, "app", "attribute_definition", e => e.Property(x => x.Choices).HasColumnType("jsonb"));
            Table<AttributeValueHistory>(modelBuilder, "app", "attribute_value_history", e =>
            {
                e.Property(x => x.Value).HasColumnType("jsonb");
                e.Property(x => x.ActorKind).HasDefaultValue(Run9RecordValues.HumanActor);
                e.HasIndex(x => new { x.OrgId, x.SupersedesId }).IsUnique().HasDatabaseName(Run9RecordValues.AttributeSupersedesUnique);
            });
            Table<PackTransactionType>(modelBuilder, "app", "pack_transaction_type");

            modelBuilder.Entity<RecordType>(e =>
            {
                e.Property(x => x.FieldsSchema).HasColumnName("fields_schema").HasColumnType("jsonb");
                e.Property(x => x.StatusList).HasColumnName("status_list").HasColumnType("jsonb");
                e.Property(x => x.SignatureLevel).HasColumnName("signature_level").HasColumnType("text");
                e.Property(x => x.PackCode).HasColumnName("pack_code").HasColumnType("text");
            });
            modelBuilder.Entity<RetentionPolicy>(e =>
            {
                e.Property(x => x.SourceFloorValue).HasColumnName("source_floor_value").HasColumnType("integer");
                e.Property(x => x.SourceFloorUnit).HasColumnName("source_floor_unit").HasColumnType("text");
                e.Property(x => x.AnchorEventB).HasColumnName("anchor_event_b").HasColumnType("text");
                e.Property(x => x.AnchorLinkRelation).HasColumnName("anchor_link_relation").HasColumnType("text");
                e.Property(x => x.AnchorLinkRelationB).HasColumnName("anchor_link_relation_b").HasColumnType("text");
            });
            modelBuilder.Entity<PackContentVersion>(e => e.Property(x => x.Content).HasColumnName("content").HasColumnType("jsonb"));
            modelBuilder.Entity<SiteTimeZoneHistory>(e => e.Property(x => x.EditKind).HasColumnName("edit_kind").HasColumnType("text").HasDefaultValue(Run9RecordValues.EditChanged));
            modelBuilder.Entity<CalcRun>(e => e.Property(x => x.InputSources).HasColumnName("input_sources").HasColumnType("jsonb"));
            modelBuilder.Entity<StockTransaction>(e =>
            {
                e.Property(x => x.PackTransactionTypeId).HasColumnName("pack_transaction_type_id").HasColumnType("uuid");
                e.HasOne<PackTransactionType>().WithMany().HasForeignKey(x => new { x.OrgId, x.PackTransactionTypeId }).HasPrincipalKey(x => new { x.OrgId, x.Id })
                    .OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
