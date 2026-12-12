using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, the seal's exceptions at the database (WOM-30 AC2; Closeout spec 9.2 rules 1-2; contract F106 "M042 redefines
/// tg_work_order_child_sealed to allow on a Closed order exactly: INSERT of a work_order_attachment row with addendum_id not null, INSERT of
/// a signature row whose subject is an addendum, and INSERT of work_order_addendum / work_order_correction_request rows; everything else
/// stays refused"). Every statement runs as the application role in the organization's context and is rolled back (AsAppAsync without
/// commit), so one Closed order serves every case. Shapes: <see cref="R6bQa"/> H11.
/// </summary>
public sealed class SealedTriggerTests(TestDatabase fx)
{
    private sealed record Fixture(WoQa.Ctx X, Guid Wo, Guid Addendum, Guid FreeFile, Guid OtherOrderAddendum, Guid MeaningId, Guid Actor);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Fixture? cached;

    /// <summary>A Closed order with one addendum (API) and one hour of time, a file object not yet linked to it, and another Closed order's addendum.</summary>
    private async Task<Fixture> FixtureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (cached is not null) return cached;
            var c = await ClosedAsync(fx, "r6b-trg", hours: 1m);
            var other = await ClosedAsync(fx, "r6b-trg");
            var x = c.X;
            var addendum = WoQa.Id(await AddAddendumOkAsync(x.Admin, c.Wo, Addendum()));
            var otherAddendum = WoQa.Id(await AddAddendumOkAsync(x.Admin, other.Wo, Addendum()));
            // one committed addendum-linked attachment on the sealed order (so "update of an addendum-linked attachment" has a row to refuse)
            await R6aQa.OkOrCreatedAsync(await AttachToAddendumAsync(x.Admin, c.Wo, addendum, Images.Jpeg(withExif: false), "addendum.jpg", "image/jpeg"), "addendum photo");
            // a file object of this organization not linked to the sealed order: a photo on an open order
            var tec = await R3bQa.UserAsync(fx, x, "TEC", "trg", x.O.Org.SiteId);
            var open = await R5aQa.InProgressAsync(fx, x, tec);
            var att = await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(tec.Client, open, Images.Jpeg(withExif: false), "spare.jpg", "image/jpeg"), "photo on an open order");
            var meaning = await R4Assets.ListValueAsync(fx, x.Org, "Signature meaning", "acknowledged");
            cached = new Fixture(x, c.Wo, addendum, Guid.Parse((string)att["fileId"]!), otherAddendum, meaning, x.O.Org.AdminId);
            return cached;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<string> AddendumSignerRoleAsync()
    {
        await using var c = await fx.OpenAsync(DbRole.Owner);
        var defs = await Sql.RowsAsync(c, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.signature'::regclass AND contype = 'c'");
        return defs.Any(d => d.Contains("'author'", StringComparison.Ordinal)) ? "author" : "acknowledger";
    }

    private static string SignatureInsert(string subjectType, string signerRole) => $"""
        INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label, level, auth_method,
            device_class, signed_at, occurred_at, record_hash, state, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, '{subjectType}', @s, @u, 'Addendum signer', '{signerRole}', @m, 'Acknowledged', 'simple', 'session',
            'personal', now(), now(), decode(repeat('00', 32), 'hex'), 'signed', @u, @u)
        """;

    private const string AddendumInsert = """
        INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, body, created_by, updated_by, occurred_at, recorded_at)
        VALUES (@o, uuidv7(), @w, 99, 'Database-level addendum', 'other', 'Inserted directly', @u, @u, now(), now())
        """;

    private const string RequestInsert = """
        INSERT INTO app.work_order_correction_request (org_id, id, work_order_id, target_kind, requested_by, reason, status, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, 'other', @u, 'Database-level request', 'requested', @u, @u)
        """;

    private const string AddendumAttachmentInsert = """
        INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, label, addendum_id, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, @f, 'after', @a, @u, @u)
        """;

    /// <summary>The fixture's parameters that the statement names (@o org, @w order, @u actor, @f free file, @a and @s the addendum, @m meaning, @x the other order's addendum).</summary>
    private static (string Name, object? Value)[] Params(Fixture f, string sql, Guid? subject = null) =>
        [.. new (string Name, object? Value)[]
            {
                ("o", f.X.Org), ("w", f.Wo), ("u", f.Actor), ("f", f.FreeFile), ("a", f.Addendum), ("s", subject ?? f.Addendum), ("m", f.MeaningId), ("x", f.OtherOrderAddendum),
            }.Where(p => System.Text.RegularExpressions.Regex.IsMatch(sql, $@"@{p.Name}\b"))];

    private async Task<int> AllowedAsync(Fixture f, string sql) =>
        await fx.AsAppAsync(f.X.Org, c => Sql.ExecAsync(c, sql, Params(f, sql)));

    private async Task RefusedAsync(Fixture f, string sql, string what, params string[] states) => await RefusedAsync(f, sql, null, what, states);

    private async Task RefusedAsync(Fixture f, string sql, Guid? subject, string what, params string[] states)
    {
        var ex = await fx.AsAppAsync(f.X.Org, c => Sql.RaisesAsync(c, sql, Params(f, sql, subject)));
        var expected = states.Length == 0 ? ["WW001"] : states;
        Assert.True(expected.Contains(ex.SqlState), $"{what}: expected {string.Join("/", expected)}, got {ex.SqlState} {ex.MessageText}");
    }

    // ============================================================================ the exceptions (exactly F106)

    [Fact] // F106 exception 1: INSERT of an addendum row on a Closed order is accepted
    public async Task WOM30_AC2_GivenClosedOrder_WhenAddendumInserted_ThenAccepted()
    {
        var f = await FixtureAsync();
        Assert.Equal(1, await AllowedAsync(f, AddendumInsert));
    }

    [Fact] // F106 exception 2: INSERT of a correction request row on a Closed order is accepted
    public async Task WOM30_GivenClosedOrder_WhenCorrectionRequestInserted_ThenAccepted()
    {
        var f = await FixtureAsync();
        Assert.Equal(1, await AllowedAsync(f, RequestInsert));
    }

    [Fact] // F106 exception 3 / WOM-23-AC3: INSERT of an attachment with addendum_id (this order's addendum) on a Closed order is accepted
    public async Task WOM23_AC3_GivenClosedOrder_WhenAddendumAttachmentInserted_ThenAccepted()
    {
        var f = await FixtureAsync();
        Assert.Equal(1, await AllowedAsync(f, AddendumAttachmentInsert));
    }

    [Fact] // F106 exception 4: INSERT of a signature whose subject is an addendum (subject_type work_order_addendum) on a Closed order is accepted - in the M042 write order: the addendum naming the signature first (deferred key), then the signature
    public async Task WOM30_GivenClosedOrder_WhenAddendumSignatureInserted_ThenAccepted()
    {
        var f = await FixtureAsync();
        var role = await AddendumSignerRoleAsync();
        var addendum = Guid.CreateVersion7();
        var signature = Guid.CreateVersion7();
        var n = await fx.AsAppAsync(f.X.Org, async c =>
        {
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, body, signature_id, created_by, updated_by, occurred_at, recorded_at)
                VALUES (@o, @a, @w, 98, 'Signed database-level addendum', 'other', 'Inserted directly', @g, @u, @u, now(), now())
                """, ("o", f.X.Org), ("a", addendum), ("w", f.Wo), ("g", signature), ("u", f.Actor));
            return await Sql.ExecAsync(c, SignatureInsert("work_order_addendum", role).Replace("uuidv7(), @w", "@g, @w", StringComparison.Ordinal),
                ("o", f.X.Org), ("g", signature), ("w", f.Wo), ("s", addendum), ("u", f.Actor), ("m", f.MeaningId));
        });
        Assert.Equal(1, n);
    }

    [Fact] // F106 exactly (M042 rule d): a signature on an addendum that does not name it is not an exception (refused WW001)
    public async Task WOM30_GivenClosedOrder_WhenUnnamedAddendumSignatureInserted_ThenWW001()
    {
        var f = await FixtureAsync();
        await RefusedAsync(f, SignatureInsert("work_order_addendum", await AddendumSignerRoleAsync()), "signature on an addendum that does not name it");
    }

    [Fact] // SL4 (decide on a sealed order): the decline UPDATE of a correction request (status, reason, decider) on a Closed order is accepted - F106's list names INSERTs only; QA reads SL4 as requiring this (finding if the Developer rules otherwise)
    public async Task WOM30_GivenClosedOrder_WhenCorrectionRequestDeclinedInDatabase_ThenAccepted()
    {
        var f = await FixtureAsync();
        var n = await fx.AsAppAsync(f.X.Org, async c =>
        {
            await Sql.ExecAsync(c, RequestInsert, Params(f, RequestInsert));
            return await Sql.ExecAsync(c, """
                UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'Not a correction', decided_by = @u, decided_at = now(), row_version = row_version + 1
                WHERE work_order_id = @w AND reason = 'Database-level request'
                """, ("w", f.Wo), ("u", f.Actor));
        });
        Assert.Equal(1, n);
    }

    // ============================================================================ everything else stays WW001

    public static TheoryData<string, string> StillSealed => new()
    {
        { "header update", "UPDATE app.work_order SET title = 'Edited after close', row_version = row_version + 1 WHERE id = @w" },
        { "time entry update", "UPDATE app.time_entry SET note = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w" },
        { "asset line update", "UPDATE app.work_order_asset SET notes = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w" },
        { "closeout round update", "UPDATE app.work_order_closeout SET what_was_done = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w" },
        {
            "closeout round insert",
            """
            INSERT INTO app.work_order_closeout
            SELECT (jsonb_populate_record(NULL::app.work_order_closeout, to_jsonb(c) || jsonb_build_object('id', uuidv7(), 'round_no', c.round_no + 1))).*
            FROM app.work_order_closeout c WHERE c.work_order_id = @w ORDER BY c.round_no DESC LIMIT 1
            """
        },
        {
            "attachment insert without addendum",
            "INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, label, created_by, updated_by) VALUES (@o, uuidv7(), @w, @f, 'after', @u, @u)"
        },
        { "attachment update (the addendum-linked row)", "UPDATE app.work_order_attachment SET label = 'before', row_version = row_version + 1 WHERE work_order_id = @w" },
        { "closeout signature insert", "CLOSEOUT_SIGNATURE" },
    };

    [Theory] // WOM-30-AC2 / spec 9.2 rule 1: on a Closed order every other insert or update of the header and its children is still WW001
    [MemberData(nameof(StillSealed))]
    public async Task WOM30_AC2_GivenClosedOrder_WhenOtherChildChanged_ThenWW001(string what, string sql)
    {
        var f = await FixtureAsync();
        if (sql == "CLOSEOUT_SIGNATURE")
        {
            var round = await R6aQa.CloseoutRowAsync(fx, f.X.Org, f.Wo);
            await RefusedAsync(f, SignatureInsert("work_order_closeout", "verifier"), Guid.Parse((string)round["id"]!), what);
            return;
        }

        await RefusedAsync(f, sql, what);
    }

    [Fact] // F106 exactly: an attachment pointing at ANOTHER order's addendum is not an exception (QA reading: the seal cannot be bypassed through a foreign addendum; refused WW001 or by a key)
    public async Task WOM23_GivenClosedOrder_WhenAttachmentLinksOtherOrdersAddendum_ThenRefused()
    {
        var f = await FixtureAsync();
        const string Foreign = """
            INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, label, addendum_id, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @f, 'after', @x, @u, @u)
            """;
        await RefusedAsync(f, Foreign, "attachment with another order's addendum", "WW001", "23503", "23514");
    }

    [Fact] // F105 append-only: an addendum cannot be updated (WW001) or deleted (WW002 / no grant), on a Closed order and in general
    public async Task WOM30_GivenAddendum_WhenUpdatedOrDeleted_ThenRefused()
    {
        var f = await FixtureAsync();
        await RefusedAsync(f, "UPDATE app.work_order_addendum SET reason = 'Rewritten', row_version = row_version + 1 WHERE id = @s", "addendum update");
        await RefusedAsync(f, "DELETE FROM app.work_order_addendum WHERE id = @s", "addendum delete", "WW002", "42501", "WW001");
    }

    [Fact] // WOM-30-AC2: organization B's context reaches none of A's addenda (row-level security), so an update or delete there touches 0 rows
    public async Task WOM30_AC2_GivenOrgBContext_WhenTouchingAddendum_ThenNothingReached()
    {
        var f = await FixtureAsync();
        var b = await WoQa.SetupAsync(fx, "r6b-trg-b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.work_order_addendum WHERE id = @a", ("a", f.Addendum)));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", f.Wo)));
    }
}
