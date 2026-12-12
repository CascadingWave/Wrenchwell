using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2 (QA, red first): PEN-17 effective-dated attributes and site time zone edit kinds (AC1 to AC4, AC6; AC5 isolation lives in
/// Run9AttributesIsolationTests), plus the pure logic at the integration layer (ValueAt along a correction chain, ZoneAt across the 2027-03-14
/// daylight-saving change in America/Chicago). Mutable-clock host (R9Clk K1, R2Pack P2); synthetic data. QA readings (stated):
/// A1. Routes: GET /assets/{id}/attributes?asOf= (rows with code and value), GET /assets/{id}/attributes/{code}/history (rows with value,
///     effectiveFrom, editKind, reason, supersedesId), POST /assets/{id}/attributes/{code} {value, effectiveFrom, editKind, reason}. A correction
///     supersedes the row in force at its effectiveFrom (the chain head: correcting a correction supersedes the correction).
/// A2. The non-human actor of AC3 ("an import actor") is a service-account API key (X-Api-Key, the Run 6 machine client) holding assets.edit on
///     the mutable-clock host: no import path writes attributes today, so the service refusal is proved through the machine actor (the same
///     D18/D30 rule: AI, imports and service accounts refused for a protected attribute).
/// A3. The recompute is the queued background job kind attribute.recompute (K518), run with R2Pack.RunQueuedAsync. A run takes the charge from
///     the attribute through inputSources (P5); the new run carries supersedes_run_id = the old run; the closed pack record gains an addendum
///     kind calc_recompute with calc_run_id = the new run.
/// A4. Zone edits use the existing PUT /scheduling/sites/{siteId}/time-zone with editKind added; effectiveDate is the site-local date and the
///     effective instant is the site-local midnight of that date (2027-03-14 00:00 CST = 06:00Z, before the 02:00 jump at 08:00Z). ZoneAt is
///     SiteScheduleService.ZoneAtAsync(Guid, DateTimeOffset, CancellationToken) found by reflection on the ISiteSchedule implementation.
/// A5. "Each open clock gets a correction request" = one app.work_order_clock_correction row per open clock of the site after the job; none for
///     a closed clock.
/// </summary>
public sealed class R2AttributeTests(TestDatabase fx)
{
    private const string Recompute = "attribute.recompute";
    // Run 9 R2 (QA test fix): every date of this class moved one year later (2026 -> 2027, 2027 -> 2028; DST test unchanged). The role
    // assignments and role permissions of a new organization take effect at the real creation time and access is evaluated at the mutable
    // clock, so a mutable clock before the real date answered 403 to the administrator. The organization is built at the pack switch-on
    // instant (2027-01-04) and every later step keeps the relative dates of the entries (charge from Jan 1, run on Apr 10, correction May 2).
    private static readonly DateTimeOffset Start = PackOn;

    private sealed record Rtu(R9Calc.Ctx X, Guid Asset);

    /// <summary>An organization with test_pack on from 2027-01-02 and RTU-3 at South with full_charge "25.00" (changed) effective 2027-01-01.</summary>
    private async Task<Rtu> RtuAsync(string key, string charge = "25.00")
    {
        var x = await OrgAsync(fx, key, at: Start);
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, charge, "2027-01-01", "changed"), "full_charge changed");
        return new Rtu(x, asset);
    }

    private Task<long> HistoryRowsAsync(Guid org, Guid asset, string code) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND attribute_code = @c", ("s", asset), ("c", code));

    private Task<long> QueuedRecomputesAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = @k", ("k", Recompute));

    // ============================================================================ AC1: correction recomputes and keeps the old result

    /// <summary>LR-0012 (closed leak repair at South on RTU-3) holding the 2027-04-10 run 3.100 / charge 25.000 (rate 12.40) whose charge names the attribute.</summary>
    private static async Task<(Guid Record, Guid Run)> LeakRecordAsync(Rtu r)
    {
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 4, 10, 16);
        await R9Calc.ApprovedSetAsync(x, R9Calc.SetBody(R9Calc.LeakCode, R9Calc.Ratio, 1, R9Calc.LeakParams(), "2027-01-01"));
        var record = R9Calc.Id(await CreateOkAsync(x.AdminA, RecordBody(LeakRepair, x.South, "LR-0012",
            new Dictionary<string, object?> { ["leak_point"] = "Suction line braze joint", ["refrigerant_added"] = "3.10" }, r.Asset), "create LR-0012"));
        var body = R9Calc.RunBody(R9Calc.Ratio, new Dictionary<string, object?>
        {
            ["quantity_added"] = "3.100", ["charge"] = "25.000", ["period_start"] = "2026-04-10", ["period_end"] = "2027-04-10",
        }, R9Clk.Utc(2027, 4, 10), x.South, R9Calc.LeakCode);
        body["subjectKind"] = "pack_record";
        body["subjectId"] = record;
        body["inputSources"] = new Dictionary<string, object?>
        {
            ["charge"] = new Dictionary<string, object?> { ["kind"] = "attribute", ["subjectKind"] = "asset", ["subjectId"] = r.Asset, ["attributeCode"] = FullCharge, ["asOf"] = "2027-04-10" },
        };
        var run = await R9Calc.RunOkAsync(x.AdminA, body, "leak run 2027-04-10");
        Assert.Equal("12.40", R9Calc.Result(run, "rate_percent"));
        R9Clk.Now = R9Clk.Utc(2027, 4, 11, 16);
        await StatusOkAsync(x.AdminA, record, "closed");
        return (record, R9Calc.Id(run));
    }

    [Fact] // PEN-17-AC1 (source acceptance): a correction of full_charge to "22.50" (reason, effective 2027-01-01) on 2027-05-02: value on 2027-04-10 reads "22.50", old row kept; the job makes a new run "13.78" superseding the first ("12.40" unchanged); LR-0012 gains a calc_recompute addendum; corrected and recomputed audited
    public async Task PEN17_AC1_GivenCorrectedFullCharge_WhenRecomputed_ThenNewRunAndOldResultKept()
    {
        var r = await RtuAsync("p17-ac1");
        var x = r.X;
        var (record, run) = await LeakRecordAsync(r);

        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached"), "correction");
        Assert.Equal("22.50", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-04-10"));
        var history = await HistoryAsync(x.AdminA, r.Asset, FullCharge);
        Assert.Contains(history, h => R9Calc.S(h, "value") == "25.00" && (string?)h["editKind"] == "changed");
        Assert.Contains(history, h => R9Calc.S(h, "value") == "22.50" && (string?)h["editKind"] == "correction" && (string?)h["reason"] == "Nameplate misread; photo attached");
        Assert.Equal(1L, await QueuedRecomputesAsync(x.Org));

        await RunQueuedAsync(x.Org, R9Clk.Utc(2027, 5, 2, 17));

        var newRuns = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT id::text, results->>'rate_percent' FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run)));
        var only = Assert.Single(newRuns);
        Assert.Equal("13.78", only.Split('|')[1]);
        var newRun = Guid.Parse(only.Split('|')[0]);
        Assert.Equal("12.40", R9Calc.Result(await R9Calc.GetRunAsync(x.AdminA, run), "rate_percent"));
        Assert.Equal("13.78", R9Calc.Result(await R9Calc.GetRunAsync(x.AdminA, newRun), "rate_percent"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @p AND kind = 'calc_recompute' AND calc_run_id = @n",
            ("p", record), ("n", newRun)));
        var view = await GetAsync(x.AdminA, record);
        Assert.Contains(R1b.Items(view, "addenda"), a => (string?)a["kind"] == "calc_recompute");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AttributeCorrected));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AttributeRecomputed));
        var text = await AuditTextAsync(fx, x.Org, AttributeRecomputed);
        Assert.Contains(run.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(newRun.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("done", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT recompute_status FROM app.attribute_value_history WHERE subject_id = @s AND edit_kind = 'correction'", ("s", r.Asset))));
    }

    [Fact] // PEN-17-AC1 (idempotent job): running the queued jobs a second time creates no second run and no second addendum
    public async Task PEN17_AC1_GivenRecomputeDone_WhenJobsRunAgain_ThenNothingNew()
    {
        var r = await RtuAsync("p17-ac1b");
        var (record, run) = await LeakRecordAsync(r);
        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(r.X.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached"), "correction");
        await RunQueuedAsync(r.X.Org, R9Clk.Utc(2027, 5, 2, 17));
        await RunQueuedAsync(r.X.Org, R9Clk.Utc(2027, 5, 2, 18));
        Assert.Equal(1L, await fx.CountAsync(r.X.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run)));
        Assert.Equal(1L, await fx.CountAsync(r.X.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @p AND kind = 'calc_recompute'", ("p", record)));
        Assert.Equal(1L, await AuditAsync(fx, r.X.Org, AttributeRecomputed));
    }

    // ============================================================================ AC2: "changed on this date" does not recompute

    [Fact] // PEN-17-AC2: full_charge "30.00" changed effective 2027-09-01: 2027-08-31 reads the earlier value, 2027-09-01 reads "30.00"; no recompute job, no new run; changed audited
    public async Task PEN17_AC2_GivenChangedOnDate_WhenRecorded_ThenNoRecomputeAndValueByDate()
    {
        var r = await RtuAsync("p17-ac2");
        var x = r.X;
        var (_, run) = await LeakRecordAsync(r);
        var runs = await R9Calc.RunRowsAsync(fx, x.Org);
        var changedBefore = await AuditAsync(fx, x.Org, AttributeChanged);

        R9Clk.Now = R9Clk.Utc(2027, 8, 20, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "30.00", "2027-09-01", "changed"), "changed 30.00");

        Assert.Equal("25.00", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-08-31"));
        Assert.Equal("30.00", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-09-01"));
        Assert.Equal(0L, await QueuedRecomputesAsync(x.Org));
        await RunQueuedAsync(x.Org, R9Clk.Utc(2027, 8, 20, 17));
        Assert.Equal(runs, await R9Calc.RunRowsAsync(fx, x.Org));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run)));
        Assert.Equal(changedBefore + 1, await AuditAsync(fx, x.Org, AttributeChanged));
    }

    // ============================================================================ AC3: refusals

    [Fact] // PEN-17-AC3: correction without a reason 422 reason_required; a second changed row for 2027-09-01 409 attribute_effective_date_taken; "22.505" 422 value_invalid; no row stored for any
    public async Task PEN17_AC3_GivenBadEdits_WhenPosted_ThenRefusedAndNothingStored()
    {
        var r = await RtuAsync("p17-ac3");
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 8, 20, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "30.00", "2027-09-01", "changed"), "changed 30.00");
        var rows = await HistoryRowsAsync(x.Org, r.Asset, FullCharge);

        await R9Calc.RefusedAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", null), 422, "reason_required", "Say why the old value was wrong.", "correction without reason");
        await R9Calc.RefusedAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "   "), 422, "reason_required", null, "correction with a blank reason");
        await R9Calc.RefusedAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "31.00", "2027-09-01", "changed"), 409, "attribute_effective_date_taken", null, "second changed row on 2027-09-01");
        await R9Calc.RefusedAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.505", "2027-10-01", "changed"), 422, "value_invalid", "full_charge allows 2 decimal places", "scale 3 value");

        Assert.Equal(rows, await HistoryRowsAsync(x.Org, r.Asset, FullCharge));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, AttributeCorrected));
    }

    [Theory] // PEN-17-AC3 (checklist floor): missing value, unknown edit kind, a correction reason of 9 characters (the 10-character minimum) are refused 422; nothing stored
    [InlineData(null, "correction", "Nameplate misread; photo attached")]
    [InlineData("22.50", "overwrite", "Nameplate misread; photo attached")]
    [InlineData("22.50", "correction", "Misread!!")]
    public async Task PEN17_AC3_GivenMalformedEdit_WhenPosted_Then422(string? value, string kind, string reason)
    {
        var r = await RtuAsync("p17-ac3m-" + R9Clk.Hex(4));
        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        var rows = await HistoryRowsAsync(r.X.Org, r.Asset, FullCharge);
        await R9Calc.RefusedAsync(await PostAttributeAsync(r.X.AdminA, r.Asset, FullCharge, value, "2027-01-01", kind, reason), 422, null, null, $"malformed edit {kind}");
        Assert.Equal(rows, await HistoryRowsAsync(r.X.Org, r.Asset, FullCharge));
    }

    [Fact] // PEN-17-AC3 (A2): a service-account key with assets.edit sets the protected refrigerant_type: 403 attribute_protected_actor ("This attribute can only be set by a person."), no row; control: a person sets it
    public async Task PEN17_AC3_GivenNonHumanActor_WhenSettingProtectedAttribute_Then403()
    {
        var r = await RtuAsync("p17-ac3p");
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        var account = Guid.Parse((string)(await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/service-accounts",
            new { name = "Telemetry gateway " + R9Clk.Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes = new[] { "assets.view", "assets.edit" } }), "service account"))["id"]!);
        var key = await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/service-accounts/{account}/keys",
            new { label = "qa key", scopes = new[] { "assets.view", "assets.edit" }, expiresOn = DateOnly.FromDateTime(R9Clk.Now.UtcDateTime).AddDays(60) }), "service key");
        var secret = (string?)key["key"] ?? (string?)key["secret"] ?? (string?)key["apiKey"];
        Assert.False(string.IsNullOrEmpty(secret), "the key answer carries the key once: " + string.Join(",", key.Select(k => k.Key)));
        using var http = R9Clk.Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", secret!);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());

        var res = await http.PostAsJsonAsync(AttributePath(r.Asset, RefrigerantType), new { value = "R-410A", effectiveFrom = "2027-01-01", editKind = "changed", reason = (string?)null });
        await R9Calc.RefusedAsync(res, 403, "attribute_protected_actor", "This attribute can only be set by a person.", "machine sets refrigerant_type");
        Assert.Equal(0L, await HistoryRowsAsync(x.Org, r.Asset, RefrigerantType));

        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, RefrigerantType, "R-410A", "2027-01-01", "changed"), "control: a person sets refrigerant_type");
        Assert.Equal("R-410A", await ValueAtAsync(x.AdminA, r.Asset, RefrigerantType, "2027-02-01"));
    }

    // ============================================================================ pure logic at the integration layer: ValueAt along a correction chain

    [Fact] // ValueAt (pure-logic contract): "10.00" changed 2027-01-01, "20.00" changed 2027-03-01, a correction of the first to "11.00", then a correction of that correction to "12.00": 2027-02-15 reads "12.00", 2027-03-01 reads "20.00", 2026-12-31 reads nothing; all four rows stay listed
    public async Task PEN17_ValueAt_GivenCorrectionOfCorrection_WhenRead_ThenChainHeadByDate()
    {
        var r = await RtuAsync("p17-chain", "10.00");
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 3, 1, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "20.00", "2027-03-01", "changed"), "changed 20.00");
        R9Clk.Now = R9Clk.Utc(2027, 3, 5, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "11.00", "2027-01-01", "correction", "First nameplate reading was wrong"), "correction 11.00");
        R9Clk.Now = R9Clk.Utc(2027, 3, 6, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "12.00", "2027-01-01", "correction", "The correction used the wrong unit plate"), "correction of the correction 12.00");

        Assert.Equal("12.00", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-02-15"));
        Assert.Equal("12.00", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-01-01"));
        Assert.Equal("20.00", await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2027-03-01"));
        Assert.Null(await ValueAtAsync(x.AdminA, r.Asset, FullCharge, "2026-12-31"));
        var history = await HistoryAsync(x.AdminA, r.Asset, FullCharge);
        Assert.Equal(["10.00", "11.00", "12.00", "20.00"], history.Select(h => R9Calc.S(h, "value")!).Order(StringComparer.Ordinal).ToArray());
        var eleven = history.Single(h => R9Calc.S(h, "value") == "11.00");
        var twelve = history.Single(h => R9Calc.S(h, "value") == "12.00");
        Assert.Equal(R9Calc.S(eleven, "id"), R9Calc.S(twelve, "supersedesId"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND supersedes_id = @i",
            ("s", r.Asset), ("i", Guid.Parse(R9Calc.S(eleven, "id")!))));
    }

    // ============================================================================ AC4: site time zone edit kinds and ZoneAt

    private static async Task<HttpResponseMessage> ZoneAsync(ApiClient c, Guid site, string zone, string reason, string kind, string effectiveDate, DateTimeOffset? effectiveFrom = null)
    {
        var view = await R9Calc.OkAsync(await c.GetAsync($"{V1}/scheduling/sites/{site}/time-zone"), "GET site time zone");
        return await c.PutAsync($"{V1}/scheduling/sites/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = zone, ["reason"] = reason, ["effectiveFrom"] = effectiveFrom, ["rowVersion"] = (int)view["rowVersion"]!, ["effectiveDate"] = effectiveDate, ["editKind"] = kind,
        });
    }

    /// <summary>A-4: SiteScheduleService.ZoneAtAsync(siteId, instant) through reflection, in the organization's unit of work on the mutable-clock job services.</summary>
    private static async Task<string> ZoneAtAsync(Guid org, Guid site, DateTimeOffset instant) =>
        await R9Clk.JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var svc = sp.GetRequiredService<ISiteSchedule>();
            var m = svc.GetType().GetMethod("ZoneAtAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(DateTimeOffset), typeof(CancellationToken)]);
            Assert.True(m is not null, "SiteScheduleService.ZoneAtAsync(Guid, DateTimeOffset, CancellationToken) exists (PEN-17)");
            return await (Task<string>)m!.Invoke(svc, [site, instant, CancellationToken.None])!;
        });

    [Fact] // PEN-17-AC4: South set to America/New_York from 2027-10-01 by mistake, two open clocks and one closed; a correction to Chicago effective 2027-10-01 queues recompute and each open clock gets one correction request (the closed none); a later changed row to Denver from 2028-03-01 queues nothing; ZoneAt reads Chicago on 2027-10-15 and Denver on 2028-03-02; corrected audited
    public async Task PEN17_AC4_GivenZoneEnteredByMistake_WhenCorrectedThenChanged_ThenZoneAtAndClockRequests()
    {
        var x = await OrgAsync(fx, "p17-ac4", at: R9Clk.Utc(2027, 9, 1));
        var t = R1b.Id(await R9Clk.TemplateAsync(x.AdminA, R9Clk.Version(30)));
        await R1b.BackdateTemplateAsync(fx, t, R9Clk.D(2027, 1, 1));
        R9Clk.Now = R9Clk.Utc(2027, 10, 1, 16);
        await R9Calc.OkAsync(await ZoneAsync(x.AdminA, x.South, "America/New_York", "Site moved to the head office zone", "changed", "2027-10-01"), "zone New York");
        var wrong = R1b.Items(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{V1}/scheduling/sites/{x.South}/time-zone"), "zone view"), "history")
            .Single(h => (string?)h["tzId"] == "America/New_York");
        var wrongFrom = R9Clk.Instant(wrong["effectiveFrom"]);

        R9Clk.Now = R9Clk.Utc(2027, 10, 5, 16);
        var wo1 = await R9Clk.OrderAsync(fx, x);
        var wo2 = await R9Clk.OrderAsync(fx, x);
        var wo3 = await R9Clk.OrderAsync(fx, x);
        var c1 = R1b.Id(await R9Clk.StartOkAsync(x.AdminA, wo1, t, R9Clk.Now));
        var c2 = R1b.Id(await R9Clk.StartOkAsync(x.AdminA, wo2, t, R9Clk.Now));
        var c3 = R1b.Id(await R9Clk.StartOkAsync(x.AdminA, wo3, t, R9Clk.Now));
        await R9Calc.OkAsync(await R9Clk.CloseAsync(x.AdminA, wo3, c3, "Inspection done"), "close the third clock");
        var queued = await QueuedRecomputesAsync(x.Org);

        R9Clk.Now = R9Clk.Utc(2027, 11, 2, 16);
        await R9Calc.OkAsync(await ZoneAsync(x.AdminA, x.South, "America/Chicago", "Entered the head office zone", "correction", "2027-10-01", wrongFrom), "zone correction");
        Assert.Equal(queued + 1, await QueuedRecomputesAsync(x.Org));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ZoneCorrected));
        await RunQueuedAsync(x.Org, R9Clk.Utc(2027, 11, 2, 17));
        foreach (var c in new[] { c1, c2 })
            Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_correction WHERE clock_id = @c", ("c", c)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_correction WHERE clock_id = @c", ("c", c3)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.site_timezone_history WHERE site_id = @s AND edit_kind = 'correction' AND tz_id = 'America/Chicago'", ("s", x.South)));

        R9Clk.Now = R9Clk.Utc(2028, 3, 1, 16);
        var before = await QueuedRecomputesAsync(x.Org);
        await R9Calc.OkAsync(await ZoneAsync(x.AdminA, x.South, "America/Denver", "Site relocated to the Denver yard", "changed", "2028-03-01"), "zone Denver");
        Assert.Equal(before, await QueuedRecomputesAsync(x.Org));

        Assert.Equal("America/Chicago", await ZoneAtAsync(x.Org, x.South, R9Clk.Utc(2027, 10, 15, 12)));
        Assert.Equal("America/Denver", await ZoneAtAsync(x.Org, x.South, R9Clk.Utc(2028, 3, 2, 12)));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ZoneCorrected));
    }

    [Fact] // PEN-17-AC4 (refusal): a zone correction without a reason of 10 characters is refused 422 and stores no history row
    public async Task PEN17_AC4_GivenZoneCorrectionWithoutReason_WhenSaved_Then422()
    {
        var x = await OrgAsync(fx, "p17-ac4r", at: R9Clk.Utc(2027, 9, 1));
        R9Clk.Now = R9Clk.Utc(2027, 10, 1, 16);
        await R9Calc.OkAsync(await ZoneAsync(x.AdminA, x.South, "America/New_York", "Site moved to the head office zone", "changed", "2027-10-01"), "zone New York");
        var rows = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.site_timezone_history WHERE site_id = @s", ("s", x.South));
        R9Clk.Now = R9Clk.Utc(2027, 10, 2, 16);
        await R9Calc.RefusedAsync(await ZoneAsync(x.AdminA, x.South, "America/Chicago", "Wrong", "correction", "2027-10-01"), 422, null, null, "short correction reason");
        Assert.Equal(rows, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.site_timezone_history WHERE site_id = @s", ("s", x.South)));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, ZoneCorrected));
    }

    [Fact] // ZoneAt across DST (pure-logic contract): a change to Denver effective 2027-03-14 starts at that date's local midnight 06:00Z (CST, before the 02:00 jump at 08:00Z); ZoneAt reads Chicago one second earlier and on 2027-03-13, Denver at 06:00Z, 07:59Z and 08:01Z
    public async Task PEN17_ZoneAt_GivenChangeOnDstDay_WhenRead_ThenBoundaryAtLocalMidnight()
    {
        var x = await OrgAsync(fx, "p17-dst", at: R9Clk.Utc(2027, 3, 1));
        R9Clk.Now = R9Clk.Utc(2027, 3, 14, 12);
        await R9Calc.OkAsync(await ZoneAsync(x.AdminA, x.South, "America/Denver", "Site relocated to the Denver yard", "changed", "2027-03-14"), "zone Denver on the DST day");
        var row = R1b.Items(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{V1}/scheduling/sites/{x.South}/time-zone"), "zone view"), "history")
            .Single(h => (string?)h["tzId"] == "America/Denver");
        var from = R9Clk.Instant(row["effectiveFrom"]);
        Assert.Equal(R9Clk.Utc(2027, 3, 14, 6), from);

        Assert.Equal("America/Chicago", await ZoneAtAsync(x.Org, x.South, R9Clk.Utc(2027, 3, 13, 12)));
        Assert.Equal("America/Chicago", await ZoneAtAsync(x.Org, x.South, from.AddSeconds(-1)));
        Assert.Equal("America/Denver", await ZoneAtAsync(x.Org, x.South, from));
        Assert.Equal("America/Denver", await ZoneAtAsync(x.Org, x.South, R9Clk.Utc(2027, 3, 14, 7, 59)));
        Assert.Equal("America/Denver", await ZoneAtAsync(x.Org, x.South, R9Clk.Utc(2027, 3, 14, 8, 1)));
    }

    // ============================================================================ AC6: concurrent corrections, audit in the same transaction

    [Fact] // PEN-17-AC6: two administrators correct the same row at the same moment: one succeeds, the other 409 attribute_already_corrected; one corrected row, one corrected audit, one recompute job
    public async Task PEN17_AC6_GivenTwoConcurrentCorrections_WhenCommitted_ThenOneWinsAnd409()
    {
        var r = await RtuAsync("p17-ac6");
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        // K623 (test fix at cause, R9-F12 timing flake): both administrators correct the row they saw (supersedesId), so the outcome no longer depends on
        // whether the second request starts before or after the first commits
        var seen = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.attribute_value_history WHERE subject_id = @s AND edit_kind = 'changed'", ("s", r.Asset)));
        var results = await Task.WhenAll(
            PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached", seen),
            PostAttributeAsync(x.AdminB, r.Asset, FullCharge, "22.40", "2027-01-01", "correction", "Service sticker shows a different charge", seen));
        Assert.Equal(1, results.Count(m => m.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(results.Single(m => !m.IsSuccessStatusCode), 409, "attribute_already_corrected", null, "the second concurrent correction");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND edit_kind = 'correction'", ("s", r.Asset)));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AttributeCorrected));
        Assert.Equal(1L, await QueuedRecomputesAsync(x.Org));
    }

    [Fact] // PEN-17-AC6 (atomic audit): with the corrected audit row refused, the correction fails and stores no row and queues no job; control: the same correction succeeds afterwards
    public async Task PEN17_AC6_GivenAuditFailure_WhenCorrecting_ThenNothingStored()
    {
        var r = await RtuAsync("p17-ac6a");
        var x = r.X;
        R9Clk.Now = R9Clk.Utc(2027, 5, 2, 16);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, AttributeCorrected,
            () => PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached"));
        Assert.False(res.IsSuccessStatusCode, $"audit refused: the correction fails ({(int)res.StatusCode})");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND edit_kind = 'correction'", ("s", r.Asset)));
        Assert.Equal(0L, await QueuedRecomputesAsync(x.Org));
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, r.Asset, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached"), "control");
    }

    [Fact] // PEN-17 (atomic audit, changed): with the changed audit row refused, the changed row is not stored
    public async Task PEN17_AC2_GivenAuditFailure_WhenChanging_ThenNothingStored()
    {
        var r = await RtuAsync("p17-ac2a");
        R9Clk.Now = R9Clk.Utc(2027, 8, 20, 16);
        var rows = await HistoryRowsAsync(r.X.Org, r.Asset, FullCharge);
        var res = await R9Calc.WithAuditRefusedAsync(fx, r.X.Org, AttributeChanged,
            () => PostAttributeAsync(r.X.AdminA, r.Asset, FullCharge, "30.00", "2027-09-01", "changed"));
        Assert.False(res.IsSuccessStatusCode, $"audit refused: the change fails ({(int)res.StatusCode})");
        Assert.Equal(rows, await HistoryRowsAsync(r.X.Org, r.Asset, FullCharge));
    }
}
