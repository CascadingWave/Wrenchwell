using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-33 (door list CSV import creates doors WITHOUT flags; a person sets the protected flags in bulk; no approval queue, HR18,
/// RR2). Red first: the door class and the bulk route do not exist before R3.
/// CONTRACT: K3 of HR3 (POST /assets/pack-flags/bulk, outcomes set|unchanged|refused|not_found, counts {set, unchanged, refused, notFound},
/// one asset.pack_flag_set per door plus ONE assets.packflag.bulk row whose payload carries the counts and the reason; replay of one
/// X-Client-Operation-Id answers the first body and writes nothing; 422 errors.assetIds above 200 ids; 422 errors.reason; a non-person caller
/// is 403 regulated_action_person_only with ONE refusal row; another organization's id is not_found exactly like an unknown id).
/// CONTRACT: the asset import keeps ignoring a flag column with a header warning naming it (AssetImportTemplates, D40); the door class
/// protects only the two flags, so the import never carries a protected value (the import-path refusal is pinned through the service with
/// source import_batch, one assets.packflag.refused row).
/// </summary>
public sealed class HealthcareR3DoorFlagTests(TestDatabase fx)
{
    private static string DoorsCsv(string prefix, string className, string location, int rows)
    {
        var sb = new StringBuilder(Wrenchwell.Tests.Integration.Infrastructure.R5Imports.AssetHeader).Append("," + Corridor).Append('\n');
        for (var i = 1; i <= rows; i++)
            sb.Append($"{prefix}-{i:D3},Door {prefix} {i},{className},{location},DR-{prefix}-{i:D3},,,,,,,,,,,,no,yes\n");
        return sb.ToString();
    }

    private async Task<(W W, Guid[] Doors)> ImportedAsync(string key, int rows = 20)
    {
        var w = await WorldAsync(fx, key, alsoPlant2: true);
        var suffix = Hex(4).ToUpperInvariant();
        var (room, _) = await fx.LocationsAsync(w.X.O, w.Dana, suffix); // under the main site (Plant 2, pack on)
        var className = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE pack_item_code = @c", ("c", DoorClass)));
        Assert.False(string.IsNullOrEmpty(className), "the door class is provisioned");
        var batch = await R5Imports.StageAsync(w.Dana, "assets", DoorsCsv("IMP" + suffix, className, $"LOC-{suffix}-1", rows));
        Assert.Contains(batch["warnings"]!.AsArray(), x => ((string?)x ?? string.Empty).Contains(Corridor, StringComparison.Ordinal));
        Assert.Equal(rows, R5Imports.Count(await R5Imports.DryRunAsync(w.Dana, R5Imports.Id(batch)), "created"));
        Assert.Equal(rows, R5Imports.Count(await R5Imports.CommitAsync(w.Dana, R5Imports.Id(batch)), "created"));
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset WHERE external_key LIKE @p ORDER BY external_key", ("p", "IMP" + suffix + "-%")));
        Assert.True(room != Guid.Empty);
        return (w, [.. ids.Select(Guid.Parse)]);
    }

    [Fact] // HCF-33-AC1: a 20-row CSV of class hcf_door with a column asking for the corridor flag: the warning names the ignored column, dry run then commit create 20 doors, none carries a flag
    public async Task HCF33_AC1_GivenImportWithFlagColumn_WhenCommitted_ThenTwentyDoorsNoFlags()
    {
        var (w, doors) = await ImportedAsync("33a1");
        Assert.Equal(20, doors.Length);
        foreach (var d in doors) Assert.Equal(0L, await LiveFlagAsync(fx, w, d, Corridor));
        Assert.Equal(0L, await AuditAsync(fx, w, FlagSet));
    }

    [Fact] // HCF-33-AC2: Dana sets hcf_door_corridor on the 20 imported doors with a reason: 20 results set, 20 asset.pack_flag_set rows and ONE assets.packflag.bulk row with counts 20/0/0 and the reason
    public async Task HCF33_AC2_GivenImportedDoors_WhenBulkSetByPerson_ThenTwentySetAndOneSummary()
    {
        var (w, doors) = await ImportedAsync("33a2");
        var answer = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, doors)), "bulk set");
        Assert.All(doors, d => Assert.Equal("set", Outcome(answer, d)));
        Assert.Equal(20, CountOf(answer, "set"));
        Assert.Equal(0, CountOf(answer, "unchanged"));
        Assert.Equal(0, CountOf(answer, "refused"));
        foreach (var d in doors) Assert.Equal(1L, await LiveFlagAsync(fx, w, d, Corridor));
        Assert.Equal(20L, await AuditAsync(fx, w, FlagSet));
        Assert.Equal(1L, await AuditAsync(fx, w, BulkEvent));
        var payload = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(new_value::text, '') || ' ' || coalesce(reason, '') FROM audit.audit_event WHERE action = @a", ("a", BulkEvent)));
        Assert.Contains("corridor doors per floor plan rev 3", payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("20", payload, StringComparison.Ordinal);

        // a second bulk set of the same doors: unchanged, no new flag rows (spec 4.5), one more summary row
        var again = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, doors.Take(3))), "bulk set again");
        Assert.All(doors.Take(3), d => Assert.Equal("unchanged", Outcome(again, d)));
        Assert.Equal(20L, await AuditAsync(fx, w, FlagSet));
    }

    [Fact] // HCF-33 lifecycle: a bulk clear needs a reason; clearing writes one asset.pack_flag_cleared per door
    public async Task HCF33_GivenFlaggedDoors_WhenBulkCleared_ThenClearedPerDoor()
    {
        var w = await WorldAsync(fx, "33clr");
        Guid[] doors = [await DoorIdAsync(fx, w, "D-201"), await DoorIdAsync(fx, w, "D-202")];
        await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, doors)), "bulk set");
        await R9Calc.RefusedAsync(await BulkAsync(w.Dana, BulkBody(Corridor, false, doors, reason: null)), 422, null, "reason", "a clear without a reason");
        await R9Calc.RefusedAsync(await BulkAsync(w.Dana, BulkBody(Corridor, false, doors, reason: "  ")), 422, null, "reason", "a whitespace reason");
        var cleared = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, false, doors, reason: "Wing re-surveyed by the life-safety officer")), "bulk clear");
        // Run 15 G4 (disclosed amendment, CR1-6): an item's outcome is now "cleared" for a clear (was "set" under K3); counts.set still counts every change
        Assert.Equal(2, CountOf(cleared, "set"));
        Assert.Equal(2L, await AuditAsync(fx, w, FlagCleared));
        foreach (var d in doors) Assert.Equal(0L, await LiveFlagAsync(fx, w, d, Corridor));
    }

    [Fact] // HCF-33-AC3: the import path supplying a protected door flag is refused 403 with one assets.packflag.refused row; the bulk route called with an API key is 403 regulated_action_person_only; no flag changes
    public async Task HCF33_AC3_GivenImportAndApiKey_WhenSettingFlags_ThenRefused()
    {
        var w = await WorldAsync(fx, "33a3");
        var d = await DoorIdAsync(fx, w, "D-301");
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.User, w.DanaId, "import_batch", "AssetService", "SetPackFlagAsync", new { code = Corridor, note = "Import row 3" }, [d]);
        Assert.True(ex is CodedException { Status: 403 }, "the import row is refused 403: " + R12Rec.Show(ex));
        Assert.Equal(1L, await AuditAsync(fx, w, FlagRefused, d));

        using var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await KeyPostAsync(key, Bulk, BulkBody(Corridor, true, [d])), 403, PersonOnly, null, "the bulk route with an API key");
        var rows = (await R12Rec.AuditSinceAsync(fx, w.Org, seq)).Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1 && (rows[0].StartsWith(RegulatedRefused + "|", StringComparison.Ordinal) || rows[0].StartsWith(FlagRefused + "|", StringComparison.Ordinal)),
            "one refusal row for the API key call: " + string.Join(" || ", rows));
        Assert.Equal(0L, await LiveFlagAsync(fx, w, d, Corridor));
        Assert.Equal(0L, await AuditAsync(fx, w, BulkEvent));
    }

    /// <summary>The non-person actors driven through the service (the API key is the HTTP case above: a key without the scope meets the unknown-id answer first, D7).</summary>
    public static IEnumerable<object[]> ServiceNonPersons() => HR2.NonPersons().Where(p => (ActorKind)p[0] != ActorKind.ServiceAccount);

    [Theory] // HCF-33-AC3 / spec 4.5: the bulk service called by rule, AI, a sync replay, a system job and an import batch is 403 regulated_action_person_only with ONE refusal row (own unit); no flag changes
    [MemberData(nameof(ServiceNonPersons))]
    public async Task HCF33_AC3_GivenNonPerson_WhenBulkService_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var w = await WorldAsync(fx, "33a3s" + HR2.K(source));
        var d = await DoorIdAsync(fx, w, "D-302");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await HR2.InvokeServiceAsync(w.Org, kind, kind == ActorKind.User ? w.DanaId : Guid.CreateVersion7(), source, "PackFlagBulk", ["BulkSet"],
            BulkBody(Corridor, true, [d]));
        Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, $"{source}: 403 {PersonOnly}: {R12Rec.Show(ex)}");
        var rows = await R12Rec.AuditSinceAsync(fx, w.Org, seq);
        Assert.True(rows.Count == 1 && (rows[0].StartsWith(RegulatedRefused + "|" + dbKind, StringComparison.Ordinal) || rows[0].StartsWith(FlagRefused + "|" + dbKind, StringComparison.Ordinal)),
            $"{source}: one refusal row with actor kind {dbKind}: " + string.Join(" || ", rows));
        Assert.Equal(0L, await LiveFlagAsync(fx, w, d, Corridor));
    }

    [Fact] // HCF-33-AC4 (cap): 201 ids is 422 naming assetIds and nothing changes; 200 ids of which most are unknown is accepted (unknown ids not_found)
    public async Task HCF33_AC4_GivenTooManyIds_WhenBulk_Then422()
    {
        var w = await WorldAsync(fx, "33a4c");
        var d = await DoorIdAsync(fx, w, "D-401");
        var many = Enumerable.Range(0, 200).Select(_ => Guid.CreateVersion7()).Prepend(d).ToArray();
        Assert.Equal(201, many.Length);
        await R9Calc.RefusedAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, many)), 422, null, "assetIds", "201 ids");
        Assert.Equal(0L, await LiveFlagAsync(fx, w, d, Corridor));
        var ok = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, many.Take(200))), "200 ids");
        Assert.Equal("set", Outcome(ok, d));
        Assert.Equal(199, CountOf(ok, "notFound"));
    }

    [Fact] // HCF-33-AC4 (cross-org): a request naming Bravo's D-901 reports it not_found exactly like an unknown id (same item shape) and changes nothing in Bravo; NC1 Alpha's own door is set; NC2 Bravo sets its own door
    public async Task HCF33_AC4_GivenBravoDoorInRequest_WhenBulk_ThenNotFoundLikeUnknown()
    {
        var w = await WorldAsync(fx, "33a4x");
        var mine = await DoorIdAsync(fx, w, "D-402");
        var b = await BravoWorldAsync(fx, "33a4x");
        var d901 = await DoorIdAsync(fx, b, "D-901");
        var unknown = Guid.CreateVersion7();
        var answer = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, [mine, d901, unknown])), "bulk with a Bravo id");
        Assert.Equal("set", Outcome(answer, mine)); // NC1
        Assert.Equal("not_found", Outcome(answer, d901));
        Assert.Equal("not_found", Outcome(answer, unknown));
        static string Shape(JsonObject a, Guid id)
        {
            var item = R9Calc.Items(a["items"]).Single(i => R9Calc.S(i, "assetId") == id.ToString()).DeepClone().AsObject();
            item.Remove("assetId");
            return item.ToJsonString();
        }

        Assert.Equal(Shape(answer, unknown), Shape(answer, d901));
        Assert.Equal(0L, await LiveFlagAsync(fx, b, d901, Corridor));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM audit.audit_event WHERE action IN (@a, @b)", ("a", FlagSet), ("b", BulkEvent)));
        await R9Calc.OkAsync(await BulkAsync(b.Dana, BulkBody(Corridor, true, [d901])), "NC2: Bravo sets its own door");
        Assert.Equal(1L, await LiveFlagAsync(fx, b, d901, Corridor));
    }

    [Fact] // HCF-33-AC4 (replay): one operation id sent five times answers the first body each time and writes one summary and one flag row per door
    public async Task HCF33_AC4_GivenReplay_WhenSentFiveTimes_ThenOneEffect()
    {
        var w = await WorldAsync(fx, "33a4r");
        Guid[] doors = [await DoorIdAsync(fx, w, "D-403"), await DoorIdAsync(fx, w, "D-404")];
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, doors), op), "send 1");
        for (var i = 2; i <= 5; i++)
        {
            var again = await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, doors), op), $"send {i}");
            // QA alignment (r3i2, disclosed): a replay answers the stored body (jsonb), whose key order differs; the four counts compare by value
            foreach (var k in new[] { "set", "unchanged", "refused", "notFound" }) Assert.Equal(CountOf(first, k), CountOf(again, k));
            Assert.All(doors, d => Assert.Equal("set", Outcome(again, d)));
        }

        Assert.Equal(2L, await AuditAsync(fx, w, FlagSet));
        Assert.Equal(1L, await AuditAsync(fx, w, BulkEvent));
    }

    [Fact] // spec 8: two administrators racing the same door: one set and one unchanged, one flag row
    public async Task Spec8_GivenTwoAdmins_WhenRacingOneDoor_ThenOneSetOneUnchanged()
    {
        var w = await WorldAsync(fx, "33race");
        var d = await DoorIdAsync(fx, w, "D-405");
        var a = BulkAsync(w.Dana, BulkBody(Corridor, true, [d]));
        var b = BulkAsync(w.Ines, BulkBody(Corridor, true, [d]));
        await Task.WhenAll(a, b);
        var outcomes = new List<string?>();
        foreach (var r in new[] { await a, await b })
        {
            var text = await r.Content.ReadAsStringAsync();
            Assert.True(r.IsSuccessStatusCode, $"each racing call answers 200: {(int)r.StatusCode} {text}");
            outcomes.Add(Outcome((JsonNode.Parse(text) as JsonObject)!, d));
        }

        Assert.Contains("set", outcomes);
        Assert.True(outcomes.Count(o => o == "set") == 1, "exactly one set: " + string.Join(",", outcomes));
        Assert.Equal(1L, await LiveFlagAsync(fx, w, d, Corridor));
        Assert.Equal(1L, await AuditAsync(fx, w, FlagSet, d));
    }
}
