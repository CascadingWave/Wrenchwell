using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-26 (red first, PARTIAL; RR10, F1328): the customer runs the shipped vector set (pack content calculation_test_vectors) with
/// POST /calculations/self-test (T10); one append-only app.calc_selftest_run row stores the counts, the set version and hash, the draft label
/// and ran_at from the database clock, with calculations.selftest.completed in the same transaction (failing-audit rollback); a changed stored
/// vector set is reported failed with vector_set_changed and both hashes; person-only (calculations.selftest.refused), administer only,
/// isolation, replay and two administrators at once.
/// </summary>
public sealed class RefrigerantR3Ref26Tests(TestDatabase fx)
{
    [Fact] // REF-26-AC2: Dana (calculations.administer) runs the set with op-1: every case with pass or fail, counts, version, hash and "draft"; one row with ran_at from the database clock; the audit in the same transaction
    public async Task REF26_AC2_GivenAdministrator_WhenSelfTestRuns_ThenRowWithVersionHashAndDraft()
    {
        var l = await LeakWorldAsync(fx, "326a2");
        Now = T(D(5), 9); // the mutable API clock is far from the database clock
        var answer = await R12Rec.CreatedAsync(await SelfTestAsync(l.Dana, "op-1-" + Hex(6)), "the self-test");
        var cases = (answer["cases"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.True(cases.Count >= 13, $"every shipped case is listed ({cases.Count})");
        Assert.All(cases, c => Assert.Contains(R9Calc.S(c, "passed"), new[] { "true", "false" }));
        Assert.Equal(cases.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(answer, "casesTotal"));
        Assert.Equal("passed", R9Calc.S(answer, "outcome"));
        Assert.Equal("draft", R9Calc.S(answer, "vectorStatus"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(answer, "vectorSetHash")), "the vector set hash");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(answer, "vectorSetVersion")), "the vector set version");
        Assert.Equal(1L, await SelfTestRowsAsync(fx, l.Org));
        var ranAt = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT ran_at FROM app.calc_selftest_run"));
        Assert.True(Math.Abs((new DateTimeOffset(DateTime.SpecifyKind(ranAt, DateTimeKind.Utc)) - DateTimeOffset.UtcNow).TotalHours) < 1, $"ran_at is the database clock ({ranAt:o}), not the API clock {Now:o}");
        Assert.Equal(1L, await AuditAsync(fx, l.Org, SelftestCompleted, R9Calc.Id(answer)));
        Assert.Contains(R9Calc.S(answer, "vectorSetHash")!, await AuditTextAsync(fx, l.Org, SelftestCompleted), StringComparison.Ordinal);
    }

    [Fact] // RS audit: with calculations.selftest.completed refused the self-test fails and stores no row
    public async Task REF26_AC2_GivenFailingAudit_WhenSelfTestRuns_ThenNoRow()
    {
        var l = await LeakWorldAsync(fx, "326fa");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SelftestCompleted, () => SelfTestAsync(l.Dana));
        Assert.False(res.IsSuccessStatusCode, $"the self-test fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await SelfTestRowsAsync(fx, l.Org));
    }

