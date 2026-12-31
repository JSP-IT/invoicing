namespace Invoicing.Core;

/// <summary>A row of the invoice that is credited: its amount, what earlier credit notes took of it, and what this one takes.</summary>
public sealed record CreditRow(VatKind VatKind, decimal? VatRate, decimal Amount, decimal AlreadyCredited, decimal Credit)
{
    public decimal Remaining => Amount - AlreadyCredited;
}

/// <summary>Why a credit is not possible.</summary>
public enum CreditProblem
{
    None,

    /// <summary>Nothing would be credited.</summary>
    Empty,

    /// <summary>A row or a VAT rate would be credited more than is left of it.</summary>
    TooLarge,
}

/// <summary>
/// Credits of an invoice. A row is credited by amount, and never more than is left of it. The VAT of a rate is counted
/// from its credited rows, but when nothing is left of the rate, it is exactly what is left of the VAT: cents never
/// remain from rounding.
/// </summary>
public static class CreditMath
{
    /// <summary>
    /// The totals of the credit, as positive amounts by VAT rate. <paramref name="original"/> and
    /// <paramref name="credited"/> are the totals of the invoice and of its earlier credit notes, also positive.
    /// </summary>
    public static (CreditProblem Problem, IReadOnlyList<VatTotal> Totals) Calculate(IReadOnlyList<CreditRow> rows, IReadOnlyList<VatTotal> original,
        IReadOnlyList<VatTotal> credited, bool pricesIncludeVat)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(credited);
        if (rows.All(r => r.Credit == 0m))
        {
            return (CreditProblem.Empty, []);
        }
        // A discount row is negative, and so is what may be credited of it.
        if (rows.Any(r => Exceeds(r.Credit, r.Remaining)))
        {
            return (CreditProblem.TooLarge, []);
        }
        var totals = new List<VatTotal>();
        foreach (var group in original)
        {
            var own = rows.Where(r => r.VatKind == group.Kind && (group.Kind != VatKind.Rate || r.VatRate == group.Rate)).ToList();
            if (own.TrueForAll(r => r.Credit == 0m))
            {
                continue;
            }
            var before = credited.Where(c => c.Kind == group.Kind && c.Rate == group.Rate).ToList();
            var left = new VatTotal(group.Kind, group.Rate, group.Net - before.Sum(b => b.Net), group.Vat - before.Sum(b => b.Vat));
            var total = own.TrueForAll(r => r.Credit == r.Remaining) ? left
                : InvoiceMath.Group(own.Select(r => (r.VatKind, r.VatRate, r.Credit)), pricesIncludeVat)[0];
            if (pricesIncludeVat ? Exceeds(total.Gross, left.Gross) : Exceeds(total.Net, left.Net))
            {
                return (CreditProblem.TooLarge, []);
            }
            totals.Add(Fit(total, left, pricesIncludeVat));
        }
        return totals.Sum(t => t.Gross) > 0m ? (CreditProblem.None, totals) : (CreditProblem.Empty, []);
    }

    /// <summary>Whether the credit is more than what is left, or of the other sign.</summary>
    private static bool Exceeds(decimal credit, decimal left) => left >= 0m ? credit < 0m || credit > left : credit > 0m || credit < left;

    private static decimal AtMost(decimal amount, decimal left) => left >= 0m ? Math.Min(amount, left) : Math.Max(amount, left);

    /// <summary>Moves a cent of rounding, so that neither the net nor the VAT is more than what is left.</summary>
    private static VatTotal Fit(VatTotal total, VatTotal left, bool pricesIncludeVat)
    {
        var vat = AtMost(total.Vat, left.Vat);
        if (!pricesIncludeVat)
        {
            return total with { Vat = vat };
        }
        // The sum is what the person credits, so the cent goes to the other part of it.
        var net = AtMost(total.Gross - vat, left.Net);
        return total with { Net = net, Vat = total.Gross - net };
    }
}
