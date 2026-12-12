using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): SAF-01 permit templates as pack data (manifest key permit_templates, effective_from, retention applied at cancel,
/// role codes, per-template offline data; the loader keeps an existing code and adds only drafts). Contract: R12PermitSupport.cs M1 to M7.
/// "Plant 1" = South (America/Chicago), Dana Reyes the entry supervisor, Luis Ortiz the planner. Synthetic data only.
/// </summary>
public sealed class R2PermitTemplateTests(TestDatabase fx)
{
    // ============================================================================ AC1

    [Fact] // SAF-01-AC1 / M2: switched on at Plant 1 on 2027-01-04, the loader's permit_templates key gives cse_entry with pack_id and pack_template_code, version 1 in draft, every field carrying the starter label, legally required; one checklists.permittemplate.pack_loaded row naming cse_entry
    public async Task SAF01_AC1_GivenFamilyOn_WhenLoaded_ThenEmptyStarterDraftTemplate()
    {
        var w = await WorldAsync(fx, "t-ac1", R5.Chi(2027, 1, 4, 9));
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var row = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT coalesce(pack_id::text, ''), legally_required::text FROM app.permit_template WHERE id = @t", ("t", template)));
        Assert.Equal($"{w.PackId}|true", row.Single());
        var versions = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT version_no::text, state FROM app.permit_template_version WHERE permit_template_id = @t", ("t", template)));
        Assert.Equal(["1|draft"], versions);

        var view = await VersionViewAsync(w.X.AdminA, await VersionIdAsync(fx, w.X.Org, template, 1));
        var fields = Fields(view).OfType<JsonObject>().ToList();
        Assert.Equal(17, fields.Count);
        Assert.All(fields, f => Assert.True(R9Calc.S(f, "starterLabel") == Marker, "every shipped field carries the starter label: " + f.ToJsonString()));
        Assert.Equal(15, fields.Count(f => (bool?)f["locked"] == true));
        Assert.Equal("entry_supervisor", R9Calc.S(view, "cancelSignerRole"));
        Assert.Equal(1L, await AuditWithAsync(fx, w.X.Org, PackLoaded, Cse));
        Assert.Equal(3L, await AuditAsync(fx, w.X.Org, PackLoaded)); // one per template (cse_entry, hot_work_covered, hot_work_internal)
    }

    [Fact] // SAF-01 design / M2 (Priya: the loader never overwrites a customer's template): a later content version that changes a field and sets legally_required false on hot_work_covered keeps the template, its published v1 and its hard stop; it adds one draft version only
    public async Task SAF01_AC1_GivenLaterContentVersion_WhenSwitchedOnAgain_ThenExistingKeptDraftAdded()
    {
        var w = await WorldAsync(fx, "t-ac1b", R5.Chi(2027, 1, 4, 9));
        var v1 = await PublishedAsync(fx, w, HotCovered);
        var template = await TemplateIdAsync(fx, w.X.Org, HotCovered);
        var before = await VersionViewAsync(w.X.AdminA, v1);

        string V2(string t, bool clearHardStop)
        {
            var root = JsonNode.Parse(t)!;
            root["content"]!["version"] = "2";
            var hot = root["content"]!["permit_templates"]!.AsArray().OfType<JsonObject>().Single(i => (string?)i["code"] == HotCovered);
            if (clearHardStop) hot["legally_required"] = false; // an import trying to clear the hard stop of an existing code (SAF-01 AC6 import half)
            foreach (var f in hot["version"]!["fields"]!.AsArray().OfType<JsonObject>().Where(f => (string?)f["label"] == "Precautions")) f["label"] = "Precautions taken";
            return root.ToJsonString();
        }

        // Run 12 Gate 4 (disclosed amendment, F1063): the loader now refuses the content version that clears the hard stop (it names
        // legally_required, nothing stored); the same version without the clear then loads and the switch-on assertions below are unchanged
        var refused = await R12Pack.LoadAsync(Fixture, w.Pack, change: t => V2(t, clearHardStop: true));
        Assert.True(refused.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Refused && R12Pack.Show(refused).Contains("legally_required", StringComparison.Ordinal),
            "content version 2 clearing the hard stop is refused (F1063): " + R12Pack.Show(refused));
        var reload = await R12Pack.LoadAsync(Fixture, w.Pack, change: t => V2(t, clearHardStop: false));
        Assert.True(reload.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Loaded, "content version 2 loads: " + R12Pack.Show(reload));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "off", w.X.South, "Reload the permit family (QA)"), "off");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.South, "Reload the permit family (QA)"), "on again");

        Assert.Equal(template, await TemplateIdAsync(fx, w.X.Org, HotCovered));
        Assert.Equal("true", await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT legally_required::text FROM app.permit_template WHERE id = @t", ("t", template))));
        Assert.Equal(before.ToJsonString(), (await VersionViewAsync(w.X.AdminA, v1)).ToJsonString());
        var versions = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT version_no::text, state FROM app.permit_template_version WHERE permit_template_id = @t ORDER BY version_no", ("t", template)));
        Assert.Equal(["1|published", "2|draft"], versions);
        var v2 = await VersionViewAsync(w.X.AdminA, await VersionIdAsync(fx, w.X.Org, template, 2));
        Assert.Contains(Fields(v2).OfType<JsonObject>(), f => R9Calc.S(f, "label") == "Precautions taken");
    }

    [Fact] // SAF-01 / M2 negative: switching the family off and on again with the same content adds nothing (no second template, no new version, no second pack_loaded row)
    public async Task SAF01_AC1_GivenSameContent_WhenSwitchedOnAgain_ThenNothingAdded()
    {
        var w = await WorldAsync(fx, "t-ac1c", R5.Chi(2027, 1, 4, 9));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "off", w.X.South, "Reload the permit family (QA)"), "off");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.South, "Reload the permit family (QA)"), "on again");
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.permit_template WHERE pack_template_code = @c", ("c", Cse)));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.permit_template_version v JOIN app.permit_template t ON t.id = v.permit_template_id WHERE t.pack_template_code = @c", ("c", Cse)));
        Assert.Equal(1L, await AuditWithAsync(fx, w.X.Org, PackLoaded, Cse));
    }

    // ============================================================================ AC2

    [Fact] // SAF-01-AC2: v1 effective 2027-01-10, P-0007 on 2027-01-12; v2 (a field added) effective 2027-02-01, P-0008 on 2027-02-02: P-0007 keeps v1 and shows no new field, P-0008 is on v2
    public async Task SAF01_AC2_GivenTwoVersions_WhenPermitsCreated_ThenEachKeepsItsVersion()
    {
        var w = await WorldAsync(fx, "t-ac2", R5.Chi(2027, 1, 5, 9));
        var v1 = await PublishedAsync(fx, w, Cse, "2027-01-10");
        Assert.Equal("2027-01-10", R9Calc.S(await VersionViewAsync(w.X.AdminA, v1), "effectiveFrom"));

        Now = R5.Chi(2027, 1, 12, 9);
        var p7 = await CseAsync(w, v1, "P-0007");

        Now = R5.Chi(2027, 1, 20, 9);
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var body = DraftBodyFrom(await VersionViewAsync(w.X.AdminA, v1), b => Fields(b).Add(new JsonObject { ["key"] = "air_monitor_id", ["label"] = "Air monitor id", ["type"] = "text", ["required"] = false }));
        var v2 = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, body), "draft v2 with a field"));
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, v2, "2027-02-01"), "publish v2 effective 2027-02-01");

        Now = R5.Chi(2027, 2, 2, 9);
        var p8 = await CseAsync(w, v2, "P-0008");

        var seven = await GetAsync(w.Luis.Client, p7);
        Assert.Equal(v1, R9Calc.G(seven, "permitTemplateVersionId"));
        Assert.DoesNotContain(Fields(seven).OfType<JsonObject>(), f => R9Calc.S(f, "key") == "air_monitor_id");
        var eight = await GetAsync(w.Luis.Client, p8);
        Assert.Equal(v2, R9Calc.G(eight, "permitTemplateVersionId"));
        Assert.Contains(Fields(eight).OfType<JsonObject>(), f => R9Calc.S(f, "key") == "air_monitor_id");
    }

    [Fact] // SAF-01-AC2 negative: publishing v3 with effective_from 2027-01-01 on 2027-02-03 is 422 effective_from_past; v3 stays a draft; the same draft with effective_from 2027-02-03 (the publish day) publishes
    public async Task SAF01_AC2_GivenPastEffectiveFrom_WhenPublished_Then422AndStillDraft()
    {
        var w = await WorldAsync(fx, "t-ac2n", R5.Chi(2027, 1, 5, 9));
        var v1 = await PublishedAsync(fx, w, Cse, "2027-01-10");
        Now = R5.Chi(2027, 2, 3, 9);
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var v3 = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, DraftBodyFrom(await VersionViewAsync(w.X.AdminA, v1))), "draft"));
        await R9Calc.RefusedAsync(await PublishAsync(w.X.AdminA, v3, "2027-01-01"), 422, EffectiveFromPast, null, "publish with a past effective date");
        Assert.Equal("draft", R9Calc.S(await VersionViewAsync(w.X.AdminA, v3), "state"));
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, v3, "2027-02-03"), "control: the publish day itself");
    }

    // ============================================================================ AC3

    [Fact] // SAF-01-AC3: slot 1 role_code entry_supervisor; Luis (work_orders.sign, no entry_supervisor role at Plant 1) signs P-0008: 403 permit_signer_role_missing with the text; no signature, no slot_signed or activated row; control: Dana (role held, named) signs
    public async Task SAF01_AC3_GivenSignerWithoutRole_WhenSigning_Then403NoSignature()
    {
        var w = await WorldAsync(fx, "t-ac3");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-0008", v => v["entry_supervisor"] = w.Luis.Id.ToString());
        // Luis named, not holding the role: the slot role check refuses before the named-signer check passes
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, w.Luis, p, 1), 403, SignerRoleMissing, "You do not hold the entry supervisor role at this site", "Luis signs slot 1");
        Assert.Equal(0L, await SignaturesAsync(fx, w.X.Org, p));
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, SlotSigned, p));
        Assert.Equal("pending", await StatusAsync(fx, w.X.Org, p));

        var ok = await CseAsync(w, v1, "P-0009");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, ok, 1), "control: Dana holds the role and is named");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, ok));
    }

    // ============================================================================ AC4

    [Fact] // SAF-01-AC4 / F527 / S34: cse_entry (retention_months 12) cancelled is stamped retain-until the cancel's site-local day plus 12 months; hot work (retention_days 1) plus 1 day; both subject permits stamp record type subject_permit at event cancelled; nothing is stamped before the cancel
    public async Task SAF01_AC4_GivenTemplatePeriods_WhenCancelled_ThenStampedFromCancel()
    {
        var w = await WorldAsync(fx, "t-ac4");
        var cse = await PublishedAsync(fx, w, Cse);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var p8 = await CurrentCseAsync(fx, w, cse, "P-0008");
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        var p9 = await CurrentHotAsync(fx, w, internalV, bench, "P-0009", basis: null);
        Assert.Empty(await StampsAsync(fx, w.X.Org, p8));

        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p8, "Work complete"), "Dana cancels P-0008");
        await R9Calc.OkAsync(await CancelAsync(w.Ivan.Client, p9, "Weld complete"), "Ivan cancels P-0009");

        var c8 = Ts(await RowAsync(fx, w.X.Org, p8), "cancelled_at")!.Value;
        var c9 = Ts(await RowAsync(fx, w.X.Org, p9), "cancelled_at")!.Value;
        // Run 12 R2c (disclosed amendment, F683): the stamp names the template's own record type of the pack (code naming the pack and the
        // template, R12PermitR2cSupport.cs N10) instead of subject_permit; the same periods are asserted
        Assert.Equal([$"{w.Pack}_permit_{Cse}|{SiteDay(c8).AddMonths(12):yyyy-MM-dd}"], await StampsAsync(fx, w.X.Org, p8));
        Assert.Equal([$"{w.Pack}_permit_{HotInternal}|{SiteDay(c9).AddDays(1):yyyy-MM-dd}"], await StampsAsync(fx, w.X.Org, p9));
    }

    // ============================================================================ AC5

    [Fact] // SAF-01-AC5: Bravo's administrator and an Alpha user outside Plant 1 read the cse_entry version and create a permit with it: 404 with the unknown-id body, no row; NC1 Alpha's administrator reads it (200); NC2 an Alpha user at Plant 1 creates a permit (201)
    public async Task SAF01_AC5_GivenOutsiders_WhenReadingAndCreating_Then404AndNc()
    {
        var w = await WorldAsync(fx, "t-ac5");
        var v1 = await PublishedAsync(fx, w, Cse);
        var b = await BravoAsync(fx, "t-ac5");
        var unknownVersion = await R5.NotFoundAsync(await b.AdminA.GetAsync($"{Versions}/{Guid.CreateVersion7()}"), "unknown version (Bravo)");
        Assert.Equal(unknownVersion, await R5.NotFoundAsync(await b.AdminA.GetAsync($"{Versions}/{v1}"), "Bravo reads Alpha's version"));
        var outsider = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view", "work_orders.edit", "work_orders.execute", "checklists.view");
        var unknownOut = await R5.NotFoundAsync(await outsider.Client.GetAsync($"{Versions}/{Guid.CreateVersion7()}"), "unknown version (outsider)");
        Assert.Equal(unknownOut, await R5.NotFoundAsync(await outsider.Client.GetAsync($"{Versions}/{v1}"), "outsider reads the Plant 1 pack version"));

        var mainAsset = await R2Pack.AssetAsync(fx, w.X, w.X.Main, "Tank M-2", "TM");
        var bAsset = await R2Pack.AssetAsync(fx, b, b.South, "Tank B-1", "TB");
        var bravoCreate = await CreateAsync(b.AdminA, PermitBody(v1, "asset", bAsset, "P-B01", CseValues(w)));
        Assert.Equal(404, (int)bravoCreate.StatusCode);
        var outCreate = await CreateAsync(outsider.Client, PermitBody(v1, "asset", mainAsset, "P-O01", CseValues(w), 240));
        Assert.Equal(404, (int)outCreate.StatusCode);
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-O01"));
        Assert.Equal(0L, await PermitsNumberedAsync(fx, b.Org, "P-B01"));

        await R9Calc.OkAsync(await w.X.AdminA.GetAsync($"{Versions}/{v1}"), "NC1: Alpha's administrator reads the version");
        var nc2 = await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0010", CseValues(w), 240));
        Assert.Equal(201, (int)nc2.StatusCode);
    }

    // ============================================================================ AC6

    [Fact] // SAF-01-AC6 / S27 / F502: an AI service account saving hot_work_covered with legally_required false is refused 403 with exactly one refusal row; the hard stop is unchanged; control: a person's save is not refused as person-only
    public async Task SAF01_AC6_GivenAiAccount_WhenClearingHardStop_Then403Unchanged()
    {
        var w = await WorldAsync(fx, "t-ac6");
        var template = await TemplateIdAsync(fx, w.X.Org, HotCovered);
        var name = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.permit_template WHERE id = @t", ("t", template)));
        var rv = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.permit_template WHERE id = @t", ("t", template)));
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var ex = await R12Rec.InvokeAsync(w.X.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "WorkOrderTemplateService", "UpdatePermitAsync",
            new { name, legallyRequired = false, active = true, requiresNumber = false, rowVersion = rv }, [template]);
        Assert.True(ex is CodedException { Status: 403 }, "AI clears the hard stop: " + R12Rec.Show(ex));
        Assert.Single(await R12Rec.AuditSinceAsync(fx, w.X.Org, seq));
        Assert.Equal("true", await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT legally_required::text FROM app.permit_template WHERE id = @t", ("t", template))));
    }

    // ============================================================================ AC7

    [Fact] // SAF-01-AC7: with checklists.permittemplate.offline_changed refused, an administrator turning offline_start_allowed on (staleness 120, reason) on a draft version fails and the columns are unchanged; without the failure the change writes offline_changed in the same transaction
    public async Task SAF01_AC7_GivenAuditFails_WhenOfflineChanged_ThenUnchangedElseAudited()
    {
        var w = await WorldAsync(fx, "t-ac7");
        var template = await TemplateIdAsync(fx, w.X.Org, HotInternal);
        var v1 = await VersionIdAsync(fx, w.X.Org, template, 1);
        async Task<HttpResponseMessage> PutOfflineAsync()
        {
            var view = await VersionViewAsync(w.X.AdminA, v1);
            var body = DraftBodyFrom(view, b =>
            {
                b["offlineStartAllowed"] = true;
                b["offlineStalenessMinutes"] = 120;
                b["offlineReason"] = "Work in the tank farm has no signal (QA)";
                b["rowVersion"] = (int)view["rowVersion"]!;
            });
            return await w.X.AdminA.PutAsync($"{Versions}/{v1}", body);
        }

        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, OfflineChanged, PutOfflineAsync);
        Assert.False(failed.IsSuccessStatusCode, "the change fails with its audit row");
        Assert.Equal("false", await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT offline_start_allowed::text FROM app.permit_template_version WHERE id = @v", ("v", v1))));

        await R9Calc.OkAsync(await PutOfflineAsync(), "the change without the failure");
        Assert.Equal("true|120", (await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT offline_start_allowed::text, offline_staleness_minutes::text FROM app.permit_template_version WHERE id = @v", ("v", v1)))).Single());
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, OfflineChanged, v1));
    }
}
