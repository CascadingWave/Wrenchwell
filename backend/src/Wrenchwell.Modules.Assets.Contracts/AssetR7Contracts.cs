namespace Wrenchwell.Modules.Assets.Contracts;

// Run 9 R7 (PEN-53, D26: the SERVER contract only; the device cache and the "status unverified" display wait for Run 8; contract R7Support T8):
// the hold status of a site's assets and held locations, with the database instant of the read and the staleness limit a device applies.

/// <summary>The R7 hold status problem codes and the staleness rule.</summary>
public static class HoldStatusValues
{
    public const string StalenessInvalid = "staleness_limit_invalid";
    public const string RuleSet = "mobile.offline";
    public const string StalenessKey = "offline.status_staleness_minutes";
    public const string Held = "held";
    public const string None = "none";
}

/// <remarks>Run 13 R2 (FLT-30 AC4): additive: the hold state and the who-to-call text of the hold's pack setting (contact_setting_key) in force at its site.</remarks>
public sealed record HoldStatusHold(Guid HoldId, string HoldKind, DateTimeOffset Since, string? Impairment, string? State = null, string? ContactText = null);

public sealed record HoldStatusSubject(string SubjectKind, Guid SubjectId, string Status, IReadOnlyList<HoldStatusHold> Holds);

/// <summary>GET /hold-status (and the single-subject forms): as_of is the database clock at the start of the read (UTC).</summary>
public sealed record HoldStatusView(DateTimeOffset AsOf, int StalenessLimitMinutes, IReadOnlyList<HoldStatusSubject> Subjects);

public sealed record SetHoldStatusSettings(int? StalenessLimitMinutes);

public sealed record HoldStatusSettingsView(int StalenessLimitMinutes);
