using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// Run 9 R1, M084 (PEN-06, PEN-08-AC4; Addendum D2, D3): parameter values of one calculation name and version with a citation and
    /// effective dates. <see cref="Parameters"/> is JSON object text whose values are all strings (decimals with their declared scale).
    /// draft &gt; approved | withdrawn; approved &gt; superseded (effective_to set by the next approval). Approved and superseded sets of one
    /// code never overlap (WW001 <see cref="Run9Values.ParameterSetOverlap"/>). Never deleted.
    /// </summary>
    public partial class CalcParameterSet : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string CalculationName { get; set; } = default!;
        public int CalculationVersion { get; set; }
        public int SetVersion { get; set; }
        public string Parameters { get; set; } = "{}";
        public string Citation { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public string Status { get; set; } = "draft";
        public string? PackCode { get; set; }
        public Guid? SupersedesId { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// Run 9 R1, M084 (PEN-06, PEN-07, PEN-09): one stored calculation run, append-only (never updated or deleted by any role).
    /// <see cref="Inputs"/> and <see cref="Results"/> are JSON object text of strings; <see cref="PriorRunIds"/> are the exact prior
    /// runs a series calculation used; <see cref="RootRunId"/> is the first run of a correction chain (itself for a first run).
    /// </summary>
    public partial class CalcRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? SiteId { get; set; }
        public string CalculationName { get; set; } = default!;
        public int CalculationVersion { get; set; }
        public Guid ParameterSetId { get; set; }
        public string Inputs { get; set; } = "{}";
        public string Results { get; set; } = "{}";
        public Guid[] PriorRunIds { get; set; } = [];
        public string[] EmittedEvents { get; set; } = [];
        public DateOnly AsOfDate { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public string ActorKind { get; set; } = default!;
        public string? SubjectKind { get; set; }
        public Guid? SubjectId { get; set; }
        public string? SeriesKey { get; set; }
        public string InputHash { get; set; } = default!;
        public string ResultHash { get; set; } = default!;
        public short ChainDepth { get; set; }
        public Guid RootRunId { get; set; }
        public Guid? SupersedesRunId { get; set; }
        public string? CorrectionReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Run 9 R1, M084 (PEN-09): the recompute queue (operational scratch): one request per late trigger run.</summary>
    public partial class CalcRecomputeRequest : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? TriggerRunId { get; set; } // Run 14 R7 (M256, F1472): null for a request of a source (an accepted imported history row)
        public string CalculationName { get; set; } = default!;
        public string SeriesKey { get; set; } = default!;
        public string State { get; set; } = "pending";
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public DateTimeOffset? DoneAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Run 9 schema values: constraint and index names the services translate into problem codes.</summary>
    public static partial class Run9Values
    {
        public const string ParameterSetOverlap = "ck_calc_parameter_set_overlap";
        public const string ParameterSetFrozen = "ck_calc_parameter_set_frozen";
        public const string ParameterSetVersionUnique = "ux_calc_parameter_set_version";
        public const string RunSupersedesUnique = "ux_calc_run_supersedes";
        public const string RecomputeTriggerUnique = "ux_calc_recompute_request_trigger";
    }

    public static class HandWrittenModelRun9Calculations
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CalcParameterSet>(e =>
            {
                e.ToTable("calc_parameter_set", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.Code).HasColumnName("code").HasColumnType("text");
                e.Property(x => x.CalculationName).HasColumnName("calculation_name").HasColumnType("text");
                e.Property(x => x.CalculationVersion).HasColumnName("calculation_version").HasColumnType("integer");
                e.Property(x => x.SetVersion).HasColumnName("set_version").HasColumnType("integer");
                e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType("jsonb");
                e.Property(x => x.Citation).HasColumnName("citation").HasColumnType("text");
                e.Property(x => x.EffectiveFrom).HasColumnName("effective_from").HasColumnType("date");
                e.Property(x => x.EffectiveTo).HasColumnName("effective_to").HasColumnType("date");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.PackCode).HasColumnName("pack_code").HasColumnType("text");
                e.Property(x => x.SupersedesId).HasColumnName("supersedes_id").HasColumnType("uuid");
                e.Property(x => x.ApprovedBy).HasColumnName("approved_by").HasColumnType("uuid");
                e.Property(x => x.ApprovedAt).HasColumnName("approved_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.Code, x.SetVersion }).IsUnique().HasDatabaseName(Run9Values.ParameterSetVersionUnique);
            });
            modelBuilder.Entity<CalcRun>(e =>
            {
                e.ToTable("calc_run", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.CalculationName).HasColumnName("calculation_name").HasColumnType("text");
                e.Property(x => x.CalculationVersion).HasColumnName("calculation_version").HasColumnType("integer");
                e.Property(x => x.ParameterSetId).HasColumnName("parameter_set_id").HasColumnType("uuid");
                e.Property(x => x.Inputs).HasColumnName("inputs").HasColumnType("jsonb");
                e.Property(x => x.Results).HasColumnName("results").HasColumnType("jsonb");
                e.Property(x => x.PriorRunIds).HasColumnName("prior_run_ids").HasColumnType("uuid[]");
                e.Property(x => x.EmittedEvents).HasColumnName("emitted_events").HasColumnType("text[]");
                e.Property(x => x.AsOfDate).HasColumnName("as_of_date").HasColumnType("date");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.ActorKind).HasColumnName("actor_kind").HasColumnType("text");
                e.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasColumnType("text");
                e.Property(x => x.SubjectId).HasColumnName("subject_id").HasColumnType("uuid");
                e.Property(x => x.SeriesKey).HasColumnName("series_key").HasColumnType("text");
                e.Property(x => x.InputHash).HasColumnName("input_hash").HasColumnType("text");
                e.Property(x => x.ResultHash).HasColumnName("result_hash").HasColumnType("text");
                e.Property(x => x.ChainDepth).HasColumnName("chain_depth").HasColumnType("smallint");
                e.Property(x => x.RootRunId).HasColumnName("root_run_id").HasColumnType("uuid");
                e.Property(x => x.SupersedesRunId).HasColumnName("supersedes_run_id").HasColumnType("uuid");
                e.Property(x => x.CorrectionReason).HasColumnName("correction_reason").HasColumnType("text");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.SupersedesRunId }).IsUnique().HasDatabaseName(Run9Values.RunSupersedesUnique).HasFilter("supersedes_run_id IS NOT NULL");
                e.HasOne<CalcParameterSet>().WithMany().HasForeignKey(x => new { x.OrgId, x.ParameterSetId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<CalcRecomputeRequest>(e =>
            {
                e.ToTable("calc_recompute_request", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.TriggerRunId).HasColumnName("trigger_run_id").HasColumnType("uuid");
                e.Property(x => x.CalculationName).HasColumnName("calculation_name").HasColumnType("text");
                e.Property(x => x.SeriesKey).HasColumnName("series_key").HasColumnType("text");
                e.Property(x => x.State).HasColumnName("state").HasColumnType("text");
                e.Property(x => x.Attempts).HasColumnName("attempts").HasColumnType("integer");
                e.Property(x => x.LastError).HasColumnName("last_error").HasColumnType("text");
                e.Property(x => x.DoneAt).HasColumnName("done_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.TriggerRunId }).IsUnique().HasDatabaseName(Run9Values.RecomputeTriggerUnique);
            });
        }
    }
}
