using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1f (QA, red first; fork F629, retires the frontend hand copy F630): the layout in force of a pack record type is answered by the
/// API. Today GET /pack-records/types builds fields from rules.record_type.fields_schema only (PackRecordFields.Shape), and the Run 12 shipped
/// types have none (F571): their structure lives in rules.record_type.layouts. Synthetic data only; fixed 2027 dates on the R9Clk mutable clock.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// LV1. Every item of GET /pack-records/types carries <c>layout</c>: the layout of the type in force (the version a record created now at the
///      caller's site would get; in every case here it equals rules.record_type.current_layout_version), or null (or absent) for a type with no
///      layouts. The existing <c>fields</c> and <c>statuses</c> stay as they are (a fields_schema type answers exactly what it answered before).
/// LV2. GET /pack-records/{id} carries <c>layout</c>: the layout of the record's OWN layoutVersion (never the newer one in force).
/// LV3. The layout object is the stored layout element with its keys in camelCase (layoutVersion, fields[{code, label, kind, required,
///      requiredAt, maxLength, scale, choices, default, notRequiredWhen}], entryKinds[{code, label, fields, statuses[{code, closing, transitions}],
///      uniqueField, postLock, minCountAtCertify, duplicateMessage}], statuses[{code, label, closing, requiresVerb}], lockOnSigning, slotSigners,
///      distinctFields, warningRules, restrictToTemplates, starter, starterLabel, effectiveFrom, citation). Keys that are DATA (field codes inside
///      notRequiredWhen and warningRules[].match, slot numbers inside slotSigners) are compared without regard to case or underscores. The
///      loader's bookkeeping keys (record_type_code, content_version, pack_content_version_id) need not be answered. A null stored value may
///      be answered as an absent key. Extra keys (e.g. a derived <c>required</c>) are allowed.
/// LV4. PEN-32: a field hidden from the caller (app.visibility_rule, field hide) is absent from layout.fields exactly as it is absent from
///      fields today, on both reads; another viewer still sees it.
/// LV5. A type switched on only in organization A is not listed for organization B, and B gets the unknown-id 404 for A's record.
/// </summary>
public sealed class R1LayoutViewTests(TestDatabase fx)
{
    private static readonly string[] Bookkeeping = ["recordtypecode", "contentversion", "packcontentversionid"];

    // ------------------------------------------------------------------------------------------- reads and comparison

    private static async Task<JsonObject> TypeAsync(ApiClient c, string code)
    {
        var t = (await R9Calc.ListAsync(c, R2Pack.PackTypes)).FirstOrDefault(i => R9Calc.S(i, "code") == code);
        Assert.True(t is not null, $"GET /pack-records/types lists {code}");
        return t!;
    }

    private static JsonObject LayoutOf(JsonObject item, string what)
    {
        var l = item["layout"] as JsonObject;
        Assert.True(l is not null, $"{what} carries a layout object (F629, LV1/LV2): {item.ToJsonString()}");
        return l!;
    }

    private Task<string> StoredLayoutAsync(string typeCode, int? version = null) =>
        OwnerAsync<string>(fx, """
            SELECT l::text FROM rules.record_type t, jsonb_array_elements(t.layouts) l
            WHERE t.code = @c AND (l->>'layout_version')::int = coalesce(@v::int, t.current_layout_version)
            """, ("c", typeCode), ("v", (object?)version ?? DBNull.Value));

    private Task<int> CurrentLayoutVersionAsync(string typeCode) =>
        OwnerAsync<int>(fx, "SELECT current_layout_version FROM rules.record_type WHERE code = @c", ("c", typeCode));

