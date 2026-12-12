using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>
/// R4 finding (D53): a single-record export of a site-bound record (asset, location, site) needs records.export on that
/// record's site. A user whose export grant is limited to one site gets the same 404 as a missing record for another
/// site's asset, and the export of an asset on their own site works.
/// R6h SR1 (D88): whole-organization exports (complete export, audit packet), the export of an organization-level record
/// (user, role, legal hold, purge policy) and the organization-wide audit viewer and security events need the permission on
/// all sites (403 otherwise); the export list, detail, download and hash check show a site-limited user only their own
/// exports and single-record exports of records on their sites (404 like a missing export otherwise).
/// </summary>
public sealed class ExportSiteScopeTests(TestDatabase fx)
{
    private const string Manifests = "SELECT count(*) FROM audit.export_manifest";
    private const string ExportJobs = "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'tenant_full_export'";
    private const string Denials = "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'";

    [Fact]
    public async Task PLT24_GivenExportLimitedToOneSite_WhenExportingAnotherSitesAsset_ThenNotFoundAndNothingProduced()
    {
        var o = await R2.OrgAsync(fx, "export-site-scope");
        var s = await fx.StructureAsync(o);
        var mine = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Room1, "ESS-1");
        var theirs = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Site2Room, "ESS-2");
        const string email = "scoped.admin@export-site-scope.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Sid Scoped", email, BaselineRoles.Administrator, [o.Org.SiteId]);
        var scoped = await fx.SessionAsync(o.Org.Code, email);

        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.export_manifest");
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await scoped.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = theirs, formats = new[] { "electronic" } }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await scoped.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "location_node", entityId = s.Site2Room, formats = new[] { "electronic" } }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await scoped.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "site", entityId = s.Site2, formats = new[] { "electronic" } }));
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.export_manifest"));

        // control: the same user exports an asset on their own site; an all-sites administrator exports the other one
        await R2.AssertStatusAsync(HttpStatusCode.OK, await scoped.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = mine, formats = new[] { "electronic" } }));
        var admin = await fx.AdminAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = theirs, formats = new[] { "electronic" } }));
    }

    private sealed record Scoped(ApprovalOrg O, R4Assets.Structure S, Guid Mine, Guid Theirs, ApiClient User, ApiClient Admin);

    /// <summary>An organization with two sites, an asset on each, and Sid: Administrator limited to the main site (as above).</summary>
    private async Task<Scoped> ScopedAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await fx.StructureAsync(o);
        var mine = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Room1, "SR1-1");
        var theirs = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Site2Room, "SR1-2");
        var email = $"scoped.admin@{key}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Sid Scoped", email, BaselineRoles.Administrator, [o.Org.SiteId]);
        return new Scoped(o, s, mine, theirs, await fx.SessionAsync(o.Org.Code, email), await fx.AdminAsync(o));
    }

    private static async Task<Guid> ExportAsync(ApiClient c, object body) => Guid.Parse((string)(await R2.OkJsonAsync(await c.PostAsync("/api/v1/exports", body)))["id"]!);

    private static object Single(string type, Guid id) => new { kind = "single_record", entityType = type, entityId = id, formats = new[] { "electronic" } };

    private static async Task<object> PacketAsync(TestDatabase fx, Guid org)
    {
        var today = await fx.TodayAsync(org);
        return new { kind = "audit_packet", from = today.AddDays(-1).ToString("yyyy-MM-dd"), to = today.ToString("yyyy-MM-dd"), formats = new[] { "electronic" } };
    }

    private static readonly object TenantFull = new { kind = "tenant_full", formats = new[] { "electronic" } };

    private static async Task<string> BodyWithoutTrace(HttpResponseMessage res)
    {
        var json = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    [Fact] // R6h SR1: a site-limited exporter cannot request the complete export or an audit packet: 403, no manifest, no job, the refusal audited
    public async Task R6h_SR1_GivenExportLimitedToOneSite_WhenRequestingCompleteExportOrAuditPacket_ThenForbiddenAndNothingCreated()
    {
        var x = await ScopedAsync("sr1-whole-org");
        var org = x.O.Org.OrgId;
        var manifests = await fx.CountAsync(org, Manifests);
        var jobs = await fx.CountAsync(org, ExportJobs);
        var denials = await fx.CountAsync(org, Denials);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.PostAsync("/api/v1/exports", TenantFull));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.PostAsync("/api/v1/exports", await PacketAsync(fx, org)));

        Assert.Equal(manifests, await fx.CountAsync(org, Manifests));
        Assert.Equal(jobs, await fx.CountAsync(org, ExportJobs));
        Assert.Equal(denials + 2, await fx.CountAsync(org, Denials));

        // control: the all-sites administrator runs both
        await ExportAsync(x.Admin, TenantFull);
        await ExportAsync(x.Admin, await PacketAsync(fx, org));
        Assert.Equal(manifests + 2, await fx.CountAsync(org, Manifests));
        Assert.Equal(jobs + 1, await fx.CountAsync(org, ExportJobs));
    }

    [Fact] // R6h SR1: other people's exports beyond the user's sites, complete exports and audit packets are not listed and answer 404 like a missing export
    public async Task R6h_SR1_GivenExportLimitedToOneSite_WhenListingOrOpeningOthersExports_ThenOnlyOwnAndOwnSitesVisible()
    {
        var x = await ScopedAsync("sr1-visibility");
        var org = x.O.Org.OrgId;
        var adminOther = await ExportAsync(x.Admin, Single("asset", x.Theirs)); // site 2: hidden
        var adminMine = await ExportAsync(x.Admin, Single("asset", x.Mine)); // site 1: visible (the user may export that record)
        var adminUser = await ExportAsync(x.Admin, Single("app_user", x.O.Org.TechId)); // organization-level: hidden
        var full = await ExportAsync(x.Admin, TenantFull); // hidden
        var packet = await ExportAsync(x.Admin, await PacketAsync(fx, org)); // hidden
        var own = await ExportAsync(x.User, Single("asset", x.Mine));

        var listed = (await R2.OkArrayAsync(await x.User.GetAsync("/api/v1/exports"))).Select(v => Guid.Parse((string)v!["id"]!)).ToHashSet();
        Assert.Contains(own, listed);
        Assert.Contains(adminMine, listed);
        Assert.DoesNotContain(adminOther, listed);
        Assert.DoesNotContain(adminUser, listed);
        Assert.DoesNotContain(full, listed);
        Assert.DoesNotContain(packet, listed);
        Assert.Empty((await R2.OkArrayAsync(await x.User.GetAsync("/api/v1/exports?kind=tenant_full"))).AsEnumerable());

        var missing = Guid.NewGuid();
        var missingGet = await BodyWithoutTrace(await x.User.GetAsync($"/api/v1/exports/{missing}"));
        var missingDownload = await BodyWithoutTrace(await x.User.GetAsync($"/api/v1/exports/{missing}/download"));
        var missingVerify = await BodyWithoutTrace(await x.User.PostAsync($"/api/v1/exports/{missing}/verify", null));
        var downloadsBefore = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action IN ('export.downloaded', 'export.hashes_verified')");
        foreach (var hidden in new[] { adminOther, adminUser, full, packet })
        {
            var get = await x.User.GetAsync($"/api/v1/exports/{hidden}");
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            Assert.Equal(missingGet, await BodyWithoutTrace(get));
            var download = await x.User.GetAsync($"/api/v1/exports/{hidden}/download");
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
            Assert.Equal(missingDownload, await BodyWithoutTrace(download));
            var verify = await x.User.PostAsync($"/api/v1/exports/{hidden}/verify", null);
            Assert.Equal(HttpStatusCode.NotFound, verify.StatusCode);
            Assert.Equal(missingVerify, await BodyWithoutTrace(verify));
        }

        Assert.Equal(downloadsBefore, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action IN ('export.downloaded', 'export.hashes_verified')"));

        // controls: the user opens, downloads and checks their own export and the administrator's export of a site-1 record
        foreach (var visible in new[] { own, adminMine })
        {
            await R2.AssertStatusAsync(HttpStatusCode.OK, await x.User.GetAsync($"/api/v1/exports/{visible}"));
            Assert.Contains("record.json", (await R2.DownloadExportAsync(x.User, visible)).Keys);
            Assert.True((bool)(await R2.OkJsonAsync(await x.User.PostAsync($"/api/v1/exports/{visible}/verify", null)))["passed"]!);
        }

        // control: the all-sites administrator sees every export, also the user's
        var adminListed = (await R2.OkArrayAsync(await x.Admin.GetAsync("/api/v1/exports"))).Select(v => Guid.Parse((string)v!["id"]!)).ToHashSet();
        Assert.Superset(new HashSet<Guid> { adminOther, adminMine, adminUser, full, packet, own }, adminListed);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync($"/api/v1/exports/{adminOther}/download"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync($"/api/v1/exports/{own}"));
    }

    [Fact] // R6h SR1: the single-record export of an organization-level record (user, role) needs records.export on all sites: 403 for any id, nothing produced
    public async Task R6h_SR1_GivenExportLimitedToOneSite_WhenExportingUserOrRole_ThenForbiddenAndNothingProduced()
    {
        var x = await ScopedAsync("sr1-org-records");
        var org = x.O.Org.OrgId;
        var roleId = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role ORDER BY name LIMIT 1"));
        var manifests = await fx.CountAsync(org, Manifests);

        // 403 (not 404): the refusal depends on the requester's grant, not on the record, and is given before the record is read,
        // so an existing and a never-existing id get the same answer (no existence oracle)
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.PostAsync("/api/v1/exports", Single("app_user", x.O.Org.TechId)));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.PostAsync("/api/v1/exports", Single("role", roleId)));
        var existing = await x.User.PostAsync("/api/v1/exports", Single("app_user", x.O.Org.AdminId));
        var never = await x.User.PostAsync("/api/v1/exports", Single("app_user", Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, never.StatusCode);
        Assert.Equal(await BodyWithoutTrace(existing), await BodyWithoutTrace(never));
        Assert.Equal(manifests, await fx.CountAsync(org, Manifests));

        // control: the all-sites administrator exports both
        await ExportAsync(x.Admin, Single("app_user", x.O.Org.TechId));
        await ExportAsync(x.Admin, Single("role", roleId));
        Assert.Equal(manifests + 2, await fx.CountAsync(org, Manifests));
    }

    [Fact] // R6h SR1: the organization-wide audit viewer and security events refuse a site-limited audit.view / audit.export grant (403, audited)
    public async Task R6h_SR1_GivenAuditViewLimitedToOneSite_WhenSearchingOpeningOrExportingEvents_ThenForbidden()
    {
        var x = await ScopedAsync("sr1-audit");
        var org = x.O.Org.OrgId;
        var eventId = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event ORDER BY seq LIMIT 1"));
        var today = await fx.TodayAsync(org);
        var period = $"from={today.AddDays(-1):yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        var denials = await fx.CountAsync(org, Denials);
        var reports = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'export.security_report'");

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.GetAsync("/api/v1/audit/events"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.GetAsync($"/api/v1/audit/events?siteId={x.O.Org.SiteId}"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.GetAsync($"/api/v1/audit/events/{eventId}"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.GetAsync($"/api/v1/audit/security?{period}"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.User.PostAsync($"/api/v1/audit/security/export?{period}", null));
        Assert.Equal(denials + 5, await fx.CountAsync(org, Denials));
        Assert.Equal(reports, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'export.security_report'"));

        // control: the all-sites administrator searches, opens and exports
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync("/api/v1/audit/events"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync($"/api/v1/audit/events/{eventId}"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.GetAsync($"/api/v1/audit/security?{period}"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await x.Admin.PostAsync($"/api/v1/audit/security/export?{period}", null));
    }
}
