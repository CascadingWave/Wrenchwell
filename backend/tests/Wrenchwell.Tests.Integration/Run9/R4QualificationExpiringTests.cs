using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, K529 (D40, SAF-R9-38): WOM-11-AC3 "an in-app and email reminder is sent once" gets an implementation: a small daily sweep emits
/// the seeded notification qualification_expiring for a qualification whose expiry falls inside the qualification.expiring_days window (30,
/// platform.identity_defaults), once per qualification and expiry (app.reminder_log, item type widened with "qualification"). QA seam: the
/// Worker job is QualificationExpiringJobs (QualificationExpiryJobs and QualificationReminderJobs are accepted) in Wrenchwell.Hosting with the
/// R9Clk job shape, registered in OrganizationJobs.cs.
/// </summary>
public sealed class R4QualificationExpiringTests(TestDatabase fx)
{
    private static readonly string[] Names = ["QualificationExpiringJobs", "QualificationExpiryJobs", "QualificationReminderJobs"];

    private static string JobName() => Names.FirstOrDefault(n => JobType(n) is not null) ?? Names[0];

    [Fact] // K529 / WOM-11-AC3: a technician's qualification expiring in 19 days: the sweep run twice the same day and again the next day sends qualification_expiring once (one reminder_log row of item type qualification); a qualification expiring in 60 days and a revoked one get none
    public async Task K529_GivenQualificationInsideWindow_WhenSweepRunsRepeatedly_ThenRemindedOnce()
    {
        var x = await OrgAsync(fx, "k529");
        Now = Feb(1, 9);
        var type = await QualTypeAsync(x.AdminA, "Forklift licence " + Hex(4));
        var tec = await BaselineAsync(fx, x, BaselineRoles.Technician, "Tia", x.South);
        var far = await BaselineAsync(fx, x, BaselineRoles.Technician, "Fay", x.South);
        var gone = await BaselineAsync(fx, x, BaselineRoles.Technician, "Gus", x.South);
        var q = await AddQualOkAsync(x.AdminA, tec.Id, QualBody(type, "2026-02-20", "2027-02-20"));
        await AddQualOkAsync(x.AdminA, far.Id, QualBody(type, "2026-04-02", "2027-04-02"));
        var revoked = await AddQualOkAsync(x.AdminA, gone.Id, QualBody(type, "2026-02-18", "2027-02-18"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Quals}/{revoked}/revoke", new { reason = "Licence withdrawn (QA)" }), "revoke");

        var name = JobName();
        await JobAsync(name, x.Org, Feb(1, 10));
        await JobAsync(name, x.Org, Feb(1, 14));
        await JobAsync(name, x.Org, Feb(2, 10));

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ExpiringNotice, tec.Id));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, ExpiringNotice, far.Id));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, ExpiringNotice, gone.Id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'qualification' AND item_id = @q", ("q", q)));
        Assert.Contains(name, R9Calc.OrganizationJobsSource(), StringComparison.Ordinal); // registered in the per-organization Worker loop
    }

    [Fact] // K529: the reminder text names the qualification type and the expiry date (template as data), and it goes to the person only
    public async Task K529_GivenReminder_WhenSent_ThenNamesTypeAndDateToPersonOnly()
    {
        var x = await OrgAsync(fx, "k529-text");
        Now = Feb(1, 9);
        var typeName = "Forklift licence " + Hex(4);
        var type = await QualTypeAsync(x.AdminA, typeName);
        var tec = await BaselineAsync(fx, x, BaselineRoles.Technician, "Tia", x.South);
        await AddQualOkAsync(x.AdminA, tec.Id, QualBody(type, "2026-02-20", "2027-02-20"));
        await JobAsync(JobName(), x.Org, Feb(1, 10));
        var text = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(n.subject || ' ' || n.body, ' | '), '') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'qualification_expiring'
            """));
        Assert.Contains(typeName, text, StringComparison.Ordinal);
        Assert.Contains("2027-02-20", text, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'qualification_expiring'
            """));
    }
}
