using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run2.CustodyQa;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round E, fn-ast-custody-overdue (FunctionalSpec_Wrenchwell_Custody_v1 section 7, verification list section 11 item 4).
/// Contract (Round E brief): <c>Wrenchwell.Hosting.CustodyOverdueJobs</c> with <c>RunForOrganizationAsync(Guid orgId,
/// CancellationToken)</c> (the static <c>RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)</c> of the
/// WarrantyAlertJobs pattern is accepted too), called from OrganizationJobs.RunCycleAsync (structural test). Time comes from the
/// injected IClock: the job is resolved from a service provider of the suite whose IClock is a <see cref="TravelClock"/> pinned to
/// a chosen instant (the AuditSealingTests pattern); the records themselves are checked out through the API at real time with a
/// due-back one hour ahead, so the job's pinned instants (two or more days ahead, all on Tuesday to Friday in America/Chicago, the
/// site zone) find them overdue.
/// Recipients (spec 4.8): custody_overdue to the holder and the person who checked it out at flag time, then to the holder once per
/// business day of the site (the flag notice is that day's notice); custody_overdue_escalation to the users holding
/// custody.administer at the asset's site at flag time and once more after custody.overdue_escalation_hours (72). The spec's
/// section 7 wording ("every escalation_hours since escalated_at") and section 4.8 ("again once") differ; only the first repeat
/// is asserted here (no third escalation within the same window).
/// Notifications are counted as app.notification rows of the type code for the recipient about the record (subject_record_id).
/// </summary>
public sealed class CustodyJobTests(TestDatabase fx)
{
    /// <summary>IClock that is either pinned to an instant or follows real time.</summary>
    private sealed class TravelClock : IClock
    {
        public DateTimeOffset? Pinned { get; set; }

        public DateTimeOffset UtcNow => Pinned ?? DateTimeOffset.UtcNow;
    }

    private static readonly object Gate = new();
    private static readonly TravelClock Clock = new();
    private static ServiceProvider? _services;

    private static readonly TimeZoneInfo Chicago = FindChicago();

    private static TimeZoneInfo FindChicago()
    {
        foreach (var id in new[] { "America/Chicago", "Central Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new InvalidOperationException("No time zone for America/Chicago on this machine.");
    }

    /// <summary>
    /// Gate 4 CSE-R2-07: the real notifier, except that a request about a record listed in <see cref="FailFor"/> throws (a stand-in
    /// for a database failure while that record is processed). Registered in this class's service provider only; the set is empty
    /// unless a test fills it, so the other job tests see the real notifier.
    /// </summary>
    private sealed class FailingNotifier(INotifier inner) : INotifier
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> FailFor = new();

        public Task<NotifyResult> NotifyAsync(NotifyRequest request, CancellationToken ct = default) =>
            request.SubjectRecordId is { } id && FailFor.ContainsKey(id)
                ? throw new InvalidOperationException("QA: simulated failure while notifying about one record")
                : inner.NotifyAsync(request, ct);

        public Task<NotifyResult> NotifyAdministratorsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
            string? dedupePrefix, CancellationToken ct = default) =>
            subjectRecordId is { } id && FailFor.ContainsKey(id)
                ? throw new InvalidOperationException("QA: simulated failure while notifying about one record")
                : inner.NotifyAdministratorsAsync(typeCode, data, subjectRecordType, subjectRecordId, dedupePrefix, ct);

        // Run 16 R5 (FX16-40, disclosed F1861): the new INotifier member, passed through like the others
        public Task<NotifyResult> NotifySecurityContactsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
            string? dedupePrefix, CancellationToken ct = default, IReadOnlyCollection<Guid>? exclude = null) =>
            inner.NotifySecurityContactsAsync(typeCode, data, subjectRecordType, subjectRecordId, dedupePrefix, ct, exclude);

