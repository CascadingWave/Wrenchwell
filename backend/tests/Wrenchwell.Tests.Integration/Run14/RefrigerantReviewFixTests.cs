using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 review fixes (QA H14, red first against 10bd041a), integration layer. Synthetic data only, fixed calendar dates (scenario year Y of
/// R5, and the 2026-11-01 start that precedes the ref.provisional clock template's 2026-11-24 effective date). Reuses R14 (worlds, posts,
/// adopt) and R14R2 (leak worlds, settings, cylinders, documentation, reminder job). QA seams the Developer builds to (or raises at Gate 4):
/// H1. R1-3: a provisional start refused inside CreateClockAsync (409 clock not effective) leaves the next clock of the same scope ordinary.
/// H2. R1-4: the same-version adopt answers 409 already_on_version only when THIS scope's pin came from an adopt (site and organization).
/// H3. R1-5: a post's work order must be at the site of the appliance (another site of the organization is the unknown-id 404).
/// H4. R2-4: the post takes the cylinder advisory lock refrigerant:cylinder:{org}:{cylinder} (RefrigerantAdvisoryLocks.CylinderAsync); a
///     session holding that key makes a post citing the cylinder wait.
/// H5. R2-3: the reminder scan skips rows already reminded before taking its page (setup: 2000 reminded copies by superuser SQL, never asserted).
/// R1-nit (ListOpenAsync Take(500) before the pack-off filter) has no test: 500+ provisional clocks need the port per clock (a review task,
/// clock and audit each); not cheap to set up, skipped and reported.
/// </summary>
public sealed class RefrigerantReviewFixTests(TestDatabase fx)
{
    private static string Lb(string s) => decimal.Parse(s, CultureInfo.InvariantCulture).ToString("0.0000", CultureInfo.InvariantCulture);

    // ================================================================================================ R1-1 inline appliance values

    [Fact] // R1-1: Dana posts 4 lb 8 oz with newAppliance carrying ref_full_charge 10 and ref_refrigerant_type R-404A: the stored row carries full charge 10 and the snapshot the type, no full_charge_unknown warning; a replay of the operation answers 200 with one appliance. Red now: the values are read before the inline appliance exists (full_charge_lb null, snapshot unknown, the warning)
    public async Task FIX_R1_1_GivenInlineApplianceWithValues_WhenPosted_ThenRowCarriesThemAndNoUnknownWarning()
    {
        var w = await WorldAsync(fx, "fx11", At(3, 1, 16));
        var (wc2, cooler) = await EquipmentAsync(fx, w, "WC-2");
        var type = TypeChoice("404A");
        var body = TxBody(null, type, pounds: "4", ounces: "8", occurredAt: At(3, 1, 15),
            newAppliance: NewAppliance("WC-2 circuit 9", cooler, wc2, [Attr(FullCharge, "10"), Attr(RefType, type)]));
        var op = Guid.NewGuid().ToString();
        var answer = await PostedAsync(w.Dana, body, "the inline post with values", op);
        Assert.DoesNotContain(FullChargeUnknown, Warnings(answer));
        var tx = TxId(answer);
        Assert.Equal("10.0000", Lb(await TxColumnAsync(fx, w.Org, tx, "full_charge_lb")));
        Assert.NotEqual("null", await TxColumnAsync(fx, w.Org, tx, "full_charge_history_id"));
        var snapshot = (JsonNode.Parse(await TxColumnAsync(fx, w.Org, tx, "appliance_snapshot")) as JsonObject)!;
        Assert.Equal(type, (string?)snapshot[RefType]);
        Assert.NotEqual("unknown", (string?)snapshot[FullCharge]);

        Is(await PostAsync(w.Dana, body, op), HttpStatusCode.OK, "the replay of the operation");
        Assert.Equal(1L, await AppliancesNamedAsync(fx, w.Org, "WC-2 circuit 9"));
        Assert.Equal(1L, await TxCountAsync(fx, w.Org));
    }

    // ================================================================================================ R1-2 rule-set re-ship with changed dates

    private static string RuleFile(string code, string version, string from, string setFrom, string? setTo = null, string setCitation = "QA synthetic rule citation",
        string valueCitation = "QA synthetic value citation", int value = 15)
    {
        var set = new JsonObject
        {
            ["name"] = code + ".rule.threshold", ["version"] = 1, ["citation"] = setCitation, ["effectiveFrom"] = setFrom,
            ["values"] = new JsonArray { new JsonObject { ["key"] = "weight_threshold_lb", ["kind"] = "number", ["value"] = value, ["citation"] = valueCitation } },
        };
        if (setTo is not null) set["effectiveTo"] = setTo;
        return new JsonObject
        {
            ["pack"] = new JsonObject { ["code"] = code, ["name"] = "QA rule re-ship " + code, ["version"] = version },
            ["content"] = new JsonObject
            {
                ["version"] = version, ["citation"] = "QA synthetic content citation", ["effectiveFrom"] = from, ["releasedOn"] = from, ["summary"] = "QA rule-set re-ship",
                ["ruleSets"] = new JsonArray { set },
            },
        }.ToJsonString();
    }

    [Theory] // R1-2: a cumulative 1.0.1 re-ships rule set (name, version 1) of 1.0.0: identical loads (control); a moved effectiveFrom, an added effectiveTo, a changed set citation or value citation is refused pack_content_registration_failed (the code of a changed same-version value) and the stored version keeps its dates. Red now: SameValuesAsync compares keys, kinds and values only, so the changed dates and citations are silently skipped
    [InlineData("control")]
    [InlineData("effectiveFrom")]
    [InlineData("effectiveTo")]
    [InlineData("setCitation")]
    [InlineData("valueCitation")]
    public async Task FIX_R1_2_GivenSameRuleSetVersionReshipped_WhenDatesOrCitationsChanged_ThenRefused(string change)
    {
        var code = NewCode();
        var from1 = Dy(1, 15);
        var from2 = Dy(2, 1);
        var first = await F13.LoadTextAsync(code, RuleFile(code, "1.0.0", from1, from1));
        Assert.True(first.Outcome == PackFileOutcome.Loaded, "set-up: 1.0.0 loads: " + R12Pack.Show(first));
        var second = change switch
        {
            "effectiveFrom" => RuleFile(code, "1.0.1", from2, from2),
            "effectiveTo" => RuleFile(code, "1.0.1", from2, from1, setTo: Dy(12, 31)),
            "setCitation" => RuleFile(code, "1.0.1", from2, from1, setCitation: "QA synthetic rule citation, revised"),
            "valueCitation" => RuleFile(code, "1.0.1", from2, from1, valueCitation: "QA synthetic value citation, revised"),
            _ => RuleFile(code, "1.0.1", from2, from1),
        };
        var o = await F13.LoadTextAsync(code, second);
        if (change == "control")
        {
            Assert.True(o.Outcome == PackFileOutcome.Loaded, "an identical re-ship loads: " + R12Pack.Show(o));
            return;
        }

        R12Pack.Refused(o, "pack_content_registration_failed");
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(from1 + "|null|QA synthetic rule citation", await Sql.ScalarAsync<string>(super, """
            SELECT effective_from::text || '|' || coalesce(effective_to::text, 'null') || '|' || source_citation FROM rules.rule_set WHERE org_id IS NULL AND name = @n AND version = 1
            """, ("n", code + ".rule.threshold")));
    }

    // ================================================================================================ R1-3 the provisional flag after a refused start

    [Fact] // R1-3: in one unit of work Dana's provisional start on 2026-11-01 (before the ref.provisional template takes effect) is refused 409 after the flag is set; her ordinary ref.provisional_review task created next in the same scope gets a clock that is NOT provisional. Red now: _provisionalNext stays set after the exception and marks the next clock
    public async Task FIX_R1_3_GivenRefusedProvisionalStart_WhenNextClockStartsInSameScope_ThenNotProvisional()
    {
        var w = await WorldAsync(fx, "fx13", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await LikelyCoveredAsync(w, a, Dy(1, 1));
        Exception? refused = null;
        var ex = await AsActorAsync(w.Org, ActorKind.User, w.DanaId, "ui", async sp =>
        {
            refused = await Record.ExceptionAsync(() => sp.GetRequiredService<IProvisionalClockPort>().StartAsync(
                new ProvisionalClockStartRequest(a, new DateOnly(2026, 11, 1), "84_106", "exceedance:fx13-early"), CancellationToken.None));
            await sp.GetRequiredService<Wrenchwell.Modules.Work.ReviewTaskService>().CreateAsync(
                new CreateReviewTask(null, w.Plant1, "asset", a, null, null, ProvisionalReview), CancellationToken.None);
        });
        Assert.True(refused is CodedException { Status: 409 }, "set-up: the early provisional start is refused 409 inside the clock create: " + R12Rec.Show(refused));
        Assert.True(ex is null, "the ordinary review task is created in the same scope: " + R12Rec.Show(ex));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.review_task r JOIN app.review_task_template t ON t.org_id = r.org_id AND t.id = r.template_id WHERE t.code = @c",
            ("c", ProvisionalReview)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_clock WHERE provisional"));
    }

    // ================================================================================================ R1-4 already_on_version per scope

    [Fact] // R1-4: Plant 1 adopts 1.0.2; Plant 2 switched on afterwards is pinned to 1.0.2 by its own switch-on, so an adopt of 1.0.2 there is 422 version_not_newer (not 409 already_on_version); a Bravo site switched on at 1.0.2 is 422 too; Plant 1 again stays 409. Red now: the adopted-audit count ignores scope and site
    public async Task FIX_R1_4_GivenOtherSiteAdopted_WhenSwitchOnPinAdopted_Then422VersionNotNewer()
    {
        var (w, code) = await CopyWorldAsync(fx, "fx14", At(3, 1, 9));
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20));
        Now = At(6, 21, 9);
        var preview = await R9Calc.OkAsync(await PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "the Plant 1 preview");
        var hash = R9Calc.S(preview, "previewHash");
        await R9Calc.OkAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash)), "Plant 1 adopts 1.0.2");

        var root = HvacRoot();
        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        await SwitchOnAsync(w.X, w.PackId, w.Plant2, root);
        Assert.EndsWith("|on|" + v2, Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant2)), StringComparison.Ordinal); // set-up: the switch-on pins 1.0.2
        await R9Calc.RefusedAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant2, v2, hash)), 422, VersionNotNewer, null, "Plant 2 pinned by its own switch-on");
        await R9Calc.RefusedAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash)), 409, AlreadyOnVersion, null, "Plant 1 pinned by its adopt");

        var b = await BravoAsync(fx, "fx14");
        await SwitchOnAsync(b, w.PackId, b.South, root);
        await R9Calc.RefusedAsync(await AdoptAsync(b.AdminA, w.PackId, AdoptBody(b.South, v2, hash)), 422, VersionNotNewer, null, "Bravo pinned by its own switch-on");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Adopted));
    }

    // ================================================================================================ R1-5 the work order of a post

    [Fact] // R1-5: Dana posts on a Plant 1 appliance citing a work order of Plant 2 (same organization): the unknown-id 404 body of an unknown work order; a Bravo work order: the same 404; nothing stored. Control: the Plant 1 order is 201. Red now: the order is checked only under organization RLS (Plant 2 is accepted)
    public async Task FIX_R1_5_GivenWorkOrderOfOtherSiteOrOrg_WhenPosted_ThenSameNotFound()
    {
        var w = await WorldAsync(fx, "fx15", At(3, 1, 16));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        var plant2 = await OrderAsync(fx, w.X, w.Plant2, "Rooftop check at Plant 2");
        var b = await BravoAsync(fx, "fx15");
        var bravo = await OrderAsync(fx, b, b.South, "Bravo order");
        Now = At(3, 1, 16);
        Dictionary<string, object?> Body(Guid wo) => TxBody(a, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 15), workOrder: wo);
        await SameNotFoundAsync(() => PostAsync(w.Dana, Body(Guid.CreateVersion7())), () => PostAsync(w.Dana, Body(plant2)), "a work order of another site");
        await SameNotFoundAsync(() => PostAsync(w.Dana, Body(Guid.CreateVersion7())), () => PostAsync(w.Dana, Body(bravo)), "a work order of another organization");
        Assert.Equal(0L, await TxCountAsync(fx, w.Org, a));
        var plant1 = await OrderAsync(fx, w.X, w.Plant1, "Leak check on RTU-4");
        Now = At(3, 1, 16);
        await PostedAsync(w.Dana, Body(plant1), "NC: the Plant 1 order");
    }

    // ================================================================================================ R2-1 refresh and the seasonal addition

    private static readonly DateOnly R0 = D(300);

    [Fact] // R2-1: a confirmed seasonal addition (6 of 10 lb removed) posted with only the seasonal set approved has a seasonal pass and no leak-rate run; the annualizing set approved, the refresh gives it one leak-rate run with the effective reason seasonal_variance, no season_downgraded. Red now: CurrentRunsAsync counts the seasonal run as current, so the refresh never runs the leak rate
    public async Task FIX_R2_1_GivenOnlySeasonalRun_WhenRefreshed_ThenLeakRateRunAdded()
    {
        var l = await LeakWorldAsync(fx, "fx21a", approve: [SeasonalSet]);
        await AddOkAsync(l, R0, "10.0000", "seasonal_removal", "Season change, charge pulled for winter", direction: "recover");
        var tx = TxId(await AddOkAsync(l, R0.AddDays(30), "6.0000", "seasonal_variance", "Charge returned for the cooling season", confirmed: true));
        Assert.Equal("pass", (await OneCurrentAsync(fx, l.Org, l.A, tx, SeasonalCalc))[2]);
        Assert.Empty(await CurrentAsync(fx, l.Org, l.A, tx, Annualized)); // set-up: no approved annualizing set at the post

        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "annualizing"));
        Now = T(R0.AddDays(31));
        await R9Calc.OkAsync(await RefreshAsync(l.Dana, l.A), "the refresh");
        var leak = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal("seasonal_variance", leak[9]);
        Assert.Equal(0L, await AuditAsync(fx, l.Org, SeasonDowngraded));
        Assert.All(await CurrentAsync(fx, l.Org, l.A, tx, SeasonalCalc), r => Assert.Equal("pass", r[2]));
    }

    [Fact] // R2-1: Pat (refrigerant create, no calculations.create) posts a CONFIRMED seasonal addition (no run at all); Dana's refresh runs it: no refrigerant.transaction.season_downgraded row, the leak run's effective reason stays seasonal_variance, the current seasonal check passes. Red now: the refresh re-runs with SeasonConfirmed null, the check fails season_change_not_confirmed and a false downgrade is audited
    public async Task FIX_R2_1_GivenConfirmedSeasonalWithoutRun_WhenRefreshed_ThenNoDowngrade()
    {
        var l = await LeakWorldAsync(fx, "fx21b");
        var pat = await WithVerbsAsync(fx, l.W, "Pat", [l.W.Plant1], "refrigerant.view", "refrigerant.create", "assets.view");
        await AddOkAsync(l, R0, "10.0000", "seasonal_removal", "Season change, charge pulled for winter", direction: "recover");
        var tx = TxId(await AddOkAsync(l, R0.AddDays(30), "6.0000", "seasonal_variance", "Charge returned for the cooling season", c: pat.Client, confirmed: true));
        Assert.Empty(await CurrentAsync(fx, l.Org, l.A, tx)); // set-up: Pat's post runs nothing (no calculations.create)

        Now = T(R0.AddDays(31));
        await R9Calc.OkAsync(await RefreshAsync(l.Dana, l.A), "the refresh");
        Assert.Equal(0L, await AuditAsync(fx, l.Org, SeasonDowngraded));
        Assert.Equal("seasonal_variance", (await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[9]);
        Assert.Equal("pass", (await OneCurrentAsync(fx, l.Org, l.A, tx, SeasonalCalc))[2]);
        Assert.Equal("seasonal_variance", await TxColumnAsync(fx, l.Org, tx, "reason_code"));
    }

    // ================================================================================================ R2-2 contractor technician name

    [Theory] // R2-2: documentation naming the contractor technician "Al" or "A" (under the M228 3 to 200 rule) is 422 naming contractorTechnicianName, nothing stored; "Eli" is 201. Red now: 1 or 2 characters pass the 1 to 200 check and hit the CHECK, answered 409
    [InlineData("Al")]
    [InlineData("A")]
    [InlineData(" Al ")]
    public async Task FIX_R2_2_GivenShortTechnicianName_WhenDocumented_Then422FieldError(string tech)
    {
        var l = await LeakWorldAsync(fx, "fx22");
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, Contractor(AddBody(l.A, l.Type, "6.0000", T(D(30))))), "the contractor row"));
        var doc = await DocumentAsync(fx, l.W, l.A);
        var res = await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(31)), tech: tech));
        await R9Calc.RefusedAsync(res, 422, null, "contractorTechnicianName", $"technician name \"{tech}\"");
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, tx));
        await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(31)), tech: "Eli")), "NC: a three-character name");
    }

    // ================================================================================================ R2-3 reminder scan

    [Fact] // R2-3: 2001 contractor rows already reminded (one real, 2000 superuser copies older than it) and one due row created after them: the daily job reminds the due row once. Red now: the scan takes the oldest 2000 rows including reminded ones, so the due row is never reached
    public async Task FIX_R2_3_GivenOver2000RemindedRows_WhenJobRuns_ThenDueRowReminded()
    {
        var l = await LeakWorldAsync(fx, "fx23");
        await SettingOkAsync(l.W, l.W.Plant1, DocDaysKey, 14, B);
        var closed = D(58);
        var wo1 = await OrderAsync(fx, l.W.X, l.W.Plant1, "Contractor visit one");
        var b1 = Contractor(AddBody(l.A, l.Type, "6.0000", T(closed, 9)));
        b1["workOrderId"] = wo1;
        var tx1 = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, b1), "the first contractor row"));
        await CloseOrderAtAsync(fx, wo1, T(closed, 16));
        Now = T(closed.AddDays(14), 7);
        await ReminderAsync(l.Org);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Reminded, tx1)); // set-up: the first row is reminded

        // set-up only (never asserted): 2000 reminded copies of tx1 created before it, each with its notification
        var oldKey = tx1.ToString("N");
        await fx.SuperExecWithoutTriggersAsync("""
            WITH src AS (SELECT * FROM app.refrigerant_transaction WHERE id = @t),
            ins AS (
              INSERT INTO app.refrigerant_transaction
              SELECT (jsonb_populate_record(NULL::app.refrigerant_transaction,
                       to_jsonb(s) || jsonb_build_object('id', uuidv7(), 'operation_key', NULL, 'created_at', s.created_at - make_interval(secs => g)))).*
              FROM src s, generate_series(1, 2000) g
              RETURNING id)
            INSERT INTO app.notification
            SELECT (jsonb_populate_record(NULL::app.notification,
                     to_jsonb(n) || jsonb_build_object('id', uuidv7(), 'dedupe_key', replace(n.dedupe_key, @k, replace(ins.id::text, '-', ''))))).*
            FROM app.notification n CROSS JOIN ins
            WHERE n.org_id = @o AND n.dedupe_key LIKE 'refrigerant.contractor_doc:' || @k || '%'
            """, ("t", tx1), ("k", oldKey), ("o", l.Org));

        var wo2 = await OrderAsync(fx, l.W.X, l.W.Plant1, "Contractor visit two");
        var b2 = Contractor(AddBody(l.A, l.Type, "3.0000", T(closed, 10)));
        b2["workOrderId"] = wo2;
        var tx2 = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, b2), "the due contractor row (created after every copy)"));
        await CloseOrderAtAsync(fx, wo2, T(closed, 16));
        Now = T(closed.AddDays(15), 7);
        await ReminderAsync(l.Org);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Reminded, tx2));
    }

    // ================================================================================================ R2-4 cylinder lock

    [Fact] // R2-4: while another session holds the cylinder advisory key (H4), a post citing the cylinder waits and completes 201 once released; two posts (Dana and Ines, two appliances) racing on the cylinder both store and the balance is 30 - 4 - 5 - 6 = 15.0000 (no lost update, never overdrawn). Red now: the post takes only the appliance lock and completes while the cylinder key is held
    public async Task FIX_R2_4_GivenCylinderLockHeld_WhenPostCitesCylinder_ThenWaitsAndRacesSerialize()
    {
        var l = await LeakWorldAsync(fx, "fx24");
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-" + Hex(4).ToUpperInvariant(), l.Type);
        await EventOkAsync(l.Dana, cyl, EventBody("receive", T(D(89)), quantity: "30.0000", supplier: "Gulf Refrigerants", invoice: "INV-7731"), "receive 30 lb");
        var b = await LeakApplianceAsync(fx, l.W, "RTU-12 circuit B");
        Now = T(D(90), 10, 5);

        bool waited;
        HttpResponseMessage first;
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var key = $"refrigerant:cylinder:{l.Org}:{cyl}";
            await Sql.ExecAsync(super, "SELECT pg_advisory_lock(hashtextextended(@k, 0))", ("k", key));
            var post = PostAsync(l.Dana, AddBody(l.A, l.Type, "4.0000", T(D(90)), cylinder: cyl));
            try
            {
                waited = await Task.WhenAny(post, Task.Delay(TimeSpan.FromSeconds(3))) != post;
            }
            finally
            {
                await Sql.ExecAsync(super, "SELECT pg_advisory_unlock(hashtextextended(@k, 0))", ("k", key));
            }

            first = await post;
        }

        Is(first, HttpStatusCode.Created, "the post after the release");
        Assert.True(waited, "the post citing the cylinder waits while the cylinder key is held (H4)");

        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(l.A, l.Type, "5.0000", T(D(90), 10, 1), cylinder: cyl)),
            PostAsync(l.Ines, AddBody(b, l.Type, "6.0000", T(D(90), 10, 2), cylinder: cyl)));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post on the cylinder"));
        Assert.Equal(3L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_transaction WHERE cylinder_id = @c", ("c", cyl)));
        Assert.Equal("15.0000", await OnHandAsync(l.Dana, cyl));
    }
}
