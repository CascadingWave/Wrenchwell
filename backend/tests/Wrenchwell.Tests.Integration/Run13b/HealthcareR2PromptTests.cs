using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, the prompt at the source of the shutdown (HCF-26), red first: an additive, non-blocking Prompts[] (code open_impairment) on the
/// work order start answer and on the out-of-service status answer for a pack sprinkler / life-safety class (pack_config.shutdown_prompt) and,
/// by the flag-keyed fallback, for a licensee class whose asset carries healthcare.life_safety (HR17); no prompt while an open impairment
/// covers the asset; accept opens the impairment once (source_ref prompt:&lt;id&gt;, replay = same record); dismiss needs a reason of 10 to
/// 500, creates an hcf_impairment_prompt_dismissal record, is audited, notifies the named roles and is reported; a rule cannot dismiss.
/// </summary>
public sealed class HealthcareR2PromptTests(TestDatabase fx)
{
    private static async Task<JsonObject> Json(HttpResponseMessage res, string what) => await R9Calc.OkAsync(res, what);

    private Task<Guid> LastStatusEventAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.asset_status_event WHERE asset_id = @a ORDER BY created_at DESC, id DESC LIMIT 1", ("a", asset)));

    [Fact] // HCF-26-AC1: starting WO-5521 on SP-E3 (shutdown_prompt class) at 08:02: the order is in_progress and the answer carries Prompts[] code open_impairment for SP-E3
    public async Task HCF26_AC1_GivenPromptClass_WhenOrderStarted_ThenStartedWithPrompt()
    {
        var i = await ImpWorldAsync(fx, "26a1");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        var started = await Json(await StartOrderAsync(i.Admin, wo), "start the order");
        var view = await Json(await i.Admin.GetAsync($"{WorkOrders}/{wo}"), "GET the order");
        Assert.Equal("in_progress", R9Calc.S(view, "status"));
        Assert.True(HasPrompt(started, i.Sprinkler) || HasPrompt(view, i.Sprinkler), "the start answer or the view carries the open_impairment prompt: " + started.ToJsonString());
        Assert.Equal(0L, await ImpairmentsAsync(fx, i.Org)); // a prompt only, nothing opened by itself
    }

