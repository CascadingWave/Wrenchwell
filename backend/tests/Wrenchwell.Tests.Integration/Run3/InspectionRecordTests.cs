using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4a, WOM-48 standard inspection record (Checklists spec 9, 9.1 IN1-IN2; contract F54, F58; PEN-13 registration).
/// Created at WO12 complete for each asset line x checklist run whose template produces_inspection_record, in the same
/// transaction; equipment identifier and inspector name are snapshots; append-only except the supersede link; registered as
/// retention record type inspection_record (regulated). Red until the round exists. Assumptions C10, C11, C14 in R4aQa.cs.
/// Discrepancy left to the Developer (Gate 3): WOM-48-AC1 names the event workorders.inspection.recorded; the contract (binding)
/// names checklists.inspection.recorded, which is asserted.
/// </summary>
public sealed class InspectionRecordTests(TestDatabase fx)
{
    private const string Pressure = "Hydraulic pressure";
    private const string Forks = "Forks free of cracks";

    private async Task<(WoQa.Ctx X, Guid Template, Guid Version)> InspectionTemplateAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var bar = await BarAsync(fx, x);
        var (t, v) = await PublishedAsync(x.Admin, Unique("Forklift inspection"),
            [Step("number", Pressure, unit: bar, min: 0m, max: 10m, repeatPerAsset: true), Step("check", Forks, repeatPerAsset: true)],
            kind: "inspection", producesInspectionRecord: true);
        return (x, t, v);
    }

    private async Task<(Guid Wo, Guid[] Lines)> OrderAsync(WoQa.Ctx x, Guid template, params Guid[] assets)
    {
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: assets), template));
        return (wo, Lines(view));
    }

    private async Task RecordAllAsync(WoQa.Ctx x, Guid wo, Guid line, string pressure, string forks = "passed")
    {
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, Pressure, line), "done", value: pressure);
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, Forks, line), forks);
    }

    private Task<string> RecordRowAsync(WoQa.Ctx x, Guid record) =>
        fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT result || '|' || state || '|' || equipment_identifier || '|' || inspector_name || '|' || coalesce(inspector_user_id::text, '')
                || '|' || to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') || '|' || to_char(recorded_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')
                || '|' || coalesce(superseded_by::text, '') || '|' || asset_id::text || '|' || checklist_version_id::text || '|' || (inspector_signature_id IS NULL)::text
            FROM app.inspection_record WHERE id = @r
            """, ("r", record)));

    private async Task<string> AdminNameAsync(WoQa.Ctx x) => (string)(await WoQa.OkAsync(await x.Admin.GetAsync($"/api/v1/users/{x.O.Org.AdminId}"), "GET admin"))["fullName"]!;

    // ============================================================================ WOM-48-AC1

    [Fact] // WOM-48-AC1: completing an inspection stores occurred-at (the inspection time given), inspector, equipment identifier, result and readings with units; recorded-at is the server time; the event is written
    public async Task WOM48_AC1_GivenInspectionCompleted_WhenFinished_ThenRecordFieldsStored()
    {
        var (x, t, v) = await InspectionTemplateAsync("r4a-insp-ac1");
        var (asset, tag) = await AssetAsync(x, "Forklift 2");
        var (wo, lines) = await OrderAsync(x, t, asset);
        await RecordAllAsync(x, wo, lines[0], "7.125");
        var occurred = DateTimeOffset.UtcNow.AddMinutes(-5);
        var started = DateTimeOffset.UtcNow;

        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo, occurredAt: occurred, lateReason: "Entered after the walk"), "complete");

        var records = await InspectionRecordsAsync(x.Admin, wo);
        Assert.Single(records);
        var id = WoQa.Id(records[0]);
        var row = (await RecordRowAsync(x, id)).Split('|');
        Assert.Equal("pass", row[0]);
        Assert.Equal("recorded", row[1]);
        Assert.Equal(tag, row[2]);
        Assert.Equal(await AdminNameAsync(x), row[3]);
        Assert.Equal(x.O.Org.AdminId.ToString(), row[4]);
        Assert.True(Math.Abs((DateTimeOffset.Parse(row[5], System.Globalization.CultureInfo.InvariantCulture) - occurred).TotalSeconds) < 2, $"occurred_at {row[5]} is the inspection time given");
        var recorded = DateTimeOffset.Parse(row[6], System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(recorded >= started.AddSeconds(-2) && recorded <= DateTimeOffset.UtcNow.AddSeconds(2), "recorded_at is the server time");
        Assert.Equal(asset.ToString(), row[8]);
        Assert.Equal(v.ToString(), row[9]);
        Assert.Equal("true", row[10]); // no signature required before R6's closeout rules

        var view = await InspectionRecordOkAsync(x.Admin, wo, id);
        var reading = view["readings"]!.AsArray().Select(r => r!.AsObject()).Single(r => (string?)r["label"] == Pressure);
        Assert.Equal("7.125", (string?)reading["valueText"]);
        Assert.Equal(7.125m, (decimal)reading["valueNumber"]!);
        Assert.Equal("bar", (string?)reading["unit"]);
        Assert.Equal(0m, (decimal)reading["toleranceMin"]!);
        Assert.Equal(10m, (decimal)reading["toleranceMax"]!);
        Assert.True((bool)reading["inTolerance"]!);
        Assert.Equal(tag, (string?)view["equipmentIdentifier"]);
        Assert.DoesNotContain("compliant", view.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await InspectionAuditAsync(fx, x.Org, "checklists.inspection.recorded", wo));
    }

    [Fact] // F58 / IN1 guard: completion with a required step lacking a result is refused (409 inspection_incomplete naming it); no record; the order stays In progress
    public async Task WOM48_GivenRequiredStepMissing_WhenCompleted_Then409InspectionIncompleteAndNoRecord()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-incomplete");
        var (wo, lines) = await OrderAsync(x, t, x.PlainAsset);
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, Pressure, lines[0]), "done", value: "3");

        var refused = await WoQa.RefusedAsync(await CompleteAsync(x.Admin, wo), HttpStatusCode.Conflict, "inspection_incomplete", "complete with a missing step");
        Assert.Contains(Forks, refused!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0L, await RecordsInDbAsync(fx, x.Org, wo));
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // spec 9: one record per asset line per checklist run - a two-asset inspection produces two records, each with its own asset's identifier
    public async Task WOM48_GivenTwoAssetLines_WhenCompleted_ThenOneRecordPerLine()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-lines");
        var (a1, tag1) = await AssetAsync(x, "Forklift 3");
        var (a2, tag2) = await AssetAsync(x, "Forklift 4");
        var (wo, lines) = await OrderAsync(x, t, a1, a2);
        await RecordAllAsync(x, wo, lines[0], "4");
        await RecordAllAsync(x, wo, lines[1], "5");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");

        Assert.Equal(2L, await RecordsInDbAsync(fx, x.Org, wo));
        var identifiers = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT equipment_identifier FROM app.inspection_record WHERE work_order_id = @w ORDER BY equipment_identifier", ("w", wo)));
        Assert.Equal(new[] { tag1, tag2 }.OrderBy(s => s, StringComparer.Ordinal).ToList(), identifiers);
    }

    [Fact] // spec 9: a checklist whose template does not produce an inspection record makes no record at completion
    public async Task WOM48_GivenPlainChecklist_WhenCompleted_ThenNoRecord()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-insp-plain");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Plain checklist"), [Step("check", "Tidy up")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Tidy up"), "passed");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");
        Assert.Equal(0L, await RecordsInDbAsync(fx, x.Org, wo));
        Assert.Empty(await InspectionRecordsAsync(x.Admin, wo));
    }

    // ============================================================================ WOM-48-AC2

    [Fact] // WOM-48-AC2: the asset tag changes after the inspection; the record still shows the tag at the time
    public async Task WOM48_AC2_GivenTagChangedAfterInspection_WhenViewed_ThenIdentifierAtTheTime()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-ac2");
        var (asset, tag) = await AssetAsync(x, "Forklift 5");
        var (wo, lines) = await OrderAsync(x, t, asset);
        await RecordAllAsync(x, wo, lines[0], "6");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");
        var id = WoQa.Id((await InspectionRecordsAsync(x.Admin, wo)).Single());

        var newTag = tag + "-B";
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{asset}/tag", new { tag = newTag, reason = "Relabelled", rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset) }));
        Assert.Equal(newTag, (string?)(await R4Assets.DetailAsync(x.Admin, asset))["tag"]);

        Assert.Equal(tag, (string?)(await InspectionRecordOkAsync(x.Admin, wo, id))["equipmentIdentifier"]);
        Assert.Equal(tag, (await RecordRowAsync(x, id)).Split('|')[2]);
    }

    // ============================================================================ WOM-48-AC3

    [Fact] // WOM-48-AC3: a recorded inspection is sealed - content and readings refuse any change (WW001, even for a role that bypasses RLS); organization B gets 404; the record is unchanged; no edit route exists
    public async Task WOM48_AC3_GivenRecordedInspection_WhenEditedOrOpenedByOrgB_ThenRefusedAnd404()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-ac3");
        var b = await WoQa.SetupAsync(fx, "r4a-insp-ac3-b");
        var (wo, lines) = await OrderAsync(x, t, x.PlainAsset);
        await RecordAllAsync(x, wo, lines[0], "7");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");
        var id = WoQa.Id((await InspectionRecordsAsync(x.Admin, wo)).Single());
        var before = await RecordRowAsync(x, id);

        foreach (var set in new[] { "result = 'fail'", "equipment_identifier = 'X'", "occurred_at = now() - interval '1 day'", "inspector_name = 'Someone else'" })
        {
            var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, $"UPDATE app.inspection_record SET {set}, row_version = row_version + 1 WHERE id = @r" /* row_version bumped so the freeze, not the version check, answers (disclosed test edit R4a) */, ("r", id)));
            Assert.True(ex.SqlState == "WW001", $"{set}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        // readings are insert-only: no UPDATE grant for ww_app (42501) and tg_reject_update for an owner (WW001)
        var reading = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.inspection_reading SET value_text = '9', row_version = row_version + 1 WHERE record_id = @r", ("r", id)));
        Assert.Contains(reading.SqlState, new[] { "WW001", "42501" });
        var delete = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.inspection_record WHERE id = @r", ("r", id)));
        Assert.NotNull(delete.SqlState);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.inspection_record SET result = 'fail', row_version = row_version + 1 WHERE id = @r", ("r", id))).SqlState);
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.inspection_reading SET value_text = '9', row_version = row_version + 1 WHERE record_id = @r", ("r", id))).SqlState);
        }

        var planner = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            var res = await planner.Client.SendAsync(method, $"{Base}/{wo}/inspection-records/{id}", new { result = "fail" });
            Assert.True((int)res.StatusCode is 404 or 405, $"{method} on an inspection record: expected no such route (404/405), got {(int)res.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await InspectionRecordAsync(b.Admin, wo, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Base}/{wo}/inspection-records")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Base}/{wo}/inspection-records/{id}")).StatusCode);
        Assert.Equal(before, await RecordRowAsync(x, id));
    }

    // ============================================================================ WOM-48-AC4

    [Fact] // WOM-48-AC4: a reading outside its range flags the record with the value as typed; the reading is out of tolerance; a follow-up may be created from the step (WOM-14)
    public async Task WOM48_AC4_GivenOutOfToleranceReading_WhenRecorded_ThenFlaggedWithValueAsTyped()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-insp-ac4");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Tolerance inspection"),
            [Step("number", Pressure, unit: bar, min: 0m, max: 10m, repeatPerAsset: true, onFail: "follow_up")], kind: "inspection", producesInspectionRecord: true);
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [x.PlainAsset]), t));
        var step = await StepIdAsync(x.Admin, wo, Pressure, Lines(view)[0]);
        Assert.True((bool)(await RecordOkAsync(x.Admin, wo, step, "done", value: "12.50"))["outOfTolerance"]!);
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");

        var id = WoQa.Id((await InspectionRecordsAsync(x.Admin, wo)).Single());
        var record = await InspectionRecordOkAsync(x.Admin, wo, id);
        Assert.Equal("flagged", (string?)record["result"]);
        var reading = record["readings"]!.AsArray().Single()!;
        Assert.Equal("12.50", (string?)reading["valueText"]);
        Assert.False((bool)reading["inTolerance"]!);

        var res = await FollowUpAsync(x.Admin, wo, step);
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"a follow-up from the flagged reading: {(int)res.StatusCode} {await BodyAsync(res)}");
    }

    // ============================================================================ WOM-48-AC5

    [Fact] // WOM-48-AC5: an inspection done 30 minutes ago keeps both times; the complete retried with the same client operation id gives one record
    public async Task WOM48_AC5_GivenLateEntryAndRetry_WhenCompleted_ThenBothTimesAndOneRecord()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-ac5");
        var (wo, lines) = await OrderAsync(x, t, x.PlainAsset);
        await RecordAllAsync(x, wo, lines[0], "2");
        var occurred = DateTimeOffset.UtcNow.AddMinutes(-30);
        var op = Guid.CreateVersion7().ToString();
        // R6a F103 (disclosed edit): completion goes through POST /closeout; the body is built once so the replay is identical
        var body = await R6aQa.CloseoutBodyForAsync(x.Admin, wo, occurredAt: occurred, lateReason: "Done on the floor, entered at the desk");

        var first = await R6aQa.CompleteAsync(x.Admin, wo, body, op);
        var again = await R6aQa.CompleteAsync(x.Admin, wo, body, op);
        await WoQa.OkAsync(first, "complete");
        Assert.True(again.StatusCode == HttpStatusCode.OK, $"the replay answers the original: {(int)again.StatusCode} {await BodyAsync(again)}");

        Assert.Equal(1L, await RecordsInDbAsync(fx, x.Org, wo));
        var id = WoQa.Id((await InspectionRecordsAsync(x.Admin, wo)).Single());
        var view = await InspectionRecordOkAsync(x.Admin, wo, id);
        var occurredAt = DateTimeOffset.Parse((string)view["occurredAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        var recordedAt = DateTimeOffset.Parse((string)view["recordedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Math.Abs((occurredAt - occurred).TotalSeconds) < 2);
        Assert.True(recordedAt - occurredAt > TimeSpan.FromMinutes(29), "both times are kept and shown");
        Assert.Equal(1L, await InspectionAuditAsync(fx, x.Org, "checklists.inspection.recorded", wo));
    }

    // ============================================================================ IN2 supersede, retention

    [Fact] // IN2 (C14): the order is put back In progress (the return's status change) and completed again - a new record links back; the old one stays visible, marked superseded, with the event
    public async Task WOM48_IN2_GivenReturnedAndRecompleted_WhenCompletedAgain_ThenOldRecordSupersededAndLinked()
    {
        var (x, t, _) = await InspectionTemplateAsync("r4a-insp-in2");
        var (wo, lines) = await OrderAsync(x, t, x.PlainAsset);
        await RecordAllAsync(x, wo, lines[0], "3");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "first complete");
        var old = WoQa.Id((await InspectionRecordsAsync(x.Admin, wo)).Single());

        await SimulateReturnAsync(fx, x, wo);
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, Pressure, lines[0]), "done", value: "3.5");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "second complete");

        Assert.Equal(2L, await RecordsInDbAsync(fx, x.Org, wo));
        Assert.Equal(1L, await RecordsInDbAsync(fx, x.Org, wo, "superseded"));
        var oldRow = (await RecordRowAsync(x, old)).Split('|');
        Assert.Equal("superseded", oldRow[1]);
        var current = (await InspectionRecordsAsync(x.Admin, wo)).Select(WoQa.Id).Single(r => r != old);
        Assert.Equal(current.ToString(), oldRow[7]);
        Assert.Equal("superseded", (string?)(await InspectionRecordOkAsync(x.Admin, wo, old))["state"]);
        Assert.Equal(1L, await InspectionAuditAsync(fx, x.Org, "checklists.inspection.superseded", wo));
        var readings = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT value_text FROM app.inspection_reading WHERE record_id = @r AND label = @l", ("r", old), ("l", Pressure)));
        Assert.Equal(["3"], readings); // the old reading is never rewritten
    }

    [Fact] // F54 / PEN-13: inspection_record is a retention record type registered through the registration call, regulated true; its readings follow it
    public async Task WOM48_GivenCatalog_WhenRead_ThenInspectionRecordTypeRegisteredRegulated()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.record_type WHERE code = 'inspection_record' AND table_name = 'app.inspection_record'"));
        Assert.True(await Sql.ScalarAsync<bool>(c, "SELECT regulated FROM rules.record_type WHERE code = 'inspection_record'"));
        Assert.Equal("inspection_record", await Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT p.code FROM rules.record_type r JOIN rules.record_type p ON p.id = r.follows_record_type_id WHERE r.table_name = 'app.inspection_reading'), '')
            """));

        var x = await WoQa.SetupAsync(fx, "r4a-insp-ret");
        var types = await WoQa.OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/record-types"), "record types");
        var hit = types.Select(n => n!.AsObject()).Single(n => (string?)n["code"] == "inspection_record");
        Assert.True((bool)hit["regulated"]!);
    }
}
