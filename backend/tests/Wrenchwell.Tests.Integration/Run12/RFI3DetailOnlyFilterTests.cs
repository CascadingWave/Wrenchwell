using System.Net;
using System.Text;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 3 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 3 (LOW-MEDIUM Confirmed). The list
/// field/value filter of GET /pack-records accepts a layout detail_only field (an exact-match oracle on free text the list never shows, with no
/// records.packrecord.viewed row). Finding while grounding (reported): the filter reads the type's fields_schema only, so on the shipped
/// safety_incident (layout fields, no fields_schema) EVERY field - detail_only or not - already answers 422 unknown_field; the oracle exists for
/// a type whose detail_only field is also in fields_schema. The red test therefore uses a QA fixture pack (loaded by the test, disclosed):
/// type &lt;code&gt;_note with fields_schema summary, note and a layout v1 in which note is detail_only. QA contract:
/// I3a. GET /pack-records?type=&lt;fixture&gt;&amp;field=note&amp;value=&lt;the exact text&gt; answers 422 unknown_field with the same body (field name
///      masked) as a field that does not exist; a wrong value the same (no value oracle) (red: today 200 with the record).
/// I3b. Sibling paths: summary (not detail_only) still filters (200, the record listed) (guard); the shipped safety_incident's detail_only
///      fields answer the unknown-field 422 (guard, the finding above).
/// I3c. Cross-organization: Bravo's administrator filtering the fixture type by note with Alpha's text never gets Alpha's record (guard).
/// </summary>
public sealed class RFI3DetailOnlyFilterTests(TestDatabase fx)
{
    private const string Secret = "Night shift saw the guard removed (QA29)";

    private static string Filter(string type, string field, string value) =>
        $"{R12R6.PackRecords}?type={type}&field={Uri.EscapeDataString(field)}&value={Uri.EscapeDataString(value)}";

    private static string Manifest(string pack) => $$"""
        {
          "pack": { "code": "{{pack}}", "name": "QA detail_only filter fixture ({{pack}})", "version": "1.0.0" },
          "content": {
            "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01",
            "summary": "QA29 detail_only list filter fixture",
            "record_types": [ { "code": "{{pack}}_note", "name": "Note (QA {{pack}})", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "{{pack}}", "signature_level": "simple",
              "fields_schema": [ { "code": "summary", "label": "Summary", "kind": "text", "required": true, "max_length": 200 },
                                 { "code": "note", "label": "Note", "kind": "text", "required": false, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": "none stated" } ],
            "record_layouts": [ { "record_type_code": "{{pack}}_note", "layout_version": 1, "citation": "none stated",
              "fields": [ { "code": "summary", "label": "Summary", "kind": "text", "max_length": 200, "required": true },
                          { "code": "note", "label": "Note", "kind": "text", "max_length": 500, "detail_only": true } ],
              "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ],
              "lock_on_signing": false } ]
          }
        }
        """;

    /// <summary>The fixture pack loaded and switched on at <paramref name="site"/> of <paramref name="x"/>; its record type code.</summary>
    private static async Task<string> FixtureOnAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string pack)
    {
        var dir = R12Pack.NewFolder("qa29-rfi3");
        await File.WriteAllBytesAsync(System.IO.Path.Combine(dir, pack + ".pack.json"), new UTF8Encoding(false).GetBytes(Manifest(pack)));
        var report = await R12Pack.Loader().LoadFolderAsync(dir);
        var f = Assert.Single(report.Files);
        Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "set-up: the fixture loads: " + R12Pack.Show(f));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, await R12Pack.PackIdAsync(fx, pack), "on", site, "QA29 fixture in use"), "fixture on");
        return pack + "_note";
    }

    private async Task<(R9Calc.Ctx X, string Type, Guid Rec, ApiClient Reader)> SetupAsync(string key, string? pack = null)
    {
        var x = await R12Pack.OrgAsync(fx, "rfi3" + key, R12R6.SwitchOn);
        pack ??= R12Pack.NewCode();
        var type = await FixtureOnAsync(fx, x, x.South, pack);
        var reader = await R4P.PersonAsync(fx, x, "Rhea", [x.South], "pack_records.view");
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(x.AdminA, R2Pack.RecordBody(type, x.South, "QA note " + Hex(4),
            new Dictionary<string, object?> { ["summary"] = "Guard check", ["note"] = Secret })), "administrator A writes the note"));
        return (x, type, rec, reader.Client);
    }

    // ================================================================================= I3a (red)

    [Fact] // I3a (red): Rhea filters the fixture type by the detail_only field note with the exact text, and with a wrong text -> each the unknown-field 422 body (name masked), never 200
    public async Task I3_GivenDetailOnlyField_WhenListFiltered_Then422LikeUnknownField()
    {
        var (_, type, _, reader) = await SetupAsync("a");
        var unknown = await R4P.MaskedBodyAsync(await reader.GetAsync(Filter(type, "no_such_field", Secret)), 422, "no_such_field", "unknown field filter");
        Assert.Contains(R4P.UnknownField, unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await R4P.MaskedBodyAsync(await reader.GetAsync(Filter(type, "note", Secret)), 422, "note", "I3a: the detail_only field, exact text"));
        Assert.Equal(unknown, await R4P.MaskedBodyAsync(await reader.GetAsync(Filter(type, "note", "other text " + Hex(4))), 422, "note", "I3a: the detail_only field, another text"));
    }

    // ================================================================================= I3b sibling (guards)

    [Fact] // I3b (guard): Rhea filters by summary (not detail_only) -> 200 with the record; the list row omits note (K-PRV2)
    public async Task I3_Sibling_GivenListedField_WhenFiltered_ThenStillFilters()
    {
        var (_, type, rec, reader) = await SetupAsync("g");
        var rows = await R9Calc.ListAsync(reader, Filter(type, "summary", "Guard check"));
        var row = Assert.Single(rows, r => R9Calc.Id(r) == rec);
        Assert.DoesNotContain(Secret, row.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // I3b (guard, the grounding finding): on the shipped safety_incident the detail_only what_happened filter is the unknown-field 422 like a field that does not exist
    public async Task I3_Sibling_GivenShippedIncidentDetailOnly_WhenFiltered_Then422LikeUnknown()
    {
        var w = await R12R6.WorldAsync(fx, "rfi3i");
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        Now = R6Inc.Created;
        await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var unknown = await R4P.MaskedBodyAsync(await lee.Client.GetAsync(Filter(R12R6.Incident, "no_such_field", R6Inc.WhatHappened)), 422, "no_such_field", "unknown field");
        Assert.Equal(unknown, await R4P.MaskedBodyAsync(await lee.Client.GetAsync(Filter(R12R6.Incident, "what_happened", R6Inc.WhatHappened)), 422, "what_happened", "what_happened"));
    }

    // ================================================================================= I3c cross-organization (guard)

    [Fact] // I3c cross-org: Bravo (the same fixture pack on) filters by note with Alpha's exact text -> never Alpha's record
    public async Task I3_CrossOrg_GivenBravo_WhenFilteringByAlphaText_ThenNoAlphaRow()
    {
        var pack = R12Pack.NewCode();
        var (_, type, rec, _) = await SetupAsync("x", pack);
        var bravo = await R12Pack.OrgAsync(fx, "rfi3xb", Now);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(bravo.AdminA, await R12Pack.PackIdAsync(fx, pack), "on", bravo.South, "QA29 fixture in use"), "fixture on in Bravo");
        var res = await bravo.AdminA.GetAsync(Filter(type, "note", Secret));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity, $"Bravo's filter: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(rec.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }
}
