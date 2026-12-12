using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (Functional Spec Refrigerant R4 section 2.7): the generic clock_governance of a clock. The clock's review task names its subject;
/// when the subject is a pack record, the record type's stored layout (the record's layout version, else the newest layout carrying the key)
/// carries clock_governance {decision_verb, edit_verb, asset_field, notify_type_prefix, refused_event}. Work never names a pack verb, notice
/// type or event: they are this data. No key: null (the callers fall back to clocks.administer and the platform refusal event).
/// </summary>
internal sealed class ClockGovernanceReader
{
    public async Task<ClockGovernance?> OfClockAsync(AppDbContext db, Guid clockId, CancellationToken ct)
    {
        var task = await db.Set<ReviewTask>().AsNoTracking().Where(t => t.ClockId == clockId).Select(t => new { t.SubjectKind, t.SubjectId }).FirstOrDefaultAsync(ct);
        if (task is null || task.SubjectKind != ReviewSubjectKinds.PackRecord || task.SubjectId is not { } record) return null;
        return await OfRecordAsync(db, record, ct);
    }

    public static async Task<ClockGovernance?> OfRecordAsync(AppDbContext db, Guid recordId, CancellationToken ct)
    {
        var rec = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => new { r.RecordTypeId, r.LayoutVersion, r.SiteId }).SingleOrDefaultAsync(ct);
        if (rec is null) return null;
        var type = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == rec.RecordTypeId).Select(t => new { t.Code, t.PackCode, t.Layouts }).SingleOrDefaultAsync(ct);
        var gov = Parse(type?.Layouts, rec.LayoutVersion);
        if (gov is null || type?.PackCode is null || (gov.StartVerb is not null && gov.MigrationVerb is not null)) return gov;
        // Run 14 R7 (REF-73-AC3, H31): the record_layouts loader keeps a layout_version it already holds when its fields are unchanged and stores
        // nothing else of it (PackContentHandlers: same fields, continue), so the additive governance keys start_verb and migration_verb of a later
        // content version never reach rules.record_type.layouts. They are read from the content version switched on for the record's site (else
        // the organization), the same layout of the same type and version; only these two keys, and only when the stored governance lacks them
        var content = await SwitchedOnContentAsync(db, type.PackCode, rec.SiteId, ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject root || root["record_layouts"] is not JsonArray all) return gov;
        var mine = new JsonArray([.. all.OfType<JsonObject>().Where(l => (string?)l["record_type_code"] == type.Code).Select(l => l.DeepClone())]);
        var fromContent = Parse(mine.ToJsonString(), rec.LayoutVersion);
        return gov with { StartVerb = gov.StartVerb ?? fromContent?.StartVerb, MigrationVerb = gov.MigrationVerb ?? fromContent?.MigrationVerb };
    }

    private static async Task<string?> SwitchedOnContentAsync(AppDbContext db, string packCode, Guid siteId, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (packId is not { } id) return null;
        return await PackContentPins.SwitchedOn(db, id, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct)
               ?? await PackContentPins.SwitchedOn(db, id, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
    }

    public static ClockGovernance? Parse(string? layouts, int? version) => ClockR4Data.Governance(layouts, version);
}

/// <summary>
/// Run 14 R4 (spec 10, RR2): the person-only and verb checks of the R4 clock ports. Order: the clock exists (404), a non-person is refused 403
/// regulated_action_person_only with one refusal row in its own unit (the governance's refused_event, else records.regulatedaction.refused),
/// then visibility (the unknown-id 404 outside the caller's clocks.view sites), then the verb of the governance (403), else clocks.administer.
/// </summary>
public sealed class ClockR4Guard(DeadlineClocks clocks, WorkAccess access, IActorContext actor, IRefusalAudit refusals)
{
    private const string ClockEntity = "Clock";

    public enum Verb
    {
        Decision,
        Edit,
    }

    internal async Task<(WorkOrderClock C, Guid Site, ClockGovernance? Gov)> PersonOnClockAsync(Guid clockId, string route, Verb verb, bool alsoAdminister, CancellationToken ct,
        bool allowOrderClock = false)
    {
        if (await clocks.FindSubjectClockAsync(clockId, ct, allowOrderClock) is null) throw new NotFoundException(ClockEntity);
        var gov = await clocks.GovernanceOfAsync(clockId, ct);
        await EnsurePersonAsync(clockId, gov, route, ct);
        var (c, site) = await clocks.VisibleSubjectClockAsync(clockId, ct, allowOrderClock);
        var name = verb == Verb.Decision ? gov?.DecisionVerb : gov?.EditVerb;
        if (name is not null) await EnsureVerbAsync(name, site, ct);
        if (name is null || alsoAdminister)
            await access.EnsureAsync(Wrenchwell.Modules.Access.Contracts.Areas.Clocks, Wrenchwell.Modules.Access.Contracts.Actions.Administer, site, "You cannot change clocks at this site.", ct);
        return (c, site, gov);
    }

    /// <summary>
    /// Run 14 R7 (REF-73-AC3, ruling F1465: additive, RS roles): the start correction route. When the clock's governance names a start_verb and
    /// the person holds it at the clock's site, that verb alone admits the correction (refrigerant.decide_start); otherwise the as-built checks
    /// (the decision verb and clocks.administer). The order is kept: exists (404), person only (403, one refusal row), visible (404), then verbs.
    /// </summary>
    internal async Task<(WorkOrderClock C, Guid Site, ClockGovernance? Gov)> PersonOnClockForStartAsync(Guid clockId, string route, CancellationToken ct)
    {
        if (await clocks.FindSubjectClockAsync(clockId, ct) is null) throw new NotFoundException(ClockEntity);
        var gov = await clocks.GovernanceOfAsync(clockId, ct);
        if (gov?.StartVerb is { } start && start.IndexOf('.', StringComparison.Ordinal) is var dot && dot > 0 && dot < start.Length - 1)
        {
            await EnsurePersonAsync(clockId, gov, route, ct);
            var (c, site) = await clocks.VisibleSubjectClockAsync(clockId, ct);
            if (await access.HasForSiteAsync(start[..dot], start[(dot + 1)..], site, ct)) return (c, site, gov);
        }

        return await PersonOnClockAsync(clockId, route, Verb.Decision, alsoAdminister: true, ct);
    }

    /// <summary>A non-person (rule, import, sync, API key, AI, system) is refused, audited in its own unit.</summary>
    internal async Task EnsurePersonAsync(Guid clockId, ClockGovernance? gov, string route, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(gov?.RefusedEvent ?? RegulatedActorGuard.RefusedEvent, WorkEntityTypes.Clock, clockId, null,
            new { route, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can change a regulated clock.");
    }

    private async Task EnsureVerbAsync(string verb, Guid site, CancellationToken ct)
    {
        var dot = verb.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == verb.Length - 1) throw new ForbiddenException("This clock's governance names no usable permission.");
        await access.EnsureAsync(verb[..dot], verb[(dot + 1)..], site, $"You need {verb} at this site.", ct);
    }

    internal static string CleanReason(string? reason, int min, int max)
    {
        var r = reason?.Trim();
        if (string.IsNullOrEmpty(r) || r.Length < min || r.Length > max) throw new ValidationException("reason", $"Give a reason of {min} to {max} characters.");
        return r;
    }
}
