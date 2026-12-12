using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Labels;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R5b development seed (synthetic data only), organization "acme": the baseline label formats (when missing),
/// one printed label for CWP-01, and an operator and driver user "Dana Driver" holding only the Operator and Driver
/// role with a badge. The badge code and PIN are random, never printed: they are written to dev_badge.txt next to the
/// development password file (outside the repository) for the demo. Idempotent: each part is skipped when present.
/// </summary>
public static class DevSeedLabels
{
    public const string OperatorEmail = "dana.driver@acme.test";

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, string secretsFolder, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var uow = root.GetRequiredService<IUnitOfWork>();
        var summary = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var parts = new List<string>();
            var before = await db.Set<LabelFormat>().CountAsync(ct);
            await sp.GetRequiredService<LabelsBaseline>().EnsureAsync(ct);
            var formats = await db.Set<LabelFormat>().CountAsync(ct);
            if (formats > before) parts.Add($"{formats - before} label format(s)");

            var pump = await db.Set<Asset>().Where(a => a.TagNormalized == "cwp-01").Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (pump is { } p && !await db.Set<LabelPrintRecord>().AnyAsync(r => r.AssetId == p, ct))
            {
                var sheet = await db.Set<LabelFormat>().Where(f => f.Kind == LabelKinds.Sheet).OrderBy(f => f.Name).Select(f => f.Id).FirstAsync(ct);
                await sp.GetRequiredService<LabelService>().PrintAsync(new PrintRequest(new LabelSelection([p], null), sheet), ct);
                parts.Add("1 label print record (CWP-01)");
            }

            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.EmailNormalized == OperatorEmail, ct);
            if (user is null)
            {
                var role = await sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(BaselineRoles.OperatorDriver, ct);
                var invited = await sp.GetRequiredService<UserService>().InviteAsync(
                    new InviteUserRequest("Dana Driver", OperatorEmail, "A-201", role, true, null, "Development seed", null, IsOperatorDriver: true), ct);
                user = await db.Set<AppUser>().SingleAsync(u => u.Id == invited.UserId, ct);
                user.Status = "active";
                var inv = await db.Set<Invitation>().SingleAsync(i => i.Id == invited.InvitationId, ct);
                inv.Status = "accepted";
                await db.SaveChangesAsync(ct);
                parts.Add("operator user Dana Driver");
            }

            if (!await db.Set<BadgeToken>().AnyAsync(b => b.UserId == user.Id && b.RevokedAt == null, ct))
            {
                var pin = RandomPin();
                var issued = await sp.GetRequiredService<BadgeService>().IssueAsync(user.Id, new IssueBadgeRequest(pin, "Development seed"), ct);
                Directory.CreateDirectory(secretsFolder);
                await File.WriteAllTextAsync(Path.Combine(secretsFolder, "dev_badge.txt"),
                    $"Badge for {issued.UserName} (organization acme)\ncode: {issued.Code}\npin: {pin}\n", ct);
                parts.Add("a badge for Dana Driver (code and PIN in dev_badge.txt beside the password file)");
            }

            return parts;
        }, ct);
        Console.WriteLine(summary.Count == 0 ? "labels and badges for acme already seeded; left unchanged" : "acme labels and badges seeded: " + string.Join(", ", summary));
    }

    private static string RandomPin()
    {
        while (true)
        {
            var pin = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
            if (PinPolicy.Problem(pin, 4, 6) is null) return pin;
        }
    }
}
