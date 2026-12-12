using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>
/// The export plan of every CSV export (Run 6 R3a, CO-R6-6, PLT-31, RPT-23; K313, K314; r3_contract.md section 1). In order:
/// (0) a site filter outside the caller's view answers 404 before anything is counted (K314); (1) a count-only query; (2) the cap from
/// rule data, checked BEFORE the first byte (422 export_too_large with rowCount and maxRows; nothing written, no event); (3) the module's
/// own export audit event written in the request transaction with the row count from the count query (never rows), then COMMITTED
/// (<see cref="StreamAsync"/>: commit-then-read seam, so the event exists even when the client walks away mid-stream) and the tenant scope
/// re-opened for the read; (4) the rows pulled lazily with AsAsyncEnumerable in the query's deterministic order while the response
/// streams through <see cref="CsvStreamWriter"/>.
/// </summary>
public static class ExportPlan
{
    /// <summary>K313: the cap rule set of the work-order, request, negative-override, scheduling and automation exports.</summary>
    public const string ExportsRuleSet = "exports";

    public const string MaxRows = "max_rows";
    public const string TooLarge = "export_too_large";

    /// <summary>
    /// Run 7 CO-R7-2 (CSE-R6-23): the statement timeout of a streamed export is the report engine's rule, reporting.query timeout_seconds
    /// (the same names as ReportRunner.QuerySet and TimeoutSeconds; Wrenchwell.Data cannot reference the Reporting module).
    /// </summary>
    public const string QueryRuleSet = "reporting.query";

    public const string TimeoutSeconds = "timeout_seconds";

    /// <summary>The client-side command timeout is the statement timeout plus this grace, so the server's cancellation (57014) wins.</summary>
    private const int TimeoutGraceSeconds = 5;

    /// <summary>
    /// (2) The cap: above <c>max_rows</c> of <paramref name="ruleSet"/> the export answers 422 export_too_large. Returns the read limit of
    /// the export: the COUNTED total (at most the cap). Code review round 2 (3): the callers LIMIT their one read statement by it, so rows
    /// that arrive between the count and the read never make the file longer than the row count its audit event states.
    /// </summary>
    public static async Task<int> EnsureCapAsync(RuleLookup rules, string ruleSet, int rowCount, CancellationToken ct)
    {
        var max = await MaxRowsAsync(rules, ruleSet, ct);
        if (rowCount > max)
            throw SizeRefusal.ExportRows(rowCount, max); // Run 7 ONB-R7-7 (RB-17): the one size-refusal shape (adds errors.file)
        return Math.Max(0, rowCount);
    }

    /// <summary>The cap (<c>max_rows</c> of <paramref name="ruleSet"/>) that also bounds the one read statement of an export (Run 7 CO-R7-2: the LIMIT).</summary>
    public static Task<int> MaxRowsAsync(RuleLookup rules, string ruleSet, CancellationToken ct) => rules.IntAsync(ruleSet, MaxRows, ct);

    /// <summary>
    /// (0) K314: a site filter must be one of the caller's sites (<paramref name="sites"/>; null = every site of the organization) and a site
    /// of the organization (another organization's id is invisible under RLS): otherwise 404, before the count query.
    /// </summary>
    public static async Task EnsureSiteInViewAsync(AppDbContext db, Guid? siteId, IReadOnlyCollection<Guid>? sites, CancellationToken ct)
    {
        if (siteId is not { } id) return;
        if (sites is not null && !sites.Contains(id)) throw new NotFoundException("Site");
        if (!await db.Set<LocationNode>().AsNoTracking().AnyAsync(n => n.Id == id && n.IsRoot, ct)) throw new NotFoundException("Site"); // CSE-R6-51: a site root only
    }

