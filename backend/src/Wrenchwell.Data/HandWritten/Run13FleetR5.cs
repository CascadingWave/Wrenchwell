namespace Wrenchwell.Data.Entities
{
    /// <summary>M221 (FLT-60; FL24): the server's offline verdict of a pack record and the device's hold check instant.</summary>
    public partial class PackRecord
    {
        /// <summary>True when the device's hold cache was stale at capture or a hold of the vehicle started after it (computed by the server).</summary>
        public bool OfflineUnverified { get; set; }

        /// <summary>The as-of instant of the cached hold status the device used (holdCheckAsOf); null for a web entry.</summary>
        public DateTimeOffset? ClientHoldAsOf { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 13 R5: the M221 columns on app.pack_record (named explicitly, as every mapping is). M221 adds no table.</summary>
    internal static class HandWrittenModelRun13FleetR5
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PackRecord>(e =>
            {
                e.Property(x => x.OfflineUnverified).HasColumnName("offline_unverified").HasColumnType("boolean"); // the CLR default false is the database default
                e.Property(x => x.ClientHoldAsOf).HasColumnName("client_hold_as_of").HasColumnType("timestamptz");
            });
        }
    }
}
