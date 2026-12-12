using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.costing_cutover (M285; Run 16 R1, INV-14, RE1, RE2): one change of an organization's inventory costing method, written in the
    /// transaction of the second administrator's approval. The latest row (<see cref="EffectiveAt"/> DESC, <see cref="Id"/> DESC) names the
    /// method in force; no row means <see cref="Run16CostingValues.MethodAverage"/>. Append-only: ww_app holds SELECT and INSERT only; an
    /// UPDATE is refused (WW001), a DELETE too (WW002). <see cref="EffectiveAt"/> is the DB clock (set by tg_a_costing_cutover_stamp whatever
    /// the caller sends). One row per approved draft (23505 on <see cref="Run16CostingValues.CutoverDraftUnique"/>). <see cref="Method"/>
    /// differs from <see cref="PreviousMethod"/> (23514 <see cref="Run16CostingValues.CutoverMethodChangesCheck"/>). No updated_* or
    /// row_version columns, so this entity is not <see cref="IAuditColumns"/>: the writer sets <see cref="CreatedBy"/> itself.
    /// </summary>
    public class CostingCutover : ITenantOwned
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>average or fifo (the method from this cut-over on).</summary>
        public string Method { get; set; } = default!;

        /// <summary>average or fifo (the method before; never equal to <see cref="Method"/>).</summary>
        public string PreviousMethod { get; set; } = default!;

        /// <summary>Set by the database at insert (now()); never written by EF.</summary>
        public DateTimeOffset EffectiveAt { get; set; }

        /// <summary>The second administrator who approved the draft (FK app_user of the organization).</summary>
        public Guid ApprovedBy { get; set; }

        /// <summary>The rules.rule_set row (draft) that carried the approval; plain uuid, no cross-schema FK; unique per organization.</summary>
        public Guid DraftRuleSetId { get; set; }

        /// <summary>3 to 500 characters (trimmed).</summary>
        public string Reason { get; set; } = default!;

        /// <summary>Set by the database at insert (now()) when left at its default.</summary>
        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.part_cost_layer (M286; Run 16 R1, INV-14a): one FIFO cost layer of a part (organization-wide), consumed oldest first by
    /// <see cref="LayerSeq"/> (unique per part, <see cref="Run16CostingValues.LayerSeqUnique"/>). Only <see cref="RemainingQty"/>,
    /// <see cref="State"/> and the bookkeeping columns may change (WW001 <see cref="Run16CostingValues.LayerFrozenCheck"/>); a retired
    /// layer never changes. <see cref="RemainingQty"/> stays between 0 and <see cref="OriginalQty"/> (23514
    /// <see cref="Run16CostingValues.LayerRemainingCheck"/> -> 409 stock_changed_retry). Never deleted (WW002).
    /// </summary>
    public class PartCostLayer : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        public Guid PartId { get; set; }

        /// <summary>FK app.costing_cutover: the cut-over this layer belongs to.</summary>
        public Guid CutoverId { get; set; }

        /// <summary>FIFO order (from part_cost.next_layer_seq under the part_cost lock); 1 or more.</summary>
        public long LayerSeq { get; set; }

        /// <summary>cutover_opening, receive, opening, return or adjust (<see cref="Run16CostingValues"/>).</summary>
        public string SourceKind { get; set; } = default!;

        /// <summary>The ledger row that created the layer; null exactly for cutover_opening. One layer per ledger row.</summary>
        public Guid? SourceTransactionId { get; set; }

        /// <summary>Greater than 0 (numeric(18,4)).</summary>
        public decimal OriginalQty { get; set; }

        /// <summary>0 to <see cref="OriginalQty"/> (numeric(18,4)).</summary>
        public decimal RemainingQty { get; set; }

        /// <summary>USD per base unit (numeric(14,4)); null = unpriced.</summary>
        public decimal? UnitCostUsd { get; set; }

        /// <summary>open (remaining &gt; 0), exhausted (remaining = 0) or retired (final).</summary>
        public string State { get; set; } = Run16CostingValues.StateOpen;

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_cost_layer_consumption (M287; Run 16 R1, INV-14a, RE3): append-only split of a ledger row over the part's layers.
    /// <see cref="QuantityBase"/> &gt; 0 consumed, &lt; 0 restored by a reversal, never 0. <see cref="LayerId"/> null = an uncovered shortfall
    /// under a negative stock override. ww_app holds SELECT and INSERT only (UPDATE WW001, DELETE WW002). Not <see cref="IAuditColumns"/>: the
    /// writer sets <see cref="CreatedBy"/> itself.
    /// </summary>
    public class PartCostLayerConsumption : ITenantOwned
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        public Guid PartId { get; set; }

        /// <summary>FK (org_id, part_id, layer_id) to a layer of the same part; null = uncovered shortfall.</summary>
        public Guid? LayerId { get; set; }

        /// <summary>FK app.stock_transaction: the ledger row this consumption splits.</summary>
        public Guid TransactionId { get; set; }

        /// <summary>numeric(18,4), never 0.</summary>
        public decimal QuantityBase { get; set; }

        /// <summary>USD per base unit as consumed (numeric(14,4)); null = unpriced.</summary>
        public decimal? UnitCostUsd { get; set; }

        /// <summary>Set by the database at insert (now()) when left at its default.</summary>
        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.part_valuation (M288 view, security_invoker; Run 16 R1, INV-14c): one row per part_cost row, the one place reports read a valuation
    /// cost. Keyless and read-only. <see cref="ValuationUnitCostUsd"/> (M292, review OR2) is the priced open-layer value divided by the WHOLE
    /// open quantity when the organization's latest cut-over is fifo, the part has been opened under it and open quantity exists (unpriced
    /// layers count and carry no value, so on hand x unit cost is the priced open value; null when no open layer is priced); else the moving
    /// average.
    /// </summary>
    public class PartValuation : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid PartId { get; set; }

        /// <summary>average or fifo (the organization's latest cut-over; average when none).</summary>
        public string Method { get; set; } = default!;

        public decimal? AverageUnitCostUsd { get; set; }
        public decimal OpenQty { get; set; }
        public decimal OpenPricedQty { get; set; }
        public decimal OpenValueUsd { get; set; }
        public decimal? NextIssueUnitCostUsd { get; set; }
        public decimal? ValuationUnitCostUsd { get; set; }
    }

    /// <summary>M284 (Run 16 R1): the FIFO bookkeeping of a part, written only by the ledger post under the part_cost row lock.</summary>
    public partial class PartCost
    {
        /// <summary>FK app.costing_cutover: the cut-over this part's open layers belong to; null until the first posting after a switch to FIFO.</summary>
        public Guid? FifoCutoverId { get; set; }

        /// <summary>The layer_seq the next layer takes (then incremented); 1 or more (DB default 1).</summary>
        public long NextLayerSeq { get; set; } = 1;

        /// <summary>Quantity issued under a negative stock override that no layer covered (numeric(18,4), 0 or more).</summary>
        public decimal UncoveredQty { get; set; }

        /// <summary>Unit cost of the most recently consumed or created layer (numeric(14,4)); null if none.</summary>
        public decimal? LastLayerUnitCostUsd { get; set; }
    }

    /// <summary>M284 (Run 16 R1): the costing method the row was costed under.</summary>
    public partial class StockTransaction
    {
        /// <summary>average or fifo; null on rows posted before Run 16 (read as average).</summary>
        public string? CostingMethod { get; set; }
    }

    /// <summary>Values of M284 to M288 the services read.</summary>
    public static class Run16CostingValues
    {
        public const string MethodAverage = "average";
        public const string MethodFifo = "fifo";

        public const string SourceCutoverOpening = "cutover_opening";
        public const string SourceReceive = "receive";
        public const string SourceOpening = "opening";
        public const string SourceReturn = "return";
        public const string SourceAdjust = "adjust";

        public const string StateOpen = "open";
        public const string StateExhausted = "exhausted";
        public const string StateRetired = "retired";

        public const string CostingCutoverRecordType = "costing_cutover";
        public const string PartCostLayerRecordType = "part_cost_layer";
        public const string PartCostLayerConsumptionRecordType = "part_cost_layer_consumption";

        /// <summary>One cut-over per approved draft (23505 -> 409 draft_not_pending).</summary>
        public const string CutoverDraftUnique = "uq_costing_cutover_draft_rule_set";

        /// <summary>method &lt;&gt; previous_method (23514).</summary>
        public const string CutoverMethodChangesCheck = "ck_costing_cutover_method_changes";

        /// <summary>The method in force: latest cut-over of the organization.</summary>
        public const string CutoverLatestIndex = "ix_costing_cutover_latest";

        /// <summary>One layer_seq per part (23505).</summary>
        public const string LayerSeqUnique = "uq_part_cost_layer_seq";

        /// <summary>remaining_qty &lt;= original_qty (23514; the column CHECK part_cost_layer_remaining_qty_check guards &gt;= 0).</summary>
        public const string LayerRemainingCheck = "ck_part_cost_layer_remaining";
        public const string LayerRemainingNonNegativeCheck = "part_cost_layer_remaining_qty_check";

        public const string LayerStateOpenCheck = "ck_part_cost_layer_state_open";
        public const string LayerStateExhaustedCheck = "ck_part_cost_layer_state_exhausted";
        public const string LayerSourceCheck = "ck_part_cost_layer_source";

        /// <summary>WW001 from tg_a_part_cost_layer_rules: only remaining_qty and state move; a retired layer is final.</summary>
        public const string LayerFrozenCheck = "ck_part_cost_layer_frozen";

        /// <summary>The open layers of a part, oldest first.</summary>
        public const string LayerOpenIndex = "ix_part_cost_layer_open";

        /// <summary>One layer per ledger row (23505).</summary>
        public const string LayerSourceTransactionUnique = "ux_part_cost_layer_source_transaction_id";

        /// <summary>One opening layer per part and cut-over (23505).</summary>
        public const string LayerCutoverOpeningUnique = "ux_part_cost_layer_cutover_opening";

        /// <summary>part_cost.uncovered_qty &gt;= 0 (23514).</summary>
        public const string PartCostUncoveredCheck = "part_cost_uncovered_qty_check";

        public const string StockTransactionCostingMethodCheck = "ck_stock_transaction_costing_method";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Run 16 R1: the M285 to M287 tables, the M288 view (keyless, read-only) and the M284 columns on part_cost and stock_transaction
    /// (hand-written). Runs after <see cref="HandWrittenModelRun5Inventory"/>, whose reflection mapping already names the partial-class
    /// properties of <see cref="PartCost"/> and <see cref="StockTransaction"/>; the column names and types are restated here. Every numeric is
    /// decimal. effective_at and created_at default from the database (now()); updated_at is set by tg_bump_row_version.
    /// </summary>
    internal static class HandWrittenModelRun16Costing
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CostingCutover>(e =>
            {
                e.ToTable("costing_cutover", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(CostingCutover).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                // the DB clock: never sent by EF (tg_a_costing_cutover_stamp overrides any value anyway)
                e.Property(x => x.EffectiveAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAdd()
                    .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.DraftRuleSetId }).IsUnique().HasDatabaseName(Run16CostingValues.CutoverDraftUnique);
                Fk<CostingCutover, AppUser>(e, nameof(CostingCutover.ApprovedBy));
            });
            modelBuilder.Entity<PartCostLayer>(e =>
            {
                e.ToTable("part_cost_layer", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(PartCostLayer).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.OriginalQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.RemainingQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.UnitCostUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.PartId, x.LayerSeq }).IsUnique().HasDatabaseName(Run16CostingValues.LayerSeqUnique);
                Fk<PartCostLayer, Part>(e, nameof(PartCostLayer.PartId));
                Fk<PartCostLayer, CostingCutover>(e, nameof(PartCostLayer.CutoverId));
                Fk<PartCostLayer, StockTransaction>(e, nameof(PartCostLayer.SourceTransactionId));
            });
            modelBuilder.Entity<PartCostLayerConsumption>(e =>
            {
                e.ToTable("part_cost_layer_consumption", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(PartCostLayerConsumption).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.QuantityBase).HasColumnType("numeric(18,4)");
                e.Property(x => x.UnitCostUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<PartCostLayerConsumption, Part>(e, nameof(PartCostLayerConsumption.PartId));
                // the database key is (org_id, part_id, layer_id) -> part_cost_layer (org_id, part_id, id); EF states the id part
                Fk<PartCostLayerConsumption, PartCostLayer>(e, nameof(PartCostLayerConsumption.LayerId));
                Fk<PartCostLayerConsumption, StockTransaction>(e, nameof(PartCostLayerConsumption.TransactionId));
            });
            modelBuilder.Entity<PartValuation>(e =>
            {
                e.HasNoKey();
                e.ToView("part_valuation", "app");
                foreach (var p in typeof(PartValuation).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.AverageUnitCostUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.OpenQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.OpenPricedQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.OpenValueUsd).HasColumnType("numeric");
                e.Property(x => x.NextIssueUnitCostUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.ValuationUnitCostUsd).HasColumnType("numeric");
            });

            // M284 columns (the Run 5 mappings map every property by its snake_case name; restated with types here)
            modelBuilder.Entity<PartCost>(e =>
            {
                e.Property(x => x.FifoCutoverId).HasColumnName("fifo_cutover_id").HasColumnType("uuid");
                e.Property(x => x.NextLayerSeq).HasColumnName("next_layer_seq").HasColumnType("bigint");
                e.Property(x => x.UncoveredQty).HasColumnName("uncovered_qty").HasColumnType("numeric(18,4)");
                e.Property(x => x.LastLayerUnitCostUsd).HasColumnName("last_layer_unit_cost_usd").HasColumnType("numeric(14,4)");
                Fk<PartCost, CostingCutover>(e, nameof(PartCost.FifoCutoverId));
            });
            modelBuilder.Entity<StockTransaction>(e =>
                e.Property(x => x.CostingMethod).HasColumnName("costing_method").HasColumnType("text"));
        }
    }
}
