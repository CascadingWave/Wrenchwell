using Npgsql;

namespace Wrenchwell.Data.Setup;

/// <summary>Run 17 R2 (FX17-20): the result of one audit default-partition repartition run. Months are "yyyy-MM".</summary>
public sealed record AuditRepartitionResult(bool Applied, string? RefusalCode, IReadOnlyList<string> Months, long DefaultRowsBefore, long DefaultRowsAfter,
    long TotalRowsBefore, long TotalRowsAfter)
{
    /// <summary>Run 17 R2 fix (R2F-1, F1912): the chains of the organizations with rows in the default, verified again after the commit (null: not checked).</summary>
    public bool? ChainIntactAfter { get; init; }

    /// <summary>Run 17 Gate 4 (G4-2): rows in the default per organization, counted INSIDE the lock (empty for a refusal before the count).</summary>
    public IReadOnlyDictionary<Guid, long> RowsByOrganization { get; init; } = new Dictionary<Guid, long>();

    /// <summary>Gate 4 self-close review round 2 (CR2-5): organizations whose move record could not be written (the move itself is committed).</summary>
    public IReadOnlyList<Guid> RecordFailures { get; init; } = [];
}

/// <summary>
/// Run 17 R2 (FX17-20, the Run 15 F1704 follow-on; rulings F1906 and F1912, RS tamper resistance). Audit rows whose month had no partition sit in
/// audit.audit_event_default (M282 skips that month). This operator command moves them into their month WITHOUT lifting any append-only guard and
/// without touching a row: in ONE transaction as the owner it DETACHes the default partition, creates a fresh default and secures it
/// (audit.secure_partition, as every partition), renames the detached table audit_event_YYYY_MM (its first month) and ATTACHes it FOR VALUES of
/// exactly the months it holds. No UPDATE, DELETE, TRUNCATE or INSERT runs, so no row trigger fires and every id, seq, prev_hash and row_hash
/// stays as it was; the detached table keeps its own RLS, policies and grants, and the parent's triggers are cloned to it again on ATTACH.
/// It refuses, changing nothing, when the default is empty (nothing_to_move), when its months have a gap (non_contiguous_months: one table
/// can only be attached for one contiguous range), or when any existing partition overlaps that range (partition_exists_in_range). A dry run
/// (apply false, the default of the Tools command) only reports. ATTACH validates by scan that every row lies in the range; any failure rolls
/// the whole transaction back. The DETACH of a default partition takes an ACCESS EXCLUSIVE lock on audit.audit_event for the transaction: run it
/// in a maintenance window. M293 lets audit.ensure_partitions skip a month an attached range already covers.
/// </summary>
public static class AuditDefaultRepartition
{
    public const string NothingToMove = "nothing_to_move";
    public const string NonContiguousMonths = "non_contiguous_months";
    public const string PartitionExistsInRange = "partition_exists_in_range";
    public const string ChainBroken = "chain_broken";

    /// <summary>Run 17 Gate 4 (G4-2): the audit action of an applied repartition, written once per organization whose rows moved (event catalog).</summary>
    public const string MovedAction = "audit.default_repartitioned";

