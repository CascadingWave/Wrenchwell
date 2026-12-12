using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster J item 3 (QA29, red first; head 0f57d467): work\fixitems_r6a.txt item 3 (LOW Confirmed). SdsService.UpdateDetailsAsync
/// (SdsService.cs 58-80) clears received_on when the PATCH omits it and measures the revision label length BEFORE trimming. QA contract:
/// J3a. PATCH sds-details with only revisionLabel (no receivedOn key) keeps the stored received_on (2027-01-15) and changes the label.
/// J3b. A label of 40 characters with surrounding spaces is accepted (200) and stored trimmed (40 characters); 41 characters after trimming
///      (with surrounding spaces) stays 422 fields_invalid (sibling guard), whitespace-only stays 422 (existing K-SDS2 contract).
/// J3c. Cross-organization: Bravo's PATCH without receivedOn on Alpha's sheet is the unknown-id 404 body; Alpha's sheet unchanged.
/// All writes by administrator A (all sites), so ruling F1033 (OnAllSites) does not interfere. Synthetic data only.
/// </summary>
public sealed class RFJ3SdsDetailsTests(TestDatabase fx)
{
    private static async Task<HttpResponseMessage> LabelOnlyAsync(ApiClient c, Guid part, Guid att, string label)
    {
        using (ApiClient.FlowScope(ApiClient.Op(Guid.NewGuid().ToString(), Inv.OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Patch, R6Sds.Details(part, att), new Dictionary<string, object?> { ["revisionLabel"] = label });
        }
    }

    [Fact] // J3a (red): PATCH with revisionLabel 2026-D and no receivedOn -> 200; the stored date stays 2027-01-15 (today cleared to null)
    public async Task RFJ3_GivenReceivedOnOmitted_WhenLabelPatched_ThenDateKept()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj3a");
        var body = await R9Calc.OkAsync(await LabelOnlyAsync(s.X.AdminA, s.Part, s.Sheet, "2026-D"), "label only");
        Assert.Equal("2026-D|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));
        Assert.Equal("2027-01-15", (string?)body["receivedOn"]);
    }

    [Fact] // J3b (red): a 40-character label padded with two spaces each side -> 200 and stored as the 40 characters (today 422: length measured before the trim)
    public async Task RFJ3_GivenFortyCharsWithPadding_WhenPatched_ThenAcceptedTrimmed()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj3b");
        var label = new string('R', 40);
        await R9Calc.OkAsync(await R6Sds.DetailsAsync(s.X.AdminA, s.Part, s.Sheet, "  " + label + "  ", "2027-01-15"), "40 characters padded");
        Assert.Equal(label + "|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));
    }

    [Fact] // J3b sibling (guard): 41 characters after trimming (padded) -> 422 fields_invalid; whitespace-only -> 422; the sheet keeps 2026-C / 2027-01-15
    public async Task RFJ3_Sibling_GivenFortyOneTrimmedOrBlank_WhenPatched_Then422Unchanged()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj3s");
        await R9Calc.RefusedAsync(await R6Sds.DetailsAsync(s.X.AdminA, s.Part, s.Sheet, " " + new string('R', 41) + " ", "2027-01-15"), 422, R12R6.FieldsInvalid, null, "41 after trim");
        await R9Calc.RefusedAsync(await LabelOnlyAsync(s.X.AdminA, s.Part, s.Sheet, "    "), 422, R12R6.FieldsInvalid, null, "whitespace only, no date");
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));
    }

    [Fact] // J3c cross-org (guard): Bravo PATCH label only on Alpha's sheet -> the unknown-id 404 body; Alpha's sheet unchanged
    public async Task RFJ3_CrossOrg_GivenBravo_WhenLabelOnlyOnAlphaSheet_Then404Unchanged()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj3x");
        var bravo = await R12R6.BravoAsync(fx, "rfj3x");
        Assert.Equal(await Inv.NotFoundBodyAsync(await LabelOnlyAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7(), "X"), "unknown sheet"),
            await Inv.NotFoundBodyAsync(await LabelOnlyAsync(bravo.AdminA, s.Part, s.Sheet, "BRAVO"), "Bravo on Alpha's sheet"));
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));
    }
}
