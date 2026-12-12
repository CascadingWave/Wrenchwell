using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.failure_code (M041, Run 3 R6a fork F97; Functional Spec Closeout v1 sections 4 and 8.3; WOM-20): one code of a
    /// failure list. <see cref="Kind"/> observed_failure, cause, mechanism, failed_component, how_detected or remedy;
    /// <see cref="Code"/> (lower-case) and <see cref="Kind"/>, <see cref="AssetClassId"/> (null = generic) and
    /// <see cref="System"/> never change (WW003), the <see cref="Label"/> may. Retired with <see cref="Active"/> false, never
    /// deleted (WW002); a retired code stays on old orders. A system code (the starter "other") is never retired
    /// (ck_failure_code_system). Unique per organization, kind, class and code (<see cref="CloseoutValues.FailureCodeUnique"/>).
    /// Configuration, not a work order child.
    /// </summary>
    public partial class FailureCode : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Kind { get; set; } = default!;
        public string Code { get; set; } = default!;
        public string Label { get; set; } = default!;
        public Guid? AssetClassId { get; set; }
        public bool Active { get; set; } = true;
        public bool System { get; set; }
        public int SortOrder { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_closeout (M041, Run 3 R6a forks F92, F93, F96, F102; Functional Spec Closeout v1 sections 4, 6.1, 6.2
    /// and 9.1; WOM-28, WOM-29, WOM-18): one completion round of a work order (<see cref="RoundNo"/> unique per order; one
    /// live round per order, <see cref="CloseoutValues.LiveRoundIndex"/>). The completion content (order, round, level,
    /// completer, times, late reason, finding, texts, verification and self-certification reasons) never changes (WW003).
    /// <see cref="State"/> moves only along spec 6.1 (WW001; superseded is terminal); the signature, verifier, remote,
    /// return and exception columns are written once (WW003); the cost snapshot (<see cref="LaborCost"/>,
    /// <see cref="PartsCost"/> null = "Not available", <see cref="OtherCost"/>, <see cref="TotalCost"/> = labor + other (+
    /// parts once they carry a cost), <see cref="IncompleteCost"/>, <see cref="RateMissingCount"/>,
    /// <see cref="CostFrozenAt"/>) is written whole at the close and is frozen after it (WW003). The verifier is never the
    /// completer (ck_work_order_closeout_verifier). The signature ids name signatures whose subject is this round (keys
    /// checked at commit).
    /// <para>Sealed with the order (WW001). WRITE ORDER at WO14: write this row (state, verifier, signature ids, exception,
    /// cost snapshot) and insert the signature BEFORE the UPDATE that closes the order, in the same transaction (with EF: one
    /// SaveChanges for the round and the signature, then a second for the order). Nothing of the order may be written after
    /// the close in that transaction.</para>
    /// </summary>
    public partial class WorkOrderCloseout : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public int RoundNo { get; set; }

        /// <summary>The order's closeout level at completion (routine, breakdown, safety_critical, regulated_inspection).</summary>
        public string Level { get; set; } = default!;

        public Guid CompletedBy { get; set; }

        /// <summary>When the work was completed (occurred, user-entered); <see cref="CompletedRecordedAt"/> is the server clock.</summary>
        public DateTimeOffset CompletedAt { get; set; }

        public DateTimeOffset CompletedRecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }

        /// <summary>nothing_found or found (explicit, never null).</summary>
        public string Finding { get; set; } = default!;

        public string? WhatWasDone { get; set; }
        public string? CompletionNote { get; set; }

        /// <summary>none, self_certify, separate_verifier or remote_on_call (computed at V1).</summary>
        public string VerificationMode { get; set; } = CloseoutValues.ModeNone;

        public string? VerificationReason { get; set; }

        /// <summary>Required exactly when the mode is self_certify.</summary>
        public string? SelfCertReason { get; set; }

        public Guid? CompleterSignatureId { get; set; }
        public Guid? VerifierUserId { get; set; }
        public Guid? VerifierSignatureId { get; set; }
        public DateTimeOffset? VerifiedAt { get; set; }
        public DateTimeOffset? VerifiedRecordedAt { get; set; }

        /// <summary>A value of the config list "Remote verification method" (V3), with <see cref="RemoteAt"/>.</summary>
        public Guid? RemoteMethodId { get; set; }

        public DateTimeOffset? RemoteAt { get; set; }
        public string? ReturnReason { get; set; }
        public Guid? ReturnedBy { get; set; }
        public DateTimeOffset? ReturnedAt { get; set; }

        /// <summary>Null or creator_may_verify (F92), on a verification only.</summary>
        public string? ExceptionKind { get; set; }

        /// <summary>recorded, awaiting_verification, certified, verified, remote_verified, returned or superseded.</summary>
        public string State { get; set; } = CloseoutValues.StateRecorded;

        public DateTimeOffset? SupersededAt { get; set; }
        public decimal? LaborCost { get; set; }

        /// <summary>Null = "Not available" (never 0); excluded from the total in Run 3 (F96).</summary>
        public decimal? PartsCost { get; set; }

        public decimal? OtherCost { get; set; }
        public decimal? TotalCost { get; set; }
        public string Currency { get; set; } = CloseoutValues.Usd;
        public bool IncompleteCost { get; set; }

        /// <summary>Time entries without a rate when the snapshot was written ("n entries without a rate").</summary>
        public int? RateMissingCount { get; set; }

        public DateTimeOffset? CostFrozenAt { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_asset failure data (M041, F97; spec 4 and 8.2): one failure code per field, each of its own kind
    /// (tg_work_order_asset_failure_kind, 23514 ck_work_order_asset_failure_kind), and the "Other" text of each (1 to 200
    /// characters). Sealed with the order like the rest of the line.
    /// </summary>
    public partial class WorkOrderAsset
    {
        public Guid? ObservedFailureId { get; set; }
        public Guid? CauseId { get; set; }
        public Guid? MechanismId { get; set; }
        public Guid? FailedComponentId { get; set; }
        public Guid? HowDetectedId { get; set; }
        public Guid? RemedyId { get; set; }
        public string? ObservedFailureOtherText { get; set; }
        public string? CauseOtherText { get; set; }
        public string? MechanismOtherText { get; set; }
        public string? FailedComponentOtherText { get; set; }
        public string? HowDetectedOtherText { get; set; }
        public string? RemedyOtherText { get; set; }
    }

    /// <summary>
    /// app.work_order.sealed_regulated (M041, F91): the "sealed regulated" snapshot written at WO14 in the closing UPDATE
    /// (closeout level regulated_inspection or the type setting regulated, at close). Null on orders closed before M041:
    /// the freeze trigger then reads the live rule. Never changes while the order is closed.
    /// </summary>
    public partial class WorkOrder
    {
        public bool? SealedRegulated { get; set; }
    }

    /// <summary>
    /// app.work_order_status_event.implicit_start (M041, F99; spec 11): true on the started event performed implicitly by
    /// the first result or Mark complete (only on a start transition, ck_work_order_status_event_implicit_start).
    /// </summary>
    public partial class WorkOrderStatusEvent
    {
        public bool ImplicitStart { get; set; }
    }

    /// <summary>The CHECK values and key names of the M041 tables and columns.</summary>
    public static class CloseoutValues
    {
        public const string KindObservedFailure = "observed_failure";
        public const string KindCause = "cause";
        public const string KindMechanism = "mechanism";
        public const string KindFailedComponent = "failed_component";
        public const string KindHowDetected = "how_detected";
        public const string KindRemedy = "remedy";

        /// <summary>The six failure list kinds, in the order of spec 8.2.</summary>
        public static readonly string[] FailureKinds = [KindObservedFailure, KindCause, KindMechanism, KindFailedComponent, KindHowDetected, KindRemedy];

        /// <summary>The code of the system "Other" value of every failure list kind.</summary>
        public const string OtherCode = "other";

        public const string FindingNothingFound = "nothing_found";
        public const string FindingFound = "found";

        public const string ModeNone = "none";
        public const string ModeSelfCertify = "self_certify";
        public const string ModeSeparateVerifier = "separate_verifier";
        public const string ModeRemoteOnCall = "remote_on_call";

        public const string StateRecorded = "recorded";
        public const string StateAwaitingVerification = "awaiting_verification";
        public const string StateCertified = "certified";
        public const string StateVerified = "verified";
        public const string StateRemoteVerified = "remote_verified";
        public const string StateReturned = "returned";
        public const string StateSuperseded = "superseded";

        public const string ExceptionCreatorMayVerify = "creator_may_verify";
        public const string Usd = "USD";

        /// <summary>The unique key of a round number per order.</summary>
        public const string RoundUnique = "uq_work_order_closeout_round";

        /// <summary>The partial unique index of one live round per order (a returned or superseded round does not count).</summary>
        public const string LiveRoundIndex = "ux_work_order_closeout_live";

        /// <summary>The unique key of a failure code per organization, kind, class and code.</summary>
        public const string FailureCodeUnique = "uq_failure_code_code";

        /// <summary>The constraint name the failure-kind trigger reports (23514).</summary>
        public const string FailureKindCheck = "ck_work_order_asset_failure_kind";

        /// <summary>The CHECK that keeps the verifier apart from the completer.</summary>
        public const string VerifierCheck = "ck_work_order_closeout_verifier";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M041 tables and columns (hand-written, never in the generated files). Every property of the two new
    /// tables maps to the snake_case column of the same name; the key is (org_id, id); row_version is the concurrency token;
    /// created_at and updated_at take the database default. Also maps the failure columns of app.work_order_asset,
    /// app.work_order.sealed_regulated and app.work_order_status_event.implicit_start.
    /// </summary>
    public static class HandWrittenModelCloseout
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
            Table<FailureCode>(modelBuilder, "failure_code", e => Fk<FailureCode, AssetClass>(e, nameof(FailureCode.AssetClassId)));
            Table<WorkOrderCloseout>(modelBuilder, "work_order_closeout", e =>
            {
                e.Property(x => x.LaborCost).HasColumnType("numeric(14,2)");
                e.Property(x => x.PartsCost).HasColumnType("numeric(14,2)");
                e.Property(x => x.OtherCost).HasColumnType("numeric(14,2)");
                e.Property(x => x.TotalCost).HasColumnType("numeric(14,2)");
                e.Property(x => x.CompletedRecordedAt).HasDefaultValueSql("now()");
                Fk<WorkOrderCloseout, WorkOrder>(e, nameof(WorkOrderCloseout.WorkOrderId));
                Fk<WorkOrderCloseout, AppUser>(e, nameof(WorkOrderCloseout.CompletedBy));
                Fk<WorkOrderCloseout, AppUser>(e, nameof(WorkOrderCloseout.VerifierUserId));
                Fk<WorkOrderCloseout, AppUser>(e, nameof(WorkOrderCloseout.ReturnedBy));
                Fk<WorkOrderCloseout, ConfigListValue>(e, nameof(WorkOrderCloseout.RemoteMethodId));
            });

            // F97: the failure data of an asset line
            modelBuilder.Entity<WorkOrderAsset>(e =>
            {
                foreach (var k in new[] { "ObservedFailure", "Cause", "Mechanism", "FailedComponent", "HowDetected", "Remedy" })
                {
                    e.Property(k + "Id").HasColumnName(Snake(k) + "_id").HasColumnType("uuid");
                    e.Property(k + "OtherText").HasColumnName(Snake(k) + "_other_text").HasColumnType("text");
                    Fk<WorkOrderAsset, FailureCode>(e, k + "Id");
                }
            });

            // F91: the sealed-regulated snapshot of a closed order
            modelBuilder.Entity<WorkOrder>(e => e.Property(x => x.SealedRegulated).HasColumnName("sealed_regulated").HasColumnType("boolean"));

            // F99: the implicit start flag of a status event
            modelBuilder.Entity<WorkOrderStatusEvent>(e => e.Property(x => x.ImplicitStart).HasColumnName("implicit_start").HasColumnType("boolean"));
        }
    }
}
