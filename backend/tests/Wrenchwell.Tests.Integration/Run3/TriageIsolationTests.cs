using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R3a, migration M035 (Database Engineer; R3a contract forks F39, F40, F41, F44, F46; Functional Spec Requests
/// v1 sections 4.4, 8.4 and 12, Comments v1 sections 3 to 5, Work Orders v1 section 4.2). At the database floor:
/// the three new tables (app.comment, app.contact_mail_outbox, app.work_order_attachment): as ww_app with organization A's
/// context, B's rows cannot be read, inserted or updated, each refusal paired with a negative control from B's own context;
/// foreign keys and the comment subject stay inside the organization; RLS, grants and triggers as designed. The retention
/// purge (F44): a DELETE of a request or one of its followers (contact, attachment, status history, comment, requester email)
/// is refused (WW002) outside a purge context, for ww_app and the superuser, and allowed inside the context of an approved
/// purge of an eligible, expired, unheld spam request; an open request, a draft policy and a work order's comment are refused
/// even inside a purge context. The comment CHECKs (visibility values, requester kinds always requester-visible) and triggers
/// (one-way visibility, body only as an edit, subject in the organization, requester-visible needs a requester). The
/// requester email outbox has no address or message column and refuses an address or description in its payload.
/// audit.audit_event accepts actor kind contact and source public (F46, SF-20) and still refuses unknown values. Seeds: record
/// types, the platform default spam retention policy, rule set requests.triage, the Request decline reason list (provisioning
/// and the release upgrade). Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class TriageIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["comment", "contact_mail_outbox", "work_order_attachment"];

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
    }

    /// <summary>One committed signed-in request with a contact, a comment and a queued email, and one work order with an attachment link.</summary>
    private sealed record Seeded(Guid RequestId, Guid ContactId, Guid CommentId, Guid MailId, Guid OrderId, Guid FileId, Guid AttachmentId);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private const string InsertRequest = """
        INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                      requester_kind, requester_user_id, submitted_at, created_by, updated_by)
        VALUES (@o, @r, upper(substr(md5(random()::text), 1, 8)), @st, 'signed_in', @site, @loc, 'Lamp flickers', 'Lamp flickers', 'user', @u, now(), @a, @a)
        """;

    private const string InsertContact = """
        INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by)
        VALUES (@o, @c, @r, 'Robin Caller', 'robin.caller@example.test', @a, @a)
        """;

    private const string InsertComment = """
        INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_user_id, body, visibility, kind, occurred_at, created_by, updated_by)
        VALUES (@o, @id, @st, @s, @site, 'user', @u, 'Checked the fitting', @vis, @kind, now(), @a, @a)
        """;

    private const string InsertMail = """
        INSERT INTO app.contact_mail_outbox (org_id, id, request_id, contact_id, kind, payload, created_by, updated_by)
        VALUES (@o, @id, @r, @c, 'notice', @p::jsonb, @a, @a)
        """;

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'TRI-' || substr(md5(random()::text), 1, 10), 'Triage probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertFile = """
        INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
        VALUES (@o, @f, 'photo.jpg', 'image/jpeg', 2048, encode(sha256(convert_to(random()::text, 'UTF8')), 'hex'), @o::text || '/' || gen_random_uuid()::text, 'not_scanned', @a, @a)
        """;

    private const string InsertAttachment = """
        INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, label, created_by, updated_by)
        VALUES (@o, @id, @w, @f, 'before', @a, @a)
        """;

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m035-iso-a"), await OrgAsync("m035-iso-b"));

    private static (string, object?)[] RequestArgs(Org o, Guid id, string status = "new") =>
        [("o", o.OrgId), ("r", id), ("st", status), ("site", o.SiteId), ("loc", o.S.Room1), ("u", o.AdminId), ("a", System)];

    private static (string, object?)[] CommentArgs(Org o, Guid id, string subjectType, Guid subject, string visibility = "internal", string kind = "comment") =>
        [("o", o.OrgId), ("id", id), ("st", subjectType), ("s", subject), ("site", o.SiteId), ("u", o.AdminId), ("vis", visibility), ("kind", kind), ("a", System)];

    private static (string, object?)[] MailArgs(Org o, Guid id, Guid request, Guid contact, string payload = """{"reference":"probe"}""") =>
        [("o", o.OrgId), ("id", id), ("r", request), ("c", contact), ("p", payload), ("a", System)];

    private static (string, object?)[] OrderArgs(Org o, Guid id) => [("o", o.OrgId), ("w", id), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    /// <summary>The organization's committed request (with contact, internal comment, queued email) and work order (with attachment link), once per organization.</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid r = Guid.CreateVersion7(), c = Guid.CreateVersion7(), cm = Guid.CreateVersion7(), m = Guid.CreateVersion7();
            Guid w = Guid.CreateVersion7(), f = Guid.CreateVersion7(), at = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertRequest, RequestArgs(o, r));
                await Sql.ExecAsync(conn, InsertContact, ("o", o.OrgId), ("c", c), ("r", r), ("a", System));
                await Sql.ExecAsync(conn, InsertComment, CommentArgs(o, cm, "request", r));
                await Sql.ExecAsync(conn, InsertMail, MailArgs(o, m, r, c));
                await Sql.ExecAsync(conn, InsertOrder, OrderArgs(o, w));
                await Sql.ExecAsync(conn, InsertFile, ("o", o.OrgId), ("f", f), ("a", System));
                return await Sql.ExecAsync(conn, InsertAttachment, ("o", o.OrgId), ("id", at), ("w", w), ("f", f), ("a", System));
            }, commit: true);
            s = new Seeded(r, c, cm, m, w, f, at);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>A fresh row for the table in the organization (statement and arguments), for the cross-organization insert probe.</summary>
    private static (string Sql, (string, object?)[] Args) InsertFor(string table, Org o, Seeded s) => table switch
    {
        "comment" => (InsertComment, CommentArgs(o, Guid.CreateVersion7(), "request", s.RequestId)),
        "contact_mail_outbox" => (InsertMail, MailArgs(o, Guid.CreateVersion7(), s.RequestId, s.ContactId)),
        "work_order_attachment" => (InsertAttachment, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.OrderId), ("f", s.FileId), ("a", System)]),
        _ => throw new ArgumentOutOfRangeException(nameof(table)),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "comment", "UPDATE app.comment SET edited_at = edited_at, row_version = row_version + 1 WHERE org_id = @t" },
        { "contact_mail_outbox", "UPDATE app.contact_mail_outbox SET attempts = attempts + 1, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_attachment", "UPDATE app.work_order_attachment SET label = 'after', row_version = row_version + 1 WHERE org_id = @t" },
    };

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = ANY(@ids)";
        Guid[] ids = [s.CommentId, s.MailId, s.AttachmentId];

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probes find B's rows from B's own context
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
    }

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var (sql, args) = InsertFor(table, b, s);
        if (table == "work_order_attachment") args = [("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.OrderId), ("f", await NewFileAsync(b)), ("a", System)];

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Theory] // PLT-10 AC1: A's UPDATE aimed at B's rows changes nothing; control: the same UPDATE from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit: true));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId))) > 0, $"negative control: B's context must reach its {table} rows");
    }

    [Fact] // M035: references stay inside the organization: A's comment on B's site, author or request (the subject check), A's email for B's request or contact, A's attachment on B's order or file are refused (23503); control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        async Task<PostgresException> Refused(string sql, (string, object?)[] args) => await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));

        var site = await Refused(InsertComment, [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("st", "request"), ("s", sa.RequestId), ("site", b.SiteId), ("u", a.AdminId), ("vis", "internal"), ("kind", "comment"), ("a", System)]);
        Assert.Equal("fk_comment_site_id", site.ConstraintName);
        var author = await Refused(InsertComment, [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("st", "request"), ("s", sa.RequestId), ("site", a.SiteId), ("u", b.AdminId), ("vis", "internal"), ("kind", "comment"), ("a", System)]);
        Assert.Equal("fk_comment_author_user_id", author.ConstraintName);
        var subject = await Refused(InsertComment, CommentArgs(a, Guid.CreateVersion7(), "request", sb.RequestId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, subject.SqlState); // tg_comment_subject_check: B's request is not a record of A
        var orderSubject = await Refused(InsertComment, CommentArgs(a, Guid.CreateVersion7(), "work_order", sb.OrderId));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, orderSubject.SqlState);

        var mailRequest = await Refused(InsertMail, MailArgs(a, Guid.CreateVersion7(), sb.RequestId, sa.ContactId));
        Assert.Equal("fk_contact_mail_outbox_request_id", mailRequest.ConstraintName);
        // the contact key is deferred: B's contact (or a contact of another request) is refused at commit
        var mailContact = await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertMail, MailArgs(a, Guid.CreateVersion7(), sa.RequestId, sb.ContactId));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_contact_mail_outbox_contact_id", mailContact.ConstraintName);

        var order = await Refused(InsertAttachment, [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", sb.OrderId), ("f", sa.FileId), ("a", System)]);
        Assert.Equal("fk_work_order_attachment_work_order_id", order.ConstraintName);
        var file = await Refused(InsertAttachment, [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", sa.OrderId), ("f", sb.FileId), ("a", System)]);
        Assert.Equal("fk_work_order_attachment_file_id", file.ConstraintName);

        // control: A's own ids insert (rolled back; the deferred keys checked)
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertComment, CommentArgs(a, Guid.CreateVersion7(), "request", sa.RequestId));
            await Sql.ExecAsync(c, InsertComment, CommentArgs(a, Guid.CreateVersion7(), "work_order", sa.OrderId));
            await Sql.ExecAsync(c, InsertMail, MailArgs(a, Guid.CreateVersion7(), sa.RequestId, sa.ContactId));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            var f2 = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertFile, ("o", a.OrgId), ("f", f2), ("a", System));
            return await Sql.ExecAsync(c, InsertAttachment, ("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", sa.OrderId), ("f", f2), ("a", System));
        }));
    }

    // ---------------------------------------------------------------- catalog

    // Run 7 CO-R7-15 I-1 (disclosed amendment): comment and contact_mail_outbox lose ww_app DELETE and gain the ww_owner_purge policy (M077)
    [Fact] // M035: ENABLE + FORCE RLS with ww_tenant_isolation; ww_app SELECT/INSERT/UPDATE, DELETE only where the retention guard stands (comment, outbox), never TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM035_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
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
        Assert.Equal(
        [
            // M040 (Run 3 R5b; disclosed Database Engineer edit): app.comment gains tg_comment_after_seal_marked, tg_comment_no_edit_after_seal and tg_comment_revision_kept
            "comment|True|True|ww_owner_purge:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_comment_after_seal_marked,tg_comment_body_guard,tg_comment_no_edit_after_seal,tg_comment_revision_kept,tg_comment_subject_check,tg_comment_visibility_one_way,tg_guard_retention_delete,tg_immutable_keys,tg_reject_truncate",
            "contact_mail_outbox|True|True|ww_owner_purge:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_guard_retention_delete,tg_immutable_keys,tg_reject_truncate",
            "work_order_attachment|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate,tg_work_order_child_sealed",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)"), pks);
    }

    [Fact] // F40: the requester email outbox stores no address and no message text: no such column; the payload refuses an address or description key (23514); the error class is a code, not a message; control: an ids-only payload and a code insert
    public async Task GivenOutbox_WhenInspectedAndWritten_ThenNoAddressOrTextIsStorable()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var columns = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'contact_mail_outbox' ORDER BY ordinal_position");
        Assert.NotEmpty(columns);
        Assert.DoesNotContain(columns, c => c.Contains("email", StringComparison.Ordinal) || c.Contains("address", StringComparison.Ordinal)
            || c.Contains("recipient", StringComparison.Ordinal) || c is "to" or "body" or "subject" or "description" or "message" or "text" or "last_error");

        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        foreach (var payload in new[] { """{"email":"robin.caller@example.test"}""", """{"description":"Lamp flickers"}""", """{"contact_email":"x@example.test"}""", """{"address":"x"}""", "[1]" })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertMail, MailArgs(b, Guid.CreateVersion7(), s.RequestId, s.ContactId, payload)));
            Assert.Equal("ck_contact_mail_outbox_payload", ex.ConstraintName);
        }

        var err = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.contact_mail_outbox SET last_error_class = 'Mailbox robin.caller@example.test unavailable', row_version = row_version + 1 WHERE id = @id", ("id", s.MailId)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, err.SqlState);
        var both = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.contact_mail_outbox SET sent_at = now(), failed_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.MailId)));
        Assert.Equal("ck_contact_mail_outbox_outcome", both.ConstraintName);
        var digest = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.contact_mail_outbox (org_id, id, request_id, contact_id, kind, created_by, updated_by) VALUES (@o, uuidv7(), @r, @c, 'digest', @a, @a)
            """, ("o", b.OrgId), ("r", s.RequestId), ("c", s.ContactId), ("a", System)));
        Assert.Equal("ck_contact_mail_outbox_digest", digest.ConstraintName);

        // control: ids and codes only, an error code, and one digest per request and day
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertMail, MailArgs(b, Guid.CreateVersion7(), s.RequestId, s.ContactId, """{"reference":"ABCD1234","status":"in_review"}"""));
            await Sql.ExecAsync(c, "UPDATE app.contact_mail_outbox SET attempts = attempts + 1, last_error_class = 'smtp.timeout', row_version = row_version + 1 WHERE id = @id", ("id", s.MailId));
            return await Sql.ExecAsync(c, """
                INSERT INTO app.contact_mail_outbox (org_id, id, request_id, contact_id, kind, digest_date, created_by, updated_by) VALUES (@o, uuidv7(), @r, @c, 'digest', current_date, @a, @a)
                """, ("o", b.OrgId), ("r", s.RequestId), ("c", s.ContactId), ("a", System));
        }));
    }

    // ---------------------------------------------------------------- comment CHECKs and triggers

    [Fact] // Comments spec 3.1 / 3.2: visibility is internal or requester only; subject_type request or work_order; info_request and requester_reply are always requester-visible; a contact author only replies (23514); control: the allowed shapes insert
    public async Task GivenCommentChecks_WhenViolated_ThenRefused_AndAllowedShapesInsert()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);

        async Task<string?> Check((string, object?)[] args, string sql = InsertComment) =>
            (await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, sql, args))).ConstraintName;

        Assert.Equal("comment_visibility_check", await Check(CommentArgs(b, Guid.CreateVersion7(), "request", s.RequestId, "public")));
        Assert.Equal("comment_visibility_check", await Check(CommentArgs(b, Guid.CreateVersion7(), "request", s.RequestId, "requester_visible")));
        Assert.Equal("comment_subject_type_check", await Check(CommentArgs(b, Guid.CreateVersion7(), "asset", s.RequestId)));
        Assert.Equal("ck_comment_requester_kind", await Check(CommentArgs(b, Guid.CreateVersion7(), "request", s.RequestId, "internal", "info_request")));
        Assert.Equal("ck_comment_requester_kind", await Check(CommentArgs(b, Guid.CreateVersion7(), "request", s.RequestId, "internal", "requester_reply")));
        Assert.Equal("ck_comment_author", await Check([("o", b.OrgId), ("s", s.RequestId), ("site", b.SiteId), ("c", s.ContactId), ("a", System)], """
            INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_contact_id, body, visibility, kind, occurred_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'request', @s, @site, 'contact', @c, 'More detail', 'requester', 'comment', now(), @a, @a)
            """));
        Assert.Equal("comment_body_check", await Check([("o", b.OrgId), ("s", s.RequestId), ("site", b.SiteId), ("u", b.AdminId), ("a", System)], """
            INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_user_id, body, occurred_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'request', @s, @site, 'user', @u, repeat('x', 4001), now(), @a, @a)
            """));

        // control: internal by default, an info request, and the contact's reply (rolled back; deferred contact key checked)
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "request", s.RequestId, "requester", "info_request"));
            await Sql.ExecAsync(c, """
                INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_contact_id, body, visibility, kind, occurred_at, created_by, updated_by)
                VALUES (@o, uuidv7(), 'request', @s, @site, 'contact', @c, 'It flickers at night', 'requester', 'requester_reply', now(), @a, @a)
                """, ("o", b.OrgId), ("s", s.RequestId), ("site", b.SiteId), ("c", s.ContactId), ("a", System));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return await Sql.ScalarAsync<int>(c, "SELECT count(*)::int FROM app.comment WHERE id = @id AND visibility = 'internal' AND kind = 'comment' AND status = 'posted'", ("id", s.CommentId));
        }));
    }

    [Fact] // Comments spec 3.2 items 2 to 4 and C3: requester-visible never returns to internal (WW001); the body changes only as an edit (WW001); a requester-visible comment on a work order without a requester is refused (23514); controls: internal -> requester on a request, an edit with edit_count + 1
    public async Task GivenCommentTriggers_WhenRulesBroken_ThenRefused_AndAllowedChangesPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var visible = Guid.CreateVersion7();
        await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertComment, CommentArgs(b, visible, "request", s.RequestId, "requester")), commit: true);

        var back = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.comment SET visibility = 'internal', row_version = row_version + 1 WHERE id = @id", ("id", visible)));
        Assert.Equal("WW001", back.SqlState);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.comment SET visibility = 'internal', row_version = row_version + 1 WHERE id = @id", ("id", visible))).SqlState);
        }

        var rewrite = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.comment SET body = 'Rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.CommentId)));
        Assert.Equal("WW001", rewrite.SqlState);
        var hidden = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.comment SET status = 'hidden', hidden_at = now(), hidden_by = @u, hide_reason = 'Off topic', row_version = row_version + 1 WHERE id = @id", ("id", s.CommentId), ("u", b.AdminId));
            return await Sql.RaisesAsync(c, "UPDATE app.comment SET body = 'Rewritten', edit_count = edit_count + 1, edited_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.CommentId));
        });
        Assert.Equal("WW001", hidden.SqlState);

        var noRequester = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "work_order", s.OrderId, "requester")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, noRequester.SqlState);
        var keys = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.comment SET subject_id = @r, row_version = row_version + 1 WHERE id = @id", ("r", Guid.CreateVersion7()), ("id", s.CommentId)));
        Assert.Equal("WW003", keys.SqlState);

        // controls: widen an internal comment on a request; edit with edit_count + 1; an internal comment on the work order
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.comment SET visibility = 'requester', visibility_changed_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.CommentId));
            await Sql.ExecAsync(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "work_order", s.OrderId));
            return await Sql.ExecAsync(c, "UPDATE app.comment SET body = 'Checked the fitting and the switch', edit_count = edit_count + 1, edited_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.CommentId));
        }));
    }

    // ---------------------------------------------------------------- retention purge (F44)

    public static TheoryData<string> PurgeTables => ["work_request", "request_contact", "request_attachment", "request_status_history", "comment", "contact_mail_outbox"];

    /// <summary>
    /// Inside the caller's transaction: a spam request of the organization with one row in each follower table, an approved
    /// purge policy of work_request with a purge record, and an expired "eligible, kept" stamp under the platform default spam
    /// policy. Returns the row id per table and the purge record id.
    /// </summary>
    private static async Task<(Dictionary<string, Guid> Ids, Guid PurgeRecord)> PurgeFixtureAsync(NpgsqlConnection c, Org o, string status = "spam", string policyStatus = "approved")
    {
        Guid r = Guid.CreateVersion7(), contact = Guid.CreateVersion7(), file = Guid.CreateVersion7(), att = Guid.CreateVersion7(), hist = Guid.CreateVersion7();
        Guid cm = Guid.CreateVersion7(), mail = Guid.CreateVersion7(), policy = Guid.CreateVersion7(), pr = Guid.CreateVersion7();
        await Sql.ExecAsync(c, InsertRequest, RequestArgs(o, r, status));
        await Sql.ExecAsync(c, InsertContact, ("o", o.OrgId), ("c", contact), ("r", r), ("a", System));
        await Sql.ExecAsync(c, InsertFile, ("o", o.OrgId), ("f", file), ("a", System));
        await Sql.ExecAsync(c, """
            INSERT INTO app.request_attachment (org_id, id, request_id, file_id, sniffed_type, size_bytes, ordinal, added_by_kind, added_by_user_id, created_by, updated_by)
            VALUES (@o, @id, @r, @f, 'image/jpeg', 2048, 1, 'user', @u, @a, @a)
            """, ("o", o.OrgId), ("id", att), ("r", r), ("f", file), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, """
            INSERT INTO app.request_status_history (org_id, id, request_id, to_status, transition, actor_kind, actor_user_id, occurred_at, created_by, updated_by)
            VALUES (@o, @id, @r, 'new', 'submit_signed_in', 'user', @u, now(), @a, @a)
            """, ("o", o.OrgId), ("id", hist), ("r", r), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, InsertComment, CommentArgs(o, cm, "request", r));
        await Sql.ExecAsync(c, InsertMail, MailArgs(o, mail, r, contact));
        var type = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.record_type WHERE code = 'work_request'");
        var spamPolicy = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.retention_policy WHERE org_id IS NULL AND record_type_id = @t AND scope = 'platform_default' AND trigger_event = 'spam_marked'", ("t", type));
        Assert.NotEqual(Guid.Empty, spamPolicy);
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_policy (org_id, id, record_type_id, criteria, approved_by, approved_at, status, preview_result, created_by, updated_by)
            VALUES (@o, @id, @t, '{"status":"eligible_kept","held":false}', CASE WHEN @st = 'approved' THEN @u END, CASE WHEN @st = 'approved' THEN now() END, @st,
                    CASE WHEN @st = 'approved' THEN '{}'::jsonb END, @a, @a)
            """, ("o", o.OrgId), ("id", policy), ("t", type), ("u", o.AdminId), ("st", policyStatus), ("a", System));
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_record (org_id, id, purge_policy_id, record_type_id, records_purged, rule_version, approved_by, executed_by, executed_at, manifest_hash, dry_run_ref, created_by, updated_by)
            VALUES (@o, @id, @p, @t, 1, 1, @u, @u, now(), repeat('0', 64), uuidv7(), @a, @a)
            """, ("o", o.OrgId), ("id", pr), ("p", policy), ("t", type), ("u", o.AdminId), ("a", System));
        await Sql.ExecAsync(c, """
            INSERT INTO rules.retention_stamp (org_id, id, record_type_id, record_id, trigger_occurred_at, policy_id, policy_version, retain_until, status, created_by, updated_by)
            VALUES (@o, uuidv7(), @t, @r, now() - interval '40 days', @p, 1, current_date - 10, 'eligible_kept', @a, @a)
            """, ("o", o.OrgId), ("t", type), ("r", r), ("p", spamPolicy), ("a", System));
        var ids = new Dictionary<string, Guid>
        {
            ["work_request"] = r, ["request_contact"] = contact, ["request_attachment"] = att, ["request_status_history"] = hist, ["comment"] = cm, ["contact_mail_outbox"] = mail,
        };
        return (ids, pr);
    }

    private static Task SetPurgeAsync(NpgsqlConnection c, Guid purgeRecord) =>
        Sql.ExecAsync(c, "SELECT set_config('app.purge_record_id', @p, true)", ("p", purgeRecord.ToString()));

    [Theory] // F44 / PEN-16 AC5: outside a purge context a DELETE of the request or a follower is refused by rules.tg_guard_retention_delete (WW002) for ww_app, even with an approved policy and an eligible stamp present; the superuser too; control: the row is there
    [MemberData(nameof(PurgeTables))]
    public async Task GivenEligibleSpamRequest_WhenDeletedOutsidePurge_ThenWW002(string table)
    {
        var (_, b) = await OrgsAsync();
        var (state, count) = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (ids, _) = await PurgeFixtureAsync(c, b);
            var n = await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE id = @id", ("id", ids[table]));
            var ex = await Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE id = @id", ("id", ids[table]));
            return (ex.SqlState, n);
        });
        Assert.Equal(1L, count);
        // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); was "WW002" from the retention guard
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, state);

        // the superuser (bypasses RLS and grants) meets the same guard on a committed row (B's seeded comment and request)
        var s = await SeedAsync(b);
        await using var super = await fx.OpenAsync(DbRole.Super);
        var target = table switch { "comment" => ("comment", s.CommentId), "contact_mail_outbox" => ("contact_mail_outbox", s.MailId), "request_contact" => ("request_contact", s.ContactId), _ => ("work_request", s.RequestId) };
        Assert.Equal("WW002", (await Sql.RaisesAsync(super, $"DELETE FROM app.{target.Item1} WHERE id = @id", ("id", target.Item2))).SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, $"SELECT count(*) FROM app.{target.Item1} WHERE id = @id", ("id", target.Item2)));
    }

    [Fact] // F44 / PEN-16 AC5: inside the context of an approved purge of an eligible, expired, unheld spam request, the followers and then the request are deleted (one row each; the deferred keys hold); control: nothing of A is reachable from B's purge
    public async Task GivenApprovedPurgeContext_WhenFollowersAndRequestDeleted_ThenAllowed()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var deleted = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (ids, pr) = await PurgeFixtureAsync(c, b);
            await SetPurgeAsync(c, pr);
            var counts = new List<string>();
            // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the family is purged through the SECURITY DEFINER
            // function rules.purge_request_family (children first, then the request) instead of one DELETE per table
            counts.Add($"purged:{await Sql.ScalarAsync<int>(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { ids["work_request"] }))}");
            foreach (var t in new[] { "contact_mail_outbox", "comment", "request_status_history", "request_attachment", "request_contact", "work_request" })
            {
                counts.Add($"{t}:{await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{t} WHERE id = @id", ("id", ids[t]))}");
            }

            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            // A's rows are invisible to B's purge (the function acts on the current organization only): zero rows, no error
            counts.Add($"a:{await Sql.ScalarAsync<int>(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { sa.RequestId }))}");
            return counts;
        });
        Assert.Equal(["purged:1", "contact_mail_outbox:0", "comment:0", "request_status_history:0", "request_attachment:0", "request_contact:0", "work_request:0", "a:0"], deleted);
        Assert.Equal(1L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.comment WHERE id = @id", ("id", sa.CommentId))));
    }

    [Fact] // F44 (spec 4.4 T18, T25): even inside a purge context an open request (restored from spam) is not purged (tg_request_purge_terminal, WW002), a draft policy gives no purge (WW002), and a work order's comment has no request stamp (WW002)
    public async Task GivenPurgeContext_WhenOpenRequestDraftPolicyOrWorkOrderComment_ThenWW002()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);

        var open = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (ids, pr) = await PurgeFixtureAsync(c, b, status: "new");
            await SetPurgeAsync(c, pr);
            // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the guard is reached through rules.purge_request_family
            return await Sql.RaisesAsync(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { ids["work_request"] }));
        });
        Assert.Equal("WW002", open.SqlState);
        Assert.Contains("cannot be purged", open.MessageText, StringComparison.Ordinal);

        var draft = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (ids, pr) = await PurgeFixtureAsync(c, b, policyStatus: "draft");
            await SetPurgeAsync(c, pr);
            // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the guard is reached through rules.purge_request_family
            return await Sql.RaisesAsync(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { ids["work_request"] }));
        });
        Assert.Equal("WW002", draft.SqlState);

        var orderComment = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (_, pr) = await PurgeFixtureAsync(c, b);
            var cm = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertComment, CommentArgs(b, cm, "work_order", s.OrderId));
            await SetPurgeAsync(c, pr);
            return await Sql.RaisesAsync(c, "DELETE FROM app.comment WHERE id = @id", ("id", cm));
        });
        // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); was "WW002" (no request stamp); a work order comment is
        // not in the request family, so rules.purge_request_family never reaches it
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, orderComment.SqlState);
    }

    [Fact] // M035: a work order attachment is never deleted: 42501 for ww_app, tg_reject_delete (WW002) for the superuser; control: the row is there
    public async Task GivenWorkOrderAttachment_WhenDeleted_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.work_order_attachment WHERE id = @id", ("id", s.AttachmentId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW002", (await Sql.RaisesAsync(super, "DELETE FROM app.work_order_attachment WHERE id = @id", ("id", s.AttachmentId))).SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.work_order_attachment WHERE id = @id", ("id", s.AttachmentId)));
    }

    // ---------------------------------------------------------------- audit actor and source (F46, SF-20)

    private const string InsertAudit = """
        INSERT INTO audit.audit_event (org_id, id, seq, actor_id, actor_kind, actor_name, action, entity_type, entity_id, request_id, source, prev_hash, row_hash)
        SELECT h.org_id, uuidv7(), h.last_seq + 1, CAST(@actor AS uuid), @kind, 'Requester', 'requests.request.info_provided', 'work_request', @e, uuidv7(), @src, h.last_hash,
               sha256(convert_to(gen_random_uuid()::text, 'UTF8'))
        FROM audit.audit_chain_head h WHERE h.org_id = @o
        """;

    [Fact] // F46 / SF-20: audit_event accepts actor kind contact with source public and a null actor id (and the earlier values); an unknown actor kind or source is still refused by the named CHECKs (23514); all rolled back
    public async Task GivenAuditChecks_WhenContactAndPublicWritten_ThenAccepted_AndUnknownRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        (string, object?)[] Args(string kind, string source, bool noActor = false) => [("o", b.OrgId), ("actor", noActor ? null : s.ContactId), ("kind", kind), ("e", s.RequestId), ("src", source)];

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertAudit, Args("contact", "public"))));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertAudit, Args("contact", "public", noActor: true)))); // F46: a contact action carries no actor id
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertAudit, Args("user", "ui")))); // control: earlier values still pass

        var kind = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertAudit, Args("visitor", "public")));
        Assert.Equal("audit_event_actor_kind_check", kind.ConstraintName);
        var source = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertAudit, Args("contact", "email")));
        Assert.Equal("audit_event_source_check", source.ConstraintName);

        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var defs = await Sql.RowsAsync(owner, """
            SELECT conname || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conrelid = 'audit.audit_event'::regclass AND conname IN ('audit_event_actor_kind_check', 'audit_event_source_check') ORDER BY 1
            """);
        Assert.Equal(2, defs.Count);
        Assert.Contains("'contact'", defs[0], StringComparison.Ordinal);
        Assert.Contains("'public'", defs[1], StringComparison.Ordinal);
        // the partitions carry the same (inherited) constraints
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_inherits i
            WHERE i.inhparent = 'audit.audit_event'::regclass
              AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conrelid = i.inhrelid AND k.conname = 'audit_event_actor_kind_check' AND pg_get_constraintdef(k.oid) LIKE '%''contact''%')
            """));
    }

    // ---------------------------------------------------------------- seeds

    [Fact] // M035 seeds: comment and contact_mail_outbox follow work_request (purge supported), work_order_attachment follows work_order (no purge); the platform default spam policy (30 days from spam_marked, own_event); rule set requests.triage with its four defaults and a citation under 500 characters
    public async Task GivenSystemSeed_WhenRead_ThenRecordTypesSpamPolicyAndTriageRules()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(
        [
            "comment|app.comment|true|work_request|subject_id",
            "contact_mail_outbox|app.contact_mail_outbox|true|work_request|request_id",
            "work_order_attachment|app.work_order_attachment|false|work_order|work_order_id",
        ], await Sql.RowsAsync(super, """
            SELECT r.code || '|' || r.table_name || '|' || r.purge_supported || '|' || p.code || '|' || r.follows_column
            FROM rules.record_type r JOIN rules.record_type p ON p.id = r.follows_record_type_id
            WHERE r.code IN ('comment', 'contact_mail_outbox', 'work_order_attachment') ORDER BY r.code
            """));
        Assert.Equal(["30|day|spam_marked|own_event|spam_marked|company_policy|1|true"], await Sql.RowsAsync(super, """
            SELECT p.period_value || '|' || p.period_unit || '|' || p.trigger_event || '|' || p.anchor_kind || '|' || p.anchor_event || '|' || p.basis || '|' || p.version || '|' || (p.source_citation LIKE 'orchestrator default 2026-11-02, to confirm%')
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE p.org_id IS NULL AND p.scope = 'platform_default' AND t.code = 'work_request'
            """));
        Assert.Equal(
        [
            "requests.contact_mail_backoff_minutes:5:minutes",
            "requests.contact_mail_max_attempts:5:attempts",
            "requests.duplicate_min_score:0.3:score",
            "requests.duplicate_window_days:30:days",
        ], await Sql.RowsAsync(super, """
            SELECT v.rule_key || ':' || v.value_number::float8::text || ':' || v.unit FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'requests.triage' ORDER BY 1
            """));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM rules.rule_set WHERE org_id IS NULL AND name = 'requests.triage' AND char_length(source_citation) < 500 AND source_citation LIKE 'orchestrator default 2026-11-02, to confirm%'
            """));
    }

    [Fact] // M035 / contract: the "Request decline reason" list (requests area, five reasons, 'other' system-defined) is seeded at provisioning and kept once by the release upgrade (existing organizations); it is not the work order Decline reason list
    public async Task GivenOrganization_WhenProvisionedAndUpgraded_ThenRequestDeclineReasonsOnce()
    {
        var (_, b) = await OrgsAsync();
        const string Values = """
            SELECT v.code || ':' || v.system_defined FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'requests' AND l.name_normalized = 'request decline reason' ORDER BY v.sort_order
            """;
        string[] expected = ["duplicate:false", "not_maintenance:false", "out_of_scope:false", "already_fixed:false", "other:true"];
        Assert.Equal(expected, await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, Values)));

        await fx.RunAsync(b.OrgId, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());
        Assert.Equal(expected, await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, Values)));
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.config_list WHERE owning_area = 'work_orders' AND name_normalized = 'decline reason'")));
    }

    private Task<Guid> NewFileAsync(Org o) => fx.AsAppAsync(o.OrgId, async c =>
    {
        var f = Guid.CreateVersion7();
        await Sql.ExecAsync(c, InsertFile, ("o", o.OrgId), ("f", f), ("a", System));
        return f;
    }, commit: true);
}