    /// <summary>
    /// (0) K314 as amended: an unknown or another organization's site id (invisible under RLS) answers 404 on every export, before the count
    /// query. A same-organization site outside the caller's view keeps the export's own rule (see <see cref="EnsureSiteInViewAsync"/>).
    /// </summary>
    public static async Task EnsureSiteExistsAsync(AppDbContext db, Guid? siteId, CancellationToken ct)
    {
        // Run 7 CO-R7-13 (CSE-R6-51): a building, floor or room id is not a site: the same 404 as an unknown id
        if (siteId is { } id && !await db.Set<LocationNode>().AsNoTracking().AnyAsync(n => n.Id == id && n.IsRoot, ct)) throw new NotFoundException("Site");
    }
    /// <summary>
    /// (3) Commits the request transaction holding the export audit event, re-opens the tenant scope for the streamed read, and returns the
    /// planned file. Outside a tenant scope (a direct service call) nothing is committed. Run 7 CO-R7-2 (CSE-R6-23): with
    /// <paramref name="rules"/> the re-opened transaction gets the statement timeout of rule reporting.query timeout_seconds, set
    /// transaction-local (set_config(..., true)) so it ends with the scope; a statement cancelled by it fails the stream (never a
    /// complete-looking short file). Without <paramref name="rules"/> the behaviour is unchanged. Run 7 CO-R7-11 (CSE-R6-44): with
    /// <paramref name="commit"/> false nothing is committed and the scope is not re-opened, so the event stays in the caller's unit of work
    /// (a scheduled delivery: the event, the stored file and the delivery rows commit or roll back together); the timeout still applies.
    /// </summary>
    public static async Task<CsvStream> StreamAsync(AppDbContext db, string fileName, IReadOnlyList<string> header, IAsyncEnumerable<IReadOnlyList<object?>> rows,
        CancellationToken ct, string? notice = null, RuleLookup? rules = null, bool commit = true)
    {
        if (db.ScopeOrgId is { } org)
        {
            // rule data read in the request transaction, before it commits
            var seconds = rules is null ? (int?)null : await rules.IntAsync(QueryRuleSet, TimeoutSeconds, ct);
            // fix round 3 FR-R7-2 (CSE-FR3-1..3): with a snapshot holder (BeginSnapshotAsync) the export event, written in a short default
            // transaction, is committed here as before (before the first byte; the audit chain lock is released at once), and the read opens
            // a REPEATABLE READ scope that ADOPTS the snapshot of the count: the count and the read see the same rows
            var snapshot = Holders.TryGetValue(db, out var holder) ? holder : null;
            if (commit)
            {
                // review item 2: the holder must still hold the snapshot BEFORE the event commits (the server ends an idle holder after
                // SnapshotHolderIdleTimeout); when it is gone the export answers 503 export_snapshot_expired and the event rolls back with
                // the request (the probe also resets the holder's idle clock, so the adoption right after it finds the snapshot)
                if (snapshot is not null && !await snapshot.AliveAsync(ct))
                {
                    await ReleaseSnapshotAsync(db);
                    throw SnapshotExpired();
                }

                await db.CommitTenantScopeAsync(ct);
                if (snapshot is null)
                {
                    await db.BeginTenantScopeAsync(org, ct);
                }
                else
                {
                    try
                    {
                        await db.BeginTenantScopeAsync(org, System.Data.IsolationLevel.RepeatableRead, ct, snapshot.Id);
                    }
                    catch (PostgresException)
                    {
                        // the snapshot vanished between the probe and the adoption (milliseconds; the event is already committed, as for a
                        // client that walks away): no rows are sent, the failure is answered 503, a default scope is reopened for the caller
                        await db.RollbackTenantScopeAsync(CancellationToken.None);
                        await db.BeginTenantScopeAsync(org, CancellationToken.None);
                        throw SnapshotExpired();
                    }
                    finally
                    {
                        await ReleaseSnapshotAsync(db); // the read transaction holds the snapshot from here on
                    }

                    rows = SnapshotRows(db, org, rows, ct);
                }
            }

            if (seconds is { } s)
            {
                // code review round 1 (8): with commit false the export shares the caller's unit of work, so the timeouts are put back once
                // the rows are read (the later statements of a scheduled delivery or a queued job are not bound by the report timeout)
                var previous = commit ? null : await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync(ct);
                var previousCommand = db.Database.GetCommandTimeout();
                await db.Database.ExecuteSqlRawAsync("SELECT set_config('statement_timeout', @p0, true)",
                    [new NpgsqlParameter("p0", NpgsqlDbType.Text) { Value = (s * 1000).ToString(CultureInfo.InvariantCulture) }], ct);
                db.Database.SetCommandTimeout(s + TimeoutGraceSeconds);
                if (previous is not null) rows = RestoreAfter(db, rows, previous, previousCommand, ct);
            }
        }

        return new CsvStream(fileName, header, rows, notice);
    }

    /// <summary>The code of a 503 answered when the export's snapshot ended before its read adopted it (review item 2).</summary>
    public const string SnapshotExpiredCode = "export_snapshot_expired";

