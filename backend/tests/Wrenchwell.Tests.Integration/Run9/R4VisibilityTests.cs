using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-32 record and field visibility (AC1 to AC7), red first. D14: one IRecordVisibility seam driven by app.visibility_rule, used by
/// the pack record reads; oracle-free (a hidden record and its children answer the same 404 as an unknown id; lists, totals, filters, paging
/// and search never include it; a hidden field is absent and answers the same 422 unknown_field as an unknown field); existing hand-coded masks
/// are not rewritten. The fixture type is test_pack_safety_incident (R2Pack P7); "safety_incident" of the entries. Routes: R4P S4. The
/// entries' 2026-11-20 runs on 2027-01-20 (R4P S1). A record-list export of pack records does not exist (not tested; the organization tenant
/// export stays complete by design).
/// </summary>
public sealed class R4VisibilityTests(TestDatabase fx)
{
    private sealed record Setup(R9Calc.Ctx X, Guid LeadRole, R2Pack.Person Lead, R2Pack.Person Sup, Guid Rule, Guid Incident);

    private static async Task<Guid> NamedRoleAsync(R9Calc.Ctx x, string name, params string[] verbs) =>
        await CustodyQa.CustomRoleAsync(x.AdminA, name, [.. verbs.Select(v => v.Contains('.') ? v : "pack_records." + v)]);

