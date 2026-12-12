namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// Run 12 R1b (spec R1 section 7 event 27; S9, F505): a qualification requirement of a pack's content written as an
/// app.qualification_requirement row of the organization when the pack is switched on (tenant audit event, the switch's unit of work).
/// </summary>
public static class QualificationRequirementPackEvents
{
    public const string Provisioned = "identity.qualificationrequirement.provisioned";

    /// <summary>Run 14 R7 (FX14-5-AC3, K12): a stored pack-provisioned requirement on block with a check point other than signing (F505 broken by
    /// an older pack run) set back to warn by the QualificationRequirementRepair job, one row per repaired requirement (three segments).</summary>
    public const string Repaired = "qualification.requirement.repaired";
}
