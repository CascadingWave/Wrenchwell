using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 review fix round 1 (orchestrator relay 2026-11-21 19:10; fix1_brief.md), red first: one test per fix item of the R1 review
/// (8c350fdf) and the R2 review (8c350fdf..9072eaf8), named Fix1_&lt;item&gt;_&lt;what&gt;. Each test says in its comment the item, the review
/// that raised it and why it is red on the code of 01c6dae3. Builds on F13 (FleetR1Support.cs) and F2 (FleetR2Support.cs); synthetic data
/// only; dates through F13.At / D (the scenario year), never a literal year. QA seams the Developer builds to (or raises at Gate 4):
/// S1 (2a). PackClassAssetList.MaxRows becomes a settable static (property or non-const static field, public or internal-visible); the test sets
///     it to 2 by reflection inside try/finally (so this file compiles against today's const) and restores it.
/// S2 (2c). The vehicle list's "today" is the application clock (IClock, the scenario clock of these tests) converted to the vehicle's
///     site-local date (SiteDateMath or SQL AT TIME ZONE of that instant), never DateTime.UtcNow and never the database now().
/// S3 (2d). The records.packrecord.created payload's snapshot rows carry source_basis "current_at_entry" for asset.serial_number (and make,
///     model); the tag and attribute rows do not (they are as-of).
/// S4 (2e). The out_of_service_order refusal is a 422 naming blockerKind (errors.blockerKind).
/// S5 (3a). "Staff-entered" is read either way the Developer settles it (source staff_entered, or any signed-in person with requests.triage):
///     the control enters the request for a caller (enteredFor), which is both.
/// S6 (3c). The foreign workOrderId refusal is a 422 naming workOrderId (field error or coded body naming it).
/// S7 (3f). The chosen-defect-without-hold refusal is a 409 (code not fixed by the brief: any 409, never a 500).
/// S8 (F1275). A password session that sends signature.confirm false is 422 signature_confirm_required (POST /fleet/dvir and the review).
/// </summary>
public sealed class FleetFix1Tests(TestDatabase fx)
{
    // ============================================================================================ R1

    // ------------------------------------------------------------------------------------------- 2a

    private static int SwapMaxRows(int value)
    {
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var t = typeof(Wrenchwell.Modules.Assets.PackClassAssetList);
        if (t.GetProperty("MaxRows", any) is { CanWrite: true } p)
        {
            var old = (int)p.GetValue(null)!;
            p.SetValue(null, value);
            return old;
        }

        if (t.GetField("MaxRows", any) is { IsLiteral: false, IsInitOnly: false } f)
        {
            var old = (int)f.GetValue(null)!;
            f.SetValue(null, value);
            return old;
        }

        Assert.Fail("seam S1 (fix 2a): PackClassAssetList.MaxRows is a settable static (today it is a const), so a test can lower the page cap");
        return 0;
    }

    [Fact] // Fix 2a (MEDIUM, R1 review of 8c350fdf): GET /fleet/vehicles takes the 500-row cap in tag order BEFORE the site filter. With the cap at 2, A-001 and A-002 at Depot North and Z-003 at Depot South: a Depot South only reader gets Z-003, and siteId=South gets it too; Dana (all sites) still gets 2 rows (control). Red now: MaxRows is a const (seam S1); with the seam the capped tag-ordered page holds only the North vehicles and the South reader gets an empty list
    public async Task Fix1_2a_GivenCapBelowEarlierTags_WhenSiteOnlyReaderLists_ThenOwnSiteVehicleListed()
    {
        var w = await WorldAsync(fx, "x2a", At(2, 2, 9), alsoSouth: true);
        await VehicleAsync(fx, w, "A-001");
        await VehicleAsync(fx, w, "A-002");
        var z = await VehicleAsync(fx, w, "Z-003", site: w.South);
        var bea = await R4P.PersonAsync(fx, w.X, "Bea", [w.South], "fleet.view", "assets.view");
        var old = SwapMaxRows(2);
        try
        {
            var mine = await R9Calc.ListAsync(bea.Client, $"{F13.V1}/fleet/vehicles");
            Assert.Equal(new Guid?[] { z }, mine.Select(r => R9Calc.G(r, "id")).ToArray());
            var southOnly = await R9Calc.ListAsync(w.Dana, $"{F13.V1}/fleet/vehicles?siteId={w.South}");
            Assert.Equal(new Guid?[] { z }, southOnly.Select(r => R9Calc.G(r, "id")).ToArray());
            Assert.Equal(2, (await R9Calc.ListAsync(w.Dana, $"{F13.V1}/fleet/vehicles")).Length); // control: the cap still applies
        }
        finally
        {
            SwapMaxRows(old);
        }
    }

    // ------------------------------------------------------------------------------------------- 2b

