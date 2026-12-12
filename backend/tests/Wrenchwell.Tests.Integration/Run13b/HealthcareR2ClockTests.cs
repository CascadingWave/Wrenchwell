using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, early warning and escalation in hours (HCF-21), red first: the hour sweep reads the lead hours and the recipient roles from the
/// pack settings the clock template version names (HR9; J6, J7), escalation step 0 crossed strictly after the due (RC5), nothing sent when a
/// setting is unset (a fact on the clock panel, never a default), once-only claims under two concurrent workers, the internal-limit job
/// (notify-only, DedupeKey) separate from the regulated flag (HR7).
/// </summary>
public sealed class HealthcareR2ClockTests(TestDatabase fx)
{
    private async Task<(IW I, Guid Record, Guid Clock)> NamedWorldAsync(string key, bool settings = true)
    {
        var i = await ImpWorldAsync(fx, key);
        if (settings)
        {
            await SettingOkAsync(i, WarnLeadKey, new[] { 2 });
            await SettingOkAsync(i, WarnRolesKey, new[] { LifeSafetyOfficer });
            await SettingOkAsync(i, EscalationRolesKey, new[] { EngineeringManager });
        }

        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        return (i, id, (await ClockAsync(fx, i.Org, id)).Id);
    }

    [Fact] // HCF-21-AC1: lead [2] to life_safety_officer, escalation to engineering_manager: Ravi one warning at the 16:00 sweep (none at 16:05); at 18:01 breached and Tom one escalation (none at 18:06); board over limit; one claim per notice
    public async Task HCF21_AC1_GivenNamedRoles_WhenSwept_ThenOneWarningOneEscalation()
    {
        var (i, id, clock) = await NamedWorldAsync("21a1");
        await HourJobAsync(i.Org, At(6, 15, 16));
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, WarningItem, i.Ravi.Id));
        await HourJobAsync(i.Org, At(6, 15, 16, 5));
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, WarningItem, i.Ravi.Id));
        Assert.Equal(0L, await ClaimsAsync(fx, i.Org, clock, EscalationItem));

        await HourJobAsync(i.Org, At(6, 15, 18, 1));
        Assert.Equal("breached", (await ClockAsync(fx, i.Org, id)).Status);
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, EscalationItem, i.Tom.Id));
        await HourJobAsync(i.Org, At(6, 15, 18, 6));
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, EscalationItem, i.Tom.Id));
        Assert.Equal(0L, await ClaimsAsync(fx, i.Org, clock, WarningItem, i.Tom.Id));
        Assert.Equal(0L, await ClaimsAsync(fx, i.Org, clock, EscalationItem, i.Ravi.Id));
        Now = At(6, 15, 18, 7);
        Assert.Equal("true", R9Calc.S(RowOf(await RowsAsync(i.Ravi.Client, Query(Board, i.Site)), id), "overLimit"));
    }

    [Fact] // HCF-21-AC2 (negative): leads empty and roles unset: at 9 hours nothing is sent to anyone, the view carries earlyWarningSet, warningRolesNamed and escalationRolesNamed false (the panel facts), no default lead
    public async Task HCF21_AC2_GivenEmptySettings_WhenNineHours_ThenNothingSentAndFactsShown()
    {
        var (i, id, clock) = await NamedWorldAsync("21a2", settings: false);
        await HourJobAsync(i.Org, At(6, 15, 17));
        await HourJobAsync(i.Org, At(6, 15, 17, 55));
        Assert.Equal(0L, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c", ("c", clock)));
        // D6 (fixed in code): the clock panel facts on the impairment view; the screen words are the frontend's
        var view = await ViewAsync(i.Ravi.Client, id);
        Assert.Equal("false", V(view, "early_warning_set"));
        Assert.Equal("false", V(view, "warning_roles_named"));
        Assert.Equal("false", V(view, "escalation_roles_named"));
    }

    [Fact] // HCF-21-AC3: Dana holds healthcare.view but no named role: she receives neither the warning nor the escalation; the named holders do
    public async Task HCF21_AC3_GivenViewerWithoutNamedRole_WhenNoticesFire_ThenNotTold()
    {
        var (i, _, clock) = await NamedWorldAsync("21a3");
        await HourJobAsync(i.Org, At(6, 15, 16));
        await HourJobAsync(i.Org, At(6, 15, 18, 1));
        Assert.Equal(0L, await ClaimsToAsync(fx, i.Org, i.Dana.Id));
        Assert.Equal(0L, await ClaimsToAsync(fx, i.Org, i.W.DanaId)); // the administrator holds every view verb and no named role
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, WarningItem, i.Ravi.Id));
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, EscalationItem, i.Tom.Id));
    }

    [Fact] // HCF-21-AC4: internal limit 6 (approved by a second administrator): at 6h01 internal passed, one internal-limit notice to the escalation role, over false; at 10h01 over; nothing sent twice, nothing ended
    public async Task HCF21_AC4_GivenShorterInternalLimit_WhenPassed_ThenSeparateNoticeOnce()
    {
        var i = await ImpWorldAsync(fx, "21a4");
        await SettingOkAsync(i, EscalationRolesKey, new[] { EngineeringManager });
        await SettingOkAsync(i, InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        await InternalLimitJobAsync(i.Org, At(6, 15, 14, 1), times: 2);
        await InternalLimitJobAsync(i.Org, At(6, 15, 14, 10));
        Assert.True(B(await ViewAsync(i.Dana.Client, id), "internal_limit_passed"), "the internal limit passed at 6h01");
        Assert.False(B(await ElapsedOkAsync(i.Dana.Client, id), "over_limit"), "the regulated flag is not moved by the internal limit");
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, InternalNotice, i.Tom.Id));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, i.Org, InternalNotice, i.Dana.Id));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, InternalPassed, id));
        Now = At(6, 15, 18, 1);
        Assert.True(B(await ElapsedOkAsync(i.Dana.Client, id), "over_limit"));
        Assert.Equal("open", (await RowAsync(fx, i.Org, id)).Status);
        Assert.Empty(await PlansAsync(fx, i.Org, id));
    }

    [Fact] // HCF-21-AC5: two sweep workers at once: one warning and one escalation per recipient; Bravo's named holders are never told about Alpha; Nadia (Bravo) gets 404 on Alpha's clock panel, Ravi 200
    public async Task HCF21_AC5_GivenTwoWorkersAndBravo_WhenSwept_ThenOnceAndIsolated()
    {
        var (i, _, clock) = await NamedWorldAsync("21a5");
        var keep = Now;
        var b = await ImpWorldAsync(fx, "21a5b", keep);
        Now = keep;
        await HourJobAsync(i.Org, At(6, 15, 16), times: 2);
        await HourJobAsync(i.Org, At(6, 15, 18, 1), times: 2);
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, WarningItem, i.Ravi.Id));
        Assert.Equal(1L, await ClaimsAsync(fx, i.Org, clock, EscalationItem, i.Tom.Id));
        Assert.Equal(0L, await ClaimsToAsync(fx, b.Org, b.Ravi.Id));
        Assert.Equal(0L, await ClaimsToAsync(fx, b.Org, b.Tom.Id));
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{Instances}/{clock}"), "Nadia reads Alpha's clock panel");
        await R9Calc.OkAsync(await i.Admin.GetAsync($"{Instances}/{clock}"), "control: an Alpha administrator reads the clock panel");
    }
}
