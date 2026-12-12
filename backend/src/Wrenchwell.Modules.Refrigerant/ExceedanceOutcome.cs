using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (REF-45; spec 3.6; RR17): the repair outcome, derived and never stored. Precedence failed, confirmed, presumed_repaired, verified,
/// open: a person's outcome entry failed, or the first calculation after the anchor exceeding, is failed; the first calculation after the anchor
/// not exceeding is confirmed; a person's presumed_by_inspection, or the anchor plus the content's presumed months reached with no addition after
/// the anchor, is presumed_repaired; an anchor alone is verified. The month arithmetic is calendar months (AddMonths clamps to the month end).
/// </summary>
public static class ExceedanceOutcome
{
    public const string AnchorFollowupPass = "followup_pass";
    public const string AnchorRepairDate = "repair_date";

    public static string Decide(DateOnly? anchor, string? nextRunState, bool additionAfterAnchor, string? personOutcome, int presumedMonths, DateOnly asOf)
    {
        if (personOutcome == V4.PersonOutcomeFailed) return V4.OutcomeFailed;
        if (anchor is not { } a) return personOutcome == V4.PersonOutcomePresumed ? V4.OutcomePresumed : V4.OutcomeOpen;
        if (nextRunState == LeakRateStates.Exceeds) return V4.OutcomeFailed;
        if (nextRunState is not null) return V4.OutcomeConfirmed;
        if (personOutcome == V4.PersonOutcomePresumed) return V4.OutcomePresumed;
        if (!additionAfterAnchor && asOf >= a.AddMonths(presumedMonths)) return V4.OutcomePresumed;
        return V4.OutcomeVerified;
    }

    /// <summary>The content anchor: the earliest held follow-up (84 set) or the latest repair date once a follow-up has held (82 set).</summary>
    public static DateOnly? Anchor(string anchorKind, DateOnly? earliestFollowupPass, DateOnly? latestRepair) => anchorKind switch
    {
        AnchorRepairDate => earliestFollowupPass is null ? null : latestRepair ?? earliestFollowupPass,
        _ => earliestFollowupPass,
    };
}

/// <summary>The outcome of one record as read now.</summary>
public sealed record ExceedanceOutcomeView(string State, DateOnly? Anchor, string? AnchorKind, DateOnly AsOf, Guid? NextRunId, string? NextRunState, DateOnly? PresumedOn,
    Guid? DecidedBy, string? PersonOutcome);

/// <summary>One leak of a record with the fields its status changes carried (repaired_on, not_repaired_reason, the flags and who set them).</summary>
public sealed record LeakFacts(Guid Id, int Seq, string Status, IReadOnlyDictionary<string, string?> Fields, DateOnly? RepairedOn, string? NotRepairedReason, bool Significant,
    bool NoMoreTime, Guid FlaggedBy, string? StatusReason, Guid ActorId, DateTimeOffset OccurredAt);

/// <summary>
/// Run 14 R4 (REF-45, REF-47; spec 4.5): the reads of a record's entries the outcome, the original period and the detail share. Read only.
/// </summary>
public sealed class ExceedanceOutcomeReads(AppDbContext db, ExceedanceContent content, IClock clock)
{
    public async Task<List<PackRecord>> RecordsOfApplianceAsync(Guid applianceId, CancellationToken ct) =>
        await (from r in db.Set<PackRecord>().AsNoTracking()
               join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
               where t.Code == V4.ExceedanceType && r.AssetId == applianceId
               orderby r.CreatedAt
               select r).ToListAsync(ct);

