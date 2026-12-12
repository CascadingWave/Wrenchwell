using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5 (RS isolation; Functional Spec Fleet R5 sections 2 and 8). R5 adds no table (spec 2): app.pack_record gains offline_unverified and
/// client_hold_as_of (red until the migration: the reads go through to_jsonb, the writes name the columns), app.pack_record_addendum carries the
/// vehicle correction, app.escalation_rule holds the Fleet notice rules, and platform.notification_type (shared catalog, no org_id, no RLS)
/// gains nothing new in R5 (audience_role / template_key are M214, R2). The database floor is proven per table: as ww_app in organization A's
/// context B's rows cannot be read or written (zero rows / 42501 by the policy WITH CHECK), each paired with a negative control NC1_ (owner
/// read) or NC2_ (owner write, rolled back) that names its table literally (MR8-23). Synthetic data; probes rolled back.
/// </summary>
public sealed class FleetR5IsolationTests(TestDatabase fx)
{
    private sealed record Seed(F2.Dv D, Guid Report, Guid Rule);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var d = await F2.DvirWorldAsync(fx, "r5iso" + key);
            var trk41 = await F2.TruckAsync(fx, d.W, "TRK-41", company: "AF-41");
            await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
            var report = F2.IdOf(await F2.NoDefectReportAsync(d.Jamal, d.T114));
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.pack_record_addendum (org_id, id, pack_record_id, seq, kind, field_code, old_value, new_value, reason, created_by, updated_by)
                VALUES (@o, uuidv7(), @r, 1, 'field_change', 'vehicle', to_jsonb(@a::text), to_jsonb(@b::text), 'QA isolation seed', @u, @u)
                """, ("o", d.Org), ("r", report), ("a", d.T114.ToString()), ("b", trk41.ToString()), ("u", d.W.X.AdminAId));
            var type = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM platform.notification_type WHERE code = @c", ("c", DefectNotice)));
            var rule = Guid.CreateVersion7();
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.escalation_rule (org_id, id, notification_type_id, wait_minutes, target_kind, target_user_id, repeat_limit, active, created_by, updated_by)
                VALUES (@o, @i, @t, 120, 'user', @u, 1, true, @u, @u)
                """, ("o", d.Org), ("i", rule), ("t", type), ("u", d.W.X.AdminAId));
            var s = new Seed(d, report, rule);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    // ================================================================================================ app.pack_record (offline columns)

    [Fact] // RS isolation (red until M2xx adds the columns): A's context reads none of B's pack_record offline flags; the no-context read finds nothing
    public async Task ISO_PackRecord_GivenContextA_WhenReadingOrgBOfflineFlag_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        const string q = "SELECT count(*) FROM app.pack_record WHERE id = @r AND offline_unverified IS NOT NULL";
        Assert.Equal(0L, await fx.AsAppAsync(a.D.Org, c => Sql.ScalarAsync<long>(c, q, ("r", b.Report))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, q, ("r", b.Report))));
    }

    [Fact] // NC1 negative control (red until the columns exist): in B's own context the same read finds B's pack_record row with its offline_unverified flag
    public async Task NC1_PackRecord_GivenOwnerContextB_WhenReadingOwnOfflineFlag_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.D.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record WHERE id = @r AND offline_unverified IS NOT NULL", ("r", b.Report))));
    }

    [Fact] // RS isolation (red until the columns exist): an UPDATE of B's pack_record offline_unverified in A's context changes no row (the policy hides it)
    public async Task ISO_PackRecord_GivenContextA_WhenFlaggingOrgBRecord_ThenNoRow()
    {
        var (a, b) = await OrgsAsync();
        var changed = await fx.AsAppAsync(a.D.Org, c => Sql.ExecAsync(c, "UPDATE app.pack_record SET offline_unverified = true WHERE id = @r", ("r", b.Report)));
        Assert.Equal(0, changed);
    }

    // ================================================================================================ app.pack_record_addendum (vehicle correction)

    [Fact] // RS isolation (guard): A's context reads none of B's pack_record_addendum vehicle corrections
    public async Task ISO_PackRecordAddendum_GivenContextA_WhenReadingOrgBVehicleCorrection_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.D.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", b.Report))));
    }

    [Fact] // NC1 negative control (guard): B's own context reads its pack_record_addendum vehicle correction
    public async Task NC1_PackRecordAddendum_GivenOwnerContextB_WhenReadingOwnCorrection_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.D.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r AND field_code = 'vehicle'", ("r", b.Report))));
    }

    [Fact] // RS isolation (guard): a pack_record_addendum row for B's record inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_PackRecordAddendum_GivenContextA_WhenInsertingForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.D.Org, c => R9Calc.TryAsync(c, """
            INSERT INTO app.pack_record_addendum (org_id, id, pack_record_id, seq, kind, reason, created_by, updated_by) VALUES (@o, uuidv7(), @r, 99, 'note', 'QA probe', @u, @u)
            """, ("o", b.D.Org), ("r", b.Report), ("u", b.D.W.X.AdminAId)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control (guard): the same pack_record_addendum insert in B's own context succeeds (rolled back)
    public async Task NC2_PackRecordAddendum_GivenOwnerContextB_WhenInsertingOwn_ThenAccepted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.D.Org, c => R9Calc.TryAsync(c, """
            INSERT INTO app.pack_record_addendum (org_id, id, pack_record_id, seq, kind, reason, created_by, updated_by) VALUES (@o, uuidv7(), @r, 99, 'note', 'QA probe', @u, @u)
            """, ("o", b.D.Org), ("r", b.Report), ("u", b.D.W.X.AdminAId)));
        Assert.True(ex is null || ex.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"the owner insert is not a policy refusal: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ app.escalation_rule (Fleet notice rules)

    [Fact] // RS isolation (guard): A's context reads none of B's escalation_rule rows for the Fleet defect notice
    public async Task ISO_EscalationRule_GivenContextA_WhenReadingOrgBRule_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.D.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.escalation_rule WHERE id = @i", ("i", b.Rule))));
    }

    [Fact] // NC1 negative control (guard): B's own context reads its escalation_rule row
    public async Task NC1_EscalationRule_GivenOwnerContextB_WhenReadingOwnRule_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.D.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.escalation_rule WHERE id = @i", ("i", b.Rule))));
    }

    // ================================================================================================ routes

    [Fact] // RS isolation (guard): Bravo's administrator reads Alpha's DVIR effective view (H3) and lists the escalation rules -> unknown-id 404 and no Alpha rule
    public async Task ISO_Routes_GivenBravo_WhenReadingAlphaEffectiveAndRules_ThenUnknownOrEmpty()
    {
        var (a, b) = await OrgsAsync();
        await F2.SameNotFoundAsync(() => b.D.Dana.GetAsync(EffectivePath(Guid.CreateVersion7())), () => b.D.Dana.GetAsync(EffectivePath(a.Report)), "Bravo reads Alpha's effective view");
        var rules = await R9Calc.ListAsync(b.D.Dana, EscalationRules);
        Assert.DoesNotContain(rules, r => R9Calc.G(r, "id") == a.Rule);
    }
}
