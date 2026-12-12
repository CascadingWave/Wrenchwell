using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>An original-period exception of a leak (REF-47): repaired_late, verified_late or not_repaired_by_due against the ORIGINAL repair due.</summary>
public sealed record OriginalPeriodException(Guid LeakEntryId, Guid ExceedanceId, Guid SiteId, string Kind, DateOnly OriginalDue, DateOnly MissedOn, Guid FlaggedBy);

/// <summary>
/// Run 14 R4 (REF-47; spec 4.5): a leak flagged significant_contributor and no_more_time_needed (a person's input, entry or status fields) is an
/// exception when it was repaired after the original repair due, verified (its first held test) after it, or is still not repaired after it. A
/// recorded extension never moves the original due. A read: no write, no audit row.
/// </summary>
public static class OriginalPeriodReader
{
    public static List<OriginalPeriodException> Compute(Guid exceedanceId, Guid siteId, DateOnly? originalDue, IReadOnlyList<LeakFacts> leaks, IReadOnlyList<PackRecordEntry> entries, DateOnly asOf)
    {
        var list = new List<OriginalPeriodException>();
        if (originalDue is not { } due) return list;
        foreach (var l in leaks.Where(l => l.Significant && l.NoMoreTime))
        {
            if (l.RepairedOn is { } repaired)
            {
                if (repaired > due)
                {
                    list.Add(new OriginalPeriodException(l.Id, exceedanceId, siteId, "repaired_late", due, repaired, l.FlaggedBy));
                    continue;
                }

                var firstHeld = entries.Where(e => e.EntryKind == V4.KindInitialTest && e.Status == V4.Held
                                                   && ExceedanceService.PackFields(e.Fields).GetValueOrDefault("leak_entry_id") == l.Id.ToString("D"))
                    .Select(e => ExceedanceOutcomeReads.Date(ExceedanceService.PackFields(e.Fields).GetValueOrDefault("performed_on"))).Where(d => d is not null).Min();
                if (firstHeld is { } held && held > due) list.Add(new OriginalPeriodException(l.Id, exceedanceId, siteId, "verified_late", due, held, l.FlaggedBy));
                continue;
            }

            if (asOf > due) list.Add(new OriginalPeriodException(l.Id, exceedanceId, siteId, "not_repaired_by_due", due, due.AddDays(1), l.FlaggedBy));
        }

        return list;
    }
}