    /// <summary>A visible_only rule naming "Safety Lead"; SI-0007 recorded by the Safety Lead; a Supervisor (pack_records.view) outside the rule.</summary>
    private async Task<Setup> SetupAsync(string key, string title = "SI-0007")
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        var leadRole = await NamedRoleAsync(x, "Safety Lead", "view", "create", "edit");
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var sup = await BaselineAsync(fx, x, BaselineRoles.Supervisor, "Sam", x.South);
        var rule = await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        var incident = await IncidentAsync(lead.Client, x, title);
        return new Setup(x, leadRole, lead, sup, rule, incident);
    }

    private static string Rec(Guid id) => $"{R2Pack.PackRecords}/{id}";

    // ============================================================================ AC1

    [Fact] // PEN-32-AC1: the Supervisor gets for SI-0007 the same 404 (status, problem code, body without trace id) as for a random id; the Safety Lead gets 200; the refused read writes exactly the audit rows of the random-id read (PLT-09 security.access_denied: same events, same shape, no record identity), so the audit viewer is no existence oracle
    public async Task PEN32_AC1_GivenVisibleOnlyRule_WhenOutsiderReads_Then404LikeRandom()
    {
        var s = await SetupAsync("p32-ac1");
        var randomId = Guid.CreateVersion7();
        var seq0 = await fx.CountAsync(s.X.Org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");
        var random = await Inv.NotFoundBodyAsync(await s.Sup.Client.GetAsync(Rec(randomId)), "random id");
        Assert.Contains(Problem404, random, StringComparison.Ordinal);
        var seq1 = await fx.CountAsync(s.X.Org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");
        Assert.Equal(random, await Inv.NotFoundBodyAsync(await s.Sup.Client.GetAsync(Rec(s.Incident)), "the Supervisor reads SI-0007"));
        var seq2 = await fx.CountAsync(s.X.Org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");
        // Run 9 R4 (QA amendment of the red test, coordinator ruling: PLT-09 governs): compare the rows, ids masked, instead of expecting none
        Task<List<string>> RowsAsync(long from, long to, Guid asked) => fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c, """
            SELECT action || '|' || coalesce(entity_type, '') || '|' || (CASE WHEN entity_id IS NULL THEN '' WHEN entity_id = @a THEN '{id}' ELSE 'other' END) || '|'
                || (CASE WHEN jsonb_typeof(new_value) = 'object' THEN (SELECT coalesce(string_agg(k, ',' ORDER BY k), '') FROM jsonb_object_keys(new_value) k) ELSE '' END)
                || '|' || (strpos(coalesce(new_value::text, ''), @t) > 0)::text FROM audit.audit_event WHERE seq > @f AND seq <= @to ORDER BY seq
            """, ("a", asked), ("t", asked.ToString()), ("f", from), ("to", to)));
        var randomRows = await RowsAsync(seq0, seq1, randomId);
        var hiddenRows = await RowsAsync(seq1, seq2, s.Incident);
        Assert.Equal(randomRows, hiddenRows);
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @f AND seq <= @to AND (entity_id = @i OR coalesce(new_value::text, '') LIKE '%SI-0007%')",
            ("f", seq1), ("to", seq2), ("i", s.Incident))); // the refused read names neither the record nor its title as an entity
        var seen = await R2Pack.GetAsync(s.Lead.Client, s.Incident);
        Assert.Equal("SI-0007", R9Calc.S(seen, "title"));
    }

    [Theory] // PEN-32 design (children): the effective view, the signatures, the slots and the pending list of a hidden record answer the same 404 as those of a random id
    [InlineData("effective")]
    [InlineData("signatures")]
    [InlineData("signature-slots")]
    [InlineData("signatures/pending")]
    public async Task PEN32_GivenHiddenRecord_WhenChildRead_Then404LikeRandom(string child)
    {
        var s = await SetupAsync("p32-child-" + child.Replace('/', '-'));
        var random = await Inv.NotFoundBodyAsync(await s.Sup.Client.GetAsync($"{Rec(Guid.CreateVersion7())}/{child}"), "random child");
        Assert.Equal(random, await Inv.NotFoundBodyAsync(await s.Sup.Client.GetAsync($"{Rec(s.Incident)}/{child}"), $"hidden {child}"));
        Assert.Equal(HttpStatusCode.OK, (await s.Lead.Client.GetAsync($"{Rec(s.Incident)}/{child}")).StatusCode); // NC
    }

    [Fact] // PEN-32 design: a hidden type code and an unknown type code answer alike on the list filter (same status, same body)
    public async Task PEN32_GivenHiddenType_WhenFilteredByType_ThenLikeUnknownType()
    {
        var s = await SetupAsync("p32-type");
        var unknown = await s.Sup.Client.GetAsync($"{R2Pack.PackRecords}?type=test_pack_no_such_type");
        var hidden = await s.Sup.Client.GetAsync($"{R2Pack.PackRecords}?type={SafetyIncident}");
        Assert.Equal(unknown.StatusCode, hidden.StatusCode);
        var u = JsonNode.Parse(await TextAsync(unknown)) as JsonObject ?? [];
        var h = JsonNode.Parse(await TextAsync(hidden)) as JsonObject ?? [];
        u.Remove("traceId");
        h.Remove("traceId");
        Assert.Equal(u.ToJsonString().Replace("test_pack_no_such_type", "{t}", StringComparison.Ordinal), h.ToJsonString().Replace(SafetyIncident, "{t}", StringComparison.Ordinal));
    }

    // ============================================================================ AC2

    [Fact] // PEN-32-AC2: three incidents and five corrective actions: the Supervisor's list, status filter, type filter, search for "SI-0007", totals and pages are computed as if the incidents did not exist; NC: the Safety Lead sees eight
    public async Task PEN32_AC2_GivenHiddenIncidents_WhenListedFilteredPaged_ThenNeverIncluded()
    {
        var s = await SetupAsync("p32-ac2");
        await IncidentAsync(s.Lead.Client, s.X, "SI-0008");
        await IncidentAsync(s.Lead.Client, s.X, "SI-0009");
        var others = new List<Guid>();
        for (var i = 1; i <= 5; i++) others.Add(R9Calc.Id(await R2Pack.CorrectiveActionAsync(s.X.AdminA, s.X, $"CA-000{i}")));

        var all = await R9Calc.ListAsync(s.Sup.Client, R2Pack.PackRecords);
        Assert.Equal(others.Order(), all.Select(R9Calc.Id).Order());
        var raw = JsonNode.Parse(await TextAsync(await s.Sup.Client.GetAsync(R2Pack.PackRecords))) as JsonObject;
        if (raw?["total"] is { } total) Assert.Equal("5", total.ToJsonString());
        Assert.Equal(5, (await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?status=open")).Length);
        Assert.Empty(await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?q=SI-0007"));
        Assert.DoesNotContain(await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?search=SI-0007"), r => R9Calc.S(r, "title") == "SI-0007");

        // pages are cut inside the query: 4 + 1 + 0, never a short first page
        Assert.Equal(4, (await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?page=1&pageSize=4")).Length);
        Assert.Single(await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?page=2&pageSize=4"));
        Assert.Empty(await R9Calc.ListAsync(s.Sup.Client, $"{R2Pack.PackRecords}?page=3&pageSize=4"));

        var lead = await R9Calc.ListAsync(s.Lead.Client, R2Pack.PackRecords);
        Assert.Equal(8, lead.Length); // NC
        Assert.Contains(lead, r => R9Calc.S(r, "title") == "SI-0007");
    }

    // ============================================================================ AC3

    [Fact] // PEN-32-AC3: field injured_party_name hidden from role Technician (a custom records role; the type is visible to it): the key is absent from the record and the list; filtering by it answers the same 422 unknown_field as a nonexistent field; writing it answers the same 422; NC: the administrator filters by it (200)
    public async Task PEN32_AC3_GivenHiddenField_WhenReadFilteredWritten_ThenAbsentAnd422LikeUnknown()
    {
        var x = await OrgAsync(fx, "p32-ac3");
        Now = Jan(20, 9);
        var techRole = await NamedRoleAsync(x, "Technician records", "view", "create", "edit");
        var tech = await R2Pack.PersonAsync(fx, x, techRole, "Theo", x.South);
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", techRole, "hide");
        var incident = await IncidentAsync(x.AdminA, x, "SI-0010");

        var view = await R2Pack.GetAsync(tech.Client, incident);
        Assert.Null(view["fields"]?["injured_party_name"]);
        Assert.Equal("minor", R2Pack.Field(view, "severity")); // the record itself is visible
        Assert.DoesNotContain("Pat Lemaire", (await TextAsync(await tech.Client.GetAsync(R2Pack.PackRecords))), StringComparison.Ordinal);
        Assert.DoesNotContain("Pat Lemaire", (await TextAsync(await tech.Client.GetAsync($"{Rec(incident)}/effective"))), StringComparison.Ordinal);

        var unknownFilter = await MaskedBodyAsync(await tech.Client.GetAsync($"{R2Pack.PackRecords}?type={SafetyIncident}&field=no_such_field&value=Pat"), 422, "no_such_field", "unknown field filter");
        Assert.Contains(UnknownField, unknownFilter, StringComparison.Ordinal);
        Assert.Equal(unknownFilter, await MaskedBodyAsync(await tech.Client.GetAsync($"{R2Pack.PackRecords}?type={SafetyIncident}&field=injured_party_name&value=Pat"), 422,
            "injured_party_name", "hidden field filter"));

        var rv = R2Pack.RowVersion(view);
        var unknownWrite = await MaskedBodyAsync(await R2Pack.PatchAsync(tech.Client, incident, new() { ["no_such_field"] = "Jo" }, rv), 422, "no_such_field", "unknown field write");
        Assert.Equal(unknownWrite, await MaskedBodyAsync(await R2Pack.PatchAsync(tech.Client, incident, new() { ["injured_party_name"] = "Jo" }, rv), 422, "injured_party_name", "hidden field write"));
        Assert.Equal("Pat Lemaire", R2Pack.Field(await R2Pack.GetAsync(x.AdminA, incident), "injured_party_name")); // unchanged

        var adminFilter = await R9Calc.ListAsync(x.AdminA, $"{R2Pack.PackRecords}?type={SafetyIncident}&field=injured_party_name&value=Pat%20Lemaire"); // NC
        Assert.Contains(adminFilter, r => R9Calc.Id(r) == incident);
    }

    [Fact] // PEN-32 design (several roles): a person holding the hiding role AND a role that does not hide the field sees it (a field is hidden only when every role of the viewer hides it)
    public async Task PEN32_GivenTwoRolesOneHiding_WhenRead_ThenFieldShown()
    {
        var x = await OrgAsync(fx, "p32-roles");
        Now = Jan(20, 9);
        var techRole = await NamedRoleAsync(x, "Technician records", "view");
        var clerkRole = await NamedRoleAsync(x, "Records clerk", "view");
        var both = await R2Pack.PersonAsync(fx, x, techRole, "Bo", x.South);
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{V1}/users/{both.Id}/role-assignments", new { roleId = clerkRole, allSites = false, siteIds = new[] { x.South }, reason = "Second role (QA)" }), "grant a second role");
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", techRole, "hide");
        var incident = await IncidentAsync(x.AdminA, x, "SI-0011");
        Assert.Equal("Pat Lemaire", R2Pack.Field(await R2Pack.GetAsync(both.Client, incident), "injured_party_name"));
    }

    // ============================================================================ AC4

    [Fact] // PEN-32-AC4: a user holding the Auditor role and an Administrator not named both get 404 for SI-0007 (and the Auditor's audit viewer lists no row of it); once a rule names the Auditor role the Auditor gets 200, the Administrator still 404 while still able to edit the rules
    public async Task PEN32_AC4_GivenAuditorAndAdministrator_WhenNotNamedThenAuditorNamed_ThenSubjectToRule()
    {
        var s = await SetupAsync("p32-ac4");
        var auditor = await BaselineAsync(fx, s.X, BaselineRoles.Auditor, "Avery");
        var random = await Inv.NotFoundBodyAsync(await auditor.Client.GetAsync(Rec(Guid.CreateVersion7())), "random");
        Assert.Equal(random, await Inv.NotFoundBodyAsync(await auditor.Client.GetAsync(Rec(s.Incident)), "Auditor, not named"));
        Assert.Equal(HttpStatusCode.NotFound, (await s.X.AdminA.GetAsync(Rec(s.Incident))).StatusCode);
        Assert.DoesNotContain(s.Incident.ToString(), await TextAsync(await auditor.Client.GetAsync($"{V1}/audit/events?entityId={s.Incident}")), StringComparison.OrdinalIgnoreCase);

        await RuleOkAsync(s.X.AdminA, "record_type", SafetyIncident, null, await fx.RoleIdAsync(s.X.Org, BaselineRoles.Auditor), "visible_only");
        Assert.Equal(HttpStatusCode.OK, (await auditor.Client.GetAsync(Rec(s.Incident))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.X.AdminA.GetAsync(Rec(s.Incident))).StatusCode);
        Assert.Contains(await R9Calc.ListAsync(s.X.AdminA, Visibility), r => R9Calc.Id(r) == s.Rule);
        Assert.True((await R9Calc.OpPostAsync(s.X.AdminA, $"{Visibility}/{s.Rule}/retire", new { reason = "Safety lead role renamed (QA)" })).IsSuccessStatusCode, "the administrator still edits the rule");
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, VisRetired, s.Rule));
    }

    // ============================================================================ AC5

    [Fact] // PEN-32-AC5: B's administrator reads, edits and retires A's rule and requests A's incident: the unknown-id 404 each time; A's rule hides nothing in B (the same type code is visible to B's Supervisor); NC: A's Safety Lead sees A's incident
    public async Task PEN32_AC5_GivenOtherOrganization_WhenUsingIds_Then404AndNoCrossEffect()
    {
        var a = await SetupAsync("p32-ac5a");
        var bx = await OrgAsync(fx, "p32-ac5b");
        Now = Jan(20, 9); // QA amendment: OrgAsync resets the clock to the switch-on date; A's roles were granted on 01-20
        var bSup = await BaselineAsync(fx, bx, BaselineRoles.Supervisor, "Sue", bx.South);
        var unknownId = Guid.CreateVersion7();
        var body = new { subjectKind = "record_type", subjectCode = SafetyIncident, fieldCode = (string?)null, roleId = a.LeadRole, effect = "visible_only", rowVersion = 1 };
        Assert.Equal(await Inv.NotFoundBodyAsync(await bx.AdminA.PutAsync($"{Visibility}/{unknownId}", body), "unknown"), await Inv.NotFoundBodyAsync(await bx.AdminA.PutAsync($"{Visibility}/{a.Rule}", body), "B edits A's rule"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(bx.AdminA, $"{Visibility}/{unknownId}/retire", new { }), "unknown retire"),
            await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(bx.AdminA, $"{Visibility}/{a.Rule}/retire", new { }), "B retires A's rule"));
        Assert.DoesNotContain(await R9Calc.ListAsync(bx.AdminA, Visibility), r => R9Calc.Id(r) == a.Rule);
        Assert.Equal(await R2Pack.UnknownRecordBodyAsync(bx.AdminA), await Inv.NotFoundBodyAsync(await bx.AdminA.GetAsync(Rec(a.Incident)), "B requests A's incident"));

        var bIncident = await IncidentAsync(bx.AdminA, bx, "SI-B-0001");
        Assert.Equal(HttpStatusCode.OK, (await bSup.Client.GetAsync(Rec(bIncident))).StatusCode); // A's rule hides nothing in B
        Assert.Equal(HttpStatusCode.OK, (await a.Lead.Client.GetAsync(Rec(a.Incident))).StatusCode); // NC
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.visibility_rule WHERE id = @r AND retired_at IS NULL", ("r", a.Rule)));
    }

    // ============================================================================ AC6

    [Fact] // PEN-32-AC6: a rule created on the entries' 2026-11-21 14:00 Chicago writes access.visibilityrule.created with the rule values; one second later the Supervisor is already refused (no cache); a second rule whose audit row is refused leaves no rule row
    public async Task PEN32_AC6_GivenRuleSaved_WhenReadOneSecondLaterAndAuditFails_ThenRefusedAndRolledBack()
    {
        var x = await OrgAsync(fx, "p32-ac6");
        Now = Jan(21, 13);
        var leadRole = await NamedRoleAsync(x, "Safety Lead", "view", "create");
        var sup = await BaselineAsync(fx, x, BaselineRoles.Supervisor, "Sam", x.South);
        var incident = await IncidentAsync(x.AdminA, x, "SI-0012");
        Assert.Equal(HttpStatusCode.OK, (await sup.Client.GetAsync(Rec(incident))).StatusCode); // visible before any rule

        Now = Jan(21, 14);
        var rule = await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        var text = await AuditTextAsync(fx, x.Org, VisCreated, rule);
        Assert.Contains(SafetyIncident, text, StringComparison.Ordinal);
        Assert.Contains(leadRole.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("visible_only", text, StringComparison.Ordinal);
        Now = Jan(21, 14, 0, 1);
        Assert.Equal(HttpStatusCode.NotFound, (await sup.Client.GetAsync(Rec(incident))).StatusCode);

        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, VisCreated, () => RuleAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", leadRole, "hide"));
        Assert.False(res.IsSuccessStatusCode, $"the second rule fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.visibility_rule"));
    }

    [Fact] // PEN-32 spec 3.4: a rule edit (PUT with the row version) writes access.visibilityrule.updated; a stale row version answers 409; a retired rule stops hiding (never deleted)
    public async Task PEN32_GivenRuleEditedAndRetired_WhenRead_ThenAuditedAndNoLongerHides()
    {
        var s = await SetupAsync("p32-edit");
        var row = (await R9Calc.ListAsync(s.X.AdminA, Visibility)).Single(r => R9Calc.Id(r) == s.Rule);
        var rv = (int)row["rowVersion"]!;
        object Body(int v) => new { subjectKind = "record_type", subjectCode = SafetyIncident, fieldCode = (string?)null, roleId = s.LeadRole, effect = "visible_only", note = "Reviewed (QA)", rowVersion = v };
        await R9Calc.OkAsync(await s.X.AdminA.PutAsync($"{Visibility}/{s.Rule}", Body(rv)), "edit the rule");
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, VisUpdated, s.Rule));
        Assert.Equal(409, (int)(await s.X.AdminA.PutAsync($"{Visibility}/{s.Rule}", Body(rv))).StatusCode);
        Assert.True((await R9Calc.OpPostAsync(s.X.AdminA, $"{Visibility}/{s.Rule}/retire", new { reason = "Programme ended (QA)" })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Sup.Client.GetAsync(Rec(s.Incident))).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.visibility_rule WHERE id = @r AND retired_at IS NOT NULL", ("r", s.Rule)));
    }

    // ============================================================================ AC7

    [Theory] // PEN-32-AC7 / spec 2.1 combos (negative): a visible_only rule naming no role answers 422 visibility_rule_needs_role; a field rule with visible_only, a record_type rule with hide and an unknown effect answer 422; nothing stored; a person without roles.administer gets 403
    [InlineData("record_type", null, false, "visible_only", NeedsRole)]
    [InlineData("field", "injured_party_name", true, "visible_only", null)]
    [InlineData("record_type", null, true, "hide", null)]
    [InlineData("record_type", null, true, "invisible", null)]
    public async Task PEN32_AC7_GivenInvalidRule_WhenSaved_Then422NothingStored(string kind, string? field, bool withRole, string effect, string? code)
    {
        var x = await OrgAsync(fx, "p32-ac7-" + kind[..3] + effect[..3] + withRole);
        var role = await NamedRoleAsync(x, "Safety Lead", "view");
        await R9Calc.RefusedAsync(await RuleAsync(x.AdminA, kind, SafetyIncident, field, withRole ? role : null, effect), 422, code, null, $"{kind}/{effect}/{withRole}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.visibility_rule"));
        var viewer = await PersonAsync(fx, x, "Rhea", [], "roles.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await RuleAsync(viewer.Client, "record_type", SafetyIncident, null, role, "visible_only")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync(Visibility)).StatusCode);
    }

    [Fact] // PEN-32-AC7 (existing masks unchanged, RS): a technician without work_orders.view_costs reads a work order: the cost field is omitted exactly as before
    public async Task PEN32_AC7_GivenNoViewCosts_WhenReadingWorkOrder_ThenCostOmittedAsBefore()
    {
        var x = await WoQa.SetupAsync(fx, "r4-p32-ac7-costs");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, estimatedCost: 4321.75m));
        var tech = await R3bQa.UserAsync(fx, x, "TEC", "tec", x.O.Org.SiteId);
        var text = await TextAsync(await WoQa.GetAsync(tech.Client, wo));
        Assert.DoesNotContain("estimatedCost", text, StringComparison.Ordinal);
        Assert.DoesNotContain("4321.75", text, StringComparison.Ordinal);
        Assert.Contains("4321.75", await TextAsync(await WoQa.GetAsync(x.Admin, wo)), StringComparison.Ordinal); // NC
    }
}
