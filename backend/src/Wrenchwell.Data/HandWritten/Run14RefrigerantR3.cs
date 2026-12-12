namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M232 (RR12, F1332, F1335): the R3 columns of app.clock_template_version. The version stays frozen once published (the M046 frozen trigger
    /// diffs every column but effective_to). No length, cap or filter value is a literal here: they are template content.
    /// </summary>
    public partial class ClockTemplateVersion
    {
        /// <summary>jsonb object: payload keys (dotted paths) the pause event must equal; only with <see cref="PauseEventCode"/>; null = every event of the code.</summary>
        public string? PauseEventFilter { get; set; }

        /// <summary>jsonb object: payload keys (dotted paths) the resume event must equal; only with <see cref="ResumeEventCode"/>.</summary>
        public string? ResumeEventFilter { get; set; }

        /// <summary>The shutdown variant length in the version's unit (greater than 0); field only in R3 (REF-40 in R4 adds the action).</summary>
        public int? VariantLength { get; set; }

        /// <summary>A cap counted in months (greater than 0), capped versions only; a capped version has exactly one of CapDays and CapMonths.</summary>
        public int? CapMonths { get; set; }

        /// <summary><see cref="Run14RefrigerantR3Values.LengthAnchors"/>: what the length counts from; null keeps the as-built reading of CapAnchor.</summary>
        public string? LengthAnchor { get; set; }
    }

    /// <summary>
    /// app.calc_selftest_run (M233; REF-26; RR10, F1328): one run of the shipped test vectors for the customer. Never updated or deleted
    /// (WW001). ran_at is the database clock (set by the stamp trigger). A person only (actor_kind human).
    /// </summary>
    public class CalcSelftestRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>The person who ran it.</summary>
        public Guid RunBy { get; set; }

        /// <summary>Always human.</summary>
        public string ActorKind { get; set; } = Run14RefrigerantValues.ActorHuman;

        /// <summary>The database clock (set by the stamp trigger).</summary>
        public DateTimeOffset? RanAt { get; set; }

        public string EngineVersion { get; set; } = default!;

        public string VectorSetVersion { get; set; } = default!;

        /// <summary>sha256 hex of the canonical vector set.</summary>
        public string VectorSetHash { get; set; } = default!;

        /// <summary><see cref="Run14RefrigerantR3Values.VectorStatuses"/>.</summary>
        public string VectorStatus { get; set; } = default!;

        public int CasesTotal { get; set; }

        public int CasesPassed { get; set; }

        public int CasesFailed { get; set; }

        /// <summary><see cref="Run14RefrigerantR3Values.SelftestOutcomes"/>; passed exactly when no case failed and there is no failure reason.</summary>
        public string Outcome { get; set; } = default!;

        /// <summary>For example vector_set_changed; only on a failed run.</summary>
        public string? FailureReason { get; set; }

        /// <summary>sha256 hex of the results.</summary>
        public string ResultHash { get; set; } = default!;

        /// <summary>JSON array text: one object per case, values strings (or one nested object of strings); at most 256 KB.</summary>
        public string Results { get; set; } = "[]";

        /// <summary>Replay key: one row per client operation.</summary>
        public Guid? OperationId { get; set; }

        /// <summary>The platform.pack_content_version the vectors came from.</summary>
        public Guid? PackContentVersionId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.refrigerant_restatement (M234; REF-24; F1323, F1326, F1352): one (old run, new run) supersession pair of an appliance's leak-rate
    /// series. Never updated or deleted (WW001). The unique pair is the notice's idempotency claim. Rates are exact decimal text (never a float).
    /// </summary>
    public class RefrigerantRestatement : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>The PEN-09 request that produced the pair; null only for a catch_up or content trigger.</summary>
        public Guid? RecomputeRequestId { get; set; }

        public Guid ApplianceAssetId { get; set; }

        public Guid SiteId { get; set; }

        /// <summary>The superseded run.</summary>
        public Guid OldRunId { get; set; }

        /// <summary>The run that supersedes <see cref="OldRunId"/> (same calculation, series appliance:&lt;asset id&gt;).</summary>
        public Guid NewRunId { get; set; }

        /// <summary><see cref="Run14RefrigerantR3Values.ResultStates"/>.</summary>
        public string OldState { get; set; } = default!;

        /// <summary><see cref="Run14RefrigerantR3Values.ResultStates"/>.</summary>
        public string NewState { get; set; } = default!;

        /// <summary>Exact decimal text (rate_percent_exact), null when the state has no number.</summary>
        public string? OldRateExact { get; set; }

        public string? NewRateExact { get; set; }

        /// <summary>Equals OldState != NewState (checked).</summary>
        public bool StatusChanged { get; set; }

        /// <summary><see cref="Run14RefrigerantR3Values.RestatementTriggers"/>.</summary>
        public string TriggerKind { get; set; } = default!;

        /// <summary>The row that caused the restatement (polymorphic, no FK).</summary>
        public Guid? TriggerRef { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values and constraint names of M232 to M234 the services read.</summary>
    public static class Run14RefrigerantR3Values
    {
        public const string LengthAnchorStart = "start";
        public const string LengthAnchorSecondInput = "second_input";
        public static readonly string[] LengthAnchors = [LengthAnchorStart, LengthAnchorSecondInput];

        public const string VectorDraft = "draft";
        public const string VectorReviewed = "reviewed";
        public static readonly string[] VectorStatuses = [VectorDraft, VectorReviewed];

        public const string SelftestPassed = "passed";
        public const string SelftestFailed = "failed";
        public static readonly string[] SelftestOutcomes = [SelftestPassed, SelftestFailed];
        public const string FailureVectorSetChanged = "vector_set_changed";

        /// <summary>The results text cap of ck_calc_selftest_run_results (bytes).</summary>
        public const int SelftestResultsMaxBytes = 262144;

        public const string StateExceeds = "exceeds";
        public const string StateDoesNotExceed = "does_not_exceed";
        public const string StateUnknown = "unknown";
        public const string StateNeedsReview = "needs_review";
        public const string StateNotRequired = "not_required";
        public const string StateProvisionalExceeds = "provisional_exceeds";
        public static readonly string[] ResultStates = [StateExceeds, StateDoesNotExceed, StateUnknown, StateNeedsReview, StateNotRequired, StateProvisionalExceeds];

        public const string TriggerLateEntry = "late_entry";
        public const string TriggerChargeCorrection = "charge_correction";
        public const string TriggerReversal = "reversal";
        public const string TriggerCatchUp = "catch_up";
        public const string TriggerContent = "content";
        public static readonly string[] RestatementTriggers = [TriggerLateEntry, TriggerChargeCorrection, TriggerReversal, TriggerCatchUp, TriggerContent];

        /// <summary>23514: a capped version without exactly one cap (days or months).</summary>
        public const string CappedCheck = "ck_clock_template_version_capped";

        /// <summary>23514: a pause or resume filter without its event code.</summary>
        public const string PauseFiltersCheck = "ck_clock_template_version_pause_filters";

        /// <summary>23514: the self-test outcome disagrees with the failed count or failure reason.</summary>
        public const string SelftestOutcomeCheck = "ck_calc_selftest_run_outcome";

        /// <summary>23514: the self-test results are not an array of string-valued case objects, or exceed the cap.</summary>
        public const string SelftestResultsCheck = "ck_calc_selftest_run_results";

        /// <summary>23505: a replayed self-test operation (answer the existing row).</summary>
        public const string SelftestOperationUnique = "ux_calc_selftest_run_operation";

        /// <summary>23505: the pair is already recorded (the notice was already claimed).</summary>
        public const string RestatementPairUnique = "ux_refrigerant_restatement_pair";

        /// <summary>23514: the new run does not supersede the old run of the same calculation in the appliance's series.</summary>
        public const string RestatementPairRunsCheck = "ck_refrigerant_restatement_pair_runs";

        public const string SelftestEntityType = "calc_selftest_run";
        public const string RestatementEntityType = "refrigerant_restatement";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R3: the M232 clock_template_version columns and the M233 and M234 tables (hand-written). Every property maps to the
    /// snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun14RefrigerantR3
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        private static void Common<T>(EntityTypeBuilder<T> e, string table)
            where T : class
        {
            e.ToTable(table, "app");
            e.HasKey("OrgId", "Id");
            foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
            e.Property("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property("RowVersion").IsConcurrencyToken();
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M232: clock_template_version maps its new columns explicitly
            modelBuilder.Entity<ClockTemplateVersion>(e =>
            {
                e.Property(x => x.PauseEventFilter).HasColumnName("pause_event_filter").HasColumnType("jsonb");
                e.Property(x => x.ResumeEventFilter).HasColumnName("resume_event_filter").HasColumnType("jsonb");
                e.Property(x => x.VariantLength).HasColumnName("variant_length").HasColumnType("integer");
                e.Property(x => x.CapMonths).HasColumnName("cap_months").HasColumnType("integer");
                e.Property(x => x.LengthAnchor).HasColumnName("length_anchor").HasColumnType("text");
            });

            // M233
            modelBuilder.Entity<CalcSelftestRun>(e =>
            {
                Common(e, "calc_selftest_run");
                e.Property(x => x.RanAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.Results).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.OperationId }).IsUnique().HasDatabaseName(Run14RefrigerantR3Values.SelftestOperationUnique).HasFilter("operation_id IS NOT NULL");
                Fk<CalcSelftestRun, AppUser>(e, nameof(CalcSelftestRun.RunBy));
                e.HasOne<PackContentVersion>().WithMany().HasForeignKey(x => x.PackContentVersionId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.NoAction);
            });

            // M234
            modelBuilder.Entity<RefrigerantRestatement>(e =>
            {
                Common(e, "refrigerant_restatement");
                e.HasIndex(x => new { x.OrgId, x.OldRunId, x.NewRunId }).IsUnique().HasDatabaseName(Run14RefrigerantR3Values.RestatementPairUnique);
                Fk<RefrigerantRestatement, CalcRecomputeRequest>(e, nameof(RefrigerantRestatement.RecomputeRequestId));
                Fk<RefrigerantRestatement, Asset>(e, nameof(RefrigerantRestatement.ApplianceAssetId));
                Fk<RefrigerantRestatement, Site>(e, nameof(RefrigerantRestatement.SiteId));
                Fk<RefrigerantRestatement, CalcRun>(e, nameof(RefrigerantRestatement.OldRunId));
                Fk<RefrigerantRestatement, CalcRun>(e, nameof(RefrigerantRestatement.NewRunId));
            });
        }
    }
}
