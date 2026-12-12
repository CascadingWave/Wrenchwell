namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.policy_acknowledgment (M270; REC-48, PD19, F1614): one person accepted one approved revision of a written policy (a controlled
    /// document whose "Controlled document type" list value is esign_policy). Append-only: never updated or deleted (WW001). One row per
    /// person, document and revision number (23505 on <see cref="Run15R4Values.UserRevisionKey"/> -> 409 already_acknowledged). The person
    /// writes it only for themself (<see cref="UserId"/> = created_by = updated_by, 23514 <see cref="Run15R4Values.SelfCheck"/>).
    /// <see cref="AcknowledgedAt"/> is the DB clock. The insert trigger refuses (WW001) a revision that is not an approved revision of the
    /// document, a <see cref="FileSha256"/> that differs from the stored file hash, an inactive person, and a session that is not the
    /// person's own personal session. Retention: record type policy_acknowledgment (identity, regulated, purge false).
    /// </summary>
    public class PolicyAcknowledgment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>The person (FK app_user); equals created_by.</summary>
        public Guid UserId { get; set; }

        /// <summary>FK app.document.</summary>
        public Guid DocumentId { get; set; }

        /// <summary>FK app.document_revision (by id); the revision <see cref="RevisionNo"/> of <see cref="DocumentId"/>, approved or superseded.</summary>
        public Guid RevisionId { get; set; }

        /// <summary>1 or more; FK (document_id, revision_no) to app.document_revision.</summary>
        public int RevisionNo { get; set; }

        /// <summary>Snapshot of the controlled document type list value code at the time (for example esign_policy; 1 to 60 characters).</summary>
        public string DocumentKindCode { get; set; } = default!;

        /// <summary>Snapshot of the document title (1 to 200 characters).</summary>
        public string DocumentTitle { get; set; } = default!;

        /// <summary>The revision file's sha256 (64 lower-case hex) as acknowledged; must equal app.file_object.sha256 of the revision.</summary>
        public string FileSha256 { get; set; } = default!;

        /// <summary>Snapshot of the person's name as shown (1 to 200 characters).</summary>
        public string SignerNamePrinted { get; set; } = default!;

        /// <summary>FK app.session: the person's own session, never a shared-device session.</summary>
        public Guid? SessionId { get; set; }

        /// <summary>Set by the database at insert (clock_timestamp()).</summary>
        public DateTimeOffset AcknowledgedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        /// <summary>Always 1 (the row never changes).</summary>
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M271 (Run 15 R4; REC-50, RC11): the pack record addendum a signature names (subject kind pack_record_addendum); written at
    /// insert only (the table is frozen, M089 tg_a_record_signature_frozen). One signature per addendum
    /// (<see cref="Run15R4Values.AddendumSignatureIndex"/>), no slot, signed by the addendum's author (WW001
    /// <see cref="Run15R4Values.AddendumSignerCheck"/>); pack_record_id, certification_id, work_order_permit_id and document_revision_id are
    /// null on such a row (ck_record_signature_subject).</summary>
    public partial class RecordSignature
    {
        /// <summary>FK app.pack_record_addendum.</summary>
        public Guid? PackRecordAddendumId { get; set; }
    }

    /// <summary>Values of M270 and M271 the services read.</summary>
    public static class Run15R4Values
    {
        public const string PolicyAcknowledgmentRecordType = "policy_acknowledgment";

        /// <summary>The unique key of one acknowledgment per person, document and revision number (23505).</summary>
        public const string UserRevisionKey = "uq_policy_acknowledgment_user_revision";

        /// <summary>A person acknowledges only for themself (23514).</summary>
        public const string SelfCheck = "ck_policy_acknowledgment_self";

        /// <summary>WW001 constraint names raised by the M270 insert trigger.</summary>
        public const string RevisionCheck = "ck_policy_acknowledgment_revision";
        public const string FileCheck = "ck_policy_acknowledgment_file";
        public const string PersonCheck = "ck_policy_acknowledgment_person";
        public const string SessionCheck = "ck_policy_acknowledgment_session";

        /// <summary>The record_signature subject kind of an addendum signature (M271).</summary>
        public const string SubjectPackRecordAddendum = "pack_record_addendum";

        /// <summary>One signature per addendum (23505).</summary>
        public const string AddendumSignatureIndex = "ux_record_signature_pack_record_addendum";

        /// <summary>The addendum is signed only by its author (WW001).</summary>
        public const string AddendumSignerCheck = "ck_record_signature_addendum_signer";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 15 R4: the M270 table and the M271 record_signature column (hand-written). Every property maps to the snake_case column
    /// of the same name.</summary>
    internal static class HandWrittenModelRun15R4
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PolicyAcknowledgment>(e =>
            {
                e.ToTable("policy_acknowledgment", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(PolicyAcknowledgment).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.FileSha256).HasColumnName("file_sha256");
                e.Property(x => x.AcknowledgedAt).HasColumnType("timestamptz").HasDefaultValueSql("clock_timestamp()");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.UserId, x.DocumentId, x.RevisionNo }).HasDatabaseName(Run15R4Values.UserRevisionKey).IsUnique();
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Document>().WithMany().HasForeignKey(x => new { x.OrgId, x.DocumentId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<DocumentRevision>().WithMany().HasForeignKey(x => new { x.OrgId, x.RevisionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Session>().WithMany().HasForeignKey(x => new { x.OrgId, x.SessionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            // M271 (the Run 9 table mapping maps every RecordSignature property by its snake_case name; the FK is stated here)
            modelBuilder.Entity<RecordSignature>(e =>
            {
                e.Property(x => x.PackRecordAddendumId).HasColumnName("pack_record_addendum_id").HasColumnType("uuid");
                e.HasOne<PackRecordAddendum>().WithMany().HasForeignKey(x => new { x.OrgId, x.PackRecordAddendumId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
