using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R6b, migration M042 (Database Engineer; R6b contract forks F105, F106, F107, F108, F110; Functional Spec Closeout
/// v1 sections 4, 6.3 and 9.2). At the database floor, for the two new tables (work_order_addendum,
/// work_order_correction_request): as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each
/// refusal paired with a negative control from B's own context; foreign keys stay inside the organization and the order (an
/// attachment names an addendum of its own order, an addendum a signature of itself, a request an addendum of its own order);
/// RLS, grants and triggers as designed; DELETE refused for ww_app (42501) and by trigger for every role (addendum WW001,
/// request WW002). An addendum is append-only (WW001 on any UPDATE). A request moves once, requested to filed or declined. The
/// shared child seal (redefined in M042) admits on a Closed order exactly: an addendum insert, an attachment insert with
/// addendum_id, the insert of the signature an addendum names, a request insert and its decision; every other child write
/// stays WW001. The reopen is the mirror of the close: the order first, then the round and its signatures. Record types
/// seeded regulated, following work_order. Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class AddendaIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["work_order_addendum", "work_order_correction_request"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'ADD-' || substr(md5(random()::text), 1, 10), 'Addendum probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertAddendum = """
        INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, target_id, field_name, old_value, new_value, body,
                                             correction_request_id, occurred_at, signature_id, created_by, updated_by)
        VALUES (@o, @id, @w, @seq, 'Probe correction', @kind, @tid, @field, 'Old', 'New', 'Probe body', @cr, now(), @sig, @a, @a)
        """;

    private const string InsertRequest = """
        INSERT INTO app.work_order_correction_request (org_id, id, work_order_id, target_kind, target_id, requested_by, reason, created_by, updated_by)
        VALUES (@o, @id, @w, @kind, @tid, @u, 'Probe fix request', @a, @a)
        """;

    // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer
    private const string InsertSignature = """
        INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                   auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
        VALUES (@o, @id, @w, @st, @sid, @u, 'Sam Signer', @role, @m, 'Verified', 'session', 'personal', now(), sha256(convert_to(@sid::text, 'UTF8')), @u, @a)
        """;

    private const string InsertFile = """
        INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
        VALUES (@o, @id, 'probe.jpg', 'image/jpeg', 10, repeat('e', 64), @o::text || '/addenda-probe-' || @id::text || '.jpg', 'not_scanned', @a, @a)
        """;

    private const string InsertAttachment = """
        INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, addendum_id, created_by, updated_by)
        VALUES (@o, @id, @w, @f, @ad, @a, @a)
        """;

    private const string Close = "UPDATE app.work_order SET status = 'closed', sealed_regulated = false, row_version = row_version + 1 WHERE id = @w";
    private const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

    private const string Decline = """
        UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'Not needed', decided_by = @d, decided_at = now(), row_version = row_version + 1
        WHERE id = @r
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: open order W with a correction request R (requested, by the technician) and an
    /// addendum D (seq 1, field title) on it, and the signature meaning "verified". W stays open; the seal tests use orders of
    /// their own.
    /// </summary>
    private sealed record Seeded(Guid Order, Guid Request, Guid Addendum, Guid Meaning);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m042-iso-a"), await OrgAsync("m042-iso-b"));

    private static (string, object?)[] OrderArgs(Org o, Guid w) => [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    private static (string, object?)[] AddendumArgs(Guid org, Guid id, Guid order, int seq, string kind = "other", Guid? targetId = null, string? field = null,
        Guid? request = null, Guid? signature = null) =>
        [("o", org), ("id", id), ("w", order), ("seq", seq), ("kind", kind), ("tid", targetId), ("field", field), ("cr", request), ("sig", signature), ("a", System)];

    private static (string, object?)[] RequestArgs(Guid org, Guid id, Guid order, Guid requester, string kind = "other", Guid? targetId = null) =>
        [("o", org), ("id", id), ("w", order), ("kind", kind), ("tid", targetId), ("u", requester), ("a", System)];

    private static (string, object?)[] SignatureArgs(Guid org, Guid id, Guid order, string subjectType, Guid subject, Guid signer, Guid meaning, string role = "acknowledger") =>
        [("o", org), ("id", id), ("w", order), ("st", subjectType), ("sid", subject), ("u", signer), ("role", role), ("m", meaning), ("a", System)];

    private static (string, object?)[] AttachmentArgs(Guid org, Guid id, Guid order, Guid file, Guid? addendum) =>
        [("o", org), ("id", id), ("w", order), ("f", file), ("ad", addendum), ("a", System)];

    private static async Task<Guid> MeaningAsync(NpgsqlConnection c) => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'checklists' AND l.name_normalized = 'signature meaning' AND v.code = 'verified'
        """);

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid w = Guid.CreateVersion7(), request = Guid.CreateVersion7(), addendum = Guid.CreateVersion7();
            var meaning = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                meaning = await MeaningAsync(c);
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
                await Sql.ExecAsync(c, InsertRequest, RequestArgs(o.OrgId, request, w, o.TechId));
                return await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(o.OrgId, addendum, w, 1, "field", field: "title"));
            }, commit: true);
            s = new Seeded(w, request, addendum, meaning);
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
        "work_order_addendum" => s.Addendum,
        "work_order_correction_request" => s.Request,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "work_order_addendum" => (InsertAddendum, AddendumArgs(o.OrgId, Guid.CreateVersion7(), s.Order, Random.Shared.Next(100, 1_000_000))),
        "work_order_correction_request" => (InsertRequest, RequestArgs(o.OrgId, Guid.CreateVersion7(), s.Order, o.TechId)),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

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

    [Fact] // PLT-10 AC1: A's statements aimed at B's rows reach nothing; control: from B's context the request decision reaches its row (rolled back) and the addendum update reaches its row and is refused as append-only (WW001)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string AddendumUpdate = "UPDATE app.work_order_addendum SET body = 'Hijack', row_version = row_version + 1 WHERE org_id = @t";
        const string RequestDecision = """
            UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'Hijack', decided_by = requested_by, decided_at = now(),
                   row_version = row_version + 1 WHERE org_id = @t AND status = 'requested'
            """;

        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, AddendumUpdate, ("t", b.OrgId)), commit: true));
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, RequestDecision, ("t", b.OrgId)), commit: true));

        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, RequestDecision, ("t", b.OrgId))) > 0, "negative control: B's context must reach its request rows");
        var reached = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, AddendumUpdate, ("t", b.OrgId)));
        Assert.Equal("WW001", reached.SqlState); // B's context reaches its addendum; the trigger refuses the change
        Assert.Equal("requested", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order_correction_request WHERE id = @r", ("r", s.Request))));
    }

    [Fact] // M042: references stay inside the organization and the order (23503 naming the key); an addendum names only a signature OF ITSELF; control: A's own ids insert and link
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the addendum's signature key is deferred to commit; check it at once here
            Guid NewId() => Guid.CreateVersion7();
            var other = NewId();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(a, other));

            var addendumOrderOfB = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sb.Order, 1));
            var requestOrderOfB = await Isolated(c, InsertRequest, RequestArgs(a.OrgId, NewId(), sb.Order, a.TechId));
            var requesterOfB = await Isolated(c, InsertRequest, RequestArgs(a.OrgId, NewId(), sa.Order, b.TechId));
            var deciderOfB = await Isolated(c, Decline, ("d", b.AdminId), ("r", sa.Request));
            // B's request, and A's own request of another order
            var requestOfB = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sa.Order, 50, request: sb.Request));
            var otherRequest = NewId();
            await Sql.ExecAsync(c, InsertRequest, RequestArgs(a.OrgId, otherRequest, other, a.TechId));
            var requestOfOtherOrder = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sa.Order, 51, request: otherRequest));
            // a file of A's order naming B's addendum, and an addendum of A's other order
            var file = NewId();
            await Sql.ExecAsync(c, InsertFile, ("o", a.OrgId), ("id", file), ("a", System));
            var attachmentAddendumOfB = await Isolated(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sa.Order, file, sb.Addendum));
            var otherAddendum = NewId();
            await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(a.OrgId, otherAddendum, other, 1));
            var attachmentAddendumOfOtherOrder = await Isolated(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sa.Order, file, otherAddendum));
            // an addendum naming a signature whose subject is the order, not the addendum
            var orderSignature = NewId();
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(a.OrgId, orderSignature, sa.Order, "work_order", sa.Order, a.AdminId, sa.Meaning));
            var signatureOfOtherSubject = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sa.Order, 52, signature: orderSignature));
            // a decision naming B's addendum
            var filedWithAddendumOfB = await Isolated(c, """
                UPDATE app.work_order_correction_request SET status = 'filed', addendum_id = @ad, decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("ad", sb.Addendum), ("d", a.AdminId), ("r", sa.Request));

            // control: A's own ids - an addendum that files A's request, with its own signature and a file, then the decision
            var own = 0;
            Guid ownAddendum = NewId(), ownSignature = NewId();
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL DEFERRED");
            own += await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(a.OrgId, ownAddendum, sa.Order, 60, request: sa.Request, signature: ownSignature));
            own += await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sa.Order, file, ownAddendum));
            own += await Sql.ExecAsync(c, InsertSignature, SignatureArgs(a.OrgId, ownSignature, sa.Order, "work_order_addendum", ownAddendum, a.AdminId, sa.Meaning));
            own += await Sql.ExecAsync(c, """
                UPDATE app.work_order_correction_request SET status = 'filed', addendum_id = @ad, decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("ad", ownAddendum), ("d", a.AdminId), ("r", sa.Request));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the deferred key holds
            return (addendumOrderOfB, requestOrderOfB, requesterOfB, deciderOfB, requestOfB, requestOfOtherOrder, attachmentAddendumOfB,
                attachmentAddendumOfOtherOrder, signatureOfOtherSubject, filedWithAddendumOfB, own);
        });

        Assert.Equal("fk_work_order_addendum_work_order_id", r.addendumOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_correction_request_work_order_id", r.requestOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_correction_request_requested_by", r.requesterOfB.ConstraintName);
        Assert.Equal("fk_work_order_correction_request_decided_by", r.deciderOfB.ConstraintName);
        Assert.Equal("fk_work_order_addendum_correction_request_id", r.requestOfB.ConstraintName);
        Assert.Equal("fk_work_order_addendum_correction_request_id", r.requestOfOtherOrder.ConstraintName);
        Assert.Equal("fk_work_order_attachment_addendum_id", r.attachmentAddendumOfB.ConstraintName);
        Assert.Equal("fk_work_order_attachment_addendum_id", r.attachmentAddendumOfOtherOrder.ConstraintName);
        Assert.Equal("fk_work_order_addendum_signature_id", r.signatureOfOtherSubject.ConstraintName);
        // B's addendum is invisible to A, so the decision trigger refuses it before the key (fk_work_order_correction_request_addendum_id) is checked
        Assert.Equal(AddendaValues.FiledCheck, r.filedWithAddendumOfB.ConstraintName);
        Assert.Equal(4, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M042: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT/UPDATE, never DELETE or TRUNCATE; the triggers (the seal and the addendum freeze fire first); PK (org_id, id); nothing for PUBLIC or ww_operator; the additive keys validated
    public async Task GivenM042_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True|True|False|False";
        Assert.Equal(
        [
            $"work_order_addendum|{Rls}|tg_a_work_order_addendum_frozen,tg_a_work_order_child_sealed,tg_bump_row_version,tg_reject_truncate",
            $"work_order_correction_request|{Rls}|tg_a_work_order_child_sealed,tg_bump_row_version,tg_reject_delete,tg_reject_truncate,tg_work_order_correction_request_frozen",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // the seal is on the addendum's INSERT only (its UPDATE and DELETE are the freeze's); on the request's INSERT and UPDATE
        Assert.Equal(
        [
            "work_order_addendum|tg_a_work_order_addendum_frozen|UPDATE,DELETE",
            "work_order_addendum|tg_a_work_order_child_sealed|INSERT",
            "work_order_correction_request|tg_a_work_order_child_sealed|INSERT,UPDATE",
        ], await Sql.RowsAsync(owner, """
            SELECT c.relname || '|' || t.tgname || '|' || concat_ws(',', CASE WHEN t.tgtype & 4 <> 0 THEN 'INSERT' END, CASE WHEN t.tgtype & 16 <> 0 THEN 'UPDATE' END,
                                                                CASE WHEN t.tgtype & 8 <> 0 THEN 'DELETE' END)
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) AND t.tgname IN ('tg_a_work_order_child_sealed', 'tg_a_work_order_addendum_frozen')
            ORDER BY c.relname COLLATE "C", t.tgname COLLATE "C"
            """, ("t", AllTables)));

        // the additive keys are validated; the signature keys are deferred to commit; the attachment's addendum id is immutable
        Assert.Equal(
        [
            "fk_work_order_addendum_correction_request_id|true|false",
            "fk_work_order_addendum_signature_id|true|true",
            "fk_work_order_attachment_addendum_id|true|false",
            "fk_work_order_correction_request_addendum_id|true|false",
            "signature_subject_type_check|true|false",
        ], await Sql.RowsAsync(owner, """
            SELECT conname || '|' || convalidated || '|' || condeferred FROM pg_constraint
            WHERE conname IN ('fk_work_order_addendum_correction_request_id', 'fk_work_order_addendum_signature_id', 'fk_work_order_attachment_addendum_id',
                              'fk_work_order_correction_request_addendum_id', 'signature_subject_type_check')
            ORDER BY conname COLLATE "C"
            """));
        Assert.Contains("'work_order_addendum'", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'signature_subject_type_check'"), StringComparison.Ordinal);
        Assert.Contains("'addendum_id'", await Sql.ScalarAsync<string>(owner, """
            SELECT pg_get_triggerdef(t.oid) FROM pg_trigger t WHERE t.tgrelid = 'app.work_order_attachment'::regclass AND t.tgname = 'tg_immutable_keys'
            """), StringComparison.Ordinal);
    }

    [Theory] // M042: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by trigger (addendum WW001 append-only, request WW002); control: the rows are there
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
        Assert.Equal(table == "work_order_addendum" ? "WW001" : "WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId)));
    }

    [Fact] // M042: an addendum UPDATE is refused WW001 with or without the row_version bump and for the superuser too (append-only fires first); a request decision without the bump is 40001, with it the version moves by exactly one
    public async Task GivenRows_WhenUpdated_ThenAddendumAlwaysRefused_AndRequestDecisionBumpsByOne()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var noBump = await Isolated(c, "UPDATE app.work_order_addendum SET body = body WHERE id = @id", ("id", s.Addendum));
            var bump = await Isolated(c, "UPDATE app.work_order_addendum SET body = 'Rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.Addendum));
            var before = await Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.work_order_correction_request WHERE id = @r", ("r", s.Request));
            var stale = await Isolated(c, """
                UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'No', decided_by = @d, decided_at = now() WHERE id = @r
                """, ("d", b.AdminId), ("r", s.Request));
            var after = await Sql.ScalarAsync<int>(c, Decline + " RETURNING row_version", ("d", b.AdminId), ("r", s.Request));
            return (noBump, bump, before, stale, after);
        });
        Assert.Equal("WW001", r.noBump.SqlState);
        Assert.Equal("WW001", r.bump.SqlState);
        Assert.Equal("40001", r.stale.SqlState);
        Assert.Equal(r.before + 1, r.after);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var superUpdate = await Sql.RaisesAsync(super, "UPDATE app.work_order_addendum SET body = 'Rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.Addendum));
        Assert.Equal("WW001", superUpdate.SqlState);
    }

    // ---------------------------------------------------------------- shapes and the request decision (spec 4, SL3, SL4)

    [Fact] // spec 4: seq unique per order; reason required and capped; target kinds; field needs field_name, time_entry/step/attachment need target_id; request: the decision moves once, only the decision columns change, a filed request names an addendum that files it; one addendum per request; control: a valid set inserts
    public async Task GivenShapes_WhenWrittenOutsideSpec4_ThenRefused_AndRequestDecidesOnce()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var w = s.Order;
            var seqTaken = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 1));
            var blankReason = await Isolated(c, InsertAddendum.Replace("'Probe correction'", "'   '"), AddendumArgs(b.OrgId, NewId(), w, 70));
            var longReason = await Isolated(c, InsertAddendum.Replace("'Probe correction'", "repeat('r', 1001)"), AddendumArgs(b.OrgId, NewId(), w, 71));
            var badKind = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 72, "price"));
            var fieldWithoutName = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 73, "field"));
            var timeWithoutTarget = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 74, "time_entry"));
            var requestWithoutTarget = await Isolated(c, InsertRequest, RequestArgs(b.OrgId, NewId(), w, b.TechId, "step"));
            var zeroSeq = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 0));
            // F115: the requested and original values of a request are capped at 4000 (4000 passes)
            var requestedTooLong = await Isolated(c, InsertRequest.Replace("@u, 'Probe fix request',", "@u, 'Probe fix request', repeat('v', 4001),")
                .Replace("requested_by, reason,", "requested_by, reason, requested_value,"), RequestArgs(b.OrgId, NewId(), w, b.TechId));
            var valuesAtCap = await Sql.ExecAsync(c, InsertRequest.Replace("@u, 'Probe fix request',", "@u, 'Probe fix request', repeat('v', 4000), repeat('o', 4000),")
                .Replace("requested_by, reason,", "requested_by, reason, requested_value, original_value,"), RequestArgs(b.OrgId, NewId(), w, b.TechId));

            // the request: a decision with no decider, a declined without reason, a filed without addendum
            var cr = NewId();
            await Sql.ExecAsync(c, InsertRequest, RequestArgs(b.OrgId, cr, w, b.TechId));
            var noDecider = await Isolated(c, "UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'No', row_version = row_version + 1 WHERE id = @r", ("r", cr));
            var declinedNoReason = await Isolated(c, "UPDATE app.work_order_correction_request SET status = 'declined', decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r",
                ("d", b.AdminId), ("r", cr));
            var otherColumn = await Isolated(c, """
                UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'No', decided_by = @d, decided_at = now(), reason = 'Changed', row_version = row_version + 1 WHERE id = @r
                """, ("d", b.AdminId), ("r", cr));
            var notADecision = await Isolated(c, "UPDATE app.work_order_correction_request SET reason = 'Changed', row_version = row_version + 1 WHERE id = @r", ("r", cr));
            // an addendum of this order that does not name the request cannot file it (23514)
            var unrelated = NewId();
            await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(b.OrgId, unrelated, w, 80));
            var filedByUnrelated = await Isolated(c, """
                UPDATE app.work_order_correction_request SET status = 'filed', addendum_id = @ad, decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("ad", unrelated), ("d", b.AdminId), ("r", cr));
            // control: filed by the addendum that names it, then the decision is final
            var filing = NewId();
            await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(b.OrgId, filing, w, 81, request: cr));
            var secondAddendumForRequest = await Isolated(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 82, request: cr));
            var filed = await Sql.ExecAsync(c, """
                UPDATE app.work_order_correction_request SET status = 'filed', addendum_id = @ad, decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("ad", filing), ("d", b.AdminId), ("r", cr));
            var decideAgain = await Isolated(c, """
                UPDATE app.work_order_correction_request SET status = 'declined', addendum_id = NULL, decline_reason = 'No', row_version = row_version + 1 WHERE id = @r
                """, ("r", cr));
            var touchDecided = await Isolated(c, "UPDATE app.work_order_correction_request SET updated_by = updated_by, row_version = row_version + 1 WHERE id = @r", ("r", cr));
            return (seqTaken, blankReason, longReason, badKind, fieldWithoutName, timeWithoutTarget, requestWithoutTarget, zeroSeq, noDecider, declinedNoReason,
                otherColumn, notADecision, filedByUnrelated, secondAddendumForRequest, filed, decideAgain, touchDecided, requestedTooLong, valuesAtCap);
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.requestedTooLong.SqlState);
        Assert.Equal(1, r.valuesAtCap);
        Assert.Equal(AddendaValues.SeqUnique, r.seqTaken.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.blankReason.SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.longReason.SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badKind.SqlState);
        Assert.Equal("ck_work_order_addendum_target", r.fieldWithoutName.ConstraintName);
        Assert.Equal("ck_work_order_addendum_target", r.timeWithoutTarget.ConstraintName);
        Assert.Equal("ck_work_order_correction_request_target", r.requestWithoutTarget.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.zeroSeq.SqlState);
        Assert.Equal("ck_work_order_correction_request_decision", r.noDecider.ConstraintName);
        Assert.Equal("ck_work_order_correction_request_decision", r.declinedNoReason.ConstraintName);
        Assert.Equal("WW003", r.otherColumn.SqlState);
        Assert.Equal("WW001", r.notADecision.SqlState);
        Assert.Equal(AddendaValues.FiledCheck, r.filedByUnrelated.ConstraintName);
        Assert.Equal(AddendaValues.CorrectionRequestUnique, r.secondAddendumForRequest.ConstraintName);
        Assert.Equal(1, r.filed);
        Assert.Equal("WW001", r.decideAgain.SqlState);
        Assert.Equal("WW001", r.touchDecided.SqlState);
    }

    // ---------------------------------------------------------------- the seal and its exceptions (F106), the reopen (F108)

    [Fact] // F106 / 9.2 rules 1-2: on a Closed order an addendum, an attachment with addendum_id, the signature the addendum names, a correction request and its decision are accepted; a plain attachment, an unnamed addendum signature, any other signature, an addendum attachment of a non-addendum, any request change but the decision, a second decision and every other child write stay WW001; nothing changes the order row
    public async Task GivenClosedOrder_WhenChildrenWritten_ThenOnlyTheAddendumExceptionsPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var asset = await fx.AssetAsync(b.OrgId, b.S.PumpClass, b.S.Room1, "ADD-" + Guid.NewGuid().ToString("N")[..8]);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            Guid w = NewId(), cr = NewId(), cr2 = NewId(), ad = NewId(), sig = NewId(), file = NewId();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by) VALUES (@o, uuidv7(), @w, @asset, 1, @a, @a)
                """, ("o", b.OrgId), ("w", w), ("asset", asset), ("a", System));
            await Sql.ExecAsync(c, InsertFile, ("o", b.OrgId), ("id", file), ("a", System));
            await Sql.ExecAsync(c, InsertRequest, RequestArgs(b.OrgId, cr2, w, b.TechId)); // a request from before the close
            await Sql.ExecAsync(c, Close, ("w", w));
            var orderBefore = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(o)::text FROM app.work_order o WHERE id = @w", ("w", w));

            var allowed = 0;
            allowed += await Sql.ExecAsync(c, InsertRequest, RequestArgs(b.OrgId, cr, w, b.TechId));
            allowed += await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(b.OrgId, ad, w, 1, request: cr, signature: sig));
            allowed += await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(b.OrgId, NewId(), w, file, ad));
            allowed += await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, sig, w, "work_order_addendum", ad, b.AdminId, s.Meaning));
            allowed += await Sql.ExecAsync(c, """
                UPDATE app.work_order_correction_request SET status = 'filed', addendum_id = @ad, decided_by = @d, decided_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("ad", ad), ("d", b.AdminId), ("r", cr));
            allowed += await Sql.ExecAsync(c, Decline, ("d", b.AdminId), ("r", cr2));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the addendum's deferred signature key holds
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL DEFERRED");

            var plainAttachment = await Isolated(c, InsertAttachment, AttachmentArgs(b.OrgId, NewId(), w, file, null));
            var unnamedSignature = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), w, "work_order_addendum", ad, b.TechId, s.Meaning));
            var orderSignature = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, NewId(), w, "work_order", w, b.TechId, s.Meaning));
            var notAnAddendum = NewId();
            var signatureOfUnknownAddendum = await Isolated(c, InsertSignature, SignatureArgs(b.OrgId, notAnAddendum, w, "work_order_addendum", NewId(), b.TechId, s.Meaning));
            var attachmentMoved = await Isolated(c, "UPDATE app.work_order_attachment SET label = 'after', row_version = row_version + 1 WHERE work_order_id = @w", ("w", w));
            var requestTouched = await Isolated(c, "UPDATE app.work_order_correction_request SET updated_by = updated_by, row_version = row_version + 1 WHERE id = @r", ("r", cr));
            var lineEdit = await Isolated(c, "UPDATE app.work_order_asset SET notes = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w", ("w", w));
            var orderEdit = await Isolated(c, "UPDATE app.work_order SET title = 'Edited after close', row_version = row_version + 1 WHERE id = @w", ("w", w));
            var timeEntry = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', 30, now(), @u, @u, @u)
                """, ("o", b.OrgId), ("w", w), ("u", b.TechId));
            var orderAfter = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(o)::text FROM app.work_order o WHERE id = @w", ("w", w));
            return (allowed, plainAttachment, unnamedSignature, orderSignature, signatureOfUnknownAddendum, attachmentMoved, requestTouched, lineEdit, orderEdit,
                timeEntry, same: orderBefore == orderAfter);
        });
        Assert.Equal(6, r.allowed);
        foreach (var (name, ex) in new[]
                 {
                     ("plain attachment", r.plainAttachment), ("unnamed addendum signature", r.unnamedSignature), ("order signature", r.orderSignature),
                     ("signature of an unknown addendum", r.signatureOfUnknownAddendum), ("attachment update", r.attachmentMoved),
                     ("request touched after decision", r.requestTouched), ("asset line edit", r.lineEdit), ("order edit", r.orderEdit), ("time entry", r.timeEntry),
                 })
        {
            Assert.True(ex.SqlState == "WW001", $"{name}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        Assert.True(r.same, "nothing of the M042 exceptions changes the order row");
    }

    [Fact] // F108 / SL5 / V6: the reopen is the mirror of the close - the round cannot be superseded while the order is closed (WW001); after the order UPDATE to in_progress (only status, reopen_count and the version change) the round and its signature are superseded; the addenda and their attachments stay; first and last closed times and sealed_regulated are unchanged; control: an addendum inserts on the open order too
    public async Task GivenClosedOrder_WhenReopenedInMirrorOrder_ThenRoundAndSignaturesSuperseded_AndAddendaKept()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            Guid w = NewId(), round = NewId(), roundSig = NewId(), ad = NewId();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, verification_mode, state,
                                                     created_by, updated_by)
                VALUES (@o, @id, @w, 1, 'breakdown', @u, now(), 'found', 'none', 'recorded', @a, @a)
                """, ("o", b.OrgId), ("id", round), ("w", w), ("u", b.TechId), ("a", System));
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(b.OrgId, roundSig, w, "work_order_closeout", round, b.TechId, s.Meaning, "completer"));
            await Sql.ExecAsync(c, """
                UPDATE app.work_order_closeout SET completer_signature_id = @g, labor_cost = 10, other_cost = 0, total_cost = 10, rate_missing_count = 0,
                       cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
                """, ("g", roundSig), ("r", round));
            await Sql.ExecAsync(c, """
                UPDATE app.work_order SET status = 'closed', sealed_regulated = false, labor_cost = 10, other_cost = 0, total_cost = 10, cost_frozen_at = now(),
                       first_closed_at = now(), last_closed_at = now(), row_version = row_version + 1 WHERE id = @w
                """, ("w", w));
            await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(b.OrgId, ad, w, 1));
            var before = await Sql.ScalarAsync<string>(c, """
                SELECT concat_ws('|', first_closed_at, last_closed_at, sealed_regulated, labor_cost, total_cost, cost_frozen_at) FROM app.work_order WHERE id = @w
                """, ("w", w));

            var supersedeFirst = await Isolated(c, "UPDATE app.work_order_closeout SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @r", ("r", round));
            var reopenWithMore = await Isolated(c, """
                UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, last_closed_at = NULL, row_version = row_version + 1 WHERE id = @w
                """, ("w", w));
            var reopened = await Sql.ExecAsync(c, Reopen, ("w", w));
            var superseded = await Sql.ExecAsync(c, "UPDATE app.work_order_closeout SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @r", ("r", round));
            superseded += await Sql.ExecAsync(c, """
                UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Order reopened', row_version = row_version + 1
                WHERE work_order_id = @w AND subject_type = 'work_order_closeout' AND subject_id = @r AND state = 'signed'
                """, ("w", w), ("r", round));
            var after = await Sql.ScalarAsync<string>(c, """
                SELECT concat_ws('|', first_closed_at, last_closed_at, sealed_regulated, labor_cost, total_cost, cost_frozen_at) FROM app.work_order WHERE id = @w
                """, ("w", w));
            var roundState = await Sql.ScalarAsync<string>(c, "SELECT state || '|' || total_cost FROM app.work_order_closeout WHERE id = @r", ("r", round));
            var addenda = await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", w));
            var onOpenOrder = await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(b.OrgId, NewId(), w, 2));
            return (supersedeFirst, reopenWithMore, reopened, superseded, sameTimes: before == after, roundState, addenda, onOpenOrder);
        });
        Assert.Equal("WW001", r.supersedeFirst.SqlState);
        Assert.Equal("WW001", r.reopenWithMore.SqlState);
        Assert.Equal(1, r.reopened);
        Assert.Equal(2, r.superseded);
        Assert.True(r.sameTimes, "first and last closed times, sealed_regulated and the order's cost columns stay as they were");
        Assert.Equal("superseded|10.00", r.roundState);
        Assert.Equal(1L, r.addenda);
        Assert.Equal(1, r.onOpenOrder);
    }

    // ---------------------------------------------------------------- seed and EF mapping

    [Fact] // F110: the record types work_order_addendum and work_order_correction_request are registered regulated, following work_order on work_order_id, not purgeable
    public async Task GivenSystemSeed_WhenReading_ThenRecordTypesRegisteredFollowingWorkOrder()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "work_order_addendum|app.work_order_addendum|created|true|false|work_order|work_order_id",
            "work_order_correction_request|app.work_order_correction_request|created|true|false|work_order|work_order_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('work_order_addendum', 'work_order_correction_request') ORDER BY t.code COLLATE "C"
            """));
    }

    [Fact] // M042: the entities round-trip through the hand-written EF mapping; an addendum and a request inserted through EF; A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM042Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid request = Guid.CreateVersion7(), addendum = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new WorkOrderCorrectionRequest
            {
                OrgId = b.OrgId, Id = request, WorkOrderId = s.Order, TargetKind = AddendaValues.TargetOther, RequestedBy = b.TechId, Reason = "EF request",
                OriginalValue = "2.00", RequestedValue = "1.50", CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            db.Add(new WorkOrderAddendum
            {
                OrgId = b.OrgId, Id = addendum, WorkOrderId = s.Order, Seq = Random.Shared.Next(1_000_001, 2_000_000), Reason = "EF addendum",
                TargetKind = AddendaValues.TargetCost, CostImpactNote = "Belt was 12 USD more", CorrectionRequestId = request, OccurredAt = DateTimeOffset.UtcNow,
                CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var cr = await db.Set<WorkOrderCorrectionRequest>().SingleAsync(x => x.Id == request);
            Assert.Equal(AddendaValues.RequestRequested, cr.Status);
            Assert.Null(cr.AddendumId);
            Assert.Equal("2.00", cr.OriginalValue);
            Assert.Equal("1.50", cr.RequestedValue);
            Assert.NotEqual(default, cr.RecordedAt);
            Assert.NotEqual(default, cr.OccurredAt);
            var ad = await db.Set<WorkOrderAddendum>().SingleAsync(x => x.Id == addendum);
            Assert.Equal(request, ad.CorrectionRequestId);
            Assert.Equal("Belt was 12 USD more", ad.CostImpactNote);
            Assert.Null(ad.SignatureId);
            Assert.NotEqual(default, ad.RecordedAt);
            var seeded = await db.Set<WorkOrderAddendum>().SingleAsync(x => x.Id == s.Addendum);
            Assert.Equal(1, seeded.Seq);
            Assert.Equal("title", seeded.FieldName);
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<WorkOrderAddendum>().AnyAsync(x => x.Id == s.Addendum || x.Id == addendum));
            Assert.False(await db.Set<WorkOrderCorrectionRequest>().AnyAsync(x => x.Id == s.Request || x.Id == request));
            return true;
        });
    }
}
