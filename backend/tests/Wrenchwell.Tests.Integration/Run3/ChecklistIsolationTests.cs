using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R4a, migration M037 (Database Engineer; R4a contract forks F54, F55, F58; Functional Spec Checklists v1
/// sections 3, 4.1, 5, 8 (definitions), 9). At the database floor, for the twelve new tables: as ww_app with organization
/// A's context, B's rows cannot be read, inserted or updated, each refusal paired with a negative control from B's own
/// context; foreign keys stay inside the organization; RLS, grants and triggers as designed; DELETE refused for ww_app
/// (42501) and by tg_reject_delete for every role (WW002). A published template version and its steps and safety items are
/// frozen (WW001); one open draft per template. An inspection record's content is frozen; the only change is the supersede
/// link (IN2), a superseded record never changes, readings are insert-only. Work order steps (and safety items, origin
/// steps, inspection records) are sealed when the order is closed (WW001); a step's snapshot is immutable (WW003) and its
/// result never returns to pending. Every UPDATE must bump row_version by one (40001 otherwise). Seeds: the PPE item and
/// Signature meaning lists, the Meter unit list (REUSE), the retention record types and the notification types.
/// Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class ChecklistIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
    [
        "checklist_template", "checklist_template_attachment", "checklist_template_safety_item", "checklist_template_step",
        "checklist_template_version", "inspection_reading", "inspection_record", "permit_template", "work_order_origin_step",
        "work_order_safety_item", "work_order_step", "work_order_template",
    ];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'CHK-' || substr(md5(random()::text), 1, 10), 'Checklist probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'inspection'),
               'regulated_inspection',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertLine = """
        INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, equipment_identifier, created_by, updated_by)
        VALUES (@o, @l, @w, @asset, 1, 'TAG-1', @a, @a)
        """;

    private const string InsertStep = """
        INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, unit_id, min_value, max_value, created_by, updated_by)
        VALUES (@o, @id, @v, @seq, @type, @label, @unit, @min, @max, @a, @a)
        """;

    private const string InsertWorkStep = """
        INSERT INTO app.work_order_step (org_id, id, work_order_id, work_order_asset_id, sequence, source_template_id, source_version_id, source_step_id,
                                         step_type, label, unit_id, min_value, max_value, created_by, updated_by)
        SELECT @o, @id, @w, @l, s.sequence, v.template_id, v.id, s.id, s.step_type, s.label, s.unit_id, s.min_value, s.max_value, @a, @a
        FROM app.checklist_template_step s JOIN app.checklist_template_version v ON v.org_id = s.org_id AND v.id = s.version_id
        WHERE s.org_id = @o AND s.id = @src
        """;

    private const string InsertRecord = """
        INSERT INTO app.inspection_record (org_id, id, work_order_id, work_order_asset_id, checklist_template_id, checklist_version_id, asset_id,
                                           occurred_at, inspector_user_id, inspector_name, equipment_identifier, description, result, created_by, updated_by)
        VALUES (@o, @id, @w, @l, @t, @v, @asset, now(), @u, 'Ivy Inspector', @tag, 'Lift inspection', 'pass', @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed checklist data: template T (inspection) with published version V1 (steps S1 check, S2
    /// number, safety item I1 permit) and draft V2 (step D1, safety item DI1); an attachment rule; a permit template; a work
    /// order template; work order W with asset line L, steps WS1 and WS2 copied from V1 on L, a planner safety item, a
    /// follow-up order W2 with its origin step (parent WS1), inspection record R on L with reading RD (WS1).
    /// </summary>
    private sealed record Seeded(
        Guid Template, Guid V1, Guid V2, Guid S1, Guid S2, Guid D1, Guid I1, Guid DI1, Guid Attachment, Guid Permit, Guid WoTemplate,
        Guid Order, Guid Line, Guid Asset, Guid WS1, Guid WS2, Guid SafetyItem, Guid FollowUp, Guid Origin, Guid Record, Guid Reading, Guid Unit);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m037-iso-a"), await OrgAsync("m037-iso-b"));

    private static async Task<Guid> UnitAsync(NpgsqlConnection c) => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'meters' AND l.name_normalized = 'meter unit' AND v.code = 'hours'
        """);

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var asset = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "CHK-" + Guid.NewGuid().ToString("N")[..8]);
            Guid t = Guid.CreateVersion7(), v1 = Guid.CreateVersion7(), v2 = Guid.CreateVersion7(), s1 = Guid.CreateVersion7(), s2 = Guid.CreateVersion7(),
                d1 = Guid.CreateVersion7(), i1 = Guid.CreateVersion7(), di1 = Guid.CreateVersion7(), att = Guid.CreateVersion7(), pt = Guid.CreateVersion7(),
                wt = Guid.CreateVersion7(), w = Guid.CreateVersion7(), l = Guid.CreateVersion7(), ws1 = Guid.CreateVersion7(), ws2 = Guid.CreateVersion7(),
                si = Guid.CreateVersion7(), w2 = Guid.CreateVersion7(), os = Guid.CreateVersion7(), r = Guid.CreateVersion7(), rd = Guid.CreateVersion7();
            var unit = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                unit = await UnitAsync(c);
                (string, object?) O = ("o", o.OrgId), A = ("a", System);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template (org_id, id, name, kind, produces_inspection_record, regulated, created_by, updated_by)
                    VALUES (@o, @t, 'Lift inspection ' || substr(md5(random()::text), 1, 8), 'inspection', true, true, @a, @a)
                    """, O, ("t", t), A);
                await Sql.ExecAsync(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, @v, @t, 1, @a, @a)",
                    O, ("v", v1), ("t", t), A);
                await Sql.ExecAsync(c, InsertStep, O, ("id", s1), ("v", v1), ("seq", 1), ("type", "check"), ("label", "Guards in place"), ("unit", null), ("min", null), ("max", null), A);
                await Sql.ExecAsync(c, InsertStep, O, ("id", s2), ("v", v1), ("seq", 2), ("type", "number"), ("label", "Hours run"), ("unit", unit), ("min", 0m), ("max", 500m), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.permit_template (org_id, id, name, legally_required, created_by, updated_by)
                    VALUES (@o, @p, 'Hot work ' || substr(md5(random()::text), 1, 8), true, @a, @a)
                    """, O, ("p", pt), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, permit_template_id, created_by, updated_by)
                    VALUES (@o, @i, @v, 1, 'permit', @p, @a, @a)
                    """, O, ("i", i1), ("v", v1), ("p", pt), A);
                // TV3: publish version 1 and make it current; then TV1: draft version 2
                await Sql.ExecAsync(c, "UPDATE app.checklist_template_version SET state = 'published', published_by = @u, published_at = now(), row_version = row_version + 1 WHERE id = @v",
                    ("u", o.AdminId), ("v", v1));
                await Sql.ExecAsync(c, "UPDATE app.checklist_template SET current_version_id = @v, row_version = row_version + 1 WHERE id = @t", ("v", v1), ("t", t));
                await Sql.ExecAsync(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, @v, @t, 2, @a, @a)",
                    O, ("v", v2), ("t", t), A);
                await Sql.ExecAsync(c, InsertStep, O, ("id", d1), ("v", v2), ("seq", 1), ("type", "check"), ("label", "Guards in place"), ("unit", null), ("min", null), ("max", null), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, text, created_by, updated_by)
                    VALUES (@o, @i, @v, 1, 'hazard', 'Moving parts', @a, @a)
                    """, O, ("i", di1), ("v", v2), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template_attachment (org_id, id, template_id, target_kind, asset_class_id, auto_attach, created_by, updated_by)
                    VALUES (@o, @id, @t, 'asset_class', @cls, true, @a, @a)
                    """, O, ("id", att), ("t", t), ("cls", o.S.PumpClass), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.work_order_template (org_id, id, name, title, checklist_template_id, estimated_hours, created_by, updated_by)
                    VALUES (@o, @id, 'Monthly lift check ' || substr(md5(random()::text), 1, 8), 'Monthly lift check', @t, 1.50, @a, @a)
                    """, O, ("id", wt), ("t", t), A);
                // the work order with its asset line, the copied steps, a planner safety item
                await Sql.ExecAsync(c, InsertOrder, O, ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), A);
                await Sql.ExecAsync(c, InsertLine, O, ("l", l), ("w", w), ("asset", asset), A);
                await Sql.ExecAsync(c, InsertWorkStep, O, ("id", ws1), ("w", w), ("l", l), ("src", s1), A);
                await Sql.ExecAsync(c, InsertWorkStep, O, ("id", ws2), ("w", w), ("l", l), ("src", s2), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.work_order_safety_item (org_id, id, work_order_id, sequence, origin, source_template_id, source_version_id, source_item_id,
                                                            kind, permit_template_id, legally_required, created_by, updated_by)
                    VALUES (@o, @id, @w, 1, 'template', @t, @v, @i, 'permit', @p, true, @a, @a)
                    """, O, ("id", si), ("w", w), ("t", t), ("v", v1), ("i", i1), ("p", pt), A);
                // ST2 + ST6: step 1 failed, follow-up order W2 with its origin step and the link on the parent step
                await Sql.ExecAsync(c, """
                    UPDATE app.work_order_step SET result = 'failed', completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                    """, ("u", o.TechId), ("id", ws1));
                await Sql.ExecAsync(c, InsertOrder, O, ("w", w2), ("site", o.SiteId), ("loc", o.S.Room1), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by)
                    VALUES (@o, @id, @w2, @w, @st, @a, @a)
                    """, O, ("id", os), ("w2", w2), ("w", w), ("st", ws1), A);
                await Sql.ExecAsync(c, "UPDATE app.work_order_step SET follow_up_work_order_id = @w2, row_version = row_version + 1 WHERE id = @id", ("w2", w2), ("id", ws1));
                // IN1: the inspection record of line L and version 1 with one reading
                await Sql.ExecAsync(c, InsertRecord, O, ("id", r), ("w", w), ("l", l), ("t", t), ("v", v1), ("asset", asset), ("u", o.TechId), ("tag", "TAG-1"), A);
                return await Sql.ExecAsync(c, """
                    INSERT INTO app.inspection_reading (org_id, id, record_id, step_id, sequence, step_type, result, label, created_by, updated_by)
                    VALUES (@o, @id, @r, @st, 1, 'check', 'failed', 'Guards in place', @a, @a)
                    """, O, ("id", rd), ("r", r), ("st", ws1), A);
            }, commit: true);
            s = new Seeded(t, v1, v2, s1, s2, d1, i1, di1, att, pt, wt, w, l, asset, ws1, ws2, si, w2, os, r, rd, unit);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The seeded id of each table's probe row (an updatable row: the draft version and its children).</summary>
    private static Guid ProbeId(Seeded s, string table) => table switch
    {
        "checklist_template" => s.Template,
        "checklist_template_version" => s.V2,
        "checklist_template_step" => s.D1,
        "checklist_template_safety_item" => s.DI1,
        "checklist_template_attachment" => s.Attachment,
        "permit_template" => s.Permit,
        "work_order_template" => s.WoTemplate,
        "work_order_step" => s.WS2,
        "work_order_safety_item" => s.SafetyItem,
        "work_order_origin_step" => s.Origin,
        "inspection_record" => s.Record,
        "inspection_reading" => s.Reading,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o (unique values fresh), as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s)
    {
        (string, object?) O = ("o", o.OrgId), A = ("a", System), Id = ("id", Guid.CreateVersion7());
        return table switch
        {
            "checklist_template" => ("""
                INSERT INTO app.checklist_template (org_id, id, name, created_by, updated_by) VALUES (@o, @id, 'Probe ' || substr(md5(random()::text), 1, 10), @a, @a)
                """, [O, Id, A]),
            "checklist_template_version" => ("""
                INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, state, abandoned_by, abandoned_at, created_by, updated_by)
                VALUES (@o, @id, @t, 90, 'abandoned', @u, now(), @a, @a)
                """, [O, Id, ("t", s.Template), ("u", o.AdminId), A]),
            "checklist_template_step" => (InsertStep, [O, Id, ("v", s.V2), ("seq", 9), ("type", "text"), ("label", "Probe"), ("unit", null), ("min", null), ("max", null), A]),
            "checklist_template_safety_item" => ("""
                INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, text, created_by, updated_by) VALUES (@o, @id, @v, 9, 'hazard', 'Probe', @a, @a)
                """, [O, Id, ("v", s.V2), A]),
            "checklist_template_attachment" => ("""
                INSERT INTO app.checklist_template_attachment (org_id, id, template_id, target_kind, asset_id, created_by, updated_by) VALUES (@o, @id, @t, 'asset', @asset, @a, @a)
                """, [O, Id, ("t", s.Template), ("asset", s.Asset), A]),
            "permit_template" => ("""
                INSERT INTO app.permit_template (org_id, id, name, created_by, updated_by) VALUES (@o, @id, 'Probe ' || substr(md5(random()::text), 1, 10), @a, @a)
                """, [O, Id, A]),
            "work_order_template" => ("""
                INSERT INTO app.work_order_template (org_id, id, name, title, created_by, updated_by) VALUES (@o, @id, 'Probe ' || substr(md5(random()::text), 1, 10), 'Probe order', @a, @a)
                """, [O, Id, A]),
            "work_order_step" => ("""
                INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, created_by, updated_by)
                VALUES (@o, @id, @w, 1, @t, @v, @src, 'check', 'Guards in place', @a, @a)
                """, [O, Id, ("w", s.Order), ("t", s.Template), ("v", s.V1), ("src", s.S1), A]),
            "work_order_safety_item" => ("""
                INSERT INTO app.work_order_safety_item (org_id, id, work_order_id, sequence, origin, kind, text, created_by, updated_by) VALUES (@o, @id, @w, 9, 'planner', 'hazard', 'Probe', @a, @a)
                """, [O, Id, ("w", s.Order), A]),
            "work_order_origin_step" => ("""
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by) VALUES (@o, @id, @w2, @w, @st, @a, @a)
                """, [O, Id, ("w2", s.FollowUp), ("w", s.Order), ("st", s.WS2), A]),
            "inspection_record" => (InsertRecord, [O, Id, ("w", s.Order), ("l", null), ("t", s.Template), ("v", s.V1), ("asset", null), ("u", o.TechId), ("tag", null), A]),
            "inspection_reading" => ("""
                INSERT INTO app.inspection_reading (org_id, id, record_id, step_id, sequence, step_type, result, label, value_number, unit, created_by, updated_by)
                VALUES (@o, @id, @r, @st, 2, 'number', 'done', 'Hours run', 12.5, 'Hours', @a, @a)
                """, [O, Id, ("r", s.Record), ("st", s.WS2), A]),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };
    }

    public static TheoryData<string> Tables => [.. AllTables];

    /// <summary>One statement per table reaching the organization's rows (an UPDATE bumping row_version, or a read for the insert-only tables).</summary>
    public static TheoryData<string, string> Updates => new()
    {
        { "checklist_template", "UPDATE app.checklist_template SET description = description, row_version = row_version + 1 WHERE org_id = @t" },
        { "checklist_template_version", "UPDATE app.checklist_template_version SET change_note = change_note, row_version = row_version + 1 WHERE org_id = @t AND state = 'draft'" },
        { "checklist_template_step", "UPDATE app.checklist_template_step SET label = label, row_version = row_version + 1 WHERE org_id = @t AND version_id IN (SELECT id FROM app.checklist_template_version WHERE state = 'draft')" },
        { "checklist_template_safety_item", "UPDATE app.checklist_template_safety_item SET text = text, row_version = row_version + 1 WHERE org_id = @t AND version_id IN (SELECT id FROM app.checklist_template_version WHERE state = 'draft')" },
        { "checklist_template_attachment", "UPDATE app.checklist_template_attachment SET auto_attach = auto_attach, row_version = row_version + 1 WHERE org_id = @t" },
        { "permit_template", "UPDATE app.permit_template SET name = name, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_template", "UPDATE app.work_order_template SET name = name, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_step", "UPDATE app.work_order_step SET note = note, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_safety_item", "UPDATE app.work_order_safety_item SET text = text, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_origin_step", "SELECT count(*) FROM app.work_order_origin_step WHERE org_id = @t" },
        { "inspection_record", "UPDATE app.inspection_record SET row_version = row_version + 1 WHERE org_id = @t AND state = 'recorded'" },
        { "inspection_reading", "SELECT count(*) FROM app.inspection_reading WHERE org_id = @t" },
    };

    /// <summary>The tables ww_app may UPDATE (the others are insert-only).</summary>
    public static TheoryData<string> UpdatableTables => [.. AllTables.Where(t => t is not ("work_order_origin_step" or "inspection_reading"))];

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = @id";
        var id = ProbeId(s, table);

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probes find B's rows from B's own context
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
    }

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var (sql, args) = NewRow(table, b, s);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Theory] // PLT-10 AC1: A's statement aimed at B's rows reaches nothing; control: the same statement from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var isRead = statement.StartsWith("SELECT", StringComparison.Ordinal);
        async Task<long> Run(Guid ctx, bool commit) => await fx.AsAppAsync(ctx, async c =>
            isRead ? await Sql.ScalarAsync<long>(c, statement, ("t", b.OrgId)) : await Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit);

        Assert.Equal(0L, await Run(a.OrgId, commit: true));
        Assert.True(await Run(b.OrgId, commit: false) > 0, $"negative control: B's context must reach its {table} rows");
    }

    [Fact] // M037: references stay inside the organization (23503 naming the key); control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var result = await fx.AsAppAsync(a.OrgId, async c =>
        {
            (string, object?) O = ("o", a.OrgId), A = ("a", System);
            var stepOfB = await Isolated(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", sb.V2), ("seq", 5), ("type", "check"), ("label", "x"), ("unit", null), ("min", null), ("max", null), A);
            var unitOfB = await Isolated(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", sa.V2), ("seq", 5), ("type", "number"), ("label", "x"), ("unit", sb.Unit), ("min", null), ("max", null), A);
            var permitOfB = await Isolated(c, """
                INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, permit_template_id, created_by, updated_by) VALUES (@o, uuidv7(), @v, 5, 'permit', @p, @a, @a)
                """, O, ("v", sa.V2), ("p", sb.Permit), A);
            var classOfB = await Isolated(c, """
                INSERT INTO app.checklist_template_attachment (org_id, id, template_id, target_kind, asset_class_id, active, created_by, updated_by) VALUES (@o, uuidv7(), @t, 'asset_class', @cls, false, @a, @a)
                """, O, ("t", sa.Template), ("cls", b.S.PumpClass), A);
            var orderOfB = await Isolated(c, """
                INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 5, @t, @v, @s, 'check', 'x', @a, @a)
                """, O, ("w", sb.Order), ("t", sa.Template), ("v", sa.V1), ("s", sa.S1), A);
            var sourceOfB = await Isolated(c, """
                INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 5, @t, @v, @s, 'check', 'x', @a, @a)
                """, O, ("w", sa.Order), ("t", sb.Template), ("v", sb.V1), ("s", sb.S1), A);
            var recordOfB = await Isolated(c, InsertRecord, O, ("id", Guid.CreateVersion7()), ("w", sb.Order), ("l", null), ("t", sa.Template), ("v", sa.V1), ("asset", null),
                ("u", a.TechId), ("tag", null), A);
            var parentOfB = await Isolated(c, """
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by) VALUES (@o, uuidv7(), @w2, @w, @st, @a, @a)
                """, O, ("w2", sa.FollowUp), ("w", sb.Order), ("st", sb.WS2), A);

            // control: A's own ids insert
            var own = await Sql.ExecAsync(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", sa.V2), ("seq", 5), ("type", "number"), ("label", "x"), ("unit", sa.Unit), ("min", null), ("max", null), A);
            own += await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by) VALUES (@o, uuidv7(), @w2, @w, @st, @a, @a)
                """, O, ("w2", sa.FollowUp), ("w", sa.Order), ("st", sa.WS2), A);
            return (stepOfB, unitOfB, permitOfB, classOfB, orderOfB, sourceOfB, recordOfB, parentOfB, own);
        });

        Assert.Equal("fk_checklist_template_step_version_id", result.stepOfB.ConstraintName);
        Assert.Equal("fk_checklist_template_step_unit_id", result.unitOfB.ConstraintName);
        Assert.Equal("fk_checklist_template_safety_item_permit_template_id", result.permitOfB.ConstraintName);
        Assert.Equal("fk_checklist_template_attachment_asset_class_id", result.classOfB.ConstraintName);
        Assert.Equal("fk_work_order_step_work_order_id", result.orderOfB.ConstraintName);
        Assert.StartsWith("fk_work_order_step_source_", result.sourceOfB.ConstraintName);
        Assert.Equal("fk_inspection_record_work_order_id", result.recordOfB.ConstraintName);
        Assert.StartsWith("fk_work_order_origin_step_parent_", result.parentOfB.ConstraintName);
        Assert.Equal(2, result.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M037: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (UPDATE except the insert-only tables), never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM037_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, """
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT string_agg(tgname, ',' ORDER BY tgname) FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname
            """, ("t", AllTables));
        const string Std = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True";
        Assert.Equal(
        [
            $"checklist_template|{Rls}|True|False|False|{Std}",
            $"checklist_template_attachment|{Rls}|True|False|False|{Std}",
            $"checklist_template_safety_item|{Rls}|True|False|False|tg_bump_row_version,tg_checklist_version_child_frozen,tg_immutable_keys,tg_reject_delete,tg_reject_truncate",
            $"checklist_template_step|{Rls}|True|False|False|tg_bump_row_version,tg_checklist_version_child_frozen,tg_immutable_keys,tg_reject_delete,tg_reject_truncate",
            $"checklist_template_version|{Rls}|True|False|False|tg_bump_row_version,tg_checklist_version_frozen,tg_immutable_keys,tg_reject_delete,tg_reject_truncate",
            $"inspection_reading|{Rls}|False|False|False|{Std},tg_reject_update",
            $"inspection_record|{Rls}|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_inspection_record_frozen,tg_reject_delete,tg_reject_truncate,tg_work_order_child_sealed",
            $"permit_template|{Rls}|True|False|False|{Std}",
            $"work_order_origin_step|{Rls}|False|False|False|{Std},tg_reject_update,tg_work_order_child_sealed",
            // Run 12 (disclosed amendment, REG-R12-33): M118 (R1d, F602) added the write-once guard on work_order_safety_item.document_id
            $"work_order_safety_item|{Rls}|True|False|False|tg_bump_row_version,tg_c_work_order_safety_item_document_write_once,tg_immutable_keys,tg_reject_delete,tg_reject_truncate,tg_work_order_child_sealed",
            $"work_order_step|{Rls}|True|False|False|{Std},tg_work_order_child_sealed,tg_work_order_step_guard",
            // Run 14 R1 M225 / R4 M241 additive triggers (disclosed amendment, QA H27): M241 tg_immutable_pack_item on work_order_template
            $"work_order_template|{Rls}|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_immutable_pack_item,tg_reject_delete,tg_reject_truncate",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));
    }

    [Theory] // M037: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
    [MemberData(nameof(Tables))]
    public async Task GivenOwnRows_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, count, ("o", b.OrgId))) > 0);

        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId));
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId)));
    }

    // ---------------------------------------------------------------- every UPDATE bumps row_version

    [Theory] // M037: an UPDATE that does not write row_version + 1 is refused (40001); with the bump the row's version moves by exactly one
    [MemberData(nameof(UpdatableTables))]
    public async Task GivenUpdatableRow_WhenUpdatedWithoutBump_ThenRefused_AndBumpMovesVersionByOne(string table)
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var id = ProbeId(s, table);
        var result = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var before = await Sql.ScalarAsync<int>(c, $"SELECT row_version FROM app.{table} WHERE id = @id", ("id", id));
            var stale = await Isolated(c, $"UPDATE app.{table} SET updated_by = updated_by WHERE id = @id", ("id", id));
            var after = await Sql.ScalarAsync<int>(c, $"UPDATE app.{table} SET updated_by = updated_by, row_version = row_version + 1 WHERE id = @id RETURNING row_version", ("id", id));
            return (before, stale, after);
        });
        Assert.Equal("40001", result.stale.SqlState);
        Assert.Equal(result.before + 1, result.after);
    }

    // ---------------------------------------------------------------- template versions frozen (spec 2.1, 4.2)

    [Fact] // TV3: a published version and its steps and safety items are frozen (WW001), a step cannot be added to it; a draft cannot jump to superseded; one open draft per template (23505); an abandoned version never changes; control: the draft's step is edited, published -> superseded is allowed
    public async Task GivenPublishedVersion_WhenChanged_ThenFrozen_AndDraftEditsPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var note = await Isolated(c, "UPDATE app.checklist_template_version SET change_note = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", s.V1));
            var label = await Isolated(c, "UPDATE app.checklist_template_step SET label = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var tolerance = await Isolated(c, "UPDATE app.checklist_template_step SET max_value = 999, row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var item = await Isolated(c, "UPDATE app.checklist_template_safety_item SET required = false, row_version = row_version + 1 WHERE id = @id", ("id", s.I1));
            var addStep = await Isolated(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", s.V1), ("seq", 3), ("type", "check"), ("label", "Late addition"), ("unit", null), ("min", null), ("max", null), A);
            var addItem = await Isolated(c, """
                INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, text, created_by, updated_by) VALUES (@o, uuidv7(), @v, 2, 'hazard', 'Late', @a, @a)
                """, O, ("v", s.V1), A);
            var jump = await Isolated(c, "UPDATE app.checklist_template_version SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.V2));
            var secondDraft = await Isolated(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, uuidv7(), @t, 3, @a, @a)",
                O, ("t", s.Template), A);

            // control: the draft's step changes; published -> superseded is the one allowed change of a published version
            var draftEdit = await Sql.ExecAsync(c, "UPDATE app.checklist_template_step SET label = 'Guards fitted', row_version = row_version + 1 WHERE id = @id", ("id", s.D1));
            var supersede = await Sql.ExecAsync(c, "UPDATE app.checklist_template_version SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.V1));
            var afterSupersede = await Isolated(c, "UPDATE app.checklist_template_version SET change_note = 'late', row_version = row_version + 1 WHERE id = @id", ("id", s.V1));
            return (note, label, tolerance, item, addStep, addItem, jump, secondDraft, draftEdit, supersede, afterSupersede);
        });

        foreach (var ex in new[] { r.note, r.label, r.tolerance, r.item, r.addStep, r.addItem, r.jump, r.afterSupersede })
        {
            Assert.Equal("WW001", ex.SqlState);
        }

        Assert.Equal("ux_checklist_template_version_draft", r.secondDraft.ConstraintName);
        Assert.Equal(1, r.draftEdit);
        Assert.Equal(1, r.supersede);

        // an abandoned version never changes
        var abandoned = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var id = await Sql.ScalarAsync<Guid>(c, """
                INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, state, abandoned_by, abandoned_at, created_by, updated_by)
                VALUES (@o, uuidv7(), @t, 92, 'abandoned', @u, now(), @a, @a) RETURNING id
                """, ("o", b.OrgId), ("t", s.Template), ("u", b.AdminId), ("a", System));
            return await Sql.RaisesAsync(c, "UPDATE app.checklist_template_version SET change_note = 'revived', row_version = row_version + 1 WHERE id = @id", ("id", id));
        });
        Assert.Equal("WW001", abandoned.SqlState);
    }

    [Fact] // spec 4.1: type fields only on their type, tolerance min <= max, pick-list choices only on pick lists, block mode only on before_start steps; an inspection template produces inspection records; the current version is a version of the template
    public async Task GivenStepDefinitions_WhenTypeFieldsMisplaced_ThenRefusedByChecks()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var unitOnCheck = await Isolated(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", s.V2), ("seq", 4), ("type", "check"), ("label", "x"), ("unit", s.Unit), ("min", null), ("max", null), A);
            var tolerance = await Isolated(c, InsertStep, O, ("id", Guid.CreateVersion7()), ("v", s.V2), ("seq", 4), ("type", "number"), ("label", "x"), ("unit", s.Unit), ("min", 10m), ("max", 1m), A);
            var choices = await Isolated(c, """
                INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, choices, created_by, updated_by)
                VALUES (@o, uuidv7(), @v, 4, 'check', 'x', '[{"value":"ok","label":"OK","fails":false}]'::jsonb, @a, @a)
                """, O, ("v", s.V2), A);
            var blockMode = await Isolated(c, """
                INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, block_mode, created_by, updated_by) VALUES (@o, uuidv7(), @v, 4, 'check', 'x', 'hard', @a, @a)
                """, O, ("v", s.V2), A);
            var inspection = await Isolated(c, """
                INSERT INTO app.checklist_template (org_id, id, name, kind, produces_inspection_record, created_by, updated_by) VALUES (@o, uuidv7(), 'No record ' || md5(random()::text), 'inspection', false, @a, @a)
                """, O, A);
            var foreignVersion = await Isolated(c, "UPDATE app.checklist_template SET current_version_id = @v, row_version = row_version + 1 WHERE id = @t",
                ("v", Guid.CreateVersion7()), ("t", s.Template));
            var kind = await Isolated(c, "UPDATE app.checklist_template SET kind = 'checklist', produces_inspection_record = true, row_version = row_version + 1 WHERE id = @t", ("t", s.Template));
            // control: a pick list with choices and a before_start hard step are accepted in the draft
            var ok = await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, choices, before_start, block_mode, created_by, updated_by)
                VALUES (@o, uuidv7(), @v, 4, 'pick_list', 'Oil level', '[{"value":"ok","label":"OK","fails":false},{"value":"low","label":"Low","fails":true}]'::jsonb, true, 'hard', @a, @a)
                """, O, ("v", s.V2), A);
            return (unitOnCheck, tolerance, choices, blockMode, inspection, foreignVersion, kind, ok);
        });
        Assert.Equal("ck_checklist_template_step_number_fields", r.unitOnCheck.ConstraintName);
        Assert.Equal("ck_checklist_template_step_tolerance", r.tolerance.ConstraintName);
        Assert.Equal("ck_checklist_template_step_choices", r.choices.ConstraintName);
        Assert.Equal("ck_checklist_template_step_block_mode", r.blockMode.ConstraintName);
        Assert.Equal("ck_checklist_template_inspection", r.inspection.ConstraintName);
        Assert.Equal("fk_checklist_template_current_version_id", r.foreignVersion.ConstraintName);
        Assert.Equal("WW003", r.kind.SqlState);
        Assert.Equal(1, r.ok);
    }

    // ---------------------------------------------------------------- inspection record frozen (spec 9.1)

    [Fact] // IN1/IN2: a recorded inspection record's content never changes (WW001); IN2 supersedes it (old names the new, new links back; deferred key checked at commit); a superseded record never changes; a supersede naming a missing record fails at commit (23503); readings are insert-only (42501 for ww_app, WW001 for every role); one recorded record per line and run (23505)
    public async Task GivenInspectionRecord_WhenContentChanged_ThenFrozen_AndOnlySupersedeAllowed()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var result = await Isolated(c, "UPDATE app.inspection_record SET result = 'fail', row_version = row_version + 1 WHERE id = @id", ("id", s.Record));
            var occurred = await Isolated(c, "UPDATE app.inspection_record SET occurred_at = occurred_at - interval '1 day', row_version = row_version + 1 WHERE id = @id", ("id", s.Record));
            var tag = await Isolated(c, "UPDATE app.inspection_record SET equipment_identifier = 'TAG-2', row_version = row_version + 1 WHERE id = @id", ("id", s.Record));
            var duplicate = await Isolated(c, InsertRecord, O, ("id", Guid.CreateVersion7()), ("w", s.Order), ("l", s.Line), ("t", s.Template), ("v", s.V1), ("asset", s.Asset),
                ("u", b.TechId), ("tag", "TAG-1"), A);
            var reading = await Isolated(c, "UPDATE app.inspection_reading SET label = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", s.Reading));

            // IN2: mark the old record naming the new id, then insert the new one linking back; the deferred key holds at commit
            var newId = Guid.CreateVersion7();
            await Sql.ExecAsync(c, "UPDATE app.inspection_record SET state = 'superseded', superseded_by = @n, superseded_at = now(), row_version = row_version + 1 WHERE id = @id",
                ("n", newId), ("id", s.Record));
            await Sql.ExecAsync(c, """
                INSERT INTO app.inspection_record (org_id, id, work_order_id, work_order_asset_id, checklist_template_id, checklist_version_id, asset_id,
                                                   occurred_at, inspector_user_id, inspector_name, equipment_identifier, result, supersedes_id, created_by, updated_by)
                VALUES (@o, @id, @w, @l, @t, @v, @asset, now(), @u, 'Ivy Inspector', 'TAG-1', 'flagged', @old, @a, @a)
                """, O, ("id", newId), ("w", s.Order), ("l", s.Line), ("t", s.Template), ("v", s.V1), ("asset", s.Asset), ("u", b.TechId), ("old", s.Record), A);
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL DEFERRED");
            var superseded = await Isolated(c, "UPDATE app.inspection_record SET superseded_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Record));
            var links = await Sql.ScalarAsync<string>(c, "SELECT o.superseded_by::text || '|' || n.supersedes_id::text FROM app.inspection_record o, app.inspection_record n WHERE o.id = @o2 AND n.id = @n",
                ("o2", s.Record), ("n", newId));
            return (result, occurred, tag, duplicate, reading, superseded, links, newId);
        });
        Assert.Equal("WW001", r.result.SqlState);
        Assert.Equal("WW001", r.occurred.SqlState);
        Assert.Equal("WW001", r.tag.SqlState);
        Assert.Equal("ux_inspection_record_recorded", r.duplicate.ConstraintName);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.reading.SqlState);
        Assert.Equal("WW001", r.superseded.SqlState);
        Assert.Equal($"{r.newId}|{s.Record}", r.links);

        // a supersede naming a record that never arrives fails at commit (deferred key)
        var dangling = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.inspection_record SET state = 'superseded', superseded_by = @n, superseded_at = now(), row_version = row_version + 1 WHERE id = @id",
                ("n", Guid.CreateVersion7()), ("id", s.Record));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_inspection_record_superseded_by", dangling.ConstraintName);

        // readings: no role may update them (tg_reject_update)
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.inspection_reading SET label = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", s.Reading))).SqlState);
    }

    // ---------------------------------------------------------------- work order steps (spec 5, 5.1)

    [Fact] // spec 5.1: a closed order seals its steps, safety items, origin steps and inspection records (WW001, insert and update); the snapshot is immutable (WW003); a result never returns to pending (WW001) and its kind matches the step type; the follow-up link is set once; control: before the close the step is recorded
    public async Task GivenWorkOrderSteps_WhenOrderClosed_ThenSealed_AndSnapshotAndResultGuarded()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var snapshot = await Isolated(c, "UPDATE app.work_order_step SET label = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", s.WS2));
            var tolerance = await Isolated(c, "UPDATE app.work_order_step SET max_value = 999, row_version = row_version + 1 WHERE id = @id", ("id", s.WS2));
            var backToPending = await Isolated(c, """
                UPDATE app.work_order_step SET result = 'pending', completed_by = NULL, occurred_at = NULL, recorded_at = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.WS1));
            var relink = await Isolated(c, "UPDATE app.work_order_step SET follow_up_work_order_id = @w, row_version = row_version + 1 WHERE id = @id", ("w", s.Order), ("id", s.WS1));
            var doneOnCheck = await Isolated(c, """
                UPDATE app.work_order_step SET result = 'done', completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", b.TechId), ("id", s.WS1));
            var numberWithoutValue = await Isolated(c, """
                UPDATE app.work_order_step SET result = 'done', completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", b.TechId), ("id", s.WS2));
            var skipWithoutReason = await Isolated(c, """
                UPDATE app.work_order_step SET result = 'skipped', completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", b.TechId), ("id", s.WS2));
            var secondCopy = await Isolated(c, InsertWorkStep, O, ("id", Guid.CreateVersion7()), ("w", s.Order), ("l", s.Line), ("src", s.S2), A);
            var secondFollowUp = await Isolated(c, """
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by) VALUES (@o, uuidv7(), @w2, @w, @st, @a, @a)
                """, O, ("w2", s.FollowUp), ("w", s.Order), ("st", s.WS1), A);

            // control: a fresh order is recorded before its close; after the close nothing of it changes
            Guid w = Guid.CreateVersion7(), l = Guid.CreateVersion7(), step = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, O, ("w", w), ("site", b.SiteId), ("loc", b.S.Room1), A);
            await Sql.ExecAsync(c, InsertLine, O, ("l", l), ("w", w), ("asset", s.Asset), A);
            await Sql.ExecAsync(c, InsertWorkStep, O, ("id", step), ("w", w), ("l", l), ("src", s.S2), A);
            var recorded = await Sql.ExecAsync(c, """
                UPDATE app.work_order_step SET result = 'done', value_number = 12.500, value_text = '12.500', unit = 'Hours', out_of_tolerance = false,
                  completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", b.TechId), ("id", step));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', row_version = row_version + 1 WHERE id = @w", ("w", w));
            var sealedUpdate = await Isolated(c, "UPDATE app.work_order_step SET note = 'after close', row_version = row_version + 1 WHERE id = @id", ("id", step));
            var sealedInsert = await Isolated(c, InsertWorkStep, O, ("id", Guid.CreateVersion7()), ("w", w), ("l", null), ("src", s.S1), A);
            var sealedItem = await Isolated(c, """
                INSERT INTO app.work_order_safety_item (org_id, id, work_order_id, sequence, origin, kind, text, created_by, updated_by) VALUES (@o, uuidv7(), @w, 1, 'planner', 'hazard', 'Late', @a, @a)
                """, O, ("w", w), A);
            var sealedRecord = await Isolated(c, InsertRecord, O, ("id", Guid.CreateVersion7()), ("w", w), ("l", l), ("t", s.Template), ("v", s.V1), ("asset", s.Asset),
                ("u", b.TechId), ("tag", "TAG-1"), A);
            var sealedOrigin = await Isolated(c, """
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by) VALUES (@o, uuidv7(), @w, @p, @st, @a, @a)
                """, O, ("w", w), ("p", s.Order), ("st", s.WS2), A);
            var stored = await Sql.ScalarAsync<string>(c, "SELECT value_number::text || '|' || value_text FROM app.work_order_step WHERE id = @id", ("id", step));
            return (snapshot, tolerance, backToPending, relink, doneOnCheck, numberWithoutValue, skipWithoutReason, secondCopy, secondFollowUp,
                recorded, sealedUpdate, sealedInsert, sealedItem, sealedRecord, sealedOrigin, stored);
        });
        Assert.Equal("WW003", r.snapshot.SqlState);
        Assert.Equal("WW003", r.tolerance.SqlState);
        Assert.Equal("WW001", r.backToPending.SqlState);
        Assert.Equal("WW001", r.relink.SqlState);
        Assert.Equal("ck_work_order_step_result_type", r.doneOnCheck.ConstraintName);
        Assert.Equal("ck_work_order_step_number_value", r.numberWithoutValue.ConstraintName);
        Assert.Equal("ck_work_order_step_skip_reason", r.skipWithoutReason.ConstraintName);
        Assert.Equal("uq_work_order_step_copy", r.secondCopy.ConstraintName);
        Assert.Equal("uq_work_order_origin_step_parent_step", r.secondFollowUp.ConstraintName);
        Assert.Equal(1, r.recorded);
        Assert.Equal("12.500|12.500", r.stored); // stored as typed, unrounded
        foreach (var ex in new[] { r.sealedUpdate, r.sealedInsert, r.sealedItem, r.sealedRecord, r.sealedOrigin })
        {
            Assert.Equal("WW001", ex.SqlState);
        }
    }

    // ---------------------------------------------------------------- seeds (lists, record types, notification types)

    [Fact] // F55/R4b: Meter unit (REUSE), PPE item (kind category) and Signature meaning (Completed, Inspected, Verified, Approved, Acknowledged, Returned to service) are seeded for the organization
    public async Task GivenProvisionedOrg_WhenReadingChecklistLists_ThenSeeded()
    {
        var (_, b) = await OrgsAsync();
        var lists = await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, """
            SELECT l.owning_area || '|' || l.name || '|' || l.kind || '|' || count(v.id)
            FROM app.config_list l LEFT JOIN app.config_list_value v ON v.org_id = l.org_id AND v.list_id = l.id
            WHERE l.name IN ('Meter unit', 'PPE item', 'Signature meaning') GROUP BY l.owning_area, l.name, l.kind ORDER BY l.name
            """));
        Assert.Equal(3, lists.Count);
        Assert.StartsWith("meters|Meter unit|unit_of_measure|", lists[0]);
        Assert.StartsWith("checklists|PPE item|category|", lists[1]);
        Assert.Equal("checklists|Signature meaning|category|6", lists[2]);
        var meanings = await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, """
            SELECT v.label FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'checklists' AND l.name = 'Signature meaning' ORDER BY v.sort_order
            """));
        Assert.Equal(["Completed", "Inspected", "Verified", "Approved", "Acknowledged", "Returned to service"], meanings);
    }

    [Fact] // F58 / PEN-13: inspection_record is registered regulated (created event, never purged) with inspection_reading following it on record_id; work_order_step, work_order_safety_item and work_order_origin_step follow work_order; the notification types are seeded
    public async Task GivenSystemSeed_WhenReadingRecordTypes_ThenInspectionRecordRegulatedAndChildrenFollow()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('inspection_record', 'inspection_reading', 'work_order_step', 'work_order_safety_item', 'work_order_origin_step') ORDER BY t.code
            """);
        Assert.Equal(
        [
            "inspection_reading|app.inspection_reading|created|false|false|inspection_record|record_id",
            "inspection_record|app.inspection_record|created|true|false|-|-",
            "work_order_origin_step|app.work_order_origin_step|created|false|false|work_order|work_order_id",
            "work_order_safety_item|app.work_order_safety_item|created|false|false|work_order|work_order_id",
            "work_order_step|app.work_order_step|created|false|false|work_order|work_order_id",
        ], rows);
        Assert.Equal(2L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM platform.notification_type WHERE code IN ('work_order_follow_up_created', 'checklist_step_failed')
            """));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M037: the entities round-trip through the hand-written EF mapping (jsonb choices, uuid arrays, numerics); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingChecklistRows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid template = Guid.CreateVersion7(), version = Guid.CreateVersion7(), step = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new ChecklistTemplate { OrgId = b.OrgId, Id = template, Name = "EF probe " + Guid.NewGuid().ToString("N")[..8], CreatedBy = System, UpdatedBy = System });
            db.Add(new ChecklistTemplateVersion { OrgId = b.OrgId, Id = version, TemplateId = template, VersionNo = 1, CreatedBy = System, UpdatedBy = System });
            await db.SaveChangesAsync();
            db.Add(new ChecklistTemplateStep
            {
                OrgId = b.OrgId, Id = step, VersionId = version, Sequence = 1, StepType = ChecklistValues.StepPickList, Label = "Oil level",
                Choices = """[{"value":"ok","label":"OK","fails":false},{"value":"low","label":"Low","fails":true}]""",
                OnFail = ChecklistValues.OnFailFollowUpAndNotify, NotifyUserIds = [b.AdminId], CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var st = await db.Set<ChecklistTemplateStep>().SingleAsync(x => x.Id == step);
            Assert.Equal([b.AdminId], st.NotifyUserIds);
            Assert.Contains("\"fails\": true", st.Choices, StringComparison.Ordinal);
            var ws = await db.Set<WorkOrderStep>().SingleAsync(x => x.Id == s.WS2);
            Assert.Equal(500m, ws.MaxValue);
            Assert.Equal(ChecklistValues.ResultPending, ws.Result);
            var rec = await db.Set<InspectionRecord>().SingleAsync(x => x.Id == s.Record);
            Assert.Equal("TAG-1", rec.EquipmentIdentifier);
            Assert.True(await db.Set<InspectionReading>().AnyAsync(x => x.RecordId == s.Record));
            Assert.True(await db.Set<WorkOrderOriginStep>().AnyAsync(x => x.ParentStepId == s.WS1));
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<ChecklistTemplate>().AnyAsync(x => x.Id == template));
            Assert.False(await db.Set<ChecklistTemplateStep>().AnyAsync(x => x.Id == step));
            Assert.False(await db.Set<WorkOrderStep>().AnyAsync(x => x.Id == s.WS2));
            Assert.False(await db.Set<InspectionRecord>().AnyAsync(x => x.Id == s.Record));
            return true;
        });
    }
}
