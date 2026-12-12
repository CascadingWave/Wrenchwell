using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Client operation ids (PLT-22 AC8, offline-ready design P8/DR1: idempotent writes). A write (POST, PUT, PATCH, DELETE)
/// that carries the header X-Client-Operation-Id is recorded in app.idempotency_key inside the request's own transaction,
/// keyed by organization, principal and id. The first arrival does the work and its answer is stored with the key; a
/// second arrival of the same id (a retry after a lost answer, or the same operation sent twice at once, which waits on the
/// unique key until the first commits) gets the stored answer back with the header Idempotent-Replayed and writes nothing,
/// so one record and one audit row exist. The same id with a different request is refused (422). A refused or failed
/// first attempt keeps nothing, so the client can retry it. The id is written on every audit row of the operation.
/// Runs inside the tenant scope (after <see cref="TenantScopeMiddleware"/>); requests without a signed-in principal pass.
/// A route marked <see cref="ReturnsSecretAttribute"/> keeps only its status, never its body (the body holds a secret shown
/// once), and a replay of it is refused with 409 instead of answering the secret again (R6f finding 7, D84); the first
/// call's record still stops the operation from running twice.
/// </summary>
public sealed class ClientOperationMiddleware(RequestDelegate next)
{
    public const string Header = "X-Client-Operation-Id";
    public const string ReplayedHeader = "Idempotent-Replayed";

    /// <summary>Run 9 Gate 4 V12: the problem code of an operation id sent to a route marked RefusesOperationId.</summary>
    public const string OperationIdNotAccepted = "operation_id_not_accepted";
    private const int MaxKeyLength = 200;
    private const int MaxStoredBody = 256 * 1024;

