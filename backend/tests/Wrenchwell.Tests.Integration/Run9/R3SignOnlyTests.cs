using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-25 record signatures by named sign-only people (AC1 to AC7), red first. K526: the account is ONE table app.external_account
/// with kind sign_only (R4 adds external_read); the spec's sign_only_account name is replaced. Mandatory expiry capped by the slot rule's
/// sign_only_max_days (7 for test_pack_extension_request slot 2), step-up (password and code) on EVERY sign-only signing whatever the type's
/// level or step-up mode, deactivation (never delete) by the Worker job (R3Sig Q6), no anonymous route. The entries' 2026-11-16..20 run on
/// 2027-01-18..22 (Q10). "Jordan Rey" carries a random suffix.
/// </summary>
public sealed class R3SignOnlyTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Expiry = Local(20, 17);

    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, Guid Rec, Guid Account, R2Pack.Person Jordan)> SetupAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await RecordAsync(dana.Client, x, Extension, "EXT-0001", new() { ["reason"] = "Parts on back order" });
        var (account, jordan) = await SignOnlyPersonAsync(fx, x, "Jordan", Expiry);
        await AssignAsync(x.AdminA, rec, 2, jordan.Id);
        return (x, dana, rec, account, jordan);
    }

    private Task<string> AccountRowAsync(Guid org, Guid account) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT kind || '|' || status || '|' || extended_count::text FROM app.external_account WHERE id = @a", ("a", account)));

    // ============================================================================ AC1

    [Fact] // PEN-25-AC1: the requester signs slot 1 at 09:30; Jordan (sign-only, slot 2 assigned) signs with password and code on the next day at 14:05; both signatures listed with printed names, meanings, version and hash; Jordan sees only that record; a second signing by Jordan in the same session asks for both components again
    public async Task PEN25_AC1_GivenSignOnlyAssignee_WhenSigningSlot2_ThenSignedAndOnlyRecordVisible()
    {
        var (x, dana, rec, _, jordan) = await SetupAsync("p25-ac1");
        var other = await RecordAsync(dana.Client, x, Extension, "EXT-0002", new() { ["reason"] = "Second request" });
        await AssignAsync(x.AdminA, other, 2, jordan.Id);
        var hidden = await RecordAsync(dana.Client, x, Extension, "EXT-0003", new() { ["reason"] = "Not Jordan's" });
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, rec, 1);
        await SignOkAsync(fx, dana, other, 1);
        Now = Local(19, 14, 5);
        await SignOkAsync(fx, jordan, rec, 2, F.Both, "Jordan signs slot 2");

        var sigs = await R9Calc.ListAsync(dana.Client, SignaturesPath(rec));
        Assert.Equal([dana.Name, jordan.Name], sigs.OrderBy(s => (int)s["slotNo"]!).Select(s => R9Calc.S(s, "signerName")).ToArray());
        Assert.Equal(["authored", "approved"], sigs.OrderBy(s => (int)s["slotNo"]!).Select(s => R9Calc.S(s, "meaning")).ToArray());
        Assert.All(sigs, s => Assert.Equal("sha256-jcs", R9Calc.S(s, "hashAlg")));

        var unknown = await UnknownBodyAsync(jordan.Client, $"{PackRecords}/{Guid.CreateVersion7()}");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await jordan.Client.GetAsync($"{PackRecords}/{hidden}"), "Jordan opens a record without a slot"));
        var listed = await R9Calc.ListAsync(jordan.Client, PackRecords);
        Assert.Equal(new[] { rec, other }.Order().ToArray(), listed.Select(r => R9Calc.Id(r)).Order().ToArray());
        Assert.DoesNotContain(listed, r => R9Calc.Id(r) == hidden);

        Now = Local(19, 14, 20);
        await FactorRefusedAsync(await SignAsync(fx, jordan, other, 2, F.Password), "sign-only: a second signing with one component");
        await SignOkAsync(fx, jordan, other, 2, F.Both, "the second signing with both components");
    }

    // ============================================================================ AC2

    [Fact] // PEN-25-AC2: the job at 17:05 and again at 17:10: the account is expired, the user deactivated with reason sign_only_expired, open sessions ended, rows kept; the second run changes nothing; identity.signonlyaccount.expired once
    public async Task PEN25_AC2_GivenExpiredAccount_WhenJobRunsTwice_ThenDeactivatedNeverDeletedOnce()
    {
        var (x, _, _, account, jordan) = await SetupAsync("p25-ac2");
        await ExpiryJobAsync(x.Org, Local(20, 17, 5));
        await ExpiryJobAsync(x.Org, Local(20, 17, 10));
        Assert.Equal("sign_only|expired|0", await AccountRowAsync(x.Org, account));
        Assert.Equal("deactivated", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.app_user WHERE id = @u", ("u", jordan.Id))));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.session WHERE user_id = @u AND ended_at IS NULL", ("u", jordan.Id)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, SoExpired));
        Assert.Contains("sign_only_expired", await R2Pack.AuditTextAsync(fx, x.Org, "identity.user.deactivated", jordan.Id) + await R2Pack.AuditTextAsync(fx, x.Org, SoExpired), StringComparison.Ordinal);
    }

    [Fact] // PEN-25-AC2 control: before the expiry the job changes nothing (the account stays active)
    public async Task PEN25_AC2_Control_GivenActiveAccount_WhenJobRunsBeforeExpiry_ThenUnchanged()
    {
        var (x, _, _, account, _) = await SetupAsync("p25-ac2c");
        await ExpiryJobAsync(x.Org, Local(20, 16, 55));
        Assert.Equal("sign_only|active|0", await AccountRowAsync(x.Org, account));
    }

    // ============================================================================ AC3

    [Fact] // PEN-25-AC3: Jordan signs at 17:02 before the job ran (403 signature_account_expired); an expiry 18 days out (more than 7) is 422 sign_only_expiry_too_long; an unauthenticated signing is 401; Jordan opening a record without a slot gets the random-id 404; nothing stored
    public async Task PEN25_AC3_GivenRefusedCases_WhenAttempted_ThenCodesAndNothingStored()
    {
        var (x, dana, rec, _, jordan) = await SetupAsync("p25-ac3");
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, rec, 1);
        Now = Local(20, 17, 2);
        await R9Calc.RefusedAsync(await SignAsync(fx, jordan, rec, 2, F.Both), 403, AccountExpired, null, "after expiry, job not yet run");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 2));

        Now = Day16(10);
        await R9Calc.RefusedAsync(await CreateSignOnlyAsync(x.AdminA, "Long Stay", $"long.{Hex(6)}@outside.test", Extension, 2, Local(5, 17, month: 2)), 422, SoExpiryTooLong, null, "18 days");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.external_account"));

        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSigAsync(anon, rec, SigBody(2, 1, fx.Password, null))).StatusCode);
        var hidden = await RecordAsync(dana.Client, x, Extension, "EXT-H", new() { ["reason"] = "hidden" });
        Assert.Equal(await UnknownBodyAsync(jordan.Client, $"{PackRecords}/{Guid.CreateVersion7()}"), await Inv.NotFoundBodyAsync(await jordan.Client.GetAsync($"{PackRecords}/{hidden}"), "no slot"));
    }

    [Fact] // PEN-25-AC3 / D10: a slot whose rule has no sign_only_max_days refuses a sign-only account (422 sign_only_not_allowed_for_slot)
    public async Task PEN25_AC3_GivenSlotWithoutCap_WhenCreatingAccount_Then422()
    {
        var x = await OrgAsync(fx, "p25-nocap");
        Now = Day16(8);
        await R9Calc.RefusedAsync(await CreateSignOnlyAsync(x.AdminA, "No Cap", $"nocap.{Hex(6)}@outside.test", Extension, 1, Local(20, 17)), 422, "sign_only_not_allowed_for_slot", null, "slot 1 has no cap");
    }

    // ============================================================================ AC4

    [Fact] // PEN-25-AC4: on 01-19 the administrator extends to 01-24 17:00 with a reason: same id, extended_count 1, identity.signonlyaccount.extended carries old and new dates and the reason; after expiry an extension is 422 sign_only_expired
    public async Task PEN25_AC4_GivenActiveAccount_WhenExtendedThenAfterExpiry_ThenSameAccountThenRefused()
    {
        var (x, _, _, account, _) = await SetupAsync("p25-ac4");
        Now = Local(19, 10);
        const string reason = "Official on leave until Monday (QA)";
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{SignOnly}/{account}/extend", new { expiresAt = Local(24, 17), reason }), "extend");
        Assert.Equal("sign_only|active|1", await AccountRowAsync(x.Org, account));
        var view = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{SignOnly}/{account}"), "GET account");
        Assert.Equal(Local(24, 17), DateTimeOffset.Parse(R9Calc.S(view, "expiresAt")!, System.Globalization.CultureInfo.InvariantCulture));
        var text = await R2Pack.AuditTextAsync(fx, x.Org, SoExtended, account);
        Assert.Contains(reason, text, StringComparison.Ordinal);
        Assert.Contains("2027-01-20", text, StringComparison.Ordinal);
        Assert.Contains("2027-01-24", text, StringComparison.Ordinal);

        await ExpiryJobAsync(x.Org, Local(24, 17, 5));
        Now = Local(24, 18);
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{SignOnly}/{account}/extend", new { expiresAt = Local(25, 17), reason }), 422, SoExpiredCode, null, "extend an expired account");
    }

    // ============================================================================ AC5

    [Fact] // PEN-25-AC5: B's administrator and B's sign-only user read, assign, sign or extend with A's ids: the same 404; nothing changes in A; B's job run deactivates only B's accounts; NC: A's administrator reads them
    public async Task PEN25_AC5_GivenOtherOrganization_WhenUsingIds_Then404AndOwnJobOnly()
    {
        var (a, _, rec, account, _) = await SetupAsync("p25-ac5a");
        var b = await OrgAsync(fx, "p25-ac5b");
        Now = Day16(8);
        var (bAccount, bJordan) = await SignOnlyPersonAsync(fx, b, "Jules", Local(20, 17));
        var unknown = await UnknownBodyAsync(b.AdminA, $"{SignOnly}/{Guid.CreateVersion7()}");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await b.AdminA.GetAsync($"{SignOnly}/{account}"), "B reads A's account"));
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(b.AdminA, $"{SignOnly}/{account}/extend", new { expiresAt = Local(22, 17), reason = "stranger" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(b.AdminA, $"{PackRecords}/{rec}/slot-assignments", new { slotNo = 2, userId = bJordan.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SignAsync(fx, bJordan, rec, 2, F.Both, version: 1)).StatusCode);
        Assert.DoesNotContain(await R9Calc.ListAsync(b.AdminA, SignOnly), r => R9Calc.G(r, "id") == account);
        Assert.Equal("sign_only|active|0", await AccountRowAsync(a.Org, account));

        await ExpiryJobAsync(b.Org, Local(20, 17, 5));
        Assert.Equal("sign_only|expired|0", await AccountRowAsync(b.Org, bAccount));
        Assert.Equal("sign_only|active|0", await AccountRowAsync(a.Org, account));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{SignOnly}/{account}")).StatusCode); // NC1
    }

    // ============================================================================ AC6

    [Fact] // PEN-25-AC6: two parallel signings of slot 1 by the same person with different operation ids: exactly one stored (the other 409 signature_already_signed); a stale version is 409 record_version_changed; a replay returns the stored signature; the stored record_version is the current one
    public async Task PEN25_AC6_GivenParallelAndStale_WhenSigning_ThenOneRowStaleRefusedReplayStored()
    {
        var x = await OrgAsync(fx, "p25-ac6");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        var stale = await VersionAsync(dana.Client, rec);
        var rv = R2Pack.RowVersion(await R2Pack.GetAsync(dana.Client, rec));
        await R9Calc.OkAsync(await R2Pack.PatchAsync(dana.Client, rec, new() { ["root_cause"] = "worn seal, second look" }, rv), "edit bumps the version");
        var current = await VersionAsync(dana.Client, rec);
        Assert.True(current > stale, $"control: an edit moves the record version ({stale} -> {current})");

        await R9Calc.RefusedAsync(await PostSigAsync(dana.Client, rec, SigBody(1, stale, fx.Password, null)), 409, VersionChanged, "The record changed since you opened it.", "stale version");
        var op = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(PostSigAsync(dana.Client, rec, SigBody(1, current, fx.Password, null), op), PostSigAsync(dana.Client, rec, SigBody(1, current, fx.Password, null)));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, results.Count(r => (int)r.StatusCode == 409));
        Assert.Contains(AlreadySigned, string.Concat(await Task.WhenAll(results.Select(r => r.Content.ReadAsStringAsync()))), StringComparison.Ordinal);
        Assert.Equal(1L, await SigCountAsync(fx, x.Org, rec));
        var stored = await SigIdAsync(fx, x.Org, rec, 1);
        if (results[0].IsSuccessStatusCode) Assert.Equal(stored, R9Calc.Id(await R9Calc.OkAsync(await PostSigAsync(dana.Client, rec, SigBody(1, current, fx.Password, null), op), "replay")));
        Assert.Equal(current.ToString(System.Globalization.CultureInfo.InvariantCulture), (await SigRowsAsync(fx, x.Org, rec)).Single().Split('|')[2]);
    }

    // ============================================================================ AC7

    [Fact] // PEN-25-AC7: with identity.signonlyaccount.created refused the account is not created; with identity.signonlyaccount.expired refused the job leaves the account active; audit rows carry ids, never the password or code
    public async Task PEN25_AC7_GivenForcedAuditFailures_WhenCreatingAndExpiring_ThenRolledBack()
    {
        var x = await OrgAsync(fx, "p25-ac7");
        Now = Day16(8);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, SoCreated, () => CreateSignOnlyAsync(x.AdminA, "Rolled Back", $"rb.{Hex(6)}@outside.test", Extension, 2, Expiry));
        Assert.False(res.IsSuccessStatusCode, $"creation with the audit refused must fail: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.external_account"));

        var (account, _) = await SignOnlyPersonAsync(fx, x, "Jordan", Expiry);
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, SoExpired, async () =>
        {
            await Record.ExceptionAsync(() => ExpiryJobAsync(x.Org, Local(20, 17, 5)));
            return 0;
        });
        Assert.Equal("sign_only|active|0", await AccountRowAsync(x.Org, account));
        Assert.DoesNotContain(fx.Password, await R2Pack.AuditTextAsync(fx, x.Org, SoCreated, account), StringComparison.Ordinal);
    }
}
