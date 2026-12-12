using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>One person a comment notifies through a mention: named directly (role null) or as a member of a mentioned role.</summary>
internal sealed record ResolvedMention(Guid UserId, string Kind, Guid? RoleId);

/// <summary>
/// Mention resolution (FN-CMT-001; Run 3 R5b WOM-58, Comments spec 6, contract F77). Who can be mentioned is decided from the
/// person's effective access (role grants incl. team roles, through <see cref="IAccessEvaluator"/>): active users of the tenant who
/// can view the subject at its site (work_orders.view for an order; a reviewer's view of every request, requests.triage or
/// audit.view, for a request). The pure filtering is <see cref="MentionRules"/>. Every mentioned id is re-validated at post time
/// and any refusal is the one generic 422 mention_not_allowed, whatever the reason (no probing across sites or tenants).
/// </summary>
public sealed class CommentMentions(AppDbContext db, IAccessEvaluator evaluator, RuleLookup rules, IClock clock)
{
    private const int ScanLimit = 200; // name matches looked at before the view filter (the answer is at most MentionRules.MaxResults)
    private const string Active = "active";

    internal static CodedException Refused() => new(422, MentionRules.NotAllowed, MentionRules.GenericMessage);

    /// <summary>GET /comments/mention-candidates: people first (ordered by name), then roles, at most MentionRules.MaxResults.</summary>
    internal async Task<IReadOnlyList<MentionCandidate>> CandidatesAsync(CommentSubject s, string? q, CancellationToken ct)
    {
        if (!MentionRules.QueryLongEnough(q)) return [];
        var pattern = "%" + Escape(q!.Trim()) + "%";
        var users = await db.Set<AppUser>().AsNoTracking()
            .Where(u => u.Status == Active && u.Id != SystemActor.Id && EF.Functions.ILike(u.FullName, pattern, "\\"))
            .OrderBy(u => u.FullName).Take(ScanLimit).Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var people = new List<MentionPerson>();
        foreach (var u in users) people.Add(await PersonAsync(u.Id, u.FullName, true, s.Type, ct));
        var names = users.ToDictionary(u => u.Id, u => u.FullName);
        var result = MentionRules.Candidates(people, s.SiteId, q).Select(id => new MentionCandidate(CommentThreadValues.MentionUser, id, names[id])).ToList();
        if (result.Count < MentionRules.MaxResults)
        {
            var roles = await db.Set<Role>().AsNoTracking().Where(r => r.Status == Active && EF.Functions.ILike(r.Name, pattern, "\\"))
                .OrderBy(r => r.Name).Take(MentionRules.MaxResults - result.Count).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
            result.AddRange(roles.Select(r => new MentionCandidate(CommentThreadValues.MentionRole, r.Id, r.Name)));
        }

        return result;
    }

