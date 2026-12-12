namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M219 (FLT-44, FLT-45, FLT-47; FL20, FL6): the structured basis a qualification of the type must carry (pack data, presence only, never
    /// adequacy) and whether a qualification of the type ends when its holder is deactivated (every earlier type: no schema, false).
    /// </summary>
    public partial class QualificationType
    {
        /// <summary>JSON object text of the basis schema (basis choices, attestation ticks, assessor, evidence); null: the type is saved as before.</summary>
        public string? BasisSchema { get; set; }

        /// <summary>The holder's deactivation ends a current qualification of the type in the same transaction (identity.qualification.ended_by_deactivation).</summary>
        public bool EndsOnDeactivation { get; set; }
    }

    /// <summary>M219 (FLT-50-AC3; FL22): the request's includeTamperCheck choice of a record packet job (null: not asked); the job quotes the latest administrator-run chain check, never runs one.</summary>
    public partial class BackgroundJobRecord
    {
        public bool? PacketIncludeTamperCheck { get; set; }
    }

    /// <summary>Values and constraint names of M219 the services read (the widened CHECK lists; the service lists that mirror them are owned by their modules).</summary>
    public static class Run13FleetR4Values
    {
        /// <summary>app.pack_record_link link kind (M219, pack_record_link_link_kind_check): an evidence record names its qualification row.</summary>
        public const string LinkQualification = "qualification";

        /// <summary>app.asset_status_event source (M219, asset_status_event_source_check): an out-of-service episode set by an official order (work order optional).</summary>
        public const string SourceOfficialOrder = "official_order";

        /// <summary>app.packet_required_item item kinds added by M219 (packet_required_item_item_kind_check): the vehicle cover items.</summary>
        public const string ItemLatestPassing = "latest_passing";

        public const string ItemCount = "count";

        public const string ItemFlag = "flag";

        public static readonly string[] CoverItemKinds = [ItemLatestPassing, ItemCount, ItemFlag];

        /// <summary>23514: a basis schema that is not a JSON object.</summary>
        public const string BasisSchemaCheck = "ck_qualification_type_basis_schema";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 13 R4: the M219 columns on existing entities (the generated and hand-written mappings name their columns explicitly, so the new ones are named here). M219 adds no table.</summary>
    internal static class HandWrittenModelRun13FleetR4
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<QualificationType>(e =>
            {
                e.Property(x => x.BasisSchema).HasColumnName("basis_schema").HasColumnType("jsonb");
                e.Property(x => x.EndsOnDeactivation).HasColumnName("ends_on_deactivation").HasColumnType("boolean"); // the CLR default false is the database default
            });
            modelBuilder.Entity<BackgroundJobRecord>(e => e.Property(x => x.PacketIncludeTamperCheck).HasColumnName("packet_include_tamper_check").HasColumnType("boolean"));
        }
    }
}
