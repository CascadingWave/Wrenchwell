using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-24 (Run 15 below-the-bar note 3; ruling RS-R16-24, conservative = no leak, the deadlock is stated; spec R4 4 FX16-24): the
/// policy acknowledgment routes follow the restricted-document rule (REC-46). World: R15c E1 (regulated_records on, Dana and Rosalie attested,
/// 08:00 of 2027-01-18). Two policy types are in regulated_records.policy_ack_document_kinds: esign_policy ("E-signature policy", RESTRICTED via
/// regulated_records.restricted_document_types = [esign_policy]) and records_policy ("Records handling", not restricted). The restricted roles keep
/// their shipped default (Administrator, Read-only/Auditor): the entry's role "Quality" is played by Administrator, Quinn Ward is an Administrator
/// baseline person, Sam Reed is Dana (pack_records signer, no Administrator role). Both settings are drafted by administrator A and approved by B.
/// Contract (exact, the Developer builds to it):
///  - pending: no item for a document whose "Controlled document type" value id is in RestrictedDocuments.HiddenTypeValueIdsAsync of the caller;
///  - acknowledge of such a document: the unknown-id 404 (same body as a random id), no row, no audit row naming the document;
///  - list (?documentId=): non-auditors never see rows of a hidden document (an auditor with audit.view at all sites keeps reading, RP-R4-7);
///  - the signing gate still answers 409 policy_ack_required; the documents[] entry of a hidden policy carries documentId and revisionNo and
///    title null (or absent); the detail adds <see cref="RestrictedSentence"/>; the one records.signature.refused row names the document id and
///    never the title.
/// Red first: AC1 (listed), AC2 (acknowledged, 201) and AC4 (title in the 409 body; no document id in the refusal row). AC3 is a pin.
/// </summary>
public sealed class Run16RoundR4PolicyAckRestrictedTests(TestDatabase fx)
{
    public const string RestrictedSentence = "One of these policies is restricted: ask an administrator to give you access, or to review the restricted-document roles.";

    private const string KeyRestrictedTypes = "regulated_records.restricted_document_types";

    private sealed record World(R15c.W W, Guid Esig, Guid Records, string EsigTitle, string RecordsTitle);

    private Task<string> TitleAsync(Guid org, Guid doc) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT title FROM app.document WHERE id = @d", ("d", doc)));

    /// <summary>
    /// The FX16-24 world: E-signature policy (esign_policy) and Records handling (records_policy) registered by administrator A, both kinds required
    /// (policy_ack_document_kinds), then (unless <paramref name="restrict"/> is false) esign_policy made restricted. <paramref name="beforeRestrict"/>
    /// runs between registration and the restriction (Dana's acknowledgment made while she could still read it).
    /// </summary>
    private async Task<World> WorldAsync(string key, bool restrict = true, Func<R15c.W, Guid, Task>? beforeRestrict = null)
    {
        var w = await R15c.WorldAsync(fx, key);
        var recordsType = await R5.ListValueAsync(fx, w.X, "Controlled document type", "records_policy", "Records handling policy");
        var esig = await PolicyAsync(fx, w.X, "E-signature policy");
        var registered = await R9Calc.OkAsync(await R5.RegisterAsync(w.X.AdminA, R5.RegisterForm("Records handling " + Hex(4), recordsType, null, w.X.AdminAId, 12, "2028-01-31")), "register Records handling");
        var records = R9Calc.G(registered, "documentId") ?? R9Calc.Id(registered);
        await R15b.SettingAsync(w.X, KeyAckKinds, null, new[] { PolicyType, "records_policy" });
        if (beforeRestrict is not null) await beforeRestrict(w, esig);
        if (restrict) await R15b.SettingAsync(w.X, KeyRestrictedTypes, null, new[] { PolicyType });
        return new World(w, esig, records, await TitleAsync(w.X.Org, esig), await TitleAsync(w.X.Org, records));
    }

    private static JsonObject[] Documents(string body)
    {
        var json = JsonNode.Parse(body);
        var docs = json?["documents"] as JsonArray ?? json?["extensions"]?["documents"] as JsonArray;
        Assert.True(docs is not null, "the 409 carries documents[]: " + body);
        return [.. docs!.OfType<JsonObject>()];
    }