    private static string Norm(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>LV3: every stored key and value is answered (keys compared without case and underscores; a stored null may be absent).</summary>
    private static void Covers(JsonNode? stored, JsonNode? answered, string path, List<string> problems)
    {
        switch (stored)
        {
            case null:
                if (answered is not null && !(answered is JsonValue av && av.GetValueKind() == System.Text.Json.JsonValueKind.Null))
                    problems.Add($"{path}: stored null, answered {answered.ToJsonString()}");
                return;
            case JsonObject so:
                if (answered is not JsonObject ao)
                {
                    problems.Add($"{path}: stored an object, answered {answered?.ToJsonString() ?? "nothing"}");
                    return;
                }

                var byNorm = ao.ToDictionary(kv => Norm(kv.Key), kv => kv.Value);
                foreach (var (k, v) in so)
                {
                    if (path == "layout" && Bookkeeping.Contains(Norm(k))) continue;
                    if (!byNorm.TryGetValue(Norm(k), out var a))
                    {
                        if (v is null || (v is JsonValue nv && nv.GetValueKind() == System.Text.Json.JsonValueKind.Null)) continue;
                        problems.Add($"{path}.{k}: missing from the answer");
                        continue;
                    }

                    Covers(v, a, $"{path}.{k}", problems);
                }

                return;
            case JsonArray sa:
                if (answered is not JsonArray aa || aa.Count != sa.Count)
                {
                    problems.Add($"{path}: stored {sa.Count} items, answered {answered?.ToJsonString() ?? "nothing"}");
                    return;
                }

                for (var i = 0; i < sa.Count; i++) Covers(sa[i], aa[i], $"{path}[{i}]", problems);
                return;
            default:
                if (!JsonNode.DeepEquals(stored, answered)) problems.Add($"{path}: stored {stored.ToJsonString()}, answered {answered?.ToJsonString() ?? "nothing"}");
                return;
        }
    }

    private static void SameLayout(string storedText, JsonObject answered, string what)
    {
        var stored = JsonNode.Parse(storedText);
        var problems = new List<string>();
        Covers(stored, answered, "layout", problems);
        Assert.True(problems.Count == 0, $"{what}: the answered layout is the stored one (LV3):\n{string.Join("\n", problems)}\nanswered: {answered.ToJsonString()}");
    }

    private static int VersionOf(JsonObject layout) =>
        layout["layoutVersion"] is JsonValue v ? v.GetValue<int>() : throw new Xunit.Sdk.XunitException($"layout.layoutVersion (camelCase) is answered: {layout.ToJsonString()}");

    private static string[] FieldCodes(JsonObject layout) =>
        layout["fields"] is JsonArray a ? [.. a.OfType<JsonObject>().Select(f => (string)f["code"]!)] : [];

    private static JsonObject FieldOf(JsonObject layout, string code) =>
        (layout["fields"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(f => (string?)f["code"] == code)
        ?? throw new Xunit.Sdk.XunitException($"layout field {code} is answered: {layout.ToJsonString()}");

    private async Task<(R9Calc.Ctx X, R2Pack.Person Clerk)> FixturePackOnAsync(string pack, string key)
    {
        var x = await OrgAsync(fx, "r1f-" + key, Now);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, await PackIdAsync(fx, pack), "on", null, "Plant 1 tracks energy control exceptions (QA)"), "switch the fixture family on");
        return (x, await R2Pack.ClerkAsync(fx, x, "Dana", [x.South]));
    }

    // ------------------------------------------------------------------------------------------- the shipped Safety types

    [Fact] // F629 LV1, LV3: with the shipped energy control pack on at Plant 1, GET /pack-records/types answers for energy_control_procedure and energy_exception the layout in force, equal to the stored jsonb (camelCase keys)
    public async Task F629_GivenShippedPackOn_WhenTypesRead_ThenEachShippedTypeAnswersTheStoredLayoutInForce()
    {
        var x = await OrgAsync(fx, "r1f-shipped", R12Proc.Mar1);
        await R12Rec.ShippedOnAsync(fx, x);

        foreach (var code in new[] { R12Proc.Kind, "energy_exception" })
        {
            var item = await TypeAsync(x.AdminA, code);
            var layout = LayoutOf(item, $"types item {code}");
            var current = await CurrentLayoutVersionAsync(code);
            Assert.Equal(current, VersionOf(layout));
            SameLayout(await StoredLayoutAsync(code), layout, $"types item {code}");
        }

        // camelCase pins the frontend reads (LV3)
        var proc = LayoutOf(await TypeAsync(x.AdminA, R12Proc.Kind), "procedure type");
        Assert.True(proc["entryKinds"] is JsonArray { Count: > 0 }, "entryKinds (camelCase) with the energy_source and isolation_point kinds: " + proc.ToJsonString());
        Assert.Equal(["energy_source", "isolation_point"], (proc["entryKinds"] as JsonArray)!.OfType<JsonObject>().Select(k => (string)k["code"]!).Order(StringComparer.Ordinal));
        var point = (proc["entryKinds"] as JsonArray)!.OfType<JsonObject>().Single(k => (string?)k["code"] == "isolation_point");
        Assert.Equal("code", (string?)point["uniqueField"]);
        Assert.True(point["statuses"] is JsonArray, "entry kind statuses with transitions: " + point.ToJsonString());
        var shutdown = FieldOf(proc, "shutdown_steps");
        Assert.Equal("certify", (string?)shutdown["requiredAt"]);
        Assert.Equal(4000, (int?)shutdown["maxLength"]);
        Assert.True(shutdown["notRequiredWhen"] is JsonObject, "notRequiredWhen (camelCase): " + shutdown.ToJsonString());

        var exc = LayoutOf(await TypeAsync(x.AdminA, "energy_exception"), "exception type");
        Assert.True((bool?)exc["lockOnSigning"] == true, "lockOnSigning (camelCase): " + exc.ToJsonString());
        Assert.True(exc["slotSigners"] is JsonObject, "slotSigners: " + exc.ToJsonString());
        Assert.True(exc["distinctFields"] is JsonArray, "distinctFields: " + exc.ToJsonString());
        Assert.True(exc["warningRules"] is JsonArray, "warningRules: " + exc.ToJsonString());
        Assert.True(exc["statuses"] is JsonArray s && s.OfType<JsonObject>().Any(st => (string?)st["code"] == "locked"),
            "the layout's statuses include the closing status locked added at load (F501): " + exc.ToJsonString());
    }

    [Fact] // F629 LV2: an energy_exception record created through the API answers on GET /pack-records/{id} the layout of its own layoutVersion, equal to the stored jsonb
    public async Task F629_GivenShippedExceptionRecord_WhenRead_ThenItAnswersItsOwnLayout()
    {
        var x = await OrgAsync(fx, "r1f-shipped-rec", R12Proc.Mar1);
        await R12Rec.ShippedOnAsync(fx, x);
        var made = await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody("energy_exception", x.South, "EXC-0101",
            new Dictionary<string, object?> { ["summary"] = "Single source of energy, cord and plug (QA)" }), "create EXC-0101");
        var view = await R2Pack.GetAsync(x.AdminA, R9Calc.Id(made));
        var own = (int)R7.P(view, "layout_version")!.AsValue().GetValue<long>();
        var layout = LayoutOf(view, "GET exception record");
        Assert.Equal(own, VersionOf(layout));
        SameLayout(await StoredLayoutAsync("energy_exception", own), layout, "GET exception record");
    }

