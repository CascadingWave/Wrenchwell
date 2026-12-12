using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using R7 = Wrenchwell.Data.Entities.Run14RefrigerantR7Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>Run 14 R7 (REF-69; spec R7 6): the audit events of imported refrigerant history (also rows of docs/audit/event-catalog.md).</summary>
public static class RefrigerantR7Events
{
    public const string ImportCommitted = "refrigerant.import.committed";
    public const string ImportAccepted = "refrigerant.import.accepted";
    public const string ImportRejected = "refrigerant.import.rejected";

    public static readonly string[] All = [ImportCommitted, ImportAccepted, ImportRejected];
}

public static class RefrigerantR7Codes
{
    public const string RowDecided = "import_row_decided";
    public const string SecondPersonRequired = "import_second_person_required";
    public const string MethodNotChosen = "leak_rate_method_not_chosen";
    public const string ApplianceRetired = "appliance_retired";
    public const string EntityType = "imported_history_row";
    public const string EntityName = "Imported history row";
    public const string NotYetAccepted = "not yet accepted for calculation";
    public const string AcceptedLabel = "accepted for calculation";
    public const string RejectedLabel = "rejected, not counted";

    public static string Label(string state) => state switch
    {
        R7.Accepted => AcceptedLabel,
        R7.Rejected => RejectedLabel,
        _ => NotYetAccepted,
    };
}

