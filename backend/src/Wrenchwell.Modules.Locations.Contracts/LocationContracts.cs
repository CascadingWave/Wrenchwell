namespace Wrenchwell.Modules.Locations.Contracts;

// ---------- contracts other modules use (the asset builder, timeline, imports) ----------

/// <summary>One location node as other modules see it. <see cref="Level"/> is 1 for a site, 2 for its children, and so on.</summary>
public sealed record LocationRef(
    Guid Id,
    string Name,
    string? ShortCode,
    Guid NodeTypeId,
    string NodeTypeName,
    Guid? ParentId,
    bool IsRoot,
    string Status,
    Guid SiteId,
    int Level);

/// <summary>One step of an ancestor path, site first.</summary>
public sealed record LocationPathItem(Guid Id, string Name, string? ShortCode, Guid NodeTypeId, string NodeTypeName, string Status, int Level);

/// <summary>
/// Read-only questions about the location tree (AST-01, PLT-11 AC5) for other modules. Answers are organization-scoped
/// (row-level security plus the tenant filter); they do not apply the signed-in user's site scope - the calling module
/// enforces its own permissions. An id of another organization behaves exactly like an absent id.
/// </summary>
public interface ILocationDirectory
{
    Task<LocationRef?> FindAsync(Guid locationId, CancellationToken ct = default);

    /// <summary>The site (root node) the location belongs to, or null when the location does not exist.</summary>
    Task<Guid?> SiteOfAsync(Guid locationId, CancellationToken ct = default);

    /// <summary>
    /// PLT-11 AC5: true only when the location exists and neither it nor any ancestor (its site included) is closed.
    /// A new asset (or a new child location) may be placed only where this is true.
    /// </summary>
    Task<bool> IsOpenForNewAssetsAsync(Guid locationId, CancellationToken ct = default);

    /// <summary>Ancestors and the node itself, site first; empty when the location does not exist.</summary>
    Task<IReadOnlyList<LocationPathItem>> AncestorPathAsync(Guid locationId, CancellationToken ct = default);

    /// <summary>"Site / Building / Floor / Room" for each id that exists (one query for a page of rows).</summary>
    Task<IReadOnlyDictionary<Guid, string>> PathTextsAsync(IEnumerable<Guid> locationIds, CancellationToken ct = default);

    /// <summary>Roll-ups (fn-ast-rollup, current tree): the node and every node below it, or only those below.</summary>
    Task<IReadOnlyList<Guid>> DescendantIdsAsync(Guid locationId, bool includeSelf = true, CancellationToken ct = default);
}

// ---------- API shapes (scr-ast-location-list / add / detail, ref-ast-location-types) ----------

public sealed record LocationTreeNode(
    Guid Id,
    string Name,
    string? ShortCode,
    Guid NodeTypeId,
    string NodeTypeName,
    Guid? ParentId,
    bool IsRoot,
    string Status,
    int Level,
    int ChildCount);

/// <summary>One level of the tree (children of a parent, or the sites in scope) plus the depth guidance from rule data.</summary>
public sealed record LocationTreeLevel(IReadOnlyList<LocationTreeNode> Items, int TreeLevels, DepthGuidance Guidance);

/// <summary>Soft warning above the configured number of levels (rule platform.location_defaults / location.depth_warning_levels).</summary>
public sealed record DepthGuidance(int? WarnAboveLevels, string? Citation, bool Exceeded);

public sealed record LocationSearchRow(Guid Id, string Name, string? ShortCode, Guid NodeTypeId, string NodeTypeName, string Path, string Status, int Level);

public sealed record LocationPage(IReadOnlyList<LocationSearchRow> Items, int Total, int PageNumber, int PageSize);

public sealed record LocationChildRow(Guid Id, string Name, string? ShortCode, string NodeTypeName, string Status);

public sealed record LocationAssetRow(Guid Id, string Tag, string Name, string Status);

public sealed record LocationMoveView(Guid Id, DateTimeOffset MovedAt, string ByName, Guid PreviousParentId, string PreviousParentPath, Guid NewParentId,
    string NewParentPath, string Reason, int? AssetsAffected);

