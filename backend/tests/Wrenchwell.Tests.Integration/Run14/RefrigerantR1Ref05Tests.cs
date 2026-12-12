using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-05 (red first, REUSE of the Run 9 PEN-17 effective-dated attributes): the full charge by effective date on the summary, a
/// correction recomputes a stored run and keeps the old one (the R2AttributeTests pattern: ratio_annualized v1 through inputSources, the
/// attribute.recompute job), a blank charge is "unknown" never zero, a back-dated revision must be a correction, batch all or none, replay and
/// concurrency.
/// </summary>
public sealed class RefrigerantR1Ref05Tests(TestDatabase fx)
{
    private const string Why = "Nameplate read on the site visit";

    /// <summary>A history row "value|..." whose value is <paramref name="v"/> (trailing decimal zeros allowed).</summary>
    private static bool Starts(string row, string v) => System.Text.RegularExpressions.Regex.IsMatch(row, "^" + System.Text.RegularExpressions.Regex.Escape(v) + @"(\.0+)?\|");

    private async Task<(W W, Guid A)> ChargedAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(1, 5, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "100", Dy(1, 1), reason: Why);
        Now = At(6, 2, 9);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "120", Dy(6, 1), reason: "Charge re-measured after the coil swap");
        return (w, a);
    }

    private static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid a, string value, string from, string reason, Guid? supersedes) =>
        c.PostAsync(AttrPath(a, FullCharge), new Dictionary<string, object?> { ["value"] = value, ["effectiveFrom"] = from, ["editKind"] = "correction", ["reason"] = reason, ["supersedesId"] = supersedes });

    private Task<Guid> RowIdAsync(W w, Guid a, string from) =>
        fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.attribute_value_history WHERE subject_id = @a AND attribute_code = @k AND effective_from = @f::date ORDER BY recorded_at DESC LIMIT 1",
            ("a", a), ("k", FullCharge), ("f", from)));

    [Fact] // REF-05-AC1: 100 from 1 January and 120 from 1 June: the summary on 15 May shows 100 (effective 1 January, changed) and on 15 June 120; the history lists both in order
    public async Task REF05_AC1_GivenTwoValues_WhenSummaryReadEitherSide_ThenValueInForce()
    {
        var (w, a) = await ChargedAsync("05a1");
        var may = SummaryAttr(await SummaryOkAsync(w.Dana, a, Dy(5, 15)), FullCharge);
        var june = SummaryAttr(await SummaryOkAsync(w.Dana, a, Dy(6, 15)), FullCharge);
        Assert.Equal(100m, decimal.Parse(R9Calc.S(may, "value")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Dy(1, 1), R9Calc.S(may, "effectiveFrom"));
        Assert.Equal("changed", R9Calc.S(may, "editKind"));
        Assert.Equal(120m, decimal.Parse(R9Calc.S(june, "value")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Dy(6, 1), R9Calc.S(june, "effectiveFrom"));
        var history = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(await TextAsync(await HistoryAsync(w.Dana, a, FullCharge))));
        Assert.Equal(2, history.Length);
    }

    [Fact] // REF-05-AC2: a stored ratio_annualized v1 run of 15 May reading the 1 January row; a correction to 90 with a reason: the correction supersedes the 100 row, the job makes a new run superseding the old one (old run readable), the 1 June revision unchanged
    public async Task REF05_AC2_GivenStoredRun_WhenChargeCorrected_ThenRecomputedAndOldKept()
    {
        await R2Pack.EnsureTestPackAsync(fx);
        var w = await WorldAsync(fx, "05a2", At(1, 5, 9));
        await R2Pack.SwitchAsync(w.Dana);
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "100", Dy(1, 1), reason: Why);
        Now = At(5, 15, 10);
        await R9Calc.ApprovedSetAsync(w.X, R9Calc.SetBody(R9Calc.LeakCode, R9Calc.Ratio, 1, R9Calc.LeakParams(), Dy(1, 1)));
        var body = R9Calc.RunBody(R9Calc.Ratio, new Dictionary<string, object?>
        {
            ["quantity_added"] = "6.000", ["charge"] = "100.000", // QA fix after run 1: calculation quantities are text with 3 decimals
            ["period_start"] = Dy(5, 15, -1), ["period_end"] = Dy(5, 15),
        }, At(5, 15, 9), w.Plant1, R9Calc.LeakCode);
        body["subjectKind"] = "asset";
        body["subjectId"] = a;
        body["inputSources"] = new Dictionary<string, object?>
        {
            ["charge"] = new Dictionary<string, object?> { ["kind"] = "attribute", ["subjectKind"] = "asset", ["subjectId"] = a, ["attributeCode"] = FullCharge, ["asOf"] = Dy(5, 15) },
        };
        var run = R9Calc.Id(await R9Calc.RunOkAsync(w.Dana, body, "the 15 May run"));
        Now = At(6, 2, 9);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "120", Dy(6, 1), reason: "Charge re-measured after the coil swap");

        Now = At(6, 3, 9);
        await R9Calc.OkAsync(await CorrectAsync(w.Dana, a, "90", Dy(1, 1), "Nameplate re-read on site visit", null), "the correction");
        await R2Pack.RunQueuedAsync(w.Org, At(6, 3, 10));

        Assert.Single(await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run))));
        await R9Calc.GetRunAsync(w.Dana, run); // the old run stays readable
        var rows = await AttrRowsAsync(fx, w.Org, a, FullCharge);
        Assert.Contains(rows, r => Starts(r, "100"));
        Assert.Contains(rows, r => Starts(r, "90") && r.Contains("|correction|", StringComparison.Ordinal));
        Assert.Contains(rows, r => Starts(r, "120") && r.Contains("|changed|", StringComparison.Ordinal));
        Assert.Equal(120m, decimal.Parse(R9Calc.S(SummaryAttr(await SummaryOkAsync(w.Dana, a, Dy(6, 15)), FullCharge), "value")!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact] // REF-05-AC3: a quick-created appliance with no charge: the summary answers {unknown, null}, the list "unknown"; Tomas's addition stores full_charge_lb NULL with warning full_charge_unknown; 0, -3, "ten pounds" and 12.34567 are 422 value_invalid and store nothing
    public async Task REF05_AC3_GivenBlankCharge_WhenReadPostedAndBadValues_ThenUnknownNeverZero()
    {
        var w = await WorldAsync(fx, "05a3", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-2");
        var tomas = await TomasAsync(fx, w);
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc, c: tomas.Client, location: loc, quick: true);

        Assert.Equal("unknown|null", StateValue(SummaryAttr(await SummaryOkAsync(w.Dana, a), FullCharge)));
        Assert.Equal("unknown|null", StateValue(RowOf(await AppliancesAsync(w.Dana), a)?["fullCharge"]));
        var posted = await PostedAsync(tomas.Client, TxBody(a, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 8)), "Tomas posts an addition");
        Assert.Contains(FullChargeUnknown, Warnings(posted));
        Assert.Equal("null", await TxColumnAsync(fx, w.Org, TxId(posted), "full_charge_lb"));

        foreach (var (v, text) in new[] { ("0", "must be greater than zero"), ("-3", "must be greater than zero"), ("ten pounds", "is not a number"), ("12.34567", "allows 4 decimal places") })
            await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, FullCharge, v, Dy(1, 1)), 422, ValueInvalid, text, $"a charge of {v}");
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, FullCharge));
    }

    [Fact] // REF-05-AC4: changed 110 from 1 March (a later value exists) is 422 pointing to correction; a correction where no row starts is 422 with the exact text; a correction with a 6-character reason is 422 reason_required; nothing written
    public async Task REF05_AC4_GivenLaterValue_WhenBackDatedChangeOrBadCorrection_Then422NothingWritten()
    {
        var (w, a) = await ChargedAsync("05a4");
        Now = At(6, 5, 9);
        var changed = await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, FullCharge, "110", Dy(3, 1)), 422, null, null, "a back-dated changed value");
        Assert.Contains("correction", changed, StringComparison.OrdinalIgnoreCase);
        await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, FullCharge, "110", Dy(3, 1), "correction", "Meter reading reviewed later"), 422, null, NoRowStartsText, "a correction where no row starts");
        await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, FullCharge, "98", Dy(1, 1), "correction", "Re-rd."), 422, ReasonRequired, null, "a 6-character reason");
        Assert.Equal(2, (await AttrRowsAsync(fx, w.Org, a, FullCharge)).Count);
    }

    [Fact] // REF-05-AC5: Dana's batch of charge 135 and method measured from 1 September writes both rows; a bad method rolls the charge back; Tomas 403; Bravo 404
    public async Task REF05_AC5_GivenBatch_WhenAdministerTechnicianAndBravo_ThenAllOrNoneAndRefused()
    {
        var (w, a) = await ChargedAsync("05a5");
        var tomas = await TomasAsync(fx, w);
        var bravo = await BravoAsync(fx, "05a5");
        Now = At(9, 2, 9);
        var bad = BatchBody(Dy(9, 1), "changed", "Retrofit-sized change", (FullCharge, "135"), (ChargeMethod, "by_feel"));
        await R9Calc.RefusedAsync(await BatchAsync(w.Dana, a, bad), 422, null, null, "a bad method value");
        Assert.Equal(2, (await AttrRowsAsync(fx, w.Org, a, FullCharge)).Count);

        var body = BatchBody(Dy(9, 1), "changed", "Retrofit-sized change", (FullCharge, "135"), (ChargeMethod, "measured"));
        Assert.Equal(HttpStatusCode.Forbidden, (await BatchAsync(tomas.Client, a, body)).StatusCode);
        await SameNotFoundAsync(() => BatchAsync(bravo.AdminA, Guid.CreateVersion7(), body), () => BatchAsync(bravo.AdminA, a, body), "Bravo posts the batch");
        await R9Calc.OkAsync(await BatchAsync(w.Dana, a, body), "Dana's batch");
        Assert.Equal(3, (await AttrRowsAsync(fx, w.Org, a, FullCharge)).Count);
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, ChargeMethod));
    }

    [Fact] // REF-05-AC5 NC1/NC2: Dana reads (200); a Bravo administrator writes a Bravo appliance (200)
    public async Task NC2_REF05_AC5_GivenOwnOrg_WhenReadingAndWriting_ThenServed()
    {
        var (w, a) = await ChargedAsync("05a5n");
        await SummaryOkAsync(w.Dana, a); // NC1
        var b = await BravoWorldAsync(fx, "05a5n");
        var (brtu, _) = await EquipmentAsync(fx, b, "RTU-1");
        var ba = await ApplianceAsync(fx, b, "RTU-1 circuit A", brtu);
        await R9Calc.OkAsync(await BatchAsync(b.Dana, ba, BatchBody(Dy(9, 1), "changed", "Retrofit-sized change", (FullCharge, "135"), (ChargeMethod, "measured"))), "NC2");
    }

    [Fact] // REF-05-AC6: two coordinators correcting the 1 January row at once: one wins, the other 409 attribute_already_corrected; five resends of one changed value give one row and four 409 attribute_effective_date_taken; with the audit refused the write rolls back
    public async Task REF05_AC6_GivenRaceReplayAndFailingAudit_WhenWriting_ThenOneRowAndRollback()
    {
        var (w, a) = await ChargedAsync("05a6");
        var c1 = await CoordinatorAsync(fx, w, "CoordA");
        var c2 = await CoordinatorAsync(fx, w, "CoordB");
        var head = await RowIdAsync(w, a, Dy(1, 1));
        var both = await Task.WhenAll(CorrectAsync(c1.Client, a, "95", Dy(1, 1), "Nameplate re-read by the first coordinator", head),
            CorrectAsync(c2.Client, a, "96", Dy(1, 1), "Nameplate re-read by the second coordinator", head));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadyCorrected, null, "the second correction");

        Now = At(7, 1, 9); // QA fix after run 1: a value from today (not back-dated), so a resend meets the one-value-per-date rule (409), not the back-dated refusal (422)
        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++) answers.Add(await SetAttrAsync(w.Dana, a, FullCharge, "125", Dy(7, 1)));
        Assert.Equal(1, answers.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(4, answers.Count(r => (int)r.StatusCode == 409));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge), r => Starts(r, "125"));

        Now = At(8, 2, 9);
        var count = (await AttrRowsAsync(fx, w.Org, a, FullCharge)).Count;
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, AttrChanged, () => SetAttrAsync(w.Dana, a, FullCharge, "126", Dy(8, 1)));
        Assert.False(res.IsSuccessStatusCode, $"the write fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(count, (await AttrRowsAsync(fx, w.Org, a, FullCharge)).Count);
    }
}
