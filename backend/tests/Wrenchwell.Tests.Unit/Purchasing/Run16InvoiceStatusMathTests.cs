using System.Reflection;
using Wrenchwell.Modules.Purchasing;

namespace Wrenchwell.Tests.Unit.Purchasing;

/// <summary>
/// Run 16 R2 (INV-25b, spec 4.3, 11; RC4; SA-R16-6, F1809): the pure status math of <c>Wrenchwell.Modules.Purchasing.InvoiceMath</c> (on disk
/// when written: <c>ReceivedValue(IEnumerable&lt;(string Kind, string State, decimal Quantity, decimal? UnitPriceUsd)&gt;)</c>,
/// <c>Status(int liveCount, decimal goodsInvoicedUsd, decimal receivedValueUsd)</c>, <c>DifferencePct(decimal differenceUsd, decimal receivedValueUsd)</c>).
/// Received value = accepted RECEIVE lines minus RETURN lines (a return line carries state "returned"), each round(quantity x received price, 2)
/// half away from zero (StockMath.LineCostUsd); held lines and declined lines (kind receive, state returned) are excluded. Status: none without a
/// live invoice, recorded when goods equal the received value to the cent, else differs (no tolerance). No float or double anywhere.
/// </summary>
public sealed class Run16InvoiceStatusMathTests
{
    private static (string, string, decimal, decimal?) Rcv(decimal qty, decimal? price, string state = "accepted") => ("receive", state, qty, price);

    private static (string, string, decimal, decimal?) Ret(decimal qty, decimal? price) => ("return", "returned", qty, price);

    [Fact] // INV-25b-AC1: 10 accepted at 12.00 -> 120.00
    public void INV25b_GivenAcceptedLine_WhenValued_ThenQuantityTimesPrice()
    {
        Assert.Equal(120.00m, InvoiceMath.ReceivedValue([Rcv(10m, 12.00m)]));
    }

    [Fact] // SA-R16-6: accepted 10 at 12.00 minus a return of 2 at 12.00 -> 96.00
    public void INV25b_GivenReturn_WhenValued_ThenSubtracted()
    {
        Assert.Equal(96.00m, InvoiceMath.ReceivedValue([Rcv(10m, 12.00m), Ret(2m, 12.00m)]));
    }

    [Fact] // SA-R16-6: a held line and a declined line (kind receive, state returned) are excluded; only the accepted 10 count
    public void INV25b_GivenHeldAndDeclinedLines_WhenValued_ThenExcluded()
    {
        Assert.Equal(120.00m, InvoiceMath.ReceivedValue([Rcv(10m, 12.00m), Rcv(2m, 12.00m, "held"), Rcv(3m, 12.00m, "returned")]));
    }

    [Fact] // spec 4.3: each line is rounded to the cent half away from zero BEFORE summing (StockMath.LineCostUsd): 3 x 1.3350 = 4.005 -> 4.01; two such lines 8.02 (not round(8.010) = 8.01)
    public void INV25b_GivenFractionalPrices_WhenValued_ThenPerLineHalfAwayRounding()
    {
        Assert.Equal(4.01m, InvoiceMath.ReceivedValue([Rcv(3m, 1.3350m)]));
        Assert.Equal(8.02m, InvoiceMath.ReceivedValue([Rcv(3m, 1.3350m), Rcv(3m, 1.3350m)]));
        Assert.Equal(4.00m, InvoiceMath.ReceivedValue([Rcv(3m, 1.3349m)]));
        Assert.Equal(-4.01m + 8.02m, InvoiceMath.ReceivedValue([Rcv(3m, 1.3350m), Rcv(3m, 1.3350m), Ret(3m, 1.3350m)]));
    }

    [Fact] // spec 4.3: nothing received -> 0.00; an unpriced line counts as zero (never a guess)
    public void INV25b_GivenNothingOrUnpriced_WhenValued_ThenZero()
    {
        Assert.Equal(0m, InvoiceMath.ReceivedValue([]));
        Assert.Equal(0m, InvoiceMath.ReceivedValue([Rcv(5m, null)]));
    }

    [Theory] // INV-25b-AC1 / RC4: none without a live invoice (whatever the amounts); recorded when equal to the cent; differs at 0.01 either way (no tolerance); an invoice ahead of the receipt differs
    [InlineData(0, "0", "0", "none")]
    [InlineData(0, "120.00", "120.00", "none")]
    [InlineData(1, "120.00", "120.00", "recorded")]
    [InlineData(2, "120.00", "120.00", "recorded")]
    [InlineData(1, "120.01", "120.00", "differs")]
    [InlineData(1, "119.99", "120.00", "differs")]
    [InlineData(1, "120.00", "0", "differs")]
    [InlineData(1, "120.00", "72.00", "differs")]
    [InlineData(1, "0", "0", "recorded")]
    public void INV25b_AC1_GivenAmounts_WhenStatusComputed_ThenNoneRecordedOrDiffers(int live, string goods, string received, string expected)
    {
        var g = decimal.Parse(goods, System.Globalization.CultureInfo.InvariantCulture);
        var r = decimal.Parse(received, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, InvoiceMath.Status(live, g, r));
    }

    [Fact] // spec 4.3: differencePct of the received value, 2 dp half away (48.00 of 72.00 -> 66.67; -60 of 120 -> -50.00); null when the received value is 0
    public void INV25b_GivenDifference_WhenPct_ThenOfReceivedOrNull()
    {
        Assert.Equal(66.67m, InvoiceMath.DifferencePct(48.00m, 72.00m));
        Assert.Equal(-50.00m, InvoiceMath.DifferencePct(-60.00m, 120.00m));
        Assert.Equal(0.01m, InvoiceMath.DifferencePct(0.01m, 100.00m));
        Assert.Null(InvoiceMath.DifferencePct(120.00m, 0m));
    }

    [Fact] // spec 11 (no-float): no public member of InvoiceMath takes or returns float or double; InvoiceTotals is decimal throughout
    public void INV25_GivenInvoiceMath_WhenSignaturesScanned_ThenNoFloatOrDouble()
    {
        static bool Floating(Type t)
        {
            var u = Nullable.GetUnderlyingType(t) ?? t;
            if (u == typeof(float) || u == typeof(double) || u == typeof(Half)) return true;
            return u.IsGenericType && u.GetGenericArguments().Any(Floating);
        }

        var methods = typeof(InvoiceMath).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.True(methods.Length >= 5, $"InvoiceMath has its helpers ({methods.Length})");
        foreach (var m in methods)
        {
            Assert.False(Floating(m.ReturnType), $"{m.Name} returns {m.ReturnType}");
            Assert.All(m.GetParameters(), p => Assert.False(Floating(p.ParameterType), $"{m.Name}({p.Name}) is {p.ParameterType}"));
        }

        Assert.All(typeof(InvoiceTotals).GetProperties(), p => Assert.Equal(typeof(decimal), p.PropertyType));
        // planted control: the detector sees a double inside a generic
        Assert.True(Floating(typeof(IEnumerable<(string, double)>)));
    }
}
