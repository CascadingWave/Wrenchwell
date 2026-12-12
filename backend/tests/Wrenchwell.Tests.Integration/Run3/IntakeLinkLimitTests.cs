using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3 close, the link's own rate limits as link settings (Developer ruling; Requests spec 5.1, WRQ-12). SaveIntakeLink (POST
/// and PUT /admin/requests/intake-links) accepts the optional ratePerIpHour (1-100), ratePerLinkHour (1-1000), ratePerContactDay
/// (1-50), safetyBypassPerLinkHour (1-50) and safetyBypassPerContactDay (1-20); out of range is 422 with the field named; the link
/// view returns them (null = the rule default); a change writes requests.intakelink.updated with old and new values; the public
/// limiter uses the link's value (rate limit tests of R2a: one simulated client address per PublicClient); rotation keeps them.
/// </summary>
public sealed class IntakeLinkLimitTests(TestDatabase fx)
{
    private static readonly string[] Fields = ["ratePerIpHour", "ratePerLinkHour", "ratePerContactDay", "safetyBypassPerLinkHour", "safetyBypassPerContactDay"];

    private static Dictionary<string, object?> WithLimits(Dictionary<string, object?> body, int? ip = null, int? link = null, int? contact = null, int? bypassLink = null, int? bypassContact = null)
    {
        body["ratePerIpHour"] = ip;
        body["ratePerLinkHour"] = link;
        body["ratePerContactDay"] = contact;
        body["safetyBypassPerLinkHour"] = bypassLink;
        body["safetyBypassPerContactDay"] = bypassContact;
        return body;
    }

    /// <summary>The PUT body: the editable fields copied from the view, then the given changes.</summary>
    private static Dictionary<string, object?> PutBody(JsonObject v, params (string Key, object? Value)[] changes)
    {
        var body = new Dictionary<string, object?>
        {
            ["siteId"] = (string?)v["siteId"], ["label"] = (string?)v["label"], ["scopeLocationId"] = (string?)v["scopeLocationId"],
            ["emergencyNotice"] = (string?)v["emergencyNotice"], ["showSiteName"] = (bool?)v["showSiteName"], ["holdUnknownContacts"] = (bool?)v["holdUnknownContacts"],
            ["expiresAt"] = (string?)v["expiresAt"], ["rowVersion"] = (int?)v["rowVersion"],
        };
        foreach (var f in Fields) body[f] = (int?)v[f];
        foreach (var (k, val) in changes) body[k] = val;
        return body;
    }

    [Fact] // POST accepts the five limits and the view returns them; a link created without them shows null (rule default)
    public async Task WRQ12_GivenLimitsOnCreate_WhenRead_ThenReturnedAndNullMeansDefault()
    {
        var x = await SetupAsync(fx, "r3c-lim-create");
        var set = await CreateLinkAsync(x.Admin, WithLimits(NewLink(x), 12, 200, 7, 9, 3));
        var view = await LinkViewAsync(x.Admin, set.Id);
        Assert.Equal([12, 200, 7, 9, 3], Fields.Select(f => (int?)view[f]).ToArray());

        var plain = await LinkViewAsync(x.Admin, (await CreateLinkAsync(x.Admin, NewLink(x))).Id);
        Assert.All(Fields, f => Assert.Null((int?)plain[f]));
    }

    public static TheoryData<string, int> OutOfRange() => new()
    {
        { "ratePerIpHour", 0 }, { "ratePerIpHour", 101 }, { "ratePerLinkHour", 0 }, { "ratePerLinkHour", 1001 }, { "ratePerContactDay", 0 },
        { "ratePerContactDay", 51 }, { "safetyBypassPerLinkHour", 0 }, { "safetyBypassPerLinkHour", 51 }, { "safetyBypassPerContactDay", 0 },
        { "safetyBypassPerContactDay", 21 }, { "ratePerIpHour", -1 },
    };

    [Theory] // boundaries: below 1 and above the maximum are 422 naming the field, on POST and on PUT; nothing is created or changed
    [MemberData(nameof(OutOfRange))]
    public async Task WRQ12_GivenOutOfRangeLimit_WhenSaved_Then422WithFieldAndNothingWritten(string field, int value)
    {
        var x = await SetupAsync(fx, "r3c-lim-range");
        var body = NewLink(x);
        body[field] = value;
        var created = await x.Admin.PostAsync(Links, body);
        await WoQa.FieldErrorAsync(created, field, $"POST {field}={value}");

        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var before = await LinkViewAsync(x.Admin, link.Id);
        await WoQa.FieldErrorAsync(await x.Admin.PutAsync($"{Links}/{link.Id}", PutBody(before, (field, value))), field, $"PUT {field}={value}");
        var after = await LinkViewAsync(x.Admin, link.Id);
        Assert.Null((int?)after[field]);
        Assert.Equal((int?)before["rowVersion"], (int?)after["rowVersion"]);
    }

