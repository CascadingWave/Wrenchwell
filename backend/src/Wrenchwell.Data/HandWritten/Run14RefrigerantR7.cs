namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// Run 14 R7, M255 (REF-69; RR26, F1468): one staged line of an imported refrigerant history file. Pending until a person decides it once
    /// (accepted or rejected); an accepted row carries the leak-rate run of its acceptance and the recompute request of the series. The staged
    /// content is immutable (WW003), the row is never deleted.
    /// </summary>
    public class ImportedHistoryRow : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        public Guid Id { get; set; }

        public Guid BatchId { get; set; }

        public int RowNo { get; set; }

        public Guid SiteId { get; set; }

        public Guid ApplianceAssetId { get; set; }

        public DateOnly OccurredOn { get; set; }

        public DateTimeOffset? OccurredAt { get; set; }

        public decimal QuantityLb { get; set; }

        public string RefrigerantType { get; set; } = default!;

        public string ReasonCode { get; set; } = default!;

        public string? CylinderRef { get; set; }

        public string? SourceNote { get; set; }

        public string ActorKind { get; set; } = Run14RefrigerantR7Values.ActorImport;

        public Guid ImportedBy { get; set; }

        public DateTimeOffset ImportedAt { get; set; }

        public string State { get; set; } = Run14RefrigerantR7Values.Pending;

        public Guid? DecidedBy { get; set; }

        public DateTimeOffset? DecidedAt { get; set; }

        public string? DecisionReason { get; set; }

        public Guid? CalcRunId { get; set; }

        public Guid? RecomputeRequestId { get; set; }

        public string RowHash { get; set; } = default!;

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Run 14 R7, M256 (REF-69; F1472): the source of a recompute request that has no trigger run (an accepted imported history row).</summary>
    public partial class CalcRecomputeRequest
    {
        public string? SourceKind { get; set; }

        public Guid? SourceId { get; set; }
    }

    public static class Run14RefrigerantR7Values
    {
        public const string Pending = "pending";
        public const string Accepted = "accepted";
        public const string Rejected = "rejected";
        public const string ActorImport = "import";
        public const string HashUnique = "ux_imported_history_row_hash";
        public const string RecordType = "refrigerant_imported_history";
        public const string RecomputeSourceKind = "imported_history_row";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    internal static class HandWrittenModelRun14RefrigerantR7
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M256
            modelBuilder.Entity<CalcRecomputeRequest>(e =>
            {
                e.Property(x => x.SourceKind).HasColumnName("source_kind").HasColumnType("text");
                e.Property(x => x.SourceId).HasColumnName("source_id").HasColumnType("uuid");
                e.HasIndex(x => new { x.OrgId, x.SourceId }).IsUnique().HasDatabaseName("ux_calc_recompute_request_source").HasFilter("source_id IS NOT NULL");
            });

            // M255
            modelBuilder.Entity<ImportedHistoryRow>(e =>
            {
                e.ToTable("imported_history_row", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(ImportedHistoryRow).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.OccurredOn).HasColumnType("date");
                e.Property(x => x.QuantityLb).HasColumnType("numeric(14,4)");
                e.Property(x => x.ImportedAt).HasColumnType("timestamptz").HasDefaultValueSql("clock_timestamp()");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.ApplianceAssetId, x.RowHash }).IsUnique().HasDatabaseName("ux_imported_history_row_hash");
                e.HasIndex(x => new { x.OrgId, x.BatchId, x.RowNo }).IsUnique().HasDatabaseName("ux_imported_history_row_batch_row");
                e.HasIndex(x => new { x.OrgId, x.BatchId, x.State }).HasDatabaseName("ix_imported_history_row_batch_state");
                e.HasIndex(x => new { x.OrgId, x.ApplianceAssetId, x.State, x.OccurredOn }).HasDatabaseName("ix_imported_history_row_appliance_state");
                Fk<ImportedHistoryRow, ImportBatch>(e, nameof(ImportedHistoryRow.BatchId));
                Fk<ImportedHistoryRow, Site>(e, nameof(ImportedHistoryRow.SiteId));
                Fk<ImportedHistoryRow, Asset>(e, nameof(ImportedHistoryRow.ApplianceAssetId));
                Fk<ImportedHistoryRow, AppUser>(e, nameof(ImportedHistoryRow.ImportedBy));
                Fk<ImportedHistoryRow, AppUser>(e, nameof(ImportedHistoryRow.DecidedBy));
                Fk<ImportedHistoryRow, CalcRun>(e, nameof(ImportedHistoryRow.CalcRunId));
                Fk<ImportedHistoryRow, CalcRecomputeRequest>(e, nameof(ImportedHistoryRow.RecomputeRequestId));
            });
        }
    }
}