/// <summary>
/// Run 14 R4 (REF-36 to REF-47; spec 5 GET /refrigerant/exceedances and /{id}; U7): the exceedance reads. The detail carries the header, the leaks
/// with their tests and status fields, the tests ("late entry" when entered late), the warnings, the chain's clocks with the Work display fields
/// and the two-tap links (calculation run and transaction, "transaction not stored" when the record has none), the work orders, the derived
/// outcome, the original-period exceptions, the extension requests, the decisions and the restore gap banner. Site scope: refrigerant.view at
/// the record's site and the pack on (else the unknown-id 404).
/// </summary>
public sealed class ExceedanceReads(AppDbContext db, RefrigerantAccess access, ExceedanceService exceedances, ExceedanceOutcomeReads outcomes, ISubjectClockViews clockViews,
    ExtensionRequestService requests, ExceedanceContent content)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JsonObject> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await exceedances.VisibleRecordAsync(id, ct);
        var fields = ExceedanceService.PackFields(row.Fields);
        var entries = await outcomes.EntriesAsync(row.Id, ct);
        var leaks = await outcomes.LeaksAsync(entries, ct);
        var outcome = await outcomes.ComputeAsync(row, ct);
        var clocks = await clockViews.ForSubjectsAsync([row.Id], ct);
        var chain = clocks.Where(c => c.TemplateCode != V4.ConfirmClock).ToList();
        var hasTx = !string.IsNullOrEmpty(fields.GetValueOrDefault("transaction_id"));
        var clockArray = new JsonArray();
        foreach (var c in chain)
        {
            var o = JsonSerializer.SerializeToNode(c, Json)!.AsObject();
            o["links"] = new JsonObject { ["calculationRunId"] = fields.GetValueOrDefault("calc_run_id"), ["transactionId"] = hasTx ? fields.GetValueOrDefault("transaction_id") : null };
            if (!hasTx) o["transactionNote"] = V4.TransactionNotStored;
            o["state"] = c.Status is "satisfied" or "closed" or "cancelled" ? "closed" : "open";
            clockArray.Add(o);
        }

        var repairCode = chain.FirstOrDefault(c => c.TemplateCode.EndsWith(".repair", StringComparison.Ordinal));
        var asOf = outcome.AsOf;
        var exceptions = OriginalPeriodReader.Compute(row.Id, row.SiteId, repairCode?.OriginalDueLocalDate, leaks, entries, asOf);
        var tests = entries.Where(e => e.EntryKind is V4.KindInitialTest or V4.KindFollowupTest).ToList();
        var leakArray = new JsonArray();
        foreach (var l in leaks)
        {
            var o = new JsonObject
            {
                ["id"] = l.Id, ["seq"] = l.Seq, ["status"] = l.Status, ["statusReason"] = l.StatusReason, ["location"] = l.Fields.GetValueOrDefault("location"),
                ["component"] = l.Fields.GetValueOrDefault("component"), ["failureCode"] = l.Fields.GetValueOrDefault("failure_code"), ["repairedOn"] = D(l.RepairedOn),
                ["notRepairedReason"] = l.NotRepairedReason, ["significantContributor"] = l.Significant, ["noMoreTimeNeeded"] = l.NoMoreTime, ["flaggedBy"] = l.FlaggedBy,
                ["recordedBy"] = l.ActorId,
            };
            o["tests"] = new JsonArray([.. tests.Where(t => ExceedanceService.PackFields(t.Fields).GetValueOrDefault("leak_entry_id") == l.Id.ToString("D"))
                .Select(t => (JsonNode)TestJson(t))]);
            leakArray.Add(o);
        }

        var orders = await (from link in db.Set<PackRecordLink>().AsNoTracking()
                            join w in db.Set<WorkOrder>().AsNoTracking() on link.TargetId equals w.Id
                            join tp in db.Set<WorkOrderTemplate>().AsNoTracking() on w.WorkOrderTemplateId equals tp.Id into tps
                            from tp in tps.DefaultIfEmpty()
                            where link.PackRecordId == row.Id && link.LinkKind == Run12SafetyValues.LinkWorkOrder && link.EndedAt == null
                            orderby w.CreatedAt
                            select new { w.Id, w.Number, w.Title, w.Status, w.DueDate, link.Role, Template = tp == null ? null : tp.PackItemCode }).ToListAsync(ct);
        var orderIds = orders.Select(o => o.Id).ToList();
        var assignees = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => orderIds.Contains(a.WorkOrderId)).Select(a => new { a.WorkOrderId, a.AssigneeUserId }).ToListAsync(ct);
        var requestIds = await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkPackRecord && l.Role == V4.RoleExtensionRequest && l.EndedAt == null).Select(l => l.TargetId).ToListAsync(ct);
        var requestArray = new JsonArray();
        foreach (var r in requestIds) requestArray.Add(await requests.GetAsync(r, ct));
        return new JsonObject
        {
            ["id"] = row.Id, ["applianceId"] = fields.GetValueOrDefault("appliance"), ["siteId"] = row.SiteId, ["calcRunId"] = fields.GetValueOrDefault("calc_run_id"),
            ["rootRunId"] = fields.GetValueOrDefault("root_run_id"), ["transactionId"] = fields.GetValueOrDefault("transaction_id"),
            ["transactionNote"] = hasTx ? null : V4.TransactionNotStored, ["exceedanceDate"] = fields.GetValueOrDefault("exceedance_date"),
            ["ratePercentExact"] = fields.GetValueOrDefault("rate_percent_exact"), ["rateDisplay"] = fields.GetValueOrDefault("rate_display"), ["threshold"] = fields.GetValueOrDefault("threshold"),
            ["ruleSet"] = fields.GetValueOrDefault("rule_set"), ["lateDiscovered"] = fields.GetValueOrDefault("late_discovered") == "true",
            ["shutdownRequired"] = fields.GetValueOrDefault("shutdown_required") == "true", ["repairWorkOrderId"] = fields.GetValueOrDefault("repair_work_order_id"),
            ["chainState"] = fields.GetValueOrDefault("chain_state"), ["sourceRef"] = row.SourceRef, ["leaks"] = leakArray,
            ["tests"] = new JsonArray([.. tests.Select(t => (JsonNode)TestJson(t))]),
            ["warnings"] = new JsonArray([.. entries.Where(e => e.EntryKind == V4.KindAdditionWarning).Select(e => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["status"] = e.Status, ["transactionId"] = ExceedanceService.PackFields(e.Fields).GetValueOrDefault("transaction_id"),
                ["addedOn"] = ExceedanceService.PackFields(e.Fields).GetValueOrDefault("added_on"), ["text"] = "added before initial verification test",
            })]),
            ["clocks"] = clockArray,
            ["workOrders"] = new JsonArray([.. orders.Select(o => (JsonNode)new JsonObject
            {
                ["id"] = o.Id, ["number"] = o.Number, ["title"] = o.Title, ["status"] = o.Status, ["dueDate"] = D(o.DueDate), ["role"] = o.Role, ["templateCode"] = o.Template,
                ["assigneeId"] = assignees.FirstOrDefault(a => a.WorkOrderId == o.Id)?.AssigneeUserId,
            })]),
            ["outcome"] = new JsonObject
            {
                ["state"] = outcome.State, ["anchor"] = D(outcome.Anchor), ["anchorKind"] = outcome.AnchorKind, ["asOf"] = D(outcome.AsOf), ["presumedOn"] = D(outcome.PresumedOn),
                ["nextRunId"] = outcome.NextRunId, ["nextRunState"] = outcome.NextRunState, ["decidedBy"] = outcome.DecidedBy, ["personOutcome"] = outcome.PersonOutcome,
            },
            ["originalPeriodExceptions"] = new JsonArray([.. exceptions.Select(x => (JsonNode)new JsonObject
            {
                ["leakEntryId"] = x.LeakEntryId, ["kind"] = x.Kind, ["originalDue"] = D(x.OriginalDue), ["missedOn"] = D(x.MissedOn), ["flaggedBy"] = x.FlaggedBy,
                ["label"] = "outside the initial period",
            })]),
            ["extensionRequests"] = requestArray,
            ["decisions"] = new JsonArray([.. entries.Where(e => e.EntryKind == V4.KindDecision).Select(e => (JsonNode)new JsonObject
            {
                ["entryId"] = e.Id, ["decision"] = e.Status, ["decisionKind"] = ExceedanceService.PackFields(e.Fields).GetValueOrDefault("decision_kind"),
                ["reason"] = ExceedanceService.PackFields(e.Fields).GetValueOrDefault("reason"), ["by"] = e.ActorUserId, ["at"] = e.RecordedAt ?? e.OccurredAt,
            })]),
            ["restoreGap"] = await RestoreGapAsync(row, ct),
            ["options"] = await OptionsAsync(row.SiteId, ct),
        };
    }

    public async Task<IReadOnlyList<JsonObject>> ListAsync(Guid? siteId, string? outcome, bool? overdue, bool? lateDiscovered, Guid? assetId, int page, int size, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var active = await access.ActiveSitesAsync(sites, ct);
        var q = from r in db.Set<PackRecord>().AsNoTracking()
                join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                where t.Code == V4.ExceedanceType && active.Contains(r.SiteId)
                select r;
        if (siteId is { } s) q = q.Where(r => r.SiteId == s);
        if (assetId is { } a) q = q.Where(r => r.AssetId == a);
        var rows = await q.OrderByDescending(r => r.CreatedAt).Take(500).ToListAsync(ct);
        var clocks = rows.Count == 0 ? [] : await clockViews.ForSubjectsAsync([.. rows.Select(r => r.Id)], ct);
        var list = new List<JsonObject>();
        foreach (var r in rows)
        {
            var f = ExceedanceService.PackFields(r.Fields);
            var o = await outcomes.ComputeAsync(r, ct);
            var mine = clocks.Where(c => c.SubjectId == r.Id && c.TemplateCode != V4.ConfirmClock).ToList();
            var late = f.GetValueOrDefault("late_discovered") == "true";
            var isOverdue = mine.Any(c => c.Status == "breached" && !c.Informational);
            if (outcome is not null && o.State != outcome) continue;
            if (overdue is { } ov && ov != isOverdue) continue;
            if (lateDiscovered is { } ld && ld != late) continue;
            list.Add(new JsonObject
            {
                ["id"] = r.Id, ["applianceId"] = f.GetValueOrDefault("appliance"), ["siteId"] = r.SiteId, ["exceedanceDate"] = f.GetValueOrDefault("exceedance_date"), ["outcome"] = o.State,
                ["overdue"] = isOverdue, ["lateDiscovered"] = late, ["chainState"] = f.GetValueOrDefault("chain_state"), ["title"] = r.Title,
                ["repairDue"] = D(mine.FirstOrDefault(c => c.TemplateCode.EndsWith(".repair", StringComparison.Ordinal))?.DueLocalDate),
            });
        }

        return [.. list.Skip(Math.Max(page - 1, 0) * size).Take(size)];
    }

    /// <summary>The starter lists the forms offer (pack content config_lists; codes and labels), so no list is held in the screen.</summary>
    private async Task<JsonObject> OptionsAsync(Guid siteId, CancellationToken ct)
    {
        var root = await content.ContentAsync(siteId, ct);
        JsonArray List(string code) => new([.. ((root?["config_lists"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(l => (string?)l["code"] == code)?["values"] as JsonArray ?? [])
            .OfType<JsonObject>().Select(v => (JsonNode)new JsonObject { ["code"] = (string?)v["code"], ["label"] = (string?)v["label"] })]);
        return new JsonObject
        {
            ["components"] = List("refrigerant_leak_components"), ["testMethods"] = List("refrigerant_test_methods"), ["notNormalReasons"] = List("refrigerant_not_normal_reasons"),
            ["notRepairedReasons"] = List("refrigerant_not_repaired_reasons"), ["conditions"] = List("refrigerant_extension_conditions"),
        };
    }

    /// <summary>REF-38-AC4: the latest restore of the organization recorded after the record was created (the operations register), or null.</summary>
    private async Task<JsonObject?> RestoreGapAsync(PackRecord row, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        var point = "restore_gap_" + Guid.NewGuid().ToString("N");
        if (tx is not null) await tx.CreateSavepointAsync(point, ct);
        try
        {
            // F1405 (RS): the register is operator-only; the app reads only the restore instant through platform.latest_restore_at (M242, session org or
            // installation scope, SECURITY DEFINER), never the table
            var at = (await db.Database.SqlQuery<DateTimeOffset?>($"""
                SELECT platform.latest_restore_at({CreatedOf(row)}) AS "Value"
                """).ToListAsync(ct)).Where(v => v is not null).Select(v => v!.Value).ToList();
            return at.Count == 0 ? null : new JsonObject
            {
                ["restoredAt"] = at[0], ["date"] = at[0].UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["text"] = "A restore was recorded after this exceedance was created; check that every later entry is present.",
            };
        }
        catch (PostgresException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(point, ct);
            return null;
        }
    }

    /// <summary>The wall-clock creation of the record: the UUIDv7 time of its id (the server clock at insert), else created_at.</summary>
    private static DateTimeOffset CreatedOf(PackRecord row)
    {
        var b = row.Id.ToByteArray(bigEndian: true);
        if ((b[6] >> 4) != 7) return row.CreatedAt;
        long ms = 0;
        for (var i = 0; i < 6; i++) ms = (ms << 8) | b[i];
        return DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }

    private static JsonObject TestJson(PackRecordEntry t)
    {
        var f = ExceedanceService.PackFields(t.Fields);
        return new JsonObject
        {
            ["id"] = t.Id, ["kind"] = t.EntryKind, ["status"] = t.Status, ["leakEntryId"] = f.GetValueOrDefault("leak_entry_id"), ["testMethod"] = f.GetValueOrDefault("test_method"),
            ["performedOn"] = f.GetValueOrDefault("performed_on"), ["performer"] = f.GetValueOrDefault("performer"), ["normalOperationDate"] = f.GetValueOrDefault("normal_operation_date"),
            ["normalOperatingConditions"] = f.GetValueOrDefault("normal_operating_conditions"), ["notNormalReason"] = f.GetValueOrDefault("not_normal_reason"),
            ["lateReason"] = f.GetValueOrDefault("late_reason"), ["lateLabel"] = string.IsNullOrEmpty(f.GetValueOrDefault("late_reason")) ? null : "late entry",
        };
    }

    private static string? D(DateOnly? d) => d is { } x ? ExceedanceService.Ds(x) : null;
}

/// <summary>Run 14 R4 (spec 4.5): report source pack_refrigerant_exceedances (open, late discovered, added before test, the outcome) for the tiles.</summary>
public sealed class ExceedanceRegisterRows(AppDbContext db, ExceedanceOutcomeReads outcomes) : IPackRowSource
{
    public string Source => "pack_refrigerant_exceedances";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("exceedance", "Exceedance", "text"), new("appliance", "Appliance", "text"), new("exceedance_date", "Exceedance date", "date"), new("outcome", "Outcome", "text"),
        new("open", "Open", "bool"), new("late_discovered", "Late discovered", "bool"), new("added_before_test", "Added before the initial test", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == V4.ExceedanceType
                          select r).ToListAsync(ct);
        var list = new List<JsonObject>();
        foreach (var r in rows.Where(r => sites is null || sites.Contains(r.SiteId)))
        {
            var f = ExceedanceService.PackFields(r.Fields);
            var o = await outcomes.ComputeAsync(r, ct);
            var warning = await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == r.Id && e.EntryKind == V4.KindAdditionWarning && e.Status == V4.WarningOpen, ct);
            list.Add(new JsonObject
            {
                ["exceedance"] = r.Id.ToString("D"), ["appliance"] = f.GetValueOrDefault("appliance"), ["exceedance_date"] = f.GetValueOrDefault("exceedance_date"), ["outcome"] = o.State,
                ["open"] = f.GetValueOrDefault("chain_state") == "open", ["late_discovered"] = f.GetValueOrDefault("late_discovered") == "true", ["added_before_test"] = warning,
            });
        }

        return list;
    }
}

