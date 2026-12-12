using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- request categories with versioned forms (Run 3 R2b; fork F33; Functional Spec Requests v1 sections 4.1, 14, 15) ----------

/// <summary>One field of a category form version: type text, number, date, pick, checkbox or yesno; visibleToAnonymous default off.</summary>
public sealed record CategoryFieldView(string Key, string Label, string Type, bool Required, IReadOnlyList<string> Options, bool VisibleToAnonymous);

/// <summary>A field as an administrator sends it; omitted booleans are false (required off, visible to anonymous off).</summary>
public sealed record CategoryFieldInput(string? Key, string? Label, string? Type, bool? Required, IReadOnlyList<string>? Options, bool? VisibleToAnonymous);

/// <summary>One stored form version of a category (the history list of GET /admin/requests/categories/{id}).</summary>
public sealed record CategoryVersionView(int Version, string? Note, DateTimeOffset CreatedAt, string? CreatedByName, IReadOnlyList<CategoryFieldView> Fields);

/// <summary>
/// A category as administrators see it. <see cref="Version"/> and <see cref="Fields"/> are the current form version;
/// <see cref="Versions"/> (newest first) is present on the single-category read only. <see cref="SystemCode"/> "other" marks
/// the locked category that cannot be retired.
/// </summary>
public sealed record RequestCategoryView(
    Guid Id,
    string Name,
    string? SystemCode,
    bool Active,
    Guid? DefaultTeamId,
    string? DefaultTeamName,
    int SortOrder,
    int Version,
    IReadOnlyList<CategoryFieldView> Fields,
    DateTimeOffset UpdatedAt,
    int RowVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CategoryVersionView>? Versions = null)
{
    /// <summary>Run 13b R3 (HR21, HCF-46): a request in the category carries the safety flag.</summary>
    public bool SetsSafetyFlag { get; init; }

    /// <summary>Run 13b R3 (HR21, HCF-46): the lowest urgency a request in the category takes (low, normal or urgent; null for none); never lowers one.</summary>
    public string? UrgencyFloor { get; init; }

    /// <summary>Run 13b R3 (M262): the pack item a category was provisioned from (null for an organization's own category).</summary>
    public string? PackItemCode { get; init; }
}

/// <summary>
/// POST and PUT /admin/requests/categories. Fields null on PUT = the form is unchanged; a changed field list writes the next
/// version (the stored versions never change). <see cref="Note"/> is the version note.
/// </summary>
public sealed record SaveRequestCategory(
    string? Name,
    Guid? DefaultTeamId,
    int? SortOrder,
    bool? Active,
    IReadOnlyList<CategoryFieldInput>? Fields,
    string? Note,
    int? RowVersion,
    bool? SetsSafetyFlag = null, // Run 13b R3 (HCF-46): null keeps the stored value
    string? UrgencyFloor = null); // Run 13b R3 (HCF-46): low, normal or urgent; "" clears it; null keeps the stored value

/// <summary>
/// Run 13b R3 (HR21, HCF-46, additive): who else is told of a safety-flagged request (for example the roles a pack's setting names); the
/// built reviewer path is kept. A port so the pack's rule lives in the pack module (no pack literal in core).
/// </summary>
public interface ISafetyAlertRecipients
{
    Task<IReadOnlyList<Guid>> RecipientsAsync(Guid siteId, Guid? categoryId, string? categoryPackItemCode, CancellationToken ct = default);
}

/// <summary>Run 13b R3 (HCF-46): the urgency order (low, normal, urgent) and the floor rule.</summary>
public static class RequestUrgencyFloor
{
    public static readonly string[] Order = ["low", "normal", "urgent"];

    /// <summary>The urgency raised to the floor; never lowered; an unknown value is kept.</summary>
    public static string? Apply(string? urgency, string? floor)
    {
        var u = Array.IndexOf(Order, urgency ?? "normal");
        var f = Array.IndexOf(Order, floor ?? string.Empty);
        if (f < 0) return urgency;
        if (u < 0) return urgency ?? Order[f];
        return Order[Math.Max(u, f)];
    }
}

public sealed record CategoryActionBody(int? RowVersion, string? Note);

/// <summary>An active category as the request forms offer it (staff lookups: every field; public form: only fields visible to anonymous).</summary>
public sealed record LookupCategory(Guid Id, string Name, int Version, IReadOnlyList<CategoryFieldView> Fields);

// ---------- routing (fork F34; spec 14; WRQ-10) ----------

public sealed record RoutingRuleView(
    Guid Id,
    Guid SiteId,
    string SiteName,
    Guid? CategoryId,
    string? CategoryName,
    Guid? LocationId,
    string? LocationLabel,
    Guid TeamId,
    string TeamName,
    bool TeamActive,
    bool Active,
    DateTimeOffset? RetiredAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

/// <summary>POST and PUT /admin/requests/routing-rules: a category and/or a location subtree of one site, to a team. The site never changes.</summary>
public sealed record SaveRoutingRule(Guid? SiteId, Guid? CategoryId, Guid? LocationId, Guid? TeamId, int? RowVersion);

public sealed record RoutingActionBody(int? RowVersion, string? Note);

/// <summary>The default queue of one site; <see cref="TeamId"/> null when the site has none yet (intake links cannot be enabled there).</summary>
public sealed record SiteQueueView(Guid SiteId, string SiteName, Guid? TeamId, string? TeamName, bool? TeamActive, int? RowVersion);

public sealed record SaveSiteQueue(Guid? TeamId);
