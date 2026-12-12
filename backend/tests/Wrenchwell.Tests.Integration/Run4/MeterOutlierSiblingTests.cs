using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4c sibling of PmR4GapTests for the Meters path K75 changed (M050, rule set meters.readings): a meter that no PM uses.
/// A jump far above the recent average rise is stored flagged outlier with a flag_reason, is not current and counts as needing a
/// reason (meter summary and history); resolving it through the existing route (reason correction) writes a superseding unflagged
/// reading that becomes current, and the summary no longer counts a reading needing a reason. A replacement written by the resolve
/// path is never flagged outlier, even though its rise is the same. The factor and the minimum come from rule data (RuleLookup).
/// </summary>
public sealed class MeterOutlierSiblingTests(TestDatabase fx)
{
    private const decimal Step = 10m;

    private static DateTimeOffset Ago(double minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes);

    private async Task<(decimal Factor, int Min)> RulesAsync(Guid org) => await fx.RunAsync(org, async sp =>
    {
        var rules = sp.GetRequiredService<RuleLookup>();
        var factor = (await rules.GetAsync(MeterRuleKeys.RuleSet, MeterRuleKeys.OutlierDeltaFactor)).Number!.Value;
        var min = (int)(await rules.GetAsync(MeterRuleKeys.RuleSet, MeterRuleKeys.OutlierMinReadings)).Number!.Value;
        return (factor, min);
    });

    private static string[] FlagsOf(JsonNode? n) => n?.AsArray().Select(f => (string)f!).ToArray() ?? [];

    [Fact] // PMS-20-AC5 / K75 (Meters path, no PM): steady rises, then a jump above factor x the average: flagged outlier, not current, needs a reason; resolved with correction it is superseded by an unflagged current reading
    public async Task K75_GivenMeterWithoutPm_WhenLargeJump_ThenFlaggedOutlierAndResolvedThroughExistingRoute()
    {
        var c = await fx.NewAssetAsync("r4c-outlier-sib");
        var org = c.Org.Org.OrgId;
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var (factor, min) = await RulesAsync(org);
        Assert.True(factor > 1m && min >= 2, $"rule data factor {factor}, minimum {min}");

        var value = 2_000m;
        await ReadAsync(c.Admin, meter, value, Ago(200));
        for (var i = 1; i <= min + 1; i++)
        {
            value += Step;
            var steady = await ReadAsync(c.Admin, meter, value, Ago(200 - i * 10));
            Assert.Empty(FlagsOf(steady["flags"]));
        }

        var jump = value + Step * factor * 2m;
        var flagged = await ReadAsync(c.Admin, meter, jump, Ago(20));
        var flaggedId = Guid.Parse((string)flagged["readingId"]!);
        Assert.Equal([ReadingFlags.Outlier], FlagsOf(flagged["flags"]));
        Assert.False((bool)flagged["current"]!);
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE id = @r AND 'outlier' = ANY(flags) AND flag_reason IS NOT NULL", ("r", flaggedId)));

        var summary = await SummaryAsync(c.Admin, meter);
        Assert.Equal(value, Num(summary["current"]!["value"]));
        Assert.Equal(1, (int)summary["needsReasonCount"]!);
        var row = (await ReadingsAsync(c.Admin, meter)).Select(r => r!.AsObject()).Single(r => Guid.Parse((string)r["id"]!) == flaggedId);
        Assert.True((bool)row["needsReason"]!);

        // a rollover does not explain an outlier (only a decrease); nothing is written
        var rollover = await R4Pm.ResolveAsync(c.Admin, flaggedId, "rollover");
        Assert.False(rollover.IsSuccessStatusCode, $"rollover on an outlier answered {(int)rollover.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE supersedes_reading_id = @r", ("r", flaggedId)));

        var resolved = await R1b.OkAsync(await R4Pm.ResolveAsync(c.Admin, flaggedId, "correction", jump, "Checked on the hour meter: the value is right (synthetic)"), "resolve the outlier");
        Assert.DoesNotContain(ReadingFlags.Outlier, FlagsOf(resolved["flags"]));
        Assert.True((bool)resolved["current"]!);
        var copyId = Guid.Parse((string)resolved["readingId"]!);
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE id = @c AND supersedes_reading_id = @r AND NOT ('outlier' = ANY(flags))", ("c", copyId), ("r", flaggedId)));
        Assert.Equal(1, await fx.AuditCountAsync(org, "meter_reading.resolved", flaggedId));

