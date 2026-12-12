using Wrenchwell.Modules.Audit.Contracts;

namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>Item types of the configuration change log (scr-plt-configchange-list filter values).</summary>
public static class ConfigItemTypes
{
    public const string Setting = "setting";
    public const string ListValue = "list_value";
    public const string CustomField = "custom_field";
    public const string Numbering = "numbering_sequence";
    public const string PackSwitch = "pack_switch";
    public const string IdentityProvider = "identity_provider";
    public const string Calendar = "business_calendar";
    public const string Template = "template";

    public static readonly string[] All = [Setting, ListValue, CustomField, Numbering, PackSwitch, IdentityProvider, Calendar, Template];
}

/// <summary>
/// The configuration change log (PLT-36 AC1, PLT-45 AC2): one entry per configuration edit, pointing at the audit event
/// that holds the old and new values. Written in the same unit of work as the change and its audit event.
/// </summary>
public interface IConfigChangeLog
{
    Task RecordAsync(string itemType, Guid itemId, string summary, string? note, AuditRef audit, CancellationToken ct = default);
}

/// <summary>
/// Creator-cannot-approve (decisions D33/D34, now an organization setting, default On): the setting is a rule value
/// (platform.approval_defaults / creator_cannot_approve); an organization's own approved version wins.
/// </summary>
public interface IApprovalPolicy
{
    Task<bool> CreatorCannotApproveAsync(CancellationToken ct = default);

    /// <summary>Throws Forbidden with <paramref name="message"/> when the setting is On and the actor created the item.</summary>
    Task EnsureNotCreatorAsync(Guid creatorId, Guid actorId, string message, CancellationToken ct = default);

    /// <summary>
    /// Fixed separation of duties (R6f observation 7, D84), not switchable by the setting: refuses (403) when the actor is
    /// the creator or acts on the creator's behalf through a delegation. Used for rule-set and retention-policy approvals.
    /// </summary>
    void EnsureSeparateApprover(Guid creatorId, Guid actorId, string message);
}

/// <summary>Numbering sequences (PLT-36 AC5): gap-tolerant, never reuses a number, safe under concurrency (row lock).</summary>
public interface INumberingService
{
    Task<string> NextAsync(string appliesTo, Guid? siteId = null, CancellationToken ct = default);
}

/// <summary>Effective pack switches (PLT-12): a site override wins over the organization switch for that site only.</summary>
public interface IPackSwitches
{
    Task<bool> IsActiveAsync(string packCode, Guid? siteId, CancellationToken ct = default);

    /// <summary>Run 9 R3-FIX X6: the effective state of several packs at a site in one lookup (the codes that are on).</summary>
    Task<IReadOnlySet<string>> ActiveAsync(IReadOnlyCollection<string> packCodes, Guid? siteId, CancellationToken ct = default);
}

/// <summary>
/// Run 9 R2 (PEN-13, PEN-14, PEN-17, PEN-18; Addendum D1, fork K511): told inside the switch's unit of work when a pack is switched on for the
/// organization or a site, so the owning module materializes the pack's registered content as tenant rows (signature level rows, attribute
/// definitions, transaction types). Idempotent; a failure rolls the switch back.
/// </summary>
public interface IPackSwitchObserver
{
    Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>
    /// Run 14 R1 (RR4, F6; spec R1 4.1): told inside the adopt's unit of work after an organization or site moved to a newer content version of
    /// the pack (the new version is pinned). Additive and append-only: an observer adds what the newer content has and never removes, edits a
    /// running clock or moves a due date. The default does nothing (the clock templates, PMs and review templates stay as they are until a
    /// later round adds their publish-version path; the adopt answer lists them as not yet applied).
    /// </summary>
    Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        Task.CompletedTask;
}

/// <summary>Organization configuration baseline seeded at provisioning (lists, numbering sequences). Idempotent.</summary>
public interface IConfigBaseline
{
    Task EnsureAsync(CancellationToken ct = default);
}

// ---------- organization settings (scr-plt-orgsettings-detail) ----------

