using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 screens (B30, Developer fork F1006): three additive reads the R6 screens need and the R6 backend did not answer.
/// (a) A layout field of kind list carries <c>values</c> ({code, label, active}) on GET /pack-records/types and GET /pack-records/{id}, so a
///     person who writes an incident (no configuration.view) can choose the type and severity; a deactivated value stays named (active false).
/// (b) GET /parts/{id}/context carries <c>sdsUseAreas</c> ({id, name}) so the use-area editor starts from the recorded set (PUT replaces it).
/// (c) GET /requests/{id} carries <c>convertedIncidentId</c> only for a staff reader who sees the incident by its detail rule; a reviewer
///     without the incident view and the requester read no such field (no existence oracle: the field is absent, not null).
/// Each with a cross-organization or negative control.
/// </summary>
public sealed class R6ScreenReadsTests(TestDatabase fx)
{
    private static IEnumerable<JsonObject> Fields(JsonObject layout) => layout["fields"] is JsonArray a ? a.OfType<JsonObject>() : [];

    private static JsonObject Field(JsonObject layout, string code) =>
        Fields(layout).FirstOrDefault(f => (string?)f["code"] == code) ?? throw new Xunit.Sdk.XunitException($"layout field {code}: {layout.ToJsonString()}");

    private static Dictionary<string, (string Label, bool Active)> Values(JsonObject field) =>
        field["values"] is JsonArray a
            ? a.OfType<JsonObject>().ToDictionary(v => (string)v["code"]!, v => ((string)v["label"]!, (bool)v["active"]!))
            : throw new Xunit.Sdk.XunitException("the list field carries values (F1006): " + field.ToJsonString());

    private static async Task<JsonObject> IncidentTypeLayoutAsync(ApiClient c)
    {
        var t = (await R9Calc.ListAsync(c, R2Pack.PackTypes)).FirstOrDefault(x => R9Calc.S(x, "code") == R12R6.Incident)
            ?? throw new Xunit.Sdk.XunitException("the incident type is listed for the coordinator");
        return t["layout"] as JsonObject ?? throw new Xunit.Sdk.XunitException("the incident type answers its layout: " + t.ToJsonString());
    }

    [Fact] // F1006 (a): Dana (Safety Coordinator, no configuration.view) reads the incident type's list values on the types answer and on the record; a value Alex deactivates reads active false and keeps its label; the other fields carry no values
    public async Task F1006a_GivenIncidentLayout_WhenRead_ThenListFieldsCarryOrganizationValues()
    {
        var w = await R12R6.WorldAsync(fx, "f1006a");
        var layout = await IncidentTypeLayoutAsync(w.Dana.Client);
        var types = Values(Field(layout, "incident_type"));
        Assert.Equal(("Unexpected energization", true), types[R6Inc.UnexpectedEnergization]);
        Assert.Equal(("Near miss", true), types["near_miss"]);
        Assert.Equal(7, types.Count);
        Assert.Equal(("Serious", true), Values(Field(layout, "severity"))[R6Inc.Serious]);
        Assert.Null(Field(layout, "what_happened")["values"]);

        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        var list = await R6Inc.TypeListAsync(w.Alex);
        await R9Calc.OkAsync(await R6Inc.DeactivateAsync(w.Alex, list.Values["other"].Id), "Alex deactivates Other");
        var view = await R6Inc.ReadAsync(w.Dana.Client, inc, "Dana reads the incident");
        var held = Values(Field((JsonObject)view["layout"]!, "incident_type"));
        Assert.Equal(("Other", false), held["other"]);
        Assert.True(held[R6Inc.UnexpectedEnergization].Active);
    }

