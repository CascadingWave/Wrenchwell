using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-46 (record quality: late entry against the Food margin setting, future tolerance, device time as evidence only, indelible after
/// closing), FDA-47 (performer identity, signature level change audited and approved by a second person, derived initials on the print) and
/// FDA-48 (facility and time on the Food print and the calibration CSV; other packs and Food-off sites unchanged). Red first. Contract: R15h H1 to
/// H4. RC1 (a level applies to signatures made on or after its effective date), RC7 (initials derived at render), PD1 (Food only), PD20 (server
/// time is the time of record). Synthetic data only; fixed dates (2027, the R9Clk clock).
/// </summary>
public sealed class Run15R8RecordQualityTests(TestDatabase fx)
{
    // ============================================================================ FDA-46

    [Fact] // FDA-46-AC1: Tom enters on 2027-03-03 09:00 a corrective action found 2027-03-02 14:00: without a reason 422 occurrence_late_reason_required with lateMarginMinutes 60 (the shipped margin, data) and nothing stored; with the reason the row stores late_entry true, the reason and occurred_at 14:00
    public async Task FDA46_AC1_GivenNextDayEntry_WhenCreatedWithoutThenWithReason_Then422ThenLateFlagStored()
    {
        var w = await E.WorldAsync(fx, "r8-46a1", E.At(3, 3, 9));
        var p = await G7.PeopleAsync(fx, w);
        var found = E.At(3, 2, 14);
        var body = await R9Calc.RefusedAsync(await R2Pack.CreateAsync(p.Tom.Client, CaBody(w, "CA-46-1", found)), 422, LateCode, null, "a next-day entry without a reason");
        Assert.Contains("lateMarginMinutes", body, StringComparison.Ordinal);
        Assert.Contains("60", body, StringComparison.Ordinal);
        Assert.Equal(0L, await TitledAsync(fx, w.Org, "CA-46-1"));

        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-46-1", found, "Shift ended before entry"), "the late entry with its reason");
        var row = await RowAsync(fx, w.Org, id);
        Assert.Equal("true", R9Calc.S(row, "late_entry"));
        Assert.Equal("Shift ended before entry", R9Calc.S(row, "late_reason"));
        Assert.Equal(found.ToUniversalTime(), DateTimeOffset.Parse(R9Calc.S(row, "occurred_at")!, CultureInfo.InvariantCulture).ToUniversalTime());
    }

    [Fact] // FDA-46-AC2: a found time 30 minutes ahead is 422 occurrence_future_time; 3 minutes ahead is within the shipped 5-minute tolerance (201); a device clock one day ahead (X-Client-Time) never moves occurred_at or the late flag and is kept as evidence on the create audit row only
    public async Task FDA46_AC2_GivenFutureTimeAndSkewedDevice_WhenCreated_ThenToleranceAndServerTime()
    {
        var w = await E.WorldAsync(fx, "r8-46a2", E.At(3, 3, 9));
        var p = await G7.PeopleAsync(fx, w);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(p.Tom.Client, CaBody(w, "CA-46-F", Now.AddMinutes(30))), 422, FutureCode, null, "30 minutes ahead");
        await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-46-T", Now.AddMinutes(3)), "3 minutes ahead is within the 5-minute tolerance (spec 3.1.1)");

        var device = Now.AddDays(1);
        var res = await PostWithAsync(p.Tom.Client, R2Pack.PackRecords, R15g.Body(w, R15g.CaType, "CA-46-D", R15g.CaFields(Now.AddMinutes(-10))),
            new Dictionary<string, string> { ["X-Client-Time"] = device.ToString("o", CultureInfo.InvariantCulture) });
        var id = R9Calc.Id(await R12Rec.CreatedAsync(res, "a record sent with a skewed device clock"));
        var row = await RowAsync(fx, w.Org, id);
        Assert.Equal("false", R9Calc.S(row, "late_entry"));
        Assert.Equal(Now.AddMinutes(-10).ToUniversalTime(), DateTimeOffset.Parse(R9Calc.S(row, "occurred_at")!, CultureInfo.InvariantCulture).ToUniversalTime());
        var evidence = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(to_char(client_time AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI'), '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", R2Pack.PackRecordCreated), ("e", id)));
        Assert.Equal([device.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)], evidence);
    }

    [Fact] // FDA-46-AC3 (negative): a closed regulated Food record refuses an edit and a status move out of closed with 409 (the record_sealed family, as built record_sealed_regulated); an addendum is accepted as a new row naming the original; the original fields are unchanged
    public async Task FDA46_AC3_GivenClosedRecord_WhenEditedMovedAndAddended_ThenSealedAndAddendumOnly()
    {
        var w = await E.WorldAsync(fx, "r8-46a3");
        var p = await G7.PeopleAsync(fx, w);
        var ca = await G7.ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var before = R2Pack.Field(await R2Pack.GetAsync(p.Tom.Client, ca), "what_happened");
        await R9Calc.RefusedAsync(await G7.PatchFreshAsync(p.Tom.Client, ca, new() { ["what_happened"] = "Rewritten later" }), 409, "record_sealed", null, "edit a closed record");
        await R9Calc.RefusedAsync(await R2Pack.StatusAsync(p.Tom.Client, ca, "open", "Reopen to rewrite"), 409, null, null, "move a closed record out of closed");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Tom.Client, ca, null, null, "Probe serial was TH-12, not TH-21 (QA addendum)"), "an addendum on the closed record");
        Assert.Equal(1L, await G7.AddendaAsync(fx, w.Org, ca));
        Assert.Equal(before, R2Pack.Field(await R2Pack.GetAsync(p.Tom.Client, ca), "what_happened"));
        Assert.Equal("closed", await G7.StatusOfAsync(fx, w.Org, ca));
    }

    [Fact] // FDA-46-AC4: Nadia (Bravo) reading and addending Alpha's record gets the unknown-id 404 body and nothing changes; control: Tom reads it (200)
    public async Task FDA46_AC4_GivenBravo_WhenReadingAndAddendingAlphaRecord_ThenSameNotFound()
    {
        var w = await E.WorldAsync(fx, "r8-46a4");
        var p = await G7.PeopleAsync(fx, w);
        var ca = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-46-I", Now.AddMinutes(-5)), "Alpha's record");
        var b = await E.BravoAsync(fx, "r8-46a4");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{PackRecords}/{ca}"), "Nadia reads Alpha's record");
        await E.SameNotFoundAsync(() => R2Pack.AddendumAsync(b.Priya, Guid.CreateVersion7(), null, null, "Bravo note on a foreign record"),
            () => R2Pack.AddendumAsync(b.Priya, ca, null, null, "Bravo note on a foreign record"), "Nadia addends Alpha's record");
        Assert.Equal(0L, await G7.AddendaAsync(fx, w.Org, ca));
        await R9Calc.OkAsync(await p.Tom.Client.GetAsync($"{PackRecords}/{ca}"), "control: Tom reads Alpha's record");
    }

    [Fact] // FDA-46-AC5 (replay and concurrency): one create sent five times with one operation id (two at the same instant) leaves ONE record, ONE create audit row and the late flag computed once
    public async Task FDA46_AC5_GivenReplayedCreate_WhenSentFiveTimes_ThenOneRecordOneStamp()
    {
        var w = await E.WorldAsync(fx, "r8-46a5", E.At(3, 3, 9));
        var p = await G7.PeopleAsync(fx, w);
        var body = CaBody(w, "CA-46-R", E.At(3, 2, 14), "Shift ended before entry");
        var op = Guid.NewGuid().ToString();
        var raced = await Task.WhenAll(R2Pack.CreateAsync(p.Tom.Client, body, op), R2Pack.CreateAsync(p.Tom.Client.Clone(Host(fx)), body, op));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced create answers 2xx or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(E.Is2xx(await R2Pack.CreateAsync(p.Tom.Client, body, op)), "a replay answers the stored record");
        Assert.Equal(1L, await TitledAsync(fx, w.Org, "CA-46-R"));
        var id = Guid.Parse((await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.pack_record WHERE title = 'CA-46-R'")))[0]);
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, R2Pack.PackRecordCreated, id));
        Assert.Equal("true", R9Calc.S(await RowAsync(fx, w.Org, id), "late_entry"));
    }

    // ============================================================================ FDA-47

    [Fact] // FDA-47-AC2 (negative): fda_corrective_action at part11 (Priya, effective tomorrow; a level row for today exists as built); Priya lowers to simple the day after: stored as a proposal, her own approval refused; Dana approves; both people on the audit rows; RC1: an earlier signature keeps its level
    public async Task FDA47_AC2_GivenLowering_WhenProposedAndSelfApproved_ThenSecondPersonRequired()
    {
        var w = await E.WorldAsync(fx, "r8-47a2");
        var type = E.C(w, R15g.CaType);
        await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(w.Priya, type, "part11", Day(SiteDate(Now).AddDays(1))), "raise to part11 effective tomorrow");
        var proposed = await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(w.Priya, type, "simple", Day(SiteDate(Now).AddDays(2)), "Counsel confirmed simple signatures suffice (QA)"), "lower to simple");
        var proposal = R9Calc.Id(proposed);
        Assert.True(await E.AuditAsync(fx, w.Org, R2Pack.LevelProposed) >= 1, "the lowering is audited as a proposal");
        Assert.False((await R2Pack.ApproveLevelAsync(w.Priya, type, proposal)).IsSuccessStatusCode, "the proposer cannot approve her own lowering");
        await R9Calc.OkAsync(await R2Pack.ApproveLevelAsync(w.Dana, type, proposal), "Dana approves the lowering");
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, R2Pack.LevelApproved));
    }

    [Fact] // FDA-47-AC4: Tom signs a Food correction; with food.show_initials on the print shows his printed name as of signing, the derived initials beside it and the level; with the setting off no initials show (RC7: derived at render, never stored)
    public async Task FDA47_AC4_GivenSignedRecord_WhenPrintedWithInitialsOnAndOff_ThenNameAlwaysInitialsOnlyWhenOn()
    {
        var w = await E.WorldAsync(fx, "r8-47a4");
        var p = await G7.PeopleAsync(fx, w);
        var rec = await G7.ClosedCorrectionAsync(fx, w, p.Tom);
        var off = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{rec}/print"), "print with initials off");
        Assert.Contains(p.Tom.Name, R9Calc.S(off, "performerNamePrinted") ?? string.Empty, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(R9Calc.S(off, "performerInitials")), "no initials while the setting is off: " + off.ToJsonString());

        await F6.SettingOkAsync(w, E.C(w, ShowInitials), true, w.Plant1);
        var on = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{rec}/print"), "print with initials on");
        var tokens = p.Tom.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var expected = (tokens.Length == 1 ? tokens[0][..1] : tokens[0][..1] + tokens[^1][..1]).ToUpperInvariant();
        Assert.Equal(expected, R9Calc.S(on, "performerInitials"));
        Assert.Contains(p.Tom.Name, R9Calc.S(on, "performerNamePrinted") ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("simple", on.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FDA-47-AC5: Nadia (Bravo) approving Alpha's level proposal gets the unknown-id 404 body and Alpha's level is unaffected; control: Dana approves it (200)
    public async Task FDA47_AC5_GivenBravo_WhenApprovingAlphaProposal_ThenNotFound()
    {
        var w = await E.WorldAsync(fx, "r8-47a5");
        var type = E.C(w, R15g.CaType);
        await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(w.Priya, type, "part11", Day(SiteDate(Now).AddDays(1))), "raise to part11");
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(w.Priya, type, "simple", Day(SiteDate(Now).AddDays(2))), "lower to simple"));
        var b = await E.BravoAsync(fx, "r8-47a5");
        await E.SameNotFoundAsync(() => R2Pack.ApproveLevelAsync(b.Priya, type, Guid.CreateVersion7()), () => R2Pack.ApproveLevelAsync(b.Priya, type, proposal), "Nadia approves Alpha's proposal");
        Assert.Equal(0L, await E.AuditAsync(fx, w.Org, R2Pack.LevelApproved));
        await R9Calc.OkAsync(await R2Pack.ApproveLevelAsync(w.Dana, type, proposal), "control: Dana approves");
    }

    // ============================================================================ FDA-48

    [Fact] // FDA-48-AC1: Dana exports the calibration list of Plant 1 (Food on): the eleven existing columns unchanged in order, then facility_name (the site), facility_address, occurred_at_site (site time with the zone), recorded_at_site and performer
    public async Task FDA48_AC1_GivenFoodSite_WhenCalibrationCsvExported_ThenFacilityColumnsAppended()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-48a1");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);
        var (header, rows, text) = await CsvAsync(w.Dana, w.Plant1, t101.Id);
        Assert.Equal(CsvColumns, header.Take(CsvColumns.Length).ToArray());
        Assert.Equal(FacilityColumns, header.Skip(CsvColumns.Length).ToArray());
        var row = Assert.Single(rows);
        var site = await SiteNameAsync(fx, w.Org, w.Plant1);
        Assert.Contains(site, row[CsvColumns.Length], StringComparison.Ordinal);
        var occurred = row[CsvColumns.Length + 2];
        Assert.Contains(F6.Recently.ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), occurred, StringComparison.Ordinal);
        Assert.True(occurred.Contains("CST", StringComparison.Ordinal) || occurred.Contains(Chicago, StringComparison.Ordinal), "occurred_at_site names the zone: " + occurred);
        Assert.False(string.IsNullOrWhiteSpace(row[CsvColumns.Length + 4]), "performer is filled: " + text);
    }

    [Fact] // FDA-48-AC2: the print of a Food corrective action names the organization as entity and a SEPARATE facility line (the site), occurred-at and recorded-at in site time, the performer, and the product and lot when filled
    public async Task FDA48_AC2_GivenFoodRecord_WhenPrinted_ThenFacilityTimesPerformerAndLot()
    {
        var w = await E.WorldAsync(fx, "r8-48a2");
        var p = await G7.PeopleAsync(fx, w);
        var fields = R15g.CaFields(Now.AddMinutes(-20));
        fields["product_lot"] = "L-2027-014";
        var id = await G7.CreateOkAsync(p.Tom.Client, R15g.Body(w, R15g.CaType, "CA-48-P", fields), "a corrective action with its lot");
        var print = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/print"), "print the Food record");
        var site = await SiteNameAsync(fx, w.Org, w.Plant1);
        Assert.Contains(site, R9Calc.S(print, "facilityName") ?? string.Empty, StringComparison.Ordinal);
        Assert.NotEqual(R9Calc.S(print, "entityName"), R9Calc.S(print, "facilityName"));
        Assert.True(print.ContainsKey("facilityAddress"), "the print carries facilityAddress: " + print.ToJsonString());
        Assert.False(string.IsNullOrEmpty(R9Calc.S(print, "occurredAtSite")), "occurredAtSite is filled");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(print, "recordedAtSite")), "recordedAtSite is filled");
        Assert.Contains("L-2027-014", print.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FDA-48-AC3 (negative control, PD1): at Plant 2 (Food off) the calibration CSV keeps exactly the eleven existing columns; no request fails
    public async Task FDA48_AC3_GivenFoodOffSite_WhenCsvExported_ThenColumnsUnchanged()
    {
        var w = await E.WorldAsync(fx, "r8-48a3");
        var (header, _, _) = await CsvAsync(w.Dana, w.Plant2);
        Assert.Equal(CsvColumns, header);
    }

    [Fact] // FDA-48-AC4: Nadia (Bravo, her own Plant 1) printing Alpha's record and exporting Alpha's site gets the unknown-id / unknown-site 404 body; her own print names her own facility; control: Priya prints Alpha's
    public async Task FDA48_AC4_GivenBravo_WhenPrintingAndExportingAlpha_ThenNotFoundAndOwnFacility()
    {
        var w = await E.WorldAsync(fx, "r8-48a4");
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-48-I", Now.AddMinutes(-5)), "Alpha's record");
        var b = await E.BravoAsync(fx, "r8-48a4");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/print"), () => b.Priya.GetAsync($"{PackRecords}/{id}/print"), "Nadia prints Alpha's record");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{CalibrationCsv}?siteId={Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{CalibrationCsv}?siteId={w.Plant1}"), "Nadia exports Alpha's site");
        var bp = await G7.PeopleAsync(fx, b);
        var own = await G7.CreateOkAsync(bp.Tom.Client, CaBody(b, "CA-48-B", Now.AddMinutes(-5)), "Bravo's record");
        var ownPrint = await R9Calc.OkAsync(await b.Priya.GetAsync($"{PackRecords}/{own}/print"), "Nadia prints her own record");
        Assert.Contains(await SiteNameAsync(fx, b.Org, b.Plant1), R9Calc.S(ownPrint, "facilityName") ?? string.Empty, StringComparison.Ordinal);
        var alpha = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/print"), "control: Priya prints Alpha's record");
        Assert.Contains(await SiteNameAsync(fx, w.Org, w.Plant1), R9Calc.S(alpha, "facilityName") ?? string.Empty, StringComparison.Ordinal);
    }
}
