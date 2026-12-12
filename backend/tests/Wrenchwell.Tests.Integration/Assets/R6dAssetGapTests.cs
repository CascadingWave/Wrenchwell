using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Round R6d (QA): AST-09 Scenario 3 (an asset must have a class), which had no named test.</summary>
public sealed class R6dAssetGapTests(TestDatabase fx)
{
    [Fact] // AST-09 S3: Add asset in full mode without a class is refused with a field error on class and nothing is saved; an edit cannot remove the class either
    public async Task AST09_S3_GivenFullAddAsset_WhenSavedWithoutClass_ThenRefusedAtClassField()
    {
        var o = await R2.OrgAsync(fx, "r6d-ast-class");
        var s = await fx.StructureAsync(o, " cls");
        var admin = await fx.AdminAsync(o);
        var tag = "CL-" + Guid.NewGuid().ToString("N")[..6];
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset");

        var res = await admin.PostAsync("/api/v1/assets", new
        {
            name = "Classless pump", classId = (Guid?)null, locationId = s.Room1, tag, safetyCritical = false, catchAll = false, quickCreate = false,
        });
        var p = await R4Assets.ProblemAsync(res, (HttpStatusCode)422);
        Assert.Equal("Class is required.", (string)p["errors"]!["classId"]![0]!);
        Assert.Equal(["classId"], p["errors"]!.AsObject().Select(kv => kv.Key).ToArray()); // the class is the only field at fault
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset WHERE tag = @t", ("t", tag)));

        // control: the same asset with a class saves
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Classed pump", tag));

        // an edit that clears the class is refused at the field and the class is kept
        var d = await R4Assets.DetailAsync(admin, id);
        var edit = await admin.PutAsync($"/api/v1/assets/{id}", new
        {
            name = "Classed pump", classId = (Guid?)null, safetyCritical = false, markComplete = false, rowVersion = (int)d["rowVersion"]!,
        });
        await R4.AssertProblemFieldAsync(edit, "classId");
        Assert.Equal(s.PumpClass.ToString(), (string)(await R4Assets.DetailAsync(admin, id))["classId"]!);
    }
}
