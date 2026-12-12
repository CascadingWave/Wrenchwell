namespace Wrenchwell.Modules.Assets.Contracts;

/// <summary>Run 12 R1b (spec R1 section 7 event 7; S7, F513, F521): the flag_definitions handler's platform job record per new flag definition.</summary>
public static class PackFlagEvents
{
    public const string Provisioned = "assets.packflag.provisioned";
}

/// <summary>Run 12 R1b refusal code of the flag_definitions handler: a flag code is global (uq_pack_flag_definition_code) and owned by one pack.</summary>
public static class PackFlagCodes
{
    public const string CodeTaken = "pack_flag_code_taken";
}
