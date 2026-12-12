using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>
/// Gate 4 Compliance/Security fix loop, round R6f (decision D84), finding 6: an import batch's detail, rows, source file and
/// error file hold the uploaded data of every site the file touched. Rule: they are visible to the person who uploaded the
/// batch and to people holding imports.view on all sites; anyone else gets the same 404 as a batch that does not exist.
/// </summary>
public sealed class R6fImportScopeTests(TestDatabase fx)
{
    private static async Task<string> BodyWithoutTrace(HttpResponseMessage res)
    {
        var json = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    [Fact] // R6f finding 6 (Medium): a site-scoped imports.view holder gets 404 (identical to a missing batch) for another person's batch; the uploader and an all-sites viewer read it
    public async Task R6f_F6_GivenSiteScopedViewer_WhenReadingOthersBatch_Then404LikeMissing()
    {
        var o = await R2.OrgAsync(fx, "r6f-imports");
        var admin = await fx.AdminAsync(o);
        await fx.LocationsAsync(o, admin, "F6");
        await fx.ClassAsync(o.Org.OrgId, "Pumps f6");
        var staged = await StageAsync(admin, "assets", AssetsCsv("F6X", "Pumps f6", "LOC-F6-1", 3, 2));
        var batch = Id(staged);
        await CommitAsync(admin, batch, skip: true);
        Assert.True((bool)(await DetailAsync(admin, batch))["hasErrorFile"]!, "setup: the batch has an error file");

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var viewRole = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Import viewers " + suffix, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "imports.view" }, rowVersion = (int?)null })))["id"]!);
        var siteEmail = $"sid.site.{suffix}@{o.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Sid Siteview", siteEmail, viewRole, [o.Org.SiteId]);
        var siteViewer = await fx.SessionAsync(o.Org.Code, siteEmail);
        var allEmail = $"al.all.{suffix}@{o.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Al Allview", allEmail, viewRole);
        var allViewer = await fx.SessionAsync(o.Org.Code, allEmail);

        var missing = Guid.NewGuid();
        foreach (var path in new[] { "", "/rows", "/source-file", "/error-file" })
        {
            var refused = await siteViewer.GetAsync($"/api/v1/imports/{batch}{path}");
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            var absent = await siteViewer.GetAsync($"/api/v1/imports/{missing}{path}");
            Assert.Equal(await BodyWithoutTrace(absent), await BodyWithoutTrace(refused));

            // controls: the uploader and a person with imports.view on all sites
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/imports/{batch}{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await allViewer.GetAsync($"/api/v1/imports/{batch}{path}")).StatusCode);
        }

        // the list shows the site-scoped viewer only batches they may open
        var list = await R2.OkJsonAsync(await siteViewer.GetAsync("/api/v1/imports"));
        Assert.DoesNotContain(list["items"]!.AsArray(), i => (string?)i!["id"] == batch.ToString());
    }
}