    [Fact] // F1006 (a) isolation: a value Alpha adds to its incident type list is never in another organization's answer (Charlie, the same packs on); NC: Alpha's coordinator reads it
    public async Task F1006a_GivenAlphaAddsValue_WhenOtherOrgReads_ThenAbsent_Nc()
    {
        var alpha = await R12R6.WorldAsync(fx, "f1006a-i");
        var list = await R6Inc.TypeListAsync(alpha.Alex);
        await R9Calc.OkAsync(await R6Inc.AddValueAsync(alpha.Alex, list.Id, "qa_forklift_tipover", "Forklift tip-over (QA B30)"), "Alex adds a value");
        var charlie = await R12R6.WorldAsync(fx, "f1006a-c");

        Assert.DoesNotContain("qa_forklift_tipover", Values(Field(await IncidentTypeLayoutAsync(charlie.Dana.Client), "incident_type")).Keys);
        Assert.Equal(("Forklift tip-over (QA B30)", true), Values(Field(await IncidentTypeLayoutAsync(alpha.Dana.Client), "incident_type"))["qa_forklift_tipover"]); // NC
    }

    [Fact] // F1006 (b): Gwen sets Paint Booth and Mixing Room as the chemical's use areas: the part context answers both (id and name, by name); a part without areas answers an empty list; Bruno's context read of Alpha's part is the unknown-id 404
    public async Task F1006b_GivenUseAreas_WhenContextRead_ThenAreasNamed_CrossOrg404()
    {
        var s = await R6Sds.WorldAsync(fx, "f1006b");
        var booth = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        var mixing = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Mixing Room");
        var context = $"{Inv.Parts}/{s.Part}/context";
        Assert.Empty(R9Calc.Items((await R9Calc.OkAsync(await s.Gwen.Client.GetAsync(context), "context before"))["sdsUseAreas"]));

        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, booth, mixing), "the all-sites editor sets two use areas");
        var areas = R9Calc.Items((await R9Calc.OkAsync(await s.Gwen.Client.GetAsync(context), "context after"))["sdsUseAreas"]);
        Assert.Equal(["Mixing Room", "Paint Booth"], areas.Select(a => (string)a["name"]!).ToArray());
        Assert.Equal([mixing, booth], areas.Select(a => R9Calc.Id(a)).ToArray());

        var bravo = await R12R6.BravoAsync(fx, "f1006b");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.AdminA.GetAsync(context)).StatusCode);
    }

    [Fact] // F1006 (c): after Dana converts REQ-0412, her read of the request names the incident; Rex (a reviewer with pack_records.view but no incident view) and Tom (the requester) read no convertedIncidentId; NC: before the conversion Dana's read has none
    public async Task F1006c_GivenConvertedRequest_WhenRead_ThenIncidentOnlyForIncidentViewers()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "f1006c");
        Now = R12R6.Chi(2027, 6, 2, 8, 30);
        var req = await R6Inv.RequestAsync(r);
        var rex = await R4P.PersonAsync(fx, r.I.X, "Rex", [r.Plant1], "requests.view", "requests.triage", "pack_records.view");
        var path = $"{R12R6.V1}/requests/{req}";
        Assert.Null((await R9Calc.OkAsync(await r.Dana.Client.GetAsync(path), "Dana before"))["convertedIncidentId"]); // NC

        Now = R12R6.Chi(2027, 6, 2, 14, 10);
        var inc = R6Inv.IncidentIdOf(await R9Calc.OkAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "Dana converts REQ-0412"));

        Assert.Equal(inc, R9Calc.G(await R9Calc.OkAsync(await r.Dana.Client.GetAsync(path), "Dana after"), "convertedIncidentId"));
        var rexView = await R9Calc.OkAsync(await rex.Client.GetAsync(path), "Rex reads the request");
        Assert.False(rexView.ContainsKey("convertedIncidentId"), "Rex sees no incident id: " + rexView.ToJsonString());
        Assert.DoesNotContain(inc.ToString(), rexView.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var tomView = await R9Calc.OkAsync(await r.Tom.Client.GetAsync(path), "Tom reads his request");
        Assert.DoesNotContain(inc.ToString(), tomView.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }
}
