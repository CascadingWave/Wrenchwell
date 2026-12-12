using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data.Entities
{
    /// <summary>rules.record_type.regulated (M032, Run 3 R1b, PEN-13): a closed record of the type takes addenda only.</summary>
    public partial class RecordType
    {
        public bool Regulated { get; set; }
    }

    /// <summary>
    /// rules.retention_policy.anchor_kind and anchor_event (M032, Run 3 R1b, PEN-16): own_event (evaluated) or later_of /
    /// linked_record_event (stored, never evaluated: the record is kept).
    /// </summary>
    public partial class RetentionPolicy
    {
        public string AnchorKind { get; set; } = RetentionAnchorKinds.OwnEvent;

        public string? AnchorEvent { get; set; }
    }

    /// <summary>The anchor kinds of ck_retention_policy_anchor_kind (M032).</summary>
    public static class RetentionAnchorKinds
    {
        public const string OwnEvent = "own_event";
        public const string LaterOf = "later_of";
        public const string LinkedRecordEvent = "linked_record_event";

        public static readonly IReadOnlyList<string> All = [OwnEvent, LaterOf, LinkedRecordEvent];

        /// <summary>Only own_event is evaluated (Addendum D17); every other kind keeps the record (fail keep, D10a).</summary>
        public static bool IsEvaluated(string kind) => kind == OwnEvent;
    }
}

namespace Wrenchwell.Data
{
    /// <summary>Run 3 R1b: M032 columns on the retention catalog and policies (mapped here, never in the generated files).</summary>
    public static class HandWrittenModelRetentionR1b
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RecordType>().Property(x => x.Regulated).HasColumnName("regulated").HasColumnType("boolean");
            modelBuilder.Entity<RetentionPolicy>(e =>
            {
                e.Property(x => x.AnchorKind).HasColumnName("anchor_kind").HasColumnType("text");
                e.Property(x => x.AnchorEvent).HasColumnName("anchor_event").HasColumnType("text");
            });
        }
    }
}
