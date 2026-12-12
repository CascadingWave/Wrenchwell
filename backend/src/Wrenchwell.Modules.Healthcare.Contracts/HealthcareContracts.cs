namespace Wrenchwell.Modules.Healthcare.Contracts;

/// <summary>
/// Run 13b R1 (Pack B2 Healthcare facilities; F1526): the pack the Healthcare module serves, named once in Hosting as content data (the pack
/// code). The module's code never carries the pack literal (W6 analog); record type and item codes are the pack content's own codes.
/// </summary>
public sealed record HealthcarePackIdentity(string PackCode);

/// <summary>Run 13b R1: the record type and item codes of the Healthcare pack content (RC3; data of healthcare.pack.json).</summary>
public static class HcfCodes
{
    public const string CodeEdition = "hcf_code_edition";

    /// <summary>Run 13b R3 (HR21, HCF-46): the pack's request category item code and its named-role setting.</summary>
    public const string LifeSafetyConcern = "hcf.life_safety_concern";
    public const string LifeSafetyRequestRoles = "hcf.life_safety_request.notify_roles";
    public const string Waiver = "hcf_waiver";
    public const string EmergencySupply = "hcf_emergency_supply";
    public const string OutsidePartyTest = "hcf_outside_party_test";

    /// <summary>The work order template a failed outside-party test opens (pack content work_order_templates).</summary>
    public const string OutsideTestFollowUpTemplate = "hcf_outside_test_follow_up";

    /// <summary>The parent class of the life-safety group (pack content asset_classes).</summary>
    public const string LifeSafetyGroupClass = "hcf_life_safety_equipment";
}

/// <summary>Run 13b R1: the refusal codes of the Healthcare record rules.</summary>
public static class HcfErrorCodes
{
    /// <summary>HCF-12-AC6: a location already has an open emergency supply marking (add an addendum to it).</summary>
    public const string RecordExists = "record_exists";

    /// <summary>HCF-12-AC4: the source asset is not a life-safety asset.</summary>
    public const string NotLifeSafetyAsset = "not_life_safety_asset";
}