        var after = await SummaryAsync(c.Admin, meter);
        Assert.Equal(jump, Num(after["current"]!["value"]));
        Assert.Equal(0, (int)after["needsReasonCount"]!);
    }

    [Fact] // K75 control: steady rises keep coming unflagged after the minimum is reached (the average rises with the readings, nothing is flagged)
    public async Task K75_GivenSteadyRises_WhenManyReadings_ThenNoneFlagged()
    {
        var c = await fx.NewAssetAsync("r4c-outlier-sib");
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var (_, min) = await RulesAsync(c.Org.Org.OrgId);
        var value = 500m;
        for (var i = 0; i <= min + 3; i++)
        {
            value += Step + i; // gently growing rises stay well inside the factor
            var r = await ReadAsync(c.Admin, meter, value, Ago(120 - i * 5));
            Assert.DoesNotContain(ReadingFlags.Outlier, FlagsOf(r["flags"]));
        }
    }
}

/// <summary>
/// Run 4 R4c (Developer addition to the brief): GET /scheduling/pm/export follows the PM list's filters. With no state it exports the list
/// screen's default selection (draft, active, suspended; retired left out); state=all exports every state; regulated (the same query name
/// as GET /scheduling/pm, which gains it too) keeps only regulated (true) or non-regulated (false) PMs.
/// </summary>
public sealed class PmExportFilterSiblingTests(TestDatabase fx)
{
    private static string[] Names(string csv)
    {
        var rows = Csv.Parse(csv);
        var col = Csv.Col(rows[0], R4Pm.ColName);
        return [.. rows.Skip(1).Where(r => r.Length > col).Select(r => r[col]).Order(StringComparer.Ordinal)];
    }

    private static async Task<string[]> ExportNamesAsync(ApiClient c, string query)
    {
        var res = await c.GetAsync("/api/v1/scheduling/pm/export?" + query);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"export {query}: {(int)res.StatusCode} {text}");
        return Names(text);
    }

    [Fact] // PMS-18 / list parity: draft, active, regulated active and retired PMs under one prefix: no state = the three not retired; state=all = all four; regulated=true = the regulated one; regulated=false = draft and active; the list route's regulated filter agrees
    public async Task PMS18_GivenPmsInEveryState_WhenExportedWithListFilters_ThenSameSelectionAsTheList()
    {
        var c = await R3Pm.CtxAsync(fx, "r4c-export-filter");
        var prefix = "QAF" + Guid.NewGuid().ToString("N")[..8];
        string N(string s) => prefix + " " + s;
        await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: N("draft"), targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]));
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: N("active"), targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]));
        await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, name: N("regulated"), targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)])));
        var retired = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: N("retired"), targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)])));
        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, retired), "retire");
        var q = "q=" + Uri.EscapeDataString(prefix);

        Assert.Equal(new[] { N("active"), N("draft"), N("regulated") }, await ExportNamesAsync(c.Admin, q));
        Assert.Equal(new[] { N("active"), N("draft"), N("regulated"), N("retired") }, await ExportNamesAsync(c.Admin, q + "&state=all"));
        Assert.Equal(new[] { N("retired") }, await ExportNamesAsync(c.Admin, q + "&state=retired"));
        Assert.Equal(new[] { N("regulated") }, await ExportNamesAsync(c.Admin, q + "&regulated=true"));
        Assert.Equal(new[] { N("active"), N("draft") }, await ExportNamesAsync(c.Admin, q + "&regulated=false"));

        var listed = R1b.Items(await R1b.OkAsync(await c.Admin.GetAsync("/api/v1/scheduling/pm?" + q + "&regulated=true"), "list regulated"));
        Assert.Equal(new[] { N("regulated") }, listed.Select(x => (string)x["name"]!).ToArray());
        Assert.Equal(4, R1b.Items(await R1b.OkAsync(await c.Admin.GetAsync("/api/v1/scheduling/pm?" + q), "list")).Length); // the list route itself is unchanged: every state
    }
}
