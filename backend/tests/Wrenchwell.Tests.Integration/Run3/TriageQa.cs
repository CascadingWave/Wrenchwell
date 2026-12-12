using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R3a helpers (request triage, conversion, duplicates, spam, safety, public status page, contact mail outbox:
/// WRQ-06, 07, 08, 09, 13, 15; WOM-01 AC1; PEN-16 AC5; SF-20). Contract: Runs/Run3/work/dev_scratch/briefs/R3a_contract.md
/// (F39-F46, "API additions") and FunctionalSpec_Wrenchwell_Requests_v1 sections 4.4, 4.5, 7.6, 8.2-8.4, 9-12, 16.
/// Everything new is reached through HTTP, SQL text or reflection, so this project compiles before the round exists (red).
/// Plain static methods (no extension methods) so no name collides with the R1/R2 helpers of this namespace.
///
/// Assumptions encoded (QA; the contract does not fix these - Developer rules at Gate 3 if they differ; each lives here once):
/// A1. Every staff action is POST /requests/{id}/{action} with a JSON body that always carries "rowVersion" plus the action's
///     fields (question; reasonId, text; reason; targetKind, targetId); the 200 answer is the request view (as GET /requests/{id}).
/// A2. The request view gains "comments": [{id, body, visibility (internal|requester), authorKind (user|contact), authorName?,
///     postedAt}] (requester-visible only for a caller without requests.triage), "allowedActions" (string array of the action
///     route names the caller may take now; empty or absent without requests.triage), and once converted "convertedWorkOrderId"
///     (or "workOrder": {id, number, status}).
/// A3. POST /requests/{id}/comments {body, visibility} answers 201 (or 200) with the comment (id, visibility).
/// A4. POST /requests/{id}/convert answers 201 (replay 200 or 201) with the work order view ("id") or {workOrderId}/{workOrder:{id}};
///     409 already_converted carries the order id as "workOrderId" (or "workOrder.id"). The work order view names the request
///     (its reference code appears in GET /work-orders/{id}, e.g. "requestReference").
/// A5. GET /requests/{id}/duplicates answers {items:[{kind: request|work_order, id, ...}]} (or a bare array).
/// A6. Public: POST /public/requests/status answers the R2a fields plus "comments" [{body, author ("You"|"Maintenance team"),
///     postedAt}], "declineReason" when Declined and "actions"; reply {code, token, body}; withdraw {code, token}; resend {code, email} (R3b)
///     answers 202 for every input with one identical body.
/// A7. The contact mail sender is a Worker job type named ContactMailJobs (Wrenchwell.Hosting or Wrenchwell.Modules.Work) with an
///     instance RunForOrganizationAsync(Guid, CancellationToken) or a static RunInScopeAsync(IServiceScopeFactory, Guid,
///     CancellationToken) - the RequestJobs pattern. Rows of app.contact_mail_outbox are made due by moving next_attempt_at back.
/// A8. Safety escalation (T23) runs inside RequestJobs.RunForOrganizationAsync (the per-organization request job of the Worker
///     cycle) and reads the time from IClock; the job is run here from a service provider whose IClock is shifted.
/// A9. The request decline reasons are the config list named "Request decline reason" (F: a separate list from the work order one).
/// A10. Public contact audit rows (SF-20): actor_kind 'contact', source 'public', actor_id NULL, entity_id = the request.
/// </summary>
public static class Tq
{
    public const string Requests = RqQa.Requests;
    public const string Public = RqQa.Public;
    public const string DeclineList = "Request decline reason";

    // ------------------------------------------------------------------------------------------- context

    /// <summary>A signed-in user: id, client and name.</summary>
    public sealed record User(Guid Id, ApiClient Client, string Name);

    /// <summary>The R2a request context plus signed-in sessions of its designated (D) and fallback (F) reviewers and the second administrator.</summary>
    public sealed record Ctx(RqQa.Ctx R, User D, User F, ApiClient Admin2)
    {
        public Guid Org => R.Org;

        public ApiClient Admin => R.Admin;

        public Guid Site => R.Site;

        public R4Assets.Structure S => R.S;

        public WoQa.Ctx W => R.W;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Cache = [];

    public static async Task<Ctx> SetupAsync(TestDatabase fx, string key)
    {
        var r = await RqQa.SetupAsync(fx, key);
        await Gate.WaitAsync();
        try
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var ctx = new Ctx(r, await SessionOfAsync(fx, r, r.Designated), await SessionOfAsync(fx, r, r.Fallback), await fx.Admin2Async(r.O));
            Cache[key] = ctx;
            return ctx;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>A session for an existing user of the organization (email read from app_user).</summary>
    public static async Task<User> SessionOfAsync(TestDatabase fx, RqQa.Ctx r, Guid user)
    {
        var email = await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<string>(c, "SELECT email FROM app.app_user WHERE id = @i", ("i", user)));
        var name = await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<string>(c, "SELECT full_name FROM app.app_user WHERE id = @i", ("i", user)));
        return new User(user, await fx.SessionAsync(r.O.Org.Code, email), name);
    }

    public static async Task<User> UserAsync(TestDatabase fx, Ctx x, string role, string who, params Guid[] sites)
    {
        var u = await fx.WoUserAsync(x.R.O, role, who, sites);
        return new User(u.Id, u.Client, u.Name);
    }

    /// <summary>A user with a custom role holding exactly <paramref name="permissions"/> (all sites).</summary>
    public static async Task<User> RoleUserAsync(TestDatabase fx, Ctx x, string who, params string[] permissions)
    {
        var role = await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA {who} {Guid.NewGuid():N}"[..28], description = "R3a QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{x.R.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, WoQa.Id(role));
        return new User(id, await fx.SessionAsync(x.R.O.Org.Code, email), name);
    }

    // ------------------------------------------------------------------------------------------- requests

    /// <summary>A staff-entered (signed-in) request at site 1, Room 1 by default; returns its id.</summary>
    public static async Task<Guid> StaffRequestAsync(Ctx x, ApiClient? as_ = null, string? description = null, bool safety = false, Guid? asset = null,
        Guid? location = null, Guid? site = null) =>
        WoQa.Id(await RqQa.StaffCreateOkAsync(as_ ?? x.Admin, RqQa.StaffRequest(x.R, site: site, location: location, description: description, safety: safety, asset: asset)));

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{Requests}/{id}");

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await WoQa.OkAsync(await GetAsync(c, id), "GET request");

    public static async Task<int> RvAsync(ApiClient c, Guid id) => WoQa.Rv(await ViewAsync(c, id));

    /// <summary>POST /requests/{id}/{action} with the fields and the current rowVersion (read by <paramref name="rvFrom"/> or the caller; 0 when unreadable).</summary>
    public static async Task<HttpResponseMessage> ActAsync(ApiClient c, Guid id, string action, object? fields = null, ApiClient? rvFrom = null, int? rowVersion = null)
    {
        var body = new Dictionary<string, object?>();
        if (fields is not null)
        {
            foreach (var p in fields.GetType().GetProperties()) body[p.Name] = p.GetValue(fields);
        }

        if (rowVersion is null)
        {
            var res = await (rvFrom ?? c).GetAsync($"{Requests}/{id}");
            rowVersion = res.StatusCode == HttpStatusCode.OK ? (int?)(JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!["rowVersion"] ?? 0 : 0;
        }

        body["rowVersion"] = rowVersion;
        return await c.PostAsync($"{Requests}/{id}/{action}", body);
    }

    public static async Task<JsonObject> ActOkAsync(ApiClient c, Guid id, string action, object? fields = null, ApiClient? rvFrom = null)
    {
        var res = await ActAsync(c, id, action, fields, rvFrom);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"POST {action}: expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static Task<string> StatusAsync(TestDatabase fx, Guid org, Guid id) => fx.RequestStatusAsync(org, id);

    public static string[] AllowedActions(JsonObject view) =>
        (view["allowedActions"] ?? view["actions"])?.AsArray().Select(n => (string)n!).ToArray() ?? [];

    public static JsonObject[] CommentsOf(JsonObject view) => view["comments"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static async Task<Guid> DeclineReasonAsync(TestDatabase fx, Guid org) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = @n ORDER BY v.code LIMIT 1
            """, ("n", DeclineList.ToLowerInvariant())));

    public static Task<HttpResponseMessage> CommentAsync(ApiClient c, Guid id, string body, string visibility = "internal") =>
        c.PostAsync($"{Requests}/{id}/comments", new { body, visibility });

    public static async Task<Guid> CommentOkAsync(ApiClient c, Guid id, string body, string visibility = "internal")
    {
        var res = await CommentAsync(c, id, body, visibility);
        var json = await Rb.CreatedAsync(res, $"post {visibility} comment");
        return WoQa.Id(json);
    }

    /// <summary>Comment rows of a request (subject_type 'request'), optionally of one visibility.</summary>
    public static Task<long> CommentRowsAsync(TestDatabase fx, Guid org, Guid subject, string? visibility = null, string subjectType = "request") =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment WHERE subject_type = @t AND subject_id = @s AND (@v::text IS NULL OR visibility = @v)",
            ("t", subjectType), ("s", subject), ("v", visibility));

    public static Task<long> HistoryRowsAsync(TestDatabase fx, Guid org, Guid request, string to) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.request_status_history WHERE request_id = @r AND to_status = @t", ("r", request), ("t", to));

    /// <summary>In-app notifications of a type to one user (any subject).</summary>
    public static Task<long> NoticesToAsync(TestDatabase fx, Guid org, string type, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u
            """, ("t", type), ("u", user));

    /// <summary>Text of all audit rows of an action on an entity (old_value, new_value, reason).</summary>
    public static Task<string> AuditAllTextAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", entity)));

    // ------------------------------------------------------------------------------------------- conversion (F41)

    public static Dictionary<string, object?> ConvertBody(Ctx x, Guid? type = null, Guid? priority = null, Guid? location = null, Guid[]? assets = null,
        string? title = "Fix the reported fault", string? description = null, DateTimeOffset? plannedStart = null, bool? confirmRetiredAsset = null) => new()
    {
        ["typeId"] = type ?? x.W.TypeCorrective,
        ["priorityId"] = priority ?? x.W.PrioRoutine,
        ["locationId"] = location ?? x.S.Room1,
        ["assetIds"] = assets ?? [],
        ["title"] = title,
        ["description"] = description,
        ["plannedStart"] = plannedStart,
        ["confirmRetiredAsset"] = confirmRetiredAsset,
    };

    /// <summary>POST /requests/{id}/convert with X-Client-Operation-Id (removed again afterwards).</summary>
    public static async Task<HttpResponseMessage> ConvertAsync(ApiClient c, Guid id, Dictionary<string, object?> body, Guid operation)
    {
        using (ApiClient.FlowScope(ApiClient.Op(operation.ToString(), "X-Client-Operation-Id"))) // FX13b-7: never the shared Headers
        {
            return await c.PostAsync($"{Requests}/{id}/convert", body);
        }
    }

    public static Guid WorkOrderIdOf(JsonObject o) =>
        (string?)o["workOrderId"] is { } w ? Guid.Parse(w)
        : o["workOrder"] is JsonObject wo ? WoQa.Id(wo)
        : WoQa.Id(o);

    /// <summary>A 201/200 conversion; returns the work order id.</summary>
    public static async Task<Guid> ConvertOkAsync(ApiClient c, Guid id, Dictionary<string, object?> body, Guid? operation = null)
    {
        var res = await ConvertAsync(c, id, body, operation ?? Guid.CreateVersion7());
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"convert: expected 201, got {(int)res.StatusCode}: {text}");
        return WorkOrderIdOf((JsonNode.Parse(text) as JsonObject)!);
    }

    /// <summary>Drives a work order forward from its current status to <paramref name="target"/> (approved, in_progress, completed).</summary>
    public static async Task DriveOrderAsync(ApiClient c, Guid wo, string target)
    {
        for (var i = 0; i < 6; i++)
        {
            var status = (string)(await WoQa.ViewAsync(c, wo))["status"]!;
            if (status == target) return;
            var step = status switch
            {
                "draft" => "approve",
                "pending_approval" => "approve",
                "approved" or "planned" or "scheduled" => "start",
                "in_progress" => "complete",
                _ => throw new Xunit.Sdk.XunitException($"cannot drive the order from {status} to {target}"),
            };
            if (step == "complete")
            {
                // R6a F103 (disclosed edit): completion goes through POST /closeout; the converted order is corrective (breakdown), so the
                // shared helper supplies the generic failure codes with an unknown failure time and the finding is "found"
                await WoQa.OkAsync(await R6aQa.CompleteViaCloseoutAsync(c, wo, finding: "found"), "complete (closeout)");
                continue;
            }

            await WoQa.StepAsync(c, wo, step);
        }

        Assert.Equal(target, (string?)(await WoQa.ViewAsync(c, wo))["status"]);
    }

    // ------------------------------------------------------------------------------------------- public status (F45)

    public sealed record Contact(Guid Id, string Code, string Email, string Token);

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, string code, string token) => RqQa.StatusAsync(c, code, token);

    public static async Task<JsonObject> StatusOkAsync(TestDatabase fx, Contact k) =>
        await WoQa.OkAsync(await RqQa.StatusAsync(RqQa.PublicClient(fx), k.Code, k.Token), "public status");

    public static Task<HttpResponseMessage> ReplyAsync(ApiClient c, string code, string token, string body) =>
        c.PostAsync($"{Public}/requests/status/reply", new { code, token, body });

    public static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, string code, string token) =>
        c.PostAsync($"{Public}/requests/status/withdraw", new { code, token });

    // R3b carry-in (disclosed test edit, R3b contract "R3a carry-ins"): the resend body is {code, email}; the request is resolved by
    // the code AND the contact's email (platform.resolve_request_resend)
    public static Task<HttpResponseMessage> ResendAsync(ApiClient c, string code, string email) =>
        c.PostAsync($"{Public}/requests/status/resend", new { code, email });

    /// <summary>
    /// A public request on an enabled link (hold off unless <paramref name="hold"/>), confirmed by its emailed link, with the
    /// emailed status token. Mail goes through the contact mail outbox (F40) delivered by <see cref="MailsToAsync"/>.
    /// </summary>
    public static async Task<Contact> PublicRequestAsync(TestDatabase fx, Ctx x, SmtpSink sink, RqQa.Link link, string? description = null, bool safety = false,
        WebApplicationFactory<Program>? host = null, Guid[]? attachments = null, string? email = null, bool confirm = true)
    {
        email ??= RqQa.Email("r3a");
        var c = RqQa.PublicClient(fx, host);
        var f = await RqQa.FormAsync(c, link.Token);
        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f,
            RqQa.Submission(f, x.S.Room1, email, description, safety: safety, attachmentIds: attachments)));
        var id = await fx.RequestIdAsync(x.Org, code);
        if (!confirm) return new Contact(id, code, email, string.Empty);
        var confirmToken = (await MailsToAsync(fx, x.Org, sink, email)).Select(RqQa.ConfirmTokenIn).First(t => t is not null)!;
        await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx), confirmToken), "confirm");
        var status = await StatusLinkAsync(fx, x.Org, sink, email);
        Assert.True(status is not null, "a status link /r/status?c=<code>#t=<token> was emailed after confirmation");
        return new Contact(id, code, email, status!.Value.Token);
    }

    /// <summary>The newest status link emailed to the address (after delivering the contact mail outbox).</summary>
    public static async Task<(string Code, string Token)?> StatusLinkAsync(TestDatabase fx, Guid org, SmtpSink sink, string email) =>
        (await MailsToAsync(fx, org, sink, email)).Select(RqQa.StatusLinkIn).LastOrDefault(s => s is not null);

    // ------------------------------------------------------------------------------------------- contact mail outbox (F40)

    public static Task<long> ContactMailRowsAsync(TestDatabase fx, Guid org, Guid request, string? kind = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND (@k::text IS NULL OR kind = @k)", ("r", request), ("k", kind));

    /// <summary>Makes every unsent, not failed contact mail row of the organization due now (the test stands in for time passing).</summary>
    public static Task<int> MakeContactMailDueAsync(TestDatabase fx, Guid org) =>
        fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.contact_mail_outbox SET next_attempt_at = now() - interval '1 second' WHERE org_id = @o AND sent_at IS NULL AND failed_at IS NULL", ("o", org));

    /// <summary>One run of the contact mail sender job for the organization (A7).</summary>
    public static async Task RunContactMailAsync(TestDatabase fx, Guid org)
    {
        var type = FindType("ContactMailJobs");
        Assert.True(type is not null, "ContactMailJobs (the contact mail sender job, F40) does not exist yet");
        await RunJobTypeAsync(type!, org, TimeSpan.Zero);
    }

    /// <summary>Delivers the contact mail outbox (made due, job run) and the general outbox; returns the unfolded messages to the address.</summary>
    public static Task<List<string>> MailsToAsync(TestDatabase fx, Guid org, SmtpSink sink, string email) => RqQa.MailsToAsync(fx, org, sink, email); // R3a: RqQa runs the contact mail job


    // ------------------------------------------------------------------------------------------- jobs with a shifted clock (A8)

    public static readonly R1bQa.ShiftClock Clock = new();

    private static readonly object JobGate = new();
    private static ServiceProvider? _jobServices;

    private static ServiceProvider JobServices
    {
        get
        {
            lock (JobGate)
            {
                if (_jobServices is not null) return _jobServices;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r3a-jobs");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _jobServices = services.BuildServiceProvider();
                return _jobServices;
            }
        }
    }

    private static Type? FindType(string name)
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Work" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    private static async Task RunJobTypeAsync(Type type, Guid org, TimeSpan shift)
    {
        Clock.Shift = shift;
        try
        {
            var instance = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            if (instance is not null)
            {
                await using var scope = JobServices.CreateAsyncScope();
                var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)instance.Invoke(job, [org, CancellationToken.None])!;
                return;
            }

            var stat = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
            Assert.True(stat is not null, $"{type.Name} has neither RunForOrganizationAsync(Guid, CancellationToken) nor RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
            await (Task)stat!.Invoke(null, [JobServices.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None])!;
        }
        finally
        {
            Clock.Shift = TimeSpan.Zero;
        }
    }

    /// <summary>The per-organization request job (T20, L6 and, from R3a, T23 safety escalation) with the clock <paramref name="shift"/> ahead.</summary>
    public static Task RunRequestJobsAsync(Guid org, TimeSpan shift) => RunJobTypeAsync(typeof(RequestJobs), org, shift);

    // ------------------------------------------------------------------------------------------- photos (anonymous, hold scanner)

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The API host with Files:AnonymousScanner=hold (test/dev only) and simulated client addresses (the AnonymousAttachmentTests host).</summary>
    public static WebApplicationFactory<Program> HoldHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    /// <summary>A public request with <paramref name="photos"/> anonymous JPEG photos (pending_scan) on the hold host; confirmed, with its status token.</summary>
    public static async Task<(Contact Contact, Guid[] Files)> PublicRequestWithPhotosAsync(TestDatabase fx, Ctx x, SmtpSink sink, RqQa.Link link, int photos, string? description = null)
    {
        var host = HoldHost(fx);
        var email = RqQa.Email("photo");
        var c = RqQa.PublicClient(fx, host);
        var f = await RqQa.FormAsync(c, link.Token);
        var ids = new List<Guid>();
        for (var i = 0; i < photos; i++)
        {
            var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(Images.Jpeg(withExif: false));
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            content.Add(file, "file", $"photo{i}.jpg");
            content.Add(new StringContent(f.FormToken), "formToken");
            var up = await c.SendAsync(HttpMethod.Post, $"{Public}/intake/{link.Token}/attachments", content);
            var text = await up.Content.ReadAsStringAsync();
            Assert.True(up.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"photo upload: {(int)up.StatusCode} {text}");
            ids.Add(Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["attachmentId"]!));
        }

        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, email, description, attachmentIds: [.. ids])));
        var id = await fx.RequestIdAsync(x.Org, code);
        var confirmToken = (await MailsToAsync(fx, x.Org, sink, email)).Select(RqQa.ConfirmTokenIn).First(t => t is not null)!;
        await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx), confirmToken), "confirm");
        var status = await StatusLinkAsync(fx, x.Org, sink, email);
        var files = (await fx.AsAppAsync(x.Org, cn => Sql.RowsAsync(cn, "SELECT file_id FROM app.request_attachment WHERE request_id = @r ORDER BY ordinal", ("r", id))))
            .Select(Guid.Parse).ToArray();
        return (new Contact(id, code, email, status?.Token ?? string.Empty), files);
    }

    /// <summary>An enabled link that does not hold unknown contacts (public requests land in New on confirmation).</summary>
    public static Task<RqQa.Link> OpenLinkAsync(Ctx x, SmtpSink sink) => RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: false));

    public static string Roles(string role) => role switch
    {
        "Requester" => BaselineRoles.Requester,
        "Planner" => BaselineRoles.Planner,
        "Technician" => BaselineRoles.Technician,
        "Auditor" => BaselineRoles.Auditor,
        "Supervisor" => BaselineRoles.Supervisor,
        _ => role,
    };
}
