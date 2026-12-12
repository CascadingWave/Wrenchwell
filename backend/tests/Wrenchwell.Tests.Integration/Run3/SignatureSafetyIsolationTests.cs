using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R4b, migration M038 (Database Engineer; R4b contract forks F61 and F62; Functional Spec Checklists v1
/// sections 8, 10 and 10.1; D8, D9). At the database floor, for the three new tables (signature, work_order_safety_ack,
/// work_order_permit): as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each refusal
/// paired with a negative control from B's own context; foreign keys stay inside the organization; RLS, grants and triggers
/// as designed; DELETE refused for ww_app (42501) and by tg_reject_delete for every role (WW002). A signature's content is
/// never altered (WW001); the only change is signed -> superseded with a reason; a superseded signature never changes; D9
/// at the floor (part11 never without the second factor, a shared device never on the session alone). The safety
/// acknowledgement is append-only. A permit's identity (order, template, number, entered by) is immutable (WW003), expired and cancelled permits never
/// change (WW001). All three are sealed with a closed order (a signature only against new rows: its supersede stays
/// possible). Steps and inspection records name only a signature of themselves (deferred key). The session shared-device
/// flag (F62) is staff-only and immutable. Every UPDATE must bump row_version by one (40001 otherwise). Seeds: rule set
/// workorders.signature, the three notification types, the retention record types. Synthetic data only; every write that
/// is not seed data is rolled back.
/// </summary>
public sealed class SignatureSafetyIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["signature", "work_order_permit", "work_order_safety_ack"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'SIG-' || substr(md5(random()::text), 1, 10), 'Signature probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'inspection'),
               'regulated_inspection',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer
    private const string InsertSignature = """
        INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                   level, auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
        VALUES (@o, @id, @w, @st, @sid, @u, 'Sam Signer', @role, @m, 'Completed', @level, @auth, @device, now(), sha256(convert_to(@sid::text, 'UTF8')), @u, @a)
        """;

    private const string InsertPermit = """
        INSERT INTO app.work_order_permit (org_id, id, work_order_id, permit_template_id, permit_number, issued_at, expires_at, entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, @p, 'HW-' || substr(md5(random()::text), 1, 6), now() - interval '1 hour', now() + interval '8 hours', @u, @a, @a)
        """;

    private const string InsertAck = """
        INSERT INTO app.work_order_safety_ack (org_id, id, work_order_id, user_id, occurred_at, snapshot, created_by, updated_by)
        VALUES (@o, @id, @w, @u, now(), @snap::jsonb, @a, @a)
        """;

    private const string Snapshot = """[{"kind":"hazard","text":"Moving parts"},{"kind":"loto","document_revision_id":null}]""";

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: work order W with a signature step WS (copied from a template step) signed by
    /// signature S1 (subject the step; the step names it), an order signature S2 (verifier), safety acknowledgement ACK,
    /// permit template PT (legally required) and current permit P; the Signature meaning value Completed.
    /// </summary>
    private sealed record Seeded(Guid Order, Guid Step, Guid S1, Guid S2, Guid Ack, Guid PermitTemplate, Guid Permit, Guid Meaning, Guid Template, Guid Version, Guid SourceStep);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m038-iso-a"), await OrgAsync("m038-iso-b"));

    private static async Task<Guid> MeaningAsync(NpgsqlConnection c) => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'checklists' AND l.name_normalized = 'signature meaning' AND v.code = 'completed'
        """);

    private static (string, object?)[] SignatureArgs(Guid org, Guid id, Guid order, string subjectType, Guid subject, Guid signer, string role, Guid meaning,
        string level = "simple", string auth = "session", string device = "personal") =>
        [("o", org), ("id", id), ("w", order), ("st", subjectType), ("sid", subject), ("u", signer), ("role", role), ("m", meaning),
         ("level", level), ("auth", auth), ("device", device), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid w = Guid.CreateVersion7(), t = Guid.CreateVersion7(), v = Guid.CreateVersion7(), src = Guid.CreateVersion7(), ws = Guid.CreateVersion7(),
                s1 = Guid.CreateVersion7(), s2 = Guid.CreateVersion7(), ack = Guid.CreateVersion7(), pt = Guid.CreateVersion7(), p = Guid.CreateVersion7();
            var meaning = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                meaning = await MeaningAsync(c);
                (string, object?) O = ("o", o.OrgId), A = ("a", System);
                await Sql.ExecAsync(c, InsertOrder, O, ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template (org_id, id, name, created_by, updated_by) VALUES (@o, @t, 'Sign-off ' || substr(md5(random()::text), 1, 8), @a, @a)
                    """, O, ("t", t), A);
                await Sql.ExecAsync(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, @v, @t, 1, @a, @a)",
                    O, ("v", v), ("t", t), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, meaning_id, created_by, updated_by)
                    VALUES (@o, @id, @v, 1, 'signature', 'Supervisor sign-off', @m, @a, @a)
                    """, O, ("id", src), ("v", v), ("m", meaning), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, meaning_id, created_by, updated_by)
                    VALUES (@o, @id, @w, 1, @t, @v, @src, 'signature', 'Supervisor sign-off', @m, @a, @a)
                    """, O, ("id", ws), ("w", w), ("t", t), ("v", v), ("src", src), ("m", meaning), A);
                // SG1 on the step: the signature first, then the step result naming it (the key is checked at commit)
                await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o.OrgId, s1, w, "work_order_step", ws, o.TechId, "completer", meaning));
                await Sql.ExecAsync(c, """
                    UPDATE app.work_order_step SET result = 'done', signature_id = @s, completed_by = @u, occurred_at = now(), recorded_at = now(), row_version = row_version + 1 WHERE id = @id
                    """, ("s", s1), ("u", o.TechId), ("id", ws));
                await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o.OrgId, s2, w, "work_order", w, o.AdminId, "verifier", meaning, device: "shared", auth: "pin"));
                await Sql.ExecAsync(c, InsertAck, O, ("id", ack), ("w", w), ("u", o.TechId), ("snap", Snapshot), A);
                await Sql.ExecAsync(c, """
                    INSERT INTO app.permit_template (org_id, id, name, legally_required, requires_number, created_by, updated_by)
                    VALUES (@o, @p, 'Confined space ' || substr(md5(random()::text), 1, 8), true, true, @a, @a)
                    """, O, ("p", pt), A);
                return await Sql.ExecAsync(c, InsertPermit, O, ("id", p), ("w", w), ("p", pt), ("u", o.TechId), A);
            }, commit: true);
            s = new Seeded(w, ws, s1, s2, ack, pt, p, meaning, t, v, src);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Guid ProbeId(Seeded s, string table) => table switch
    {
        "signature" => s.S2,
        "work_order_permit" => s.Permit,
        "work_order_safety_ack" => s.Ack,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "signature" => (InsertSignature, SignatureArgs(o.OrgId, Guid.CreateVersion7(), s.Order, "work_order", s.Order, o.TechId, "acknowledger", s.Meaning)),
        "work_order_permit" => (InsertPermit, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("p", s.PermitTemplate), ("u", o.TechId), ("a", System)]),
        "work_order_safety_ack" => (InsertAck, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("u", o.AdminId), ("snap", "[]"), ("a", System)]),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    /// <summary>One statement per table reaching the organization's rows (an UPDATE bumping row_version, or a read for the append-only table).</summary>
    public static TheoryData<string, string> Updates => new()
    {
        { "signature", "UPDATE app.signature SET row_version = row_version + 1 WHERE org_id = @t AND state = 'signed'" },
        { "work_order_permit", "UPDATE app.work_order_permit SET row_version = row_version + 1 WHERE org_id = @t AND status = 'current'" },
        { "work_order_safety_ack", "SELECT count(*) FROM app.work_order_safety_ack WHERE org_id = @t" },
    };

    public static TheoryData<string> UpdatableTables => ["signature", "work_order_permit"];

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    /// <summary>Runs the statement, then forces the deferred keys; returns the error (the savepoint is rolled back).</summary>
    private static async Task<PostgresException> AtCommit(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        await Sql.ExecAsync(c, sql, args);
        var ex = await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        await Sql.ExecAsync(c, "SET CONSTRAINTS ALL DEFERRED");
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

    [Fact] // M038: references stay inside the organization (23503 naming the key); a step names only a signature of itself (checked at commit); control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            (string, object?) O = ("o", a.OrgId), A = ("a", System);
            var orderOfB = await Isolated(c, InsertSignature, SignatureArgs(a.OrgId, Guid.CreateVersion7(), sb.Order, "work_order", sb.Order, a.TechId, "acknowledger", sa.Meaning));
            var meaningOfB = await Isolated(c, InsertSignature, SignatureArgs(a.OrgId, Guid.CreateVersion7(), sa.Order, "work_order", sa.Order, a.TechId, "acknowledger", sb.Meaning));
            var signerOfB = await Isolated(c, InsertSignature, SignatureArgs(a.OrgId, Guid.CreateVersion7(), sa.Order, "work_order", sa.Order, b.TechId, "acknowledger", sa.Meaning));
            var templateOfB = await Isolated(c, InsertPermit, O, ("id", Guid.CreateVersion7()), ("w", sa.Order), ("p", sb.PermitTemplate), ("u", a.TechId), A);
            var permitOrderOfB = await Isolated(c, InsertPermit, O, ("id", Guid.CreateVersion7()), ("w", sb.Order), ("p", sa.PermitTemplate), ("u", a.TechId), A);
            var ackUserOfB = await Isolated(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", sa.Order), ("u", b.TechId), ("snap", "[]"), A);
            var ackOrderOfB = await Isolated(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", sb.Order), ("u", a.TechId), ("snap", "[]"), A);
            // the step names B's signature, and its own order's signature of another subject (S2 signs the order): both refused at commit
            var stepSigOfB = await AtCommit(c, "UPDATE app.work_order_step SET signature_id = @s, row_version = row_version + 1 WHERE id = @id", ("s", sb.S1), ("id", sa.Step));
            var stepSigOfOrder = await AtCommit(c, "UPDATE app.work_order_step SET signature_id = @s, row_version = row_version + 1 WHERE id = @id", ("s", sa.S2), ("id", sa.Step));

            // control: A's own ids insert
            var own = await Sql.ExecAsync(c, InsertSignature, SignatureArgs(a.OrgId, Guid.CreateVersion7(), sa.Order, "work_order", sa.Order, a.TechId, "acknowledger", sa.Meaning));
            own += await Sql.ExecAsync(c, InsertPermit, O, ("id", Guid.CreateVersion7()), ("w", sa.Order), ("p", sa.PermitTemplate), ("u", a.TechId), A);
            own += await Sql.ExecAsync(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", sa.Order), ("u", a.AdminId), ("snap", "[]"), A);
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return (orderOfB, meaningOfB, signerOfB, templateOfB, permitOrderOfB, ackUserOfB, ackOrderOfB, stepSigOfB, stepSigOfOrder, own);
        });

        Assert.Equal("fk_signature_work_order_id", r.orderOfB.ConstraintName);
        Assert.Equal("fk_signature_meaning_id", r.meaningOfB.ConstraintName);
        // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer; a B person as signer in A's context
        // is now refused by that BEFORE INSERT backstop (not an active person of A, WW001 ck_signature_signer) before the key is checked
        Assert.Equal("WW001", r.signerOfB.SqlState);
        Assert.Equal("ck_signature_signer", r.signerOfB.ConstraintName);
        Assert.Equal("fk_work_order_permit_permit_template_id", r.templateOfB.ConstraintName);
        Assert.Equal("fk_work_order_permit_work_order_id", r.permitOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_safety_ack_user_id", r.ackUserOfB.ConstraintName);
        Assert.Equal("fk_work_order_safety_ack_work_order_id", r.ackOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_step_signature_id", r.stepSigOfB.ConstraintName);
        Assert.Equal("fk_work_order_step_signature_id", r.stepSigOfOrder.ConstraintName);
        Assert.Equal(3, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M038: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (UPDATE except the acknowledgement), never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator; the deferred signature keys; the session flag
    public async Task GivenM038_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
            // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer (tg_a_signature_signer, M095)
            // Run 9 Gate 4 K766 (disclosed): M111 (K761, S8) adds tg_b_signature_signed_at, the database floor of K740 signed_at (BEFORE INSERT)
            $"signature|{Rls}|True|False|False|tg_a_signature_signer,tg_b_signature_signed_at,{Std},tg_signature_frozen,tg_work_order_child_sealed",
            // Run 9 R5 (disclosed amendment, register K690): M099 adds tg_b_work_order_permit_subject and relaxes the permit columns (K532, D15)
            $"work_order_permit|{Rls}|True|False|False|tg_b_work_order_permit_subject_org,{Std},tg_work_order_child_sealed,tg_work_order_permit_terminal",
            $"work_order_safety_ack|{Rls}|False|False|False|{Std},tg_reject_update,tg_work_order_child_sealed",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // the seal on a signature fires on INSERT only (SG2 stays possible); on the permit and acknowledgement on INSERT and UPDATE
        Assert.Equal(["signature|INSERT", "work_order_permit|INSERT,UPDATE", "work_order_safety_ack|INSERT,UPDATE"], await Sql.RowsAsync(owner, """
            SELECT c.relname || '|' || concat_ws(',', CASE WHEN t.tgtype & 4 <> 0 THEN 'INSERT' END, CASE WHEN t.tgtype & 16 <> 0 THEN 'UPDATE' END)
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND t.tgname = 'tg_work_order_child_sealed' AND c.relname = ANY(@t) ORDER BY c.relname
            """, ("t", AllTables)));

        // the signature keys of steps and inspection records: deferred, carrying the subject's order and id
        var keys = await Sql.RowsAsync(owner, """
            SELECT conname || '|' || (SELECT relname FROM pg_class WHERE oid = confrelid) || '|' || condeferrable || '|' || condeferred || '|' || pg_get_constraintdef(oid)
            FROM pg_constraint WHERE conname IN ('fk_work_order_step_signature_id', 'fk_inspection_record_inspector_signature_id') ORDER BY conname
            """);
        Assert.Equal(2, keys.Count);
        Assert.StartsWith("fk_inspection_record_inspector_signature_id|signature|true|true|FOREIGN KEY (org_id, work_order_id, id, inspector_signature_id) REFERENCES ", keys[0]);
        Assert.StartsWith("fk_work_order_step_signature_id|signature|true|true|FOREIGN KEY (org_id, work_order_id, id, signature_id) REFERENCES ", keys[1]);
        Assert.All(keys, k => Assert.Contains("signature(org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED", k, StringComparison.Ordinal));

        // F62: app.session.shared_device_declared boolean NOT NULL DEFAULT false
        Assert.Equal("boolean|NO|false", (await Sql.RowsAsync(owner, """
            SELECT data_type || '|' || is_nullable || '|' || column_default FROM information_schema.columns
            WHERE table_schema = 'app' AND table_name = 'session' AND column_name = 'shared_device_declared'
            """)).Single());
    }

    [Theory] // M038: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    [Theory] // M038: an UPDATE that does not write row_version + 1 is refused (40001); with the bump the row's version moves by exactly one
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

    // ---------------------------------------------------------------- signatures (spec 10, 10.1; D9)

    [Fact] // spec 10: a signature is never altered (WW001; keys WW003); SG2 signed -> superseded needs when and why; a superseded signature never changes; D9 at the floor; one signed signature per subject, role and signer; control: the supersede passes
    public async Task GivenSignature_WhenContentChanged_ThenRefused_AndOnlySupersedeAllowed()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var name = await Isolated(c, "UPDATE app.signature SET signer_name = 'Someone Else', row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var hash = await Isolated(c, "UPDATE app.signature SET record_hash = sha256('tampered'::bytea), row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var meaning = await Isolated(c, "UPDATE app.signature SET meaning_label = 'Approved', row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var signedAt = await Isolated(c, "UPDATE app.signature SET signed_at = signed_at - interval '1 day', row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var subject = await Isolated(c, "UPDATE app.signature SET subject_id = @x, row_version = row_version + 1 WHERE id = @id", ("x", s.Step), ("id", s.S2));
            var noReason = await Isolated(c, "UPDATE app.signature SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.S2));

            // D9 and shape checks on insert
            Guid NewId() => Guid.CreateVersion7();
            var part11Pin = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.TechId, "acknowledger", s.Meaning, "part11", "pin", "personal"));
            var part11Credential = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.TechId, "acknowledger", s.Meaning, "part11", "credential", "personal"));
            var sharedSession = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.TechId, "acknowledger", s.Meaning, "simple", "session", "shared"));
            var wrongOrderSubject = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Step, b.TechId, "acknowledger", s.Meaning));
            var twice = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.AdminId, "verifier", s.Meaning, "simple", "pin", "shared"));
            // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer
            var shortHash = await Isolated(c, """
                INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                           auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'work_order', @w, @u, 'Sam Signer', 'acknowledger', @m, 'Completed', 'session', 'personal', now(), '\x0102'::bytea, @u, @a)
                """, ("o", b.OrgId), ("w", s.Order), ("u", b.TechId), ("m", s.Meaning), ("a", System));

            // control: part11 with password and second factor signs; SG2 supersedes with a reason; afterwards nothing changes
            var part11 = await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.TechId, "acknowledger", s.Meaning,
                "part11", "credential_and_second_factor", "shared"));
            var supersede = await Sql.ExecAsync(c, """
                UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Work order reopened', superseded_by_event_id = uuidv7(),
                  row_version = row_version + 1 WHERE id = @id
                """, ("id", s.S2));
            var afterSupersede = await Isolated(c, "UPDATE app.signature SET supersede_reason = 'Edited', row_version = row_version + 1 WHERE id = @id", ("id", s.S2));
            var unsupersede = await Isolated(c, """
                UPDATE app.signature SET state = 'signed', superseded_at = NULL, supersede_reason = NULL, superseded_by_event_id = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.S2));
            // once superseded, the same signer may sign the subject again
            var resign = await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), s.Order, "work_order", s.Order, b.AdminId, "verifier", s.Meaning, "simple", "pin", "shared"));
            return (name, hash, meaning, signedAt, subject, noReason, part11Pin, part11Credential, sharedSession, wrongOrderSubject, twice, shortHash,
                part11, supersede, afterSupersede, unsupersede, resign);
        });
        foreach (var ex in new[] { r.name, r.hash, r.meaning, r.signedAt, r.afterSupersede, r.unsupersede })
        {
            Assert.Equal("WW001", ex.SqlState);
        }

        Assert.Equal("WW003", r.subject.SqlState);
        Assert.Equal("ck_signature_superseded", r.noReason.ConstraintName);
        Assert.Equal("ck_signature_part11_method", r.part11Pin.ConstraintName);
        Assert.Equal("ck_signature_part11_method", r.part11Credential.ConstraintName);
        Assert.Equal("ck_signature_shared_method", r.sharedSession.ConstraintName);
        Assert.Equal("ck_signature_work_order_subject", r.wrongOrderSubject.ConstraintName);
        Assert.Equal("ux_signature_signed", r.twice.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.shortHash.SqlState);
        Assert.Equal(1, r.part11);
        Assert.Equal(1, r.supersede);
        Assert.Equal(1, r.resign);

        // no role may alter a signature's content, the owner included
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.signature SET signer_name = 'Owner', row_version = row_version + 1 WHERE id = @id", ("id", s.S1))).SqlState);
    }

    [Fact] // F61 seal: a closed order takes no new signature, acknowledgement or permit, and its permits do not change (WW001); since M044 (Gate 4 F149, CSE-7; disclosed Database Engineer edit, this test asserted the opposite before) a signature on it cannot be superseded either (WW001, reopen first); control: before the close all three are written
    public async Task GivenClosedOrder_WhenSigningAcknowledgingOrPermitting_ThenSealed_AndSupersedeSealedToo()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            Guid w = Guid.CreateVersion7(), sig = Guid.CreateVersion7(), permit = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, O, ("w", w), ("site", b.SiteId), ("loc", b.S.Room1), A);
            var before = await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, sig, w, "work_order", w, b.TechId, "completer", s.Meaning));
            before += await Sql.ExecAsync(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", w), ("u", b.TechId), ("snap", Snapshot), A);
            before += await Sql.ExecAsync(c, InsertPermit, O, ("id", permit), ("w", w), ("p", s.PermitTemplate), ("u", b.TechId), A);
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', row_version = row_version + 1 WHERE id = @w", ("w", w));

            var newSig = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, Guid.CreateVersion7(), w, "work_order", w, b.AdminId, "verifier", s.Meaning, "simple", "credential", "shared"));
            var newAck = await Isolated(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", w), ("u", b.AdminId), ("snap", "[]"), A);
            var newPermit = await Isolated(c, InsertPermit, O, ("id", Guid.CreateVersion7()), ("w", w), ("p", s.PermitTemplate), ("u", b.TechId), A);
            var cancel = await Isolated(c, """
                UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = now(), cancelled_by = @u, cancel_reason = 'Late', row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", permit));
            var supersede = await Isolated(c, """
                UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Returned by the verifier', row_version = row_version + 1 WHERE id = @id
                """, ("id", sig));
            return (before, newSig, newAck, newPermit, cancel, supersede);
        });
        Assert.Equal(3, r.before);
        foreach (var ex in new[] { r.newSig, r.newAck, r.newPermit, r.cancel, r.supersede })
        {
            Assert.Equal("WW001", ex.SqlState);
        }
    }

    // ---------------------------------------------------------------- safety acknowledgement (spec 8)

    [Fact] // spec 8: the acknowledgement is append-only (42501 for ww_app, WW001 for every role); the snapshot is a bounded array; a late entry carries its flag; control: a second acknowledgement inserts
    public async Task GivenSafetyAck_WhenChanged_ThenRefused_AndAppendOnly()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var update = await Isolated(c, "UPDATE app.work_order_safety_ack SET occurred_at = now() - interval '1 day', row_version = row_version + 1 WHERE id = @id", ("id", s.Ack));
            var notArray = await Isolated(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", s.Order), ("u", b.TechId), ("snap", """{"items":[]}"""), A);
            var tooMany = await Isolated(c, """
                INSERT INTO app.work_order_safety_ack (org_id, id, work_order_id, user_id, occurred_at, snapshot, created_by, updated_by)
                SELECT @o, uuidv7(), @w, @u, now(), (SELECT jsonb_agg(jsonb_build_object('kind', 'hazard', 'n', g)) FROM generate_series(1, 201) g), @a, @a
                """, O, ("w", s.Order), ("u", b.TechId), A);
            var lateReason = await Isolated(c, """
                INSERT INTO app.work_order_safety_ack (org_id, id, work_order_id, user_id, occurred_at, late_reason, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, now() - interval '2 hours', 'Entered after the shift', @a, @a)
                """, O, ("w", s.Order), ("u", b.TechId), A);
            var again = await Sql.ExecAsync(c, InsertAck, O, ("id", Guid.CreateVersion7()), ("w", s.Order), ("u", b.TechId), ("snap", Snapshot), A);
            return (update, notArray, tooMany, lateReason, again);
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.update.SqlState);
        Assert.Equal("ck_work_order_safety_ack_snapshot", r.notArray.ConstraintName);
        Assert.Equal("ck_work_order_safety_ack_snapshot", r.tooMany.ConstraintName);
        Assert.Equal("ck_work_order_safety_ack_late", r.lateReason.ConstraintName);
        Assert.Equal(1, r.again);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.work_order_safety_ack SET snapshot = '[]', row_version = row_version + 1 WHERE id = @id", ("id", s.Ack))).SqlState);
    }

    // ---------------------------------------------------------------- permits (spec 8; WOM-27)

    [Fact] // spec 8: the permit identity (order, template, number, entered by) never changes (WW003), the validity times may be corrected while current; expiry after issue; a cancel carries who, when and why; an expiry carries when; expired and cancelled permits never change (WW001); control: current -> cancelled and current -> expired pass
    public async Task GivenPermit_WhenChanged_ThenIdentityImmutable_AndTerminalStatesFrozen()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var number = await Isolated(c, "UPDATE app.work_order_permit SET permit_number = 'HW-EDIT', row_version = row_version + 1 WHERE id = @id", ("id", s.Permit));
            var template = await Isolated(c, "UPDATE app.work_order_permit SET permit_template_id = @p, row_version = row_version + 1 WHERE id = @id", ("p", Guid.CreateVersion7()), ("id", s.Permit));
            var enteredBy = await Isolated(c, "UPDATE app.work_order_permit SET entered_by = @u, row_version = row_version + 1 WHERE id = @id", ("u", b.AdminId), ("id", s.Permit));
            // control: the validity times of a current permit may be corrected (a backwards correction still fails the validity check)
            var correct = await Sql.ExecAsync(c, "UPDATE app.work_order_permit SET expires_at = expires_at + interval '1 hour', row_version = row_version + 1 WHERE id = @id", ("id", s.Permit));
            var backwards = await Isolated(c, """
                INSERT INTO app.work_order_permit (org_id, id, work_order_id, permit_template_id, issued_at, expires_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @p, now(), now() - interval '1 minute', @u, @a, @a)
                """, O, ("w", s.Order), ("p", s.PermitTemplate), ("u", b.TechId), A);
            var cancelNoReason = await Isolated(c, """
                UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = now(), cancelled_by = @u, row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", s.Permit));
            var expiredNoTime = await Isolated(c, "UPDATE app.work_order_permit SET status = 'expired', row_version = row_version + 1 WHERE id = @id", ("id", s.Permit));

            // control: one permit is cancelled, another expires; neither changes afterwards
            Guid p2 = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertPermit, O, ("id", p2), ("w", s.Order), ("p", s.PermitTemplate), ("u", b.TechId), A);
            var cancel = await Sql.ExecAsync(c, """
                UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = now(), cancelled_by = @u, cancel_reason = 'Wrong permit number', row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", s.Permit));
            var expire = await Sql.ExecAsync(c, "UPDATE app.work_order_permit SET status = 'expired', expired_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", p2));
            var reviveCancelled = await Isolated(c, """
                UPDATE app.work_order_permit SET status = 'current', cancelled_at = NULL, cancelled_by = NULL, cancel_reason = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Permit));
            var touchExpired = await Isolated(c, "UPDATE app.work_order_permit SET device_id = 'tablet-7', row_version = row_version + 1 WHERE id = @id", ("id", p2));
            return (number, template, enteredBy, correct, backwards, cancelNoReason, expiredNoTime, cancel, expire, reviveCancelled, touchExpired);
        });
        Assert.Equal("WW003", r.number.SqlState);
        Assert.Equal("WW003", r.template.SqlState);
        Assert.Equal("WW003", r.enteredBy.SqlState);
        Assert.Equal(1, r.correct);
        Assert.Equal("ck_work_order_permit_validity", r.backwards.ConstraintName);
        Assert.Equal("ck_work_order_permit_cancelled", r.cancelNoReason.ConstraintName);
        Assert.Equal("ck_work_order_permit_expired", r.expiredNoTime.ConstraintName);
        Assert.Equal(1, r.cancel);
        Assert.Equal(1, r.expire);
        Assert.Equal("WW001", r.reviveCancelled.SqlState);
        Assert.Equal("WW001", r.touchExpired.SqlState);
    }

    // ---------------------------------------------------------------- shared-device session flag (F62)

    [Fact] // F62: a staff session may declare the shared device; a badge or API session may not (the badge kind is already shared); the flag never changes once issued (WW003); control: a declared staff session inserts and its other columns still change
    public async Task GivenSession_WhenSharedDeviceDeclared_ThenStaffOnly_AndImmutable()
    {
        var (_, b) = await OrgsAsync();
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            const string Insert = """
                INSERT INTO app.session (org_id, id, user_id, kind, token_hash, started_at, last_activity_at, idle_expires_at, absolute_expires_at, shared_device_declared, created_by, updated_by)
                VALUES (@o, @id, @u, @kind, sha256(convert_to(@id::text, 'UTF8')), now(), now(), now() + interval '10 minutes', now() + interval '12 hours', @shared, @a, @a)
                """;
            (string, object?) O = ("o", b.OrgId), U = ("u", b.TechId), A = ("a", System);
            var api = await Isolated(c, Insert, O, ("id", Guid.CreateVersion7()), U, ("kind", "api"), ("shared", true), A);
            var badge = await Isolated(c, Insert, O, ("id", Guid.CreateVersion7()), U, ("kind", "shared_device"), ("shared", true), A);
            var id = Guid.CreateVersion7();
            var staff = await Sql.ExecAsync(c, Insert, O, ("id", id), U, ("kind", "staff"), ("shared", true), A);
            var flip = await Isolated(c, "UPDATE app.session SET shared_device_declared = false, row_version = row_version + 1 WHERE id = @id", ("id", id));
            var touch = await Sql.ExecAsync(c, "UPDATE app.session SET last_activity_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", id));
            var defaulted = await Sql.ScalarAsync<bool>(c, """
                INSERT INTO app.session (org_id, id, user_id, kind, token_hash, started_at, last_activity_at, idle_expires_at, absolute_expires_at, created_by, updated_by)
                VALUES (@o, @id, @u, 'staff', sha256(convert_to(@id::text, 'UTF8')), now(), now(), now() + interval '30 minutes', now() + interval '12 hours', @a, @a)
                RETURNING shared_device_declared
                """, O, ("id", Guid.CreateVersion7()), U, A);
            return (api, badge, staff, flip, touch, defaulted);
        });
        Assert.Equal("ck_session_shared_device_declared", r.api.ConstraintName);
        Assert.Equal("ck_session_shared_device_declared", r.badge.ConstraintName);
        Assert.Equal(1, r.staff);
        Assert.Equal("WW003", r.flip.SqlState);
        Assert.Equal(1, r.touch);
        Assert.False(r.defaulted);
    }

    // ---------------------------------------------------------------- seeds (rules, notification types, record types)

    [Fact] // F62/F63: rule set workorders.signature is seeded approved with the eight values (six, plus the two of review round 2 F167) and a citation; the three notification types with templates; signature and work_order_permit registered regulated following work_order, work_order_safety_ack following work_order, none purged
    public async Task GivenSystemSeed_WhenReadingSignatureRulesTypesAndRecordTypes_ThenSeeded()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var values = await Sql.RowsAsync(owner, """
            SELECT v.rule_key || '|' || v.value_kind || '|' || coalesce(v.value_number::numeric(24,0)::text, v.value_bool::text) || '|' || coalesce(v.unit, '-')
            FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'workorders.signature' AND s.status = 'approved' ORDER BY v.rule_key COLLATE "C"
            """);
        Assert.Equal(
        [
            // Run 15 G4 (disclosed amendment, RG-2): Run 15 R3 (REC-33, PD12; M268, system-seed.json) adds the ninth value, the signing
            // disable count, seeded 0 (off) in this rule set
            "signature.failure_disable_count|number|0|failed attempts",
            "signature.failure_throttle_count|number|3|failed attempts",
            "signature.failure_window_minutes|number|10|minutes",
            "signature.failures_notice_count|number|5|failed attempts",
            "signature.part11_enabled|bool|false|-",
            // review round 2 F167 (disclosed edit, orchestrator contract G4_review_round2_contract.md): the two PIN suspension values added
            "signature.pin_failures_suspend_count|number|10|attempts",
            "signature.pin_failures_suspend_hours|number|24|hours",
            "signature.shared_idle_minutes|number|10|minutes",
            "signature.throttle_seconds|number|30|seconds",
        ], values);
        var citation = (await Sql.RowsAsync(owner, "SELECT source_citation FROM rules.rule_set WHERE org_id IS NULL AND name = 'workorders.signature'")).Single();
        Assert.InRange(citation.Length, 1, 499);

        await using var super = await fx.OpenAsync(DbRole.Super); // the platform templates (org_id null) are read past row-level security
        Assert.Equal(["signature.failures|1", "work_order_gate_override|1", "work_order_permit_expired|1"], await Sql.RowsAsync(super, """
            SELECT t.code || '|' || (SELECT count(DISTINCT x.id) FILTER (WHERE x.org_id IS NULL) FROM app.notification_template x WHERE x.notification_type_id = t.id AND x.channel = 'email')
            FROM platform.notification_type t WHERE t.code IN ('work_order_gate_override', 'work_order_permit_expired', 'signature.failures') ORDER BY t.code
            """));

        Assert.Equal(
        [
            "signature|app.signature|created|true|false|work_order|work_order_id",
            "work_order_permit|app.work_order_permit|created|true|false|work_order|work_order_id",
            "work_order_safety_ack|app.work_order_safety_ack|created|false|false|work_order|work_order_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('signature', 'work_order_permit', 'work_order_safety_ack') ORDER BY t.code
            """));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M038: the entities round-trip through the hand-written EF mapping (bytea hash, jsonb snapshot, the session flag); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM038Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var ack = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new WorkOrderSafetyAck
            {
                OrgId = b.OrgId, Id = ack, WorkOrderId = s.Order, UserId = b.AdminId, OccurredAt = DateTimeOffset.UtcNow, Snapshot = Snapshot,
                CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var sig = await db.Set<Signature>().SingleAsync(x => x.Id == s.S1);
            Assert.Equal(32, sig.RecordHash.Length);
            Assert.Equal(SignatureValues.SubjectWorkOrderStep, sig.SubjectType);
            Assert.Equal(s.Step, sig.SubjectId);
            Assert.Equal(SignatureValues.Signed, sig.State);
            var step = await db.Set<WorkOrderStep>().SingleAsync(x => x.Id == s.Step);
            Assert.Equal(s.S1, step.SignatureId);
            var permit = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == s.Permit);
            Assert.True(permit.ExpiresAt > permit.IssuedAt);
            var row = await db.Set<WorkOrderSafetyAck>().SingleAsync(x => x.Id == ack);
            Assert.Contains("\"hazard\"", row.Snapshot, StringComparison.Ordinal);
            Assert.False(await db.Set<Session>().AnyAsync(x => x.SharedDeviceDeclared && x.Kind != "staff"));
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<Signature>().AnyAsync(x => x.Id == s.S1));
            Assert.False(await db.Set<WorkOrderPermit>().AnyAsync(x => x.Id == s.Permit));
            Assert.False(await db.Set<WorkOrderSafetyAck>().AnyAsync(x => x.Id == ack));
            return true;
        });
    }
}