    // ------------------------------------------------------------------------------------------- each record keeps its own layout (R1b fixtures)

    [Fact] // F629 LV1, LV2 (SAF-14 AC1 shape): EXC-0001 made under layout 1 still answers layout 1 after layout 2 is loaded and in force; EXC-0002 made under layout 2 answers layout 2; the types view answers 1 then 2
    public async Task F629_GivenLayoutOneThenTwo_WhenRecordsRead_ThenEachAnswersTheLayoutOfItsOwnVersion()
    {
        var pack = NewCode();
        Now = Utc(2027, 2, 1, 15);
        await LoadedAsync("layouts_v1.pack.json", pack);
        var (x, clerk) = await FixturePackOnAsync(pack, "v1v2");

        Now = Utc(2027, 2, 10, 15);
        var exc1 = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, x.South, "EXC-0001"), "create EXC-0001"));
        var typeV1 = LayoutOf(await TypeAsync(clerk.Client, Rt(pack)), "types item under layout 1");
        Assert.Equal(1, VersionOf(typeV1));
        SameLayout(await StoredLayoutAsync(Rt(pack), 1), typeV1, "types item under layout 1");

        Now = Utc(2027, 3, 5, 15); // layout 2 is effective 2027-03-01: loaded on a date it is in force, so current_layout_version moves to 2
        await LoadedAsync("layouts_v2.pack.json", pack);
        Assert.Equal(2, await CurrentLayoutVersionAsync(Rt(pack)));
        var exc2Fields = new Dictionary<string, object?> { ["summary"] = "Single source, locked at the main disconnect (QA)", ["note"] = "Reviewed with the press lead" };
        var exc2 = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, x.South, "EXC-0002", exc2Fields), "create EXC-0002 with note"));

        var l1 = LayoutOf(await R2Pack.GetAsync(clerk.Client, exc1), "GET EXC-0001");
        Assert.Equal(1, VersionOf(l1));
        Assert.DoesNotContain("note", FieldCodes(l1));
        SameLayout(await StoredLayoutAsync(Rt(pack), 1), l1, "GET EXC-0001 (layout 1)");

        var l2 = LayoutOf(await R2Pack.GetAsync(clerk.Client, exc2), "GET EXC-0002");
        Assert.Equal(2, VersionOf(l2));
        Assert.Contains("note", FieldCodes(l2));
        SameLayout(await StoredLayoutAsync(Rt(pack), 2), l2, "GET EXC-0002 (layout 2)");

        var typeV2 = LayoutOf(await TypeAsync(clerk.Client, Rt(pack)), "types item under layout 2");
        Assert.Equal(2, VersionOf(typeV2));
        SameLayout(await StoredLayoutAsync(Rt(pack), 2), typeV2, "types item under layout 2");
    }

    // ------------------------------------------------------------------------------------------- a fields_schema type is unchanged

    [Fact] // F629 LV1 (control): a Run 9 type with fields_schema and no layouts answers the same fields as before (built from fields_schema) and no layout
    public async Task F629_GivenRun9FieldsSchemaType_WhenTypesRead_ThenFieldsUnchangedAndNoLayout()
    {
        const string code = "test_pack_corrective_action";
        var x = await R2Pack.OrgAsync(fx, "r1f-run9");
        Assert.Equal(0L, await OwnerAsync<long>(fx, "SELECT count(*) FROM rules.record_type WHERE code = @c AND layouts IS NOT NULL", ("c", code)));
        var schema = (JsonNode.Parse(await OwnerAsync<string>(fx, "SELECT fields_schema::text FROM rules.record_type WHERE code = @c", ("c", code))) as JsonArray)!;
        var item = await TypeAsync(x.AdminA, code);
        Assert.True(item["layout"] is null, "a type without layouts answers layout null or absent: " + item.ToJsonString());
        var fields = (item["fields"] as JsonArray)!.OfType<JsonObject>().ToArray();
        Assert.Equal(schema.Count, fields.Length);
        for (var i = 0; i < schema.Count; i++)
        {
            var s = schema[i]!.AsObject();
            var f = fields[i];
            Assert.Equal((string)s["code"]!, (string?)f["code"]);
            Assert.Equal((string?)s["label"] ?? (string)s["code"]!, (string?)f["label"]);
            Assert.Equal((string?)s["kind"] ?? "text", (string?)f["kind"]);
            Assert.Equal((bool?)s["required"] ?? false, (bool?)f["required"] ?? false);
            Assert.Equal((int?)s["max_length"], (int?)f["maxLength"]);
            Assert.Equal((int?)s["scale"], (int?)f["scale"]);
        }
    }

    // ------------------------------------------------------------------------------------------- PEN-32 hidden fields

    [Fact] // F629 LV4 (PEN-32-AC3): field c1 of the fixture type hidden from role Technician records: absent from the technician's types layout and record layout (as from fields); the administrator still sees it
    public async Task F629_GivenFieldHiddenFromRole_WhenLayoutRead_ThenHiddenFieldAbsentForThatRoleOnly()
    {
        var pack = NewCode();
        Now = Utc(2027, 2, 1, 15);
        await LoadedAsync("layouts_v1.pack.json", pack);
        var (x, _) = await FixturePackOnAsync(pack, "hidden");
        Now = Utc(2027, 2, 10, 15);
        var techRole = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(x.AdminA, "Technician records", "pack_records.view");
        var tech = await R2Pack.PersonAsync(fx, x, techRole, "Theo", x.South);
        await R4P.RuleOkAsync(x.AdminA, "field", Rt(pack), "c1", techRole, "hide");
        var record = R9Calc.Id(await R2Pack.CreateOkAsync(x.AdminA, ExceptionBody(pack, x.South, "EXC-0003",
            new Dictionary<string, object?> { ["summary"] = "Single source (QA)", ["c1"] = "true" }), "create EXC-0003"));

        var techType = await TypeAsync(tech.Client, Rt(pack));
        Assert.DoesNotContain(((techType["fields"] as JsonArray) ?? []).OfType<JsonObject>(), f => (string?)f["code"] == "c1"); // today's rule (control)
        Assert.Equal(["summary"], FieldCodes(LayoutOf(techType, "technician's types item")));
        Assert.Equal(["summary"], FieldCodes(LayoutOf(await R2Pack.GetAsync(tech.Client, record), "technician's GET record")));

        // NC: the administrator is not named by the rule and sees c1 in both layouts
        Assert.Equal(["summary", "c1"], FieldCodes(LayoutOf(await TypeAsync(x.AdminA, Rt(pack)), "administrator's types item")));
        Assert.Equal(["summary", "c1"], FieldCodes(LayoutOf(await R2Pack.GetAsync(x.AdminA, record), "administrator's GET record")));
    }

    [Fact] // F629 LV4 (PEN-32 on a layouts-only type): a field hide rule naming c1 of the shipped energy_exception (no fields_schema, F571) is accepted 201; c1 is then absent from the technician's types layout, record layout and record fields, present for the administrator; NC: an unknown field code is still refused 422 visibility_rule_invalid
    public async Task F629_GivenShippedLayoutsOnlyType_WhenFieldHideRuleSaved_ThenAcceptedAndFieldHiddenFromThatRoleOnly()
    {
        const string type = "energy_exception";
        var x = await OrgAsync(fx, "r1f-hide-shipped", R12Proc.Mar1);
        await R12Rec.ShippedOnAsync(fx, x);
        Assert.Equal(0L, await OwnerAsync<long>(fx, "SELECT count(*) FROM rules.record_type WHERE code = @c AND fields_schema IS NOT NULL", ("c", type))); // layouts only
        var techRole = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(x.AdminA, "Technician records", "pack_records.view");
        var tech = await R2Pack.PersonAsync(fx, x, techRole, "Theo", x.South);

        // NC (control): an unknown field code of the type is still refused
        await R9Calc.RefusedAsync(await R4P.RuleAsync(x.AdminA, "field", type, "no_such_field", techRole, "hide"), 422, "visibility_rule_invalid", "no_such_field",
            "hide rule naming an unknown field");

        var saved = await R4P.RuleAsync(x.AdminA, "field", type, "c1", techRole, "hide");
        Assert.True((int)saved.StatusCode == 201, $"a hide rule naming c1, a field of the layout of {type}, is accepted 201: {(int)saved.StatusCode} {await saved.Content.ReadAsStringAsync()}");

        var record = R9Calc.Id(await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody(type, x.South, "EXC-0301",
            new Dictionary<string, object?> { ["summary"] = "Single source, cord and plug (QA)", ["c1"] = "true" }), "create EXC-0301"));

        var techView = await R2Pack.GetAsync(tech.Client, record);
        Assert.False((techView["fields"] as JsonObject)?.ContainsKey("c1") ?? false, "c1 is absent from the technician's record fields: " + techView.ToJsonString());
        Assert.DoesNotContain("c1", FieldCodes(LayoutOf(techView, "technician's GET record")));
        Assert.DoesNotContain("c1", FieldCodes(LayoutOf(await TypeAsync(tech.Client, type), "technician's types item")));

        var adminView = await R2Pack.GetAsync(x.AdminA, record);
        Assert.Equal("true", R2Pack.Field(adminView, "c1"));
        Assert.Contains("c1", FieldCodes(LayoutOf(adminView, "administrator's GET record")));
        Assert.Contains("c1", FieldCodes(LayoutOf(await TypeAsync(x.AdminA, type), "administrator's types item")));
    }

    // ------------------------------------------------------------------------------------------- cross-organization

    [Fact] // F629 LV5 (A1 cross-org): the shipped pack on only in organization A: A's types carry the layout; B's types list neither shipped type and B gets the unknown-id 404 for A's record
    public async Task F629_GivenPackOnInOrgAOnly_WhenOrgBReadsTypes_ThenShippedTypesAndLayoutsAreNotListed()
    {
        var a = await OrgAsync(fx, "r1f-xa", R12Proc.Mar1);
        await R12Rec.ShippedOnAsync(fx, a);
        var b = await OrgAsync(fx, "r1f-xb", R12Proc.Mar1);
        var record = R9Calc.Id(await R2Pack.CreateOkAsync(a.AdminA, R2Pack.RecordBody("energy_exception", a.South, "EXC-0201",
            new Dictionary<string, object?> { ["summary"] = "Organization A only (QA)" }), "create EXC-0201 in A"));
        LayoutOf(await TypeAsync(a.AdminA, "energy_exception"), "A's types item"); // the feature exists for A, so B's absence is not vacuous

        var bTypes = await R9Calc.ListAsync(b.AdminA, R2Pack.PackTypes);
        Assert.DoesNotContain(bTypes, t => R9Calc.S(t, "code") is R12Proc.Kind or "energy_exception");
        Assert.DoesNotContain(bTypes, t => t["layout"] is JsonObject l && l.ToJsonString().Contains("\"decider\"", StringComparison.Ordinal)); // no layout of A's types leaks
        await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{R2Pack.PackRecords}/{record}"), "B reads A's record");
    }
}