    [Fact] // REF-26-AC4: a stored vector set whose content no longer matches its hash is reported: the row is failed with reason vector_set_changed and the audit carries both hashes
    public async Task REF26_AC4_GivenAlteredStoredVectors_WhenSelfTestRuns_ThenFailedVectorSetChanged()
    {
        var l = await LeakWorldAsync(fx, "326a4");
        var version = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @p ORDER BY v.created_at DESC LIMIT 1
            """, ("p", Pack)));
        const string Edit = "jsonb_set(content::jsonb, '{calculation_test_vectors,0,expected,rate_percent}', '\"10.01\"'::jsonb)";
        var original = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT content::text FROM platform.pack_content_version WHERE id = @v", ("v", version)));
        try
        {
            await fx.SuperExecWithoutTriggersAsync($"UPDATE platform.pack_content_version SET content = {Edit} WHERE id = @v", ("v", version)); // set-up: an altered installed copy
            var answer = await R9Calc.OkAsync(await SelfTestAsync(l.Dana), "the self-test over an altered set");
            Assert.Equal(["failed", "vector_set_changed"], [R9Calc.S(answer, "outcome"), R9Calc.S(answer, "reason")]);
            var text = await AuditTextAsync(fx, l.Org, SelftestCompleted);
            Assert.Contains("vector_set_changed", text, StringComparison.Ordinal);
            Assert.True(System.Text.RegularExpressions.Regex.Matches(text, "[0-9a-f]{64}").Count >= 2, "the audit row carries the expected and the found hash: " + text);
        }
        finally
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE platform.pack_content_version SET content = @c::jsonb WHERE id = @v", ("c", original), ("v", version));
        }
    }

    [Fact] // REF-26-AC5: Luis (calculations.create only) 403; a rule and an AI session 403 calculation_actor_not_allowed with calculations.selftest.refused; Bravo's list is empty and Alpha's run id is 404; Dana 200 (NC1, NC2)
    public async Task REF26_AC5_GivenTechnicianNonPersonsAndBravo_WhenSelfTest_ThenRefusedOrHidden()
    {
        var l = await LeakWorldAsync(fx, "326a5");
        var run = R9Calc.Id(await R12Rec.CreatedAsync(await SelfTestAsync(l.Dana), "Dana's self-test"));
        var luis = await WithVerbsAsync(fx, l.W, "Luis", [l.W.Plant1], "calculations.view", "calculations.create");
        Is(await SelfTestAsync(luis.Client), HttpStatusCode.Forbidden, "Luis runs the self-test");
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai") })
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "SelfTestService", "RunAsync", new { });
            Assert.True(Is403(ex, CalcActorNotAllowed), $"{kind}: refused: {R12Rec.Show(ex)}");
        }

        Assert.True(await AuditAsync(fx, l.Org, SelftestRefused) >= 2, "calculations.selftest.refused for the rule and the AI session");
        var bravo = await BravoAsync(fx, "326a5");
        Assert.Empty(await R9Calc.ListAsync(bravo.AdminA, SelfTestRuns));
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync($"{SelfTestRuns}/{Guid.CreateVersion7()}"), () => bravo.AdminA.GetAsync($"{SelfTestRuns}/{run}"), "Bravo reads Alpha's run");
        await R9Calc.OkAsync(await l.Dana.GetAsync($"{SelfTestRuns}/{run}"), "NC1: Dana reads her run");
        Assert.Contains(await R9Calc.ListAsync(l.Dana, SelfTestRuns), r => R9Calc.G(r, "id") == run); // NC2
    }

    [Fact] // REF-26-AC6: the same operation id twice returns the first row and stores one; two administrators at once store two rows; the application role can neither update nor delete a row
    public async Task REF26_AC6_GivenReplayAndRace_WhenSelfTest_ThenOneThenTwoAndAppendOnly()
    {
        var l = await LeakWorldAsync(fx, "326a6");
        var op = Guid.NewGuid().ToString();
        var first = await R12Rec.CreatedAsync(await SelfTestAsync(l.Dana, op), "first");
        var again = await SelfTestAsync(l.Dana, op);
        Is(again, HttpStatusCode.OK, "the replay");
        Assert.Equal(R9Calc.S(first, "id"), R9Calc.S(await ApiClient.JsonAsync(again), "id"));
        Assert.Equal(1L, await SelfTestRowsAsync(fx, l.Org));
        var race = await Task.WhenAll(SelfTestAsync(l.Dana), SelfTestAsync(l.Ines));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a concurrent self-test"));
        Assert.Equal(3L, await SelfTestRowsAsync(fx, l.Org));
        var id = R9Calc.Id(first);
        var upd = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, "UPDATE app.calc_selftest_run SET outcome = 'failed' WHERE id = @i", ("i", id)));
        var del = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.calc_selftest_run WHERE id = @i", ("i", id)));
        Assert.True(upd is not null, "UPDATE is refused");
        Assert.True(del is not null, "DELETE is refused");
        Assert.Contains(upd!.SqlState, new[] { PostgresErrorCodes.InsufficientPrivilege, "WW001" });
        Assert.Contains(del!.SqlState, new[] { PostgresErrorCodes.InsufficientPrivilege, "WW002" });
    }
}
