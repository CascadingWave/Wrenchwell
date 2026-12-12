using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6 isolation (QA H27, red first; spec 2.2 and 10 Isolation row; the Run 6 isolation-coverage scan reads the Run14 folder, F1311):
/// the new tenant table app.qualification_status_history (M248, H26) under FORCE RLS, append-only (no UPDATE, no DELETE as the application
/// role), and the new qualification routes (suspend, reinstate, status-history, certification-as-at): a foreign or unknown id answers one 404
/// body, each paired with NC1_ (Alpha's own person, 200) and NC2_ (Bravo on its own qualification, 200). The transition rules of M246 are
/// pinned through the service (QualificationService.SuspendAsync and ReinstateAsync by name): revoked is terminal, suspended returns to valid,
/// any change by a non-person is refused.
/// </summary>
public sealed class CertificationIsolationTests(TestDatabase fx)
{
    private sealed record Iw(W W, R2Pack.Person Hannah, R2Pack.Person Dana, Guid Q);

    private async Task<Iw> WorldAsync6(string key)
    {
        var w = await WorldAsync(fx, "6i" + key, T(Date(6, 10), 9));
        var hannah = await HannahAsync(fx, w);
        var dana = await TechAsync(fx, w, "DanaW");
        var q = await CertOkAsync(fx, w.Org, hannah.Client, dana.Id, TypeII, "T2-00417", Date(2, 3, -2));
        return new Iw(w, hannah, dana, q);
    }

