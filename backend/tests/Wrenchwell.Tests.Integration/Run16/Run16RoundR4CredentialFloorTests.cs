using System.Net;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-26 (Run 15 below-the-bar note 5; ruling RS-R16-26; grounding correction SA-R16-17): the two-person floor of a credential reset
/// is guarded at apply time by the service, not only by the creator's target_is_signer flag. CredentialRequestService.ApplyAsync begins with
/// EnsureTwoPersonFloorAsync: when the decider is the requester and the <c>single</c> PARAMETER is false (row.SingleAdministrator is set only inside
/// ApplyAsync, :371/:387), the target is re-derived with SigningHolders.IsSignerAsync (Run 16 R3, the one signer definition) and a signing_unlock is
/// always a signer; a signer answers 409 second_administrator_required with ONE identity.credentialreset.refused row (own unit, required) naming
/// the request and the code, and nothing is applied. The M291 NOT VALID CHECK (ck_credential_reset_request_unlock_signer) is the database
/// backstop (Run16RoundR4CredentialRequestConstraintTests).
/// Test seam (AC1): the "derivation bug" is a pending row inserted by the harness (owner) with target_is_signer FALSE for Lena (= Dana, a
/// pack_records.sign holder), requested by Rhea (administrator A). Through the routes ApproveAsync already refuses any requester (:240, green
/// today), and the create path re-derives the same answer, so the service guard is reached only through ApplyAsync itself: the seam invokes the
/// private ApplyAsync by reflection in a unit of work of Alpha as Rhea (parameters filled by type: the row, the target AppUser, decidedBy = Rhea,
/// single = false, the DB time, no address). Red first: the seam applies today (status applied, decided_by = requester, Dana's factor reset);
/// the route pin is green.
/// </summary>
public sealed class Run16RoundR4CredentialFloorTests(TestDatabase fx)
{
    private Task<long> RefusedWithCodeAsync(Guid org, Guid request, string code) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')
            AND new_value::text LIKE '%' || @c || '%'
            """, ("a", ReqRefused), ("r", request), ("t", request.ToString()), ("c", code));

    /// <summary>The seam row: a pending request about <paramref name="target"/> requested by <paramref name="by"/> stored with target_is_signer FALSE.</summary>
    private async Task<Guid> MisflaggedAsync(Guid org, Guid target, Guid by, string kind = SecondFactorReset)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.credential_reset_request (org_id, id, target_user_id, kind, reason, requested_by, target_is_signer, expires_at, created_by, updated_by)
            VALUES (@o, @i, @t, @k, 'Phone with the authenticator was lost on site (QA)', @b, false, now() + interval '72 hours', @b, @b)
            """, ("o", org), ("i", id), ("t", target), ("k", kind), ("b", by));
        return id;
    }

    /// <summary>
    /// The seam: CredentialRequestService.ApplyAsync (private) run in a unit of work of <paramref name="org"/> as the person <paramref name="decidedBy"/>
    /// (source ui), deciding <paramref name="request"/> with single = <paramref name="single"/>. The exception thrown (unwrapped), or null.
    /// </summary>
    private static async Task<Exception?> ApplyDirectAsync(Guid org, Guid decidedBy, Guid request, bool single = false)
    {
        var m = typeof(CredentialRequestService).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(x => x.Name == "ApplyAsync").OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        Assert.True(m is not null, "CredentialRequestService.ApplyAsync exists (the apply step every decision path runs)");
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.User;
            actor.ActorId = decidedBy;
            actor.ActorName = "QA Rhea Voss";
            actor.Source = "ui"; // F1860: an allowed audit source (the seam used "web", refused by audit_event_source_check)
            var db = sp.GetRequiredService<AppDbContext>();
            var row = await db.Set<CredentialResetRequest>().SingleAsync(r => r.Id == request);
            var user = await db.Set<AppUser>().SingleAsync(u => u.Id == row.TargetUserId);
            var dbNow = await DbClock.NowAsync(db, CancellationToken.None);
            var svc = sp.GetService(typeof(CredentialRequestService)) ?? ActivatorUtilities.CreateInstance(sp, typeof(CredentialRequestService));
            var args = m!.GetParameters().Select(p =>
                p.ParameterType == typeof(CredentialResetRequest) ? row
                : p.ParameterType == typeof(AppUser) ? user
                : p.ParameterType == typeof(Guid) ? decidedBy
                : p.ParameterType == typeof(bool) ? single
                : p.ParameterType == typeof(DateTimeOffset) ? dbNow
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : (object?)null).ToArray();
            await (Task)m.Invoke(svc, args)!;
            return 0;
        }));
        return ex is TargetInvocationException ti ? ti.InnerException : ex;
    }

    /// <summary>A person at South holding a custom role with exactly <paramref name="permissions"/>.</summary>
    private async Task<Guid> PersonWithAsync(R9Calc.Ctx x, string who, params string[] permissions)
    {
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, who + " role", permissions);
        return await fx.CreateUserWithRoleAsync(x.Org, $"{who} {Hex(4)}", $"{who.ToLowerInvariant().Replace(' ', '.')}.{Hex(8)}@{x.O.Org.Code}.test", role, [x.South]);
    }

    [Fact] // FX16-26-AC1 (red first: applied today): the mis-flagged row for Lena (a signer) applied by its requester Rhea with single false: 409 second_administrator_required, one refusal row with the code, still pending with no decider, Lena's factors unchanged, no applied row
    public async Task FX16_26_AC1_GivenMisflaggedRow_WhenRequesterApplies_Then409AndNothingApplied()
    {
        var w = await Part11Async(fx, "r16-r4-cf1");
        Now = Day16(9);
        var id = await MisflaggedAsync(w.X.Org, w.Dana.Id, w.X.AdminAId);
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Dana.Id);

        var ex = await ApplyDirectAsync(w.X.Org, w.X.AdminAId, id);
        Assert.True(R15d.Is(ex, 409, SecondAdminRequired), $"the requester alone cannot apply a signer's reset: {R15d.Show(ex)}");

        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("pending", R9Calc.S(row, "status"));
        Assert.Null(R9Calc.S(row, "decided_by"));
        Assert.Equal(1L, await RefusedWithCodeAsync(w.X.Org, id, SecondAdminRequired));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // FX16-26-AC1 (single administrator, PD12 kept): the same seam with single = true (no second administrator exists) applies and flags the row; the guard only stops single = false
    public async Task FX16_26_AC1_GivenSingleFlag_WhenRequesterApplies_ThenAppliedAndFlagged()
    {
        var w = await Part11Async(fx, "r16-r4-cf1s");
        Now = Day16(9);
        var id = await MisflaggedAsync(w.X.Org, w.Dana.Id, w.X.AdminAId);
        var ex = await ApplyDirectAsync(w.X.Org, w.X.AdminAId, id, single: true);
        Assert.True(ex is null, $"single administrator apply: {R15d.Show(ex)} | {ex?.InnerException?.Message}");
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("applied", R9Calc.S(row, "status"));
        Assert.Equal("true", R9Calc.S(row, "single_administrator"));
        Assert.Equal(0L, await RefusedWithCodeAsync(w.X.Org, id, SecondAdminRequired));
    }

    [Fact] // FX16-26-AC1 (route pin, green today: ApproveAsync refuses any requester): Rhea approving the mis-flagged row through POST /credential-requests/{id}/approve gets 409 second_administrator_required, one refusal row, nothing applied
    public async Task FX16_26_AC1_GivenMisflaggedRow_WhenRequesterApprovesByRoute_Then409()
    {
        var w = await Part11Async(fx, "r16-r4-cf1r");
        Now = Day16(9);
        var id = await MisflaggedAsync(w.X.Org, w.Dana.Id, w.X.AdminAId);
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Dana.Id);
        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminA, id), 409, SecondAdminRequired, null, "Rhea approves her own mis-flagged request");
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(1L, await RefusedWithCodeAsync(w.X.Org, id, SecondAdminRequired));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // FX16-26-AC1 (a real non-signer, control): a row with target_is_signer false about Pablo (work_orders.view only) applied by its requester through the seam is applied (the guard re-derives: not a signer)
    public async Task FX16_26_AC1_GivenTrueNonSigner_WhenRequesterApplies_ThenApplied()
    {
        var w = await Part11Async(fx, "r16-r4-cf1n");
        var pablo = await PersonWithAsync(w.X, "Pablo Ruiz", "work_orders.view");
        Now = Day16(9);
        var id = await MisflaggedAsync(w.X.Org, pablo, w.X.AdminAId, PasswordRecall);
        var ex = await ApplyDirectAsync(w.X.Org, w.X.AdminAId, id);
        Assert.True(ex is null, $"a non-signer is applied by one administrator: {R15d.Show(ex)} | {ex?.InnerException?.Message}");
        Assert.Equal("applied", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(0L, await RefusedWithCodeAsync(w.X.Org, id, SecondAdminRequired));
    }

    [Fact] // FX16-26-AC3 (control, pin): Rhea requests for Pablo (no signing permission) and for Lena (signer): Pablo applied at once, Lena pending; one applied row, for Pablo only
    public async Task FX16_26_AC3_GivenNonSignerAndSigner_WhenRequested_ThenNonSignerAppliedSignerPending()
    {
        var w = await Part11Async(fx, "r16-r4-cf3");
        var pablo = await PersonWithAsync(w.X, "Pablo Ruiz", "work_orders.view");
        Now = Day16(9);
        var forPablo = await RequestOkAsync(w.X.AdminA, pablo, SecondFactorReset, "request about Pablo");
        var forLena = await RequestOkAsync(w.X.AdminA, w.Dana.Id, SecondFactorReset, "request about Lena");
        Assert.Equal("applied", R9Calc.S(forPablo, "status"));
        Assert.Equal("pending", R9Calc.S(forLena, "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, R9Calc.Id(forPablo)));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, R9Calc.Id(forLena)));
        Assert.Equal(1L, await RowsAsync(fx, w.X.Org, ReqApplied));
    }

    [Fact] // FX16-26-AC4 (replay): the seam sent twice: two refusals, one row each, still pending, no apply; Omar's approval sent twice at once: one applied, the other 409 request_not_pending, one applied row
    public async Task FX16_26_AC4_GivenApplyTwice_WhenRun_ThenNoDoubleApply()
    {
        var w = await Part11Async(fx, "r16-r4-cf4r");
        Now = Day16(9);
        var id = await MisflaggedAsync(w.X.Org, w.Dana.Id, w.X.AdminAId);
        Assert.True(R15d.Is(await ApplyDirectAsync(w.X.Org, w.X.AdminAId, id), 409, SecondAdminRequired), "first seam call refused");
        Assert.True(R15d.Is(await ApplyDirectAsync(w.X.Org, w.X.AdminAId, id), 409, SecondAdminRequired), "second seam call refused");
        Assert.Equal(2L, await RefusedWithCodeAsync(w.X.Org, id, SecondAdminRequired));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));

        var results = await Task.WhenAll(ApproveReqAsync(w.X.AdminB, id), ApproveReqAsync(w.X.AdminB, id));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(results.Single(r => !r.IsSuccessStatusCode), 409, NotPending, null, "Omar's second approval at once");
        Assert.Equal("applied", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
    }

    [Fact] // FX16-26-AC4 (isolation with a control): Nadia (Bravo administrator) approving Alpha's request id gets the unknown-id 404 (same body as a random id), nothing written in Alpha; the seam under Bravo's tenant cannot find the row; Omar (Alpha) approves it
    public async Task FX16_26_AC4_GivenBravoAdministrator_WhenApprovingAlphaRequest_Then404()
    {
        var a = await Part11Async(fx, "r16-r4-cf4i");
        var b = await Part11Async(fx, "r16-r4-cf4ib");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(a.X.AdminA, a.Dana.Id, SecondFactorReset));
        var refusedBefore = await RowsAsync(fx, a.X.Org, ReqRefused);
        var random = await R15.NotFoundAsync(await ApproveReqAsync(b.X.AdminA, Guid.CreateVersion7()), "random id");
        Assert.Equal(random, await R15.NotFoundAsync(await ApproveReqAsync(b.X.AdminA, id), "Nadia approves Alpha's request"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, a.X.Org, id), "status"));
        Assert.Equal(refusedBefore, await RowsAsync(fx, a.X.Org, ReqRefused));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.credential_reset_request WHERE id = @i", ("i", id)));
        Assert.Equal(HttpStatusCode.OK, (await ApproveReqAsync(a.X.AdminB, id)).StatusCode);
        Assert.Equal(1L, await ReqAuditAsync(fx, a.X.Org, ReqApplied, id));
    }
}
