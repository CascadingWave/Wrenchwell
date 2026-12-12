using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.asset_class column added by M028 (Run 2, AST-30 / INV-29 custody; Functional Spec Custody v1 section 4.2 item 6).
    /// Only assets of a portable class can be checked out. Default false.
    /// </summary>
    public partial class AssetClass
    {
        /// <summary>Assets of this class can be checked out to a person (tools, meters, ladders, instruments).</summary>
        public bool IsPortable { get; set; }
    }

    /// <summary>
    /// app.custody_record (M028, AST-30 / INV-29; decision D12): one check-out of a portable asset to a person, closed by
    /// its check-in. Retention-governed (record type <see cref="RecordType"/>, follows the asset) and never deleted: ww_app
    /// has no DELETE and tg_reject_delete stops every role. ux_custody_open_asset allows one open record per asset (23505 on a
    /// second check-out). tg_custody_returned_freeze: a returned record cannot change (WW001); while out only
    /// <see cref="DueBackAt"/>, the overdue bookkeeping (<see cref="OverdueFlaggedAt"/>, <see cref="LastOverdueNoticeOn"/>,
    /// <see cref="EscalatedAt"/>) and the transition to returned may change (WW003 otherwise).
    /// </summary>
    public partial class CustodyRecord : ITenantOwned, IVersioned, IAuditColumns
    {
        /// <summary>Value of <see cref="Status"/> while the item is checked out (overdue is out with <see cref="OverdueFlaggedAt"/> set).</summary>
        public const string StatusOut = "out";

        /// <summary>Value of <see cref="Status"/> after check-in (terminal; the row is frozen).</summary>
        public const string StatusReturned = "returned";

        /// <summary>The rules.record_type code of this table (system seed record_types; module assets).</summary>
        public const string RecordType = "custody_record";

        /// <summary>The configuration list (owning area custody, kind reason) whose codes <see cref="ConditionOut"/> and <see cref="ConditionIn"/> hold; matched on the normalized name.</summary>
        public const string ConditionListName = "Custody condition";

        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>The item (an asset of a portable class).</summary>
        public Guid AssetId { get; set; }

        /// <summary>The person who has the item.</summary>
        public Guid HolderUserId { get; set; }

        /// <summary>The person who recorded the check-out (equals <see cref="HolderUserId"/> on a self check-out).</summary>
        public Guid CheckedOutBy { get; set; }

        /// <summary>Snapshot of the asset's site at check-out (scope and reporting).</summary>
        public Guid SiteId { get; set; }

        /// <summary>Snapshot of the asset's location at check-out.</summary>
        public Guid LocationOutId { get; set; }

        /// <summary>Server clock at check-out.</summary>
        public DateTimeOffset CheckedOutAt { get; set; }

        /// <summary>Required; later than <see cref="CheckedOutAt"/> (ck_custody_record_due_after_out).</summary>
        public DateTimeOffset DueBackAt { get; set; }

        /// <summary>A code of the "Custody condition" list (1 to 60 characters).</summary>
        public string ConditionOut { get; set; } = default!;

        /// <summary>Optional, 1 to 500 characters.</summary>
        public string? ConditionOutNote { get; set; }

        /// <summary><see cref="StatusOut"/> or <see cref="StatusReturned"/>.</summary>
        public string Status { get; set; } = StatusOut;

        /// <summary>Set by the overdue job; cleared when the due date is moved into the future.</summary>
        public DateTimeOffset? OverdueFlaggedAt { get; set; }

        /// <summary>The site business day of the last reminder to the holder (job bookkeeping).</summary>
        public DateOnly? LastOverdueNoticeOn { get; set; }

        /// <summary>When the managers were last notified (job bookkeeping).</summary>
        public DateTimeOffset? EscalatedAt { get; set; }

        /// <summary>Null while out; required when returned.</summary>
        public DateTimeOffset? CheckedInAt { get; set; }

        /// <summary>Null while out; required when returned.</summary>
        public Guid? CheckedInBy { get; set; }

        /// <summary>Null while out; required when returned; a code of the "Custody condition" list.</summary>
        public string? ConditionIn { get; set; }

        /// <summary>Optional at check-in, 1 to 500 characters; null while out.</summary>
        public string? ConditionInNote { get; set; }

        /// <summary>Required (by the service) when an administrator checks in on behalf of someone else; 1 to 500 characters; null while out.</summary>
        public string? ReturnReason { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M028 table and column (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelCustody
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<AssetClass>(e =>
                e.Property(x => x.IsPortable).HasColumnName("is_portable").HasColumnType("boolean"));
            modelBuilder.Entity<CustodyRecord>(e =>
            {
                e.ToTable("custody_record", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.AssetId).HasColumnName("asset_id").HasColumnType("uuid");
                e.Property(x => x.HolderUserId).HasColumnName("holder_user_id").HasColumnType("uuid");
                e.Property(x => x.CheckedOutBy).HasColumnName("checked_out_by").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.LocationOutId).HasColumnName("location_out_id").HasColumnType("uuid");
                e.Property(x => x.CheckedOutAt).HasColumnName("checked_out_at").HasColumnType("timestamptz");
                e.Property(x => x.DueBackAt).HasColumnName("due_back_at").HasColumnType("timestamptz");
                e.Property(x => x.ConditionOut).HasColumnName("condition_out").HasColumnType("text");
                e.Property(x => x.ConditionOutNote).HasColumnName("condition_out_note").HasColumnType("text");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.OverdueFlaggedAt).HasColumnName("overdue_flagged_at").HasColumnType("timestamptz");
                e.Property(x => x.LastOverdueNoticeOn).HasColumnName("last_overdue_notice_on").HasColumnType("date");
                e.Property(x => x.EscalatedAt).HasColumnName("escalated_at").HasColumnType("timestamptz");
                e.Property(x => x.CheckedInAt).HasColumnName("checked_in_at").HasColumnType("timestamptz");
                e.Property(x => x.CheckedInBy).HasColumnName("checked_in_by").HasColumnType("uuid");
                e.Property(x => x.ConditionIn).HasColumnName("condition_in").HasColumnType("text");
                e.Property(x => x.ConditionInNote).HasColumnName("condition_in_note").HasColumnType("text");
                e.Property(x => x.ReturnReason).HasColumnName("return_reason").HasColumnType("text");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.AssetId }).IsUnique().HasFilter("status = 'out'").HasDatabaseName("ux_custody_open_asset");
                e.HasIndex(x => new { x.OrgId, x.Status, x.DueBackAt }).HasDatabaseName("ix_custody_record_status_due");
                e.HasIndex(x => new { x.OrgId, x.HolderUserId, x.Status }).HasDatabaseName("ix_custody_record_holder");
                e.HasOne<Asset>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssetId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.HolderUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.CheckedOutBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.CheckedInBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<LocationNode>().WithMany().HasForeignKey(x => new { x.OrgId, x.LocationOutId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
