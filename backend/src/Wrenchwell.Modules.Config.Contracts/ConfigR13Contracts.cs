using System.Text.Json;

namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>Run 13 R2 (FL10, FL33; F1217, FLT-25, FLT-56 AC4; contract 2): the events of a protected pack setting (app.pack_site_setting).</summary>
public static class PackSettingEvents
{
    public const string Drafted = "config.packsetting.drafted";
    public const string Approved = "config.packsetting.approved";

    /// <summary>A draft withdrawn by its drafter or rejected by another administrator.</summary>
    public const string Rejected = "config.packsetting.rejected";
}

/// <summary>Run 13 R2 (contract 3, 5): the refusal codes of a pack setting.</summary>
public static class PackSettingCodes
{
    /// <summary>409 (FLT-56 AC4): the drafter cannot approve their own draft.</summary>
    public const string ApproverMustDiffer = "approver_must_differ";

    /// <summary>409: the setting is no longer a draft (approved or withdrawn already; two approvals at once).</summary>
    public const string NotDraft = "setting_not_draft";

    /// <summary>Run 14 R2 (REF-21, RR8; spec R2 2.8): 409: the setting is locked because a run of a calculation it names exists at the scope.</summary>
    public const string Locked = "setting_locked";
}

/// <summary>PUT /fleet/settings/{key}: the site (null = the organization value), the value (JSON of the setting's type), the reason and the start date.</summary>
public sealed record DraftPackSetting(Guid? SiteId, JsonElement? Value, string? Reason, DateOnly? EffectiveFrom);

/// <summary>POST /fleet/settings/{id}/withdraw.</summary>
public sealed record WithdrawPackSetting(string? Reason);

public sealed record PackSettingView(Guid Id, string PackCode, string Key, Guid? SiteId, JsonElement Value, string Reason, DateOnly EffectiveFrom, string Status, Guid DraftedBy,
    DateTimeOffset DraftedAt, Guid? ApprovedBy, DateTimeOffset? ApprovedAt, string? DraftedByName = null);

/// <summary>A setting of the pack: the value in force today (source site, organization or pack_default), its default and the open drafts of the scope.</summary>
/// <remarks>Run 14 R2 (REF-21, RR8): <c>Locked</c> is true when the setting names lock_when_calculation_exists and a run of a listed calculation exists at the scope.</remarks>
public sealed record PackSettingItem(string Key, string Label, string Type, JsonElement? Value, string Source, Guid? InForceId, JsonElement? Default, IReadOnlyList<PackSettingView> Drafts,
    bool Locked = false);

public sealed record PackSettingList(string PackCode, Guid? SiteId, DateOnly Today, IReadOnlyList<PackSettingItem> Items);

/// <summary>
/// Run 14 R2 (REF-21, RR8; spec R2 2.8, 3.5): the pack-neutral setting lock seam. A pack_settings item that names
/// <c>lock_when_calculation_exists: [calculation names]</c> cannot be drafted or approved once a stored run of one of those calculations exists at
/// the scope (a site: that site; the organization: any site). The implementation lives in the Calculations module; PackSiteSettingService calls
/// it. The refusal is 409 setting_locked, audited in its own unit under the item's <c>lock_audit_event</c> (else
/// <see cref="PackSettingLocks.DefaultLockedEvent"/>).
/// </summary>
public interface IPackSettingLock
{
    /// <summary>
    /// True when a run of one of <paramref name="calculations"/> exists at <paramref name="siteId"/> (null = any site of the organization). With
    /// <paramref name="exclusive"/> the scope's advisory lock is taken exclusively first (every site of the organization for an organization
    /// scope, in a fixed order), so an approval and a first run at the same moment are serialized (the run side takes it shared).
    /// </summary>
    Task<bool> IsLockedAsync(IReadOnlyList<string> calculations, Guid? siteId, bool exclusive, CancellationToken ct = default);

    /// <summary>The shared side of the lock: a writer that is about to store a first run of a locking calculation at the site takes it in its transaction.</summary>
    Task EnterSharedAsync(Guid siteId, CancellationToken ct = default);
}

/// <summary>Run 14 R2 (spec R2 2.8): the names of the setting lock seam (pack data keys, the default audit action, the advisory lock key).</summary>
public static class PackSettingLocks
{
    /// <summary>The pack_settings item property listing the calculation names that lock the setting.</summary>
    public const string LockWhenCalculationExists = "lock_when_calculation_exists";

    /// <summary>The pack_settings item property naming the audit action of the lock refusal (pack data; a catalogued name).</summary>
    public const string LockAuditEvent = "lock_audit_event";

    /// <summary>The audit action of a lock refusal when the item names none (own unit).</summary>
    public const string DefaultLockedEvent = "config.packsetting.locked";

    /// <summary>The advisory lock key of the setting lock at one site of the organization (hashtextextended(key, 0)).</summary>
    public static string SiteKey(Guid orgId, Guid siteId) => $"wrenchwell.packsetting.lock:{orgId:D}:{siteId:D}";
}
