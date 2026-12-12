using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data.Entities
{
    /// <summary>app.meter.rollover_value (M023, round R5): the register size of a cumulative meter; null when unknown.</summary>
    public partial class Meter
    {
        public decimal? RolloverValue { get; set; }
    }
}

namespace Wrenchwell.Data
{
    /// <summary>Columns added by hand-written migrations after the PDM generation (mapped here, never in the generated files).</summary>
    public static class HandWrittenModel
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Meter>().Property(x => x.RolloverValue).HasColumnName("rollover_value").HasColumnType("numeric(20,6)");
        }
    }
}
