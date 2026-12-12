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
/// Run 9 R6 (QA, red first; the R3/R4/R5 sign-only and external_read sweeps extended to the R6 surfaces in a new class, WITHOUT editing the earlier
/// sweeps): an external caller of either kind (sign_only assigned to an extension request; external_read scoped to that record type) reads every
/// GET route of the R6 surfaces (taken from the API's endpoint metadata: couplings, validity, limit sets, instrument readings, part checks, timed
/// entries, the coupled timeline) and never sees the organization's R6 data; the administrator does on the same routes (control). {id} segments
/// take the matching R6 row id, query parameters a fixture value by the handler's parameter name (called once without, once with). Any status is
/// accepted. Contract: R6Support.cs T10.
/// </summary>
public sealed class R6SweepTests(TestDatabase fx)
{
    private static readonly string[] Fragments =
    [
        "/assets/{}/couplings", "/assets/{}/validity", "/checklists/limit-sets", "/instruments/{}/readings", "/inventory/part-checks", "/records/{}/{}/timed-entries",
        "/records/{}/{}/timed-plans", "/timeline/assets/{}",
    ];

    private static string NormRoute(string template) => Regex.Replace(template.TrimEnd('/'), @"\{[^}]+\}", "{}");

    [Theory] // Run 9 R6 (orchestrator: extend the R3/R4/R5 route sweeps to every new R6 GET route for both external account kinds): neither kind sees a coupling, valid-through row, limit set, reading, part check or timed entry; the administrator does (control)
    [InlineData("sign_only")]
    [InlineData("external_read")]
    public async Task R6_S1_GivenExternalAccount_WhenSweepingR6ReadRoutes_ThenNothingSeen(string kind)
    {
        await R6Q.EnsureFoodContactAsync(fx);
        var x = await OrgAsync(fx, "r6s1-" + kind[..4]);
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

        // the organization's R6 data (administrator A)
        var noteMark = "SWEEP-CPL-" + Hex(6).ToUpperInvariant();
        var tractor = await R6Q.AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var trailer = await R6Q.AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        var coupling = R9Calc.Id(await R9Calc.OkAsync(await R6Q.CoupleAsync(x.AdminA, tractor.Id, R6Q.CouplingBody(trailer.Id, "2027-01-10", note: noteMark)), "a coupling"));
        var (degc, _) = await R6Q.UnitsAsync(fx, x);
        var keyMark = "sweep_" + Hex(6);
        var limit = await R6Q.LimitOkAsync(x.AdminA, R6Q.LimitBody(tractor.Class, keyMark, 2.0m, 8.0m, degc, "2027-01-10"));
        var th07 = await R6Q.InstrumentAsync(fx, x, x.South, "TH-07", new DateOnly(2027, 1, 5), new DateOnly(2027, 9, 30));
        var (_, _) = await Run3.R4aQa.PublishedAsync(x.AdminA, Run3.R4aQa.Unique("Sweep check"), [R6Q.NumberStep("Cooler temperature", degc, null, "none", 2.0m, 8.0m)],
            attachments: [Run3.R4aQa.Attach("asset_class", tractor.Class, true)]);
        var wo = await R6Q.OrderOnAsync(fx, x, [tractor]);
        await R6Q.StartAsync(x.AdminA, wo);
        var step = await Run3.R4aQa.StepIdAsync(x.AdminA, wo, "Cooler temperature");
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(x.AdminA, wo, step, "done", value: "4.2", instrument: th07.Id), "a reading with TH-07");
        var msgMark = "SWEEP-CHECK-" + Hex(6).ToUpperInvariant() + " not food grade";
        var check = await R6Q.CheckOkAsync(x.AdminA, R6Q.CheckBody("asset", ["issue"], msgMark));
        var plan = R9Calc.Id(await R6Q.PlanOkAsync(x.AdminA, "work_order", wo, R6Q.PlanBody(Now.AddMinutes(-10), 30, 4)));
        var entryMark = "SWEEP-ENTRY-" + Hex(6).ToUpperInvariant();
        await R9Calc.OkAsync(await R6Q.EntryAsync(x.AdminA, "work_order", wo, plan, null, entryMark), "a timed entry");

        var markers = new Dictionary<string, string>
        {
            ["coupling id"] = coupling.ToString(), ["coupling note"] = noteMark, ["limit key"] = keyMark, ["limit id"] = limit.ToString(), ["check id"] = check.ToString(),
            ["check message"] = msgMark, ["plan id"] = plan.ToString(), ["entry note"] = entryMark, ["reading step id"] = step.ToString(),
        };
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/assets/{}"] = tractor.Id, ["/couplings/{}"] = coupling, ["/checklists/limit-sets/{}"] = limit, ["/instruments/{}"] = th07.Id, ["/inventory/part-checks/{}"] = check,
            ["/records/{}/{}"] = wo, ["/timed-plans/{}"] = plan, ["/timeline/assets/{}"] = tractor.Id,
        };
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["from"] = "2027-01-01", ["to"] = "2027-12-31", ["includeCoupled"] = "true", ["siteId"] = x.South.ToString(), ["assetClassId"] = tractor.Class.ToString(), ["limitKey"] = keyMark,
        };

        var endpoints = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => (Template: e.RoutePattern.RawText ?? string.Empty, Parameters: e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? []))
            .Where(e => Fragments.Any(f => NormRoute(e.Template).Contains(f, StringComparison.Ordinal))).ToList();
        foreach (var named in new[] { "/assets/{}/couplings", "/assets/{}/validity", "/checklists/limit-sets", "/instruments/{}/readings", "/inventory/part-checks", "/records/{}/{}/timed-entries" })
            Assert.Contains(endpoints, e => NormRoute(e.Template).EndsWith(named, StringComparison.Ordinal)); // the sweep reaches the R6 routes

        var violations = new List<string>();
        foreach (var (template0, parameters) in endpoints)
        {
            var path = Regex.Replace(template0, @"\{(\w+)(:[^}]*)?\}", m =>
            {
                if (m.Groups[1].Value is "kind") return "work_order";
                var prefix = NormRoute(template0[..m.Index] + "{}");
                var hit = ids.OrderByDescending(kv => kv.Key.Length).FirstOrDefault(kv => prefix.EndsWith(kv.Key, StringComparison.Ordinal));
                return (hit.Key is null ? Guid.CreateVersion7() : hit.Value).ToString();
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

        Assert.True(violations.Count == 0, $"a {kind} caller sees R6 data:\n{string.Join('\n', violations)}");

        // control: the administrator reads the same data
        Assert.Contains(noteMark, await (await x.AdminA.GetAsync($"{R6Q.AssetsApi}/{tractor.Id}/couplings")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(keyMark, await (await x.AdminA.GetAsync(R6Q.LimitSets)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(msgMark, await (await x.AdminA.GetAsync(R6Q.PartChecks)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(entryMark, await (await x.AdminA.GetAsync($"{R6Q.RecordsApi}/work_order/{wo}/timed-entries")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
