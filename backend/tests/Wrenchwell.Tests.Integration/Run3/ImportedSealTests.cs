using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 Gate 4, migration M045 (Database Engineer; CSE-13 and CSE-14, treated as Medium by the coordinator: both touch sealed
/// regulated records). At the database floor, as ww_app in the organization's own context:
/// CSE-13 (WOM-44 "imported is read-only"): an imported order is read-only at ANY status, Cancelled included - no UPDATE of the
/// order, even in the transaction that loads it, and no child write once the loading transaction has committed (WW001); M043
/// exception e still lets the loading transaction insert the asset lines and the "Imported total" line; the M042 addendum path
/// (exception a) still records a correction. Control: a manual (non-imported) Cancelled order is not sealed by the database.
/// CSE-14: custom field values (app.custom_field_value, record_type work_order) of a Closed or imported order are sealed with it:
/// INSERT, UPDATE and DELETE raise WW001, and a value cannot be moved onto or off a sealed order. The reopen (order to In progress
/// first) unseals them; the loading transaction of an import may insert them (exception e). Controls: an open order's values
/// insert and update; a value naming no order (polymorphic record_id) is not judged.
/// Committed seed data lives in the organization "m045-seal" only; every probe write is rolled back.
/// </summary>
public sealed class ImportedSealTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code,
                                    status, imported, source, kpi_excluded, sealed_regulated, legacy_number, created_by, updated_by)
        SELECT @o, @w, 'M45-' || substr(md5(random()::text), 1, 10), 'Imported seal probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'routine',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @st, @imp, @src, @kpi, @sr::boolean, @leg::text, @a, @a
        """;

    private const string InsertLine = """
        INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, @asset, @seq, @a, @a)
        """;

    private const string InsertCost = """
        INSERT INTO app.work_order_other_cost (org_id, id, work_order_id, description, category_id, amount_usd, occurred_at, entered_by, created_by, updated_by)
        SELECT @o, uuidv7(), @w, 'Imported total', v.id, 120.00, now() - interval '400 days', @u, @a, @a
        FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'other cost category' AND v.code = 'travel'
        """;

    private const string InsertImportEvent = """
        INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, actor_kind, source, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, NULL, @st, 'import', now() - interval '400 days', @u, 'import', 'import_batch', @a, @a)
        """;

    private const string InsertPart = """
        INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, entered_by, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, 'Bearing 6204', 1, @u, @a, @a)
        """;

    private const string InsertTimeEntry = """
        INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, entered_by, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', 30, now(), @u, @u, @u)
        """;

    private const string InsertAddendum = """
        INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, body, occurred_at, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, 1, 'Probe correction', 'other', 'Probe body', now(), @a, @a)
        """;

    private const string InsertValue = """
        INSERT INTO app.custom_field_value (org_id, id, definition_id, record_type, record_id, value_text, created_by, updated_by)
        VALUES (@o, @id, @d, 'work_order', @r, @v, @a, @a)
        """;

    private const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// Committed: an imported Cancelled order ImportedCancelled and an imported Closed order ImportedClosed (each loaded in the
    /// M043 write order with its asset line and "Imported total" line), a manual order ManualClosed closed by UPDATE carrying the
    /// custom value ClosedValue (definition Field1, written before the close), a manual Cancelled order ManualCancelled, the two
    /// work order custom field definitions Field1 and Field2, and an asset.
    /// </summary>
    private sealed record Seeded(Guid ImportedCancelled, Guid ImportedClosed, Guid ManualClosed, Guid ManualCancelled, Guid ClosedValue, Guid Field1, Guid Field2, Guid Asset, Guid Asset2);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Org? org;
    private static Seeded? seeded;

    private static (string, object?)[] OrderArgs(Org o, Guid w, string status, bool imported, bool? sealedRegulated, string? legacy) =>
        [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("st", status), ("imp", imported), ("src", imported ? "import" : "manual"),
         ("kpi", imported), ("sr", sealedRegulated), ("leg", legacy), ("a", System)];

    private static (string, object?)[] ValueArgs(Org o, Guid id, Guid definition, Guid record, string value) =>
        [("o", o.OrgId), ("id", id), ("d", definition), ("r", record), ("v", value), ("a", System)];

    private static string NewLegacy() => "M45-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>The M043 import write order of one row: the order (Closed with its regulated snapshot, or Cancelled), its asset line
    /// and "Imported total" line, then the import event, inside a row savepoint.</summary>
    private static async Task ImportOneAsync(NpgsqlConnection c, Org o, Guid w, Guid asset, string status)
    {
        await Sql.ExecAsync(c, "SAVEPOINT import_row");
        await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w, status, true, status == "closed" ? false : null, NewLegacy()));
        await Sql.ExecAsync(c, "SAVEPOINT ef_children");
        await Sql.ExecAsync(c, InsertLine, ("o", o.OrgId), ("w", w), ("asset", asset), ("seq", 1), ("a", System));
        await Sql.ExecAsync(c, InsertCost, ("o", o.OrgId), ("w", w), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, "RELEASE SAVEPOINT ef_children");
        await Sql.ExecAsync(c, InsertImportEvent, ("o", o.OrgId), ("w", w), ("st", status), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, "RELEASE SAVEPOINT import_row");
    }

    private async Task<(Org O, Seeded S)> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (org is not null && seeded is not null) return (org, seeded);
            var a = await R2.OrgAsync(fx, "m045-seal");
            var o = new Org(a, await fx.StructureAsync(a));
            var asset = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "M45-" + Guid.NewGuid().ToString("N")[..8]);
            var asset2 = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "M45-" + Guid.NewGuid().ToString("N")[..8]); // a line probe that is not a duplicate
            Guid ic = Guid.CreateVersion7(), icl = Guid.CreateVersion7(), mc = Guid.CreateVersion7(), mx = Guid.CreateVersion7(), v = Guid.CreateVersion7();
            Guid f1 = Guid.Empty, f2 = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                const string Def = """
                    INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by)
                    VALUES (@o, uuidv7(), 'work_order', @l, 'text', @a, @a) RETURNING id
                    """;
                f1 = await Sql.ScalarAsync<Guid>(c, Def, ("o", o.OrgId), ("l", "Seal probe A " + Guid.NewGuid().ToString("N")[..6]), ("a", System));
                f2 = await Sql.ScalarAsync<Guid>(c, Def, ("o", o.OrgId), ("l", "Seal probe B " + Guid.NewGuid().ToString("N")[..6]), ("a", System));
                await ImportOneAsync(c, o, ic, asset, "cancelled");
                await ImportOneAsync(c, o, icl, asset, "closed");
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, mc, "in_progress", false, null, null));
                await Sql.ExecAsync(c, InsertValue, ValueArgs(o, v, f1, mc, "PTW-1"));
                await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', sealed_regulated = false, row_version = row_version + 1 WHERE id = @w", ("w", mc));
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, mx, "in_progress", false, null, null));
                return await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'cancelled', row_version = row_version + 1 WHERE id = @w", ("w", mx));
            }, commit: true);
            org = o;
            seeded = new Seeded(ic, icl, mc, mx, v, f1, f2, asset, asset2);
            return (org, seeded);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    private static void AssertWW001(PostgresException ex, string what) =>
        Assert.True(ex.SqlState == "WW001", $"{what}: expected WW001, got {ex.SqlState} {ex.MessageText}");

    // ---------------------------------------------------------------- CSE-13: imported is read-only at any status

    [Fact] // CSE-13: a committed imported Cancelled order cannot be updated - an office field, a status move, a reopen-like move (WW001)
    public async Task CSE_13_GivenCommittedImportedCancelledOrder_WhenUpdated_ThenWW001()
    {
        var (o, s) = await SeedAsync();
        await fx.AsAppAsync(o.OrgId, async c =>
        {
            (string, object?) W = ("w", s.ImportedCancelled);
            AssertWW001(await Isolated(c, "UPDATE app.work_order SET title = 'Edited history', row_version = row_version + 1 WHERE id = @w", W), "title");
            AssertWW001(await Isolated(c, "UPDATE app.work_order SET status = 'in_progress', row_version = row_version + 1 WHERE id = @w", W), "status move");
            AssertWW001(await Isolated(c, "UPDATE app.work_order SET row_version = row_version + 1 WHERE id = @w", W), "version bump");
            return 0;
        });
    }

    [Fact] // CSE-13: after the loading transaction commits, an imported Cancelled order takes no asset line, cost line, part line or time entry and no line change (WW001); the addendum path (M042 exception a) still records a correction
    public async Task CSE_13_GivenCommittedImportedCancelledOrder_WhenChildrenWritten_ThenWW001_AndAddendumPasses()
    {
        var (o, s) = await SeedAsync();
        var addendum = await fx.AsAppAsync(o.OrgId, async c =>
        {
            (string, object?) O = ("o", o.OrgId), W = ("w", s.ImportedCancelled), U = ("u", o.AdminId), A = ("a", System);
            AssertWW001(await Isolated(c, InsertLine, O, W, ("asset", s.Asset2), ("seq", 2), A), "asset line");
            AssertWW001(await Isolated(c, InsertCost, O, W, U, A), "cost line");
            AssertWW001(await Isolated(c, InsertPart, O, W, U, A), "part line");
            AssertWW001(await Isolated(c, InsertTimeEntry, O, W, ("u", o.TechId)), "time entry");
            AssertWW001(await Isolated(c, "UPDATE app.work_order_asset SET notes = 'late note', row_version = row_version + 1 WHERE work_order_id = @w", W), "line change");
            return await Sql.ExecAsync(c, InsertAddendum, O, W, A);
        });
        Assert.Equal(1, addendum);
    }

    [Theory] // CSE-13 with exception e: in the loading transaction an imported order (Cancelled or Closed) takes its asset and cost lines, but the order row itself is never updated (WW001)
    [InlineData("cancelled")]
    [InlineData("closed")]
    public async Task CSE_13_GivenImportInThisTransaction_WhenLinesThenOrderUpdate_ThenLinesPass_AndOrderUpdateWW001(string status)
    {
        var (o, s) = await SeedAsync();
        var lines = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var w = Guid.CreateVersion7();
            await ImportOneAsync(c, o, w, s.Asset, status); // exception e: the lines pass
            AssertWW001(await Isolated(c, "UPDATE app.work_order SET title = 'Same transaction edit', row_version = row_version + 1 WHERE id = @w", ("w", w)), $"{status} order update");
            return await Sql.ScalarAsync<long>(c, "SELECT (SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w) + (SELECT count(*) FROM app.work_order_other_cost WHERE work_order_id = @w)", ("w", w));
        });
        Assert.Equal(2L, lines);
    }

    [Fact] // negative control: a manual (non-imported) Cancelled order is not sealed by the database - it is updated and takes an asset line
    public async Task CSE_13_GivenManualCancelledOrder_WhenUpdatedOrLineAdded_ThenPasses()
    {
        var (o, s) = await SeedAsync();
        var n = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var x = await Sql.ExecAsync(c, "UPDATE app.work_order SET title = 'Edited after cancel', row_version = row_version + 1 WHERE id = @w", ("w", s.ManualCancelled));
            x += await Sql.ExecAsync(c, InsertLine, ("o", o.OrgId), ("w", s.ManualCancelled), ("asset", s.Asset), ("seq", 1), ("a", System));
            return x;
        });
        Assert.Equal(2, n);
    }

    // ---------------------------------------------------------------- CSE-14: custom field values sealed with the order

    [Fact] // CSE-14: a Closed order's custom values take no INSERT, UPDATE or DELETE (WW001; DELETE answered by the seal before the retention guard); the value is unchanged
    public async Task CSE_14_GivenClosedOrder_WhenCustomValueWritten_ThenWW001()
    {
        var (o, s) = await SeedAsync();
        var same = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var before = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(v)::text FROM app.custom_field_value v WHERE id = @id", ("id", s.ClosedValue));
            AssertWW001(await Isolated(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field2, s.ManualClosed, "PTW-2")), "insert");
            AssertWW001(await Isolated(c, "UPDATE app.custom_field_value SET value_text = 'PTW-9', row_version = row_version + 1 WHERE id = @id", ("id", s.ClosedValue)), "update");
            AssertWW001(await Isolated(c, "DELETE FROM app.custom_field_value WHERE id = @id", ("id", s.ClosedValue)), "delete");
            var after = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(v)::text FROM app.custom_field_value v WHERE id = @id", ("id", s.ClosedValue));
            return before == after;
        });
        Assert.True(same, "the sealed value is unchanged");
    }

    [Fact] // CSE-14: the reopen (order to In progress first) unseals the values: the stored value is updated and a new one inserted
    public async Task CSE_14_GivenClosedOrder_WhenReopenedFirst_ThenCustomValuesWrite()
    {
        var (o, s) = await SeedAsync();
        var n = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var x = await Sql.ExecAsync(c, Reopen, ("w", s.ManualClosed));
            x += await Sql.ExecAsync(c, "UPDATE app.custom_field_value SET value_text = 'PTW-9', row_version = row_version + 1 WHERE id = @id", ("id", s.ClosedValue));
            x += await Sql.ExecAsync(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field2, s.ManualClosed, "PTW-2"));
            return x;
        });
        Assert.Equal(3, n);
    }

    [Fact] // CSE-14 + CSE-13: an imported order's values are sealed at any status after the load (WW001); in the loading transaction a value is inserted (exception e)
    public async Task CSE_14_GivenImportedOrders_WhenCustomValueInserted_ThenSealed_AndLoadingTransactionPasses()
    {
        var (o, s) = await SeedAsync();
        var loaded = await fx.AsAppAsync(o.OrgId, async c =>
        {
            AssertWW001(await Isolated(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field1, s.ImportedCancelled, "PTW-3")), "imported Cancelled");
            AssertWW001(await Isolated(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field1, s.ImportedClosed, "PTW-4")), "imported Closed");
            var w = Guid.CreateVersion7();
            await ImportOneAsync(c, o, w, s.Asset, "cancelled");
            return await Sql.ExecAsync(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field1, w, "PTW-5"));
        });
        Assert.Equal(1, loaded);
    }

    [Fact] // CSE-14: a value cannot be moved onto a Closed order nor off it (record_id is not immutable on this M008 table; both sides are judged)
    public async Task CSE_14_GivenValue_WhenMovedOntoOrOffClosedOrder_ThenWW001()
    {
        var (o, s) = await SeedAsync();
        await fx.AsAppAsync(o.OrgId, async c =>
        {
            Guid open = Guid.CreateVersion7(), v = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, open, "in_progress", false, null, null));
            await Sql.ExecAsync(c, InsertValue, ValueArgs(o, v, s.Field2, open, "PTW-6"));
            AssertWW001(await Isolated(c, "UPDATE app.custom_field_value SET record_id = @r, row_version = row_version + 1 WHERE id = @id", ("r", s.ManualClosed), ("id", v)), "onto");
            AssertWW001(await Isolated(c, "UPDATE app.custom_field_value SET record_id = @r, row_version = row_version + 1 WHERE id = @id", ("r", open), ("id", s.ClosedValue)), "off");
            return 0;
        });
    }

    [Fact] // negative control: an open order's values insert and update; a value naming no work order is not judged by the seal
    public async Task CSE_14_GivenOpenOrder_WhenCustomValueWritten_ThenPasses()
    {
        var (o, s) = await SeedAsync();
        var n = await fx.AsAppAsync(o.OrgId, async c =>
        {
            Guid open = Guid.CreateVersion7(), v = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, open, "in_progress", false, null, null));
            var x = await Sql.ExecAsync(c, InsertValue, ValueArgs(o, v, s.Field1, open, "PTW-7"));
            x += await Sql.ExecAsync(c, "UPDATE app.custom_field_value SET value_text = 'PTW-8', row_version = row_version + 1 WHERE id = @id", ("id", v));
            x += await Sql.ExecAsync(c, InsertValue, ValueArgs(o, Guid.CreateVersion7(), s.Field1, Guid.CreateVersion7(), "PTW-0"));
            return x;
        });
        Assert.Equal(3, n);
    }
}