/// <summary>
/// Run 14 R7 (REF-69; spec R7 4.1; RR26): import template refrigerant_history. Each valid line is STAGED as a pending app.imported_history_row
/// (no transaction, no calculation run, no clock, no exceedance, no notice): an appliance the importer cannot see (another organization, a site
/// without refrigerant.import or refrigerant.view, the pack off) reads as unknown; a retired appliance, a future date, a non-positive or
/// inexact quantity, a reason outside the addition reasons and a duplicate of an earlier import (the row hash) are row errors. Dry run and commit
/// share this one apply path. The dry run and the commit carry the pounds by appliance against the previous batch of each appliance.
/// </summary>
public sealed class RefrigerantImportTemplate(AppDbContext db, RefrigerantAccess access, ApplianceReads appliances, IActorContext actor, IAuditWriter audit, IClock clock)
    : IImportTemplate, IImportRunGuard, IImportBatchObserver, IImportRunSummary
{
    public const string Kind = "refrigerant_history";
    private const decimal OuncesPerPound = 16m;

    /// <summary>The first quantity app.imported_history_row.quantity_lb numeric(14,4) cannot hold (ten integer digits): a storage bound of M255, not a rule.</summary>
    public const decimal StorageLimitPounds = 10_000_000_000m;

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 110;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("appliance_code", true, "The appliance tag or short code", "RTU-4"),
        new("date", true, "The date of the addition at the site (YYYY-MM-DD)", "2026-03-10"),
        new("pounds", true, "Whole or decimal pounds added", "18"),
        new("ounces", false, "Ounces added besides the pounds (0 to 15)", "0"),
        new("refrigerant_type", true, "The refrigerant type as recorded", "R-404A"),
        new("reason", true, "The addition reason code", "leak_service"),
        new("cylinder_text", false, "The cylinder as written (no cylinder is created)", null),
        new("note", false, "Contractor, invoice or other note as imported", "invoice 4471"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.Import);

    // ------------------------------------------------------------------------------------------- run guard: a person only (never an API key)

    public bool PersonOnly => true;

    public Task BeforeStageAsync(int rows, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>The dry run shows the pack's help text of the template (content import_templates; a fixed fallback when the pack states none).</summary>
    public async Task<IReadOnlyList<string>> BeforeRunAsync(string mode, bool dryRun, int rows, CancellationToken ct = default)
    {
        if (!dryRun) return [];
        var content = await PackSettingReads.ContentAsync(db, access.Pack.PackCode, null, ct);
        var help = (content?["import_templates"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(t => (string?)t["code"] == Kind).Select(t => (string?)t["help_text"]).FirstOrDefault();
        return [help ?? "Imported rows are staged and unsigned. They count toward a leak-rate calculation only after a person accepts them."];
    }

    // ------------------------------------------------------------------------------------------- rows

    private sealed record Resolved(Guid Id, string Tag, Guid SiteId, string Zone, string Status);

    private async Task<Resolved?> ApplianceAsync(string? code, CancellationToken ct)
    {
        var c = (code ?? string.Empty).Trim();
        if (c.Length == 0) return null;
        var lower = c.ToLowerInvariant();
        var ids = await (from a in db.Set<Asset>().AsNoTracking()
                         join k in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals k.Id
                         where k.PackItemCode == access.Pack.ApplianceClassItemCode && (a.Tag.ToLower() == lower || a.ShortCode.ToLower() == lower)
                         select a.Id).Take(2).ToListAsync(ct);
        if (ids.Count != 1) return null;
        var f = await appliances.FindAsync(ids[0], ct);
        if (f is null) return null;
        // an appliance outside the importer's refrigerant.view and refrigerant.import sites, or where the pack is off, is unknown (no oracle)
        if (!await access.HasAsync(Actions.View, f.SiteId, ct) || !await access.HasAsync(Actions.Import, f.SiteId, ct) || !await access.PackActiveAsync(f.SiteId, ct)) return null;
        return new Resolved(f.Id, f.Tag, f.SiteId, f.SiteTimeZone, f.Status);
    }

    private static string? V(IReadOnlyDictionary<string, string?> values, string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    /// <summary>The exact pounds of the line (pounds plus ounces / 16), or null with the message.</summary>
    public static (decimal? Pounds, string? Error) Quantity(string? pounds, string? ounces)
    {
        if (!decimal.TryParse(pounds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var lb)) return (null, "Enter the pounds as a number.");
        var oz = 0m;
        if (ounces is not null && (!decimal.TryParse(ounces, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out oz) || oz >= OuncesPerPound))
            return (null, "Enter the ounces as a number from 0 to 15.");
        var total = lb + (oz / OuncesPerPound);
        if (decimal.Round(total, 4) != total) return (null, "The quantity has more than 4 decimal places of a pound.");
        if (total <= 0) return (null, "The quantity must be more than zero.");
        // review finding 4: the column is numeric(14,4) (a storage bound, not a rule number); a larger quantity is a row error, never an overflow 500
        if (total >= StorageLimitPounds) return (null, "The quantity is too large to record (fewer than ten digits of pounds).");
        return (total, null);
    }

    /// <summary>SHA-256 (hex) of the canonical content of a staged line (appliance, date, exact pounds, type, reason, cylinder text, note).</summary>
    public static string RowHash(Guid appliance, DateOnly on, decimal pounds, string type, string reason, string? cylinder, string? note)
    {
        var canonical = string.Join('\u001f', appliance.ToString("D"), on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), RefrigerantText.Lb(pounds), type.ToLowerInvariant(),
            reason, cylinder ?? string.Empty, note ?? string.Empty);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private sealed record Line(Resolved Appliance, DateOnly On, decimal Pounds, string Type, string Reason, string? Cylinder, string? Note, string Hash);

    /// <summary>
    /// The one validation of a line (the apply path and the run summary): the appliance, the date, the exact quantity, the type, the reason,
    /// the text bounds and the duplicate of an EARLIER import (rows of <paramref name="batchId"/> itself are not earlier). Read only.
    /// </summary>
    private async Task<(Line? Line, List<ImportMessage> Errors)> ValidateAsync(IReadOnlyDictionary<string, string?> values, Guid batchId, CancellationToken ct, int? rowNo = null)
    {
        var errors = new List<ImportMessage>();
        var code = V(values, "appliance_code");
        var a = await ApplianceAsync(code, ct);
        if (a is null) errors.Add(new ImportMessage("appliance_code", $"No appliance {code} that you can import for was found."));
        else if (a.Status is AssetStatuses.Retired or AssetStatuses.Disposed) errors.Add(new ImportMessage("appliance_code", $"Appliance {a.Tag} is retired; history is not imported onto it."));
        DateOnly on = default;
        if (!DateOnly.TryParseExact(V(values, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out on)) errors.Add(new ImportMessage("date", "Enter the date as YYYY-MM-DD."));
        else if (a is not null && on > SiteDateMath.ToSiteLocalDate(clock.UtcNow, a.Zone)) errors.Add(new ImportMessage("date", "The date is in the future at the site."));
        var (qty, qtyError) = Quantity(V(values, "pounds"), V(values, "ounces"));
        if (qtyError is not null) errors.Add(new ImportMessage("pounds", qtyError));
        var type = V(values, "refrigerant_type");
        if (type is null || type.Length > 100) errors.Add(new ImportMessage("refrigerant_type", "Enter the refrigerant type (1 to 100 characters)."));
        var reason = V(values, "reason");
        if (reason is null || !Run14RefrigerantR2Values.AdditionReasons.Contains(reason)) errors.Add(new ImportMessage("reason", "Choose an addition reason code from the reason list."));
        var cylinder = V(values, "cylinder_text");
        if (cylinder is { Length: > 200 }) errors.Add(new ImportMessage("cylinder_text", "Keep the cylinder text to 200 characters."));
        var note = V(values, "note");
        if (note is { Length: > 500 }) errors.Add(new ImportMessage("note", "Keep the note to 500 characters."));
        if (errors.Count > 0) return (null, errors);

        var hash = RowHash(a!.Id, on, qty!.Value, type!, reason!, cylinder, note);
        var earlier = await (from r in db.Set<ImportedHistoryRow>().AsNoTracking()
                             join b in db.Set<ImportBatch>().AsNoTracking() on r.BatchId equals b.Id
                             where r.ApplianceAssetId == a.Id && r.RowHash == hash && r.BatchId != batchId
                             select new { b.BatchNumber, r.RowNo }).FirstOrDefaultAsync(ct);
        if (earlier is not null)
        {
            errors.Add(new ImportMessage(null, $"Duplicate of an earlier import (batch {earlier.BatchNumber}, line {earlier.RowNo}) for appliance {a.Tag}."));
            return (null, errors);
        }
        // Run 14 R7 review D1: the same line earlier in THIS file (a row of this batch with a lower line number) is the friendly duplicate error, never a 23505
        if (rowNo is { } n && await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.BatchId == batchId && r.ApplianceAssetId == a.Id && r.RowHash == hash && r.RowNo < n)
                .OrderBy(r => r.RowNo).Select(r => (int?)r.RowNo).FirstOrDefaultAsync(ct) is { } m)
        {
            errors.Add(new ImportMessage(null, $"Duplicate of line {m} of this file for appliance {a.Tag}."));
            return (null, errors);
        }

        return (new Line(a, on, qty.Value, type!, reason!, cylinder, note, hash), errors);
    }

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(values);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (line, errors) = await ValidateAsync(values, context.BatchId, ct, context.RowNumber);
        if (line is null) return ImportRowOutcome.Fail(null, [.. errors]);
        var row = new ImportedHistoryRow
        {
            OrgId = orgId, Id = Ids.New(), BatchId = context.BatchId, RowNo = context.RowNumber, SiteId = line.Appliance.SiteId, ApplianceAssetId = line.Appliance.Id,
            OccurredOn = line.On, QuantityLb = line.Pounds, RefrigerantType = line.Type, ReasonCode = line.Reason, CylinderRef = line.Cylinder, SourceNote = line.Note,
            ImportedBy = actor.ActorId, State = R7.Pending, RowHash = line.Hash,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return new ImportRowOutcome(ImportOutcomes.Created, RefrigerantR7Codes.EntityType, row.Id, null, []);
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("Imported history rows are never removed: reject a pending row instead.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("Imported history rows are never removed: reject a pending row instead.");

    // ------------------------------------------------------------------------------------------- commit event and the comparison read

    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var rows = await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.BatchId == batch.BatchId).Select(r => new { r.ApplianceAssetId, r.QuantityLb }).ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR7Events.ImportCommitted, ImportEntityTypes.Batch, batch.BatchId, null, new
        {
            batch_id = batch.BatchId, batch_number = batch.BatchNumber, staged = rows.Count, errors = batch.Errors, skip_bad_rows = batch.SkipBadRows, imported_by = actor.ActorId,
            appliances = rows.Select(r => r.ApplianceAssetId).Distinct().Count(), state = R7.Pending,
        }), ct);
    }

    public async Task<IReadOnlyList<string>> RunSummaryAsync(Guid batchId, IReadOnlyList<IReadOnlyDictionary<string, string?>> rows, bool dryRun, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var byAppliance = new Dictionary<Guid, (string Tag, decimal Pounds)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in rows)
        {
            // review finding 5: only lines that are not errors count (the one validation of the apply path; this batch's own rows are not earlier)
            if ((await ValidateAsync(v, batchId, ct)).Line is not { } line || !seen.Add(line.Appliance.Id.ToString("N") + line.Hash)) continue; // a repeat in the file is the unique-key error
            var (a, lb) = (line.Appliance, line.Pounds);
            byAppliance[a.Id] = byAppliance.TryGetValue(a.Id, out var x) ? (x.Tag, x.Pounds + lb) : (a.Tag, lb);
        }

        var lines = new List<string>();
        foreach (var (id, (tag, pounds)) in byAppliance.OrderBy(k => k.Value.Tag, StringComparer.Ordinal))
        {
            var previous = await (from r in db.Set<ImportedHistoryRow>().AsNoTracking()
                                  join b in db.Set<ImportBatch>().AsNoTracking() on r.BatchId equals b.Id
                                  where r.ApplianceAssetId == id && r.BatchId != batchId
                                  orderby b.CreatedAt descending, b.Id descending
                                  select new { b.Id, b.BatchNumber }).FirstOrDefaultAsync(ct);
            decimal? before = previous is null ? null
                : await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.BatchId == previous.Id && r.ApplianceAssetId == id).SumAsync(r => r.QuantityLb, ct);
            lines.Add(previous is null
                ? $"Pounds by appliance: {tag} {RefrigerantText.Lb(pounds)} lb in this file; no previous batch for this appliance."
                : $"Pounds by appliance: {tag} {RefrigerantText.Lb(pounds)} lb in this file; previous batch {previous.BatchNumber} {RefrigerantText.Lb(before!.Value)} lb.");
        }

        return lines;
    }
}