    /// <summary>The Fleet header only (no content key) under <paramref name="code"/> and <paramref name="version"/> (the FLT-09 AC3 pattern).</summary>
    private static JsonObject HeaderOnly(string code, string version, string? from)
    {
        var root = FleetRoot();
        root["pack"]!["code"] = code;
        var content = Content(root);
        content["version"] = version;
        if (from is not null)
        {
            content["effectiveFrom"] = from;
            content["releasedOn"] = from;
        }

        foreach (var key in content.Select(p => p.Key).ToList())
            if (!PackManifestKeys.Metadata.Contains(key)) content.Remove(key);
        return root;
    }

    /// <summary>A hold clearance rule for <paramref name="reasonCode"/> with <paramref name="allowOverride"/> and the pack's own certification type.</summary>
    private static string RuleFile(JsonObject root, string reasonCode, bool allowOverride)
    {
        var certType = reasonCode + "_cert";
        Content(root)["certification_types"] = new JsonArray
        {
            new JsonObject { ["code"] = certType, ["label"] = "Repair certification (QA " + reasonCode + ")", ["citation"] = "none stated" },
        };
        Content(root)["status_clearance_rules"] = new JsonArray
        {
            new JsonObject
            {
                ["record_type"] = "hold", ["status_code"] = "cleared", ["certification_type"] = certType, ["template_code"] = reasonCode,
                ["allow_override"] = allowOverride, ["citation"] = "none stated",
            },
        };
        return root.ToJsonString();
    }

    private static Task<string> StampAsync(TestDatabase fx, Guid org, Guid hold) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(content_version_id::text, '') || '|' || coalesce(clearance_rule_snapshot ->> 'allow_override', '') FROM app.hold WHERE id = @h", ("h", hold)));