public sealed record OrganizationInfo(Guid Id, string Code, string Name, string DefaultTimeZone, string Status);

/// <summary>A platform default with its source (rule provenance, ui-spec section 4).</summary>
public sealed record DefaultValue(string Key, decimal? Number, bool? Bool, string? Unit, string? Citation, int Version, DateOnly EffectiveFrom);

public sealed record PolicySettings(
    int PasswordMinLength,
    int PasswordHistoryDepth,
    int? PasswordAgingDays,
    int LockoutThreshold,
    int LockoutMinutes,
    int SessionIdleMinutes,
    int SessionAbsoluteMinutes,
    int ImportDraftDays);

public sealed record BrandingSettings(string LicenseeDisplayName, string? TopBar, bool HasLogo, string? LogoName, string? LogoContentType);

public sealed record SettingsView(
    Guid Id,
    OrganizationInfo Organization,
    string LicenseeDisplayName,
    BrandingSettings Branding,
    PolicySettings Policy,
    bool DiagnosticsOptIn,
    bool SsoEnabled,
    bool CreatorCannotApprove,
    bool MailSecretSet,
    int RowVersion,
    IReadOnlyList<DefaultValue> PlatformDefaults,
    IReadOnlyList<string> TopBarPalette,
    DateTimeOffset UpdatedAt,
    string? UpdatedByName);

public sealed record UpdateOrganizationSettings(string LicenseeDisplayName, int RowVersion, string? Note);

public sealed record UpdateBranding(string? TopBar, int RowVersion, string? Note);

public sealed record UploadLogo(string FileName, string ContentType, string DataBase64, int RowVersion, string? Note);

public sealed record UpdatePolicy(
    int? PasswordMinLength,
    int? PasswordHistoryDepth,
    int? PasswordAgingDays,
    int? LockoutThreshold,
    int? LockoutMinutes,
    int? SessionIdleMinutes,
    int? SessionAbsoluteMinutes,
    int RowVersion,
    string? Note,
    System.Text.Json.JsonElement ImportDraftDays = default)
{
    // UX1 contract A: ImportDraftDays (days an unfinished import is kept, 1 to 365) is a JsonElement so that an absent
    // value keeps the stored one (Run 1 clients send no such field) while an explicit null or blank is refused (422).
}

public sealed record UpdateDiagnostics(bool DiagnosticsOptIn, int RowVersion, string? Note);

public sealed record UpdateApprovals(bool CreatorCannotApprove, string? Note);

/// <summary>Branding for every signed-in user (PLT-38): name, top bar token and whether a logo exists.</summary>
public sealed record BrandingView(string LicenseeDisplayName, string? TopBar, bool HasLogo);

/// <summary>Printed-output header (fn-plt-branding-render): name always, logo only when one is stored.</summary>
public sealed record PrintHeader(string LicenseeDisplayName, string? LogoContentType, string? LogoBase64);

/// <summary>The printed-output header for other modules (labels, R5): fn-plt-branding-render behind a contract.</summary>
public interface IPrintBranding
{
    Task<PrintHeader> PrintHeaderAsync(CancellationToken ct = default);
}

// ---------- configuration change log (scr-plt-configchange-list) ----------

public sealed record ConfigChangeRow(
    Guid Id,
    DateTimeOffset At,
    Guid ById,
    string ByName,
    string ItemType,
    Guid ItemId,
    string Summary,
    string? Note,
    Guid AuditEventId);

public sealed record ConfigChangeQuery(string? Search, string? ItemType, DateOnly? From, DateOnly? To, int Page, int PageSize, Wrenchwell.SharedKernel.SortRequest? Sort = null);

public sealed record ConfigChangePage(IReadOnlyList<ConfigChangeRow> Items, int Total, int PageNumber, int PageSize);

// ---------- configuration lists (ref-plt-config-lists) ----------

public sealed record ConfigValueView(Guid Id, string Code, string Label, int SortOrder, bool Active, bool SystemDefined, string MeaningFlags, int RowVersion, bool InUse);

