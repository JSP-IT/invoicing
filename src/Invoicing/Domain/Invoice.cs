using Invoicing.Core;

namespace Invoicing.Domain;

public enum InvoiceKind
{
    Invoice = 0,
    CreditNote = 1,
}

/// <summary>What is stored. The rest of the states, such as overdue, follow from the payments, the credits and the date.</summary>
public enum InvoiceStatus
{
    Draft = 0,

    /// <summary>Has a number, and does not change any more.</summary>
    Issued = 1,
}

/// <summary>How far an issued invoice has been settled. Kept with every payment and credit, so that lists can be filtered.</summary>
public enum Settlement
{
    Open = 0,
    PartiallyPaid = 1,
    Paid = 2,

    /// <summary>Credited in full.</summary>
    Credited = 3,
}

/// <summary>The state that is shown.</summary>
public enum InvoiceState
{
    Draft,
    Issued,
    PartiallyPaid,
    Overdue,
    Paid,
    Credited,

    /// <summary>A credit note that has been issued.</summary>
    CreditNote,
}

/// <summary>The seller's details on an invoice.</summary>
public sealed class Seller
{
    public string Name { get; set; } = "";

    public string? BusinessId { get; set; }

    public string? VatId { get; set; }

    /// <summary>False for a seller outside the VAT register, whose invoices may not show any VAT.</summary>
    public bool VatRegistered { get; set; } = true;

    public string? Address { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Website { get; set; }

    public string? Iban { get; set; }

    public string? Bic { get; set; }

    /// <summary>A text under the payment details, such as the interest for late payment.</summary>
    public string? Terms { get; set; }

    public Seller Copy() => (Seller)MemberwiseClone();
}

/// <summary>The customer's details on an invoice.</summary>
public sealed class Buyer
{
    public string Name { get; set; } = "";

    public string? CustomerNumber { get; set; }

    public string? BusinessId { get; set; }

    /// <summary>The business ID in capitals without spaces, for finding the customer's invoices.</summary>
    public string? BusinessKey { get; set; }

    public string? VatId { get; set; }

