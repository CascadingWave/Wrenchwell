namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 12 R1b (spec R1 section 7 events 5 and 6; S1, F523, F542): the record_types and record_layouts handlers' platform job records
/// (platform.platform_job_record, related_ref "record_type:&lt;code&gt; ..."), written in the loader's transaction.
/// </summary>
public static class RecordTypePackEvents
{
    /// <summary>A new layout version was appended to rules.record_type.layouts (append-only).</summary>
    public const string LayoutAdded = "records.recordtype.layout_added";

    /// <summary>A new pack_default retention policy version n+1 of a record type was written (floor raised or kept, never lowered).</summary>
    public const string PolicyVersionAdded = "records.retentionpolicy.pack_version_added";
}

/// <summary>Run 12 R1b refusal codes of the record type handlers.</summary>
public static class RecordTypePackCodes
{
    /// <summary>A layout keeps the kind of every field code it repeats (spec 2.3.4).</summary>
    public const string LayoutKindChanged = "layout_kind_changed";

    /// <summary>A layout version already loaded comes back with other fields (a new layout needs a new layout_version).</summary>
    public const string LayoutChangedInPlace = "layout_changed_in_place";

    /// <summary>A layout names a record type that is not registered.</summary>
    public const string LayoutTypeUnknown = "layout_record_type_unknown";
}
