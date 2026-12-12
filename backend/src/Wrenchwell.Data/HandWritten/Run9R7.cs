using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R7, M110 (PEN-48 to PEN-53, AM-09, AM-23, AM-25; D23 to D30; forks K719 and up): packet required items, export protections,
    // release records, install check results and clock checks; the clock template's pack key and the record packet's cover choice.

    /// <summary>app.packet_required_item (M110, PEN-48): one item a pack lists for the cover sheet of a record packet; retired by effective_to.</summary>
    public partial class PacketRequiredItem : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PackId { get; set; }
        public string RecordType { get; set; } = default!;
        public string ItemCode { get; set; } = default!;
        public string Label { get; set; } = default!;

        /// <summary>document, certification, record, inspection or attachment_category.</summary>
        public string ItemKind { get; set; } = default!;

        /// <summary>JSON object text: how the item is found (for "record": record_type, found_on_field, valid_through_field).</summary>
        public string SourceRef { get; set; } = "{}";

        public bool NeedsValidThrough { get; set; }
        public int SortOrder { get; set; }
        public Guid ContentVersionId { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.export_protection (M110, PEN-49, D24): one protected download; never key material, a fingerprint, a salt or the signature.</summary>
    public partial class ExportProtection : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>export_manifest or background_job.</summary>
        public string ExportRefKind { get; set; } = default!;

        public Guid ExportRefId { get; set; }
        public string Algorithm { get; set; } = R7Values.Algorithm;
        public string Kdf { get; set; } = R7Values.KdfNone;
        public string Mac { get; set; } = R7Values.Mac;
        public string ManifestSha256 { get; set; } = default!;

        /// <summary>key or passphrase.</summary>
        public string KeySource { get; set; } = default!;

        public int FrameCount { get; set; }
        public Guid AppliedBy { get; set; }
        public DateTimeOffset AppliedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.release_record (M110, PEN-50): the release the organization runs, copied from the running build once per version.</summary>
    public partial class ReleaseRecord : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Version { get; set; } = default!;
        public DateOnly? ReleasedOn { get; set; }
        public string? Build { get; set; }

        /// <summary>JSON array text of {id, summary}.</summary>
        public string ChangeList { get; set; } = "[]";

        /// <summary>JSON array text of migration ids.</summary>
        public string MigrationList { get; set; } = "[]";

        public string? PreviousVersion { get; set; }
        public string? UpgradeOutcome { get; set; }
        public DateTimeOffset? UpgradePerformedAt { get; set; }

        /// <summary>install or upgrade.</summary>
        public string Source { get; set; } = default!;

        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.install_check_result (M110, PEN-50): one stored self-check run; never updated (a new run is a new row).</summary>
    public partial class InstallCheckResult : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ReleaseRecordId { get; set; }
        public DateTimeOffset RunAt { get; set; }

        /// <summary>install, upgrade or manual.</summary>
        public string Trigger { get; set; } = default!;

        public Guid? RunBy { get; set; }

        /// <summary>pass, warn, fail or error.</summary>
        public string Outcome { get; set; } = default!;

        /// <summary>JSON array text of {code, outcome, detail}.</summary>
        public string Checks { get; set; } = "[]";

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.clock_check (M110, PEN-51, DE4): one host clock reading against the database clock; never adjusts a stored time.</summary>
    public partial class ClockCheck : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public DateTimeOffset CheckedAt { get; set; }
        public DateTimeOffset HostClockAt { get; set; }
        public DateTimeOffset DbClockAt { get; set; }
        public long HostOffsetMs { get; set; }
        public int RoundTripMs { get; set; }
        public string? ProviderName { get; set; }
        public long? ProviderOffsetMs { get; set; }
        public long ToleranceMs { get; set; }

        /// <summary>ok, drift or provider_unavailable.</summary>
        public string Outcome { get; set; } = default!;

        /// <summary>database or database_and_provider.</summary>
        public string CheckBasis { get; set; } = default!;

        public Guid? EpisodeId { get; set; }
        public bool Notified { get; set; }
        public Guid? RunBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>PEN-52 (M110, K6 A3): the pack a clock template belongs to (null = core, never blocks a switch-off); stamped at insert.</summary>
    public partial class ClockTemplate
    {
        public Guid? PackId { get; set; }
    }

    /// <summary>PEN-48 (M110): the record packet's cover choice (null = a cover when a list applies, false = no cover).</summary>
    public partial class BackgroundJobRecord
    {
        public bool? PacketCover { get; set; }
    }

    /// <summary>The R7 database vocabularies (M110 CHECKs).</summary>
    public static class R7Values
    {
        public const string Algorithm = "AES-256-GCM";
        public const string KdfNone = "none";
        public const string KdfPbkdf2 = "PBKDF2-SHA256-600000";
        public const string Mac = "HMAC-SHA-256";
        public const string RefManifest = "export_manifest";
        public const string RefJob = "background_job";
        public const string SourceKey = "key";
        public const string SourcePassphrase = "passphrase";
        public const string SourceInstall = "install";
        public const string SourceUpgrade = "upgrade";
        public const string TriggerInstall = "install";
        public const string TriggerUpgrade = "upgrade";
        public const string TriggerManual = "manual";
        public const string Ok = "ok";
        public const string Drift = "drift";
        public const string ProviderUnavailable = "provider_unavailable";
        public const string BasisDatabase = "database";
        public const string BasisProvider = "database_and_provider";
        public const string ItemRecord = "record";
        public static readonly string[] ItemKinds = ["document", "certification", "record", "inspection", "attachment_category", .. Run13FleetR4Values.CoverItemKinds]; // Run 13 R4 (M220): the vehicle cover kinds
        public static readonly string[] UpgradeOutcomes = ["succeeded", "failed", "rolled_back"];
        public const string ReleaseVersionUnique = "ux_release_record_version";
        public const string RequiredItemOpenUnique = "ux_packet_required_item_open";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M110 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9R7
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

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<PacketRequiredItem>(modelBuilder, "packet_required_item", e => e.Property(x => x.SourceRef).HasColumnType("jsonb"));
            Table<ExportProtection>(modelBuilder, "export_protection", e => e.Property(x => x.AppliedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()"));
            Table<ReleaseRecord>(modelBuilder, "release_record", e =>
            {
                e.Property(x => x.ChangeList).HasColumnType("jsonb");
                e.Property(x => x.MigrationList).HasColumnType("jsonb");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
            });
            Table<InstallCheckResult>(modelBuilder, "install_check_result", e => e.Property(x => x.Checks).HasColumnType("jsonb"));
            Table<ClockCheck>(modelBuilder, "clock_check");
            modelBuilder.Entity<ClockTemplate>(e => e.Property(x => x.PackId).HasColumnName("pack_id").HasColumnType("uuid"));
            modelBuilder.Entity<BackgroundJobRecord>(e => e.Property(x => x.PacketCover).HasColumnName("packet_cover").HasColumnType("boolean"));
        }
    }
}
