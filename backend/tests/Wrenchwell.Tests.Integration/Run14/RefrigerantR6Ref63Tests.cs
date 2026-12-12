using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-63 (QA H27, red first): the apprentice and the supervising certified technician on the pack-own transaction (Z5:
/// supervisorUserId in the post, supervisor_cert and stamp_flags on the row): saved, flagged and listed, never refused; the supervisor's
/// standing as at that day; a person with a certified type is not an apprentice; foreign supervisors and replay. The layout half of AC5
/// (supervisor optional, supervisor_cert immutable) is structural (Run14RoundR6Tests).
/// </summary>
public sealed class RefrigerantR6Ref63Tests(TestDatabase fx)
{
    private sealed record Ap(LW L, R2Pack.Person Hannah, R2Pack.Person Tom, R2Pack.Person Dana, Guid DanaTypeII);

    private async Task<Ap> ApprenticeWorldAsync(string key)
    {
        var l = await LeakWorldAsync(fx, "6" + key);
        var hannah = await HannahAsync(fx, l.W);
        var tom = await TechAsync(fx, l.W, "TomK");
        await CertOkAsync(fx, l.Org, hannah.Client, tom.Id, Apprentice, null, Date(1, 5, -1));
        var dana = await TechAsync(fx, l.W, "DanaW");
        var q = await CertOkAsync(fx, l.Org, hannah.Client, dana.Id, TypeII, "T2-00417", Date(2, 3, -2));
        Now = T(Date(7, 9), 9);
        return new Ap(l, hannah, tom, dana, q);
    }

    private static Task<HttpResponseMessage> TomPostsAsync(Ap a, Guid? supervisor, string? op = null, int hour = 10) =>
        PostStampedAsync(a.Tom.Client, StampedBody(a.L, T(Date(7, 9), hour), a.Tom.Id, supervisor), op: op);

    /// <summary>Z5: supervisor_cert holds the supervisor's person object {user_id, name, certs} (or a stamp carrying "supervisor"); else the performer stamp's "supervisor".</summary>
    private static System.Text.Json.Nodes.JsonObject? SupervisorPerson(System.Text.Json.Nodes.JsonObject? sup, System.Text.Json.Nodes.JsonObject? perf) =>
        sup?["certs"] is not null ? sup : sup?["supervisor"] as System.Text.Json.Nodes.JsonObject ?? perf?["supervisor"] as System.Text.Json.Nodes.JsonObject;

    [Fact] // REF-63-AC1 (source acceptance): Tom (only Apprentice) posts 4 lb 8 oz with no supervisor: saved, role apprentice, flag apprentice_no_supervisor, a stampWarnings entry
    public async Task REF63_AC1_GivenApprenticeWithoutSupervisor_WhenPosted_ThenSavedFlaggedWarned()
    {
        var a = await ApprenticeWorldAsync("63a1");
        var ans = await R12Rec.CreatedAsync(await PostStampedAsync(a.Tom.Client, StampedBody(a.L, T(Date(7, 9), 10), a.Tom.Id, lb: "4.5000")), "Tom posts 4 lb 8 oz");
        var (p, sup, flags) = await TxStampAsync(fx, a.L.Org, TxId(ans));
        Assert.Equal("apprentice", R9Calc.S(p, "role"));
        Assert.Contains(NoSupervisor, flags, StringComparison.Ordinal);
        Assert.DoesNotContain(NoCert, flags, StringComparison.Ordinal); // spec 2.6: the apprentice rules replace no_certification
        Assert.Null(sup);
        Assert.Contains(NoSupervisor, StampWarnings(ans));
    }

    [Fact] // REF-63-AC2: Tom names Dana (Type II active on 2027-07-09): supervisor Dana and supervisor_cert Type II with number and status active as-at 2027-07-09, no flags; a later revocation of Dana's Type II changes nothing
    public async Task REF63_AC2_GivenCertifiedSupervisor_WhenPosted_ThenSupervisorStampedAsThatDay()
    {
        var a = await ApprenticeWorldAsync("63a2");
        var tx = TxId(await R12Rec.CreatedAsync(await TomPostsAsync(a, a.Dana.Id), "Tom names Dana"));
        var before = await TxStampAsync(fx, a.L.Org, tx);
        Assert.Equal(a.Dana.Id.ToString(), await TxColumnAsync(fx, a.L.Org, tx, "supervisor_user_id"));
        var person = SupervisorPerson(before.Supervisor, before.Performer);
        Assert.Equal(a.Dana.Id.ToString(), R9Calc.S(person, "user_id"));
        Assert.Equal(Ds(Date(7, 9)), R9Calc.S(before.Supervisor, "as_of") ?? R9Calc.S(before.Performer, "as_of"));
        var cert = (person?["certs"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(c => R9Calc.S(c, "type") == TypeII);
        Assert.True(cert is not null, $"Z5: the supervisor stamp lists Dana's Type II: {before.Supervisor?.ToJsonString()} {before.Performer?.ToJsonString()}");
        Assert.Equal(["T2-00417", "active"], new[] { R9Calc.S(cert, "number"), R9Calc.S(cert, "status") });
        Assert.DoesNotContain("supervisor_", before.Flags, StringComparison.Ordinal);
        Assert.DoesNotContain(NoSupervisor, before.Flags, StringComparison.Ordinal);
        Now = T(Date(7, 20), 9);
        await R9Calc.OkAsync(await RevokeAsync(a.Hannah.Client, a.DanaTypeII), "revoke Dana later");
        var after = await TxStampAsync(fx, a.L.Org, tx);
        Assert.Equal(before.Supervisor?.ToJsonString(), after.Supervisor?.ToJsonString());
        Assert.Equal(before.Flags, after.Flags);
    }

    [Fact] // REF-63-AC3: Tom naming Marcus (no certification) is saved with supervisor_not_certified; naming himself is saved with supervisor_is_performer
    public async Task REF63_AC3_GivenUncertifiedOrSelfSupervisor_WhenPosted_ThenSavedAndFlagged()
    {
        var a = await ApprenticeWorldAsync("63a3");
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        var t1 = TxId(await R12Rec.CreatedAsync(await TomPostsAsync(a, marcus.Id, hour: 10), "Tom names Marcus"));
        var t2 = TxId(await R12Rec.CreatedAsync(await TomPostsAsync(a, a.Tom.Id, hour: 11), "Tom names himself"));
        Assert.Contains(SupervisorNotCertified, (await TxStampAsync(fx, a.L.Org, t1)).Flags, StringComparison.Ordinal);
        Assert.Contains(SupervisorIsPerformer, (await TxStampAsync(fx, a.L.Org, t2)).Flags, StringComparison.Ordinal);
    }

    [Fact] // REF-63-AC4: Lena holds Apprentice and an active Type I: her post without a supervisor has role certified and no apprentice flag
    public async Task REF63_AC4_GivenApprenticeAndCertified_WhenPosted_ThenCertifiedRole()
    {
        var a = await ApprenticeWorldAsync("63a4");
        var lena = await TechAsync(fx, a.L.W, "Lena");
        await CertOkAsync(fx, a.L.Org, a.Hannah.Client, lena.Id, Apprentice, null, Date(1, 5, -1));
        await CertOkAsync(fx, a.L.Org, a.Hannah.Client, lena.Id, TypeI, "T1-00444", Date(1, 5, -1));
        var tx = TxId(await R12Rec.CreatedAsync(await PostStampedAsync(lena.Client, StampedBody(a.L, T(Date(7, 9), 10), lena.Id)), "Lena posts"));
        var (p, _, flags) = await TxStampAsync(fx, a.L.Org, tx);
        Assert.Equal("certified", R9Calc.S(p, "role"));
        Assert.DoesNotContain("apprentice_", flags, StringComparison.Ordinal);
        Assert.DoesNotContain("supervisor_", flags, StringComparison.Ordinal);
    }

    [Fact] // REF-63-AC5: Tom naming the Bravo user Zoe is the unknown 404 with nothing saved; OP-12 five times naming Dana gives one row and one stamp; NC1 naming Dana (201, the first of the five), NC2 omitting the supervisor (saved with the flag, AC1)
    public async Task REF63_AC5_GivenForeignSupervisorAndReplay_WhenPosted_ThenHiddenAndOneRow()
    {
        var a = await ApprenticeWorldAsync("63a5");
        var bravo = await BravoWorldAsync(fx, "63a5");
        var zoe = await TechAsync(fx, bravo, "Zoe");
        await SameNotFoundAsync(() => TomPostsAsync(a, Guid.CreateVersion7()), () => TomPostsAsync(a, zoe.Id), "a Bravo supervisor");
        Assert.Equal(0L, await TxCountAsync(fx, a.L.Org, a.L.A));
        var op = Guid.NewGuid().ToString();
        var first = TxId(await R12Rec.CreatedAsync(await TomPostsAsync(a, a.Dana.Id, op), "NC1: OP-12 naming Dana"));
        for (var i = 0; i < 4; i++) Assert.Equal(first, TxId(await R9Calc.OkAsync(await TomPostsAsync(a, a.Dana.Id, op), "a replay of OP-12")));
        Assert.Equal(1L, await TxCountAsync(fx, a.L.Org, a.L.A));
        Assert.NotNull((await TxStampAsync(fx, a.L.Org, first)).Supervisor ?? (await TxStampAsync(fx, a.L.Org, first)).Performer);
    }
}