    public Task<List<PackRecordEntry>> EntriesAsync(Guid recordId, CancellationToken ct) =>
        db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId).OrderBy(e => e.Seq).ToListAsync(ct);

    /// <summary>The leaks with the fields of their status changes (the latest value of each field wins; the flags' setter is the last person who sent them).</summary>
    public async Task<List<LeakFacts>> LeaksAsync(IReadOnlyList<PackRecordEntry> entries, CancellationToken ct)
    {
        var leaks = entries.Where(e => e.EntryKind == V4.KindLeak).ToList();
        var ids = leaks.Select(l => l.Id).ToArray();
        var changes = ids.Length == 0 ? [] : await db.Database.SqlQuery<StatusRow>($"""
            SELECT a.entity_id AS "EntryId", coalesce(a.new_value -> 'fields', 'null'::jsonb)::text AS "Fields", a.actor_id AS "ActorId", a.occurred_at AS "At"
            FROM audit.audit_event a WHERE a.action = {PackRecordR12Events.EntryStatusChanged} AND a.entity_id = ANY({ids}) ORDER BY a.occurred_at, a.seq
            """).ToListAsync(ct);
        var list = new List<LeakFacts>();
        foreach (var l in leaks)
        {
            var fields = ExceedanceService.PackFields(l.Fields);
            var flaggedBy = l.ActorUserId;
            foreach (var c in changes.Where(c => c.EntryId == l.Id))
            {
                if (JsonNode.Parse(c.Fields) is not JsonObject o) continue;
                foreach (var (k, v) in o)
                {
                    fields[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString();
                    if (k is "significant_contributor" or "no_more_time_needed") flaggedBy = c.ActorId ?? flaggedBy;
                }
            }

            list.Add(new LeakFacts(l.Id, l.Seq, l.Status, fields, Date(fields.GetValueOrDefault("repaired_on")), fields.GetValueOrDefault("not_repaired_reason"),
                fields.GetValueOrDefault("significant_contributor") == "true", fields.GetValueOrDefault("no_more_time_needed") == "true", flaggedBy, l.StatusReason, l.ActorUserId,
                l.OccurredAt));
        }

        return list;
    }

    public async Task<ExceedanceOutcomeView> ComputeAsync(PackRecord row, CancellationToken ct)
    {
        var fields = ExceedanceService.PackFields(row.Fields);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var asOf = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
        var entries = await EntriesAsync(row.Id, ct);
        var leaks = await LeaksAsync(entries, ct);
        var rule = ExceedanceContent.Outcome(await content.ContentAsync(row.SiteId, ct), fields.GetValueOrDefault("rule_set") ?? string.Empty);
        var passes = entries.Where(e => e.EntryKind == V4.KindFollowupTest && e.Status == V4.Held)
            .Select(e => Date(ExceedanceService.PackFields(e.Fields).GetValueOrDefault("performed_on")) ?? SiteDateMath.ToSiteLocalDate(e.OccurredAt, zone)).OrderBy(d => d).ToList();
        var latestRepair = leaks.Where(l => l.RepairedOn is not null).Select(l => l.RepairedOn).Max();
        var anchor = rule is { } r ? ExceedanceOutcome.Anchor(r.Anchor, passes.Count == 0 ? null : passes[0], latestRepair) : null;
        var person = entries.Where(e => e.EntryKind == V4.KindOutcome).OrderByDescending(e => e.Seq).FirstOrDefault();
        var personKind = person is null ? null : ExceedanceService.PackFields(person.Fields).GetValueOrDefault("outcome_kind");
        Guid? nextRun = null;
        string? nextState = null;
        var additionAfter = false;
        if (anchor is { } a && row.AssetId is { } appliance)
        {
            var series = LeakRateObserver.SeriesKey(appliance);
            _ = Guid.TryParse(fields.GetValueOrDefault("root_run_id"), out var ownRoot);
            var next = await db.Set<CalcRun>().AsNoTracking()
                .Where(x => x.SeriesKey == series && LeakRateCalculations.Official.Contains(x.CalculationName) && x.AsOfDate > a && x.RootRunId != ownRoot
                            && !db.Set<CalcRun>().Any(s => s.SupersedesRunId == x.Id))
                .OrderBy(x => x.AsOfDate).ThenBy(x => x.OccurredAt).FirstOrDefaultAsync(ct);
            if (next is not null)
            {
                nextRun = next.Id;
                nextState = ExceedanceService.State(next);
            }

            additionAfter = await db.Set<RefrigerantTransaction>().AsNoTracking()
                .AnyAsync(t => t.ApplianceAssetId == appliance && t.Direction == RV.DirectionAdd && t.ReversesId == null && t.ServiceDate > a
                               && !db.Set<RefrigerantTransaction>().Any(x => x.ReversesId == t.Id), ct);
        }

        var months = rule?.Months ?? 0;
        var state = rule is null ? V4.OutcomeOpen : ExceedanceOutcome.Decide(anchor, nextState, additionAfter, personKind, months, asOf);
        return new ExceedanceOutcomeView(state, anchor, rule?.Anchor, asOf, nextRun, nextState, anchor?.AddMonths(months), person?.ActorUserId, personKind);
    }

    internal static DateOnly? Date(string? s) =>
        !string.IsNullOrEmpty(s) && DateOnly.TryParseExact(s.Length >= 10 ? s[..10] : s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private sealed class StatusRow
    {
        public Guid EntryId { get; set; }
        public string Fields { get; set; } = "null";
        public Guid? ActorId { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
