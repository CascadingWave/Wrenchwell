using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>Invoice totals by kind (spec 3.1, 4.1 rule 4): goods, other (freight and other lines) and tax; total = goods + other + tax.</summary>
public sealed record InvoiceTotals(decimal Goods, decimal Other, decimal Tax, decimal Total);

/// <summary>
/// Run 16 R2 (INV-25, INV-25b): the pure arithmetic of a light vendor invoice. Decimal only; amounts carry at most two decimals and are never
/// rounded (a third decimal is refused by the caller); the received value uses the ledger's line rounding (StockMath.LineCostUsd, 2 dp half away).
/// Information only: nothing here posts, matches or pays.
/// </summary>
public static class InvoiceMath
{
    /// <summary>The largest invoice amount (numeric(14,2)).</summary>
    public const decimal MaxAmountUsd = 999_999_999.99m;

    /// <summary>True when the amount has at most two decimals (no silent rounding).</summary>
    public static bool HasCents(decimal amount) => decimal.Round(amount, 2) == amount;

    public static InvoiceTotals Totals(IEnumerable<(string Kind, decimal AmountUsd)> lines)
    {
        decimal goods = 0m, other = 0m, tax = 0m;
        foreach (var (kind, amount) in lines)
        {
            switch (kind)
            {
                case InvoiceStates.KindGoods: goods += amount; break;
                case InvoiceStates.KindTax: tax += amount; break;
                case InvoiceStates.KindFreight or InvoiceStates.KindOther: other += amount; break;
                default: throw new ArgumentOutOfRangeException(nameof(lines), kind, "Unknown invoice line kind.");
            }
        }

        return new InvoiceTotals(goods, other, tax, goods + other + tax);
    }

    /// <summary>
    /// The amount-only form (RC5): one goods line "Invoice total" and, when tax is above zero, one tax line "Tax".
    /// </summary>
    public static IReadOnlyList<(string Kind, string Description, decimal AmountUsd)> AmountOnly(decimal amountUsd, decimal? taxUsd)
    {
        var lines = new List<(string, string, decimal)> { (InvoiceStates.KindGoods, "Invoice total", amountUsd) };
        if (taxUsd is > 0m) lines.Add((InvoiceStates.KindTax, "Tax", taxUsd.Value));
        return lines;
    }

    /// <summary>
    /// The received value of an order (spec 4.3, SA-R16-6, F1809): accepted RECEIVE lines minus RETURN lines, each round(quantity x received unit
    /// price, 2) half away; held lines and declined lines (kind receive, state returned) are excluded; an unpriced line counts as zero.
    /// </summary>
    public static decimal ReceivedValue(IEnumerable<(string Kind, string State, decimal Quantity, decimal? UnitPriceUsd)> receiptLines)
    {
        var value = 0m;
        foreach (var (kind, state, quantity, price) in receiptLines)
        {
            if (price is not { } p) continue;
            if (kind == ReceiptLineStates.KindReceive && state == ReceiptLineStates.Accepted) value += StockMath.LineCostUsd(quantity, p);
            else if (kind == ReceiptLineStates.KindReturn) value -= StockMath.LineCostUsd(quantity, p);
        }

        return value;
    }

    /// <summary>none without a live invoice; recorded when goods invoiced equals the received value to the cent; otherwise differs (no tolerance, RC4).</summary>
    public static string Status(int liveCount, decimal goodsInvoicedUsd, decimal receivedValueUsd) =>
        liveCount == 0 ? InvoiceStatuses.None : goodsInvoicedUsd == receivedValueUsd ? InvoiceStatuses.Recorded : InvoiceStatuses.Differs;

    /// <summary>The difference as a percentage of the received value (2 dp half away); null when the received value is zero.</summary>
    public static decimal? DifferencePct(decimal differenceUsd, decimal receivedValueUsd) =>
        receivedValueUsd == 0m ? null : StockMath.RoundHalfAway(differenceUsd / receivedValueUsd * 100m, 2);
}
