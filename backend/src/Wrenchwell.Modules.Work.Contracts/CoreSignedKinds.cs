namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 15 R1 (REC-03, PD5, R1 spec 4.3): the closed list of core record kinds whose signature level is read per record type, mapped to the
/// app.signature subject types that read it. Only kinds with a wired signing path that calls the resolver are listed (document_revision and
/// calibration_record join when their signing paths call it, R9 and R6); a structural test pins this list to the callers.
/// </summary>
public static class CoreSignedKinds
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> SubjectsByRecordType = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["work_order"] = new[] { "work_order", "work_order_closeout", "work_order_approval" },
        ["work_order_step"] = new[] { "work_order_step" },
        ["inspection_record"] = new[] { "inspection_record" },
    };

    /// <summary>The record type code whose per-type level governs a signature subject type, or null (the organization rule decides).</summary>
    public static string? RecordTypeFor(string subjectType)
    {
        foreach (var (code, subjects) in SubjectsByRecordType)
            if (subjects.Contains(subjectType, StringComparer.Ordinal)) return code;
        return null;
    }

    public static bool IsCoreKind(string recordTypeCode) => SubjectsByRecordType.ContainsKey(recordTypeCode);
}
