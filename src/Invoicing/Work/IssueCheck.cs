using Invoicing.Core;
using Invoicing.Domain;

namespace Invoicing.Work;

/// <summary>What an invoice still needs before it can be issued. Each key has a translation "error.{key}".</summary>
public static class IssueCheck
{
    /// <summary>The first day of the VAT rates that is used for an invoice: the day of delivery, or the date of the invoice.</summary>
    public static DateOnly VatDay(Invoice invoice, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return invoice.DeliveryDate ?? today;
    }

    public static List<string> Problems(Invoice invoice, Seller seller, IReadOnlyCollection<VatRate> rates, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(rates);
        var problems = new List<string>();
        void Need(bool ok, string key)
        {
            if (!ok)
            {
                problems.Add(key);
            }
        }

        Need(seller.Name.Length > 0 && seller.Address is not null && seller.BusinessId is not null, "issue_seller");
        Need(seller.Iban is not null, "issue_iban");
        Need(invoice.Buyer.Name.Length > 0 && invoice.Buyer.Address is not null, "issue_buyer");
        Need(invoice.Title.Length > 0, "issue_title");
        Need(invoice.Rows.Count > 0 && invoice.Rows.TrueForAll(r => r.Name.Length > 0), "issue_rows");
        Need(invoice.GrossTotal > 0m, "issue_total");
        var kinds = invoice.Rows.Select(r => r.VatKind).ToHashSet();
        if (!seller.VatRegistered)
        {
            Need(kinds.All(k => k == VatKind.Exempt), "issue_not_registered");
            return problems;
        }
        Need(!invoice.Rows.Exists(r => r is { VatKind: VatKind.Rate, VatRate: null }), "issue_vat_missing");
        var day = VatDay(invoice, today);
        Need(invoice.Rows.TrueForAll(r => r is not { VatKind: VatKind.Rate, VatRate: { } rate } || rates.Any(known => known.Rate == rate && known.IsValidOn(day))), "issue_vat_day");
        Need(!kinds.Contains(VatKind.Exempt) || invoice.ExemptNote is not null, "issue_exempt_note");
        Need(!(kinds.Contains(VatKind.ReverseCharge) || kinds.Contains(VatKind.EuSupply)) || (invoice.Buyer.VatId is not null && seller.VatId is not null), "issue_vat_ids");
        return problems;
    }
}
