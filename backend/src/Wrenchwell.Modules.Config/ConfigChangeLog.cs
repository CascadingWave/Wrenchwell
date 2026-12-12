using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// The configuration change log (PLT-36 AC1, PLT-45 AC2, scr-plt-configchange-list): insert-only rows
/// (tg_reject_update_delete) that point at the audit event holding the old and new values.
/// </summary>
public sealed class ConfigChangeLog(AppDbContext db) : IConfigChangeLog
{
    public const int NoteMax = 1000;
    public const int SummaryMax = 500;

    public async Task RecordAsync(string itemType, Guid itemId, string summary, string? note, AuditRef audit, CancellationToken ct = default)
    {
        db.Add(new ConfigurationChange
        {
            Id = Ids.New(), ItemType = itemType, ItemId = itemId, Summary = Clip(summary, SummaryMax), Note = CleanNote(note),
            AuditEventId = audit.Id, AuditOccurredAt = audit.OccurredAt,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Blank becomes null; a note longer than the column allows is refused rather than truncated.</summary>
    public static string? CleanNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var n = note.Trim();
        if (n.Length > NoteMax) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        return n;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";
}

/// <summary>Read side of the change log.</summary>
public sealed class ConfigChangeQueryService(AppDbContext db)
{
    /// <summary>Server sort (UX1 contract E): when, who, item type and summary; default newest first.</summary>
    private static readonly SortMap<ChangeWithName> ListSorts = SortMap<ChangeWithName>.By(x => x.Change.Id)
        .Key("at", x => x.Change.CreatedAt).Key("byName", x => x.ByName).Key("itemType", x => x.Change.ItemType).Key("summary", x => x.Change.Summary);

    private sealed class ChangeWithName
    {
        public ConfigurationChange Change { get; init; } = default!;
        public string ByName { get; init; } = default!;
    }

    /// <summary>Run 17 R4 (S17-18): a search is used up to its first QueryMax characters (the WorkOrderLookupService contract).</summary>
    private const int QueryMax = 200;

    private static string Capped(string term) => term.Length > QueryMax ? term[..QueryMax] : term;

    private const string LikeEscape = @"\"; // Npgsql sends ESCAPE '' for the two-argument ILike, so the escape character is named

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    public async Task<ConfigChangePage> SearchAsync(ConfigChangeQuery q, CancellationToken ct = default)
    {
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var rows = db.Set<ConfigurationChange>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.ItemType)) rows = rows.Where(r => r.ItemType == q.ItemType);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = $"%{EscapeLike(Capped(q.Search.Trim()))}%"; // Run 17 R4 (S17-18): wildcards match literally; at most QueryMax characters
            rows = rows.Where(r => EF.Functions.ILike(r.Summary, term, LikeEscape) || (r.Note != null && EF.Functions.ILike(r.Note, term, LikeEscape)));
        }

        // date range in the organization's business days (its default time zone)
        if (q.From is { } from)
        {
            var start = await StartOfDayAsync(from, ct);
            rows = rows.Where(r => r.CreatedAt >= start);
        }

        if (q.To is { } to)
        {
            var end = await StartOfDayAsync(to.AddDays(1), ct);
            rows = rows.Where(r => r.CreatedAt < end);
        }

        var total = await rows.CountAsync(ct);
        var named = from r in rows
                    join u in db.Set<AppUser>() on r.CreatedBy equals u.Id into us
                    from u in us.DefaultIfEmpty()
                    select new ChangeWithName { Change = r, ByName = u == null ? SystemActor.Name : u.FullName };
        var ordered = ListSorts.Apply(named, q.Sort) ?? named.OrderByDescending(x => x.Change.CreatedAt).ThenByDescending(x => x.Change.Id);
        var items = await ordered.Skip((page - 1) * size).Take(size)
            .Select(x => new ConfigChangeRow(x.Change.Id, x.Change.CreatedAt, x.Change.CreatedBy, x.ByName, x.Change.ItemType, x.Change.ItemId, x.Change.Summary, x.Change.Note,
                x.Change.AuditEventId))
            .ToListAsync(ct);
        return new ConfigChangePage(items, total, page, size);
    }

    /// <summary>Midnight of a business date in the organization's time zone, as an instant (the database converts).</summary>
    private async Task<DateTimeOffset> StartOfDayAsync(DateOnly day, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        return await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT ({day}::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }
}

/// <summary>
/// Creator-cannot-approve as an organization setting (D33/D34 made configurable in R3, default On from rule data
/// platform.approval_defaults / creator_cannot_approve). Read through the as-of rule lookup, so an organization's own
/// approved version wins over the platform default.
/// </summary>
public sealed class ApprovalPolicy(RuleLookup rules, ActorContext actor) : IApprovalPolicy
{
    public const string Key = "creator_cannot_approve";

    public Task<bool> CreatorCannotApproveAsync(CancellationToken ct = default) => rules.BoolAsync(RuleSets.Approval, Key, ct);

    public async Task EnsureNotCreatorAsync(Guid creatorId, Guid actorId, string message, CancellationToken ct = default)
    {
        // PLT-17: approving on the creator's behalf (through their delegation) counts as the creator approving
        var onBehalfOfCreator = actor.OnBehalfOfId is { } principal && principal == creatorId;
        if (creatorId != actorId && !onBehalfOfCreator) return;
        if (await CreatorCannotApproveAsync(ct)) throw new ForbiddenException(message);
    }

    public void EnsureSeparateApprover(Guid creatorId, Guid actorId, string message)
    {
        var onBehalfOfCreator = actor.OnBehalfOfId is { } principal && principal == creatorId;
        if (creatorId == actorId || onBehalfOfCreator) throw new ForbiddenException(message);
    }
}
