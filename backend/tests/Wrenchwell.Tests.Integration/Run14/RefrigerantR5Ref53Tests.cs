using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R5Plan;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5 plan helpers shared by REF-53, REF-54 and REF-57 (QA H23; spec 2.4 plan and request layouts, 3.4, 3.5, 3.9). Seams beyond the
/// R14R5 header (each lives here once):
/// P1. The plan, request and statement types sign their ONE slot "official" as slotNo 1 (R3Sig slot route); the official is the person named
///     in authorized_official and must hold authorized_company_official by ASSIGNMENT at the record's site (RR20); anyone else is 403
///     template_required with one records.signature.refused row (payload with the template code) in its own transaction.
/// P2. The plan clock ref84.plan hangs from the exceedance (review task subject = the exceedance record, start_event_ref contains
///     plan:&lt;exceedance id&gt;); the completion clock (ref84.plan_completion or ref82.plan_completion) and the request clocks (ref84.relief_request,
///     ref84.second_industrial_request) hang from the plan or request record (start refs plan_completion:&lt;plan&gt;, relief:&lt;plan&gt;,
///     second_request:&lt;exceedance&gt;). ref84.schedule_extension_request hangs from the exceedance (R3 engine / R4 chain start).
/// P3. A satisfied or closed clock carries its reason (plan_signed, plan_completed, statement_signed) in the hosting review task's outcome or in
///     the clock's audit payload; PlanReasonTextAsync reads both.
/// P4. Request records: fields exceedance_record, plan_record, request_number (1 or 2; 3 is 422), appliance, authorized_official, late_reason;
///     source_ref request:&lt;exceedance id&gt;:&lt;number&gt; for the extension (409 request_exists on a second number-1 request) and
///     relief:&lt;plan id&gt; for relief. late_flag (system) is true when the draft is created after the request clock's due.
/// P5. The 82.157 world: R4's world on rule set rule_82_157 with a 30 lb addition on a 100 lb charge (exceeds every 82.157 threshold).
/// </summary>
public static class R14R5Plan
{
    public sealed record PlanWorld(Chain C, R2Pack.Person Coord, R2Pack.Person Official)
    {
        public LW L => C.L;

        public Guid Org => C.L.Org;

        public Guid Ex => C.Record;
    }

    public const string NoEpaNoticeText = "no EPA notice recorded";
    public const string RequestExists = "request_exists";

    /// <summary>The R4 chain (exceedance on <paramref name="start"/>, default 1 Mar) plus the coordinator and an official assigned at Plant 1.</summary>
    public static async Task<PlanWorld> PlanWorldAsync(TestDatabase fx, string key, DateOnly? start = null, bool alsoPlant2 = false)
    {
        var c = await ChainWorldAsync(fx, "5" + key, start, alsoPlant2);
        var coord = await CoordAsync(fx, c.L);
        var official = await OfficialAsync(fx, c.L, "Rita");
        return new PlanWorld(c, coord, official);
    }

    /// <summary>P5: the 82.157 chain (exceedance on 1 Mar).</summary>
    public static async Task<PlanWorld> PlanWorld82Async(TestDatabase fx, string key)
    {
        var l = await WorldR4Async(fx, "5" + key, ruleSet: "rule_82_157");
        var tx = await PostExceedingAsync(l, Date(3, 1), lb: "30.0000");
        var ex = await OneExAsync(fx, l.Org, l.A);
        var repair = (await ChainAsync(fx, l.Org, ex)).FirstOrDefault() ?? new XClock(Guid.Empty, "", "", "", "", "", false, "", "", "", Guid.Empty, "");
        var coord = await CoordAsync(fx, l);
        var official = await OfficialAsync(fx, l, "Rita");
        return new PlanWorld(new Chain(l, tx, ex, repair), coord, official);
    }

    /// <summary>Dev Patel: a planner at <paramref name="site"/> (default Plant 1) holding pack_records.sign and refrigerant view and create, no official template.</summary>
    public static Task<R2Pack.Person> DevAsync(TestDatabase fx, LW l, string who = "Dev", Guid? site = null) =>
        WithVerbsAsync(fx, l.W, who, [site ?? l.W.Plant1], "refrigerant.view", "refrigerant.create", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign",
            "assets.view");