public sealed record LocationDetail(
    Guid Id,
    string Name,
    string? ShortCode,
    Guid NodeTypeId,
    string NodeTypeName,
    Guid? ParentId,
    string? ParentPath,
    bool IsRoot,
    string? Description,
    string? ExternalKey,
    string Status,
    int RowVersion,
    Guid SiteId,
    string SiteName,
    string? SiteShortCode,
    string SiteTimeZone,
    int Level,
    IReadOnlyList<LocationPathItem> Path,
    string? ClosedAncestorName,
    DepthGuidance Guidance,
    IReadOnlyList<LocationChildRow> Children,
    int AssetCount,
    IReadOnlyList<LocationAssetRow> Assets,
    IReadOnlyList<LocationMoveView> Moves,
    DateTimeOffset UpdatedAt,
    string? UpdatedByName,
    IReadOnlyList<LocationFieldValue>? Fields = null,
    IReadOnlyList<LocationFlagView>? PackFlags = null,
    IReadOnlyList<LocationFlagOption>? AvailableFlags = null,
    IReadOnlyList<LocationHoldView>? Holds = null, // Run 9 R5 (PEN-37-AC6, A13, T8): the open holds of this node, of its child nodes, and the instant read
    IReadOnlyList<LocationHoldView>? ChildHolds = null,
    DateTimeOffset? AsOf = null);

/// <summary>Run 9 R5 (PEN-37): an open hold on a location node (a portion of a building is a child node, A13).</summary>
public sealed record LocationHoldView(Guid Id, string State, Guid LocationId, string? LocationName, string ReasonLabel, string? ReasonNote, DateTimeOffset StartedAt,
    string TargetKind = "location_node", Guid? TargetId = null);

public sealed record LocationInput(string? Name, Guid? NodeTypeId, Guid? ParentId, string? ShortCode, string? Description, string? ExternalKey);

public sealed record LocationUpdate(string? Name, Guid? NodeTypeId, string? ShortCode, string? Description, string? ExternalKey, int RowVersion);

public sealed record MoveLocation(Guid? NewParentId, string? Reason, int RowVersion);

public sealed record LocationStatusChange(string? Reason, int RowVersion);

/// <summary>Result of a subtree move: the moved node, the move record, how many nodes moved with it.</summary>
public sealed record MoveResult(LocationDetail Location, Guid MoveId, int NodesMoved, int AssetsAffected);

public sealed record LocationTypeView(
    Guid Id,
    string Name,
    string? LevelGuidance,
    bool IsRootType,
    bool Active,
    IReadOnlyList<Guid> AllowedParentTypeIds,
    int NodeCount,
    int RowVersion);

public sealed record SaveLocationType(string? Name, string? LevelGuidance, IReadOnlyList<Guid>? AllowedParentTypeIds, int? RowVersion, string? Note);

public sealed record LocationTypeStatusChange(string? Reason);

// ---------- Run 9 R4 (PEN-40, PEN-39; Addendum D18, K530): custom fields and pack flags on locations and storerooms ----------

/// <summary>The R4 location audit events (spec 7); each is backticked in docs/audit/event-catalog.md.</summary>
public static class LocationsR4Events
{
    public const string FieldsUpdated = "locations.location.fields_updated";
    public const string FlagSet = "locations.packflag.set";
    public const string FlagCleared = "locations.packflag.cleared";
    public const string FlagRefused = "locations.packflag.refused";
}

/// <summary>The R4 location problem codes (spec 5).</summary>
public static class LocationsR4Codes
{
    public const string FlagNotForLocation = "flag_not_for_location";
    public const string FieldInvalid = "custom_field_invalid";
    public const string PackOffText = "This flag's pack is not switched on for this site.";
}

/// <summary>One custom field value of a location or storeroom, as text (boolean true/false, date yyyy-MM-dd, number invariant).</summary>
public sealed record LocationFieldValue(Guid DefinitionId, string Label, string DataKind, bool Required, string? Value);

public sealed record LocationFieldsView(IReadOnlyList<LocationFieldValue> Fields, IReadOnlyList<LocationFlagView> PackFlags, IReadOnlyList<LocationFlagOption> AvailableFlags);

public sealed record LocationFieldInput(Guid? DefinitionId, string? Value);

public sealed record SaveLocationFields(IReadOnlyList<LocationFieldInput>? Fields);

/// <summary>A live pack flag of a location or storeroom; PackOn false when its pack has since been switched off at the site.</summary>
public sealed record LocationFlagView(string Code, string Name, string? Note, DateTimeOffset SetAt, string? SetByName, bool PackOn);

/// <summary>A flag definition that can be set on a location or storeroom now (its pack is on at the site).</summary>
public sealed record LocationFlagOption(string Code, string Name, string AppliesTo);

/// <summary>The body of a pack flag set (the AssetService shape).</summary>
public sealed record SetLocationPackFlag(string? Code, string? Note);
