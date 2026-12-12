using System.Net;
using System.Reflection;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, AM-13 (WOM-25, WOM-51: every clause true in the product, AC2 and AC3) and AM-22 (MOB-18: the server enforces the first-signing
/// rule, AC2 and AC3), red first. The doc halves (AM-13-AC1, AM-22-AC1, AM-05-AC3) are the structural scans of Run9RoundR3Tests. The AM-13
/// traceability check maps each clause to the test method that proves its scenario (by name prefix in this assembly): a clause with no such
/// test fails; whether the mapped tests pass is the suite result itself (Gate 4 reads them together).
/// </summary>
public sealed class R3AmendmentTests(TestDatabase fx)
{
    /// <summary>AM-13-AC2/AC3: clause to the scenario method name prefixes that prove it.</summary>
    public static readonly (string Clause, string[] Methods)[] Am13Map =
    [
        ("level per record type (PEN-14)", ["PEN14_AC1_", "PEN14_AC2_"]),
        ("stored content and verify (PEN-19)", ["PEN19_AC2_"]),
        ("session rule and strict default (PEN-21)", ["PEN21_AC1_", "PEN21_AC2_"]),
        ("human-only signer (PEN-24)", ["PEN24_AC1_", "PEN24_AC2_"]),
        ("non-work-order signing (PEN-25)", ["PEN25_AC1_"]),
        ("isolation of the claims", ["PEN19_AC5_", "PEN21_AC7_", "PEN25_AC5_"]),
    ];

    public static List<string> MissingScenarios(IEnumerable<string> methodNames, (string Clause, string[] Methods)[] map)
    {
        var names = methodNames.ToList();
        return [.. map.SelectMany(m => m.Methods.Where(p => !names.Any(n => n.StartsWith(p, StringComparison.Ordinal))).Select(p => $"{m.Clause}: no scenario {p}"))];
    }

    private static IEnumerable<string> FactNames() =>
        typeof(R3AmendmentTests).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(m => m.GetCustomAttributes().Any(a => a is FactAttribute)).Select(m => m.Name);

    [Fact] // AM-13-AC2 / AC3: each clause of the WOM-25 / WOM-51 amendment maps to an existing scenario test (PEN-14-AC1/AC2, PEN-19-AC2, PEN-21-AC1/AC2, PEN-24-AC1/AC2, PEN-25-AC1, isolation PEN-19-AC5, PEN-21-AC7, PEN-25-AC5)
    public void AM13_AC2_GivenClauseMap_WhenScenariosLookedUp_ThenEveryClauseHasATest()
    {
        var missing = MissingScenarios(FactNames(), Am13Map);
        Assert.True(missing.Count == 0, string.Join("; ", missing));
    }

    [Fact] // AM-13-AC2 control: a clause mapped to a scenario that does not exist is reported
    public void AM13_AC2_Control_GivenUnknownScenario_WhenLookedUp_ThenReported()
    {
        var missing = MissingScenarios(["PEN19_AC2_Given"], [("planted", ["PEN99_AC1_"]), ("present", ["PEN19_AC2_"])]);
        Assert.Equal(["planted: no scenario PEN99_AC1_"], missing);
    }

    // ============================================================================ AM-22

    [Fact] // AM-22-AC2: a new personal-device session: an offline-marked signing at 08:30 is 409 signature_first_online_required; an online signing at 08:40 succeeds and sets first_signed_at; an offline-marked one at 09:10 (client time 08:58) is stored with signed_at 09:10 and client_time 08:58
    public async Task AM22_AC2_GivenNewSession_WhenOfflineOnlineOffline_ThenRefusedSignedStoredWithReceiptTime()
    {
        var x = await OrgAsync(fx, "am22-ac2");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        Now = Day16(8, 30);
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, r1, 1, offline: true, clientTime: Day16(8, 25)), 409, FirstOnline, null, "offline first");
        Now = Day16(8, 40);
        await SignOkAsync(fx, dana, r1, 1);
        var session = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT session_id FROM app.record_signature WHERE pack_record_id = @r", ("r", r1)));
        Assert.Equal("2027-01-18T14:40", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(first_signed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI') FROM app.session WHERE id = @s", ("s", session))));
        Now = Day16(9, 10);
        var signFrom = await R7.DbNowAsync(fx);
        await R9Calc.OkAsync(await SignAsync(fx, dana, r2, 1, offline: true, clientTime: Day16(8, 58)), "offline after online");
        var signTo = await R7.DbNowAsync(fx);
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); signed_at (was
        // 2027-01-18T15:10) lies between two database reads around the request; captured_offline and client_time stay exact
        Assert.Equal("true|2027-01-18T14:58", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT captured_offline::text, to_char(client_time AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI')
            FROM app.record_signature WHERE pack_record_id = @r
            """, ("r", r2)))).Single());
        var signedAt = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at AT TIME ZONE 'UTC' FROM app.record_signature WHERE pack_record_id = @r", ("r", r2)));
        Assert.InRange(new DateTimeOffset(DateTime.SpecifyKind(signedAt, DateTimeKind.Utc)), signFrom.AddMilliseconds(-5), signTo.AddMilliseconds(5));
    }

    [Fact] // AM-22-AC2: the same offline-marked request on a shared-device session (after an online signing) is 403 signature_offline_shared_device
    public async Task AM22_AC2_GivenSharedDevice_WhenOfflineMarked_Then403()
    {
        var x = await OrgAsync(fx, "am22-shared");
        Now = Day16(8);
        var kim = await SharedSignerAsync(fx, x, "Kim");
        var r1 = await SlottedAsync(kim.Client, x, "CA-1");
        var r2 = await SlottedAsync(kim.Client, x, "CA-2");
        Now = Day16(8, 40);
        await SignOkAsync(fx, kim, r1, 1);
        Now = Day16(9, 10);
        await R9Calc.RefusedAsync(await SignAsync(fx, kim, r2, 1, offline: true, clientTime: Day16(8, 58)), 403, OfflineShared, null, "shared device offline");
    }

    [Fact] // AM-22-AC3: B submits A's operation id for B's own record: processed on B's data only (a new B signature, not A's); A's signature id answers 404 for B
    public async Task AM22_AC3_GivenOtherOrganizationSameOperationId_WhenSubmitted_ThenOwnDataOnly()
    {
        var a = await OrgAsync(fx, "am22-ac3a");
        Now = Day16(8);
        var dana = await SignerAsync(fx, a, "Dana");
        var ra = await SlottedAsync(dana.Client, a);
        var op = Guid.NewGuid().ToString();
        Now = Day16(8, 40);
        var aSig = R9Calc.Id(await R9Calc.OkAsync(await SignAsync(fx, dana, ra, 1, op: op), "A signs"));
        var b = await OrgAsync(fx, "am22-ac3b");
        Now = Day16(9);
        var bert = await SignerAsync(fx, b, "Bert");
        var rb = await SlottedAsync(bert.Client, b);
        var bSig = R9Calc.Id(await R9Calc.OkAsync(await SignAsync(fx, bert, rb, 1, op: op), "B signs with A's operation id"));
        Assert.NotEqual(aSig, bSig);
        Assert.Equal(1L, await SigCountAsync(fx, b.Org, rb));
        Assert.Equal(HttpStatusCode.NotFound, (await AsSignedRecAsync(b.AdminA, aSig)).StatusCode);
    }
}
