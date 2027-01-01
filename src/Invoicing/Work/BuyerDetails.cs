using Invoicing.Domain;
using Invoicing.Suite;

namespace Invoicing.Work;

/// <summary>A detail that is not the same any more: the key of its name, and what the draft and the other app have. Before is empty when the draft has none.</summary>
public sealed record BuyerChange(string Label, string Before, string Now);

/// <summary>
/// Compares the customer's details on a draft with those that the other app has now. Only what an invoice keeps of the
/// customer is compared. A detail that is empty or missing in the other app is not a difference, and the draft keeps its own.
/// </summary>
public static class BuyerDetails
{
    private static readonly (string Label, Func<Buyer, string?> Of, Action<Buyer, string> Set, Func<DirectoryCustomer, string?> Now)[] Details =
    [
        ("customer.name", b => b.Name, (b, v) => b.Name = v, c => c.Name),
        ("customer.business_id", b => b.BusinessId, (b, v) => b.BusinessId = v, c => c.BusinessId),
        ("customer.number", b => b.CustomerNumber, (b, v) => b.CustomerNumber = v, c => c.CustomerNumber),
        ("customer.address", b => b.Address, (b, v) => b.Address = v, c => c.Address),
        // Without one of its own the address is the billing address too.
        ("customer.billing_address", b => string.IsNullOrWhiteSpace(b.BillingAddress) ? b.Address : b.BillingAddress, (b, v) => b.BillingAddress = v, c => c.BillingAddress),
        ("customer.contact", b => b.ContactPerson, (b, v) => b.ContactPerson = v, c => c.ContactPerson),
        // An invoice has one address, and the one for invoices comes first, as when a customer is taken from the register.
        ("customer.email", b => b.Email, (b, v) => b.Email = v, c => string.IsNullOrEmpty(c.BillingEmail) ? c.Email : c.BillingEmail),
        ("customer.phone", b => b.Phone, (b, v) => b.Phone = v, c => c.Phone),
    ];

    public static IReadOnlyList<BuyerChange> Changes(Buyer buyer, DirectoryCustomer now)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        ArgumentNullException.ThrowIfNull(now);
        return [.. Details.Select(d => new BuyerChange(d.Label, Plain(d.Of(buyer)), Plain(d.Now(now)))).Where(c => c.Now.Length > 0 && c.Now != c.Before)];
    }

    /// <summary>The details with the current ones on top. What the other app does not have stays.</summary>
    public static Buyer Current(Buyer buyer, DirectoryCustomer now)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        ArgumentNullException.ThrowIfNull(now);
        var current = buyer.Copy();
        // A billing address that only repeats the address follows it to the new one.
        DropRepeated(current);
        foreach (var detail in Details)
        {
            if (Plain(detail.Now(now)) is { Length: > 0 } value)
            {
                detail.Set(current, value);
            }
        }
        DropRepeated(current);
        return current;
    }

    private static void DropRepeated(Buyer buyer) => buyer.BillingAddress = Plain(buyer.BillingAddress) == Plain(buyer.Address) ? null : buyer.BillingAddress;

    /// <summary>Spaces and line breaks at the ends, and the way of writing a line break, are not a difference. The same as is done to what another app gives.</summary>
    private static string Plain(string? text) => SuiteCalls.Lines(text ?? "");
}