    /// <summary>
    /// Post-time validation and role expansion (spec 6): at most comments.mentions_max mentions; each user must be mentionable now;
    /// each role must exist and expands to its members who can view the subject (capped, snapshot). One person is listed once
    /// (a direct mention wins over a role).
    /// </summary>
    internal async Task<IReadOnlyList<ResolvedMention>> ResolveAsync(CommentSubject s, IReadOnlyList<MentionInput>? inputs, CancellationToken ct)
    {
        var list = inputs ?? [];
        if (list.Count == 0) return [];
        var max = await rules.IntAsync(CommentThreadValues.RuleSet, "comments.mentions_max", ct);
        if (CommentRules.MentionCountRefusal(list.Count, max) is { } tooMany)
        {
            throw new CodedException(422, tooMany, $"Mention at most {Math.Min(max, CommentRules.MaxMentions)} people or roles in one comment.");
        }

        if (list.Any(m => m.Id is null || m.Kind is not (CommentThreadValues.MentionUser or CommentThreadValues.MentionRole))) throw Refused();

        var result = new Dictionary<Guid, ResolvedMention>();
        var userIds = list.Where(m => m.Kind == CommentThreadValues.MentionUser).Select(m => m.Id!.Value).Distinct().ToList();
        if (userIds.Count > 0)
        {
            var rows = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id) && u.Id != SystemActor.Id).Select(u => new { u.Id, u.FullName, u.Status }).ToListAsync(ct);
            var people = new List<MentionPerson>();
            foreach (var u in rows) people.Add(await PersonAsync(u.Id, u.FullName, u.Status == Active, s.Type, ct));
            var allowed = people.Where(p => MentionRules.CanBeMentioned(p, s.SiteId)).Select(p => p.Id);
            if (MentionRules.Refusal(userIds, allowed) is not null) throw Refused();
            foreach (var id in userIds) result[id] = new ResolvedMention(id, CommentThreadValues.MentionUser, null);
        }

        var cap = await rules.IntAsync(CommentThreadValues.RuleSet, "comments.role_expansion_cap", ct);
        foreach (var roleId in list.Where(m => m.Kind == CommentThreadValues.MentionRole).Select(m => m.Id!.Value).Distinct())
        {
            if (!await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == roleId && r.Status == Active, ct)) throw Refused();
            var members = new List<MentionPerson>();
            foreach (var m in await MembersAsync(roleId, ct)) members.Add(await PersonAsync(m.Id, m.Name, true, s.Type, ct));
            foreach (var id in MentionRules.ExpandRole(members, s.SiteId, cap))
            {
                result.TryAdd(id, new ResolvedMention(id, CommentThreadValues.MentionRole, roleId));
            }
        }

        return [.. result.Values];
    }

    /// <summary>The active members of a role now: assigned directly or through a team that holds the role.</summary>
    private async Task<List<(Guid Id, string Name)>> MembersAsync(Guid roleId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var direct = from ra in db.Set<RoleAssignment>().AsNoTracking()
                     join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                     where ra.RoleId == roleId && u.Status == Active && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                     select new { u.Id, u.FullName };
        var viaTeam = from tr in db.Set<TeamRoleAssignment>().AsNoTracking()
                      join m in db.Set<TeamMember>().AsNoTracking() on tr.TeamId equals m.TeamId
                      join u in db.Set<AppUser>().AsNoTracking() on m.UserId equals u.Id
                      where tr.RoleId == roleId && u.Status == Active && tr.EffectiveFrom <= now && (tr.EffectiveTo == null || tr.EffectiveTo > now)
                            && (m.LeftOn == null || m.LeftOn > today)
                      select new { u.Id, u.FullName };
        var rows = await direct.Concat(viaTeam).Distinct().ToListAsync(ct);
        return [.. rows.Where(r => r.Id != SystemActor.Id).Select(r => (r.Id, r.FullName))];
    }

    /// <summary>Where a person may view the subject's type now (spec 6: the view right at the site, incl. team roles).</summary>
    private async Task<MentionPerson> PersonAsync(Guid id, string name, bool active, string subjectType, CancellationToken ct)
    {
        var a = await evaluator.ForUserAsync(id, null, ct);
        SiteSet? sites = null;
        if (subjectType == CommentValues.SubjectWorkOrder)
        {
            sites = a.Grants.GetValueOrDefault($"{Areas.WorkOrders}.{Actions.View}");
        }
        else
        {
            // a request is seen whole by its reviewers (requests.triage) and auditors (audit.view), with requests.view at the site
            var view = a.Grants.GetValueOrDefault($"{Areas.Requests}.{Actions.View}");
            var all = a.Grants.GetValueOrDefault($"{Areas.Requests}.{Actions.Triage}");
            var audit = a.Grants.GetValueOrDefault($"{Areas.Audit}.{Actions.View}");
            var seesAll = all is null ? audit : audit is null ? all : all.Union(audit);
            if (view is not null && seesAll is not null) sites = Intersect(view, seesAll);
        }

        return sites is null ? new MentionPerson(id, name, active, false, false, []) : new MentionPerson(id, name, active, true, sites.AllSites, sites.SiteIds);
    }

    private static SiteSet Intersect(SiteSet a, SiteSet b)
    {
        if (a.AllSites) return b;
        if (b.AllSites) return a;
        return new SiteSet(false, new HashSet<Guid>(a.SiteIds.Where(b.SiteIds.Contains)));
    }

    private static string Escape(string q) => q.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