    [Fact] // Fix 2b (MEDIUM, R1 review of 8c350fdf): a new hold stamps the content version in force by effective date, not the version pinned at the pack's switch-on (PackContentPins.SwitchedOn). Pack on at Depot North on 2 May under 1.0.1 (allow_override false); 1.0.2 (allow_override true) loads effective 4 May without a re-switch; a hold placed on 5 May stamps 1.0.1 and its snapshot says false, and its clear by override is 409 hold_clearance_override_not_allowed. Red now: Holds.cs reads the latest version by effective date, so the hold stamps 1.0.2, the snapshot says true and the override clears it
    public async Task Fix1_2b_GivenPinnedVersionAndNewerLoaded_WhenHoldPlaced_ThenPinnedVersionAndRule()
    {
        await R2Pack.EnsureTestPackAsync(fx);
        var w = await WorldAsync(fx, "x2b", At(5, 2, 8));
        var code = NewCode();
        var reasonCode = "qa13_hold_" + Hex(6);
        Assert.Equal(PackFileOutcome.Loaded, (await LoadTextAsync(code, RuleFile(HeaderOnly(code, "1.0.1", null), reasonCode, allowOverride: false))).Outcome);
        var packId = await R12Pack.PackIdAsync(fx, code);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, "Hold rules for Depot North (QA fix 2b)"), "rule pack on at Depot North (pins 1.0.1)");
        var v1 = await R12Pack.ContentVersionIdAsync(fx, code, "1.0.1");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var reason = await R5.ListValueAsync(fx, w.X, "Hold reason", reasonCode, "DVIR defect awaiting certification");

        Now = At(5, 4, 9);
        Assert.Equal(PackFileOutcome.Loaded, (await LoadTextAsync(code, RuleFile(HeaderOnly(code, "1.0.2", D(5, 4)), reasonCode, allowOverride: true))).Outcome);

        Now = At(5, 5, 9);
        var hold = await HoldOnAsync(fx, w, t101, reason);
        Assert.Equal(v1 + "|false", await StampAsync(fx, w.Org, hold));
        await R9Calc.OkAsync(await R5.RestoreAsync(w.Dana, hold), "restore the hold");
        await R9Calc.RefusedAsync(await R5.ClearAsync(w.Dana, hold, null, "Yard check done; asking for an override"), 409, OverrideNotAllowed, null,
            "the pinned rule (1.0.1) allows no override");
    }

    // ------------------------------------------------------------------------------------------- 2c

    [Fact] // Fix 2c (LOW, R1 review of 8c350fdf): the vehicle list reads attributes and couplings "as of today" by the UTC date. At 9 February 19:00 Chicago (10 February 01:00 UTC) T-114 shows company number AF-114 (AF-999 is effective 10 February) and is coupled to TR-1 (coupling ended 9 February); control at 10 February 10:00 Chicago: AF-999 and no unit. Red now: the list uses DateTime.UtcNow (seam S2: the application clock, site-local), so neither the scenario date nor the site date is read
    public async Task Fix1_2c_GivenEveningInChicago_WhenVehiclesListed_ThenSiteLocalDateDecides()
    {
        var w = await WorldAsync(fx, "x2c", At(2, 1, 9));
        var t114 = await TruckAsync(fx, w, "T-114");
        var tr1 = await VehicleAsync(fx, w, "TR-1");
        var kind = await PackListLabelAsync(fx, w.Org, CouplingKinds, "Tractor and semitrailer");
        Now = At(2, 10, 10);
        await CoupledAsync(w.Dana, t114, tr1, D(2, 1), D(2, 9), kind);
        await R9Calc.OkAsync(await BatchAsync(w.Dana, t114, BatchBody(D(2, 10), "changed", "Unit renumbered by the fleet manager in February", (CompanyNumber, "AF-999"))),
            "AF-999 from 10 February");

        async Task<JsonObject> RowAsync()
        {
            var items = await R9Calc.ListAsync(w.Dana, $"{F13.V1}/fleet/vehicles?siteId={w.North}");
            return Assert.Single(items, i => R9Calc.G(i, "id") == t114);
        }

        static string[] Units(JsonObject row) => [.. (row["coupledNow"] as JsonArray ?? []).Select(u => ((string?)u ?? string.Empty).ToLowerInvariant())];

        Now = At(2, 9, 19); // set-up: the clock moved back to the Chicago evening (the batch above needed its effective date not in the future)
        Assert.Equal(Date(2, 10), DateOnly.FromDateTime(Now.UtcDateTime)); // the instant is already 10 February in UTC
        var evening = await RowAsync();
        Assert.Equal("AF-114", (string?)evening["attributes"]?[CompanyNumber]);
        Assert.Contains(tr1.ToString(), Units(evening));

        Now = At(2, 10, 10); // control: both dates are 10 February
        var morning = await RowAsync();
        Assert.Equal("AF-999", (string?)morning["attributes"]?[CompanyNumber]);
        Assert.DoesNotContain(tr1.ToString(), Units(morning));
    }

    // ------------------------------------------------------------------------------------------- 2d

    [Fact] // Fix 2d (LOW, R1 review of 8c350fdf; Developer decision F1274): make, model and serial number are the CURRENT asset values while the record says as-of occurred-at; the snapshot audit labels them source_basis current_at_entry (no history table); the tag and attribute rows are as-of. Red now: the snapshot rows of records.packrecord.created carry field, source, as_of and value only (no source_basis)
    public async Task Fix1_2d_GivenSnapshotRecord_WhenCreated_ThenSerialRowLabelledCurrentAtEntry()
    {
        var w = await WorldAsync(fx, "x2d", At(2, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        await TagFromYearStartAsync(fx, t101, "T-101");
        Now = At(2, 1, 10);
        var rec = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-X2D", NoteFields(At(2, 1, 9, 30))));
        var text = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(new_value::text, ' '), '') FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", PackRecordCreated), ("r", rec)));
        var payload = JsonNode.Parse(text) as JsonObject;
        var rows = (payload?["snapshot"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        JsonObject RowOf(string field) => Assert.Single(rows, r => (string?)r["field"] == field);
        Assert.Equal("current_at_entry", (string?)RowOf("serial_number")["source_basis"]);
        Assert.NotEqual("current_at_entry", (string?)RowOf("asset_tag")["source_basis"]);
        Assert.NotEqual("current_at_entry", (string?)RowOf("owner_name")["source_basis"]);
    }

    // ------------------------------------------------------------------------------------------- 2e

    [Fact] // Fix 2e (NIT, R1 review of 8c350fdf): a disposal decision of blocker kind out_of_service_order is refused up front (no guard emits it until R4) with 422 naming blockerKind; no decision row; control: the out_of_service decision of the same episode is 201. Red now: the kind passes the kind check and the refusal names blockerId ("No open blocker of this kind"), not blockerKind
    public async Task Fix1_2e_GivenOutOfServiceOrderKind_WhenDecisionRecorded_Then422OnBlockerKind()
    {
        var w = await WorldAsync(fx, "x2e", At(5, 1, 9), alsoSouth: true);
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        Now = At(5, 2, 9);
        await OutOfServiceAsync(fx, w, t101);
        Now = At(5, 8, 10);
        var blockers = await BlockersAsync(await DisposeAsync(hannah.Client, w.Dana, t101, RealDay(-2), await ReasonAsync(fx, w, "sold")), "dispose while out of service");
        var episode = R9Calc.G(Assert.Single(blockers, b => R9Calc.S(b, "kind") == "out_of_service"), "id")!.Value;

        var errors = await ErrorsAsync(await DecideAsync(hannah.Client, t101, "out_of_service_order", episode, "Roadside order lifted; vehicle sold for parts"),
            "a decision of kind out_of_service_order");
        Assert.True(errors.ContainsKey("blockerKind"), "the refusal names blockerKind: " + string.Join(", ", errors.Keys));
        Assert.Equal(0L, await DecisionRowsAsync(fx, w.Org, t101));

        await R12Rec.CreatedAsync(await DecideAsync(hannah.Client, t101, "out_of_service", episode, "Vehicle sold; the out-of-service episode ends with it"), "control: the out_of_service decision");
        Assert.Equal(1L, await DecisionRowsAsync(fx, w.Org, t101));
    }

    // ------------------------------------------------------------------------------------------- PLAUSIBLE (decided: keep F1233; race fixed)

    [Fact] // PLAUSIBLE Couplings.cs 64-69 (R1 review of 8c350fdf; decided keep, F1233): a regression test of the chosen behaviour: a coupling kind value from a list whose code does not end in coupling_kinds (fleet_disposal_reasons) is 422 naming couplingKindValueId and writes nothing; a value of the pack list fleet_coupling_kinds is accepted (201). NOT red now: this guards the kept behaviour (green on 01c6dae3 by design)
    public async Task Fix1_Plausible_Couplings_GivenKindFromOtherList_WhenCoupled_Then422AndPackKindAccepted()
    {
        var w = await WorldAsync(fx, "xpc", At(2, 25, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var tr220 = await VehicleAsync(fx, w, "TR-220");
        var notAKind = await ReasonAsync(fx, w, "sold");
        var tractor = await PackListLabelAsync(fx, w.Org, CouplingKinds, "Tractor and semitrailer");
        Now = At(3, 25, 9);
        var errors = await ErrorsAsync(await CoupleAsync(w.Dana, t101, tr220, D(3, 1), null, notAKind), "a coupling kind from the disposal reasons");
        Assert.True(errors.ContainsKey("couplingKindValueId"), "the refusal names couplingKindValueId: " + string.Join(", ", errors.Keys));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_coupling WHERE asset_lo_id IN (@a, @b) OR asset_hi_id IN (@a, @b)", ("a", t101), ("b", tr220)));
        await CoupledAsync(w.Dana, t101, tr220, D(3, 1), null, tractor);
    }

    [Fact] // PLAUSIBLE ClassMeters.cs 24 (R1 review of 8c350fdf): check-then-insert on ux_meter_code: two concurrent "Add engine-hour meter" saves both succeed and create ONE meter (23505 read as already provisioned) and one assets.meter.class_provisioned row. The interleaving is forced (a BEFORE INSERT trigger on app.meter sleeps 1.5 s for this vehicle only, dropped after), so both pass the existence check. Red now: the second insert fails 23505 and answers 500
    public async Task Fix1_Plausible_ClassMeters_GivenTwoSavesAtOnce_WhenEngineHourMeterAdded_ThenOneMeter()
    {
        var w = await WorldAsync(fx, "xpm", At(2, 2, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var name = "qa_r13_slow_meter_" + Hex(8);
        await fx.SuperExecAsync($"""
            CREATE FUNCTION app.{name}() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN IF NEW.asset_id = '{t101}'::uuid THEN PERFORM pg_sleep(1.5); END IF; RETURN NEW; END $f$
            """);
        await fx.SuperExecAsync($"CREATE TRIGGER {name} BEFORE INSERT ON app.meter FOR EACH ROW EXECUTE FUNCTION app.{name}()");
        HttpResponseMessage[] both;
        try
        {
            var path = $"{F13.Assets}/{t101}/class-meters/engine_hours";
            both = await Task.WhenAll(w.Dana.Clone(Host(fx)).PostAsync(path, new { }), w.Dana.Clone(Host(fx)).PostAsync(path, new { }));
        }
        finally
        {
            await fx.SuperExecAsync($"DROP TRIGGER IF EXISTS {name} ON app.meter");
            await fx.SuperExecAsync($"DROP FUNCTION IF EXISTS app.{name}()");
        }

        foreach (var r in both) Assert.True(r.IsSuccessStatusCode, $"both saves succeed: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        Assert.Single(await CodedMetersAsync(fx, w.Org, t101), m => m.Split('|')[2] == "engine_hours");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value ->> 'asset_id' = @t AND new_value ->> 'code' = 'engine_hours'",
            ("a", MeterProvisioned), ("t", t101.ToString())));
    }

    // ============================================================================================ R2

    private static Task<HttpResponseMessage> StaffEnteredRequestAsync(TestDatabase fx, ApiClient c, Guid org, Guid site, Guid asset, string description, string group) =>
        RequestBodyAsync(fx, c, org, site, asset, description, group, new { name = "Marcus Reyes (yard caller)" });

    private static async Task<HttpResponseMessage> RequestBodyAsync(TestDatabase fx, ApiClient c, Guid org, Guid site, Guid asset, string description, string group, object? enteredFor)
    {
        var location = Guid.Parse(await fx.AsAppAsync(org, x => Sql.ScalarAsync<string>(x, "SELECT location_id::text FROM app.asset WHERE id = @a", ("a", asset))));
        return await R9Calc.OpPostAsync(c, Requests, new Dictionary<string, object?>
        {
            ["siteId"] = site, ["locationId"] = location, ["assetId"] = asset, ["description"] = description, ["suggestedUrgency"] = "normal", ["safetyConcern"] = false,
            ["defectReport"] = true, ["defectGroupCode"] = group, ["enteredFor"] = enteredFor,
        });
    }

    // ------------------------------------------------------------------------------------------- 3a

    [Fact] // Fix 3a (HIGH, RS roles; R2 review of 8c350fdf..9072eaf8): AutoAsync converts a defectReport request for ANY caller with requests.create. Priya (Operator and Driver, no requests.triage) posts a defect request on T-114 with auto-convert on (default): the request stays new, no dvir record, no hold, no work order; control: Sofia (requests.triage) entering a defect request for a caller is converted_to_record. Red now: Priya's request is converted_to_record with a record, a hold and a work order
    public async Task Fix1_3a_GivenOperatorWithoutTriage_WhenDefectRequestPosted_ThenNotAutoConverted()
    {
        var d = await DvirWorldAsync(fx, "x3a");
        var priya = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Priya", d.North);
        var sofia = await ReviewerAsync(fx, d.W.X, "Sofia", d.North);
        await MoveAsync(fx, d.W, At(3, 8, 11, 15));

        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, priya.Client, d.Org, d.North, d.T114, "Fifth wheel lock looks cracked", defectReport: true, group: "coupling"),
            "Priya reports the cracked lock"));
        Assert.Equal("new|", await RequestRowAsync(fx, d.Org, request));
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        Assert.Empty(await HoldRowsAsync(fx, d.Org, d.T114));
        Assert.Equal(0L, await WorkOrdersOnAssetAsync(fx, d.Org, d.T114));

        var staff = R9Calc.Id(await R12Rec.CreatedAsync(await StaffEnteredRequestAsync(fx, sofia.Client, d.Org, d.North, d.T114, "Caller says the fifth wheel lock is cracked", "coupling"),
            "control: Sofia enters the defect for a caller"));
        Assert.Equal("converted_to_record", (await RequestRowAsync(fx, d.Org, staff)).Split('|')[0]);
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
    }

    // ------------------------------------------------------------------------------------------- 3b

    [Fact] // Fix 3b (MEDIUM, RS signatures; R2 review of 8c350fdf..9072eaf8): reported_by of a converted request is the converting actor, not the requester. Alice (requests.create and the certifier template) submits, Bob (requests.triage) converts, the order completes: Alice's certification is 403 certification_separation with no certification row; Carol (another certifier) certifies and the hold clears. Red now: reported_by and created_by are Bob, so Alice certifies her own report (201)
    public async Task Fix1_3b_GivenRequesterIsCertifier_WhenTriagerConverted_ThenRequesterSeparated()
    {
        var d = await DvirWorldAsync(fx, "x3b");
        var alice = await CertifierAsync(fx, d.W, "Alice", [d.North], [d.North], "requests.view", "requests.create");
        var bob = await ReviewerAsync(fx, d.W.X, "Bob", d.North);
        var carol = await CertifierAsync(fx, d.W, "Carol", [d.North], [d.North]);
        await MoveAsync(fx, d.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, alice.Client, d.Org, d.North, d.T114, "Fifth wheel lock looks cracked", defectReport: false),
            "Alice's request"));
        await MoveAsync(fx, d.W, At(3, 8, 13));
        await R12Rec.CreatedAsync(await ConvertAsync(bob.Client, request, ConvertBody(FifthWheel)), "Bob converts");
        var record = Guid.Parse((await RequestRowAsync(fx, d.Org, request)).Split('|')[1]);
        var defect = (await DefectIdsAsync(fx, d.Org, record)).Single();
        var hold = await HoldOfDefectAsync(fx, d.Org, defect);
        var wo = (await WorkOrdersOfAsync(fx, d.Org, record)).Single();
        await MoveAsync(fx, d.W, At(3, 9, 14));
        await OrderStatusAsync(fx, wo, "completed");

        await R9Calc.RefusedAsync(await CertifyAsync(alice.Client, record, CertBody("certified", [defect], workOrder: wo)), 403, Separation, null, "the requester certifies");
        Assert.Equal(0L, await CertCountAsync(fx, d.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, d.Org, hold));
        await CertifiedAsync(carol.Client, record, CertBody("certified", [defect], workOrder: wo), "control: Carol certifies");
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
    }

    // ------------------------------------------------------------------------------------------- 3c

    private sealed record Rep(Dv D, R2Pack.Person Sofia, Guid Report, Guid Defect, Guid Hold, Guid Wo);

    /// <summary>Jamal's report on T-114 (8 March 18:20) with <paramref name="defects"/> (default the marker lamp), the first defect's hold and the order; Sofia certifier at Depot North.</summary>
    private async Task<Rep> ReportAsync(string key, params Df[] defects)
    {
        var d = await DvirWorldAsync(fx, key);
        var sofia = await SofiaAsync(fx, d.W);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, defects.Length == 0 ? [MarkerLamp] : defects));
        var e = (await DefectIdsAsync(fx, d.Org, id))[0];
        return new Rep(d, sofia, id, e, await HoldOfDefectAsync(fx, d.Org, e), (await WorkOrdersOfAsync(fx, d.Org, id)).Single());
    }

    [Fact] // Fix 3c (MEDIUM, RS signatures; R2 review of 8c350fdf..9072eaf8): body.workOrderId is client supplied and stored as the linked order unchecked. With the defect's own order completed, a certification naming another (completed) work order of the organization is 422 naming workOrderId: no certification row, the hold stays active. Red now: the foreign id is stored as linked_work_order_id and the certification clears the hold (201)
    public async Task Fix1_3c_GivenForeignWorkOrderId_WhenCertified_Then422NoCertification()
    {
        var r = await ReportAsync("x3c1");
        var foreign = await OrderAsync(fx, r.D.W.X, r.D.North, "Unrelated brake job on another unit");
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 30));
        await OrderStatusAsync(fx, r.Wo, "completed");
        await OrderStatusAsync(fx, foreign, "completed");
        var text = await R9Calc.RefusedAsync(await CertifyAsync(r.Sofia.Client, r.Report, CertBody("certified", [r.Defect], workOrder: foreign)), 422, null, null,
            "a certification naming a work order that is not the defect's");
        Assert.Contains("workOrderId", text, StringComparison.Ordinal);
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
    }

    [Fact] // Fix 3c (MEDIUM, RS signatures; R2 review of 8c350fdf..9072eaf8): outcome certified with an empty order set (a defect with no work_order_ref, set-up SQL) is 409 certification_work_order_not_completed: no certification row, the hold stays active. Red now: an empty order set passes the completed-order check, so the certification is written and the hold is cleared (201)
    public async Task Fix1_3c_GivenDefectWithoutOrderRef_WhenCertified_Then409HoldActive()
    {
        var r = await ReportAsync("x3c2");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record_entry SET fields = fields - 'work_order_ref' WHERE id = @d", ("d", r.Defect)); // set-up, never asserted
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 30));
        await R9Calc.RefusedAsync(await CertifyAsync(r.Sofia.Client, r.Report, CertBody("certified", [r.Defect])), 409, WoNotCompleted, null, "certified with no order");
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
    }

    // ------------------------------------------------------------------------------------------- 3d

    [Fact] // Fix 3d (MEDIUM, RS records; R2 review of 8c350fdf..9072eaf8): a group result "defect" with no defect entry in that group passes. Horn (groups[5]) marked defect with no defect is 422 naming groups[5].result, both with checkKind no_defect and beside a tire defect; nothing written; control: horn defect with its defect entry is accepted (201). Red now: the no_defect report is accepted (201) and the tire report stores horn as a group result defect without a defect
    public async Task Fix1_3d_GivenGroupDefectWithoutEntry_WhenPosted_Then422OnGroupResult()
    {
        var d = await DvirWorldAsync(fx, "x3d");
        await MoveAsync(fx, d.W, At(3, 8, 6, 30));
        Assert.Equal("horn", GroupCodes[5]);
        static void HornDefect(Dictionary<string, object?> b) => ((Dictionary<string, object?>[])b["groups"]!)[5]["result"] = "defect";

        var noDefect = await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, null, d.Jamal.Pin, change: HornDefect)), 422, null, null,
            "no_defect with horn marked defect");
        Assert.Contains("groups[5].result", noDefect, StringComparison.Ordinal);
        var beside = await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], d.Jamal.Pin, change: HornDefect)), 422, null, null,
            "a tire defect with horn marked defect and no horn defect");
        Assert.Contains("groups[5].result", beside, StringComparison.Ordinal);
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));

        await PostedAsync(d.Jamal.Client, DvirBody(d.T114, Now, [HornDead], d.Jamal.Pin), "control: horn defect with its entry");
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org));
    }

    // ------------------------------------------------------------------------------------------- 3e

    [Fact] // Fix 3e (LOW; R2 review of 8c350fdf..9072eaf8): FailedPinAttempts is not reset when a lockout expires. Jamal locks his badge with wrong PINs; past locked_until one wrong PIN is an ordinary wrong PIN (not the locked text), the counter is 1 and the badge is not locked again; his correct PIN then signs (201). Red now: the counter keeps counting past the threshold, the one wrong PIN locks the badge again and the correct PIN is refused 403 pin_invalid (locked)
    public async Task Fix1_3e_GivenExpiredLockout_WhenOneWrongPin_ThenInvalidNotLocked()
    {
        var d = await DvirWorldAsync(fx, "x3e");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var threshold = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold::int FROM app.tenant_configuration"));
        for (var i = 0; i < threshold; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], "0000"))).StatusCode);
        var until = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(to_char(max(locked_until) AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'), '') FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", d.Jamal.Id)));
        Assert.False(string.IsNullOrEmpty(until), "set-up: the wrong PINs locked the badge");

        await MoveAsync(fx, d.W, DateTimeOffset.Parse(until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).AddMinutes(1));
        var wrong = await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], "0000")), 403, PinInvalid, null, "one wrong PIN after the lockout");
        Assert.DoesNotContain(AskAdministrator, wrong, StringComparison.Ordinal);
        Assert.Equal(1, await FailedPinsAsync(fx, d.Org, d.Jamal.Id));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL AND locked_until > @n", ("u", d.Jamal.Id), ("n", Now.ToUniversalTime())));
        await PostedAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], d.Jamal.Pin), "the correct PIN signs");
    }

    // ------------------------------------------------------------------------------------------- 3f

    [Fact] // Fix 3f (LOW; R2 review of 8c350fdf..9072eaf8): a chosen defect with no hold (its hold re-pointed by set-up SQL; the other defect keeps its hold) is a 409, never a 500: no certification row, the other hold stays active. Red now: lockedHolds.First(...) throws InvalidOperationException, answered 500
    public async Task Fix1_3f_GivenChosenDefectWithoutHold_WhenCertified_Then409Not500()
    {
        var r = await ReportAsync("x3f", TireBulge, HornDead);
        var horn = (await DefectIdsAsync(fx, r.D.Org, r.Report))[1];
        var hornHold = await HoldOfDefectAsync(fx, r.D.Org, horn);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.hold SET source_ref_id = gen_random_uuid() WHERE id = @h", ("h", hornHold)); // set-up, never asserted
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 30));
        await OrderStatusAsync(fx, r.Wo, "completed");
        await R9Calc.RefusedAsync(await CertifyAsync(r.Sofia.Client, r.Report, CertBody("certified", [horn], workOrder: r.Wo)), 409, null, null, "a defect without its hold");
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
    }

    // ------------------------------------------------------------------------------------------- NITS

    [Fact] // NIT DvirSignature.Confirm (R2 review of 8c350fdf..9072eaf8; Developer decision F1275): a password session (no PIN) must send signature.confirm true: confirm false is 422 signature_confirm_required with no report; confirm true is 201; a badge session signs with its PIN whatever confirm says (control). Red now: Confirm is never read, so the confirm-false report is accepted (201)
    public async Task Fix1_Nit_F1275_GivenPasswordSessionConfirmFalse_WhenReported_Then422()
    {
        var d = await DvirWorldAsync(fx, "xnc");
        var ana = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Ana", d.North);
        await MoveAsync(fx, d.W, At(3, 8, 6, 30));
        await R9Calc.RefusedAsync(await PostAsync(ana.Client, DvirBody(d.T114, Now, [MarkerLamp], null, change: b => b["signature"] = Sig(null, confirm: false))), 422,
            "signature_confirm_required", null, "a password session that does not confirm");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        await PostedAsync(ana.Client, DvirBody(d.T114, Now, [MarkerLamp], null), "the password session confirms");
        var t200 = await TruckAsync(fx, d.W, "T-200", company: "AF-200");
        await PostedAsync(d.Jamal.Client, DvirBody(t200, Now, [HornDead], d.Jamal.Pin, change: b => b["signature"] = Sig(d.Jamal.Pin, confirm: false)), "control: the badge session signs by PIN");
        Assert.Equal(2L, await DvirCountAsync(fx, d.Org));
    }

    [Fact] // NIT ReviewAsync ~265 (R2 review of 8c350fdf..9072eaf8; with F1275): the signer check runs before the review entry is written: Amara (password session) reviewing Jamal's defect report without confirming is 422 signature_confirm_required with no driver_review entry and no signature; confirming, 201. QA note: the write order itself is not observable through HTTP (the request is one transaction; a failure after the write rolls it back), so this asserts the outcome. Red now: Confirm is never read, so the unconfirmed review is written (201)
    public async Task Fix1_Nit_Review_GivenPasswordSessionConfirmFalse_WhenReviewed_Then422NoEntry()
    {
        var d = await DvirWorldAsync(fx, "xnr");
        var amara = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Amara", d.North);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var report = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var signatures = (await SignatureRowsAsync(fx, d.Org, report)).Count;
        await MoveAsync(fx, d.W, At(3, 9, 5, 55));
        var unconfirmed = ReviewBody("acknowledged", null, null);
        unconfirmed["signature"] = Sig(null, confirm: false);
        await R9Calc.RefusedAsync(await ReviewAsync(amara.Client, report, unconfirmed), 422, "signature_confirm_required", null, "a review that does not confirm");
        Assert.Equal(0L, await EntriesAsync(fx, d.Org, report, "driver_review"));
        Assert.Equal(signatures, (await SignatureRowsAsync(fx, d.Org, report)).Count);
        await R12Rec.CreatedAsync(await ReviewAsync(amara.Client, report, ReviewBody("acknowledged", null, null)), "Amara confirms");
        Assert.Equal(1L, await EntriesAsync(fx, d.Org, report, "driver_review"));
    }

    private static DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static Task<string> DbNowAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')"));

    [Fact] // NIT RecordSigning.cs ~1190 (finding F1265-M; R2 review of 8c350fdf..9072eaf8): certified_at of a policy certification is the database clock in the certifier's transaction, and records.certification.recorded reports the same value. With the scenario clock a year ahead of the database clock: certified_at lies in the database-clock window of the call and the payload's certified_at equals the row's. Red now: certified_at is the application clock (the scenario year) while the payload carries the database clock, so both assertions fail
    public async Task Fix1_Nit_CertifiedAt_GivenPolicyCertification_WhenRecorded_ThenDbClockAndSameInAudit()
    {
        var r = await ReportAsync("xna");
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 30));
        await OrderStatusAsync(fx, r.Wo, "completed");
        var before = Utc(await DbNowAsync(fx, r.D.Org));
        await CertifiedAsync(r.Sofia.Client, r.Report, CertBody("certified", [r.Defect], workOrder: r.Wo), "Sofia certifies repaired");
        var after = Utc(await DbNowAsync(fx, r.D.Org));
        var cert = Guid.Parse(Assert.Single(await CertRowsAsync(fx, r.D.Org)).Split('|')[0]);
        var stored = Utc(await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(certified_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') FROM app.certification WHERE id = @i", ("i", cert))));
        Assert.InRange(stored, before.AddSeconds(-1), after.AddSeconds(1));
        var reported = await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value ->> 'certified_at', '') FROM audit.audit_event WHERE action = @a AND entity_id = @i", ("a", CertificationRecorded), ("i", cert)));
        Assert.False(string.IsNullOrEmpty(reported), "records.certification.recorded carries certified_at");
        Assert.True(Math.Abs((Utc(reported) - stored).TotalMilliseconds) < 1, $"the audit payload reports the stored certified_at: payload {reported}, row {stored:O}");
    }

    // ============================================================================================ live E2E finds (fixed in 030b71b8; green on arrival, disclosed)

    [Fact] // Live E2E find (Run 13 R3, fixed in 030b71b8; Developer, fix round 1): GET /auth/me of a badge session says session.sharedDevice true, so the DVIR screens ask for the PIN; a password session says false. GREEN ON ARRIVAL (disclosed): the fix is already in 030b71b8; this test guards it
    public async Task Fix1_LiveE2E_GivenBadgeAndPasswordSessions_WhenMeRead_ThenSharedDeviceTrueThenFalse()
    {
        var d = await DvirWorldAsync(fx, "xme");
        var ana = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Ana", d.North);
        static async Task<bool?> SharedAsync(ApiClient c)
        {
            var res = await c.GetAsync("/api/v1/auth/me");
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"auth/me: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            return (bool?)JsonNode.Parse(await res.Content.ReadAsStringAsync())?["session"]?["sharedDevice"];
        }

        Assert.True(await SharedAsync(d.Jamal.Client) == true, "a badge session is a shared-device session");
        Assert.True(await SharedAsync(ana.Client) == false, "a password session is not a shared-device session");
    }

    /// <summary>A badge driver (Operator and Driver) at <paramref name="sites"/>, signed in by badge (the F2.BadgeDriverAsync pattern with several sites).</summary>
    private async Task<Driver> BadgeDriverAtAsync(W w, string who, Guid[] sites, string pin)
    {
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@{w.X.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var id = await fx.RunAsync(w.Org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var role = await sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(BaselineRoles.OperatorDriver);
            var invited = await sp.GetRequiredService<UserService>().InviteAsync(
                new InviteUserRequest(name, email, null, role, false, sites, "Test fixture (Run 13 fix round 1 badge driver)", sites[0], IsOperatorDriver: true));
            var user = await db.Set<AppUser>().SingleAsync(u => u.Id == invited.UserId);
            user.Status = "active";
            (await db.Set<Invitation>().SingleAsync(i => i.Id == invited.InvitationId)).Status = "accepted";
            await db.SaveChangesAsync();
            return user.Id;
        });
        var code = await R5Labels.IssueBadgeAsync(w.Dana, id, pin);
        return await BadgeSignInAsync(fx, w.X, name, id, code, pin, "qa-r13-" + Hex(6));
    }

    [Fact] // Live E2E find (Run 13 R3, fixed in 030b71b8; Developer, fix round 1): GET /fleet/dvir/mine without siteId: a badge driver who may execute checklists at ONE Fleet-on site gets 200 with her reports of today there; a badge driver at TWO Fleet-on sites gets 422 naming siteId (and 200 with siteId given, control). GREEN ON ARRIVAL (disclosed): the fix is already in 030b71b8; this test guards it
    public async Task Fix1_LiveE2E_GivenBadgeDriver_WhenMineWithoutSite_Then200OneSiteAnd422TwoSites()
    {
        var d = await DvirWorldAsync(fx, "xmn", alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 6, 30));
        var report = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var mine = await R9Calc.ListAsync(d.Jamal.Client, MinePath());
        Assert.Equal(new Guid?[] { report }, mine.Select(r => R9Calc.G(r, "id")).ToArray());

        var lena = await BadgeDriverAtAsync(d.W, "Lena", [d.North, d.South], JamalPin);
        var res = await lena.Client.GetAsync(MinePath());
        var errors = await ErrorsAsync(res, "the list without siteId at two Fleet-on sites");
        Assert.True(errors.ContainsKey("siteId"), "the refusal names siteId: " + string.Join(", ", errors.Keys));
        Assert.Empty(await R9Calc.ListAsync(lena.Client, MinePath(d.North))); // control: with siteId the list answers (no report of hers)
    }
}
