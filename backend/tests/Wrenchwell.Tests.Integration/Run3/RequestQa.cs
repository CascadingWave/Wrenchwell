using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R2a (requests core and public intake: WRQ-01, 02, 03, 04, 12, MOB-03; request halves of WOM-41, PEN-13, PEN-31,
/// MOB-02) helpers shared by the R2a integration classes. Contract: Runs/Run3/work/dev_scratch/briefs/R2a_contract.md
/// (sections 1 and 3: routes, JSON names, codes, events) and FunctionalSpec_Wrenchwell_Requests_v1 sections 4 to 7, 13, 16.
/// Everything new is reached through HTTP or SQL text, so this project compiles before the round exists (red at run time).
///
/// Assumptions encoded (QA; the contract does not fix these names - Developer rules at Gate 3 if they differ):
/// - Request status codes are snake_case of the spec 4.4 state names (awaiting_confirmation, held, new, in_review, ...),
///   like the work order codes.
/// - Intake link create body: { siteId, label, scopeLocationId, emergencyNotice, showSiteName, holdUnknownContacts, expiresAt };
///   the create and rotate answers carry the plain token as "token" (or a URL ending /r/{token} in "url" / "link"); the view
///   carries "id", "status" (disabled|enabled|expired|retired) and "rowVersion". Enable/disable/rotate/extend accept a JSON body
///   that may carry "rowVersion" (sent; ignored if not bound).
/// - Problem bodies carry a per-request "traceId"; "identical answer" is compared with traceId removed.
/// - The contact's emails reach the org's SMTP server through the outbox (the invitation path): MakeOutboxDue + Deliver.
///   Links: {base}/r/confirm#t=TOKEN and {base}/r/status?c=CODE#t=TOKEN (quoted-printable "=3D" is decoded).
/// - Public calls go through the R6 host (client address from X-Test-Remote-Ip), one fresh address per client, so the per-IP
///   limits of policy public-intake (10/hour) never couple two tests; each test also uses its own link (per-link 60/hour).
/// - The minimum fill time (rule intake.min_fill_seconds, default 4) is honoured by waiting: a submit waits until 4.5 s after
///   the form was fetched.
/// </summary>
public static class RqQa
{
    public const string Public = "/api/v1/public";
    public const string Links = "/api/v1/admin/requests/intake-links";
    public const string Requests = "/api/v1/requests";
    public const string NeutralText = "Reporting is not available here.";
    public const string NotFoundText = "We could not find that report. Check the link in your email.";

    public static readonly TimeSpan MinFill = TimeSpan.FromMilliseconds(4500);

    /// <summary>Reference code as displayed: 8 characters of the alphabet without 0 O 1 I L U, shown XXXX-XXXX (F27).</summary>
    public static readonly Regex ReferencePattern = new("^[2-9A-HJKMNP-TV-Z]{4}-[2-9A-HJKMNP-TV-Z]{4}$");

    // ------------------------------------------------------------------------------------------- organization context

    /// <summary>
    /// The R1 work order context (structure, assets, admin) plus two distinct Supervisor users on all sites, used as the
    /// designated and fallback reviewers (Supervisor holds requests.administer and is reviewer-eligible, spec 13).
    /// </summary>
    public sealed record Ctx(WoQa.Ctx W, Guid Designated, Guid Fallback)
    {
        public Guid Org => W.Org;

        public ApprovalOrg O => W.O;

        public R4Assets.Structure S => W.S;

        public ApiClient Admin => W.Admin;

        public Guid Site => W.O.Org.SiteId;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Cache = [];
    private static int _address = Random.Shared.Next(1, 200);

    public static async Task<Ctx> SetupAsync(TestDatabase fx, string key)
    {
        var w = await WoQa.SetupAsync(fx, key);
        await Gate.WaitAsync();
        try
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var d = await fx.CreateUserAsync(w.Org, "Dee Designated", $"designated.{Guid.NewGuid():N}"[..20] + $"@{w.O.Org.Code}.test", BaselineRoles.Supervisor);
            var f = await fx.CreateUserAsync(w.Org, "Fay Fallback", $"fallback.{Guid.NewGuid():N}"[..20] + $"@{w.O.Org.Code}.test", BaselineRoles.Supervisor);
            var ctx = new Ctx(w, d, f);
            Cache[key] = ctx;
            return ctx;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ------------------------------------------------------------------------------------------- anonymous clients

    /// <summary>A browser-like anonymous client on the R6 host with its own client address (no session; XSRF echoed).</summary>
    public static ApiClient PublicClient(TestDatabase fx, WebApplicationFactory<Program>? host = null)
    {
        var c = new ApiClient(host ?? R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = NextAddress();
        return c;
    }

    /// <summary>A fresh documentation-range address per call (198.18.0.0/15 benchmark range).</summary>
    public static string NextAddress()
    {
        var n = Interlocked.Increment(ref _address);
        return $"198.{18 + (n / 65025 % 2)}.{n / 255 % 255}.{(n % 254) + 1}";
    }

    // ------------------------------------------------------------------------------------------- intake links (admin)

    public sealed record Link(Guid Id, string Token, JsonObject View);

    public static Dictionary<string, object?> NewLink(Ctx x, string? label = null, Guid? scope = null, string? notice = "This form is not for emergencies. Call 555-0100 for anything dangerous.",
        bool hold = true, bool showSiteName = false, DateTimeOffset? expiresAt = null, Guid? site = null) => new()
    {
        ["siteId"] = site ?? x.Site,
        ["label"] = label ?? $"Lobby poster {Guid.NewGuid():N}"[..20],
        ["scopeLocationId"] = scope ?? x.Site,
        ["emergencyNotice"] = notice,
        ["showSiteName"] = showSiteName,
        ["holdUnknownContacts"] = hold,
        ["expiresAt"] = expiresAt,
    };

    /// <summary>The plain token from a create or rotate answer: "token", else the last segment of a /r/{token} URL field.</summary>
    public static string TokenOf(JsonObject o)
    {
        if (o["token"] is JsonValue t && (string?)t is { Length: > 0 } s) return s;
        foreach (var k in new[] { "url", "link", "publicUrl", "formUrl" })
        {
            if ((string?)o[k] is { } u && Regex.Match(u, @"/r/([A-Za-z0-9_\-]{16,})") is { Success: true } m) return m.Groups[1].Value;
        }

        foreach (var k in new[] { "link", "newLink", "created" })
        {
            if (o[k] is JsonObject inner) return TokenOf(inner);
        }

        throw new Xunit.Sdk.XunitException("the answer carries the plain link token once (\"token\" or a /r/{token} URL): " + o.ToJsonString());
    }

    /// <summary>The link view inside an answer (the answer itself, or its "link" object when wrapped).</summary>
    public static JsonObject ViewOf(JsonObject o) => o["link"] as JsonObject ?? o;

    public static Guid IdOf(JsonObject o) => Guid.Parse((string)ViewOf(o)["id"]!);

    public static async Task<Link> CreateLinkAsync(ApiClient admin, Dictionary<string, object?> body)
    {
        var res = await admin.PostAsync(Links, body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"create intake link: expected 201, got {(int)res.StatusCode}: {text}");
        var json = (JsonNode.Parse(text) as JsonObject)!;
        return new Link(IdOf(json), TokenOf(json), ViewOf(json));
    }

    public static async Task<JsonObject> LinkViewAsync(ApiClient admin, Guid id) => ViewOf(await WoQa.OkAsync(await admin.GetAsync($"{Links}/{id}"), "GET intake link"));

    public static async Task<int> LinkRvAsync(ApiClient admin, Guid id) => (int?)(await LinkViewAsync(admin, id))["rowVersion"] ?? 0;

    public static async Task<HttpResponseMessage> ReviewersAsync(ApiClient admin, Guid id, Guid[] designated, Guid[] fallback) =>
        await admin.PutAsync($"{Links}/{id}/reviewers", new { designated, fallback, rowVersion = await LinkRvAsync(admin, id) });

    public static async Task<HttpResponseMessage> ActAsync(ApiClient c, Guid id, string action, Dictionary<string, object?>? body = null, ApiClient? rvFrom = null)
    {
        body ??= [];
        if (!body.ContainsKey("rowVersion"))
        {
            var rv = await (rvFrom ?? c).GetAsync($"{Links}/{id}");
            body["rowVersion"] = rv.StatusCode == HttpStatusCode.OK ? (int?)ViewOf((JsonNode.Parse(await rv.Content.ReadAsStringAsync()) as JsonObject)!)["rowVersion"] : 0;
        }

        return await c.PostAsync($"{Links}/{id}/{action}", body);
    }

    /// <summary>Points the organization's mail at the sink and records one passed test send (the enable precondition "mail test", either reading).</summary>
    public static async Task MailToAsync(ApiClient admin, SmtpSink sink)
    {
        await R3.UseSinkAsync(admin, sink);
        var t = await WoQa.OkAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "mail.test@qa.test" }), "mail test send");
        Assert.True(((string?)t["outcome"] ?? "sent") == "sent", "the mail test send passed: " + t.ToJsonString());
    }

    /// <summary>An enabled link: mail to the sink with a passed test, link created, distinct designated and fallback reviewers, enabled.</summary>
    public static async Task<Link> EnabledLinkAsync(Ctx x, SmtpSink sink, Dictionary<string, object?>? body = null)
    {
        await MailToAsync(x.Admin, sink);
        // R2b (disclosed test edit): the enable precondition routing_queue needs a default queue for the link's site; one is set
        // here only when the site has none (a test that set its own queue with Rb.EnabledLinkWithQueueAsync keeps it)
        var site = (Guid?)(body?["siteId"]) ?? x.Site;
        var queue = await x.Admin.GetAsync($"{Rb.SiteQueues}/{site}");
        var hasQueue = queue.StatusCode == HttpStatusCode.OK
            && JsonNode.Parse(await queue.Content.ReadAsStringAsync()) is JsonObject q && (string?)q["teamId"] is { Length: > 0 };
        if (!hasQueue) await Rb.SiteQueueAsync(x.Admin, site, await Rb.TeamAsync(x.Admin, "Default queue", site));
        var link = await CreateLinkAsync(x.Admin, body ?? NewLink(x));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ReviewersAsync(x.Admin, link.Id, [x.Designated], [x.Fallback]));
        var res = await ActAsync(x.Admin, link.Id, "enable");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enable: expected 200, got {(int)res.StatusCode}: {text}");
        Assert.Equal("enabled", (string?)(await LinkViewAsync(x.Admin, link.Id))["status"]);
        return link with { View = await LinkViewAsync(x.Admin, link.Id) };
    }

    // ------------------------------------------------------------------------------------------- public form and submit

    public sealed record Form(JsonObject Json, string FormToken, Stopwatch Since);

    public static Task<HttpResponseMessage> GetFormAsync(ApiClient c, string token) => c.GetAsync($"{Public}/intake/{token}/form");

    public static async Task<Form> FormAsync(ApiClient c, string token)
    {
        var json = await WoQa.OkAsync(await GetFormAsync(c, token), "GET public form");
        var formToken = (string?)json["formToken"];
        Assert.False(string.IsNullOrWhiteSpace(formToken), "the form answer carries a form token: " + json.ToJsonString());
        return new Form(json, formToken!, Stopwatch.StartNew());
    }

    public static string Email(string who) => $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + "@example.test";

    public static Dictionary<string, object?> Submission(Form f, Guid locationId, string? email = null, string? description = null, string urgency = "normal",
        bool safety = false, string? name = "Rory Reporter", string? phone = null, string? website = "", string? assetCode = null, Guid[]? attachmentIds = null) => new()
    {
        ["formToken"] = f.FormToken,
        ["website"] = website,
        ["locationId"] = locationId,
        ["assetCode"] = assetCode,
        ["description"] = description ?? $"Hand dryer grinding in the east hall {Guid.NewGuid():N}"[..48],
        ["suggestedUrgency"] = urgency,
        ["safetyConcern"] = safety,
        ["contactName"] = name,
        ["contactEmail"] = email ?? Email("rory"),
        ["contactPhone"] = phone,
        ["attachmentIds"] = attachmentIds,
    };

    /// <summary>Waits out the minimum fill time (unless <paramref name="wait"/> is false) and posts the submission.</summary>
    public static async Task<HttpResponseMessage> SubmitAsync(ApiClient c, string token, Form f, Dictionary<string, object?> body, bool wait = true)
    {
        if (wait && f.Since.Elapsed < MinFill) await Task.Delay(MinFill - f.Since.Elapsed);
        return await c.PostAsync($"{Public}/intake/{token}/requests", body);
    }

    /// <summary>A 201 submit; returns the reference code (the only field of the answer).</summary>
    public static async Task<string> SubmittedAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"public submit: expected 201, got {(int)res.StatusCode}: {text}");
        var json = (JsonNode.Parse(text) as JsonObject)!;
        var code = (string?)json["referenceCode"];
        Assert.True(code is not null && ReferencePattern.IsMatch(code), $"reference code XXXX-XXXX from the 32-character alphabet: {text}");
        return code!;
    }

    /// <summary>Form, wait, submit, 201: the reference code and the submission body.</summary>
    public static async Task<(string Code, Dictionary<string, object?> Body)> SubmitOkAsync(TestDatabase fx, string token, Guid locationId, string? email = null,
        string? description = null, bool safety = false)
    {
        var c = PublicClient(fx);
        var f = await FormAsync(c, token);
        var body = Submission(f, locationId, email, description, safety: safety);
        return (await SubmittedAsync(await SubmitAsync(c, token, f, body)), body);
    }

    public static Task<HttpResponseMessage> ConfirmAsync(ApiClient c, string token) => c.PostAsync($"{Public}/requests/confirm", new { token });

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, string code, string token) => c.PostAsync($"{Public}/requests/status", new { code, token });

    // ------------------------------------------------------------------------------------------- emails

    /// <summary>Delivers the organization's outbox to the sink and returns the unfolded messages to an address.</summary>
    public static async Task<List<string>> MailsToAsync(this TestDatabase fx, Guid org, SmtpSink sink, string email)
    {
        // R3a (disclosed test edit, contract F40): contact mail now goes through app.contact_mail_outbox and the ContactMailJobs
        // Worker job, so its rows are made due and the job is run before the general outbox is delivered
        await Tq.MakeContactMailDueAsync(fx, org);
        await Tq.RunContactMailAsync(fx, org);
        await fx.MakeOutboxDueAsync(org);
        await fx.DeliverAsync(org);
        return [.. sink.Messages.Where(m => m.To.Any(t => string.Equals(t, email, StringComparison.OrdinalIgnoreCase))).Select(m => m.Unfold().Replace("=3D", "=", StringComparison.Ordinal))];
    }

    public static string? ConfirmTokenIn(string mail) => Regex.Match(mail, @"/r/confirm#t=([A-Za-z0-9_\-]+)") is { Success: true } m ? m.Groups[1].Value : null;

    public static (string Code, string Token)? StatusLinkIn(string mail) =>
        Regex.Match(mail, @"/r/status\?c=([A-Za-z0-9\-]+)#t=([A-Za-z0-9_\-]+)") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : null;

    /// <summary>The single-use confirmation token emailed to the contact (exactly one confirmation message expected).</summary>
    public static async Task<string> ConfirmTokenAsync(this TestDatabase fx, Guid org, SmtpSink sink, string email)
    {
        var mails = (await fx.MailsToAsync(org, sink, email)).Where(m => ConfirmTokenIn(m) is not null).ToList();
        Assert.True(mails.Count == 1, $"exactly one confirmation email to the contact, got {mails.Count}");
        return ConfirmTokenIn(mails[0])!;
    }

    // ------------------------------------------------------------------------------------------- database reads (as ww_app in the org's scope)

    public static string Bare(string code) => code.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();

    public static Task<long> RequestCountAsync(this TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_request");

    public static Task<Guid> RequestIdAsync(this TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_request WHERE upper(replace(reference_code, '-', '')) = @c", ("c", Bare(code))));

    public static Task<string> RequestStatusAsync(this TestDatabase fx, Guid org, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_request WHERE id = @i", ("i", id)));

    public static Task<string> RequestColumnAsync(this TestDatabase fx, Guid org, Guid id, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT {column}::text FROM app.work_request WHERE id = @i", ("i", id)));

    public static Task<long> AuditCountAsync(this TestDatabase fx, Guid org, string action, Guid entity) => fx.AuditAsync(org, action, entity);

    /// <summary>All audit rows of an action in the organization (any entity).</summary>
    public static Task<long> AuditAnyAsync(this TestDatabase fx, Guid org, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    public static Task<string> LinkStatusAsync(this TestDatabase fx, Guid org, Guid link) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.intake_link WHERE id = @i", ("i", link)));

    public static byte[] Sha256(string s) => SHA256.HashData(Encoding.UTF8.GetBytes(s));

    // ------------------------------------------------------------------------------------------- answers

    /// <summary>A problem body as text with the per-request traceId removed (for "identical answer" comparisons).</summary>
    public static async Task<string> NeutralBodyAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (JsonNode.Parse(text) is JsonObject o)
        {
            o.Remove("traceId");
            o.Remove("instance");
            return o.ToJsonString();
        }

        return text;
    }

    /// <summary>The neutral unavailable answer: 404, code intake_unavailable, the fixed sentence; returns the body without traceId.</summary>
    public static async Task<string> NeutralAsync(HttpResponseMessage res, string what)
    {
        var body = await NeutralBodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{what}: expected the neutral 404, got {(int)res.StatusCode}: {body}");
        Assert.Contains("intake_unavailable", body, StringComparison.Ordinal);
        Assert.Contains(NeutralText, body, StringComparison.Ordinal);
        return body;
    }

    /// <summary>Text that must never appear in an anonymous answer before submit: organization name and code, site names, out-of-scope labels.</summary>
    public static void NoTenantData(string body, Ctx x, string what, params string[] more)
    {
        foreach (var s in new[] { x.O.Org.Name, x.O.Org.Code, x.Org.ToString(), "Second Depot", "Garage" }.Concat(more))
        {
            Assert.False(body.Contains(s, StringComparison.OrdinalIgnoreCase), $"{what}: the anonymous answer must not contain \"{s}\": {body}");
        }
    }

    public static async Task<JsonObject> StaffCreateOkAsync(ApiClient c, object body)
    {
        var res = await c.PostAsync(Requests, body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"POST /requests: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static Dictionary<string, object?> StaffRequest(Ctx x, Guid? site = null, Guid? location = null, string? description = null, Guid? id = null,
        object? enteredFor = null, bool safety = false, string urgency = "normal", Guid? asset = null) => new()
    {
        ["id"] = id,
        ["siteId"] = site ?? x.Site,
        ["locationId"] = location ?? x.S.Room1,
        ["assetId"] = asset,
        ["description"] = description ?? $"Leaking tap in room 1 {Guid.NewGuid():N}"[..36],
        ["suggestedUrgency"] = urgency,
        ["safetyConcern"] = safety,
        ["enteredFor"] = enteredFor,
    };

    public static async Task<JsonObject[]> ListItemsAsync(ApiClient c)
    {
        var json = await WoQa.OkAsync(await c.GetAsync(Requests), "GET /requests");
        return [.. json["items"]!.AsArray().Select(n => n!.AsObject())];
    }
}
