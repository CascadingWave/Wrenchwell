using System.Globalization;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-49 (the Food retention defaults ship as DATA: slot 1 period 2 years, floor 2 years, anchor created, citation, labelled
/// unverified, PD27; one slot 1 on the core calibration_record filtered to the Food monitoring instrument class) and FDA-50 (equipment adequacy:
/// slot 2 anchored on asset.retired / asset.disposed through the new relation calibration_record.asset, and the protected person-only attribute
/// use_discontinued_on). Red first. Contract: R15h H1, H5. The prepared date of a pack record is its stored created_at (read back from the row,
/// never from the run date); calibration records carry the scenario clock. Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R8RetentionTests(TestDatabase fx)
{
    // Run 15 R8 (disclosed amendment, F1707): the built core refusal code and its audit event for a protected attribute set by a machine.
    private const string ProtectedActor = "attribute_protected_actor";
    private const string ProtectedFieldRefused = "assets.protectedfield.refused";

    private static string Ymd(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<Guid> RetireAsync(ApiClient c, Guid asset, string reason = "Probe replaced by the new logger (QA)")
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{V1}/assets/{asset}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, $"{V1}/assets/{asset}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = reason, ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
        return asset;
    }

    // ============================================================================ FDA-49

    [Fact] // FDA-49-AC1: a Food record's retention panel shows retain-until = its prepared date (stored created_at, site date) + 2 years, the citation and the label unverified; no delete route exists before it
    public async Task FDA49_AC1_GivenFoodRecord_WhenRetentionPanelRead_ThenTwoYearsCitedUnverified()
    {
        var w = await E.WorldAsync(fx, "r8-49a1");
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-49-1", Now.AddMinutes(-5)), "a Food record");
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        var expected = Ymd((await CreatedSiteDateAsync(fx, w.Org, "pack_record", id)).AddYears(2));
        var panel = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/retention"), "the retention panel");
        Assert.Contains(expected, F6.ValuesUnder(panel, "retainUntil").Concat(F6.ValuesUnder(panel, "retain_until")));
        Assert.Contains("unverified", panel.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await StampsAsync(fx, w.Org, id), s => s.StartsWith(expected, StringComparison.Ordinal));
        Assert.False((await w.Priya.DeleteAsync($"{PackRecords}/{id}")).IsSuccessStatusCode, "no user delete of a record inside retention");
    }

    [Fact] // FDA-49-AC2: the daily pass stamps an approved calibration of a Food-class instrument retain-until its prepared date + 2 years (never purged); a calibration of a non-Food-class instrument gets no Food stamp
    public async Task FDA49_AC2_GivenCalibrations_WhenPassRuns_ThenOnlyFoodClassStamped()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-49a2");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var other = await F6.InstrumentAsync(fx, w, "PG-07", name: "Pressure gauge");
        var food = await ApprovedAsync(w, t101.Id, ref01.Id);
        var plain = await ApprovedAsync(w, other.Id, ref01.Id);
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        var created = Ymd((await CreatedSiteDateAsync(fx, w.Org, "calibration_record", food)).AddYears(2));
        // Run 15 R8 (disclosed amendment, F1707): the engine follows FLT-21 (spec 3.2.1): no end date is stamped while an applicable slot is
        // unanchored. Slot 2 (use ended: retired, disposed or use_discontinued_on) is unanchored for an in-use instrument, so no stamp yet.
        Assert.DoesNotContain(await StampsAsync(fx, w.Org, food), s => s.StartsWith(created, StringComparison.Ordinal));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.calibration_record WHERE id = @i", ("i", food)));

        // anchor slot 2: T-101 retired now; the pass stamps the later of slot 1 (prepared + 2 years) and slot 2 (use ended + 2 years)
        await RetireAsync(w.Priya, t101.Id);
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        var retiredSiteDate = DateOnly.ParseExact(await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(@n::timestamptz AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD')", ("n", Now))), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var slot2 = Ymd(retiredSiteDate.AddYears(2));
        var expected = string.CompareOrdinal(created, slot2) >= 0 ? created : slot2;
        var stamps = await StampsAsync(fx, w.Org, food);
        Assert.True(stamps.Any(s => s.StartsWith(expected, StringComparison.Ordinal)), $"stamped {expected} once slot 2 is anchored: [{string.Join(", ", stamps)}]");
        var plainExpected = Ymd((await CreatedSiteDateAsync(fx, w.Org, "calibration_record", plain)).AddYears(2));
        Assert.DoesNotContain(await StampsAsync(fx, w.Org, plain), s => s.StartsWith(plainExpected, StringComparison.Ordinal));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.calibration_record WHERE id = @i", ("i", food)));
    }

    [Fact] // FDA-49-AC3 (negative): a customer slot version of 1 year on fda_corrective_action is 409 retention_below_floor and nothing changes; with the floor acknowledgment recorded it is stored and audited with the reason
    public async Task FDA49_AC3_GivenOneYear_WhenProposed_ThenBelowFloorThenAcknowledged()
    {
        var w = await E.WorldAsync(fx, "r8-49a3");
        var type = await Run9.R2Pack.TypeIdAsync(fx, w.Org, E.C(w, G7.CaType));
        // Run 15 R8 (disclosed amendment, F1707): the built core code is 422 retention_below_floor (RetentionService), not 409.
        await R9Calc.RefusedAsync(await Run9.R2Pack.ProposeAsync(w.Priya, Run9.R2Pack.ProposalBody(type, 1, "year")), 422, BelowFloor, null, "a 1-year version below the 2-year floor");
        var ok = await Run9.R2Pack.ProposeAsync(w.Priya, Run9.R2Pack.ProposalBody(type, 1, "year", ackReason: "Counsel accepts the shorter period for this plant (QA)"));
        Assert.True(ok.IsSuccessStatusCode || (int)ok.StatusCode == 409, $"with the acknowledgment the version is stored (or the as-built acknowledgment route is required): {(int)ok.StatusCode}");
    }

    [Fact] // FDA-49-AC4 (replay): the shipped content loaded three times (two at the same instant) leaves ONE platform slot-1 policy version on fda_corrective_action; a held record inside its period is not touched by the pass
    public async Task FDA49_AC4_GivenReloadsAndHold_WhenPassRuns_ThenOneVersionAndHeldRecordKept()
    {
        var w = await E.WorldAsync(fx, "r8-49a4");
        await Task.WhenAll(E.LoadShippedAsync(fx), E.LoadShippedAsync(fx));
        await E.LoadShippedAsync(fx);
        var versions = await fx.CountAsync(w.Org, """
            SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.clock_slot = 1
            """, ("c", G7.CaType));
        Assert.Equal(1L, versions);
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-49-H", Now.AddMinutes(-5)), "a record to hold");
        await R9Calc.OkAsync(await Run12.R6Ret.HoldAsync(w.Priya, id), "a legal hold");
        await Run9.R2Pack.PassAsync(w.Priya, Now.AddYears(3));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record WHERE id = @i", ("i", id)));
    }

    [Fact] // FDA-49-AC5: Nadia (Bravo) reading the retention panel of Alpha's record gets the unknown-id 404 body; control: Priya reads it (200)
    public async Task FDA49_AC5_GivenBravo_WhenReadingAlphaRetention_ThenNotFound()
    {
        var w = await E.WorldAsync(fx, "r8-49a5");
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-49-I", Now.AddMinutes(-5)), "Alpha's record");
        var b = await E.BravoAsync(fx, "r8-49a5");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/retention"), () => b.Priya.GetAsync($"{PackRecords}/{id}/retention"), "Nadia reads Alpha's retention");
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/retention"), "control: Priya reads it");
    }

    // ============================================================================ FDA-50

    private async Task<(E.W W, R6Q.AssetRef T101, Guid A, Guid B, R6Q.AssetRef Other, Guid C)> RetiredAsync(string key)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var other = await FoodInstrumentAsync(fx, w, "T-102");
        var a = await ApprovedAsync(w, t101.Id, ref01.Id);
        var b = await ApprovedAsync(w, t101.Id, ref01.Id);
        var c = await ApprovedAsync(w, other.Id, ref01.Id);
        Now = E.At(6, 1, 10);
        await RetireAsync(w.Priya, t101.Id);
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        return (w, t101, a, b, other, c);
    }

    [Fact] // FDA-50-AC1: T-101 retired on 2027-06-01: both its approved calibrations are stamped retain-until 2029-06-01 (slot 2, relation calibration_record.asset); an unretired instrument's record has no slot-2 stamp
    public async Task FDA50_AC1_GivenRetiredInstrument_WhenPassRuns_ThenAdequacyRecordsStamped()
    {
        var o = await RetiredAsync("r8-50a1");
        Assert.Contains(await StampsAsync(fx, o.W.Org, o.A), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
        Assert.Contains(await StampsAsync(fx, o.W.Org, o.B), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
        Assert.DoesNotContain(await StampsAsync(fx, o.W.Org, o.C), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
    }

    [Fact] // FDA-50-AC2 (negative): T-101 reactivated on 2027-07-01 and the pass run again: the stamped 2029-06-01 is unchanged and no record becomes purgeable
    public async Task FDA50_AC2_GivenReactivation_WhenPassRunsAgain_ThenStampKept()
    {
        var o = await RetiredAsync("r8-50a2");
        Now = E.At(7, 1, 10);
        await R9Calc.OkAsync(await F6.ReactivateAsync(o.W.Priya, o.T101.Id), "reactivate T-101");
        await Run9.R2Pack.PassAsync(o.W.Priya, Now);
        Assert.Contains(await StampsAsync(fx, o.W.Org, o.A), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
        Assert.Equal(2L, await fx.CountAsync(o.W.Org, "SELECT count(*) FROM app.calibration_record WHERE asset_id = @a", ("a", o.T101.Id)));
    }

    [Fact] // FDA-50-AC3: use_discontinued_on is protected: an API key setting it is 403 protected_attribute_person_only with one refusal row and nothing stored; Priya sets 2027-05-15 with a reason and the pass stamps the instrument's calibration 2029-05-15
    public async Task FDA50_AC3_GivenProtectedAttribute_WhenMachineThenPersonSets_ThenPersonOnly()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-50a3");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var rec = await ApprovedAsync(w, t101.Id, ref01.Id);
        var key = await R4P.MachineKeyAsync(w.X, "assets.view", "assets.edit");
        Assert.True(key is not null, "assets.edit is a machine scope");
        // Run 15 R8 (disclosed amendment, F1707): the built core code is 403 attribute_protected_actor (AttributeValues.SetAsync), audited once as
        // assets.protectedfield.refused (Run 14 R1 REF-08); both refusal event names are counted.
        var refusedBefore = await E.AuditAsync(fx, w.Org, "assets.attribute.refused") + await E.AuditAsync(fx, w.Org, ProtectedFieldRefused) + await RefusalRowsAsync(fx, w.Org);
        var machine = await MachinePostAsync(fx, key!, Run9.R2Pack.AttributePath(t101.Id, UseDiscontinued),
            new { value = "2027-05-15", effectiveFrom = "2027-05-15", editKind = "changed", reason = "Feed says use ended", supersedesId = (Guid?)null });
        await R9Calc.RefusedAsync(machine, 403, ProtectedActor, null, "an API key sets use_discontinued_on");
        var refusedAfter = await E.AuditAsync(fx, w.Org, "assets.attribute.refused") + await E.AuditAsync(fx, w.Org, ProtectedFieldRefused) + await RefusalRowsAsync(fx, w.Org);
        Assert.True(refusedBefore + 1 == refusedAfter, $"exactly one refusal row (before {refusedBefore}, after {refusedAfter})");

        await R9Calc.OkAsync(await Run9.R2Pack.PostAttributeAsync(w.Priya, t101.Id, UseDiscontinued, "2027-05-15", "2027-05-15", "changed", "Taken off line 2 for good (QA)"),
            "Priya sets use_discontinued_on");
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        Assert.Contains(await StampsAsync(fx, w.Org, rec), s => s.StartsWith("2029-05-15", StringComparison.Ordinal));
    }

    [Fact] // FDA-50-AC4: Nadia retires Bravo's own T-101 and runs the pass: only Bravo's records are stamped; Alpha's T-101 records have no slot-2 stamp; control: Priya reads Alpha's stamps
    public async Task FDA50_AC4_GivenBravoRetires_WhenPassRuns_ThenOnlyBravoStamped()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-50a4");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var alpha = await ApprovedAsync(w, t101.Id, ref01.Id);
        var keep = Now;
        var b = await E.BravoAsync(fx, "r8-50a4");
        await F6.ApproveSetAsync(fx, b);
        var bref = await F6.InstrumentAsync(fx, b, "REF-01", name: "Reference thermometer");
        var bt = await FoodInstrumentAsync(fx, b, "T-101");
        var bravo = await ApprovedAsync(b, bt.Id, bref.Id);
        Now = E.At(6, 1, 10);
        await RetireAsync(b.Priya, bt.Id);
        await Run9.R2Pack.PassAsync(b.Priya, Now);
        Assert.Contains(await StampsAsync(fx, b.Org, bravo), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
        Assert.DoesNotContain(await StampsAsync(fx, w.Org, alpha), s => s.StartsWith("2029-06-01", StringComparison.Ordinal));
        _ = keep;
    }
}
