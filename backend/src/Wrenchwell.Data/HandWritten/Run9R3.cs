using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R3, M095 (PEN-19 to PEN-28, AM-05; forks K519 to K526): signature content of work-order signatures, signature slots and their
    // assignments, identity attestations, external (sign-only) accounts, certifications, status clearance rules, step-up settings and
    // procedure authorizations, plus the new columns of app.signature, app.record_signature, app.session and app.tenant_configuration.

    /// <summary>app.signature_content (M095, D33, K519): the canonical content a work-order signature signed; append-only.</summary>
    public partial class SignatureContent : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SignatureId { get; set; }

        /// <summary>JSON object text of the content as signed.</summary>
        public string SignedContent { get; set; } = "{}";

        public string HashAlg { get; set; } = Run9RecordValues.HashAlg;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.signature_slot_rule (M095, PEN-20, PEN-26, PEN-27): an ordered signature slot of a record type (pack data materialized at switch-on).</summary>
    public partial class SignatureSlotRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordTypeId { get; set; }
        public string? PackCode { get; set; }
        public int SlotNo { get; set; }
        public string SlotLabel { get; set; } = default!;
        public Guid MeaningId { get; set; }
        public string MeaningCode { get; set; } = default!;
        public string SignerRole { get; set; } = default!;
        public bool Required { get; set; } = true;
        public string SignerMode { get; set; } = R3Values.SingleMode;
        public int? MinSigners { get; set; }
        public string[] ExcludedSets { get; set; } = [];
        public string? ProcedureRefField { get; set; }
        public bool AllowOverride { get; set; }
        public Guid? OverrideNoticeRoleId { get; set; }
        public bool RequireIdentityAttestation { get; set; }
        public int? SignOnlyMaxDays { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.record_slot_assignment (M095, PEN-25, PEN-27): a person expected to sign a slot of a record; withdrawn with a reason, never deleted.</summary>
    public partial class RecordSlotAssignment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PackRecordId { get; set; }
        public int SlotNo { get; set; }
        public Guid AssignedUserId { get; set; }
        public Guid AssignedBy { get; set; }
        public DateTimeOffset? WithdrawnAt { get; set; }
        public Guid? WithdrawnBy { get; set; }
        public string? WithdrawReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.user_identity_attestation (M095, PEN-23): who verified a person's identity, how and when; revoked once, never edited.</summary>
    public partial class UserIdentityAttestation : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string MethodCode { get; set; } = default!;
        public Guid VerifiedByUserId { get; set; }
        public DateOnly VerifiedOn { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public Guid? RevokedBy { get; set; }
        public string? RevokedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.external_account (M095, K526, PEN-25): a person from outside with a mandatory expiry (kind sign_only; external_read in R4).</summary>
    public partial class ExternalAccount : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string Kind { get; set; } = R3Values.SignOnlyKind;
        public string Status { get; set; } = R3Values.AccountActive;
        public DateTimeOffset ExpiresAt { get; set; }
        public Guid? RecordTypeId { get; set; }
        public int? SlotNo { get; set; }
        public Guid? SlotRuleId { get; set; }
        public int ExtendedCount { get; set; }
        public string? LastExtensionReason { get; set; }
        public DateTimeOffset? DeactivatedAt { get; set; }
        public string? DeactivatedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.certification (M095, PEN-28): a signed certification outcome about a subject; append-only, a correction is a new row.</summary>
    public partial class Certification : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CertificationTypeId { get; set; }
        public string CertificationTypeCode { get; set; } = default!;
        public Guid CertifierUserId { get; set; }
        public string SignerActorKind { get; set; } = R3Values.PersonActor;
        public string Outcome { get; set; } = default!;
        public string SubjectType { get; set; } = default!;
        public Guid SubjectId { get; set; }
        public Guid SiteId { get; set; }
        /// <summary>M216 (Run 13 R2): required for repair_unnecessary only; null allowed for certified and not_certified (certification_reason_check, M216).</summary>
        public string? Reason { get; set; }
        public DateTimeOffset CertifiedAt { get; set; }
        public Guid? SupersedesCertificationId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.status_clearance_rule (M095, PEN-28): a status of a record type that needs an effective certification (pack data).</summary>
    public partial class StatusClearanceRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordTypeId { get; set; }
        public string? PackCode { get; set; }
        public string StatusCode { get; set; } = default!;
        public Guid CertificationTypeId { get; set; }
        public string CertificationTypeCode { get; set; } = default!;
        public string? TemplateCode { get; set; }
        public bool AllowOverride { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.record_type_step_up_setting (M095, PEN-21, K523): the session step-up mode of a record type from a date; a second administrator approves.</summary>
    public partial class RecordTypeStepUpSetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordTypeId { get; set; }
        public string StepUpMode { get; set; } = default!;
        public string Status { get; set; } = R3Values.StepUpDraft;
        public DateOnly EffectiveFrom { get; set; }
        public string Reason { get; set; } = default!;
        public Guid DraftedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public Guid? WithdrawnBy { get; set; }
        public DateTimeOffset? WithdrawnAt { get; set; }
        public string? WithdrawReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.procedure_authorization (M095, PEN-26): a person authorized on (or assigned to) a procedure from a date; ended, never deleted.</summary>
    public partial class ProcedureAuthorization : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string ProcedureRef { get; set; } = default!;
        public Guid UserId { get; set; }
        public string Basis { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M095 columns of app.signature (K519): constant defaults, set explicitly on insert; record_version NULL on legacy rows.</summary>
    public partial class Signature
    {
        public string HashAlg { get; set; } = Run9RecordValues.HashAlg;
        public string SignerActorKind { get; set; } = R3Values.PersonActor;
        public int? RecordVersion { get; set; }
    }

    /// <summary>M095 columns of app.record_signature (PEN-20 to PEN-28).</summary>
    public partial class RecordSignature
    {
        public string SubjectKind { get; set; } = R3Values.SubjectPackRecord;
        public Guid? CertificationId { get; set; }
        public Guid? SlotRuleId { get; set; }
        public bool SlotGroup { get; set; }
        public string? OverrideReason { get; set; }
        public bool CapturedOffline { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>M095 column of app.session (PEN-21, PEN-22): the first successful signing of the session (set once).</summary>
    public partial class Session
    {
        public DateTimeOffset? FirstSignedAt { get; set; }

        /// <summary>M096 (Run 9 R3-FIX A): the first signing of the session given with the credential and the second factor (set once).</summary>
        public DateTimeOffset? FirstTwoFactorSignedAt { get; set; }
    }

    /// <summary>M095 column of app.tenant_configuration (PEN-23): the role whose holders receive security alerts with the administrators.</summary>
    public partial class TenantConfiguration
    {
        public Guid? SecurityContactRoleId { get; set; }
    }

    /// <summary>Values and constraint names of M095 the services read.</summary>
    public static class R3Values
    {
        public const string PersonActor = "person";
        public const string SubjectPackRecord = "pack_record";
        public const string SubjectCertification = "certification";
        public const string SingleMode = "single";
        public const string GroupMode = "group";
        public const string SignOnlyKind = "sign_only";
        public const string ExternalReadKind = "external_read";
        public const string AccountActive = "active";
        public const string AccountExpired = "expired";
        public const string AccountDeactivated = "deactivated";
        public const string StepUpDraft = "draft";
        public const string StepUpApproved = "approved";
        public const string StepUpSuperseded = "superseded";
        public const string StepUpWithdrawn = "withdrawn";
        public const string StepUpStrict = "strict";
        public const string StepUpRelaxed = "session_relaxed";
        public const string CredentialInSession = "credential_in_session";
        public const string SingleSlotUnique = "ux_record_signature_single_slot";
        public const string GroupSignerUnique = "ux_record_signature_group_signer";
        public const string AssignmentActiveUnique = "ux_record_slot_assignment_active";
        public const string StepUpDraftUnique = "ux_record_type_step_up_setting_open_draft";
        public const string ExternalAccountUserUnique = "uq_external_account_user";
        public const string IdentityMethodList = "Identity verification method";
        public const string CertificationTypeList = "Certification type";
        public const string SignatureMeaningList = "Signature meaning";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M095 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9R3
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
            Table<SignatureContent>(modelBuilder, "signature_content", e =>
            {
                e.Property(x => x.SignedContent).HasColumnType("jsonb");
                e.Property(x => x.HashAlg).HasDefaultValue(Run9RecordValues.HashAlg);
                e.HasIndex(x => new { x.OrgId, x.SignatureId }).IsUnique().HasDatabaseName("uq_signature_content_signature");
                Fk<SignatureContent, Signature>(e, nameof(SignatureContent.SignatureId));
            });
            Table<SignatureSlotRule>(modelBuilder, "signature_slot_rule", e =>
            {
                e.Property(x => x.ExcludedSets).HasColumnType("text[]");
                Fk<SignatureSlotRule, ConfigListValue>(e, nameof(SignatureSlotRule.MeaningId));
            });
            Table<RecordSlotAssignment>(modelBuilder, "record_slot_assignment", e =>
            {
                Fk<RecordSlotAssignment, PackRecord>(e, nameof(RecordSlotAssignment.PackRecordId));
                Fk<RecordSlotAssignment, AppUser>(e, nameof(RecordSlotAssignment.AssignedUserId));
            });
            Table<UserIdentityAttestation>(modelBuilder, "user_identity_attestation", e =>
            {
                Fk<UserIdentityAttestation, AppUser>(e, nameof(UserIdentityAttestation.UserId));
                Fk<UserIdentityAttestation, AppUser>(e, nameof(UserIdentityAttestation.VerifiedByUserId));
            });
            Table<ExternalAccount>(modelBuilder, "external_account", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.UserId }).IsUnique().HasDatabaseName(R3Values.ExternalAccountUserUnique);
                Fk<ExternalAccount, AppUser>(e, nameof(ExternalAccount.UserId));
            });
            Table<Certification>(modelBuilder, "certification", e =>
            {
                e.Property(x => x.SignerActorKind).HasDefaultValue(R3Values.PersonActor);
                Fk<Certification, AppUser>(e, nameof(Certification.CertifierUserId));
                Fk<Certification, ConfigListValue>(e, nameof(Certification.CertificationTypeId));
            });
            Table<StatusClearanceRule>(modelBuilder, "status_clearance_rule", e => Fk<StatusClearanceRule, ConfigListValue>(e, nameof(StatusClearanceRule.CertificationTypeId)));
            Table<RecordTypeStepUpSetting>(modelBuilder, "record_type_step_up_setting", e => Fk<RecordTypeStepUpSetting, AppUser>(e, nameof(RecordTypeStepUpSetting.DraftedBy)));
            Table<ProcedureAuthorization>(modelBuilder, "procedure_authorization", e => Fk<ProcedureAuthorization, AppUser>(e, nameof(ProcedureAuthorization.UserId)));

            // K519: the sealed signature's new columns have constant defaults in the database and are always set explicitly on insert
            modelBuilder.Entity<Signature>(e =>
            {
                e.Property(x => x.HashAlg).HasColumnName("hash_alg").HasColumnType("text").HasDefaultValue(Run9RecordValues.HashAlg);
                e.Property(x => x.SignerActorKind).HasColumnName("signer_actor_kind").HasColumnType("text").HasDefaultValue(R3Values.PersonActor);
                e.Property(x => x.RecordVersion).HasColumnName("record_version").HasColumnType("integer");
            });
            modelBuilder.Entity<RecordSignature>(e =>
            {
                e.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasDefaultValue(R3Values.SubjectPackRecord);
                e.Property(x => x.CertificationId).HasColumnName("certification_id");
                e.Property(x => x.SlotRuleId).HasColumnName("slot_rule_id");
                e.Property(x => x.SlotGroup).HasColumnName("slot_group");
                e.Property(x => x.OverrideReason).HasColumnName("override_reason");
                e.Property(x => x.CapturedOffline).HasColumnName("captured_offline");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id");
            });
            modelBuilder.Entity<Session>().Property(x => x.FirstSignedAt).HasColumnName("first_signed_at").HasColumnType("timestamptz");
            modelBuilder.Entity<Session>().Property(x => x.FirstTwoFactorSignedAt).HasColumnName("first_two_factor_signed_at").HasColumnType("timestamptz");
            modelBuilder.Entity<TenantConfiguration>().Property(x => x.SecurityContactRoleId).HasColumnName("security_contact_role_id").HasColumnType("uuid");
        }
    }
}
