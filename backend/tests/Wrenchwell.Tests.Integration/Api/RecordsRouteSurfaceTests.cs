using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Api;

/// <summary>
/// Structural checks over the real API endpoint data source (in process, no ports): PLT-22 AC7 (the audit surface is
/// read-only) and PLT-23 AC2 (no record can be deleted through the API - there is no DELETE route at all).
/// </summary>
public sealed class RecordsRouteSurfaceTests(TestDatabase fx)
{
    private static readonly string[] Mutating = ["PUT", "DELETE", "PATCH"];

    private List<RouteEndpoint> Endpoints() => fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

    public static IReadOnlyList<string> Methods(Endpoint e) => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];

    public static IEnumerable<string> DeleteRoutes(IEnumerable<RouteEndpoint> endpoints) =>
        endpoints.Where(e => Methods(e).Contains("DELETE", StringComparer.OrdinalIgnoreCase)).Select(e => e.RoutePattern.RawText!);

    public static IEnumerable<string> MutatingAuditRoutes(IEnumerable<RouteEndpoint> endpoints) =>
        endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/audit", StringComparison.Ordinal)
                             && Methods(e).Any(m => Mutating.Contains(m, StringComparer.OrdinalIgnoreCase)))
            .Select(e => $"{string.Join(",", Methods(e))} {e.RoutePattern.RawText}");

    [Fact] // PLT-22 AC7: no PUT, DELETE or PATCH route exists under /api/v1/audit; its only POSTs are the report export and verification
    public void PLT22_AC7_GivenApiEndpoints_WhenInspectingAuditSurface_ThenNoEditOrDeleteRoutes()
    {
        var endpoints = Endpoints();
        var audit = endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/audit", StringComparison.Ordinal)).ToList();
        Assert.True(audit.Count >= 5, $"expected the audit surface, found {audit.Count} routes"); // control: the filter finds the audit routes
        Assert.Empty(MutatingAuditRoutes(endpoints));
        var posts = audit.Where(e => Methods(e).Contains("POST")).Select(e => e.RoutePattern.RawText!).Order(StringComparer.Ordinal).ToList();
        // Run 15 G4 (disclosed amendment, RG-3): Run 15 R1 (REC-12, PD17) adds POST /audit/verify-signatures, a verification run
        // (SignatureIntegrityService.VerifyAllAsync: reads the signature stores, inserts one signature_verification_run row and appends one
        // audit row through IAuditWriter; it edits and deletes no audit row). Still no PUT, PATCH or DELETE under /api/v1/audit (above).
        Assert.Equal(["/api/v1/audit/security/export", "/api/v1/audit/verify", "/api/v1/audit/verify-signatures"], posts);
    }

    [Fact] // PLT-23 AC2 (structural): the API maps no DELETE route at all - records are kept or purged only through the purge workflow
    public void PLT23_AC2_GivenApiEndpoints_WhenInspecting_ThenNoDeleteRouteExists()
    {
        var endpoints = Endpoints();
        Assert.True(endpoints.Count >= 60, $"expected the full API surface, found {endpoints.Count}");
        Assert.Empty(DeleteRoutes(endpoints));
    }

    [Fact] // control: the two checks detect a DELETE route and a PUT under /api/v1/audit when one exists
    public void PLT22_PLT23_GivenProbeEndpoints_WhenChecking_ThenMutatingRoutesDetected()
    {
        static RouteEndpoint Make(string pattern, string method) => new(_ => Task.CompletedTask,
            Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(pattern), 0, new EndpointMetadataCollection(new HttpMethodMetadata([method])), pattern);

        var probes = new[] { Make("/api/v1/audit/events/{id}", "PUT"), Make("/api/v1/users/{id}", "DELETE"), Make("/api/v1/audit/events", "GET") };
        Assert.Equal(["PUT /api/v1/audit/events/{id}"], MutatingAuditRoutes(probes));
        Assert.Equal(["/api/v1/users/{id}"], DeleteRoutes(probes));
    }

    // ================================================================================================ Run 7 R2b (CO-R7-18 row 8)
    // Disclosed extension (CO-R7-18 Test notes: "RecordsRouteSurfaceTests extended for AC3"); the three tests above are unchanged.
    // Lead (j) D2 + Orchestrator ruling Q3 (stricter, F12): the organization-level records read routes need the permission on ALL
    // sites (.OnAllSites(), the /audit/events rule, Pipeline.cs AllSitesFilter): /audit/seals, POST /audit/verify, /records/holds,
    // /records/holds/{id}, /records/purge-policies, /records/purge-policies/{id}, /records/stamps and /records/purge-records.
    // A site-limited holder of audit.view and records.view (the baseline Administrator role limited to one site) gets 403 on each.

    private sealed record R2bScoped(ApprovalOrg O, ApiClient Scoped, ApiClient Admin, Guid Hold, Guid PurgePolicy);

    private static readonly SemaphoreSlim R2bGate = new(1, 1);
    private static R2bScoped? _r2b;

    /// <summary>One organization (two sites), a hold and a purge policy draft placed by the all-sites administrator, and Sid: Administrator limited to the first site.</summary>
    private async Task<R2bScoped> R2bSetupAsync()
    {
        await R2bGate.WaitAsync();
        try
        {
            if (_r2b is not null) return _r2b;
            var o = await R2.OrgAsync(fx, "r7-r2b-allsites");
            await fx.CreateSiteAsync(o.Org.OrgId, "Second Depot", "SD2");
            var email = $"scoped.records@{o.Org.Code}.test";
            await fx.CreateUserAsync(o.Org.OrgId, "Sid Scoped", email, BaselineRoles.Administrator, [o.Org.SiteId]);
            var admin = await fx.AdminAsync(o);
            var hold = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/holds",
                new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = "R7 R2b all-sites probe" })))["id"]!);
            var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, Wrenchwell.Modules.Retention.Contracts.RecordTypes.ExportManifest);
            var policy = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
            _r2b = new R2bScoped(o, await fx.SessionAsync(o.Org.Code, email), admin, hold, policy);
            return _r2b;
        }
        finally
        {
            R2bGate.Release();
        }
    }

    private static Task<HttpResponseMessage> R2bCallAsync(ApiClient c, string route) =>
        route.StartsWith("POST ", StringComparison.Ordinal) ? c.PostAsync(route[5..], null) : c.GetAsync(route);

    private static string[] R2bRoutes(R2bScoped x) =>
    [
        "/api/v1/audit/seals", "POST /api/v1/audit/verify", "/api/v1/records/holds", $"/api/v1/records/holds/{x.Hold}", "/api/v1/records/purge-policies",
        $"/api/v1/records/purge-policies/{x.PurgePolicy}", "/api/v1/records/stamps", "/api/v1/records/purge-records",
    ];

    [Fact] // CO-R7-18-AC3 (row 8, RS + ruling Q3): a holder of audit.view and records.view at ONE site gets 403 on every organization-level records read route (RED today: 200)
    public async Task CO_R7_18_AC3_GivenAuditAndRecordsViewAtOneSite_WhenCallingOrgLevelRecordsRoutes_ThenForbiddenOnEach()
    {
        var x = await R2bSetupAsync();
        var answered = new List<string>();
        foreach (var route in R2bRoutes(x))
        {
            var res = await R2bCallAsync(x.Scoped, route);
            answered.Add($"{route} -> {(int)res.StatusCode}");
        }

        Assert.All(answered, a => Assert.EndsWith("-> 403", a, StringComparison.Ordinal));
    }

    [Fact] // CO-R7-18-AC3 control: the all-sites holder gets 200 on every one of the same routes
    public async Task CO_R7_18_AC3_GivenAllSitesHolder_WhenCallingOrgLevelRecordsRoutes_ThenOkOnEach()
    {
        var x = await R2bSetupAsync();
        foreach (var route in R2bRoutes(x)) await R2.AssertStatusAsync(HttpStatusCode.OK, await R2bCallAsync(x.Admin, route));
    }

    [Fact] // CO-R7-18-AC3 siblings: /audit/events (already all-sites) behaves as before for both callers, and an organization B administrator still gets 404 for A's hold id
    public async Task CO_R7_18_AC3_GivenAuditEventsAndForeignHold_WhenCalled_ThenUnchanged()
    {
        var x = await R2bSetupAsync();
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Scoped.GetAsync("/api/v1/audit/events"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync("/api/v1/audit/events"));
        var bravo = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.GetAsync($"/api/v1/records/holds/{x.Hold}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.GetAsync($"/api/v1/records/purge-policies/{x.PurgePolicy}"));
    }
}