/// <summary>Run 14 R4 (spec 4.5, 4.7): report source pack_clock_board: the review-task clocks of exceedance records (informational windows left out), overdue when breached.</summary>
public sealed class ExceedanceClockBoardRows(AppDbContext db, ISubjectClockViews clockViews) : IPackRowSource
{
    public string Source => "pack_clock_board";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("clock", "Clock", "text"), new("exceedance", "Exceedance", "text"), new("template", "Clock template", "text"), new("status", "Status", "text"),
        new("due", "Due", "date"), new("days_left", "Days left", "number"), new("overdue", "Overdue", "bool"), new("open", "Open", "bool"), // R7 (REF-67): open, the tile count
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var records = await (from r in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                             where t.Code == V4.ExceedanceType
                             select new { r.Id, r.SiteId }).ToListAsync(ct);
        var ids = records.Where(r => sites is null || sites.Contains(r.SiteId)).Select(r => r.Id).ToList();
        if (ids.Count == 0) return [];
        var list = new List<JsonObject>();
        foreach (var c in await clockViews.ForSubjectsAsync(ids, ct))
        {
            if (c.Informational || c.TemplateCode == V4.ConfirmClock || c.Status is "satisfied" or "closed" or "cancelled") continue;
            list.Add(new JsonObject
            {
                ["clock"] = c.ClockId.ToString("D"), ["exceedance"] = c.SubjectId?.ToString("D"), ["template"] = c.TemplateCode, ["status"] = c.Status,
                ["due"] = ExceedanceService.Ds(c.DueLocalDate), ["days_left"] = c.DaysLeft, ["overdue"] = c.Status == "breached", ["open"] = true,
            });
        }

