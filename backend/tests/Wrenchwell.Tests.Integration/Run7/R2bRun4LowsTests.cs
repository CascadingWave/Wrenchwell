using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2b, CO-R7-16 (Run 4 Lows; rulings register row CO-R7-16; Gate 3 decisions accepted by the Orchestrator), red first. The Run 4
/// helpers are reused (R2Pm, R3Pm, R4Pm, R6a); everything new is reached through HTTP or SQL so this file compiles before the fix.
/// Seams and codes assumed (QA; each lives here once):
/// Q1. A10: approve = the PM's CURRENT input overlaid with only the proposal's changedAttributes; a moved PM version (p.Version != BaseVersion)
///     answers 409 proposal_stale and changes nothing; an intervening edit of an attribute the proposal ALSO changes is refused 409 (Gate 3,
///     stricter; the code is not fixed by the entry, so only the status and "nothing changed" are asserted); reject still works on both.
/// Q2. A14: an out-of-range organization value of scheduling.pm (sweep_minutes 0, generation_cap_per_cycle -1, heartbeat_stale_minutes 0,
///     hard_max_warn_days text "7,abc") falls back to the platform default at read time: worker-status answers 200 with staleAfterMinutes = the
///     platform 180, the sweep does not throw; a valid organization value (heartbeat_stale_minutes 30) is honoured. The warning log is not
///     asserted (no log capture in this suite).
/// Q3. A15: the freeze job writes scheduling.schedulefreeze.elapsed once per week it elapses (entity = the schedule_freeze row, system actor),
///     payload with the site id, the week start and the prior state; a row already elapsed gets none.
/// Q4. RC / CR-3: scheduling.pminstance.retire_converted (payload still carries cause retired_converted), skip_requested and skip_rejected
///     (payload still carries skip_state); the applied skip keeps scheduling.pminstance.skipped.
/// Q5. S4: GET /scheduling/work-orders/{id}/schedule-preview for a caller without scheduling.availability answers leave.leaveType null and the
///     neutral text "is not available at that time"; a holder sees the type and "is on leave"; the guard leave_overlap_confirmed both times.
/// Q6. D3: GET /api/v1/scheduling/lookups (scheduling.view) answers the active Reschedule reason and Leave type values (codes appear in the body).
/// Synthetic data only.
/// </summary>
public sealed class R2bRun4LowsTests(TestDatabase fx)
{
    private const string Pm = "/api/v1/scheduling/pm";
    private const string Lookups = "/api/v1/scheduling/lookups";
    private const string RetireConverted = "scheduling.pminstance.retire_converted";
    private const string SkipRequested = "scheduling.pminstance.skip_requested";
    private const string SkipRejected = "scheduling.pminstance.skip_rejected";
    private const string FreezeElapsed = "scheduling.schedulefreeze.elapsed";
    private const string ProposalStale = "proposal_stale";
    private const string NewCitation = "QA synthetic rule 4.2.9 (amended, not a real authority)";

    private static string Key(string t) => $"r7r2b-co16-{t}";

    private static string Text(JsonNode? n) => n?.ToJsonString() ?? string.Empty;

