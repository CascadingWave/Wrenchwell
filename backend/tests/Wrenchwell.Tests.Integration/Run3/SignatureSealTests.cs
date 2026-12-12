using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 Gate 4, migration M044 (Database Engineer; fix contract F149, CSE-7; Functional Spec Closeout v1 section 3 "A write
/// against a sealed record fails in the database even if the service were bypassed"). At the database floor, as ww_app in the
/// organization's own context: a signature whose work order is Closed is sealed with it, so ANY UPDATE of it, the SG2 supersede
/// included, is refused (WW001), for every subject type (the parent is signature.work_order_id, whatever the subject). The
/// reopen still works in the M042 write order (order to In progress first, then the round and its signatures). M042 exception d
/// still holds: the signature an addendum of a Closed order names is INSERTED (the new guard is on UPDATE only), and once in, it
/// is sealed like the rest. Negative controls: the same supersede on an open order and on a Cancelled order passes (only Closed
/// seals). Synthetic data only; every write is rolled back (no commit).
/// </summary>
public sealed class SignatureSealTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'SEAL-' || substr(md5(random()::text), 1, 10), 'Signature seal probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    // Run 9 R3 (disclosed amendment, register K604): the human-only backstop requires created_by = signer
    private const string InsertSignature = """
        INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                   auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
        VALUES (@o, @id, @w, @st, @sid, @u, 'Sam Signer', @role, @m, 'Verified', 'session', 'personal', now(), sha256(convert_to(@sid::text, 'UTF8')), @u, @a)
        """;

    private const string InsertRound = """
        INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, verification_mode, state,
                                             created_by, updated_by)
        VALUES (@o, @id, @w, 1, 'breakdown', @u, now(), 'found', 'none', 'recorded', @a, @a)
        """;

    private const string InsertAddendum = """
        INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, body, occurred_at, signature_id, created_by, updated_by)
        VALUES (@o, @id, @w, @seq, 'Probe correction', 'other', 'Probe body', now(), @sig, @a, @a)
        """;

    private const string Supersede = """
        UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Probe supersede', row_version = row_version + 1 WHERE id = @id
        """;

    private const string Close = """
        UPDATE app.work_order SET status = 'closed', sealed_regulated = false, first_closed_at = now(), last_closed_at = now(), row_version = row_version + 1 WHERE id = @w
        """;

    private const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Org? cached;

    private async Task<Org> OrgAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (cached is not null) return cached;
            var a = await R2.OrgAsync(fx, "m044-seal");
            cached = new Org(a, await fx.StructureAsync(a));
            return cached;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (string, object?)[] OrderArgs(Org o, Guid w) => [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    private static (string, object?)[] SignatureArgs(Org o, Guid id, Guid order, string subjectType, Guid subject, Guid signer, Guid meaning, string role) =>
        [("o", o.OrgId), ("id", id), ("w", order), ("st", subjectType), ("sid", subject), ("u", signer), ("role", role), ("m", meaning), ("a", System)];

    private static async Task<Guid> MeaningAsync(NpgsqlConnection c) => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'checklists' AND l.name_normalized = 'signature meaning' AND v.code = 'verified'
        """);

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    /// <summary>A work order and its closeout round with the completer's signature, written in the M041 close order and closed.</summary>
    private static async Task<(Guid Order, Guid Round, Guid Signature)> ClosedOrderWithSignedRoundAsync(NpgsqlConnection c, Org o, Guid meaning)
    {
        Guid w = Guid.CreateVersion7(), round = Guid.CreateVersion7(), sig = Guid.CreateVersion7();
        await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
        await Sql.ExecAsync(c, InsertRound, ("o", o.OrgId), ("id", round), ("w", w), ("u", o.TechId), ("a", System));
        await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sig, w, "work_order_closeout", round, o.TechId, meaning, "completer"));
        await Sql.ExecAsync(c, """
            UPDATE app.work_order_closeout SET completer_signature_id = @g, labor_cost = 10, other_cost = 0, total_cost = 10, rate_missing_count = 0,
                   cost_frozen_at = now(), row_version = row_version + 1 WHERE id = @r
            """, ("g", sig), ("r", round));
        await Sql.ExecAsync(c, Close, ("w", w));
        return (w, round, sig);
    }

    [Fact] // F149 / CSE-7: the completer's signature of a Closed order's closeout round cannot be superseded (WW001), nor bumped or touched in its SG2 columns; nothing of it changed
    public async Task CSE_7_GivenClosedOrder_WhenCloseoutSignatureSuperseded_ThenWW001_AndUnchanged()
    {
        var o = await OrgAsync();
        var r = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var meaning = await MeaningAsync(c);
            var (_, _, sig) = await ClosedOrderWithSignedRoundAsync(c, o, meaning);
            var before = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(s)::text FROM app.signature s WHERE id = @id", ("id", sig));
            var supersede = await Isolated(c, Supersede, ("id", sig));
            var bump = await Isolated(c, "UPDATE app.signature SET row_version = row_version + 1 WHERE id = @id", ("id", sig));
            var withEvent = await Isolated(c, """
                UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Returned', superseded_by_event_id = uuidv7(), row_version = row_version + 1
                WHERE id = @id
                """, ("id", sig));
            var after = await Sql.ScalarAsync<string>(c, "SELECT to_jsonb(s)::text FROM app.signature s WHERE id = @id", ("id", sig));
            return (supersede, bump, withEvent, same: before == after);
        });
        foreach (var (name, ex) in new[] { ("supersede", r.supersede), ("version bump", r.bump), ("supersede with event", r.withEvent) })
        {
            Assert.True(ex.SqlState == "WW001", $"{name}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        Assert.Contains("closed", r.supersede.MessageText, StringComparison.Ordinal);
        Assert.True(r.same, "the sealed signature is unchanged");
    }

    [Theory] // F149: the seal follows signature.work_order_id for every subject type the CHECK allows (none names a request or anything that is not a work order); control: the same supersede on the open order passes
    [InlineData("work_order")]
    [InlineData("work_order_step")]
    [InlineData("inspection_record")]
    [InlineData("work_order_closeout")]
    [InlineData("work_order_approval")]
    [InlineData("work_order_addendum")]
    public async Task CSE_7_GivenSubjectType_WhenSupersededOnClosedOrder_ThenWW001_AndOpenOrderPasses(string subjectType)
    {
        var o = await OrgAsync();
        var r = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var meaning = await MeaningAsync(c);
            Guid w = Guid.CreateVersion7(), sigOpen = Guid.CreateVersion7(), sigClosed = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
            // the subject id is polymorphic (no key on the subject); a work order signature names the order itself
            Guid Subject() => subjectType == "work_order" ? w : Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sigOpen, w, subjectType, Subject(), o.TechId, meaning, "completer"));
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sigClosed, w, subjectType, Subject(), o.AdminId, meaning, "verifier"));
            var openPasses = await Sql.ExecAsync(c, Supersede, ("id", sigOpen)); // negative control: open order
            await Sql.ExecAsync(c, Close, ("w", w));
            var sealedEx = await Isolated(c, Supersede, ("id", sigClosed));
            return (openPasses, sealedEx);
        });
        Assert.Equal(1, r.openPasses);
        Assert.True(r.sealedEx.SqlState == "WW001", $"{subjectType}: expected WW001, got {r.sealedEx.SqlState} {r.sealedEx.MessageText}");
    }

    [Fact] // F149 with the M042 write order (SL5, WO15): superseding first is refused (WW001, the round and the signature are sealed); after the order UPDATE to In progress the round and its signature are superseded
    public async Task CSE_7_GivenClosedOrder_WhenReopenedInMirrorOrder_ThenSignatureSuperseded()
    {
        var o = await OrgAsync();
        var r = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var meaning = await MeaningAsync(c);
            var (w, round, sig) = await ClosedOrderWithSignedRoundAsync(c, o, meaning);
            var signatureFirst = await Isolated(c, Supersede, ("id", sig));
            var reopened = await Sql.ExecAsync(c, Reopen, ("w", w));
            var roundSuperseded = await Sql.ExecAsync(c, "UPDATE app.work_order_closeout SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @r", ("r", round));
            var signatureSuperseded = await Sql.ExecAsync(c, """
                UPDATE app.signature SET state = 'superseded', superseded_at = now(), supersede_reason = 'Reopened: probe', row_version = row_version + 1
                WHERE work_order_id = @w AND subject_type = 'work_order_closeout' AND subject_id = @r AND state = 'signed'
                """, ("w", w), ("r", round));
            var state = await Sql.ScalarAsync<string>(c, "SELECT state || '|' || supersede_reason FROM app.signature WHERE id = @id", ("id", sig));
            return (signatureFirst, reopened, roundSuperseded, signatureSuperseded, state);
        });
        Assert.Equal("WW001", r.signatureFirst.SqlState);
        Assert.Equal(1, r.reopened);
        Assert.Equal(1, r.roundSuperseded);
        Assert.Equal(1, r.signatureSuperseded);
        Assert.Equal("superseded|Reopened: probe", r.state);
    }

    [Fact] // M042 exception d unchanged: on a Closed order the signature an addendum names is inserted (the guard is on UPDATE only) and its deferred key holds; once in, it is sealed like the rest (supersede WW001)
    public async Task CSE_7_GivenClosedOrder_WhenAddendumSignatureInserted_ThenAccepted_AndThenSealed()
    {
        var o = await OrgAsync();
        var r = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var meaning = await MeaningAsync(c);
            var (w, _, _) = await ClosedOrderWithSignedRoundAsync(c, o, meaning);
            Guid ad = Guid.CreateVersion7(), sig = Guid.CreateVersion7();
            var inserted = await Sql.ExecAsync(c, InsertAddendum, ("o", o.OrgId), ("id", ad), ("w", w), ("seq", 1), ("sig", sig), ("a", System));
            inserted += await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sig, w, "work_order_addendum", ad, o.AdminId, meaning, "acknowledger"));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE"); // the addendum's deferred signature key holds
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL DEFERRED");
            var thenSuperseded = await Isolated(c, Supersede, ("id", sig));
            return (inserted, thenSuperseded);
        });
        Assert.Equal(2, r.inserted);
        Assert.Equal("WW001", r.thenSuperseded.SqlState);
    }

    [Fact] // negative control: only Closed seals - on an open (In progress) order and on a Cancelled order the completer's signature is superseded (SG2, as M038)
    public async Task CSE_7_GivenOpenOrCancelledOrder_WhenSignatureSuperseded_ThenPasses()
    {
        var o = await OrgAsync();
        var r = await fx.AsAppAsync(o.OrgId, async c =>
        {
            var meaning = await MeaningAsync(c);
            Guid open = Guid.CreateVersion7(), cancelled = Guid.CreateVersion7(), sigOpen = Guid.CreateVersion7(), sigCancelled = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, open));
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, cancelled));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'in_progress', row_version = row_version + 1 WHERE id = @w", ("w", open));
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sigOpen, open, "work_order", open, o.TechId, meaning, "completer"));
            await Sql.ExecAsync(c, InsertSignature, SignatureArgs(o, sigCancelled, cancelled, "work_order", cancelled, o.TechId, meaning, "completer"));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'cancelled', row_version = row_version + 1 WHERE id = @w", ("w", cancelled));
            var n = await Sql.ExecAsync(c, Supersede, ("id", sigOpen));
            n += await Sql.ExecAsync(c, Supersede, ("id", sigCancelled));
            var content = await Isolated(c, "UPDATE app.signature SET signer_name = 'Someone Else', row_version = row_version + 1 WHERE id = @id", ("id", sigOpen));
            return (n, content);
        });
        Assert.Equal(2, r.n);
        Assert.Equal("WW001", r.content.SqlState); // M038 unchanged: a superseded signature never changes
    }
}