/// <summary>POST /refrigerant/imported-history/{id}/accept and /reject.</summary>
public sealed record DecideImportedRow(string? Reason, int? ExpectedPendingCount = null);

/// <summary>GET /refrigerant/imported-history: the rows (pending, accepted, rejected) and whether more exist than the page holds.</summary>
public sealed record ImportedHistoryPage(IReadOnlyList<ImportedHistoryRowView> Items, bool Truncated);

public sealed record ImportedHistoryRowView(Guid Id, Guid BatchId, string? BatchNumber, int RowNo, Guid SiteId, Guid ApplianceId, string? ApplianceTag, DateOnly OccurredOn,
    string QuantityPounds, string RefrigerantType, string ReasonCode, string? CylinderText, string? Note, Guid ImportedBy, DateTimeOffset ImportedAt, string State, string StateLabel,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionReason, Guid? CalcRunId, Guid? RecomputeRequestId)
{
    public bool RecomputeQueued => RecomputeRequestId is not null;
}

/// <summary>
/// Run 14 R7 (REF-69; spec R7 3.1, 4.2, 5.1; RR11, RR26, F1468, F1472): the list and the decisions of staged imported history. A decision is a
/// person's (an organization API key, a rule, a sync replay, an AI hook, an import or a system path: 403 regulated_action_person_only, one
/// refusal row in its own unit), needs refrigerant.accept_history at the row's site (a row outside the caller's refrigerant.view sites, of another
/// organization or where the pack is off is the unknown-id 404), and is final (one winner; the loser 409 import_row_decided). F1468 (RS, dual
/// control): the person who imported the batch cannot accept its rows; a second person does. F1472 (RS, calculation integrity and roles): the
/// accept is the recorded decision only, the accepting person runs no calculation; it queues ONE recompute request of the series naming the row
/// (M256), and the existing CalcRecomputeWorker stores the imported addition's run (input imported true, site-local noon of the line, R7-Q3) and
/// restates the later runs. All in one transaction with the audit row (refrigerant.import.accepted, both ids).
/// </summary>
public sealed class ImportedHistoryService(AppDbContext db, RefrigerantAccess access, IActorContext actor, IAuditWriter audit, ApplianceReads appliances)
{
    private const string AcceptRoute = "POST /refrigerant/imported-history/{id}/accept";
    private const string RejectRoute = "POST /refrigerant/imported-history/{id}/reject";

