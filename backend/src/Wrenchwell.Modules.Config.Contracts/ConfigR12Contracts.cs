namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>Run 12 R1b (SAF-12; Addendum S4, S30; spec R1 section 7 event 8): a later applicability notice version confirmed for a pack at a site.</summary>
public static class PackNoticeEvents
{
    public const string Confirmed = "config.packnotice.confirmed";
}

/// <summary>Run 12 R1b (SAF-12 AC2, AC6) problem codes of the notice confirmation.</summary>
public static class PackNoticeCodes
{
    /// <summary>422: a switch-on of a pack whose notice is in force carries no confirmation of that notice.</summary>
    public const string ConfirmationRequired = "notice_confirmation_required";

    /// <summary>422: the confirmation names another version than the one in force.</summary>
    public const string VersionStale = "notice_version_stale";
}

/// <summary>A confirmed notice: its code and the version the administrator read (SAF-12, spec 5).</summary>
public sealed record NoticeConfirmation(string? Code, int? Version);

/// <summary>POST /packs/{packId}/notices/confirm (SAF-12 AC6): the notice code and version read at the site.</summary>
public sealed record ConfirmPackNotice(string? Code, int? Version, Guid? SiteId);

/// <summary>One statement of a notice (an exclusion or a "records, not certifies" line), data marked counsel_to_confirm (S4).</summary>
public sealed record PackNoticeStatementView(string Code, string Text, bool CounselToConfirm, string Group = "statement");

/// <summary>Run 14 R1 (F1306): one behaviour the pack switch turns on (shown, not confirmed one by one).</summary>
public sealed record PackNoticeTurnsOnView(string Code, string Label);

/// <summary>GET /packs/notices?siteId= (SAF-12, L6): a notice in force at the site for a pack on there.</summary>
public sealed record PackNoticeView(Guid PackId, string PackCode, string PackName, string Code, int Version, DateOnly EffectiveFrom, string Citation, string TextStatus,
    string? Body, IReadOnlyList<PackNoticeStatementView> Statements, bool Confirmed, IReadOnlyList<PackNoticeTurnsOnView>? TurnsOn = null)
{
    /// <summary>Run 15 R5 (FDA-01-AC1, E10): the pack content version the notice was read from (for example 1.0.0), shown with the notice.</summary>
    public string? ContentVersion { get; init; }
}

/// <summary>GET /packs/active?siteId= (SAF-13): the pack codes in force at the site (the product never decides applicability).</summary>
public sealed record ActivePacksView(Guid SiteId, IReadOnlyList<string> Items);

/// <summary>Run 12 R1b (SAF-13 AC3, F559): the sentence added beside the unchanged PEN-52 message of a refused switch-off.</summary>
public static class PackSwitchTexts
{
    public const string RecordsKept = "Records made under this pack are kept; switching it off only hides its entry points.";
}