    private static CodedException SnapshotExpired() =>
        new(503, SnapshotExpiredCode, "The export took too long to prepare and was not sent. Try again, or narrow the filter.");

    /// <summary>
    /// How long the server keeps an idle snapshot holder (idle_in_transaction_session_timeout, review item 2: ten minutes, longer than any
    /// count or event write of an export). Tests may shorten it and must put it back.
    /// </summary>
    public static TimeSpan SnapshotHolderIdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The application name of a holder connection (pg_stat_activity).</summary>
    public const string SnapshotHolderApplicationName = "wrenchwell-export-snapshot";

    /// <summary>A snapshot exported by a second, unpooled connection that keeps it open until the export's read has adopted it.</summary>
    private sealed class SnapshotHolder(NpgsqlConnection connection, NpgsqlTransaction transaction, string id)
    {
        public string Id { get; } = id;

        /// <summary>True while the holder's transaction (and so the snapshot) is still open on the server.</summary>
        public async Task<bool> AliveAsync(CancellationToken ct)
        {
            try
            {
                await using var probe = new NpgsqlCommand("SELECT 1", connection, transaction);
                await probe.ExecuteScalarAsync(ct);
                return true;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                return false;
            }
        }

        public async Task DisposeAsync()
        {
            try
            {
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                // the server may have ended an idle holder (idle_in_transaction_session_timeout): nothing to keep
            }

            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static readonly ConditionalWeakTable<AppDbContext, SnapshotHolder> Holders = new();

    /// <summary>
    /// Run 7 fix round 3 FR-R7-2 (ruling 7 option a, CSE-R6-47; K378; reworked after CSE-FR3-1..3): one snapshot for an export's count
    /// and its read, while the export event is still written and COMMITTED before the first byte in a short ordinary transaction (the
    /// audit chain lock is never held across the download, and the event write never meets a serialization failure). A second, unpooled
    /// connection opens a READ ONLY REPEATABLE READ transaction and exports its snapshot (pg_export_snapshot); the tenant scope is
    /// reopened at REPEATABLE READ adopting it for the count; AfterCountAsync returns to a default scope for the event; and StreamAsync
    /// reopens a REPEATABLE READ scope adopting the same snapshot for the one ordered read, then lets the holder go. A holder left behind
    /// by a refusal is released by the tenant scope middleware when the request ends (review item 1: every refusal path, ReleaseSnapshotAsync)
    /// and, as a last resort, ended by the server after <see cref="SnapshotHolderIdleTimeout"/>. Outside a tenant scope, or with a holder
    /// already open, nothing happens. The queued job and the scheduled delivery keep their own unit of work. The request transaction is
    /// committed before the snapshot (what the request did so far is kept, as the commit before the read always did).
    /// </summary>
    public static async Task BeginSnapshotAsync(AppDbContext db, CancellationToken ct)
    {
        if (db.ScopeOrgId is not { } org || Holders.TryGetValue(db, out _)) return;
        var builder = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false, ApplicationName = SnapshotHolderApplicationName };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        string id;
        NpgsqlTransaction transaction;
        try
        {
            var idleMs = Math.Max(1, (long)SnapshotHolderIdleTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            await using (var idle = new NpgsqlCommand("SET idle_in_transaction_session_timeout = " + idleMs, connection)) await idle.ExecuteNonQueryAsync(ct);
            transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            await using (var ro = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction)) await ro.ExecuteNonQueryAsync(ct);
            await using var export = new NpgsqlCommand("SELECT pg_export_snapshot()", connection, transaction);
            id = (string)(await export.ExecuteScalarAsync(ct))!;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        Holders.AddOrUpdate(db, new SnapshotHolder(connection, transaction, id));
        try
        {
            await db.CommitTenantScopeAsync(ct);
            await db.BeginTenantScopeAsync(org, System.Data.IsolationLevel.RepeatableRead, ct, id);
        }
        catch
        {
            // review item 1: a failure after the holder is registered lets it go at once
            await ReleaseSnapshotAsync(db);
            throw;
        }
    }

    /// <summary>
    /// After the count of a snapshot export: back to a default tenant scope, so the export event (and its audit chain lock) is written in a
    /// short ordinary transaction that StreamAsync commits before the first byte. Without a holder (no snapshot) nothing happens.
    /// </summary>
    public static async Task AfterCountAsync(AppDbContext db, CancellationToken ct)
    {
        if (!Holders.TryGetValue(db, out _) || db.ScopeOrgId is not { } org || db.ScopeIsolation != System.Data.IsolationLevel.RepeatableRead) return;
        await db.CommitTenantScopeAsync(ct);
        await db.BeginTenantScopeAsync(org, ct);
    }

    /// <summary>Lets the snapshot holder go (after the read adopted it, or when the export is refused before reading).</summary>
    public static async Task ReleaseSnapshotAsync(AppDbContext db)
    {
        if (!Holders.TryGetValue(db, out var holder)) return;
        Holders.Remove(db);
        await holder.DisposeAsync();
    }

    /// <summary>
    /// The rows of a snapshot read (a REPEATABLE READ scope that only reads); when they have been read, or the stream is abandoned, that
    /// scope ends (it holds no lock and wrote nothing; the event was committed before the first byte) and a default scope of the same
    /// organization is opened again for the caller.
    /// </summary>
    private static async IAsyncEnumerable<IReadOnlyList<object?>> SnapshotRows(AppDbContext db, Guid org, IAsyncEnumerable<IReadOnlyList<object?>> rows,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        try
        {
            await foreach (var row in rows.WithCancellation(ct)) yield return row;
        }
        finally
        {
            if (db.InTenantScope)
            {
                try
                {
                    await db.CommitTenantScopeAsync(CancellationToken.None);
                }
                catch (Exception e) when (e is PostgresException or InvalidOperationException)
                {
                    await db.RollbackTenantScopeAsync(CancellationToken.None);
                }

                await db.BeginTenantScopeAsync(org, CancellationToken.None);
            }
        }
    }

    private static async IAsyncEnumerable<IReadOnlyList<object?>> RestoreAfter(AppDbContext db, IAsyncEnumerable<IReadOnlyList<object?>> rows, string statementTimeout,
        int? commandTimeout, [EnumeratorCancellation] CancellationToken ct = default)
    {
        try
        {
            await foreach (var row in rows.WithCancellation(ct)) yield return row;
        }
        finally
        {
            db.Database.SetCommandTimeout(commandTimeout);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SELECT set_config('statement_timeout', @p0, true)",
                    [new NpgsqlParameter("p0", NpgsqlDbType.Text) { Value = statementTimeout }], CancellationToken.None);
            }
            catch (PostgresException)
            {
                // the transaction already failed (for example the read was cancelled by the timeout): it rolls back as a whole, and the
                // original error is the one that surfaces
            }
        }
    }

