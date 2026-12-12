using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 fix loop (QA, red first): S8 = K761 (Orchestrator ruling: try a small additive trigger; if it does not fit the item is deferred,
/// so this class stands alone). Contract: a row written straight into app.record_signature by the application role (ww_app, the org's scope)
/// with a signed_at far from clock_timestamp() (2000-01-01) is either refused by the database (any error) or stored with signed_at overwritten to
/// the database clock of the insert (K740). The row inserted is a copy of a real permit slot signature with a new id, pointed at a second
/// (pending) permit so no unique index is hit. app.signature (the step signatures) is not covered here: no step signature row is built by this
/// class (stated, for the Developer: the same trigger should cover it).
/// </summary>
public sealed class G4FixSignedAtTriggerTests(TestDatabase fx)
{
    [Fact] // S8 (K761): a direct INSERT of a record signature with signed_at 2000-01-01 is refused or stored at the database clock
    public async Task S8_GivenDirectInsertWithFarSignedAt_WhenInserted_ThenRefusedOrDatabaseClock()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-s8");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var signed = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-S8A");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, iris, signed, 1), "a real slot signature");
        var other = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-S8B");
        var id = Guid.CreateVersion7();
        var from = await R7.DbNowAsync(fx);
        string? refused = null;
        try
        {
            await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
                INSERT INTO app.record_signature
                SELECT (jsonb_populate_record(NULL::app.record_signature, to_jsonb(r) || jsonb_build_object('id', @n::uuid, 'work_order_permit_id', @o::uuid, 'signed_at', '2000-01-01T00:00:00Z'))).*
                FROM app.record_signature r WHERE r.work_order_permit_id = @s
                """, ("n", id), ("o", other), ("s", signed)), commit: true);
        }
        catch (PostgresException e)
        {
            refused = e.SqlState + " " + e.MessageText;
        }

        var to = await R7.DbNowAsync(fx);
        if (refused is not null) return; // refused by the database: the contract holds
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at AT TIME ZONE 'UTC' FROM app.record_signature WHERE id = @i", ("i", id)));
        var at = new DateTimeOffset(DateTime.SpecifyKind(stored, DateTimeKind.Utc));
        Assert.True(at >= from.AddMilliseconds(-5) && at <= to.AddMilliseconds(5), $"a direct insert kept signed_at {at:O}; the database must refuse it or stamp its own clock ({from:O} .. {to:O})");
    }
}
