using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R6 part B (SAF-67, D10; Addendum S21, S27, S42): the incident create of the request conversion (Work calls it through
/// <see cref="IIncidentIntake"/>). The person-only gate is the pack record gate of a create of the incident type (one
/// records.regulatedaction.refused row in its own unit, then 403); the incident is made by the ordinary pack record create, so the list values,
/// caps, visibility rule, created notice and follow-ups apply as to any incident. what_happened is the request description cut to the layout
/// field's own cap (data); the request keeps the full text.
/// </summary>
public sealed class IncidentIntake(AppDbContext db, RegulatedActorGate gate, PackRecordService records) : IIncidentIntake
{
    private const string WhatHappenedField = "what_happened";

    public async Task EnsurePersonAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (await gate.RegulatedActorTypeAsync(PackR6Values.Incident, siteId, ct) == RegulatedActorGate.Outcome.Run9SourceRefused)
            throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change or sign a pack record.");
    }

    public async Task<IncidentIntakeResult> CreateAsync(IncidentIntakeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == PackR6Values.Incident, ct);
        var what = request.WhatHappened?.Trim();
        var shortened = false;
        if (what is not null && type?.CurrentLayoutVersion is { } v && Cap(PackRecordFields.Layout(type, v), WhatHappenedField) is { } max && what.Length > max)
        {
            // Run 12 review fix I7 (fixitems_r6b 7): the cut never splits a surrogate pair (it backs off the high surrogate) and is reported
            var cut = max > 0 && char.IsHighSurrogate(what[max - 1]) ? max - 1 : max;
            what = what[..cut];
            shortened = true;
        }

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["occurred_at"] = JsonSerializer.SerializeToElement(request.OccurredAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)),
        };
        if (!string.IsNullOrEmpty(request.IncidentType)) fields["incident_type"] = JsonSerializer.SerializeToElement(request.IncidentType);
        if (!string.IsNullOrEmpty(request.Severity)) fields["severity"] = JsonSerializer.SerializeToElement(request.Severity);
        if (!string.IsNullOrEmpty(what)) fields[WhatHappenedField] = JsonSerializer.SerializeToElement(what);
        var view = await records.CreateAsync(new CreatePackRecord(PackR6Values.Incident, request.SiteId, request.AssetId, request.LocationNodeId, request.Title, fields), ct);
        return new IncidentIntakeResult(view.Id, shortened);
    }

    private static int? Cap(JsonObject? layout, string field) =>
        layout?["fields"] is JsonArray fa && fa.OfType<JsonObject>().FirstOrDefault(f => (string?)f["code"] == field) is { } f && (int?)f["max_length"] is { } max ? max : null;
}

/// <summary>
/// Run 12 R6 part B (SAF-66 AC3; F544, S18, S20; D9): the generic follow-ups of a layout (follow_ups items with "when"; the interval items of
/// B28's <see cref="PackFollowUpService"/> are not these). Evaluated by <see cref="PackFollowUpRules.Evaluate"/> at create, at link add and at
/// status change, as the person whose action triggered it, in that action's unit of work. Targets (data, no record type in code):
/// <list type="bullet">
/// <item>review_task: one task of the active review template whose code is the target code (or ends with "." and it) on the record (subject
/// pack_record), assigned to the template's role holders; stamped triggered_by_event "pack_follow_up:{rule}" and the record id.</item>
/// <item>program_review_link: the linked target (a permit) is linked (kind permit, role incident) to the site's newest OPEN record of the target
/// type (the permit program review), so the permit is on the program review list because of an incident.</item>
/// </list>
/// Idempotent by the target's own state (a task of the template with the rule's trigger on the record; an incident link of the target type to
/// the permit, open or ended): a second evaluation creates nothing. Each created item writes one records.packfollowup.created (entity the record).
/// A target that is not set up (template missing, no open review record) creates nothing and logs a warning.
/// </summary>
public sealed class PackWhenFollowUps(AppDbContext db, IAuditWriter audit, IReviewTaskEngine reviews, ILogger<PackWhenFollowUps> log)
{
    /// <summary>The role of a program review link a follow-up writes (the review list reads it as "listed because of an incident").</summary>
    public const string IncidentRole = PackR6Values.IncidentLinkRole;

    public const string TriggerPrefix = "pack_follow_up:";

