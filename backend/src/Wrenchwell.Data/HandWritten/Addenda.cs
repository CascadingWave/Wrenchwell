using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.work_order_addendum (M042, Run 3 R6b fork F105; Functional Spec Closeout v1 sections 4, 6.3 SL2 and 9.2; WOM-30):
    /// a dated correction of a sealed work order. <see cref="Seq"/> is 1, 2, ... per order (unique,
    /// <see cref="AddendaValues.SeqUnique"/>; take max + 1 and retry on 23505). <see cref="Reason"/> is required (1 to 1000).
    /// <see cref="TargetKind"/> field, time_entry, step, attachment, cost or other; <see cref="TargetId"/> is required for
    /// time_entry, step and attachment, <see cref="FieldName"/> for field (ck_work_order_addendum_target).
    /// <see cref="OldValue"/> is read from the record by the service (never from the client); <see cref="OldValue"/>,
    /// <see cref="NewValue"/> and <see cref="Body"/> up to 4000. <see cref="CostImpactNote"/> is informational: the frozen
    /// cost is never changed. <see cref="CorrectionRequestId"/> names the request this addendum files (one addendum per
    /// request). <see cref="CreatedBy"/> is the author. <see cref="SignatureId"/> (only when the signature policy asks) names
    /// a signature whose subject is this addendum on the same order (key checked at commit). Attachments link through
    /// <see cref="WorkOrderAttachment.AddendumId"/>.
    /// <para>APPEND-ONLY: no UPDATE and no DELETE by any role (tg_a_work_order_addendum_frozen, WW001). Insertable on a Closed
    /// order (the first exception of the child seal).</para>
    /// <para>WRITE ORDER on a Closed order, one transaction: (1) this row, with <see cref="SignatureId"/> already set when a
    /// signature is required, in its own SaveChanges; (2) the attachments with AddendumId; (3) the signature (subject_type
    /// <see cref="AddendaValues.SignatureSubjectType"/>, subject_id = this Id, id = <see cref="SignatureId"/>); (4) when this
    /// addendum files a correction request, the request's decision (status filed, AddendumId = this Id).</para>
    /// </summary>
    public partial class WorkOrderAddendum : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public int Seq { get; set; }
        public string Reason { get; set; } = default!;

        /// <summary>field, time_entry, step, attachment, cost or other.</summary>
        public string TargetKind { get; set; } = default!;

        public Guid? TargetId { get; set; }
        public string? FieldName { get; set; }
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
        public string? Body { get; set; }
        public string? CostImpactNote { get; set; }
        public Guid? CorrectionRequestId { get; set; }

        /// <summary>When the correction was made (user); <see cref="RecordedAt"/> is the server clock.</summary>
        public DateTimeOffset OccurredAt { get; set; }

        public DateTimeOffset RecordedAt { get; set; }
        public Guid? SignatureId { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_correction_request (M042, Run 3 R6b fork F107; Functional Spec Closeout v1 sections 4 and 6.3 SL3/SL4):
    /// "Ask for a fix" on a sealed order. <see cref="Status"/> requested, then once filed (with <see cref="AddendumId"/>, an
    /// addendum of the same order whose CorrectionRequestId is this request) or declined (with
    /// <see cref="DeclineReason"/>); both decisions carry <see cref="DecidedBy"/> and <see cref="DecidedAt"/>
    /// (ck_work_order_correction_request_decision). The only UPDATE is that decision (WW001 otherwise; WW003 for any other
    /// column; 23514 ck_work_order_correction_request_filed when the addendum does not name the request). Insertable and
    /// decidable on a Closed order. Never deleted (WW002).
    /// </summary>
    public partial class WorkOrderCorrectionRequest : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }

        /// <summary>field, time_entry, step, attachment, cost or other (target_id required for time_entry, step and attachment).</summary>
        public string TargetKind { get; set; } = default!;

        public Guid? TargetId { get; set; }
        public Guid RequestedBy { get; set; }
        public string Reason { get; set; } = default!;

        /// <summary>The target's value when the request was made, read from the record by the service (never from the client); up to 4000 (F115).</summary>
        public string? OriginalValue { get; set; }

        /// <summary>The value the requester asks for (WOM-30 AC5 shows it beside the original); up to 4000 (F115).</summary>
        public string? RequestedValue { get; set; }

        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }

        /// <summary>requested, filed or declined.</summary>
        public string Status { get; set; } = AddendaValues.RequestRequested;

        public Guid? AddendumId { get; set; }
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DeclineReason { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The CHECK values and key names of the M042 tables.</summary>
    public static class AddendaValues
    {
        public const string TargetField = "field";
        public const string TargetTimeEntry = "time_entry";
        public const string TargetStep = "step";
        public const string TargetAttachment = "attachment";
        public const string TargetCost = "cost";
        public const string TargetOther = "other";

        /// <summary>The six target kinds of an addendum or a correction request (spec 4).</summary>
        public static readonly string[] TargetKinds = [TargetField, TargetTimeEntry, TargetStep, TargetAttachment, TargetCost, TargetOther];

        public const string RequestRequested = "requested";
        public const string RequestFiled = "filed";
        public const string RequestDeclined = "declined";

        /// <summary>The signature subject_type of an addendum's signature (M042 widens signature_subject_type_check).</summary>
        public const string SignatureSubjectType = "work_order_addendum";

        /// <summary>The unique key of an addendum's seq per order.</summary>
        public const string SeqUnique = "uq_work_order_addendum_seq";

        /// <summary>The partial unique index of one addendum per correction request.</summary>
        public const string CorrectionRequestUnique = "ux_work_order_addendum_correction_request";

        /// <summary>The constraint name the request trigger reports when a filed request's addendum does not name it (23514).</summary>
        public const string FiledCheck = "ck_work_order_correction_request_filed";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M042 tables (hand-written, never in the generated files). Every property maps to the snake_case column
    /// of the same name; the key is (org_id, id); row_version is the concurrency token; created_at, updated_at and
    /// recorded_at take the database default. The keys that carry the work order (addendum and request to each other,
    /// attachment to addendum, addendum to its signature) are deliberately not mapped: write in the documented order, one
    /// SaveChanges per step.
    /// </summary>
    public static class HandWrittenModelAddenda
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

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<WorkOrderAddendum>(modelBuilder, "work_order_addendum", e =>
            {
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.Seq }).IsUnique().HasDatabaseName(AddendaValues.SeqUnique);
                Fk<WorkOrderAddendum, WorkOrder>(e, nameof(WorkOrderAddendum.WorkOrderId));
            });
            Table<WorkOrderCorrectionRequest>(modelBuilder, "work_order_correction_request", e =>
            {
                e.Property(x => x.OccurredAt).HasDefaultValueSql("now()");
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<WorkOrderCorrectionRequest, WorkOrder>(e, nameof(WorkOrderCorrectionRequest.WorkOrderId));
                Fk<WorkOrderCorrectionRequest, AppUser>(e, nameof(WorkOrderCorrectionRequest.RequestedBy));
                Fk<WorkOrderCorrectionRequest, AppUser>(e, nameof(WorkOrderCorrectionRequest.DecidedBy));
            });
        }
    }
}