    /// <summary>
    /// (4) The rows of <paramref name="query"/> pulled one by one (AsAsyncEnumerable, the query's own order) and mapped to cells: ONE
    /// statement. Run 7 CO-R7-2 (CSE-R6-23): <paramref name="maxRows"/> (the cap the caller already checked) is the statement's LIMIT, so
    /// rows that arrived after the count can never make the file exceed the cap.
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyList<object?>> Rows<T>(IQueryable<T> query, Func<T, IReadOnlyList<object?>> map, [EnumeratorCancellation] CancellationToken ct = default,
        int? maxRows = null)
    {
        var q = maxRows is { } max ? query.Take(max) : query;
        await foreach (var x in q.AsAsyncEnumerable().WithCancellation(ct))
        {
            yield return map(x);
        }
    }

    /// <summary>
    /// Run 7 CO-R7-2 (R4-2 / CSE-R6-47, R4-9; ruling option b): the one pager of the exports that need a per-slice lookup. The ordered
    /// query (its order ends in a unique key) is read as ONE statement with LIMIT <paramref name="maxRows"/> on the first enumeration, so
    /// the file is one snapshot: a row edited or added between two slices can no longer be duplicated or skipped, as OFFSET paging across
    /// statements could. The statement is materialised (bounded by the cap checked before the first byte) because a lookup cannot run on
    /// the connection while a reader is open; the rows are then handed out in slices of <see cref="CsvStreamWriter.BatchRows"/>, so each
    /// slice's lookups stay bounded.
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyList<T>> OneStatement<T>(IQueryable<T> ordered, int maxRows, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var all = await ordered.Take(maxRows).ToListAsync(ct);
        for (var i = 0; i < all.Count; i += CsvStreamWriter.BatchRows)
        {
            yield return all.GetRange(i, Math.Min(CsvStreamWriter.BatchRows, all.Count - i));
        }
    }
}