    /// <summary>The page limit of the list (a technical bound; Truncated says more rows exist).</summary>
    public const int ListMax = 1000;

    public async Task<ImportedHistoryPage> ListAsync(Guid? batchId, Guid? applianceId, string? state, CancellationToken ct = default)
    {
        if (batchId is { } b && !await db.Set<ImportBatch>().AsNoTracking().AnyAsync(x => x.Id == b, ct)) throw new NotFoundException("Import batch");
        if (applianceId is { } ap) await appliances.VisibleAsync(ap, ct);
        // review finding 6: the caller's refrigerant.view sites where the pack is on, applied BEFORE the page limit; Truncated when more rows exist
        var active = await access.ActiveSitesAsync(await access.SitesAsync(Actions.View, ct), ct);
        var q = db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => active.Contains(r.SiteId));
        if (batchId is { } bb) q = q.Where(r => r.BatchId == bb);
        if (applianceId is { } aa) q = q.Where(r => r.ApplianceAssetId == aa);
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(r => r.State == state);
        var rows = await q.OrderBy(r => r.OccurredOn).ThenBy(r => r.RowNo).ThenBy(r => r.Id).Take(ListMax + 1).ToListAsync(ct);
        var truncated = rows.Count > ListMax;
        return new ImportedHistoryPage(await ImportedHistoryViews.ViewsAsync(db, [.. rows.Take(ListMax)], ct), truncated);
    }

    public Task<ImportedHistoryRowView> AcceptAsync(Guid id, DecideImportedRow req, CancellationToken ct = default) => DecideAsync(id, req, true, ct);

    public Task<ImportedHistoryRowView> RejectAsync(Guid id, DecideImportedRow req, CancellationToken ct = default) => DecideAsync(id, req, false, ct);

    private async Task<ImportedHistoryRowView> DecideAsync(Guid id, DecideImportedRow req, bool accept, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync(accept ? AcceptRoute : RejectRoute, RefrigerantR7Codes.EntityType, id, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var row = await db.Set<ImportedHistoryRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(RefrigerantR7Codes.EntityName);
        await access.EnsureVisibleAsync(row.SiteId, RefrigerantR7Codes.EntityName, ct);
        await access.EnsureVerbAsync(Actions.AcceptHistory, row.SiteId, ct);
        var reason = req.Reason?.Trim();
        if (reason is { Length: 0 }) reason = null;
        if (accept)
        {
            if (reason is { Length: > 1000 }) throw new ValidationException("reason", "Keep the reason to 1000 characters.");
            // F1468 (RS, dual control): the importer of the batch never accepts its own rows
            if (row.ImportedBy == actor.ActorId)
                throw new CodedException(403, RefrigerantR7Codes.SecondPersonRequired, "You imported this history. A second person with refrigerant.accept_history accepts it.");
        }
        else if (reason is not { Length: >= 3 and <= 1000 })
        {
            throw new ValidationException("reason", "Say why the row is rejected in 3 to 1000 characters.");
        }

        await RefrigerantAdvisoryLocks.ApplianceAsync(db, orgId, row.ApplianceAssetId, ct);
        var state = accept ? R7.Accepted : R7.Rejected;
        var me = actor.ActorId;
        // one winner: the decision is written only while the row is pending (a racing decision waits on the row and then finds it decided)
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE app.imported_history_row SET state = {state}, decided_by = {me}, decision_reason = {reason}, updated_by = {me}, updated_at = now()
            WHERE id = {id} AND state = 'pending'
            """, ct);
        if (changed == 0) throw new CodedException(409, RefrigerantR7Codes.RowDecided, "This imported row was already decided.");

        Guid? requestId = null;
        if (accept)
        {
            if (await db.Set<Asset>().AsNoTracking().Where(x => x.Id == row.ApplianceAssetId).Select(x => x.Status).SingleAsync(ct) is AssetStatuses.Retired or AssetStatuses.Disposed)
                throw new CodedException(409, RefrigerantR7Codes.ApplianceRetired, "The appliance is retired; its imported history is not accepted.");
            var calc = await ImportedHistoryRecompute.CalculationAsync(db, access, row, ct)
                       ?? throw new CodedException(409, RefrigerantR7Codes.MethodNotChosen, "No leak-rate method is chosen for the site on that date, so the row cannot be counted yet.");
            var series = LeakRateObserver.SeriesKey(row.ApplianceAssetId);
            var q = new CalcRecomputeRequest
            {
                Id = Ids.New(), TriggerRunId = null, SourceKind = R7.RecomputeSourceKind, SourceId = row.Id, CalculationName = calc, SeriesKey = series, State = CalcRecomputeStates.Pending,
            };
            db.Add(q);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeRequested, CalculationEntityTypes.RecomputeRequest, q.Id, null,
                new { source_kind = q.SourceKind, source_id = row.Id, series_key = series, calculation = calc, occurred_on = row.OccurredOn }, null, SiteId: row.SiteId), ct);
            requestId = q.Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE app.imported_history_row SET recompute_request_id = {requestId} WHERE id = {id}", ct);
        }

        await audit.WriteAsync(new AuditEntry(accept ? RefrigerantR7Events.ImportAccepted : RefrigerantR7Events.ImportRejected, RefrigerantR7Codes.EntityType, row.Id,
            new { state = R7.Pending },
            new
            {
                state, row_id = row.Id, batch_id = row.BatchId, row_no = row.RowNo, appliance_id = row.ApplianceAssetId, occurred_on = row.OccurredOn,
                quantity_lb = RefrigerantText.Lb(row.QuantityLb), imported_by = row.ImportedBy, decided_by = me, recompute_request_id = requestId,
            }, reason, SiteId: row.SiteId), ct);
        var fresh = await db.Set<ImportedHistoryRow>().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        return (await ImportedHistoryViews.ViewsAsync(db, [fresh], ct))[0];
    }
}

/// <summary>
/// Run 14 R7 (REF-69; F1472, M256): the recompute source imported_history_row. Read by the recompute job (system job): the run of an accepted row
/// (the method and set the site's setting names on the line's date, the appliance values as of that date, input imported true, site-local noon of
/// the line, R7-Q3); once stored, the row records its run, an imported addition that exceeds raises the R3 candidate only, and a run that
/// restates later results opens one role review task for a person (RR11: never an exceedance, a clock or a work order).
/// </summary>
public sealed class ImportedHistoryRecompute(AppDbContext db, RefrigerantAccess access, ApplianceReads appliances, ExceedanceCandidates candidates, IClock clock,
    Wrenchwell.Modules.Work.Contracts.IReviewTaskEngine reviews) : ICalcRecomputeSource
{
    private const string Candidate = "imported_history";

    /// <summary>F1472 follow-up: the review task kind of an accepted import that restates results (pack content; completed through the review routes, no clock, never in the exceedance confirm list).</summary>
    public const string ReviewTemplate = "ref.imported_history_review";

    public string SourceKind => R7.RecomputeSourceKind;

    /// <summary>The official calculation of the row's site and date (null when no method is chosen).</summary>
    public static async Task<string?> CalculationAsync(AppDbContext db, RefrigerantAccess access, ImportedHistoryRow row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(row);
        var method = (await PackSettingReads.ResolveAsync(db, access.Pack.PackCode, row.SiteId, LeakRateObserver.MethodSetting, row.OccurredOn, ct)).Text;
        return method switch
        {
            LeakRateObserver.MethodAnnualizing => LeakRateObserver.CalcAnnualized,
            LeakRateObserver.MethodRolling => LeakRateObserver.CalcRolling,
            _ => null,
        };
    }

    public async Task<CalcRecomputeSourceRun?> RunOfAsync(Guid sourceId, CancellationToken ct = default)
    {
        var row = await db.Set<ImportedHistoryRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == sourceId, ct);
        if (row is null || row.State != R7.Accepted || row.CalcRunId is not null) return null; // nothing to store (a stored run is StoredRunIdAsync's)
        // review finding 2: an accepted row whose method no longer resolves fails visibly (the request keeps its attempt and error), never a silent Done
        var calc = await CalculationAsync(db, access, row, ct)
                   ?? throw new CodedException(409, RefrigerantR7Codes.MethodNotChosen, "No leak-rate method is chosen for the site on the date of the imported line; the accepted row is not counted yet.");
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var occurred = row.OccurredAt ?? SiteDateMath.ResolveLocalTime(row.OccurredOn, new TimeOnly(12, 0), zone);
        if (occurred > clock.UtcNow) occurred = clock.UtcNow; // a line dated today, recomputed before site-local noon
        var values = await appliances.ValuesAsync(row.ApplianceAssetId, row.OccurredOn, ct);
        var ruleSet = ApplianceReads.RuleSetOf(values);
        var category = ApplianceReads.Text(values, ApplianceReads.AttrCategory);
        var charge = ApplianceReads.Decimal(values, ApplianceReads.AttrFullCharge);
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["added_pounds"] = RefrigerantText.Lb(row.QuantityLb),
            ["addition_date"] = row.OccurredOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["full_charge_pounds"] = charge is { } c ? RefrigerantText.Lb(c) : "unknown",
            ["rule_set"] = ruleSet != "unknown" ? ruleSet : ApplianceReads.RuleSetUndetermined,
            ["category"] = category is { Length: > 0 } ? category : "unknown",
            ["reason_code"] = row.ReasonCode,
            ["voided"] = "false",
            ["transaction_id"] = row.Id.ToString("D"),
            ["imported"] = "true",
        };
        var set = ApplianceReads.SetCode(ruleSet);
        var suffix = calc == LeakRateObserver.CalcRolling ? "rolling" : LeakRateObserver.MethodAnnualizing;
        var code = set is not null && category is { Length: > 0 } cat && cat != "unknown" ? $"{LeakRateObserver.SetPrefix}{set}.{cat}.{suffix}" : $"{LeakRateObserver.SetPrefix}undetermined.{suffix}";
        return new CalcRecomputeSourceRun(calc, 1, inputs, occurred, row.SiteId, "asset", row.ApplianceAssetId, LeakRateObserver.SeriesKey(row.ApplianceAssetId), code);
    }

    /// <summary>Review finding 2: the run already stored for an accepted row (a retry of its request), or null.</summary>
    public async Task<Guid?> StoredRunIdAsync(Guid sourceId, CancellationToken ct = default) =>
        await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.Id == sourceId && r.State == R7.Accepted).Select(r => r.CalcRunId).SingleOrDefaultAsync(ct);

    /// <summary>The site of the staged row under RLS (another organization's row is not visible: null).</summary>
    public async Task<Guid?> SiteOfAsync(Guid sourceId, CancellationToken ct = default) =>
        await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.Id == sourceId).Select(r => (Guid?)r.SiteId).SingleOrDefaultAsync(ct);

    public async Task StoredAsync(Guid sourceId, Guid runId, IReadOnlyDictionary<string, string> results, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE app.imported_history_row SET calc_run_id = {runId} WHERE id = {sourceId} AND calc_run_id IS NULL", ct);
        var row = await db.Set<ImportedHistoryRow>().AsNoTracking().SingleAsync(r => r.Id == sourceId, ct);
        var run = await db.Set<CalcRun>().AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        var exceeds = results.GetValueOrDefault("state") == LeakRateStates.Exceeds;
        // RR11: an imported addition that exceeds is a candidate for a person to confirm, never an exceedance
        if (exceeds) await candidates.RaiseAsync(row.ApplianceAssetId, row.SiteId, runId, runId, row.OccurredOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Candidate, ct);
        // RR11 (spec R7 13 risk 1): a run that restates later results (or exceeds itself) opens one role review task for a person (no due clock)
        var at = run.OccurredAt;
        var restates = await db.Set<CalcRun>().AsNoTracking().AnyAsync(r => r.SeriesKey == run.SeriesKey && r.CalculationName == run.CalculationName && r.Id != runId && r.OccurredAt > at, ct);
        if ((restates || exceeds) && await reviews.RoleTemplateUsableAsync(ReviewTemplate, "calc_run", ct))
            await reviews.CreateRoleTaskAsync(ReviewTemplate, "calc_run", runId, row.SiteId, RefrigerantR7Events.ImportAccepted, row.ApplianceAssetId, ct);
    }
}

internal static class ImportedHistoryViews
{
    public static async Task<List<ImportedHistoryRowView>> ViewsAsync(AppDbContext db, List<ImportedHistoryRow> rows, CancellationToken ct)
    {
        var batches = rows.Select(r => r.BatchId).Distinct().ToList();
        var numbers = await db.Set<ImportBatch>().AsNoTracking().Where(b => batches.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.BatchNumber, ct);
        var assets = rows.Select(r => r.ApplianceAssetId).Distinct().ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => assets.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        return [.. rows.Select(r => new ImportedHistoryRowView(r.Id, r.BatchId, numbers.GetValueOrDefault(r.BatchId), r.RowNo, r.SiteId, r.ApplianceAssetId, tags.GetValueOrDefault(r.ApplianceAssetId),
            r.OccurredOn, RefrigerantText.Lb(r.QuantityLb), r.RefrigerantType, r.ReasonCode, r.CylinderRef, r.SourceNote, r.ImportedBy, r.ImportedAt, r.State,
            RefrigerantR7Codes.Label(r.State), r.DecidedBy, r.DecidedAt, r.DecisionReason, r.CalcRunId, r.RecomputeRequestId))];
    }
}
