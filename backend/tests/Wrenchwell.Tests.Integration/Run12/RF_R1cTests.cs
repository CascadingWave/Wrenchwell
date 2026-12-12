using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster A (QA, red first; head 624e66b0): work\fixitems_r1c.txt items 1 to 3 and work\fixitems_r1b.txt item (a). Each item
/// has a red-first test, a sibling-path test and a cross-org test (another organization's id answers the same 404 body as an unknown id).
/// Synthetic data only; fixed 2027 dates on the R9Clk mutable clock (site zone America/Chicago). QA contract (each lives here once; the
/// Developer honours it or raises it at Gate 4):
/// RC1 (r1c item 1, MEDIUM, RS roles). POST /role-templates/{code}/instances runs the grant ceiling for the template's keys on the target site
///     before anything is written, with the existing GrantCeiling refusal (403, ForbiddenException, no code; the texts are GrantCeiling's): the
///     caller holds users.administer at the site, roles.administer at the site (the ceiling of the template-only keys, F593:
///     pack_records.approve, permits.administer, permits.templates, retention.acknowledge_floor) and every NON-template-only key the template
///     grants at the site. A refusal leaves no role, no role_permission, no assignment and no access.roletemplate.instantiated row. The unknown
///     site and another organization's site still answer the unknown-site 404 (visibility before the ceiling). QA note: the fix item names
///     pack_records.approve as the key the caller lacks; pack_records.approve is template-only (TemplateOnlyPermissions.All, F593), so its
///     ceiling is roles.administer at the site and the "lacks a key" case is pinned with non-template-only keys (pack_records.sign on
///     authorized_employee, documents.approve on safety_coordinator); a caller with roles.administer at the site but without
///     pack_records.approve may still hand out the coordinator template (pinned, F593). Sibling grant paths unchanged: user role assignment
///     (here), team grants (re-run Identity.R6kGrantCeilingTests), user import (re-run Run7.R3UsersImportTests.ONB_R7_1_AC2).
/// RC2 (r1c item 2, LOW). GET /qualifications/warnings drops identity.qualificationwarning.shown rows whose new_value is null or not a JSON
///     object in SQL, before the ListMax (1000) cap: with 1001 such rows newest at the site and in range, an older valid row is answered.
/// RC3 (r1c item 3, LOW). Approving a headerless (legacy) procedure revision through POST /documents/{id}/revisions/{n}/approve answers 409
///     <c>procedure_revision_no_header</c> (not procedure_use_procedure_routes) with a message saying to reject the revision and create a new
///     revision through the procedure route; nothing persisted. CONFLICT (surfaced, not edited): R1ReviewFixTests
///     .RF1_GivenHeaderlessProcedureDraft_WhenApprovedThroughGenericRoute_Then409AndNothingPersisted pins procedure_use_procedure_routes for
///     the same call; it needs a disclosed amendment by the Developer when this code changes.
/// RB1 (r1b item (a), LOW, PEN-32-AC3). A field hide rule may name a field of the procedure header's entry kinds (energy_source,
///     isolation_point; QA decision: filter the entry fields by the same hidden set): POST /visibility-rules {subjectKind field, subjectCode
///     energy_control_procedure, fieldCode magnitude, roleId, effect hide} is accepted (today 422 "magnitude is not a field of this record
///     type"); the hidden field is then absent from the entries' fields of GET /procedures/{id}, from energySources of the print answer and
///     from the PDF export, for the role only; other entry fields stay.
/// </summary>
public sealed class RF_R1cTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Mar15 = Utc(2027, 3, 15, 15);
    private static readonly DateTimeOffset Feb13 = R5.Chi(2027, 2, 13, 9);
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);
    private static readonly DateTimeOffset Feb16 = R5.Chi(2027, 2, 16, 9);

    private const string NoHeader = "procedure_revision_no_header";
    private const string UseProcedureRoutes = "procedure_use_procedure_routes";
    private const string Instantiated = R12Rec.TemplateInstantiated;

    // ================================================================================= RC1 (r1c item 1): the grant ceiling on role template instances

    private sealed record Plant(R12Rec.Ext E, Guid LuisId);

    /// <summary>The fixture organization with the shipped pack on at South (Plant 1); technician Luis at South and Main (Plant 2).</summary>
    private async Task<Plant> PlantAsync(string key)
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "rf-" + key, Mar15);
        await R12Rec.ShippedOnAsync(fx, e.X);
        var tech = await fx.RoleIdAsync(e.X.Org, BaselineRoles.Technician);
        var (luis, _) = await RoleUserAsync(fx, e.X, tech, "Luis", e.X.South, e.X.Main);
        return new Plant(e, luis);
    }

    /// <summary>A person holding a custom role of <paramref name="permissions"/> at <paramref name="sites"/> (made by administrator A).</summary>
    private async Task<(Guid Id, ApiClient Client)> HolderAsync(R9Calc.Ctx x, string who, Guid[] sites, params string[] permissions)
    {
        var role = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(x.AdminA, "RF " + who, permissions);
        return await RoleUserAsync(fx, x, role, who, sites);
    }

    private static readonly string[] AdminVerbs = ["roles.view", "roles.administer", "users.view", "users.administer"];
    private static readonly string[] AuthorizedKeys = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"];

    /// <summary>The non-template-only keys of safety_coordinator (its template-only keys are pack_records.approve, permits.templates, retention.acknowledge_floor).</summary>
    // Run 12 R6 (disclosed amendment, Developer ruling F1004): the safety_coordinator template gains reports.view (the safety dashboard page),
    // a plain key, so a caller instantiating it must hold reports.view too (the grant ceiling is unchanged)
    private static readonly string[] CoordinatorPlainKeys = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "documents.view", "documents.approve", "reports.view"];

    private async Task NothingWrittenAsync(Guid org, Guid user, string what)
    {
        Assert.True(await fx.CountAsync(org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL") == 0, $"{what}: no template role");
        Assert.True(await fx.CountAsync(org, """
            SELECT count(*) FROM app.role_assignment a JOIN app.role r ON r.id = a.role_id WHERE r.template_code IS NOT NULL OR a.user_id = @u AND a.grant_reason LIKE 'Authorized on%'
            """, ("u", user)) == 0, $"{what}: no assignment");
        Assert.True(await R9Calc.AuditAsync(fx, org, Instantiated) == 0, $"{what}: no {Instantiated} row");
    }

    [Fact] // r1c item 1 (red): Rhea holds roles.administer, users.administer and every authorized_employee key at Plant 2 only; instantiating authorized_employee for Luis at Plant 1 is refused 403 (the grant ceiling; item 1: 201 today) and nothing is written; control: at Plant 2 it is 201
    public async Task RC1_GivenRolesAdministerAtPlant2Only_WhenInstantiatedAtPlant1_Then403AndNothingWritten()
    {
        var p = await PlantAsync("rc1-site");
        var (_, rhea) = await HolderAsync(p.E.X, "Rhea", [p.E.X.Main], [.. AdminVerbs, .. AuthorizedKeys]);

        var res = await R12Rec.InstantiateAsync(rhea, "authorized_employee", p.LuisId, p.E.X.South);
        await R9Calc.RefusedAsync(res, 403, null, null, "a Plant 2 role administrator instantiates at Plant 1 (item 1: the template path skipped the grant ceiling)");
        await NothingWrittenAsync(p.E.X.Org, p.LuisId, "refused at Plant 1");

        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(rhea, "authorized_employee", p.LuisId, p.E.X.Main), "control: Rhea instantiates at her own Plant 2");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, p.E.X.Org, Instantiated));
    }

    [Fact] // r1c item 1 (red): Ravi holds roles and users administer at Plant 1 and pack_records view, create and edit but NOT pack_records.sign (a key authorized_employee grants, not template-only); instantiating authorized_employee at Plant 1 is 403 and nothing is written
    public async Task RC1_GivenCallerLacksANonTemplateKey_WhenInstantiated_Then403AndNothingWritten()
    {
        var p = await PlantAsync("rc1-key");
        var (_, ravi) = await HolderAsync(p.E.X, "Ravi", [p.E.X.South], [.. AdminVerbs, "pack_records.view", "pack_records.create", "pack_records.edit"]);

        await R9Calc.RefusedAsync(await R12Rec.InstantiateAsync(ravi, "authorized_employee", p.LuisId, p.E.X.South), 403, null, null,
            "a caller without pack_records.sign hands it out through the template (item 1)");
        await NothingWrittenAsync(p.E.X.Org, p.LuisId, "caller without pack_records.sign");
    }

    [Fact] // r1c item 1 (red): Cora holds roles and users administer at Plant 1 and every safety_coordinator key except documents.approve; instantiating safety_coordinator at Plant 1 is 403, nothing written; F593 sibling: Kai holds every NON-template-only key and roles.administer (but no pack_records.approve, permits.templates, retention.acknowledge_floor) and instantiates it (201)
    public async Task RC1_GivenCoordinatorTemplate_WhenCallerLacksDocumentsApprove_Then403_AndTemplateOnlyKeysCoveredByRolesAdminister()
    {
        var p = await PlantAsync("rc1-coord");
        var (_, cora) = await HolderAsync(p.E.X, "Cora", [p.E.X.South], [.. AdminVerbs, .. CoordinatorPlainKeys.Where(k => k != "documents.approve")]);
        await R9Calc.RefusedAsync(await R12Rec.InstantiateAsync(cora, "safety_coordinator", p.LuisId, p.E.X.South), 403, null, null,
            "a caller without documents.approve hands it out through the coordinator template (item 1)");
        await NothingWrittenAsync(p.E.X.Org, p.LuisId, "caller without documents.approve");

        var (_, kai) = await HolderAsync(p.E.X, "Kai", [p.E.X.South], [.. AdminVerbs, .. CoordinatorPlainKeys]);
        var made = await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(kai, "safety_coordinator", p.LuisId, p.E.X.South),
            "F593: roles.administer at the site is the ceiling of the template-only keys");
        Assert.NotNull(R9Calc.G(made, "roleId"));
    }

    [Fact] // r1c item 1 sibling: the organization administrator (every permission on all sites) still instantiates (201); the user role assignment path keeps its ceiling: Rhea (Plant 2 only) assigning a pack viewer role to Luis at Plant 1 is 403, at Plant 2 200
    public async Task RC1_Sibling_GivenOtherGrantPaths_WhenUsed_ThenUnchanged()
    {
        var p = await PlantAsync("rc1-sib");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "the organization administrator instantiates");

        var (_, rhea) = await HolderAsync(p.E.X, "Rhea", [p.E.X.Main], [.. AdminVerbs, .. AuthorizedKeys]);
        var viewers = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(p.E.X.AdminA, "RF pack viewers", "pack_records.view");
        var before = await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND role_id = @r", ("u", p.LuisId), ("r", viewers));
        Assert.Equal(HttpStatusCode.Forbidden, (await rhea.PostAsync($"/api/v1/users/{p.LuisId}/role-assignments",
            new { roleId = viewers, allSites = false, siteIds = new[] { p.E.X.South }, reason = "RF sibling at Plant 1" })).StatusCode);
        Assert.Equal(before, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND role_id = @r", ("u", p.LuisId), ("r", viewers)));
        await R9Calc.OkAsync(await rhea.PostAsync($"/api/v1/users/{p.LuisId}/role-assignments",
            new { roleId = viewers, allSites = false, siteIds = new[] { p.E.X.Main }, reason = "RF sibling at Plant 2" }), "Rhea assigns at Plant 2");
    }

    [Fact] // r1c item 1 cross-org: Rhea (Alpha, role administrator at Plant 2 only) instantiating at a Bravo site gets the unknown-site 404 body (never the ceiling 403: visibility first); Bravo's administrator instantiating for Alpha's Luis gets the unknown-user 404 body; nothing written in either organization
    public async Task RC1_CrossOrg_GivenOtherOrganization_WhenInstantiated_ThenUnknownId404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf-rc1-b", Mar15);
        await R12Rec.ShippedOnAsync(fx, b);
        var p = await PlantAsync("rc1-iso");
        var (_, rhea) = await HolderAsync(p.E.X, "Rhea", [p.E.X.Main], [.. AdminVerbs, .. AuthorizedKeys]);

        var unknownSite = await R12Rec.NotFoundAsync(await R12Rec.InstantiateAsync(rhea, "authorized_employee", p.LuisId, Guid.CreateVersion7()), "a random site id");
        Assert.Equal(unknownSite, await R12Rec.NotFoundAsync(await R12Rec.InstantiateAsync(rhea, "authorized_employee", p.LuisId, b.South), "a Bravo site"));
        var unknownUser = await R12Rec.NotFoundAsync(await R12Rec.InstantiateAsync(b.AdminA, "authorized_employee", Guid.CreateVersion7(), b.South), "Bravo: a random user id");
        Assert.Equal(unknownUser, await R12Rec.NotFoundAsync(await R12Rec.InstantiateAsync(b.AdminA, "authorized_employee", p.LuisId, b.South), "Bravo: Alpha's Luis"));
        await NothingWrittenAsync(p.E.X.Org, p.LuisId, "Alpha");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL"));
    }

    // ================================================================================= RC2 (r1c item 2): the warning report drops bad rows before its cap

    private const int BadRows = 1001; // more than QualificationWarningReport ListMax (1000)

    /// <summary>
    /// Data setup (the R1ReviewFixTests RF4 pattern): <paramref name="n"/> identity.qualificationwarning.shown rows at <paramref name="site"/> at
    /// <paramref name="at"/> appended to the audit chain; <paramref name="newValue"/> is the SQL expression of new_value (fixed text from this file).
    /// </summary>
    private Task<int> ShownRowsAsync(Guid org, Guid site, Guid actor, Guid wo, DateTimeOffset at, int n, string newValue) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"""
            INSERT INTO audit.audit_event (org_id, id, seq, site_id, actor_id, actor_kind, actor_name, occurred_at, action, entity_type, entity_id, new_value, request_id, source,
                                           prev_hash, row_hash)
            SELECT h.org_id, uuidv7(), h.last_seq + g, @site, @actor, 'user', 'QA seeded warning', @at, @action, 'work_order', @wo,
                   {newValue},
                   uuidv7(), 'api',
                   CASE WHEN g = 1 THEN h.last_hash ELSE sha256(convert_to(@salt || (g - 1)::text, 'UTF8')) END,
                   sha256(convert_to(@salt || g::text, 'UTF8'))
            FROM audit.audit_chain_head h CROSS JOIN generate_series(1, @n) g
            WHERE h.org_id = @o
            ORDER BY g
            """, ("o", org), ("site", site), ("actor", actor), ("at", at.ToUniversalTime()), ("action", WarningShown), ("wo", wo), ("salt", Guid.NewGuid().ToString("N")),
            ("n", n)), commit: true);

    private const string ValidValue = """
        jsonb_build_object('work_order_id', @wo::text, 'user_id', @actor::text, 'document_id', NULL, 'document_ids', '[]'::jsonb,
                           'codes', jsonb_build_array('not_authorized'), 'check_at', 'assignment', 'acknowledged', false, 'override_reason', NULL)
        """;

    private static string ReportPath(Guid site) => $"{ApiV1}/qualifications/warnings?siteId={site}&from=2027-04-01&to=2027-04-30";

    [Fact] // r1c item 2 (red): at Plant 1 a valid shown row on 2027-04-10, then 1001 rows on 2027-04-20 whose new_value is null (500), a JSON array (250) or a JSON string (251): the April report answers the 2027-04-10 row (item 2: the cap took the 1000 newest bad rows and answered an empty list)
    public async Task RC2_GivenMoreBadRowsThanTheCapNewest_WhenReported_ThenOlderValidRowAnswered()
    {
        var x = await R12Pack.OrgAsync(fx, "rf-rc2", Feb13);
        var valid = Guid.CreateVersion7();
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, valid, R5.Chi(2027, 4, 10, 9), 1, ValidValue);
        var bad = Guid.CreateVersion7();
        Assert.Equal(500, await ShownRowsAsync(x.Org, x.South, x.AdminAId, bad, R5.Chi(2027, 4, 20, 9), 500, "NULL"));
        Assert.Equal(250, await ShownRowsAsync(x.Org, x.South, x.AdminAId, bad, R5.Chi(2027, 4, 20, 10), 250, "'[\"not\", \"an object\"]'::jsonb"));
        Assert.Equal(BadRows - 750, await ShownRowsAsync(x.Org, x.South, x.AdminAId, bad, R5.Chi(2027, 4, 20, 11), BadRows - 750, "'\"a json string\"'::jsonb"));

        var rows = await R9Calc.ListAsync(x.AdminA, ReportPath(x.South));
        Assert.True(rows.Any(r => R9Calc.G(r, "workOrderId") == valid),
            $"the valid 2027-04-10 row is answered although {BadRows} newer rows have no object new_value (item 2): {rows.Length} rows");
        Assert.DoesNotContain(rows, r => R9Calc.G(r, "workOrderId") == bad);
    }

    [Fact] // r1c item 2 sibling: valid rows only (2027-04-05 and 2027-04-12) are answered newest first, unchanged; a null new_value row in range is skipped
    public async Task RC2_Sibling_GivenValidRowsAndOneBad_WhenReported_ThenValidNewestFirst()
    {
        var x = await R12Pack.OrgAsync(fx, "rf-rc2s", Feb13);
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var bad = Guid.CreateVersion7();
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, a, R5.Chi(2027, 4, 5, 9), 1, ValidValue);
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, bad, R5.Chi(2027, 4, 8, 9), 1, "NULL");
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, b, R5.Chi(2027, 4, 12, 9), 1, ValidValue);
        var rows = await R9Calc.ListAsync(x.AdminA, ReportPath(x.South));
        Assert.Equal(new[] { b, a }, rows.Select(r => R9Calc.G(r, "workOrderId") ?? Guid.Empty).ToArray());
    }

    [Fact] // r1c item 2 cross-org: Bravo's administrator asking for Alpha's Plant 1 report gets the same 404 body as a random site id; no Alpha row is answered
    public async Task RC2_CrossOrg_GivenAlphaRows_WhenBravoReports_ThenUnknownSite404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf-rc2-b", Feb13);
        var x = await R12Pack.OrgAsync(fx, "rf-rc2-a", Feb13);
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, Guid.CreateVersion7(), R5.Chi(2027, 4, 10, 9), 1, ValidValue);
        var unknown = await R12Rec.NotFoundAsync(await b.AdminA.GetAsync(ReportPath(Guid.CreateVersion7())), "random site");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await b.AdminA.GetAsync(ReportPath(x.South)), "Bravo asks for Alpha's Plant 1"));
    }

    // ================================================================================= RC3 (r1c item 3): a headerless legacy revision names its own code

    private sealed record Library(Lib L, Guid Doc);

    private async Task<Library> ProcedureAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        Now = Feb16;
        return new Library(l, doc);
    }

    /// <summary>Data setup (as R1ReviewFixTests RF1): a headerless draft revision 2 (a copy of revision 1 as the unrefused generic route left it).</summary>
    private async Task HeaderlessDraftAsync(Guid org, Guid doc)
    {
        var json = await R9Calc.RowCopyAsync(fx, org, "document_revision", o =>
        {
            o["revision_no"] = 2;
            o["state"] = "draft";
            o["approved_by"] = null;
            o["approved_at"] = null;
            o["effective_date"] = null;
            o["superseded_at"] = null;
            o["retraining_waived_reason"] = null;
            o["retraining_waived_by"] = null;
            o["retraining_waived_at"] = null;
            o["minor_edit"] = false;
            o["revision_note"] = "Headerless legacy draft (QA seed)";
            o["row_version"] = 1;
        }, "document_id = @d AND revision_no = 1", ("d", doc));
        var sql = await R9Calc.InsertCopySqlAsync(fx, "document_revision");
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true);
    }

    [Fact] // r1c item 3 (red): Dana approves the headerless legacy draft revision 2 of LOTO-PRESS-3: 409 procedure_revision_no_header (item 3: procedure_use_procedure_routes) whose message says to reject the revision and create a new one through the procedure route; revision 2 stays draft, revision 1 current, no signature, no approved row
    public async Task RC3_GivenHeaderlessLegacyRevision_WhenApproved_Then409NoHeaderWithRejectAdvice()
    {
        var p = await ProcedureAsync("rf-rc3");
        var org = p.L.X.Org;
        await HeaderlessDraftAsync(org, p.Doc);
        var signatures = await SignaturesOfAsync(fx, org, p.Doc);
        var approved = await R9Calc.AuditAsync(fx, org, RevApproved);

        var body = await R9Calc.RefusedAsync(await ApproveAsync(fx, p.L.Dana.Client, p.Doc, 2), 409, NoHeader, null, "approval of a headerless legacy revision (item 3)");
        Assert.DoesNotContain(UseProcedureRoutes, body, StringComparison.Ordinal);
        var detail = ((string?)(JsonNode.Parse(body) as JsonObject)?["detail"] ?? body).ToLowerInvariant();
        Assert.True(detail.Contains("reject", StringComparison.Ordinal), $"the message says to reject the revision: {body}");
        Assert.True(detail.Contains("new revision", StringComparison.Ordinal) && detail.Contains("procedure", StringComparison.Ordinal),
            $"the message says to create a new revision through the procedure route: {body}");

        Assert.StartsWith("draft|", await RevRowAsync(fx, org, p.Doc, 2), StringComparison.Ordinal);
        Assert.StartsWith("approved|", await RevRowAsync(fx, org, p.Doc, 1), StringComparison.Ordinal);
        Assert.Equal(signatures, await SignaturesOfAsync(fx, org, p.Doc));
        Assert.Equal(approved, await R9Calc.AuditAsync(fx, org, RevApproved));
    }

    [Fact] // r1c item 3 sibling: the other generic routes on a procedure still answer procedure_use_procedure_routes (archive), and a revision WITH a header (POST /procedures/{id}/revisions) is approved through the same route (200)
    public async Task RC3_Sibling_GivenProcedurePaths_WhenUsed_ThenCodesUnchanged()
    {
        var p = await ProcedureAsync("rf-rc3s");
        var org = p.L.X.Org;
        await R9Calc.RefusedAsync(await p.L.X.AdminA.PostAsync($"{Documents}/{p.Doc}/archive", new { reason = "Archived through the generic route (QA)", rowVersion = await R5.DocRowVersionAsync(fx, org, p.Doc) }),
            409, UseProcedureRoutes, null, "generic archive on a procedure");
        var (no, _) = await DraftAsync(p.L, p.Doc, "Added IP-3 air drop (QA)");
        Now = Feb16.AddHours(2);
        await R9Calc.OkAsync(await ApproveAsync(fx, p.L.Dana.Client, p.Doc, no), "Dana approves the revision with its header");
    }

    [Fact] // r1c item 3 cross-org: Bravo's administrator approving Alpha's headerless revision gets the same 404 body as a random document id; Alpha's revision 2 stays draft
    public async Task RC3_CrossOrg_GivenAlphaHeaderlessRevision_WhenBravoApproves_ThenUnknownId404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf-rc3-b", Feb13);
        var p = await ProcedureAsync("rf-rc3-iso");
        await HeaderlessDraftAsync(p.L.X.Org, p.Doc);
        var unknown = await R12Rec.NotFoundAsync(await R9Calc.OpPostAsync(b.AdminA, $"{Documents}/{Guid.CreateVersion7()}/revisions/2/approve", ApproveBody(fx)), "random id");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await R9Calc.OpPostAsync(b.AdminA, $"{Documents}/{p.Doc}/revisions/2/approve", ApproveBody(fx)), "Bravo approves Alpha's revision 2"));
        Assert.StartsWith("draft|", await RevRowAsync(fx, p.L.X.Org, p.Doc, 2), StringComparison.Ordinal);
    }

    // ================================================================================= RB1 (r1b item (a)): entry fields masked by the PEN-32 hidden set

    private sealed record Readable(Lib L, Guid Doc, Guid Role, R2Pack.Person Theo);

    /// <summary>LOTO-PRESS-3 revision 1 approved (energy source hydraulic 2000 psi, IP-1, IP-2); Theo of "Procedure readers" (documents.view, pack_records.view) at Plant 1.</summary>
    private async Task<Readable> ReadableAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        var role = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(l.X.AdminA, "Procedure readers", "documents.view", "pack_records.view");
        var theo = await R2Pack.PersonAsync(fx, l.X, role, "Theo", l.X.South);
        return new Readable(l, doc, role, theo);
    }

    private static JsonObject[] EntryFieldsOf(JsonObject proc, string kind) =>
        [.. ((proc["entries"] as JsonArray) ?? []).OfType<JsonObject>().Where(e => (string?)e["entryKind"] == kind).Select(e => (e["fields"] as JsonObject) ?? [])];

    private static async Task<string> PdfTextAsync(HttpResponseMessage res, string what)
    {
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: 200 expected: {(int)res.StatusCode}");
        return System.Text.Encoding.ASCII.GetString(bytes);
    }

    [Fact] // r1b (a) (red): a field hide rule on the entry field magnitude (energy_source) for "Procedure readers" is accepted (today 422: not a field of the type); Theo's procedure read, print answer and PDF carry no magnitude while energy_type stays; the administrator sees "2000 psi" in all three
    public async Task RB1_GivenEntryFieldHiddenFromRole_WhenProcedureReadPrintedExported_ThenAbsentForThatRoleOnly()
    {
        var p = await ReadableAsync("rf-rb1");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", Kind, "magnitude", p.Role, "hide"); // r1b (a): entry fields are fields the hidden set names

        var theo = await ProcAsync(p.Theo.Client, p.Doc);
        var sources = EntryFieldsOf(theo, "energy_source");
        Assert.NotEmpty(sources);
        Assert.All(sources, f => Assert.False(f.ContainsKey("magnitude"), $"magnitude is masked in Theo's procedure entries (PEN-32-AC3): {theo.ToJsonString()}"));
        Assert.All(sources, f => Assert.Equal("hydraulic", (string?)f["energy_type"]));

        var print = await R9Calc.OkAsync(await PrintAsync(p.Theo.Client, p.Doc, 1), "Theo prints revision 1");
        var printed = ((print["energySources"] as JsonArray) ?? []).OfType<JsonObject>().ToArray();
        Assert.NotEmpty(printed);
        Assert.All(printed, f => Assert.False(f.ContainsKey("magnitude"), $"magnitude is masked in Theo's print: {print.ToJsonString()}"));
        Assert.DoesNotContain("2000 psi", print.ToJsonString(), StringComparison.Ordinal);

        var pdf = await PdfTextAsync(await ExportAsync(p.Theo.Client, p.Doc, 1), "Theo exports revision 1");
        Assert.DoesNotContain("magnitude 2000 psi", pdf, StringComparison.Ordinal);
        Assert.Contains("energy_type hydraulic", pdf, StringComparison.Ordinal);

        // NC: the administrator (role not named) sees the value in all three
        Assert.Contains(EntryFieldsOf(await ProcAsync(p.L.X.AdminA, p.Doc), "energy_source"), f => (string?)f["magnitude"] == "2000 psi");
        Assert.Contains("2000 psi", (await R9Calc.OkAsync(await PrintAsync(p.L.X.AdminA, p.Doc, 1), "the administrator prints")).ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("magnitude 2000 psi", await PdfTextAsync(await ExportAsync(p.L.X.AdminA, p.Doc, 1), "the administrator exports"), StringComparison.Ordinal);
    }

    [Fact] // r1b (a) sibling: a header field rule (equipment_covered) still masks the header only; Theo's entries (energy_type, magnitude, the isolation points) are answered in full
    public async Task RB1_Sibling_GivenHeaderFieldHidden_WhenRead_ThenEntriesUnchanged()
    {
        var p = await ReadableAsync("rf-rb1s");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", Kind, "equipment_covered", p.Role, "hide");
        var theo = await ProcAsync(p.Theo.Client, p.Doc);
        Assert.False((theo["header"] as JsonObject)?.ContainsKey("equipment_covered") ?? false, $"header masked: {theo.ToJsonString()}");
        Assert.Contains(EntryFieldsOf(theo, "energy_source"), f => (string?)f["magnitude"] == "2000 psi");
        Assert.Contains(EntryFieldsOf(theo, "isolation_point"), f => (string?)f["code"] == "IP-1" && (string?)f["location_text"] == "Press 3 disconnect, east wall");
    }

    [Fact] // r1b (a) cross-org: Bravo's administrator reading and printing Alpha's procedure gets the same 404 body as a random id (no entry field answered)
    public async Task RB1_CrossOrg_GivenAlphaProcedure_WhenBravoReads_ThenUnknownId404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf-rb1-b", Feb13);
        var p = await ReadableAsync("rf-rb1-iso");
        Assert.Equal(await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{Procedures}/{Guid.CreateVersion7()}"), "random procedure"),
            await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{Procedures}/{p.Doc}"), "Bravo reads Alpha's procedure"));
        Assert.Equal(await R12Rec.NotFoundAsync(await PrintAsync(b.AdminA, Guid.CreateVersion7(), 1), "random print"),
            await R12Rec.NotFoundAsync(await PrintAsync(b.AdminA, p.Doc, 1), "Bravo prints Alpha's procedure"));
    }
}