    [Fact] // HCF-26-AC2: accept twice (double tap) with start 08:00: one impairment with prompt_source work_order:<id> and source_ref prompt:<id>; the second answers the same record; the order unchanged
    public async Task HCF26_AC2_GivenPrompt_WhenAcceptedTwice_ThenOneRecord()
    {
        var i = await ImpWorldAsync(fx, "26a2");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        await R9Calc.OkAsync(await StartOrderAsync(i.Admin, wo), "start the order");
        var before = R9Calc.S(await Json(await i.Admin.GetAsync($"{WorkOrders}/{wo}"), "GET the order"), "rowVersion");
        var first = await AcceptAsync(i.Dana.Client, AcceptBody(i, i.Sprinkler, At(6, 15, 8), workOrder: wo));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var a = R9Calc.Id(await R12Rec.CreatedAsync(first, "accept"));
        var b = R9Calc.Id(await R12Rec.CreatedAsync(await AcceptAsync(i.Dana.Client, AcceptBody(i, i.Sprinkler, At(6, 15, 8), workOrder: wo)), "the double tap"));
        Assert.Equal(a, b);
        Assert.Equal(1L, await ImpairmentsAsync(fx, i.Org));
        var row = await RowAsync(fx, i.Org, a);
        Assert.Equal("work_order:" + wo, F(row.Fields, "prompt_source"));
        Assert.Equal("prompt:" + wo, row.SourceRef);
        Assert.Equal(before, R9Calc.S(await Json(await i.Admin.GetAsync($"{WorkOrders}/{wo}"), "GET the order"), "rowVersion"));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, PromptAccepted, a));
    }

    [Fact] // HCF-26-AC3: out-of-service of SP-E3 prompts; Dana dismisses with a reason: one dismissal record, prompt.dismissed audited, Ravi (named role) notified; an empty reason 422; listed in the dismissals report; the asset stays out of service
    public async Task HCF26_AC3_GivenOutOfServicePrompt_WhenDismissed_ThenRecordedReportedNotified()
    {
        var i = await ImpWorldAsync(fx, "26a3");
        await SettingOkAsync(i, DismissRolesKey, new[] { LifeSafetyOfficer });
        Now = At(6, 15, 8, 2);
        var answer = await Json(await OutOfServiceAsync(fx, i, i.Sprinkler), "out of service");
        Assert.True(HasPrompt(answer, i.Sprinkler), "the status answer carries the open_impairment prompt: " + answer.ToJsonString());
        var ev = await LastStatusEventAsync(i.Org, i.Sprinkler);
        await R9Calc.RefusedAsync(await DismissAsync(i.Dana.Client, DismissBody(i.Sprinkler, "", statusEvent: ev)), 422, null, "reason", "an empty reason");
        await R9Calc.RefusedAsync(await DismissAsync(i.Dana.Client, DismissBody(i.Sprinkler, "too short", statusEvent: ev)), 422, null, "reason", "a reason under 10 characters");
        Assert.Equal(0L, await DismissalRecordsAsync(fx, i.Org));
        await R9Calc.OkAsync(await DismissAsync(i.Dana.Client, DismissBody(i.Sprinkler, "Valve closed for 5 minutes test, system fully on", statusEvent: ev)), "dismiss");
        Assert.Equal(1L, await DismissalRecordsAsync(fx, i.Org));
        Assert.Equal(1L, await AuditAnyAsync(fx, i.Org, PromptDismissed));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, DismissedNotice, i.Ravi.Id));
        var rows = await RowsAsync(i.Ravi.Client, Dismissals + "?siteId=" + i.Site);
        Assert.Contains(rows, r => r.ToJsonString().Contains("Valve closed for 5 minutes test", StringComparison.Ordinal));
        Assert.Equal("out_of_service", R9Calc.S(await Json(await i.Admin.GetAsync($"{HR1.V1}/assets/{i.Sprinkler}"), "GET asset"), "status"));
        Assert.Equal(0L, await ImpairmentsAsync(fx, i.Org));
    }

    [Fact] // HCF-26-AC4: an open impairment on SP-E3: starting another order gives no prompt; a licensee class "Generator" asset with the life-safety flag set out of service shows the prompt (flag fallback)
    public async Task HCF26_AC4_GivenOpenImpairmentAndLicenseeClass_ThenNoPromptAndFallbackPrompt()
    {
        var i = await ImpWorldAsync(fx, "26a4");
        Now = At(6, 15, 7, 50);
        _ = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 7, 45)));
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        var started = await Json(await StartOrderAsync(i.Admin, wo), "start the order");
        var view = await Json(await i.Admin.GetAsync($"{WorkOrders}/{wo}"), "GET the order");
        Assert.False(HasPrompt(started, i.Sprinkler) || HasPrompt(view, i.Sprinkler), "no prompt while an impairment is open on SP-E3: " + started.ToJsonString());

        var generatorClass = await fx.ClassAsync(i.Org, "Generator " + Hex(4));
        var generator = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(i.Admin, AssetBody(generatorClass, i.Level3, "Generator G7")), "the generator"));
        await R9Calc.OkAsync(await FlagAsync(i.Admin, generator), "the generator carries the life-safety flag");
        var answer = await Json(await OutOfServiceAsync(fx, i, generator), "the generator out of service");
        Assert.True(HasPrompt(answer, generator), "the flag-keyed fallback prompts for the licensee class: " + answer.ToJsonString());
    }

    [Fact] // HCF-26 (negative): a licensee class asset WITHOUT the flag set out of service gives no prompt
    public async Task HCF26_GivenUnflaggedLicenseeAsset_WhenOutOfService_ThenNoPrompt()
    {
        var i = await ImpWorldAsync(fx, "26nf");
        var cls = await fx.ClassAsync(i.Org, "Compressor " + Hex(4));
        var asset = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(i.Admin, AssetBody(cls, i.Level3, "Compressor C1")), "the compressor"));
        Now = At(6, 15, 8, 2);
        var answer = await Json(await OutOfServiceAsync(fx, i, asset), "out of service");
        Assert.False(HasPrompt(answer, asset), "no prompt for an ordinary asset: " + answer.ToJsonString());
    }

    [Theory] // HCF-26-AC5: a rule (and the other non-persons) posting a dismissal is refused 403 with the actor audited; no dismissal record
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task HCF26_AC5_GivenNonPerson_WhenDismissing_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "26a5" + K(source));
        Now = At(6, 15, 8, 2);
        await R9Calc.OkAsync(await OutOfServiceAsync(fx, i, i.Sprinkler), "out of service");
        var ev = await LastStatusEventAsync(i.Org, i.Sprinkler);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, ActorIdFor(kind, i), source, DismissWords, DismissBody(i.Sprinkler, "Dismissed by an automated caller", statusEvent: ev));
        Assert.True(ex is CodedException { Status: 403 }, $"{source} dismissing is refused 403: {R12Rec.Show(ex)}");
        Assert.True((await R12Rec.AuditSinceAsync(fx, i.Org, seq)).Any(r => r.Split('|')[1] == dbKind), $"{source}: the refused actor is audited");
        Assert.Equal(0L, await DismissalRecordsAsync(fx, i.Org));
    }

    [Theory] // contract: the non-person actors accepting a prompt (which opens a regulated record) are refused person-only; no impairment
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task HCF26_GivenNonPerson_WhenAccepting_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "26ac" + K(source));
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        await R9Calc.OkAsync(await StartOrderAsync(i.Admin, wo), "start the order");
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, ActorIdFor(kind, i), source, AcceptWords, AcceptBody(i, i.Sprinkler, At(6, 15, 8), workOrder: wo));
        IsPersonOnly(ex, source + " accepts the prompt");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " accepts the prompt");
        Assert.Equal(0L, await ImpairmentsAsync(fx, i.Org));
    }
}
