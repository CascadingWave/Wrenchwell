using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2 (RS isolation, Functional Spec Safety R2 sections 2.1, 2.2 and 8; forks F526, F527; Addendum S17, S27, S37): the new tenant table
/// "permit_field_entry" (M119, append-only post-sign values of a permit) at the database floor, plus the M120 permit engine changes, written red
/// first by the Database Engineer before M119/M120 exist (the Run12SafetyR1IsolationTests pattern; the Run 6 coverage scan reads the Run12 folder
/// by the disclosed amendment F524). As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the
/// policy WITH CHECK) or updated (0 rows); DELETE is refused (no grant); the catalog facts hold (FORCE RLS, policy ww_tenant_isolation, primary key
/// (org_id, id), a UUIDv7 CHECK on id, no DELETE privilege for ww_app, the standard triggers and the append-only guard). Every positive check is
/// paired with an owner-context negative control NC1_ (read) or NC2_ (write). Trigger probes: an entry never changes and is never deleted
/// (WW002), an entry on a cancelled permit is refused (WW001), actor_kind is human only, entry_seq is unique per permit and field, entered_at is
/// the database clock, a correction supersedes an entry of the same permit; the permit terminal trigger lets exactly expired -> cancelled through
/// (S37), also on a closed work order (F526) and nothing else there; the requested duration is at most the version maximum; the template selector
/// trio, the per-organization pack template code and the version offline, retention and review CHECKs; the clock subject kind permit and the
/// reminder item type permit_program_review. There is no API for the new parts yet (no service or route in this round): permits are made through
/// the existing Run 9 R5 routes (mutable clock, test_pack on), their states are set as the superuser with triggers off (test setup only), and
/// entries are seeded as ww_app in the owner's context. Synthetic data; probes rolled back.
/// </summary>
public sealed class Run12SafetyR2IsolationTests(TestDatabase fx)
{
    private sealed record Seed(R9Calc.Ctx X, Guid Template, Guid Version, Guid Draft, Guid Live, Guid Cancelled, Guid Expired, Guid Order, Guid SealedPermit, Guid Entry, Guid CurrentOnClosed, Guid PendingOnClosed);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private const string Table = "permit_field_entry";

    private const string InsertEntry = """
        INSERT INTO app.permit_field_entry (org_id, id, work_order_permit_id, field_key, entry_seq, value, tester_label, occurred_at, entered_by, actor_kind,
          supersedes_entry_id, created_by, updated_by)
        VALUES (@o, @id, @p, @k, @seq, '{"o2_percent": 20.9}'::jsonb, 'JD', clock_timestamp(), @u, @kind, @sup::uuid, @u, @u)
        """;

