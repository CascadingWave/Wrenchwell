using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.signature (M038, Run 3 R4b fork F61; Functional Spec Checklists v1 sections 10 and 10.1; D9): one signature of a
    /// subject (<see cref="SubjectType"/> work_order, work_order_step, inspection_record, work_order_closeout or
    /// work_order_approval; <see cref="SubjectId"/>). <see cref="WorkOrderId"/> is the order every subject belongs to (equal
    /// to <see cref="SubjectId"/> for a work order signature): it carries the seal and the retention follow.
    /// <see cref="SignerName"/> and <see cref="MeaningLabel"/> are snapshots at signing. <see cref="RecordHash"/> is the
    /// SHA-256 (32 bytes) of the RFC 8785 canonical JSON of the subject content. A part11 signature is always
    /// credential_and_second_factor; a shared-device signature never rests on the session alone. The content never changes
    /// (tg_signature_frozen, WW001); the only change is SG2 signed -> superseded (with <see cref="SupersededAt"/> and
    /// <see cref="SupersedeReason"/>), written by the work order service only. One signed signature per subject, signer role
    /// and signer (<see cref="SignatureValues.SignedIndex"/>). Not added to a closed order (WW001). Never deleted (WW002).
    /// </summary>
    public partial class Signature : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public string SubjectType { get; set; } = SignatureValues.SubjectWorkOrderStep;
        public Guid SubjectId { get; set; }
        public Guid SignerUserId { get; set; }
        public string SignerName { get; set; } = "";
        public string SignerRole { get; set; } = SignatureValues.RoleCompleter;
        public Guid MeaningId { get; set; }
        public string MeaningLabel { get; set; } = "";
        public string Level { get; set; } = SignatureValues.LevelSimple;
        public string AuthMethod { get; set; } = SignatureValues.AuthSession;
        public string DeviceClass { get; set; } = SignatureValues.DevicePersonal;
        public DateTimeOffset SignedAt { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public byte[] RecordHash { get; set; } = [];
        public string State { get; set; } = SignatureValues.Signed;
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? SupersededByEventId { get; set; }
        public string? SupersedeReason { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_safety_ack (M038; spec 8; WOM-26): the acknowledgement of a work order's safety panel by
    /// <see cref="UserId"/>, with occurred and recorded time and <see cref="Snapshot"/> (jsonb array, at most 200 elements:
    /// the items and pinned document revisions acknowledged). Append-only (no UPDATE grant, tg_reject_update); sealed when the
    /// order is closed.
    /// </summary>
    public partial class WorkOrderSafetyAck : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid UserId { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public string Snapshot { get; set; } = "[]";
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_permit (M038; spec 8; WOM-27): a permit entered on a work order. Current when <see cref="Status"/> is
    /// current and <see cref="ExpiresAt"/> is later than now. The entered columns (template, number, issued, expires, entered
    /// by) are immutable (WW003); current moves to expired (<see cref="ExpiredAt"/>, PermitExpiryJobs) or cancelled
    /// (<see cref="CancelledAt"/>, <see cref="CancelledBy"/>, <see cref="CancelReason"/>); expired and cancelled never change
    /// (WW001). Sealed when the order is closed.
    /// </summary>
    public partial class WorkOrderPermit : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? WorkOrderId { get; set; } // D15 (M099): null for a permit on an asset or a location
        public Guid PermitTemplateId { get; set; }
        public string? PermitNumber { get; set; }
        public DateTimeOffset? IssuedAt { get; set; } // K532 (M099): null while pending
        public DateTimeOffset? ExpiresAt { get; set; }
        public string Status { get; set; } = SignatureValues.PermitCurrent;
        public Guid EnteredBy { get; set; }
        public DateTimeOffset? ExpiredAt { get; set; }
        public DateTimeOffset? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public string? CancelReason { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.session.shared_device_declared (M038, Run 3 R4b fork F62): the person ticked "This is a shared device" at a
    /// password sign-in (staff sessions only; immutable once issued). A session is a shared-device session when
    /// <see cref="Kind"/> is shared_device (badge sign-in) or this flag is set (<see cref="SignatureValues.IsSharedDevice"/>).
    /// </summary>
    public partial class Session
    {
        public bool SharedDeviceDeclared { get; set; }
    }

    /// <summary>The CHECK values and key names of the M038 tables.</summary>
    public static class SignatureValues
    {
        public const string SubjectWorkOrder = "work_order";
        public const string SubjectWorkOrderStep = "work_order_step";
        public const string SubjectInspectionRecord = "inspection_record";
        public const string SubjectWorkOrderCloseout = "work_order_closeout";
        public const string SubjectWorkOrderApproval = "work_order_approval";
        public static readonly IReadOnlyList<string> SubjectTypes =
            [SubjectWorkOrder, SubjectWorkOrderStep, SubjectInspectionRecord, SubjectWorkOrderCloseout, SubjectWorkOrderApproval];

        public const string RoleCompleter = "completer";
        public const string RoleVerifier = "verifier";
        public const string RoleInspector = "inspector";
        public const string RoleApprover = "approver";
        public const string RoleAcknowledger = "acknowledger";
        public static readonly IReadOnlyList<string> SignerRoles = [RoleCompleter, RoleVerifier, RoleInspector, RoleApprover, RoleAcknowledger];

        public const string LevelSimple = "simple";
        public const string LevelPart11 = "part11";

        public const string AuthSession = "session";
        public const string AuthCredential = "credential";
        public const string AuthPin = "pin";
        public const string AuthCredentialAndSecondFactor = "credential_and_second_factor";

        public const string DevicePersonal = "personal";
        public const string DeviceShared = "shared";

        public const string Signed = "signed";
        public const string Superseded = "superseded";

        public const string PermitCurrent = "current";
        public const string PermitExpired = "expired";
        public const string PermitCancelled = "cancelled";

        /// <summary>app.session.kind of a badge sign-in session (M004).</summary>
        public const string SessionKindSharedDevice = "shared_device";

        /// <summary>A shared-device session: badge sign-in, or a staff sign-in that declared the shared device (F62).</summary>
        public static bool IsSharedDevice(Session s) => s.Kind == SessionKindSharedDevice || s.SharedDeviceDeclared;

        /// <summary>The unique index a service maps to a 409 answer (the same signer signing the same subject twice).</summary>
        public const string SignedIndex = "ux_signature_signed";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M038 tables and columns (hand-written, never in the generated files). Every property maps to the
    /// snake_case column of the same name; the key is (org_id, id); row_version is the concurrency token; created_at and
    /// updated_at take the database default. Also maps app.session.shared_device_declared and the signature keys of
    /// app.work_order_step and app.inspection_record (deferred to commit in the database).
    /// </summary>
    public static class HandWrittenModelSignaturesSafety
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
            Table<Signature>(modelBuilder, "signature", e =>
            {
                e.Property(x => x.RecordHash).HasColumnType("bytea");
                e.Property(x => x.SignedAt).HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.SubjectType, x.SubjectId }).HasDatabaseName("ix_signature_subject");
                Fk<Signature, WorkOrder>(e, nameof(Signature.WorkOrderId));
                Fk<Signature, AppUser>(e, nameof(Signature.SignerUserId));
                Fk<Signature, ConfigListValue>(e, nameof(Signature.MeaningId));
            });
            Table<WorkOrderSafetyAck>(modelBuilder, "work_order_safety_ack", e =>
            {
                e.Property(x => x.Snapshot).HasColumnType("jsonb");
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<WorkOrderSafetyAck, WorkOrder>(e, nameof(WorkOrderSafetyAck.WorkOrderId));
                Fk<WorkOrderSafetyAck, AppUser>(e, nameof(WorkOrderSafetyAck.UserId));
            });
            Table<WorkOrderPermit>(modelBuilder, "work_order_permit", e =>
            {
                Fk<WorkOrderPermit, WorkOrder>(e, nameof(WorkOrderPermit.WorkOrderId));
                Fk<WorkOrderPermit, PermitTemplate>(e, nameof(WorkOrderPermit.PermitTemplateId));
                Fk<WorkOrderPermit, AppUser>(e, nameof(WorkOrderPermit.EnteredBy));
                Fk<WorkOrderPermit, AppUser>(e, nameof(WorkOrderPermit.CancelledBy));
            });

            // the signature keys of the M037 tables (the database key also carries the subject's order and id)
            modelBuilder.Entity<WorkOrderStep>(e => Fk<WorkOrderStep, Signature>(e, nameof(WorkOrderStep.SignatureId)));
            modelBuilder.Entity<InspectionRecord>(e => Fk<InspectionRecord, Signature>(e, nameof(InspectionRecord.InspectorSignatureId)));

            // F62: the shared-device flag of a sign-in session
            modelBuilder.Entity<Session>().Property(x => x.SharedDeviceDeclared).HasColumnName("shared_device_declared").HasColumnType("boolean");
        }
    }
}