        return list;
    }
}

/// <summary>Run 14 R4 (REF-47; spec 4.5): report source pack_original_period_exceptions: the leaks outside the initial period at the sites asked.</summary>
public sealed class OriginalPeriodRows(AppDbContext db, ExceedanceOutcomeReads outcomes, ISubjectClockViews clockViews, IClock clock) : IPackRowSource
{
    public string Source => "pack_original_period_exceptions";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("leak", "Leak", "text"), new("exceedance", "Exceedance", "text"), new("kind", "Kind", "text"), new("original_due", "Original due", "date"), new("missed_on", "Missed on", "date"),
        new("exception", "Outside the initial period", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == V4.ExceedanceType
                          select r).ToListAsync(ct);
        var list = new List<JsonObject>();
        foreach (var r in rows.Where(r => sites is null || sites.Contains(r.SiteId)))
        {
            var entries = await outcomes.EntriesAsync(r.Id, ct);
            var leaks = await outcomes.LeaksAsync(entries, ct);
            var repair = (await clockViews.ForSubjectsAsync([r.Id], ct)).FirstOrDefault(c => c.TemplateCode.EndsWith(".repair", StringComparison.Ordinal));
            var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == r.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
            foreach (var x in OriginalPeriodReader.Compute(r.Id, r.SiteId, repair?.OriginalDueLocalDate, leaks, entries, SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone)))
            {
                list.Add(new JsonObject
                {
                    ["leak"] = x.LeakEntryId.ToString("D"), ["exceedance"] = r.Id.ToString("D"), ["kind"] = x.Kind, ["original_due"] = ExceedanceService.Ds(x.OriginalDue),
                    ["missed_on"] = ExceedanceService.Ds(x.MissedOn), ["exception"] = true,
                });
            }
        }

        return list;
    }
}
