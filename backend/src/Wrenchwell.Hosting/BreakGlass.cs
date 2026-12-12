using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Break-glass for a locked-out administrator (PLT-13 AC5): run by the licensee's IT on the server, never from the web.
/// Clears the lockout and failed attempts of one active administrator in one organization, writes a security audit
/// event with the reason, and changes nothing else (password and second factor stay; resetting another administrator's
/// second factor still needs a second administrator in the application).
///   break-glass-unlock --org <code> --email <email> --reason <text> [--clear-ip-allow]
/// With --clear-ip-allow (PLT-19 AC6, round R6c) the administrator's own address ranges are deactivated and their
/// membership ends in every team that has an active range, so a mistaken allow-list can never lock the last
/// administrator out for good; each change is audited with the reason.
/// </summary>
public static class BreakGlass
{
    public const string Action = "security.break_glass_unlock";

    public static async Task RunAsync(IServiceProvider root, string[] args, CancellationToken ct = default)
    {
        string Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault()
            ?? throw new InvalidOperationException($"break-glass-unlock needs {name} <value>.");
        var code = Arg("--org").Trim().ToLowerInvariant();
        var email = Arg("--email").Trim().ToLowerInvariant();
        var reason = Arg("--reason").Trim();
        if (reason.Length < 10) throw new InvalidOperationException("Give a reason of at least ten characters; it is written to the audit trail.");

        Guid orgId;
        await using (var scope = root.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var _ = db.UnscopedRegistryRead();
            orgId = await db.Set<Organization>().Where(o => o.Code == code).Select(o => o.Id).SingleOrDefaultAsync(ct);
            if (orgId == Guid.Empty) throw new InvalidOperationException("No organization with this code.");
        }

        await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = SystemActor.Id;
            actor.ActorKind = ActorKind.SystemJob;
            actor.ActorName = $"{SystemActor.Name} (break-glass)";
            actor.Source = "job";
            var db = sp.GetRequiredService<AppDbContext>();
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.EmailNormalized == email && u.Status == "active", ct)
                ?? throw new InvalidOperationException("No active user with this email in the organization.");
            var isAdmin = await (from ra in db.Set<RoleAssignment>()
                                 join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                 join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                 where ra.UserId == user.Id && ra.EffectiveTo == null && rp.EffectiveTo == null && p.Area == "users" && p.Action == "administer"
                                 select ra.Id).AnyAsync(ct);
            if (!isAdmin) throw new InvalidOperationException("Break-glass applies only to administrators.");
            var cred = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
            var before = new { cred.FailedAttempts, cred.LockedUntil };
            cred.FailedAttempts = 0;
            cred.LockedUntil = null;
            await db.SaveChangesAsync(ct);
            await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(Action, "app_user", user.Id, before, new { failed_attempts = 0, locked_until = (DateTimeOffset?)null }, reason), ct);
            if (args.Contains("--clear-ip-allow"))
            {
                var own = await db.Set<IpAllowEntry>().Where(e => e.Active && e.UserId == user.Id).ToListAsync(ct);
                foreach (var e in own) e.Active = false;
                var rangedTeams = db.Set<IpAllowEntry>().Where(e => e.Active && e.TeamId != null).Select(e => e.TeamId!.Value);
                var memberships = await db.Set<TeamMember>().Where(m => m.UserId == user.Id && m.LeftOn == null && rangedTeams.Contains(m.TeamId)).ToListAsync(ct);
                var today = await BusinessDate.TodayAsync(db, ct);
                foreach (var m in memberships) m.LeftOn = today < m.JoinedOn ? m.JoinedOn : today;
                await db.SaveChangesAsync(ct);
                await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(Action + "_ip_allow", "app_user", user.Id, null,
                    new { ranges_deactivated = own.Select(e => e.AddressRange.ToString()).ToList(), teams_left = memberships.Select(m => m.TeamId).ToList() }, reason), ct);
                Console.WriteLine($"break-glass-unlock: {own.Count} address range(s) deactivated, {memberships.Count} team membership(s) with ranges ended");
            }

            return 0;
        }, ct);
        Console.WriteLine("break-glass-unlock ok: the lockout was cleared and the use was written to the audit trail");
    }
}
