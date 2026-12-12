namespace Wrenchwell.SharedKernel;

/// <summary>
/// Run 13b R2 (HR13, HCF-26): a prompt a work order start or an out-of-service status change answers: open a record of <paramref name="RecordType"/>
/// for the asset? Non-blocking (the start or status change has happened); accepted or dismissed by a person through the pack's own routes.
/// </summary>
public sealed record ShutdownPromptView(string Code, string RecordType, string PackCode, Guid AssetId, string Event, string Text);