    public async Task EvaluateAsync(Guid recordId, CancellationToken ct = default)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (row?.LayoutVersion is not { } version) return;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var rules = Rules(PackRecordFields.Layout(type, version));
        if (rules.Count == 0) return;
        var links = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.EndedAt == null).Select(l => new { l.LinkKind, l.TargetId })
            .ToListAsync(ct);
        string? assetClass = null;
        if (row.AssetId is { } assetId)
        {
            assetClass = await (from a in db.Set<Asset>().AsNoTracking()
                                join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                                where a.Id == assetId
                                select c.PackItemCode).SingleOrDefaultAsync(ct);
        }

        var facts = new FollowUpFacts(row.Id, PackRecordFields.Read(row.Fields), [.. links.Select(l => (l.LinkKind, l.TargetId))], assetClass);
        foreach (var target in PackFollowUpRules.Evaluate(rules, facts, new HashSet<string>(StringComparer.Ordinal)))
        {
            var created = target.TargetKind switch
            {
                PackR6Values.TargetReviewTask => await ReviewTaskAsync(row, target, ct),
                PackR6Values.TargetProgramReview => await ProgramReviewLinkAsync(row, target, ct),
                _ => null,
            };
            if (created is not { } createdId) continue;
            await audit.WriteAsync(new AuditEntry(PackR6Events.PackFollowUpCreated, PackRecordEntityTypes.Record, row.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, follow_up = target.RuleCode, target_kind = target.TargetKind, target_code = target.TargetCode,
                    target_id = createdId, about_target_id = target.AboutTargetId, key = target.Key,
                }, null, SiteId: row.SiteId), ct);
            log.LogInformation("Pack record {RecordId} follow-up {FollowUp} created {TargetKind} {TargetId}", row.Id, target.RuleCode, target.TargetKind, createdId);
        }
    }

    /// <summary>The follow_ups items of a layout that carry "when" (field and values), with their target.</summary>
    internal static IReadOnlyList<FollowUpRule> Rules(JsonObject? layout)
    {
        if (layout?[PackR6Values.FollowUps] is not JsonArray items) return [];
        var list = new List<FollowUpRule>();
        foreach (var f in items.OfType<JsonObject>())
        {
            if (f["when"] is not JsonObject when || (string?)when["field"] is not { } field || when["in"] is not JsonArray values) continue;
            if ((string?)f["code"] is not { } code || (string?)f["target_kind"] is not { } kind || (string?)f["target_code"] is not { } target) continue;
            var @in = values.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            list.Add(new FollowUpRule(code, field, @in, (string?)f["requires_link_kind"], (string?)f["asset_class"], kind, target));
        }

        return list;
    }

    private async Task<Guid?> ReviewTaskAsync(PackRecord row, FollowUpTarget target, CancellationToken ct)
    {
        var code = target.TargetCode;
        var suffix = "." + code;
        var template = await db.Set<ReviewTaskTemplate>().AsNoTracking()
            .Where(t => t.Status == ReviewTemplateStates.Active && (t.Code == code || t.Code.EndsWith(suffix))).OrderBy(t => t.Code).FirstOrDefaultAsync(ct);
        if (template is null || !template.SubjectKinds.Contains(ReviewSubjectKinds.PackRecord))
        {
            log.LogWarning("Pack record {RecordId} follow-up {FollowUp}: the review template {Template} is not set up; no task", row.Id, target.RuleCode, code);
            return null;
        }

        var trigger = TriggerPrefix + target.RuleCode;
        if (await db.Set<ReviewTask>().AsNoTracking().AnyAsync(t => t.TemplateId == template.Id && t.SubjectKind == ReviewSubjectKinds.PackRecord && t.SubjectId == row.Id
                                                                     && t.TriggeredByEvent == trigger, ct)) return null;
        return await reviews.CreateRoleTaskAsync(template.Code, ReviewSubjectKinds.PackRecord, row.Id, row.SiteId, trigger, row.Id, ct);
    }

    private async Task<Guid?> ProgramReviewLinkAsync(PackRecord row, FollowUpTarget target, CancellationToken ct)
    {
        if (target.AboutTargetId is not { } permit) return null;
        var reviewType = target.TargetCode;
        var linkKind = Run12SafetyValues.LinkPermit;
        var exists = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                            join p in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals p.Id
                            join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                            where t.Code == reviewType && l.LinkKind == linkKind && l.TargetId == permit && l.Role == IncidentRole
                            select l.Id).AnyAsync(ct);
        if (exists) return null;
        var review = await (from p in db.Set<PackRecord>()
                            join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                            where t.Code == reviewType && p.SiteId == row.SiteId && p.ClosedAt == null && p.LockedAt == null
                            orderby p.CreatedAt descending, p.Id descending
                            select p).AsNoTracking().FirstOrDefaultAsync(ct);
        if (review is null)
        {
            log.LogWarning("Pack record {RecordId} follow-up {FollowUp}: no open {ReviewType} record at the site; no link", row.Id, target.RuleCode, reviewType);
            return null;
        }

        // the review record already links the permit (for its own reason): the permit is on the list already, nothing to add
        if (await db.Set<PackRecordLink>().AsNoTracking().AnyAsync(l => l.PackRecordId == review.Id && l.LinkKind == linkKind && l.TargetId == permit && l.EndedAt == null, ct))
            return null;
        // Run 12 review fix I7 (fixitems_r6b 7): a second incident linking the same permit at the same moment wins the open-link index; the 409
        // link_exists of this insert then means "already linked" (the idempotent follow-up), so the caller's create or link add never fails. The
        // insert runs under a savepoint so the unit of work stays usable after the refused statement.
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(LinkSavepoint, ct);
        try
        {
            var link = await PackRecordLinkService.InsertAsync(db, audit, review, reviewType, linkKind, permit, null, IncidentRole, ct);
            return link.Id;
        }
        catch (CodedException e) when (e.Code == PackRecordR12Codes.LinkExists)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(LinkSavepoint, CancellationToken.None);
            log.LogInformation("Pack record {RecordId} follow-up {FollowUp}: the permit was linked by a concurrent follow-up", row.Id, target.RuleCode);
            return null;
        }
    }

    private const string LinkSavepoint = "pack_follow_up_link";
}
