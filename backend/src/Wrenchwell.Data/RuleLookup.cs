using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>A rule value with the citation and version that applied on the date asked (PDM section 8).</summary>
public sealed record RuleValueAsOf(string SetName, int SetVersion, string Key, decimal? Number, bool? Bool, string? Text, string? Json, string? Unit, string? Citation,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo);

/// <summary>
/// As-of lookup of rule data (PLT-37). The organization's own approved version wins over the platform or pack default.
/// Runs inside the caller's tenant scope (dual-scope RLS shows platform rows plus the organization's own).
/// </summary>
public sealed class RuleLookup(AppDbContext db, IClock clock)
{
    public async Task<RuleValueAsOf> GetAsync(string setName, string key, DateOnly? asOf = null, CancellationToken ct = default) =>
        await TryGetAsync(setName, key, asOf, ct) ?? throw new InvalidOperationException($"Rule {setName}/{key} has no approved value (system seed missing?).");

    /// <summary>
    /// The value that applied on the date, or null when the key has no approved value: how an optional key that is unset
    /// ("none until set", for example <see cref="RuleSets.WorkOrderApprovalThresholdUsd"/>) is represented. Rule values are
    /// typed and never null (ck_rule_value_kind_matches), so "none" is the absence of a value row, not a null value.
    /// </summary>
    public async Task<RuleValueAsOf?> TryGetAsync(string setName, string key, DateOnly? asOf = null, CancellationToken ct = default)
    {
        var date = asOf ?? DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var ignoreOrganizationVersions = RuleSets.IgnoresOrganizationVersions(setName);
        var row = await (
            from s in db.Set<RuleSet>()
            join v in db.Set<RuleValue>() on s.Id equals v.RuleSetId
            // a superseded version still answers for dates inside its own effective range (it keeps the effective_to it was given)
            where s.Name == setName && (s.Status == "approved" || s.Status == "superseded")
                  // R6g item 4 (D87): an organization version of a platform-only set never applies, also one approved before R6f/R6g
                  && (s.OrgId == null || !ignoreOrganizationVersions)
                  && s.EffectiveFrom <= date && (s.EffectiveTo == null || s.EffectiveTo > date)
                  && v.RuleKey == key
                  && v.EffectiveFrom <= date && (v.EffectiveTo == null || v.EffectiveTo > date)
            orderby s.OrgId == null, s.Version descending, v.EffectiveFrom descending
            select new RuleValueAsOf(s.Name, s.Version, v.RuleKey, v.ValueNumber, v.ValueBool, v.ValueText, v.ValueJson, v.Unit, v.Citation ?? s.SourceCitation,
                v.EffectiveFrom > s.EffectiveFrom ? v.EffectiveFrom : s.EffectiveFrom,
                v.EffectiveTo == null ? s.EffectiveTo : s.EffectiveTo == null || v.EffectiveTo < s.EffectiveTo ? v.EffectiveTo : s.EffectiveTo))
            .FirstOrDefaultAsync(ct);
        return row;
    }

    public async Task<int> IntAsync(string setName, string key, CancellationToken ct = default) =>
        (int)((await GetAsync(setName, key, null, ct)).Number ?? throw new InvalidOperationException($"Rule {setName}/{key} is not a number."));

    public async Task<bool> BoolAsync(string setName, string key, CancellationToken ct = default) =>
        (await GetAsync(setName, key, null, ct)).Bool ?? throw new InvalidOperationException($"Rule {setName}/{key} is not a boolean.");
}

public static class RuleSets
{
    public const string Security = "platform.security_defaults";
    public const string Operational = "platform.operational_defaults";
    public const string Approval = "platform.approval_defaults";

    /// <summary>
    /// Custody rules (AST-30 / INV-29, Functional Spec Custody v1 section 5): custody.default_due_hours (1 to 2160),
    /// custody.max_due_days (1 to 365), custody.overdue_escalation_hours (1 to 720), custody.overdue_reminder_enabled.
    /// Organization-overridable (not in <see cref="PlatformOnly"/>); the limits are enforced by the custody service.
    /// </summary>
    public const string Custody = "assets.custody";

    /// <summary>
    /// Work order timestamps (Run 3 R1a, Functional Spec Work Orders v1 section 5; WOM-42): key
    /// <see cref="WorkOrderLateMarginMinutes"/> (15 minutes; an occurred-at earlier than now by more than this needs a late
    /// reason). Organization-overridable. Citation "orchestrator default 2026-11-02, to confirm".
    /// </summary>
    public const string WorkOrderTimestamps = "workorders.timestamps";

