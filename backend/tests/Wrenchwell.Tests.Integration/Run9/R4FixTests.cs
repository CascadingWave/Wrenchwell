using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4-FIX (QA, red first): the security review items of r3fix2_r4fix_items.md, on the mutable-clock host with the R4P and R2Pack fixtures
/// (test_pack_safety_incident, January 2027). Synthetic data only. QA readings (stated; the Developer honours them or raises them at Gate 4):
/// R4F-1. Field injured_party_name is hidden from the custom role "Technician records" (pack_records view, create, edit, administer; the type is
///        visible to it). The administrator records a field-change addendum on it (new value "Pat Lemaire-Hart", a reason carrying a marker). The
///        technician's own POST /pack-records/{id}/status and POST /pack-records/{id}/reopen answers carry neither the hidden field (the key in fields or the
///        values "Pat Lemaire...") nor the field-change addendum (its reason marker), exactly as the masked GET does (PEN-32-AC3); the visible
///        field severity is still answered. Control: the administrator's GET shows the addendum marker.
/// R4F-VR (coordinator addition): GET /api/v1/visibility-rules/{id} (roles.view) answers the VisibilityRuleView: every property of the list row
///        of the same rule is equal; a person without roles.view gets 403; another organization's rule id answers the same 404 body (trace id
///        removed) as a random id.
/// </summary>
public sealed class R4FixTests(TestDatabase fx)
{
    private sealed record Hidden(R9Calc.Ctx X, R2Pack.Person Tech, Guid Incident, string Marker);

    /// <summary>The R4F-1 set-up: the technician role hides injured_party_name; SI-0101 with a field-change addendum on the hidden field.</summary>
    private async Task<Hidden> HiddenFieldAsync(string key, bool closeFirst)
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        var techRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Technician records",
            ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.administer"]);
        var tech = await R2Pack.PersonAsync(fx, x, techRole, "Theo", x.South);
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", techRole, "hide");
        var incident = await IncidentAsync(x.AdminA, x, "SI-0101");
        if (closeFirst) await R2Pack.StatusOkAsync(x.AdminA, incident, "closed");
        var marker = "QA-ADD-" + Hex(6).ToUpperInvariant();
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, incident, "injured_party_name", "Pat Lemaire-Hart", "Spelling of the name corrected " + marker),
            "the administrator's field-change addendum on the hidden field");
        Assert.Contains(marker, await TextAsync(await x.AdminA.GetAsync($"{R2Pack.PackRecords}/{incident}")), StringComparison.Ordinal); // control
        return new Hidden(x, tech, incident, marker);
    }

    private static void AssertMasked(JsonObject view, string marker, string what)
    {
        var text = view.ToJsonString();
        Assert.True(view["fields"]?["injured_party_name"] is null, $"{what}: the hidden field is answered: {text}");
        Assert.DoesNotContain("Pat Lemaire", text, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
        Assert.Equal("minor", R2Pack.Field(view, "severity")); // the visible field is still answered
    }

    // ============================================================================ R4F-1 (Medium): status change and reopen answers are masked

    [Fact] // R4F-1: the technician (the rule hides injured_party_name from its role) changes the status open -> investigating: the answer carries neither the hidden field nor its field-change addendum
    public async Task R4F1_GivenHiddenField_WhenStatusChangedByHiddenRole_ThenAnswerMasked()
    {
        var s = await HiddenFieldAsync("r4f1-status", closeFirst: false);
        var view = await R9Calc.OkAsync(await R2Pack.StatusAsync(s.Tech.Client, s.Incident, "investigating", "Investigation starts (QA)"), "the technician changes the status");
        Assert.Equal("investigating", R9Calc.S(view, "status"));
        AssertMasked(view, s.Marker, "status change answer");
    }

    [Fact] // R4F-1: the record is closed; the technician (pack_records.administer) reopens it: the answer carries neither the hidden field nor its field-change addendum
    public async Task R4F1_GivenHiddenField_WhenReopenedByHiddenRole_ThenAnswerMasked()
    {
        var s = await HiddenFieldAsync("r4f1-reopen", closeFirst: true);
        var view = await R9Calc.OkAsync(await R2Pack.ReopenAsync(s.Tech.Client, s.Incident, "Reopened to add the witness statement (QA)"), "the technician reopens");
        Assert.True(R9Calc.S(view, "closedAt") is null or "null", "the record is open again");
        AssertMasked(view, s.Marker, "reopen answer");
    }

    // ============================================================================ R4F-VR: GET /visibility-rules/{id}

    [Fact] // R4F-VR: a roles.view holder reads a rule by id (200): every property of the rule's list row is equal in the answer
    public async Task R4FVR_GivenRolesView_WhenRuleReadById_ThenFieldsEqualTheListRow()
    {
        var x = await OrgAsync(fx, "r4f-vr-read");
        Now = Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view"]);
        var rule = await RuleOkAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", role, "hide");
        var viewer = await PersonAsync(fx, x, "Rhea", [], "roles.view");
        var row = (await R9Calc.ListAsync(viewer.Client, Visibility)).Single(r => R9Calc.Id(r) == rule);
        var one = await R9Calc.OkAsync(await viewer.Client.GetAsync($"{Visibility}/{rule}"), "GET the rule by id");
        foreach (var (k, v) in row)
            Assert.True(JsonNode.DeepEquals(v, one[k]), $"property {k}: list {v?.ToJsonString() ?? "null"}, by id {one[k]?.ToJsonString() ?? "null"}");
        Assert.Equal("injured_party_name", R9Calc.S(one, "fieldCode"));
        Assert.Equal("hide", R9Calc.S(one, "effect"));
    }

    [Fact] // R4F-VR: a person without roles.view reads a rule by id: 403, nothing of the rule answered
    public async Task R4FVR_GivenNoRolesView_WhenRuleReadById_Then403()
    {
        var x = await OrgAsync(fx, "r4f-vr-403");
        Now = Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view"]);
        var rule = await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, role, "visible_only");
        var noel = await PersonAsync(fx, x, "Noel", [], "pack_records.view");
        var res = await noel.Client.GetAsync($"{Visibility}/{rule}");
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"without roles.view: expected 403, got {(int)res.StatusCode}: {body}");
        Assert.DoesNotContain(role.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // R4F-VR: B's roles.view holder reads A's rule id: the same 404 body (trace id removed) as for a random id
    public async Task R4FVR_GivenOtherOrganizationRule_WhenReadById_ThenSame404AsRandom()
    {
        var a = await OrgAsync(fx, "r4f-vr-a");
        Now = Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(a.AdminA, "Safety Lead", ["pack_records.view"]);
        var rule = await RuleOkAsync(a.AdminA, "record_type", SafetyIncident, null, role, "visible_only");
        var b = await OrgAsync(fx, "r4f-vr-b");
        Now = Jan(20, 9);
        var random = await Inv.NotFoundBodyAsync(await b.AdminA.GetAsync($"{Visibility}/{Guid.CreateVersion7()}"), "random id");
        Assert.Equal(random, await Inv.NotFoundBodyAsync(await b.AdminA.GetAsync($"{Visibility}/{rule}"), "B reads A's rule"));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{Visibility}/{rule}")).StatusCode); // control: A's administrator reads it
    }
}
