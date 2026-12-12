using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// M075 (Run 7 R1a, CO-R7-3 Fix item 3): rules.rule_set.status gains 'withdrawn'; a draft may become withdrawn as ww_app and a
/// withdrawn version is then immutable (WW001, the approved-freeze code); approved versions stay frozen as before; values outside
/// the list are refused by the CHECK (23514); ww_app still holds no DELETE (42501). Database level, as the application role,
/// every transaction rolled back. Synthetic data only.
/// </summary>
public sealed class M075RuleSetWithdrawnTests(TestDatabase fx)
{
    private static string SetName() => $"qa.m075.{Guid.NewGuid():N}";

    private static Task<int> InsertSetAsync(NpgsqlConnection c, Guid org, Guid id, string name, string status, Guid actor, Guid? approver) =>
        Sql.ExecAsync(c, """
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @n, 1, 'QA M075', current_date, @s, @a::uuid, CASE WHEN @a::uuid IS NULL THEN NULL ELSE now() END, @c, @c)
            """, ("o", org), ("id", id), ("n", name), ("s", status), ("a", approver), ("c", actor));

    [Fact] // CO-R7-3 AC3 (database): a draft becomes withdrawn as ww_app; afterwards every UPDATE of it is refused with WW001
    public async Task CO_R7_3_M075_GivenDraft_WhenWithdrawnAsApp_ThenWithdrawnAndThenImmutable()
    {
        var o = await R2.OrgAsync(fx, "m075-withdraw");
        var org = o.Org.OrgId;
        var id = Guid.CreateVersion7();
        var name = SetName();

        var after = await fx.AsAppAsync(org, async c =>
        {
            Assert.Equal(1, await InsertSetAsync(c, org, id, name, "draft", o.Org.AdminId, null));
            Assert.Equal(1, await Sql.ExecAsync(c,
                "UPDATE rules.rule_set SET status = 'withdrawn', updated_by = @u, updated_at = now(), row_version = row_version + 1 WHERE id = @id",
                ("u", o.Admin2Id), ("id", id)));
            return await Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @id", ("id", id));
        });
        Assert.Equal("withdrawn", after);

        foreach (var sql in new[]
                 {
                     "UPDATE rules.rule_set SET status = 'draft', row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET status = 'approved', approved_by = @u, approved_at = now(), row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET source_citation = 'edited', row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET updated_at = now(), row_version = row_version + 1 WHERE id = @id",
                 })
        {
            var ex = await fx.AsAppAsync(org, async c =>
            {
                await InsertSetAsync(c, org, id, name, "draft", o.Org.AdminId, null);
                await Sql.ExecAsync(c, "UPDATE rules.rule_set SET status = 'withdrawn', row_version = row_version + 1 WHERE id = @id", ("id", id));
                return await Sql.RaisesAsync(c, sql, ("id", id), ("u", o.Admin2Id));
            });
            Assert.Equal("WW001", ex.SqlState);
        }
    }

    [Fact] // CO-R7-3 (database): an approved version still refuses UPDATE as before, and cannot be withdrawn (WW001)
    public async Task CO_R7_3_M075_GivenApproved_WhenUpdatedOrWithdrawn_ThenWW001()
    {
        var o = await R2.OrgAsync(fx, "m075-approved");
        var org = o.Org.OrgId;
        foreach (var sql in new[]
                 {
                     "UPDATE rules.rule_set SET source_citation = 'edited', row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET status = 'withdrawn', approved_by = NULL, approved_at = NULL, row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET status = 'withdrawn', row_version = row_version + 1 WHERE id = @id",
                 })
        {
            var id = Guid.CreateVersion7();
            var ex = await fx.AsAppAsync(org, async c =>
            {
                Assert.Equal(1, await InsertSetAsync(c, org, id, SetName(), "approved", o.Org.AdminId, o.Admin2Id));
                return await Sql.RaisesAsync(c, sql, ("id", id));
            });
            Assert.Equal("WW001", ex.SqlState);
        }

        // control: approved -> superseded with effective_to is still allowed (the M006 rule is unchanged)
        var sid = Guid.CreateVersion7();
        var moved = await fx.AsAppAsync(org, async c =>
        {
            await InsertSetAsync(c, org, sid, SetName(), "approved", o.Org.AdminId, o.Admin2Id);
            return await Sql.ExecAsync(c,
                "UPDATE rules.rule_set SET status = 'superseded', effective_to = current_date + 1, row_version = row_version + 1 WHERE id = @id", ("id", sid));
        });
        Assert.Equal(1, moved);
    }

    [Fact] // CO-R7-3 (database): a status outside the list is refused by rule_set_status_check; a withdrawn row never carries an approval stamp
    public async Task CO_R7_3_M075_GivenBogusStatusOrStampedWithdrawal_WhenWritten_Then23514()
    {
        var o = await R2.OrgAsync(fx, "m075-check");
        var org = o.Org.OrgId;

        var bogus = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, """
            INSERT INTO rules.rule_set (org_id, id, name, version, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @n, 1, current_date, 'bogus', @a, now(), @c, @c)
            """, ("o", org), ("n", SetName()), ("a", o.Admin2Id), ("c", o.Org.AdminId))); // stamped, so only the status list can refuse it
        Assert.Equal("23514", bogus.SqlState);
        Assert.Equal("rule_set_status_check", bogus.ConstraintName);

        var id = Guid.CreateVersion7();
        var stamped = await fx.AsAppAsync(org, async c =>
        {
            await InsertSetAsync(c, org, id, SetName(), "draft", o.Org.AdminId, null);
            return await Sql.RaisesAsync(c,
                "UPDATE rules.rule_set SET status = 'withdrawn', approved_by = @a, approved_at = now(), row_version = row_version + 1 WHERE id = @id",
                ("a", o.Admin2Id), ("id", id));
        });
        Assert.Equal("23514", stamped.SqlState);
        Assert.Equal("ck_rule_set_withdrawn_unapproved", stamped.ConstraintName);
    }

    [Fact] // CO-R7-3 (database): no grant change, ww_app still holds no DELETE on rules.rule_set (42501), also for a withdrawn row
    public async Task CO_R7_3_M075_GivenWithdrawnRow_WhenDeletedAsApp_Then42501()
    {
        var o = await R2.OrgAsync(fx, "m075-delete");
        var org = o.Org.OrgId;
        var id = Guid.CreateVersion7();
        var ex = await fx.AsAppAsync(org, async c =>
        {
            await InsertSetAsync(c, org, id, SetName(), "draft", o.Org.AdminId, null);
            await Sql.ExecAsync(c, "UPDATE rules.rule_set SET status = 'withdrawn', row_version = row_version + 1 WHERE id = @id", ("id", id));
            return await Sql.RaisesAsync(c, "DELETE FROM rules.rule_set WHERE id = @id", ("id", id));
        });
        Assert.Equal("42501", ex.SqlState);

        var privileges = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT concat_ws(',', has_table_privilege('rules.rule_set', 'SELECT'), has_table_privilege('rules.rule_set', 'INSERT'), has_table_privilege('rules.rule_set', 'UPDATE'), has_table_privilege('rules.rule_set', 'DELETE'))"));
        Assert.Equal("t,t,t,f", privileges);
    }
}
