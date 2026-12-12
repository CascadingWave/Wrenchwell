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
/// Run 9 R5 (QA, red first; the R3-FIX S1 / R4_S1 sweep extended to the R5 surfaces WITHOUT editing R3FixSignTests): an external caller of
/// either kind (sign_only assigned to an extension request; external_read scoped to that record type) reads every GET route of the R5 surfaces
/// (taken from the API's endpoint metadata: permits, permit template versions, documents and their links and pins, the controlled register,
/// holds, the idle list) and never sees the organization's R5 data; the administrator does on the same routes (control). {id} segments take the
/// matching R5 row id, query parameters a fixture value by the handler's parameter name (called once without, once with). Any status is accepted.
/// </summary>
public sealed class R5SweepTests(TestDatabase fx)
{
    private static readonly string[] Fragments =
    [
        "/permits", "/checklists/permit-template-versions", "/checklists/permit-templates/{}/versions", "/documents/{}", "/document-pins", "/controlled-documents", "/holds",
        "/assets/idle", "/work-orders/{}/documents", "/locations/{}/documents",
    ];

    private static string NormRoute(string template) => Regex.Replace(template.TrimEnd('/'), @"\{[^}]+\}", "{}");

    [Theory] // Run 9 R5 (orchestrator: the sign-only and visibility guards of R3/R4 apply to the R5 routes): both external kinds see no permit, version, document, link, pin, register row, hold or idle asset; the administrator does (control)
    [InlineData("sign_only")]
    [InlineData("external_read")]
    public async Task R5_S1_GivenExternalAccount_WhenSweepingR5ReadRoutes_ThenNothingSeen(string kind)
    {
        var x = await OrgAsync(fx, "r5s1-" + kind[..4]);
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

        // the organization's R5 data (administrator A)
        var (template, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var version = await R5.PublishedVersionAsync(x.AdminA, template, R5.VersionBody(480));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var permitNo = "HW-SWEEP-" + Hex(6).ToUpperInvariant();
        var permit = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, version, "asset", pump, permitNo), "a permit"));
        var wo = await OrderAsync(fx, x);
        var docTitle = "SWEEP-DOC-" + Hex(6).ToUpperInvariant();
        var doc = await R5.DocumentAsync(fx, x, pump, docTitle);
        var loc = await fx.LocationAsync(x.Org, x.South, "Boiler room " + Hex(4));
        await R9Calc.OkAsync(await R5.LinkAsync(x.AdminA, doc, "location_node", loc), "link the boiler room");
        var pin = R9Calc.Id(await R9Calc.OkAsync(await R5.PinAsync(x.AdminA, wo, doc), "pin"));
        var plan = await R5.ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
        var cdTitle = "SWEEP-PLAN-" + Hex(6).ToUpperInvariant();
        var cd = R9Calc.Id(await R9Calc.OkAsync(await R5.RegisterAsync(x.AdminA, R5.RegisterForm(cdTitle, plan, x.South, x.AdminAId, 12, "2027-06-30")), "register"));
        var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        var holdNote = "SWEEP-HOLD-" + Hex(6).ToUpperInvariant();
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", pump, reason, holdNote));
        var idle = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        await R9Calc.OkAsync(await R5.StatusAsync(x.AdminA, idle, new() { ["status"] = "mothballed", ["reasonText"] = "Seasonal shutdown", ["mothballIntervalDays"] = 90 }), "mothball");

        var markers = new Dictionary<string, string>
        {
            ["permit id"] = permit.ToString(), ["permit number"] = permitNo, ["version id"] = version.ToString(), ["document id"] = doc.ToString(), ["document title"] = docTitle,
            ["pin id"] = pin.ToString(), ["register id"] = cd.ToString(), ["register title"] = cdTitle, ["hold id"] = hold.ToString(), ["hold note"] = holdNote,
            ["idle asset id"] = idle.ToString(),
        };
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/permits/{}"] = permit, ["/checklists/permit-template-versions/{}"] = version, ["/checklists/permit-templates/{}"] = template, ["/documents/{}"] = doc,
            ["/document-pins/{}"] = pin, ["/controlled-documents/{}"] = cd, ["/holds/{}"] = hold, ["/work-orders/{}"] = wo, ["/locations/{}"] = loc,
        };
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workOrderId"] = wo.ToString(), ["subjectKind"] = "asset", ["subjectId"] = pump.ToString(), ["state"] = "active", ["siteId"] = x.South.ToString(), ["status"] = "mothballed",
            ["overdue"] = "false", ["q"] = docTitle,
        };

        var endpoints = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => (Template: e.RoutePattern.RawText ?? string.Empty, Parameters: e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? []))
            .Where(e => Fragments.Any(f => NormRoute(e.Template).Contains(f, StringComparison.Ordinal))).ToList();
        foreach (var named in new[] { "/permits/status", "/permits/{}", "/holds", "/holds/{}", "/controlled-documents", "/assets/idle", "/documents/{}/links", "/work-orders/{}/documents" })
            Assert.Contains(endpoints, e => NormRoute(e.Template).EndsWith(named, StringComparison.Ordinal)); // the sweep reaches the R5 routes

        var violations = new List<string>();
        foreach (var (template0, parameters) in endpoints)
        {
            var path = Regex.Replace(template0, @"\{(\w+)(:[^}]*)?\}", m =>
            {
                var prefix = NormRoute(template0[..m.Index] + "{}");
                var hit = ids.OrderByDescending(kv => kv.Key.Length).FirstOrDefault(kv => prefix.EndsWith(kv.Key, StringComparison.Ordinal));
                return m.Groups[1].Value is "n" or "revisionNo" ? "1" : (hit.Key is null ? Guid.CreateVersion7() : hit.Value).ToString();
            });
            var withQuery = path + "?" + string.Join('&', parameters.Where(query.ContainsKey).Select(p => $"{p}={Uri.EscapeDataString(query[p])}"));
            foreach (var url in new[] { path, withQuery }.Distinct())
            {
                var body = await (await ext.Client.GetAsync(url)).Content.ReadAsStringAsync();
                foreach (var (what, marker) in markers)
                {
                    if (body.Contains(marker, StringComparison.OrdinalIgnoreCase)) violations.Add($"GET {url} shows the {what} [{NormRoute(template0)}]");
                }
            }
        }

        Assert.True(violations.Count == 0, $"a {kind} caller sees R5 data:\n{string.Join('\n', violations)}");

        // control: the administrator reads the same data
        Assert.Contains(holdNote, await (await x.AdminA.GetAsync($"{R5.Holds}/{hold}")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(permitNo, await (await x.AdminA.GetAsync($"{R5.Permits}/{permit}")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(cdTitle, await (await x.AdminA.GetAsync(R5.Controlled)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
