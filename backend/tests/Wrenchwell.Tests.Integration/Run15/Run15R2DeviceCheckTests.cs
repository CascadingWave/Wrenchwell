using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-30 (device checks, Should, NET-NEW; PD15: ships OFF, the Developer may defer it with a reason, RS-R2-8), QA red first. The
/// settings regulated_records.signing_device_check (off|ranges|registered_devices) and regulated_records.signing_ranges are drafted by one
/// administrator and approved by another on the F1605 routes (contract C4 of R15b). The signer is signed in on R15b.IpHost (the client address
/// from X-Test-Remote-Ip, the R6 technique, on the mutable clock). A refusal is 403 signature_device_not_allowed with a refusal row naming the
/// reason (outside_ranges, no_address, no_registered_device, device_not_active), never a failed attempt. Not tested here (reason): the mobile
/// session halves of REC-30-AC2 (an active and a revoked registry device need the Run 8 mobile token flow; the browser refusal and the
/// draft-not-in-force halves are tested).
/// </summary>
public sealed class Run15R2DeviceCheckTests(TestDatabase fx)
{
    private const string Outside = "198.51.100.7";
    private const string Inside = "203.0.113.20";

    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana)> WorldAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(7);
        var dana = await IpSignerAsync(fx, x, "Dana", Outside);
        await R15.RrOnAsync(fx, x);
        await AttestAsync(x.AdminB, dana.Id);
        await R3Sig.Part11Async(x, Slotted);
        Now = Day16(8);
        return (x, dana);
    }

    [Fact] // REC-30-AC1 (red first): an approved ranges setting with 203.0.113.0/24 at South: Dana signing from 198.51.100.7 is 403 signature_device_not_allowed with a refusal row (outside_ranges), not a failed attempt; from 203.0.113.20 she signs
    public async Task REC30_AC1_GivenRangesSetting_WhenSigningOutsideThenInside_ThenRefusedThenSigned()
    {
        var (x, dana) = await WorldAsync("r15-30a1");
        await SettingAsync(x, RangesKey, x.South, new[] { "203.0.113.0/24" });
        await SettingAsync(x, DeviceCheckKey, x.South, "ranges");
        var rec = await SlottedAsync(dana.Client, x, "R-800");
        Now = Day16(9);
        var attempts = await AttemptsAsync(fx, x.Org, dana.Id);
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 1, F.Both), 403, DeviceNotAllowed, null, "outside the ranges");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
        Assert.Equal(1L, await RowsWithAsync(fx, x.Org, Refused, "outside_ranges"));
        Assert.Equal(attempts, await AttemptsAsync(fx, x.Org, dana.Id));
        dana.Client.Headers[R6.RemoteIpHeader] = Inside;
        Now = Day16(9, 5);
        await SignOkAsync(fx, dana, rec, 1, F.Both);
    }

    [Fact] // REC-30-AC2 (red first): a registered_devices draft by one administrator has no effect until a second approves (Dana signs); once approved, her browser session is refused signature_device_not_allowed (no_registered_device); a replay of the refused signing is refused again and audited again
    public async Task REC30_AC2_GivenRegisteredDevicesMode_WhenDraftThenApproved_ThenNoEffectThenBrowserRefused()
    {
        var (x, dana) = await WorldAsync("r15-30a2");
        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(x.AdminA, DeviceCheckKey, x.South, "registered_devices"), "draft registered_devices"));
        var a = await SlottedAsync(dana.Client, x, "R-801");
        var b = await SlottedAsync(dana.Client, x, "R-802");
        Now = Day16(9);
        await SignOkAsync(fx, dana, a, 1, F.Both);
        var self = await ApproveSettingAsync(x.AdminA, draft);
        Assert.False(self.IsSuccessStatusCode, "the drafter cannot approve her own draft");
        await R9Calc.OkAsync(await ApproveSettingAsync(x.AdminB, draft), "Lee approves");
        Now = Day16(9, 10);
        var op = Guid.NewGuid().ToString();
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, b, 1, F.Both, op: op), 403, DeviceNotAllowed, null, "a browser session");
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, b, 1, F.Both, op: op), 403, DeviceNotAllowed, null, "the replay");
        Assert.Equal(2L, await RowsWithAsync(fx, x.Org, Refused, "no_registered_device"));
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, b));
    }

    [Fact] // REC-30-AC3: Alpha's ranges setting never touches Bravo (setting off, the default): Bravo's signer from 198.51.100.7 signs and no device refusal row exists; Nadia approving Alpha's draft id gets the random-id 404; control: Alpha's signer outside the range is still refused
    public async Task REC30_AC3_GivenAlphaRangesAndBravoOff_WhenSigning_ThenBravoUnaffectedAnd404()
    {
        var (x, dana) = await WorldAsync("r15-30a3");
        var (b, nadia) = await WorldAsync("r15-30a3b");
        await SettingAsync(x, RangesKey, x.South, new[] { "203.0.113.0/24" });
        await SettingAsync(x, DeviceCheckKey, x.South, "ranges");
        var pending = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(x.AdminA, RangesKey, x.South, new[] { "192.0.2.0/24" }), "a second Alpha draft"));
        Assert.Equal(await R15.NotFoundAsync(await ApproveSettingAsync(b.AdminB, Guid.CreateVersion7()), "random"), await R15.NotFoundAsync(await ApproveSettingAsync(b.AdminB, pending), "Nadia approves Alpha"));

        var bravo = await SlottedAsync(nadia.Client, b, "B-800");
        var alpha = await SlottedAsync(dana.Client, x, "R-803");
        Now = Day16(9);
        await SignOkAsync(fx, nadia, bravo, 1, F.Both);
        Assert.Equal(0L, await RowsWithAsync(fx, b.Org, Refused, DeviceNotAllowed));
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, alpha, 1, F.Both), 403, DeviceNotAllowed, null, "Alpha outside the range");
    }
}