        public Task<bool> MailConfiguredAsync(CancellationToken ct = default) => inner.MailConfiguredAsync(ct);
    }

    private static ServiceProvider Services
    {
        get
        {
            lock (Gate)
            {
                if (_services is not null) return _services;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-custody-job");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                services.AddScoped<INotifier>(sp => new FailingNotifier(sp.GetRequiredService<Notifier>())); // CSE-R2-07
                _services = services.BuildServiceProvider();
                return _services;
            }
        }
    }

    /// <summary>The instant of a local Chicago time on a date.</summary>
    private static DateTimeOffset At(DateOnly day, int hour)
    {
        var local = day.ToDateTime(new TimeOnly(hour, 0), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Chicago.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>A Tuesday at least two days after today in Chicago (so Tuesday to Friday of that week are business days).</summary>
    private static DateOnly NextTuesday()
    {
        var d = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Chicago).DateTime).AddDays(2);
        while (d.DayOfWeek != DayOfWeek.Tuesday) d = d.AddDays(1);
        return d;
    }

    /// <summary>Runs the overdue job for one organization with the clock pinned at <paramref name="at"/>.</summary>
    private static async Task RunJobAsync(Guid org, DateTimeOffset at)
    {
        var type = typeof(OrganizationJobs).Assembly.GetType("Wrenchwell.Hosting.CustodyOverdueJobs");
        Assert.True(type is not null, "Wrenchwell.Hosting.CustodyOverdueJobs does not exist yet");
        Clock.Pinned = at;
        try
        {
            var instance = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            if (instance is not null)
            {
                await using var scope = Services.CreateAsyncScope();
                var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)instance.Invoke(job, [org, CancellationToken.None])!;
                return;
            }

            var stat = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
            Assert.True(stat is not null, "CustodyOverdueJobs has neither RunForOrganizationAsync(Guid, CancellationToken) nor RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
            await (Task)stat!.Invoke(null, [Services.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None])!;
        }
        finally
        {
            Clock.Pinned = null;
        }
    }

    /// <summary>A fresh organization: Ada (admin) checks out the tool to Theo (tech) due in one hour. Also a S1 supervisor and an S2-only supervisor.</summary>
    private async Task<(Ctx X, Guid Record, Guid Sup, Guid Sup2)> OverdueSetupAsync(string key)
    {
        var x = await SetupAsync(fx, key);
        var sup = await fx.UserAsync(x.O, BaselineRoles.Supervisor, "sup", x.O.Org.SiteId);
        var sup2 = await fx.UserAsync(x.O, BaselineRoles.Supervisor, "sup2", x.S.Site2);
        var rec = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId, due: DateTimeOffset.UtcNow.AddHours(1)));
        return (x, Id(rec), sup.Id, sup2.Id);
    }

    private Task<long> Overdue(Ctx x, Guid who, Guid rec) => fx.NotesAsync(x.O.Org.OrgId, "custody_overdue", who, rec);

    private Task<long> Escalation(Ctx x, Guid who, Guid rec) => fx.NotesAsync(x.O.Org.OrgId, "custody_overdue_escalation", who, rec);

    private Task<long> FlagAudits(Ctx x, Guid rec) => fx.AuditAsync(x.O.Org.OrgId, "assets.custody.overdue_flagged", rec);

    [Fact] // spec 7 / 11.4: the first run flags once (one audit event by the system, days_overdue and due_back_at), notifies holder and checker once, escalates to custody.administer holders at the site; a second run the same day adds nothing
    public async Task Custody_Job_GivenOverdueRecord_WhenRunTwiceTheSameDay_ThenFlaggedOnceAuditedOnceNotifiedOncePerRecipient()
    {
        var (x, rec, sup, sup2) = await OverdueSetupAsync("r2e-job1");
        var tue = NextTuesday();

        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));

        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND overdue_flagged_at IS NOT NULL AND status = 'out'", ("id", rec)));
        Assert.Equal(1L, await FlagAudits(x, rec));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'assets.custody.overdue_flagged' AND entity_id = @e AND actor_kind = 'system_job' AND new_value ? 'days_overdue' AND new_value ? 'due_back_at'",
            ("e", rec)));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, rec)); // holder
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, rec)); // the person who checked it out
        Assert.Equal(0L, await Overdue(x, x.O.Admin2Id, rec));
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(1L, await Escalation(x, manager, rec)); // custody.administer at S1
        Assert.Equal(0L, await Escalation(x, sup2, rec)); // a supervisor of S2 only is not told about an S1 record
        Assert.Equal(0L, await Escalation(x, x.O.Org.TechId, rec)); // TEC has no custody.administer

        var view = await RecordAsync(x.Admin, rec);
        Assert.True((bool)view["overdue"]!);
        Assert.NotNull(view["overdueFlaggedAt"]);

        await RunJobAsync(x.O.Org.OrgId, At(tue, 10)); // re-run, same instant
        await RunJobAsync(x.O.Org.OrgId, At(tue, 16)); // later the same business day
        Assert.Equal(1L, await FlagAudits(x, rec));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, rec));
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, rec));
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(1L, await Escalation(x, manager, rec));
    }

    [Fact] // spec 7: the next business day the holder gets one reminder (not the checker, no new escalation, no new flag event); a re-run that day adds nothing
    public async Task Custody_Job_GivenFlaggedRecord_WhenNextBusinessDay_ThenOneReminderToHolderOnly()
    {
        var (x, rec, sup, _) = await OverdueSetupAsync("r2e-job2");
        var tue = NextTuesday();
        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, rec)); // control: flagged

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(1), 9));
        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(1), 15));

        Assert.Equal(2L, await Overdue(x, x.O.Org.TechId, rec));
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, rec));
        Assert.Equal(1L, await Escalation(x, sup, rec));
        Assert.Equal(1L, await FlagAudits(x, rec));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND last_overdue_notice_on = @d",
            ("id", rec), ("d", tue.AddDays(1))));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(2), 9)); // Thursday: one more
        Assert.Equal(3L, await Overdue(x, x.O.Org.TechId, rec));
    }

    [Fact] // spec 7 / 4.8: after custody.overdue_escalation_hours (72) the managers are told once more; a later run in the same window adds nothing
    public async Task Custody_Job_GivenFlaggedRecord_WhenEscalationHoursPassed_ThenOneMoreEscalation()
    {
        var (x, rec, sup, _) = await OverdueSetupAsync("r2e-job3");
        var tue = NextTuesday();
        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(3), 8)); // Friday 08:00: 70 hours after the flag, not yet
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(1L, await Escalation(x, manager, rec));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(3), 11)); // Friday 11:00: 73 hours
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(2L, await Escalation(x, manager, rec));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND escalated_at > overdue_flagged_at", ("id", rec)));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(3), 16)); // the same day: nothing new
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(2L, await Escalation(x, manager, rec));
        Assert.Equal(1L, await FlagAudits(x, rec));
    }

    [Fact] // T2 / spec 4.1: moving the due date into the future clears the flag; the job does not flag it again while the new date is ahead, and flags again (once) after it passes
    public async Task Custody_Job_GivenFlaggedRecord_WhenDueMovedIntoFuture_ThenFlagClearedAndNotReflaggedUntilPast()
    {
        var (x, rec, _, _) = await OverdueSetupAsync("r2e-job4");
        var tue = NextTuesday();
        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));
        var flagged = await RecordAsync(x.Admin, rec);
        Assert.True((bool)flagged["overdue"]!); // control

        var newDue = At(tue.AddDays(7), 12);
        var moved = await OkAsync(await x.Admin.PostAsync($"{Base}/{rec}/due", Due(newDue, Rv(flagged))), "move due");

        Assert.False((bool)moved["overdue"]!);
        Assert.Null(moved["overdueFlaggedAt"]?.GetValue<string>());
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND overdue_flagged_at IS NULL", ("id", rec)));
        Assert.Equal(1L, await fx.AuditAsync(x.O.Org.OrgId, "assets.custody.due_changed", rec));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(1), 10));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND overdue_flagged_at IS NULL", ("id", rec)));
        Assert.Equal(1L, await FlagAudits(x, rec));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, rec));

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(8), 10)); // the next Wednesday: past the new due date
        Assert.Equal(2L, await FlagAudits(x, rec));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND overdue_flagged_at IS NOT NULL", ("id", rec)));
    }

    [Fact] // spec 7: a record not yet due and a returned record are never flagged
    public async Task Custody_Job_GivenRecordNotDueAndReturnedRecord_WhenRun_ThenNothingFlagged()
    {
        var x = await SetupAsync(fx, "r2e-job5");
        var tue = NextTuesday();
        var later = await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId, due: At(tue.AddDays(10), 12)));
        var other = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, "Socket set");
        var back = await CheckOutOkAsync(x.Admin, CheckOut(other, due: DateTimeOffset.UtcNow.AddHours(1)));
        await OkAsync(await x.Admin.PostAsync($"{Base}/{Id(back)}/check-in", CheckIn("good", Rv(back))), "return");

        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));

        Assert.Equal(0L, await FlagAudits(x, Id(later)));
        Assert.Equal(0L, await FlagAudits(x, Id(back)));
        Assert.Equal(0L, await fx.NotesAboutAsync(x.O.Org.OrgId, "custody_overdue", Id(later)));
        Assert.Equal(0L, await fx.NotesAboutAsync(x.O.Org.OrgId, "custody_overdue", Id(back)));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND status = 'returned' AND overdue_flagged_at IS NULL", ("id", Id(back))));
    }

    [Fact] // spec 7: the holder deactivated: the flag notice goes to the person who checked it out and to the managers, not to the holder
    public async Task Custody_Job_GivenDeactivatedHolder_WhenFlagged_ThenCheckerAndManagersNotifiedNotHolder()
    {
        var x = await SetupAsync(fx, "r2e-job6");
        var holder = await fx.UserAsync(x.O, BaselineRoles.Technician, "leaver");
        var rec = Id(await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: holder.Id, due: DateTimeOffset.UtcNow.AddHours(1))));
        var user = await OkAsync(await x.Admin.GetAsync($"/api/v1/users/{holder.Id}"), "user");
        var deact = await x.Admin.PostAsync($"/api/v1/users/{holder.Id}/deactivate", new { reason = "Left the company", rowVersion = Rv(user) });
        Assert.True(deact.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"deactivate: {(int)deact.StatusCode} {await deact.Content.ReadAsStringAsync()}");

        await RunJobAsync(x.O.Org.OrgId, At(NextTuesday(), 10));

        Assert.Equal(1L, await FlagAudits(x, rec));
        Assert.Equal(0L, await Overdue(x, holder.Id, rec));
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, rec));
        Assert.Equal(1L, await Escalation(x, x.O.Admin2Id, rec));
    }

    [Fact] // CSE-R2-07: a failure while processing overdue record 1 does not stop record 2 (flagged, audited, notified in the same run), and record 1 is not left flagged without its notice; once the failure is gone a later run flags record 1 once
    public async Task CSE_R2_07_GivenFailureOnOneOverdueRecord_WhenJobRuns_ThenOtherRecordProcessedAndFailedOneNotHalfFlagged()
    {
        var x = await SetupAsync(fx, "cse07-iso");
        var second = await AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, "Pipe press");
        var r1 = Id(await CheckOutOkAsync(x.Admin, CheckOut(x.Asset, holder: x.O.Org.TechId, due: DateTimeOffset.UtcNow.AddHours(1))));
        var r2 = Id(await CheckOutOkAsync(x.Admin, CheckOut(second, holder: x.O.Org.TechId, due: DateTimeOffset.UtcNow.AddHours(1))));
        Task<long> Flagged(Guid id) => fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.custody_record WHERE id = @id AND overdue_flagged_at IS NOT NULL", ("id", id));
        var tue = NextTuesday();

        FailingNotifier.FailFor[r1] = true;
        try
        {
            await RunJobAsync(x.O.Org.OrgId, At(tue, 10));
        }
        finally
        {
            FailingNotifier.FailFor.TryRemove(r1, out _);
        }

        // record 2: processed in the same run
        Assert.Equal(1L, await Flagged(r2));
        Assert.Equal(1L, await FlagAudits(x, r2));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, r2));
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, r2));
        // record 1: all or nothing - not flagged, not audited, nobody told (so the next run will try again)
        Assert.Equal(0L, await Flagged(r1));
        Assert.Equal(0L, await FlagAudits(x, r1));
        Assert.Equal(0L, await fx.NotesAboutAsync(x.O.Org.OrgId, "custody_overdue", r1));

        // the failure is gone: the next run flags record 1 once and leaves record 2 alone
        await RunJobAsync(x.O.Org.OrgId, At(tue, 11));
        Assert.Equal(1L, await Flagged(r1));
        Assert.Equal(1L, await FlagAudits(x, r1));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, r1));
        Assert.Equal(1L, await Overdue(x, x.O.Org.AdminId, r1));
        Assert.Equal(1L, await FlagAudits(x, r2));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, r2));
    }

    [Fact] // CR-03: a second overdue period is notified again: flagged and notified; due moved into the future (flag cleared); the new date passes -> flagged again AND holder, checker and managers each get a NEW notice
    public async Task CR_03_GivenRecordOverdueTwice_WhenSecondPeriodFlagged_ThenHolderCheckerAndManagersNotifiedAgain()
    {
        var (x, rec, sup, _) = await OverdueSetupAsync("cr03-second");
        var tue = NextTuesday();
        await RunJobAsync(x.O.Org.OrgId, At(tue, 10));
        Assert.Equal(1L, await Overdue(x, x.O.Org.TechId, rec)); // control: first period notified
        Assert.Equal(1L, await Escalation(x, sup, rec));

        var flagged = await RecordAsync(x.Admin, rec);
        var moved = await OkAsync(await x.Admin.PostAsync($"{Base}/{rec}/due", Due(At(tue.AddDays(7), 12), Rv(flagged))), "move due");
        Assert.False((bool)moved["overdue"]!); // control: the flag is cleared

        await RunJobAsync(x.O.Org.OrgId, At(tue.AddDays(8), 10)); // the next Wednesday: the new date has passed
        Assert.Equal(2L, await FlagAudits(x, rec)); // control: flagged a second time
        Assert.Equal(2L, await Overdue(x, x.O.Org.TechId, rec)); // holder told about the second period
        Assert.Equal(2L, await Overdue(x, x.O.Org.AdminId, rec)); // the person who checked it out too
        foreach (var manager in new[] { x.O.Org.AdminId, x.O.Admin2Id, sup }) Assert.Equal(2L, await Escalation(x, manager, rec));
    }
}
