namespace Wrenchwell.Modules.Rules.Contracts;

/// <summary>
/// Run 12 R1b (spec R1 section 7 events 1 to 4; F555): the pack loader's platform job records (platform.platform_job_record, job_kind = the
/// event name, related_ref naming the pack, the version and the file). The catalog is platform data without an organization, so a load is
/// not a tenant audit event. A refusal is written in its own transaction with the refusal code in failure_detail.
/// </summary>
public static class PackContentEvents
{
    /// <summary>A content version was written (content and content_sha256) and its handlers ran.</summary>
    public const string ContentLoaded = "platform.packcontent.loaded";

    /// <summary>A pack file was refused (any problem, a key without a handler, changed in place, a lowered floor); nothing of it was written.</summary>
    public const string ContentRefused = "platform.packcontent.refused";

    /// <summary>A signed pack file was verified against a licensee key and loaded (installed mode only, S2).</summary>
    public const string ImportImported = "platform.packimport.imported";

    /// <summary>A signed import was refused by its signature, its key or the deployment mode; nothing was written.</summary>
    public const string ImportRefused = "platform.packimport.refused";
}

/// <summary>Run 12 R1b refusal codes of the pack loader (spec 2.3; SAF-14).</summary>
public static class PackContentCodes
{
    public const string Invalid = "pack_content_invalid";
    public const string ChangedInPlace = "pack_content_changed_in_place";
    public const string RegistrationFailed = "pack_content_registration_failed";
    public const string SignatureMissing = "pack_signature_missing";
}
