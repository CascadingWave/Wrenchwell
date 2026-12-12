using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The bulk evaluator fn-wom-bulk (Run 3 R7a: WOM-37 AC2, AC3, AC4; Functional Spec Work Orders v1 sections 7.9 and 10.2; F123). The
/// request is checked first (operation in the spec list, at least one id, at most rule workorders.bulk_max_selection: never a
/// literal). Then every order is evaluated on its own through the single action's own code path (assign, PATCH priority, the
/// transition) with that action's guards, permissions and audit, under its own savepoint: an order that is refused leaves no partial
/// state and does not stop the others. Every event a run writes carries the run's bulk_operation_id. An order of another
/// organization, outside the caller's view sites, or unknown is refused "not found" with one and the same reason (no hint). A body
/// clientId makes the run idempotent: the same clientId answers the stored result and applies nothing twice.
/// </summary>
public sealed class WorkOrderBulk(AppDbContext db, WorkOrderService orders, WorkOrderClocks clocks, RuleLookup rules, IActorContext actor, IClock clock,
    ILogger<WorkOrderBulk> log)
{
    private const string Savepoint = "ww_bulk_order";
    private const int DueReasonMax = 1000;
    private const string ReplayPrefix = "bulk:";
    private const string ReplayRuleSet = "platform.request_limits";
    private const string ReplayRetentionKey = "idempotency.key_retention_hours";
    private const int ClientIdMax = 150;
    private const string NotFoundReason = "Work order not found or no access.";
    private const string ClosedReason = "Closed work orders cannot be changed";
    private const string CancelledReason = "Cancelled work orders cannot be changed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<BulkResponse> RunAsync(BulkRequest req, CancellationToken ct = default)
    {
        var operation = req.Operation;
        var ids = (req.Ids ?? []).Where(i => i != Guid.Empty).Distinct().ToList();
        var max = await rules.IntAsync(RuleSets.WorkOrderList, RuleSets.WorkOrderBulkMaxSelection, ct);
        switch (BulkRules.Check(operation, ids.Count, max))
        {
            case BulkRules.NotAllowedCode:
                throw new CodedException(422, BulkRules.NotAllowedCode, BulkRules.NotAllowedReason(operation));
            case BulkRules.TooManyCode:
                throw new CodedException(422, BulkRules.TooManyCode, $"Select at most {max} work orders for one bulk action.");
            case { } other:
                throw new CodedException(422, other, "Select at least one work order.");
        }

        var p = req.Params ?? new JsonObject();
        if (operation == BulkRules.Reprioritize && ReadGuid(p, "priorityId") is null) throw new ValidationException("priorityId", "Choose the new priority.");
        if (operation == BulkRules.ChangeDueDate)
        {
            // Run 4 R1b CO-5 AC3: a missing or impossible date, or no reason, is refused before any order changes
            var errors = new Dictionary<string, string[]>();
            if (!DateOnly.TryParseExact(ReadText(p, "dueDate"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            {
                errors["dueDate"] = ["Enter a real date (yyyy-MM-dd)."];
            }

            var why = ReadText(p, "reason");
            if (string.IsNullOrWhiteSpace(why)) errors["reason"] = ["Say why the due dates change."];
            else if (why.Trim().Length > DueReasonMax) errors["reason"] = [$"Keep the reason to {DueReasonMax} characters."];
            if (errors.Count > 0) throw new ValidationException(errors);
        }

        var clientId = req.ClientId?.Trim();
        if (clientId is { Length: > ClientIdMax } || (clientId is not null && clientId.Any(char.IsControl)))
        {
            throw new ValidationException("clientId", $"The client id must be 1 to {ClientIdMax} printable characters.");
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(operation + "|" + string.Join(",", ids) + "|" + p.ToJsonString()));
        Guid? replayRow = null;
        if (!string.IsNullOrEmpty(clientId))
        {
            var (row, stored) = await ClaimAsync(clientId, hash, ct);
            if (stored is not null) return stored;
            replayRow = row;
        }

        var bulkId = Ids.New();
        var results = new List<BulkResult>();
        var tx = db.Database.CurrentTransaction;
        orders.BulkOperationId = bulkId;
        clocks.BulkOperationId = bulkId;
        try
        {
            foreach (var id in ids)
            {
                if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
                try
                {
                    var number = await ApplyAsync(operation!, id, p, ct);
                    if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
                    results.Add(new BulkResult(id, BulkOutcomes.Applied, null, null, number));
                }
                catch (Exception ex) when (ex is DomainException or DbUpdateException)
                {
                    if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                    db.ChangeTracker.Clear(); // the refused order's entities are not saved later by another order's SaveChanges
                    results.Add(Refusal(id, ex));
                }
            }
        }
        finally
        {
            orders.BulkOperationId = null;
            clocks.BulkOperationId = null;
        }

        var response = new BulkResponse(bulkId, operation!, results);
        if (replayRow is { } r) await StoreAsync(r, response, ct);
        log.LogInformation("Bulk {Operation} {BulkOperationId}: {Applied} applied, {Refused} refused", operation, bulkId,
            results.Count(x => x.Outcome == BulkOutcomes.Applied), results.Count(x => x.Outcome == BulkOutcomes.Refused));
        return response;
    }

    /// <summary>One order through the single action's code path; returns the order number. A refusal is an exception.</summary>
    private async Task<string> ApplyAsync(string operation, Guid id, JsonObject p, CancellationToken ct)
    {
        var current = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == id).Select(w => new { w.RowVersion, w.Number, w.Status, w.SiteId }).SingleOrDefaultAsync(ct)
                      ?? throw new NotFoundException("Work order");
        // visibility first (another site answers "not found", never its status); then a Closed or Cancelled order is refused in the
        // mockup's words whatever the operation (scr-wom-bulk)
        if (!await orders.Access.HasForSiteAsync(Areas.WorkOrders, Actions.View, current.SiteId, ct)) throw new NotFoundException("Work order");
        if (current.Status == WorkOrderStatuses.Closed) throw new CodedException(409, WorkOrderCodes.Sealed, ClosedReason);
        if (current.Status == WorkOrderStatuses.Cancelled) throw new CodedException(409, WorkOrderCodes.Sealed, CancelledReason);
        switch (operation)
        {
            case BulkRules.Assign:
                var result = await orders.AssignAsync(id, new AssignRequest(ReadGuids(p, "userIds"), ReadGuid(p, "teamId"), ReadBool(p, "acknowledgeWarnings"), ReadText(p, "reason")), ct);
                if (result.Assignments.Count == 0)
                {
                    var why = result.Refused.Select(x => x.Message).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? "No one could be assigned to this order.";
                    throw new CodedException(409, "assign_refused", why);
                }

                break;
            case BulkRules.ChangeDueDate:
                // each order through the single PATCH path (its guards, site scope and field_changed audit with old and new date and the reason)
                await orders.PatchAsync(id, new JsonObject { ["dueDate"] = ReadText(p, "dueDate"), ["changeReason"] = ReadText(p, "reason")!.Trim(), ["rowVersion"] = current.RowVersion }, ct);
                break;
            case BulkRules.Reprioritize:
                var priority = ReadGuid(p, "priorityId") ?? throw new ValidationException("priorityId", "Choose the new priority.");
                await orders.PatchAsync(id, new JsonObject { ["priorityId"] = priority, ["rowVersion"] = current.RowVersion }, ct);
                break;
            default:
                // spec 7.9: the status changes submit, plan, hold, release and cancel, each through the transition's own guards
                await orders.TransitionAsync(id, new TransitionRequest(operation, current.RowVersion, ReadGuid(p, "reasonId"), ReadText(p, "reasonText"), null, null, null), ct);
                break;
        }

        return current.Number;
    }

    private static BulkResult Refusal(Guid id, Exception ex) => ex switch
    {
        NotFoundException => new BulkResult(id, BulkOutcomes.Refused, BulkRules.NotFoundCode, NotFoundReason),
        CodedException { Status: 404 } => new BulkResult(id, BulkOutcomes.Refused, BulkRules.NotFoundCode, NotFoundReason),
        ValidationException v => new BulkResult(id, BulkOutcomes.Refused, "validation", string.Join(" ", v.Errors.SelectMany(e => e.Value).Distinct())),
        ForbiddenException f => new BulkResult(id, BulkOutcomes.Refused, f.Code ?? "forbidden", f.Message),
        ConcurrencyException => new BulkResult(id, BulkOutcomes.Refused, "stale", "The order was changed by someone else at the same moment. Try it again."),
        DomainException d => new BulkResult(id, BulkOutcomes.Refused, d.Code ?? "refused", d.Message),
        _ => new BulkResult(id, BulkOutcomes.Refused, "conflict", "This order could not be changed (it conflicts with another change). Try it again."),
    };

    // ------------------------------------------------------------------------------------------------ replay (clientId)

    /// <summary>
    /// Claims the run's client id in app.idempotency_key (namespace "bulk:", per person, the same store and retention as the
    /// X-Client-Operation-Id middleware). A second arrival of the same id waits on the unique key, then answers the stored result;
    /// the same id with a different request is a field error. Returns the claimed row, or the stored response.
    /// </summary>
    private async Task<(Guid Row, BulkResponse? Stored)> ClaimAsync(string clientId, byte[] hash, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = ReplayPrefix + clientId;
        var me = actor.ActorId;
        var hours = await rules.IntAsync(ReplayRuleSet, ReplayRetentionKey, ct);
        var now = clock.UtcNow;
        var rowId = Ids.New();
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.idempotency_key (org_id, id, principal_id, idempotency_key, request_method, request_path, request_hash, expires_at, created_by, updated_by)
            VALUES ({org}, {rowId}, {me}, {key}, {"POST"}, {"/api/v1/work-orders/bulk"}, {hash}, {now.AddHours(hours)}, {me}, {me})
            ON CONFLICT (org_id, principal_id, idempotency_key) DO NOTHING
            """, ct);
        if (inserted > 0) return (rowId, null);
        var stored = await db.Database.SqlQuery<StoredRun>($"""
            SELECT request_hash AS "Hash", response_body::text AS "Body" FROM app.idempotency_key WHERE principal_id = {me} AND idempotency_key = {key}
            """).SingleAsync(ct);
        if (!CryptographicOperations.FixedTimeEquals(stored.Hash, hash))
        {
            throw new ValidationException("clientId", "This client id was already used for a different bulk action. Send a new id for a new action.");
        }

        if (stored.Body is null) throw new ConflictException("This bulk action is still being processed. Try again shortly.");
        return (Guid.Empty, JsonSerializer.Deserialize<BulkResponse>(stored.Body, Json));
    }

    private async Task StoreAsync(Guid row, BulkResponse response, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(response, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE app.idempotency_key SET response_status = {(short)200}, response_body = {body}::jsonb, completed_at = {clock.UtcNow}, updated_at = {clock.UtcNow},
              row_version = row_version + 1
            WHERE id = {row}
            """, ct);
    }

    private sealed class StoredRun
    {
        public byte[] Hash { get; set; } = [];
        public string? Body { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ params

    private static Guid? ReadGuid(JsonObject p, string key) => p[key] is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g
        : p[key] is null ? null : throw new ValidationException(key, $"The value of {key} could not be read.");

    private static IReadOnlyList<Guid>? ReadGuids(JsonObject p, string key)
    {
        if (p[key] is null) return null;
        if (p[key] is not JsonArray a) throw new ValidationException(key, $"The value of {key} could not be read.");
        return [.. a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g
            : throw new ValidationException(key, $"The value of {key} could not be read."))];
    }

    private static bool? ReadBool(JsonObject p, string key) => p[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static string? ReadText(JsonObject p, string key) => p[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