    public async Task InvokeAsync(HttpContext ctx, AppDbContext db, ActorContext actor, RuleLookup rules, IClock clock)
    {
        var req = ctx.Request;
        var write = HttpMethods.IsPost(req.Method) || HttpMethods.IsPut(req.Method) || HttpMethods.IsPatch(req.Method) || HttpMethods.IsDelete(req.Method);
        if (!write || !db.InTenantScope || actor.OrgId is not { } org || !req.Headers.TryGetValue(Header, out var raw) || string.IsNullOrWhiteSpace(raw.ToString()))
        {
            await next(ctx);
            return;
        }

        // Run 9 Gate 4 V12: a route whose body carries key material refuses the header, so no hash of the key or passphrase is ever stored
        if (ctx.GetEndpoint()?.Metadata.GetMetadata<RefusesOperationIdAttribute>() is not null)
        {
            throw new CodedException(400, OperationIdNotAccepted, "This request carries a key or a passphrase, so it does not take a client operation id. Send it without X-Client-Operation-Id.");
        }

        var secret = ctx.GetEndpoint()?.Metadata.GetMetadata<ReturnsSecretAttribute>() is not null;
        var key = raw.ToString().Trim();
        if (key.Length > MaxKeyLength || key.Any(char.IsControl))
        {
            throw new ValidationException("operationId", $"The client operation id must be 1 to {MaxKeyLength} printable characters.");
        }

        // Gate 4 G4-B1 (CSE-B1): the automation prefix is the engine's own provenance marker (the run id of a rule action); a client may never send it
        if (key.StartsWith(Wrenchwell.Data.Entities.Run4AutomationValues.AuditOperationKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new CodedException(400, "operation_id_reserved", "This client operation id uses a reserved prefix. Send a different id.");
        }

        req.EnableBuffering();
        var route = ProblemMiddleware.RouteOf(ctx);
        var hash = req.HasFormContentType ? await FormHashAsync(req, ctx.RequestAborted) : await BodyHashAsync(req, ctx.RequestAborted);
        var hours = await rules.IntAsync(RequestLimits.RuleSet, "idempotency.key_retention_hours", ctx.RequestAborted);
        var now = clock.UtcNow;
        var rowId = Ids.New();

        // the unique key (org, principal, id) serializes two arrivals of the same operation: the second waits for the first
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.idempotency_key (org_id, id, principal_id, idempotency_key, request_method, request_path, request_hash, expires_at, created_by, updated_by)
            VALUES ({org}, {rowId}, {actor.ActorId}, {key}, {req.Method}, {Truncate(route, 300)}, {hash}, {now.AddHours(hours)}, {actor.ActorId}, {actor.ActorId})
            ON CONFLICT (org_id, principal_id, idempotency_key) DO NOTHING
            """, ctx.RequestAborted);
        if (inserted == 0)
        {
            await ReplayAsync(ctx, db, actor.ActorId, key, hash, secret);
            return;
        }

        actor.ClientOperationKey = key;
        var original = ctx.Response.Body;
        var captured = new MemoryStream();
        ctx.Response.Body = captured;
        try
        {
            await next(ctx);
            var status = ctx.Response.StatusCode;
            if (status >= 400)
            {
                // a refused attempt keeps nothing: the client may correct and send the same operation again
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM app.idempotency_key WHERE id = {rowId}", ctx.RequestAborted);
            }
            else
            {
                var json = !secret && IsJson(ctx.Response.ContentType) && captured.Length is > 0 and <= MaxStoredBody ? Encoding.UTF8.GetString(captured.ToArray()) : null;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE app.idempotency_key SET response_status = {(short)status}, response_body = {json}::jsonb, completed_at = {clock.UtcNow},
                      updated_at = {clock.UtcNow}, row_version = row_version + 1
                    WHERE id = {rowId}
                    """, ctx.RequestAborted);
            }
        }
        finally
        {
            ctx.Response.Body = original;
        }

        captured.Position = 0;
        await captured.CopyToAsync(original, ctx.RequestAborted);
    }

    private static async Task ReplayAsync(HttpContext ctx, AppDbContext db, Guid principal, string key, byte[] hash, bool secret)
    {
        var row = await db.Database.SqlQuery<Stored>($"""
            SELECT request_hash AS "Hash", response_status AS "Status", response_body::text AS "Body", completed_at AS "CompletedAt"
            FROM app.idempotency_key WHERE principal_id = {principal} AND idempotency_key = {key}
            """).SingleAsync(ctx.RequestAborted);
        if (!CryptographicOperations.FixedTimeEquals(row.Hash, hash))
        {
            throw new ValidationException("operationId", "This client operation id was already used for a different request. Send a new id for a new operation.");
        }

        if (row.CompletedAt is null || row.Status is null)
        {
            throw new ConflictException("This operation is still being processed. Try again shortly.");
        }

        if (secret)
        {
            throw new ConflictException("This operation was already done. Its answer held a secret shown only once, so it cannot be replayed; check the result and start a new operation if needed.");
        }

        // Run 9 R2 (PEN-13-AC9): a create route marked ReplayCreatedAsOk answers its replay 200 (the record exists), never a second 201
        var asOk = row.Status.Value == StatusCodes.Status201Created && ctx.GetEndpoint()?.Metadata.GetMetadata<ReplayCreatedAsOkAttribute>() is not null;
        ctx.Response.StatusCode = asOk ? StatusCodes.Status200OK : row.Status.Value;
        ctx.Response.Headers[ReplayedHeader] = "true";
        if (row.Body is { } b)
        {
            ctx.Response.ContentType = "application/json; charset=utf-8";
            // Run 14 R3 (REF-23-AC3, H13): jsonb::text adds a space after every colon and comma; the replay answers the compact form the first answer had
            string text;
            try
            {
                text = System.Text.Json.Nodes.JsonNode.Parse(b)?.ToJsonString() ?? b;
            }
            catch (System.Text.Json.JsonException)
            {
                text = b;
            }

            await ctx.Response.WriteAsync(text, ctx.RequestAborted);
        }
    }

    private static async Task<byte[]> BodyHashAsync(HttpRequest req, CancellationToken ct)
    {
        var body = new MemoryStream();
        await req.Body.CopyToAsync(body, ct);
        req.Body.Position = 0;
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{req.Method}\n{req.Path.Value}\n").Concat(body.ToArray()).ToArray());
    }

    /// <summary>
    /// Run 3 R5a (WOM-23-AC5, F71): a form upload is hashed by its content (fields, file names, types and bytes), not its raw
    /// body, because a client builds a new multipart boundary for every send, so a retried upload with the same client file id
    /// is recognised as the same operation. The form is read once and stays cached for the endpoint.
    /// </summary>
    private static async Task<byte[]> FormHashAsync(HttpRequest req, CancellationToken ct)
    {
        var form = await req.ReadFormAsync(ct);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes($"{req.Method}\n{req.Path.Value}\nform\n"));
        foreach (var field in form.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes($"field\n{field.Key}\n{string.Join("\u001f", field.Value.ToArray())}\n"));
        }

        foreach (var file in form.Files.OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.FileName, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes($"file\n{file.Name}\n{file.FileName}\n{file.ContentType}\n{file.Length}\n"));
            await using var content = file.OpenReadStream();
            sha.AppendData(await SHA256.HashDataAsync(content, ct));
        }

        if (req.Body.CanSeek) req.Body.Position = 0;
        return sha.GetHashAndReset();
    }

    private static bool IsJson(string? contentType) => contentType is not null && contentType.Contains("json", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    internal sealed class Stored
    {
        public byte[] Hash { get; set; } = [];
        public short? Status { get; set; }
        public string? Body { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
    }
}
