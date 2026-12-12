using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Config;

/// <summary>Configuration lists, custom fields and numbering sequences with the change log (PLT-36), round R3.</summary>
public sealed class ConfigurationDataTests(TestDatabase fx)
{
    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static JsonObject List(JsonArray lists, string name) => lists.Select(l => l!.AsObject()).Single(l => (string?)l["name"] == name);

    private static JsonObject Value(JsonObject list, string code) => list["values"]!.AsArray().Select(v => v!.AsObject()).Single(v => (string?)v["code"] == code);

    [Fact] // PLT-36 provisioning baseline: the seeded lists and numbering exist once (idempotent re-run adds nothing)
    public async Task PLT36_GivenProvisionedOrganization_WhenBaselineRunsTwice_ThenListsAndSequencesOnce()
    {
        var o = await R2.OrgAsync(fx, "cfg-seed");
        var admin = await fx.AdminAsync(o);
        var lists = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/lists"));
        foreach (var name in new[] { "Asset status", "Out-of-service reason", "Retirement reason", "Transfer reason", "Document category", "Meter unit" }) _ = List(lists, name);
        Assert.True((bool)Value(List(lists, "Asset status"), "disposed")["systemDefined"]!);
        Assert.Contains("terminal", (string?)Value(List(lists, "Asset status"), "disposed")["meaningFlags"], StringComparison.Ordinal);
        var before = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT (SELECT count(*) FROM app.config_list_value) + (SELECT count(*) FROM app.numbering_sequence)"));
        await fx.ProvisionAsync(o.Org.OrgId, o.Org.Name);
        var after = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT (SELECT count(*) FROM app.config_list_value) + (SELECT count(*) FROM app.numbering_sequence)"));
        Assert.Equal(before, after);
        var numbering = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/numbering"));
        Assert.Contains(numbering, n => (string?)n!["appliesTo"] == "asset_short_code" && (string?)n["nextPreview"] == "AST-000001");
    }

    [Fact] // PLT-36 AC1 (list value) + AC2: add, relabel, make inactive with notes -> one change entry each linked to an audit event; no delete, the value stays readable
    public async Task PLT36_AC1_AC2_GivenListValueChanges_WhenSaved_ThenLoggedAndOnlyMadeInactive()
    {
        var o = await R2.OrgAsync(fx, "cfg-lists");
        var admin = await fx.AdminAsync(o);
        var list = List(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/lists")), "Transfer reason");
        var listId = (string)list["id"]!;
        var added = await Ok(await admin.PostAsync($"/api/v1/config/lists/{listId}/values", new { code = "warranty_swap", label = "Warranty swap", sortOrder = (int?)null, note = "Requested by planners" }));
        var v = Value(added, "warranty_swap");
        var relabelled = await Ok(await admin.PutAsync($"/api/v1/config/values/{(string)v["id"]!}", new { code = "warranty_swap", label = "Warranty exchange", sortOrder = 99, rowVersion = (int)v["rowVersion"]!, note = "Wording" }));
        Assert.Equal("Warranty exchange", (string?)Value(relabelled, "warranty_swap")["label"]);
        var inactive = await Ok(await admin.PostAsync($"/api/v1/config/values/{(string)v["id"]!}/deactivate", new { note = "Unused" }));
        Assert.False((bool)Value(inactive, "warranty_swap")["active"]!); // still listed (records keep showing it)

        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=list_value")))["items"]!.AsArray();
        Assert.Contains(log, e => (string?)e!["note"] == "Requested by planners");
        Assert.Contains(log, e => (string?)e!["note"] == "Wording");
        var deact = log.First(e => (string?)e!["note"] == "Unused")!;
        Assert.Contains("made inactive", (string?)deact["summary"], StringComparison.Ordinal);
        var ev = await Ok(await admin.GetAsync($"/api/v1/audit/events/{(string)deact["auditEventId"]!}"));
        Assert.Equal("config_list_value.deactivated", (string?)ev["action"]);

        // no delete path: the route does not exist and the application role has no DELETE grant
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/config/values/{(string)v["id"]!}", null)).StatusCode);
        var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.config_list_value WHERE id = @id", ("id", Guid.Parse((string)v["id"]!))));
        Assert.Equal("42501", ex.SqlState);
        // a code never changes
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PutAsync($"/api/v1/config/values/{(string)v["id"]!}", new { code = "other_code", label = "x", sortOrder = 1, rowVersion = (int)Value(inactive, "warranty_swap")["rowVersion"]! }));
    }

