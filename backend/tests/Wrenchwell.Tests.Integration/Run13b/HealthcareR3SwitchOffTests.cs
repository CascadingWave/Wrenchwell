using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-51 (switch-off blocked while a regulated record of a type flagged blocks_switch_off is open; one generic
/// OpenRegulatedRecordPackBlocker beside the existing four; the regulated impairment clock keeps counting under open_regulated_clock; records
/// stay readable after switch-off and creation answers 404; site-scoped; another organization never counted). Red first: the kind
/// open_regulated_record does not exist before R3 (an open impairment blocks today only through its clock).
/// CONTRACT: K8 of HR3 (409 pack_switch_blocked; counts.open_regulated_record; items[{kind open_regulated_record, recordType hcf_impairment,
/// recordId the pack record, label the record number}]; message names "open regulated record"; config.pack_switch.blocked audited; an
/// impairment opened in error blocks until closed, HR16).
/// </summary>
public sealed class HealthcareR3SwitchOffTests(TestDatabase fx)
{
    [Fact] // HCF-51-AC1 (source acceptance): open impairment IMP-12 at North Campus: switching the pack off there is 409 pack_switch_blocked with open_regulated_record 1 naming the record, the clock under open_regulated_clock, config.pack_switch.blocked once, the pack stays on
    public async Task HCF51_AC1_GivenOpenImpairment_WhenSwitchingOff_ThenBlockedWithKind()
    {
        var i = await ImpWorldAsync(fx, "51a1");
        Now = At(6, 15, 8, 2);
        var imp = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var before = await AuditAnyAsync(fx, i.Org, SwitchBlockedEvent);
        var body = await BlockedAsync(await SwitchOffAsync(i.Admin, i.W.PackId, i.Site), "switch off with an open impairment");
        Assert.Equal(1, Count(body, OpenRecordKind));
        Assert.True(Count(body, OpenClockKind) >= 1, "the regulated impairment clock is counted too: " + body.ToJsonString());
        var item = BlockItems(body).SingleOrDefault(x => R9Calc.S(x, "kind") == OpenRecordKind);
        Assert.True(item is not null, "the open record is listed: " + body.ToJsonString());
        Assert.Equal(imp.ToString(), R9Calc.S(item, "recordId"));
        Assert.Equal(ImpType, R9Calc.S(item, "recordType"));
        Assert.Contains("open regulated record", Message(body), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before + 1, await AuditAnyAsync(fx, i.Org, SwitchBlockedEvent));
        Assert.Equal("on", await SwitchStateAsync(fx, i.Org, i.W.PackId, i.Site));
    }

    [Fact] // HCF-51-AC1 (preview): the switch-blockers preview counts open_regulated_record before the click
    public async Task HCF51_AC1_GivenOpenImpairment_WhenPreviewed_ThenCounted()
    {
        var i = await ImpWorldAsync(fx, "51a1p");
        Now = At(6, 15, 8, 2);
        await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var preview = await R9Calc.OkAsync(await i.Admin.GetAsync($"{PacksApi}/{i.W.PackId}/switch-blockers?siteId={i.Site}"), "preview");
        Assert.Equal(1, Count(preview, OpenRecordKind));
    }

    [Fact] // HCF-51-AC2: with IMP-12 closed over a signed restoration the switch-off succeeds; the record is still readable; creating a new impairment answers 404
    public async Task HCF51_AC2_GivenClosedImpairment_WhenSwitchingOff_ThenOffReadableCreate404()
    {
        var i = await ImpWorldAsync(fx, "51a2", At(6, 15, 5)); // the world exists before the 06:00 opening
        var imp = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7));
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, imp, 1), "Ravi verifies the restoration");
        Assert.Equal("closed", (await RowAsync(fx, i.Org, imp)).Status);
        await R9Calc.OkAsync(await SwitchOffAsync(i.Admin, i.W.PackId, i.Site), "switch off with only closed records");
        Assert.Equal("off", await SwitchStateAsync(fx, i.Org, i.W.PackId, i.Site));
        await R9Calc.OkAsync(await i.Admin.GetAsync($"{PackRecords}/{imp}"), "the closed impairment is readable after switch-off");
        Now = At(6, 15, 9, 2);
        var create = await OpenAsync(i.Admin, OpenBody(i, At(6, 15, 9)));
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
    }

    [Fact] // HCF-51-AC3 (site scope, negative control): an open impairment at South Campus only does not block switching North Campus off
    public async Task HCF51_AC3_GivenOpenImpairmentElsewhere_WhenSwitchingThisSiteOff_ThenNotCounted()
    {
        var i = await ImpWorldAsync(fx, "51a3", alsoPlant2: true);
        var south = await fx.LocationAsync(i.Org, i.W.Plant2, "South riser room " + Hex(4));
        var southRiser = await SystemAsync(fx, i.W, south, "SP-S1");
        Now = At(6, 15, 8, 2);
        await OpenOkAsync(i.Admin, OpenBody(i, At(6, 15, 8), site: i.W.Plant2, location: south, asset: southRiser), "open at South");
        var preview = await R9Calc.OkAsync(await i.Admin.GetAsync($"{PacksApi}/{i.W.PackId}/switch-blockers?siteId={i.Site}"), "preview North");
        Assert.Equal(0, Count(preview, OpenRecordKind));
        Assert.Equal(0, Count(preview, OpenClockKind));
        var southPreview = await R9Calc.OkAsync(await i.Admin.GetAsync($"{PacksApi}/{i.W.PackId}/switch-blockers?siteId={i.W.Plant2}"), "preview South");
        Assert.Equal(1, Count(southPreview, OpenRecordKind)); // control: the South record counts at South
        await R9Calc.OkAsync(await SwitchOffAsync(i.Admin, i.W.PackId, i.Site), "switch North off");
    }

    [Fact] // HCF-51-AC4 (cross-org): Bravo's open impairment is never counted in Alpha's preview or switch; NC2 Bravo's own preview counts it
    public async Task HCF51_AC4_GivenBravoOpenImpairment_WhenAlphaSwitches_ThenNotCounted()
    {
        var a = await ImpWorldAsync(fx, "51a4");
        var keep = Now;
        var b = await ImpWorldAsync(fx, "51a4b", keep);
        Now = At(6, 15, 8, 2);
        await OpenOkAsync(b.Dana.Client, OpenBody(b, At(6, 15, 8)));
        Assert.Equal(1, Count(await R9Calc.OkAsync(await b.Admin.GetAsync($"{PacksApi}/{b.W.PackId}/switch-blockers?siteId={b.Site}"), "Bravo preview"), OpenRecordKind)); // NC2
        var preview = await R9Calc.OkAsync(await a.Admin.GetAsync($"{PacksApi}/{a.W.PackId}/switch-blockers?siteId={a.Site}"), "Alpha preview");
        Assert.Equal(0, Count(preview, OpenRecordKind));
        await R9Calc.OkAsync(await SwitchOffAsync(a.Admin, a.W.PackId, a.Site), "Alpha switches off");
    }

    [Fact] // HCF-51-AC4 (replay): the blocked switch-off sent three times with one operation id answers the same 409 each time and the pack stays on
    public async Task HCF51_AC4_GivenBlockedSwitch_WhenReplayed_ThenSameAnswer()
    {
        var i = await ImpWorldAsync(fx, "51a4r");
        Now = At(6, 15, 8, 2);
        await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var op = Guid.NewGuid().ToString();
        string? first = null;
        for (var n = 0; n < 3; n++)
        {
            var res = await i.Admin.PostAsync($"{PacksApi}/{i.W.PackId}/switch", new Dictionary<string, object?>
            {
                ["scope"] = "site", ["siteId"] = i.Site, ["state"] = "off", ["reason"] = "Wing closed for the season", ["noticeConfirmations"] = null,
            }, new Dictionary<string, string> { [R9Calc.OpHeader] = op });
            var body = await BlockedAsync(res, $"send {n + 1}");
            Assert.Equal(1, Count(body, OpenRecordKind));
            first ??= Message(body);
            Assert.Equal(first, Message(body));
        }

        Assert.Equal("on", await SwitchStateAsync(fx, i.Org, i.W.PackId, i.Site));
    }
}
