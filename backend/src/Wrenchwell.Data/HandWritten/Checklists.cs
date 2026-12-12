using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.checklist_template (M037, Run 3 R4a fork F54; Functional Spec Checklists v1 section 4.1): a versioned checklist or
    /// inspection template. Name unique per organization among active templates; <see cref="Kind"/> immutable; an inspection
    /// template always produces an inspection record. <see cref="CurrentVersionId"/> is the published version a new order
    /// copies (null until the first publish) and is a version of this template (composite key). Withdrawn as a whole (TV5),
    /// never deleted (WW002).
    /// </summary>
    public partial class ChecklistTemplate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>1 to 200 characters; unique per organization (trimmed, case-insensitive) among active templates.</summary>
        public string Name { get; set; } = "";

        /// <summary>checklist (default) or inspection (<see cref="ChecklistValues"/>); immutable.</summary>
        public string Kind { get; set; } = ChecklistValues.KindChecklist;

        public string? Description { get; set; }
        public bool ProducesInspectionRecord { get; set; }
        public bool Regulated { get; set; }
        public Guid? CurrentVersionId { get; set; }

        /// <summary>active (default) or withdrawn.</summary>
        public string Status { get; set; } = ChecklistValues.Active;

        public DateTimeOffset? WithdrawnAt { get; set; }
        public Guid? WithdrawnBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.checklist_template_version (M037; spec 4.2 TV1-TV5): version_no unique per template; one open draft and one
    /// published version per template. A published version is frozen (only published -> superseded), superseded and
    /// abandoned versions never change, a draft moves only to published or abandoned (tg_checklist_version_frozen, WW001).
    /// Publishing: supersede the previous published version before publishing the draft (ux_checklist_template_version_published).
    /// </summary>
    public partial class ChecklistTemplateVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TemplateId { get; set; }
        public int VersionNo { get; set; } = 1;

        /// <summary>draft (default), published, superseded or abandoned.</summary>
        public string State { get; set; } = ChecklistValues.Draft;

        public string? ChangeNote { get; set; }
        public Guid? PublishedBy { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? AbandonedBy { get; set; }
        public DateTimeOffset? AbandonedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.checklist_template_step (M037; spec 4.1, F55): one step definition of a version. The type fields are allowed only on
    /// their type (CHECKs): number (<see cref="UnitId"/> from the Meter unit list, <see cref="MinValue"/> &lt;=
    /// <see cref="MaxValue"/>, <see cref="MeterId"/>), text (<see cref="MaxLength"/>), photo (<see cref="MinCount"/>,
    /// <see cref="AllowBeforeAfter"/>), signature (<see cref="MeaningId"/> from the Signature meaning list,
    /// <see cref="SignerRoleId"/>), pick_list (<see cref="Choices"/>: jsonb array of {value, label, fails}). Changes only while
    /// the version is a draft (tg_checklist_version_child_frozen, WW001); a removed draft step carries <see cref="RemovedAt"/>.
    /// </summary>
    public partial class ChecklistTemplateStep : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid VersionId { get; set; }
        public int Sequence { get; set; }

        /// <summary>check, number, text, photo, signature or pick_list.</summary>
        public string StepType { get; set; } = ChecklistValues.StepCheck;

        public string Label { get; set; } = "";
        public string? HelpText { get; set; }
        public bool Required { get; set; } = true;
        public bool BeforeStart { get; set; }

        /// <summary>hard or warn_reason; before_start steps only.</summary>
        public string? BlockMode { get; set; }

        public bool RepeatPerAsset { get; set; }
        public Guid? UnitId { get; set; }
        public decimal? MinValue { get; set; }
        public decimal? MaxValue { get; set; }
        public Guid? MeterId { get; set; }
        public int? MaxLength { get; set; }
        public int? MinCount { get; set; }
        public bool AllowBeforeAfter { get; set; }
        public Guid? MeaningId { get; set; }
        public Guid? SignerRoleId { get; set; }

        /// <summary>JSON array text (jsonb, default empty; pick_list only, at most 50 entries).</summary>
        public string Choices { get; set; } = "[]";

        /// <summary>none (default), follow_up, notify or follow_up_and_notify.</summary>
        public string OnFail { get; set; } = ChecklistValues.OnFailNone;

        public Guid[] NotifyRoleIds { get; set; } = [];
        public Guid[] NotifyUserIds { get; set; } = [];

        /// <summary>The work order type of a follow-up (spec 7.4; null = Corrective).</summary>
        public Guid? FollowUpTypeId { get; set; }

        public bool OfferOutOfService { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.checklist_template_safety_item (M037; spec 4.1 and 8, definition only): hazard (text required), ppe
    /// (<see cref="PpeValueId"/> from the PPE item list), permit (<see cref="PermitTemplateId"/>) or loto
    /// (<see cref="DocumentRevisionId"/>, the pinned procedure revision). Changes only while the version is a draft (WW001).
    /// </summary>
    public partial class ChecklistTemplateSafetyItem : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid VersionId { get; set; }
        public int Sequence { get; set; }

        /// <summary>hazard, ppe, permit or loto.</summary>
        public string Kind { get; set; } = ChecklistValues.SafetyHazard;

        public string? Text { get; set; }
        public Guid? PpeValueId { get; set; }
        public Guid? PermitTemplateId { get; set; }
        public Guid? DocumentRevisionId { get; set; }
        public bool Required { get; set; } = true;
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.checklist_template_attachment (M037; spec 4.1 and 6): the template is offered (or attached when
    /// <see cref="AutoAttach"/>) for a work order type value, an asset class or an asset: exactly one typed target column,
    /// matching <see cref="TargetKind"/>; one active rule per template and target. The target is immutable; a rule is
    /// switched off with <see cref="Active"/>.
    /// </summary>
    public partial class ChecklistTemplateAttachment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TemplateId { get; set; }

        /// <summary>work_order_type, asset_class or asset.</summary>
        public string TargetKind { get; set; } = ChecklistValues.TargetWorkOrderType;

        public Guid? TypeValueId { get; set; }
        public Guid? AssetClassId { get; set; }
        public Guid? AssetId { get; set; }
        public bool AutoAttach { get; set; }
        public bool Active { get; set; } = true;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_template (M037, F60; spec 4.1, WorkOrders spec 7.1): the prefill of "Start from template"; name unique
    /// per organization among active templates; retired, never deleted.
    /// </summary>
    public partial class WorkOrderTemplate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public Guid? TypeId { get; set; }
        public Guid? PriorityId { get; set; }
        public Guid? AssetClassId { get; set; }
        public decimal? EstimatedHours { get; set; }
        public Guid? ChecklistTemplateId { get; set; }
        public Guid[] RequiredQualificationTypeIds { get; set; } = [];
        public bool PlannedWork { get; set; }

        /// <summary>active (default) or retired.</summary>
        public string Status { get; set; } = ChecklistValues.Active;

        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.permit_template (M037; spec 4.1 and 8, definition only): <see cref="LegallyRequired"/> = hard stop, otherwise an
    /// internal permit (warn and reason). <see cref="PackId"/> null for the organization's own templates. Retired with
    /// <see cref="Active"/> false and the retire time and actor; name unique among active.
    /// </summary>
    public partial class PermitTemplate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public bool LegallyRequired { get; set; }
        public int? ValidityHours { get; set; }
        public bool RequiresNumber { get; set; }
        public bool Active { get; set; } = true;
        public Guid? PackId { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_step (M037; spec 5, 5.1): a full snapshot of a template step copied at creation (the snapshot columns
    /// are immutable, WW003) and its result. One copy per order, asset line and source step. passed and nothing_found only on
    /// check steps, done never on a check step; a non-pending result carries <see cref="CompletedBy"/>,
    /// <see cref="OccurredAt"/> and <see cref="RecordedAt"/> and never returns to pending; a skip carries its reason; a done
    /// number step carries value and unit. <see cref="FollowUpWorkOrderId"/> is set once (WW001). Sealed when the order is
    /// closed (tg_work_order_child_sealed, WW001). <see cref="SignatureId"/> names a signature of this step (M038, deferred key).
    /// </summary>
    public partial class WorkOrderStep : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid? WorkOrderAssetId { get; set; }
        public int Sequence { get; set; }
        public Guid SourceTemplateId { get; set; }
        public Guid SourceVersionId { get; set; }
        public Guid SourceStepId { get; set; }
        public string StepType { get; set; } = ChecklistValues.StepCheck;
        public string Label { get; set; } = "";
        public string? HelpText { get; set; }
        public bool Required { get; set; } = true;
        public bool BeforeStart { get; set; }
        public string? BlockMode { get; set; }
        public Guid? UnitId { get; set; }
        public decimal? MinValue { get; set; }
        public decimal? MaxValue { get; set; }
        public Guid? MeterId { get; set; }
        public int? MaxLength { get; set; }
        public int? MinCount { get; set; }
        public bool AllowBeforeAfter { get; set; }
        public Guid? MeaningId { get; set; }
        public Guid? SignerRoleId { get; set; }
        public string Choices { get; set; } = "[]";
        public string OnFail { get; set; } = ChecklistValues.OnFailNone;
        public Guid[] NotifyRoleIds { get; set; } = [];
        public Guid[] NotifyUserIds { get; set; } = [];
        public Guid? FollowUpTypeId { get; set; }
        public bool OfferOutOfService { get; set; }

        /// <summary>pending (default), passed, failed, done, skipped, not_applicable or nothing_found.</summary>
        public string Result { get; set; } = ChecklistValues.ResultPending;

        /// <summary>The value as typed (1 to 4000 characters).</summary>
        public string? ValueText { get; set; }

        /// <summary>Unrounded (numeric without scale).</summary>
        public decimal? ValueNumber { get; set; }

        /// <summary>The unit label as recorded (1 to 60 characters).</summary>
        public string? Unit { get; set; }

        public bool OutOfTolerance { get; set; }
        public string? ChoiceValue { get; set; }
        public string? Note { get; set; }
        public Guid? SignatureId { get; set; }
        public string? SkipReason { get; set; }
        public Guid? CompletedBy { get; set; }
        public DateTimeOffset? OccurredAt { get; set; }
        public DateTimeOffset? RecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public Guid? FollowUpWorkOrderId { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_safety_item (M037; spec 5 and 8): the snapshot of a template safety item (<see cref="Origin"/> template,
    /// with its source ids) or a later addition (asset_class, planner; R4b). <see cref="LegallyRequired"/> is the permit
    /// template's flag at the copy (permit items only). Sealed when the order is closed (WW001).
    /// </summary>
    public partial class WorkOrderSafetyItem : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public int Sequence { get; set; }

        /// <summary>template (default), asset_class or planner.</summary>
        public string Origin { get; set; } = ChecklistValues.OriginTemplate;

        public Guid? SourceTemplateId { get; set; }
        public Guid? SourceVersionId { get; set; }
        public Guid? SourceItemId { get; set; }
        public string Kind { get; set; } = ChecklistValues.SafetyHazard;
        public string? Text { get; set; }
        public Guid? PpeValueId { get; set; }
        public Guid? PermitTemplateId { get; set; }
        public bool? LegallyRequired { get; set; }
        public Guid? DocumentRevisionId { get; set; }
        public bool Required { get; set; } = true;
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_origin_step (M037; spec 7.4, ST6): the parent order and failed step a follow-up order
    /// (<see cref="WorkOrderId"/>) came from; one follow-up per parent step (uq_work_order_origin_step_parent_step, the
    /// idempotency of the follow-up call). Insert-only (no UPDATE grant, tg_reject_update); sealed with the follow-up order.
    /// </summary>
    public partial class WorkOrderOriginStep : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid ParentWorkOrderId { get; set; }
        public Guid ParentStepId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.inspection_record (M037, F58; spec 9, 9.1): the regulated record of a checklist run (one recorded record per asset
    /// line and version). Content never changes; the only change is the supersede link IN2 (recorded -> superseded with
    /// <see cref="SupersededBy"/> and <see cref="SupersededAt"/>), and a superseded record never changes
    /// (tg_inspection_record_frozen, WW001). IN2 order: mark the old record (naming the new id; the key is checked at
    /// commit) and save, then insert the new record with <see cref="SupersedesId"/>. Retention record type inspection_record
    /// (regulated). <see cref="InspectorSignatureId"/> names a signature of this record (M038, deferred key).
    /// </summary>
    public partial class InspectionRecord : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid? WorkOrderAssetId { get; set; }
        public Guid ChecklistTemplateId { get; set; }
        public Guid ChecklistVersionId { get; set; }
        public Guid? AssetId { get; set; }

        /// <summary>The inspection date and time (entered or now; late-entry rule), not the server time.</summary>
        public DateTimeOffset OccurredAt { get; set; }

        public DateTimeOffset RecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public Guid InspectorUserId { get; set; }
        public string InspectorName { get; set; } = "";
        public Guid? InspectorSignatureId { get; set; }

        /// <summary>The asset tag or short code as it was at the inspection (a later tag change never alters it).</summary>
        public string? EquipmentIdentifier { get; set; }

        public string? Description { get; set; }

        /// <summary>pass, fail or flagged.</summary>
        public string Result { get; set; } = ChecklistValues.InspectionPass;

        /// <summary>recorded (default) or superseded.</summary>
        public string State { get; set; } = ChecklistValues.Recorded;

        public Guid? SupersedesId { get; set; }
        public Guid? SupersededBy { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.inspection_reading (M037; spec 9): one line of an inspection record per step (snapshot of type, result, label,
    /// value as typed, unrounded number, unit and tolerance). A number carries its unit. Insert-only (tg_reject_update).
    /// Retention record type inspection_reading follows inspection_record on record_id.
    /// </summary>
    public partial class InspectionReading : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordId { get; set; }
        public Guid StepId { get; set; }
        public int Sequence { get; set; }
        public string StepType { get; set; } = ChecklistValues.StepCheck;
        public string Result { get; set; } = ChecklistValues.ResultPending;
        public string Label { get; set; } = "";
        public string? ValueText { get; set; }
        public decimal? ValueNumber { get; set; }
        public string? Unit { get; set; }
        public decimal? ToleranceMin { get; set; }
        public decimal? ToleranceMax { get; set; }
        public bool? InTolerance { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The CHECK values of the M037 tables.</summary>
    public static class ChecklistValues
    {
        public const string KindChecklist = "checklist";
        public const string KindInspection = "inspection";
        public const string Active = "active";
        public const string Withdrawn = "withdrawn";
        public const string Retired = "retired";

        public const string Draft = "draft";
        public const string Published = "published";
        public const string Superseded = "superseded";
        public const string Abandoned = "abandoned";

        public const string StepCheck = "check";
        public const string StepNumber = "number";
        public const string StepText = "text";
        public const string StepPhoto = "photo";
        public const string StepSignature = "signature";
        public const string StepPickList = "pick_list";
        public static readonly IReadOnlyList<string> StepTypes = [StepCheck, StepNumber, StepText, StepPhoto, StepSignature, StepPickList];

        public const string BlockHard = "hard";
        public const string BlockWarnReason = "warn_reason";

        public const string OnFailNone = "none";
        public const string OnFailFollowUp = "follow_up";
        public const string OnFailNotify = "notify";
        public const string OnFailFollowUpAndNotify = "follow_up_and_notify";

        public const string SafetyHazard = "hazard";
        public const string SafetyPpe = "ppe";
        public const string SafetyPermit = "permit";
        public const string SafetyLoto = "loto";

        public const string TargetWorkOrderType = "work_order_type";
        public const string TargetAssetClass = "asset_class";
        public const string TargetAsset = "asset";

        public const string OriginTemplate = "template";
        public const string OriginAssetClass = "asset_class";
        public const string OriginPlanner = "planner";

        public const string ResultPending = "pending";
        public const string ResultPassed = "passed";
        public const string ResultFailed = "failed";
        public const string ResultDone = "done";
        public const string ResultSkipped = "skipped";
        public const string ResultNotApplicable = "not_applicable";
        public const string ResultNothingFound = "nothing_found";

        public const string Recorded = "recorded";
        public const string InspectionPass = "pass";
        public const string InspectionFail = "fail";
        public const string InspectionFlagged = "flagged";

        /// <summary>The configuration lists of the checklists area (baseline-config.json, owning area checklists).</summary>
        public const string ListArea = "checklists";
        public const string PpeItemList = "PPE item";
        public const string SignatureMeaningList = "Signature meaning";

        /// <summary>The unique indexes a service maps to 409 answers.</summary>
        public const string OpenDraftIndex = "ux_checklist_template_version_draft";
        public const string PublishedIndex = "ux_checklist_template_version_published";
        public const string StepCopyKey = "uq_work_order_step_copy";
        public const string FollowUpPerStepKey = "uq_work_order_origin_step_parent_step";
        public const string RecordedInspectionIndex = "ux_inspection_record_recorded";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M037 tables (hand-written, never in the generated files). Every property maps to the snake_case column
    /// of the same name (the M037 column names are exactly the snake_case of the property names); the key is (org_id, id);
    /// row_version is the concurrency token; created_at and updated_at take the database default.
    /// </summary>
    public static class HandWrittenModelChecklists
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
            Table<ChecklistTemplate>(modelBuilder, "checklist_template", e =>
            {
                Fk<ChecklistTemplate, AppUser>(e, nameof(ChecklistTemplate.WithdrawnBy));
            });
            Table<ChecklistTemplateVersion>(modelBuilder, "checklist_template_version", e =>
            {
                Fk<ChecklistTemplateVersion, ChecklistTemplate>(e, nameof(ChecklistTemplateVersion.TemplateId));
                Fk<ChecklistTemplateVersion, AppUser>(e, nameof(ChecklistTemplateVersion.PublishedBy));
                Fk<ChecklistTemplateVersion, AppUser>(e, nameof(ChecklistTemplateVersion.AbandonedBy));
            });
            Table<ChecklistTemplateStep>(modelBuilder, "checklist_template_step", e =>
            {
                e.Property(x => x.Choices).HasColumnType("jsonb");
                e.Property(x => x.NotifyRoleIds).HasColumnType("uuid[]");
                e.Property(x => x.NotifyUserIds).HasColumnType("uuid[]");
                e.Property(x => x.MinValue).HasColumnType("numeric");
                e.Property(x => x.MaxValue).HasColumnType("numeric");
                Fk<ChecklistTemplateStep, ChecklistTemplateVersion>(e, nameof(ChecklistTemplateStep.VersionId));
                Fk<ChecklistTemplateStep, ConfigListValue>(e, nameof(ChecklistTemplateStep.UnitId));
                Fk<ChecklistTemplateStep, Meter>(e, nameof(ChecklistTemplateStep.MeterId));
                Fk<ChecklistTemplateStep, ConfigListValue>(e, nameof(ChecklistTemplateStep.MeaningId));
                Fk<ChecklistTemplateStep, Role>(e, nameof(ChecklistTemplateStep.SignerRoleId));
                Fk<ChecklistTemplateStep, ConfigListValue>(e, nameof(ChecklistTemplateStep.FollowUpTypeId));
                Fk<ChecklistTemplateStep, AppUser>(e, nameof(ChecklistTemplateStep.RemovedBy));
            });
            Table<ChecklistTemplateSafetyItem>(modelBuilder, "checklist_template_safety_item", e =>
            {
                Fk<ChecklistTemplateSafetyItem, ChecklistTemplateVersion>(e, nameof(ChecklistTemplateSafetyItem.VersionId));
                Fk<ChecklistTemplateSafetyItem, ConfigListValue>(e, nameof(ChecklistTemplateSafetyItem.PpeValueId));
                Fk<ChecklistTemplateSafetyItem, PermitTemplate>(e, nameof(ChecklistTemplateSafetyItem.PermitTemplateId));
                Fk<ChecklistTemplateSafetyItem, DocumentRevision>(e, nameof(ChecklistTemplateSafetyItem.DocumentRevisionId));
                Fk<ChecklistTemplateSafetyItem, AppUser>(e, nameof(ChecklistTemplateSafetyItem.RemovedBy));
            });
            Table<ChecklistTemplateAttachment>(modelBuilder, "checklist_template_attachment", e =>
            {
                Fk<ChecklistTemplateAttachment, ChecklistTemplate>(e, nameof(ChecklistTemplateAttachment.TemplateId));
                Fk<ChecklistTemplateAttachment, ConfigListValue>(e, nameof(ChecklistTemplateAttachment.TypeValueId));
                Fk<ChecklistTemplateAttachment, AssetClass>(e, nameof(ChecklistTemplateAttachment.AssetClassId));
                Fk<ChecklistTemplateAttachment, Asset>(e, nameof(ChecklistTemplateAttachment.AssetId));
            });
            Table<WorkOrderTemplate>(modelBuilder, "work_order_template", e =>
            {
                e.Property(x => x.EstimatedHours).HasColumnType("numeric(9,2)");
                e.Property(x => x.RequiredQualificationTypeIds).HasColumnType("uuid[]");
                Fk<WorkOrderTemplate, ConfigListValue>(e, nameof(WorkOrderTemplate.TypeId));
                Fk<WorkOrderTemplate, ConfigListValue>(e, nameof(WorkOrderTemplate.PriorityId));
                Fk<WorkOrderTemplate, AssetClass>(e, nameof(WorkOrderTemplate.AssetClassId));
                Fk<WorkOrderTemplate, ChecklistTemplate>(e, nameof(WorkOrderTemplate.ChecklistTemplateId));
                Fk<WorkOrderTemplate, AppUser>(e, nameof(WorkOrderTemplate.RetiredBy));
            });
            Table<PermitTemplate>(modelBuilder, "permit_template", e =>
            {
                Fk<PermitTemplate, AppUser>(e, nameof(PermitTemplate.RetiredBy));
            });
            Table<WorkOrderStep>(modelBuilder, "work_order_step", e =>
            {
                e.Property(x => x.Choices).HasColumnType("jsonb");
                e.Property(x => x.NotifyRoleIds).HasColumnType("uuid[]");
                e.Property(x => x.NotifyUserIds).HasColumnType("uuid[]");
                e.Property(x => x.MinValue).HasColumnType("numeric");
                e.Property(x => x.MaxValue).HasColumnType("numeric");
                e.Property(x => x.ValueNumber).HasColumnType("numeric");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.WorkOrderAssetId, x.Sequence }).HasDatabaseName("ix_work_order_step_work_order_id");
                Fk<WorkOrderStep, WorkOrder>(e, nameof(WorkOrderStep.WorkOrderId));
                Fk<WorkOrderStep, WorkOrderAsset>(e, nameof(WorkOrderStep.WorkOrderAssetId));
                Fk<WorkOrderStep, ChecklistTemplateVersion>(e, nameof(WorkOrderStep.SourceVersionId));
                Fk<WorkOrderStep, ChecklistTemplateStep>(e, nameof(WorkOrderStep.SourceStepId));
                Fk<WorkOrderStep, AppUser>(e, nameof(WorkOrderStep.CompletedBy));
                Fk<WorkOrderStep, WorkOrder>(e, nameof(WorkOrderStep.FollowUpWorkOrderId));
            });
            Table<WorkOrderSafetyItem>(modelBuilder, "work_order_safety_item", e =>
            {
                Fk<WorkOrderSafetyItem, WorkOrder>(e, nameof(WorkOrderSafetyItem.WorkOrderId));
                Fk<WorkOrderSafetyItem, ChecklistTemplateSafetyItem>(e, nameof(WorkOrderSafetyItem.SourceItemId));
                Fk<WorkOrderSafetyItem, ConfigListValue>(e, nameof(WorkOrderSafetyItem.PpeValueId));
                Fk<WorkOrderSafetyItem, PermitTemplate>(e, nameof(WorkOrderSafetyItem.PermitTemplateId));
                Fk<WorkOrderSafetyItem, DocumentRevision>(e, nameof(WorkOrderSafetyItem.DocumentRevisionId));
                Fk<WorkOrderSafetyItem, AppUser>(e, nameof(WorkOrderSafetyItem.RemovedBy));
            });
            Table<WorkOrderOriginStep>(modelBuilder, "work_order_origin_step", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.ParentStepId }).IsUnique().HasDatabaseName(ChecklistValues.FollowUpPerStepKey);
                Fk<WorkOrderOriginStep, WorkOrder>(e, nameof(WorkOrderOriginStep.WorkOrderId));
                Fk<WorkOrderOriginStep, WorkOrder>(e, nameof(WorkOrderOriginStep.ParentWorkOrderId));
                Fk<WorkOrderOriginStep, WorkOrderStep>(e, nameof(WorkOrderOriginStep.ParentStepId));
            });
            Table<InspectionRecord>(modelBuilder, "inspection_record", e =>
            {
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<InspectionRecord, WorkOrder>(e, nameof(InspectionRecord.WorkOrderId));
                Fk<InspectionRecord, WorkOrderAsset>(e, nameof(InspectionRecord.WorkOrderAssetId));
                Fk<InspectionRecord, Asset>(e, nameof(InspectionRecord.AssetId));
                Fk<InspectionRecord, ChecklistTemplateVersion>(e, nameof(InspectionRecord.ChecklistVersionId));
                Fk<InspectionRecord, AppUser>(e, nameof(InspectionRecord.InspectorUserId));
                Fk<InspectionRecord, InspectionRecord>(e, nameof(InspectionRecord.SupersedesId));
                Fk<InspectionRecord, InspectionRecord>(e, nameof(InspectionRecord.SupersededBy));
            });
            Table<InspectionReading>(modelBuilder, "inspection_reading", e =>
            {
                e.Property(x => x.ValueNumber).HasColumnType("numeric");
                e.Property(x => x.ToleranceMin).HasColumnType("numeric");
                e.Property(x => x.ToleranceMax).HasColumnType("numeric");
                e.HasIndex(x => new { x.OrgId, x.RecordId, x.StepId }).IsUnique().HasDatabaseName("uq_inspection_reading_step");
                Fk<InspectionReading, InspectionRecord>(e, nameof(InspectionReading.RecordId));
                Fk<InspectionReading, WorkOrderStep>(e, nameof(InspectionReading.StepId));
            });
        }
    }
}