    public string? ContactPerson { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Address { get; set; }

    public string? BillingAddress { get; set; }

    public Buyer Copy() => (Buyer)MemberwiseClone();

    public static string? Key(string? businessId)
    {
        var key = string.Concat((businessId ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return key.Length > 0 ? key : null;
    }
}

/// <summary>
/// An invoice or a credit note. A draft changes freely; an issued one keeps its rows, the seller's and the customer's
/// details, its totals and its PDF, and the database refuses to change them. Amounts of a credit note are negative.
/// </summary>
public sealed class Invoice
{
    public const int NotesMaxLength = 2000;
    public const int MaxRows = 500;

    /// <summary>The only currency of this version.</summary>
    public const string Euro = "EUR";

    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public InvoiceKind Kind { get; set; }

    public InvoiceStatus Status { get; set; }

    /// <summary>What it is about, for the lists and the head of the invoice.</summary>
    public string Title { get; set; } = "";

    /// <summary>The customer's own reference, such as an order number.</summary>
    public string? Reference { get; set; }

    public string? Notes { get; set; }

    /// <summary>The language of the PDF: "fi" or "en".</summary>
    public string Language { get; set; } = "fi";

    public string Currency { get; set; } = Euro;

    public bool PricesIncludeVat { get; set; }

    /// <summary>Why a sale has no VAT, for rows that are exempt.</summary>
    public string? ExemptNote { get; set; }

    /// <summary>The first day of the invoiced period, or null for a single day.</summary>
    public DateOnly? DeliveryStart { get; set; }

    /// <summary>The day of delivery, or the last day of the period. Null when it is the date of the invoice.</summary>
    public DateOnly? DeliveryDate { get; set; }

    public int PaymentTermDays { get; set; } = 14;

    /// <summary>The customer of the register that the details were copied from.</summary>
    public int? CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public Buyer Buyer { get; set; } = new();

    /// <summary>The customer in another app of the suite.</summary>
    public RecordRef BuyerSource { get; set; } = new();

    public RecordRef Project { get; set; } = new();

    /// <summary>The record of another app that sent the draft. It is never typed, so it can be trusted in the forecast.</summary>
    public RecordRef Source { get; set; } = new();

    /// <summary>The invoice that a credit note corrects.</summary>
    public int? CreditsId { get; set; }

    public Invoice? Credits { get; set; }

    public string? CreditReason { get; set; }

    // Set when the invoice is issued.
    public Seller Seller { get; set; } = new();

    /// <summary>The running number, one series for invoices and credit notes. Null for a draft and for example data.</summary>
    public long? Sequence { get; set; }

    /// <summary>The number as it is printed, with the prefix.</summary>
    public string? Number { get; set; }

    public string? ReferenceNumber { get; set; }

    public DateOnly? IssueDate { get; set; }

    public DateOnly? DueDate { get; set; }

    public DateTime? IssuedUtc { get; set; }

    public int? IssuedById { get; set; }

    public string? IssuedByName { get; set; }

    // Kept up to date also for a draft.
    public decimal NetTotal { get; set; }

    public decimal VatTotal { get; set; }

    public decimal GrossTotal { get; set; }

    // Follow the payments and credit notes of an issued invoice.
    public decimal PaidTotal { get; set; }

    /// <summary>What credit notes have taken of the total, as a positive amount.</summary>
    public decimal CreditedTotal { get; set; }

    public Settlement Settlement { get; set; }

    public DateTime CreatedUtc { get; set; }

    public int? CreatedById { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public int Version { get; set; } = 1;

    public bool IsDemo { get; set; }

    public List<InvoiceRow> Rows { get; set; } = [];

    public List<InvoiceVat> Vat { get; set; } = [];

    public List<Payment> Payments { get; set; } = [];

    public bool IsDraft => Status == InvoiceStatus.Draft;

    /// <summary>What the customer still has to pay. Negative when money has to be paid back.</summary>
    public decimal OpenAmount => Kind == InvoiceKind.Invoice && !IsDraft ? GrossTotal - CreditedTotal - PaidTotal : 0m;

    public InvoiceState State(DateOnly today) => this switch
    {
        { IsDraft: true } => InvoiceState.Draft,
        { Kind: InvoiceKind.CreditNote } => InvoiceState.CreditNote,
        { Settlement: Settlement.Credited } => InvoiceState.Credited,
        { Settlement: Settlement.Paid } => InvoiceState.Paid,
        _ when DueDate < today => InvoiceState.Overdue,
        { Settlement: Settlement.PartiallyPaid } => InvoiceState.PartiallyPaid,
        _ => InvoiceState.Issued,
    };

    /// <summary>Works the settlement out again after a payment or a credit.</summary>
    public void Settle() =>
        Settlement = CreditedTotal >= GrossTotal ? Settlement.Credited
            : OpenAmount <= 0m ? Settlement.Paid
            : PaidTotal > 0m ? Settlement.PartiallyPaid : Settlement.Open;
}

public sealed class InvoiceRow
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 2000;
    public const int UnitMaxLength = 30;

    public int Id { get; set; }

    public int InvoiceId { get; set; }

    public int Position { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public decimal Quantity { get; set; } = 1m;

    public string? Unit { get; set; }

    public decimal UnitPrice { get; set; }

    public decimal DiscountPercent { get; set; }

    public VatKind VatKind { get; set; }

    /// <summary>The rate, or null when nobody has chosen it yet or there is no VAT.</summary>
    public decimal? VatRate { get; set; }

    /// <summary>Quantity × price less the discount. Includes VAT when the invoice's prices do.</summary>
    public decimal Amount { get; set; }

    /// <summary>The row in the record that sent the draft, so that it is not invoiced twice by mistake.</summary>
    public string? SourceRowId { get; set; }

    /// <summary>The row that a row of a credit note takes from.</summary>
    public int? CreditsRowId { get; set; }

    public List<HourClaim> Hours { get; set; } = [];

    public RowInput Input => new(Quantity, UnitPrice, DiscountPercent, VatKind, VatRate);
}

/// <summary>The totals of one VAT rate on an issued invoice.</summary>
public sealed class InvoiceVat
{
    public int Id { get; set; }

    public int InvoiceId { get; set; }

    public VatKind Kind { get; set; }

    public decimal? Rate { get; set; }

    public decimal Net { get; set; }

    public decimal Vat { get; set; }

    public VatTotal Total => new(Kind, Rate, Net, Vat);
}

/// <summary>
/// A time entry or a journey of another app on a row. It can be on one live invoice at a time, which a unique index keeps.
/// A deleted draft frees it, and a credit note only when the person chose so.
/// </summary>
public sealed class HourClaim
{
    public int Id { get; set; }

    public int RowId { get; set; }

    public InvoiceRow Row { get; set; } = null!;

    public required string App { get; set; }

    public required string EntryId { get; set; }

    /// <summary>The entry's version when it was taken.</summary>
    public int EntryVersion { get; set; }

    public DateOnly Date { get; set; }

    /// <summary>The length of a time entry. 0 for a journey, whose kilometres are the quantity of its row.</summary>
    public int Minutes { get; set; }

    public DateTime? ReleasedUtc { get; set; }
}

/// <summary>Money received for an invoice, or paid back when negative. A payment is not deleted but marked removed, with who and why.</summary>
public sealed class Payment
{
    public const int NoteMaxLength = 200;

    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public int InvoiceId { get; set; }

    public DateOnly Date { get; set; }

    public decimal Amount { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedUtc { get; set; }

    public int? CreatedById { get; set; }

    public required string CreatedByName { get; set; }

    public DateTime? RemovedUtc { get; set; }

    public string? RemovedByName { get; set; }

    public string? RemovedReason { get; set; }

    public bool IsRemoved => RemovedUtc is not null;
}

/// <summary>The PDF that was made when the invoice was issued, with its SHA-256.</summary>
public sealed class InvoiceFile
{
    public int InvoiceId { get; set; }

    public Invoice Invoice { get; set; } = null!;

    public required byte[] Content { get; set; }

    public required string Sha256 { get; set; }
}

/// <summary>A request that made a draft, so that the same request repeated gives the same draft.</summary>
public sealed class DraftRequest
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public required string Key { get; set; }

    /// <summary>SHA-256 of the request.</summary>
    public required string Fingerprint { get; set; }

    public int InvoiceId { get; set; }

    public Invoice Invoice { get; set; } = null!;
}