public sealed record ConfigListView(Guid Id, string Kind, string OwningArea, string Name, bool IsSystemLocked, IReadOnlyList<ConfigValueView> Values);

public sealed record AddListValue(string Code, string Label, int? SortOrder, string? Note);

public sealed record UpdateListValue(string? Code, string Label, int SortOrder, int RowVersion, string? Note);

public sealed record NoteBody(string? Note);

// ---------- custom fields (ref-plt-custom-fields) ----------

public sealed record CustomFieldView(
    Guid Id,
    string AppliesTo,
    Guid? AssetClassId,
    string Label,
    string DataKind,
    IReadOnlyList<string>? Choices,
    bool Required,
    string? HelpText,
    bool Active,
    int SortOrder,
    bool HasValues,
    int RowVersion);

public sealed record SaveCustomField(
    string AppliesTo,
    Guid? AssetClassId,
    string Label,
    string DataKind,
    IReadOnlyList<string>? Choices,
    bool Required,
    string? HelpText,
    int? SortOrder,
    int? RowVersion,
    string? Note);

// ---------- numbering (ref-plt-numbering) ----------

public sealed record NumberingView(
    Guid Id,
    string Name,
    string AppliesTo,
    string? Prefix,
    long NextNumber,
    int Digits,
    string RestartRule,
    string ScopeKind,
    Guid? SiteId,
    string? SiteName,
    string NextPreview,
    int RowVersion);

public sealed record UpdateNumbering(string? Prefix, int Digits, string RestartRule, long? NextNumber, int RowVersion, string? Note);

// ---------- packs (ref-plt-pack-switches, ref-plt-pack-content) ----------

/// <summary>Run 12 R1b (SAF-13 AC1): the site override row also names its reason (who and when are on the pack row).</summary>
public sealed record PackSiteState(Guid SiteId, string SiteName, string? Override, bool Effective, string? Reason = null, DateTimeOffset? ChangedAt = null);

public sealed record PackSwitchView(
    Guid PackId,
    string Code,
    string Name,
    string OrganizationState,
    string? OrganizationReason,
    DateTimeOffset? ChangedAt,
    string? ChangedByName,
    bool HasContent,
    IReadOnlyList<PackSiteState> Sites);

/// <summary>State "on" or "off"; "inherit" removes a site override (site scope only).</summary>
/// <remarks>Run 12 R1b (SAF-12): a switch-on confirms the applicability notices in force (code and version each).</remarks>
public sealed record SetPackSwitch(string Scope, Guid? SiteId, string State, string Reason, IReadOnlyList<NoticeConfirmation>? NoticeConfirmations = null);

/// <remarks>Run 12 R1b (spec 5, 6): the hash prefix of the loaded file and the key id of a signed import.</remarks>
public sealed record PackContentVersionView(Guid Id, string Version, string SourceCitation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, DateOnly ReleasedOn, string Status, string ContentsSummary,
    string? HashPrefix = null, string? SignedKeyId = null,
    string? ContentStatus = null, string? UnverifiedReason = null); // Run 13 R1 (FL26, FLT-09 AC4): the content status the file states (unverified until the release gates close)

public sealed record PackFlagView(string Code, string Name, string Meaning, string? SourceCitation);

public sealed record PackCatalogEntry(Guid PackId, string Code, string Name, string InstalledVersion, bool ActiveForOrganization, IReadOnlyList<PackContentVersionView> Versions, IReadOnlyList<PackFlagView> Flags,
    IReadOnlyList<PackRuleSetView> RuleSets);

/// <summary>PLT-37 AC7 (R6d): a loaded rule set of a pack (core: the platform rule sets), read only, with its citation and values.</summary>
public sealed record PackRuleSetView(string Name, int Version, string? SourceCitation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, IReadOnlyList<PackRuleValueView> Values);

public sealed record PackRuleValueView(string Key, string Value, string? Unit, string? Citation, DateOnly EffectiveFrom, DateOnly? EffectiveTo);
