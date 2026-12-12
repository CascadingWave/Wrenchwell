using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.vendor_invoice (M289; Run 16 R2, INV-25, INV-25a, INV-25c, RE5, RE6): a vendor invoice recorded against a purchase order,
    /// information only (no matching, payment, accounting entry, stock or posted cost change; USD only). Never edited: only the void
    /// (<see cref="State"/> recorded -&gt; voided with <see cref="VoidedBy"/> and <see cref="VoidReason"/>, once, final) and the document
    /// (<see cref="FileObjectId"/> null -&gt; value, once) are written, with the bookkeeping columns (WW001 from tg_a_vendor_invoice_rules:
    /// <see cref="Run16InvoiceValues.VoidedFinalCheck"/>, <see cref="Run16InvoiceValues.FileOnceCheck"/>,
    /// <see cref="Run16InvoiceValues.FrozenCheck"/>). <see cref="VendorId"/> must equal the PO's vendor at insert (WW001
    /// <see cref="Run16InvoiceValues.VendorCheck"/>). <see cref="CreatedAt"/> and <see cref="VoidedAt"/> are the DB clock (set by the triggers
    /// whatever EF sends; EF never writes them and reads them back). <see cref="InvoiceNumberKey"/> is a generated column (never written).
    /// Unique per vendor among recorded invoices on <see cref="InvoiceNumberKey"/> (23505 <see cref="Run16InvoiceValues.NumberUnique"/>);
    /// <see cref="IdempotencyKey"/> unique per organization (23505 <see cref="Run16InvoiceValues.IdempotencyUnique"/>). Never deleted (WW002).
    /// </summary>
    public class VendorInvoice : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>FK app.purchase_order (immutable).</summary>
        public Guid PurchaseOrderId { get; set; }

        /// <summary>FK app.vendor: the PO's vendor (snapshot; equality enforced by trigger at insert; immutable).</summary>
        public Guid VendorId { get; set; }

        /// <summary>1 to 60 characters (trimmed); immutable.</summary>
        public string InvoiceNumber { get; set; } = default!;

        /// <summary>Generated: lower(btrim(invoice_number)); read-only.</summary>
        public string InvoiceNumberKey { get; set; } = default!;

        public DateOnly InvoiceDate { get; set; }

        /// <summary>Not before <see cref="InvoiceDate"/>.</summary>
        public DateOnly? ReceivedOn { get; set; }

        /// <summary>Not before <see cref="InvoiceDate"/>.</summary>
        public DateOnly? DueDate { get; set; }

        /// <summary>numeric(14,2), 0 or more.</summary>
        public decimal GoodsTotalUsd { get; set; }

        /// <summary>Freight and other lines; numeric(14,2), 0 or more.</summary>
        public decimal OtherTotalUsd { get; set; }

        /// <summary>numeric(14,2), 0 or more.</summary>
        public decimal TaxTotalUsd { get; set; }

        /// <summary>numeric(14,2), greater than 0; equals goods + other + tax (<see cref="Run16InvoiceValues.TotalsCheck"/>).</summary>
        public decimal TotalUsd { get; set; }

        /// <summary>1 to 500 characters (trimmed) or null.</summary>
        public string? Note { get; set; }

        /// <summary>FK app.file_object: the invoice document; set once, never replaced or cleared.</summary>
        public Guid? FileObjectId { get; set; }

        /// <summary>recorded or voided (<see cref="Run16InvoiceValues"/>).</summary>
        public string State { get; set; } = Run16InvoiceValues.StateRecorded;

        /// <summary>DB clock: stamped by the rules trigger when the state flips to voided; never written by EF.</summary>
        public DateTimeOffset? VoidedAt { get; set; }

        /// <summary>FK app.app_user; set with the void.</summary>
        public Guid? VoidedBy { get; set; }

        /// <summary>3 to 300 characters (trimmed); set with the void.</summary>
        public string? VoidReason { get; set; }

        /// <summary>1 to 220 characters; unique per organization (replay).</summary>
        public string IdempotencyKey { get; set; } = default!;

        /// <summary>DB clock (the legal recorded-at): stamped by tg_b_vendor_invoice_insert; never written by EF.</summary>
        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.vendor_invoice_line (M290; Run 16 R2, INV-25): one immutable line of a vendor invoice. ww_app holds SELECT and INSERT only (UPDATE
    /// WW001, DELETE WW002). <see cref="PurchaseOrderLineId"/> must be a line of the invoice's PO (WW001
    /// <see cref="Run16InvoiceValues.LineOrderLineCheck"/>); no line on a voided invoice (WW001 <see cref="Run16InvoiceValues.LineInvoiceVoidedCheck"/>).
    /// <see cref="CreatedAt"/> is the DB clock. Not <see cref="IAuditColumns"/> (no updated_* or row_version): the writer sets
    /// <see cref="CreatedBy"/> itself.
    /// </summary>
    public class VendorInvoiceLine : ITenantOwned
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>FK app.vendor_invoice.</summary>
        public Guid VendorInvoiceId { get; set; }

        /// <summary>1 or more; unique per invoice (<see cref="Run16InvoiceValues.LineNoUnique"/>).</summary>
        public int LineNo { get; set; }

        /// <summary>goods, freight, tax or other (<see cref="Run16InvoiceValues"/>).</summary>
        public string Kind { get; set; } = default!;

        /// <summary>1 to 200 characters (trimmed).</summary>
        public string Description { get; set; } = default!;

        /// <summary>FK app.purchase_order_line of the invoice's PO; optional.</summary>
        public Guid? PurchaseOrderLineId { get; set; }

        /// <summary>numeric(18,4), greater than 0; information only.</summary>
        public decimal? Quantity { get; set; }

        /// <summary>numeric(14,2), 0 or more.</summary>
        public decimal AmountUsd { get; set; }

        /// <summary>DB clock: stamped by tg_b_vendor_invoice_line_insert; never written by EF.</summary>
        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }
    }

    /// <summary>Values of M289 and M290 the services read.</summary>
    public static class Run16InvoiceValues
    {
        public const string StateRecorded = "recorded";
        public const string StateVoided = "voided";

        public const string KindGoods = "goods";
        public const string KindFreight = "freight";
        public const string KindTax = "tax";
        public const string KindOther = "other";

        public const string VendorInvoiceRecordType = "vendor_invoice";
        public const string VendorInvoiceLineRecordType = "vendor_invoice_line";

        /// <summary>Vendor invoice number unique per organization and vendor among recorded invoices (23505; partial on state = 'recorded').</summary>
        public const string NumberUnique = "uq_vendor_invoice_number";

        /// <summary>The replay key (23505).</summary>
        public const string IdempotencyUnique = "uq_vendor_invoice_idempotency_key";

        /// <summary>total_usd = goods + other + tax (23514).</summary>
        public const string TotalsCheck = "ck_vendor_invoice_totals";

        /// <summary>The void columns all null while recorded, all set when voided (23514).</summary>
        public const string VoidColumnsCheck = "ck_vendor_invoice_void";

        public const string ReceivedOnCheck = "ck_vendor_invoice_received_on";
        public const string DueDateCheck = "ck_vendor_invoice_due_date";

        /// <summary>WW001 at insert: the vendor is not the PO's vendor (or the PO is not visible).</summary>
        public const string VendorCheck = "ck_vendor_invoice_vendor";

        /// <summary>WW001 at insert: an invoice is inserted as recorded.</summary>
        public const string InsertRecordedCheck = "ck_vendor_invoice_insert_recorded";

        /// <summary>WW001: any update of a voided invoice (409 invoice_already_voided).</summary>
        public const string VoidedFinalCheck = "ck_vendor_invoice_voided_final";

        /// <summary>WW001: a set document replaced or cleared (one document per invoice).</summary>
        public const string FileOnceCheck = "ck_vendor_invoice_file_once";

        /// <summary>WW001: any other column of an invoice changed.</summary>
        public const string FrozenCheck = "ck_vendor_invoice_frozen";

        /// <summary>One line number per invoice (23505).</summary>
        public const string LineNoUnique = "uq_vendor_invoice_line_no";

        /// <summary>WW001 at line insert: the PO line is not a line of the invoice's PO.</summary>
        public const string LineOrderLineCheck = "ck_vendor_invoice_line_order_line";

        /// <summary>WW001 at line insert: the invoice is voided.</summary>
        public const string LineInvoiceVoidedCheck = "ck_vendor_invoice_line_invoice_voided";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Run 16 R2: the M289 and M290 tables (hand-written). Every amount is decimal. created_at (both tables) and voided_at are the DB clock
    /// (stamped by the triggers): EF never sends them and reads them back. invoice_number_key is a stored generated column (computed, never
    /// written). updated_at is set by tg_bump_row_version.
    /// </summary>
    internal static class HandWrittenModelRun16Invoices
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<VendorInvoice>(e =>
            {
                e.ToTable("vendor_invoice", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(VendorInvoice).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.InvoiceNumberKey).HasColumnType("text").HasComputedColumnSql("lower(btrim(invoice_number))", stored: true);
                e.Property(x => x.InvoiceDate).HasColumnType("date");
                e.Property(x => x.ReceivedOn).HasColumnType("date");
                e.Property(x => x.DueDate).HasColumnType("date");
                e.Property(x => x.GoodsTotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.OtherTotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.TaxTotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.TotalUsd).HasColumnType("numeric(14,2)");
                // the DB clock: never sent by EF (the triggers override any value anyway), read back after the save
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAdd()
                    .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                var voidedAt = e.Property(x => x.VoidedAt).HasColumnType("timestamptz").ValueGeneratedOnUpdate().Metadata;
                voidedAt.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                voidedAt.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.IdempotencyKey }).IsUnique().HasDatabaseName(Run16InvoiceValues.IdempotencyUnique);
                e.HasIndex(x => new { x.OrgId, x.VendorId, x.InvoiceNumberKey }).IsUnique().HasFilter("state = 'recorded'")
                    .HasDatabaseName(Run16InvoiceValues.NumberUnique);
                Fk<VendorInvoice, PurchaseOrder>(e, nameof(VendorInvoice.PurchaseOrderId));
                Fk<VendorInvoice, Vendor>(e, nameof(VendorInvoice.VendorId));
                Fk<VendorInvoice, FileObject>(e, nameof(VendorInvoice.FileObjectId));
                Fk<VendorInvoice, AppUser>(e, nameof(VendorInvoice.VoidedBy));
            });
            modelBuilder.Entity<VendorInvoiceLine>(e =>
            {
                e.ToTable("vendor_invoice_line", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(VendorInvoiceLine).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.Quantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.AmountUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAdd()
                    .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                e.HasIndex(x => new { x.OrgId, x.VendorInvoiceId, x.LineNo }).IsUnique().HasDatabaseName(Run16InvoiceValues.LineNoUnique);
                Fk<VendorInvoiceLine, VendorInvoice>(e, nameof(VendorInvoiceLine.VendorInvoiceId));
                Fk<VendorInvoiceLine, PurchaseOrderLine>(e, nameof(VendorInvoiceLine.PurchaseOrderLineId));
            });
        }
    }
}
