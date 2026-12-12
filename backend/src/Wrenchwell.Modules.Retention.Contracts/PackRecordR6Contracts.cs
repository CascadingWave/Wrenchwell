namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>Run 14 R6 (REF-60; Functional Spec Refrigerant R6 section 7): the records events of the certification stamp.</summary>
public static class PackRecordR6Events
{
    /// <summary>A performer or supervisor correction stored a new stamp as an addendum beside the original (same transaction).</summary>
    public const string PerformerStampRestamped = "records.performerstamp.restamped";
}

/// <summary>Run 14 R6: refusal codes of the stamp fields.</summary>
public static class PackRecordR6Codes
{
    /// <summary>422: a stamp field sent by a client or corrected directly by addendum.</summary>
    public const string StampDerived = "stamp_derived";
}
