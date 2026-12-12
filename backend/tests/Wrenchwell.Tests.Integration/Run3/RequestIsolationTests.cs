using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R2a, migration M033 (Database Engineer; Functional Spec Requests v1 sections 4.1-4.3 and 5.1; contract
/// section 2, forks F21, F26, F30). The six request tables at the database floor: as ww_app with organization A's context,
/// organization B's rows cannot be read, inserted or updated (PLT-10, Stack Rules section 2), each refusal paired with a
/// negative control proving the same probe reaches B's rows from B's own context. Also: RLS ENABLE + FORCE and the policies,
/// grants without DELETE (and without UPDATE on the status history), the triggers; DELETE refused for ww_app (42501) and
/// by tg_reject_delete for every role (WW002) on the link tables, and since M035 (R3a, F44; disclosed Database Engineer edit)
/// by rules.tg_guard_retention_delete outside a retention purge (WW002, DELETE granted) on the request and its followers; the status history append-only (WW001); the submitted snapshot frozen and
/// the terminal-state rule (tg_request_snapshot_freeze, WW001); the retired-link freeze; cross-organization foreign keys
/// (including the deferred request-contact pair and the new work order keys); platform.resolve_intake_link (F21): a row
/// only for an enabled unexpired link or a retired link inside its grace whose successor is enabled, nothing else, only the
/// two ids, EXECUTE for ww_app only; ww_app cannot read another organization's links directly; file_object accepts
/// pending_scan (F26); the EF mapping; the rule set and record type seeds (F30). Synthetic data only.
/// </summary>
public sealed class RequestIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
    [
        "intake_link", "intake_reviewer", "work_request", "request_contact", "request_attachment", "request_status_history",
    ];

    private const string InsertLink = """
        INSERT INTO app.intake_link (org_id, id, site_id, label, token_hash, status, expires_at, scope_location_id, rotated_from_id, retired_at, grace_until,
                                     created_by, updated_by)
        VALUES (@o, uuidv7(), @site, 'Isolation poster', @h, @st, @exp, @loc, @from, CASE WHEN @st = 'retired' THEN now() END, @grace, @a, @a)
        """;

    private const string InsertSignedIn = """
        INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                      requester_kind, requester_user_id, submitted_at, created_by, updated_by)
        VALUES (@o, uuidv7(), upper(substr(md5(random()::text), 1, 8)), 'new', 'signed_in', @site, @loc, 'Door sticks', 'Door sticks',
                'user', @u, now(), @a, @a)
        """;

    private const string InsertHistory = """
        INSERT INTO app.request_status_history (org_id, id, request_id, to_status, transition, actor_kind, actor_user_id, occurred_at, created_by, updated_by)
        VALUES (@o, uuidv7(), @r, 'new', 'submit_signed_in', 'user', @u, now(), @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
    }

    /// <summary>One committed link (with a designated reviewer) and one anonymous request (contact, attachment, history) of the organization.</summary>
    private sealed record Seeded(Guid LinkId, byte[] LinkHash, Guid ReviewerId, Guid RequestId, Guid ContactId, Guid FileId, Guid AttachmentId, Guid HistoryId);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private static byte[] NewHash() => SHA256.HashData(RandomNumberGenerator.GetBytes(24));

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m033-iso-a"), await OrgAsync("m033-iso-b"));

    private static (string, object?)[] LinkArgs(Org o, byte[] hash, string status = "disabled", DateTime? expires = null, Guid? from = null, DateTime? grace = null) =>
    [
        ("o", o.OrgId), ("site", o.O.Org.SiteId), ("h", hash), ("st", status), ("exp", expires), ("loc", o.S.Room1), ("from", from), ("grace", grace), ("a", System),
    ];

    private Task<Guid> NewLinkAsync(Org o, byte[] hash, string status = "disabled", DateTime? expires = null, Guid? from = null, DateTime? grace = null) =>
        fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, InsertLink + " RETURNING id", LinkArgs(o, hash, status, expires, from, grace)), commit: true);

    private static (string, object?)[] SignedInArgs(Org o) =>
        [("o", o.OrgId), ("site", o.O.Org.SiteId), ("loc", o.S.Room1), ("u", o.O.Org.AdminId), ("a", System)];

    private Task<Guid> NewSignedInAsync(Org o) =>
        fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, InsertSignedIn + " RETURNING id", SignedInArgs(o)), commit: true);

    private Task<Guid> NewFileAsync(Org o) => fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, """
        INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
        VALUES (@o, uuidv7(), 'photo.jpg', 'image/jpeg', 2048, encode(sha256(convert_to(random()::text, 'UTF8')), 'hex'), @o::text || '/' || gen_random_uuid()::text, 'pending_scan', @a, @a)
        RETURNING id
        """, ("o", o.OrgId), ("a", System)), commit: true);

    /// <summary>The organization's committed link and anonymous request with one row in every request table (once per organization).</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var hash = NewHash();
            var link = await NewLinkAsync(o, hash, "enabled");
            var file = await NewFileAsync(o);
            Guid request = Guid.CreateVersion7(), contact = Guid.CreateVersion7();
            var (reviewer, attachment, history) = await fx.AsAppAsync(o.OrgId, async c =>
            {
                var rv = await Sql.ScalarAsync<Guid>(c, """
                    INSERT INTO app.intake_reviewer (org_id, id, link_id, user_id, kind, created_by, updated_by)
                    VALUES (@o, uuidv7(), @l, @u, 'designated', @a, @a) RETURNING id
                    """, ("o", o.OrgId), ("l", link), ("u", o.O.Org.AdminId), ("a", System));
                await Sql.ExecAsync(c, """
                    INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                                  requester_kind, contact_id, intake_link_id, submission_token_hash, submitted_at, created_by, updated_by)
                    VALUES (@o, @r, upper(substr(md5(random()::text), 1, 8)), 'awaiting_confirmation', 'link', @site, @loc, 'Water on the floor',
                            'Water on the floor', 'contact', @c, @l, @tok, now(), @a, @a)
                    """, ("o", o.OrgId), ("r", request), ("site", o.O.Org.SiteId), ("loc", o.S.Room1), ("c", contact), ("l", link), ("tok", NewHash()), ("a", System));
                await Sql.ExecAsync(c, """
                    INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, confirm_token_hash, confirm_token_expires_at, created_by, updated_by)
                    VALUES (@o, @c, @r, 'Pat Caller', 'pat.caller@example.test', @h, now() + interval '48 hours', @a, @a)
                    """, ("o", o.OrgId), ("c", contact), ("r", request), ("h", NewHash()), ("a", System));
                var att = await Sql.ScalarAsync<Guid>(c, """
                    INSERT INTO app.request_attachment (org_id, id, request_id, file_id, sniffed_type, size_bytes, ordinal, added_by_kind, exif_stripped, created_by, updated_by)
                    VALUES (@o, uuidv7(), @r, @f, 'image/jpeg', 2048, 1, 'contact', true, @a, @a) RETURNING id
                    """, ("o", o.OrgId), ("r", request), ("f", file), ("a", System));
                var hist = await Sql.ScalarAsync<Guid>(c, """
                    INSERT INTO app.request_status_history (org_id, id, request_id, to_status, transition, actor_kind, occurred_at, created_by, updated_by)
                    VALUES (@o, uuidv7(), @r, 'awaiting_confirmation', 'submit_public', 'contact', now(), @a, @a) RETURNING id
                    """, ("o", o.OrgId), ("r", request), ("a", System));
                return (rv, att, hist);
            }, commit: true);
            s = new Seeded(link, hash, reviewer, request, contact, file, attachment, history);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The insert of one row of the table for organization <paramref name="o"/> (fresh keys, so B's own context can insert it).</summary>
    private async Task<(string Sql, (string, object?)[] Args)> InsertForAsync(string table, Org o)
    {
        var seeded = await SeedAsync(o);
        return table switch
        {
            "intake_link" => (InsertLink, LinkArgs(o, NewHash())),
            "intake_reviewer" => ("""
                INSERT INTO app.intake_reviewer (org_id, id, link_id, user_id, kind, created_by, updated_by)
                VALUES (@o, uuidv7(), @l, @u, 'fallback', @a, @a)
                """, [("o", o.OrgId), ("l", seeded.LinkId), ("u", o.O.Org.TechId), ("a", System)]),
            "work_request" => (InsertSignedIn, SignedInArgs(o)),
            "request_contact" => ("""
                INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by)
                VALUES (@o, uuidv7(), @r, 'Sam Caller', 'sam@example.test', @a, @a)
                """, [("o", o.OrgId), ("r", await NewSignedInAsync(o)), ("a", System)]),
            "request_attachment" => ("""
                INSERT INTO app.request_attachment (org_id, id, request_id, file_id, sniffed_type, size_bytes, ordinal, added_by_kind, added_by_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @r, @f, 'image/png', 100, 2, 'user', @u, @a, @a)
                """, [("o", o.OrgId), ("r", seeded.RequestId), ("f", await NewFileAsync(o)), ("u", o.O.Org.AdminId), ("a", System)]),
            "request_status_history" => (InsertHistory, [("o", o.OrgId), ("r", seeded.RequestId), ("u", o.O.Org.AdminId), ("a", System)]),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
    }

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "intake_link", "UPDATE app.intake_link SET label = label || '.', row_version = row_version + 1 WHERE org_id = @t AND status <> 'retired'" }, // retired links are frozen (WW001)
        { "intake_reviewer", "UPDATE app.intake_reviewer SET active = NOT active, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_request", "UPDATE app.work_request SET description = 'Edited by staff', row_version = row_version + 1 WHERE org_id = @t AND status = 'new'" }, // Run 4 R1a (disclosed): a terminal (spam) request committed by GivenTerminalRequest in the shared org B made this order-dependent (WW001)
        { "request_contact", "UPDATE app.request_contact SET contact_phone = '555 0100', row_version = row_version + 1 WHERE org_id = @t" },
        { "request_attachment", "UPDATE app.request_attachment SET exif_stripped = NOT exif_stripped, row_version = row_version + 1 WHERE org_id = @t" },
    };

    // ---------------------------------------------------------------- read

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = ANY(@ids)";
        Guid[] ids = [s.LinkId, s.ReviewerId, s.RequestId, s.ContactId, s.AttachmentId, s.HistoryId];

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probe finds B's rows from B's own context (the zeros above are RLS, not a bad probe)
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
    }

    [Fact] // F21: ww_app cannot SELECT another organization's intake links, not even by the token hash it holds, with A's context or none; control: B's context finds the link by its hash
    public async Task GivenOrgBLinkHash_WhenWwAppSelectsIntakeLinkDirectly_ThenNothing_AndOnlyBSeesIt()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string ByHash = "SELECT count(*) FROM app.intake_link WHERE token_hash = @h";
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, ByHash, ("h", s.LinkHash))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, ByHash, ("h", s.LinkHash))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.intake_link l JOIN app.intake_reviewer r ON r.link_id = l.id WHERE l.org_id = @b", ("b", b.OrgId))));
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, ByHash, ("h", s.LinkHash))));

        // the owner's resolve policy is SELECT-only and does not reach ww_app or ww_operator
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(["ww_owner_resolve|r|ww_owner", "ww_tenant_isolation|*|ww_app"], await Sql.RowsAsync(owner, """
            SELECT polname || '|' || polcmd::text || '|' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ',')
            FROM pg_policy WHERE polrelid = 'app.intake_link'::regclass ORDER BY 1
            """));
    }

    // ---------------------------------------------------------------- insert

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPassesThePolicy(string table)
    {
        var (a, b) = await OrgsAsync();
        var (sql, args) = await InsertForAsync(table, b);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // M033: foreign keys stay within the organization: A's request cannot point at B's site, location, link or contact, A's attachment at B's file, A's work order at B's request (23503); control: A's own ids insert
    public async Task GivenContextA_WhenRowReferencesOrgBIds_ThenForeignKeyRefuses()
    {
        var (a, b) = await OrgsAsync();
        var bs = await SeedAsync(b);
        var aSeed = await SeedAsync(a);

        foreach (var (name, value) in new (string, object?)[] { ("site", b.O.Org.SiteId), ("loc", b.S.Room1), ("u", b.O.Org.AdminId) })
        {
            (string, object?)[] args = [.. SignedInArgs(a).Select(p => p.Item1 == name ? (name, value) : p)];
            var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn, args));
            Assert.True(ex.SqlState == PostgresErrorCodes.ForeignKeyViolation, $"{name}: expected 23503, got {ex.SqlState} {ex.MessageText}");
        }

        // a request of A naming B's link (immediate key) and B's contact (deferred key, checked here at once)
        var link = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                          requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'LINKB001', 'awaiting_confirmation', 'link', @site, @loc, 'x', 'x', 'contact', @c, @l, now(), @a, @a)
            """, ("o", a.OrgId), ("site", a.O.Org.SiteId), ("loc", a.S.Room1), ("c", aSeed.ContactId), ("l", bs.LinkId), ("a", System)));
        Assert.Equal("fk_work_request_intake_link_id", link.ConstraintName);
        var contact = await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return await Sql.RaisesAsync(c, """
                INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                              requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
                VALUES (@o, uuidv7(), 'CONTB001', 'awaiting_confirmation', 'link', @site, @loc, 'x', 'x', 'contact', @c, @l, now(), @a, @a)
                """, ("o", a.OrgId), ("site", a.O.Org.SiteId), ("loc", a.S.Room1), ("c", bs.ContactId), ("l", aSeed.LinkId), ("a", System));
        });
        Assert.Equal("fk_work_request_contact_id", contact.ConstraintName);

        var file = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.request_attachment (org_id, id, request_id, file_id, sniffed_type, size_bytes, ordinal, added_by_kind, created_by, updated_by)
            VALUES (@o, uuidv7(), @r, @f, 'image/jpeg', 1, 9, 'contact', @a, @a)
            """, ("o", a.OrgId), ("r", aSeed.RequestId), ("f", bs.FileId), ("a", System)));
        Assert.Equal("fk_request_attachment_file_id", file.ConstraintName);
        var reviewer = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c,
            "INSERT INTO app.intake_reviewer (org_id, id, link_id, user_id, kind, created_by, updated_by) VALUES (@o, uuidv7(), @l, @u, 'fallback', @a, @a)",
            ("o", a.OrgId), ("l", aSeed.LinkId), ("u", b.O.Org.TechId), ("a", System)));
        Assert.Equal("fk_intake_reviewer_user_id", reviewer.ConstraintName);

        // M033 additive keys on the work order: request_id and requester_contact_id now refuse B's ids
        var type = await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'work_orders' AND l.name_normalized = lower(@n) AND v.code = 'corrective'
            """, ("n", WorkOrderLists.Type)));
        var prio = await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'work_orders' AND l.name_normalized = lower(@n) AND v.code = 'routine'
            """, ("n", WorkOrderLists.Priority)));
        const string Order = """
            INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, source, request_id,
                                        requester_contact_id, created_by, updated_by)
            VALUES (@o, uuidv7(), 'RQ-' || substr(md5(random()::text), 1, 10), 'From a request', @site, @loc, @type, 'breakdown', @prio,
                    substr(md5(random()::text), 1, 12), 'request', @r, @c, @a, @a)
            """;
        (string, object?)[] OrderArgs(Guid r, Guid? c) => [("o", a.OrgId), ("site", a.O.Org.SiteId), ("loc", a.S.Room1), ("type", type), ("prio", prio), ("r", r), ("c", c), ("a", System)];
        Assert.Equal("fk_work_order_request_id", (await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, Order, OrderArgs(bs.RequestId, null)))).ConstraintName);
        Assert.Equal("fk_work_order_requester_contact_id", (await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, Order, OrderArgs(aSeed.RequestId, bs.ContactId)))).ConstraintName);

        // controls (rolled back): A's own ids insert
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertSignedIn, SignedInArgs(a))));
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, Order, OrderArgs(aSeed.RequestId, aSeed.ContactId))));
    }

    [Fact] // M033: the deferred request-contact key is checked at commit: a request naming a contact that is not its own (another request's) cannot commit; control: the pair inserted in either order commits
    public async Task GivenRequestAndContact_WhenCommitted_ThenTheContactMustBeTheRequestsOwn()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Req = """
            INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                          requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
            VALUES (@o, @r, upper(substr(md5(random()::text), 1, 8)), 'awaiting_confirmation', 'qr', @site, @loc, 'Light out', 'Light out', 'contact', @c, @l, now(), @a, @a)
            """;
        const string Contact = """
            INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by)
            VALUES (@o, @c, @r, 'Lee Caller', 'lee@example.test', @a, @a)
            """;

        // another request's contact: refused when the key is checked
        var stolen = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, Req, ("o", b.OrgId), ("r", Guid.CreateVersion7()), ("site", b.O.Org.SiteId), ("loc", b.S.Room1), ("c", s.ContactId), ("l", s.LinkId), ("a", System));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_work_request_contact_id", stolen.ConstraintName);

        // a request naming a contact that never arrives cannot commit either
        var missing = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, Req, ("o", b.OrgId), ("r", Guid.CreateVersion7()), ("site", b.O.Org.SiteId), ("loc", b.S.Room1), ("c", Guid.CreateVersion7()), ("l", s.LinkId), ("a", System));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_work_request_contact_id", missing.ConstraintName);

        // control: the request naming its contact first, then the contact naming the request, commits in one transaction
        Guid r = Guid.CreateVersion7(), cid = Guid.CreateVersion7();
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async cn =>
        {
            await Sql.ExecAsync(cn, Req, ("o", b.OrgId), ("r", r), ("site", b.O.Org.SiteId), ("loc", b.S.Room1), ("c", cid), ("l", s.LinkId), ("a", System));
            await Sql.ExecAsync(cn, Contact, ("o", b.OrgId), ("c", cid), ("r", r), ("a", System));
            return 1;
        }, commit: true));
        Assert.Equal(1L, await fx.CountAsync(b.OrgId, "SELECT count(*) FROM app.work_request r JOIN app.request_contact c ON c.id = r.contact_id AND c.request_id = r.id WHERE r.id = @r", ("r", r)));
    }

    // ---------------------------------------------------------------- update

    [Theory] // PLT-10 AC1: A's UPDATE aimed at B's rows changes nothing; control: the same UPDATE from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        // FX13b-8 (Run 13b R4, test hygiene): the work_request statement updates status 'new' rows, and SeedAsync seeds only
        // awaiting_confirmation; B's context commits its own signed-in ('new') request first so the positive control never depends on
        // another test having created one (order independence)
        if (table == "work_request") await NewSignedInAsync(b);
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit: true));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId))) > 0, $"negative control: B's context must reach its {table} rows");
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M033: every table ENABLE + FORCE RLS with ww_tenant_isolation (intake_link also ww_owner_resolve); ww_app SELECT/INSERT/UPDATE (history SELECT/INSERT), never DELETE or TRUNCATE; the triggers; PK (org_id, id); UUIDv7 ids
    public async Task GivenM033_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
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
        const string Base = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        // M035 (R3a, F44): the request and its followers are purged only by the retention engine (the app.file_object pattern)
        const string Purge = "tg_bump_row_version,tg_guard_retention_delete,tg_immutable_keys,tg_reject_truncate";
        Assert.Equal(
        [
            $"intake_link|True|True|ww_owner_resolve:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_intake_link_retired_freeze,tg_reject_delete,tg_reject_truncate",
            $"intake_reviewer|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            $"request_attachment|True|True|ww_owner_purge:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|{Purge}", // Run 7 CO-R7-15 I-1 (disclosed): DELETE revoked, owner purge policy (M077)
            $"request_contact|True|True|ww_owner_purge:ww_owner;ww_owner_resolve:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|{Purge}",
            $"request_status_history|True|True|ww_owner_purge:ww_owner;ww_tenant_isolation:ww_app|True|True|False|False|False|{Purge},tg_reject_update",
            // Run 12 R6 (disclosed amendment, B29a, M130, F530): tg_request_incident_freeze keeps a request converted to an incident frozen (the M077
            // tg_request_snapshot_freeze is not replaced: Run7RoundR2bTests CO_R7_15_AC12 allows one replacement after M033)
            // Run 13 R2 (disclosed amendment, F1272, M216): tg_request_record_freeze keeps a request converted to a pack record frozen, the same rule as
            // the incident freeze (the M077 tg_request_snapshot_freeze is not replaced)
            $"work_request|True|True|ww_owner_purge:ww_owner;ww_owner_resolve:ww_owner;ww_tenant_isolation:ww_app|True|True|True|False|False|{Purge},tg_request_incident_freeze,tg_request_purge_terminal,tg_request_record_freeze,tg_request_snapshot_freeze",
        ], rows);

        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Order(StringComparer.Ordinal).Select(t => $"app.{t}:PRIMARY KEY (org_id, id)"), pks.Order(StringComparer.Ordinal));
        var (a, _) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn.Replace("uuidv7()", "gen_random_uuid()", StringComparison.Ordinal), SignedInArgs(a)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    // ---------------------------------------------------------------- no delete

    [Theory] // M033: ww_app cannot DELETE even its own rows (42501 on the link tables; since M035 WW002 from the retention guard on the request and its followers, outside a purge); a role that bypasses RLS is stopped by the delete trigger (WW002); control: the rows are there
    [MemberData(nameof(Tables))]
    public async Task GivenOwnRows_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, count, ("o", b.OrgId))) > 0);

        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId)));
        // CO-R7-15 AC7 (disclosed edit): DELETE revoked from ww_app (I-1); the request and its followers were "WW002" (retention guard)
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId));
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId)));
    }

    // ---------------------------------------------------------------- status history append-only

    [Fact] // spec 4.3: the status history is append-only: ww_app has no UPDATE even on its own rows (42501), and tg_reject_update stops every role (WW001); control: an insert succeeds
    public async Task GivenOwnStatusHistory_WhenUpdated_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Update = "UPDATE app.request_status_history SET reason = 'rewritten', row_version = row_version + 1 WHERE id = @id";

        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Update, ("id", s.HistoryId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, Update, ("id", s.HistoryId))).SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.request_status_history WHERE id = @id AND reason IS NULL", ("id", s.HistoryId)));

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertHistory, ("o", b.OrgId), ("r", s.RequestId), ("u", b.O.Org.AdminId), ("a", System))));
    }

    // ---------------------------------------------------------------- snapshot freeze and terminal states

    [Fact] // spec 4.2 item 3: submitted_description and the other snapshot columns never change (WW001) for ww_app and the superuser; control: the working description changes
    public async Task GivenSubmittedRequest_WhenSnapshotColumnsChange_ThenFreezeRefuses_AndDescriptionStillEditable()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var other = await NewLinkAsync(b, NewHash());
        foreach (var set in new[]
        {
            "submitted_description = 'Rewritten history'", "submitted_at = submitted_at - interval '1 day'", "reference_code = 'ZZZZZZZZ'",
            "source = 'qr'", "contact_id = NULL", $"intake_link_id = '{other}'",
        })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.work_request SET {set}, row_version = row_version + 1 WHERE id = @r", ("r", s.RequestId)));
            Assert.True(ex.SqlState == "WW001", $"{set}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.work_request SET submitted_description = 'Owner edit', row_version = row_version + 1 WHERE id = @r", ("r", s.RequestId))).SqlState);
        }

        // control (rolled back): staff edit the working description; the snapshot keeps the submitted text
        Assert.Equal("Fixed wording|Water on the floor", await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.work_request SET description = 'Fixed wording', row_version = row_version + 1 WHERE id = @r", ("r", s.RequestId));
            return (await Sql.RowsAsync(c, "SELECT description, submitted_description FROM app.work_request WHERE id = @r", ("r", s.RequestId))).Single();
        }));
    }

    [Fact] // spec 4.2 item 3 / 4.4: a terminal request changes only by unmerge, restore or reopen, or in its duplicate link columns (WW001); controls: those changes pass
    public async Task GivenTerminalRequest_WhenChanged_ThenOnlyAllowedTransitionsPass()
    {
        var (_, b) = await OrgsAsync();
        var target = await NewSignedInAsync(b);
        var r = await NewSignedInAsync(b);
        const string ToSpam = "UPDATE app.work_request SET status = 'spam', row_version = row_version + 1 WHERE id = @r";
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, ToSpam, ("r", r)), commit: true));

        foreach (var set in new[] { "description = 'late edit'", "status = 'in_review'", "status = 'withdrawn'", "safety_flag = true" })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.work_request SET {set}, row_version = row_version + 1 WHERE id = @r", ("r", r)));
            Assert.True(ex.SqlState == "WW001", $"spam, {set}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, "UPDATE app.work_request SET status = 'new', row_version = row_version + 1 WHERE id = @r", ("r", r)))); // restore T18 (rolled back)

        // a duplicate keeps its link columns editable (another target) and un-merges to new
        var dup = await NewSignedInAsync(b);
        var target2 = await NewSignedInAsync(b);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_request SET status = 'duplicate', duplicate_of_request_id = @t, row_version = row_version + 1 WHERE id = @r", ("r", dup), ("t", target)), commit: true));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_request SET duplicate_of_request_id = @t, row_version = row_version + 1 WHERE id = @r", ("r", dup), ("t", target2))));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_request SET status = 'new', duplicate_of_request_id = NULL, row_version = row_version + 1 WHERE id = @r", ("r", dup))));
        Assert.Equal("WW001", (await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.work_request SET description = 'x', row_version = row_version + 1 WHERE id = @r", ("r", dup)))).SqlState);
    }

    [Fact] // spec 4.2 item 2 and M033 CHECKs: a duplicate needs exactly one target, converted needs the order, declined needs the reason, held needs its reason, a link source needs its link; reference code shape (23514)
    public async Task GivenInvalidRequestRows_WhenWritten_ThenCheckRefuses()
    {
        var (_, b) = await OrgsAsync();
        var r = await NewSignedInAsync(b);
        var cases = new (string Set, string Constraint)[]
        {
            ("status = 'duplicate'", "ck_work_request_duplicate"),
            ("status = 'converted'", "ck_work_request_converted"),
            ("status = 'declined'", "ck_work_request_declined"),
            ("status = 'held'", "ck_work_request_held"),
            ("status = 'closed'", "work_request_status_check"),
            ("suggested_urgency = 'critical'", "work_request_suggested_urgency_check"),
            ("description = ''", "work_request_description_check"),
            ("safety_ack_at = now()", "ck_work_request_safety_ack"),
        };
        foreach (var (set, constraint) in cases)
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.work_request SET {set}, row_version = row_version + 1 WHERE id = @r", ("r", r)));
            Assert.True(ex.SqlState == PostgresErrorCodes.CheckViolation && ex.ConstraintName == constraint, $"{set}: got {ex.SqlState} {ex.ConstraintName}");
        }

        var badCode = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn.Replace("upper(substr(md5(random()::text), 1, 8))", "'k7qf-92x'", StringComparison.Ordinal), SignedInArgs(b)));
        Assert.Equal("work_request_reference_code_check", badCode.ConstraintName);
        var linkWithoutLink = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn.Replace("'signed_in'", "'link'", StringComparison.Ordinal), SignedInArgs(b)));
        Assert.Equal("ck_work_request_anonymous_source", linkWithoutLink.ConstraintName);
        var upperEmail = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by) VALUES (@o, uuidv7(), @r, 'X', 'Pat@Example.test', @a, @a)",
            ("o", b.OrgId), ("r", r), ("a", System)));
        Assert.Equal("ck_request_contact_email", upperEmail.ConstraintName);

        // the submission token hash is unique per organization (anonymous idempotency, F22)
        var s = await SeedAsync(b);
        var dupToken = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.work_request SET submission_token_hash = (SELECT submission_token_hash FROM app.work_request WHERE id = @s), row_version = row_version + 1 WHERE id = @r",
            ("s", s.RequestId), ("r", r)));
        Assert.Equal("ux_work_request_submission_token_hash", dupToken.ConstraintName);

        // control (rolled back): a held request with its reason
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_request SET status = 'held', held_reason = 'unknown_contact', row_version = row_version + 1 WHERE id = @r", ("r", r))));
    }

    // ---------------------------------------------------------------- intake link

    [Fact] // L4: a retired link is terminal: no status or setting change (WW001), only its grace; the token hash and site are immutable (WW003); the hash is unique across organizations
    public async Task GivenRetiredLink_WhenChanged_ThenOnlyGraceMayChange()
    {
        var (a, b) = await OrgsAsync();
        var hash = NewHash();
        var retired = await NewLinkAsync(b, hash, "retired");
        foreach (var set in new[] { "status = 'enabled', retired_at = NULL", "label = 'Reused'", "emergency_notice = 'Call 555'" })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.intake_link SET {set}, row_version = row_version + 1 WHERE id = @l", ("l", retired)));
            Assert.True(ex.SqlState == "WW001", $"{set}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.intake_link SET grace_until = now() + interval '3 days', grace_reason = 'Posters being replaced', row_version = row_version + 1 WHERE id = @l", ("l", retired))));

        var live = await NewLinkAsync(b, NewHash());
        foreach (var set in new[] { "token_hash = @h", $"site_id = '{b.O.Org.SiteId}'::uuid, token_hash = @h" })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.intake_link SET {set}, row_version = row_version + 1 WHERE id = @l", ("l", live), ("h", NewHash())));
            Assert.Equal("WW003", ex.SqlState);
        }

        var clash = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertLink, LinkArgs(a, hash)));
        Assert.Equal("uq_intake_link_token_hash", clash.ConstraintName);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.intake_link SET status = 'enabled', emergency_notice = 'Call 555', row_version = row_version + 1 WHERE id = @l", ("l", live)))); // control (rolled back)
    }

    // ---------------------------------------------------------------- platform.resolve_intake_link (F21)

    private Task<List<string>> ResolveAsync(Guid? context, byte[]? hash) =>
        fx.AsAppAsync(context, c => Sql.RowsAsync(c, "SELECT org_id::text || '|' || link_id::text FROM platform.resolve_intake_link(@h)", ("h", (object?)hash)));

    [Fact] // F21: the resolver answers (org_id, link_id) for an enabled unexpired link and for a retired link inside its grace whose successor is enabled; nothing for disabled, expired, past-expiry, retired without grace or past grace, a grace link whose successor is not enabled, unknown, null
    public async Task GivenLinksInEveryState_WhenResolved_ThenOnlyEnabledOrGraceLinksAnswer()
    {
        var (a, b) = await OrgsAsync();
        var now = DateTime.UtcNow;
        var enabled = NewHash();
        var enabledId = await NewLinkAsync(b, enabled, "enabled", now.AddDays(10));
        var graceOk = NewHash();
        var graceOkId = await NewLinkAsync(b, graceOk, "retired", grace: now.AddDays(2));
        await NewLinkAsync(b, NewHash(), "enabled", from: graceOkId);

        var refused = new Dictionary<string, byte[]>();
        async Task Refused(string name, string status, DateTime? expires = null, Guid? from = null, DateTime? grace = null)
        {
            var h = NewHash();
            await NewLinkAsync(b, h, status, expires, from, grace);
            refused[name] = h;
        }

        await Refused("disabled", "disabled");
        await Refused("expired", "expired");
        await Refused("enabled past expiry", "enabled", now.AddMinutes(-1));
        await Refused("retired without grace", "retired");
        var pastGrace = NewHash();
        var pastGraceId = await NewLinkAsync(b, pastGrace, "retired", grace: now.AddMinutes(-1));
        await NewLinkAsync(b, NewHash(), "enabled", from: pastGraceId);
        refused["retired past grace"] = pastGrace;
        var graceDisabledSuccessor = NewHash();
        var gdsId = await NewLinkAsync(b, graceDisabledSuccessor, "retired", grace: now.AddDays(2));
        await NewLinkAsync(b, NewHash(), "disabled", from: gdsId);
        refused["grace with disabled successor"] = graceDisabledSuccessor;
        await Refused("grace with no successor", "retired", grace: now.AddDays(2));
        refused["unknown"] = NewHash();

        // the resolver works without a tenant context (the anonymous caller) and with another organization's context alike
        foreach (Guid? context in new Guid?[] { null, a.OrgId })
        {
            Assert.Equal([$"{b.OrgId}|{enabledId}"], await ResolveAsync(context, enabled));
            Assert.Equal([$"{b.OrgId}|{graceOkId}"], await ResolveAsync(context, graceOk));
            foreach (var (name, h) in refused) Assert.True((await ResolveAsync(context, h)).Count == 0, $"{name}: the resolver must return nothing");
        }

        Assert.Empty(await ResolveAsync(null, null));

        // it discloses the two ids and nothing else
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("org_id:uuid,link_id:uuid", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.name || ':' || format_type(a.type, NULL), ',' ORDER BY a.ord)
            FROM pg_proc p, unnest(p.proargnames, p.proallargtypes::oid[], p.proargmodes) WITH ORDINALITY AS a(name, type, mode, ord)
            WHERE p.oid = 'platform.resolve_intake_link(bytea)'::regprocedure AND a.mode = 't'
            """));
    }

    [Fact] // F21: SECURITY DEFINER owned by ww_owner with search_path pinned; EXECUTE for ww_app only (not PUBLIC, not ww_operator); control: ww_operator's call is refused (42501) while ww_app's is answered
    public async Task GivenResolver_WhenReadingItsDefinitionAndPrivileges_ThenOnlyWwAppMayCallIt()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        // Run 7 CO-R7-15 I-2 (disclosed amendment): definer search_path ends with pg_temp (M077)
        Assert.Equal("True|ww_owner|search_path=pg_catalog, app, pg_temp|True|False|False", (await Sql.RowsAsync(owner, """
            SELECT p.prosecdef, pg_get_userbyid(p.proowner), array_to_string(p.proconfig, ';'),
                   has_function_privilege('ww_app', p.oid, 'EXECUTE'), has_function_privilege('ww_operator', p.oid, 'EXECUTE'),
                   p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) x WHERE x.grantee = 0)
            FROM pg_proc p WHERE p.oid = 'platform.resolve_intake_link(bytea)'::regprocedure
            """)).Single());

        await using var op = await fx.OpenAsync(DbRole.Operator);
        var ex = await Sql.RaisesAsync(op, "SELECT * FROM platform.resolve_intake_link(@h)", ("h", NewHash()));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        Assert.Empty(await ResolveAsync(null, NewHash())); // ww_app may call it (no row for an unknown hash)
    }

    // ---------------------------------------------------------------- confirmation and status resolvers (F32)

    /// <summary>A committed anonymous request of the organization with the given confirmation and status token hashes and expiries.</summary>
    private async Task<(Guid Request, string Code)> NewAnonymousAsync(Org o, byte[]? confirm, DateTime? confirmExpires, byte[]? status, DateTime? statusExpires)
    {
        var s = await SeedAsync(o);
        Guid r = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)); // 8 characters [0-9A-F]
        await fx.AsAppAsync(o.OrgId, async cn =>
        {
            await Sql.ExecAsync(cn, """
                INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                              requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
                VALUES (@o, @r, @code, 'awaiting_confirmation', 'link', @site, @loc, 'Broken latch', 'Broken latch', 'contact', @c, @l, now(), @a, @a)
                """, ("o", o.OrgId), ("r", r), ("code", code), ("site", o.O.Org.SiteId), ("loc", o.S.Room1), ("c", c), ("l", s.LinkId), ("a", System));
            return await Sql.ExecAsync(cn, """
                INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, confirm_token_hash, confirm_token_expires_at,
                                                 status_token_hash, status_token_expires_at, created_by, updated_by)
                VALUES (@o, @c, @r, 'Kim Caller', 'kim@example.test', @ch, @ce, @sh, @se, @a, @a)
                """, ("o", o.OrgId), ("c", c), ("r", r), ("ch", confirm), ("ce", confirmExpires), ("sh", status), ("se", statusExpires), ("a", System));
        }, commit: true);
        return (r, code);
    }

    [Fact] // F32: the confirmation resolver answers (org_id, request_id) for an unexpired confirmation token hash, also after use; nothing for an expired, unknown or null hash; same answer under no context or another org's context
    public async Task GivenConfirmTokens_WhenResolved_ThenOnlyUnexpiredTokensAnswer()
    {
        var (a, b) = await OrgsAsync();
        var now = DateTime.UtcNow;
        var live = NewHash();
        var (liveReq, _) = await NewAnonymousAsync(b, live, now.AddHours(48), null, null);
        var used = NewHash();
        var (usedReq, _) = await NewAnonymousAsync(b, used, now.AddHours(1), null, null);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.request_contact SET email_verified_at = now(), row_version = row_version + 1 WHERE request_id = @r", ("r", usedReq)), commit: true));
        var expired = NewHash();
        await NewAnonymousAsync(b, expired, now.AddMinutes(-1), null, null);

        Task<List<string>> Resolve(Guid? ctx, byte[]? h) =>
            fx.AsAppAsync(ctx, c => Sql.RowsAsync(c, "SELECT org_id::text || '|' || request_id::text FROM platform.resolve_request_confirm_token(@h)", ("h", (object?)h)));
        foreach (Guid? ctx in new Guid?[] { null, a.OrgId })
        {
            Assert.Equal([$"{b.OrgId}|{liveReq}"], await Resolve(ctx, live));
            Assert.Equal([$"{b.OrgId}|{usedReq}"], await Resolve(ctx, used));
            Assert.Empty(await Resolve(ctx, expired));
            Assert.Empty(await Resolve(ctx, NewHash()));
        }

        Assert.Empty(await Resolve(null, null));

        // the token hash cannot be read directly by ww_app outside B's context; control: B's context finds it
        const string ByHash = "SELECT count(*) FROM app.request_contact WHERE confirm_token_hash = @h";
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, ByHash, ("h", live))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, ByHash, ("h", live))));
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, ByHash, ("h", live))));
    }

    [Fact] // F32: the status resolver answers only when the reference code AND the status token belong to the same request (hyphen and case ignored, token unexpired); wrong code, wrong token, another request's token, expired token, null -> no row
    public async Task GivenStatusLookups_WhenResolved_ThenOnlyMatchingCodeAndTokenAnswer()
    {
        var (a, b) = await OrgsAsync();
        var now = DateTime.UtcNow;
        var token = NewHash();
        var (req, code) = await NewAnonymousAsync(b, null, null, token, null);
        var otherToken = NewHash();
        var (_, otherCode) = await NewAnonymousAsync(b, null, null, otherToken, now.AddDays(90));
        var oldToken = NewHash();
        var (_, oldCode) = await NewAnonymousAsync(b, null, null, oldToken, now.AddMinutes(-1));
        var aToken = NewHash();
        var (aReq, aCode) = await NewAnonymousAsync(a, null, null, aToken, null);

        Task<List<string>> Resolve(Guid? ctx, string? c, byte[]? h) =>
            fx.AsAppAsync(ctx, cn => Sql.RowsAsync(cn, "SELECT org_id::text || '|' || request_id::text FROM platform.resolve_request_status(@c, @h)", ("c", (object?)c), ("h", (object?)h)));
        var display = code[..4] + "-" + code[4..];
        foreach (Guid? ctx in new Guid?[] { null, a.OrgId })
        {
            Assert.Equal([$"{b.OrgId}|{req}"], await Resolve(ctx, code, token));
            Assert.Equal([$"{b.OrgId}|{req}"], await Resolve(ctx, display.ToLowerInvariant(), token));
            Assert.Empty(await Resolve(ctx, otherCode, token));          // right token, another request's code
            Assert.Empty(await Resolve(ctx, code, otherToken));          // right code, another request's token
            Assert.Empty(await Resolve(ctx, code, NewHash()));           // wrong token
            Assert.Empty(await Resolve(ctx, "ZZZZZZZZ", token));         // wrong code
            Assert.Empty(await Resolve(ctx, oldCode, oldToken));         // expired token
            Assert.Empty(await Resolve(ctx, code, aToken));              // the other tenant's token with B's code
            Assert.Empty(await Resolve(ctx, aCode, token));              // the other tenant's code with B's token
        }

        Assert.Equal([$"{a.OrgId}|{aReq}"], await Resolve(null, aCode, aToken)); // control: A's own pair resolves to A
        Assert.Empty(await Resolve(null, null, token));
        Assert.Empty(await Resolve(null, code, null));
    }

    [Fact] // F32: both resolvers are SECURITY DEFINER owned by ww_owner, search_path pinned, EXECUTE for ww_app only; they disclose only org_id and request_id; ww_operator's call is refused (42501)
    public async Task GivenRequestResolvers_WhenReadingDefinitionAndPrivileges_ThenOnlyWwAppMayCallThem()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        foreach (var fn in new[] { "platform.resolve_request_confirm_token(bytea)", "platform.resolve_request_status(text,bytea)" })
        {
            // Run 7 CO-R7-15 I-2 (disclosed amendment): definer search_path ends with pg_temp (M077)
        Assert.Equal("True|ww_owner|search_path=pg_catalog, app, pg_temp|True|False|False", (await Sql.RowsAsync(owner, """
                SELECT p.prosecdef, pg_get_userbyid(p.proowner), array_to_string(p.proconfig, ';'),
                       has_function_privilege('ww_app', p.oid, 'EXECUTE'), has_function_privilege('ww_operator', p.oid, 'EXECUTE'),
                       p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) x WHERE x.grantee = 0)
                FROM pg_proc p WHERE p.oid = @f::regprocedure
                """, ("f", fn))).Single());
            Assert.Equal("org_id:uuid,request_id:uuid", await Sql.ScalarAsync<string>(owner, """
                SELECT string_agg(a.name || ':' || format_type(a.type, NULL), ',' ORDER BY a.ord)
                FROM pg_proc p, unnest(p.proargnames, p.proallargtypes::oid[], p.proargmodes) WITH ORDINALITY AS a(name, type, mode, ord)
                WHERE p.oid = @f::regprocedure AND a.mode = 't'
                """, ("f", fn)));
        }

        await using var op = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(op, "SELECT * FROM platform.resolve_request_confirm_token(@h)", ("h", NewHash()))).SqlState);
        await using var op2 = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(op2, "SELECT * FROM platform.resolve_request_status('ABCD1234', @h)", ("h", NewHash()))).SqlState);
    }

    // ---------------------------------------------------------------- file_object scan status (F26)

    [Fact] // F26: file_object.scan_status accepts pending_scan next to the earlier values; an unknown value is still refused (23514)
    public async Task GivenFileObject_WhenScanStatusIsPendingScan_ThenAccepted_AndUnknownRefused()
    {
        var (_, b) = await OrgsAsync();
        var file = await NewFileAsync(b);
        Assert.Equal("pending_scan", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT scan_status FROM app.file_object WHERE id = @f", ("f", file))));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, "UPDATE app.file_object SET scan_status = 'clean', row_version = row_version + 1 WHERE id = @f", ("f", file))));
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.file_object SET scan_status = 'held', row_version = row_version + 1 WHERE id = @f", ("f", file)));
        Assert.Equal("file_object_scan_status_check", ex.ConstraintName);
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M033: the six entities round-trip through the hand-written EF mapping (request and contact added in one SaveChanges, the deferred key checked at commit); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingRequests_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var file = await NewFileAsync(b);
        Guid linkId = Guid.CreateVersion7(), requestId = Guid.CreateVersion7(), contactId = Guid.CreateVersion7();
        var hash = NewHash();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<IntakeLink>().Add(new IntakeLink
            {
                OrgId = b.OrgId, Id = linkId, SiteId = b.O.Org.SiteId, Label = "Lobby poster", TokenHash = hash, ScopeLocationId = b.S.Room1,
                EmergencyNotice = "Not for emergencies. Call 555 0199.", RatePerIpHour = 3,
            });
            db.Set<IntakeReviewer>().Add(new IntakeReviewer { OrgId = b.OrgId, Id = Guid.CreateVersion7(), LinkId = linkId, UserId = b.O.Org.AdminId, Kind = "designated" });
            db.Set<IntakeReviewer>().Add(new IntakeReviewer { OrgId = b.OrgId, Id = Guid.CreateVersion7(), LinkId = linkId, UserId = b.O.Org.TechId, Kind = "fallback" });
            db.Set<WorkRequest>().Add(new WorkRequest
            {
                OrgId = b.OrgId, Id = requestId, ReferenceCode = "K7QF92XT", Status = "awaiting_confirmation", Source = "link", SiteId = b.O.Org.SiteId,
                LocationId = b.S.Room1, Description = "Leak under sink", SubmittedDescription = "Leak under sink", SuggestedUrgency = "urgent", RequesterKind = "contact",
                ContactId = contactId, IntakeLinkId = linkId, SubmissionTokenHash = NewHash(), SubmittedAt = DateTimeOffset.UtcNow, DeviceId = "phone-1",
            });
            db.Set<RequestContact>().Add(new RequestContact
            {
                OrgId = b.OrgId, Id = contactId, RequestId = requestId, ContactName = "Pat Caller", ContactEmail = "pat@example.test", ConfirmTokenHash = NewHash(),
                ConfirmTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(48), NoticeCountOn = new DateOnly(2026, 11, 2),
            });
            db.Set<RequestAttachment>().Add(new RequestAttachment
            {
                OrgId = b.OrgId, Id = Guid.CreateVersion7(), RequestId = requestId, FileId = file, SniffedType = "image/jpeg", SizeBytes = 2048, Ordinal = 1, AddedByKind = "contact", ExifStripped = true,
            });
            db.Set<RequestStatusHistory>().Add(new RequestStatusHistory
            {
                OrgId = b.OrgId, Id = Guid.CreateVersion7(), RequestId = requestId, ToStatus = "awaiting_confirmation", Transition = "submit_public", ActorKind = "contact", OccurredAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return true;
        });

        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var r = await db.Set<WorkRequest>().SingleAsync(x => x.Id == requestId);
            r.Status = "new";
            await db.SaveChangesAsync();
            return true;
        });

        var (request, contact, link, reviewers, attachments, history) = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<WorkRequest>().AsNoTracking().SingleAsync(x => x.Id == requestId),
                await db.Set<RequestContact>().AsNoTracking().SingleAsync(x => x.RequestId == requestId),
                await db.Set<IntakeLink>().AsNoTracking().SingleAsync(x => x.Id == linkId),
                await db.Set<IntakeReviewer>().AsNoTracking().CountAsync(x => x.LinkId == linkId && x.Active),
                await db.Set<RequestAttachment>().AsNoTracking().CountAsync(x => x.RequestId == requestId),
                await db.Set<RequestStatusHistory>().AsNoTracking().CountAsync(x => x.RequestId == requestId));
        });
        Assert.Equal("new", request.Status);
        Assert.Equal(2, request.RowVersion);
        Assert.Equal("normal", new WorkRequest().SuggestedUrgency);
        Assert.Equal("urgent", request.SuggestedUrgency);
        Assert.Equal(contactId, request.ContactId);
        Assert.Equal("{}", request.CustomValues.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.Equal("phone-1", request.DeviceId);
        Assert.Equal(32, request.SubmissionTokenHash!.Length);
        Assert.Equal("pat@example.test", contact.ContactEmail);
        Assert.Equal(new DateOnly(2026, 11, 2), contact.NoticeCountOn);
        Assert.Equal(hash, link.TokenHash);
        Assert.Equal("disabled", link.Status);
        Assert.True(link.HoldUnknownContacts);
        Assert.Equal(3, link.RatePerIpHour);
        Assert.Null(link.RatePerLinkHour);
        Assert.Equal(2, reviewers);
        Assert.Equal(1, attachments);
        Assert.Equal(1, history);

        var fromA = await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<WorkRequest>().AsNoTracking().CountAsync(x => x.Id == requestId) + await db.Set<RequestContact>().AsNoTracking().CountAsync(x => x.RequestId == requestId)
                + await db.Set<IntakeLink>().AsNoTracking().CountAsync(x => x.Id == linkId) + await db.Set<IntakeReviewer>().AsNoTracking().CountAsync(x => x.LinkId == linkId)
                + await db.Set<RequestAttachment>().AsNoTracking().CountAsync(x => x.RequestId == requestId) + await db.Set<RequestStatusHistory>().AsNoTracking().CountAsync(x => x.RequestId == requestId);
        });
        Assert.Equal(0, fromA);
    }

    // ---------------------------------------------------------------- seeds (spec 6, F30)

    [Fact] // spec section 6: rule set requests.intake seeded with its 19 defaults and the to-confirm citation; F30: work_request registered, its three children follow it on request_id (M035, R3a: and the requester email outbox; disclosed Database Engineer edit)
    public async Task GivenSystemSeed_WhenRead_ThenIntakeRulesAndRequestRecordTypesExist()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var values = await Sql.RowsAsync(owner, """
            SELECT v.rule_key || ':' || v.value_number::int || ':' || v.unit FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'requests.intake' ORDER BY 1
            """);
        Assert.Equal(23, values.Count); // Run 7 CO-R7-14 CSE-20 (disclosed edit): + intake.max_unsubmitted_photos_per_link, intake.max_unsubmitted_mb_per_link; R7b (disclosed edit): + intake.rotation_grace_days_max (F137); Gate 4 (disclosed edit): + intake.limiter_max_keys (F144)
        Assert.Contains("intake.limiter_max_keys:20000:entries", values);
        Assert.Contains("intake.rotation_grace_days_max:30:days", values);
        Assert.Contains("intake.per_ip_per_hour:10:requests", values);
        Assert.Contains("intake.form_token_minutes:30:minutes", values);
        Assert.Contains("intake.min_fill_seconds:4:seconds", values);
        Assert.Contains("intake.confirm_link_hours:48:hours", values);
        Assert.Contains("requests.spam_retention_days:30:days", values);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM rules.rule_set WHERE org_id IS NULL AND name = 'requests.intake' AND source_citation LIKE 'orchestrator default 2026-11-02, to confirm%'"));

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(
        [
            "contact_mail_outbox|app.contact_mail_outbox|created|true|false|work_request|request_id",
            "request_attachment|app.request_attachment|created|true|false|work_request|request_id",
            "request_contact|app.request_contact|created|true|false|work_request|request_id",
            "request_status_history|app.request_status_history|created|true|false|work_request|request_id",
            "work_request|app.work_request|created|true|false||",
        ], await Sql.RowsAsync(super, """
            SELECT r.code || '|' || r.table_name || '|' || r.trigger_event || '|' || r.purge_supported || '|' || r.regulated || '|' || coalesce(p.code, '') || '|' || coalesce(r.follows_column, '')
            FROM rules.record_type r LEFT JOIN rules.record_type p ON p.id = r.follows_record_type_id
            WHERE r.owning_module = 'requests' ORDER BY r.code
            """));
    }
}
