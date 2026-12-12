using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 16 fix round (OR22, after FX16-20): the one rule of which signing refusals write a records.signature.refused row, shared by the pack record
/// signing (PackRecordService) and the procedure header approval signing (ProcedureHeaders). Not audited here: an uncoded failure, a wrong factor
/// and the throttle (the ceremony audits those itself), a locked record and a lost approval race (a 409 that is the state, not a refusal).
/// </summary>
internal static class SigningRefusalAudit
{
    public static bool IsAuditedRefusal(string? code) =>
        code is not (null or SignatureCodes.CredentialInvalid or SignatureCodes.Throttled or AssetR5Codes.AlreadyApproved or PackRecordR12Codes.RecordLocked);
}