    [Fact] // spec 2.2: Bravo's application role sees no Alpha history rows (FORCE RLS); the rows cannot be updated or deleted as the application role (append-only)
    public async Task ISO_GivenHistoryRows_WhenReadByBravoOrChanged_ThenHiddenAndAppendOnly()
    {
        var a = await WorldAsync6("h1");
        await R9Calc.OkAsync(await SuspendAsync(a.Hannah.Client, a.Q, Date(6, 9), "Program notice received"), "suspend");
        var bravo = await BravoAsync(fx, "ih1");
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.qualification_status_history WHERE qualification_id = @q", ("q", a.Q)));
        Assert.True(await fx.CountAsync(a.W.Org, "SELECT count(*) FROM app.qualification_status_history WHERE qualification_id = @q", ("q", a.Q)) >= 2);
        foreach (var sql in new[] { "UPDATE app.qualification_status_history SET reason = 'changed by QA' WHERE qualification_id = @q", "DELETE FROM app.qualification_status_history WHERE qualification_id = @q" })
            Assert.NotNull(await Record.ExceptionAsync(() => fx.AsAppAsync(a.W.Org, c => Sql.ExecAsync(c, sql, ("q", a.Q)), commit: true)));
        var forced = await fx.AsAppAsync(a.W.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.qualification_status_history'::regclass"));
        Assert.Equal("true", forced);
    }

    [Fact] // spec 6: suspend, reinstate, status-history and certification-as-at on Alpha ids by Bravo answer the unknown 404 body
    public async Task ISO_GivenAlphaQualification_WhenBravoCallsNewRoutes_ThenSame404()
    {
        var a = await WorldAsync6("r1");
        var bravo = await BravoAsync(fx, "ir1");
        await SameNotFoundAsync(() => SuspendAsync(bravo.AdminA, Guid.CreateVersion7(), Date(6, 9), "Program notice received"), () => SuspendAsync(bravo.AdminA, a.Q, Date(6, 9), "Program notice received"), "suspend");
        await SameNotFoundAsync(() => ReinstateAsync(bravo.AdminA, Guid.CreateVersion7(), Date(6, 9), "Program lifted it"), () => ReinstateAsync(bravo.AdminA, a.Q, Date(6, 9), "Program lifted it"), "reinstate");
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync(StatusHistoryPath(Guid.CreateVersion7())), () => bravo.AdminA.GetAsync(StatusHistoryPath(a.Q)), "status-history");
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync(AsAtPath(Guid.CreateVersion7(), Date(6, 1), bravo.South)), () => bravo.AdminA.GetAsync(AsAtPath(a.Dana.Id, Date(6, 1), bravo.South)), "certification-as-at");
        Assert.Equal("valid", await QualStatusDbAsync(fx, a.W.Org, a.Q));
    }

    [Fact] // NC1_ (control): Alpha's Hannah suspends, reads the history and the as-at stamp of her own organization's person (200)
    public async Task NC1_GivenAlphaPerson_WhenNewRoutesCalled_ThenServed()
    {
        var a = await WorldAsync6("n1");
        await R9Calc.OkAsync(await SuspendAsync(a.Hannah.Client, a.Q, Date(6, 9), "Program notice received"), "suspend");
        await R9Calc.OkAsync(await a.Hannah.Client.GetAsync(StatusHistoryPath(a.Q)), "status-history");
        await R9Calc.OkAsync(await a.Hannah.Client.GetAsync(AsAtPath(a.Dana.Id, Date(6, 1), a.W.Plant1)), "certification-as-at");
        Assert.True(await fx.CountAsync(a.W.Org, $"SELECT count(*) FROM app.{"qualification_status_history"} WHERE qualification_id = @q", ("q", a.Q)) >= 2,
            "NC1_: the owner organization sees its own qualification_status_history rows");
    }

    [Fact] // NC2_ (control): Bravo's administrator on its own qualification_status_history (200)
    public async Task NC2_GivenBravoOwnQualification_WhenNewRoutesCalled_ThenServed()
    {
        var b = await WorldAsync6("n2b");
        Assert.Equal(HttpStatusCode.OK, (await b.Hannah.Client.GetAsync(StatusHistoryPath(b.Q))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SuspendAsync(b.Hannah.Client, b.Q, Date(6, 9), "Program notice received")).StatusCode);
        Assert.True(await fx.CountAsync(b.W.Org, $"SELECT count(*) FROM app.{"qualification_status_history"} WHERE qualification_id = @q", ("q", b.Q)) >= 2,
            "NC2_: Bravo sees its own qualification_status_history rows");
    }

    [Fact] // M246 transitions through the service (Developer request): suspending a revoked qualification is refused, reinstating a suspended one is allowed, suspending a suspended one is refused; a rule, AI or API source changing a status is refused 403 regulated_action_person_only
    // H28 (disclosed test edit): a person's source is "ui" (the audit_event source CHECK refuses "web", 23514)
    public async Task SVC_GivenTransitions_WhenCalledThroughService_ThenRulesHold()
    {
        var a = await WorldAsync6("t1");
        var body = new { effectiveOn = Ds(Date(6, 9)), reason = "Program notice received" };
        var first = await R12Rec.InvokeAsync(a.W.Org, ActorKind.User, a.Hannah.Id, "ui", "QualificationService", "SuspendAsync", body, [a.Q]);
        Assert.True(first is null, $"suspend a valid one as a person: {R12Rec.Show(first)}");
        var again = await R12Rec.InvokeAsync(a.W.Org, ActorKind.User, a.Hannah.Id, "ui", "QualificationService", "SuspendAsync", body, [a.Q]);
        Assert.True(again is CodedException { Status: 409 } c1 && c1.Code == StatusConflict, $"suspend a suspended one: {R12Rec.Show(again)}");
        Assert.Null(await R12Rec.InvokeAsync(a.W.Org, ActorKind.User, a.Hannah.Id, "ui", "QualificationService", "ReinstateAsync", new { effectiveOn = Ds(Date(6, 10)), reason = "Program lifted the suspension" }, [a.Q]));
        Assert.Equal("valid", await QualStatusDbAsync(fx, a.W.Org, a.Q));
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.ServiceAccount, "api") })
        {
            var ex = await R12Rec.InvokeAsync(a.W.Org, kind, Guid.CreateVersion7(), source, "QualificationService", "SuspendAsync", body, [a.Q]);
            Assert.True(Is403(ex, PersonOnly), $"{kind}/{source} suspending is person-only: {R12Rec.Show(ex)}");
        }

        Assert.Equal("valid", await QualStatusDbAsync(fx, a.W.Org, a.Q));
        await R9Calc.OkAsync(await RevokeAsync(a.Hannah.Client, a.Q), "revoke");
        var revoked = await R12Rec.InvokeAsync(a.W.Org, ActorKind.User, a.Hannah.Id, "ui", "QualificationService", "SuspendAsync", body, [a.Q]);
        Assert.True(revoked is CodedException { Status: 409 } c2 && c2.Code == StatusConflict, $"suspend a revoked one: {R12Rec.Show(revoked)}");
        var reinstate = await R12Rec.InvokeAsync(a.W.Org, ActorKind.User, a.Hannah.Id, "ui", "QualificationService", "ReinstateAsync", body, [a.Q]);
        Assert.True(reinstate is CodedException { Status: 409 }, $"reinstate a revoked one: {R12Rec.Show(reinstate)}");
        Assert.Equal("revoked", await QualStatusDbAsync(fx, a.W.Org, a.Q));
    }
}
