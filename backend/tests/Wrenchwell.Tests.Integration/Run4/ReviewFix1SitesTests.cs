using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 review fix round 1, Builder 2 (orchestrator reviews at 8d553f6; brief dev_scratch\briefs\rf1_fixes.md): F4 the site time-zone change
/// ignores the client effectiveFrom, F7 the site form refuses a zone change, F9 a PM change proposal is decided only by an approver at every
/// site of the proposal, F10 (S3) the PM and inspection CSV exports write only rows and targets at the caller's scheduling.export sites
/// (intersection with scheduling.view). Everything is reached through HTTP and SQL text so the project compiles before the fixes (red).
/// Every test owns its organization or its PM. Synthetic data only.
/// </summary>
public sealed class ReviewFix1SitesTests(TestDatabase fx)
{
    private const string SiteFormZoneCode = "site_time_zone_use_dedicated_route";
    private const string ApproveScopeCode = "pm_approve_site_scope";
    private const string Ny = "America/New_York";

    private static string Key(string name) => "r4rf1b-" + name;

    // ============================================================================ F4 the dedicated zone change ignores the client effectiveFrom

    private async Task<(ApprovalOrg O, ApiClient Admin, Guid Site, int Rv, long Rows)> ZoneOrgAsync(string key)
    {
        var o = await R2.OrgAsync(fx, Key(key));
        var admin = await fx.AdminAsync(o);
        var zone = await R1b.ZoneAsync(admin, o.Org.SiteId);
        return (o, admin, o.Org.SiteId, (int)zone["rowVersion"]!, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, o.Org.SiteId));
    }

    // the change row (previous zone set), never the creation row
    private async Task<DateTimeOffset> NewestEffectiveAsync(Guid org, Guid site) =>
        new(DateTime.SpecifyKind(await fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTime>(c,
            "SELECT effective_from FROM app.site_timezone_history WHERE site_id = @s AND previous_tz_id IS NOT NULL ORDER BY id DESC LIMIT 1", ("s", site))), DateTimeKind.Utc));

    [Theory] // F4: a client effectiveFrom a day in the past (back-dated) or a day in the future is refused 422 on effectiveFrom; the zone, the history and the audit are unchanged
    [InlineData(-1)]
    [InlineData(1)]
    public async Task F4_GivenEffectiveFromOutsideSkew_WhenZoneChanged_Then422AndNothingWritten(int days)
    {
        var (o, admin, site, rv, rows) = await ZoneOrgAsync(days < 0 ? "f4-past" : "f4-future");
        var audits = await R1b.ZoneAuditAsync(fx, o.Org.OrgId, site);

        var res = await R1b.PutZoneAsync(admin, site, R1b.Auckland, "Site relocated to the Auckland depot", rv, DateTimeOffset.UtcNow.AddDays(days));

        await R1b.FieldErrorAsync(res, $"effectiveFrom {days:+0;-0} day", "effectiveFrom");
        Assert.Equal(R1b.Chicago, await R1b.SiteZoneSqlAsync(fx, o.Org.OrgId, site));
        Assert.Equal(rows, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site));
        Assert.Equal(audits, await R1b.ZoneAuditAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // F4: no effectiveFrom: the change is effective at the server clock now (the history row's effective_from is the server time of the request)
    public async Task F4_GivenNoEffectiveFrom_WhenZoneChanged_ThenEffectiveAtServerNow()
    {
        var (o, admin, site, rv, rows) = await ZoneOrgAsync("f4-omitted");
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        await R1b.OkAsync(await R1b.PutZoneAsync(admin, site, R1b.Auckland, "Site relocated to the Auckland depot", rv), "change zone, no effectiveFrom");

        var after = DateTimeOffset.UtcNow.AddSeconds(5);
        Assert.Equal(rows + 1, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site));
        var effective = await NewestEffectiveAsync(o.Org.OrgId, site);
        Assert.InRange(effective, before, after);
    }

    [Fact] // F4: a client effectiveFrom inside the clock skew (2 minutes back) is accepted but NOT used: the history row is effective at the server time, never the client's value
    public async Task F4_GivenEffectiveFromInsideSkew_WhenZoneChanged_ThenServerTimeUsed()
    {
        var (o, admin, site, rv, _) = await ZoneOrgAsync("f4-skew");
        var client = DateTimeOffset.UtcNow.AddMinutes(-2);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        await R1b.OkAsync(await R1b.PutZoneAsync(admin, site, R1b.Auckland, "Site relocated to the Auckland depot", rv, client), "change zone, effectiveFrom 2 minutes back");

        var effective = await NewestEffectiveAsync(o.Org.OrgId, site);
        Assert.True(effective >= before, $"the history row is effective at the server time ({effective:O}), not the client value ({client:O})");
    }

    [Fact] // F4 sibling: the zone change preview still answers valid with the open clock count and writes nothing
    public async Task F4_Sibling_GivenPreview_WhenCalled_ThenValidAndNothingWritten()
    {
        var (o, admin, site, _, rows) = await ZoneOrgAsync("f4-preview");

        var preview = await R1b.OkAsync(await R1b.PreviewZoneAsync(admin, site, R1b.Auckland), "preview zone");

        Assert.True((bool)preview["valid"]!);
        Assert.NotNull(preview["openDeadlineClocks"]);
        Assert.Equal(rows, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site));
        Assert.Equal(R1b.Chicago, await R1b.SiteZoneSqlAsync(fx, o.Org.OrgId, site));
    }

    // ============================================================================ F7 the site form refuses a zone change

    private static object SiteBody(JsonObject d, string zone, string? city = null) => new
    {
        name = (string?)d["name"], shortCode = (string?)d["shortCode"], addressLine1 = (string?)d["addressLine1"] ?? "1 Sample Street", addressLine2 = (string?)d["addressLine2"],
        city = city ?? (string?)d["city"] ?? "Springfield", region = (string?)d["region"], postalCode = (string?)d["postalCode"], country = (string?)d["country"] ?? "US",
        timeZone = zone, contactName = (string?)d["contactName"], contactDetails = (string?)d["contactDetails"], rowVersion = (int)d["rowVersion"]!,
    };

    private async Task<(ApprovalOrg O, ApiClient Admin, Guid Site, JsonObject Detail)> FormSiteAsync(string key)
    {
        var o = await R2.OrgAsync(fx, Key(key));
        var admin = await fx.AdminAsync(o);
        var created = await R3Pm.OkOrCreatedAsync(await admin.PostAsync("/api/v1/sites", G4S1.NewSite("RF1 Yard " + Guid.NewGuid().ToString("N")[..6], R1b.Chicago)), "create site");
        var site = R1b.Id(created);
        return (o, admin, site, await R1b.OkAsync(await admin.GetAsync($"/api/v1/sites/{site}"), "GET site"));
    }

    [Fact] // F7: the site form PUT with a different zone is refused 409 with a problem code naming the dedicated time-zone change; the zone, the history and the other fields are unchanged
    public async Task F7_GivenDifferentZone_WhenSiteFormSaved_Then409AndZoneUnchanged()
    {
        var (o, admin, site, d) = await FormSiteAsync("f7-refuse");
        var rows = await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site);

        var res = await admin.PutAsync($"/api/v1/sites/{site}", SiteBody(d, Ny, city: "Shelbyville"));

        await R1b.CodeAsync(res, HttpStatusCode.Conflict, SiteFormZoneCode, "site form zone change");
        var now = await R1b.OkAsync(await admin.GetAsync($"/api/v1/sites/{site}"), "GET site");
        Assert.Equal(R1b.Chicago, (string?)now["timeZone"]);
        Assert.Equal((string?)d["city"], (string?)now["city"]);
        Assert.Equal(rows, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // F7 guard: the site form PUT with the SAME zone and another field changed saves the field (an equal zone is no change); no history row
    public async Task F7_GivenSameZone_WhenSiteFormSaved_ThenOtherFieldSaved()
    {
        var (o, admin, site, d) = await FormSiteAsync("f7-same");
        var rows = await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site);

        var saved = await R1b.OkAsync(await admin.PutAsync($"/api/v1/sites/{site}", SiteBody(d, R1b.Chicago, city: "Shelbyville")), "site form, same zone");

        Assert.Equal("Shelbyville", (string?)saved["city"]);
        Assert.Equal(R1b.Chicago, (string?)saved["timeZone"]);
        Assert.Equal(rows, await R1b.HistoryRowsAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // F7 sibling: the dedicated path still needs a reason (422 reason) and, with one, changes the zone of the site the form refused to change
    public async Task F7_Sibling_GivenDedicatedPath_WhenReasonGiven_ThenZoneChanged()
    {
        var (o, admin, site, d) = await FormSiteAsync("f7-dedicated");
        await R1b.CodeAsync(await admin.PutAsync($"/api/v1/sites/{site}", SiteBody(d, Ny)), HttpStatusCode.Conflict, SiteFormZoneCode, "site form zone change");
        var zone = await R1b.ZoneAsync(admin, site);

        await R1b.FieldErrorAsync(await R1b.PutZoneAsync(admin, site, Ny, null, (int)zone["rowVersion"]!), "dedicated path without a reason", "reason");
        var changed = await R1b.OkAsync(await R1b.PutZoneAsync(admin, site, Ny, "Site moved to the east coast depot", (int)zone["rowVersion"]!), "dedicated zone change");

        Assert.Equal(Ny, (string?)changed["timeZone"]);
        Assert.Equal(Ny, await R1b.SiteZoneSqlAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // F7 sibling: the dedicated path still needs scheduling.administer: a Planner (site edit rights, no administer) gets 403 and the zone is unchanged
    public async Task F7_Sibling_GivenNoAdminister_WhenDedicatedPathCalled_Then403()
    {
        var (o, admin, site, _) = await FormSiteAsync("f7-administer");
        var planner = await R1b.UserAsync(fx, o, "PLN", "f7pln");
        var zone = await R1b.ZoneAsync(admin, site);

        await R1b.StatusAsync(await R1b.PutZoneAsync(planner.Client, site, Ny, "Planner tries", (int)zone["rowVersion"]!), HttpStatusCode.Forbidden, "planner zone change");

        Assert.Equal(R1b.Chicago, await R1b.SiteZoneSqlAsync(fx, o.Org.OrgId, site));
    }

    // ============================================================================ F9 the approver must hold approve at every site of the proposal

    private static void AddTarget(Dictionary<string, object?> input, Guid asset, Guid site) =>
        ((List<Dictionary<string, object?>>)input["targets"]!).Add(R2Pm.AssetTarget(asset, site));

    private async Task<(R2Pm.Ctx C, Guid Pm)> RegulatedSiteAPmAsync(string key)
    {
        var c = await R2Pm.SetupAsync(fx, Key(key));
        var pm = R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))],
            targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]))));
        return (c, pm);
    }

    private Task<long> LiveTargetAsync(Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_id = @a AND removed_at IS NULL", ("p", pm), ("a", asset));

    [Fact] // F9: a proposal adding a Site B target, decided by a Supervisor with scheduling.approve at Site A only: 403 pm_approve_site_scope, the proposal stays Proposed and the PM unchanged; the second administrator (all sites) approves it and the Site B target is live
    public async Task F9_GivenProposalAddingSiteB_WhenSiteAApproverDecides_Then403AndAllSitesApproverApproves()
    {
        var (c, pm) = await RegulatedSiteAPmAsync("f9-addsite");
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "f9supa", c.Site);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => AddTarget(i, c.X.Site2Asset, c.Site2), reason: "Authority bulletin QA-9 adds the Site B unit"));

        await R1b.CodeAsync(await R2Pm.DecideAsync(supA.Client, pid, true), HttpStatusCode.Forbidden, ApproveScopeCode, "Site A approver approves a Site B proposal");

        Assert.Equal(PmProposalStates.Proposed, (string?)(await R2Pm.ProposalAsync(c.Admin, pid))["state"]);
        Assert.Equal(1, (int)(await R2Pm.ViewAsync(c.Admin, pm))["version"]!);
        Assert.Equal(0L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));

        var decided = await R1b.OkAsync(await R2Pm.DecideAsync(await R2Pm.Admin2Async(fx, c), pid, true), "all-sites approver approves");
        Assert.Equal(PmProposalStates.Approved, (string?)decided["state"]);
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    // review fix round 2 G3 (disclosed edit): was F9_GivenProposalAddingSiteB_WhenSiteAApproverRejects_Then403 (reject refused 403
    // pm_approve_site_scope, still Proposed). G3 applies the proposal-site check to APPROVE only: the same rejection now succeeds (Rejected).
    [Fact] // F9 / G3: the Site A approver CAN reject the Site B proposal (Rejected; the PM is unchanged, the Site B target never live)
    public async Task F9_GivenProposalAddingSiteB_WhenSiteAApproverRejects_ThenRejected()
    {
        var (c, pm) = await RegulatedSiteAPmAsync("f9-reject");
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "f9supr", c.Site);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => AddTarget(i, c.X.Site2Asset, c.Site2), reason: "Authority bulletin QA-9 adds the Site B unit"));

        var rejected = await R1b.OkAsync(await R2Pm.DecideAsync(supA.Client, pid, false, "Not at this site"), "Site A approver rejects");

        Assert.Equal(PmProposalStates.Rejected, (string?)rejected["state"]);
        Assert.Equal(0L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    [Fact] // F9 sibling: a proposal that adds no site (a longer maximum) is still approved by the Site A Supervisor (version 2)
    public async Task F9_Sibling_GivenProposalWithoutNewSite_WhenSiteAApproverApproves_ThenApproved()
    {
        var (c, pm) = await RegulatedSiteAPmAsync("f9-nosite");
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "f9supn", c.Site);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => i["hardMaxValue"] = 18));

        var decided = await R1b.OkAsync(await R2Pm.DecideAsync(supA.Client, pid, true), "Site A approver approves a Site A change");

        Assert.Equal(PmProposalStates.Approved, (string?)decided["state"]);
        Assert.Equal(2, (int)(await R2Pm.ViewAsync(c.Admin, pm))["version"]!);
    }

    [Fact] // F9 sibling (K61): an import-made proposal (actor kind import) raising the maximum AND adding the Site B asset goes through the same rule: Site A approver 403 pm_approve_site_scope, the second administrator approves
    public async Task F9_GivenImportMadeProposalAddingSiteB_WhenSiteAApproverDecides_Then403()
    {
        var c = await R2Pm.SetupAsync(fx, Key("f9-import"));
        var name = "QAF" + Guid.NewGuid().ToString("N")[..8] + " regulated";
        var pm = R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]))));
        var tagB = await fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", c.X.Site2Asset)));
        var (header, row, _) = await ExportOneAsync(c.Admin, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColHardMax)] = "18";
        changed[Csv.Col(header, R4Pm.ColAssetTag)] = row[Csv.Col(header, R4Pm.ColAssetTag)] + ";" + tagB;
        var preview = await R4Pm.PreviewOkAsync(c.Admin, Csv.Write([header, changed]), "f9-import.csv");
        Assert.Empty(R4Pm.Errors(preview));
        Assert.Equal(1, R4Pm.N(preview, "proposals"));
        await R4Pm.CommitOkAsync(c.Admin, R4Pm.BatchId(preview));
        var proposal = Assert.Single(await R4Pm.ProposalsOfAsync(fx, c.Org, pm));
        Assert.Equal("import", (string?)proposal["created_actor_kind"]);
        var pid = R1b.Id(proposal);
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "f9supi", c.Site);

        await R1b.CodeAsync(await R2Pm.DecideAsync(supA.Client, pid, true), HttpStatusCode.Forbidden, ApproveScopeCode, "Site A approver approves an import proposal adding Site B");
        Assert.Equal(PmProposalStates.Proposed, (string?)(await R2Pm.ProposalAsync(c.Admin, pid))["state"]);

        await R1b.OkAsync(await R2Pm.DecideAsync(await R2Pm.Admin2Async(fx, c), pid, true), "all-sites approver approves the import proposal");
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    // ============================================================================ F10 (S3) the CSV exports are limited to the scheduling.export sites

    private static async Task<(string[] Header, string[] Row, string Text)> ExportOneAsync(ApiClient c, string name)
    {
        var text = await R4Pm.ExportOkAsync(c, q: name);
        var rows = Csv.Parse(text);
        return (rows[0], Assert.Single(rows.Skip(1), r => r.Length > 1), text);
    }

    /// <summary>A user viewing Site A and Site B (role 1) who exports at Site A only (role 2: view + export at A); extra permissions go on role 1.</summary>
    private async Task<R3bQa.U> ViewAbExportAAsync(R2Pm.Ctx c, string who, params string[] extra)
    {
        var u = await R7.RoleUserAsync(fx, c, who, [c.Site, c.Site2], ["scheduling.view", .. extra]);
        var exportRole = await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA RF1 exp {Guid.NewGuid():N}"[..28], description = "RF1 export at Site A", sessionTimeoutOverrideMinutes = (int?)null,
                permissions = new[] { "scheduling.view", "scheduling.export" }, rowVersion = (int?)null }), "create export role");
        await R1b.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = R1b.Id(exportRole), allSites = false, siteIds = new[] { c.Site }, reason = "QA export at Site A only" }), "assign export role at Site A");
        return new R3bQa.U(u.Id, await fx.SessionAsync(c.X.O.Org.Code, u.Email), u.Name, u.Email);
    }

    private async Task<(R2Pm.Ctx C, Guid Pm, string Name, string TagA, string TagB, Guid AssetB)> TwoSitePmAsync(string key)
    {
        var c = await R2Pm.SetupAsync(fx, Key(key));
        var assetA = await R3Pm.NewAssetAsync(c);
        var assetB = c.X.Site2Asset;
        var name = "QAY" + Guid.NewGuid().ToString("N")[..8] + " two sites";
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(assetA, c.Site), R2Pm.AssetTarget(assetB, c.Site2)])));
        var tagA = await fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", assetA)));
        var tagB = await fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", assetB)));
        return (c, pm, name, tagA, tagB, assetB);
    }

    [Fact] // F10 (S3): a user with view at Site A and B but export at Site A only exports the two-site PM with ONLY the Site A target (the Site B tag and id never appear), and a PM targeting only Site B is not in the file at all
    public async Task F10_GivenViewAbExportA_WhenPmExported_ThenOnlySiteARowsAndTargets()
    {
        var (c, _, name, tagA, tagB, assetB) = await TwoSitePmAsync("f10-pm");
        var onlyB = "QAY" + Guid.NewGuid().ToString("N")[..8] + " site B only";
        await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: onlyB, targets: [R2Pm.AssetTarget(assetB, c.Site2)]));
        var user = await ViewAbExportAAsync(c, "f10pm");

        var (header, row, text) = await ExportOneAsync(user.Client, name);
        var tags = row[Csv.Col(header, R4Pm.ColAssetTag)];
        Assert.Contains(tagA, tags, StringComparison.Ordinal);
        Assert.DoesNotContain(tagB, text, StringComparison.Ordinal);
        Assert.DoesNotContain(assetB.ToString(), text, StringComparison.OrdinalIgnoreCase);

        var bText = await R4Pm.ExportOkAsync(user.Client, q: onlyB);
        Assert.DoesNotContain(Csv.Parse(bText).Skip(1), r => r.Length > 1);
        Assert.DoesNotContain(onlyB, bText, StringComparison.Ordinal);
    }

    [Fact] // F10 sibling: an all-sites exporter (the administrator) still gets the Site B only PM and both targets of the two-site PM
    public async Task F10_Sibling_GivenAllSitesExporter_WhenPmExported_ThenBothSites()
    {
        var (c, _, name, tagA, tagB, assetB) = await TwoSitePmAsync("f10-pm-all");
        var onlyB = "QAY" + Guid.NewGuid().ToString("N")[..8] + " site B only";
        await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: onlyB, targets: [R2Pm.AssetTarget(assetB, c.Site2)]));

        var (header, row, _) = await ExportOneAsync(c.Admin, name);
        Assert.Contains(tagA, row[Csv.Col(header, R4Pm.ColAssetTag)], StringComparison.Ordinal);
        Assert.Contains(tagB, row[Csv.Col(header, R4Pm.ColAssetTag)], StringComparison.Ordinal);
        await ExportOneAsync(c.Admin, onlyB);
    }

    // review fix round 3 H1 (disclosed edit): restored to the round 1 expectation. Round 2 (G2) had changed it to "the preview is one update",
    // which was the C1 data loss (an export-limited user's own file removed the Site B target); H1 compares against the export sites again.
    [Fact] // F10 / H1 round-trip guard (G4-B5): the view-A-B / export-A user (with create and edit) imports its own export: never an update or a proposal; committed, the Site B target (outside its export sites) stays live
    public async Task F10_GivenViewAbExportARoundTrip_WhenImported_ThenSiteBTargetKept()
    {
        var (c, pm, name, _, _, assetB) = await TwoSitePmAsync("f10-roundtrip");
        var user = await ViewAbExportAAsync(c, "f10rt", "scheduling.create", "scheduling.edit");
        var (_, _, text) = await ExportOneAsync(user.Client, name);

        var report = await R4Pm.PreviewOkAsync(user.Client, text, "f10-roundtrip.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.True(R4Pm.N(report, "updates") == 0 && R4Pm.N(report, "proposals") == 0 && R4Pm.N(report, "creates") == 0,
            $"an export-limited round trip is never an update, proposal or create: {report.ToJsonString()}");
        await R4Pm.CommitOkAsync(user.Client, R4Pm.BatchId(report));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, assetB));
    }

    [Fact] // F10 (S3): the inspection export of the view-A-B / export-A user has the Site A row and not the Site B row; the administrator's export has both
    public async Task F10_GivenViewAbExportA_WhenInspectionsExported_ThenOnlySiteARows()
    {
        var c = await R3Pm.CtxAsync(fx, Key("f10-ins"));
        var marker = "QAZ" + Guid.NewGuid().ToString("N")[..8];
        var assetA = await R3Pm.NewAssetAsync(c);
        var assetB = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(assetA, null, requirementName: marker + " site A"));
        await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(assetB, null, requirementName: marker + " site B"));
        var user = await ViewAbExportAAsync(c, "f10ins");

        var mine = Csv.Parse(await R5Ins.ExportOkAsync(user.Client)).SelectMany(r => r).ToList();
        Assert.Contains(mine, x => x.Contains(marker + " site A", StringComparison.Ordinal));
        Assert.DoesNotContain(mine, x => x.Contains(marker + " site B", StringComparison.Ordinal));

        var all = Csv.Parse(await R5Ins.ExportOkAsync(c.Admin)).SelectMany(r => r).ToList();
        Assert.Contains(all, x => x.Contains(marker + " site A", StringComparison.Ordinal));
        Assert.Contains(all, x => x.Contains(marker + " site B", StringComparison.Ordinal));
    }

    [Fact] // F10 sibling: the inspection LIST of the same user (scheduling.view at A and B) still shows both sites' rows; only the export is narrowed
    public async Task F10_Sibling_GivenViewAbExportA_WhenInspectionsListed_ThenBothSites()
    {
        var c = await R3Pm.CtxAsync(fx, Key("f10-ins-list"));
        var marker = "QAZ" + Guid.NewGuid().ToString("N")[..8];
        await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(await R3Pm.NewAssetAsync(c), null, requirementName: marker + " site A"));
        await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room), null, requirementName: marker + " site B"));
        var user = await ViewAbExportAAsync(c, "f10insl");

        var list = (await R1b.OkAsync(await user.Client.GetAsync("/api/v1/scheduling/inspections"), "inspection list")).ToJsonString();

        Assert.Contains(marker + " site A", list, StringComparison.Ordinal);
        Assert.Contains(marker + " site B", list, StringComparison.Ordinal);
    }
}
