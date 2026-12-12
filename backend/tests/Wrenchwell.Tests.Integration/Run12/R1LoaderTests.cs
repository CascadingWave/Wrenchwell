using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): the pack loader and manifest (SAF-14 AC1 to AC8; SAF-15 AC2, AC4, AC5; Addendum S1, S2, S33; forks F523, F542,
/// F546, F552). Contract: R12PackSupport.cs L1 to L7 and the skeleton Wrenchwell.Packs.Contracts/PackLoaderContracts.cs. The entries' pack
/// "safety_energy_control" is played by a fresh QA fixture family pack per test (umbrella safety, record type "&lt;pack&gt;_exception" standing in
/// for energy_exception), as Run 9 used test_pack for the Safety fixture pack; only SAF-15 AC4/AC5 read the shipped Safety content folder.
/// "Plant 1" is x.South, Dana Whitfield administrator A. Synthetic data only.
/// </summary>
public sealed class R1LoaderTests(TestDatabase fx)
{
    private static Task<List<string>> PoliciesAsync(TestDatabase fx, string recordType) =>
        OwnerRowsAsync(fx, """
            SELECT p.version::text || '|' || coalesce(p.source_floor_value::text, '') || '|' || coalesce(p.source_floor_unit, '') FROM rules.retention_policy p
            JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c AND p.scope = 'pack_default' AND p.org_id IS NULL ORDER BY p.version
            """, ("c", recordType));

    private static async Task<int> LayoutVersionAsync(ApiClient c, Guid record)
    {
        var view = await R2Pack.GetAsync(c, record);
        var v = R7.P(view, "layout_version");
        Assert.True(v is not null, "GET /pack-records/{id} answers layoutVersion (spec 5): " + view.ToJsonString());
        return (int)v!.AsValue().GetValue<long>();
    }

    private async Task<(R9Calc.Ctx X, Guid PackId, R2Pack.Person Clerk)> PackOnAsync(string pack, string key, DateTimeOffset at)
    {
        var x = await OrgAsync(fx, key, at);
        var packId = await PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", null, "Plant 1 tracks energy control exceptions (QA)"), "switch the fixture family on");
        var clerk = await R2Pack.ClerkAsync(fx, x, "Dana", [x.South]);
        return (x, packId, clerk);
    }

    // ------------------------------------------------------------------------------------------- SAF-14

    [Fact] // SAF-14-AC1: EXC-0001 (2027-02-10) keeps layout_version 1 and refuses field note as unknown; content version 2 (layout 2 adds note, effective 2027-03-01) is loaded; EXC-0002 (2027-03-05) has layout_version 2 and accepts note; records.recordtype.layout_added once for version 2
    public async Task SAF14_AC1_GivenLayoutVersionOneThenTwo_WhenRecordsCreated_ThenEachKeepsItsLayout()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack);
        var (x, _, clerk) = await PackOnAsync(pack, "ac1", Utc(2027, 2, 1, 15));

        Now = Utc(2027, 2, 10, 15);
        var exc1 = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, x.South, "EXC-0001"), "create EXC-0001"));
        Assert.Equal(1, await LayoutVersionAsync(clerk.Client, exc1));

        var added = await JobsAsync(fx, LayoutAdded, Rt(pack));
        await LoadedAsync("layouts_v2.pack.json", pack);
        Assert.Equal(added + 1, await JobsAsync(fx, LayoutAdded, Rt(pack)));
        Assert.Equal(2, await OwnerAsync<int>(fx, "SELECT jsonb_array_length(layouts) FROM rules.record_type WHERE code = @c", ("c", Rt(pack))));

        Now = Utc(2027, 3, 5, 15);
        var exc2Fields = new Dictionary<string, object?> { ["summary"] = "Single source, locked at the main disconnect (QA)", ["note"] = "Reviewed with the press lead" };
        var exc2 = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, x.South, "EXC-0002", exc2Fields), "create EXC-0002 with note"));
        Assert.Equal(2, await LayoutVersionAsync(clerk.Client, exc2));
        Assert.Equal("Reviewed with the press lead", R2Pack.Field(await R2Pack.GetAsync(clerk.Client, exc2), "note"));

        // EXC-0001 validates edits against its own layout 1: note is unknown there; a layout-1 edit is accepted
        var view1 = await R2Pack.GetAsync(clerk.Client, exc1);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(clerk.Client, exc1, new() { ["note"] = "Added later" }, R2Pack.RowVersion(view1)), 422, FieldsInvalid, "note", "EXC-0001 edit with note");
        await R9Calc.OkAsync(await R2Pack.PatchAsync(clerk.Client, exc1, new() { ["summary"] = "Single source, verified at the disconnect (QA)" }, R2Pack.RowVersion(view1)), "EXC-0001 layout-1 edit");
        Assert.Equal(1, await LayoutVersionAsync(clerk.Client, exc1));
        Assert.Equal(1, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT layout_version FROM app.pack_record WHERE id = @r", ("r", exc1))));

        // reloading version 2 adds nothing
        Assert.Equal(PackFileOutcome.Unchanged, (await LoadAsync("layouts_v2.pack.json", pack)).Outcome);
        Assert.Equal(added + 1, await JobsAsync(fx, LayoutAdded, Rt(pack)));
    }

    [Fact] // SAF-14-AC2: installed mode with key "licensee-2027": the signed file imports (platform.packimport.imported, content version with its hash, key id on GET /packs/content); the same file again is a no-op
    public async Task SAF14_AC2_GivenValidSignature_WhenImported_ThenLoadedOnceAndKeyIdShown()
    {
        var pack = NewCode();
        var (key, pub) = NewKey();
        using var _ = key;
        var file = await WriteAsync(NewFolder("signed"), "signed.pack.json", pack);
        var sig = await SignAsync(key, file);

        var o = await Loader().ImportSignedAsync(new PackImportRequest(file, sig, [pub], "installed"));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, Show(o));
        Assert.Equal(1L, await JobsAsync(fx, ImportImported, pack));
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(Sha(file), await ShaAsync(fx, pack, "1"));

        var x = await OrgAsync(fx, "ac2", Utc(2027, 2, 1, 15));
        var entry = (await R9Calc.ListAsync(x.AdminA, $"{PacksApi}/content")).FirstOrDefault(e => R7.S(e, "code") == pack);
        Assert.True(entry is not null, $"GET /packs/content lists {pack}");
        Assert.Contains(KeyId, entry!.ToJsonString(), StringComparison.Ordinal); // the version list shows the signed key id (spec 6)

        var again = await Loader().ImportSignedAsync(new PackImportRequest(file, sig, [pub], "installed"));
        Assert.True(again.Outcome == PackFileOutcome.Unchanged, "the same signed file again is a no-op: " + Show(again));
        Assert.Equal(1L, await JobsAsync(fx, ImportImported, pack));
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
    }

    /// <summary>The import of <paramref name="file"/> refused with <paramref name="code"/>: nothing of the pack is written, one platform.packimport.refused row.</summary>
    private async Task ImportRefusedAsync(string pack, PackImportRequest request, string code, string? message = null)
    {
        var o = await Loader().ImportSignedAsync(request);
        Refused(o, code, message is null ? [] : [message]);
        Assert.Equal(0L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(0L, await PackRowsAsync(fx, pack));
        Assert.Equal(0L, await RecordTypesAsync(fx, pack));
        Assert.Equal(1L, await JobsAsync(fx, ImportRefused, pack));
        Assert.Contains(code, await JobTextAsync(fx, ImportRefused, pack), StringComparison.Ordinal);
    }

    [Fact] // SAF-14-AC2: one byte changed: pack_signature_invalid "The signature does not match this file.", nothing written, platform.packimport.refused
    public async Task SAF14_AC2_GivenFlippedByte_WhenImported_ThenSignatureInvalidNothingWritten()
    {
        var pack = NewCode();
        var (key, pub) = NewKey();
        using var _ = key;
        var file = await WriteAsync(NewFolder("flipped"), "signed.pack.json", pack);
        var sig = await SignAsync(key, file);
        var bytes = await File.ReadAllBytesAsync(file);
        var at = System.Text.Encoding.UTF8.GetString(bytes).IndexOf("QA signed fixture", StringComparison.Ordinal);
        Assert.True(at > 0, "the fixture carries its marker");
        bytes[at + "QA signed fixtur".Length] = (byte)'f'; // one byte: "fixture" -> "fixturf"
        await File.WriteAllBytesAsync(file, bytes);
        await ImportRefusedAsync(pack, new PackImportRequest(file, sig, [pub], "installed"), SignedPackVerifier.SignatureInvalid, "The signature does not match this file.");
    }

    [Fact] // SAF-14-AC2: no key configured: pack_import_no_key "No public key is configured for signed import.", nothing written, refusal recorded
    public async Task SAF14_AC2_GivenNoKeyConfigured_WhenImported_ThenNoKeyNothingWritten()
    {
        var pack = NewCode();
        var (key, _) = NewKey();
        using var __ = key;
        var file = await WriteAsync(NewFolder("nokey"), "signed.pack.json", pack);
        var sig = await SignAsync(key, file);
        await ImportRefusedAsync(pack, new PackImportRequest(file, sig, [], "installed"), SignedPackVerifier.NoKey, "No public key is configured for signed import.");
    }

    [Fact] // spec 2.3.7: the signature names a key id that is not configured: pack_import_unknown_key, nothing written, refusal recorded
    public async Task SAF14_AC2_GivenUnknownKeyId_WhenImported_ThenUnknownKeyNothingWritten()
    {
        var pack = NewCode();
        var (key, pub) = NewKey();
        using var _ = key;
        var file = await WriteAsync(NewFolder("unknownkey"), "signed.pack.json", pack);
        var sig = await SignAsync(key, file, "licensee-other");
        await ImportRefusedAsync(pack, new PackImportRequest(file, sig, [pub], "installed"), SignedPackVerifier.UnknownKey);
    }

    [Fact] // S2: installed mode only: a hosted deployment refuses the import even with a valid signature (QA code pack_import_installed_only), nothing written
    public async Task SAF14_AC2_GivenHostedMode_WhenImported_ThenRefusedNothingWritten()
    {
        var pack = NewCode();
        var (key, pub) = NewKey();
        using var _ = key;
        var file = await WriteAsync(NewFolder("hosted"), "signed.pack.json", pack);
        var sig = await SignAsync(key, file);
        await ImportRefusedAsync(pack, new PackImportRequest(file, sig, [pub], "hosted"), SignedPackVerifier.InstalledOnly);
    }

    [Fact] // spec 2.3.2: a correctly signed file is still validated: an unknown key procedure_text is refused, nothing written (a signature never bypasses the schema)
    public async Task SAF14_AC2_GivenSignedFileWithUnknownKey_WhenImported_ThenRefusedBySchema()
    {
        var pack = NewCode();
        var (key, pub) = NewKey();
        using var _ = key;
        var file = await WriteAsync(NewFolder("signedbad"), "unknown_key.pack.json", pack);
        var sig = await SignAsync(key, file);
        var o = await Loader().ImportSignedAsync(new PackImportRequest(file, sig, [pub], "installed"));
        Refused(o, null, "key procedure_text is not a manifest key");
        Assert.Equal(0L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(0L, await RecordTypesAsync(fx, pack));
    }

    [Fact] // SAF-14-AC3: record_layouts[0].fields[2].kind "money" and record_types[1].retention.basis missing: both named; no content version, no record type, no policy written; platform.packcontent.refused once
    public async Task SAF14_AC3_GivenBadKindAndMissingBasis_WhenLoaded_ThenBothNamedNothingWritten()
    {
        var pack = NewCode();
        var o = await LoadAsync("bad_kind_and_basis.pack.json", pack);
        Refused(o, null, "record_layouts[0].fields[2].kind", "money is not a field kind", "record_types[1].retention.basis", "is required");
        Assert.Equal(0L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(0L, await PackRowsAsync(fx, pack));
        Assert.Equal(0L, await RecordTypesAsync(fx, pack));
        Assert.Empty(await PoliciesAsync(fx, Rt(pack)));
        Assert.Equal(1L, await JobsAsync(fx, ContentRefused, pack));
        Assert.Equal(0L, await JobsAsync(fx, ContentLoaded, pack));
    }

    [Fact] // SAF-14-AC4: floor 36 months (policy version 1); version 2 declaring 24 months is refused retention_floor_lowered (exact text); version 3 declaring 48 lands as policy version 2; an open regulated clock under the pack keeps its template version and due date
    public async Task SAF14_AC4_GivenFloor36_WhenLowerThenHigherVersionLoaded_ThenRefusedThenPolicyVersion2AndClockUntouched()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack);
        Assert.Equal(["1|36|month"], await PoliciesAsync(fx, Rt(pack)));
        var (x, _, _) = await PackOnAsync(pack, "ac4", Utc(2027, 2, 1, 15));
        var clock = await R7.PackClockAsync(fx, x, pack, x.South);
        Task<string> ClockSnapshotAsync() => fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(k)::text FROM app.work_order_clock k WHERE id = @k", ("k", clock.Clock)));
        var before = await ClockSnapshotAsync();

        var lower = await LoadAsync("floor_v2_lower.pack.json", pack);
        Refused(lower, FloorLowered, "A newer version cannot lower the retention floor of a retained record type (36 months)");
        Assert.Equal(["1|36|month"], await PoliciesAsync(fx, Rt(pack)));
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));

        var added = await JobsAsync(fx, PolicyVersionAdded, Rt(pack));
        await LoadedAsync("floor_v3_higher.pack.json", pack);
        Assert.Equal(["1|36|month", "2|48|month"], await PoliciesAsync(fx, Rt(pack)));
        Assert.Equal(added + 1, await JobsAsync(fx, PolicyVersionAdded, Rt(pack)));
        Assert.Equal(before, await ClockSnapshotAsync());
    }

    [Fact] // SAF-14-AC5: the same file again is a no-op (no new rows, no event); version 1 with different content is refused pack_content_changed_in_place and the stored hash stays
    public async Task SAF14_AC5_GivenLoadedVersion_WhenSameThenChangedFileLoaded_ThenNoOpThenChangedInPlace()
    {
        var pack = NewCode();
        var first = await LoadedAsync("layouts_v1.pack.json", pack);
        var hash = await ShaAsync(fx, pack, "1");
        Assert.Equal(first.Sha256, hash);
        Assert.Matches("^[0-9a-f]{64}$", hash ?? string.Empty);
        Assert.Equal(1L, await JobsAsync(fx, ContentLoaded, pack));

        var same = await LoadAsync("layouts_v1.pack.json", pack);
        Assert.True(same.Outcome == PackFileOutcome.Unchanged, Show(same));
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(1L, await JobsAsync(fx, ContentLoaded, pack));
        Assert.Equal(0L, await JobsAsync(fx, ContentRefused, pack));

        var changed = await LoadAsync("layouts_v1.pack.json", pack, change: t => t.Replace("layout version 1, floor 36 months", "layout version 1, floor 36 months (edited)", StringComparison.Ordinal));
        Refused(changed, ChangedInPlace);
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(hash, await ShaAsync(fx, pack, "1"));
        Assert.Equal(1L, await JobsAsync(fx, ContentRefused, pack));
        Assert.Contains(ChangedInPlace, await JobTextAsync(fx, ContentRefused, pack), StringComparison.Ordinal);
    }

    [Fact] // A1 concurrency: two loads of the same file at the same time write one content version and one loaded event; neither crashes (one loaded, one unchanged)
    public async Task SAF14_AC5_GivenTwoConcurrentLoads_WhenRun_ThenOneVersionOneEvent()
    {
        var pack = NewCode();
        var a = NewFolder("concurrent-a");
        var b = NewFolder("concurrent-b");
        await WriteAsync(a, "layouts_v1.pack.json", pack);
        await WriteAsync(b, "layouts_v1.pack.json", pack);
        var loader = Loader();
        var results = await Task.WhenAll(Task.Run(() => loader.LoadFolderAsync(a)), Task.Run(() => loader.LoadFolderAsync(b)));
        var outcomes = results.SelectMany(r => r.Files).Select(f => f.Outcome).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal([PackFileOutcome.Loaded, PackFileOutcome.Unchanged], outcomes);
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(1L, await JobsAsync(fx, ContentLoaded, pack));
        Assert.Equal(1L, await OwnerAsync<long>(fx, "SELECT count(*) FROM rules.record_type WHERE code = @c", ("c", Rt(pack))));
    }

    [Fact] // SAF-14-AC6: an unknown key procedure_text is refused "key procedure_text is not a manifest key"; the F546 fixture key that no handler knows is refused "key qa_fixture_unhandled has no handler in this build"; nothing written for either
    public async Task SAF14_AC6_GivenUnknownKeyAndKeyWithoutHandler_WhenLoaded_ThenRefusedNotIgnored()
    {
        var unknown = NewCode();
        Refused(await LoadAsync("unknown_key.pack.json", unknown), null, "key procedure_text is not a manifest key");
        Assert.Equal(0L, await ContentVersionsAsync(fx, unknown));
        Assert.Equal(0L, await RecordTypesAsync(fx, unknown));

        var unhandled = NewCode();
        Refused(await LoadAsync("fixture_key.pack.json", unhandled, QaServices), null, $"key {FixtureKey} has no handler in this build");
        Assert.Equal(0L, await ContentVersionsAsync(fx, unhandled));
        Assert.Equal(0L, await RecordTypesAsync(fx, unhandled));
        Assert.Equal(1L, await JobsAsync(fx, ContentRefused, unhandled));
    }

    [Fact] // S1/S33: the build's schema declares every manifest key (11 existing, 17 new); the R1 handlers are registered; later rounds' keys are declared, procedures is not
    public void SAF14_AC6_GivenTheBuild_WhenSchemaRead_ThenAllKeysDeclaredAndR1Handled()
    {
        var schema = Loader().Schema;
        string[] existing = ["ruleSets", "record_types", "packet_required_items", "attribute_definitions", "transaction_types", "signature_meanings", "identity_verification_methods",
            "certification_types", "signature_slot_rules", "status_clearance_rules", "identity"];
        string[] r1 = ["notices", "flag_definitions", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates"];
        string[] later = ["permit_templates", "clock_templates", "review_task_templates", "checklist_templates", "asset_classes", "pm_definitions", "visibility_rules",
            "dashboard_tiles", "report_definitions", "config_lists"];
        foreach (var k in existing.Concat(r1).Concat(later)) Assert.Contains(k, schema.Keys);
        foreach (var k in existing.Concat(r1)) Assert.Contains(k, schema.HandledKeys);
        Assert.DoesNotContain("procedures", schema.Keys);
        Assert.DoesNotContain(FixtureKey, schema.Keys);
        Assert.Contains(FixtureKey, Loader(QaServices).Schema.Keys);
        Assert.DoesNotContain(FixtureKey, Loader(QaServices).Schema.HandledKeys);
    }

    [Fact] // SAF-14-AC7: content version 2 in force when Alpha switches on (2027-03-10): pack_switch.content_version_id is version 2; Bravo (pack off) creating the type answers the unknown-type 404; NC1 Alpha lists versions (hash prefix shown), NC2 Alpha creates; a later version never moves the pin, a re-switch-on stamps the newer one
    public async Task SAF14_AC7_GivenVersion2InForce_WhenAlphaSwitchesOn_ThenPinnedAndBravoRefused()
    {
        var pack = NewCode();
        await LoadedAsync("layouts_v1.pack.json", pack);
        await LoadedAsync("layouts_v2.pack.json", pack);
        var v2 = await ContentVersionIdAsync(fx, pack, "2");
        var bravo = await OrgAsync(fx, "ac7b", Utc(2027, 3, 10, 15));
        var (alpha, packId, clerk) = await PackOnAsync(pack, "ac7a", Utc(2027, 3, 10, 15));

        var row = Assert.Single(await OpenRowsAsync(fx, alpha.Org, packId, null));
        Assert.EndsWith("|on|" + v2, row, StringComparison.Ordinal);

        // NC1: Alpha lists the versions, each with its hash prefix
        var contentText = await (await alpha.AdminA.GetAsync($"{PacksApi}/content")).Content.ReadAsStringAsync();
        Assert.Contains(pack, contentText, StringComparison.Ordinal);
        Assert.Contains((await ShaAsync(fx, pack, "1"))![..8], contentText, StringComparison.Ordinal);
        Assert.Contains((await ShaAsync(fx, pack, "2"))![..8], contentText, StringComparison.Ordinal);
        // NC2: Alpha creates; Bravo (pack off) gets the unknown-type body
        await R2Pack.CreateOkAsync(clerk.Client, ExceptionBody(pack, alpha.South, "EXC-0003"), "Alpha creates (NC2)");
        var unknown = await R2Pack.UnknownTypeCreateBodyAsync(bravo.AdminA, bravo.South);
        Assert.Equal(unknown, await NotFoundAsync(await R2Pack.CreateAsync(bravo.AdminA, ExceptionBody(pack, bravo.South, "EXC-B1")), "Bravo creates the type with the pack off"));

        // a later version never moves the pin; switching off and on again stamps the newer version
        await LoadedAsync("floor_v3_higher.pack.json", pack);
        var v3 = await ContentVersionIdAsync(fx, pack, "3");
        Now = Utc(2027, 4, 5, 15);
        Assert.EndsWith("|on|" + v2, Assert.Single(await OpenRowsAsync(fx, alpha.Org, packId, null)), StringComparison.Ordinal);
        await R9Calc.OkAsync(await SwitchAsync(alpha.AdminA, packId, "off", null, "Season ended (QA)"), "switch off");
        Now = Utc(2027, 4, 6, 15);
        await R9Calc.OkAsync(await SwitchAsync(alpha.AdminA, packId, "on", null, "Season starts again (QA)"), "switch on again");
        Assert.EndsWith("|on|" + v3, Assert.Single(await OpenRowsAsync(fx, alpha.Org, packId, null)), StringComparison.Ordinal);
    }

    private static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => Run5.Inv.NotFoundBodyAsync(res, what);

    [Fact] // SAF-14-AC8: the registration step fails after the content row insert: the whole load rolls back (no content version, no record type) and only platform.packcontent.refused is recorded (own transaction)
    public async Task SAF14_AC8_GivenHandlerFailsAfterContentInsert_WhenLoaded_ThenAllRolledBackRefusalRecorded()
    {
        var pack = NewCode();
        var o = await LoadAsync("failing_handler.pack.json", pack, QaServices);
        Refused(o, null);
        Assert.Equal(0L, await ContentVersionsAsync(fx, pack));
        Assert.Equal(0L, await RecordTypesAsync(fx, pack));
        Assert.Equal(0L, await JobsAsync(fx, ContentLoaded, pack));
        Assert.Equal(1L, await JobsAsync(fx, ContentRefused, pack));
    }

    // ------------------------------------------------------------------------------------------- SAF-15

    [Fact] // SAF-15-AC2: a 612-character label is refused "record_layouts[0].fields[4].label is longer than 400 characters (a pack ships structure, not text)"; a key procedures "key procedures is not a manifest key"; nothing written
    public async Task SAF15_AC2_GivenLongLabelOrProceduresKey_WhenLoaded_ThenRefusedNothingWritten()
    {
        var longLabel = NewCode();
        Refused(await LoadAsync("long_label.pack.json", longLabel), null,
            "record_layouts[0].fields[4].label", "is longer than 400 characters (a pack ships structure, not text)");
        var procedures = NewCode();
        Refused(await LoadAsync("procedures_key.pack.json", procedures), null, "key procedures is not a manifest key");
        foreach (var p in new[] { longLabel, procedures })
        {
            Assert.Equal(0L, await ContentVersionsAsync(fx, p));
            Assert.Equal(0L, await RecordTypesAsync(fx, p));
            Assert.Equal(0L, await PackRowsAsync(fx, p));
        }
    }

    private static (string File, string Code, JsonElement Root)[] ShippedFiles()
    {
        Assert.True(Directory.Exists(ShippedFolder), $"the shipped Safety content folder exists: {ShippedFolder} (F552)");
        var files = Directory.GetFiles(ShippedFolder, "*.pack.json");
        Assert.NotEmpty(files);
        return [.. files.Select(f =>
        {
            var root = JsonDocument.Parse(File.ReadAllBytes(f)).RootElement;
            return (f, root.GetProperty("pack").GetProperty("code").GetString()!, root);
        })];
    }

    [Fact] // SAF-15-AC5: the folder load of the shipped files at first start writes platform.packcontent.loaded once per file with the content hash and its keys; a second start with the same files writes nothing
    public async Task SAF15_AC5_GivenShippedFolder_WhenLoadedTwice_ThenLoadedOnceThenNothing()
    {
        var shipped = ShippedFiles();
        Assert.Contains(shipped, s => s.Code == "safety_energy_control");
        var first = await Loader().LoadFolderAsync(ShippedFolder);
        Assert.All(first.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, Show(f)));
        var second = await Loader().LoadFolderAsync(ShippedFolder);
        Assert.All(second.Files, f => Assert.True(f.Outcome == PackFileOutcome.Unchanged, "a second start writes nothing: " + Show(f)));
        foreach (var (file, code, root) in shipped)
        {
            Assert.Equal(1L, await OwnerAsync<long>(fx, "SELECT count(*) FROM platform.platform_job_record WHERE job_kind = @k AND related_ref LIKE '%' || @c || '%'", ("k", ContentLoaded), ("c", code)));
            var version = root.GetProperty("content").GetProperty("version").GetString()!;
            Assert.Equal(Sha(file), await ShaAsync(fx, code, version));
            var keys = await OwnerRowsAsync(fx, """
                SELECT k FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id, jsonb_object_keys(coalesce(v.content -> 'content', v.content)) k
                WHERE p.code = @c AND v.version = @v ORDER BY k
                """, ("c", code), ("v", version));
            Assert.Contains("record_layouts", keys);
        }
    }

    [Fact] // SAF-15-AC4: Alpha wrote procedure LOTO-PRESS-3; Bravo (pack on) lists zero procedures and opening Alpha's document id answers the unknown-id 404; NC1 Alpha lists it, NC2 Bravo creates its own (the procedure library is licensee text only; depends on the R1 procedure routes, SAF-16)
    public async Task SAF15_AC4_GivenAlphaProcedure_WhenBravoListsAndOpens_ThenNothingAndNC()
    {
        var shipped = ShippedFiles().Single(s => s.Code == "safety_energy_control");
        await Loader().LoadFolderAsync(ShippedFolder);
        var notices = shipped.Root.GetProperty("content").TryGetProperty("notices", out var n) ? n.EnumerateArray().ToArray() : [];
        object[] confirmations = [.. notices.Select(x => Confirmation(x.GetProperty("code").GetString()!, x.GetProperty("version").GetInt32()))];
        var packId = await PackIdAsync(fx, "safety_energy_control");

        async Task<R9Calc.Ctx> OnAsync(string key)
        {
            var x = await OrgAsync(fx, key, Utc(2027, 6, 1, 15));
            await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", x.South, "Plant 1 runs lockout on presses", confirmations), "energy control on at Plant 1");
            return x;
        }

        var alpha = await OnAsync("ac4a");
        var bravo = await OnAsync("ac4b");
        Dictionary<string, object?> Procedure(Guid site, string id) => new()
        {
            ["title"] = id + " press lockout", ["identifier"] = id, ["kind"] = "energy_control_procedure", ["siteId"] = site,
        };

        var doc = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(alpha.AdminA, "/api/v1/procedures", Procedure(alpha.South, "LOTO-PRESS-3")), "Alpha writes LOTO-PRESS-3"));
        Assert.Contains("LOTO-PRESS-3", await (await alpha.AdminA.GetAsync("/api/v1/procedures")).Content.ReadAsStringAsync(), StringComparison.Ordinal); // NC1
        Assert.Empty(await R9Calc.ListAsync(bravo.AdminA, "/api/v1/procedures"));
        Assert.Equal(await NotFoundAsync(await bravo.AdminA.GetAsync($"/api/v1/procedures/{Guid.CreateVersion7()}"), "unknown procedure id"),
            await NotFoundAsync(await bravo.AdminA.GetAsync($"/api/v1/procedures/{doc}"), "Alpha's procedure id read by Bravo"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(bravo.AdminA, "/api/v1/procedures", Procedure(bravo.South, "LOTO-B-1")), "Bravo writes its own (NC2)");
        Assert.DoesNotContain("LOTO-B-1", await (await alpha.AdminA.GetAsync("/api/v1/procedures")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
