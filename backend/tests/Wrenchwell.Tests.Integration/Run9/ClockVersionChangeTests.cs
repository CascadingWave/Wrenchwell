using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): the version a clock runs under and an approved version change, PEN-05 (AC1 to AC5, AC7, AC8; AC6, the
/// calculation parameter set by the event date, is already covered green by CalcRunTests.PEN06_AC4 in R1a). Routes (brief, K-forks):
/// POST /clocks/instances/{clockId}/version-changes {toVersionId, reason} (clocks.administer); POST /clocks/version-changes/{id}/approve
/// {note, acceptShortening} and /reject {note} (clocks.administer, the proposer refused 403); GET /clocks/version-changes?state= (clocks.view).
/// Version 1 is effective from the real business date (R9Clk K1b, before every 2027 start); version 2 is saved on 2027-03-10 effective 2027-03-15.
/// QA readings (stated): the proposal view carries id, state, shortens, dueBefore, dueAfter (dates for a day clock); the migration writes
/// workorders.clock.retargeted with new_value.action = "version_migrated".
/// </summary>
public sealed class ClockVersionChangeTests(TestDatabase fx)
{
    private const string Invalid = "clk_invalid_transition";

    private sealed record Repair(R9Calc.Ctx X, Guid Template, Guid V1, Guid V2, Guid Wo);

    /// <summary>Template v1 (30 days, effective 2027-01-01) and v2 (45 days, saved 2027-03-10, effective 2027-03-15); an order; the clock is now 2027-03-20.</summary>
    private static async Task<Repair> RepairAsync(TestDatabase fx, string key)
    {
        var x = await CtxAsync(fx, key, Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30)));
        Now = Utc(2027, 3, 10, 16);
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, Version(45, effectiveFrom: D(2027, 3, 15))), "publish version 2");
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 20, 16);
        return new Repair(x, t, await VersionIdAsync(x.AdminA, t, 1), await VersionIdAsync(x.AdminA, t, 2), wo);
    }

    // ============================================================================ AC1 / AC2: the version in force on the start date

    [Fact] // PEN-05-AC1 (source acceptance): on 2027-03-20 a clock started with StartAt 2027-03-12 uses version 1 (due 2027-04-11), names "version 1, in force on the start date 2027-03-12", and shows created 2027-03-20, started 2027-03-12
    public async Task PEN05_AC1_GivenEventBeforeRuleChange_WhenEnteredAfter_ThenOldVersion()
    {
        var r = await RepairAsync(fx, "vc-ac1");
        var view = await StartOkAsync(r.X.AdminA, r.Wo, r.Template, Utc(2027, 3, 12, 16));
        Assert.Equal(1, (int)view["version"]!);
        Assert.Equal(D(2027, 4, 11), LocalDate(view["dueLocalDate"]));
        Assert.Equal(D(2027, 3, 12), LocalDate(view["startLocalDate"]));
        Assert.Contains(view["explanation"]!.AsArray(), l => ((string?)l ?? string.Empty).Contains("version 1, in force on the start date 2027-03-12", StringComparison.Ordinal));
        var row = await ClockRowAsync(fx, r.X.Org, R1b.Id(view));
        Assert.StartsWith("2027-03-20", (string?)row["created_at"], StringComparison.Ordinal);
        Assert.StartsWith("2027-03-12", (string?)row["started_at"], StringComparison.Ordinal);
        Assert.Equal(true, (bool?)row["late_entry"]); // SAF-K1-24: started more than late_entry_minutes before it was recorded
    }

    [Fact] // PEN-05-AC2: StartAt 2027-03-15 (the effective date of version 2) uses version 2, due 2027-04-29 (45 days)
    public async Task PEN05_AC2_GivenEventOnEffectiveDate_WhenStarted_ThenNewVersion()
    {
        var r = await RepairAsync(fx, "vc-ac2");
        var view = await StartOkAsync(r.X.AdminA, r.Wo, r.Template, Utc(2027, 3, 15, 16));
        Assert.Equal(2, (int)view["version"]!);
        Assert.Equal(D(2027, 4, 29), LocalDate(view["dueLocalDate"]));
    }

    // ============================================================================ AC3: approved migration

    private static async Task<(Guid Clock, Guid Change)> ProposedAsync(Repair r, Guid toVersion)
    {
        var clock = R1b.Id(await StartOkAsync(r.X.AdminA, r.Wo, r.Template, Utc(2027, 3, 12, 16)));
        var p = await R9Calc.OkAsync(await ProposeAsync(r.X.AdminA, clock, toVersion), "propose a version change");
        return (clock, R9Calc.Id(p));
    }

    [Fact] // PEN-05-AC3: the running version 1 clock keeps v1 until another administrator approves the migration: then v2, due 2027-04-26 (03-12 + 45), workorders.clock.retargeted (action version_migrated) and clocks.versionchange.approved written, the proposal states due before 2027-04-11 and after 2027-04-26
    public async Task PEN05_AC3_GivenRunningClock_WhenMigrationApprovedByAnother_ThenNewVersionAndDue()
    {
        var r = await RepairAsync(fx, "vc-ac3");
        var (clock, change) = await ProposedAsync(r, r.V2);
        Assert.Equal(1, (int)(await DeadlineAsync(r.X.AdminA, r.Wo, clock))["version"]!); // keeps its version while proposed
        var listed = (await R9Calc.ListAsync(r.X.AdminB, $"{VersionChanges}?state=proposed")).Single(c => R9Calc.G(c, "id") == change);
        Assert.Equal("2027-04-11", R9Calc.S(listed, "dueBefore")?[..10]);
        Assert.Equal("2027-04-26", R9Calc.S(listed, "dueAfter")?[..10]);
        Assert.Equal(false, (bool?)listed["shortens"]);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, Wrenchwell.Modules.Work.Contracts.ClockLifecycleEvents.VersionChangeProposed, change));

        await R9Calc.OkAsync(await ApproveChangeAsync(r.X.AdminB, change), "another administrator approves");

        var view = await DeadlineAsync(r.X.AdminA, r.Wo, clock);
        Assert.Equal(2, (int)view["version"]!);
        Assert.Equal(D(2027, 4, 26), LocalDate(view["dueLocalDate"]));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, Wrenchwell.Modules.Work.Contracts.ClockLifecycleEvents.VersionChangeApproved, change));
        Assert.Matches(@"""action""\s*:\s*""version_migrated""", await ClockAuditTextAsync(fx, r.X.Org, Retargeted, clock));
        var row = await fx.AsAppAsync(r.X.Org, c => Sql.RowsAsync(c, "SELECT state, due_before::text, due_after::text, shortens::text FROM app.work_order_clock_version_change WHERE id = @i", ("i", change)));
        Assert.Single(row);
        Assert.StartsWith("approved|2027-04-11", row[0], StringComparison.Ordinal);
        Assert.Contains("2027-04-26", row[0], StringComparison.Ordinal);
        var versions = R1b.Items(await GetTemplateAsync(r.X.AdminA, r.Template), "versions");
        Assert.Equal(2, versions.Length); // the version history shows both versions
    }

    // ============================================================================ AC4: shortening and self-approval refused

    [Fact] // PEN-05-AC4: a migration to a 20-day version 3 (due 2027-04-01, shortens): the proposer approving is refused 403 "You proposed this change; another administrator must approve it"; another administrator without accept_shortening is refused 422; the clock stays on version 2
    public async Task PEN05_AC4_GivenShorteningProposal_WhenSelfApprovedOrUnconfirmed_ThenRefusedAndClockUnchanged()
    {
        var r = await RepairAsync(fx, "vc-ac4");
        var (clock, toV2) = await ProposedAsync(r, r.V2);
        await R9Calc.OkAsync(await ApproveChangeAsync(r.X.AdminB, toV2), "migrate to version 2 first");
        await R9Calc.OkAsync(await PublishAsync(r.X.AdminA, r.Template, Version(20, effectiveFrom: D(2027, 3, 20))), "publish version 3 (20 days)");
        var v3 = await VersionIdAsync(r.X.AdminA, r.Template, 3);
        var p = await R9Calc.OkAsync(await ProposeAsync(r.X.AdminA, clock, v3, "Shorter repair window in the pack bulletin"), "propose v3");
        Assert.Equal(true, (bool?)p["shortens"]);
        var change = R9Calc.Id(p);

        await R9Calc.RefusedAsync(await ApproveChangeAsync(r.X.AdminA, change), 403, null, "You proposed this change; another administrator must approve it", "self-approval");
        await R9Calc.RefusedAsync(await ApproveChangeAsync(r.X.AdminB, change, acceptShortening: null), 422, null, "This change shortens the deadline; confirm with accept_shortening and a note", "no accept_shortening");
        await R9Calc.RefusedAsync(await ApproveChangeAsync(r.X.AdminB, change, note: null, acceptShortening: true), 422, null, null, "accept_shortening without a note");

        var view = await DeadlineAsync(r.X.AdminA, r.Wo, clock);
        Assert.Equal(2, (int)view["version"]!);
        Assert.Equal(D(2027, 4, 26), LocalDate(view["dueLocalDate"]));

        await R9Calc.OkAsync(await ApproveChangeAsync(r.X.AdminB, change, "Counsel confirmed the shorter window applies", acceptShortening: true), "confirmed shortening (control)");
        Assert.Equal(D(2027, 4, 1), LocalDate((await DeadlineAsync(r.X.AdminA, r.Wo, clock))["dueLocalDate"]));
    }

    [Fact] // PEN-05 negative path: a second open proposal on the same clock is refused 409; a reject by another administrator leaves the version; the proposal list needs clocks.view (technician 403)
    public async Task PEN05_GivenOpenProposal_WhenProposedAgainOrRejected_ThenOneOpenAndVersionKept()
    {
        var r = await RepairAsync(fx, "vc-neg");
        var (clock, change) = await ProposedAsync(r, r.V2);
        Assert.Equal(HttpStatusCode.Conflict, (await ProposeAsync(r.X.AdminB, clock, r.V2)).StatusCode);
        await R9Calc.OkAsync(await RejectChangeAsync(r.X.AdminB, change), "reject");
        Assert.Equal(1, (int)(await DeadlineAsync(r.X.AdminA, r.Wo, clock))["version"]!);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, Wrenchwell.Modules.Work.Contracts.ClockLifecycleEvents.VersionChangeRejected, change));
        await R9Calc.RefusedAsync(await ApproveChangeAsync(r.X.AdminB, change), 409, Invalid, null, "approve a rejected change");
        Assert.Equal(HttpStatusCode.Forbidden, (await R9Calc.OpPostAsync(r.X.SouthTech, $"{Instances}/{clock}/version-changes", new { toVersionId = r.V2, reason = "Tech tries" })).StatusCode);
    }

    // ============================================================================ AC5: back-dated versions stay refused

    [Fact] // PEN-05-AC5: on 2027-03-20 a version with effective date 2027-03-01 is refused 422 "A new version cannot start in the past; running clocks keep their version" and nothing is stored
    public async Task PEN05_AC5_GivenBackdatedVersion_WhenPublished_Then422AndNothingStored()
    {
        var x = await CtxAsync(fx, "vc-ac5", Utc(2027, 3, 20, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30)));
        await R9Calc.RefusedAsync(await PublishAsync(x.AdminA, t, Version(60, effectiveFrom: ServerToday().AddDays(-10))), 422, null,
            "A new version cannot start in the past; running clocks keep their version", "back-dated version");
        Assert.Single(R1b.Items(await GetTemplateAsync(x.AdminA, t), "versions"));
    }

    // ============================================================================ AC7: isolation (API; the table floor is in Run9ClockEngineIsolationTests)

    [Fact] // PEN-05-AC7: a pending change of A: a user of B and an out-of-site administrator of A open or approve it: 404, no list row; A's own approver sees it (negative control)
    public async Task PEN05_AC7_GivenStrangers_WhenOpeningOrApproving_Then404AndNoRow()
    {
        var r = await RepairAsync(fx, "vc-ac7a");
        var (clock, change) = await ProposedAsync(r, r.V2);
        var b = await CtxAsync(fx, "vc-ac7b", Utc(2027, 3, 20, 16));
        foreach (var (who, c) in new[] { ("org B", b.AdminA), ("out of site", r.X.OutOfSite) })
        {
            Assert.DoesNotContain(await R9Calc.ListAsync(c, VersionChanges), v => R9Calc.G(v, "id") == change);
            Assert.True((await ApproveChangeAsync(c, change)).StatusCode == HttpStatusCode.NotFound, $"{who}: approve is 404");
            Assert.True((await ProposeAsync(c, clock, r.V2)).StatusCode == HttpStatusCode.NotFound, $"{who}: propose on A's clock is 404");
        }

        Assert.Contains(await R9Calc.ListAsync(r.X.AdminB, VersionChanges), v => R9Calc.G(v, "id") == change);
        Assert.Equal(1, (int)(await DeadlineAsync(r.X.AdminA, r.Wo, clock))["version"]!);
    }

    // ============================================================================ AC8: audit and concurrency

    [Fact] // PEN-05-AC8: two administrators approve at the same moment: exactly one clocks.versionchange.approved, the loser 409 clk_invalid_transition
    public async Task PEN05_AC8_GivenDoubleApprove_WhenBothCommit_ThenOneApprovedAndLoser409()
    {
        var r = await RepairAsync(fx, "vc-ac8");
        var (_, change) = await ProposedAsync(r, r.V2);
        var thirdAdmin = await UserAsync(fx, r.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, "admin3");
        var results = await Task.WhenAll(ApproveChangeAsync(r.X.AdminB, change), ApproveChangeAsync(thirdAdmin.Client, change));
        Assert.Single(results, x => x.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(results.Single(x => !x.IsSuccessStatusCode), 409, Invalid, null, "the second approval");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, Wrenchwell.Modules.Work.Contracts.ClockLifecycleEvents.VersionChangeApproved, change));
    }

    [Fact] // PEN-05-AC8: with a failing approved-audit insert the clock keeps its version and the change stays proposed
    public async Task PEN05_AC8_GivenFailingAudit_WhenApproved_ThenClockKeepsVersion()
    {
        var r = await RepairAsync(fx, "vc-ac8f");
        var (clock, change) = await ProposedAsync(r, r.V2);
        var res = await R9Calc.WithAuditRefusedAsync(fx, r.X.Org, Wrenchwell.Modules.Work.Contracts.ClockLifecycleEvents.VersionChangeApproved, () => ApproveChangeAsync(r.X.AdminB, change));
        Assert.False(res.IsSuccessStatusCode, $"the approval fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(1, (int)(await DeadlineAsync(r.X.AdminA, r.Wo, clock))["version"]!);
        Assert.Equal(["proposed"], await fx.AsAppAsync(r.X.Org, c => Sql.RowsAsync(c, "SELECT state FROM app.work_order_clock_version_change WHERE id = @i", ("i", change))));
    }
}