    /// <summary>Key of <see cref="WorkOrderTimestamps"/>: the late-entry margin in minutes.</summary>
    public const string WorkOrderLateMarginMinutes = "workorders.late_margin_minutes";

    /// <summary>
    /// Work order list (Run 3, Functional Spec Work Orders v1 section 5): key <see cref="WorkOrderBulkMaxSelection"/> (100
    /// orders per bulk action). Organization-overridable. Citation "orchestrator default 2026-11-02, to confirm".
    /// </summary>
    public const string WorkOrderList = "workorders.list";

    /// <summary>Key of <see cref="WorkOrderList"/>: the most orders one bulk action may select.</summary>
    public const string WorkOrderBulkMaxSelection = "workorders.bulk_max_selection";

    /// <summary>
    /// Work order approvals (Run 3 R3b, M036, fork F49; Functional Spec Work Orders v1 sections 5 and 6.3; WOM-34): keys
    /// <see cref="WorkOrderApprovalThresholdUsd"/> and <see cref="WorkOrderAfterFactApprovalHours"/>, both "none until set":
    /// the platform set is seeded with NO value (system-seed.json lists them under unset_keys), so
    /// <see cref="RuleLookup.TryGetAsync"/> answers null (no threshold; the emergency exemption is not configured) until an
    /// organization approves its own version. Organization-overridable. Citation "orchestrator default 2026-11-02, to confirm".
    /// </summary>
    public const string WorkOrderApproval = "workorders.approval";

    /// <summary>Key of <see cref="WorkOrderApproval"/>: the estimated cost (USD) at or above which an order needs approval; unset = no threshold.</summary>
    public const string WorkOrderApprovalThresholdUsd = "workorders.approval.threshold_default_usd";

    /// <summary>Key of <see cref="WorkOrderApproval"/>: the after-the-fact approval window (hours) of an emergency exemption; unset = no exemption.</summary>
    public const string WorkOrderAfterFactApprovalHours = "workorders.approval.after_fact_approval_hours";

    /// <summary>
    /// Public intake and request settings (Run 3 R2a, Functional Spec Requests v1 section 6, policy public-intake): keys intake.*
    /// (rate limits, form token life, minimum fill time, confirmation link life, unconfirmed expiry, status lookups, notices, photo
    /// caps, and from Run 3 R7b (F137) intake.rotation_grace_days_max, the most days an old link keeps working after a rotation,
    /// held to 1 to 90 where it is read) and requests.* (spam retention, needs-information flag, safety acknowledgement, duplicate
    /// guard). Organization-overridable; the limits are enforced by the requests service. Citation "orchestrator default 2026-11-02, to confirm".
    /// </summary>
    public const string RequestsIntake = "requests.intake";

    /// <summary>
    /// Request triage settings (Run 3 R3a, M035; contract forks F40 and F42): requests.contact_mail_max_attempts and
    /// requests.contact_mail_backoff_minutes (the requester email outbox), requests.duplicate_window_days and
    /// requests.duplicate_min_score (possible duplicates). Citation "orchestrator default 2026-11-02, to confirm".
    /// </summary>
    public const string RequestsTriage = "requests.triage";

    /// <summary>
    /// Signing rules (Run 3 R4b, contract forks F62 and F63; Functional Spec Checklists v1 section 10, ruling D9): the
    /// shared-device signing idle time, the step-up throttle (count within a window, then a wait) and the administrators'
    /// notice threshold, and whether Part-11-style signing is on. Organization-overridable (the organization approves its own
    /// version to switch Part-11-style on). Citation "orchestrator default 2026-11-03, to confirm".
    /// </summary>
    public const string WorkOrderSignature = "workorders.signature";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: minutes of inactivity after which a shared-device session ends (D9; default 10).</summary>
    public const string SignatureSharedIdleMinutes = "signature.shared_idle_minutes";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: failed signing attempts within the window before a wait.</summary>
    public const string SignatureFailureThrottleCount = "signature.failure_throttle_count";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: the window (minutes) failed signing attempts are counted in.</summary>
    public const string SignatureFailureWindowMinutes = "signature.failure_window_minutes";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: the wait (seconds) after the throttle count is reached.</summary>
    public const string SignatureThrottleSeconds = "signature.throttle_seconds";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: the failed attempts within the window at which the administrators are told.</summary>
    public const string SignatureFailuresNoticeCount = "signature.failures_notice_count";

