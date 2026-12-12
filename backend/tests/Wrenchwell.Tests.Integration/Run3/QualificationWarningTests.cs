using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3b, WOM-11 qualification warning at assignment (D6: warns, never blocks; spec 6.2 AS1/AS2, 7.3; contract F48).
/// Required qualification types come from the work order type setting (B7, requiredQualificationTypeIds). The assign and pick
/// answers list warnings in the existing QualificationWarning shape; proceeding needs acknowledgeWarnings true and a reason, which
/// records qualification.warning_overridden (two segments, kept as built, SF note) once per order and assignee; the
/// workorders.assignment.assigned event carries the warning codes (<see cref="R3bQa"/> B1, B2, B4).
/// "Current" is judged by the date (the organization's business date is the test's "today"; the site of these tests uses the
/// organization's zone).
/// </summary>
public sealed class QualificationWarningTests(TestDatabase fx)
{
    private sealed record Q(WoQa.Ctx X, Guid Type, string TypeName, R3bQa.U Pln, DateOnly Today);

    /// <summary>A fresh organization whose Corrective type requires a new qualification type; a planner; the organization's date.</summary>
    private async Task<Q> SetupAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var name = "Pressure equipment " + Guid.NewGuid().ToString("N")[..4];
        var type = await R3bQa.QualTypeAsync(x.Admin, name);
        await R3bQa.SetTypeAsync(x.Admin, x.TypeCorrective, requiredQualifications: [type]);
        return new Q(x, type, name, await R3bQa.UserAsync(fx, x, "PLN", "pla"), await fx.TodayAsync(x.Org));
    }

    private async Task<Guid> OrderAsync(Q q) =>
        (await WoQa.OrderInAsync(fx, q.X, "approved", WoQa.NewWo(q.X, type: q.X.TypeCorrective))).Id;

    [Fact] // B7: the type setting stores and returns the required qualification types
    public async Task WOM11_GivenTypeSetting_WhenRequiredQualificationsSaved_ThenReturned()
    {
        var q = await SetupAsync("r3b-qual-type");
        var t = (await WoQa.TypesAsync(q.X.Admin)).Single(v => Guid.Parse((string)v["valueId"]!) == q.X.TypeCorrective);
        Assert.Contains(q.Type.ToString(), t["requiredQualificationTypeIds"]!.AsArray().Select(n => (string?)n));
    }

    [Fact] // WOM-11-AC1: Q expired yesterday: the assign answer warns naming Q and the expiry and assigns nothing; with acknowledgement and a reason it assigns; assigned (with the warning code) and qualification.warning_overridden are written
    public async Task WOM11_AC1_GivenExpiredYesterday_WhenAssigned_ThenWarnedThenAssignedWithOverride()
    {
        var q = await SetupAsync("r3b-qual-ac1");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "exp", q.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(q.X.Admin, tec.Id, q.Type, q.Today.AddDays(-1));
        var wo = await OrderAsync(q);

        var warned = await WoQa.RefusedAsync(await R3bQa.AssignAsync(q.Pln.Client, wo, [tec.Id]), HttpStatusCode.Conflict, "qualification_warning", "assign without acknowledging");
        var w = Assert.Single(R3bQa.Warnings(warned), x => (string?)x["userId"] == tec.Id.ToString());
        Assert.Equal("expired", (string?)w["status"]);
        Assert.Equal(q.TypeName, (string?)w["typeName"]);
        Assert.Equal(q.Today.AddDays(-1).ToString("yyyy-MM-dd"), (string?)w["expiresOn"]);
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, q.X.Org, wo));

        await R3bQa.AssignOkAsync(q.Pln.Client, wo, [tec.Id], ack: true, reason: "Only qualified person on shift; supervisor present");

        var row = await R3bQa.RowIdAsync(fx, q.X.Org, wo, user: tec.Id);
        Assert.Equal("active|false|1", await R3bQa.RowAsync(fx, q.X.Org, row));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, q.X.Org, "workorders.assignment.assigned", wo));
        Assert.Contains("expired", await R3bQa.AssignAuditTextAsync(fx, q.X.Org, "workorders.assignment.assigned", wo), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, q.X.Org, tec.Id, wo));
    }

    [Fact] // WOM-11-AC2: never held Q: the assignment warns (missing) and is not blocked once acknowledged; acknowledgement without a reason is 422 and assigns nothing
    public async Task WOM11_AC2_GivenNeverHeld_WhenAssigned_ThenMissingWarningAndReasonRequired()
    {
        var q = await SetupAsync("r3b-qual-ac2");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "mis", q.X.O.Org.SiteId);
        var wo = await OrderAsync(q);

        var warned = await WoQa.RefusedAsync(await R3bQa.AssignAsync(q.Pln.Client, wo, [tec.Id]), HttpStatusCode.Conflict, "qualification_warning", "assign a person without Q");
        Assert.Contains(R3bQa.Warnings(warned), x => (string?)x["status"] == "missing" && (string?)x["typeName"] == q.TypeName);
        await WoQa.FieldErrorAsync(await R3bQa.AssignAsync(q.Pln.Client, wo, [tec.Id], ack: true, reason: "   "), "reason", "acknowledged with a blank reason");
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, q.X.Org, wo));

        await R3bQa.AssignOkAsync(q.Pln.Client, wo, [tec.Id], ack: true, reason: "Training buddy assigned with them");
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, q.X.Org, wo));
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, q.X.Org, tec.Id, wo));
    }

    [Fact] // WOM-11-AC2 (negative): a user without work_orders.assign gets 403 on assign and on the assignment check, with no qualification detail; a planner of organization B gets 404 on both; no session 401
    public async Task WOM11_AC2_GivenUnpermittedOrOtherOrg_WhenAssigningOrChecking_ThenRefusedWithoutLeak()
    {
        var q = await SetupAsync("r3b-qual-neg");
        var b = await WoQa.SetupAsync(fx, "r3b-qual-neg-b");
        var plannerB = await R3bQa.UserAsync(fx, b, "PLN", "plb");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "tgt", q.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(q.X.Admin, tec.Id, q.Type, q.Today.AddDays(-1));
        var unpermitted = await R3bQa.UserAsync(fx, q.X, "TEC", "nop", q.X.O.Org.SiteId);
        var wo = await OrderAsync(q);

        foreach (var res in new[] { await R3bQa.CheckAsync(unpermitted.Client, wo, tec.Id), await R3bQa.AssignAsync(unpermitted.Client, wo, [tec.Id]) })
        {
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"without work_orders.assign: expected 403, got {(int)res.StatusCode}: {text}");
            Assert.DoesNotContain(q.TypeName, text, StringComparison.Ordinal);
            Assert.DoesNotContain("expired", text, StringComparison.OrdinalIgnoreCase);
        }

        await WoQa.RefusedAsync(await R3bQa.CheckAsync(plannerB.Client, wo, tec.Id), HttpStatusCode.NotFound, null, "check from organization B");
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(plannerB.Client, wo, [tec.Id], ack: true, reason: "B"), HttpStatusCode.NotFound, null, "assign from organization B");
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).GetAsync($"{R3bQa.Base}/{wo}/assignment-check?userId={tec.Id}"), HttpStatusCode.Unauthorized, null, "anonymous check");
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, q.X.Org, wo));
        Assert.Equal(0L, await R3bQa.OverridesAsync(fx, q.X.Org, tec.Id, wo));
    }

    [Fact] // B4: the planner's assignment check lists the warning (expired, with the date); a person whose Q is valid for a year has none and is assigned without acknowledgement (control)
    public async Task WOM11_GivenCheckAndValidQualification_WhenChecked_ThenWarningOnlyForExpired()
    {
        var q = await SetupAsync("r3b-qual-check");
        var expired = await R3bQa.UserAsync(fx, q.X, "TEC", "old", q.X.O.Org.SiteId);
        var valid = await R3bQa.UserAsync(fx, q.X, "TEC", "new", q.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(q.X.Admin, expired.Id, q.Type, q.Today.AddDays(-1));
        await R3bQa.AddQualAsync(q.X.Admin, valid.Id, q.Type, q.Today.AddDays(365));
        var wo = await OrderAsync(q);

        var check = JsonNode.Parse(await (await R3bQa.CheckAsync(q.Pln.Client, wo, expired.Id)).Content.ReadAsStringAsync());
        var warnings = check is JsonArray arr ? [.. arr.Select(n => n!.AsObject())] : R3bQa.Warnings(check as JsonObject);
        Assert.Contains(warnings, w => (string?)w["status"] == "expired" && (string?)w["expiresOn"] == q.Today.AddDays(-1).ToString("yyyy-MM-dd"));
        var none = JsonNode.Parse(await (await R3bQa.CheckAsync(q.Pln.Client, wo, valid.Id)).Content.ReadAsStringAsync());
        Assert.Empty(none is JsonArray a2 ? [.. a2.Select(n => n!.AsObject())] : R3bQa.Warnings(none as JsonObject));

        await R3bQa.AssignOkAsync(q.Pln.Client, wo, [valid.Id]);
        Assert.Equal("active|false|0", await R3bQa.RowAsync(fx, q.X.Org, await R3bQa.RowIdAsync(fx, q.X.Org, wo, user: valid.Id)));
        Assert.Equal(0L, await R3bQa.OverridesAsync(fx, q.X.Org, valid.Id, wo));
    }

    [Fact] // WOM-11-AC4: the same person assigned to the same order a second time (after release) is not warned again and no second override is written; a different person without Q is warned
    public async Task WOM11_AC4_GivenSamePersonReassigned_WhenAssignedAgain_ThenNoSecondWarning()
    {
        var q = await SetupAsync("r3b-qual-once");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "onc", q.X.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, q.X, "TEC", "two", q.X.O.Org.SiteId);
        var wo = await OrderAsync(q);
        await R3bQa.AssignOkAsync(q.Pln.Client, wo, [tec.Id], ack: true, reason: "Supervisor on site");
        await WoQa.OkAsync(await R3bQa.ReleaseAsync(q.Pln.Client, wo, await R3bQa.RowIdAsync(fx, q.X.Org, wo, user: tec.Id)), "release");

        await R3bQa.AssignOkAsync(q.Pln.Client, wo, [tec.Id]); // no acknowledgement needed the second time
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, q.X.Org, tec.Id, wo));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, q.X.Org, wo));

        await WoQa.RefusedAsync(await R3bQa.AssignAsync(q.Pln.Client, wo, [other.Id]), HttpStatusCode.Conflict, "qualification_warning", "a different person");
    }

    [Fact] // spec 6.2 AS2 / 7.3: a pick by a technician whose Q expired warns too (acknowledge + reason), never blocks, and records the override once
    public async Task WOM11_GivenPickWithExpiredQualification_WhenPicked_ThenWarnedThenTakenWithOverride()
    {
        var q = await SetupAsync("r3b-qual-pick");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "pik", q.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(q.X.Admin, tec.Id, q.Type, q.Today.AddDays(-10));
        var wo = await OrderAsync(q);

        var warned = await WoQa.RefusedAsync(await R3bQa.PickAsync(tec.Client, wo), HttpStatusCode.Conflict, "qualification_warning", "pick without acknowledging");
        Assert.Contains(R3bQa.Warnings(warned), w => (string?)w["status"] == "expired");
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, q.X.Org, wo));

        await WoQa.OkAsync(await R3bQa.PickAsync(tec.Client, wo, ack: true, reason: "Renewal booked next week"), "pick acknowledged");
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, q.X.Org, wo));
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, q.X.Org, tec.Id, wo));
    }

    [Fact] // WOM-11-AC3 (screen half, REUSE): a technician can read their own qualifications with expiry dates (the reminder is the existing daily job; not re-tested here)
    public async Task WOM11_AC3_GivenTechnician_WhenReadingOwnQualifications_ThenListedWithExpiry()
    {
        var q = await SetupAsync("r3b-qual-own");
        var tec = await R3bQa.UserAsync(fx, q.X, "TEC", "slf", q.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(q.X.Admin, tec.Id, q.Type, q.Today.AddDays(20));

        var mine = await R2.OkArrayAsync(await tec.Client.GetAsync($"/api/v1/users/{tec.Id}/qualifications"));
        Assert.Contains(mine, n => (string?)n!["expiresOn"] == q.Today.AddDays(20).ToString("yyyy-MM-dd"));
    }
}
