using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-08 (red first): the Fleet applicability notice at switch-on and on the Fleet screens, the confirmation logged (REUSE of the
/// Run 12 notice path: GET /packs/notices, POST /packs/{id}/switch with noticeConfirmations, POST /packs/{id}/notices/confirm). Contract
/// FleetR1Support.cs Q1, Q2: the shipped "fleet" pack for AC1, AC4, AC5; a fleet-shaped copy under a fresh code for the notice version 2
/// (AC2, AC3). The route half of AC3 (data.noticeCode on fleet/notice) is the structural Run13RoundR1Tests.FLT08_AC3.
/// </summary>
public sealed class FleetR1Flt08Tests(TestDatabase fx)
{
    private const string Reason = "Depot North runs 14 trucks and 20 trailers";

    [Fact] // FLT-08-AC1: Dana switches fleet on at Depot North on 1 February 10:15 Chicago with the confirmation {fleet_applicability, 1}: on; one config.packnotice.confirmed row names Dana, the code and version 1; pack_switch.changed carries notice_confirmations
    public async Task FLT08_AC1_GivenPackOff_WhenAdminConfirmsAndSwitchesOn_ThenNoticeShownAndConfirmationLogged()
    {
        var w = await WorldAsync(fx, "08a1", At(2, 1, 10, 15), packOn: false);
        var notice = Item(FleetRoot(), "notices", NoticeCode);
        Assert.Equal(1, (int)notice["version"]!);
        var statements = notice["statements"] as JsonArray;
        Assert.True(statements is { Count: 5 }, "five statements: " + notice.ToJsonString());
        Assert.All(statements!.OfType<JsonObject>(), s => Assert.True((bool?)s["counsel_to_confirm"] == true, "each statement is marked counsel to confirm"));

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "on", w.North, Reason, R12Pack.Confirmation(NoticeCode, 1)), "Dana switches fleet on");

        // QA fix after green run 1: the switch-on logs the confirmation (user, time, code, version) in its pack_switch.changed row, as the Run 12 path
        // built it (R1NoticeSwitchTests AC1); config.packnotice.confirmed is written by POST /packs/{id}/notices/confirm, not by the switch
        var changed = Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
        Assert.StartsWith($"{w.North}|{w.X.AdminAId}|", changed, StringComparison.Ordinal);
        Assert.Contains(NoticeCode, changed, StringComparison.Ordinal);
        Assert.Matches("\"version\"\\s*:\\s*1\\b", changed);
        Assert.Contains(Reason, changed, StringComparison.Ordinal);
        var shown = await R12Pack.NoticeAsync(w.Dana, w.North, NoticeCode);
        Assert.Equal("1", R9Calc.S(shown, "version"));
    }

    /// <summary>A fleet-shaped copy (notices only) under a fresh code with notice version 1, and a second content version carrying version 2 effective 1 March of Y.</summary>
    private static async Task<string> NoticeCopyAsync()
    {
        var code = NewCode();
        Assert.Equal(PackFileOutcome.Loaded, (await CopyAsync(code, "1.0.1", ["notices"])).Outcome);
        var v2 = await CopyAsync(code, "1.0.2", ["notices"], root =>
        {
            foreach (var n in Items(root, "notices"))
            {
                n["version"] = 2;
                n["effective_from"] = D(3, 1);
            }
        }, effectiveFrom: D(3, 1));
        Assert.True(v2.Outcome == PackFileOutcome.Loaded, "notice version 2 loads: " + R12Pack.Show(v2));
        return code;
    }

    [Fact] // FLT-08-AC2: no confirmation answers 422 notice_confirmation_required; on 2 March (version 2 in force) the confirmation {fleet_applicability, 1} answers 422 notice_version_stale naming version 2; neither writes a switch row or a confirmation row
    public async Task FLT08_AC2_GivenVersion2InForce_WhenNoOrStaleConfirmation_Then422AndNothingWritten()
    {
        var code = await NoticeCopyAsync();
        var w = await WorldAsync(fx, "08a2", At(2, 1, 10, 15), packOn: false);
        var packId = await R12Pack.PackIdAsync(fx, code);

        await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, Reason), 422, ConfirmationRequired, null, "switch-on without a confirmation");
        Now = At(3, 2, 10);
        var body = await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, Reason, R12Pack.Confirmation(NoticeCode, 1)), 422, VersionStale, null,
            "a confirmation of version 1 on 2 March");
        Assert.Matches(new Regex("\\b2\\b"), body);

        Assert.Empty(await R12Pack.OpenRowsAsync(fx, w.Org, packId, w.North));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.NoticeConfirmed, packId));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, packId));
    }

    [Fact] // FLT-08-AC3: Hannah reads the notice of fleet/notice at 28 February 23:30 Chicago (already 1 March 05:30 UTC): version 1; at 1 March 00:05 Chicago: version 2; both carry the five statements and the "does not decide applicability" line; no paragraph number and no "compliant"
    public async Task FLT08_AC3_GivenVersion2EffectiveMarch1_WhenReadAroundMidnightChicago_ThenInForceBySiteLocalDate()
    {
        var code = await NoticeCopyAsync();
        var w = await WorldAsync(fx, "08a3", At(2, 1, 10, 15), packOn: false);
        var packId = await R12Pack.PackIdAsync(fx, code);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, Reason, R12Pack.Confirmation(NoticeCode, 1)), "copy on at Depot North");
        var hannah = await HannahAsync(fx, w);

        Now = At(2, 28, 23, 30);
        Assert.True(Now.UtcDateTime.Month == 3 && Now.UtcDateTime.Day == 1, "detector control: already 1 March in UTC");
        var before = await R12Pack.NoticeAsync(hannah.Client, w.North, NoticeCode);
        Now = At(3, 1, 0, 5);
        var after = await R12Pack.NoticeAsync(hannah.Client, w.North, NoticeCode);
        Assert.Equal("1", R9Calc.S(before, "version"));
        Assert.Equal("2", R9Calc.S(after, "version"));

        foreach (var n in new[] { before, after })
        {
            var statements = (n["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            Assert.Equal(5, statements.Count);
            Assert.Contains(statements, s => R9Calc.S(s, "text") == NoDecideLine);
            var text = string.Join(" ", statements.Select(s => R9Calc.S(s, "text"))) + " " + R9Calc.S(n, "body");
            Assert.DoesNotMatch(new Regex(@"\b396\.\d+|\b\d{3}\.\d+\s*\("), text);
            Assert.DoesNotContain("compliant", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FLT-08-AC4: Bravo's administrator confirming for Alpha's site and reading GET /packs/active for it gets the unknown-site 404 and no Alpha row; an Alpha administrator limited to Depot South gets the same 404 for Depot North
    public async Task FLT08_AC4_GivenOtherOrgOrOutOfSite_WhenConfirmingOrReadingActive_ThenUnknownSite404()
    {
        var w = await WorldAsync(fx, "08a4", At(2, 1, 10, 15));
        var bravo = await BravoAsync(fx, "08a4");

        var unknownActive = await NotFoundAsync(await R12Pack.ActiveAsync(bravo.AdminA, Guid.CreateVersion7()), "active packs of an unknown site");
        var bravoActive = await NotFoundAsync(await R12Pack.ActiveAsync(bravo.AdminA, w.North), "Bravo reads Alpha's site");
        Assert.Equal(unknownActive, bravoActive);
        Assert.DoesNotContain(w.North.ToString(), bravoActive, StringComparison.OrdinalIgnoreCase);
        var unknownConfirm = await NotFoundAsync(await R12Pack.ConfirmAsync(bravo.AdminA, w.PackId, NoticeCode, 1, Guid.CreateVersion7()), "confirm for an unknown site");
        Assert.Equal(unknownConfirm, await NotFoundAsync(await R12Pack.ConfirmAsync(bravo.AdminA, w.PackId, NoticeCode, 1, w.North), "Bravo confirms for Alpha's site"));
        Assert.Empty(await R12Pack.AuditByActionAsync(fx, bravo.Org, R12Pack.NoticeConfirmed));

        var outUnknown = await NotFoundAsync(await R12Pack.ConfirmAsync(w.X.OutOfSite, w.PackId, NoticeCode, 1, Guid.CreateVersion7()), "out of site: unknown site");
        Assert.Equal(outUnknown, await NotFoundAsync(await R12Pack.ConfirmAsync(w.X.OutOfSite, w.PackId, NoticeCode, 1, w.North), "out of site confirms for Depot North"));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.NoticeConfirmed, w.PackId)); // QA fix after green run 1: no confirmation row from the refused callers (the switch-on logs Dana's in pack_switch.changed)
    }

    [Fact] // FLT-08-AC4 NC1/NC2: Dana lists the packs on at Depot North (fleet listed, her confirmation is recorded) and confirms again (200)
    public async Task NC1_FLT08_AC4_GivenDana_WhenListingAndConfirming_ThenServed()
    {
        var w = await WorldAsync(fx, "08a4n", At(2, 1, 10, 15));
        Assert.Contains(Pack, await R12Pack.ActiveTextAsync(w.Dana, w.North), StringComparison.Ordinal); // NC1
        // QA fix after green run 1: Dana's switch-on confirmation is in her pack_switch.changed row (see AC1)
        Assert.Contains($"|{w.X.AdminAId}|", Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId)), StringComparison.Ordinal);
        await R9Calc.OkAsync(await R12Pack.ConfirmAsync(w.Dana, w.PackId, NoticeCode, 1, w.North), "NC2: Dana confirms (200)");
    }

    [Fact] // FLT-08-AC5: with pack_switch.changed refused at the database the switch-on fails and leaves no switch row and no confirmation row (one transaction); the shipped file loaded twice is a no-op the second time (no second content version, no second notice)
    public async Task FLT08_AC5_GivenFailingAuditWriterAndDoubleLoad_WhenSwitchingAndLoading_ThenRolledBackAndIdempotent()
    {
        var w = await WorldAsync(fx, "08a5", At(2, 1, 10, 15), packOn: false);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12Pack.SwitchChanged,
            () => R12Pack.SwitchAsync(w.Dana, w.PackId, "on", w.North, Reason, R12Pack.Confirmation(NoticeCode, 1)));
        Assert.False(res.IsSuccessStatusCode, $"the switch-on fails with its audit row: {(int)res.StatusCode}");
        Assert.Empty(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.North));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.NoticeConfirmed, w.PackId));

        var versions = await R12Pack.ContentVersionsAsync(fx, Pack);
        var again = await R12Pack.Loader().LoadFolderAsync(FleetFolder);
        Assert.All(again.Files, f => Assert.Equal(PackFileOutcome.Unchanged, f.Outcome));
        Assert.Equal(versions, await R12Pack.ContentVersionsAsync(fx, Pack));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "on", w.North, Reason, R12Pack.Confirmation(NoticeCode, 1)), "control: once the audit is allowed");
        var notices = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(await (await R12Pack.NoticesAsync(w.Dana, w.North)).Content.ReadAsStringAsync()));
        Assert.Single(notices, n => R9Calc.S(n, "code") == NoticeCode);
    }
}
