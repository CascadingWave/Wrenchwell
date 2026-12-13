using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 Gate 4 stream 1 helpers (scheduling, inspections, reminders, clocks, sites; fix catalogue dev_scratch\briefs\g4_fixes.md, CSE-A
/// findings A1-A9, A12). Everything new is reached through HTTP, SQL text or the R3/R4 job helpers so the project compiles before the fixes
/// exist (red). Assumptions encoded once here (QA; the Developer rules if they differ):
/// S1. Every test owns its organization (key prefix r4g4s1-; sweeps and reminder runs touch the whole organization, G1).
/// S2. "Unresolvable zone" = an IANA name the database knows (pg_timezone_names, so the site form and the DB accept it today) that
///     SiteDateMath cannot resolve on this machine (invariant globalization, IANA to Windows map); picked at run time (<see cref="BadZoneAsync"/>).
/// S3. A6 isolation: the bad zone is set by superuser SQL with triggers off on the site AND on the item's own zone snapshot
///     (pm_instance.site_tz_id / inspection_instance.site_tz_id), because reminders and sweeps read the snapshot (set-up only, R1b A4).
/// S4. A6 worker status: the flag is any property of GET /scheduling/pm/worker-status whose name contains "zone" and whose value is truthy
///     (true, a non-empty list or object, a non-empty string, a positive number); the contract names no field yet.
/// S5. A9: a row "written by the PM worker" is forged as ww_app on the org's audit chain (the Run 3 TriageIsolationTests pattern, committed):
///     actor_kind system_job, actor_name "Wrenchwell system (pm_generation)" (what PmGenerationJobs writes); the sibling row carries the
///     reminder job's name instead.
/// S6. A3: the skip audit rows carry the PM, an instance, a cycle or the generated order as entity_id (R3 G5); the payload text carries
///     skip_state requested / rejected.
/// </summary>
public static class G4S1
{
    public static DateOnly T => R1b.LocalToday(R1b.Chicago);

    public static string Key(string name) => "r4g4s1-" + name;

    /// <summary>An IANA zone known to Postgres that SiteDateMath cannot resolve here (S2).</summary>
    public static async Task<string> BadZoneAsync(TestDatabase fx)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        var names = await Sql.RowsAsync(conn,
            "SELECT name FROM pg_timezone_names WHERE name LIKE '%/%' AND name NOT LIKE 'posix/%' AND name NOT LIKE 'Etc/%' AND name NOT LIKE 'right/%' ORDER BY name");
        var bad = names.FirstOrDefault(n => !SiteDateMath.IsKnownZone(n));
        // Windows (invariant globalization, IANA to Windows map) has such zones. Linux with full tzdata (the CI runner) resolves every
        // database zone, so there a made-up IANA-shaped name stands in: the tests that use it only need a zone SiteDateMath refuses,
        // and the set-up SQL runs with triggers off, so the database does not check the name.
        bad ??= "Test/Unresolvable_Zone";
        Assert.False(SiteDateMath.IsKnownZone(bad), "pre-condition: the chosen zone is unresolvable by SiteDateMath");
        return bad;
    }

    /// <summary>S3: the site's zone and every PM instance / inspection snapshot at that site set to <paramref name="zone"/> (set-up only).</summary>
    public static async Task BreakSiteZoneAsync(TestDatabase fx, Guid site, string zone)
    {
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = @z WHERE id = @s", ("z", zone), ("s", site));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_instance SET site_tz_id = @z WHERE site_id = @s", ("z", zone), ("s", site));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.inspection_instance SET site_tz_id = @z WHERE site_id = @s", ("z", zone), ("s", site));
    }

    private static string Letters(string s) => string.Concat(s.Where(char.IsLetter)).ToLowerInvariant();

    private static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => !string.IsNullOrWhiteSpace(s),
        JsonValue v when v.TryGetValue<decimal>(out var d) => d > 0,
        _ => false,
    };

    /// <summary>S4: a truthy property whose name contains "zone".</summary>
    public static bool ZoneFlagged(JsonObject status) => status.Any(kv => Letters(kv.Key).Contains("zone", StringComparison.Ordinal) && Truthy(kv.Value));

    /// <summary>The R3 audit family of a PM (the PM, its instances, its cycles, its generated orders; R3 G5).</summary>
    private const string Family = """
        (entity_id = @p
         OR entity_id IN (SELECT id FROM app.pm_instance WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_cycle WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.work_order WHERE pm_schedule_id = @p))
        """;

    /// <summary>Rows of <paramref name="action"/> on the PM family written by <paramref name="actor"/> whose payload carries the quoted JSON value <paramref name="marker"/> (so the requested_by key never matches).</summary>
    public static Task<long> AuditByWithAsync(TestDatabase fx, Guid org, string action, Guid pm, Guid actor, string marker) =>
        fx.CountAsync(org, $"""
            SELECT count(*) FROM audit.audit_event
            WHERE action = @a AND actor_id = @u AND (coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '')) LIKE @m AND {Family}
            """, ("a", action), ("u", actor), ("m", "%\"" + marker + "\"%"), ("p", pm));

    /// <summary>S5: an allow-listed audit row about <paramref name="wo"/> written as a system job with <paramref name="actorName"/>, committed on the org's chain.</summary>
    public static Task<int> ForgeJobRowAsync(TestDatabase fx, Guid org, string action, Guid wo, string actorName) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            INSERT INTO audit.audit_event (org_id, id, seq, actor_id, actor_kind, actor_name, action, entity_type, entity_id, request_id, source, prev_hash, row_hash)
            SELECT h.org_id, uuidv7(), h.last_seq + 1, @actor, 'system_job', @name, @action, 'work_order', @e, uuidv7(), 'job', h.last_hash,
                   sha256(convert_to(gen_random_uuid()::text, 'UTF8'))
            FROM audit.audit_chain_head h WHERE h.org_id = @o
            """, ("o", org), ("actor", SystemActor.Id), ("name", actorName), ("action", action), ("e", wo)), commit: true);

    /// <summary>The site form body (Config SitesTests shape).</summary>
    public static object NewSite(string name, string? zone) => new
    {
        name, shortCode = (string?)null, addressLine1 = "1 Sample Street", addressLine2 = (string?)null, city = "Springfield", region = "IL", postalCode = (string?)null,
        country = "US", timeZone = zone, contactName = "Sam Supervisor", contactDetails = "site.contact@example.test", latitude = 39.7817m, longitude = -89.6501m,
    };

    public static string Token(int n) => $@"(?<!\d){n}(?!\d)";
}

/// <summary>
/// Run 4 Gate 4 stream 1: red-first tests (each with its sibling path) for G4-A1..A8 and the cheap lows A9, A12 of the fix catalogue
/// (dev_scratch\briefs\g4_fixes.md; CSE-A findings in dev_status.md "Gate 4"). Assumptions S1-S6 in <see cref="G4S1"/>, plus G1-G6 (R3Support),
/// B1-B5 (R2Support), I1-I10 (R5Support), A1-A4 (R1bSupport). Red until the stream 1 fixes land.
/// </summary>
public sealed class Gate4Stream1Tests(TestDatabase fx)
{
    private static DateOnly T => G4S1.T;

    // ============================================================================ G4-A1 protected editor may not activate (HIGH)

    [Fact] // G4-A1: a Planner creates a regulated Draft, a Supervisor edits its hard maximum on the draft; the Supervisor's activate answers 403 pm_separation_of_duties and allowedTransitions omits activate for them; the PM stays Draft with no instances; a third approver (the second administrator) sees activate and activates it (audited by that person)
    public async Task G4A1_GivenRegulatedDraftWithProtectedEditBySupervisor_WhenSupervisorActivates_Then403AndThirdApproverActivates()
    {
        var c = await R2Pm.SetupAsync(fx, G4S1.Key("a1-protected"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "g4a1pln", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "g4a1sup", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => i["hardMaxValue"] = 18, reason: "Authority interval is 18 months (synthetic)"), "supervisor edits the hard maximum of the draft");
        Assert.Equal(18, (int)(await R2Pm.ViewAsync(c.Admin, id))["hardMaxValue"]!);

        Assert.DoesNotContain("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        await R1b.CodeAsync(await R2Pm.ActivateAsync(sup.Client, id), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "protected editor activates");
        Assert.Equal(PmStates.Draft, (string?)(await R2Pm.ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await R2Pm.InstanceRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmActivated, id));

        var admin2 = await R2Pm.Admin2Async(fx, c);
        Assert.Contains("activate", R2Pm.Allowed(await R2Pm.ViewAsync(admin2, id)));
        var view = await R2Pm.ActivateOkAsync(admin2, id);
        Assert.Equal(PmStates.Active, (string?)view["state"]);
        Assert.Equal(1L, await R2Pm.AuditByAsync(fx, c.Org, SchedulingEvents.PmActivated, id, R2Pm.Admin2Id(c)));
    }

    [Fact] // G4-A1 sibling: a Supervisor who changed only a NON-protected attribute (estimated hours) of a Planner's regulated draft is still offered activate and activates it (200)
    public async Task G4A1_GivenRegulatedDraftWithNonProtectedEditBySupervisor_WhenSupervisorActivates_ThenActive()
    {
        var c = await R2Pm.SetupAsync(fx, G4S1.Key("a1-plain-edit"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "g4a1pln2", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "g4a1sup2", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => i["estimatedHours"] = 3.0m), "supervisor edits estimated hours");

        Assert.Contains("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        var view = await R2Pm.ActivateOkAsync(sup.Client, id);
        Assert.Equal(PmStates.Active, (string?)view["state"]);
        Assert.Equal(1L, await R2Pm.AuditByAsync(fx, c.Org, SchedulingEvents.PmActivated, id, sup.Id));
    }

    // ============================================================================ G4-A2 SuspendUntil resumes through ResumeAsync

    [Fact] // G4-A2: a PM suspended until tomorrow: the sweep on tomorrow's site-local morning resumes it through the resume path: Active, suspend fields cleared, instances out of Suspended, scheduling.pmschedule.resumed once by the system actor (system_job), the rebase audited with cause Resumed
    public async Task G4A2_GivenSuspendUntilReached_WhenSweepRuns_ThenResumedBySystemActor()
    {
        var c = await R2Pm.SetupAsync(fx, G4S1.Key("a2-resume"));
        var id = R1b.Id(await R2Pm.ActiveAsync(c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(20)), lead: 14)));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, id, "Line shut for refit (synthetic)", T.AddDays(1)), "suspend until tomorrow");

        await R3Pm.SweepAsync(c.Org, R3Pm.Morning(T.AddDays(1)));

        var view = await R2Pm.ViewAsync(c.Admin, id);
        Assert.Equal(PmStates.Active, (string?)view["state"]);
        Assert.Null(view["suspendUntil"]);
        Assert.Null(view["suspendCause"]);
        Assert.All(R2Pm.Instances(view), i => Assert.NotEqual(PmInstanceStates.Suspended, (string?)i["state"]));
        Assert.Equal(1L, await R2Pm.AuditByAsync(fx, c.Org, SchedulingEvents.PmResumed, id, SystemActor.Id, R3Pm.SystemJobKind));
        Assert.Contains("Resumed", await R2Pm.AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, id), StringComparison.Ordinal);
    }

    [Fact] // G4-A2 sibling: a PM suspended until a date still in the future stays Suspended after the sweep (until kept, nothing resumed)
    public async Task G4A2_GivenSuspendUntilInFuture_WhenSweepRuns_ThenStillSuspended()
    {
        var c = await R2Pm.SetupAsync(fx, G4S1.Key("a2-future"));
        var id = R1b.Id(await R2Pm.ActiveAsync(c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(20)), lead: 14)));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, id, "Line shut for refit (synthetic)", T.AddDays(5)), "suspend for five days");

        await R3Pm.SweepAsync(c.Org, R3Pm.Morning(T.AddDays(1)));

        var view = await R2Pm.ViewAsync(c.Admin, id);
        Assert.Equal(PmStates.Suspended, (string?)view["state"]);
        Assert.Equal(T.AddDays(5), R1b.ParseDay(view["suspendUntil"]));
        Assert.Equal(0L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmResumed, id));
    }

    // ============================================================================ G4-A3 regulated skip request and rejection audited

    [Fact] // G4-A3: a Supervisor's regulated skip REQUEST writes scheduling.pminstance.skipped (skip_state requested) by that Supervisor in the same transaction; another Supervisor's REJECTION writes a second row (skip_state rejected) by the decider with the rejection reason; the cycle stays open and the order live
    public async Task G4A3_GivenRegulatedSkip_WhenRequestedThenRejected_ThenBothAudited()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a3-reject"));
        var view = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, regulated: true));
        var pm = R1b.Id(view);
        var instance = R3Pm.InstanceId(view);
        await R3Pm.SweepAsync(c.Org);
        var wo = R3Pm.Gid(Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, pm)), "id");
        var sup1 = await R2Pm.UserAsync(fx, c, "SUP", "g4a3sup1", c.Site);
        var sup2 = await R2Pm.UserAsync(fx, c, "SUP", "g4a3sup2", c.Site);
        const string rejection = "The authority interval applies (synthetic G4)";

        await R1b.OkAsync(await R3Pm.SkipAsync(sup1.Client, instance, "Asset under authority-approved overhaul (synthetic)"), "regulated skip request");

        Assert.Equal(1L, await R3Pm.AuditAsync(fx, c.Org, "scheduling.pminstance.skip_requested", pm)); // CO-R7-16 CR-3 (disclosed edit; was InstanceSkipped)
        Assert.Equal(1L, await G4S1.AuditByWithAsync(fx, c.Org, "scheduling.pminstance.skip_requested", pm, sup1.Id, "requested") /* CO-R7-16 CR-3 (disclosed edit) */);

        await R1b.OkAsync(await R3Pm.DecideSkipAsync(sup2.Client, instance, false, rejection), "reject");

        Assert.Equal(0L, await R3Pm.AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm)); // CO-R7-16 CR-3 (disclosed edit; was 2L): neither row is a skip
        Assert.Equal(1L, await G4S1.AuditByWithAsync(fx, c.Org, "scheduling.pminstance.skip_rejected", pm, sup2.Id, "rejected") /* CO-R7-16 CR-3 (disclosed edit) */);
        Assert.Contains(rejection, await R3Pm.AuditTextAsync(fx, c.Org, "scheduling.pminstance.skip_rejected", pm) /* CO-R7-16 CR-3 (disclosed edit) */, StringComparison.Ordinal);
        var cycle = Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Open, R3Pm.S(cycle, "outcome"));
        Assert.Equal("rejected", R3Pm.S(cycle, "skip_state"));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, wo));
    }

    [Fact] // G4-A3 sibling: a NON-regulated skip applies at once and writes exactly one scheduling.pminstance.skipped row, carrying neither skip_state requested nor rejected
    public async Task G4A3_GivenNonRegulatedSkip_WhenApplied_ThenOneSkippedRowWithoutRequestState()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a3-plain"));
        var view = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14));
        var pm = R1b.Id(view);
        await R3Pm.SweepAsync(c.Org);
        Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, pm));

        await R1b.OkAsync(await R3Pm.SkipAsync(c.Admin, R3Pm.InstanceId(view), "Line idle this month (synthetic)"), "non-regulated skip");

        Assert.Equal(1L, await R3Pm.AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
        var text = await R3Pm.AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm);
        Assert.DoesNotContain("\"requested\"", text, StringComparison.Ordinal); // the value, not the requested_by key
        Assert.DoesNotContain("\"rejected\"", text, StringComparison.Ordinal);
        Assert.Equal(PmCycleOutcomes.Skipped, R3Pm.S(Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, pm)), "outcome"));
    }

    // ============================================================================ G4-A4 entered certificate needs a second person to seal (K97)

    [Fact] // G4-A4: an entered (existing) certificate is stored Passed (not Sealed), source entered, no seal stamp and no sealed audit; the person who entered it is not offered seal and gets 403 ins_separation_of_duties; a Planner (no scheduling.approve) 403; the second administrator seals: Sealed, sealed by them, valid through = the certificate expiry, scheduling.inspection.sealed once naming source entered
    public async Task G4A4_GivenEnteredCertificate_WhenSealed_ThenOnlyADifferentApproverSeals()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a4-entered"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "g4a4pln", c.Site);
        var expiry = T.AddMonths(11);

        var entered = await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(await R3Pm.NewAssetAsync(c), null, expiry: expiry));

        var id = R1b.Id(entered);
        Assert.Equal(InspectionStates.Passed, R5Ins.S(entered, "state"));
        Assert.Equal(InspectionSources.Entered, R5Ins.S(entered, "source"));
        var row = await R5Ins.InstanceRowAsync(fx, c.Org, id);
        Assert.Equal(InspectionStates.Passed, R5Ins.S(row, "state"));
        Assert.Null(row["sealed_at"]);
        Assert.Null(row["sealed_by"]);
        Assert.Equal(0L, await R5Ins.InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id));
        Assert.DoesNotContain(InspectionActions.Seal, R5Ins.Allowed(await R5Ins.ViewAsync(c.Admin, id)));

        await R1b.CodeAsync(await R5Ins.SealAsync(c.Admin, id), HttpStatusCode.Forbidden, InspectionCodes.SeparationOfDuties, "the person who entered it seals");
        await R1b.StatusAsync(await R5Ins.SealAsync(planner.Client, id), HttpStatusCode.Forbidden, "planner seals (no scheduling.approve)");
        Assert.Equal(InspectionStates.Passed, R5Ins.S(await R5Ins.InstanceRowAsync(fx, c.Org, id), "state"));

        var admin2 = await R2Pm.Admin2Async(fx, c);
        Assert.Contains(InspectionActions.Seal, R5Ins.Allowed(await R5Ins.ViewAsync(admin2, id)));
        var sealedView = await R5Ins.SealOkAsync(admin2, id);
        Assert.Equal(InspectionStates.Sealed, R5Ins.S(sealedView, "state"));
        Assert.Equal(R2Pm.Admin2Id(c).ToString(), R5Ins.S(sealedView, "sealedBy"));
        Assert.Equal(expiry, R5Ins.D(sealedView, "validThroughLocalDate"));
        Assert.Equal(1L, await R5Ins.InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id));
        Assert.Contains(InspectionSources.Entered, await R5Ins.InsAuditTextAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id), StringComparison.Ordinal);
    }

    [Fact] // G4-A4 sibling: a location-only entered certificate entered by a Planner is also Passed, and a Supervisor (scheduling.approve, a different person) seals it through the same seal route
    public async Task G4A4_GivenLocationCertificateEnteredByPlanner_WhenSupervisorSeals_ThenSealed()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a4-location"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "g4a4pln2", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "g4a4sup2", c.Site);

        var entered = await R5Ins.ExistingOkAsync(planner.Client, R5Ins.ExistingBody(null, c.X.S.Room1));

        var id = R1b.Id(entered);
        Assert.Equal(InspectionStates.Passed, R5Ins.S(entered, "state"));
        var sealedView = await R5Ins.SealOkAsync(sup.Client, id);
        Assert.Equal(InspectionStates.Sealed, R5Ins.S(sealedView, "state"));
        Assert.Equal(sup.Id.ToString(), R5Ins.S(sealedView, "sealedBy"));
    }

    // ============================================================================ G4-A5 a later same-day digest is delivered

    [Fact] // G4-A5: two reminder runs the same site-local day, a new PM coming due between them: the technician gets TWO pm_due_digest notifications; the second PM's reminder row is sent with the SECOND notification's id (not the morning digest's)
    public async Task G4A5_GivenNewItemBetweenTwoSameDayRuns_WhenSecondRunSends_ThenSecondDigestDelivered()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a5-second-digest"));
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "g4a5tec", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var pm1 = R1b.Id(await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 14, team: team)));
        await R3Pm.SweepAsync(c.Org);
        var morning = R3Pm.Morning(T.AddDays(1));
        await R3Pm.RemindAsync(c.Org, morning);
        Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));

        var pm2 = R1b.Id(await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(12)), lead: 14, team: team)));
        await R3Pm.SweepAsync(c.Org);
        await R3Pm.RemindAsync(c.Org, morning.AddHours(3));

        var notices = await R3Pm.NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest");
        Assert.Equal(2, notices.Length);
        var second = Assert.Single((await R3Pm.PmReminderRowsAsync(fx, c.Org, pm2)), r => R3Pm.S(r, "recipient_user_id") == tech.Id.ToString());
        Assert.Equal("sent", R3Pm.S(second, "state"));
        Assert.Equal(R3Pm.S(notices[1], "id"), R3Pm.S(second, "notification_id"));
        var first = Assert.Single((await R3Pm.PmReminderRowsAsync(fx, c.Org, pm1)), r => R3Pm.S(r, "recipient_user_id") == tech.Id.ToString());
        Assert.Equal(R3Pm.S(notices[0], "id"), R3Pm.S(first, "notification_id"));
    }

    [Fact] // G4-A5 sibling: a repeat run the same day with no new item sends nothing (still one pm_due_digest, one sent row)
    public async Task G4A5_GivenRepeatRunWithoutNewItem_WhenRunAgain_ThenNothingMoreSent()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a5-repeat"));
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "g4a5tec2", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var pm = R1b.Id(await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 14, team: team)));
        await R3Pm.SweepAsync(c.Org);
        var morning = R3Pm.Morning(T.AddDays(1));

        await R3Pm.RemindAsync(c.Org, morning);
        await R3Pm.RemindAsync(c.Org, morning.AddHours(3));

        Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
        Assert.Single((await R3Pm.PmReminderRowsAsync(fx, c.Org, pm)), r => R3Pm.S(r, "recipient_user_id") == tech.Id.ToString());
    }

    // ============================================================================ G4-A6 unresolvable site zone

    [Fact] // G4-A6: the site form refuses a zone the database knows but SiteDateMath cannot resolve: create 422 on timeZone (no site stored), edit 422 on timeZone (zone unchanged)
    public async Task G4A6_GivenUnresolvableZone_WhenSiteFormSaved_Then422TimeZone()
    {
        var o = await R2.OrgAsync(fx, G4S1.Key("a6-site-form"));
        var admin = await fx.AdminAsync(o);
        var bad = await G4S1.BadZoneAsync(fx);
        var name = "G4 Zone Yard " + Guid.NewGuid().ToString("N")[..6];

        await R1b.FieldErrorAsync(await admin.PostAsync("/api/v1/sites", G4S1.NewSite(name, bad)), "create site with an unresolvable zone", "timeZone");
        Assert.Empty(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/sites?search={Uri.EscapeDataString(name)}")));

        var detail = await R1b.OkAsync(await admin.GetAsync($"/api/v1/sites/{o.Org.SiteId}"), "GET site");
        var res = await admin.PutAsync($"/api/v1/sites/{o.Org.SiteId}", new
        {
            name = (string?)detail["name"], shortCode = (string?)detail["shortCode"], addressLine1 = (string?)detail["addressLine1"] ?? "1 Sample Street",
            city = (string?)detail["city"] ?? "Springfield", country = (string?)detail["country"] ?? "US", timeZone = bad, rowVersion = (int)detail["rowVersion"]!,
        });
        await R1b.FieldErrorAsync(res, "edit site to an unresolvable zone", "timeZone");
        Assert.Equal(R1b.Chicago, (string?)(await R1b.OkAsync(await admin.GetAsync($"/api/v1/sites/{o.Org.SiteId}"), "GET site"))["timeZone"]);
    }

    [Fact] // G4-A6 sibling: a resolvable zone (America/Chicago) is still accepted by the site form
    public async Task G4A6_GivenResolvableZone_WhenSiteCreated_ThenSaved()
    {
        var o = await R2.OrgAsync(fx, G4S1.Key("a6-site-ok"));
        var admin = await fx.AdminAsync(o);
        var name = "G4 Good Yard " + Guid.NewGuid().ToString("N")[..6];

        var res = await admin.PostAsync("/api/v1/sites", G4S1.NewSite(name, R1b.Chicago));

        Assert.True(res.IsSuccessStatusCode, $"create site: expected 2xx, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Single(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/sites?search={Uri.EscapeDataString(name)}")));
    }

    [Fact] // G4-A6: the reminder run isolates each item: a PM instance at a site whose zone cannot be resolved (set by SQL, S3) does not stop the other site's due digest (the technician still gets it, its row sent); the failing item is logged with an id
    public async Task G4A6_GivenOneItemWithUnresolvableZone_WhenRemindersRun_ThenOtherItemsStillSent()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a6-remind"));
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "g4a6tec", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var good = R1b.Id(await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 14, team: team)));
        var badAsset = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var badView = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, badAsset, R2Pm.Monthly(T.AddDays(10)), lead: 14, site: c.Site2));
        var badPm = R1b.Id(badView);
        var badInstance = R3Pm.InstanceId(badView);
        await R3Pm.SweepAsync(c.Org);
        await G4S1.BreakSiteZoneAsync(fx, c.Site2, await G4S1.BadZoneAsync(fx));

        await R3Pm.RemindAsync(c.Org, R3Pm.Morning(T.AddDays(1)));

        Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
        var mine = (await R3Pm.PmReminderRowsAsync(fx, c.Org, good)).Where(r => R3Pm.S(r, "recipient_user_id") == tech.Id.ToString()).ToArray();
        Assert.Equal("sent", R3Pm.S(Assert.Single(mine), "state"));
        var logs = R3Pm.Logs.Text;
        var named = new[] { badInstance, badPm, c.Site2 }.Any(id => logs.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.True(named, "the failing reminder item is logged with its id (instance, PM or site)");
    }

    [Fact] // G4-A6: the inspection sweep isolates each item: an entered certificate at a site whose zone cannot be resolved does not stop the expiry flag of a certificate at the other site (expired_at set, scheduling.inspection.expired once)
    public async Task G4A6_GivenOneCertificateWithUnresolvableZone_WhenSweepRuns_ThenOtherCertificateStillExpires()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a6-sweep"));
        var good = R1b.Id(await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(await R3Pm.NewAssetAsync(c), null, expiry: T.AddDays(1))));
        var badAsset = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        await R5Ins.ExistingOkAsync(c.Admin, R5Ins.ExistingBody(badAsset, null, expiry: T.AddDays(1)));
        await G4S1.BreakSiteZoneAsync(fx, c.Site2, await G4S1.BadZoneAsync(fx));

        await R5Ins.SweepAsync(c.Org, R5Ins.Morning(T.AddDays(3)));

        Assert.NotNull((await R5Ins.InstanceRowAsync(fx, c.Org, good))["expired_at"]);
        Assert.Equal(1L, await R5Ins.InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionExpired, good));
    }

    [Fact] // G4-A6: the worker status flags an unresolvable site zone (S4) after a sweep; sibling path: an organization whose zones all resolve is not flagged
    public async Task G4A6_GivenUnresolvableSiteZone_WhenWorkerStatusRead_ThenFlagged()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a6-status"));
        var ok = await R3Pm.CtxAsync(fx, G4S1.Key("a6-status-ok"));
        await G4S1.BreakSiteZoneAsync(fx, c.Site2, await G4S1.BadZoneAsync(fx));
        await R3Pm.SweepAsync(c.Org);
        await R3Pm.SweepAsync(ok.Org);

        var flagged = await R1b.OkAsync(await R3Pm.WorkerStatusAsync(c.Admin), "GET worker status (bad zone)");
        var clean = await R1b.OkAsync(await R3Pm.WorkerStatusAsync(ok.Admin), "GET worker status (good zones)");

        Assert.True(G4S1.ZoneFlagged(flagged), $"worker status flags the unresolvable site zone: {flagged.ToJsonString()}");
        Assert.False(G4S1.ZoneFlagged(clean), $"worker status of an organization whose zones resolve is not flagged: {clean.ToJsonString()}");
    }

    // ============================================================================ G4-A7 KPI formula built from the version; no past effective date

    [Fact] // G4-A7: the KPI definition's formula text is BUILT from the saved version: it states both grace values (17 and 23) and differs from the fixed default text; two versions that differ only in how skipped cycles count have different formula texts
    public async Task G4A7_GivenKpiVersions_WhenSaved_ThenFormulaTextBuiltFromCountsAndGrace()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a7-formula"));
        var v1 = R1b.Items(await R1b.OkAsync(await R3Pm.KpiDefinitionsAsync(c.Admin), "GET KPI definitions")).OrderBy(k => (int)k["version"]!).First();
        var a = R3Pm.KpiBody(17, 23, T.AddDays(1));
        a["countSkipped"] = "not_completed";
        var b = R3Pm.KpiBody(17, 23, T.AddDays(2));

        var savedA = await R3Pm.OkOrCreatedAsync(await R3Pm.SaveKpiAsync(c.Admin, a), "save KPI version (skipped not completed)");
        var savedB = await R3Pm.OkOrCreatedAsync(await R3Pm.SaveKpiAsync(c.Admin, b), "save KPI version (skipped excluded)");

        var textA = (string)savedA["formulaText"]!;
        var textB = (string)savedB["formulaText"]!;
        Assert.Matches(new Regex(G4S1.Token(17)), textA);
        Assert.Matches(new Regex(G4S1.Token(23)), textA);
        Assert.NotEqual((string?)v1["formulaText"], textA);
        Assert.NotEqual(textA, textB);
    }

    [Fact] // G4-A7: an effective date in the past is refused 422 on effectiveFrom and no version is stored; sibling path: a future effective date is saved as the next version
    public async Task G4A7_GivenPastEffectiveFrom_WhenSaved_Then422AndFutureDateAccepted()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a7-past"));
        var before = R1b.Items(await R1b.OkAsync(await R3Pm.KpiDefinitionsAsync(c.Admin), "GET KPI definitions")).Length;

        await R1b.FieldErrorAsync(await R3Pm.SaveKpiAsync(c.Admin, R3Pm.KpiBody(2, 3, T.AddDays(-1))), "KPI effective yesterday", "effectiveFrom");
        Assert.Equal(before, R1b.Items(await R1b.OkAsync(await R3Pm.KpiDefinitionsAsync(c.Admin), "GET KPI definitions")).Length);

        var saved = await R3Pm.OkOrCreatedAsync(await R3Pm.SaveKpiAsync(c.Admin, R3Pm.KpiBody(2, 3, T.AddDays(1))), "KPI effective tomorrow");
        Assert.Equal(T.AddDays(1), R1b.ParseDay(saved["effectiveFrom"]));
        Assert.Equal(before + 1, R1b.Items(await R1b.OkAsync(await R3Pm.KpiDefinitionsAsync(c.Admin), "GET KPI definitions")).Length);
    }

    // ============================================================================ G4-A8 deadline-clock correction bounds

    private async Task<(WoQa.Ctx X, Guid Wo, Guid Clock)> ClockAsync(string key, int length, int capDays, int orderAgeDays, int startDaysAgo)
    {
        var x = await WoQa.SetupAsync(fx, G4S1.Key(key));
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(length, extensionMaxCount: 1, extensionCapDays: capDays, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, wo, orderAgeDays);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-startDaysAgo)));
        return (x, wo, clock);
    }

    [Fact] // G4-A8: a correction to a start BEFORE the order was created is refused 422 (newStartAt); a correction to a later start that would push the due date past (original start + the template's extension cap days) is refused 422; nothing is written for either (no correction row, no retargeted audit, due unchanged)
    public async Task G4A8_GivenCorrectionOutsideBounds_WhenCorrected_Then422AndNothingWritten()
    {
        var (x, wo, clock) = await ClockAsync("a8-bounds", length: 30, capDays: 35, orderAgeDays: 25, startDaysAgo: 20);
        var due = R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]);

        await R1b.FieldErrorAsync(await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-30), "Reported on an earlier shift (synthetic)"),
            "corrected start before the order existed", "newStartAt", "startAt");
        await R1b.FieldErrorAsync(await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-1), "Event was really yesterday (synthetic)"),
            "corrected start pushes the due past the extension cap", "newStartAt", "startAt", "dueLocalDate");

        Assert.Equal(0L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
        Assert.Equal(0L, await R1b.DeadlineAuditAsync(fx, x.Org, R1b.ClockRetargeted, wo));
        Assert.Equal(due, R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));
    }

    [Fact] // G4-A8 sibling: a correction to an EARLIER start that is still after the order's creation (due inside the cap) is accepted: due recomputed, one correction row
    public async Task G4A8_GivenCorrectionToEarlierStartInsideBounds_WhenCorrected_ThenDueRecomputed()
    {
        var (x, wo, clock) = await ClockAsync("a8-earlier", length: 30, capDays: 35, orderAgeDays: 25, startDaysAgo: 20);
        var at = DateTimeOffset.UtcNow.AddDays(-22);

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, at, "Leak was reported two days earlier (synthetic)"), "correct to an earlier start");

        var d = R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock);
        Assert.Equal(SiteDateMath.ToSiteLocalDate(at, R1b.Chicago).AddDays(30), R1b.ParseDay(d["dueLocalDate"]));
        Assert.Equal(1L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
    }

    [Fact] // G4-A8 ruling: a BREACHED clock corrected to a later start whose new due is in the future: status re-derived from the new due (no longer breached); the recorded breach (workorders.clock.breached) stays
    public async Task G4A8_GivenBreachedClock_WhenCorrectedToFutureDue_ThenStatusRederivedAndBreachAuditKept()
    {
        var (x, wo, clock) = await ClockAsync("a8-breached", length: 2, capDays: 30, orderAgeDays: 15, startDaysAgo: 10);
        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.Zero);
        Assert.Equal("breached", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["status"]);
        Assert.Equal(1L, await R1b.DeadlineAuditAsync(fx, x.Org, R1b.ClockBreached, wo));

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddHours(-1), "The event was logged on the wrong day (synthetic)"), "correct the breached clock");

        var d = R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock);
        Assert.True(R1b.ParseDay(d["dueLocalDate"]) >= T, "the corrected due is today or later");
        Assert.Contains((string?)d["status"], new[] { "running", "extended" });
        Assert.Equal(1L, await R1b.DeadlineAuditAsync(fx, x.Org, R1b.ClockBreached, wo));
    }

    // ============================================================================ G4-A9 PM loop guard matches the PM generation job

    private async Task<(R2Pm.Ctx C, Guid Pm, Guid Wo)> EventPmWithOrderAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key(key));
        var asset = await R3Pm.NewAssetAsync(c);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, title: "Ordinary order on the event asset (G4)", assets: [asset])));
        var view = await R3Pm.ActivateAsync(fx, c, R4Pm.BodyWith(c, asset, [R4Pm.EventTrigger(PmEventCodes.WorkOrderCompleted)]));
        await R4Pm.SweepAsync(c.Org);
        return (c, R1b.Id(view), wo);
    }

    [Fact] // G4-A9: an allow-listed event row written by the PM generation job (system_job, actor name of PmGenerationJobs) never triggers an event PM: no cycle, no order
    public async Task G4A9_GivenEventRowWrittenByPmGenerationJob_WhenSwept_ThenNoCycle()
    {
        var (c, pm, wo) = await EventPmWithOrderAsync("a9-guard");
        Assert.Empty(await R3Pm.CyclesAsync(fx, c.Org, pm));

        await G4S1.ForgeJobRowAsync(fx, c.Org, "workorders.workorder.completed", wo, $"{SystemActor.Name} ({Wrenchwell.Hosting.PmGenerationJobs.Kind})");
        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await R3Pm.CyclesAsync(fx, c.Org, pm));
        Assert.Empty(await R3Pm.OrdersAsync(fx, c.Org, pm));
    }

    [Fact] // G4-A9 sibling: the same row written by ANOTHER system job (the reminder job) is an ordinary event: one cycle
    public async Task G4A9_GivenEventRowWrittenByAnotherJob_WhenSwept_ThenOneCycle()
    {
        var (c, pm, wo) = await EventPmWithOrderAsync("a9-other-job");

        await G4S1.ForgeJobRowAsync(fx, c.Org, "workorders.workorder.completed", wo, $"{SystemActor.Name} ({Wrenchwell.Hosting.ReminderJobs.Kind})");
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, pm));
    }

    // ============================================================================ G4-A12 change notice lists only the recipient's orders

    [Fact] // G4-A12: a two-site PM with one open generated order per site, each assigned to a technician of that site: an edit's pm_change_notice body for each lists only the order they can view (never the other site's number); sibling path: an all-sites technician assigned to both sees both numbers
    public async Task G4A12_GivenTwoSitePmOrders_WhenChangeNoticeSent_ThenEachBodyListsOnlyViewableOrders()
    {
        var c = await R3Pm.CtxAsync(fx, G4S1.Key("a12-notice"));
        var techA = await R2Pm.UserAsync(fx, c, "TEC", "g4a12a", c.Site);
        var techB = await R2Pm.UserAsync(fx, c, "TEC", "g4a12b", c.Site2);
        var techAll = await R2Pm.UserAsync(fx, c, "TEC", "g4a12all");
        var assetA = await R3Pm.NewAssetAsync(c);
        var assetB = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var input = R2Pm.Input(c, targets: [R2Pm.AssetTarget(assetA, c.Site), R2Pm.AssetTarget(assetB, c.Site2)], triggers: [R2Pm.Trigger(R2Pm.Monthly(T.AddDays(5)))]);
        input["leadTimeDays"] = 14;
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, input));
        await R3Pm.SweepAsync(c.Org);
        var orders = await R3Pm.OrdersAsync(fx, c.Org, pm);
        Assert.Equal(2, orders.Length);
        var orderA = orders.Single(o => R3Pm.S(o, "site_id") == c.Site.ToString());
        var orderB = orders.Single(o => R3Pm.S(o, "site_id") == c.Site2.ToString());
        var (woA, numberA) = (R3Pm.Gid(orderA, "id"), R3Pm.S(orderA, "number")!);
        var (woB, numberB) = (R3Pm.Gid(orderB, "id"), R3Pm.S(orderB, "number")!);
        foreach (var wo in new[] { woA, woB }) await R6a.ApprovedAsync(c.Admin, wo);
        await R3bQa.AssignOkAsync(c.Admin, woA, [techA.Id, techAll.Id], ack: true, reason: "QA set-up (G4)");
        await R3bQa.AssignOkAsync(c.Admin, woB, [techB.Id, techAll.Id], ack: true, reason: "QA set-up (G4)");

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, pm, i => i["estimatedHours"] = 2.5m), "edit the PM");

        var bodyA = R3Pm.S(Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, techA.Id, "pm_change_notice")), "body")!;
        Assert.Contains(numberA, bodyA, StringComparison.Ordinal);
        Assert.DoesNotContain(numberB, bodyA, StringComparison.Ordinal);
        var bodyB = R3Pm.S(Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, techB.Id, "pm_change_notice")), "body")!;
        Assert.Contains(numberB, bodyB, StringComparison.Ordinal);
        Assert.DoesNotContain(numberA, bodyB, StringComparison.Ordinal);
        var bodyAll = R3Pm.S(Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, techAll.Id, "pm_change_notice")), "body")!;
        Assert.Contains(numberA, bodyAll, StringComparison.Ordinal);
        Assert.Contains(numberB, bodyAll, StringComparison.Ordinal);
    }
}
