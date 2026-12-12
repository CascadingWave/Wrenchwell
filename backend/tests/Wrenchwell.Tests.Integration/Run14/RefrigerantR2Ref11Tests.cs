using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-11 (red first, PARTIAL): a contractor's service on app.refrigerant_transaction (source contractor, contractor_company, the
/// technician as performedByName, R1's late rule), the append-only documentation addendum app.refrigerant_transaction_addendum (six fields,
/// supersedes_id, derived "documentation complete"), POST /refrigerant/transactions/{id}/documentation, and the daily reminder job.
/// QA seam P8 (this class): GET /refrigerant/transactions/{id} gains documentation {state pending|complete|not_applicable, head{...}, history[]}.
/// </summary>
public sealed class RefrigerantR2Ref11Tests(TestDatabase fx)
{
    // QA fix after r2_int1: the view carries documentationState (documentation_pending | documentation_complete, null for own rows); P8 adapted
    private static string? DocState(JsonObject view) =>
        (R9Calc.S(view, "documentationState") ?? R9Calc.S(view["documentation"], "state"))?.Replace("documentation_", string.Empty, StringComparison.Ordinal);

    private async Task<(LW L, Guid Tx, Guid Doc)> ContractorRowAsync(string key, Guid? workOrder = null)
    {
        var l = await LeakWorldAsync(fx, key);
        var d = D(58);
        var body = Contractor(AddBody(l.A, l.Type, "6.0000", T(d, 9)));
        body["workOrderId"] = workOrder;
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body), "the contractor row"));
        return (l, tx, await DocumentAsync(fx, l.W, l.A));
    }

    [Fact] // REF-11-AC1: posted 19 days late with the reason: service_date the work day, late_entry true, recorded_at the DB clock (a client value ignored), source contractor with the company; the documentation addendum is the head and the row shows complete
    public async Task REF11_AC1_GivenContractorPaperLate_WhenPostedAndDocumented_ThenWorkDateLateAndComplete()
    {
        var l = await LeakWorldAsync(fx, "11a1");
        var work = D(58);
        Now = T(work.AddDays(19), 10);
        var body = Contractor(AddBody(l.A, l.Type, "6.0000", T(work, 9), lateReason: "Contractor paper arrived 20 March"));
        var fake = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        body["recordedAt"] = Iso(fake);
        var tx = TxId(await R12Rec.CreatedAsync(await PostAsync(l.Dana, body), "the late contractor addition"));
        Assert.Equal(Ds(work), await TxColumnAsync(fx, l.Org, tx, "service_date"));
        Assert.Equal("true", await TxColumnAsync(fx, l.Org, tx, "late_entry"));
        Assert.Equal("Contractor paper arrived 20 March", await TxColumnAsync(fx, l.Org, tx, "late_reason"));
        Assert.Equal("contractor", await TxColumnAsync(fx, l.Org, tx, "source"));
        Assert.Equal("Northwind Refrigeration", await TxColumnAsync(fx, l.Org, tx, "contractor_company"));
        Assert.Equal("Eli Vance", await TxColumnAsync(fx, l.Org, tx, "performer_name"));
        var recorded = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT recorded_at FROM app.refrigerant_transaction WHERE id = @t", ("t", tx)));
        R12Rec.IsDbClock(new DateTimeOffset(DateTime.SpecifyKind(recorded, DateTimeKind.Utc)), await R12Rec.DbNowAsync(fx), fake, "recorded_at");

        var doc = await DocumentAsync(fx, l.W, l.A);
        await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(doc, Ds(work.AddDays(19)))), "the documentation");
        Assert.Equal(1L, await AddendaAsync(fx, l.Org, tx));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Documented, tx));
        Assert.Equal("complete", DocState(await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "GET the documented row")));
    }

    [Fact] // REF-11-AC2: an addendum without receivedOn is 422 naming receivedOn with no row and the row stays "pending" (never complete); with all six fields the head is complete
    public async Task REF11_AC2_GivenMissingField_WhenDocumented_Then422ThenComplete()
    {
        var (l, tx, doc) = await ContractorRowAsync("11a2");
        Assert.Equal("pending", DocState(await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "before any documentation")));
        var errors = await F13.ErrorsAsync(await DocAsync(l.Dana, tx, DocBody(doc, null)), "documentation without receivedOn");
        Assert.True(errors.ContainsKey("receivedOn"), "the 422 names receivedOn: " + string.Join(", ", errors.Keys));
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, tx));
        Assert.Equal("pending", DocState(await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "after the refused documentation")));
        await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(70)))), "all six fields");
        Assert.Equal("complete", DocState(await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "after the documentation")));
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Contains("ck_refrigerant_transaction_addendum_doc", await Sql.RowsAsync(owner, "SELECT conname FROM pg_constraint WHERE conrelid = 'app.refrigerant_transaction_addendum'::regclass"));
    }

    [Fact] // REF-11-AC3: 20 days back without a late reason is 422 occurrence_late_reason_required; a contractor row without the technician is 422 on performedByName (and without the company on contractorCompany); nothing written; a direct insert of late_entry true with no reason is refused
    public async Task REF11_AC3_GivenLateWithoutReasonOrContractorWithoutIdentity_WhenPosted_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "11a3");
        var work = D(58);
        Now = T(work.AddDays(20), 10);
        await R9Calc.RefusedAsync(await PostAsync(l.Dana, Contractor(AddBody(l.A, l.Type, "6.0000", T(work, 9)))), 422, LateReasonRequired, null, "late without a reason");
        var noTech = await F13.ErrorsAsync(await PostAtAsync(l.Dana, Contractor(AddBody(l.A, l.Type, "6.0000", T(work.AddDays(20), 9)), tech: null)), "contractor without technician");
        Assert.True(noTech.ContainsKey("performedByName"), "the 422 names performedByName: " + string.Join(", ", noTech.Keys));
        var noCompany = await F13.ErrorsAsync(await PostAtAsync(l.Dana, Contractor(AddBody(l.A, l.Type, "6.0000", T(work.AddDays(20), 9)), company: null)), "contractor without company");
        Assert.True(noCompany.ContainsKey("contractorCompany"), "the 422 names contractorCompany: " + string.Join(", ", noCompany.Keys));
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));

        var ok = TxId(await AddOkAsync(l, work.AddDays(20), "1.0000"));
        var copy = await R9Calc.RowCopyAsync(fx, l.Org, "refrigerant_transaction", o => { o["late_entry"] = true; o["late_reason"] = null; o["operation_key"] = null; }, "id = @t", ("t", ok));
        var insert = await R9Calc.InsertCopySqlAsync(fx, "refrigerant_transaction");
        var ex = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, insert, ("j", copy)));
        Assert.True(ex is not null, "a direct insert of late_entry true with no reason is refused by the CHECK");
    }

    [Fact] // REF-11-AC4: N = 14: the job on day 13 sends nothing, on day 14 sends one notification (dedupe per row) and one refrigerant.contractor.reminded, day 15 nothing more; after the documentation nothing; at a site with N = 0 nothing
    public async Task REF11_AC4_GivenClosedOrderWithoutPaper_WhenDailyJobRuns_ThenOneReminderOnce()
    {
        var l = await LeakWorldAsync(fx, "11a4", alsoPlant2: true);
        await SettingOkAsync(l.W, l.W.Plant1, DocDaysKey, 14, B);
        await SettingOkAsync(l.W, l.W.Plant2, DocDaysKey, 0, B);
        var closed = D(58);
        var wo = await OrderAsync(fx, l.W.X, l.W.Plant1, "Walk-in leak repair by contractor");
        var body = Contractor(AddBody(l.A, l.Type, "6.0000", T(closed, 9)));
        body["workOrderId"] = wo;
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body), "the contractor row on the order"));
        await CloseOrderAtAsync(fx, wo, T(closed, 16));
        var off = await LeakApplianceAsync(fx, l.W, "RTU-9 circuit 1", site: l.W.Plant2);
        var wo2 = await OrderAsync(fx, l.W.X, l.W.Plant2, "Rooftop contractor visit");
        var body2 = Contractor(AddBody(off, l.Type, "2.0000", T(closed, 9)));
        body2["workOrderId"] = wo2;
        await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body2), "the contractor row at the N = 0 site");
        await CloseOrderAtAsync(fx, wo2, T(closed, 16));

        Now = T(closed.AddDays(13), 7);
        await ReminderAsync(l.Org);
        Assert.Equal(0L, await NotificationsOfAsync(fx, l.Org, "refrigerant_contractor_documentation_overdue"));
        Now = T(closed.AddDays(14), 7);
        await ReminderAsync(l.Org);
        Now = T(closed.AddDays(15), 7);
        await ReminderAsync(l.Org);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Reminded, tx));
        var sent = await NotificationsOfAsync(fx, l.Org, "refrigerant_contractor_documentation_overdue");
        Assert.True(sent >= 1, "the overdue notification is sent");
        await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(await DocumentAsync(fx, l.W, l.A), Ds(closed.AddDays(16)))), "the documentation arrives");
        Now = T(closed.AddDays(17), 7);
        await ReminderAsync(l.Org);
        Assert.Equal(sent, await NotificationsOfAsync(fx, l.Org, "refrigerant_contractor_documentation_overdue"));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, Reminded)); // the N = 0 site's row is never reminded
    }

    [Fact] // REF-11-AC5: the documentation request with one key five times writes one addendum and one documented row (repeats 200, same id); two corrections naming the same supersedesId at once: one 201, one 409, both earlier rows visible
    public async Task REF11_AC5_GivenReplayAndRacingCorrections_WhenDocumented_ThenOneAndOneWinner()
    {
        var (l, tx, doc) = await ContractorRowAsync("11a5");
        var op = Guid.NewGuid().ToString();
        var first = await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(70))), op), "K1");
        for (var i = 0; i < 4; i++)
        {
            var again = await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(70))), op);
            Is(again, HttpStatusCode.OK, "a K1 replay");
            Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        }

        Assert.Equal(1L, await AddendaAsync(fx, l.Org, tx));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Documented, tx));
        var leo = await LeoAsync(fx, l.W);
        var race = await Task.WhenAll(DocAsync(l.Dana, tx, DocBody(doc, Ds(D(71)), certNo: "123457", supersedes: R9Calc.Id(first))),
            DocAsync(leo.Client, tx, DocBody(doc, Ds(D(71)), certNo: "123458", supersedes: R9Calc.Id(first))));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], race.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        Assert.Equal(2L, await AddendaAsync(fx, l.Org, tx));
    }

    [Fact] // REF-11-AC6: Bravo's administrator and Lena (out of site) get the unknown-id 404 on documentation and read; a Bravo document id is 404; nothing written
    public async Task REF11_AC6_GivenOtherOrgAndOutOfSite_WhenDocumentingOrReading_ThenSame404()
    {
        var (l, tx, doc) = await ContractorRowAsync("11a6");
        var bravo = await BravoWorldAsync(fx, "11a6");
        foreach (var (c, who) in new[] { (bravo.Dana, "Bravo"), (l.W.Lena, "Lena out of site") })
        {
            await SameNotFoundAsync(() => DocAsync(c, Guid.CreateVersion7(), DocBody(doc, Ds(D(70)))), () => DocAsync(c, tx, DocBody(doc, Ds(D(70)))), $"{who} documents");
            await SameNotFoundAsync(() => TxGetAsync(c, Guid.CreateVersion7()), () => TxGetAsync(c, tx), $"{who} reads");
        }

        var (beq, _) = await EquipmentAsync(fx, bravo, "BRTU");
        var bdoc = await DocumentAsync(fx, bravo, beq);
        await SameNotFoundAsync(() => DocAsync(l.Dana, tx, DocBody(Guid.CreateVersion7(), Ds(D(70)))), () => DocAsync(l.Dana, tx, DocBody(bdoc, Ds(D(70)))), "a Bravo document id");
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, tx));
    }

    [Fact] // REF-11-AC6 NC1/NC2: Dana reads the contractor row (200) and documents it (201)
    public async Task NC2_REF11_AC6_GivenOwnRow_WhenReadAndDocumented_ThenServed()
    {
        var (l, tx, doc) = await ContractorRowAsync("11a6n");
        await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "NC1");
        Is(await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(70)))), HttpStatusCode.Created, "NC2");
    }

    [Fact] // REF-11-AC7: documentation of an own-service row is 422 not_a_contractor_row; an import actor is 403 regulated_action_person_only with one records.regulatedaction.refused; an API key likewise; nothing written
    public async Task REF11_AC7_GivenOwnRowAndNonPersons_WhenDocumented_ThenRefused()
    {
        var (l, tx, doc) = await ContractorRowAsync("11a7");
        var own = TxId(await AddOkAsync(l, D(60), "1.0000"));
        await R9Calc.RefusedAsync(await DocAsync(l.Dana, own, DocBody(doc, Ds(D(70)))), 422, NotContractorRow, null, "an own-service row");
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var import = await R12Rec.InvokeAsync(l.Org, ActorKind.SystemJob, Guid.CreateVersion7(), "import_batch", "ContractorDocumentationService", "RecordAsync", DocBody(doc, Ds(D(70))), ids: [tx]);
        Assert.True(Is403(import, PersonOnly), "an import actor is refused person-only: " + R12Rec.Show(import));
        Assert.Equal(1, (await R12Rec.AuditSinceAsync(fx, l.Org, seq)).Count(r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal)));
        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create");
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, DocPath(tx), DocBody(doc, Ds(D(70)))), 403, PersonOnly, null, "an API key documents");
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, tx));
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, own));
    }

    [Fact] // RS audit (spec 9): with refrigerant.transaction.documented refused the documentation write rolls back (no addendum without its audit row)
    public async Task REF11_AC5_GivenFailingAudit_WhenDocumented_ThenRolledBack()
    {
        var (l, tx, doc) = await ContractorRowAsync("11fa");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, Documented, () => DocAsync(l.Dana, tx, DocBody(doc, Ds(D(70)))));
        Assert.False(res.IsSuccessStatusCode, $"the documentation fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await AddendaAsync(fx, l.Org, tx));
    }
}
