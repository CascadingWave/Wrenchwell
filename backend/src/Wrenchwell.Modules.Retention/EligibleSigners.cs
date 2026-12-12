using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>One person who may sign the restricted slot at the site: the role assignment's start.</summary>
public sealed record EligibleSignerPerson(Guid UserId, string Name, DateTimeOffset Since);

/// <summary>Run 14 R5 (REF-57-AC6, spec 5; S57-1): who may sign a record type's restricted slot at a site, before anyone starts a record.</summary>
public sealed record EligibleSignersView(int? Slot, IReadOnlyList<string> TemplateCodes, IReadOnlyList<EligibleSignerPerson> People, string? Text);

/// <summary>
/// Run 14 R5 (RR20; spec 3.9, 5 GET /pack-record-types/{code}/eligible-signers): the holders, by ASSIGNMENT at the site now, of the role templates
/// the layout in force restricts signing to (restrict_signing_to_templates), with their start dates. The site is one where the caller reads pack
/// records, and the type is on there; anything else is the unknown 404. Generic: the template codes are the layout's data.
/// </summary>
public sealed class EligibleSignerService(AppDbContext db, PackRecordService records, PackTypeCatalog catalog, PackRecordAccess access, IClock clock)
{
    public const string NoneText = "No official is assigned at this site yet: an administrator assigns the role before a record can be signed.";

    public async Task<EligibleSignersView> ListAsync(string code, Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site || !await access.HasAsync(Actions.View, site, ct)) throw new NotFoundException(PackTypeCatalog.TypeEntity);
        var type = await catalog.ByCodeAsync(code, site, ct);
        var layout = PackLayout.Of(type, await records.LayoutInForceAsync(type, site, ct));
        var templates = layout?.Json["restrict_signing_to_templates"] is JsonArray a ? a.Select(x => (string?)x).OfType<string>().ToList() : [];
        var slot = await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.EffectiveTo == null).OrderBy(r => r.SlotNo)
            .Select(r => (int?)r.SlotNo).FirstOrDefaultAsync(ct);
        if (templates.Count == 0) return new EligibleSignersView(slot, [], [], "Signing of this record type is not restricted to a role.");
        var now = clock.UtcNow;
        var rows = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                          join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                          join s in db.Set<SiteScope>().AsNoTracking() on ra.SiteScopeId equals s.Id
                          join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                          where r.TemplateCode != null && templates.Contains(r.TemplateCode) && r.Status == "active" && ra.EffectiveFrom <= now
                                && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                && (s.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == s.Id && x.SiteId == site))
                          select new { u.Id, u.FullName, ra.EffectiveFrom }).ToListAsync(ct);
        var people = rows.GroupBy(r => r.Id).Select(g => new EligibleSignerPerson(g.Key, g.First().FullName, g.Min(x => x.EffectiveFrom)))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.UserId).ToList();
        return new EligibleSignersView(slot, templates, people, people.Count == 0 ? NoneText : null);
    }
}
