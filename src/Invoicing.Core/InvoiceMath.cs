namespace Invoicing.Core;

/// <summary>How a row is taxed.</summary>
public enum VatKind
{
    /// <summary>The seller pays the VAT, by the rate of the row.</summary>
    Rate = 0,

    /// <summary>A sale without VAT. The invoice tells why.</summary>
    Exempt = 1,

    /// <summary>The buyer is liable for the VAT ("käännetty verovelvollisuus").</summary>
    ReverseCharge = 2,

    /// <summary>Goods sold to a business in another EU country ("yhteisömyynti").</summary>
    EuSupply = 3,
}

/// <summary>What the calculation needs of a row. A rate of null is one that nobody has chosen yet: no VAT is counted for it.</summary>
public sealed record RowInput(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, VatKind VatKind, decimal? VatRate);

/// <summary>The amounts of one VAT rate, or of one kind of sale without VAT.</summary>
public sealed record VatTotal(VatKind Kind, decimal? Rate, decimal Net, decimal Vat)
{
    public decimal Gross => Net + Vat;
}

/// <summary>The amounts of an invoice. A row's amount includes VAT when the prices do.</summary>
public sealed record InvoiceTotals(IReadOnlyList<decimal> Rows, IReadOnlyList<VatTotal> Vat)
{
    public decimal Net => Vat.Sum(v => v.Net);

    public decimal VatAmount => Vat.Sum(v => v.Vat);

    public decimal Gross => Vat.Sum(v => v.Gross);
}

/// <summary>
/// The amounts of an invoice, with <see cref="decimal"/> arithmetic: a row is rounded to cents, and VAT is counted once
/// per rate on the sum of its rows and rounded once.
/// </summary>
public static class InvoiceMath
{
    /// <summary>Quantity × unit price, rounded, less the discount, rounded.</summary>
    public static decimal RowAmount(RowInput row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var amount = Money.Round(row.Quantity * row.UnitPrice);
        return amount - Money.Round(amount * row.DiscountPercent / 100m);
    }

    public static InvoiceTotals Calculate(IReadOnlyList<RowInput> rows, bool pricesIncludeVat)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var amounts = rows.Select(RowAmount).ToList();
        return new(amounts, Group(rows.Zip(amounts, (r, a) => (r.VatKind, r.VatRate, a)), pricesIncludeVat));
    }

    /// <summary>The totals of row amounts by VAT rate, the highest rate first and the sales without VAT last.</summary>
    public static IReadOnlyList<VatTotal> Group(IEnumerable<(VatKind Kind, decimal? Rate, decimal Amount)> rows, bool pricesIncludeVat) =>
    [
        .. rows.GroupBy(r => (r.Kind, Rate: r.Kind == VatKind.Rate ? r.Rate : null))
            .OrderBy(g => g.Key.Kind).ThenByDescending(g => g.Key.Rate)
            .Select(g => Of(g.Key.Kind, g.Key.Rate, g.Sum(r => r.Amount), pricesIncludeVat)),
    ];

    /// <summary>A price without VAT, for showing the unit price of an invoice whose prices include VAT.</summary>
    public static decimal WithoutVat(decimal price, decimal? rate) =>
        rate is { } r ? decimal.Round(price * 100m / (100m + r), 4, MidpointRounding.AwayFromZero) : price;

    /// <summary>A price of a list changed to the other way of giving prices, to four decimals.</summary>
    public static decimal WithVat(decimal price, decimal rate) => decimal.Round(price * (100m + rate) / 100m, 4, MidpointRounding.AwayFromZero);

    private static VatTotal Of(VatKind kind, decimal? rate, decimal sum, bool pricesIncludeVat)
    {
        if (kind != VatKind.Rate || rate is not { } percent)
        {
            return new(kind, null, sum, 0m);
        }
        if (!pricesIncludeVat)
        {
            return new(kind, percent, sum, Money.Round(sum * percent / 100m));
        }
        var vat = Money.Round(sum * percent / (100m + percent));
        return new(kind, percent, sum - vat, vat);
    }
}
