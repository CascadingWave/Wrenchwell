using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster H, cluster-F delta item 2 (QA25, red first; head 9ffcec86): work\fixitems_r4b.txt "R4 cluster F delta review" item 2
/// (LOW narrow). PackReviewTemplateRules.CompletedAsync runs the training_scope_missing check (cluster E, RE3) BEFORE it resolves the
/// qualification type, so a review whose type cannot be resolved (no training record would be written at all) is still refused 422. QA
/// contract (each lives here once; the Developer honours it or raises it):
/// F2a. training_scope_missing only when a qualification WOULD be written: the truck operator refresher task whose record names no truck,
///      with the organization's truck operator qualification type renamed (set-up SQL, disclosed: the pack's type name no longer resolves), is
///      completed (200, state done) and no qualification is written.
/// F2b. Siblings: the type resolvable and no truck -> 422 training_scope_missing, nothing written, task open (RF_ETests RE3_GivenNoTruck*,
///      guard, re-run with this cluster); the type renamed WITH the truck -> 200, no qualification (guard here).
/// F2c. Cross-organization: Bravo's administrator completing Alpha's task -> 404, nothing written, the task open.
/// The set-up mirrors RF_ETests.RefresherAsync (Luc the operator, Nadia the evaluator with the Truck Operator evaluator template, the
/// trigger record of truck_operator_refresher_trigger, the PEN-10 event starter). Synthetic data only; fixed dates (2027-04 Chicago).
/// </summary>
public sealed class RFHF2TrainingScopeTests(TestDatabase fx)
{
    private const string TrainingScopeMissing = "training_scope_missing";
    private static readonly string[] HolderVerbs = ["assets.view", "custody.view", "custody.create", "checklists.execute"];
    private static readonly string[] EvaluatorVerbs = ["reviews.view", "reviews.approve", "qualifications.view", "qualifications.create", "pack_records.view"];

    private sealed record Refresh(Eq E, R2Pack.Person Luc, R2Pack.Person Nadia, Guid Record, Guid Task);

    private async Task<Refresh> RefresherAsync(string key, bool withTruck, bool renameType)
    {
        var e = await WorldAsync(fx, "rfhf2" + key, Chi(2027, 4, 5, 9));
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        var nadia = await R4P.PersonAsync(fx, e.X, "Nadia", [e.Site], EvaluatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(e.X.AdminA, Evaluator, nadia.Id, e.Site, "Nadia evaluates truck operators at Plant 1"), "set-up: evaluator template");
        var narrow = await fx.ClassAsync(e.Org, "Narrow-aisle truck " + Hex(4));
        var n002 = await AssetAsync(fx, e, narrow, "Narrow-aisle truck N-002", "N002");
        var fields = new Dictionary<string, object?>
        {
            ["operator"] = luc.Id.ToString(), ["trigger"] = "different_truck_type", ["occurred_on"] = "2027-04-05", ["note"] = "Moved to the narrow-aisle fleet",
        };
        if (withTruck) fields["truck"] = n002.ToString();
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(e.X.AdminA, R2Pack.RecordBody(Refresher, e.Site, "Refresher LUC-02", fields, withTruck ? n002 : null)),
            "set-up: record the trigger"));
        await StarterAsync(e.Org, Now);
        var tasks = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.review_task WHERE subject_id = @r", ("r", rec)));
        Assert.True(tasks.Count == 1, $"set-up: one retraining task for the trigger record, found {tasks.Count}");
        if (renameType)
        {
            var type = await QualTypeAsync(fx, e.Org, TruckOperator);
            Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification_type SET name = name || ' (renamed QA)' WHERE id = @t", ("t", type)));
        }

        Now = Chi(2027, 4, 12, 10);
        return new Refresh(e, luc, nadia, rec, Guid.Parse(tasks[0]));
    }

    private static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid task) =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/complete", new { outcome = "Retrained and evaluated on the narrow-aisle truck" });

    private Task<long> QualificationsOfAsync(Guid org, Guid user) => fx.CountAsync(org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", user));

    private Task<string> TaskStateAsync(Guid org, Guid task) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", task)));

    [Fact] // F2a (red): no truck on the record and the qualification type unresolvable (renamed) -> the completion succeeds (200, done), no qualification (today 422 training_scope_missing)
    public async Task F2_GivenNoTruckAndUnresolvedType_WhenTaskCompleted_ThenCompletedNothingWritten()
    {
        var r = await RefresherAsync("a", withTruck: false, renameType: true);
        await R9Calc.OkAsync(await CompleteAsync(r.Nadia.Client, r.Task), "complete with no truck and no resolvable type");
        Assert.Equal("done", await TaskStateAsync(r.E.Org, r.Task));
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
    }

    [Fact] // F2b sibling (guard): the type renamed but the truck on the record -> 200 done, no qualification (no type: nothing to write)
    public async Task F2_Sibling_GivenTruckAndUnresolvedType_WhenTaskCompleted_ThenCompletedNothingWritten()
    {
        var r = await RefresherAsync("s", withTruck: true, renameType: true);
        await R9Calc.OkAsync(await CompleteAsync(r.Nadia.Client, r.Task), "complete with the truck and no resolvable type");
        Assert.Equal("done", await TaskStateAsync(r.E.Org, r.Task));
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
    }

    [Fact] // F2b sibling (guard): the type resolvable and no truck -> 422 training_scope_missing, no qualification, the task open (as RF_ETests RE3)
    public async Task F2_Sibling_GivenNoTruckAndResolvedType_WhenTaskCompleted_Then422()
    {
        var r = await RefresherAsync("t", withTruck: false, renameType: false);
        await R9Calc.RefusedAsync(await CompleteAsync(r.Nadia.Client, r.Task), 422, TrainingScopeMissing, null, "complete with no truck");
        Assert.Equal("open", await TaskStateAsync(r.E.Org, r.Task));
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
    }

    [Fact] // F2c cross-org: Bravo's administrator completing Alpha's task (no truck, type renamed) -> 404, nothing written, the task open
    public async Task F2_CrossOrg_GivenOtherOrganization_WhenCompletes_ThenNotFound()
    {
        var r = await RefresherAsync("x", withTruck: false, renameType: true);
        var bravo = await BravoAsync(fx, "rfhf2x");
        Assert.Equal(HttpStatusCode.NotFound, (await CompleteAsync(bravo, r.Task)).StatusCode);
        Assert.Equal("open", await TaskStateAsync(r.E.Org, r.Task));
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
    }
}
