using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-52 (no external signers on Part 11 style slots; PD14, RS-4, RC4) and the outside scan label, QA red first. Contracts D5 and D9
/// of R15d. World: R15c E1 (regulated_records on, 2027-01-18). Sam Reyes is a sign-only account (Run 9 R3) scoped to test_pack_extension_request
/// slot 2, created while the type is simple (creation at part11 is itself refused), attested by administrator B so only the R4 rule decides.
/// The simple-level sign-only signing is built and pinned by Run9 R3SignOnlyTests (PEN-25-AC1); the route-metadata scan is structural
/// (Run15RoundR4Tests). Synthetic data.
/// </summary>
public sealed class Run15R4ExternalSignerTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Expiry = Local(22, 17);

    [Fact] // REC-52-AC1 (red first): Sam signs slot 2 of a part11 record: 403 external_signer_part11_refused with one records.signature.refused row and nothing stored; assigning Sam to slot 2 of a second record and creating a new sign-only account for the type are 422 with the same code; with allow_external_signers_part11 approved by a second administrator Sam signs with password and code
    public async Task REC52_AC1_GivenSignOnlyAccount_WhenPart11Slot_ThenRefusedUntilProtectedSettingAllows()
    {
        var w = await R15c.WorldAsync(fx, "r15-52a1");
        var (_, sam) = await SignOnlyPersonAsync(fx, w.X, "Sam", Expiry);
        await R15b.AttestAsync(w.X.AdminB, sam.Id);
        var rec = await RecordAsync(w.Dana.Client, w.X, Extension, "EXT-52", new() { ["reason"] = "Calibration visit overran (QA)" });
        await AssignAsync(w.X.AdminA, rec, 2, sam.Id);
        await Part11Async(w.X, Extension);
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both, "Dana signs slot 1");

        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 2, F.Both), 403, ExternalRefused, null, "Sam signs a part11 slot");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 2));
        Assert.True(await RefusedWithAsync(fx, w.X.Org, rec, ExternalRefused) >= 1, "records.signature.refused names external_signer_part11_refused");

        var second = await RecordAsync(w.Dana.Client, w.X, Extension, "EXT-52B", new() { ["reason"] = "Second visit (QA)" });
        await R9Calc.RefusedAsync(await AssignRawAsync(w.X.AdminA, second, 2, sam.Id), 422, ExternalRefused, null, "assign Sam to a part11 slot");
        await R9Calc.RefusedAsync(await CreateSignOnlyAsync(w.X.AdminA, "Lee Contractor", $"lee.{Hex(6)}@outside.test", Extension, 2, Expiry), 422, ExternalRefused, null, "create a sign-only account for a part11 slot");

        var draft = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, KeyAllowExternal, null, true, "2027-01-18", "Contractor calibration sign-off agreed with quality (QA)"), "draft allow"));
        await R9Calc.RefusedAsync(await R15b.ApproveSettingAsync(w.X.AdminA, draft), 409, "approver_must_differ", null, "the drafter approves");
        await R9Calc.OkAsync(await R15b.ApproveSettingAsync(w.X.AdminB, draft), "B approves");
        await FactorRefusedAsync(await SignAsync(fx, sam, rec, 2, F.Password), "allowed, but the full ceremony stays: password alone is refused");
        await R9Calc.OkAsync(await SignAsync(fx, sam, rec, 2, F.Both), "allowed: Sam signs with password and code");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 2));
    }

    [Fact] // REC-52-AC2 (negative control): an Alpha person without the sign verb and Sam on a record outside his scope are refused on the slot sign, record sign and slot assignment routes; nothing stored
    public async Task REC52_AC2_GivenNoSignVerbOrOutOfScope_WhenSigningRoutesCalled_ThenRefused()
    {
        var w = await R15c.WorldAsync(fx, "r15-52a2");
        var (_, sam) = await SignOnlyPersonAsync(fx, w.X, "Sam", Expiry);
        var viewer = await SignerAsync(fx, w.X, "Viewer", "view");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "CA-52-" + Hex(4));
        foreach (var (who, p) in new[] { ("viewer", viewer), ("sam", sam) })
        {
            var slot = await SignAsync(fx, p, rec, 1, F.Both);
            Assert.True((int)slot.StatusCode is 403 or 404, $"{who} slot sign: {(int)slot.StatusCode}");
            var record = await R2Pack.SignAsync(p.Client, rec, "authored", fx.Password, CodeOf(p));
            Assert.True((int)record.StatusCode is 403 or 404 or 422, $"{who} record sign: {(int)record.StatusCode}");
            var assign = await AssignRawAsync(p.Client, rec, 1, p.Id);
            Assert.True((int)assign.StatusCode is 403 or 404, $"{who} slot assignment: {(int)assign.StatusCode}");
        }

        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
    }

    [Fact] // REC-52-AC3 (red first, RC4): Dana links register document "Outside sign-off 0615" with role outside_signature_scan after the lock: stored once (a second identical link is 409 link_exists); the record view and the printable page carry the label; the signature count is unchanged; Nadia (Bravo) linking the same document to the Alpha record gets the unknown 404
    public async Task REC52_AC3_GivenLockedRecord_WhenOutsideScanLinked_ThenLabelledAttachmentNotSignature()
    {
        var w = await R15c.WorldAsync(fx, "r15-52a3");
        var pack = await AddendaPackAsync(fx, w.X);
        var rec = await LockedAsync(fx, w.X, w.Rosalie, w.Dana, pack.Plain, "CAL-OUT", F.Password);
        var asset = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Calibrator 7", "CAL");
        var doc = await R5.DocumentAsync(fx, w.X, asset, "Outside sign-off 0615");
        var sigs = await SigCountAsync(fx, w.X.Org, rec);

        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(w.Dana.Client, rec, "document", doc, role: OutsideRole), "link the scan after the lock");
        await R9Calc.RefusedAsync(await R12Rec.LinkAsync(w.Dana.Client, rec, "document", doc, role: OutsideRole), 409, R12Rec.LinkExists, null, "the same link again");
        var view = (await R2Pack.GetAsync(w.Dana.Client, rec)).ToJsonString();
        var print = await (await R15.PrintAsync(w.Dana.Client, rec)).Content.ReadAsStringAsync();
        foreach (var (what, text) in new[] { ("record view", view), ("print", print) })
            Assert.True(text.Contains(OutsideLabel, StringComparison.Ordinal) || System.Text.RegularExpressions.Regex.Unescape(text).Contains(OutsideLabel, StringComparison.Ordinal), $"the {what} carries the outside scan label: {text}");
        Assert.Equal(sigs, await SigCountAsync(fx, w.X.Org, rec));

        var b = await R15c.WorldAsync(fx, "r15-52a3b");
        var random = await R15.NotFoundAsync(await R12Rec.LinkAsync(b.X.AdminA, Guid.CreateVersion7(), "document", doc, role: OutsideRole), "random record");
        Assert.Equal(random, await R15.NotFoundAsync(await R12Rec.LinkAsync(b.X.AdminA, rec, "document", doc, role: OutsideRole), "Nadia links to Alpha's record"));
    }
}
