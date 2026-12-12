using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;
using static Wrenchwell.Tests.Integration.Run3.R7bQa;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7b integration (QA, red first; R7b contract F136, F137, "Tests"):
/// 1. CO-C AC2 (F136): a throttled ACS post is redirected (303) to the sign-in page with a bare query flag instead of the JSON 429;
///    an ACS post inside the window is unchanged (303 to the neutral refusal); a credential route keeps its JSON 429 (unchanged).
/// 2. F137 checklist template events: checklists.template.created once on create; checklists.template.attached once per template
///    copied onto a new order (explicit choice and auto-attach rule); none for an order without a checklist.
/// 3. F137 intake link rotation grace from rule data intake.rotation_grace_days_max (default 30, range 1-90): the default allows 30;
///    an organization value of 10 refuses 11 (422 on graceDays, nothing rotated) and allows 10; a value above the range is held to 90.
/// Assumptions Q1-Q3 in R7bQa.cs. Already tested elsewhere (cited, not repeated): CO-C AC1 and the own policy
/// (IntakeRateLimitTests.COC_*), CO-C AC3 (IntakeRateLimitTests public-route policy enumeration), grace 31 / negative / missing
/// reason refused at the default (IntakeLinkTests.L4_GivenBadGrace_WhenRotated_Then422AndNotRotated).
/// </summary>
public sealed class R7bCarryOverTests(TestDatabase fx)
{
    // ============================================================================ 1. CO-C AC2: the throttled ACS redirects

    [Fact] // CO-C-AC2 / F136: the 21st ACS post from one address (window 20 per 60 s) is a 303 to /sign-in with a bare flag, not the JSON 429; nothing says which limit
    public async Task COC_AC2_GivenAcsBucketExhausted_WhenAnotherAcsPostArrives_ThenRedirectedToSignInWithFlagNotJson429()
    {
        await using var host = LimitedHost(fx);
        var address = Address();
        for (var i = 1; i <= 20; i++)
        {
            var inside = await AcsPostAsync(host, address);
            Assert.True(inside.StatusCode == HttpStatusCode.SeeOther, $"ACS post {i} of 20 inside the window: expected 303, got {(int)inside.StatusCode}");
        }

        var res = await AcsPostAsync(host, address);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.SeeOther, $"throttled ACS: expected 303 (browser form POST from the IdP), got {(int)res.StatusCode}: {body}");
        var location = LocationOf(res);
        Assert.Matches(@"^/sign-in\?", location);
        Assert.DoesNotContain("sso=refused", location, StringComparison.Ordinal); // a distinct notice ("Too many sign-in attempts - wait a minute and try again")
        Assert.Matches(new Regex(@"^/sign-in\?([a-z_]+=[A-Za-z0-9_\-]+&)?[a-z_]+=[a-z_]+$"), location); // one flag, no detail
        foreach (var word in new[] { "acs", "saml", "credential", "limit", "policy", "20", "60" })
        {
            Assert.DoesNotContain(word, location, StringComparison.OrdinalIgnoreCase); // AC2: the response never reveals which limit was hit
        }

        Assert.NotEqual("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("rate-limited", body, StringComparison.Ordinal);
    }

    [Fact] // CO-C-AC2 / F136 control: an ACS post inside the window is unchanged (303 to the one neutral refusal for a bad assertion)
    public async Task COC_AC2_GivenAcsNotThrottled_WhenPosted_ThenUnchangedNeutralRefusal()
    {
        await using var host = LimitedHost(fx);
        var res = await AcsPostAsync(host, Address());
        Assert.Equal(HttpStatusCode.SeeOther, res.StatusCode);
        Assert.Matches(@"^/sign-in\?(org=[^&]+&)?sso=refused$", LocationOf(res));
    }