    [Fact] // FX16-24-AC1 (red first: both listed today): Sam (Dana, no Administrator role) reads pending: only "Records handling" is listed, the restricted E-signature policy is not
    public async Task FX16_24_AC1_GivenRestrictedPolicy_WhenPendingReadWithoutRole_ThenOnlyUnrestrictedListed()
    {
        var x = await WorldAsync("r16-r4-pa1");
        var pending = await R9Calc.ListAsync(x.W.Dana.Client, Pending);
        Assert.Contains(pending, p => R9Calc.G(p, "documentId") == x.Records);
        Assert.DoesNotContain(pending, p => R9Calc.G(p, "documentId") == x.Esig);
        var raw = await (await x.W.Dana.Client.GetAsync(Pending)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(x.Esig.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.EsigTitle, raw, StringComparison.Ordinal);
    }

    [Fact] // FX16-24-AC1 (list, red first): Dana acknowledged the E-signature policy while it was readable; once restricted her list (?documentId=) no longer shows that row nor its title; her Records handling row stays listed (control)
    public async Task FX16_24_AC1_GivenOwnRowOfNowRestrictedPolicy_WhenListed_ThenHidden()
    {
        var x = await WorldAsync("r16-r4-pa1l", beforeRestrict: async (w, esig) => await AckOkAsync(fx, w.X, w.Dana, esig, 1));
        await AckOkAsync(fx, x.W.X, x.W.Dana, x.Records, 1);
        Assert.Equal(1L, await fx.CountAsync(x.W.X.Org, "SELECT count(*) FROM app.policy_acknowledgment WHERE user_id = @u AND document_id = @d", ("u", x.W.Dana.Id), ("d", x.Esig)));

        var hidden = await x.W.Dana.Client.GetAsync($"{Acks}?documentId={x.Esig}");
        var hiddenBody = await hidden.Content.ReadAsStringAsync();
        Assert.True(hidden.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"Dana lists the restricted policy: {(int)hidden.StatusCode} {hiddenBody}");
        Assert.DoesNotContain(x.Esig.ToString(), hiddenBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.EsigTitle, hiddenBody, StringComparison.Ordinal);
        var all = await (await x.W.Dana.Client.GetAsync(Acks)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(x.Esig.ToString(), all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(x.Records.ToString(), all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX16-24-AC2 (negative, red first: 201 today): Sam acknowledges the E-signature policy with the correct hash: the unknown-id 404 identical to a random id, no policy_acknowledgment row, no audit row naming the document
    public async Task FX16_24_AC2_GivenRestrictedPolicy_WhenAcknowledgedWithoutRole_ThenUnknown404AndNothingWritten()
    {
        var x = await WorldAsync("r16-r4-pa2");
        var hash = await FileHashAsync(fx, x.W.X.Org, x.Esig, 1);
        var random = await R15.NotFoundAsync(await AckAsync(x.W.Dana.Client, Guid.CreateVersion7(), 1, hash), "random document");
        var seq = await SeqAsync(fx, x.W.X.Org);
        Assert.Equal(random, await R15.NotFoundAsync(await AckAsync(x.W.Dana.Client, x.Esig, 1, hash), "Sam acknowledges the restricted policy"));
        Assert.Empty(await AckRowsAsync(fx, x.W.X.Org, x.W.Dana.Id, x.Esig));
        var since = await SinceAsync(fx, x.W.X.Org, seq);
        Assert.DoesNotContain(since, r => r.Contains(x.Esig.ToString(), StringComparison.OrdinalIgnoreCase) || r.Contains(x.EsigTitle, StringComparison.Ordinal));
    }

    [Fact] // FX16-24-AC3 (control, replay, pin): Quinn (Administrator, a restricted role) lists pending (the E-signature policy appears), then sends the acknowledgment twice at once: one row, the other 409 already_acknowledged; Quinn's list shows the row
    public async Task FX16_24_AC3_GivenRoleHolder_WhenListedAndAcknowledgedTwice_ThenOneRow()
    {
        var x = await WorldAsync("r16-r4-pa3");
        var quinn = await R2Pack.BaselinePersonAsync(fx, x.W.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, "Quinn");
        Assert.Contains(await R9Calc.ListAsync(quinn.Client, Pending), p => R9Calc.G(p, "documentId") == x.Esig);
        var second = await SignInAgainAsync(fx, x.W.X, quinn);
        var hash = await FileHashAsync(fx, x.W.X.Org, x.Esig, 1);
        var results = await Task.WhenAll(AckAsync(quinn.Client, x.Esig, 1, hash), AckAsync(second, x.Esig, 1, hash));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(loser, 409, AlreadyAcked, null, "the second acknowledgment at once");
        Assert.Single(await AckRowsAsync(fx, x.W.X.Org, quinn.Id, x.Esig));
        Assert.Contains(await R9Calc.ListAsync(quinn.Client, $"{Acks}?documentId={x.Esig}"), r => R9Calc.G(r, "userId") == quinn.Id);
    }

    [Fact] // FX16-24-AC4 (red first: the 409 names the title today): Sam must acknowledge the restricted policy to sign: 409 policy_ack_required with the restricted sentence, the documents entry carries documentId and revisionNo and no title; one records.signature.refused row naming the code and the document id, never the title; no signature
    public async Task FX16_24_AC4_GivenUnreadableBlockingPolicy_WhenSigning_Then409WithoutTitle()
    {
        var x = await WorldAsync("r16-r4-pa4");
        await AckOkAsync(fx, x.W.X, x.W.Dana, x.Records, 1); // only the restricted policy is missing
        var rec = await Part11RecordAsync(x.W.X, x.W.Dana.Client, "CA-R16-PA4");

        var body = await R9Calc.RefusedAsync(await SignAsync(fx, x.W.Dana, rec, 1, F.Both), 409, AckRequired, RestrictedSentence, "Sam signs without the restricted acknowledgment");
        Assert.DoesNotContain(x.EsigTitle, body, StringComparison.Ordinal);
        var entry = Documents(body).SingleOrDefault(d => R9Calc.G(d, "documentId") == x.Esig);
        Assert.True(entry is not null, "the restricted policy is still named by id: " + body);
        Assert.Equal(1, (int?)entry!["revisionNo"]);
        Assert.True(entry["title"] is null, "no title for a policy the signer may not read: " + entry.ToJsonString());
        Assert.Equal(0L, await SigCountAsync(fx, x.W.X.Org, rec));

        var text = await AuditTextAboutAsync(fx, x.W.X.Org, Refused, rec);
        var rows = text.Split(" | ", StringSplitOptions.RemoveEmptyEntries).Where(t => t.Contains(AckRequired, StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1, "exactly one refusal row naming policy_ack_required: " + text);
        Assert.Contains(x.Esig.ToString(), rows[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.EsigTitle, text, StringComparison.Ordinal);
    }

    [Fact] // FX16-24-AC4 (control): Quinn (role holder) blocked by the same policy gets the 409 WITH the title and without the restricted sentence (only the caller's hidden policies lose their title)
    public async Task FX16_24_AC4_GivenRoleHolderBlocked_WhenSigning_ThenTitleShown()
    {
        var x = await WorldAsync("r16-r4-pa4c");
        var quinn = await R2Pack.BaselinePersonAsync(fx, x.W.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, "Quinn");
        await R15b.AttestAsync(x.W.X.AdminB, quinn.Id);
        await AckOkAsync(fx, x.W.X, quinn, x.Records, 1);
        var rec = await Part11RecordAsync(x.W.X, x.W.Dana.Client, "CA-R16-PA4C");
        var body = await R9Calc.RefusedAsync(await SignAsync(fx, quinn, rec, 1, F.Both), 409, AckRequired, null, "Quinn signs without acknowledging");
        Assert.Contains(x.EsigTitle, body, StringComparison.Ordinal);
        Assert.DoesNotContain(RestrictedSentence, body, StringComparison.Ordinal);
    }

    [Fact] // FX16-24-AC4 (isolation): Bravo's administrator gets nothing of Alpha's policies: pending carries no Alpha id, acknowledging Alpha's restricted policy is the unknown-id 404, nothing is written in either organization
    public async Task FX16_24_AC4_GivenBravoUser_WhenReadingAndAcknowledging_ThenNothingOfAlpha()
    {
        var x = await WorldAsync("r16-r4-pa4i");
        var b = await R15c.WorldAsync(fx, "r16-r4-pa4ib");
        var pending = await (await b.X.AdminA.GetAsync(Pending)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(x.Esig.ToString(), pending, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.Records.ToString(), pending, StringComparison.OrdinalIgnoreCase);
        var hash = await FileHashAsync(fx, x.W.X.Org, x.Esig, 1);
        var random = await R15.NotFoundAsync(await AckAsync(b.X.AdminA, Guid.CreateVersion7(), 1, hash), "random document");
        Assert.Equal(random, await R15.NotFoundAsync(await AckAsync(b.X.AdminA, x.Esig, 1, hash), "Bravo acknowledges Alpha's restricted policy"));
        Assert.Equal(0L, await fx.CountAsync(x.W.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));
    }
}
