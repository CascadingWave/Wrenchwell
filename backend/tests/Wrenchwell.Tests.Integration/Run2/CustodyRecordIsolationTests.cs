using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round E, AST-30 / INV-29 custody, migration M028 (Database Engineer). app.custody_record at the database floor: as
/// ww_app with organization A's context, organization B's records cannot be read, inserted or updated (PLT-10, Stack Rules
/// section 2), each refusal paired with a negative control proving the same probe reaches the row from B's own context.
/// Also: no DELETE for ww_app and tg_reject_delete for every role; tg_custody_returned_freeze (a returned record is frozen,
/// an open one changes only in the allowed columns); ux_custody_open_asset (one open record per asset, a new one after
/// return); the CHECKs; the EF mapping and asset_class.is_portable; and the F16 release upgrade that gives existing
/// organizations' baseline roles the custody grants. Each test uses organizations of its own (synthetic data only).
/// </summary>
public sealed class CustodyRecordIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    private const string Insert = """
        INSERT INTO app.custody_record (org_id, id, asset_id, holder_user_id, checked_out_by, site_id, location_out_id, checked_out_at,
                                        due_back_at, condition_out, created_by, updated_by)
        VALUES (@o, uuidv7(), @asset, @holder, @by, @site, @loc, now(), now() + interval '1 day', 'good', @a, @a)
        """;

    private const string CheckIn = """
        UPDATE app.custody_record SET status = 'returned', checked_in_at = now(), checked_in_by = @by, condition_in = 'fair',
               row_version = row_version + 1 WHERE id = @id
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S);

    private sealed record Seeded(Guid OrgId, Guid AssetId, Guid RecordId);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];

    private async Task<Org> OrgAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Orgs.TryGetValue(key, out var o)) return o;
            var a = await R2.OrgAsync(fx, key);
            o = new Org(a, await fx.StructureAsync(a));
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m028-iso-a"), await OrgAsync("m028-iso-b"));

    private (string, object?)[] Args(Org o, Guid asset) =>
        [("o", o.O.Org.OrgId), ("asset", asset), ("holder", o.O.Org.TechId), ("by", o.O.Org.AdminId), ("site", o.O.Org.SiteId), ("loc", o.S.Room1), ("a", System)];

    /// <summary>A fresh asset in the organization with one open custody record (committed, from the organization's own context).</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        var asset = await fx.AssetAsync(o.O.Org.OrgId, o.S.PumpClass, o.S.Room1, "CUS-" + Guid.CreateVersion7().ToString("N")[^8..]);
        var id = await fx.AsAppAsync(o.O.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, Insert + " RETURNING id", Args(o, asset)), commit: true);
        return new Seeded(o.O.Org.OrgId, asset, id);
    }

    private async Task<string> SuperRowAsync(Guid id)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return (await Sql.RowsAsync(super, "SELECT status, due_back_at = checked_out_at + interval '1 day', row_version FROM app.custody_record WHERE id = @id", ("id", id))).Single();
    }

    // ---------------------------------------------------------------- read

    [Fact] // PLT-10 AC1 / spec 11 item 5: A cannot read B's record (by id, by asset, by org); no context sees nothing; control: B's own context reads it
    public async Task GivenContextA_WhenReadingOrgBRecord_ThenNoRow_AndContextBSeesIt()
    {
        var (a, b) = await OrgsAsync();
        var rec = await SeedAsync(b);
        const string ById = "SELECT count(*) FROM app.custody_record WHERE id = @id";
        const string ByAsset = "SELECT count(*) FROM app.custody_record WHERE asset_id = @asset";

        var (aById, aByAsset, aByOrg) = await fx.AsAppAsync(a.O.Org.OrgId, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", rec.RecordId)),
            await Sql.ScalarAsync<long>(c, ByAsset, ("asset", rec.AssetId)),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.custody_record WHERE org_id = @b", ("b", rec.OrgId))));
        Assert.Equal(0, aById);
        Assert.Equal(0, aByAsset);
        Assert.Equal(0, aByOrg);
        Assert.Equal(0, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.custody_record")));

        // negative control: the identical probes find the row from B's own context (the zeros above are RLS, not a bad probe)
        var (bById, bByAsset) = await fx.AsAppAsync(rec.OrgId, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", rec.RecordId)),
            await Sql.ScalarAsync<long>(c, ByAsset, ("asset", rec.AssetId))));
        Assert.Equal(1, bById);
        Assert.Equal(1, bByAsset);
    }

    // ---------------------------------------------------------------- insert

    [Fact] // PLT-10 AC1: a record for B inserted under A's context raises 42501; control: the identical insert under B's context succeeds (rolled back)
    public async Task GivenContextA_WhenInsertingRecordForOrgB_ThenRaises42501_AndContextBCanInsertIt()
    {
        var (a, b) = await OrgsAsync();
        var asset = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-INS-" + Guid.CreateVersion7().ToString("N")[^6..]);

        var ex = await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.RaisesAsync(c, Insert, Args(b, asset)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        Assert.Equal(1, await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.ExecAsync(c, Insert, Args(b, asset))));

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a", ("a", asset)));
    }

    [Fact] // spec 4.2 item 5: foreign keys stay within the organization: B's asset or B's user in A's record is refused (23503); control: A's own ids insert
    public async Task GivenContextA_WhenRecordReferencesOrgBAssetOrUser_ThenForeignKeyRefuses()
    {
        var (a, b) = await OrgsAsync();
        var bAsset = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-FK-" + Guid.CreateVersion7().ToString("N")[^6..]);
        var aAsset = await fx.AssetAsync(a.O.Org.OrgId, a.S.PumpClass, a.S.Room1, "CUS-FK-" + Guid.CreateVersion7().ToString("N")[^6..]);

        var foreignAsset = await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.RaisesAsync(c, Insert, Args(a, bAsset)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreignAsset.SqlState);
        (string, object?)[] foreignHolder = [.. Args(a, aAsset).Select(p => p.Item1 == "holder" ? ("holder", (object?)b.O.Org.TechId) : p)];
        var holder = await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.RaisesAsync(c, Insert, foreignHolder));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, holder.SqlState);

        Assert.Equal(1, await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ExecAsync(c, Insert, Args(a, aAsset)))); // control (rolled back)
    }

    // ---------------------------------------------------------------- update

    [Fact] // PLT-10 AC1: A's UPDATE aimed at B's record (due date, check-in) changes nothing; control: the same UPDATE from B's context changes it (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBRecord_ThenZeroRows_AndContextBCanUpdateIt()
    {
        var (a, b) = await OrgsAsync();
        var rec = await SeedAsync(b);
        const string MoveDue = "UPDATE app.custody_record SET due_back_at = due_back_at + interval '1 day', row_version = row_version + 1 WHERE id = @id";
        var before = await SuperRowAsync(rec.RecordId);

        Assert.Equal(0, await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ExecAsync(c, MoveDue, ("id", rec.RecordId)), commit: true));
        Assert.Equal(0, await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ExecAsync(c, CheckIn, ("id", rec.RecordId), ("by", a.O.Org.AdminId)), commit: true));
        Assert.Equal(before, await SuperRowAsync(rec.RecordId));

        Assert.Equal(1, await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.ExecAsync(c, MoveDue, ("id", rec.RecordId))));
        Assert.Equal(before, await SuperRowAsync(rec.RecordId)); // rolled back
        Assert.Equal("out|True|1", before);
    }

    // ---------------------------------------------------------------- no delete

    [Fact] // M028: ww_app cannot DELETE even its own record (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the row is visible to the same context
    public async Task GivenOwnRecord_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, b) = await OrgsAsync();
        var rec = await SeedAsync(b);

        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.custody_record WHERE id = @id", ("id", rec.RecordId))));
        var ex = await fx.AsAppAsync(rec.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.custody_record WHERE id = @id", ("id", rec.RecordId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(super, "DELETE FROM app.custody_record WHERE id = @id", ("id", rec.RecordId));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.custody_record WHERE id = @id", ("id", rec.RecordId)));
    }

    // ---------------------------------------------------------------- freeze trigger

    [Fact] // spec 4.3 / 11 item 2: after check-in any update of the record fails at the database (WW001), for ww_app and for a role that bypasses RLS
    public async Task GivenReturnedRecord_WhenAnyColumnIsUpdated_ThenFreezeRefuses()
    {
        var (_, b) = await OrgsAsync();
        var rec = await SeedAsync(b);
        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, CheckIn, ("id", rec.RecordId), ("by", b.O.Org.AdminId)), commit: true));
        Assert.StartsWith("returned|", await SuperRowAsync(rec.RecordId), StringComparison.Ordinal);

        foreach (var set in new[]
        {
            "due_back_at = due_back_at + interval '1 day'", "condition_in = 'damaged'", "condition_in_note = 'late note'", "return_reason = 'rewrite'",
            "status = 'out', checked_in_at = NULL, checked_in_by = NULL, condition_in = NULL", "overdue_flagged_at = now()", "updated_at = now()",
        })
        {
            var ex = await fx.AsAppAsync(rec.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.custody_record SET {set}, row_version = row_version + 1 WHERE id = @id", ("id", rec.RecordId)));
            Assert.True(ex.SqlState == "WW001", $"{set}: expected WW001, got {ex.SqlState}");
        }

        await using var super = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(super, "UPDATE app.custody_record SET condition_in = 'good', row_version = row_version + 1 WHERE id = @id", ("id", rec.RecordId));
        Assert.Equal("WW001", trig.SqlState);
    }

    [Fact] // spec 4.3: while out, only the due date, the overdue bookkeeping and the check-in may change; the check-out facts are refused (WW003)
    public async Task GivenOpenRecord_WhenCheckOutFactsChange_ThenRefused_AndAllowedColumnsChange()
    {
        var (_, b) = await OrgsAsync();
        var rec = await SeedAsync(b);
        var other = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-FRZ-" + Guid.CreateVersion7().ToString("N")[^6..]);

        foreach (var (set, p) in new (string, (string, object?)[])[]
        {
            ("holder_user_id = @v", [("v", b.O.Org.AdminId)]), ("checked_out_by = @v", [("v", b.O.Org.TechId)]), ("asset_id = @v", [("v", other)]),
            ("location_out_id = @v", [("v", b.S.Room2)]), ("checked_out_at = checked_out_at - interval '1 hour'", []), ("condition_out = 'worn'", []),
            ("condition_out_note = 'edited'", []), ("device_id = 'tablet-9'", []), ("client_time = now()", []),
        })
        {
            var ex = await fx.AsAppAsync(rec.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.custody_record SET {set}, row_version = row_version + 1 WHERE id = @id", [.. p, ("id", rec.RecordId)]));
            Assert.True(ex.SqlState == "WW003", $"{set}: expected WW003, got {ex.SqlState}");
        }

        // controls: the allowed columns change (each rolled back), and the transition to returned succeeds
        foreach (var set in new[]
        {
            "due_back_at = due_back_at + interval '2 days'", "overdue_flagged_at = now()", "overdue_flagged_at = NULL",
            "last_overdue_notice_on = current_date", "escalated_at = now()",
        })
        {
            Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, $"UPDATE app.custody_record SET {set}, row_version = row_version + 1 WHERE id = @id", ("id", rec.RecordId))));
        }

        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, """
            UPDATE app.custody_record SET status = 'returned', checked_in_at = now(), checked_in_by = @by, condition_in = 'damaged',
                   condition_in_note = 'Cracked case', return_reason = 'Administrator check-in', row_version = row_version + 1 WHERE id = @id
            """, ("id", rec.RecordId), ("by", b.O.Org.AdminId))));
        Assert.Equal("out|True|1", await SuperRowAsync(rec.RecordId)); // all rolled back
    }

    // ---------------------------------------------------------------- one open record per asset

    [Fact] // spec 4.2 item 1 / 11 item 1: a second open record for the asset raises 23505 ux_custody_open_asset; after check-in a new record inserts; another asset is not affected
    public async Task GivenOpenRecord_WhenSecondCheckOut_ThenRaises23505_AndAfterReturnANewOneInserts()
    {
        var (_, b) = await OrgsAsync();
        var rec = await SeedAsync(b);

        var ex = await fx.AsAppAsync(rec.OrgId, c => Sql.RaisesAsync(c, Insert, Args(b, rec.AssetId)));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_custody_open_asset", ex.ConstraintName);

        // control: a different asset checks out while this one is out (rolled back)
        var other = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-UX-" + Guid.CreateVersion7().ToString("N")[^6..]);
        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, Insert, Args(b, other))));

        // after the check-in the same asset checks out again (committed: two records of the asset, one returned, one out)
        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, CheckIn, ("id", rec.RecordId), ("by", b.O.Org.AdminId)), commit: true));
        Assert.Equal(1, await fx.AsAppAsync(rec.OrgId, c => Sql.ExecAsync(c, Insert, Args(b, rec.AssetId)), commit: true));
        var states = await fx.AsAppAsync(rec.OrgId, c => Sql.RowsAsync(c, "SELECT status FROM app.custody_record WHERE asset_id = @a ORDER BY status", ("a", rec.AssetId)));
        Assert.Equal(["out", "returned"], states);
    }

    [Fact] // M028 under concurrency: two transactions check out the same asset at once; one commits, the other gets 23505 ux_custody_open_asset
    public async Task GivenTwoConcurrentCheckOuts_WhenBothInsert_ThenOneCommitsAndTheOtherRaises23505()
    {
        var (_, b) = await OrgsAsync();
        var asset = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-CC-" + Guid.CreateVersion7().ToString("N")[^6..]);
        await using var c1 = await fx.OpenAsync(DbRole.App);
        await using var c2 = await fx.OpenAsync(DbRole.App);
        await using var t1 = await c1.BeginTransactionAsync();
        await using var t2 = await c2.BeginTransactionAsync();
        foreach (var c in new[] { c1, c2 }) await Sql.ExecAsync(c, "SELECT set_config('app.org_id', @o, true)", ("o", b.O.Org.OrgId.ToString()));

        Assert.Equal(1, await Sql.ExecAsync(c1, Insert, Args(b, asset)));
        var second = Sql.RaisesAsync(c2, Insert, Args(b, asset)); // blocks on the first transaction's index entry
        await Task.Delay(200);
        await t1.CommitAsync();
        var ex = await second;
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_custody_open_asset", ex.ConstraintName);
        await t2.RollbackAsync();

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a AND status = 'out'", ("a", asset)));
    }

    // ---------------------------------------------------------------- checks

    [Fact] // spec 4.2 items 2 and 3: due after check-out; returned needs the check-in fields, out forbids them; status and condition bounded (23514)
    public async Task GivenInvalidRecord_WhenInserted_ThenCheckRefuses()
    {
        var (_, b) = await OrgsAsync();
        var asset = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-CK-" + Guid.CreateVersion7().ToString("N")[^6..]);
        const string Raw = """
            INSERT INTO app.custody_record (org_id, id, asset_id, holder_user_id, checked_out_by, site_id, location_out_id, checked_out_at,
                                            due_back_at, condition_out, status, checked_in_at, checked_in_by, condition_in, return_reason, created_by, updated_by)
            VALUES (@o, uuidv7(), @asset, @holder, @by, @site, @loc, now(), {0}, {1}, {2}, {3}, {4}, {5}, {6}, @a, @a)
            """;
        var cases = new (string Name, string Sql, string Constraint)[]
        {
            ("due equal to out", string.Format(Raw, "now()", "'good'", "'out'", "NULL", "NULL", "NULL", "NULL"), "ck_custody_record_due_after_out"),
            ("due before out", string.Format(Raw, "now() - interval '1 hour'", "'good'", "'out'", "NULL", "NULL", "NULL", "NULL"), "ck_custody_record_due_after_out"),
            ("returned without check-in", string.Format(Raw, "now() + interval '1 day'", "'good'", "'returned'", "NULL", "NULL", "NULL", "NULL"), "ck_custody_record_check_in_complete"),
            ("returned without condition", string.Format(Raw, "now() + interval '1 day'", "'good'", "'returned'", "now()", "@by", "NULL", "NULL"), "ck_custody_record_check_in_complete"),
            ("out with check-in", string.Format(Raw, "now() + interval '1 day'", "'good'", "'out'", "now()", "@by", "'good'", "NULL"), "ck_custody_record_check_in_complete"),
            ("out with return reason", string.Format(Raw, "now() + interval '1 day'", "'good'", "'out'", "NULL", "NULL", "NULL", "'why'"), "ck_custody_record_check_in_complete"),
            ("check-in before out", string.Format(Raw, "now() + interval '1 day'", "'good'", "'returned'", "now() - interval '1 day'", "@by", "'good'", "NULL"), "ck_custody_record_in_after_out"),
            ("unknown status", string.Format(Raw, "now() + interval '1 day'", "'good'", "'lost'", "NULL", "NULL", "NULL", "NULL"), "ck_custody_record_check_in_complete"), // checks run in name order; ck_ sorts first
            ("empty condition", string.Format(Raw, "now() + interval '1 day'", "''", "'out'", "NULL", "NULL", "NULL", "NULL"), "custody_record_condition_out_check"),
        };
        foreach (var (name, sql, constraint) in cases)
        {
            var ex = await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.RaisesAsync(c, sql, Args(b, asset)));
            Assert.True(ex.SqlState == PostgresErrorCodes.CheckViolation && ex.ConstraintName == constraint, $"{name}: got {ex.SqlState} {ex.ConstraintName}");
        }

        // control: a complete returned record (a historical entry) inserts (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.ExecAsync(c,
            string.Format(Raw, "now() + interval '1 day'", "'good'", "'returned'", "now()", "@by", "'worn'", "'Administrator check-in'"), Args(b, asset))));
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M028: ENABLE + FORCE, ww_tenant_isolation, ww_app SELECT/INSERT/UPDATE and no DELETE/TRUNCATE; triggers; partial unique index; is_portable default false
    public async Task GivenM028_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndIndexesAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = (await Sql.RowsAsync(owner, """
            SELECT c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname, ',' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT string_agg(tgname, ',' ORDER BY tgname) FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal),
                   (SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid WHERE i.indrelid = c.oid AND ic.relname = 'ux_custody_open_asset')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = 'custody_record'
            """)).Single();
        Assert.Equal("True|True|ww_tenant_isolation|True|True|True|False|False|"
            + "tg_bump_row_version,tg_custody_returned_freeze,tg_immutable_keys,tg_reject_delete,tg_reject_truncate|"
            + "CREATE UNIQUE INDEX ux_custody_open_asset ON app.custody_record USING btree (org_id, asset_id) WHERE (status = 'out'::text)", row);

        var indexes = await Sql.RowsAsync(owner, "SELECT indexname FROM pg_indexes WHERE schemaname = 'app' AND tablename = 'custody_record' ORDER BY 1");
        Assert.Contains("ix_custody_record_status_due", indexes);
        Assert.Contains("ix_custody_record_holder", indexes);

        var portable = (await Sql.RowsAsync(owner, """
            SELECT data_type, is_nullable, column_default FROM information_schema.columns
            WHERE table_schema = 'app' AND table_name = 'asset_class' AND column_name = 'is_portable'
            """)).Single();
        Assert.Equal("boolean|NO|false", portable);

        // the record type is registered (retention-governed, follows the asset, no purge)
        var type = (await Sql.RowsAsync(owner, """
            SELECT r.owning_module, r.trigger_event, r.retention_governed, r.purge_supported, p.code, r.follows_column
            FROM rules.record_type r JOIN rules.record_type p ON p.id = r.follows_record_type_id WHERE r.code = 'custody_record'
            """)).Single();
        Assert.Equal("assets|created|True|False|asset|asset_id", type);
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M028: CustodyRecord and AssetClass.IsPortable round-trip through the EF mapping; A's scope sees none of B's records
    public async Task GivenEfScope_WhenWritingAndReadingCustody_ThenItRoundTrips_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var asset = await fx.AssetAsync(b.O.Org.OrgId, b.S.PumpClass, b.S.Room1, "CUS-EF-" + Guid.CreateVersion7().ToString("N")[^6..]);
        var id = Guid.CreateVersion7();
        var outAt = DateTimeOffset.UtcNow;
        await fx.RunAsync(b.O.Org.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<CustodyRecord>().Add(new CustodyRecord
            {
                OrgId = b.O.Org.OrgId, Id = id, AssetId = asset, HolderUserId = b.O.Org.TechId, CheckedOutBy = b.O.Org.TechId, SiteId = b.O.Org.SiteId,
                LocationOutId = b.S.Room1, CheckedOutAt = outAt, DueBackAt = outAt.AddHours(24), ConditionOut = "good", ConditionOutNote = "Charger included",
                DeviceId = "phone-1", ClientTime = outAt.AddSeconds(-3),
            });
            var cls = await db.Set<AssetClass>().SingleAsync(c => c.Id == b.S.PumpClass);
            Assert.False(cls.IsPortable);
            cls.IsPortable = true;
            await db.SaveChangesAsync();
            return true;
        });

        await fx.RunAsync(b.O.Org.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var r = await db.Set<CustodyRecord>().SingleAsync(x => x.Id == id);
            r.OverdueFlaggedAt = DateTimeOffset.UtcNow;
            r.LastOverdueNoticeOn = new DateOnly(2026, 11, 2);
            await db.SaveChangesAsync();
            r.Status = CustodyRecord.StatusReturned;
            r.CheckedInAt = DateTimeOffset.UtcNow;
            r.CheckedInBy = b.O.Org.AdminId;
            r.ConditionIn = "worn";
            r.ReturnReason = "Administrator check-in";
            await db.SaveChangesAsync();
            return true;
        });

        var (rec, portable) = await fx.RunAsync(b.O.Org.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<CustodyRecord>().AsNoTracking().SingleAsync(x => x.Id == id),
                    await db.Set<AssetClass>().AsNoTracking().Where(c => c.Id == b.S.PumpClass).Select(c => c.IsPortable).SingleAsync());
        });
        Assert.Equal(CustodyRecord.StatusReturned, rec.Status);
        Assert.Equal(3, rec.RowVersion);
        Assert.Equal("worn", rec.ConditionIn);
        Assert.Equal(new DateOnly(2026, 11, 2), rec.LastOverdueNoticeOn);
        Assert.Equal(outAt.ToUnixTimeMilliseconds(), rec.CheckedOutAt.ToUnixTimeMilliseconds());
        Assert.Equal("phone-1", rec.DeviceId);
        Assert.True(portable);

        // the EF write of a returned record is refused like any other (the freeze sits under the mapping)
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => fx.RunAsync(b.O.Org.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var r = await db.Set<CustodyRecord>().SingleAsync(x => x.Id == id);
            r.ConditionInNote = "late edit";
            await db.SaveChangesAsync();
            return true;
        }));
        Assert.Equal("WW001", (refused.InnerException as PostgresException)?.SqlState);

        var fromA = await fx.RunAsync(a.O.Org.OrgId, sp => sp.GetRequiredService<AppDbContext>().Set<CustodyRecord>().AsNoTracking().CountAsync(x => x.Id == id || x.AssetId == asset));
        Assert.Equal(0, fromA);

        await fx.RunAsync(b.O.Org.OrgId, async sp => // leave the shared Pump class as the other tests expect it
        {
            var db = sp.GetRequiredService<AppDbContext>();
            (await db.Set<AssetClass>().SingleAsync(c => c.Id == b.S.PumpClass)).IsPortable = false;
            await db.SaveChangesAsync();
            return true;
        });
    }

    // ---------------------------------------------------------------- F16 release upgrade of existing organizations

    private const string CustodyGrants = """
        SELECT r.name || ':' || string_agg(p.action, ',' ORDER BY p.action)
        FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL
        JOIN platform.permission p ON p.id = rp.permission_id AND p.area = 'custody'
        GROUP BY r.name ORDER BY r.name
        """;

    private static readonly string[] ExpectedGrants =
    [
        "Administrator:administer,approve,close,create,edit,export,sign,view",
        "Planner/Scheduler:create,edit,view",
        "Read-only/Auditor:view",
        "Supervisor/Approver:administer,create,edit,view",
        "Technician:create,view",
    ];

    [Fact] // spec 4.7: a newly provisioned organization's baseline roles hold the custody defaults (DRV, Storeroom and Requester none) and the Custody condition list
    public async Task GivenNewOrganization_WhenProvisioned_ThenBaselineRolesHoldCustodyDefaults_AndConditionListExists()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(ExpectedGrants, await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.RowsAsync(c, CustodyGrants)));
        var list = await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT l.kind || ':' || string_agg(v.code, ',' ORDER BY v.sort_order) FROM app.config_list l JOIN app.config_list_value v ON v.list_id = l.id
            WHERE l.owning_area = 'custody' AND l.name_normalized = 'custody condition' GROUP BY l.kind
            """));
        Assert.Equal(["reason:good,fair,worn,damaged"], list);
        Assert.Equal(0, await fx.RunAsync(b.O.Org.OrgId, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
    }

    [Fact] // F16: an organization provisioned before M028's grants gets them from the upgrade step; a custom role and an administrator's removal are untouched; a second run changes nothing
    public async Task GivenOrganizationWithoutCustodyGrants_WhenUpgradeRuns_ThenBaselineRolesGetThem_CustomRoleUntouched_AndSecondRunIsNoOp()
    {
        var o = await R2.OrgAsync(fx, "m028-upgrade");
        var org = o.Org.OrgId;

        // a custom role holding an assets permission (no custody), and the Storeroom role's custody state is "never held"
        var custom = await fx.AsAppAsync(org, async c =>
        {
            var id = await Sql.ScalarAsync<Guid>(c, "INSERT INTO app.role (org_id, id, name, baseline, created_by, updated_by) VALUES (@o, uuidv7(), 'Tool crib clerk', false, @a, @a) RETURNING id",
                ("o", org), ("a", System));
            await Sql.ExecAsync(c, """
                INSERT INTO app.role_permission (org_id, id, role_id, permission_id, granted_by, created_by, updated_by)
                SELECT @o, uuidv7(), @r, p.id, @a, @a, @a FROM platform.permission p WHERE p.area = 'assets' AND p.action = 'view'
                """, ("o", org), ("r", id), ("a", System));
            return id;
        }, commit: true);

        // simulate an organization provisioned before the custody area: remove its custody grants and the Custody condition list
        // as the superuser with triggers off (test setup only; the product never deletes these rows)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, "DELETE FROM app.role_permission rp USING platform.permission p WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area = 'custody'", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.config_list_value v USING app.config_list l WHERE v.org_id = @o AND l.id = v.list_id AND l.owning_area = 'custody'", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.config_list WHERE org_id = @o AND owning_area = 'custody'", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, CustodyGrants)));
        var auditBefore = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'"));

        var added = await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());
        Assert.Equal(8 + 3 + 1 + 4 + 2, added);
        Assert.Equal(ExpectedGrants, await fx.AsAppAsync(org, c => Sql.RowsAsync(c, CustodyGrants)));
        Assert.Equal(1, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.config_list WHERE owning_area = 'custody' AND name_normalized = 'custody condition'")));
        Assert.Equal(auditBefore + 5, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'")));
        var grantedBy = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT DISTINCT rp.granted_by::text FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area = 'custody'
            """));
        Assert.Equal([System.ToString()], grantedBy);

        // the custom role is untouched: still exactly its one assets grant
        Assert.Equal(["assets.view"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.area || '.' || p.action FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE rp.role_id = @r
            """, ("r", custom))));

        // an administrator ends the Technician's custody grants (dated, never deleted): the upgrade does not give them back
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.role_permission rp SET effective_to = now(), row_version = rp.row_version + 1
            FROM platform.permission p, app.role r
            WHERE p.id = rp.permission_id AND p.area = 'custody' AND r.id = rp.role_id AND r.name = 'Technician' AND rp.effective_to IS NULL
            """), commit: true);

        // second run (and a third through the provisioning entry point): nothing added, nothing removed, no audit
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
        await fx.RunAsync(org, async sp => { await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("ignored"); return true; });
        Assert.Equal(ExpectedGrants.Where(g => !g.StartsWith("Technician:", StringComparison.Ordinal)), await fx.AsAppAsync(org, c => Sql.RowsAsync(c, CustodyGrants)));
        Assert.Equal(auditBefore + 5, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'")));
        Assert.Equal(4, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id WHERE l.owning_area = 'custody'
            """)));
    }
}