    private Task<string?> PmColumnAsync(Guid org, Guid pm, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, $"SELECT {column}::text FROM app.pm_schedule WHERE id = @p", ("p", pm)));

    private Task<string?> VersionSnapshotAsync(Guid org, Guid pm, int version) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT snapshot::text FROM app.pm_schedule_version WHERE pm_schedule_id = @p AND version = @v", ("p", pm), ("v", version)));

    private Task<string?> ApprovedChangedAsync(Guid org, Guid pm) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, """
            SELECT (new_value->'changed_attributes')::text FROM audit.audit_event WHERE action = @a AND entity_id = @p ORDER BY occurred_at DESC LIMIT 1
            """, ("a", SchedulingEvents.PmVersionApproved), ("p", pm)));

    /// <summary>An ACTIVE regulated PM (activated by the second administrator) with a known name; returns its id.</summary>
    private async Task<Guid> ActiveRegulatedPmAsync(R2Pm.Ctx c, string name) =>
        R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, name: name, triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))]))));

    // ================================================================================================ AC1 A10 delta apply

    [Fact] // CO-R7-16-AC1 (A10): a proposal changes the protected sourceCitation; a non-protected name edit is saved before approval; the second administrator approves: the citation is applied AND the intervening name is kept (RED today: the proposal-time name is re-applied), version 2's snapshot shows both, version_approved lists only sourceCitation
    public async Task CO_R7_16_AC1_GivenInterveningNameEdit_WhenProtectedProposalApproved_ThenBothKept()
    {
        var c = await R2Pm.SetupAsync(fx, Key("a10"));
        var original = R2Pm.Unique("QA A10 pump PM");
        var renamed = R2Pm.Unique("QA A10 pump PM renamed");
        var id = await ActiveRegulatedPmAsync(c, original);
        var p = await R2Pm.ProposeOkAsync(c.Admin, id, i => i["sourceCitation"] = NewCitation, "Authority bulletin QA-77 amends the citation (synthetic)");
        Assert.Equal(["sourceCitation"], p["changedAttributes"]!.AsArray().Select(n => (string)n!).ToArray());

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, id, i => i["name"] = renamed), "intervening non-protected name edit");
        await R1b.OkAsync(await R2Pm.DecideAsync(await R2Pm.Admin2Async(fx, c), R1b.Id(p), true), "second administrator approves");

        var view = await R2Pm.ViewAsync(c.Admin, id);
        Assert.Equal(NewCitation, (string?)view["sourceCitation"]);
        Assert.True((string?)view["name"] == renamed, $"the intervening name edit survives the approval (A10): name is '{(string?)view["name"]}', expected '{renamed}'");
        var snapshot = await VersionSnapshotAsync(c.Org, id, 2) ?? string.Empty;
        Assert.Contains(renamed, snapshot, StringComparison.Ordinal);
        Assert.Contains(NewCitation, snapshot, StringComparison.Ordinal);
        var changed = await ApprovedChangedAsync(c.Org, id) ?? string.Empty;
        Assert.Contains("sourceCitation", changed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\"", changed, StringComparison.Ordinal);
    }

    // ================================================================================================ AC2 A10 stale base, same attribute

    [Fact] // CO-R7-16-AC2 (A10, RS): the PM version moved since the proposal (another approved change or an import; set-up bumps app.pm_schedule.version): approve answers 409 proposal_stale and nothing changes (citation, version, proposal still proposed); the proposal can still be rejected
    public async Task CO_R7_16_AC2_GivenStaleBaseVersion_WhenApproved_Then409ProposalStaleAndRejectStillWorks()
    {
        var c = await R2Pm.SetupAsync(fx, Key("a10-stale"));
        var id = await ActiveRegulatedPmAsync(c, R2Pm.Unique("QA A10 stale PM"));
        var p = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, id, i => i["sourceCitation"] = NewCitation, "Authority bulletin QA-78 (synthetic)"));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET version = version + 1 WHERE id = @p", ("p", id))); // set-up: the definition moved
        var versionBefore = await PmColumnAsync(c.Org, id, "version");
        var citationBefore = await PmColumnAsync(c.Org, id, "source_citation");
        var admin2 = await R2Pm.Admin2Async(fx, c);

        await R1b.CodeAsync(await R2Pm.DecideAsync(admin2, p, true), HttpStatusCode.Conflict, ProposalStale, "approve a stale proposal");

        Assert.Equal(versionBefore, await PmColumnAsync(c.Org, id, "version"));
        Assert.Equal(citationBefore, await PmColumnAsync(c.Org, id, "source_citation"));
        Assert.Equal(PmProposalStates.Proposed, await R2Pm.ProposalStateAsync(fx, c.Org, p));
        Assert.Equal(0L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmVersionApproved, id));

        await R1b.OkAsync(await R2Pm.DecideAsync(admin2, p, false, "Superseded by the newer definition (synthetic)"), "reject the stale proposal");
        Assert.Equal(PmProposalStates.Rejected, await R2Pm.ProposalStateAsync(fx, c.Org, p));
    }

    [Fact] // CO-R7-16-AC2 (A10, Gate 3 ruling, stricter): the proposal changes sourceCitation AND name; an intervening edit changes the SAME name before approval: approve is refused 409 and nothing changes (the intervening name and the old citation stay); the proposal can still be rejected
    public async Task CO_R7_16_AC2_GivenInterveningEditOfSameAttribute_WhenApproved_Then409AndNothingChanged()
    {
        var c = await R2Pm.SetupAsync(fx, Key("a10-same"));
        var id = await ActiveRegulatedPmAsync(c, R2Pm.Unique("QA A10 same PM"));
        var proposedName = R2Pm.Unique("QA A10 proposed name");
        var editedName = R2Pm.Unique("QA A10 edited name");
        var p = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, id, i => { i["sourceCitation"] = NewCitation; i["name"] = proposedName; }, "Bulletin QA-79 renames the task (synthetic)"));
        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, id, i => i["name"] = editedName), "intervening edit of the same attribute");
        var citationBefore = await PmColumnAsync(c.Org, id, "source_citation");
        var admin2 = await R2Pm.Admin2Async(fx, c);

        var res = await R2Pm.DecideAsync(admin2, p, true);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"approve after an intervening edit of the same attribute: expected 409, got {(int)res.StatusCode}: {body}");

        Assert.Equal(editedName, await PmColumnAsync(c.Org, id, "name"));
        Assert.Equal(citationBefore, await PmColumnAsync(c.Org, id, "source_citation"));
        Assert.Equal(PmProposalStates.Proposed, await R2Pm.ProposalStateAsync(fx, c.Org, p));
        await R1b.OkAsync(await R2Pm.DecideAsync(admin2, p, false, "Re-propose against the current name (synthetic)"), "reject");
    }

    // ================================================================================================ AC3 A14 bounds at read time

    /// <summary>The organization's own approved scheduling.pm version holding the given values (numbers and text), in force since yesterday.</summary>
    private async Task OrgPmRulesAsync(R2Pm.Ctx c, params (string Key, object Value)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @n, 1, 'QA organization PM engine rule (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", c.Org), ("id", setId), ("n", PmRuleKeys.RuleSet), ("a", c.X.O.Admin2Id), ("c", c.X.O.Org.AdminId));
        foreach (var (key, value) in values)
        {
            var (kind, column, param) = value is string s ? ("text", "value_text", (object)s) : ("number", "value_number", (object)Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture));
            await fx.SuperExecAsync($"""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, {column}, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, '{kind}', @v, 'QA organization PM engine rule (synthetic)', current_date - 1, @c, @c)
                """, ("o", c.Org), ("s", setId), ("k", key), ("v", param), ("c", c.X.O.Org.AdminId));
        }
    }

    [Fact] // CO-R7-16-AC3 (A14): organization values sweep_minutes 0, generation_cap_per_cycle -1, heartbeat_stale_minutes 0 and hard_max_warn_days "7,abc": the PM sweep does not throw (RED today: FormatException on the text) and worker-status answers 200 with the platform default staleAfterMinutes 180 (RED today: 500)
    public async Task CO_R7_16_AC3_GivenOutOfRangeOrgRuleValues_WhenSweepAndWorkerStatusRun_ThenDefaultsAndNoThrow()
    {
        var c = await R2Pm.SetupAsync(fx, Key("a14-bad"));
        await OrgPmRulesAsync(c, (PmRuleKeys.SweepMinutes, 0), (PmRuleKeys.GenerationCapPerCycle, -1), (PmRuleKeys.HeartbeatStaleMinutes, 0), (PmRuleKeys.HardMaxWarnDays, "7,abc"));

        var thrown = await Record.ExceptionAsync(() => R4Pm.SweepAsync(c.Org));
        Assert.True(thrown is null, "the PM sweep never throws on out-of-range rule values (A14): " + thrown);

        var res = await R3Pm.WorkerStatusAsync(c.Admin);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"worker-status with out-of-range rule values: expected 200, got {(int)res.StatusCode}: {body}");
        Assert.Equal(180, (int?)(JsonNode.Parse(body) as JsonObject)?["staleAfterMinutes"]);
    }

    [Fact] // CO-R7-16-AC3 sibling (A14): a valid organization value (heartbeat_stale_minutes 30) is honoured by worker-status (unchanged behaviour, pinned)
    public async Task CO_R7_16_AC3_GivenValidOrgRuleValue_WhenWorkerStatusRead_ThenHonoured()
    {
        var c = await R2Pm.SetupAsync(fx, Key("a14-ok"));
        await OrgPmRulesAsync(c, (PmRuleKeys.HeartbeatStaleMinutes, 30));
        var status = await R1b.OkAsync(await R3Pm.WorkerStatusAsync(c.Admin), "worker-status");
        Assert.Equal(30, (int?)status["staleAfterMinutes"]);
    }

    // ================================================================================================ AC4 A15 elapsed week audited

    private Task<long> ElapsedRowsAsync(Guid org, Guid freeze) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", FreezeElapsed), ("e", freeze));

    [Fact] // CO-R7-16-AC4 (A15): a frozen week W ends; the freeze job runs twice: exactly one scheduling.schedulefreeze.elapsed for W by the system job naming the site, the week start and the prior state frozen (RED today: none); a week already elapsed before (planted) gets none
    public async Task CO_R7_16_AC4_GivenEndedFrozenWeek_WhenJobRunsTwice_ThenOneElapsedAuditAndNoneForAlreadyElapsed()
    {
        var c = await R6a.CtxAsync(fx, Key("a15"));
        var w = R6a.FutureMonday();
        var row = await R6a.FrozenWeekAsync(fx, c.Org, c.Site, w);
        var freeze = Guid.Parse((string)row["id"]!);
        var old = Guid.CreateVersion7();
        var oldWeek = w.AddDays(-35);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.schedule_freeze (org_id, id, site_id, week_start, freeze_at, state, site_tz_id, rule_snapshot, created_by, updated_by)
            VALUES (@o, @id, @s, @w, @f, 'elapsed', 'America/Chicago', '{}'::jsonb, @a, @a)
            """, ("o", c.Org), ("id", old), ("s", c.Site), ("w", oldWeek), ("f", R6a.FreezeAt(oldWeek)), ("a", c.X.O.Org.AdminId)); // set-up: already elapsed

        var after = R6a.At(w.AddDays(8), 9);
        await R6a.FreezeJobAsync(c.Org, after);
        await R6a.FreezeJobAsync(c.Org, after.AddHours(1));

        Assert.Equal("elapsed", R3Pm.S(await R6a.FreezeRowAsync(fx, c.Org, c.Site, w), "state"));
        Assert.Equal(1L, await ElapsedRowsAsync(c.Org, freeze));
        Assert.Equal(1L, await R6a.FreezeAuditByKindAsync(fx, c.Org, FreezeElapsed, freeze, R3Pm.SystemJobKind));
        var text = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", FreezeElapsed), ("e", freeze)));
        Assert.Contains(c.Site.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(R1b.Day(w), text, StringComparison.Ordinal);
        Assert.Contains("frozen", text, StringComparison.Ordinal);
        Assert.Equal(0L, await ElapsedRowsAsync(c.Org, old));
    }

    // ================================================================================================ AC5 RC and CR-3 dedicated names

    [Fact] // CO-R7-16-AC5 (CR-3): a regulated skip REQUEST writes scheduling.pminstance.skip_requested (by the requester, skip_state requested) and its REJECTION skip_rejected (by the decider, with the reason); neither writes scheduling.pminstance.skipped (RED today: both are skipped)
    public async Task CO_R7_16_AC5_GivenRegulatedSkip_WhenRequestedThenRejected_ThenDedicatedNames()
    {
        var c = await R3Pm.CtxAsync(fx, Key("cr3-reject"));
        var view = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(R2Pm.Today.AddDays(5)), lead: 14, regulated: true));
        var pm = R1b.Id(view);
        var instance = R3Pm.InstanceId(view);
        await R3Pm.SweepAsync(c.Org);
        var sup1 = await R2Pm.UserAsync(fx, c, "SUP", "r7cr3sup1", c.Site);
        var sup2 = await R2Pm.UserAsync(fx, c, "SUP", "r7cr3sup2", c.Site);
        const string rejection = "The authority interval applies (synthetic R7)";

        await R1b.OkAsync(await R3Pm.SkipAsync(sup1.Client, instance, "Asset under authority-approved overhaul (synthetic)"), "regulated skip request");
        await R1b.OkAsync(await R3Pm.DecideSkipAsync(sup2.Client, instance, false, rejection), "reject");

        Assert.Equal(1L, await R2Pm.AuditByAsync(fx, c.Org, SkipRequested, pm, sup1.Id));
        Assert.Equal(1L, await R2Pm.AuditByAsync(fx, c.Org, SkipRejected, pm, sup2.Id));
        Assert.Equal(0L, await R3Pm.AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
        Assert.Contains("\"requested\"", await R3Pm.AuditTextAsync(fx, c.Org, SkipRequested, pm), StringComparison.Ordinal);
        Assert.Contains(rejection, await R3Pm.AuditTextAsync(fx, c.Org, SkipRejected, pm), StringComparison.Ordinal);
    }

    [Fact] // CO-R7-16-AC5 (CR-3 sibling): a regulated skip request APPROVED by a second Supervisor: one skip_requested row and the applied skip still writes exactly one scheduling.pminstance.skipped
    public async Task CO_R7_16_AC5_GivenRegulatedSkip_WhenApproved_ThenRequestedRowAndOneSkipped()
    {
        var c = await R3Pm.CtxAsync(fx, Key("cr3-approve"));
        var view = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(R2Pm.Today.AddDays(5)), lead: 14, regulated: true));
        var pm = R1b.Id(view);
        var instance = R3Pm.InstanceId(view);
        await R3Pm.SweepAsync(c.Org);
        var sup1 = await R2Pm.UserAsync(fx, c, "SUP", "r7cr3asup1", c.Site);
        var sup2 = await R2Pm.UserAsync(fx, c, "SUP", "r7cr3asup2", c.Site);

        await R1b.OkAsync(await R3Pm.SkipAsync(sup1.Client, instance, "Asset under authority-approved overhaul (synthetic)"), "regulated skip request");
        await R1b.OkAsync(await R3Pm.DecideSkipAsync(sup2.Client, instance, true), "approve");

        Assert.Equal(1L, await R3Pm.AuditAsync(fx, c.Org, SkipRequested, pm));
        Assert.Equal(0L, await R3Pm.AuditAsync(fx, c.Org, SkipRejected, pm));
        Assert.Equal(1L, await R3Pm.AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
    }

    [Fact] // CO-R7-16-AC5 (RC): a PM retired with decision convert on a live order writes scheduling.pminstance.retire_converted (payload still names cause retired_converted and the order) and no pminstance.rebased with that cause (RED today: rebased)
    public async Task CO_R7_16_AC5_GivenRetireConvert_WhenRetired_ThenRetireConvertedName()
    {
        var c = await R3Pm.CtxAsync(fx, Key("rc"));
        var asset = await R3Pm.NewAssetAsync(c);
        var body = R2Pm.Input(c, targets: [R2Pm.AssetTarget(asset, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))]);
        body["leadTimeDays"] = 14;
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, body));
        await R4Pm.SweepAsync(c.Org);
        var wo = R3Pm.Gid(Assert.Single(await R3Pm.OrdersOnAssetAsync(fx, c.Org, asset)), "id");
        var items = R1b.Items(await R1b.OkAsync(await R2Pm.RetireCheckAsync(c.Admin, pm), "retire-check"));
        var type = (string)items.Single(i => (string?)i["itemId"] == wo.ToString())["itemType"]!;

        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, pm, "Line decommissioned (synthetic R7)", [R2Pm.Decision(type, wo, PmRetireDecisions.Convert)]), "retire with convert");

        Assert.Equal(1L, await R3Pm.AuditAsync(fx, c.Org, RetireConverted, pm));
        var text = await R3Pm.AuditTextAsync(fx, c.Org, RetireConverted, pm);
        Assert.Contains("retired_converted", text, StringComparison.Ordinal);
        Assert.Contains(wo.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("retired_converted", await R3Pm.AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);
    }

    // ================================================================================================ AC6 RV-d

    private const string DqSql = "SELECT count(*) FROM app.data_quality_item WHERE kind = @k AND subject_type = 'asset' AND subject_id = @a AND status <> 'resolved'";

    private static DateTimeOffset Ago(double minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes);

    /// <summary>A meter with enough steady readings, then an outlier jump (flagged, meter_outlier item) and a decrease (flagged, meter_decrease item).</summary>
    private async Task<(Guid Org, Guid Asset, Guid Decrease, Guid Meter, decimal Steady, ApiClient Admin)> OutlierAndDecreaseAsync(string key)
    {
        var c = await fx.NewAssetAsync(key);
        var org = c.Org.Org.OrgId;
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var value = 2_000m;
        await ReadAsync(c.Admin, meter, value, Ago(300));
        for (var i = 1; i <= 8; i++)
        {
            value += 10m;
            await ReadAsync(c.Admin, meter, value, Ago(300 - i * 10));
        }

        var outlier = await ReadAsync(c.Admin, meter, value + 10_000m, Ago(150));
        Assert.Contains("outlier", Text(outlier["flags"]), StringComparison.Ordinal);
        var decrease = await ReadAsync(c.Admin, meter, value - 500m, Ago(140));
        Assert.Contains("decrease", Text(decrease["flags"]), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(org, DqSql, ("k", "meter_outlier"), ("a", c.Asset)));
        Assert.Equal(1L, await fx.CountAsync(org, DqSql, ("k", "meter_decrease"), ("a", c.Asset)));
        return (org, c.Asset, Guid.Parse((string)decrease["readingId"]!), meter, value, c.Admin);
    }

    [Fact] // CO-R7-16-AC6 (RV-d): only an Outlier reading still waits once the Decrease reading is resolved: the meter_decrease item is resolved (RED today: it stays open because Outlier is in "waiting") and the meter_outlier item stays open
    public async Task CO_R7_16_AC6_GivenOnlyOutlierWaiting_WhenDecreaseResolved_ThenDecreaseItemResolvedOutlierItemOpen()
    {
        var (org, asset, decrease, _, steady, adminClient) = await OutlierAndDecreaseAsync("r7r2b-rvd");

        await R1b.OkAsync(await R4Pm.ResolveAsync(adminClient, decrease, "correction", steady + 1m, "Misread digit; corrected on site (synthetic)"), "resolve the decrease");

        Assert.Equal(0L, await fx.CountAsync(org, DqSql, ("k", "meter_decrease"), ("a", asset)));
        Assert.Equal(1L, await fx.CountAsync(org, DqSql, ("k", "meter_outlier"), ("a", asset)));
    }

    [Fact] // CO-R7-16-AC6 sibling (RV-d): a second Decrease reading still waits: resolving the first keeps the meter_decrease item open (unchanged)
    public async Task CO_R7_16_AC6_GivenSecondDecreaseWaiting_WhenFirstResolved_ThenDecreaseItemStaysOpen()
    {
        var (org, asset, decrease, meter, steady, adminClient) = await OutlierAndDecreaseAsync("r7r2b-rvd-sib");
        var second = await ReadAsync(adminClient, meter, steady - 700m, Ago(130));
        Assert.Contains("decrease", Text(second["flags"]), StringComparison.Ordinal);

        await R1b.OkAsync(await R4Pm.ResolveAsync(adminClient, decrease, "correction", steady + 1m, "Misread digit; corrected on site (synthetic)"), "resolve the first decrease");

        Assert.Equal(1L, await fx.CountAsync(org, DqSql, ("k", "meter_decrease"), ("a", asset)));
    }

    // ================================================================================================ AC7 time zones

    private static string[] Zones(JsonNode? n) =>
        (n as JsonArray ?? n?["items"] as JsonArray ?? [])
            .Select(z => z is JsonValue v ? (string?)v : (string?)z?["id"] ?? (string?)z?["name"] ?? (string?)z?["zone"]).Where(z => z is not null).Select(z => z!).ToArray();

    [Fact] // CO-R7-16-AC7: GET /time-zones (signed in) and the operator list GET /operator/time-zones each return only zones SiteDateMath.IsKnownZone accepts (RED if any listed zone is refused at the site form), and America/Chicago is present in both
    public async Task CO_R7_16_AC7_GivenZoneLists_WhenRead_ThenEveryZoneIsKnownToTheRuntime()
    {
        var o = await R2.OrgAsync(fx, Key("tz"));
        var admin = await fx.AdminAsync(o);
        var op = await fx.AdminAsync();

        foreach (var (who, res) in new[] { ("staff", await admin.GetAsync("/api/v1/time-zones")), ("operator", await op.Client.GetAsync("/api/v1/operator/time-zones")) })
        {
            var body = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{who} time zones: 200, got {(int)res.StatusCode}");
            var zones = Zones(JsonNode.Parse(body));
            Assert.True(zones.Length > 10, $"{who}: a zone list: {body[..Math.Min(body.Length, 300)]}");
            var refused = zones.Where(z => !SiteDateMath.IsKnownZone(z)).ToArray();
            Assert.True(refused.Length == 0, $"{who}: zones the site form would refuse are listed: {string.Join(", ", refused.Take(20))}");
            Assert.Contains("America/Chicago", zones);
        }
    }

    // ================================================================================================ AC9 S4 leave type withheld

    [Fact] // CO-R7-16-AC9 (S4, RS disclosure): a person on leave that day; a caller with scheduling.view and edit but NOT availability previews scheduling them: leave.leaveType null and the neutral "is not available at that time" (RED today: the type and "is on leave"); the administrator (availability) sees the type and "on leave"; leave_overlap_confirmed is raised for both
    public async Task CO_R7_16_AC9_GivenLeaveDay_WhenPreviewedWithAndWithoutAvailability_ThenTypeWithheldBelowAvailability()
    {
        var c = await R6a.CtxAsync(fx, Key("s4"));
        var ben = await R6a.UserAsync(fx, c, "TEC", "r7s4ben");
        await R6a.WorkingHoursOkAsync(c.Admin, ben.Id, c.Site, R6a.Today());
        var day = R6a.NextWeekday(R6a.Today().AddDays(7), DayOfWeek.Wednesday);
        var leaveType = await R6a.LeaveTypeAsync(fx, c.Org);
        await R6a.AddAvailabilityOkAsync(c.Admin, R6a.Leave(ben.Id, c.Site, day, leaveType));
        var wo = await R6a.OrderAsync(c, 2m);
        var viewer = await R6a.RoleUserAsync(fx, c, "r7s4view", "scheduling.view", "scheduling.edit", "work_orders.view");

        var limited = await R1b.OkAsync(await R6a.PreviewAsync(viewer.Client, wo, R6a.At(day, 9), assignee: ben.Id), "preview without scheduling.availability");
        var full = await R1b.OkAsync(await R6a.PreviewAsync(c.Admin, wo, R6a.At(day, 9), assignee: ben.Id), "preview with scheduling.availability");

        Assert.Contains(R6a.GLeave, Text(limited["guards"]), StringComparison.Ordinal);
        Assert.Contains(R6a.GLeave, Text(full["guards"]), StringComparison.Ordinal);
        Assert.True(limited["leave"] is JsonObject, "the leave fact is still returned (name and day): " + Text(limited));
        Assert.True(limited["leave"]!["leaveType"] is null, "leave type withheld below scheduling.availability: " + Text(limited["leave"]));
        Assert.Contains("is not available at that time", Text(limited), StringComparison.Ordinal);
        Assert.DoesNotContain("on leave", Text(limited), StringComparison.OrdinalIgnoreCase);
        Assert.False(full["leave"]?["leaveType"] is null, "a scheduling.availability holder sees the type: " + Text(full["leave"]));
        Assert.Contains("on leave", Text(full), StringComparison.Ordinal);
    }

    // ================================================================================================ AC10 D3 lookups (API)

    private async Task<string> ListCodeAsync(Guid org, string list) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT v.code FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = @n AND v.active ORDER BY v.sort_order, v.code LIMIT 1
            """, ("n", list)));

    [Fact] // CO-R7-16-AC10 (D3): a Planner without configuration.view reads GET /scheduling/lookups: 200 with the active Reschedule reason and Leave type values (RED today: the route does not exist); unauthenticated 401; a person without scheduling.view 403
    public async Task CO_R7_16_AC10_GivenPlannerWithoutConfigurationView_WhenLookupsRead_ThenReasonsAndLeaveTypes()
    {
        var c = await R6a.CtxAsync(fx, Key("d3"));
        var planner = await R6a.UserAsync(fx, c, "PLN", "r7d3pln");
        var requester = await R6a.RoleUserAsync(fx, c, "r7d3none", "requests.view");
        var reason = await ListCodeAsync(c.Org, "reschedule reason");
        var leave = await ListCodeAsync(c.Org, "leave type");

        var res = await planner.Client.GetAsync(Lookups);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /scheduling/lookups as a Planner: 200, got {(int)res.StatusCode}: {body}");
        Assert.Contains($"\"{reason}\"", body, StringComparison.Ordinal);
        Assert.Contains($"\"{leave}\"", body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(Lookups)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await requester.Client.GetAsync(Lookups)).StatusCode);
    }

    // ================================================================================================ AC12 A13 characterisation (carry)

    // CO-R7-16-AC12 (A13, decided CARRY, reason in the entry): PmMeters.RebaseAsync sets BaselineValue from the reading counted at completion and
    // nothing re-derives it when that reading is later corrected (no source-reading column; a ruling on moving a regulated due value is owed).
    // This test PINS today's behaviour (baseline unchanged after the correction) so a later fix flips it knowingly. Expected GREEN.
    [Fact]
    public async Task CO_R7_16_AC12_GivenBaselineFromCompletionReading_WhenThatReadingIsCorrected_ThenBaselineUnchangedPinned()
    {
        var c = await R3Pm.CtxAsync(fx, Key("a13"));
        var asset = await R3Pm.NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset, null);
        await R4Pm.ReadAsync(c.Admin, meter, 1_000m, Ago(120));
        var triggers = new List<Dictionary<string, object?>> { R4Pm.MeterTrigger(meter, 100m) };
        var body = R4Pm.BodyWith(c, asset, triggers);
        R2Pm.Regulated(body, 1, "months");
        var view = await R3Pm.ActivateAsync(fx, c, body);
        var pm = R1b.Id(view);
        var instance = R3Pm.InstanceId(view);
        await R4Pm.SweepAsync(c.Org);
        await R4Pm.ReadAsync(c.Admin, meter, 1_105m, Ago(60));
        await R4Pm.SweepAsync(c.Org);
        var wo = R3Pm.Gid(Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, pm)), "id");
        var source = await R4Pm.ReadAsync(c.Admin, meter, 1_400m, Ago(20));
        await R3Pm.CompleteOkAsync(c.Admin, wo);
        var before = Assert.Single(await R4Pm.InstanceMetersAsync(fx, c.Org, instance));
        Assert.Equal(1_400m, R4Pm.Dec(before["baseline_value"]));

        await R1b.OkAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{(string)source["readingId"]!}/correct",
            new { value = 1_350m, note = "Hour meter misread at completion (synthetic)" }), "correct the completion reading");

        var after = Assert.Single(await R4Pm.InstanceMetersAsync(fx, c.Org, instance));
        Assert.Equal(1_400m, R4Pm.Dec(after["baseline_value"])); // A13 carry: not re-derived (pinned)
        Assert.Equal(R4Pm.Dec(before["next_due_value"]), R4Pm.Dec(after["next_due_value"]));
    }
}
