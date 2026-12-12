using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 (QA, red first; the R3 to R6 sign-only and external_read sweeps extended to the R7 surfaces in a new class, WITHOUT editing the earlier
/// sweeps): an external caller of either kind (sign_only assigned to an extension request; external_read scoped to that record type) reads every
/// GET route of the R7 surfaces (taken from the API's endpoint metadata: packet required items, releases, install checks, clock health, switch
/// blockers, hold status) and never sees the organization's R7 data; the administrator does on the same routes (control). {id} segments take the
/// matching R7 row id, query parameters a fixture value by the handler's parameter name (called once without, once with). Any status is accepted.
/// QA reading (raised for a Gate 4 ruling if the Developer reads it otherwise): GET /about/releases is .SignedIn(), and the release record (change
/// list) is tenant data copied per organization, so an external account sees none of it either (conservative, external accounts RS). Contract:
/// R7Support.cs T10.
/// </summary>
public sealed class R7SweepTests(TestDatabase fx)
{
    private static readonly string[] Fragments =
    [
        "/packet-required-items", "/about/releases", "/about/install-checks", "/platform/clock-health", "/packs/{}/switch-blockers", "/hold-status",
    ];

    private static string NormRoute(string template) => Regex.Replace(template.TrimEnd('/'), @"\{[^}]+\}", "{}");

    [Theory] // Run 9 R7 (orchestrator: extend the route sweep to every new R7 GET route for both external account kinds): neither kind sees a required item, release change, install check, clock check, blocking permit or hold; the administrator does (control)
    [InlineData("sign_only")]
    [InlineData("external_read")]
    public async Task R7_S1_GivenExternalAccount_WhenSweepingR7ReadRoutes_ThenNothingSeen(string kind)
    {
        var x = await OrgAsync(fx, "r7s1-" + kind[..4]);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await RecordAsync(dana.Client, x, Extension, "EXT-" + Hex(4), new() { ["reason"] = "Parts on back order" });
        R2Pack.Person ext;
        if (kind == "sign_only")
        {
            (_, ext) = await SignOnlyPersonAsync(fx, x, "Jordan", Local(20, 17));
            await AssignAsync(x.AdminA, rec, 2, ext.Id);
        }
        else
        {
            (_, ext) = await R4P.ExternalPersonAsync(fx, x, "Jordan", await RoleAsync(x, "view"), [x.South], [Extension], "2027-01-01", "2027-01-31", "2027-01-25");
        }

        // the organization's R7 data (administrator A)
        await R7.CoverPackOnAsync(fx, x);
        var marker = "SWEEP-REL-" + Hex(6).ToUpperInvariant();
        await R7.ClockJobAsync(fx, x.Org, 0);
        await R7.WriteReleaseAsync("1.0.0", "2027-01-04", 2, R7.RealMigrationIds(3), marker);
        Now = Day16(9);
        await R7.ReleaseJobAsync(x.Org);
        var check = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.install_check_result LIMIT 1"));
        var clock = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.clock_check LIMIT 1"));
        Now = Day16(10);
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
        var (_, version) = await R7.PackPermitTemplateAsync(fx, x, R2Pack.PackCode);
        var permitNumber = "SWEEP-LOTO-" + Hex(4).ToUpperInvariant();
        var permit = await R7.OpenPermitAsync(x.AdminA, version, truck.Id, permitNumber);
        var hold = await R7.PackHoldAsync(fx, x, R2Pack.PackCode, truck.Id, "SWEEP-HOLD " + Hex(4));
        var packId = await R7.PackIdAsync(fx, R2Pack.PackCode);

        var markers = new Dictionary<string, string>
        {
            ["required item"] = "annual_inspection_certificate", ["release change"] = marker, ["install check id"] = check.ToString(), ["clock check id"] = clock.ToString(),
            ["blocking permit id"] = permit.ToString(), ["blocking permit number"] = permitNumber, ["hold id"] = hold.ToString(),
        };
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/packs/{}"] = packId, ["/assets/{}"] = truck.Id, ["/locations/{}"] = truck.Location, ["/install-checks/{}"] = check, ["/checks/{}"] = clock,
        };
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["siteId"] = x.South.ToString(), ["site_id"] = x.South.ToString(), ["changedSince"] = "2026-01-01T00:00:00Z", ["changed_since"] = "2026-01-01T00:00:00Z",
            ["record_type"] = "asset", ["recordType"] = "asset", ["limit"] = "50",
        };

        var endpoints = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => (Template: e.RoutePattern.RawText ?? string.Empty, Parameters: e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? []))
            .Where(e => Fragments.Any(f => NormRoute(e.Template).Contains(f, StringComparison.Ordinal))).ToList();
        foreach (var named in new[] { "/packet-required-items", "/about/releases", "/about/install-checks", "/platform/clock-health", "/packs/{}/switch-blockers", "/hold-status", "/assets/{}/hold-status" })
            Assert.Contains(endpoints, e => NormRoute(e.Template).EndsWith(named, StringComparison.Ordinal)); // the sweep reaches the R7 routes

        var violations = new List<string>();
        foreach (var (template0, parameters) in endpoints)
        {
            var path = Regex.Replace(template0, @"\{(\w+)(:[^}]*)?\}", m =>
            {
                var prefix = NormRoute(template0[..m.Index] + "{}");
                var hit = ids.OrderByDescending(kv => kv.Key.Length).FirstOrDefault(kv => prefix.EndsWith(kv.Key, StringComparison.Ordinal));
                return (hit.Key is null ? Guid.CreateVersion7() : hit.Value).ToString();
            });
            var withQuery = path + "?" + string.Join('&', parameters.Where(query.ContainsKey).Select(p => $"{p}={Uri.EscapeDataString(query[p])}"));
            foreach (var url in new[] { path, withQuery }.Distinct())
            {
                var body = await (await ext.Client.GetAsync(url)).Content.ReadAsStringAsync();
                foreach (var (what, mark) in markers)
                {
                    if (body.Contains(mark, StringComparison.OrdinalIgnoreCase)) violations.Add($"GET {url} shows the {what} [{NormRoute(template0)}]");
                }
            }
        }

        Assert.True(violations.Count == 0, $"a {kind} caller sees R7 data:\n{string.Join('\n', violations)}");

        // control: the administrator reads the same data
        Assert.Contains("annual_inspection_certificate", await R7.TextAsync(await x.AdminA.GetAsync($"{R7.RequiredItems}?record_type=asset&recordType=asset")), StringComparison.Ordinal);
        Assert.Contains(marker, await R7.TextAsync(await x.AdminA.GetAsync(R7.Releases)), StringComparison.Ordinal);
        Assert.Contains(check.ToString(), await R7.TextAsync(await x.AdminA.GetAsync(R7.InstallChecks)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(clock.ToString(), await R7.TextAsync(await x.AdminA.GetAsync(R7.ClockHealth)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(permit.ToString(), await R7.TextAsync(await R7.PreviewAsync(x.AdminA, packId)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(hold.ToString(), await R7.TextAsync(await x.AdminA.GetAsync($"{R7.HoldStatus}?siteId={x.South}&site_id={x.South}")), StringComparison.OrdinalIgnoreCase);
    }
}
