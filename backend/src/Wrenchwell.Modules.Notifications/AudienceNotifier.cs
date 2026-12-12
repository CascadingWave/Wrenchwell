using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// Run 13 R2 (F1220, F1223): <see cref="IAudienceNotifier"/>. The audience roles of the type are read from its platform row; a role template code
/// matches the roles instantiated from that template (app.role.template_code), any other name the role of that name (case aside); the holders
/// are the active people with a live assignment of such a role whose site scope covers the site. A type without an audience (or with no holder)
/// sends nothing. Generic: no pack or type is named here.
/// Run 13 R5 (FLT-59-AC1, AC4; contract 6): a type whose audience has no holder at the site falls to the site's Administrators (fallback); every
/// notice raised writes records.packnotice.sent on its subject in the caller's transaction (type, subject record type, audience_count, fallback;
/// never a recipient's name), so a failed notice insert or audit row fails the caller's write.
/// </summary>
public sealed class AudienceNotifier(AppDbContext db, INotifier notifier, IClock clock, IAuditWriter audit) : IAudienceNotifier
{
    /// <summary>Run 13 R5 FLT-59 (spec 7): the audit event of a pack notice raised to its audience.</summary>
    public const string PackNoticeSent = "records.packnotice.sent";

    private const string PackRecordSubject = "pack_record";

    /// <summary>The baseline role a notice falls to when its audience has no holder at the site (BaselineRoles.Administrator; this module does not reference Tenancy).</summary>
    private const string FallbackRole = "Administrator";

    public async Task<int> NotifyAudienceAsync(string typeCode, Guid siteId, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupeKey, IReadOnlyCollection<Guid>? exclude = null, CancellationToken ct = default)
    {
        var sent = await SendAsync(typeCode, siteId, data, subjectRecordType, subjectRecordId, dedupeKey, exclude, ct);
        await LogSentAsync([sent], siteId, subjectRecordType, subjectRecordId, ct);
        return sent.Count;
    }

    public async Task<AudienceSent> SendAsync(string typeCode, Guid siteId, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupeKey, IReadOnlyCollection<Guid>? exclude = null, CancellationToken ct = default)
    {
        var audience = await db.Set<NotificationType>().AsNoTracking().Where(t => t.Code == typeCode).Select(t => t.AudienceRole).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(audience)) return new AudienceSent(typeCode, 0, false);
        var names = audience.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        // Run 13 Gate 4 (relay item 5): the Administrators fallback is for an audience with no holder at all at the site; an audience whose only
        // holders are excluded (the signer of the record) is notified to nobody, never widened to the Administrators
        var holders = await HoldersAsync(names, siteId, ct);
        var to = holders.Where(h => exclude is null || !exclude.Contains(h)).ToList();
        var fallback = false;
        if (holders.Count == 0)
        {
            to = (await HoldersAsync([FallbackRole], siteId, ct)).Where(h => exclude is null || !exclude.Contains(h)).ToList();
            fallback = true;
        }

        if (to.Count == 0) return new AudienceSent(typeCode, 0, fallback);
        await notifier.NotifyAsync(new NotifyRequest(typeCode, to, data, subjectRecordType, subjectRecordId, dedupeKey), ct);
        return new AudienceSent(typeCode, to.Count, fallback);
    }

    public async Task LogSentAsync(IReadOnlyCollection<AudienceSent> sent, Guid siteId, string? subjectRecordType, Guid? subjectRecordId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sent);
        var raised = sent.Where(s => s.Count > 0).ToList();
        if (raised.Count == 0) return;
        var recordType = subjectRecordType == PackRecordSubject && subjectRecordId is { } rid
            ? await (from r in db.Set<PackRecord>().AsNoTracking() join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id where r.Id == rid select t.Code)
                .SingleOrDefaultAsync(ct)
            : null;
        await audit.WriteAsync(new AuditEntry(PackNoticeSent, subjectRecordType ?? "notification", subjectRecordId ?? Guid.Empty, null,
            new
            {
                subject_kind = subjectRecordType, record_type = recordType, notice_codes = raised.Select(s => s.TypeCode).ToArray(), audience_count = raised.Sum(s => s.Count),
                fallback = raised.Any(s => s.Fallback), notices = raised.Select(s => new { notice_code = s.TypeCode, audience_count = s.Count, fallback = s.Fallback }).ToArray(),
            }, null, SiteId: siteId), ct);
    }

    /// <summary>The active people holding a live assignment of a role of <paramref name="names"/> (template code or role name) covering the site.</summary>
    private async Task<List<Guid>> HoldersAsync(IReadOnlyCollection<string> names, Guid siteId, CancellationToken ct)
    {
        var lowered = names.Select(n => n.ToLowerInvariant()).ToList();
        var now = clock.UtcNow;
        return await (from a in db.Set<RoleAssignment>().AsNoTracking()
                             join r in db.Set<Role>().AsNoTracking() on a.RoleId equals r.Id
                             join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                             join s in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals s.Id
                             where r.Status == "active" && u.Status == "active" && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                                   && ((r.TemplateCode != null && names.Contains(r.TemplateCode)) || lowered.Contains(r.NameNormalized))
                                   && (s.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == s.Id && x.SiteId == siteId))
                             select u.Id).Distinct().ToListAsync(ct);
    }
}
