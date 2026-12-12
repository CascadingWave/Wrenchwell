using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4a, step recording on a work order (Checklists spec 5, 5.1 ST1-ST5, 7.2; WOM-13 AC4, AC5 API half; contract F55, F56).
/// Recording per type, idempotent retry, out of tolerance, meter reading written once with source_ref, skip reason, nothing found,
/// revise, the lock after Completed and the seal after Closed (the R1 child freeze). Red until the round exists. Assumptions C5-C8
/// in R4aQa.cs. Signature steps are recorded through the R4b signature service: until then 409 signature_required (contract scope).
/// </summary>
public sealed class WorkOrderStepTests(TestDatabase fx)
{
    /// <summary>An In progress order (started by the administrator, who becomes the assignee) carrying one published template.</summary>
    private async Task<(WoQa.Ctx X, Guid Wo)> OrderWithAsync(string key, IEnumerable<Dictionary<string, object?>> steps, Guid[]? assets = null, string status = "in_progress")
    {
        var x = await WoQa.SetupAsync(fx, key);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Steps " + key), steps);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, status, With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: assets ?? [x.PlainAsset]), t));
        return (x, wo);
    }

    // ============================================================================ ST1 / ST2 per type

    [Fact] // ST1 check: Pass is an explicit result with who and when; the steps view counts it done; checklists.step.recorded once
    public async Task WOM13_ST1_GivenCheckStep_WhenPassed_ThenPassedWithActorAndEvent()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-check", [Step("check", "Guard fitted"), Step("check", "Area clean")]);
        var id = await StepIdAsync(x.Admin, wo, "Guard fitted");