    [Fact] // F136 "the limiter itself is unchanged": the password sign-in route still answers the JSON 429 with Retry-After once its own bucket is used up
    public async Task COC_AC2_GivenCredentialsBucketExhausted_WhenSignInPosted_ThenStillJson429()
    {
        await using var host = LimitedHost(fx);
        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = Address();
        var email = $"nobody.{Guid.NewGuid():N}"[..20] + "@qa-alpha.test";
        HttpResponseMessage last = null!;
        for (var i = 0; i < 21; i++) last = await c.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = "wrong-" + i });
        var text = await last.Content.ReadAsStringAsync();
        Assert.True(last.StatusCode == HttpStatusCode.TooManyRequests, $"21st sign-in: expected 429, got {(int)last.StatusCode}: {text}");
        Assert.True(last.Headers.TryGetValues("Retry-After", out _), "429 carries Retry-After");
        Assert.Contains("rate-limited", text, StringComparison.Ordinal);
    }

    // ============================================================================ 2. F137: checklist template events

    [Fact] // F137 / Checklists spec events: creating a template writes checklists.template.created once (drafted is still written for version 1)
    public async Task CHK_GivenTemplateCreated_WhenAudited_ThenCreatedWrittenOnce()
    {
        var x = await WoQa.SetupAsync(fx, "r7b-chk-created");
        var (t, _) = await DraftAsync(x.Admin, Unique("R7b created event"), [Step("check", "Guard in place")]);
        Assert.Equal(1L, await TemplateAuditAsync(fx, x.Org, "checklists.template.created", t));
        Assert.True(await TemplateAuditAsync(fx, x.Org, "checklists.template.drafted", t) >= 1, "TV1 drafted is unchanged");
    }

    [Fact] // F137 / Checklists spec 5: a template chosen explicitly on a new order writes checklists.template.attached once, naming the order and the template
    public async Task CHK_GivenExplicitChoice_WhenOrderCreated_ThenAttachedOncePerTemplate()
    {
        var x = await WoQa.SetupAsync(fx, "r7b-chk-attached");
        var (t1, _) = await PublishedAsync(x.Admin, Unique("R7b attach one"), [Step("check", "Belt tension")]);
        var (t2, _) = await PublishedAsync(x.Admin, Unique("R7b attach two"), [Step("check", "Guard refitted")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "draft", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t1, t2));

        Assert.Equal(1L, await AttachedAsync(fx, x.Org, wo, t1));
        Assert.Equal(1L, await AttachedAsync(fx, x.Org, wo, t2));
        Assert.Equal(2L, await AttachedToOrderAsync(fx, x.Org, wo));
    }

    [Fact] // F137: a template copied by an auto-attach rule (asset class) also writes checklists.template.attached
    public async Task CHK_GivenAutoAttachRule_WhenOrderCreatedOnAssetOfClass_ThenAttachedWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r7b-chk-auto");
        var (cls, asset, _) = await ClassAssetAsync(fx, x, "R7b conveyor");
        var (t, _) = await PublishedAsync(x.Admin, Unique("R7b conveyor pre-use"), [Step("check", "Pull cord works")], attachments: [Attach("asset_class", cls, autoAttach: true)]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "draft", WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]));

        Assert.Equal(1L, await StepRowsAsync(fx, x.Org, wo)); // control: the rule copied the template
        Assert.Equal(1L, await AttachedAsync(fx, x.Org, wo, t));
    }

    [Fact] // F137 negative: an order with no checklist writes no attached event
    public async Task CHK_GivenOrderWithoutChecklist_WhenCreated_ThenNoAttachedEvent()
    {
        var x = await WoQa.SetupAsync(fx, "r7b-chk-none");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "draft", WoQa.NewWo(x, type: x.TypeCorrective));
        Assert.Equal(0L, await StepRowsAsync(fx, x.Org, wo));
        Assert.Equal(0L, await AttachedToOrderAsync(fx, x.Org, wo));
    }

    // ============================================================================ 3. F137: rotation grace from rule data

    [Fact] // F137: at the default (30) a 30-day grace with a reason is accepted (boundary); 31 is refused in IntakeLinkTests.L4_GivenBadGrace
    public async Task GRACE_GivenDefaultRule_WhenRotatedWith30Days_ThenRotatedWithGraceUntil()
    {
        var x = await SetupAsync(fx, "r7b-grace-default");
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var res = await RotateWithGraceAsync(x, link.Id, 30);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate 30 days: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("retired", await fx.LinkStatusAsync(x.Org, link.Id));
        var grace = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT grace_until FROM app.intake_link WHERE id = @i", ("i", link.Id)));
        Assert.InRange(new DateTimeOffset(grace, TimeSpan.Zero), DateTimeOffset.UtcNow.AddDays(29.9), DateTimeOffset.UtcNow.AddDays(30.1));
    }

    [Fact] // F137: the organization's rule value 10 is the maximum: 11 is refused (422 on graceDays naming 10, nothing rotated)
    public async Task GRACE_GivenOrgMaximum10_WhenRotatedWith11Days_Then422AndNotRotated()
    {
        var x = await SetupAsync(fx, "r7b-grace-org10-refused");
        await GraceMaxRuleAsync(fx, x, 10);
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var res = await RotateWithGraceAsync(x, link.Id, 11);
        await WoQa.FieldErrorAsync(res, "graceDays", "grace 11 over the organization's 10");
        Assert.Contains("10", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.intake_link WHERE rotated_from_id = @o", ("o", link.Id)));
    }

    [Fact] // F137: the organization's rule value 10 allows exactly 10 days
    public async Task GRACE_GivenOrgMaximum10_WhenRotatedWith10Days_ThenRotated()
    {
        var x = await SetupAsync(fx, "r7b-grace-org10-ok");
        await GraceMaxRuleAsync(fx, x, 10);
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var res = await RotateWithGraceAsync(x, link.Id, 10);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate 10 days: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("retired", await fx.LinkStatusAsync(x.Org, link.Id));
    }

    [Fact] // F137 range 1-90 (assumption Q2, clamp): an organization value of 120 allows 90 and refuses 91
    public async Task GRACE_GivenOrgValueAboveRange_WhenRotated_ThenHeldTo90()
    {
        var x = await SetupAsync(fx, "r7b-grace-org120");
        await GraceMaxRuleAsync(fx, x, 120);
        var over = await CreateLinkAsync(x.Admin, NewLink(x));
        await WoQa.FieldErrorAsync(await RotateWithGraceAsync(x, over.Id, 91), "graceDays", "grace 91 above the range maximum 90");
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, over.Id));

        var ok = await CreateLinkAsync(x.Admin, NewLink(x));
        var res = await RotateWithGraceAsync(x, ok.Id, 90);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate 90 days: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // F137 tenant scope: organization A's lower maximum does not apply to organization B (B keeps the default 30)
    public async Task GRACE_GivenOrgAMaximum5_WhenOrgBRotatesWith20Days_ThenAccepted()
    {
        var a = await SetupAsync(fx, "r7b-grace-iso-a");
        await GraceMaxRuleAsync(fx, a, 5);
        var b = await SetupAsync(fx, "r7b-grace-iso-b");
        var link = await CreateLinkAsync(b.Admin, NewLink(b));
        var res = await RotateWithGraceAsync(b, link.Id, 20);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"org B rotate 20 days: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        var refusedA = await CreateLinkAsync(a.Admin, NewLink(a));
        await WoQa.FieldErrorAsync(await RotateWithGraceAsync(a, refusedA.Id, 6), "graceDays", "org A grace 6 over its 5"); // negative control
    }
}
