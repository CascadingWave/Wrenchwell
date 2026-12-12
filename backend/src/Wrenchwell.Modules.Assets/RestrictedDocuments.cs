using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 15 R3 (REC-46; spec Pack D R3 4.10; addendum PD20; contract E11): while the regulated_records pack is on, a register (controlled) document
/// whose "Controlled document type" code is in the protected pack setting regulated_records.restricted_document_types is readable only by a
/// person holding one of the roles named in regulated_records.restricted_document_roles (role names). Everyone else gets the unknown-id 404 and
/// never sees the document in a list or the picker (no existence oracle). Both settings are read at organization scope (site null) through
/// <see cref="PackSettingReads"/>; a definition the loaded content does not carry restricts nothing. A system job is never restricted. The
/// answer is cached for the request (scoped).
/// </summary>
public sealed class RestrictedDocuments(AppDbContext db, AssetAccess access, IClock clock) : Wrenchwell.Modules.Assets.Contracts.IRestrictedDocumentTypes
{
    public const string PackCode = "regulated_records";
    public const string TypesKey = "regulated_records.restricted_document_types";
    public const string RolesKey = "regulated_records.restricted_document_roles";

    private IReadOnlyCollection<Guid>? hidden;
    private bool? packOn;

    /// <summary>Whether the regulated_records pack is switched on (organization or any site) today.</summary>
    public async Task<bool> PackOnAsync(CancellationToken ct)
    {
        if (packOn is { } known) return known;
        var id = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        packOn = id is { } packId && (await PackSwitchInForce.OnPackIdsAsync(db, await BusinessDate.DateOfAsync(db, clock.UtcNow, ct), ct)).Contains(packId);
        return packOn.Value;
    }

    /// <summary>The "Controlled document type" value ids the caller may not read (empty: nothing restricted for this caller).</summary>
    public async Task<IReadOnlyCollection<Guid>> HiddenTypeValueIdsAsync(CancellationToken ct)
    {
        if (hidden is not null) return hidden;
        hidden = await ComputeAsync(ct);
        return hidden;
    }

    private async Task<IReadOnlyCollection<Guid>> ComputeAsync(CancellationToken ct)
    {
        if (access.IsSystem || !await PackOnAsync(ct)) return [];
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var content = await PackSettingReads.ContentAsync(db, PackCode, null, ct);
        var types = Strings((await PackSettingReads.ResolveAsync(db, PackCode, null, TypesKey, today, ct, content)).Value);
        if (types.Count == 0) return [];
        var roles = Strings((await PackSettingReads.ResolveAsync(db, PackCode, null, RolesKey, today, ct, content)).Value);
        if (roles.Count > 0)
        {
            var now = clock.UtcNow;
            var me = access.ActorId;
            var own = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                             join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                             where ra.UserId == me && r.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                             select r.Name).ToListAsync(ct);
            var team = await (from tm in db.Set<TeamMember>().AsNoTracking()
                              join t in db.Set<Team>().AsNoTracking() on tm.TeamId equals t.Id
                              join tra in db.Set<TeamRoleAssignment>().AsNoTracking() on tm.TeamId equals tra.TeamId
                              join r in db.Set<Role>().AsNoTracking() on tra.RoleId equals r.Id
                              where tm.UserId == me && tm.LeftOn == null && t.Status == "active" && r.Status == "active"
                                    && tra.EffectiveFrom <= now && (tra.EffectiveTo == null || tra.EffectiveTo > now)
                              select r.Name).ToListAsync(ct);
            if (own.Concat(team).Any(n => roles.Contains(n))) return [];
        }

        var codes = types.Select(t => t.ToLowerInvariant()).ToList();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == ControlledDocumentService.TypeList && codes.Contains(v.Code.ToLower())
                      select v.Id).ToListAsync(ct);
    }

    private static HashSet<string> Strings(JsonNode? value) =>
        value is JsonArray a
            ? a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null).OfType<string>().Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
