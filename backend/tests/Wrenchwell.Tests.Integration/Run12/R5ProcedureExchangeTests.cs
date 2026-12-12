using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-43 outside personnel - the procedure exchange record (Functional Spec Safety R5 2.3, 3.5, 5; Addendum S16,
/// S27; PEN-25 sign-only accounts, PEN-33 read accounts; F509). Slot 1 by Dev (pack_records.sign), slot 2 by a sign-only account bound to
/// procedure_exchange slot 2 with an expiry; the close (acknowledged) needs both slots (close_requires slots_signed [1, 2]); the work order is
/// never touched. Contract: R12LockoutSupport.cs L4, L6, L8. Isolation (SAF-43-AC5) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5ProcedureExchangeTests(TestDatabase fx)
{
    private sealed record Ex(W W, Guid Wo, Guid Exchange);

    private async Task<Ex> ExchangeAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await OrderAsync(fx, w, w.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var made = await R12Rec.CreatedAsync(await CreateExchangeAsync(w.Dev.Client, ExchangeBody(wo)), "Dev records the exchange");
        return new Ex(w, wo, R9Calc.Id(made));
    }

    /// <summary>Sam Reyes, a sign-only account bound to procedure_exchange slot 2, expiring 2027-03-12.</summary>
    private async Task<R2Pack.Person> SamAsync(W w) =>
        (await R3Sig.SignOnlyPersonAsync(fx, w.X, "Sam", Chi(2027, 3, 12, 17), ExchangeType, 2)).P;

    // ============================================================================ AC1

    [Fact] // SAF-43-AC1: Dev records the exchange (both bool fields true) and signs slot 1; Sam signs slot 2 at 09:05: both signatures with names and times; the record closes to acknowledged with records.packrecord.closed; WO-1060 unchanged
    public async Task SAF43_AC1_GivenBothSlots_WhenSignedAndClosed_ThenAcknowledged()
    {
        var w0 = await WorldAsync(fx, "43ac1");
        var sam = await SamAsync(w0);
        var wo = await OrderAsync(fx, w0, w0.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await CreateExchangeAsync(w0.Dev.Client, ExchangeBody(wo)), "Dev records the exchange"));
        Assert.Equal(1L, await CreatedAuditAsync(fx, w0.Org, ex, ExchangeType));
        Assert.Contains(await R12Insp.LinkRowsAsync(fx, w0.Org, ex), l => l.StartsWith($"work_order|{wo}|", StringComparison.Ordinal));

        await R3Sig.SignOkAsync(fx, w0.Dev, ex, 1, what: "Dev signs slot 1");
        // Developer set-up fix (R5 build): a sign-only person reaches and signs only a record with the slot assigned to them (PEN-25, Run 9
        // R3SignOnlyTests pattern); the assignment was missing, so Sam's signature answered the unknown-id 404 before the step under test. A
        // sign-only signer signs with both components (PEN-25, R3SignOnlyTests F.Both); the password alone was refused signature_factor_required
        await R3Sig.AssignAsync(w0.X.AdminA, ex, 2, sam.Id);
        Now = Mar8(9, 5);
        await R3Sig.SignOkAsync(fx, sam, ex, 2, R3Sig.F.Both, what: "Sam signs slot 2");
        var view = await R9Calc.OkAsync(await GetExchangeAsync(w0.Dev.Client, ex), "GET the exchange");
        var text = view.ToJsonString();
        Assert.Contains(w0.Dev.Name, text, StringComparison.Ordinal);
        Assert.Contains(sam.Name, text, StringComparison.Ordinal);
        Assert.Equal(2L, await R3Sig.SigCountAsync(fx, w0.Org, ex));

        await R9Calc.OkAsync(await CloseAsync(w0.Dev.Client, ex, "acknowledged"), "Dev closes the exchange");
        Assert.Equal("acknowledged", await RecordStatusAsync(fx, w0.Org, ex));
        Assert.Equal(1L, await R12Insp.AuditNamingAsync(fx, w0.Org, PackClosed, ex));
        Assert.Equal("approved", await WoStatusAsync(fx, w0.Org, wo));
    }

    // ============================================================================ AC2

    [Fact] // SAF-43-AC2: a PEN-33 external read account for Sam signing slot 2 is 403 with the existing refusal ("You are not expected to sign this slot."); no signature
    public async Task SAF43_AC2_GivenReadAccount_WhenSigning_Then403()
    {
        var e = await ExchangeAsync("43ac2");
        var role = await R4P.RoleAsync(e.W.X, "pack_records.view");
        // Developer set-up fix (R5 build): the account ends within the organization's external-account lifetime (14 days after 2027-03-08 is
        // 2027-03-22; 2027-03-31 was refused 422 external_account_lifetime_exceeded before the signing under test)
        var (_, reader) = await R4P.ExternalPersonAsync(fx, e.W.X, "SamR", role, [e.W.Site], [ExchangeType], "2027-03-01", "2027-03-31", "2027-03-22");
        await R3Sig.SignOkAsync(fx, e.W.Dev, e.Exchange, 1, what: "Dev signs slot 1");
        Now = Mar8(9, 5);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, reader, e.Exchange, 2), 403, null, "You do not have permission to do this.", "the read account signs");
        // Run 12 R5 (disclosed amendment, F852): the read account is refused earlier, by the route permission filter (no pack_records.sign), with the generic 403 text; the refusal itself (403, no signature) is kept.
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.W.Org, e.Exchange, 2));
    }

    // ============================================================================ AC3

    [Fact] // SAF-43-AC3: only slot 1 signed: acknowledged is 409 close_requirements_open "Slot 2 (contractor acknowledged) is not signed."; the record stays open
    public async Task SAF43_AC3_GivenOnlySlotOne_WhenClosing_Then409()
    {
        var e = await ExchangeAsync("43ac3");
        await R3Sig.SignOkAsync(fx, e.W.Dev, e.Exchange, 1, what: "Dev signs slot 1");
        await R9Calc.RefusedAsync(await CloseAsync(e.W.Dev.Client, e.Exchange, "acknowledged"), 409, CloseOpen, "Slot 2 (contractor acknowledged) is not signed.", "close with slot 1 only");
        Assert.Equal("open", await RecordStatusAsync(fx, e.W.Org, e.Exchange));
    }

    // ============================================================================ AC4

    [Fact] // SAF-43-AC4: Sam's account expired 2027-03-12 (the expiry job ran); on 2027-03-13 his signature is refused; no signature and no signature audit row
    public async Task SAF43_AC4_GivenExpiredSignOnlyAccount_WhenSigning_ThenRefusedNothingWritten()
    {
        var w = await WorldAsync(fx, "43ac4");
        var sam = await SamAsync(w);
        var wo = await OrderAsync(fx, w, w.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await CreateExchangeAsync(w.Dev.Client, ExchangeBody(wo)), "Dev records the exchange"));
        await R3Sig.SignOkAsync(fx, w.Dev, ex, 1, what: "Dev signs slot 1");
        await R3Sig.ExpiryJobAsync(w.Org, Chi(2027, 3, 13, 9));
        Now = Chi(2027, 3, 13, 9, 5);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var res = await R3Sig.SignAsync(fx, sam, ex, 2);
        Assert.False(res.IsSuccessStatusCode, $"an expired sign-only account signs: {(int)res.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, ex, 2));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(R3Sig.Signed + "|", StringComparison.Ordinal));
    }

    // ============================================================================ AC6

    [Fact] // SAF-43-AC6: a create with X-Client-Operation-Id 0192f0aa-4300-7000-8000-000000000001 twice: one record, one records.packrecord.created (procedure_exchange), the replay the same record; with the create audit refused no record exists
    public async Task SAF43_AC6_GivenReplayOrAuditFailure_WhenCreated_ThenOneRecordOrNone()
    {
        var w = await WorldAsync(fx, "43ac6");
        var wo = await OrderAsync(fx, w, w.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, PackCreated, () => CreateExchangeAsync(w.Dev.Client, ExchangeBody(wo)));
        Assert.False(failed.IsSuccessStatusCode, "the create fails with its audit row");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org, ExchangeType));

        const string op = "0192f0aa-4300-7000-8000-000000000001";
        var first = await CreateExchangeAsync(w.Dev.Client, ExchangeBody(wo), op);
        var again = await CreateExchangeAsync(w.Dev.Client, ExchangeBody(wo), op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)again.StatusCode);
        var ex = R9Calc.Id(await R9Calc.OkAsync(first, "first"));
        Assert.Equal(ex, R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await RecordCountAsync(fx, w.Org, ExchangeType));
        Assert.Equal(1L, await CreatedAuditAsync(fx, w.Org, ex, ExchangeType));
    }

    [Theory] // spec 2.3: field boundaries - procedures_covered 2 characters, contractor_company 1 character, an unknown exchange kind: 422 fields_invalid, no record
    [InlineData("procedures_covered", "ab")]
    [InlineData("contractor_company", "D")]
    [InlineData("exchange_kind", "welding")]
    public async Task SAF43_GivenInvalidField_WhenCreated_Then422(string field, string value)
    {
        var w = await WorldAsync(fx, "43f" + field[..4]);
        var wo = await OrderAsync(fx, w, w.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var body = field == "exchange_kind" ? ExchangeBody(wo, value) : ExchangeBody(wo, change: f => f[field] = value);
        await R9Calc.RefusedAsync(await CreateExchangeAsync(w.Dev.Client, body), 422, FieldsInvalid, null, $"{field} = {value}");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org, ExchangeType));
    }

    [Theory] // S27 / F502: a non-person actor creating an exchange is refused person-only with one refusal row
    [InlineData(ActorKind.Ai, "ai", "ai")]
    [InlineData(ActorKind.User, "import_batch", "user")]
    public async Task S27_GivenNonPerson_WhenCreatingExchange_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var w = await WorldAsync(fx, "43np" + source[..2]);
        var wo = await OrderAsync(fx, w, w.Press4, "WO-1060 Delta Electric panel work");
        Now = Mar8(8, 30);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, kind == ActorKind.User ? w.Dev.Id : Guid.CreateVersion7(), source, "ProcedureExchangeService", "CreateAsync", ExchangeBody(wo));
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} creates an exchange: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " creates an exchange");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org, ExchangeType));
    }
}