    /// <summary>
    /// Key of <see cref="WorkOrderSignature"/> (review round 2, F167): the wrong signature PINs of one person within
    /// <see cref="SignaturePinSuspendHours"/> at which the PIN method is paused for that person (the password still signs).
    /// </summary>
    public const string SignaturePinSuspendCount = "signature.pin_failures_suspend_count";

    /// <summary>Key of <see cref="WorkOrderSignature"/> (review round 2, F167): the window (hours) wrong signature PINs are counted in.</summary>
    public const string SignaturePinSuspendHours = "signature.pin_failures_suspend_hours";

    /// <summary>Key of <see cref="WorkOrderSignature"/>: Part-11-style signing switched on for the organization (off by default).</summary>
    public const string SignaturePart11Enabled = "signature.part11_enabled";

    /// <summary>Platform request and idempotency limits (R6d; Run 8 D10): the one platform-only set with an operator-installed per-organization exception.</summary>
    public const string RequestLimits = "platform.request_limits";

    /// <summary>
    /// Run 8 (Addendum D4, D5, D26; MS2, R8-24, R8-25, R8-42, R8-44, DS3, DS5): offline sign-in, auto-lock, PIN failures,
    /// workstation idle, final-sync window, device staleness, refresh lifetimes and the personal-device cap. Organization-
    /// overridable (DS3 workflow); the code clamps every value to its bounds whatever the row says (fork F-G3-3).
    /// </summary>
    public const string MobileSecurity = "mobile.security";

    /// <summary>Run 8 (D27, D29, D35; OS2, R8-22): horizon, storage and upload limits, tombstone and token retention.</summary>
    public const string MobileSync = "mobile.sync";

    /// <summary>Run 8 (D19, R8-09): per-platform minimum and recommended app version and update URLs; empty = no minimum yet.</summary>
    public const string MobileAppVersion = "mobile.app_version";

    /// <summary>
    /// Platform rule sets that hold security settings or security and resource limits (R6f finding 5, D84; R6g items 3 and 4,
    /// D87): the operator's, never an organization's to override, since an organization version could weaken them. Sign-in,
    /// MFA, sessions and PINs; key lifetime and reset cooldown; request rates; upload types and sizes, page size and import
    /// rows; tenant usage limits; notification delivery retries, batch size and mail timeout. Drafts are refused, approval
    /// is refused, and the as-of lookup ignores any organization version of these sets, except the operator-installed
    /// request limits of <see cref="OperatorInstalledPerOrganization"/>.
    /// Not listed, by design: platform.approval_defaults (the organization's own creator-cannot-approve setting, written by
    /// the settings screen; rule and retention approvals enforce separation regardless) and platform.location_defaults
    /// (a soft display warning, not a limit).
    /// </summary>
    public static readonly IReadOnlyList<string> PlatformOnly =
    [
        Security, Operational, "platform.identity_defaults", "platform.request_limits", "platform.operations_defaults", "platform.notification_defaults",
    ];

    /// <summary>
    /// Platform-only sets of which the operator may install a version for one organization (PLT-49 AC1: a different request
    /// limit for one organization). Organizations still cannot draft or approve one; the lookup honours an installed one.
    /// </summary>
    public static readonly IReadOnlyList<string> OperatorInstalledPerOrganization = ["platform.request_limits"];

    public static bool IsPlatformOnly(string setName) => PlatformOnly.Contains(setName, StringComparer.Ordinal);

    /// <summary>Whether the as-of lookup ignores organization versions of the set (platform-only, not operator-installed per organization).</summary>
    public static bool IgnoresOrganizationVersions(string setName) =>
        IsPlatformOnly(setName) && !OperatorInstalledPerOrganization.Contains(setName, StringComparer.Ordinal);
}

/// <summary>
/// Run 8 shared mobile rule reads (review fix R1a-8): ONE reader per bounded value, so the sign-in device upsert and the
/// registration call can never drift. Values are rule data (mobile.security), clamped to their admin bounds in code.
/// </summary>
public static class MobileRules
{
    /// <summary>DS4: the most ACTIVE PERSONAL devices one user may hold (default 5, bounds 1..20).</summary>
    public static async Task<int> PersonalDeviceCapAsync(RuleLookup rules, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(RuleSets.MobileSecurity, "max_personal_devices", null, ct);
        return Math.Clamp(v?.Number is { } n ? (int)n : 5, 1, 20);
    }
}