        var view = await RecordOkAsync(x.Admin, wo, id, "passed", note: "Bolts tight");
        Assert.Equal("passed", (string?)view["result"]);
        var row = (await StepRowAsync(fx, x.Org, id)).Split('|');
        Assert.Equal("passed", row[0]);
        Assert.Equal("true", row[9]); // completed_by set
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.recorded", wo));
        var progress = (await StepsViewAsync(x.Admin, wo))["progress"]!;
        Assert.Equal(1, (int)progress["done"]!);
        Assert.Equal(2, (int)progress["total"]!);
        Assert.Equal("pending", (string?)(await StepAsync(x.Admin, wo, "Area clean"))["result"]); // PD15: nothing pre-selected
    }

    [Fact] // ST2: a check step failed is an explicit result with its event; failing never needs a value
    public async Task WOM13_ST2_GivenCheckStep_WhenFailed_ThenFailedAndEvent()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-fail", [Step("check", "No leaks")]);
        var id = await StepIdAsync(x.Admin, wo, "No leaks");
        Assert.Equal("failed", (string?)(await RecordOkAsync(x.Admin, wo, id, "failed", note: "Drip at flange"))["result"]);
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.failed", wo));
    }

    [Fact] // WOM-13-AC4: 7.125 bar is stored unrounded as typed with the unit; 12 is flagged out of range, recorded as typed, and not blocked
    public async Task WOM13_AC4_GivenNumberStepInBar_WhenValuesEntered_ThenUnroundedAndOutOfRangeFlagged()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-ac4");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Pressure"), [Step("number", "Line pressure", unit: bar, min: 0m, max: 10m), Step("number", "Return pressure", unit: bar, min: 0m, max: 10m)]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var first = await StepIdAsync(x.Admin, wo, "Line pressure");
        var second = await StepIdAsync(x.Admin, wo, "Return pressure");

        var ok = await RecordOkAsync(x.Admin, wo, first, "done", value: "7.125");
        Assert.False((bool)ok["outOfTolerance"]!);
        var row = (await StepRowAsync(fx, x.Org, first)).Split('|');
        Assert.Equal("done", row[0]);
        Assert.Equal("7.125", row[1]); // value_text as typed
        Assert.Equal(7.125m, decimal.Parse(row[2], System.Globalization.CultureInfo.InvariantCulture)); // numeric without scale, unrounded
        Assert.Equal("bar", row[3]);
        Assert.Equal("false", row[4]);

        var high = await RecordOkAsync(x.Admin, wo, second, "done", value: "12");
        Assert.True((bool)high["outOfTolerance"]!);
        Assert.Contains("range", high.ToJsonString(), StringComparison.OrdinalIgnoreCase); // a clear "Outside range" message travels with the result
        row = (await StepRowAsync(fx, x.Org, second)).Split('|');
        Assert.Equal("12", row[1]);
        Assert.Equal("true", row[4]);
    }

    [Theory] // ST1 number boundaries (spec 4.1 tolerance is inclusive): 0 and 10 in range; -0.001 and 10.0001 flagged; "abc", "" and "  " refused (422) and nothing stored
    [InlineData("0", false, true)]
    [InlineData("10", false, true)]
    [InlineData("-0.001", true, true)]
    [InlineData("10.0001", true, true)]
    [InlineData("abc", false, false)]
    [InlineData("", false, false)]
    [InlineData("  ", false, false)]
    public async Task WOM13_ST1_GivenNumberValue_WhenRecorded_ThenRangeFlagOrRefusal(string typed, bool flagged, bool accepted)
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-bounds");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Bounds"), [Step("number", "Gauge", unit: bar, min: 0m, max: 10m)]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var id = await StepIdAsync(x.Admin, wo, "Gauge");

        var res = await RecordAsync(x.Admin, wo, id, "done", value: typed);
        if (!accepted)
        {
            Assert.Equal(422, (int)res.StatusCode);
            Assert.StartsWith("pending|", await StepRowAsync(fx, x.Org, id), StringComparison.Ordinal);
            return;
        }

        var view = await WoQa.OkAsync(res, $"record {typed}");
        Assert.Equal(flagged, (bool)view["outOfTolerance"]!);
        Assert.Equal(typed, (await StepRowAsync(fx, x.Org, id)).Split('|')[1]);
    }

    [Theory] // ST1 text: within max length is done; one over, empty and whitespace-only refused (422)
    [InlineData(20, true)]
    [InlineData(21, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public async Task WOM13_ST1_GivenTextStep_WhenRecorded_ThenLengthEnforced(int length, bool accepted)
    {
        var (x, wo) = await OrderWithAsync("r4a-step-text", [Step("text", "Observed noise", maxLength: 20)]);
        var id = await StepIdAsync(x.Admin, wo, "Observed noise");
        var value = length < 0 ? "    " : new string('t', length);
        var res = await RecordAsync(x.Admin, wo, id, "done", value: value);
        Assert.Equal(accepted ? 200 : 422, (int)res.StatusCode);
    }

    [Fact] // ST1 photo (F55, D6): HEIC and WebP are refused with the camera message; a JPEG is accepted; done needs min_count photos (422 without)
    public async Task WOM13_ST1_GivenPhotoStep_WhenRecorded_ThenJpegOnlyAndMinCountEnforced()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-photo", [Step("photo", "Fitted seal", minCount: 1)]);
        var id = await StepIdAsync(x.Admin, wo, "Fitted seal");

        foreach (var (bytes, name, type) in new[] { (Images.Heic(), "seal.heic", "image/heic"), (Images.WebP(), "seal.webp", "image/webp") })
        {
            var refused = await UploadPhotoAsync(x.Admin, wo, id, bytes, name, type);
            var text = await BodyAsync(refused);
            Assert.True((int)refused.StatusCode is 415 or 422, $"{name}: expected 415/422, got {(int)refused.StatusCode}: {text}");
            Assert.Contains(PhotoMessage, text, StringComparison.Ordinal);
        }

        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, id, "done"), (HttpStatusCode)422, null, "photo step without a photo");
        var png = WoQa.Id(await R3.CreatedJsonAsync(await UploadPhotoAsync(x.Admin, wo, id, Images.Png(withText: true), "renamed.jpg", "image/jpeg")));
        var view = await RecordOkAsync(x.Admin, wo, id, "done", photos: [png]);
        Assert.Equal("done", (string?)view["result"]);
    }

    [Fact] // ST1/ST2 pick list: a choice with fails lands as failed; a normal choice is done; a value outside the choices or none is refused (422); nothing pre-selected
    public async Task WOM13_ST2_GivenPickList_WhenChoicesRecorded_ThenFailsChoiceFails()
    {
        var choices = new[] { Choice("good", "Good"), Choice("weeping", "Weeping"), Choice("failed", "Failed", fails: true) };
        var (x, wo) = await OrderWithAsync("r4a-step-pick", [Step("pick_list", "Seal condition", choices: choices), Step("pick_list", "Coupling", choices: choices)]);
        var seal = await StepIdAsync(x.Admin, wo, "Seal condition");
        var coupling = await StepIdAsync(x.Admin, wo, "Coupling");
        Assert.Null((string?)(await StepAsync(x.Admin, wo, "Seal condition"))["choiceValue"]);

        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, seal, "done", choice: "rusty"), (HttpStatusCode)422, null, "unknown choice");
        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, seal, "done"), (HttpStatusCode)422, null, "no choice");
        Assert.Equal("failed", (string?)(await RecordOkAsync(x.Admin, wo, seal, "done", choice: "failed"))["result"]);
        Assert.Equal("done", (string?)(await RecordOkAsync(x.Admin, wo, coupling, "done", choice: "weeping"))["result"]);
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.failed", wo));
    }

    [Fact] // contract scope: a signature step is recorded through the R4b signature service; until then the step route answers 409 signature_required and nothing changes
    public async Task WOM13_GivenSignatureStep_WhenRecordedThroughStepRoute_Then409SignatureRequired()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-sig", [Step("signature", "Technician signature", meaning: "Completed")]);
        var id = await StepIdAsync(x.Admin, wo, "Technician signature");
        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, id, "done"), HttpStatusCode.Conflict, "signature_required", "signature through the step route");
        Assert.StartsWith("pending|", await StepRowAsync(fx, x.Org, id), StringComparison.Ordinal);
    }

    // ============================================================================ ST3 skip

    [Fact] // ST3: skip needs a reason (422 without, whitespace-only too); with a reason it is skipped, the reason stored, the event written
    public async Task WOM13_ST3_GivenStep_WhenSkipped_ThenReasonRequiredAndStored()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-skip", [Step("check", "Lube nipple greased")]);
        var id = await StepIdAsync(x.Admin, wo, "Lube nipple greased");
        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, id, "skipped"), (HttpStatusCode)422, null, "skip without a reason");
        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, id, "skipped", skipReason: "   "), (HttpStatusCode)422, null, "skip with a blank reason");

        Assert.Equal("skipped", (string?)(await RecordOkAsync(x.Admin, wo, id, "skipped", skipReason: "No grease nipple fitted"))["result"]);
        Assert.Equal("No grease nipple fitted", (await StepRowAsync(fx, x.Org, id)).Split('|')[8]);
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.skipped", wo));
    }

    // ============================================================================ ST4 nothing found

    [Fact] // ST4: "nothing found" is refused while a required number step is empty, naming it; once it is done every pending check step passes as nothing_found with who and when, failed steps untouched
    public async Task WOM13_ST4_GivenPendingChecks_WhenNothingFound_ThenRefusedUntilNumbersDoneThenAllPass()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-nf");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Walkdown"),
            [Step("check", "No leaks"), Step("check", "No noise"), Step("check", "No smell"), Step("number", "Suction pressure", unit: bar, min: 0m, max: 5m)]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "No smell"), "failed");

        var refused = await NothingFoundAsync(x.Admin, wo);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Suction pressure", await BodyAsync(refused), StringComparison.Ordinal);
        Assert.StartsWith("pending|", await StepRowAsync(fx, x.Org, await StepIdAsync(x.Admin, wo, "No leaks")), StringComparison.Ordinal);

        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Suction pressure"), "done", value: "2.5");
        await WoQa.OkAsync(await NothingFoundAsync(x.Admin, wo), "nothing found");
        foreach (var label in new[] { "No leaks", "No noise" })
        {
            var row = (await StepRowAsync(fx, x.Org, await StepIdAsync(x.Admin, wo, label))).Split('|');
            Assert.Contains(row[0], new[] { "nothing_found", "passed" });
            Assert.Equal("true", row[9]);
        }

        Assert.StartsWith("failed|", await StepRowAsync(fx, x.Org, await StepIdAsync(x.Admin, wo, "No smell")), StringComparison.Ordinal);
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.nothing_found", wo));
    }

    [Fact] // ST4 per asset: "nothing found" on one asset line passes only that line's check steps
    public async Task WOM13_ST4_GivenTwoAssetLines_WhenNothingFoundOnOne_ThenOnlyThatLinePasses()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-nf-line");
        var (a1, _) = await AssetAsync(x, "Fan coil 1");
        var (a2, _) = await AssetAsync(x, "Fan coil 2");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Fan coil round"), [Step("check", "Drain pan clear", repeatPerAsset: true)]);
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [a1, a2]), t));
        var lines = Lines(view);

        await WoQa.OkAsync(await NothingFoundAsync(x.Admin, wo, lines[0]), "nothing found on line 1");
        Assert.NotEqual("pending", (string?)(await StepAsync(x.Admin, wo, "Drain pan clear", lines[0]))["result"]);
        Assert.Equal("pending", (string?)(await StepAsync(x.Admin, wo, "Drain pan clear", lines[1]))["result"]);
    }

    // ============================================================================ ST5 revise, idempotency, lock and seal

    [Fact] // ST5: a recorded result is revised by the same person while In progress; the prior value stays in the audit trail
    public async Task WOM13_ST5_GivenRecordedStep_WhenRevised_ThenNewResultAndPriorKeptInAudit()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-revise", [Step("check", "Belt aligned")]);
        var id = await StepIdAsync(x.Admin, wo, "Belt aligned");
        await RecordOkAsync(x.Admin, wo, id, "passed");
        Assert.Equal("failed", (string?)(await RecordOkAsync(x.Admin, wo, id, "failed", note: "Second look: 3 mm off"))["result"]);

        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.revised", wo));
        Assert.Contains("passed", await StepAuditTextAsync(fx, x.Org, "checklists.step.revised", wo), StringComparison.Ordinal);
    }

    [Fact] // F56 / WOM-13-AC5 API half: the same client operation id sent twice (lost answer) records once - one event, the same result
    public async Task WOM13_AC5_GivenSameOperationId_WhenSentTwice_ThenRecordedOnce()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-idem", [Step("check", "Coupling guard on")]);
        var id = await StepIdAsync(x.Admin, wo, "Coupling guard on");
        var op = Guid.CreateVersion7().ToString();
        var rv = await StepRvAsync(x.Admin, wo, id);

        var first = await RecordAsync(x.Admin, wo, id, "passed", rowVersion: rv, op: op);
        var again = await RecordAsync(x.Admin, wo, id, "passed", rowVersion: rv, op: op);
        await WoQa.OkAsync(first, "first");
        await WoQa.OkAsync(again, "replay");
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.recorded", wo));
        Assert.Equal(0L, await StepAuditAsync(fx, x.Org, "checklists.step.revised", wo));
    }

    [Fact] // ST1 guard: a step (not before_start) cannot be recorded before the order is In progress
    public async Task WOM13_ST1_GivenApprovedOrder_WhenStepRecorded_ThenRefused()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-notstarted", [Step("check", "Too early")], status: "approved");
        var id = await StepIdAsync(x.Admin, wo, "Too early");
        var res = await RecordAsync(x.Admin, wo, id, "passed");
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"expected 409, got {(int)res.StatusCode}: {await BodyAsync(res)}");
        Assert.StartsWith("pending|", await StepRowAsync(fx, x.Org, id), StringComparison.Ordinal);
    }

    [Fact] // ST5 / F56: after Completed no revision (409 step_locked); after Closed the step row itself refuses any change (R1 child seal, WW001)
    public async Task WOM13_GivenCompletedThenClosedOrder_WhenStepChanged_ThenLockedAndSealed()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-lock", [Step("check", "Final check")]);
        var id = await StepIdAsync(x.Admin, wo, "Final check");
        await RecordOkAsync(x.Admin, wo, id, "passed");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");

        await WoQa.RefusedAsync(await RecordAsync(x.Admin, wo, id, "failed"), HttpStatusCode.Conflict, "step_locked", "revise after Completed");
        Assert.StartsWith("passed|", await StepRowAsync(fx, x.Org, id), StringComparison.Ordinal);

        Assert.Equal(1, await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c,
            "UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w", ("w", wo)), commit: true));
        var sealedEx = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_order_step SET note = 'late', row_version = row_version + 1 WHERE id = @s", ("s", id)));
        Assert.Equal("WW001", sealedEx.SqlState);
    }

    // ============================================================================ meter link (F55)

    [Fact] // F55: a number step linked to a meter writes one reading through the Meters service with source_ref = the step id; a retry or revision writes no second reading; a line whose asset lacks the meter writes none
    public async Task WOM13_GivenMeterLinkedNumberStep_WhenRecordedAndRetried_ThenOneReadingWithStepSourceRef()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-meter");
        var bar = await BarAsync(fx, x);
        var (asset, _) = await AssetAsync(x, "Metered compressor");
        var (other, _) = await AssetAsync(x, "Unmetered compressor");
        var meter = await R5Meters.CreateMeterAsync(x.Admin, asset, R5Meters.Meter("Discharge gauge", bar, kind: "gauge"));
        var (t, _) = await PublishedAsync(x.Admin, Unique("Gauge round"), [Step("number", "Discharge gauge reading", unit: bar, min: 0m, max: 20m, meter: meter, repeatPerAsset: true)]);
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset, other]), t));
        var lines = Lines(view);
        var step = WoQa.Id(await StepAsync(x.Admin, wo, "Discharge gauge reading", lines[0]));
        var unlinked = WoQa.Id(await StepAsync(x.Admin, wo, "Discharge gauge reading", lines[1]));

        var op = Guid.CreateVersion7().ToString();
        var rv = await StepRvAsync(x.Admin, wo, step);
        await WoQa.OkAsync(await RecordAsync(x.Admin, wo, step, "done", value: "6.75", rowVersion: rv, op: op), "record");
        await WoQa.OkAsync(await RecordAsync(x.Admin, wo, step, "done", value: "6.75", rowVersion: rv, op: op), "replay");
        await RecordOkAsync(x.Admin, wo, unlinked, "done", value: "5");

        var readings = await R5Meters.ReadingsAsync(x.Admin, meter);
        var mine = readings.Select(r => r!.AsObject()).Where(r => (string?)r["sourceRef"] == step.ToString()).ToList();
        Assert.Single(mine);
        Assert.Equal(6.75m, R5Meters.Num(mine[0]["value"]));
        Assert.DoesNotContain(readings, r => (string?)r!["sourceRef"] == unlinked.ToString());
    }

    // ============================================================================ access

    [Fact] // endpoint floor: unauthenticated 401; organization B 404 on the steps list and on a step; a technician who is not on the order cannot record (403); nothing changes
    public async Task WOM13_GivenOutsiders_WhenStepsReadOrRecorded_Then401404403()
    {
        var (x, wo) = await OrderWithAsync("r4a-step-access", [Step("check", "Access probe")]);
        var b = await WoQa.SetupAsync(fx, "r4a-step-access-b");
        var id = await StepIdAsync(x.Admin, wo, "Access probe");
        var anon = new ApiClient(fx.Api);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tec");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{Base}/{wo}/steps")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PutAsync($"{Base}/{wo}/steps/{id}", new { result = "passed", rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Base}/{wo}/steps")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RecordAsync(b.Admin, wo, id, "passed", rowVersion: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(tec.Client, wo, id, "passed", rvFrom: x.Admin)).StatusCode);
        await WoQa.RefusedAsync(await x.Admin.PutAsync($"{Base}/{wo}/steps/{id}", new { rowVersion = 1 }), (HttpStatusCode)422, null, "missing result");
        Assert.StartsWith("pending|", await StepRowAsync(fx, x.Org, id), StringComparison.Ordinal);
    }

    [Fact] // spec 5: the copied step is a full snapshot (label, type, unit, tolerance, source version and step) so later template edits never change it
    public async Task WOM13_GivenCopiedStep_WhenRead_ThenSnapshotColumnsSet()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-step-snap");
        var bar = await BarAsync(fx, x);
        var (t, v) = await PublishedAsync(x.Admin, Unique("Snapshot"), [Step("number", "Oil pressure", unit: bar, min: 1.5m, max: 4.25m, helpText: "Read at idle")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var step = await StepAsync(x.Admin, wo, "Oil pressure");
        Assert.Equal("number", (string?)step["stepType"]);
        Assert.Equal(v.ToString(), (string?)step["sourceVersionId"]);
        Assert.NotNull(step["sourceStepId"]);
        Assert.Equal("1.5|4.25|bar|Read at idle", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT trim_scale(min_value)::text || '|' || trim_scale(max_value)::text || '|' || coalesce(unit, '') || '|' || coalesce(help_text, '') FROM app.work_order_step WHERE id = @s",
            ("s", WoQa.Id(step)))));
    }
}
