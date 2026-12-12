using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R6a, migration M041 (Database Engineer; R6a contract forks F91, F92, F95, F96, F97, F99, F102; Functional
/// Spec Closeout v1 sections 3, 4, 6.1, 6.2, 7, 8 and 9.1). At the database floor, for the two new tables (failure_code,
/// work_order_closeout): as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each refusal
/// paired with a negative control from B's own context; foreign keys stay inside the organization (a round's signatures are
/// signatures of that round on its order); RLS, grants and triggers as designed; DELETE refused for ww_app (42501) and by
/// tg_reject_delete for every role (WW002); every UPDATE bumps row_version by one (40001 otherwise). A closeout round moves
/// only along spec 6.1, its completion content never changes, its verifier is never its completer, its cost snapshot is
/// whole and then frozen; the round is sealed with the order, so the close (WO14) writes the round and the signature
/// BEFORE the order's status UPDATE. app.work_order.sealed_regulated decides the freeze when the close wrote it (F91), the
/// M030 live rule only when it is null. app.work_order_asset gains the failure columns (codes of the matching kind, "Other"
/// text up to 200); app.work_order_status_event gains implicit_start (start only). Seeds: rule set workorders.closeout, the
/// record types, the config list "Remote verification method" and the starter failure lists. Synthetic data only; every
/// write that is not seed data is rolled back.
/// </summary>
public sealed class CloseoutIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["failure_code", "work_order_closeout"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'CLO-' || substr(md5(random()::text), 1, 10), 'Closeout probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               @lvl,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertLine = """
        INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by)
        VALUES (@o, @id, @w, @asset, 1, @a, @a)
        """;

    private const string InsertRound = """
        INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, verification_mode, state,
                                             self_cert_reason, created_by, updated_by)
        VALUES (@o, @id, @w, @n, 'breakdown', @u, now(), 'found', @mode, @state, @scr, @a, @a)
        """;

    private const string InsertCode = """
        INSERT INTO app.failure_code (org_id, id, kind, code, label, asset_class_id, created_by, updated_by)
        VALUES (@o, @id, @kind, @code, 'Probe code', @cls, @a, @a)
        """;

    // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer
    private const string InsertSignature = """
        INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                   auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
        VALUES (@o, @id, @w, @st, @sid, @u, 'Sam Signer', @role, @m, 'Verified', 'session', 'personal', now(), sha256(convert_to(@sid::text, 'UTF8')), @u, @a)
        """;

    private const string Close = "UPDATE app.work_order SET status = 'closed', sealed_regulated = @sr, row_version = row_version + 1 WHERE id = @w";
    private const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid Admin2Id => O.Admin2Id;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: open order W (breakdown) with asset line L (asset A1), a cause code C scoped to the
    /// pump class, round R1 of W (awaiting_verification, separate_verifier, completed by the technician) with the
    /// technician's completer signature G on it, the signature meaning "verified" and the remote method "phone". W is never
    /// closed (the seal tests use orders of their own).
    /// </summary>
    private sealed record Seeded(Guid Order, Guid Line, Guid Asset, Guid Code, Guid Round, Guid Signature, Guid Meaning, Guid Phone);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m041-iso-a"), await OrgAsync("m041-iso-b"));

    private static async Task<Guid> ValueAsync(NpgsqlConnection c, string area, string list, string code) => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = @area AND l.name_normalized = @list AND v.code = @code
        """, ("area", area), ("list", list), ("code", code));

    private static async Task<Guid> StarterAsync(NpgsqlConnection c, string kind, string code) => await Sql.ScalarAsync<Guid>(c,
        "SELECT id FROM app.failure_code WHERE kind = @k AND code = @c AND asset_class_id IS NULL", ("k", kind), ("c", code));

    private static string NewCode() => "probe_" + Guid.NewGuid().ToString("N")[..10];

    private static (string, object?)[] RoundArgs(Guid org, Guid id, Guid order, int round, Guid completer, string mode = "separate_verifier",
        string state = "awaiting_verification", string? selfCert = null) =>
        [("o", org), ("id", id), ("w", order), ("n", round), ("u", completer), ("mode", mode), ("state", state), ("scr", selfCert), ("a", System)];

    private static (string, object?)[] SignatureArgs(Guid org, Guid id, Guid order, string subjectType, Guid subject, Guid signer, string role, Guid meaning) =>
        [("o", org), ("id", id), ("w", order), ("st", subjectType), ("sid", subject), ("u", signer), ("role", role), ("m", meaning), ("a", System)];

    private static (string, object?)[] OrderArgs(Org o, Guid w, string level = "breakdown") =>
        [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("lvl", level), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var asset = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "CLO-" + Guid.NewGuid().ToString("N")[..8]);
            Guid w = Guid.CreateVersion7(), line = Guid.CreateVersion7(), code = Guid.CreateVersion7(), round = Guid.CreateVersion7(), sig = Guid.CreateVersion7();
            Guid meaning = Guid.Empty, phone = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                meaning = await ValueAsync(c, "checklists", "signature meaning", "verified");
                phone = await ValueAsync(c, "work_orders", "remote verification method", "phone");
                (string, object?) O = ("o", o.OrgId), A = ("a", System);
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
                await Sql.ExecAsync(c, InsertLine, O, ("id", line), ("w", w), ("asset", asset), A);
                await Sql.ExecAsync(c, InsertCode, O, ("id", code), ("kind", "cause"), ("code", NewCode()), ("cls", o.S.PumpClass), A);
                await Sql.ExecAsync(c, InsertRound, RoundArgs(o.OrgId, round, w, 1, o.TechId));
                await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o.OrgId, sig, w, "work_order_closeout", round, o.TechId, "completer", meaning));
                return await Sql.ExecAsync(c, "UPDATE app.work_order_closeout SET completer_signature_id = @g, row_version = row_version + 1 WHERE id = @r",
                    ("g", sig), ("r", round));
            }, commit: true);
            s = new Seeded(w, line, asset, code, round, sig, meaning, phone);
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
        "failure_code" => s.Code,
        "work_order_closeout" => s.Round,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args) (a superseded round, so the live-round index is not touched).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "failure_code" => (InsertCode, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("kind", "remedy"), ("code", NewCode()), ("cls", null), ("a", System)]),
        "work_order_closeout" => ("""
            INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, verification_mode, state,
                                                 superseded_at, created_by, updated_by)
            VALUES (@o, @id, @w, @n, 'routine', @u, now(), 'nothing_found', 'none', 'superseded', now(), @a, @a)
            """, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("n", Random.Shared.Next(100, 1_000_000)), ("u", o.TechId), ("a", System)]),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "failure_code", "UPDATE app.failure_code SET label = label, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_closeout", "UPDATE app.work_order_closeout SET updated_by = updated_by, row_version = row_version + 1 WHERE org_id = @t AND state = 'awaiting_verification'" },
    };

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
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit: true));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId))) > 0, $"negative control: B's context must reach its {table} rows");
    }

    [Fact] // M041: references stay inside the organization (23503 naming the key); a round names only a signature OF ITSELF; a failure column names a code of its own kind; control: A's own ids insert and update
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the signature keys are deferred to commit; check them at once here
            (string, object?) O = ("o", a.OrgId), A = ("a", System), R = ("r", sa.Round);
            Guid NewId() => Guid.CreateVersion7();
            var other = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(a, other));

            var roundOrderOfB = await Isolated(c, InsertRound, RoundArgs(a.OrgId, NewId(), sb.Order, 1, a.TechId));
            var roundCompleterOfB = await Isolated(c, InsertRound, RoundArgs(a.OrgId, NewId(), other, 1, b.TechId));
            var verifierOfB = await Isolated(c, "UPDATE app.work_order_closeout SET verifier_user_id = @v, verified_at = now(), row_version = row_version + 1 WHERE id = @r",
                ("v", b.AdminId), R);
            var returnerOfB = await Isolated(c, """
                UPDATE app.work_order_closeout SET state = 'returned', return_reason = 'Redo', returned_by = @v, returned_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.AdminId), R);
            var methodOfB = await Isolated(c, "UPDATE app.work_order_closeout SET remote_method_id = @m, remote_at = now(), row_version = row_version + 1 WHERE id = @r",
                ("m", sb.Phone), R);
            // B's signature id, and one of A's own signatures whose subject is the order, not the round
            var signatureOfB = await Isolated(c, "UPDATE app.work_order_closeout SET verifier_signature_id = @g, row_version = row_version + 1 WHERE id = @r",
                ("g", sb.Signature), R);
            var orderSignature = NewId();
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(a.OrgId, orderSignature, sa.Order, "work_order", sa.Order, a.AdminId, "verifier", sa.Meaning));
            var signatureOfOtherSubject = await Isolated(c, "UPDATE app.work_order_closeout SET verifier_signature_id = @g, row_version = row_version + 1 WHERE id = @r",
                ("g", orderSignature), R);
            var codeClassOfB = await Isolated(c, InsertCode, O, ("id", NewId()), ("kind", "cause"), ("code", NewCode()), ("cls", b.S.PumpClass), A);
            // B's code from A's line: the kind check reads A's codes only (and the key is (org_id, id)), so it is refused
            var lineCodeOfB = await Isolated(c, "UPDATE app.work_order_asset SET cause_id = @f, row_version = row_version + 1 WHERE id = @l", ("f", sb.Code), ("l", sa.Line));
            var observed = await StarterAsync(c, "observed_failure", "leak");
            var wrongKind = await Isolated(c, "UPDATE app.work_order_asset SET cause_id = @f, row_version = row_version + 1 WHERE id = @l", ("f", observed), ("l", sa.Line));

            // control: A's own ids
            var own = await Sql.ExecAsync(c, InsertRound, RoundArgs(a.OrgId, NewId(), other, 1, a.TechId));
            own += await Sql.ExecAsync(c, InsertCode, O, ("id", NewId()), ("kind", "cause"), ("code", NewCode()), ("cls", a.S.PumpClass), A);
            own += await Sql.ExecAsync(c, """
                UPDATE app.work_order_asset SET observed_failure_id = @of, cause_id = @cf, cause_other_text = 'Seal was dry', row_version = row_version + 1 WHERE id = @l
                """, ("of", observed), ("cf", sa.Code), ("l", sa.Line));
            var verifierSig = NewId();
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(a.OrgId, verifierSig, sa.Order, "work_order_closeout", sa.Round, a.AdminId, "verifier", sa.Meaning));
            own += await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET verifier_user_id = @v, verifier_signature_id = @g, verified_at = now(), remote_method_id = @m, remote_at = now(),
                       row_version = row_version + 1 WHERE id = @r
                """, ("v", a.AdminId), ("g", verifierSig), ("m", sa.Phone), R);
            return (roundOrderOfB, roundCompleterOfB, verifierOfB, returnerOfB, methodOfB, signatureOfB, signatureOfOtherSubject, codeClassOfB, lineCodeOfB, wrongKind, own);
        });

        Assert.Equal("fk_work_order_closeout_work_order_id", r.roundOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_completed_by", r.roundCompleterOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_verifier_user_id", r.verifierOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_returned_by", r.returnerOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_remote_method_id", r.methodOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_verifier_signature_id", r.signatureOfB.ConstraintName);
        Assert.Equal("fk_work_order_closeout_verifier_signature_id", r.signatureOfOtherSubject.ConstraintName);
        Assert.Equal("fk_failure_code_asset_class_id", r.codeClassOfB.ConstraintName);
        Assert.Equal(CloseoutValues.FailureKindCheck, r.lineCodeOfB.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.wrongKind.SqlState);
        Assert.Equal(CloseoutValues.FailureKindCheck, r.wrongKind.ConstraintName);
        Assert.Equal(4, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M041: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT/UPDATE, never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator; the additive columns and their validated keys
    public async Task GivenM041_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname COLLATE "C"
            """, ("t", AllTables));
        const string Std = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True|True|False|False";
        Assert.Equal(
        [
            $"failure_code|{Rls}|{Std}",
            $"work_order_closeout|{Rls}|tg_a_work_order_child_sealed,{Std},tg_work_order_closeout_frozen", // the seal fires first (name order)
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // the unique keys: one code per org, kind, class and code (nulls not distinct); one round number and one live round per order
        Assert.Equal("UNIQUE NULLS NOT DISTINCT (org_id, kind, asset_class_id, code)",
            await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'uq_failure_code_code'"));
        var live = (await Sql.RowsAsync(owner, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'app' AND indexname = 'ux_work_order_closeout_live'")).Single();
        Assert.Contains("UNIQUE INDEX", live, StringComparison.Ordinal);
        Assert.Contains("(org_id, work_order_id) WHERE (state <> ALL (ARRAY['returned'::text, 'superseded'::text]))", live, StringComparison.Ordinal);

        // the additive keys are validated; the signature keys are deferred to commit
        Assert.Equal(
        [
            "ck_work_order_status_event_implicit_start|true|false",
            "fk_work_order_asset_cause_id|true|false",
            "fk_work_order_asset_failed_component_id|true|false",
            "fk_work_order_asset_how_detected_id|true|false",
            "fk_work_order_asset_mechanism_id|true|false",
            "fk_work_order_asset_observed_failure_id|true|false",
            "fk_work_order_asset_remedy_id|true|false",
            "fk_work_order_closeout_completer_signature_id|true|true",
            "fk_work_order_closeout_verifier_signature_id|true|true",
        ], await Sql.RowsAsync(owner, """
            SELECT conname || '|' || convalidated || '|' || condeferred FROM pg_constraint
            WHERE conname IN ('ck_work_order_status_event_implicit_start', 'fk_work_order_asset_observed_failure_id', 'fk_work_order_asset_cause_id',
                              'fk_work_order_asset_mechanism_id', 'fk_work_order_asset_failed_component_id', 'fk_work_order_asset_how_detected_id',
                              'fk_work_order_asset_remedy_id', 'fk_work_order_closeout_completer_signature_id', 'fk_work_order_closeout_verifier_signature_id')
            ORDER BY conname COLLATE "C"
            """));
        Assert.Equal(
        [
            "work_order_asset|cause_id|uuid|YES|null",
            "work_order_asset|cause_other_text|text|YES|null",
            "work_order_asset|failed_component_id|uuid|YES|null",
            "work_order_asset|failed_component_other_text|text|YES|null",
            "work_order_asset|how_detected_id|uuid|YES|null",
            "work_order_asset|how_detected_other_text|text|YES|null",
            "work_order_asset|mechanism_id|uuid|YES|null",
            "work_order_asset|mechanism_other_text|text|YES|null",
            "work_order_asset|observed_failure_id|uuid|YES|null",
            "work_order_asset|observed_failure_other_text|text|YES|null",
            "work_order_asset|remedy_id|uuid|YES|null",
            "work_order_asset|remedy_other_text|text|YES|null",
            "work_order_status_event|implicit_start|boolean|NO|false",
            "work_order|sealed_regulated|boolean|YES|null", // "C" collation: '_' sorts before '|'
        ], await Sql.RowsAsync(owner, """
            SELECT table_name || '|' || column_name || '|' || data_type || '|' || is_nullable || '|' || coalesce(column_default, 'null') FROM information_schema.columns
            WHERE table_schema = 'app' AND ((table_name = 'work_order' AND column_name = 'sealed_regulated')
               OR (table_name = 'work_order_asset' AND (column_name LIKE '%\_id' AND column_name IN ('observed_failure_id','cause_id','mechanism_id','failed_component_id','how_detected_id','remedy_id')
                                                       OR column_name LIKE '%\_other\_text'))
               OR (table_name = 'work_order_status_event' AND column_name = 'implicit_start'))
            ORDER BY (table_name || '|' || column_name) COLLATE "C"
            """));
    }

    [Theory] // M041: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    [Theory] // M041: an UPDATE that does not write row_version + 1 is refused (40001); with the bump the row's version moves by exactly one
    [MemberData(nameof(Tables))]
    public async Task GivenRow_WhenUpdatedWithoutBump_ThenRefused_AndBumpMovesVersionByOne(string table)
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

    // ---------------------------------------------------------------- closeout rounds (spec 4, 6.1, 6.2, 9.1)

    [Fact] // 6.1/6.2/9.1: the shape checks (mode and state agree, self-cert reason, return reason, one live round); the verifier is never the completer; a verification is signed; the content is immutable; the state moves only along 6.1; the snapshot is whole and frozen; superseded is terminal
    public async Task GivenRound_WhenChangedOutsideSpec61_ThenRefused_AndVerifyThenSupersedeWorks()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid w = Guid.CreateVersion7(), round = Guid.CreateVersion7(), sig = Guid.CreateVersion7();
            (string, object?) R = ("r", round);
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            Task<PostgresException> Insert(string mode, string state, string? scr = null) =>
                Isolated(c, InsertRound, RoundArgs(b.OrgId, Guid.CreateVersion7(), w, 9, b.TechId, mode, state, scr));
            var recordedVerifier = await Insert("separate_verifier", "recorded");
            var certifiedNoReason = await Insert("self_certify", "certified");
            var reasonWithoutSelfCert = await Insert("none", "recorded", "Low risk");
            var returnedNoReason = await Insert("separate_verifier", "returned");
            var w0 = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w0));
            var certified = await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, Guid.CreateVersion7(), w0, 1, b.TechId, "self_certify", "certified", "Low-risk asset"));

            await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, round, w, 1, b.TechId));
            var secondLive = await Isolated(c, InsertRound, RoundArgs(b.OrgId, Guid.CreateVersion7(), w, 2, b.TechId, "none", "recorded"));
            var backToRecorded = await Isolated(c, "UPDATE app.work_order_closeout SET state = 'recorded', verification_mode = 'none', row_version = row_version + 1 WHERE id = @r", R);
            var completerVerifies = await Isolated(c, "UPDATE app.work_order_closeout SET verifier_user_id = @v, verified_at = now(), row_version = row_version + 1 WHERE id = @r",
                ("v", b.TechId), R);
            var unsignedVerify = await Isolated(c, "UPDATE app.work_order_closeout SET state = 'verified', verifier_user_id = @v, verified_at = now(), row_version = row_version + 1 WHERE id = @r",
                ("v", b.Admin2Id), R);
            var findingChange = await Isolated(c, "UPDATE app.work_order_closeout SET finding = 'nothing_found', row_version = row_version + 1 WHERE id = @r", R);
            var modeChange = await Isolated(c, "UPDATE app.work_order_closeout SET verification_mode = 'none', row_version = row_version + 1 WHERE id = @r", R);
            var totalWrong = await Isolated(c, """
                UPDATE app.work_order_closeout SET labor_cost = 100, other_cost = 20, total_cost = 100, rate_missing_count = 0, cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, R);
            var missingRateNotIncomplete = await Isolated(c, """
                UPDATE app.work_order_closeout SET labor_cost = 100, other_cost = 20, total_cost = 120, rate_missing_count = 2, cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, R);
            var partialSnapshot = await Isolated(c, "UPDATE app.work_order_closeout SET labor_cost = 100, row_version = row_version + 1 WHERE id = @r", R);

            // control: V2 (sign first, then the round) with the whole snapshot; parts stay null ("Not available")
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, sig, w, "work_order_closeout", round, b.Admin2Id, "verifier", s.Meaning));
            var verify = await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET state = 'verified', verifier_user_id = @v, verifier_signature_id = @g, verified_at = now(), verified_recorded_at = now(),
                       exception_kind = 'creator_may_verify', labor_cost = 100, other_cost = 20, total_cost = 120, rate_missing_count = 1, incomplete_cost = true,
                       cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), ("g", sig), R);
            var verifierChange = await Isolated(c, "UPDATE app.work_order_closeout SET verifier_user_id = @v, row_version = row_version + 1 WHERE id = @r", ("v", b.AdminId), R);
            var costChange = await Isolated(c, "UPDATE app.work_order_closeout SET labor_cost = 90, total_cost = 110, row_version = row_version + 1 WHERE id = @r", R);
            var verifiedToReturned = await Isolated(c, """
                UPDATE app.work_order_closeout SET state = 'returned', return_reason = 'x', returned_by = @v, returned_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), R);
            var supersede = await Sql.ExecAsync(c, "UPDATE app.work_order_closeout SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @r", R);
            var afterSupersede = await Isolated(c, "UPDATE app.work_order_closeout SET updated_by = updated_by, row_version = row_version + 1 WHERE id = @r", R);
            var parts = await Sql.ScalarAsync<bool>(c, "SELECT parts_cost IS NULL AND currency = 'USD' FROM app.work_order_closeout WHERE id = @r", R);
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the signature key holds
            return (recordedVerifier, certifiedNoReason, reasonWithoutSelfCert, returnedNoReason, certified, secondLive, backToRecorded, completerVerifies,
                unsignedVerify, findingChange, modeChange, totalWrong, missingRateNotIncomplete, partialSnapshot, verify, verifierChange, costChange,
                verifiedToReturned, supersede, afterSupersede, parts);
        });
        Assert.Equal("ck_work_order_closeout_mode", r.recordedVerifier.ConstraintName);
        Assert.Equal("ck_work_order_closeout_self_cert", r.certifiedNoReason.ConstraintName);
        Assert.Equal("ck_work_order_closeout_self_cert", r.reasonWithoutSelfCert.ConstraintName);
        Assert.Equal("ck_work_order_closeout_returned", r.returnedNoReason.ConstraintName);
        Assert.Equal(1, r.certified);
        Assert.Equal(CloseoutValues.LiveRoundIndex, r.secondLive.ConstraintName);
        Assert.Equal("WW001", r.backToRecorded.SqlState);
        Assert.Equal(CloseoutValues.VerifierCheck, r.completerVerifies.ConstraintName);
        Assert.Equal("ck_work_order_closeout_verified", r.unsignedVerify.ConstraintName);
        Assert.Equal("WW003", r.findingChange.SqlState);
        Assert.Equal("WW003", r.modeChange.SqlState);
        Assert.Equal("ck_work_order_closeout_cost", r.totalWrong.ConstraintName);
        Assert.Equal("ck_work_order_closeout_cost", r.missingRateNotIncomplete.ConstraintName);
        Assert.Equal("ck_work_order_closeout_cost", r.partialSnapshot.ConstraintName);
        Assert.Equal(1, r.verify);
        Assert.Equal("WW003", r.verifierChange.SqlState);
        Assert.Equal("WW003", r.costChange.SqlState);
        Assert.Equal("WW001", r.verifiedToReturned.SqlState);
        Assert.Equal(1, r.supersede);
        Assert.Equal("WW001", r.afterSupersede.SqlState);
        Assert.True(r.parts);
    }

    [Fact] // V4/V3: awaiting_verification returns with a reason (then only supersede), or is verified remotely with method and time; separate_verifier may become remote_on_call, nothing else
    public async Task GivenAwaitingRound_WhenReturnedOrRemotelyVerified_ThenOnlyAlongSpec61()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid w1 = Guid.CreateVersion7(), w2 = Guid.CreateVersion7(), r1 = Guid.CreateVersion7(), r2 = Guid.CreateVersion7(), sig = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w1));
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w2, "safety_critical"));
            await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, r1, w1, 1, b.TechId));
            await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, r2, w2, 1, b.TechId));
            var returned = await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET state = 'returned', return_reason = 'Guard not refitted', returned_by = @v, returned_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), ("r", r1));
            var returnedToVerified = await Isolated(c, "UPDATE app.work_order_closeout SET state = 'awaiting_verification', row_version = row_version + 1 WHERE id = @r", ("r", r1));
            var nextRound = await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, Guid.CreateVersion7(), w1, 2, b.TechId)); // a returned round is not live
            var remoteNoMethod = await Isolated(c, """
                UPDATE app.work_order_closeout SET state = 'remote_verified', verification_mode = 'remote_on_call', verifier_user_id = @v, verified_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), ("r", r2));
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, sig, w2, "work_order_closeout", r2, b.Admin2Id, "verifier", s.Meaning));
            var remote = await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET state = 'remote_verified', verification_mode = 'remote_on_call', verifier_user_id = @v, verifier_signature_id = @g,
                       verified_at = now(), remote_method_id = @m, remote_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), ("g", sig), ("m", s.Phone), ("r", r2));
            var modeBack = await Isolated(c, "UPDATE app.work_order_closeout SET verification_mode = 'separate_verifier', row_version = row_version + 1 WHERE id = @r", ("r", r2));
            return (returned, returnedToVerified, nextRound, remoteNoMethod, remote, modeBack);
        });
        Assert.Equal(1, r.returned);
        Assert.Equal("WW001", r.returnedToVerified.SqlState);
        Assert.Equal(1, r.nextRound);
        Assert.Equal("ck_work_order_closeout_remote", r.remoteNoMethod.ConstraintName); // no method (the signature is missing too; the remote check reports first)
        Assert.Equal(1, r.remote);
        Assert.Equal("WW003", r.modeBack.SqlState);
    }

    // ---------------------------------------------------------------- the seal and the WO14 write order (F102)

    [Fact] // WO14: the round, the verifier's signature and the snapshot written BEFORE the order's status UPDATE commit together; after the close no round or signature is written or changed (WW001); control: closing first makes the round write fail
    public async Task GivenClose_WhenRoundWrittenBeforeStatusUpdate_ThenCommits_AndAfterCloseSealed()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid w = Guid.CreateVersion7(), round = Guid.CreateVersion7();
        await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            return await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, round, w, 1, b.TechId));
        }, commit: true);

        // the documented order, committed: signature, round, then the order
        var closed = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var sig = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, sig, w, "work_order_closeout", round, b.Admin2Id, "verifier", s.Meaning));
            await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET state = 'verified', verifier_user_id = @v, verifier_signature_id = @g, verified_at = now(),
                       labor_cost = 0, other_cost = 0, total_cost = 0, rate_missing_count = 0, cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("v", b.Admin2Id), ("g", sig), ("r", round));
            return await Sql.ExecAsync(c, """
                UPDATE app.work_order SET status = 'closed', sealed_regulated = false, labor_cost = 0, other_cost = 0, total_cost = 0, cost_frozen_at = now(),
                       first_closed_at = now(), last_closed_at = now(), row_version = row_version + 1 WHERE id = @w
                """, ("w", w));
        }, commit: true);
        Assert.Equal(1, closed);

        var sealedWrites = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var update = await Isolated(c, "UPDATE app.work_order_closeout SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @r", ("r", round));
            var (newRound, newRoundArgs) = NewRow("work_order_closeout", b, s with { Order = w });
            var insert = await Isolated(c, newRound, newRoundArgs);
            var signature = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, Guid.CreateVersion7(), w, "work_order_closeout", round, b.AdminId, "verifier", s.Meaning));
            return (update, insert, signature);
        });
        Assert.Equal("WW001", sealedWrites.update.SqlState);
        Assert.Equal("WW001", sealedWrites.insert.SqlState);
        Assert.Equal("WW001", sealedWrites.signature.SqlState);

        // control: the wrong order (close first, then the round) is refused at the round write
        var wrongOrder = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid w2 = Guid.CreateVersion7(), r2 = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w2));
            await Sql.ExecAsync(c, InsertRound, RoundArgs(b.OrgId, r2, w2, 1, b.TechId, "none", "recorded"));
            await Sql.ExecAsync(c, Close, ("sr", false), ("w", w2));
            return await Isolated(c, """
                UPDATE app.work_order_closeout SET labor_cost = 0, other_cost = 0, total_cost = 0, rate_missing_count = 0, cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("r", r2));
        });
        Assert.Equal("WW001", wrongOrder.SqlState);
    }

    [Fact] // F91: a closed order is judged by sealed_regulated when the close wrote it (true refuses the reopen of a routine order; false allows it at regulated_inspection), by the M030 live rule when null; sealed_regulated and every other column stay frozen while closed
    public async Task GivenClosedOrders_WhenReopened_ThenSnapshotDecides_AndNullFallsBackToLiveRule()
    {
        var (_, b) = await OrgsAsync();
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            async Task<Guid> ClosedAsync(string level, bool? sealedRegulated)
            {
                var w = Guid.CreateVersion7();
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w, level));
                await Sql.ExecAsync(c, Close, ("sr", sealedRegulated), ("w", w));
                return w;
            }

            var routineSealedTrue = await ClosedAsync("routine", true);
            var regulatedSealedFalse = await ClosedAsync("regulated_inspection", false);
            var regulatedNull = await ClosedAsync("regulated_inspection", null);
            var routineNull = await ClosedAsync("routine", null);
            var routineSealedFalse = await ClosedAsync("routine", false);

            var refusedBySnapshot = await Isolated(c, Reopen, ("w", routineSealedTrue));
            var allowedBySnapshot = await Sql.ExecAsync(c, Reopen, ("w", regulatedSealedFalse));
            var refusedByLiveRule = await Isolated(c, Reopen, ("w", regulatedNull));
            var allowedByLiveRule = await Sql.ExecAsync(c, Reopen, ("w", routineNull));
            var snapshotChange = await Isolated(c, "UPDATE app.work_order SET sealed_regulated = true, row_version = row_version + 1 WHERE id = @w", ("w", routineSealedFalse));
            var titleChange = await Isolated(c, "UPDATE app.work_order SET title = 'Changed title', row_version = row_version + 1 WHERE id = @w", ("w", routineSealedFalse));
            var reopenWithSnapshotChange = await Isolated(c, """
                UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, sealed_regulated = NULL, row_version = row_version + 1 WHERE id = @w
                """, ("w", routineSealedFalse));
            var keptAfterReopen = await Sql.ScalarAsync<bool>(c, "SELECT sealed_regulated = false AND status = 'in_progress' FROM app.work_order WHERE id = @w", ("w", regulatedSealedFalse));
            return (refusedBySnapshot, allowedBySnapshot, refusedByLiveRule, allowedByLiveRule, snapshotChange, titleChange, reopenWithSnapshotChange, keptAfterReopen);
        });
        Assert.Equal("WW001", r.refusedBySnapshot.SqlState);
        Assert.Contains("regulated", r.refusedBySnapshot.MessageText, StringComparison.Ordinal);
        Assert.Equal(1, r.allowedBySnapshot);
        Assert.Equal("WW001", r.refusedByLiveRule.SqlState);
        Assert.Contains("regulated", r.refusedByLiveRule.MessageText, StringComparison.Ordinal);
        Assert.Equal(1, r.allowedByLiveRule);
        Assert.Equal("WW001", r.snapshotChange.SqlState);
        Assert.Equal("WW001", r.titleChange.SqlState);
        Assert.Equal("WW001", r.reopenWithSnapshotChange.SqlState);
        Assert.True(r.keptAfterReopen);
    }

    // ---------------------------------------------------------------- failure codes and failure data (spec 4, 8)

    [Fact] // spec 8.3: one code per org, kind, class and code (generic included); a system code is never retired; kind, code, class and system flag never change; the code is lower-case; "Other" text is 1 to 200 characters; control: relabel, retire, the same code scoped to a class
    public async Task GivenFailureCodes_WhenShapedOrChangedWrongly_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var wear = await StarterAsync(c, "cause", "wear");
            var other = await StarterAsync(c, "cause", "other");
            var genericTwice = await Isolated(c, InsertCode, O, ("id", Guid.CreateVersion7()), ("kind", "cause"), ("code", "wear"), ("cls", null), A);
            var scoped = await Sql.ExecAsync(c, InsertCode, O, ("id", Guid.CreateVersion7()), ("kind", "cause"), ("code", "wear"), ("cls", b.S.PumpClass), A);
            var scopedTwice = await Isolated(c, InsertCode, O, ("id", Guid.CreateVersion7()), ("kind", "cause"), ("code", "wear"), ("cls", b.S.PumpClass), A);
            var badCode = await Isolated(c, InsertCode, O, ("id", Guid.CreateVersion7()), ("kind", "cause"), ("code", "Bad Code"), ("cls", null), A);
            var badKind = await Isolated(c, InsertCode, O, ("id", Guid.CreateVersion7()), ("kind", "symptom"), ("code", NewCode()), ("cls", null), A);
            var retireSystem = await Isolated(c, "UPDATE app.failure_code SET active = false, row_version = row_version + 1 WHERE id = @id", ("id", other));
            var codeChange = await Isolated(c, "UPDATE app.failure_code SET code = 'worn', row_version = row_version + 1 WHERE id = @id", ("id", wear));
            var kindChange = await Isolated(c, "UPDATE app.failure_code SET kind = 'mechanism', row_version = row_version + 1 WHERE id = @id", ("id", wear));
            var systemChange = await Isolated(c, "UPDATE app.failure_code SET system = true, row_version = row_version + 1 WHERE id = @id", ("id", wear));
            var relabel = await Sql.ExecAsync(c, "UPDATE app.failure_code SET label = 'Worn out', row_version = row_version + 1 WHERE id = @id", ("id", wear));
            var retire = await Sql.ExecAsync(c, "UPDATE app.failure_code SET active = false, row_version = row_version + 1 WHERE id = @id", ("id", wear));
            var longOther = await Isolated(c, "UPDATE app.work_order_asset SET cause_other_text = repeat('x', 201), row_version = row_version + 1 WHERE id = @l", ("l", s.Line));
            var blankOther = await Isolated(c, "UPDATE app.work_order_asset SET remedy_other_text = '  ', row_version = row_version + 1 WHERE id = @l", ("l", s.Line));
            var maxOther = await Sql.ExecAsync(c, "UPDATE app.work_order_asset SET cause_id = @f, cause_other_text = repeat('x', 200), row_version = row_version + 1 WHERE id = @l",
                ("f", other), ("l", s.Line));
            return (genericTwice, scoped, scopedTwice, badCode, badKind, retireSystem, codeChange, kindChange, systemChange, relabel, retire, longOther, blankOther, maxOther);
        });
        Assert.Equal(CloseoutValues.FailureCodeUnique, r.genericTwice.ConstraintName);
        Assert.Equal(1, r.scoped);
        Assert.Equal(CloseoutValues.FailureCodeUnique, r.scopedTwice.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badCode.SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badKind.SqlState);
        Assert.Equal("ck_failure_code_system", r.retireSystem.ConstraintName);
        Assert.Equal("WW003", r.codeChange.SqlState);
        Assert.Equal("WW003", r.kindChange.SqlState);
        Assert.Equal("WW003", r.systemChange.SqlState);
        Assert.Equal(1, r.relabel);
        Assert.Equal(1, r.retire);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.longOther.SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.blankOther.SqlState);
        Assert.Equal(1, r.maxOther);
    }

    [Fact] // F99: implicit_start defaults to false and is true only on a start; the status event stays append-only (42501 for ww_app)
    public async Task GivenStatusEvent_WhenImplicitStartWritten_ThenOnlyOnStart()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Insert = """
            INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, implicit_start, created_by, updated_by)
            VALUES (@o, @id, @w, @from, @to, @t, now(), @u, @i, @u, @u)
            """;
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), W = ("w", s.Order), U = ("u", b.TechId);
            var start = Guid.CreateVersion7();
            var implicitStart = await Sql.ExecAsync(c, Insert, O, ("id", start), W, ("from", "scheduled"), ("to", "in_progress"), ("t", "start"), U, ("i", true));
            var implicitComplete = await Isolated(c, Insert, O, ("id", Guid.CreateVersion7()), W, ("from", "in_progress"), ("to", "completed"), ("t", "complete"), U, ("i", true));
            var plain = Guid.CreateVersion7();
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, created_by, updated_by)
                VALUES (@o, @id, @w, 'in_progress', 'completed', 'complete', now(), @u, @u, @u)
                """, O, ("id", plain), W, U);
            var read = await Sql.RowsAsync(c, "SELECT implicit_start FROM app.work_order_status_event WHERE id IN (@a, @b) ORDER BY id", ("a", start), ("b", plain));
            var update = await Isolated(c, "UPDATE app.work_order_status_event SET implicit_start = false, row_version = row_version + 1 WHERE id = @id", ("id", start));
            return (implicitStart, implicitComplete, read, update);
        });
        Assert.Equal(1, r.implicitStart);
        Assert.Equal("ck_work_order_status_event_implicit_start", r.implicitComplete.ConstraintName);
        Assert.Equal(["True", "False"], r.read);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.update.SqlState);
    }

    // ---------------------------------------------------------------- seeds (rule set, record types, config list, starter failure lists)

    [Fact] // F90/F92/F97/F98: rule set workorders.closeout seeded approved (reopen 7 days, creator may not verify, 6 failure fields, rank 1; auto-close has no value) with a citation under 500; the record types; the "Remote verification method" list; the starter failure lists (8 per kind plus a system "other", generic, active), idempotent
    public async Task GivenSystemSeedAndBaseline_WhenReading_ThenCloseoutRulesRecordTypesListAndStarterCodesSeeded()
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "closeout.failure_fields_max|number|6|null|fields",
            "closeout.low_risk_excluded_rank_max|number|1|null|rank",
            "closeout.reopen_window_days|number|7|null|days",
            "closeout.verifier_may_be_creator|bool|null|False|-",
        ], await Sql.RowsAsync(owner, """
            SELECT v.rule_key || '|' || v.value_kind, v.value_number::int, v.value_bool, coalesce(v.unit, '-')
            FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'workorders.closeout' AND s.status = 'approved' ORDER BY v.rule_key COLLATE "C"
            """));
        var citation = (await Sql.RowsAsync(owner, "SELECT source_citation FROM rules.rule_set WHERE org_id IS NULL AND name = 'workorders.closeout'")).Single();
        Assert.InRange(citation.Length, 1, 499);

        Assert.Equal(
        [
            "failure_code|app.failure_code|retired|false|false|-|-",
            "work_order_closeout|app.work_order_closeout|created|false|false|work_order|work_order_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('work_order_closeout', 'failure_code') ORDER BY t.code COLLATE "C"
            """));

        Assert.Equal(["category|phone|false", "category|video|false", "category|message|false", "category|in_person|false"],
            await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, """
                SELECT l.kind || '|' || v.code || '|' || v.system_defined FROM app.config_list l JOIN app.config_list_value v ON v.list_id = l.id
                WHERE l.owning_area = 'work_orders' AND l.name = 'Remote verification method' ORDER BY v.sort_order
                """)));

        Assert.Equal(
        [
            "cause|9|1|9", "failed_component|9|1|9", "how_detected|9|1|9", "mechanism|9|1|9", "observed_failure|9|1|9", "remedy|9|1|9",
        ], await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, """
            SELECT kind, count(*), count(*) FILTER (WHERE system AND code = 'other'), count(*) FILTER (WHERE active)
            FROM app.failure_code WHERE asset_class_id IS NULL AND code NOT LIKE 'probe\_%' GROUP BY kind ORDER BY kind COLLATE "C"
            """)));

        // the release upgrade path is idempotent: a second run adds nothing
        Assert.Equal(0, await fx.RunAsync(b.OrgId, sp => sp.GetRequiredService<ConfigBaseline>().EnsureFailureCodesAsync()));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M041: the entities round-trip through the hand-written EF mapping (numeric, the work_order_asset, work_order and status event columns); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM041Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var code = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new FailureCode
            {
                OrgId = b.OrgId, Id = code, Kind = CloseoutValues.KindRemedy, Code = NewCode(), Label = "Re-seat", AssetClassId = b.S.PumpClass, Active = false,
                SortOrder = 5, CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var added = await db.Set<FailureCode>().SingleAsync(x => x.Id == code);
            Assert.False(added.Active);
            Assert.False(added.System);
            Assert.Equal(b.S.PumpClass, added.AssetClassId);
            var round = await db.Set<WorkOrderCloseout>().SingleAsync(x => x.Id == s.Round);
            Assert.Equal(CloseoutValues.StateAwaitingVerification, round.State);
            Assert.Equal(CloseoutValues.ModeSeparateVerifier, round.VerificationMode);
            Assert.Equal(s.Signature, round.CompleterSignatureId);
            Assert.Null(round.PartsCost);
            Assert.Null(round.CostFrozenAt);
            Assert.Equal(CloseoutValues.Usd, round.Currency);
            Assert.Equal(b.TechId, round.CompletedBy);
            var line = await db.Set<WorkOrderAsset>().SingleAsync(x => x.Id == s.Line);
            Assert.Null(line.CauseId);
            Assert.Null(line.RemedyOtherText);
            var order = await db.Set<WorkOrder>().SingleAsync(x => x.Id == s.Order);
            Assert.Null(order.SealedRegulated);
            Assert.False(await db.Set<WorkOrderStatusEvent>().AnyAsync(x => x.WorkOrderId == s.Order && x.ImplicitStart));
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<FailureCode>().AnyAsync(x => x.Id == code || x.Id == s.Code));
            Assert.False(await db.Set<WorkOrderCloseout>().AnyAsync(x => x.Id == s.Round));
            return true;
        });
    }
}
