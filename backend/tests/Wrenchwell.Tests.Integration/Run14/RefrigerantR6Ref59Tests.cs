using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-59 (QA H27, red first): the certification record on the person: the five types by name, suspend and reinstate, the
/// append-only status history, revoked shown wherever the person is chosen, person-only types, replay, concurrency, rollback and the K4
/// window. Seams in R14R6 (Z1 to Z4). Attached copies are optional for the five types (requires_evidence false, spec 8), so the adds are JSON.
/// </summary>
public sealed class RefrigerantR6Ref59Tests(TestDatabase fx)
{
    private sealed record Cw(W W, R2Pack.Person Hannah, R2Pack.Person Dana, R2Pack.Person Marcus);

    /// <summary>Alpha with the pack on at Plant 1 (the entries' Plant 2), Hannah (administer), Dana and Marcus (technicians); the clock at <paramref name="today"/> 09:00.</summary>
    private async Task<Cw> WorldR6Async(string key, DateOnly? today = null)
    {
        var w = await WorldAsync(fx, "6" + key, T(today ?? Date(6, 10), 9));
        return new Cw(w, await HannahAsync(fx, w), await TechAsync(fx, w, "DanaW"), await TechAsync(fx, w, "MarcusO"));
    }

    private static async Task<string> TextOkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{what}: {(int)res.StatusCode} {text}");
        return text;
    }

    private Task<Guid> TypeIIAsync(Cw c, string number = "T2-00417") => CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Dana.Id, TypeII, number, Date(2, 3, -2));

    [Fact] // REF-59-AC1: Hannah adds Type I (T1-00212, 2024-05-02) and Type II (T2-00417, 2025-02-03, no expiry) for Dana: both valid, two qualification.added rows, two history rows 'added', the panel lists both
    public async Task REF59_AC1_GivenTwoTypes_WhenAdded_ThenBothValidWithHistory()
    {
        var c = await WorldR6Async("59a1");
        var t1 = await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Dana.Id, TypeI, "T1-00212", Date(5, 2, -3));
        var t2 = await TypeIIAsync(c);
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, t1));
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, t2));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.Org, QualAdded, t1));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.Org, QualAdded, t2));
        foreach (var q in new[] { t1, t2 })
        {
            var h = await HistoryDbAsync(fx, c.W.Org, q);
            Assert.True(h.Count == 1 && h[0].StartsWith("added|valid|", StringComparison.Ordinal), $"Z3: one history row 'added' for {q}: {string.Join(" || ", h)}");
        }

        // H28 (disclosed test edit): the panel and the assignment check answer JSON arrays (as built), which R9Calc.OkAsync reads as {}: the text is read
        var panel = await TextOkAsync(await c.Hannah.Client.GetAsync($"{Users}/{c.Dana.Id}/qualifications"), "Dana's panel");
        Assert.Contains(TypeI, panel, StringComparison.Ordinal);
        Assert.Contains(TypeII, panel, StringComparison.Ordinal);
        foreach (var name in FiveTypes) // spec 8: the five types are person-only and require neither expiry nor evidence
        {
            var flags = await fx.AsAppAsync(c.W.Org, x => Sql.ScalarAsync<string>(x, """
                SELECT coalesce((SELECT coalesce(j->>'person_only', 'null') || '|' || coalesce(j->>'requires_expiry', '') || '|' || coalesce(j->>'requires_evidence', '')
                                 FROM (SELECT to_jsonb(t) j FROM app.qualification_type t WHERE lower(btrim(t.name)) = lower(btrim(@n))) z), '')
                """, ("n", name)));
            Assert.Equal("true|false|false", flags);
        }
    }

    [Fact] // REF-59-AC2: suspend effective 2027-05-10 then reinstate effective 2027-05-24: stored valid, suspended, valid; one event each in the same unit as its history row; the history reads in order; the assignment check while suspended reports Type II not held
    public async Task REF59_AC2_GivenActiveTypeII_WhenSuspendedAndReinstated_ThenHistoryAndCheck()
    {
        var c = await WorldR6Async("59a2", Date(5, 12));
        var q = await TypeIIAsync(c);
        await R9Calc.OkAsync(await SuspendAsync(c.Hannah.Client, q, Date(5, 10), "Program notice received"), "suspend");
        Assert.Equal("suspended", await QualStatusDbAsync(fx, c.W.Org, q));
        var check = await TextOkAsync(await c.Hannah.Client.GetAsync($"{Users}/{c.Dana.Id}/qualifications/assignment-check"), "assignment check on 2027-05-12");
        Assert.Contains("suspended", check, StringComparison.OrdinalIgnoreCase);
        var asAt = await AsAtAsync(c.Hannah.Client, c.Dana.Id, Date(5, 12), c.W.Plant1);
        Assert.Equal("suspended", R9Calc.S(CertOf(asAt, TypeII), "status"));

        Now = T(Date(6, 10), 9);
        await R9Calc.OkAsync(await ReinstateAsync(c.Hannah.Client, q, Date(5, 24), "Program lifted the suspension"), "reinstate");
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, q));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.Org, Suspended, q));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.Org, Reinstated, q));
        var h = await HistoryDbAsync(fx, c.W.Org, q);
        Assert.Equal(["added", "suspended", "reinstated"], h.Select(r => r.Split('|')[0]).ToArray()); // spec finding: the entry's "four rows" are three for one qualification
        Assert.Equal([Ds(Date(2, 3, -2)), Ds(Date(5, 10)), Ds(Date(5, 24))], h.Select(r => r.Split('|')[3]).ToArray());
        var api = await HistoryApiAsync(c.Hannah.Client, q);
        Assert.Equal(["added", "suspended", "reinstated"], api.Select(r => R9Calc.S(r, "changeKind")).ToArray());
        var db = await R12Rec.DbNowAsync(fx);
        foreach (var r in api.Skip(1))
            R12Rec.IsDbClock(DateTimeOffset.Parse(R9Calc.S(r, "recordedAt")!, System.Globalization.CultureInfo.InvariantCulture), db, Now, "recordedAt (Z1: the database clock)");
    }

    [Fact] // REF-59-AC3: Marcus's only Type I revoked on 2027-06-01: the people picker and the user list show Marcus "revoked" and Dana's types, with no certificate number anywhere; suspend or reinstate of the revoked one is 409 qualification_status_conflict
    public async Task REF59_AC3_GivenRevoked_WhenPeopleRead_ThenBadgeNoNumbersAnd409()
    {
        var c = await WorldR6Async("59a3", Date(6, 1));
        var planner = await PlannerAsync(fx, c.W);
        await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Dana.Id, TypeI, "T1-00212", Date(5, 2, -3));
        await TypeIIAsync(c);
        var m1 = await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Marcus.Id, TypeI, "T1-00999", Date(1, 10, -1));
        await R9Calc.OkAsync(await RevokeAsync(c.Hannah.Client, m1), "revoke Marcus's Type I");
        Now = T(Date(6, 2), 9);
        // H28 (disclosed test edit): the performer picker is read by a person who may enter the record (pack_records.create or edit at the site, as
        // built since Run 12 R6b F1017); the planner (no pack record verbs) reads the user list
        foreach (var (path, what, who) in new[]
                 {
                     ($"{People}?siteId={c.W.Plant1}&recordType={R14R5.InspectionRecType}", "the performer picker (pack-records/people)", c.Dana), (Users, "the user list", planner),
                 })
        {
            var res = await who.Client.GetAsync(path);
            var body = await res.Content.ReadAsStringAsync();
            Assert.True(res.IsSuccessStatusCode, $"{what}: {(int)res.StatusCode} {body}");
            var rows = R9Calc.Items(JsonNode.Parse(body)).Concat(JsonNode.Parse(body) is JsonArray a ? a.OfType<JsonObject>() : []).ToList();
            JsonObject? Row(Guid id) => rows.FirstOrDefault(r => R9Calc.G(r, "id") == id || R9Calc.G(r, "userId") == id);
            Assert.Equal("revoked", R9Calc.S(Row(c.Marcus.Id)?["certification"], "state"));
            var dana = Row(c.Dana.Id)?["certification"]?["types"]?.ToJsonString() ?? string.Empty;
            Assert.Contains("Type I", dana, StringComparison.Ordinal);
            Assert.Contains("Type II", dana, StringComparison.Ordinal);
            foreach (var n in new[] { "T1-00212", "T2-00417", "T1-00999" }) Assert.DoesNotContain(n, body, StringComparison.Ordinal);
        }

        await Code(await SuspendAsync(c.Hannah.Client, m1, Date(6, 2), "Program notice received"), 409, StatusConflict, "suspend a revoked qualification");
        await Code(await ReinstateAsync(c.Hannah.Client, m1, Date(6, 2), "Program lifted the suspension"), 409, StatusConflict, "reinstate a revoked qualification");
        Assert.Equal("revoked", await QualStatusDbAsync(fx, c.W.Org, m1));
    }

    [Fact] // REF-59-AC4: Omar (no administer) 403; the API source and a rule adding a Type II for Marcus are 403 regulated_action_person_only with identity.qualification.refused in its own unit and nothing created; a Bravo administrator suspending Dana's id gets the unknown 404; NC1 Hannah suspends (200), NC2 Hannah reads the history (200)
    public async Task REF59_AC4_GivenNonPersonsMissingRightAndBravo_WhenActing_ThenRefused()
    {
        var c = await WorldR6Async("59a4");
        var q = await TypeIIAsync(c);
        var omar = await TomasAsync(fx, c.W, "Omar");
        Assert.Equal(HttpStatusCode.Forbidden, (await SuspendAsync(omar.Client, q, Date(6, 9), "Program notice received")).StatusCode);
        var typeII = await RefTypeAsync(fx, c.W.Org, TypeII);
        var before = await fx.CountAsync(c.W.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", c.Marcus.Id));
        foreach (var (kind, source) in new[] { (ActorKind.ServiceAccount, "api"), (ActorKind.Rule, "rule"), (ActorKind.SystemJob, "import_batch"), (ActorKind.Ai, "ai") })
        {
            var seq = await R12Rec.SeqAsync(fx, c.W.Org);
            var ex = await R12Rec.InvokeAsync(c.W.Org, kind, Guid.CreateVersion7(), source, "QualificationService", "AddAsync", CertBody(typeII, "T2-77777", Date(2, 3, -2)), [c.Marcus.Id]);
            Assert.True(Is403(ex, PersonOnly), $"{kind}/{source} adding a person-only type is 403 {PersonOnly}: {R12Rec.Show(ex)}");
            var rows = await R12Rec.AuditSinceAsync(fx, c.W.Org, seq);
            Assert.True(rows.Count(r => r.StartsWith(QualRefused + "|", StringComparison.Ordinal)) == 1, $"{kind}: one {QualRefused} row in its own unit: {string.Join(" || ", rows)}");
        }

        Assert.Equal(before, await fx.CountAsync(c.W.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", c.Marcus.Id)));
        var bravo = await BravoAsync(fx, "59a4");
        await SameNotFoundAsync(() => SuspendAsync(bravo.AdminA, Guid.CreateVersion7(), Date(6, 9), "Program notice received"),
            () => SuspendAsync(bravo.AdminA, q, Date(6, 9), "Program notice received"), "Bravo suspends Alpha's qualification");
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, q));
        await R9Calc.OkAsync(await SuspendAsync(c.Hannah.Client, q, Date(6, 9), "Program notice received"), "NC1: Hannah suspends");
        await R9Calc.OkAsync(await c.Hannah.Client.GetAsync(StatusHistoryPath(q)), "NC2: Hannah reads the history");
    }

    [Fact] // REF-59-AC5: the same suspend with OP-1 five times answers the first body with one history row and one audit row; two administrators suspending the same active qualification at once: one 200, one 409; a failing audit writer rolls back the status and its history row
    public async Task REF59_AC5_GivenReplayRaceAndFailingAudit_WhenSuspended_ThenOneAndRollback()
    {
        var c = await WorldR6Async("59a5");
        var q = await TypeIIAsync(c);
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await SuspendAsync(c.Hannah.Client, q, Date(6, 9), "Program notice received", op), "the first suspend");
        for (var i = 0; i < 4; i++)
            Assert.Equal(R9Calc.S(first, "status"), R9Calc.S(await R9Calc.OkAsync(await SuspendAsync(c.Hannah.Client, q, Date(6, 9), "Program notice received", op), "a replay"), "status"));
        Assert.Equal(1, (await HistoryDbAsync(fx, c.W.Org, q)).Count(r => r.StartsWith("suspended|", StringComparison.Ordinal)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.Org, Suspended, q));

        var q2 = await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Marcus.Id, TypeI, "T1-00500", Date(5, 2, -3));
        var hugo = await HannahAsync(fx, c.W, "Hugo");
        var both = await Task.WhenAll(SuspendAsync(c.Hannah.Client, q2, Date(6, 9), "Program notice received"), SuspendAsync(hugo.Client, q2, Date(6, 9), "Program notice, second desk"));
        Assert.Equal([200, 409], both.Select(r => (int)r.StatusCode).Order().ToArray());
        Assert.Contains(StatusConflict, await both.First(r => (int)r.StatusCode == 409).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, (await HistoryDbAsync(fx, c.W.Org, q2)).Count(r => r.StartsWith("suspended|", StringComparison.Ordinal)));

        var q3 = await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Marcus.Id, TypeIII, "T3-00600", Date(5, 2, -3));
        var res = await R9Calc.WithAuditRefusedAsync(fx, c.W.Org, Suspended, () => SuspendAsync(c.Hannah.Client, q3, Date(6, 9), "Program notice received"));
        Assert.False(res.IsSuccessStatusCode, $"the suspend fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, q3));
        Assert.DoesNotContain(await HistoryDbAsync(fx, c.W.Org, q3), r => r.StartsWith("suspended|", StringComparison.Ordinal));
    }

    [Fact] // REF-59-AC6: today 2027-06-10: suspend effective 2027-06-15 is 422; ended_on 2024-01-01 (before issue) is 422 ended_on_out_of_range; ended_on 2027-06-09 with a reason is saved; a suspension effective 2027-06-01 without a reason is 422, with one it is saved and its history row shows effective 2027-06-01 recorded by the database clock
    public async Task REF59_AC6_GivenDates_WhenSuspendedAndEnded_ThenWindowAndBackdating()
    {
        var c = await WorldR6Async("59a6");
        var t1 = await CertOkAsync(fx, c.W.Org, c.Hannah.Client, c.Dana.Id, TypeI, "T1-00212", Date(5, 2, -3));
        var t2 = await TypeIIAsync(c);
        var future = await SuspendAsync(c.Hannah.Client, t2, Date(6, 15), "Program notice received");
        Assert.Equal(422, (int)future.StatusCode);
        await Code(await R4P.EndAsync(c.Hannah.Client, t1, Ds(Date(1, 1, -3)), "Left the company"), 422, EndedOutOfRange, "ended_on before the issue date (K4)");
        await Code(await R4P.EndAsync(c.Hannah.Client, t1, Ds(Date(6, 12)), "Left the company"), 422, EndedOutOfRange, "ended_on after today plus one day (K4)");
        await R9Calc.OkAsync(await R4P.EndAsync(c.Hannah.Client, t1, Ds(Date(6, 9)), "Left the company"), "ended_on 2027-06-09 inside the window");
        Assert.Equal(422, (int)(await SuspendAsync(c.Hannah.Client, t2, Date(6, 1), null)).StatusCode);
        Assert.Equal(422, (int)(await SuspendAsync(c.Hannah.Client, t2, Date(6, 1), "short")).StatusCode); // reason 10 to 500
        Assert.Equal("valid", await QualStatusDbAsync(fx, c.W.Org, t2));
        await R9Calc.OkAsync(await SuspendAsync(c.Hannah.Client, t2, Date(6, 1), "Program notice received late by post"), "the back-dated suspension with a reason");
        var row = (await HistoryDbAsync(fx, c.W.Org, t2)).Last().Split('|');
        Assert.Equal(["suspended", Ds(Date(6, 1))], new[] { row[0], row[3] });
        var api = (await HistoryApiAsync(c.Hannah.Client, t2)).Last();
        R12Rec.IsDbClock(DateTimeOffset.Parse(R9Calc.S(api, "recordedAt")!, System.Globalization.CultureInfo.InvariantCulture), await R12Rec.DbNowAsync(fx), Now,
            "recordedAt of the back-dated row");
    }
}