    private static (string, object?)[] EntryArgs(Seed s, Guid permit, string key, int seq, string kind = "human", Guid? supersedes = null, Guid? id = null) =>
        [("o", s.X.Org), ("id", id ?? Guid.CreateVersion7()), ("p", permit), ("k", key), ("seq", seq), ("u", s.X.AdminAId), ("kind", kind), ("sup", supersedes)];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await R2Pack.OrgAsync(fx, key);
            Now = R4P.Jan(11, 9);
            var (template, _) = await TemplateAsync(x.AdminA, "Confined space entry");
            var version = await PublishedVersionAsync(x.AdminA, template, VersionBody(480));
            var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftVersionAsync(x.AdminA, template, VersionBody(240)), "draft version"));
            var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-21", "PUMP");
            var live = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, version, "asset", pump, "P-21"), "permit P-21"));
            var cancelled = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, version, "asset", pump, "P-22"), "permit P-22"));
            var expired = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, version, "asset", pump, "P-23"), "permit P-23"));
            var order = await OrderAsync(fx, x);
            var sealedPermit = await WoPermitAsync(x.AdminA, order, template, version, "P-24");
            var currentOnClosed = await WoPermitAsync(x.AdminA, order, template, version, "P-25");
            var pendingOnClosed = await WoPermitAsync(x.AdminA, order, template, version, "P-26");

            // test setup only (the states the R2 services will reach): P-22 cancelled; P-23 and P-24 expired; the order of P-24 closed (sealed)
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = now(), cancelled_by = @u, cancel_reason = 'Work finished'
                WHERE org_id = @o AND id = @p
                """, ("o", x.Org), ("p", cancelled), ("u", x.AdminAId));
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.work_order_permit SET status = 'expired', issued_at = now() - interval '9 hours', expires_at = now() - interval '1 hour', expired_at = now() - interval '1 hour'
                WHERE org_id = @o AND id = ANY(@p)
                """, ("o", x.Org), ("p", new[] { expired, sealedPermit }));
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.work_order_permit SET status = 'current', issued_at = now() - interval '9 hours', expires_at = now() - interval '1 hour', expired_at = NULL
                WHERE org_id = @o AND id = @p
                """, ("o", x.Org), ("p", currentOnClosed));
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.work_order_permit SET status = 'pending', issued_at = NULL, expires_at = NULL, expired_at = NULL WHERE org_id = @o AND id = @p
                """, ("o", x.Org), ("p", pendingOnClosed));
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.work_order SET status = 'closed', first_closed_at = now(), last_closed_at = now() WHERE org_id = @o AND id = @w
                """, ("o", x.Org), ("w", order));

            var entry = Guid.CreateVersion7();
            var s0 = new Seed(x, template, version, draft, live, cancelled, expired, order, sealedPermit, entry, currentOnClosed, pendingOnClosed);
            await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, InsertEntry, EntryArgs(s0, live, "atmosphere_test", 1, id: entry)), commit: true);
            Seeded[key] = s0;
            return s0;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r12-r2-iso-a"), await SeedAsync("r12-r2-iso-b"));

    /// <summary>A copy of one of <paramref name="org"/>'s entries, insertable apart from the policy (entry_seq moved; the database clock column left to the trigger).</summary>
    private Task<string> CopyAsync(Guid org) => R2Pack.RowCopyAsync(fx, org, "app", Table, o =>
    {
        o["entry_seq"] = 900 + Random.Shared.Next(1, 99);
        o["entered_at"] = null;
        o["supersedes_entry_id"] = null;
    });

    private Task<PostgresException?> CancelSql(NpgsqlConnection c, Guid permit, Guid user, string extra = "") => R9Calc.TryAsync(c, $"""
        UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = clock_timestamp(), cancelled_by = @u, cancel_reason = 'Atmosphere alarm, entry ended'{extra},
          row_version = row_version + 1
        WHERE id = @p
        """, ("u", user), ("p", permit));

    // ================================================================================================ database floor: isolation

    [Theory] // RS isolation (R2 spec 8): A's context reads none of B's entries; no context reads nothing
    [InlineData(Table)]
    public async Task SAF_R2_ISO_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's entries (so a missing policy would leak them to A)
    [InlineData(Table)]
    public async Task NC1_SAF_R2_ISO_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B entry inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData(Table)]
    public async Task SAF_R2_ISO_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    [InlineData(Table)]
    public async Task NC2_SAF_R2_ISO_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control is null, $"{table}: the owner's insert of the same copy succeeds: {control?.SqlState} {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's entries reaches nothing (0 rows, no error: the append-only guard never sees them); B's rows are still there
    [InlineData(Table)]
    public async Task SAF_R2_ISO_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });

        Assert.True(ex is null && rows == 0, $"{table}: 0 rows, got {rows} {ex?.SqlState} {ex?.MessageText}");
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // NC2 negative control (update): the same UPDATE in B's own context reaches B's entries, which the append-only guard refuses (WW002), so the 0 rows above is the policy
    [InlineData(Table)]
    public async Task NC2_SAF_R2_ISO_GivenOwnerContextB_WhenUpdatingOwnRows_ThenReachedAndRefusedAppendOnly(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex is { SqlState: "WW002", ConstraintName: "ck_permit_field_entry_append_only" },
            $"{table}: the owner's UPDATE reaches its rows and is refused WW002 ck_permit_field_entry_append_only, got {ex?.SqlState} {ex?.ConstraintName} {ex?.MessageText}");
    }

    [Theory] // never deleted: ww_app holds no DELETE on the table, a DELETE of the owner's own rows is refused 42501
    [InlineData(Table)]
    public async Task SAF_R2_ISO_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE ROW LEVEL SECURITY, policy ww_tenant_isolation, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, no DELETE privilege, the standard triggers and the append-only guard
    [InlineData(Table)]
    public async Task SAF_R2_ISO_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDeleteTriggers(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        var pk = await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'");
        Assert.Equal("PRIMARY KEY (org_id, id)", pk);
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'SELECT') AND has_table_privilege('ww_app', 'app.{table}', 'INSERT') AND has_table_privilege('ww_app', 'app.{table}', 'UPDATE')"), "SELECT, INSERT, UPDATE for ww_app (UPDATE so an RLS-filtered statement answers 0 rows; the guard refuses any row it reaches)");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        foreach (var trigger in new[] { "tg_a_permit_field_entry_guard", "tg_bump_row_version", "tg_reject_delete", "tg_reject_truncate", "tg_immutable_keys" })
        {
            Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_trigger WHERE tgrelid = to_regclass('app.{table}') AND tgname = @t AND NOT tgisinternal", ("t", trigger)) == 1, $"{table} carries {trigger}");
        }
    }

    // ================================================================================================ database floor: permit_field_entry triggers (M119)

    [Fact] // S17c: an entry never changes (any column, WW002) and is never deleted, not even by the superuser (tg_reject_delete WW002)
    public async Task SAF_R2_ENTRY_GivenOwnEntry_WhenUpdatedOrDeleted_ThenRefusedWw002()
    {
        var (_, b) = await OrgsAsync();
        var update = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.permit_field_entry SET tester_label = 'XX', row_version = row_version + 1 WHERE id = @e", ("e", b.Entry)));
        Assert.True(update is { SqlState: "WW002", ConstraintName: "ck_permit_field_entry_append_only" }, $"update refused WW002, got {update?.SqlState} {update?.ConstraintName} {update?.MessageText}");

        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        var delete = await R9Calc.TryAsync(super, "DELETE FROM app.permit_field_entry WHERE id = @e", ("e", b.Entry));
        await tx.RollbackAsync();
        Assert.True(delete?.SqlState == "WW002", $"delete refused WW002 (tg_reject_delete), got {delete?.SqlState} {delete?.MessageText}");
    }

    [Fact] // R2 spec 2.1: an entry on a cancelled permit is refused WW001 (the cancel flow writes entries first); controls: entries on a live and on an expired permit are accepted
    public async Task SAF_R2_ENTRY_GivenCancelledPermit_WhenEntryInserted_ThenRefusedWw001()
    {
        var (_, b) = await OrgsAsync();
        var (onCancelled, onLive, onExpired) = await fx.AsAppAsync(b.X.Org, async c => (
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Cancelled, "problems_noted", 1)),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 2)),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Expired, "problems_noted", 1))));
        Assert.True(onCancelled is { SqlState: "WW001", ConstraintName: "ck_permit_field_entry_permit_cancelled" },
            $"entry on a cancelled permit refused WW001, got {onCancelled?.SqlState} {onCancelled?.ConstraintName} {onCancelled?.MessageText}");
        Assert.True(onLive is null, $"control: an entry on a live permit is accepted: {onLive?.SqlState} {onLive?.MessageText}");
        Assert.True(onExpired is null, $"control: an entry on an expired permit (cancel flow, past end) is accepted: {onExpired?.SqlState} {onExpired?.MessageText}");
    }

    [Fact] // S27 backstop: actor_kind is 'human' only (23514); control: human accepted
    public async Task SAF_R2_ENTRY_GivenNonHumanActor_WhenEntryInserted_ThenRefused23514()
    {
        var (_, b) = await OrgsAsync();
        var (ai, system, human) = await fx.AsAppAsync(b.X.Org, async c => (
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 3, kind: "ai")),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 4, kind: "system")),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 5, kind: "human"))));
        Assert.True(ai is { SqlState: "23514", ConstraintName: "ck_permit_field_entry_actor_kind" }, $"ai refused 23514, got {ai?.SqlState} {ai?.ConstraintName}");
        Assert.True(system is { SqlState: "23514", ConstraintName: "ck_permit_field_entry_actor_kind" }, $"system refused 23514, got {system?.SqlState} {system?.ConstraintName}");
        Assert.True(human is null, $"control: a human entry is accepted: {human?.SqlState} {human?.MessageText}");
    }

    [Fact] // R2 spec 2.1: entry_seq is unique per (permit, field_key) (23505); controls: the same seq on another field and on another permit are accepted
    public async Task SAF_R2_ENTRY_GivenSameSeqSameField_WhenInserted_ThenRefused23505()
    {
        var (_, b) = await OrgsAsync();
        var (dup, otherField, otherPermit) = await fx.AsAppAsync(b.X.Org, async c => (
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 1)),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "entrant_count", 1)),
            await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Expired, "atmosphere_test", 1))));
        Assert.True(dup is { SqlState: "23505", ConstraintName: "uq_permit_field_entry_seq" }, $"duplicate seq refused 23505, got {dup?.SqlState} {dup?.ConstraintName}");
        Assert.True(otherField is null, $"control: seq 1 of another field: {otherField?.SqlState} {otherField?.MessageText}");
        Assert.True(otherPermit is null, $"control: seq 1 on another permit: {otherPermit?.SqlState} {otherPermit?.MessageText}");
    }

    [Fact] // DB clock: entered_at missing -> the database clock; given far from it (a device or back-dated time) -> 23514; occurred_at (device time) is free
    public async Task SAF_R2_ENTRY_GivenEnteredAt_WhenInserted_ThenDatabaseClock()
    {
        var (_, b) = await OrgsAsync();
        var (backdated, drift) = await fx.AsAppAsync(b.X.Org, async c =>
        {
            var ex = await R9Calc.TryAsync(c, """
                INSERT INTO app.permit_field_entry (org_id, id, work_order_permit_id, field_key, entry_seq, value, occurred_at, entered_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @p, 'atmosphere_test', 40, '"ok"'::jsonb, now() - interval '3 days', now() - interval '1 day', @u, @u, @u)
                """, ("o", b.X.Org), ("p", b.Live), ("u", b.X.AdminAId));
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, """
                INSERT INTO app.permit_field_entry (org_id, id, work_order_permit_id, field_key, entry_seq, value, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, @id, @p, 'atmosphere_test', 41, '"ok"'::jsonb, now() - interval '3 days', @u, @u, @u)
                """, ("o", b.X.Org), ("id", id), ("p", b.Live), ("u", b.X.AdminAId));
            var d = await Sql.ScalarAsync<double>(c, "SELECT abs(extract(epoch FROM entered_at - clock_timestamp()))::float8 FROM app.permit_field_entry WHERE id = @id", ("id", id));
            return (ex, d);
        });
        Assert.True(backdated?.SqlState == "23514", $"a back-dated entered_at is refused 23514, got {backdated?.SqlState} {backdated?.MessageText}");
        Assert.True(drift < 60, $"entered_at is the database clock (drift {drift} s)");
    }

    [Fact] // a correction supersedes an entry of the SAME permit (23503 otherwise), once (23505 for a second correction of the same entry); never itself
    public async Task SAF_R2_ENTRY_GivenSupersedes_WhenOtherPermitOrTwice_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var (crossPermit, first, second) = await fx.AsAppAsync(b.X.Org, async c =>
        {
            var foreign = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertEntry, EntryArgs(b, b.Expired, "problems_noted", 7, id: foreign));
            var x = await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 50, supersedes: foreign));
            var f = await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 51, supersedes: b.Entry));
            var s = await R9Calc.TryAsync(c, InsertEntry, EntryArgs(b, b.Live, "atmosphere_test", 52, supersedes: b.Entry));
            return (x, f, s);
        });
        Assert.True(crossPermit is { SqlState: "23503", ConstraintName: "fk_permit_field_entry_supersedes_entry_id" },
            $"superseding another permit's entry refused 23503, got {crossPermit?.SqlState} {crossPermit?.ConstraintName} {crossPermit?.MessageText}");
        Assert.True(first is null, $"control: a correction of an entry of the same permit is accepted: {first?.SqlState} {first?.MessageText}");
        Assert.True(second is { SqlState: "23505", ConstraintName: "ux_permit_field_entry_supersedes" },
            $"a second correction of the same entry refused 23505, got {second?.SqlState} {second?.ConstraintName} {second?.MessageText}");
    }

    // ================================================================================================ database floor: the permit row (M120)

    [Fact] // S37: an expired permit may become cancelled (cancelled_at set), and nothing else: expired -> current refused WW001; a cancelled permit never changes
    public async Task SAF_R2_TERMINAL_GivenExpiredPermit_WhenCancelled_ThenAllowedOnlyThatTransition()
    {
        var (_, b) = await OrgsAsync();
        var toCurrent = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.work_order_permit SET status = 'current', expired_at = NULL, row_version = row_version + 1 WHERE id = @p", ("p", b.Expired)));
        var withOther = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.Expired, b.X.AdminAId, ", field_values = '{\"location_detail\": \"changed\"}'::jsonb"));
        var cancel = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.Expired, b.X.AdminAId, ", cancel_authority_basis = 'role'"));
        var again = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.work_order_permit SET cancel_reason = 'Changed', row_version = row_version + 1 WHERE id = @p", ("p", b.Cancelled)));
        Assert.True(toCurrent?.SqlState == "WW001", $"expired -> current refused WW001, got {toCurrent?.SqlState} {toCurrent?.MessageText}");
        Assert.True(withOther?.SqlState == "WW001", $"expired -> cancelled changing another column refused WW001, got {withOther?.SqlState} {withOther?.MessageText}");
        Assert.True(cancel is null, $"expired -> cancelled with cancelled_at is allowed (S37): {cancel?.SqlState} {cancel?.MessageText}");
        Assert.True(again?.SqlState == "WW001", $"a cancelled permit never changes, got {again?.SqlState} {again?.MessageText}");
    }

    [Fact] // F526 (RS): on a CLOSED work order exactly expired -> cancelled passes the child seal; any other permit change, and any new permit, stays refused WW001
    public async Task SAF_R2_SEAL_GivenClosedOrder_WhenExpiredPermitCancelled_ThenOnlyThatPasses()
    {
        var (_, b) = await OrgsAsync();
        var fieldEdit = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, """
            UPDATE app.work_order_permit SET field_values = '{"location_detail": "changed"}'::jsonb, row_version = row_version + 1 WHERE id = @p
            """, ("p", b.SealedPermit)));
        var cancelPlusEdit = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.SealedPermit, b.X.AdminAId, ", field_values = '{\"location_detail\": \"changed\"}'::jsonb"));
        var newPermit = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, """
            INSERT INTO app.work_order_permit (org_id, id, work_order_id, permit_template_id, status, entered_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @t, 'pending', @u, @u, @u)
            """, ("o", b.X.Org), ("w", b.Order), ("t", b.Template), ("u", b.X.AdminAId)));
        var cancel = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.SealedPermit, b.X.AdminAId, ", cancel_authority_basis = 'administer', cancel_override_reason = 'Supervisor off shift, area verified clear'"));
        Assert.True(fieldEdit?.SqlState == "WW001", $"a field edit of a permit on a closed order stays refused WW001, got {fieldEdit?.SqlState} {fieldEdit?.MessageText}");
        Assert.True(cancelPlusEdit?.SqlState == "WW001", $"a cancel that also edits fields stays refused WW001, got {cancelPlusEdit?.SqlState} {cancelPlusEdit?.MessageText}");
        Assert.True(newPermit?.SqlState == "WW001", $"a new permit on a closed order stays refused WW001, got {newPermit?.SqlState} {newPermit?.MessageText}");
        Assert.True(cancel is null, $"expired -> cancelled on a closed order passes the seal (F526): {cancel?.SqlState} {cancel?.MessageText}");
    }

    [Fact] // F526 / ruling F668 (RS): on a CLOSED work order the expiry job may mark a current permit expired (only status, expired_at and the row stamps change); the same move changing field_values, and any change of a pending permit, stay refused WW001
    public async Task SAF_R2_SEAL_GivenClosedOrder_WhenCurrentPermitExpired_ThenOnlyThatPasses()
    {
        var (_, b) = await OrgsAsync();
        const string expire = "UPDATE app.work_order_permit SET status = 'expired', expired_at = clock_timestamp(){0}, row_version = row_version + 1 WHERE id = @p";
        string Expire(string extra) => string.Format(System.Globalization.CultureInfo.InvariantCulture, expire, extra);
        var withEdit = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Expire(", field_values = '{\"location_detail\": \"changed\"}'::jsonb"), ("p", b.CurrentOnClosed)));
        var pendingCancel = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.PendingOnClosed, b.X.AdminAId));
        var pendingCurrent = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, """
            UPDATE app.work_order_permit SET status = 'current', issued_at = clock_timestamp(), expires_at = clock_timestamp() + interval '1 hour', row_version = row_version + 1 WHERE id = @p
            """, ("p", b.PendingOnClosed)));
        var currentCancel = await fx.AsAppAsync(b.X.Org, c => CancelSql(c, b.CurrentOnClosed, b.X.AdminAId));
        var expired = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Expire(""), ("p", b.CurrentOnClosed)));
        Assert.True(withEdit?.SqlState == "WW001", $"current -> expired that also edits fields stays refused WW001, got {withEdit?.SqlState} {withEdit?.MessageText}");
        Assert.True(pendingCancel?.SqlState == "WW001", $"a pending permit of a closed order stays frozen (cancel refused WW001), got {pendingCancel?.SqlState} {pendingCancel?.MessageText}");
        Assert.True(pendingCurrent?.SqlState == "WW001", $"a pending permit of a closed order stays frozen (issue refused WW001), got {pendingCurrent?.SqlState} {pendingCurrent?.MessageText}");
        Assert.True(currentCancel?.SqlState == "WW001", $"current -> cancelled on a closed order stays refused WW001, got {currentCancel?.SqlState} {currentCancel?.MessageText}");
        Assert.True(expired is null, $"current -> expired on a closed order passes the seal (F526, F668): {expired?.SqlState} {expired?.MessageText}");
    }

    [Fact] // R2 spec 2.2: the requested duration is at most the version's max_duration_minutes (trigger, 23514); duration columns together; cancel authority only on a cancelled permit
    public async Task SAF_R2_PERMIT_GivenDuration_WhenAboveVersionMax_ThenRefused23514()
    {
        var (_, b) = await OrgsAsync();
        const string set = "UPDATE app.work_order_permit SET requested_duration_minutes = @m, duration_set_by = @u, duration_set_at = clock_timestamp(), row_version = row_version + 1 WHERE id = @p";
        var (over, atMax, alone, basis) = await fx.AsAppAsync(b.X.Org, async c => (
            await R9Calc.TryAsync(c, set, ("m", 481), ("u", b.X.AdminAId), ("p", b.Live)),
            await R9Calc.TryAsync(c, set, ("m", 480), ("u", b.X.AdminAId), ("p", b.Live)),
            await R9Calc.TryAsync(c, "UPDATE app.work_order_permit SET duration_set_at = clock_timestamp(), duration_set_by = NULL, row_version = row_version + 1 WHERE id = @p", ("p", b.Live)),
            await R9Calc.TryAsync(c, "UPDATE app.work_order_permit SET cancel_authority_basis = 'administer', row_version = row_version + 1 WHERE id = @p", ("p", b.Live))));
        Assert.True(over is { SqlState: "23514", ConstraintName: "ck_work_order_permit_duration_max" }, $"481 > 480 refused 23514, got {over?.SqlState} {over?.ConstraintName} {over?.MessageText}");
        Assert.True(atMax is null, $"control: 480 = the version maximum is accepted: {atMax?.SqlState} {atMax?.MessageText}");
        Assert.True(alone?.SqlState == "23514", $"duration_set_at without its person refused 23514, got {alone?.SqlState} {alone?.MessageText}");
        Assert.True(basis?.SqlState == "23514", $"a cancel authority basis on a permit that is not cancelled refused 23514, got {basis?.SqlState} {basis?.MessageText}");
    }

    [Fact] // R2 spec 2.2: permit_template selector trio set together (23514); pack_template_code unique per organization (23505) and never changed (WW003)
    public async Task SAF_R2_TEMPLATE_GivenSelectorAndPackCode_WhenWritten_ThenChecked()
    {
        var (_, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", "permit_template");
        static string Copy(string json, string code) => TemplateCopy(json, code);
        var raw = await R2Pack.RowCopyAsync(fx, b.X.Org, "app", "permit_template", o => o["pack_id"] = null, "id = @t", ("t", b.Template));
        var (partial, full, first, dup, changed) = await fx.AsAppAsync(b.X.Org, async c =>
        {
            var p = await R9Calc.TryAsync(c, "UPDATE app.permit_template SET selector_group = 'hot_work', row_version = row_version + 1 WHERE id = @t", ("t", b.Template));
            var f = await R9Calc.TryAsync(c, """
                UPDATE app.permit_template SET selector_group = 'hot_work', selector_flag_code = 'safety.hot_work_covered_process', selector_when_flag = true, row_version = row_version + 1
                WHERE id = @t
                """, ("t", b.Template));
            var one = await R9Calc.TryAsync(c, sql, ("j", Copy(raw, "safety.cse_entry")));
            var two = await R9Calc.TryAsync(c, sql, ("j", Copy(raw, "safety.cse_entry")));
            var ch = await R9Calc.TryAsync(c, "UPDATE app.permit_template SET pack_template_code = 'safety.renamed', row_version = row_version + 1 WHERE pack_template_code = 'safety.cse_entry'");
            return (p, f, one, two, ch);
        });
        Assert.True(partial is { SqlState: "23514", ConstraintName: "ck_permit_template_selector" }, $"a partial selector refused 23514, got {partial?.SqlState} {partial?.ConstraintName} {partial?.MessageText}");
        Assert.True(full is null, $"control: the three selector columns together are accepted: {full?.SqlState} {full?.MessageText}");
        Assert.True(first is null, $"control: a template with a pack template code is accepted: {first?.SqlState} {first?.MessageText}");
        Assert.True(dup is { SqlState: "23505", ConstraintName: "ux_permit_template_pack_template_code" }, $"a second template with the same code refused 23505, got {dup?.SqlState} {dup?.ConstraintName} {dup?.MessageText}");
        Assert.True(changed?.SqlState == "WW003", $"a pack template code never changes (WW003), got {changed?.SqlState} {changed?.MessageText}");
    }

    /// <summary>A copy of a template row (new id and name, so ux_permit_template_name holds) carrying <paramref name="code"/>.</summary>
    private static string TemplateCopy(string json, string code)
    {
        var o = (System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        o["name"] = "Pack template " + Guid.NewGuid().ToString("N")[..8];
        o["pack_template_code"] = code;
        return o.ToJsonString();
    }

    [Fact] // R2 spec 2.2 (F510): version offline staleness 1..1440 and required when offline start is allowed; reason 10..500 when allowed and hard stop; at most one of retention months/days; review months 1..60; frozen after publish
    public async Task SAF_R2_VERSION_GivenNewColumns_WhenWritten_ThenChecked()
    {
        var (_, b) = await OrgsAsync();
        const string upd = "UPDATE app.permit_template_version SET {0}, row_version = row_version + 1 WHERE id = @v";
        async Task<PostgresException?> Try(NpgsqlConnection c, string set, Guid v) => await R9Calc.TryAsync(c, string.Format(System.Globalization.CultureInfo.InvariantCulture, upd, set), ("v", v));
        var r = await fx.AsAppAsync(b.X.Org, async c => new[]
        {
            await Try(c, "offline_start_allowed = true", b.Draft),
            await Try(c, "offline_start_allowed = true, offline_staleness_minutes = 1441", b.Draft),
            await Try(c, "offline_start_allowed = true, offline_staleness_minutes = 120, hard_stop = true", b.Draft),
            await Try(c, "retention_months = 12, retention_days = 1", b.Draft),
            await Try(c, "program_review_months = 61", b.Draft),
            await Try(c, "offline_start_allowed = true, offline_staleness_minutes = 120, hard_stop = true, offline_reason = 'Remote site with no signal, supervisor present'", b.Draft),
            await Try(c, "retention_days = 1, effective_from = DATE '2027-02-01', anchor_field = 'work_ended_at', min_wait_condition = '{\"field_key\": \"fire_watch\", \"equals\": \"yes\"}'::jsonb, cancel_signer_role = 'entry_supervisor', duration_required = true, program_review_months = 12", b.Draft),
            await Try(c, "offline_staleness_minutes = 60", b.Version),
        });
        Assert.True(r[0]?.SqlState == "23514", $"allowed without staleness refused 23514, got {r[0]?.SqlState} {r[0]?.MessageText}");
        Assert.True(r[1]?.SqlState == "23514", $"staleness 1441 refused 23514, got {r[1]?.SqlState} {r[1]?.MessageText}");
        Assert.True(r[2]?.SqlState == "23514", $"allowed + hard stop without reason refused 23514, got {r[2]?.SqlState} {r[2]?.MessageText}");
        Assert.True(r[3]?.SqlState == "23514", $"both retention months and days refused 23514, got {r[3]?.SqlState} {r[3]?.MessageText}");
        Assert.True(r[4]?.SqlState == "23514", $"review months 61 refused 23514, got {r[4]?.SqlState} {r[4]?.MessageText}");
        Assert.True(r[5] is null, $"control: allowed + staleness + hard stop + reason accepted: {r[5]?.SqlState} {r[5]?.MessageText}");
        Assert.True(r[6] is null, $"control: the other new columns on a draft accepted: {r[6]?.SqlState} {r[6]?.MessageText}");
        Assert.True(r[7]?.SqlState == "WW001", $"a published version's new columns are frozen WW001, got {r[7]?.SqlState} {r[7]?.MessageText}");
    }

    [Fact] // CHECK widenings (each restating the full list): clock subject kind permit (S17i); reminder item type permit_program_review (S18)
    public async Task SAF_R2_WIDEN_GivenCatalog_WhenRead_ThenPermitClockAndReviewReminder()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var clock = await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.work_order_clock') AND conname = 'ck_work_order_clock_subject_kind'");
        foreach (var kind in new[] { "work_order", "calc_run", "review_task", "asset", "location", "permit" }) Assert.Contains($"'{kind}'", clock, StringComparison.Ordinal);
        var reminder = await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.reminder_log') AND conname = 'reminder_log_item_type_check'");
        foreach (var item in new[] { "work_order_permit", "controlled_document", "derived_validity", "timed_entry", "procedure_pin", "permit_program_review" }) Assert.Contains($"'{item}'", reminder, StringComparison.Ordinal);
    }
}