    [Fact] // PLT-36 AC3: the system value 'disposed' (terminal) cannot be removed or have its meaning changed; its label may be reworded
    public async Task PLT36_AC3_GivenSystemValueDisposed_WhenRemovingOrChangingMeaning_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "cfg-system");
        var admin = await fx.AdminAsync(o);
        var status = List(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/lists")), "Asset status");
        var disposed = Value(status, "disposed");
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/config/values/{(string)disposed["id"]!}/deactivate", new { note = "try" }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/config/values/{(string)disposed["id"]!}",
            new { code = "scrapped", label = "Disposed", sortOrder = 50, rowVersion = (int)disposed["rowVersion"]!, note = "try" }));
        // a system-locked list takes no new values (asset status is a fixed set, PDM D-10)
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/config/lists/{(string)status["id"]!}/values", new { code = "lost", label = "Lost" }));
        // control: the display label may change
        var relabel = await Ok(await admin.PutAsync($"/api/v1/config/values/{(string)disposed["id"]!}",
            new { code = "disposed", label = "Disposed of", sortOrder = (int)disposed["sortOrder"]!, rowVersion = (int)disposed["rowVersion"]!, note = "Wording" }));
        Assert.True((bool)Value(relabel, "disposed")["active"]!);
        Assert.Equal("Disposed of", (string?)Value(relabel, "disposed")["label"]);
    }

    [Fact] // PLT-36 AC6: a meter unit used by a meter with readings cannot be edited (control: an unused unit can)
    public async Task PLT36_AC6_GivenMeterUnitWithReadings_WhenEdited_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "cfg-meter");
        var admin = await fx.AdminAsync(o);
        var units = List(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/lists")), "Meter unit");
        var hours = Value(units, "hours");
        var cycles = Value(units, "cycles");
        var hoursId = Guid.Parse((string)hours["id"]!);
        // test setup as the database superuser: an asset with a meter in hours and one reading (assets arrive in a later round)
        await SeedMeterWithReadingAsync(o.Org.OrgId, hoursId);
        var r = await admin.PutAsync($"/api/v1/config/values/{hoursId}", new { code = "hours", label = "Engine hours", sortOrder = 10, rowVersion = (int)hours["rowVersion"]!, note = "x" });
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, r);
        Assert.True((bool)Value(List(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/lists")), "Meter unit"), "hours")["inUse"]!);
        await Ok(await admin.PutAsync($"/api/v1/config/values/{(string)cycles["id"]!}", new { code = "cycles", label = "Duty cycles", sortOrder = 40, rowVersion = (int)cycles["rowVersion"]!, note = "x" }));
    }

    /// <summary>
    /// Test setup as the database superuser with triggers off for this session (assets and meters arrive in a later
    /// round, so there is no API for them yet): one asset, one meter in the given unit and one reading.
    /// </summary>
    private async Task SeedMeterWithReadingAsync(Guid org, Guid unitValueId)
    {
        var sys = Wrenchwell.SharedKernel.SystemActor.Id;
        var meter = Guid.CreateVersion7();
        var asset = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.asset (org_id, id, short_code, tag, name, asset_class_id, location_id, created_by, updated_by)
            VALUES (@o, @a, 'QA-MTR-1', 'QA-MTR-1', 'QA meter asset', @cls, @loc, @s, @s);
            INSERT INTO app.meter (org_id, id, asset_id, name, kind, unit_value_id, source, created_by, updated_by)
            VALUES (@o, @m, @a, 'Hour meter', 'cumulative', @u, 'manual', @s, @s);
            INSERT INTO app.meter_reading (org_id, id, meter_id, meter_epoch_id, value, observed_at, source, source_ref, created_by, updated_by)
            VALUES (@o, @r, @m, @e, 10, now(), 'manual', 'qa', @s, @s);
            """, ("o", org), ("a", asset), ("cls", Guid.CreateVersion7()), ("loc", Guid.CreateVersion7()), ("m", meter), ("u", unitValueId),
            ("r", Guid.CreateVersion7()), ("e", Guid.CreateVersion7()), ("s", sys));
    }

    [Fact] // PLT-36 AC4: data kind frozen once values exist; retire keeps values; a regulatory fact the product needs is not offered
    public async Task PLT36_AC4_GivenCustomFieldWithValues_WhenKindChangedAndRetired_ThenRefusedAndValuesStay()
    {
        var o = await R2.OrgAsync(fx, "cfg-fields");
        var admin = await fx.AdminAsync(o);
        object Field(string label, string kind, int? rv = null, string[]? choices = null) => new
        {
            appliesTo = "location_node", assetClassId = (Guid?)null, label, dataKind = kind, choices, required = false, helpText = (string?)null, sortOrder = (int?)null, rowVersion = rv, note = "QA",
        };
        var f = await Ok(await admin.PostAsync("/api/v1/config/custom-fields", Field("Floor area", "number")));
        var id = Guid.Parse((string)f["id"]!);
        // control: without values the kind can change
        f = await Ok(await admin.PutAsync($"/api/v1/config/custom-fields/{id}", Field("Floor area", "text", (int)f["rowVersion"]!)));
        Assert.Equal("text", (string?)f["dataKind"]);

        var site = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.site LIMIT 1"));
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, """
            INSERT INTO app.custom_field_value (org_id, id, definition_id, record_type, record_id, value_text, created_by, updated_by)
            VALUES (@o, @id, @d, 'location_node', @r, '120 m2', @s, @s)
            """, ("o", o.Org.OrgId), ("id", Guid.CreateVersion7()), ("d", id), ("r", site), ("s", o.Org.AdminId)), commit: true);

        var refused = await admin.PutAsync($"/api/v1/config/custom-fields/{id}", Field("Floor area", "number", (int)f["rowVersion"]!));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, refused);
        // the database backstop: the kind trigger refuses it too (as the application role)
        var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.custom_field_definition SET data_kind = 'number', row_version = row_version + 1 WHERE id = @id", ("id", id)));
        Assert.Equal("WW003", ex.SqlState);

        var retired = await Ok(await admin.PostAsync($"/api/v1/config/custom-fields/{id}/deactivate", new { note = "No longer captured" }));
        Assert.False((bool)retired["active"]!);
        Assert.True((bool)retired["hasValues"]!);
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.custom_field_value WHERE definition_id = @d", ("d", id))));

        // a regulatory fact the product needs is not offered as a custom field
        var reserved = await admin.PostAsync("/api/v1/config/custom-fields", Field("Lockout required", "boolean"));
        await R2.AssertStatusAsync((HttpStatusCode)422, reserved);
        Assert.NotNull((await ApiClient.JsonAsync(reserved))["errors"]!["label"]);
        // a choice field needs choices
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync("/api/v1/config/custom-fields", Field("Zone", "choice", choices: ["Only one"])));
        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=custom_field")))["items"]!.AsArray();
        Assert.Contains(log, e => ((string)e!["summary"]!).Contains("made inactive", StringComparison.Ordinal) && (string?)e["note"] == "No longer captured");
    }

    [Fact] // PLT-36 AC5: at 0042 a prefix change affects only future numbers; numbers never reuse and never move backwards
    public async Task PLT36_AC5_GivenSequenceAt42_WhenPrefixChanges_ThenOnlyFutureNumbersChange()
    {
        var o = await R2.OrgAsync(fx, "cfg-number");
        var admin = await fx.AdminAsync(o);
        var seq = (await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/numbering"))).Select(n => n!.AsObject()).Single(n => (string?)n["appliesTo"] == "import_batch");
        var id = (string)seq["id"]!;
        seq = await Ok(await admin.PutAsync($"/api/v1/config/numbering/{id}", new { prefix = "IMP-", digits = 4, restartRule = "never", nextNumber = 41L, rowVersion = (int)seq["rowVersion"]!, note = "Start at 41" }));
        var first = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<INumberingService>().NextAsync("import_batch"));
        Assert.Equal("IMP-0041", first);
        seq = (await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/numbering"))).Select(n => n!.AsObject()).Single(n => (string?)n["id"] == id);
        Assert.Equal("IMP-0042", (string?)seq["nextPreview"]);

        seq = await Ok(await admin.PutAsync($"/api/v1/config/numbering/{id}", new { prefix = "BATCH-", digits = 4, restartRule = "never", nextNumber = (long?)null, rowVersion = (int)seq["rowVersion"]!, note = "Aligned with site codes" }));
        var next = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<INumberingService>().NextAsync("import_batch"));
        Assert.Equal("BATCH-0042", next); // the counter did not restart: 0042 is used once, under the new prefix
        // the next number can never be moved backwards (no reuse); allocation advanced the row version, so read it again
        seq = (await R2.OkArrayAsync(await admin.GetAsync("/api/v1/config/numbering"))).Select(n => n!.AsObject()).Single(n => (string?)n["id"] == id);
        Assert.Equal("BATCH-0043", (string?)seq["nextPreview"]);
        var back = await admin.PutAsync($"/api/v1/config/numbering/{id}", new { prefix = "BATCH-", digits = 4, restartRule = "never", nextNumber = 5L, rowVersion = (int)seq["rowVersion"]!, note = "x" });
        await R2.AssertStatusAsync((HttpStatusCode)422, back);
        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=numbering_sequence")))["items"]!.AsArray();
        Assert.Contains(log, e => (string?)e!["note"] == "Aligned with site codes" && ((string)e["summary"]!).Contains("prefix", StringComparison.Ordinal));
    }

    [Fact] // PLT-36 AC5 under concurrency: 24 parallel allocations get 24 distinct, consecutive numbers (row lock)
    public async Task PLT36_AC5_GivenParallelAllocations_WhenAllocating_ThenDistinctAndConsecutive()
    {
        var o = await R2.OrgAsync(fx, "cfg-concurrent");
        var start = await fx.RunAsync(o.Org.OrgId, async sp => long.Parse((await sp.GetRequiredService<INumberingService>().NextAsync("asset_short_code"))["AST-".Length..], System.Globalization.CultureInfo.InvariantCulture));
        var tasks = Enumerable.Range(0, 24).Select(_ => Task.Run(() => fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<INumberingService>().NextAsync("asset_short_code")))).ToList();
        var numbers = await Task.WhenAll(tasks);
        Assert.Equal(24, numbers.Distinct().Count());
        var values = numbers.Select(n => long.Parse(n["AST-".Length..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        Assert.Equal(Enumerable.Range(1, 24).Select(i => start + i).ToList(), values);
    }

    [Fact] // PLT-36 AC7: B's list values, fields and sequences are 404 to A's administrator, and A's changes never alter B
    public async Task PLT36_AC7_GivenOrganizationBValues_WhenAdminARequests_Then404AndUnchanged()
    {
        var a = await R2.OrgAsync(fx, "cfg-iso-a");
        var b = await R2.OrgAsync(fx, "cfg-iso-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var listsB = await R2.OkArrayAsync(await adminB.GetAsync("/api/v1/config/lists"));
        var valueB = Value(List(listsB, "Retirement reason"), "sold");
        var seqB = (await R2.OkArrayAsync(await adminB.GetAsync("/api/v1/config/numbering")))[0]!.AsObject();
        var fieldB = await Ok(await adminB.PostAsync("/api/v1/config/custom-fields", new { appliesTo = "asset", label = "B only", dataKind = "text", required = false, note = "B" }));

        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PutAsync($"/api/v1/config/values/{(string)valueB["id"]!}", new { code = "sold", label = "Hijack", sortOrder = 1, rowVersion = (int)valueB["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PostAsync($"/api/v1/config/values/{(string)valueB["id"]!}/deactivate", new { note = "x" }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PostAsync($"/api/v1/config/lists/{(string)List(listsB, "Retirement reason")["id"]!}/values", new { code = "x", label = "x" }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PutAsync($"/api/v1/config/numbering/{(string)seqB["id"]!}", new { prefix = "X", digits = 3, restartRule = "never", rowVersion = (int)seqB["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PostAsync($"/api/v1/config/custom-fields/{(string)fieldB["id"]!}/deactivate", new { note = "x" }));
        Assert.DoesNotContain(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/config/custom-fields")), f => (string?)f!["id"] == (string?)fieldB["id"]);

        // A's own change never alters B (negative control: A's value did change)
        var valueA = Value(List(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/config/lists")), "Retirement reason"), "sold");
        await Ok(await adminA.PutAsync($"/api/v1/config/values/{(string)valueA["id"]!}", new { code = "sold", label = "Sold on", sortOrder = 30, rowVersion = (int)valueA["rowVersion"]!, note = "A" }));
        Assert.Equal("Sold", (string?)Value(List(await R2.OkArrayAsync(await adminB.GetAsync("/api/v1/config/lists")), "Retirement reason"), "sold")["label"]);
        Assert.Equal("Sold on", (string?)Value(List(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/config/lists")), "Retirement reason"), "sold")["label"]);
        // a technician is refused the configuration API
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(a)).GetAsync("/api/v1/config/lists"));
    }
}
