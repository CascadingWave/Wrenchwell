using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R5b, migration M040 (Database Engineer; R5b contract forks F76, F77, F80, F81, F82; Functional Spec Comments
/// v1 sections 3, 5, 6, 7, 8 and 12). At the database floor, for the three new tables (comment_revision, comment_mention,
/// comment_attachment): as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each refusal
/// paired with a negative control from B's own context; foreign keys stay inside the organization; RLS, grants and
/// triggers as designed; DELETE refused for ww_app (42501) and for every role outside the purge of the comment (WW002),
/// while the purge of a request comment removes its children with it (cascade) and a legal hold keeps all of them. Every
/// UPDATE must bump row_version by one (40001 otherwise). Revisions are append-only; a comment's body changes only with
/// its revision (checked at commit) and never after the seal. Mentions: kind and role agree, one row per person, notified
/// once. Comments, their mentions, attachments and revisions are allowed on a closed order (no child seal), after_seal is
/// true exactly on a closed order, and the order row is untouched. A contact's reply takes no attachment. Seeds: rule set
/// comments.thread and the record types. Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class CommentThreadIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["comment_attachment", "comment_mention", "comment_revision"];

    private const string InsertRequest = """
        INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                      requester_kind, requester_user_id, submitted_at, created_by, updated_by)
        VALUES (@o, @r, upper(substr(md5(random()::text), 1, 8)), @st, 'signed_in', @site, @loc, 'Door sticks', 'Door sticks', 'user', @u, now(), @a, @a)
        """;

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'CMT-' || substr(md5(random()::text), 1, 10), 'Comment probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertComment = """
        INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_user_id, body, after_seal, occurred_at, created_by, updated_by)
        VALUES (@o, @id, @st, @s, @site, 'user', @u, 'Checked the hinge', @seal, now(), @a, @a)
        """;

    private const string InsertFile = """
        INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
        VALUES (@o, @f, 'photo.jpg', 'image/jpeg', 2048, encode(sha256(convert_to(random()::text, 'UTF8')), 'hex'), @o::text || '/' || gen_random_uuid()::text, 'not_scanned', @a, @a)
        """;

    private const string InsertRevision = """
        INSERT INTO app.comment_revision (org_id, id, comment_id, version, prior_body, edited_by, edited_at, created_by, updated_by)
        VALUES (@o, @id, @c, @v, @prior, @u, now(), @a, @a)
        """;

    private const string InsertMention = """
        INSERT INTO app.comment_mention (org_id, id, comment_id, kind, user_id, source_role_id, created_by, updated_by)
        VALUES (@o, @id, @c, @kind, @u, @role, @a, @a)
        """;

    private const string InsertAttachment = """
        INSERT INTO app.comment_attachment (org_id, id, comment_id, file_id, label, created_by, updated_by)
        VALUES (@o, @id, @c, @f, 'Hinge photo', @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: request R with comment C (edited once: revision REV version 1), a mention M of the
    /// technician, an attachment ATT of file F, a spare file SPARE (for insert probes), work order W (open) and the
    /// Technician role.
    /// </summary>
    private sealed record Seeded(Guid Request, Guid Comment, Guid Revision, Guid Mention, Guid Attachment, Guid File, Guid Spare, Guid Order, Guid Role);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m040-iso-a"), await OrgAsync("m040-iso-b"));

    private static (string, object?)[] RequestArgs(Org o, Guid id, string status = "new") =>
        [("o", o.OrgId), ("r", id), ("st", status), ("site", o.SiteId), ("loc", o.S.Room1), ("u", o.AdminId), ("a", System)];

    private static (string, object?)[] OrderArgs(Org o, Guid id) => [("o", o.OrgId), ("w", id), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    private static (string, object?)[] CommentArgs(Org o, Guid id, string subjectType, Guid subject, bool afterSeal = false) =>
        [("o", o.OrgId), ("id", id), ("st", subjectType), ("s", subject), ("site", o.SiteId), ("u", o.AdminId), ("seal", afterSeal), ("a", System)];

    private static (string, object?)[] RevisionArgs(Guid org, Guid id, Guid comment, int version, string prior, Guid editor) =>
        [("o", org), ("id", id), ("c", comment), ("v", version), ("prior", prior), ("u", editor), ("a", System)];

    private static (string, object?)[] MentionArgs(Guid org, Guid id, Guid comment, Guid user, Guid? role = null) =>
        [("o", org), ("id", id), ("c", comment), ("kind", role is null ? "user" : "role"), ("u", user), ("role", role), ("a", System)];

    private static (string, object?)[] AttachmentArgs(Guid org, Guid id, Guid comment, Guid file) =>
        [("o", org), ("id", id), ("c", comment), ("f", file), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid r = Guid.CreateVersion7(), cm = Guid.CreateVersion7(), rev = Guid.CreateVersion7(), m = Guid.CreateVersion7(), att = Guid.CreateVersion7();
            Guid f = Guid.CreateVersion7(), spare = Guid.CreateVersion7(), w = Guid.CreateVersion7();
            var role = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                (string, object?) O = ("o", o.OrgId), A = ("a", System);
                role = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role WHERE org_id = @o AND name = 'Technician'", O);
                await Sql.ExecAsync(c, InsertRequest, RequestArgs(o, r));
                await Sql.ExecAsync(c, InsertComment, CommentArgs(o, cm, "request", r));
                // C2: the edit writes the revision (the text before) and edit_count + 1 together
                await Sql.ExecAsync(c, InsertRevision, RevisionArgs(o.OrgId, rev, cm, 1, "Checked the hinge", o.AdminId));
                await Sql.ExecAsync(c, "UPDATE app.comment SET body = 'Checked the hinge and the closer', edit_count = 1, edited_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", cm));
                await Sql.ExecAsync(c, InsertMention, MentionArgs(o.OrgId, m, cm, o.TechId));
                await Sql.ExecAsync(c, InsertFile, O, ("f", f), A);
                await Sql.ExecAsync(c, InsertFile, O, ("f", spare), A);
                await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(o.OrgId, att, cm, f));
                return await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
            }, commit: true);
            s = new Seeded(r, cm, rev, m, att, f, spare, w, role);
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
        "comment_revision" => s.Revision,
        "comment_mention" => s.Mention,
        "comment_attachment" => s.Attachment,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "comment_revision" => (InsertRevision, RevisionArgs(o.OrgId, Guid.CreateVersion7(), s.Comment, 99, "Earlier text", o.AdminId)),
        "comment_mention" => (InsertMention, MentionArgs(o.OrgId, Guid.CreateVersion7(), s.Comment, o.AdminId)),
        "comment_attachment" => (InsertAttachment, AttachmentArgs(o.OrgId, Guid.CreateVersion7(), s.Comment, s.Spare)),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    /// <summary>One statement per table reaching the organization's rows (an UPDATE bumping row_version, or a read for the append-only table).</summary>
    public static TheoryData<string, string> Updates => new()
    {
        { "comment_attachment", "UPDATE app.comment_attachment SET label = label, row_version = row_version + 1 WHERE org_id = @t" },
        { "comment_mention", "UPDATE app.comment_mention SET updated_by = updated_by, row_version = row_version + 1 WHERE org_id = @t" },
        { "comment_revision", "SELECT count(*) FROM app.comment_revision WHERE org_id = @t" },
    };

    public static TheoryData<string> UpdatableTables => ["comment_attachment", "comment_mention"];

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    /// <summary>Runs the statements, then forces the deferred checks; returns the error (the savepoint is rolled back).</summary>
    private static async Task<PostgresException> AtCommit(NpgsqlConnection c, params (string Sql, (string, object?)[] Args)[] statements)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        foreach (var (sql, args) in statements) await Sql.ExecAsync(c, sql, args);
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
        Assert.True(await Run(b.OrgId, commit: false) > 0, $"negative control: B's context must reach its {table} rows ({table})");
    }

    [Fact] // M040: references stay inside the organization (23503 naming the key); control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var revComment = await Isolated(c, InsertRevision, RevisionArgs(a.OrgId, NewId(), sb.Comment, 50, "x", a.AdminId));
            var revEditor = await Isolated(c, InsertRevision, RevisionArgs(a.OrgId, NewId(), sa.Comment, 50, "x", b.AdminId));
            var menComment = await Isolated(c, InsertMention, MentionArgs(a.OrgId, NewId(), sb.Comment, a.AdminId));
            var menUser = await Isolated(c, InsertMention, MentionArgs(a.OrgId, NewId(), sa.Comment, b.AdminId));
            var menRole = await Isolated(c, InsertMention, MentionArgs(a.OrgId, NewId(), sa.Comment, a.AdminId, sb.Role));
            var attComment = await Isolated(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sb.Comment, sa.Spare));
            var attFile = await Isolated(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sa.Comment, sb.Spare));

            // control: A's own ids insert
            var own = await Sql.ExecAsync(c, InsertRevision, RevisionArgs(a.OrgId, NewId(), sa.Comment, 50, "x", a.AdminId));
            own += await Sql.ExecAsync(c, InsertMention, MentionArgs(a.OrgId, NewId(), sa.Comment, a.AdminId, sa.Role));
            own += await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(a.OrgId, NewId(), sa.Comment, sa.Spare));
            return (revComment, revEditor, menComment, menUser, menRole, attComment, attFile, own);
        });

        Assert.Equal("fk_comment_revision_comment_id", r.revComment.ConstraintName);
        Assert.Equal("fk_comment_revision_edited_by", r.revEditor.ConstraintName);
        Assert.Equal("fk_comment_mention_comment_id", r.menComment.ConstraintName);
        Assert.Equal("fk_comment_mention_user_id", r.menUser.ConstraintName);
        Assert.Equal("fk_comment_mention_source_role_id", r.menRole.ConstraintName);
        Assert.Equal("fk_comment_attachment_comment_id", r.attComment.ConstraintName);
        Assert.Equal("fk_comment_attachment_file_id", r.attFile.ConstraintName);
        Assert.Equal(3, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M040: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (UPDATE except revisions), never DELETE or TRUNCATE; the triggers (no order seal); PK (org_id, id); nothing for PUBLIC or ww_operator; the comment keys cascade; the new comment triggers
    public async Task GivenM040_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True";
        Assert.Equal(
        [
            $"comment_attachment|{Rls}|True|False|False|tg_bump_row_version,tg_comment_attachment_author,tg_comment_child_delete,tg_immutable_keys,tg_reject_truncate",
            $"comment_mention|{Rls}|True|False|False|tg_bump_row_version,tg_comment_child_delete,tg_comment_mention_notified_once,tg_immutable_keys,tg_reject_truncate",
            $"comment_revision|{Rls}|False|False|False|tg_bump_row_version,tg_comment_child_delete,tg_immutable_keys,tg_reject_truncate,tg_reject_update",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // the keys to the comment cascade (a child goes only with its purged comment); every other key does not
        Assert.Equal(
        [
            "fk_comment_attachment_comment_id|c", "fk_comment_attachment_file_id|a", "fk_comment_attachment_org_id|a",
            "fk_comment_mention_comment_id|c", "fk_comment_mention_org_id|a", "fk_comment_mention_source_role_id|a", "fk_comment_mention_user_id|a",
            "fk_comment_revision_comment_id|c", "fk_comment_revision_edited_by|a", "fk_comment_revision_org_id|a",
        ], await Sql.RowsAsync(owner, """
            SELECT conname || '|' || confdeltype::text FROM pg_constraint
            WHERE contype = 'f' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY conname COLLATE "C"
            """, ("t", AllTables)));

        // app.comment: the deferred revision check and the two seal triggers; still no order seal on the comment itself
        Assert.Equal(
        [
            "tg_comment_after_seal_marked|false|false",
            "tg_comment_no_edit_after_seal|false|false",
            "tg_comment_revision_kept|true|true",
        ], await Sql.RowsAsync(owner, """
            SELECT tgname || '|' || tgdeferrable || '|' || tginitdeferred FROM pg_trigger
            WHERE tgrelid = 'app.comment'::regclass AND tgname IN ('tg_comment_revision_kept', 'tg_comment_no_edit_after_seal', 'tg_comment_after_seal_marked', 'tg_work_order_child_sealed')
            ORDER BY tgname
            """));
    }

    [Theory] // M040: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS and grants is stopped by tg_comment_child_delete (WW002), also with a purge in context while the comment is there; control: the rows are there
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
        Assert.Equal("WW002", (await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId))).SqlState);
        await Sql.ExecAsync(super, "SELECT set_config('app.purge_record_id', @p, false)", ("p", Guid.CreateVersion7().ToString()));
        Assert.Equal("WW002", (await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId))).SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId)));
    }

    // ---------------------------------------------------------------- every UPDATE bumps row_version

    [Theory] // M040: an UPDATE that does not write row_version + 1 is refused (40001); with the bump the row's version moves by exactly one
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

    // ---------------------------------------------------------------- revisions and edits (spec 3.2 item 4, C2, section 7)

    [Fact] // spec 3.2 item 4 and 7: a revision never changes (42501 for ww_app, WW001 for every role); a body change without its revision (or with the wrong prior text) is refused at commit (WW001); one revision per version; control: an edit with its revision commits and both prior texts are kept
    public async Task GivenComment_WhenEditedWithoutRevision_ThenRefused_AndRevisionsAppendOnly()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Edit = "UPDATE app.comment SET body = @body, edit_count = edit_count + 1, edited_at = now(), row_version = row_version + 1 WHERE id = @id";
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var update = await Isolated(c, "UPDATE app.comment_revision SET prior_body = 'Rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.Revision));
            var noRevision = await AtCommit(c, (Edit, new (string, object?)[] { ("body", "Third text"), ("id", s.Comment) }));
            var wrongPrior = await AtCommit(c,
                (InsertRevision, RevisionArgs(b.OrgId, Guid.CreateVersion7(), s.Comment, 2, "Not the text before", b.AdminId)),
                (Edit, new (string, object?)[] { ("body", "Third text"), ("id", s.Comment) }));
            var twice = await Isolated(c, InsertRevision, RevisionArgs(b.OrgId, Guid.CreateVersion7(), s.Comment, 1, "Checked the hinge", b.AdminId));

            // control: the second edit with its revision (the text before it) passes the commit check
            await Sql.ExecAsync(c, InsertRevision, RevisionArgs(b.OrgId, Guid.CreateVersion7(), s.Comment, 2, "Checked the hinge and the closer", b.AdminId));
            await Sql.ExecAsync(c, Edit, ("body", "Checked the hinge, the closer and the strike"), ("id", s.Comment));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            var kept = await Sql.RowsAsync(c, "SELECT version || ':' || prior_body FROM app.comment_revision WHERE comment_id = @c ORDER BY version", ("c", s.Comment));
            return (update, noRevision, wrongPrior, twice, kept);
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.update.SqlState);
        Assert.Equal("WW001", r.noRevision.SqlState);
        Assert.Equal("WW001", r.wrongPrior.SqlState);
        Assert.Equal("uq_comment_revision_version", r.twice.ConstraintName);
        Assert.Equal(["1:Checked the hinge", "2:Checked the hinge and the closer"], r.kept);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.comment_revision SET prior_body = 'Owner', row_version = row_version + 1 WHERE id = @id", ("id", s.Revision))).SqlState);
    }

    // ---------------------------------------------------------------- mentions (section 6, C6)

    [Fact] // spec 6 and C6: a role mention names its role, a direct one none; one row per comment and person; the identity never changes (WW003); notified once (WW001); removal carries its edit; control: a role member row, notify and a removal pass
    public async Task GivenMention_WhenShapeOrNoticeBroken_ThenRefused_AndValidChangesPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            var roleWithoutRole = await Isolated(c, "INSERT INTO app.comment_mention (org_id, id, comment_id, kind, user_id, created_by, updated_by) VALUES (@o, uuidv7(), @c, 'role', @u, @a, @a)",
                O, ("c", s.Comment), ("u", b.AdminId), A);
            var userWithRole = await Isolated(c, "INSERT INTO app.comment_mention (org_id, id, comment_id, kind, user_id, source_role_id, created_by, updated_by) VALUES (@o, uuidv7(), @c, 'user', @u, @r, @a, @a)",
                O, ("c", s.Comment), ("u", b.AdminId), ("r", s.Role), A);
            var samePerson = await Isolated(c, InsertMention, MentionArgs(b.OrgId, Guid.CreateVersion7(), s.Comment, b.TechId, s.Role));
            var changeUser = await Isolated(c, "UPDATE app.comment_mention SET user_id = @u, row_version = row_version + 1 WHERE id = @id", ("u", b.AdminId), ("id", s.Mention));
            var removedAlone = await Isolated(c, "UPDATE app.comment_mention SET removed_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Mention));

            // control: a role mention resolved to the administrator; notify the seeded mention, then mark it removed by edit 2
            var roleRow = await Sql.ExecAsync(c, InsertMention, MentionArgs(b.OrgId, Guid.CreateVersion7(), s.Comment, b.AdminId, s.Role));
            var notify = await Sql.ExecAsync(c, "UPDATE app.comment_mention SET notified_at = now() - interval '1 minute', row_version = row_version + 1 WHERE id = @id", ("id", s.Mention));
            var renotify = await Isolated(c, "UPDATE app.comment_mention SET notified_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Mention));
            var remove = await Sql.ExecAsync(c, "UPDATE app.comment_mention SET removed_at = now(), removed_in_edit = 2, row_version = row_version + 1 WHERE id = @id", ("id", s.Mention));
            return (roleWithoutRole, userWithRole, samePerson, changeUser, removedAlone, roleRow, notify, renotify, remove);
        });
        Assert.Equal("ck_comment_mention_kind", r.roleWithoutRole.ConstraintName);
        Assert.Equal("ck_comment_mention_kind", r.userWithRole.ConstraintName);
        Assert.Equal("ux_comment_mention_user", r.samePerson.ConstraintName);
        Assert.Equal("WW003", r.changeUser.SqlState);
        Assert.Equal("ck_comment_mention_removed", r.removedAlone.ConstraintName);
        Assert.Equal("WW001", r.renotify.SqlState);
        Assert.Equal(1, r.roleRow);
        Assert.Equal(1, r.notify);
        Assert.Equal(1, r.remove);
    }

    // ---------------------------------------------------------------- sealed records (section 8, F80) and attachments (D5)

    [Fact] // spec 8, F80: on a closed order a comment with after_seal true, its mention, attachment and revision insert (no child seal) and the order row is untouched; after_seal must match the subject (WW001); an after_seal comment is never edited (WW001); a contact's reply takes no attachment (WW001)
    public async Task GivenClosedOrder_WhenCommenting_ThenAllowedWithAfterSeal_AndOrderUntouched()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            Guid w = Guid.CreateVersion7(), cm = Guid.CreateVersion7(), file = Guid.CreateVersion7(), contact = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            var openSealed = await Isolated(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "work_order", w, afterSeal: true));
            var requestSealed = await Isolated(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "request", s.Request, afterSeal: true));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', row_version = row_version + 1 WHERE id = @w", ("w", w));
            var orderBefore = await Sql.RowsAsync(c, "SELECT row_version || '|' || updated_at::text FROM app.work_order WHERE id = @w", ("w", w));
            var closedUnmarked = await Isolated(c, InsertComment, CommentArgs(b, Guid.CreateVersion7(), "work_order", w));

            var posted = await Sql.ExecAsync(c, InsertComment, CommentArgs(b, cm, "work_order", w, afterSeal: true));
            posted += await Sql.ExecAsync(c, InsertMention, MentionArgs(b.OrgId, Guid.CreateVersion7(), cm, b.TechId));
            await Sql.ExecAsync(c, InsertFile, O, ("f", file), A);
            posted += await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(b.OrgId, Guid.CreateVersion7(), cm, file));
            // the edit is refused by the seal (the comment is still posted, so the hidden-text guard is not what stops it)
            var edit = await Isolated(c, "UPDATE app.comment SET body = 'Changed', edit_count = edit_count + 1, edited_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", cm));
            posted += await Sql.ExecAsync(c, "UPDATE app.comment SET status = 'hidden', hidden_at = now(), hidden_by = @u, hide_reason = 'Wrong order', row_version = row_version + 1 WHERE id = @id",
                ("u", b.AdminId), ("id", cm));
            var orderAfter = await Sql.RowsAsync(c, "SELECT row_version || '|' || updated_at::text FROM app.work_order WHERE id = @w", ("w", w));

            // D5: a contact's reply takes no attachment
            await Sql.ExecAsync(c, "INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by) VALUES (@o, @c, @r, 'Robin Caller', 'robin.caller@example.test', @a, @a)",
                O, ("c", contact), ("r", s.Request), A);
            var reply = Guid.CreateVersion7();
            await Sql.ExecAsync(c, """
                INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_contact_id, body, visibility, kind, occurred_at, created_by, updated_by)
                VALUES (@o, @id, 'request', @r, @site, 'contact', @c, 'It sticks in the morning', 'requester', 'requester_reply', now(), @a, @a)
                """, O, ("id", reply), ("r", s.Request), ("site", b.SiteId), ("c", contact), A);
            var replyAttachment = await Isolated(c, InsertAttachment, AttachmentArgs(b.OrgId, Guid.CreateVersion7(), reply, s.Spare));
            return (openSealed, requestSealed, closedUnmarked, posted, edit, orderBefore, orderAfter, replyAttachment);
        });
        Assert.Equal("WW001", r.openSealed.SqlState);
        Assert.Equal("WW001", r.requestSealed.SqlState);
        Assert.Equal("WW001", r.closedUnmarked.SqlState);
        Assert.Equal(4, r.posted);
        Assert.Equal("WW001", r.edit.SqlState);
        Assert.Contains("closed record", r.edit.MessageText, StringComparison.Ordinal);
        Assert.Equal(r.orderBefore, r.orderAfter);
        Assert.Equal("WW001", r.replyAttachment.SqlState);
    }

    // ---------------------------------------------------------------- retention (spec 12, F82)

    /// <summary>
    /// Inside the caller's transaction: a spam request with a comment that has a revision, a mention and an attachment, an
    /// approved purge policy of work_request with a purge record, and an expired "eligible, kept" stamp under the platform
    /// default spam policy. Returns the request, the comment and the purge record.
    /// </summary>
    private static async Task<(Guid Request, Guid Comment, Guid PurgeRecord)> PurgeFixtureAsync(NpgsqlConnection c, Org o)
    {
        Guid r = Guid.CreateVersion7(), cm = Guid.CreateVersion7(), file = Guid.CreateVersion7(), policy = Guid.CreateVersion7(), pr = Guid.CreateVersion7();
        (string, object?) O = ("o", o.OrgId), A = ("a", System);
        await Sql.ExecAsync(c, InsertRequest, RequestArgs(o, r, "spam"));
        await Sql.ExecAsync(c, InsertComment, CommentArgs(o, cm, "request", r));
        await Sql.ExecAsync(c, InsertRevision, RevisionArgs(o.OrgId, Guid.CreateVersion7(), cm, 1, "Earlier text", o.AdminId));
        await Sql.ExecAsync(c, InsertMention, MentionArgs(o.OrgId, Guid.CreateVersion7(), cm, o.TechId));
        await Sql.ExecAsync(c, InsertFile, O, ("f", file), A);
        await Sql.ExecAsync(c, InsertAttachment, AttachmentArgs(o.OrgId, Guid.CreateVersion7(), cm, file));
        var type = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.record_type WHERE code = 'work_request'");
        var spamPolicy = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.retention_policy WHERE org_id IS NULL AND record_type_id = @t AND scope = 'platform_default' AND trigger_event = 'spam_marked'", ("t", type));
        Assert.NotEqual(Guid.Empty, spamPolicy);
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_policy (org_id, id, record_type_id, criteria, approved_by, approved_at, status, preview_result, created_by, updated_by)
            VALUES (@o, @id, @t, '{"status":"eligible_kept","held":false}', @u, now(), 'approved', '{}'::jsonb, @a, @a)
            """, O, ("id", policy), ("t", type), ("u", o.AdminId), A);
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_record (org_id, id, purge_policy_id, record_type_id, records_purged, rule_version, approved_by, executed_by, executed_at, manifest_hash, dry_run_ref, created_by, updated_by)
            VALUES (@o, @id, @p, @t, 1, 1, @u, @u, now(), repeat('0', 64), uuidv7(), @a, @a)
            """, O, ("id", pr), ("p", policy), ("t", type), ("u", o.AdminId), A);
        await Sql.ExecAsync(c, """
            INSERT INTO rules.retention_stamp (org_id, id, record_type_id, record_id, trigger_occurred_at, policy_id, policy_version, retain_until, status, created_by, updated_by)
            VALUES (@o, uuidv7(), @t, @r, now() - interval '40 days', @p, 1, current_date - 10, 'eligible_kept', @a, @a)
            """, O, ("t", type), ("r", r), ("p", spamPolicy), A);
        return (r, cm, pr);
    }

    private const string ChildCount = """
        SELECT (SELECT count(*) FROM app.comment_revision WHERE comment_id = @c) || '|' || (SELECT count(*) FROM app.comment_mention WHERE comment_id = @c)
               || '|' || (SELECT count(*) FROM app.comment_attachment WHERE comment_id = @c)
        """;

    [Fact] // spec 12, F82: inside the approved purge of an eligible, expired, unheld spam request its comment is deleted and the revision, mention and attachment go with it (cascade); under a legal hold on the request the comment and its children stay (WW002)
    public async Task GivenApprovedPurge_WhenCommentPurged_ThenChildrenGoWithIt_AndLegalHoldKeepsThem()
    {
        var (_, b) = await OrgsAsync();
        var purged = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (r, cm, pr) = await PurgeFixtureAsync(c, b);
            var before = (await Sql.RowsAsync(c, ChildCount, ("c", cm))).Single();
            await Sql.ExecAsync(c, "SELECT set_config('app.purge_record_id', @p, true)", ("p", pr.ToString()));
            // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the comment goes with its request through the SECURITY
            // DEFINER function rules.purge_request_family (one request purged), its revision, mention and attachment by cascade
            var deleted = await Sql.ScalarAsync<int>(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { r }));
            var after = (await Sql.RowsAsync(c, ChildCount, ("c", cm))).Single();
            return (before, deleted, after);
        });
        Assert.Equal("1|1|1", purged.before);
        Assert.Equal(1, purged.deleted);
        Assert.Equal("0|0|0", purged.after);

        var held = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var (r, cm, pr) = await PurgeFixtureAsync(c, b);
            await Sql.ExecAsync(c, """
                INSERT INTO rules.legal_hold (org_id, id, scope_kind, scope_record_id, reason, placed_by, created_by, updated_by)
                VALUES (@o, uuidv7(), 'record', @r, 'Claim pending', @u, @a, @a)
                """, ("o", b.OrgId), ("r", r), ("u", b.AdminId), ("a", System));
            await Sql.ExecAsync(c, "SELECT set_config('app.purge_record_id', @p, true)", ("p", pr.ToString()));
            // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the hold is met inside rules.purge_request_family
            var ex = await Isolated(c, "SELECT rules.purge_request_family(@ids)", ("ids", new[] { r }));
            return (ex, (await Sql.RowsAsync(c, ChildCount, ("c", cm))).Single());
        });
        Assert.Equal("WW002", held.ex.SqlState);
        Assert.Equal("1|1|1", held.Item2);
    }

    // ---------------------------------------------------------------- seeds

    [Fact] // F76, F77, F79, F82: rule set comments.thread is seeded approved with the six values and a citation naming the ranges; comment follows work_request, its revision, mention and attachment follow comment, none regulated
    public async Task GivenSystemSeed_WhenReadingCommentRulesAndRecordTypes_ThenSeeded()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "comments.body_max_chars|number|4000|characters",
            "comments.digest_window_minutes|number|10|minutes",
            "comments.edit_window_minutes|number|15|minutes",
            "comments.mention_rate_per_hour|number|30|mentions",
            "comments.mentions_max|number|10|mentions",
            "comments.role_expansion_cap|number|25|people",
        ], await Sql.RowsAsync(owner, """
            SELECT v.rule_key || '|' || v.value_kind || '|' || v.value_number::numeric(24,0)::text || '|' || coalesce(v.unit, '-')
            FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'comments.thread' AND s.status = 'approved' ORDER BY v.rule_key COLLATE "C"
            """));
        var citation = (await Sql.RowsAsync(owner, "SELECT source_citation FROM rules.rule_set WHERE org_id IS NULL AND name = 'comments.thread'")).Single();
        Assert.InRange(citation.Length, 1, 499);
        Assert.Contains("1 to 60", citation, StringComparison.Ordinal);

        Assert.Equal(
        [
            "comment|app.comment|created|false|true|work_request|subject_id",
            "comment_attachment|app.comment_attachment|created|false|true|comment|comment_id",
            "comment_mention|app.comment_mention|created|false|true|comment|comment_id",
            "comment_revision|app.comment_revision|created|false|true|comment|comment_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('comment', 'comment_attachment', 'comment_mention', 'comment_revision') ORDER BY t.code
            """));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M040: the entities round-trip through the hand-written EF mapping; A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM040Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var cm = Guid.CreateVersion7();
        await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertComment, CommentArgs(b, cm, "request", s.Request)), commit: true);
        var mention = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new CommentMention
            {
                OrgId = b.OrgId, Id = mention, CommentId = cm, Kind = CommentThreadValues.MentionRole, UserId = b.AdminId, SourceRoleId = s.Role,
                CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var rev = await db.Set<CommentRevision>().SingleAsync(x => x.Id == s.Revision);
            Assert.Equal(1, rev.Version);
            Assert.Equal("Checked the hinge", rev.PriorBody);
            var att = await db.Set<CommentAttachment>().SingleAsync(x => x.Id == s.Attachment);
            Assert.Equal(s.File, att.FileId);
            Assert.Equal("Hinge photo", att.Label);
            var row = await db.Set<CommentMention>().SingleAsync(x => x.Id == mention);
            Assert.Equal(s.Role, row.SourceRoleId);
            Assert.Equal(0, row.AddedInEdit);
            Assert.Null(row.NotifiedAt);
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<CommentRevision>().AnyAsync(x => x.Id == s.Revision));
            Assert.False(await db.Set<CommentMention>().AnyAsync(x => x.Id == mention));
            Assert.False(await db.Set<CommentAttachment>().AnyAsync(x => x.Id == s.Attachment));
            return true;
        });
    }
}
