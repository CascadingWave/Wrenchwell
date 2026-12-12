using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7b QA helpers (R7b contract F134-F139, "Tests"). Written before the round (red first).
/// Assumptions, recorded for Gate 4:
/// - Q1 (F136, CO-C AC2): a throttled POST /api/v1/auth/sso/saml/acs answers 303 with Location on the sign-in page carrying one
///   query flag (for example /sign-in?sso=throttled); the flag value is the Developer's, the tests only require that it is not the
///   neutral refusal (sso=refused), that the Location is a bare flag (no numbers, no policy name) and that the body is not the
///   JSON 429 problem. The ACS bucket keeps the credentials values (Web:AuthRequestsPerWindow, 20 per 60 s in the limited host).
/// - Q2 (F137): rule key intake.rotation_grace_days_max in rule set requests.intake (default 30). "Range 1-90" is read as the
///   Custody pattern: the value in force is clamped to 1..90 (an organization value of 120 allows at most 90 days).
/// - Q3 (F137): checklists.template.created is written once per template on create (entity the template or its version 1);
///   checklists.template.attached is written once per template copied onto a new order (explicit choice or auto-attach rule),
///   naming the order and the template (entity one of them, the other in the old/new value text).
/// </summary>
public static class R7bQa
{
    public const string AcsPath = "/api/v1/auth/sso/saml/acs";
    public const string GraceKey = "intake.rotation_grace_days_max";
    public const string IntakeRuleSet = "requests.intake";

    // ------------------------------------------------------------------------------------------- CO-C: a host with the real credential window

    /// <summary>The API host with the per-address auth window at 20 per 60 seconds and simulated client addresses (IntakeRateLimitTests pattern).</summary>
    public static WebApplicationFactory<Program> LimitedHost(TestDatabase fx)
    {
        _ = fx.Api;
        var values = new Dictionary<string, string?> { ["Web:AuthRequestsPerWindow"] = "20", ["Web:AuthWindowSeconds"] = "60" };
        var host = fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:AuthRequestsPerWindow", "20");
            b.UseSetting("Web:AuthWindowSeconds", "60");
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
        });
        var before = Environment.GetEnvironmentVariable("WW_Web__AuthRequestsPerWindow");
        var beforeWindow = Environment.GetEnvironmentVariable("WW_Web__AuthWindowSeconds");
        try
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", "20");
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", "60");
            _ = host.Server;
        }
        finally
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", before);
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", beforeWindow);
        }

        return host;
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

    /// <summary>A documentation-range address of its own (192.0.2.0/24), so the per-address windows of two tests never meet.</summary>
    public static string Address() => "192.0.2." + Random.Shared.Next(2, 254);

    /// <summary>A browser-like IdP form POST to the ACS (no XSRF echo; the route is exempt for a form POST), from one address.</summary>
    public static async Task<HttpResponseMessage> AcsPostAsync(WebApplicationFactory<Program> host, string address)
    {
        var c = new ApiClient(host);
        c.DropCookie("XSRF-TOKEN");
        c.Headers[R6.RemoteIpHeader] = address;
        return await c.SendAsync(HttpMethod.Post, AcsPath, new FormUrlEncodedContent([new("SAMLResponse", "not-a-signed-assertion"), new("RelayState", "r7b")]), echoXsrf: false);
    }

    /// <summary>The Location of a redirect as a relative path and query ("" when none).</summary>
    public static string LocationOf(HttpResponseMessage res) =>
        res.Headers.Location is { } l ? (l.IsAbsoluteUri ? l.PathAndQuery : l.OriginalString) : string.Empty;

    // ------------------------------------------------------------------------------------------- F137: rule data intake.rotation_grace_days_max

    /// <summary>The organization's own approved version of rule set requests.intake holding only the grace maximum (other keys fall back per key).</summary>
    public static async Task GraceMaxRuleAsync(TestDatabase fx, RqQa.Ctx x, int days)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @n, 1, 'QA organization intake rotation rule', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("n", IntakeRuleSet), ("a", x.O.Admin2Id), ("c", x.O.Org.AdminId));
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'days', 'QA organization intake rotation rule', current_date - 1, @c, @c
            FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
            """, ("o", x.Org), ("k", GraceKey), ("v", (decimal)days), ("c", x.O.Org.AdminId), ("n", IntakeRuleSet));
    }

    /// <summary>Rotate with grace days and a reason (the reason is required when grace is above 0).</summary>
    public static Task<HttpResponseMessage> RotateWithGraceAsync(RqQa.Ctx x, Guid link, int days) =>
        RqQa.ActAsync(x.Admin, link, "rotate", new() { ["graceDays"] = days, ["reason"] = "Posters being replaced" });

    // ------------------------------------------------------------------------------------------- F137: checklist template events

    /// <summary>checklists.template.attached rows naming both the order and the template (either as the entity, the other in the values).</summary>
    public static Task<long> AttachedAsync(TestDatabase fx, Guid org, Guid wo, Guid template) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event
            WHERE action = 'checklists.template.attached'
            AND ((entity_id = @w AND coalesce(old_value::text, '') || coalesce(new_value::text, '') LIKE '%' || @t || '%')
              OR (entity_id = @tid AND coalesce(old_value::text, '') || coalesce(new_value::text, '') LIKE '%' || @ws || '%'))
            """, ("w", wo), ("t", template.ToString()), ("tid", template), ("ws", wo.ToString()));

    /// <summary>Every checklists.template.attached row naming the order (entity or values).</summary>
    public static Task<long> AttachedToOrderAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event
            WHERE action = 'checklists.template.attached'
            AND (entity_id = @w OR coalesce(old_value::text, '') || coalesce(new_value::text, '') LIKE '%' || @ws || '%')
            """, ("w", wo), ("ws", wo.ToString()));
}
