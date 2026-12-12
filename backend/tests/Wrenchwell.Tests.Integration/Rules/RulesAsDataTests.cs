using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Rules;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Rules;

/// <summary>
/// PLT-37 rules as data (round R2). Pack content files are written by the tests under dev_scratch\qa\packs\&lt;case&gt;
/// and loaded with PackLoader.LoadFolderAsync (as ww_owner, exactly like the Tools "packs" command).
/// </summary>
public sealed class RulesAsDataTests(TestDatabase fx)
{
    private const string IntervalSet = "qa.intervals";
    private const string OverridableSet = "qa.overridable";

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static string PackFolder(string name)
    {
        var dir = Path.Combine(TestEnvironment.QaScratch, "packs", name);
        if (Directory.Exists(dir))
        {
            foreach (var f in Directory.GetFiles(dir, "*.pack.json")) File.Delete(f);
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    private const string BasePack = """
        {
          "pack": { "code": "qa_base", "name": "QA base pack", "version": "1.0.0" },
          "content": {
            "version": "2026.1", "citation": "QA Regulation 1 (2026)", "effectiveFrom": "2026-01-01", "releasedOn": "2026-01-01",
            "summary": "QA intervals in two versions plus an overridable set",
            "ruleSets": [
              { "name": "qa.intervals", "version": 1, "citation": "QA Reg 1.1 (2026 edition)", "effectiveFrom": "2026-01-01", "effectiveTo": "2026-07-01",
                "values": [ { "key": "pm.max_interval", "kind": "number", "value": 10, "unit": "days", "citation": "QA Reg 1.1(a)" } ] },
              { "name": "qa.intervals", "version": 2, "citation": "QA Reg 1.1 (amended)", "effectiveFrom": "2026-07-01",
                "values": [ { "key": "pm.max_interval", "kind": "number", "value": 14, "unit": "days", "citation": "QA Reg 1.1(a) as amended" } ] },
              { "name": "qa.overridable", "version": 1, "citation": "QA default policy", "effectiveFrom": "2026-01-01",
                "values": [ { "key": "limit", "kind": "number", "value": 5, "unit": "units", "citation": "QA default policy 3" } ] }
            ]
          }
        }
        """;

    private static readonly SemaphoreSlim BaseGate = new(1, 1);
    private static bool _baseLoaded;

    private async Task EnsureBasePackAsync()
    {
        await BaseGate.WaitAsync();
        try
        {
            if (_baseLoaded) return;
            var dir = PackFolder("base");
            await File.WriteAllTextAsync(Path.Combine(dir, "qa_base.pack.json"), BasePack);
            var result = await PackLoader.LoadFolderAsync(fx.Db, dir);
            Assert.Empty(result.Refused);
            Assert.Equal(["qa_base 2026.1"], result.Loaded);
            _baseLoaded = true;
        }
        finally
        {
            BaseGate.Release();
        }
    }

    private static string Lookup(string set, string key, string asOf) => $"/api/v1/rules/lookup?set={set}&key={key}&asOf={asOf}";

    // ---------------------------------------------------------------- AC1

    [Fact] // PLT-37 AC1: two versions with different effective dates return the value effective on each as-of date, with unit and citation
    public async Task PLT37_AC1_GivenTwoPackVersions_WhenLookingUpByAsOfDate_ThenValueUnitCitationOfThatVersion()
    {
        await EnsureBasePackAsync();
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);

        var march = await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-03-01")));
        Assert.Equal(10m, (decimal)march["number"]!);
        Assert.Equal("days", (string?)march["unit"]);
        Assert.Equal("QA Reg 1.1(a)", (string?)march["citation"]);
        Assert.Equal(1, (int)march["setVersion"]!);
        Assert.Equal("2026-03-01", (string?)march["asOf"]);

        var august = await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-08-01")));
        Assert.Equal(14m, (decimal)august["number"]!);
        Assert.Equal("days", (string?)august["unit"]);
        Assert.Equal("QA Reg 1.1(a) as amended", (string?)august["citation"]);
        Assert.Equal(2, (int)august["setVersion"]!);

        // boundary: the switch date belongs to the new version; the day before to the old one; before any version: 404
        Assert.Equal(14m, (decimal)(await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-07-01"))))["number"]!);
        Assert.Equal(10m, (decimal)(await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-06-30"))))["number"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2025-12-31")));

        // the version list shows both versions with their effective dates
        var versions = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/rules/sets/{IntervalSet}"));
        Assert.Equal(["2026-01-01|2026-07-01", "2026-07-01|"],
            versions.OrderBy(v => (int)v!["version"]!).Select(v => $"{(string?)v!["effectiveFrom"]}|{(string?)v["effectiveTo"]}").ToArray());
    }

    /// <summary>PLT-37 AC1 as written: the lookup itself returns the effective dates of the value it answered with.</summary>
    [Fact]
    public async Task PLT37_AC1_GivenLookup_WhenAnswered_ThenEffectiveDatesIncluded()
    {
        await EnsureBasePackAsync();
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var march = await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-03-01")));
        Assert.Equal("2026-01-01", (string?)march["effectiveFrom"]);
        Assert.Equal("2026-07-01", (string?)march["effectiveTo"]);
    }

    // ---------------------------------------------------------------- AC2 + AC6

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static object Draft(string effectiveFrom, decimal value, string citation) => new
    {
        name = OverridableSet,
        effectiveFrom,
        sourceCitation = citation,
        values = new[] { new { key = "limit", number = (decimal?)value, @bool = (bool?)null, text = (string?)null, date = (string?)null, json = (string?)null, unit = "units", citation = citation + " s.1" } },
    };

    /// <summary>
    /// PLT-37 AC6 + AC2: the creator cannot approve their own draft (403); another administrator can. An approved
    /// version refuses an UPDATE of a value-bearing column (WW001); approving a newer draft supersedes the older one
    /// from the new effective date without changing its values or citation.
    /// </summary>
    [Fact]
    public async Task PLT37_AC2_AC6_GivenOrgDrafts_WhenApprovedAndEdited_ThenCreatorRefusedApprovedImmutableAndSuperseded()
    {
        await EnsureBasePackAsync();
        var o = await R2.OrgAsync(fx, "rules");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        // organization versions start on the business date or later (R6f finding 5, D84: no back-dating)
        var t0 = await fx.TodayAsync(org);
        var (d1, d2, d3) = (Day(t0), Day(t0.AddDays(30)), Day(t0.AddDays(60)));

        var v1 = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft(d1, 7m, "Org policy QA-1"))))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/rules/versions/{v1}/approve", null)); // AC6
        Assert.Equal("draft", await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @id", ("id", v1))));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/rules/versions/{v1}/approve", null));
        Assert.Equal(7m, (decimal)(await Ok(await admin.GetAsync(Lookup(OverridableSet, "limit", Day(t0.AddDays(10))))))["number"]!); // the org version wins over the pack default

        // AC2: an approved version is immutable (value-bearing columns), as the application role
        foreach (var sql in new[]
                 {
                     "UPDATE rules.rule_set SET source_citation = 'edited', row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET effective_from = DATE '2025-01-01', row_version = row_version + 1 WHERE id = @id",
                     "UPDATE rules.rule_set SET status = 'draft', row_version = row_version + 1 WHERE id = @id",
                 })
        {
            var ex = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, sql, ("id", v1)));
            Assert.Equal("WW001", ex.SqlState);
        }

        // approving a newer version supersedes v1 from the new date without changing v1's content
        var v2 = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft(d2, 9m, "Org policy QA-2"))))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/rules/versions/{v2}/approve", null));
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT s.version, s.status, s.source_citation, s.effective_from::text, coalesce(s.effective_to::text, ''), trim_scale(v.value_number)::text FROM rules.rule_set s JOIN rules.rule_value v ON v.rule_set_id = s.id WHERE s.org_id = @o AND s.name = @n ORDER BY s.version",
            ("o", org), ("n", OverridableSet)));
        Assert.Equal(2, rows.Count);
        Assert.StartsWith("1|superseded|Org policy QA-1|", rows[0], StringComparison.Ordinal);
        Assert.EndsWith($"|{d2}|7", rows[0], StringComparison.Ordinal);
        Assert.StartsWith("2|approved|Org policy QA-2|", rows[1], StringComparison.Ordinal);
        Assert.EndsWith("|9", rows[1], StringComparison.Ordinal);
        Assert.Equal(9m, (decimal)(await Ok(await admin.GetAsync(Lookup(OverridableSet, "limit", Day(t0.AddDays(40))))))["number"]!);

        // a superseded version is still immutable
        var ex2 = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, "UPDATE rules.rule_set SET source_citation = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", v1)));
        Assert.Equal("WW001", ex2.SqlState);
        // control: a draft is editable (rolled back)
        var v3 = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft(d3, 11m, "Org policy QA-3"))))["id"]!);
        Assert.Equal(1, await fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE rules.rule_set SET source_citation = 'edited draft', row_version = row_version + 1 WHERE id = @id", ("id", v3))));
    }

    /// <summary>
    /// PLT-37 AC1/AC2 for organization versions: after v2 supersedes v1 from 2026-09-01, an as-of lookup for a date in
    /// v1's range (2026-08-01) must still answer v1's value (7), not fall back to the pack default (5).
    /// </summary>
    [Fact]
    public async Task PLT37_AC1_GivenSupersededOrgVersion_WhenLookingUpDateInItsRange_ThenItsValue()
    {
        await EnsureBasePackAsync();
        var o = await R2.OrgAsync(fx, "rules-asof");
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        var t0 = await fx.TodayAsync(o.Org.OrgId); // organization versions are not back-dated (R6f finding 5)
        var v1 = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft(Day(t0), 7m, "Org policy ASOF-1"))))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/rules/versions/{v1}/approve", null));
        var v2 = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft(Day(t0.AddDays(30)), 9m, "Org policy ASOF-2"))))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/rules/versions/{v2}/approve", null));

        Assert.Equal(9m, (decimal)(await Ok(await admin.GetAsync(Lookup(OverridableSet, "limit", Day(t0.AddDays(40))))))["number"]!);
        Assert.Equal(7m, (decimal)(await Ok(await admin.GetAsync(Lookup(OverridableSet, "limit", Day(t0.AddDays(10))))))["number"]!);
    }

    // ---------------------------------------------------------------- AC3

    [Fact] // PLT-37 AC3: a content file dropped into the pack folder becomes available (packs list and rule sets) when the folder is loaded - no code release
    public async Task PLT37_AC3_GivenDroppedInContentFile_WhenFolderLoaded_ThenPackAndRuleSetListed()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs")), p => (string?)p!["code"] == "qa_dropin"); // control: absent before

        var dir = PackFolder("dropin");
        await File.WriteAllTextAsync(Path.Combine(dir, "qa_dropin.pack.json"), """
            {
              "pack": { "code": "qa_dropin", "name": "QA drop-in pack", "version": "1.2.0" },
              "content": {
                "version": "2026.4", "citation": "QA Drop-in Standard 4", "effectiveFrom": "2026-04-01", "releasedOn": "2026-03-15", "summary": "Drop-in QA content",
                "ruleSets": [ { "name": "qa.dropin", "version": 1, "citation": "QA Drop-in Standard 4.2", "effectiveFrom": "2026-04-01",
                  "values": [ { "key": "inspection.max_days", "kind": "number", "value": 30, "unit": "days", "citation": "QA Drop-in Standard 4.2(b)" } ] } ]
              }
            }
            """);
        var result = await PackLoader.LoadFolderAsync(fx.Db, dir);
        Assert.Equal(["qa_dropin 2026.4"], result.Loaded);

        var pack = Assert.Single(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs")), p => (string?)p!["code"] == "qa_dropin")!;
        Assert.Equal("1.2.0", (string?)pack["installedVersion"]);
        var content = Assert.Single(pack["content"]!.AsArray())!;
        Assert.Equal("2026.4", (string?)content["version"]);
        Assert.Equal("QA Drop-in Standard 4", (string?)content["sourceCitation"]);
        Assert.Equal("2026-04-01", (string?)content["effectiveFrom"]);
        Assert.Equal("active", (string?)content["status"]);

        var set = Assert.Single(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/rules/sets")), s => (string?)s!["name"] == "qa.dropin")!;
        Assert.Equal("qa_dropin", (string?)set["packCode"]);
        var value = await Ok(await admin.GetAsync(Lookup("qa.dropin", "inspection.max_days", "2026-05-01")));
        Assert.Equal(30m, (decimal)value["number"]!);
        Assert.Equal("QA Drop-in Standard 4.2(b)", (string?)value["citation"]);

        // loading the same folder again is idempotent
        await PackLoader.LoadFolderAsync(fx.Db, dir);
        Assert.Single(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/rules/sets/qa.dropin")));
    }

    // ---------------------------------------------------------------- AC4

    [Theory] // PLT-37 AC4: a content file missing a citation or effective date is refused with the field named; previously loaded content stays active
    [InlineData("citation", "content.citation")]
    [InlineData("effectiveFrom", "content.effectiveFrom")]
    [InlineData("ruleCitation", "content.ruleSets[0].citation")]
    [InlineData("ruleEffectiveFrom", "content.ruleSets[0].effectiveFrom")]
    [InlineData("valueCitation", "content.ruleSets[0].values[0].citation")]
    public async Task PLT37_AC4_GivenContentFileMissingField_WhenLoaded_ThenRefusedNamingFieldAndExistingContentStays(string missing, string field)
    {
        await EnsureBasePackAsync();
        var dir = PackFolder("bad-" + missing.ToLowerInvariant());
        var json = JsonNode.Parse(BasePack)!;
        var c = json["content"]!.AsObject();
        c["version"] = "2026.9-" + missing; // a new content version of the already loaded pack
        var rs0 = c["ruleSets"]![0]!.AsObject();
        rs0["version"] = 9;
        switch (missing)
        {
            case "citation": c.Remove("citation"); break;
            case "effectiveFrom": c.Remove("effectiveFrom"); break;
            case "ruleCitation": rs0.Remove("citation"); break;
            case "ruleEffectiveFrom": rs0.Remove("effectiveFrom"); break;
            case "valueCitation": rs0["values"]![0]!.AsObject().Remove("citation"); break;
        }

        await File.WriteAllTextAsync(Path.Combine(dir, "qa_base.pack.json"), json.ToJsonString());
        var result = await PackLoader.LoadFolderAsync(fx.Db, dir);

        Assert.Empty(result.Loaded);
        var refused = Assert.Single(result.Refused);
        Assert.Equal(field, refused.Field);
        Assert.Contains(field, refused.Message, StringComparison.Ordinal);
        Assert.Equal("qa_base.pack.json", refused.File);

        // nothing from the refused file was written; the earlier content is still active and still answers
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var pack = Assert.Single(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs")), p => (string?)p!["code"] == "qa_base")!;
        var versions = pack["content"]!.AsArray().Select(x => $"{(string?)x!["version"]}|{(string?)x["status"]}").ToList();
        Assert.Equal(["2026.1|active"], versions);
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/rules/sets/{IntervalSet}")), v => (int)v!["version"]! == 9);
        Assert.Equal(10m, (decimal)(await Ok(await admin.GetAsync(Lookup(IntervalSet, "pm.max_interval", "2026-03-01"))))["number"]!);
    }
}
