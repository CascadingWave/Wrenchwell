namespace Wrenchwell.Data.Entities;

/// <summary>A tenant-owned row: org_id NOT NULL, FORCE RLS (PDM Decision 2).</summary>
public interface ITenantOwned
{
    Guid OrgId { get; set; }
}

/// <summary>A dual-scope or optional-org row: org_id NULL means platform or pack content.</summary>
public interface IOptionalOrg
{
    Guid? OrgId { get; set; }
}

/// <summary>Optimistic concurrency token: an UPDATE must write old + 1 (tg_bump_row_version).</summary>
public interface IVersioned
{
    int RowVersion { get; set; }
}

/// <summary>Universal audit columns (PDM section 2).</summary>
public interface IAuditColumns
{
    DateTimeOffset CreatedAt { get; set; }
    Guid CreatedBy { get; set; }
    DateTimeOffset UpdatedAt { get; set; }
    Guid UpdatedBy { get; set; }
}