    /// <summary>A plan draft by the coordinator on <paramref name="on"/> (Now = on 09:00) with one procedure step when retrofit; the record id.</summary>
    public static async Task<Guid> PlanDraftAsync(TestDatabase fx, PlanWorld p, DateOnly on, string option = "retrofit", DateOnly? required = null, string mode = "in_product",
        Guid? signedCopy = null, Action<Dictionary<string, object?>>? change = null, bool steps = true, Guid? site = null)
    {
        Now = T(on, 9);
        var fields = PlanFields(p.Ex, p.L.A, p.Official.Id, option, required, mode, signedCopy);
        change?.Invoke(fields);
        var plan = await NewRecOkAsync(p.Coord.Client, PlanType, site ?? p.L.W.Plant1, p.L.A, fields, $"the {option} plan draft");
        if (steps && option == "retrofit") await R12Rec.CreatedAsync(await StepAsync(p.Coord.Client, plan, "Recover the R-404A charge, change the expansion valve, charge with R-448A", on), "a procedure step");
        return plan;
    }

    /// <summary>The official signs the plan on <paramref name="on"/> (Now = on 10:00); the raw answer.</summary>
    public static Task<HttpResponseMessage> OfficialSignAsync(TestDatabase fx, R2Pack.Person who, Guid record, DateOnly on, string? op = null)
    {
        Now = T(on, 10);
        return SignRecAsync(fx, who, record, 1, op);
    }

