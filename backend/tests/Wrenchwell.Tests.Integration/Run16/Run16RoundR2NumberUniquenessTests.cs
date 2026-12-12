using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25-AC3 (spec 4.1 rule 5, 9.2; partial unique index uq_vendor_invoice_number): the vendor invoice number is unique per vendor
/// (the PO's vendor), case-insensitive after trim, among RECORDED invoices of any purchase order of that vendor in the organization: a duplicate
/// is 409 invoice_number_taken whose body names the number only (never the id or order of the first invoice); the same number for another
/// vendor or another organization is accepted; a voided number is free again; two clerks sending the same number at once get one 201 and one
/// 409. Red until the round exists.
/// </summary>
public sealed class Run16RoundR2NumberUniquenessTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-number");

    [Fact] // INV-25-AC3: "NS-88412" on PO-1 then " ns-88412 " (case and spaces) on PO-2 of the same vendor is 409 invoice_number_taken; the body names neither the first invoice's id nor its order; nothing stored on PO-2
    public async Task INV25_AC3_GivenRecordedNumber_WhenSameVendorCaseAndSpaces_Then409NamingNumberOnly()
    {
        var x = await XAsync();
        var first = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var second = await PoChainAsync(fx, x, 2m, 10.00m, vendor: first.Vendor);
        var number = Number("NS");
        var inv = await RecordIdAsync(x.Admin, first.Po, number, 40.00m);

        var dup = await RefusedAsync(await RecordAsync(x.Admin, second.Po, GoodsBody(" " + number.ToLowerInvariant() + "  ", 20.00m)), 409, "invoice_number_taken", "same vendor, case and spaces");
        var text = dup.ToJsonString();
        Assert.DoesNotContain(inv.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(first.Po.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await PoNumberAsync(fx, x.Org, first.Po), text, StringComparison.Ordinal);
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, second.Po));
        // the same PO is the same vendor too
        await RefusedAsync(await RecordAsync(x.Admin, first.Po, GoodsBody(number, 1.00m)), 409, "invoice_number_taken", "same PO");
    }

    [Fact] // INV-25-AC3: the same number on a PO of ANOTHER vendor of the same organization is accepted
    public async Task INV25_AC3_GivenRecordedNumber_WhenAnotherVendor_ThenAccepted()
    {
        var x = await XAsync();
        var first = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var otherVendor = await PoChainAsync(fx, x, 2m, 10.00m); // a fresh vendor
        Assert.NotEqual(first.Vendor, otherVendor.Vendor);
        var number = Number("NS");
        await RecordIdAsync(x.Admin, first.Po, number, 40.00m);
        await RecordOkAsync(x.Admin, otherVendor.Po, GoodsBody(number, 20.00m));
    }

    [Fact] // INV-25-AC3 / spec 8: another organization records the same number (its own vendor and PO) and is accepted: the uniqueness never crosses organizations
    public async Task INV25_AC3_GivenRecordedNumber_WhenAnotherOrganization_ThenAccepted()
    {
        var x = await XAsync();
        var beta = await CtxAsync(fx, "r16-r2-number-beta");
        var a = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var b = await ReceivedPoAsync(fx, beta, 4m, 10.00m, 4m);
        var number = Number("NS");
        await RecordIdAsync(x.Admin, a.Po, number, 40.00m);
        await RecordOkAsync(beta.Admin, b.Po, GoodsBody(number, 40.00m));
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, a.Po));
        Assert.Equal(1L, await InvoiceCountAsync(fx, beta.Org, b.Po));
    }

    [Fact] // INV-25c-AC1 / RC3: after the void, the same number (another case) is free again for the corrected invoice of the same vendor
    public async Task INV25c_GivenVoidedNumber_WhenRecordedAgain_ThenAccepted()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var number = Number("NS");
        var inv = await RecordIdAsync(x.Admin, chain.Po, number, 45.00m);
        await RefusedAsync(await RecordAsync(x.Admin, chain.Po, GoodsBody(number, 40.00m)), 409, "invoice_number_taken", "before the void");

        await VoidOkAsync(x.Admin, chain.Po, inv, "Wrong amount; vendor re-issued (QA)");
        var again = await RecordOkAsync(x.Admin, chain.Po, GoodsBody(number.ToLowerInvariant(), 40.00m));
        Assert.NotEqual(inv, Id(again));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor_invoice WHERE purchase_order_id = @p AND state = 'recorded'", ("p", chain.Po)));
        Assert.Equal(2L, await InvoiceCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-25-AC3 / spec 9.2: two clerks send "NS-90001" for the same vendor at once (two POs): exactly one 201 and one 409 invoice_number_taken; one recorded row with that number
    public async Task INV25_AC3_GivenTwoClerks_WhenSameNumberAtOnce_ThenOne201AndOne409()
    {
        var x = await XAsync();
        var a = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var b = await PoChainAsync(fx, x, 2m, 10.00m, vendor: a.Vendor);
        var number = Number("NS90001");

        var results = await Task.WhenAll(RecordAsync(x.Admin, a.Po, GoodsBody(number, 40.00m)), RecordAsync(x.Admin2, b.Po, GoodsBody(number, 20.00m)));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        var loser = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        await RefusedAsync(loser, 409, "invoice_number_taken", "the second clerk");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor_invoice WHERE vendor_id = @v AND invoice_number_key = lower(@n)", ("v", a.Vendor), ("n", number)));
    }
}