    [Fact] // the maxima are accepted (100, 1000, 50, 50, 20) and the minimum 1
    public async Task WRQ12_GivenBoundaryLimits_WhenSaved_ThenAccepted()
    {
        var x = await SetupAsync(fx, "r3c-lim-edge");
        var max = await LinkViewAsync(x.Admin, (await CreateLinkAsync(x.Admin, WithLimits(NewLink(x), 100, 1000, 50, 50, 20))).Id);
        Assert.Equal([100, 1000, 50, 50, 20], Fields.Select(f => (int?)max[f]).ToArray());
        var min = await LinkViewAsync(x.Admin, (await CreateLinkAsync(x.Admin, WithLimits(NewLink(x), 1, 1, 1, 1, 1))).Id);
        Assert.Equal([1, 1, 1, 1, 1], Fields.Select(f => (int?)min[f]).ToArray());
    }

    [Fact] // a change by PUT is saved and audited (requests.intakelink.updated with old and new values); clearing back to null restores the default
    public async Task WRQ12_GivenLimitChange_WhenPut_ThenSavedAndAuditedWithOldAndNew()
    {
        var x = await SetupAsync(fx, "r3c-lim-put");
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var v = await LinkViewAsync(x.Admin, link.Id);

        var saved = ViewOf(await WoQa.OkAsync(await x.Admin.PutAsync($"{Links}/{link.Id}", PutBody(v, ("ratePerIpHour", 37), ("ratePerLinkHour", 444))), "PUT limits"));
        Assert.Equal(37, (int?)saved["ratePerIpHour"]);
        Assert.Equal(444, (int?)saved["ratePerLinkHour"]);
        var audit = await Tq.AuditAllTextAsync(fx, x.Org, "requests.intakelink.updated", link.Id);
        Assert.Contains("37", audit, StringComparison.Ordinal);
        Assert.Contains("444", audit, StringComparison.Ordinal);
        Assert.Contains("rate", audit, StringComparison.OrdinalIgnoreCase);

        var cleared = ViewOf(await WoQa.OkAsync(await x.Admin.PutAsync($"{Links}/{link.Id}", PutBody(await LinkViewAsync(x.Admin, link.Id), ("ratePerIpHour", null))), "PUT clear"));
        Assert.Null((int?)cleared["ratePerIpHour"]);
        Assert.Equal(444, (int?)cleared["ratePerLinkHour"]);
    }

    [Fact] // a planner (no requests.administer) cannot change the limits (403); organization B gets 404; nothing changes
    public async Task WRQ12_GivenUnpermittedOrOtherOrg_WhenPuttingLimits_ThenRefused()
    {
        var x = await SetupAsync(fx, "r3c-lim-neg");
        var b = await SetupAsync(fx, "r3c-lim-neg-b");
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var v = await LinkViewAsync(x.Admin, link.Id);
        var pln = await R3bQa.UserAsync(fx, x.W, "PLN", "pln");

        await WoQa.RefusedAsync(await pln.Client.PutAsync($"{Links}/{link.Id}", PutBody(v, ("ratePerIpHour", 100))), HttpStatusCode.Forbidden, null, "planner PUT");
        await WoQa.RefusedAsync(await b.Admin.PutAsync($"{Links}/{link.Id}", PutBody(v, ("ratePerIpHour", 100))), HttpStatusCode.NotFound, null, "org B PUT");
        Assert.Null((int?)(await LinkViewAsync(x.Admin, link.Id))["ratePerIpHour"]);
    }

    [Fact] // the limiter uses the link's value: with ratePerIpHour 12 the 11th and 12th form loads from one address pass (the rule default 10 would refuse the 11th); the 13th is 429
    public async Task WRQ12_GivenLinkPerIpTwelve_WhenElevenFormLoadsFromOneAddress_ThenPassAndThirteenthRefused()
    {
        var x = await SetupAsync(fx, "r3c-lim-ip");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, WithLimits(NewLink(x), ip: 12));
        var c = PublicClient(fx);

        for (var i = 1; i <= 12; i++)
        {
            var res = await GetFormAsync(c, link.Token);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"form load {i} of 12 from one address: {(int)res.StatusCode}");
        }

        var over = await GetFormAsync(c, link.Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    [Fact] // control: a link without its own value keeps the rule default (the 11th form load from one address is 429)
    public async Task WRQ12_GivenNoLinkValue_WhenElevenFormLoads_ThenRuleDefaultApplies()
    {
        var x = await SetupAsync(fx, "r3c-lim-default");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx);
        for (var i = 1; i <= 10; i++) Assert.Equal(HttpStatusCode.OK, (await GetFormAsync(c, link.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetFormAsync(c, link.Token)).StatusCode);
    }

    [Fact] // rotation keeps the link's limits on the new link
    public async Task WRQ12_GivenLimits_WhenRotated_ThenNewLinkKeepsThem()
    {
        var x = await SetupAsync(fx, "r3c-lim-rotate");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, WithLimits(NewLink(x), 15, 300, 6, 8, 2));

        var rotated = await WoQa.OkAsync(await ActAsync(x.Admin, link.Id, "rotate"), "rotate");
        var fresh = await LinkViewAsync(x.Admin, IdOf(rotated));
        Assert.Equal([15, 300, 6, 8, 2], Fields.Select(f => (int?)fresh[f]).ToArray());
    }
}
