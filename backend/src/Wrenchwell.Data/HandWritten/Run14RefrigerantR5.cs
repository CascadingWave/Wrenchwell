namespace Wrenchwell.Data.Entities
{
    /// <summary>M243 (REF-58, RR22): the action a disposal or retire decision was recorded for. Every Run 13 row is a disposal decision
    /// (the constant default). The guards of an action read the decisions of THAT action only, so a kept_open retire decision never decides
    /// a later disposal's blocker. One decision per blocker and action (<see cref="Run13FleetValues.DecisionBlockerUnique"/>, same name).</summary>
    public partial class AssetDisposalDecision
    {
        /// <summary><see cref="Run14RefrigerantR5Values.ForActions"/>; default dispose (the as-built Run 13 path).</summary>
        public string ForAction { get; set; } = Run14RefrigerantR5Values.ForActionDispose;
    }

    /// <summary>Values and constraint names of M243 and M244 the services read. Run 14 R5 adds no table: its structures are pack record
    /// types, entries, layouts, PM definitions, flags, clock templates, lists and classes (spec 2.1).</summary>
    public static class Run14RefrigerantR5Values
    {
        public const string ForActionRetire = "retire";
        public const string ForActionDispose = "dispose";
        public static readonly string[] ForActions = [ForActionRetire, ForActionDispose];

        /// <summary>The new blocker kind of M243: an open regulated PM cycle of the asset (guard open_regulated_pm_cycle).</summary>
        public const string BlockerPmCycle = "pm_cycle";

        /// <summary>The M212 kinds plus <see cref="BlockerPmCycle"/>.</summary>
        public static readonly string[] BlockerKinds = [.. Run13FleetValues.BlockerKinds, BlockerPmCycle];

        /// <summary>The new decision of M243: the clock or PM cycle keeps running across a reversible retire (retire only).</summary>
        public const string DecisionKeptOpen = "kept_open";

        /// <summary>The M212 decisions plus <see cref="DecisionKeptOpen"/>.</summary>
        public static readonly string[] Decisions = [.. Run13FleetValues.Decisions, DecisionKeptOpen];

        /// <summary>23514: a for_action other than retire or dispose.</summary>
        public const string ForActionCheck = "ck_asset_disposal_decision_for_action";

        /// <summary>23514: kept_open on a disposal decision, or about an out-of-service episode or order.</summary>
        public const string KeptOpenCheck = "ck_asset_disposal_decision_kept_open";

        /// <summary>23514: an unknown blocker kind (M212 name, list restated by M243).</summary>
        public const string BlockerKindCheck = "asset_disposal_decision_blocker_kind_check";

        /// <summary>23514: an unknown decision (M212 name, list restated by M243).</summary>
        public const string DecisionCheck = "asset_disposal_decision_decision_check";

        /// <summary>M244: review tasks by subject in any state (the widened regulated-clock guard and the clocks panels).</summary>
        public const string ReviewTaskSubjectIndex = "ix_review_task_subject";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R5: the M243 column on app.asset_disposal_decision and the M244 index on app.review_task (hand-written; no new
    /// table in R5). The decision's column name comes from the M212 reflection mapping (snake_case); the type is stated here.</summary>
    internal static class HandWrittenModelRun14RefrigerantR5
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            // M243
            modelBuilder.Entity<AssetDisposalDecision>(e => e.Property(x => x.ForAction).HasColumnName("for_action").HasColumnType("text"));

            // M244
            modelBuilder.Entity<ReviewTask>(e => e.HasIndex(x => new { x.OrgId, x.SubjectKind, x.SubjectId })
                .HasDatabaseName(Run14RefrigerantR5Values.ReviewTaskSubjectIndex).HasFilter("subject_id IS NOT NULL"));
        }
    }
}
