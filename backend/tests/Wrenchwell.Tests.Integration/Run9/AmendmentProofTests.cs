using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): AM-01-AC2, the amended PMS-21 sentence is true in the product: one test pack of four templates (45 days, 10 hours,
/// fixed date 1 March, capped two-input), a pause on the 45-day clock and a version 2 effective 2027-03-15, on the mutable-clock host (R9Clk K1)
/// walked through the entry's dates. The doc half (PMS-21 cites PEN-02 to PEN-05; the log row gate) is structural (Run9RoundR1ClockTests AM01_*).
/// AM-02-AC2 is PmHooksR9Tests; AM-03-AC2/AC3 are PmHooksR9Tests. Synthetic data. Red until R1b (hours, pause, min-wait fields refused).
/// QA reading (stated): version 2 of the 45-day template is 60 days (the entry names only its effective date).
/// </summary>
public sealed class AmendmentProofTests(TestDatabase fx)
{
    [Fact] // AM-01-AC2: 45 days from 2027-03-01 is due 04-15; 10 hours from 2027-03-13 23:00 CST is due 2027-03-14 10:00 CDT; fixed 1 March from 2026-12-10 is due 2027-03-01; capped (delivery 2027-02-01, cap 180 from 2027-01-04) is due 2027-03-03; the clock started 03-12 uses version 1 and the one started 03-15 version 2; the 45-day clock paused 03-11 to 03-21 moves by 10 days
    public async Task AM01_AC2_GivenTestPack_WhenClocksStartedPausedAndVersioned_ThenEveryDueAsStated()
    {
        // The entry starts the fixed-date clock on 2026-12-10; any start before 2027-03-01 gives the same due date. The test clock may not run
        // behind the real date (users and role grants are stamped with the real time), so use the later of 2026-12-10 16:00 UTC and an hour from now.
        var start = DateTimeOffset.UtcNow.AddHours(1) > Utc(2026, 12, 10, 16) ? DateTimeOffset.UtcNow.AddHours(1) : Utc(2026, 12, 10, 16);
        var x = await CtxAsync(fx, "am01-ac2", start);
        var days45 = R1b.Id(await TemplateAsync(x.AdminA, Version(45, pauseAllowed: true)));
        var hours10 = R1b.Id(await TemplateAsync(x.AdminA, Version(10, unit: "hours")));
        var fixedMarch = R1b.Id(await TemplateAsync(x.AdminA, Version(1, kind: "fixed_date", fixedMonth: 3, fixedDay: 1)));
        var capped = R1b.Id(await TemplateAsync(x.AdminA, Version(30, kind: "capped", capDays: 180, capAnchor: "second_input")));
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, days45, Version(60, pauseAllowed: true, effectiveFrom: D(2027, 3, 15))), "45-day template version 2 effective 2027-03-15");

        async Task<System.Text.Json.Nodes.JsonObject> StartAsync(Guid template, DateTimeOffset startAt, DateOnly? second = null) =>
            await StartOkAsync(x.AdminA, await OrderAsync(fx, x), template, startAt, second: second);

        var fixedClock = await StartAsync(fixedMarch, start);
        Assert.Equal(D(2027, 3, 1), LocalDate(fixedClock["dueLocalDate"]));

        Now = Utc(2027, 2, 1, 16);
        var cappedClock = await StartAsync(capped, Utc(2027, 1, 4, 16), D(2027, 2, 1));
        Assert.Equal(D(2027, 3, 3), LocalDate(cappedClock["dueLocalDate"]));

        Now = Utc(2027, 3, 1, 16, 1);
        var paused = await StartAsync(days45, Utc(2027, 3, 1, 16));
        Assert.Equal(D(2027, 4, 15), LocalDate(paused["dueLocalDate"]));
        var pausedWo = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT work_order_id FROM app.work_order_clock WHERE id = @c", ("c", R1b.Id(paused))));

        Now = Utc(2027, 3, 11, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, pausedWo, R1b.Id(paused), "Appliance mothballed"), "pause the 45-day clock");

        Now = Utc(2027, 3, 14, 5, 1);
        var hourClock = await StartAsync(hours10, Utc(2027, 3, 14, 5));
        Assert.Equal("2027-03-14 10:00 CDT", (string?)hourClock["dueLocal"]);

        Now = Utc(2027, 3, 15, 16, 1);
        var v1 = await StartAsync(days45, Utc(2027, 3, 12, 16));
        var v2 = await StartAsync(days45, Utc(2027, 3, 15, 16));
        Assert.Equal(1, (int)v1["version"]!);
        Assert.Equal(D(2027, 4, 26), LocalDate(v1["dueLocalDate"]));
        Assert.Equal(2, (int)v2["version"]!);
        Assert.Equal(D(2027, 5, 14), LocalDate(v2["dueLocalDate"]));

        Now = Utc(2027, 3, 21, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, pausedWo, R1b.Id(paused)), "resume");
        Assert.Equal(D(2027, 4, 25), LocalDate((await DeadlineAsync(x.AdminA, pausedWo, R1b.Id(paused)))["dueLocalDate"]));
    }
}
