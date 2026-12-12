using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4, HCF-41 (time-limited auditor access: view-only, no export at all, audited extension, printable access log; spec 2.7, 4.5; HR25,
/// HR26; F1515, F1523, SA-12). Red first: the access-log route and the R4 record types are new; the account itself is REUSE (Run 9 R3/R4).
/// CONTRACT: HR4 L8. QA alignment (disclosed): HCF-41-AC7 (MFA) is pinned structurally in Run13bFx13bTests (the platform rule
/// security/mfa.required_for_staff cannot be turned off per organization in a test, R6gRuleOverrideTests:64-90; F1515 makes the external factor a
/// code rule), and every account here already signs in through enrolment (R4P.ExternalPersonAsync).
/// </summary>
public sealed class HealthcareR4AuditorTests(TestDatabase fx)
{
    private static string ListPath(Guid site) => $"{PackRecords}?siteId={site}&pageSize=200";

    [Fact] // HCF-41-AC1: Lee (Main Hospital, the three R4 types, 2026-01-01..2026-11-27) sees the R4 records at Main Hospital and nothing at North Annex (empty, not an error); an audited detail read writes records.packrecord.viewed
    public async Task HCF41_AC1_GivenAuditor_WhenListing_ThenScopedRecordsOnly()
    {
        var r = await R4WorldAsync(fx, "41a1", At(11, 2, 9));
        var main = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var annex = await RecordOkAsync(r.Omar.Client, AgencyInspection, r.Annex, "Annex agency inspection", AgencyFields(await CertificateAsync(fx, r.W)));
        Now = At(11, 20, 9);
        var (_, lee) = await AuditorAsync(fx, r);
        var mainList = R9Calc.Items((await R9Calc.OkAsync(await lee.Client.GetAsync(ListPath(r.Main)), "Lee lists Main Hospital"))["items"]);
        Assert.Contains(mainList, i => R9Calc.S(i, "id") == main.ToString());
        var annexAnswer = await lee.Client.GetAsync(ListPath(r.Annex));
        Assert.True(annexAnswer.IsSuccessStatusCode, $"North Annex is empty, not an error: {(int)annexAnswer.StatusCode}");
        Assert.DoesNotContain(R9Calc.Items((await ApiClient.JsonAsync(annexAnswer))["items"]), i => R9Calc.S(i, "id") == annex.ToString());
        var before = await AuditAsync(fx, r.W, Viewed, main);
        await R9Calc.OkAsync(await lee.Client.GetAsync($"{PackRecords}/{main}"), "Lee reads the agency record");
        Assert.Equal(before + 1, await AuditAsync(fx, r.W, Viewed, main));
    }

    [Fact] // HCF-41-AC2: the site packet, the generic export route and a report export each answer 403 for Lee; nothing is queued
    public async Task HCF41_AC2_GivenAuditor_WhenAnyExport_Then403()
    {
        var r = await R4WorldAsync(fx, "41a2", At(11, 2, 9));
        var main = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        Now = At(11, 20, 9);
        var (_, lee) = await AuditorAsync(fx, r);
        Assert.Equal(HttpStatusCode.Forbidden, (await PacketAsync(lee.Client, r.Main)).StatusCode);
        var record = await R9Calc.OpPostAsync(lee.Client, Exports, new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = "pack_record", ["entityId"] = main, ["formats"] = new[] { "readable" }, ["deliveredTo"] = null, ["cover"] = true,
        });
        Assert.Equal(HttpStatusCode.Forbidden, record.StatusCode);
        var report = await lee.Client.GetAsync($"{Reports}/{HR3.DoorReport}/export.csv?siteId={r.Main}");
        Assert.True(report.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a report export is refused: {(int)report.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(r.Org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet'"));
    }

    [Fact] // HCF-41 content (F1523): the role template hcf_auditor holds view verbs only (no export, no create, edit, sign or approve)
    public void HCF41_GivenAuditorTemplate_ThenViewVerbsOnly()
    {
        var t = Item(Root(), "role_templates", AuditorTemplate);
        var verbs = (t["grants"] as JsonArray ?? []).OfType<JsonObject>().Select(g => (string?)g["verb"] ?? string.Empty).ToList();
        Assert.NotEmpty(verbs);
        Assert.All(verbs, v => Assert.Equal("view", v));
    }

    [Fact] // HCF-41-AC3: the account expired at the end of 2026-12-04; Lee's sign-in on 2026-12-05 fails; Hannah's admin extends it to 2026-12-06 ("Survey continues"): the same account is active again, one extension audit row, no second account
    public async Task HCF41_AC3_GivenExpiredAccount_WhenExtended_ThenSameAccountReactivated()
    {
        var r = await R4WorldAsync(fx, "41a3", At(11, 2, 9));
        Now = At(11, 20, 9);
        var (account, lee) = await AuditorAsync(fx, r);
        var accounts = await fx.CountAsync(r.Org, "SELECT count(*) FROM app.external_account");
        Now = At(12, 5, 9);
        Assert.False(await R4P.CanSignInAsync(fx, r.W.X, lee), "the expired account cannot sign in");
        var before = await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND action LIKE '%extend%'", ("e", account));
        await R9Calc.OkAsync(await R4P.ExtendAsync(r.Admin, account, Dy(12, 6), "Survey continues"), "extend the account");
        Assert.Equal(before + 1, await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND action LIKE '%extend%'", ("e", account)));
        Assert.Equal(accounts, await fx.CountAsync(r.Org, "SELECT count(*) FROM app.external_account"));
        Assert.True(await R4P.CanSignInAsync(fx, r.W.X, lee), "the same account signs in again");
    }

    [Fact] // HCF-41-AC4: Lee reads 3 records; the access log for the account lists exactly those reads (recordType, recordId, at, kind), reading it writes ONE identity.externalaccount.accesslog.read row; no patient-data key in the answer
    public async Task HCF41_AC4_GivenReads_WhenAccessLogRead_ThenExactlyTheReads()
    {
        var r = await R4WorldAsync(fx, "41a4", At(11, 2, 9));
        var ids = new List<Guid>();
        for (var n = 0; n < 3; n++) ids.Add(await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W)));
        Now = At(11, 20, 9);
        var (account, lee) = await AuditorAsync(fx, r);
        foreach (var id in ids) await R9Calc.OkAsync(await lee.Client.GetAsync($"{PackRecords}/{id}"), "Lee reads a record");
        var before = await AuditAsync(fx, r.W, AccessLogRead);
        var log = await R9Calc.OkAsync(await AccessLogAsync(r.Admin, account), "Dana reads the access log");
        var items = R9Calc.Items(log["items"]);
        Assert.Equal(ids.Select(i => i.ToString()).OrderBy(x => x), items.Where(i => R9Calc.S(i, "kind")?.Contains("view", StringComparison.OrdinalIgnoreCase) == true)
            .Select(i => R9Calc.S(i, "recordId")!).Distinct().OrderBy(x => x));
        Assert.All(items, i => Assert.True(i["recordType"] is not null && i["at"] is not null, "each row carries recordType and at: " + i.ToJsonString()));
        Assert.Equal(before + 1, await AuditAsync(fx, r.W, AccessLogRead));
        Assert.DoesNotMatch("(?i)patient|mrn|date_of_birth", log.ToJsonString());
    }

    [Fact] // HCF-41-AC5: invites with no site, no record type, no expiry, a role holding records.export and a non-pack record type are each 422; a valid invite is 201
    public async Task HCF41_AC5_GivenInvalidInvites_Then422EachValid201()
    {
        var r = await R4WorldAsync(fx, "41a5", At(11, 20, 9));
        var view = await ViewRoleAsync(r.W.X);
        var exporter = await R3Sig.RoleAsync(r.W.X, "view", "records.export");
        Dictionary<string, object?> Invite(Guid role, Guid[] sites, string[] types, string? expires) =>
            R4P.ExternalBody("Lee Park", $"lee.{Hex(6)}@auditor.example.test", role, sites, types, Dy(1, 1), Dy(11, 27), expires!);
        foreach (var (what, body) in new (string, Dictionary<string, object?>)[]
                 {
                     ("no site", Invite(view, [], R4Types, Dy(12, 4))),
                     ("no record type", Invite(view, [r.Main], [], Dy(12, 4))),
                     ("no expiry", Invite(view, [r.Main], R4Types, null)),
                     ("a role holding records.export", Invite(exporter, [r.Main], R4Types, Dy(12, 4))),
                     ("a non-pack record type", Invite(view, [r.Main], ["work_order"], Dy(12, 4))),
                 })
            Assert.True((await R4P.CreateExternalAsync(r.Admin, body)).StatusCode == HttpStatusCode.UnprocessableEntity, what + " is 422");
        Assert.Equal(HttpStatusCode.Created, (await R4P.CreateExternalAsync(r.Admin, Invite(view, [r.Main], R4Types, Dy(12, 4)))).StatusCode);
    }

    [Fact] // HCF-41-AC6: Bravo's administrator reading, log-reading or extending Alpha's account: one identical 404 body each, nothing written; the extension sent three times with OP-41: one extension row; NC1 Alpha reads; NC2 Bravo reads its own log
    public async Task HCF41_AC6_GivenBravoAndReplay_Then404AndOneExtension()
    {
        var r = await R4WorldAsync(fx, "41a6", At(11, 2, 9));
        Now = At(11, 20, 9);
        var (account, _) = await AuditorAsync(fx, r);
        var b = await BravoR4Async(fx, "41a6");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{External}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{External}/{account}"), "Bravo reads the account");
        await SameNotFoundAsync(() => AccessLogAsync(b.Admin, Guid.CreateVersion7()), () => AccessLogAsync(b.Admin, account), "Bravo reads the access log");
        Task<HttpResponseMessage> Extend(ApiClient c, Guid id, string? op = null) =>
            R9Calc.OpPostAsync(c, $"{External}/{id}/extend", new Dictionary<string, object?> { ["newExpiresOn"] = Dy(12, 6), ["reason"] = "Survey continues", ["rowVersion"] = 1 }, op);
        await SameNotFoundAsync(() => Extend(b.Admin, Guid.CreateVersion7()), () => Extend(b.Admin, account), "Bravo extends the account");
        Assert.Equal(0L, await AlphaWritesAsync(fx, r.Org, seq));
        // QA alignment (R4 review, disclosed; test-side): external_account.max_lifetime_days is 14 from the extension date, so the extension to
        // 2026-12-06 is sent on 2026-11-25 (latest allowed 2026-12-09), not on the creation day 2026-11-20 (latest 2026-12-04)
        Now = At(11, 25, 9);
        var rv = (int?)(await R4P.ExternalAsync(r.Admin, account))["rowVersion"] ?? 1;
        var op = Guid.NewGuid().ToString();
        for (var n = 0; n < 3; n++)
        {
            var res = await R9Calc.OpPostAsync(r.Admin, $"{External}/{account}/extend",
                new Dictionary<string, object?> { ["newExpiresOn"] = Dy(12, 6), ["reason"] = "Survey continues", ["rowVersion"] = rv }, op);
            Assert.True(res.IsSuccessStatusCode, $"extend send {n + 1}: {(int)res.StatusCode} {await TextAsync(res)}");
        }

        Assert.Equal(1L, await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND action LIKE '%extend%'", ("e", account)));
        await R9Calc.OkAsync(await AccessLogAsync(r.Admin, account), "NC1");
        var (bAccount, _) = await AuditorAsync(fx, b, "BravoAuditor");
        await R9Calc.OkAsync(await AccessLogAsync(b.Admin, bAccount), "NC2");
    }
}
