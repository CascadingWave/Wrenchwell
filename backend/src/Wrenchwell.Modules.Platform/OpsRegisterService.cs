using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Platform.Contracts;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Operations register (scr-plt-opsregister-list; PLT-46 with PLT-01..03): upgrades, backups, restores and restore
/// tests from platform.upgrade_record and platform.backup_restore_record. Read only: these operations are run by the
/// documented commands (A18) and the register is the visible proof.
/// </summary>
public sealed class OpsRegisterService(PlatformDbContext db, OperatorContext op)
{
    public async Task<OpsRegisterPage> ListAsync(string? kind, string? scope, string? outcome, Guid? orgId, CancellationToken ct = default)
    {
        op.Require();
        var orgNames = await db.Set<Organization>().AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var backups = await db.Set<BackupRestoreRecord>().AsNoTracking().ToListAsync(ct);
        var upgrades = await db.Set<UpgradeRecord>().AsNoTracking().ToListAsync(ct);
        var byId = backups.ToDictionary(b => b.Id);

        var items = new List<OpsRegisterItem>();
        foreach (var b in backups)
        {
            var display = b.Kind == "restore_test" && b.Outcome == "succeeded" ? "passed" : b.Outcome;
            items.Add(new OpsRegisterItem(b.Id, b.Kind, b.Scope, b.OrgId is { } o ? orgNames.GetValueOrDefault(o) : null, b.StartedAt, b.FinishedAt, display, b.PerformedBy,
                b.Kind == "backup" ? PlatformStore.Reference("BK", b.Id) : null, b.ContentChecksum));
        }

        foreach (var u in upgrades)
        {
            var backupOk = byId.TryGetValue(u.BackupRecordId, out var bk) && bk.Outcome == "succeeded";
            var display = backupOk ? u.Outcome : "refused";
            var note = backupOk ? $"{u.FromVersion} to {u.ToVersion}; pre-upgrade backup {PlatformStore.Reference("BK", u.BackupRecordId)}" : "No successful pre-upgrade backup";
            items.Add(new OpsRegisterItem(u.Id, "upgrade", "installation", null, u.StartedAt, u.FinishedAt, display, u.PerformedBy, note, bk?.ContentChecksum));
        }

        var lastPassed = backups.Where(b => b.Kind == "restore_test" && b.Outcome == "succeeded").Select(b => (DateTimeOffset?)(b.FinishedAt ?? b.StartedAt)).Max();
        IEnumerable<OpsRegisterItem> q = items;
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(i => i.Kind == kind);
        if (!string.IsNullOrWhiteSpace(scope)) q = q.Where(i => i.Scope == scope);
        if (!string.IsNullOrWhiteSpace(outcome)) q = q.Where(i => i.Outcome == outcome);
        if (orgId is { } id) q = q.Where(i => backups.Any(b => b.Id == i.Id && b.OrgId == id));
        return new OpsRegisterPage(q.OrderByDescending(i => i.StartedAt).Take(500).ToList(), lastPassed);
    }
}