    /// <summary>A complete retrofit plan drafted and signed by the official on <paramref name="on"/>; the plan id.</summary>
    public static async Task<Guid> SignedPlanAsync(TestDatabase fx, PlanWorld p, DateOnly on)
    {
        var plan = await PlanDraftAsync(fx, p, on);
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, on), "the official signs the plan");
        return plan;
    }

    /// <summary>P3: the hosting review task outcome and the audit payloads about the clock, joined.</summary>
    public static Task<string> ReasonTextAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT string_agg(coalesce(outcome, '') || ' ' || coalesce(to_jsonb(r)::text, ''), ' | ') FROM app.review_task r WHERE r.clock_id = @k), '')
                || ' || ' || coalesce((SELECT string_agg(coalesce(new_value::text, ''), ' | ') FROM audit.audit_event WHERE entity_id = @k OR coalesce(new_value::text, '') LIKE '%' || @t || '%'), '')
                || ' || ' || coalesce((SELECT to_jsonb(k)::text FROM app.work_order_clock k WHERE k.id = @k), '')
            """, ("k", clock), ("t", clock.ToString())));

    /// <summary>The clocks of <paramref name="code"/> in the organization (any subject).</summary>
    public static async Task<List<ClockRow>> OfCodeAsync(TestDatabase fx, Guid org, string code) => [.. (await ClocksAsync(fx, org)).Where(k => k.Code == code)];

    public static Dictionary<string, object?> RequestFields(Guid ex, Guid appliance, Guid official, Guid? plan = null, int? number = null, string? lateReason = null) => new()
    {
        ["exceedance_record"] = ex.ToString(), ["plan_record"] = plan?.ToString(), ["request_number"] = number, ["appliance"] = appliance.ToString(),
        ["authorized_official"] = official.ToString(), ["late_reason"] = lateReason, ["reasons"] = "Conversion parts on twelve-week lead time from the manufacturer",
    };

    public static Task<HttpResponseMessage> NewRequestAsync(ApiClient c, PlanWorld p, string type, DateOnly on, Guid? plan = null, int? number = null, string? lateReason = null, string? op = null,
        Guid? site = null)
    {
        Now = T(on, 9);
        return NewRecAsync(c, type, site ?? p.L.W.Plant1, p.L.A, RequestFields(p.Ex, p.L.A, p.Official.Id, plan, number, lateReason), type + " draft", op);
    }

    public static async Task<Guid> RequestOk5Async(PlanWorld p, string type, DateOnly on, Guid? plan = null, int? number = null, string? lateReason = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await NewRequestAsync(p.Coord.Client, p, type, on, plan, number, lateReason), $"the {type} draft"));

    public static async Task<string> RecordTextAsync(ApiClient c, Guid record) => (await R2Pack.GetAsync(c, record)).ToJsonString();
}

/// <summary>
/// Run 14 R5, REF-53 (red first, PARTIAL; RR12, RR20; spec 2.4, 3.4): the plan trigger entry starts ref84.plan once (key plan:&lt;exceedance&gt;);
/// the retrofit or retirement plan signed only by the authorized official, its plan date the signing date, the plan clock satisfied with
/// plan_signed and the completion clock started (84: 12 months; 82: capped lesser of 12 months from the plan date and 13 months from the
/// required date); missing items listed together; the completion clock pauses on mothball; person-only; attached copy; replay and isolation.
/// Finding (disk): R4's failed-outcome path writes only the event and the notice (ExceedanceService.FailedHandOffAsync), it does not start
/// ref84.plan, and the shipped exceedance layout has no plan_trigger entry kind yet: AC1's "also when R4's failed-outcome start fires later" is
/// tested through the trigger entry and the starter job only.
/// </summary>
public sealed class RefrigerantR5Ref53Tests(TestDatabase fx)
{
    [Fact] // REF-53-AC1: plan_trigger "owner chose to retrofit or retire" on 3 May, then "continued to leak" on 20 May, the starter job twice: one review task and one ref84.plan clock (start key plan:<EX>), due 2 Jun (day 0, last day inclusive); the second entry does not restart it; a trigger dated in the future is 422
    public async Task REF53_AC1_GivenTwoTriggers_WhenStarterRuns_ThenOnePlanClock()
    {
        var p = await PlanWorldAsync(fx, "53a1");
        Now = T(Date(5, 3), 11);
        await R12Rec.CreatedAsync(await PlanTriggerAsync(p.Coord.Client, p.Ex, "owner_chose_retrofit_or_retire", Date(5, 3)), "the first trigger");
        Now = T(Date(5, 20), 11);
        await R12Rec.CreatedAsync(await PlanTriggerAsync(p.Coord.Client, p.Ex, "continues_to_leak", Date(5, 20)), "the second trigger");
        await Starter4Async(p.Org, T(Date(5, 20), 12), times: 2);
        var plans = await OfCodeAsync(fx, p.Org, Plan);
        Assert.True(plans.Count == 1, $"spec 3.4: one {Plan} clock, found {plans.Count}");
        Assert.Contains($"plan:{p.Ex}", plans[0].StartRef, StringComparison.Ordinal);
        Assert.Equal(p.Ex.ToString(), plans[0].Subject);
        Assert.Equal([Ds(Date(5, 3)), Ds(Date(5, 3).AddDays(ContentInt(Plan, "value")))], [plans[0].Start, plans[0].Due]);
        Assert.Equal(1L, await ReviewTasksAsync(fx, p.Org, Plan));
        Now = T(Date(5, 21), 9);
        await IsCodeAsync(await PlanTriggerAsync(p.Coord.Client, p.Ex, "continues_to_leak", Date(5, 22)), 422, "future", "a trigger dated tomorrow");
    }

    [Fact] // REF-53-AC2: Dev (pack_records.sign, no template) signs the official slot: 403 template_required with one records.signature.refused; Rita signs on 20 May: locked, plan date 20 May, ref84.plan closed plan_signed, ref84.plan_completion due 20 May next year with "12 months", the citation and "unverified"
    public async Task REF53_AC2_GivenPlannerThenOfficial_WhenSigning_ThenOnlyOfficialLocks()
    {
        var p = await PlanWorldAsync(fx, "53a2");
        Now = T(Date(5, 3), 11);
        await R12Rec.CreatedAsync(await PlanTriggerAsync(p.Coord.Client, p.Ex, "owner_chose_retrofit_or_retire", Date(5, 3)), "the trigger");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19));
        var dev = await DevAsync(fx, p.L);
        await IsCodeAsync(await OfficialSignAsync(fx, dev, plan, Date(5, 20)), 403, R12Rec.TemplateRequired, "Dev signs the official slot");
        Assert.Equal(1L, await AuditNamingAsync5(fx, p.Org, SignatureRefused, plan));
        Assert.Contains(OfficialTemplate, await AuditTextAsync(fx, p.Org, SignatureRefused), StringComparison.Ordinal);
        Assert.Equal(0L, await LockedAsync(fx, p.Org, plan));

        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), "Rita signs");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, plan));
        Assert.Equal("final", await StatusOfAsync(fx, p.Org, plan));
        Assert.Equal(Ds(Date(5, 20)), await FieldAsync(fx, p.Org, plan, "plan_date"));
        var planClock = (await OfCodeAsync(fx, p.Org, Plan)).Single();
        Assert.Equal("satisfied", planClock.Status);
        Assert.Contains("plan_signed", await ReasonTextAsync(fx, p.Org, planClock.Id), StringComparison.Ordinal);
        var done = await ChainClockAsync(fx, p.Org, plan, PlanCompletion);
        Assert.Equal([Ds(Date(5, 20)), Ds(Date(5, 20).AddMonths(ContentInt(PlanCompletion, "value")))], [done.Start, done.Due]);
        Assert.True(await AuditNamingAsync5(fx, p.Org, EffectApplied, plan) >= 1, "spec 7: records.packeffect.applied names the plan");
        var panel = (await PanelAsync(p.Coord.Client, p.L.A)).ToJsonString();
        Assert.Contains(PlanCompletion, panel, StringComparison.Ordinal);
        Assert.Contains("unverified", panel, StringComparison.Ordinal);
        Assert.Contains("84.106", panel, StringComparison.Ordinal);
    }

    [Fact] // REF-53-AC3: 82.157 set, required_date 3 May: signed 20 May is due 20 May next year (12 months, before the 13-month cap 3 Jun); signed 15 Jul is due 3 Jun next year (the cap wins); both lines on the clock
    public async Task REF53_AC3_Given82Set_WhenCappedClockStarts_ThenLesserWins()
    {
        var p = await PlanWorld82Async(fx, "53a3");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19), required: Date(5, 3));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), "Rita signs on 20 May");
        var k1 = await ChainClockAsync(fx, p.Org, plan, Plan82Completion);
        Assert.Equal(Ds(Date(5, 20, 1)), k1.Due);
        Assert.Equal(Ds(Date(5, 3)), k1.SecondInput);

        var q = await PlanWorld82Async(fx, "53a3b");
        var plan2 = await PlanDraftAsync(fx, q, Date(7, 14), required: Date(5, 3));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, q.Official, plan2, Date(7, 15)), "Rita signs on 15 Jul");
        var k2 = await ChainClockAsync(fx, q.Org, plan2, Plan82Completion);
        Assert.Equal(Ds(Date(6, 3, 1)), k2.Due);
        var panel = (await PanelAsync(q.Coord.Client, q.L.A)).ToJsonString();
        Assert.Contains(Ds(Date(7, 15, 1)), panel, StringComparison.Ordinal); // the 12-month line
        Assert.Contains(Ds(Date(6, 3, 1)), panel, StringComparison.Ordinal); // the cap line
    }

    [Fact] // REF-53-AC4: a retrofit draft without the new refrigerant, procedure steps, recovered-refrigerant plan and with the commitment unticked: 422 listing every missing field and must_be_true, nothing locked, no clock changes; a retire plan without the appliance plan is 422 likewise
    public async Task REF53_AC4_GivenIncompleteDrafts_WhenSigned_ThenAllMissingListed()
    {
        var p = await PlanWorldAsync(fx, "53a4");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19), steps: false, change: f =>
        {
            f["new_refrigerant_type"] = null;
            f["new_full_charge_lb"] = null;
            f["recovered_refrigerant_plan"] = null;
            f["leaks_repaired_commitment"] = false;
        });
        var clocks = await ClockRowCountAsync(fx, p.Org);
        var res = await OfficialSignAsync(fx, p.Official, plan, Date(5, 20));
        var text = await BodyAsync(res);
        Assert.True((int)res.StatusCode == 422, $"spec 3.4: 422, got {(int)res.StatusCode}: {text}");
        foreach (var f in new[] { "new_refrigerant_type", "procedure_step", "recovered_refrigerant_plan", "leaks_repaired_commitment", MustBeTrue })
            Assert.Contains(f, text, StringComparison.Ordinal);
        Assert.Equal(0L, await LockedAsync(fx, p.Org, plan));
        Assert.Equal(clocks, await ClockRowCountAsync(fx, p.Org));

        var retire = await PlanDraftAsync(fx, p, Date(5, 19), option: "retire", change: f => f["retired_appliance_plan"] = null);
        var r2 = await OfficialSignAsync(fx, p.Official, retire, Date(5, 20));
        Assert.Equal(422, (int)r2.StatusCode);
        Assert.Contains("retired_appliance_plan", await BodyAsync(r2), StringComparison.Ordinal);
        Assert.Equal(0L, await LockedAsync(fx, p.Org, retire));
    }

    [Fact] // REF-53-AC5: completion clock due 20 May next year; mothballed 1 Jun and returned 1 Sep (the R3 resume event, a refrigerant addition): paused then resumed with the due recomputed (resume day 0 plus the days left); an in service to standby change pauses nothing; no inspection PM is touched
    public async Task REF53_AC5_GivenMothball_WhenStatusChanges_ThenCompletionClockPausesAndResumes()
    {
        var p = await PlanWorldAsync(fx, "53a5");
        var plan = await SignedPlanAsync(fx, p, Date(5, 20));
        var before = await ChainClockAsync(fx, p.Org, plan, PlanCompletion);
        var instances = (await InstancesAsync(fx, p.Org, p.L.A, InspectionRecType)).Count;

        var other = await OtherApplianceAsync(fx, p.L, "WALKIN-4 circuit 1");
        Now = T(Date(5, 25), 9);
        Assert.True((await StatusAsync(p.L.Dana, other, StatusBody("standby"))).IsSuccessStatusCode, "an unrelated status change on another appliance");
        Assert.Empty(await PausesAsync(fx, p.Org, before.Id));

        Now = T(Date(6, 1), 9);
        await MothballOkAsync(p.L.Dana, p.L.A);
        // QA H23 (disclosed set-up, Developer relay; the R3 REF-34 pattern): pauses and resumes are applied by the clock event starter job, so it runs
        // after the mothball and after the resuming addition; the widened pause reaches clocks whose subject is a pack record of the paused asset (H24)
        await StartJobAsync(p.Org, T(Date(6, 1), 10));
        Assert.Single(await PausesAsync(fx, p.Org, before.Id));
        Assert.Equal("paused", (await ChainClockAsync(fx, p.Org, plan, PlanCompletion)).Status);
        Now = T(Date(9, 1), 9);
        await SmallAddAsync(p.L, T(Date(9, 1), 10));
        await StartJobAsync(p.Org, T(Date(9, 1), 11)); // QA H23: the resume is applied by the starter job (as REF-34)
        var after = await ChainClockAsync(fx, p.Org, plan, PlanCompletion);
        var daysLeft = DateOnly.Parse(before.Due, System.Globalization.CultureInfo.InvariantCulture).DayNumber - Date(6, 1).DayNumber;
        Assert.Equal(Ds(Date(9, 1).AddDays(daysLeft)), after.Due);
        Assert.Equal("running", after.Status);
        Assert.Equal(instances, (await InstancesAsync(fx, p.Org, p.L.A, InspectionRecType)).Count);
    }

    [Fact] // REF-53-AC6: AI, rule and import batch each try to create, sign or add a completion entry to a plan: 403 regulated_action_person_only with records.regulatedaction.refused; an API key on the routes is refused (the no-AI-button proof is structural, Run14RoundR5Tests)
    public async Task REF53_AC6_GivenNonPersons_WhenActingOnPlan_ThenPersonOnly()
    {
        var p = await PlanWorldAsync(fx, "53a6");
        var draft = await PlanDraftAsync(fx, p, Date(5, 19));
        var signed = await SignedPlanAsync(fx, p, Date(5, 20));
        var before = await RecCountAsync(fx, p.Org, PlanType);
        var refusals = await AuditAsync(fx, p.Org, RegulatedRefused);
        await NonPersonsRefusedAsync(p.Org, "PackRecordService", "CreateAsync",
            new { recordTypeCode = PlanType, siteId = p.L.W.Plant1, assetId = p.L.A, title = "AI plan", fields = PlanFields(p.Ex, p.L.A, p.Official.Id) }, [], "create a plan");
        // F1430 (= F1105, Developer refinement: a person behind a refused source meets visibility first, a non-person kind the guard first): on an existing record the import and sync sources, which cannot see it, get the
        // unknown 404 first; rule, AI and API stay 403 person-only; nothing is written (no signature, no completion entry, no audit row of the act)
        await NonPersonsRefusedOrHiddenAsync(p.Org, "RecordSignatureService", "SignAsync", new { slotNo = 1, password = fx.Password }, [draft], "sign a plan");
        await NonPersonsRefusedOrHiddenAsync(p.Org, "PackRecordEntryService", "AddAsync",
            new { entryKind = "completion", fields = new Dictionary<string, object?> { ["completed_on"] = Ds(Date(5, 20)) } }, [signed], "add a completion entry");
        Assert.True(await AuditAsync(fx, p.Org, RegulatedRefused) >= refusals + 3, "records.regulatedaction.refused survives each refusal");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.Org, draft));
        Assert.Empty(await EntryRowsAsync(fx, p.Org, signed, "completion"));
        Assert.Equal(0L, await AuditNamingAsync5(fx, p.Org, R2Pack.PackSignatureSigned, draft));
        var key = await KeySend5Async(fx, p.L, HttpMethod.Post, R12Rec.EntriesPath(signed),
            R12Rec.EntryBody("completion", new() { ["completed_on"] = Ds(Date(5, 20)) }, T(Date(5, 20), 9)));
        Assert.Equal(HttpStatusCode.Forbidden, key.StatusCode);
        Assert.Equal(before, await RecCountAsync(fx, p.Org, PlanType));
        Assert.Equal(0L, await LockedAsync(fx, p.Org, draft));
        Assert.Equal("running", (await ChainClockAsync(fx, p.Org, signed, PlanCompletion)).Status);
    }

    [Fact] // REF-53-AC7: attached_copy and no document: 422 required_field (signed_copy); with the document it locks and the record reads "uploaded copy"; a completion entry on 1 Mar next year closes the completion clock plan_completed; an addendum corrects completion_target_date with a reason (original kept); a reopen is 409 record_locked
    public async Task REF53_AC7_GivenAttachedCopy_WhenSignedCompletedCorrected_ThenSlotCompletionAddendum()
    {
        var p = await PlanWorldAsync(fx, "53a7");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19), mode: "attached_copy");
        var noDoc = await OfficialSignAsync(fx, p.Official, plan, Date(5, 20));
        await IsCodeAsync(noDoc, 422, RequiredField, "attached_copy without the document");
        Assert.Contains("signed_copy", await BodyAsync(noDoc), StringComparison.Ordinal);
        Assert.Equal(0L, await LockedAsync(fx, p.Org, plan));

        var doc = await DocumentAsync(fx, p.L.W, p.L.A, "Signed plan scan");
        var plan2 = await PlanDraftAsync(fx, p, Date(5, 19), mode: "attached_copy", signedCopy: doc);
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan2, Date(5, 20)), "Rita signs attesting the copy");
        Assert.Contains("uploaded copy", await RecordTextAsync(p.Coord.Client, plan2), StringComparison.Ordinal);

        Now = T(Date(3, 1, 1), 10);
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(p.Coord.Client, plan2,
            R12Rec.EntryBody("completion", new() { ["completed_on"] = Ds(Date(3, 1, 1)), ["note"] = "Retrofit to R-448A finished" }, T(Date(3, 1, 1), 9))), "the completion entry");
        var done = await ChainClockAsync(fx, p.Org, plan2, PlanCompletion);
        Assert.Contains(done.Status, new[] { "satisfied", "closed" });
        Assert.Contains("plan_completed", await ReasonTextAsync(fx, p.Org, done.Id), StringComparison.Ordinal);

        var original = await FieldAsync(fx, p.Org, plan2, "completion_target_date");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Coord.Client, plan2, "completion_target_date", Ds(Date(4, 30, 1)), "Target moved after the supplier delay"), "the addendum");
        Assert.Equal(original, await FieldAsync(fx, p.Org, plan2, "completion_target_date"));
        Assert.True(await AuditNamingAsync5(fx, p.Org, AddendumAdded, plan2) + await AuditNamingAsync5(fx, p.Org, R2Pack.PackAddendumAdded, plan2) >= 1, "the addendum is audited");
        // QA H23 (Developer decision list 15:10, REF53 AC7): reopen is an administrator's act on disk (POST /pack-records/{id}/reopen Requires
        // pack_records.administer) and the AC asserts the lock, so the reopening person holds pack_records.administer (test role, no shipped role widened, F1410)
        var admin = await WithVerbsAsync(fx, p.L.W, "AdaR5", [p.L.W.Plant1], [.. CoordinatorVerbs, "pack_records.administer"]);
        // Developer (disclosed, F1445): a regulated sealed record keeps its established reopen answer record_sealed_regulated; either 409 lock code is the lock
        var reopen = await R2Pack.ReopenAsync(admin.Client, plan2);
        var reopenBody = await reopen.Content.ReadAsStringAsync();
        Assert.True((int)reopen.StatusCode == 409 && (reopenBody.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || reopenBody.Contains("record_sealed_regulated", StringComparison.Ordinal)),
            "reopen the signed plan: expected 409 record_locked or record_sealed_regulated, got " + (int)reopen.StatusCode + ": " + reopenBody);
    }

    [Fact] // REF-53-AC8: the sign request five times: one lock, one plan_signed closure, one completion clock (replays 409 record_locked); two officials sign at once: one wins, the other 409; Bravo reads the plan: the unknown 404 body; Ravi (Plant 2 only) the same; NC1 Rita reads 200, NC2 Rita signs a valid draft 200
    public async Task REF53_AC8_GivenReplayRaceAndOtherOrg_WhenSigning_ThenOnceAndSame404()
    {
        var p = await PlanWorldAsync(fx, "53a8", alsoPlant2: true);
        Now = T(Date(5, 3), 11);
        await R12Rec.CreatedAsync(await PlanTriggerAsync(p.Coord.Client, p.Ex, "owner_chose_retrofit_or_retire", Date(5, 3)), "the trigger");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19));
        var first = await OfficialSignAsync(fx, p.Official, plan, Date(5, 20));
        await R9Calc.OkAsync(first, "NC2: Rita signs a valid draft");
        for (var i = 0; i < 4; i++) await ReplayRefusedAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), $"replay {i + 2}"); // F1427 (Developer decision, disclosed by H25): either 409 code
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.Org, plan));
        Assert.Single(await ChainAsync(fx, p.Org, plan), k => k.Code == PlanCompletion);
        Assert.Equal("satisfied", (await OfCodeAsync(fx, p.Org, Plan)).Single().Status);

        // QA H23 (disclosed world fix, Developer relay; failed alone twice, r5g_ac8_1/2): the draft names ONE official (authorized_official = Rita, the
        // slot signer), so a second official was refused by the slot and template checks (403), not by the lock, and how that read depended on
        // whether Ramon's assignment (made at 20 May 10:00 after Rita's signature, then Now moved back to 19 May for the draft) was in force: so the
        // race is now two simultaneous signatures by the named official, decided by the lock (one 200, one 409, one signature); Ramon, assigned
        // before the draft, then signing the signed record is refused and adds no signature
        Now = T(Date(5, 18), 9);
        var second = await OfficialAsync(fx, p.L, "Ramon");
        var race = await PlanDraftAsync(fx, p, Date(5, 19));
        Now = T(Date(5, 20), 10);
        var both = await Task.WhenAll(SignRecAsync(fx, p.Official, race), SignRecAsync(fx, p.Official, race));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.Org, race));
        Assert.False((await SignRecAsync(fx, second, race)).IsSuccessStatusCode, "a second official on the signed record");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.Org, race));

        var bravo = await BravoWorldAsync(fx, "53a8");
        var ravi = await RaviAsync(fx, p.L);
        foreach (var (who, client) in new[] { ("Bravo", bravo.Dana), ("Ravi", ravi.Client) })
            await SameNotFoundAsync(() => client.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => client.GetAsync($"{R2Pack.PackRecords}/{plan}"), $"{who} reads the plan");
        _ = await R2Pack.GetAsync(p.Official.Client, plan); // NC1
    }
}
