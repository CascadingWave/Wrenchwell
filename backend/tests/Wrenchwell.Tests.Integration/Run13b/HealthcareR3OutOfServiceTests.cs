using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-50 (life-safety regulated clocks keep running out of service; return to service lists every overdue regulated item AND an
/// open impairment and asks a recorded reason of 10 to 1000 characters, warn never block, RS-7; retire needs a recorded decision per open
/// clock; licensee-defined classes such as a generator get the guards through the life-safety flag's class_config_fallback, HR17). Red first:
/// the class data, the fallback and the open-clock option (list_open) do not exist before R3. The regulated-PM half of HCF-50-AC1 and AC3 is
/// the generic FLT-42 / REF-58 behaviour (pinned there); PD1 (regulated PM instances never follow an asset out of service) is Run 12.
/// CONTRACT: K9 of HR3 (overdueRegulated items gain state; an OPEN regulated impairment clock is listed with state "open"; refId the clock id
/// or the impairment id; 409 overdue_regulated_reason_required under 10 characters; the reason is in the asset.status_changed audit; retire
/// 409 retire_blocked {blockers[{kind clock, id, label}]} until each blocker has a decision).
/// </summary>
public sealed class HealthcareR3OutOfServiceTests(TestDatabase fx)
{
    private sealed record G(IW I, Guid G7, Guid Impairment, Guid Clock);

    /// <summary>G-7: a licensee-defined "Emergency generator" class (no pack_config) with the life-safety flag (unless <paramref name="flag"/> is false), an impairment open since 08:00 and the asset out of service at 14:00 (hour 6).</summary>
    private async Task<G> GeneratorAsync(string key, bool flag = true, string? packClass = null)
    {
        var i = await ImpWorldAsync(fx, key, At(6, 15, 7));
        var cls = packClass is null ? await fx.ClassAsync(i.Org, "Emergency generator " + Hex(4)) : await ClassAsync(fx, i.W, packClass);
        var g7 = R9Calc.Id(await Wrenchwell.Tests.Integration.Run12.R12Rec.CreatedAsync(await CreateAssetAsync(i.Admin, AssetBody(cls, i.Level3, "G-7")), "create G-7"));
        if (flag) await R9Calc.OkAsync(await FlagAsync(i.Admin, g7), "the life-safety flag on G-7");
        // QA self-correction: an impairment names a life-safety system only (422 not-life-safety-system as built), so an unflagged control opens none
        Now = At(6, 15, 8, 2);
        var imp = flag ? await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8), asset: g7)) : Guid.Empty;
        Now = At(6, 15, 14);
        await R9Calc.OkAsync(await OutOfServiceAsync(fx, i, g7), "G-7 out of service");
        var clock = flag ? (await ClockAsync(fx, i.Org, imp)).Id : Guid.Empty;
        return new G(i, g7, imp, clock);
    }

    private static bool NamesImpairment(System.Text.Json.Nodes.JsonObject item, G g) =>
        R9Calc.S(item, "refId") == g.Clock.ToString() || R9Calc.S(item, "refId") == g.Impairment.ToString();

    [Fact] // HCF-50-AC1: G-7 (licensee class, life-safety flag) out of service with impairment IMP-12 open at hour 6: the return dialog lists the impairment with state open; a 9-character reason is 409 overdue_regulated_reason_required; a 24-character reason returns it with the reason in the audit
    public async Task HCF50_AC1_GivenOpenImpairment_WhenReturning_ThenListedAndReasonRequired()
    {
        var g = await GeneratorAsync("50a1");
        var items = await OverdueListAsync(g.I.Admin, g.G7);
        var hit = items.SingleOrDefault(x => NamesImpairment(x, g));
        Assert.True(hit is not null, "the open impairment is listed at return: " + string.Join(" || ", items.Select(x => x.ToJsonString())));
        Assert.Equal("open", R9Calc.S(hit, "state"));

        await R9Calc.RefusedAsync(await ReturnAsync(g.I.Admin, g.G7, "Too short"), 409, ReasonRequired, null, "a 9-character reason");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, g.I.Org, g.G7));
        await R9Calc.RefusedAsync(await ReturnAsync(g.I.Admin, g.G7, null), 409, ReasonRequired, null, "no reason");
        const string Reason = "Fire watch on the riser"; // 23 characters plus the period below: 24
        await R9Calc.OkAsync(await ReturnAsync(g.I.Admin, g.G7, Reason + "."), "a 24-character reason");
        Assert.Equal("in_service", await AssetStatusAsync(fx, g.I.Org, g.G7));
        Assert.Contains(Reason, await R5.AuditTextAsync(fx, g.I.Org, "asset.status_changed", g.G7), StringComparison.Ordinal);
        Assert.Equal("running", (await ClockAsync(fx, g.I.Org, g.Impairment)).Status); // warn, never block (RS-7); the clock is the impairment's
    }

    [Fact] // HCF-50-AC1 (boundaries): exactly 10 characters is accepted; 1001 characters is 409 (reason_max 1000)
    public async Task HCF50_AC1_GivenReasonBoundaries_WhenReturning_ThenTenToThousand()
    {
        var g = await GeneratorAsync("50a1b");
        await R9Calc.RefusedAsync(await ReturnAsync(g.I.Admin, g.G7, new string('r', 1001)), 409, ReasonRequired, null, "1001 characters");
        await R9Calc.OkAsync(await ReturnAsync(g.I.Admin, g.G7, "Ten chars."), "exactly 10 characters");
    }

    [Fact] // HCF-50-AC1 (pack class): an asset of the pack class Emergency power source gets the same return guard from its own pack_config (no fallback needed)
    public async Task HCF50_AC1_GivenPackClass_WhenReturning_ThenSameGuard()
    {
        var g = await GeneratorAsync("50a1p", packClass: PowerClass);
        Assert.Contains(await OverdueListAsync(g.I.Admin, g.G7), x => NamesImpairment(x, g));
        await R9Calc.RefusedAsync(await ReturnAsync(g.I.Admin, g.G7, "Too short"), 409, ReasonRequired, null, "a 9-character reason on the pack class");
    }

    [Fact] // HCF-50-AC1 (negative control): a licensee generator WITHOUT the life-safety flag has no fallback: it returns with no reason and its list is empty
    public async Task HCF50_AC1_GivenNoFlag_WhenReturning_ThenNoGuard()
    {
        var g = await GeneratorAsync("50a1n", flag: false);
        Assert.Empty(await OverdueListAsync(g.I.Admin, g.G7));
        await R9Calc.OkAsync(await ReturnAsync(g.I.Admin, g.G7, null), "an unflagged licensee asset returns as before");
    }

    [Fact] // HCF-50-AC2 (source acceptance): G-7 going out of service neither pauses nor suspends the impairment clock (no pause event on the template)
    public async Task HCF50_AC2_GivenOutOfService_ThenImpairmentClockRuns()
    {
        var g = await GeneratorAsync("50a2");
        var clock = await ClockAsync(fx, g.I.Org, g.Impairment);
        Assert.Equal("running", clock.Status);
        Assert.Equal(0L, await fx.CountAsync(g.I.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @c", ("a", Paused), ("c", g.Clock)));
    }

    [Fact] // HCF-50-AC3: retiring G-7 with its open impairment clock is 409 retire_blocked naming the clock; with a recorded decision for it the retire succeeds and asset.retired names the decision
    public async Task HCF50_AC3_GivenOpenClock_WhenRetired_ThenBlockedUntilDecided()
    {
        var g = await GeneratorAsync("50a3");
        // back in service first (with the recorded reason), so the open out-of-service guard is not what this test reads
        await R9Calc.OkAsync(await ReturnAsync(g.I.Admin, g.G7, "Back in service after the transfer switch repair"), "return G-7");
        var res = await RetireAsync(g.I.Admin, g.G7);
        var body = await R9Calc.RefusedAsync(res, 409, RetireBlocked, null, "retire with an open impairment clock");
        var blockers = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(body)?["blockers"]);
        var clock = blockers.SingleOrDefault(b => R9Calc.G(b, "id") == g.Clock);
        Assert.True(clock is not null, "the impairment clock is a blocker: " + body);
        Assert.Equal("clock", R9Calc.S(clock, "kind"));
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, g.I.Org, RetireBlockedEvent, g.G7));
        Assert.NotEqual("retired", await AssetStatusAsync(fx, g.I.Org, g.G7));
        foreach (var b in blockers)
            Assert.True((await DecideAsync(g.I.Admin, g.G7, R9Calc.S(b, "kind")!, R9Calc.G(b, "id")!.Value, "kept_open", "Impairment stays open on the replacement set")).IsSuccessStatusCode,
                "a decision per blocker");
        await R9Calc.OkAsync(await RetireAsync(g.I.Admin, g.G7), "the retire after the decisions");
        Assert.Equal("retired", await AssetStatusAsync(fx, g.I.Org, g.G7));
    }

    [Fact] // HCF-50-AC3 (negative control): an asset without the life-safety flag (licensee class) retires without the guard
    public async Task HCF50_AC3_GivenNoFlag_WhenRetired_ThenNoGuard()
    {
        var g = await GeneratorAsync("50a3n", flag: false);
        await R9Calc.OkAsync(await ReturnAsync(g.I.Admin, g.G7, null), "return the unflagged generator");
        await R9Calc.OkAsync(await RetireAsync(g.I.Admin, g.G7), "retire of an unflagged licensee asset");
    }

    [Fact] // HCF-50-AC4 (cross-org): Nadia returning or retiring Alpha's G-901 answers the unknown-id 404 body; nothing changes; NC1 Alpha reads its readiness; NC2 Bravo reads its own
    public async Task HCF50_AC4_GivenBravo_WhenReturningAlphaAsset_Then404()
    {
        var g = await GeneratorAsync("50a4");
        var keep = Now;
        var b = await ImpWorldAsync(fx, "50a4b", keep);
        Now = keep;
        var random = Guid.CreateVersion7();
        Assert.Equal(await NotFoundAsync(await b.Admin.GetAsync($"{HR1.Assets}/{random}/return-readiness"), "unknown readiness"),
            await NotFoundAsync(await b.Admin.GetAsync($"{HR1.Assets}/{g.G7}/return-readiness"), "Nadia reads G-901's readiness"));
        var unknownStatus = await b.Admin.PostAsync($"{HR1.Assets}/{random}/status", new { status = "in_service", rowVersion = 1, overdueRegulatedReason = "Back in service after repair" });
        var foreignStatus = await b.Admin.PostAsync($"{HR1.Assets}/{g.G7}/status", new { status = "in_service", rowVersion = 1, overdueRegulatedReason = "Back in service after repair" });
        Assert.Equal(await NotFoundAsync(unknownStatus, "unknown status"), await NotFoundAsync(foreignStatus, "Nadia returns G-901"));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, g.I.Org, g.G7));
        Assert.NotEmpty(await OverdueListAsync(g.I.Admin, g.G7)); // NC1
        await R9Calc.OkAsync(await b.Admin.GetAsync($"{HR1.Assets}/{b.Sprinkler}/return-readiness"), "NC2: Bravo reads its own");
        Assert.Equal(HttpStatusCode.NotFound, foreignStatus.StatusCode);
    }
}
