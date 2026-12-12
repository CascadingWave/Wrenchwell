using Wrenchwell.Modules.Purchasing;

namespace Wrenchwell.Tests.Unit.Purchasing;

/// <summary>
/// Run 16 R2 (INV-25, spec 3.1, 4.1 rules 3 and 4, 11; RC5, RC7): the pure invoice totals of <c>Wrenchwell.Modules.Purchasing.InvoiceMath</c>
/// (on disk when written: <c>Totals(IEnumerable&lt;(string Kind, decimal AmountUsd)&gt;) -&gt; InvoiceTotals(Goods, Other, Tax, Total)</c>,
/// <c>AmountOnly(decimal, decimal?) -&gt; (Kind, Description, AmountUsd)[]</c>, <c>HasCents(decimal)</c>, <c>MaxAmountUsd</c>). Called directly
/// (the type exists in the working tree; the Purchasing module is a transitive reference through Wrenchwell.Hosting). Goods are goods lines;
/// freight and other lines are "other"; tax lines are tax; total = goods + other + tax, never rounded (a third decimal is refused by the service
/// through HasCents, never rounded away); the amount-only builder makes "Invoice total" and "Tax" (tax only above zero). The refusals of a zero
/// total and of a tax-only invoice are service rules (422, Run16RoundR2RecordInvoiceTests); here the arithmetic they rest on.
/// </summary>
public sealed class Run16InvoiceTotalsTests
{
    [Fact] // INV-25-AC1 / spec 4.1 rule 4: goods 96.00 + 24.00, freight 15.00, other 5.00, tax 9.60 -> goods 120.00, other 20.00, tax 9.60, total 149.60 (F1836)
    public void INV25_GivenMixedLines_WhenTotalled_ThenGoodsOtherTaxAndTotal()
    {
        var t = InvoiceMath.Totals([("goods", 96.00m), ("goods", 24.00m), ("freight", 15.00m), ("other", 5.00m), ("tax", 9.60m)]);
        Assert.Equal((120.00m, 20.00m, 9.60m, 149.60m), (t.Goods, t.Other, t.Tax, t.Total));
        Assert.Equal(t.Goods + t.Other + t.Tax, t.Total);
    }

    [Fact] // spec 3.1: only goods lines count as goods (freight is never goods; tax is never goods)
    public void INV25_GivenFreightAndTaxOnly_WhenTotalled_ThenGoodsZero()
    {
        var t = InvoiceMath.Totals([("freight", 12.50m), ("tax", 1.00m)]);
        Assert.Equal((0m, 12.50m, 1.00m, 13.50m), (t.Goods, t.Other, t.Tax, t.Total));
    }

    [Fact] // spec 4.1 rule 3: no rounding is ever applied: amounts with cents sum exactly (0.01 x 3 = 0.03; 0.10 + 0.20 = 0.30 with decimal, never 0.30000000000000004)
    public void INV25_GivenCents_WhenTotalled_ThenExactNoRounding()
    {
        Assert.Equal(0.03m, InvoiceMath.Totals([("goods", 0.01m), ("goods", 0.01m), ("goods", 0.01m)]).Total);
        Assert.Equal(0.30m, InvoiceMath.Totals([("goods", 0.10m), ("other", 0.20m)]).Total);
        Assert.Equal(1_999_999_999.98m, InvoiceMath.Totals([("goods", InvoiceMath.MaxAmountUsd), ("goods", InvoiceMath.MaxAmountUsd)]).Total);
    }

    [Theory] // spec 4.1 rule 3: two-decimal enforcement: at most 2 decimals passes, a third decimal fails (the service answers 422, never rounds)
    [InlineData("10", true)]
    [InlineData("10.5", true)]
    [InlineData("10.05", true)]
    [InlineData("10.050", true)] // trailing zero: still a two-decimal value
    [InlineData("0.01", true)]
    [InlineData("999999999.99", true)]
    [InlineData("10.005", false)]
    [InlineData("0.001", false)]
    [InlineData("120.0001", false)]
    public void INV25_GivenAmount_WhenCentsChecked_ThenAtMostTwoDecimals(string amount, bool ok)
    {
        Assert.Equal(ok, InvoiceMath.HasCents(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact] // spec 4.1 rule 3: the largest amount is 999,999,999.99 (numeric(14,2))
    public void INV25_GivenMaxAmount_WhenRead_ThenNumeric14_2()
    {
        Assert.Equal(999_999_999.99m, InvoiceMath.MaxAmountUsd);
    }

    [Fact] // spec 4.1: an unknown line kind is refused (never silently counted)
    public void INV25_GivenUnknownKind_WhenTotalled_ThenRefused()
    {
        Assert.ThrowsAny<ArgumentException>(() => InvoiceMath.Totals([("goods", 1m), ("discount", 1m)]));
    }

    [Fact] // spec 4.1 rule 3: an invoice of zero lines totals zero (the service refuses it: "at least one line that is not tax" and "total greater than zero")
    public void INV25_GivenNoLines_WhenTotalled_ThenZero()
    {
        var t = InvoiceMath.Totals([]);
        Assert.Equal((0m, 0m, 0m, 0m), (t.Goods, t.Other, t.Tax, t.Total));
    }

    [Fact] // RC5 / INV-25d-AC1: the amount-only form 120.00 + tax 9.60 -> goods "Invoice total" 120.00 and tax "Tax" 9.60 (total 129.60)
    public void INV25_RC5_GivenAmountAndTax_WhenBuilt_ThenGoodsAndTaxLines()
    {
        var lines = InvoiceMath.AmountOnly(120.00m, 9.60m);
        Assert.Equal([("goods", "Invoice total", 120.00m), ("tax", "Tax", 9.60m)], lines.Select(l => (l.Kind, l.Description, l.AmountUsd)).ToArray());
        Assert.Equal(129.60m, InvoiceMath.Totals(lines.Select(l => (l.Kind, l.AmountUsd))).Total);
    }

    [Theory] // RC5: tax absent or zero -> one goods line only
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("0.00")]
    public void INV25_RC5_GivenNoTax_WhenBuilt_ThenOneGoodsLine(string? tax)
    {
        var lines = InvoiceMath.AmountOnly(50.00m, tax is null ? null : decimal.Parse(tax, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal([("goods", "Invoice total", 50.00m)], lines.Select(l => (l.Kind, l.Description, l.AmountUsd)).ToArray());
    }
}
