using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R7a, migration M043 (Database Engineer; R7a contract forks F128, F129, F130; Functional Spec Work Orders v1
/// sections 4.1, 7.4 and 7.11; Closeout SL1 and 9.2 rule 7). At the database floor, as ww_app: the new work_order columns
/// (the broke-into-schedule override and legacy_number) are isolated by organization (read, insert, update, each with a
/// negative control from the owner's context); legacy_number is unique per organization (the same number in another
/// organization is allowed) and only on an imported order; the import insert path: a Closed order is inserted only by the
/// historical import (WO17, imported with its regulated snapshot), its asset lines and "Imported total" line only in the
/// transaction that loads it, and after that commit the imported order and its children are sealed (the reopen included);
/// a non-import write of a Closed order is refused (WW001). The import transition is recorded as an import; part lines
/// gain the state not_used. Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class ListsImportIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    // an order of organization @o at @site/@loc with every M043-relevant column a parameter
    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code,
                                    status, imported, source, kpi_excluded, sealed_regulated, legacy_number, created_by, updated_by)
        SELECT @o, @w, 'M43-' || substr(md5(random()::text), 1, 10), 'Lists import probe', @site, @loc,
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
        VALUES (@o, uuidv7(), @w, NULL, 'closed', 'import', now() - interval '400 days', @u, @k, 'import_batch', @a, @a)
        """;

    private const string InsertCloseout = """
        INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, verification_mode, state, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, 1, 'routine', @u, now(), 'nothing_found', 'none', 'recorded', @a, @a)
        """;

    private const string InsertPart = """
        INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, 'Bearing 6204', 1, @u, @a, @a)
        """;

    private const string Override = """
        UPDATE app.work_order SET broke_into_schedule = true, broke_in_overridden_by = @u, broke_in_override_reason = 'Pushed this week''s PM back',
               broke_in_overridden_at = now(), row_version = row_version + 1 WHERE id = @w
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
    }

    /// <summary>Committed per organization: an imported Closed order I (legacy number <see cref="Legacy"/>, one asset line, the
    /// "Imported total" line and the import event, all in the loading transaction), an open manual order M with a
    /// broke-in override, and an asset A.</summary>
    private sealed record Seeded(Guid Imported, Guid Manual, Guid Asset);

    // the SAME legacy number in both organizations: allowed (unique per organization only)
    private const string Legacy = "LEGACY-0001";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<string, Seeded> Seeds = [];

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m043-iso-a"), await OrgAsync("m043-iso-b"));

    private static (string, object?)[] OrderArgs(Org o, Guid w, string status, bool imported, string source, bool kpi, bool? sealedRegulated, string? legacy) =>
        [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("st", status), ("imp", imported), ("src", source), ("kpi", kpi),
         ("sr", sealedRegulated), ("leg", legacy), ("a", System)];

    private static (string, object?)[] ImportedArgs(Org o, Guid w, string? legacy) => OrderArgs(o, w, "closed", true, "import", true, false, legacy);

    private static (string, object?)[] ManualArgs(Org o, Guid w, string status = "in_progress", string? legacy = null) =>
        OrderArgs(o, w, status, false, "manual", false, null, legacy);

    /// <summary>The import write order of one row (M043 header): the order, then its asset line and "Imported total" line, then the
    /// import event, each step in its own savepoint like the import's row savepoint and EF's SaveChanges savepoint.</summary>
    private static async Task ImportOneAsync(NpgsqlConnection c, Org o, Guid w, Guid asset, string? legacy)
    {
        await Sql.ExecAsync(c, "SAVEPOINT import_row");
        await Sql.ExecAsync(c, InsertOrder, ImportedArgs(o, w, legacy));
        await Sql.ExecAsync(c, "SAVEPOINT ef_children");
        await Sql.ExecAsync(c, InsertLine, ("o", o.OrgId), ("w", w), ("asset", asset), ("seq", 1), ("a", System));
        await Sql.ExecAsync(c, InsertCost, ("o", o.OrgId), ("w", w), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, "RELEASE SAVEPOINT ef_children");
        await Sql.ExecAsync(c, InsertImportEvent, ("o", o.OrgId), ("w", w), ("u", o.AdminId), ("k", "import"), ("a", System));
        await Sql.ExecAsync(c, "RELEASE SAVEPOINT import_row");
    }

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var asset = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "M43-" + Guid.NewGuid().ToString("N")[..8]);
            Guid imported = Guid.CreateVersion7(), manual = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                await ImportOneAsync(c, o, imported, asset, Legacy);
                await Sql.ExecAsync(c, InsertOrder, ManualArgs(o, manual));
                return await Sql.ExecAsync(c, Override, ("u", o.AdminId), ("w", manual));
            }, commit: true);
            s = new Seeded(imported, manual, asset);
            Seeds[o.O.Org.Code] = s;
            return s;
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

    private static void AssertState(PostgresException ex, string state, string? constraint = null)
    {
        Assert.True(ex.SqlState == state, $"expected {state}, got {ex.SqlState} {ex.MessageText}");
        if (constraint is not null) Assert.Equal(constraint, ex.ConstraintName);
    }

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Fact] // PLT-10 AC1: A's context reads none of B's legacy numbers or overrides (by value and by id), no context reads nothing; control: B reads its own
    public async Task GivenContextA_WhenReadingOrgBNewColumns_ThenNone_AndContextBSeesThem()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(a);
        var s = await SeedAsync(b);
        const string ByLegacy = "SELECT count(*) FROM app.work_order WHERE legacy_number = @l AND org_id = @b";
        const string ById = "SELECT count(*) FROM app.work_order WHERE id = @id AND broke_in_overridden_by IS NOT NULL";

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, ByLegacy, ("l", Legacy), ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, ById, ("id", s.Manual))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE legacy_number IS NOT NULL OR broke_in_overridden_by IS NOT NULL")));
        // A sees exactly its own order with the same legacy number
        Assert.Equal(1L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE legacy_number = @l", ("l", Legacy))));

        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, ByLegacy, ("l", Legacy), ("b", b.OrgId))));
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, ById, ("id", s.Manual))));
    }

    [Fact] // PLT-10 AC1: an imported order for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    public async Task GivenContextA_WhenImportingOrderForOrgB_ThenRaises42501_AndContextBPasses()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var args = ImportedArgs(b, Guid.CreateVersion7(), "LEGACY-X-" + Guid.NewGuid().ToString("N")[..6]);

        AssertState(await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertOrder, args)), PostgresErrorCodes.InsufficientPrivilege);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertOrder, args))); // rolled back
    }

    [Fact] // PLT-10 AC1: A's override aimed at B's open order reaches nothing; control: the same statement from B's context reaches it (rolled back)
    public async Task GivenContextA_WhenOverridingOrgBOrder_ThenZeroRows_AndContextBUpdatesIt()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, Override, ("u", a.AdminId), ("w", s.Manual)), commit: true));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, Override, ("u", b.AdminId), ("w", s.Manual))));
    }

    [Fact] // M043: the overrider is a user of the order's organization (23503 fk_work_order_broke_in_overridden_by); control: B's own user
    public async Task GivenOverride_WhenOverriderIsOrgAUser_ThenRaises23503_AndOwnUserPasses()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        AssertState(await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Override, ("u", a.AdminId), ("w", s.Manual))),
            PostgresErrorCodes.ForeignKeyViolation, "fk_work_order_broke_in_overridden_by");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, Override, ("u", b.AdminId), ("w", s.Manual))));
    }

    // ---------------------------------------------------------------- legacy_number

    [Fact] // F130: legacy_number is unique per organization (23505 ux_work_order_legacy_number); the same number exists in A and B (seed); control: another number inserts
    public async Task GivenLegacyNumberInOrg_WhenImportedAgain_ThenRaises23505_AndOtherOrgAndOtherNumberPass()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(a);
        await SeedAsync(b); // committed with the same legacy number as A: allowed

        await fx.AsAppAsync(a.OrgId, async c =>
        {
            AssertState(await Isolated(c, InsertOrder, ImportedArgs(a, Guid.CreateVersion7(), Legacy)), PostgresErrorCodes.UniqueViolation, "ux_work_order_legacy_number");
            Assert.Equal(1, await Sql.ExecAsync(c, InsertOrder, ImportedArgs(a, Guid.CreateVersion7(), "LEGACY-0002")));
            return 0;
        });
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal(2L, await Sql.ScalarAsync<long>(super, "SELECT count(DISTINCT org_id) FROM app.work_order WHERE legacy_number = @l AND org_id IN (@a, @b)",
                ("l", Legacy), ("a", a.OrgId), ("b", b.OrgId)));
        }

        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE legacy_number = @l", ("l", Legacy))));
    }

    [Fact] // F130: legacy_number only on an imported order (23514 ck_work_order_legacy_number) and never with blanks around it (23514); control: an imported order with a trimmed number
    public async Task GivenLegacyNumber_WhenOnManualOrderOrPadded_ThenRaises23514_AndImportedTrimmedPasses()
    {
        var (a, _) = await OrgsAsync();
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            AssertState(await Isolated(c, InsertOrder, ManualArgs(a, Guid.CreateVersion7(), legacy: "LEGACY-M1")), PostgresErrorCodes.CheckViolation, "ck_work_order_legacy_number");
            AssertState(await Isolated(c, InsertOrder, ImportedArgs(a, Guid.CreateVersion7(), "LEGACY-P1 ")), PostgresErrorCodes.CheckViolation, "work_order_legacy_number_check");
            Assert.Equal(1, await Sql.ExecAsync(c, InsertOrder, ImportedArgs(a, Guid.CreateVersion7(), "LEGACY-P1")));
            return 0;
        });
    }

    // ---------------------------------------------------------------- the broke-in override shape

    [Fact] // F128: by, reason and at are all set or all null, and an override leaves a value (23514 ck_work_order_broke_in_override); control: the full override
    public async Task GivenOverride_WhenPartialOrWithoutValue_ThenRaises23514_AndFullOverridePasses()
    {
        var (a, _) = await OrgsAsync();
        var w = Guid.CreateVersion7();
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertOrder, ManualArgs(a, w));
            (string, object?) U = ("u", a.AdminId), W = ("w", w);
            AssertState(await Isolated(c, "UPDATE app.work_order SET broke_into_schedule = false, broke_in_overridden_by = @u, broke_in_overridden_at = now(), row_version = row_version + 1 WHERE id = @w", U, W),
                PostgresErrorCodes.CheckViolation, "ck_work_order_broke_in_override");
            AssertState(await Isolated(c, "UPDATE app.work_order SET broke_in_overridden_by = @u, broke_in_override_reason = 'r', broke_in_overridden_at = now(), row_version = row_version + 1 WHERE id = @w", U, W),
                PostgresErrorCodes.CheckViolation, "ck_work_order_broke_in_override");
            Assert.Equal(1, await Sql.ExecAsync(c, Override, U, W));
            return 0;
        });
    }

    // ---------------------------------------------------------------- the import insert path

    [Fact] // WO17: a Closed order is never inserted by a non-import write (WW001), an imported one arrives Closed or Cancelled with its regulated snapshot (WW001), and imported = source import with kpi_excluded (23514); control: the import write order passes in one transaction
    public async Task GivenClosedInsert_WhenNotTheImport_ThenRefused_AndImportWriteOrderPasses()
    {
        var (a, _) = await OrgsAsync();
        var s = await SeedAsync(a);
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            AssertState(await Isolated(c, InsertOrder, ManualArgs(a, Guid.CreateVersion7(), "closed")), "WW001");
            AssertState(await Isolated(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "closed", false, "manual", true, false, null)), "WW001");
            AssertState(await Isolated(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "in_progress", true, "import", true, false, null)), "WW001");
            AssertState(await Isolated(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "closed", true, "import", true, null, null)), "WW001");
            AssertState(await Isolated(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "closed", true, "import", false, false, null)), PostgresErrorCodes.CheckViolation, "ck_work_order_imported");
            AssertState(await Isolated(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "in_progress", false, "import", false, null, null)), PostgresErrorCodes.CheckViolation, "ck_work_order_imported");

            // control: the documented write order (order, asset line and Imported total, import event) and a Cancelled import
            var w = Guid.CreateVersion7();
            await ImportOneAsync(c, a, w, s.Asset, "LEGACY-C-" + Guid.NewGuid().ToString("N")[..6]);
            Assert.Equal("closed|True|True|1|1", (await Sql.RowsAsync(c, """
                SELECT status, imported, kpi_excluded, (SELECT count(*) FROM app.work_order_asset x WHERE x.work_order_id = w.id),
                       (SELECT count(*) FROM app.work_order_other_cost x WHERE x.work_order_id = w.id) FROM app.work_order w WHERE id = @w
                """, ("w", w))).Single());
            Assert.Equal(1, await Sql.ExecAsync(c, InsertOrder, OrderArgs(a, Guid.CreateVersion7(), "cancelled", true, "import", true, null, null)));
            return 0;
        });
    }

    [Fact] // WO17 seal: after the loading transaction commits, the imported order takes no asset line, cost line, closeout round or part line and no line change (WW001), and never reopens (WW001); control: a fresh import in this transaction still takes its lines
    public async Task GivenCommittedImport_WhenAddingChildrenOrReopening_ThenWW001_AndLoadingTransactionPasses()
    {
        var (a, _) = await OrgsAsync();
        var s = await SeedAsync(a); // committed in an earlier transaction
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            (string, object?) O = ("o", a.OrgId), W = ("w", s.Imported), U = ("u", a.AdminId), A = ("a", System);
            AssertState(await Isolated(c, InsertLine, O, W, ("asset", s.Asset), ("seq", 2), A), "WW001");
            AssertState(await Isolated(c, InsertCost, O, W, U, A), "WW001");
            AssertState(await Isolated(c, InsertCloseout, O, W, U, A), "WW001");
            AssertState(await Isolated(c, InsertPart, O, ("id", Guid.CreateVersion7()), W, U, A), "WW001");
            AssertState(await Isolated(c, "UPDATE app.work_order_asset SET notes = 'late note', row_version = row_version + 1 WHERE work_order_id = @w", W), "WW001");
            AssertState(await Isolated(c, "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w", W), "WW001");
            AssertState(await Isolated(c, "UPDATE app.work_order SET legacy_number = 'LEGACY-CHANGED', row_version = row_version + 1 WHERE id = @w", W), "WW001");

            // control: an order loaded in THIS transaction takes its lines
            var w2 = Guid.CreateVersion7();
            await ImportOneAsync(c, a, w2, s.Asset, "LEGACY-D-" + Guid.NewGuid().ToString("N")[..6]);
            return 0;
        });
    }

    [Fact] // exception e is import-only: a manual order closed by UPDATE takes no asset line in the closing transaction (WW001), and its override is sealed (WW001); control: the non-imported closed order still reopens
    public async Task GivenManualOrderClosedInThisTransaction_WhenAddingLine_ThenWW001_AndReopenPasses()
    {
        var (a, _) = await OrgsAsync();
        var s = await SeedAsync(a);
        var w = Guid.CreateVersion7();
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertOrder, ManualArgs(a, w));
            await Sql.ExecAsync(c, Override, ("u", a.AdminId), ("w", w));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', sealed_regulated = false, row_version = row_version + 1 WHERE id = @w", ("w", w));
            AssertState(await Isolated(c, InsertLine, ("o", a.OrgId), ("w", w), ("asset", s.Asset), ("seq", 1), ("a", System)), "WW001");
            AssertState(await Isolated(c, "UPDATE app.work_order SET broke_in_override_reason = 'changed', row_version = row_version + 1 WHERE id = @w", ("w", w)), "WW001");
            Assert.Equal(1, await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w", ("w", w)));
            return 0;
        });
    }

    [Fact] // WO17: the import transition is recorded with actor_kind import (23514 ck_work_order_status_event_import); control: the import actor
    public async Task GivenImportTransition_WhenActorIsHuman_ThenRaises23514_AndImportActorPasses()
    {
        var (a, _) = await OrgsAsync();
        var s = await SeedAsync(a);
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            (string, object?) O = ("o", a.OrgId), W = ("w", s.Imported), U = ("u", a.AdminId), A = ("a", System);
            AssertState(await Isolated(c, InsertImportEvent, O, W, U, ("k", "human"), A), PostgresErrorCodes.CheckViolation, "ck_work_order_status_event_import");
            Assert.Equal(1, await Sql.ExecAsync(c, InsertImportEvent, O, W, U, ("k", "import"), A));
            return 0;
        });
    }

    // ---------------------------------------------------------------- part line not_used (F129)

    [Fact] // F129: a planned line of an open order may become not_used; an unknown state is 23514; once the order is closed the line is sealed (WW001)
    public async Task GivenPlannedPartLine_WhenReleased_ThenNotUsed_AndUnknownStateAndClosedOrderRefused()
    {
        var (a, _) = await OrgsAsync();
        Guid w = Guid.CreateVersion7(), p = Guid.CreateVersion7();
        await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertOrder, ManualArgs(a, w));
            await Sql.ExecAsync(c, InsertPart, ("o", a.OrgId), ("id", p), ("w", w), ("u", a.AdminId), ("a", System));
            AssertState(await Isolated(c, "UPDATE app.work_order_part_line SET state = 'lost', row_version = row_version + 1 WHERE id = @p", ("p", p)), // Run 5 R1 disclosed edit (K186): M060 makes 'returned' a valid state; an unknown state is still refused
                PostgresErrorCodes.CheckViolation, "work_order_part_line_state_check");
            Assert.Equal(1, await Sql.ExecAsync(c, "UPDATE app.work_order_part_line SET state = 'not_used', row_version = row_version + 1 WHERE id = @p", ("p", p)));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', sealed_regulated = false, row_version = row_version + 1 WHERE id = @w", ("w", w));
            AssertState(await Isolated(c, "UPDATE app.work_order_part_line SET state = 'used', row_version = row_version + 1 WHERE id = @p", ("p", p)), "WW001");
            return 0;
        });
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M043 catalog: the insert guard trigger, the partial unique index, the validated checks and key, the import template kind and its seeded row
    public async Task GivenM043_WhenReadingCatalog_ThenObjectsAsDesigned()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("BEFORE INSERT", await Sql.ScalarAsync<string>(c, """
            SELECT action_timing || ' ' || string_agg(event_manipulation, ',') FROM information_schema.triggers
            WHERE event_object_schema = 'app' AND event_object_table = 'work_order' AND trigger_name = 'tg_work_order_insert_guard' GROUP BY action_timing
            """));
        Assert.Contains("WHERE (legacy_number IS NOT NULL)", await Sql.ScalarAsync<string>(c, "SELECT pg_get_indexdef('app.ux_work_order_legacy_number'::regclass)"));
        Assert.Contains("UNIQUE", await Sql.ScalarAsync<string>(c, "SELECT pg_get_indexdef('app.ux_work_order_legacy_number'::regclass)"));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM pg_constraint WHERE NOT convalidated AND conname IN ('ck_work_order_broke_in_override','fk_work_order_broke_in_overridden_by',
              'ck_work_order_legacy_number','ck_work_order_imported','ck_work_order_status_event_import','work_order_part_line_state_check')
            """));
        Assert.Equal(6L, await Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM pg_constraint WHERE conname IN ('ck_work_order_broke_in_override','fk_work_order_broke_in_overridden_by',
              'ck_work_order_legacy_number','ck_work_order_imported','ck_work_order_status_event_import','work_order_part_line_state_check')
            """));
        Assert.Contains("work_orders", await Sql.ScalarAsync<string>(c, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'import_template_target_kind_check'"));
        Assert.Contains("not_used", await Sql.ScalarAsync<string>(c, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'work_order_part_line_state_check'"));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM platform.import_template WHERE target_kind = 'work_orders' AND version = 1"));
    }
}