    /// <summary>
    /// Run 17 R2 fix (R2F-1, F1912, RS tamper resistance): <paramref name="chainIntact"/> verifies one organization's audit chain (the Tools
    /// command passes IAuditChain.VerifyAsync in that organization's scope). Every organization with rows in the default is verified BEFORE the
    /// transaction (a broken chain refuses with chain_broken; nothing changes) and again AFTER the commit (ChainIntactAfter). It cannot run inside
    /// the transaction: the verification writes its own record, which would wait on the lock this command holds.
    /// </summary>
    public static async Task<AuditRepartitionResult> RunAsync(DatabaseOptions db, bool apply, CancellationToken ct = default,
        Func<Guid, CancellationToken, Task<bool>>? chainIntact = null, Func<Guid, AuditRepartitionResult, CancellationToken, Task>? recordMove = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        // Orchestrator R3-R5 gate item 9: the dry run is read-only - no chain pre-verification (a verification writes its own audit row)
        var orgsInDefault = chainIntact is null || !apply ? [] : await OrgsInDefaultAsync(db, ct);
        if (chainIntact is not null && apply)
        {
            foreach (var org in orgsInDefault)
            {
                if (!await chainIntact(org, ct)) return new AuditRepartitionResult(false, ChainBroken, [], 0, 0, 0, 0);
            }
        }

        var result = await RunLockedAsync(db, apply, ct);
        if (!result.Applied) return result;
        if (chainIntact is not null)
        {
            // Run 17 Gate 4 (G4-2): the organizations counted INSIDE the lock are verified too - one whose first default row arrived after the
            // pre-lock listing was moved without a check before; it is checked after the commit with the others
            var intact = true;
            foreach (var org in orgsInDefault.Union(result.RowsByOrganization.Keys)) intact &= await chainIntact(org, ct);
            result = result with { ChainIntactAfter = intact };
        }

        // Run 17 Gate 4 (G4-2): the move leaves a record per organization whose rows moved (who: the caller's actor; months and counts), after
        // the commit (an audit write cannot run inside the transaction that holds the lock on audit.audit_event)
        if (recordMove is not null)
        {
            // CR2-5: each organization's record is attempted even when another fails; the failures are returned for the operator to act on
            var failed = new List<Guid>();
            foreach (var org in result.RowsByOrganization.Keys)
            {
                try { await recordMove(org, result, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { failed.Add(org); }
            }

            if (failed.Count > 0) result = result with { RecordFailures = failed };
        }

        return result;
    }

    private static async Task<List<Guid>> OrgsInDefaultAsync(DatabaseOptions db, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-audit-repartition"));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var orgs = new List<Guid>();
        await using (var cmd = new NpgsqlCommand("SELECT id FROM platform.organization", conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) orgs.Add(r.GetGuid(0));
        }

        var found = new List<Guid>();
        foreach (var org in orgs)
        {
            await using (var set = new NpgsqlCommand("SELECT set_config('app.org_id', @o, true)", conn, tx))
            {
                set.Parameters.AddWithValue("o", org.ToString());
                await set.ExecuteNonQueryAsync(ct);
            }

            await using var any = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM audit.audit_event_default)", conn, tx);
            if ((bool)(await any.ExecuteScalarAsync(ct))!) found.Add(org);
        }

        await tx.RollbackAsync(ct);
        return found;
    }

    private static async Task<AuditRepartitionResult> RunLockedAsync(DatabaseOptions db, bool apply, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-audit-repartition"));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            // Run 17 R2 fix (R2F-1): for an apply the FIRST statement: no audit row can be inserted (into the default or anywhere) between the count,
            // the month list and the detach. Orchestrator R3-R5 gate item 2: the dry run takes NO lock (read-only; it reports the counts it sees, and
            // the apply counts again under the lock), so a preview never blocks audited writes
            if (apply)
            {
                await using var lockCmd = new NpgsqlCommand("LOCK TABLE audit.audit_event IN ACCESS EXCLUSIVE MODE", conn, tx);
                await lockCmd.ExecuteNonQueryAsync(ct);
            }
            // the owner reads audit rows only inside one organization's context (M013 ww_owner_guard): count per organization
            var orgs = new List<Guid>();
            await using (var cmd = new NpgsqlCommand("SELECT id FROM platform.organization", conn, tx))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct)) orgs.Add(r.GetGuid(0));
            }

            var months = new SortedSet<string>(StringComparer.Ordinal);
            var byOrg = new Dictionary<Guid, long>();
            var (defaultBefore, totalBefore) = await CountAsync(conn, tx, orgs, months, ct, byOrg);
            var list = months.ToList();
            AuditRepartitionResult Refuse(string code) => new(false, code, list, defaultBefore, defaultBefore, totalBefore, totalBefore);

            if (defaultBefore == 0) { await tx.RollbackAsync(ct); return Refuse(NothingToMove); }
            var first = DateOnly.ParseExact(list[0] + "-01", "yyyy-MM-dd");
            for (var i = 1; i < list.Count; i++)
            {
                if (DateOnly.ParseExact(list[i] + "-01", "yyyy-MM-dd") != first.AddMonths(i)) { await tx.RollbackAsync(ct); return Refuse(NonContiguousMonths); }
            }

            var from = first;
            var to = first.AddMonths(list.Count);
            if (await OverlapsAsync(conn, tx, from, to, ct)) { await tx.RollbackAsync(ct); return Refuse(PartitionExistsInRange); }
            var name = $"audit_event_{from:yyyy_MM}";
            if (await ExistsAsync(conn, tx, name, ct)) { await tx.RollbackAsync(ct); return Refuse(PartitionExistsInRange); }
            if (!apply) { await tx.RollbackAsync(ct); return new AuditRepartitionResult(false, null, list, defaultBefore, defaultBefore, totalBefore, totalBefore); }

            foreach (var sql in new[]
            {
                "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default",
                $"ALTER TABLE audit.audit_event_default RENAME TO {name}",
                "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT",
                "SELECT audit.secure_partition('audit_event_default')",
                $"ALTER TABLE audit.audit_event ATTACH PARTITION audit.{name} FOR VALUES FROM ('{from:yyyy-MM-dd} 00:00:00+00') TO ('{to:yyyy-MM-dd} 00:00:00+00')",
            })
            {
                await using var cmd = new NpgsqlCommand(sql, conn, tx);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            var (defaultAfter, totalAfter) = await CountAsync(conn, tx, orgs, null, ct);
            if (defaultAfter != 0 || totalAfter != totalBefore)
                throw new InvalidOperationException($"audit repartition check failed (default after {defaultAfter}, total {totalBefore} -> {totalAfter}); rolled back.");
            await tx.CommitAsync(ct);
            return new AuditRepartitionResult(true, null, list, defaultBefore, defaultAfter, totalBefore, totalAfter) { RowsByOrganization = byOrg };
        }
        catch
        {
            if (tx.Connection is not null) await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task<(long Default, long Total)> CountAsync(NpgsqlConnection conn, NpgsqlTransaction tx, List<Guid> orgs, SortedSet<string>? months, CancellationToken ct, Dictionary<Guid, long>? byOrg = null)
    {
        long inDefault = 0, total = 0;
        foreach (var org in orgs)
        {
            await using (var set = new NpgsqlCommand("SELECT set_config('app.org_id', @o, true)", conn, tx))
            {
                set.Parameters.AddWithValue("o", org.ToString());
                await set.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = new NpgsqlCommand(
                "SELECT to_char(date_trunc('month', occurred_at AT TIME ZONE 'UTC'), 'YYYY-MM'), count(*) FROM audit.audit_event_default GROUP BY 1", conn, tx))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    months?.Add(r.GetString(0));
                    inDefault += r.GetInt64(1);
                    if (byOrg is not null) byOrg[org] = byOrg.GetValueOrDefault(org) + r.GetInt64(1);
                }
            }

            await using var all = new NpgsqlCommand("SELECT count(*) FROM audit.audit_event", conn, tx);
            total += (long)(await all.ExecuteScalarAsync(ct))!;
        }

        await using (var reset = new NpgsqlCommand("SELECT set_config('app.org_id', '', true)", conn, tx)) await reset.ExecuteNonQueryAsync(ct);
        return (inDefault, total);
    }

    /// <summary>True when an existing (non-default) partition of audit.audit_event overlaps [from, to).</summary>
    private static async Task<bool> OverlapsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, DateOnly from, DateOnly to, CancellationToken ct)
    {
        const string sql = """
            SELECT count(*) FROM (
              SELECT (regexp_match(pg_get_expr(c.relpartbound, c.oid), 'FROM \(''([^'']+)''\) TO \(''([^'']+)''\)')) AS b
              FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
              WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) <> 'DEFAULT') x
            WHERE x.b IS NOT NULL AND (x.b[1])::timestamptz < @to AND (x.b[2])::timestamptz > @from
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("from", new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        cmd.Parameters.AddWithValue("to", new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string name, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", conn, tx);
        cmd.Parameters.AddWithValue("p", name);
        return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
    }
}
