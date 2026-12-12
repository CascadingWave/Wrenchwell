using System.Net;
using System.Net.Http.Json;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15e;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R5, FDA-08 (part suitability hard stop kept, PD22; the approvals report), FDA-09 (food_grade protected: F1617 over spec 4.5; the free-text
/// "not evaluated" list) and FDA-10 (the provisioned non-food-grade check, its notice and the warnings report), red first. Contract: R15e E1, E4, E5,
/// E6, E9. F1617 changes the Run 9 expectations Run9/R6PartCheckTests.AM18_AC3 (foodGrade set through PUT /parts/{id}) and Run9/R6FixTests.R6_3
/// (an explicit null through PUT clears it): their F1617 expectations are written HERE as F1617_* tests; the Run 9 tests are NOT edited (reported
/// for a disclosed amendment). Synthetic data only; fixed dates.
/// </summary>
public sealed class Run15R5PartTests(TestDatabase fx)
{
    // ============================================================================ FDA-08

    [Fact] // FDA-08-AC1: G-77 (suitable only for the sanitary pump class) on CV-3 (a conveyor carrying food_contact_surface) is still 422 part_not_suitable_for_class and no line is stored; an unapproved alternate is 409 alternate_not_approved for the technician; with the override and a reason Dana's substitution stores approver, time and reason on the line
    public async Task FDA08_AC1_GivenClassMismatchAndUnapprovedAlternate_WhenAddedAndSubstituted_ThenHardStopKeptAndOverrideStored()
    {
        var w = await WorldAsync(fx, "08a1");
        var s = await StoreAsync(fx, w);
        var pumps = await fx.ClassAsync(w.Org, "Pumps, sanitary " + Hex(4));
        var cv3 = await AssetAsync(fx, w, "Conveyor", "CV-3");
        await FlagOkAsync(w.Priya, cv3.Id, FlagContact);
        var g77 = await StockedPartAsync(w, s, "Gasket G-77", true);
        await R9Calc.OkAsync(await Inv.SetSuitabilityAsync(w.Priya, g77, pumps, true), "G-77 suitable for sanitary pumps only");
        var wo = await OpenOrderAsync(fx, w, cv3);
        var lines = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo));
        await R9Calc.RefusedAsync(await Inv.AddLineAsync(w.Dana, wo, Inv.LineBody(g77, 1m, s.Room)), 422, NotSuitable, null, "a class mismatch on a food-contact asset");
        Assert.Equal(lines, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo)));

        var g50 = await StockedPartAsync(w, s, "Gasket G-50", true);
        var g80 = await StockedPartAsync(w, s, "Gasket G-80", true);
        await R9Calc.OkAsync(await Inv.AddAlternateAsync(w.Priya, g50, g80), "G-80 an (unapproved) alternate of G-50");
        var line = await Inv.CatalogueLineAsync(w.Priya, wo, g50, 1m, s.Room);
        await R9Calc.RefusedAsync(await Inv.SubstituteAsync(w.Tech, wo, line, g80, "Vendor out of stock"), 409, AlternateNotApproved, null, "the technician has no override");
        await R9Calc.OkAsync(await Inv.SubstituteAsync(w.Dana, wo, line, g80, "Vendor out of stock"), "Dana substitutes under the override");
        var row = (await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c,
            "SELECT substitution_approved_by::text || '|' || (substitution_approved_at IS NOT NULL)::text || '|' || substitution_reason FROM app.work_order_part_line WHERE id = @l", ("l", line)))).Single();
        Assert.Equal($"{w.DanaId}|true|Vendor out of stock", row, ignoreCase: true);
    }

    /// <summary>An override substitution on <paramref name="asset"/> (a flagged asset with an open order) with the reason <paramref name="reason"/>.</summary>
    private static async Task OverrideAsync(TestDatabase fx, W w, Store s, R6Q.AssetRef asset, string reason)
    {
        var a = await StockedPartAsync(w, s, "Seal kit " + Hex(4), true);
        var b = await StockedPartAsync(w, s, "Seal kit alt " + Hex(4), true);
        await R9Calc.OkAsync(await Inv.AddAlternateAsync(w.Priya, a, b), "an unapproved alternate");
        var wo = await OpenOrderAsync(fx, w, asset);
        var line = await Inv.CatalogueLineAsync(w.Priya, wo, a, 1m, s.Room);
        await R9Calc.OkAsync(await Inv.SubstituteAsync(w.Dana, wo, line, b, reason), "substitute under the override");
    }

    [Fact] // FDA-08-AC2: two overrides at Plant 1 and one at Plant 2: Priya sees three rows with approver and reason, Ravi (Plant 2 only) the Plant 2 row only, Nadia gets the 404 body for Alpha's Plant 1 and none of Alpha's rows in her own run
    public async Task FDA08_AC2_GivenOverridesAtTwoSites_WhenApprovalsReportRun_ThenSiteScopedAndIsolated()
    {
        var w = await WorldAsync(fx, "08a2", alsoPlant2: true);
        var s1 = await StoreAsync(fx, w);
        var inv = await R6Q.InvAsync(w.X);
        var (room2, bin2) = await Inv.StoreroomAsync(fx, inv, w.Plant2);
        var s2 = new Store(inv, room2, bin2);
        var p1 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var p2 = await AssetAsync(fx, w, "Bagger", "BG-2", site: w.Plant2);
        await FlagOkAsync(w.Priya, p1.Id, FlagContact);
        await FlagOkAsync(w.Priya, p2.Id, FlagArea);
        await OverrideAsync(fx, w, s1, p1, "Vendor out of stock P1-a");
        await OverrideAsync(fx, w, s1, p1, "Vendor out of stock P1-b");
        await OverrideAsync(fx, w, s2, p2, "Vendor out of stock P2-a");

        var (_, all) = await ReportAsync(w.Priya, RepApprovals, null);
        Assert.Equal(3, RowsNaming(all, "Vendor out of stock P"));
        Assert.True(RowsNaming(all, w.DanaId.ToString()) == 3 || all.All(r => r.ToJsonString().Contains("Dana", StringComparison.OrdinalIgnoreCase) || r.ToJsonString().Contains(w.DanaId.ToString(), StringComparison.OrdinalIgnoreCase)),
            "every row names the approver");
        var (_, ravi) = await ReportAsync(w.Ravi, RepApprovals, null);
        Assert.Equal(1, RowsNaming(ravi, "Vendor out of stock P2-a"));
        Assert.Equal(0, RowsNaming(ravi, "Vendor out of stock P1"));
        var b = await BravoAsync(fx, "08a2");
        await SameNotFoundAsync(() => b.Priya.GetAsync(ReportPath(RepApprovals, Guid.CreateVersion7())), () => b.Priya.GetAsync(ReportPath(RepApprovals, w.Plant1)), "Nadia runs the Alpha Plant 1 report");
        var (_, own) = await ReportAsync(b.Priya, RepApprovals, null);
        Assert.Equal(0, RowsNaming(own, "Vendor out of stock P"));
    }

    // ============================================================================ FDA-09 (food_grade, F1617)

    private static async Task<R2Pack.Person> AmaraLeadAsync(TestDatabase fx, W w) => await R4P.PersonAsync(fx, w.X, "Amara", [w.Plant1], "inventory.view", "inventory.edit");

    [Fact] // FDA-09-AC2 (F1617): Amara's PUT /parts/{id} with foodGrade true is 422 food_grade_protected (nothing stored, one refusal row); the dedicated route with no reason 422; with value true and a reason it writes inventory.part.foodgrade_changed (old null, new true, actor kind user, the reason); a PUT without foodGrade leaves it unchanged
    public async Task FDA09_AC2_GivenPartEditor_WhenFoodGradeChanged_ThenOnlyTheDedicatedRouteChangesIt()
    {
        var w = await WorldAsync(fx, "09a2");
        var s = await StoreAsync(fx, w);
        var nsf2 = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", null);
        // Run 15 R5 (Developer F1676): PUT /parts/{id} is an all-sites route, so the part editor holds inventory.edit at all sites (no site list);
        // a Plant-1-only holder is 403 before the service and never reaches the food_grade_protected check
        var amara = await R4P.PersonAsync(fx, w.X, "Amara", [], "inventory.view", "inventory.edit");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(amara.Client, nsf2, b => b["foodGrade"] = true), 422, FoodGradeProtected, null, "PUT with a changed foodGrade");
        Assert.Null(await StoredFoodGradeAsync(fx, w.Org, nsf2));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FoodGradeRefused, nsf2));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await FoodGradeAsync(amara.Client, nsf2, true, null, await PartRvAsync(amara.Client, nsf2))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await FoodGradeAsync(amara.Client, nsf2, true, "ok", await PartRvAsync(amara.Client, nsf2))).StatusCode);
        Assert.Null(await StoredFoodGradeAsync(fx, w.Org, nsf2));
        await R9Calc.OkAsync(await FoodGradeAsync(amara.Client, nsf2, true, "Supplier sheet reviewed", await PartRvAsync(amara.Client, nsf2)), "the dedicated route with a reason");
        Assert.True(await StoredFoodGradeAsync(fx, w.Org, nsf2) == true, "food grade true");
        var row = Assert.Single(await AuditRowsAsync(fx, w.Org, FoodGradeChanged, nsf2));
        Assert.StartsWith("user|", row, StringComparison.Ordinal);
        Assert.Contains("Supplier sheet reviewed", row, StringComparison.Ordinal);
        Assert.Contains("true", row, StringComparison.Ordinal);

        await R9Calc.OkAsync(await Inv.EditPartAsync(amara.Client, nsf2, b => b["description"] = "Grease NSF-2 cartridge (H1)"), "PUT without foodGrade");
        Assert.True(await StoredFoodGradeAsync(fx, w.Org, nsf2) == true, "an omitted foodGrade leaves the value");
    }

    [Fact] // FDA-09-AC3 (negative, HTTP): a service account key holding inventory.edit on the dedicated route is 403 person-only with one inventory.part.foodgrade_refused row naming the actor kind; nothing changes
    public async Task FDA09_AC3_GivenApiKey_WhenDedicatedRouteCalled_Then403AndOneRefusalRow()
    {
        var w = await WorldAsync(fx, "09a3k");
        var s = await StoreAsync(fx, w);
        var nsf2 = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", null);
        var key = await R4P.MachineKeyAsync(w.X, "inventory.view", "inventory.edit");
        Assert.True(key is not null, "inventory.edit is a machine scope");
        using var http = R4P.Machine(fx, key!);
        await PersonOnlyAsync(await http.PostAsJsonAsync($"{Parts}/{nsf2}/food-grade", new { value = true, reason = "Feed says H1", rowVersion = await PartRvAsync(w.Priya, nsf2) }), "API key on the food-grade route");
        var row = Assert.Single(await AuditRowsAsync(fx, w.Org, FoodGradeRefused));
        Assert.StartsWith("service_account|", row, StringComparison.Ordinal);
        Assert.Null(await StoredFoodGradeAsync(fx, w.Org, nsf2));
    }

    [Theory] // FDA-09-AC3 (negative): every non-person actor (rule, import, sync, AI, job ...) calling the food-grade change is refused 403 with one inventory.part.foodgrade_refused row naming the kind; the value is kept
    [MemberData(nameof(R4PackFlagTests.NonPersonKinds), MemberType = typeof(R4PackFlagTests))]
    public async Task FDA09_AC3_GivenNonPersonActor_WhenFoodGradeChanged_ThenRefusedWithOneRow(ActorKind kind)
    {
        var w = await WorldAsync(fx, "09n" + (int)kind);
        var s = await StoreAsync(fx, w);
        var nsf2 = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", null);
        var ex = await R3Sig.InvokeAsActorAsync(w.Org, kind, Guid.CreateVersion7(), "qa_" + kind.ToString().ToLowerInvariant(), "PartService", "SetFoodGradeAsync", nsf2,
            new { value = true, reason = "Machine says H1", rowVersion = await PartRvAsync(w.Priya, nsf2) });
        Assert.True(ex is CodedException { Status: 403 } c && (c.Code == ProtectedPersonOnly || c.Code == RegulatedPersonOnly), $"{kind}: person only: {ex?.GetType().Name} {ex?.Message}");
        var row = Assert.Single(await AuditRowsAsync(fx, w.Org, FoodGradeRefused));
        Assert.Contains(nsf2.ToString(), row, StringComparison.OrdinalIgnoreCase);
        Assert.Null(await StoredFoodGradeAsync(fx, w.Org, nsf2));
    }

    [Fact] // FDA-09-AC4 (concurrency): Amara and Dana change food_grade at the same instant with one rowVersion: one wins, the other 409; a replay of the winner's operation id writes no second audit row; the audit shows the winner's value
    public async Task FDA09_AC4_GivenTwoChangesAtOnce_WhenSent_ThenOneWinsOne409AndReplayOneRow()
    {
        var w = await WorldAsync(fx, "09a4");
        var s = await StoreAsync(fx, w);
        var nsf2 = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", null);
        var amara = await AmaraLeadAsync(fx, w);
        var rv = await PartRvAsync(w.Priya, nsf2);
        const string opA = "0b6a4f7e-0091-4f00-9a00-0000000000a1";
        const string opB = "0b6a4f7e-0091-4f00-9a00-0000000000b1";
        var both = await Task.WhenAll(FoodGradeAsync(amara.Client, nsf2, true, "Supplier sheet reviewed", rv, opA), FoodGradeAsync(w.Dana.Clone(Host(fx)), nsf2, false, "Sheet lists no H1 registration", rv, opB));
        Assert.Single(both, Is2xx);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        var winnerTrue = Is2xx(both[0]);
        await FoodGradeAsync(winnerTrue ? amara.Client : w.Dana, nsf2, winnerTrue, winnerTrue ? "Supplier sheet reviewed" : "Sheet lists no H1 registration", rv, winnerTrue ? opA : opB);
        var row = Assert.Single(await AuditRowsAsync(fx, w.Org, FoodGradeChanged, nsf2));
        Assert.Contains(winnerTrue ? "Supplier sheet reviewed" : "Sheet lists no H1 registration", row, StringComparison.Ordinal);
        Assert.Equal(winnerTrue, await StoredFoodGradeAsync(fx, w.Org, nsf2));
    }

    [Fact] // FDA-09-AC5 (isolation and the free-text line): Nadia on the dedicated route for Alpha's part gets the unknown-id 404 body; Priya's food.part_warnings lists the non-catalogue "Acme white grease" line on FP-12 as not evaluated with no food-grade verdict; Ravi's run never shows it; control: Amara reads the part 200
    public async Task FDA09_AC5_GivenOtherOrgAndFreeTextLine_WhenRouteAndReportUsed_Then404AndNotEvaluated()
    {
        var w = await WorldAsync(fx, "09a5");
        var s = await StoreAsync(fx, w);
        var nsf2 = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", null);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var wo = await OpenOrderAsync(fx, w, fp12);
        await Inv.TextLineAsync(w.Dana, wo, "Acme white grease", 1m);
        var b = await BravoAsync(fx, "09a5");
        await SameNotFoundAsync(() => FoodGradeAsync(b.Priya, Guid.CreateVersion7(), true, "Bravo tries", 1), () => FoodGradeAsync(b.Priya, nsf2, true, "Bravo tries", 1), "Nadia on Alpha's part");

        var (_, rows) = await ReportAsync(w.Priya, RepWarnings, w.Plant1);
        var acme = rows.Where(r => r.ToJsonString().Contains("Acme white grease", StringComparison.Ordinal)).ToList();
        var line = Assert.Single(acme).ToJsonString();
        Assert.Matches(new System.Text.RegularExpressions.Regex("not[_ ]evaluated", System.Text.RegularExpressions.RegexOptions.IgnoreCase), line);
        Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"""(food_?grade|foodGrade)""\s*:\s*(true|false)", System.Text.RegularExpressions.RegexOptions.IgnoreCase), line);
        var ravi = await w.Ravi.GetAsync(ReportPath(RepWarnings, null));
        Assert.False(Is2xx(ravi) && (await BodyAsync(ravi)).Contains("Acme white grease", StringComparison.Ordinal), "Ravi never sees the Plant 1 line");
        var amara = await AmaraLeadAsync(fx, w);
        await Inv.GetPartAsync(amara.Client, nsf2);
    }

    // ============================================================================ F1617 (the Run 9 expectations, amended; the Run 9 tests are not edited)

    [Fact] // F1617 / AM-18-AC3 amended: foodGrade is no longer a plain field of the part editor: a changed value through PUT /parts/{id} is 422 food_grade_protected with the pack on or off; the dedicated route changes it in either case
    public async Task F1617_AM18_AC3_GivenPartEditor_WhenFoodGradeChangedThroughPut_ThenProtectedRegardlessOfPack()
    {
        var w = await WorldAsync(fx, "f1617a");
        var s = await StoreAsync(fx, w);
        var oil = await StockedPartAsync(w, s, "Gear oil 220", false);
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(w.Priya, oil, b => b["foodGrade"] = true), 422, FoodGradeProtected, null, "PUT with the pack on");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant1, "Plant 1 leaves the food programme"), "Food off");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(w.Priya, oil, b => b["foodGrade"] = true), 422, FoodGradeProtected, null, "PUT with the pack off");
        Assert.False(await StoredFoodGradeAsync(fx, w.Org, oil));
        await R9Calc.OkAsync(await FoodGradeAsync(w.Priya, oil, true, "Supplier sheet reviewed", await PartRvAsync(w.Priya, oil)), "the dedicated route with the pack off");
        Assert.True(await StoredFoodGradeAsync(fx, w.Org, oil) == true, "changed through the dedicated route");
    }

    [Fact] // F1617 / R6-3 amended: a PUT without the foodGrade key or with the same value keeps true; an explicit null (a change) is 422 food_grade_protected and the value stays true
    public async Task F1617_R6_3_GivenFoodGradeTrue_WhenPutWithoutSameOrNull_ThenKeptOrRefused()
    {
        var w = await WorldAsync(fx, "f1617b");
        var s = await StoreAsync(fx, w);
        var part = await StockedPartAsync(w, s, "Gear oil 220 FG", true);
        await R9Calc.OkAsync(await Inv.EditPartAsync(w.Priya, part, b => b["description"] = "Gear oil 220 FG (food grade H1)"), "edit without foodGrade");
        await R9Calc.OkAsync(await Inv.EditPartAsync(w.Priya, part, b => b["foodGrade"] = true), "the same value is no change");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(w.Priya, part, b => b["foodGrade"] = null), 422, FoodGradeProtected, null, "an explicit null is a change");
        Assert.True(await StoredFoodGradeAsync(fx, w.Org, part) == true, "food grade kept");
    }

    [Fact] // F1617 (control): the create still sets the initial value (the PEN-46 fixtures keep working) and the created audit row records it
    public async Task F1617_GivenCreate_WhenFoodGradeSent_ThenInitialValueStoredAndAudited()
    {
        var w = await WorldAsync(fx, "f1617c");
        var s = await StoreAsync(fx, w);
        var part = await R6Q.PartAsync(w.Priya, s.I.Lb, "Food-grade chain oil", true);
        Assert.True(await StoredFoodGradeAsync(fx, w.Org, part) == true, "the create sets food_grade");
        var created = await AuditTextAsync(fx, w.Org, "inventory.part.created", part);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"""(food_grade|foodGrade)""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase), created);
    }

    // ============================================================================ FDA-10

    [Fact] // FDA-10-AC1: the shipped check is provisioned once; issuing Grease X-9 (food_grade false) to FP-12 without a reason is 422 warning_reason_required with the warning text; with the reason the issue is stored with the warning; the order completes; ONE food_part_warning notice reaches Amara; the warning lists in food.part_warnings
    public async Task FDA10_AC1_GivenProvisionedCheck_WhenNonFoodGradeIssued_ThenReasonThenWarningNoticeAndReport()
    {
        var w = await WorldAsync(fx, "10a1");
        var amara = await FoodSafetyAsync(fx, w);
        var check = await PackCheckIdAsync(fx, w);
        Assert.Equal(PartWarningNotice, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT notice_type_code FROM app.part_flag_check WHERE id = @i", ("i", check))));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, PartCheckProvisioned));
        var s = await StoreAsync(fx, w);
        var x9 = await StockedPartAsync(w, s, "Grease X-9", false);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var (wo, line) = await IssueLineAsync(fx, w, s, fp12, x9);
        var refused = await R9Calc.RefusedAsync(await IssueAsync(w.Dana, wo, line, s.Bin, 2m, null), 422, WarningReasonRequired, null, "issue without a reason");
        Assert.Contains(check.ToString(), refused, StringComparison.OrdinalIgnoreCase);
        await R9Calc.OkAsync(await IssueAsync(w.Dana, wo, line, s.Bin, 2m, "Only grease on hand, line down"), "issue with a reason");
        Assert.Equal(1L, await R6Q.WarningRowsAsync(fx, w.Org, x9));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, PartWarningNotice, amara.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, PartCheckNoticed));

        var step = await R4aQa.StepAsync(w.Dana, wo, LubeStep);
        await R9Calc.OkAsync(await R4aQa.RecordAsync(w.Dana, wo, R9Calc.Id(step), "done", choice: ChoiceValue(step, UsedIssued)), "answer the lubricant step");
        await R9Calc.OkAsync(await SkipAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, AccountedStep), "Nothing removed on this job"), "skip the accounted-for step");
        await R15f.PassReleaseAsync(w, wo); // Run 15 R6 (disclosed amendment, F1688): the four clean-and-release steps now attach to a food-contact surface order too
        await R9Calc.OkAsync(await CompleteAsync(w.Dana, wo), "the warning never blocks completion");
        var (_, rows) = await ReportAsync(w.Priya, RepWarnings, w.Plant1);
        Assert.Equal(1, RowsNaming(rows, "Only grease on hand, line down"));
    }

    [Fact] // FDA-10-AC1 (RC5): food_grade unknown on an asset target warns with the asset wording, never the storeroom wording
    public async Task FDA10_AC1_GivenUnknownGradeOnAsset_WhenIssued_ThenAssetWording()
    {
        var w = await WorldAsync(fx, "10a1u");
        var s = await StoreAsync(fx, w);
        var unknown = await StockedPartAsync(w, s, "Grease U-1", null);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var (wo, line) = await IssueLineAsync(fx, w, s, fp12, unknown);
        var refused = await R9Calc.RefusedAsync(await IssueAsync(w.Dana, wo, line, s.Bin, 2m, null), 422, WarningReasonRequired, AssetUnknownText, "unknown grade on an asset");
        Assert.DoesNotContain("storeroom", refused, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-10-AC2 (negative): no warning, no reason prompt, no stored warning and no notice for FP-15 (flag cleared), for a Plant 2 asset (Food switched off there) and after the check is retired; a re-switch does not recreate the retired check
    public async Task FDA10_AC2_GivenFlagPackOrCheckNotApplying_WhenIssued_ThenNoWarningAndRetiredNotRecreated()
    {
        var w = await WorldAsync(fx, "10a2", alsoPlant2: true);
        var s = await StoreAsync(fx, w);
        var x9 = await StockedPartAsync(w, s, "Grease X-9", false);
        var fp15 = await AssetAsync(fx, w, "Filler pump", "FP-15");
        await FlagOkAsync(w.Priya, fp15.Id, FlagContact);
        Now = At(3, 9, 9);
        await R9Calc.OkAsync(await ClearFlagAsync(w.Priya, fp15.Id, FlagContact, "Line converted to dry goods"), "flag cleared yesterday");
        Now = At(3, 10, 9);
        var (wo, line) = await IssueLineAsync(fx, w, s, fp15, x9, 1m);
        await R9Calc.OkAsync(await IssueAsync(w.Dana, wo, line, s.Bin, 1m, null), "FP-15: no warning");

        var inv = await R6Q.InvAsync(w.X);
        var (room2, bin2) = await Inv.StoreroomAsync(fx, inv, w.Plant2);
        var s2 = new Store(inv, room2, bin2);
        var x9b = await StockedPartAsync(w, s2, "Grease X-9 (Plant 2)", false);
        var bg2 = await AssetAsync(fx, w, "Bagger", "BG-2", site: w.Plant2);
        await FlagOkAsync(w.Priya, bg2.Id, FlagContact);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant2, "Plant 2 leaves the food programme"), "Food off at Plant 2");
        var (wo2, line2) = await IssueLineAsync(fx, w, s2, bg2, x9b, 1m);
        await R9Calc.OkAsync(await IssueAsync(w.Dana, wo2, line2, s2.Bin, 1m, null), "Plant 2 (Food off): no warning");

        var check = await PackCheckIdAsync(fx, w);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{R6Q.PartChecks}/{check}/retire", new { reason = "We run our own storeroom check" }), "retire the provisioned check");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var (wo3, line3) = await IssueLineAsync(fx, w, s, fp12, x9, 1m);
        await R9Calc.OkAsync(await IssueAsync(w.Dana, wo3, line3, s.Bin, 1m, null), "a retired check: no warning");
        Assert.Equal(0L, await R6Q.WarningRowsAsync(fx, w.Org, x9));
        Assert.Equal(0L, await R6Q.WarningRowsAsync(fx, w.Org, x9b));
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, w.Org, PartWarningNotice));

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant1, "Pause the food programme"), "Food off at Plant 1");
        await SwitchOnAsync(w, w.Plant1, Root(), "Food programme back on");
        Assert.Equal(1L, await PackChecksAsync(fx, w));
        Assert.Equal(0L, await PackChecksAsync(fx, w, activeOnly: true));
    }

    [Fact] // FDA-10-AC3 (replay and isolation): the issue with OP-101 sent four times stores one warning and one notice; Bravo's own issue warns only from Bravo's own check; Nadia's run of the Alpha report is the 404 body
    public async Task FDA10_AC3_GivenReplayAndOtherOrg_WhenIssued_ThenOneWarningOneNoticeAndIsolated()
    {
        var w = await WorldAsync(fx, "10a3");
        var amara = await FoodSafetyAsync(fx, w);
        var s = await StoreAsync(fx, w);
        var x9 = await StockedPartAsync(w, s, "Grease X-9", false);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var (wo, line) = await IssueLineAsync(fx, w, s, fp12, x9, 1m);
        const string op = "0b6a4f7e-0101-4f00-9a00-000000000101";
        for (var i = 0; i < 4; i++) await IssueAsync(w.Dana, wo, line, s.Bin, 1m, "Only grease on hand, line down", op);
        Assert.Equal(1L, await R6Q.WarningRowsAsync(fx, w.Org, x9));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, PartWarningNotice, amara.Id));

        var b = await BravoAsync(fx, "10a3");
        var bs = await StoreAsync(fx, b);
        var bx = await StockedPartAsync(b, bs, "Grease X-9 (Bravo)", false);
        var bfp = await AssetAsync(fx, b, "Filler pump", "FP-12");
        await FlagOkAsync(b.Priya, bfp.Id, FlagContact);
        var (bwo, bline) = await IssueLineAsync(fx, b, bs, bfp, bx, 1m);
        await R9Calc.OkAsync(await IssueAsync(b.Priya, bwo, bline, bs.Bin, 1m, "Bravo line down"), "Bravo's own issue");
        var bravoCheck = await PackCheckIdAsync(fx, b);
        Assert.Equal(bravoCheck, await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT check_id FROM app.part_check_warning WHERE part_id = @p", ("p", bx))));
        Assert.Equal(1L, await R6Q.WarningRowsAsync(fx, w.Org, x9));
        Assert.Equal(1L, await NoticesOfTypeAsync(fx, w.Org, PartWarningNotice));
        await SameNotFoundAsync(() => b.Priya.GetAsync(ReportPath(RepWarnings, Guid.CreateVersion7())), () => b.Priya.GetAsync(ReportPath(RepWarnings, w.Plant1)), "Nadia runs the Alpha report");
    }
}
