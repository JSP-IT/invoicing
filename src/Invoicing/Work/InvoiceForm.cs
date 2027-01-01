using System.Globalization;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Suite;

namespace Invoicing.Work;

/// <summary>A draft as a person edits it. Numbers are texts, with a comma or a dot.</summary>
public sealed class InvoiceForm
{
    public string Title { get; set; } = "";

    public string? Reference { get; set; }

    public string? Notes { get; set; }

    public string Language { get; set; } = "fi";

    public bool PricesIncludeVat { get; set; }

    public string? ExemptNote { get; set; }

    public DateOnly? DeliveryStart { get; set; }

    public DateOnly? DeliveryDate { get; set; }

    public int PaymentTermDays { get; set; } = 14;

    /// <summary>The customer of the register that the details are from, or null for one that is only on this invoice.</summary>
    public int? CustomerId { get; set; }

    public Buyer Buyer { get; set; } = new();

    public RecordRef BuyerSource { get; set; } = new();

    public RecordRef Project { get; set; } = new();

    public List<RowForm> Rows { get; set; } = [];

    /// <summary>Fills in the customer's details. A customer's own payment term replaces the one on the form.</summary>
    public void Take(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        CustomerId = customer.Id;
        BuyerSource = customer.Source.Copy();
        PaymentTermDays = customer.PaymentTermDays ?? PaymentTermDays;
        Buyer = new()
        {
            Name = customer.Name,
            CustomerNumber = customer.CustomerNumber,
            BusinessId = customer.BusinessId,
            VatId = customer.VatId,
            ContactPerson = customer.ContactPerson,
            Email = customer.BillingEmail ?? customer.Email,
            Phone = customer.Phone,
            Address = customer.Address,
            BillingAddress = customer.BillingAddress,
        };
    }

    /// <summary>
    /// Takes the details that the other app has of the customer now, and its record, which is another one after a merge. The
    /// payment term is this invoice's own, and the customer of the register is not touched.
    /// </summary>
    public void Take(DirectoryCustomer now)
    {
        ArgumentNullException.ThrowIfNull(now);
        Buyer = BuyerDetails.Current(Buyer, now);
        BuyerSource = new() { App = now.App, Id = now.Id, Title = now.Name, Url = now.Url };
    }

    public static InvoiceForm Of(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return new()
        {
            Title = invoice.Title,
            Reference = invoice.Reference,
            Notes = invoice.Notes,
            Language = invoice.Language,
            PricesIncludeVat = invoice.PricesIncludeVat,
            ExemptNote = invoice.ExemptNote,
            DeliveryStart = invoice.DeliveryStart,
            DeliveryDate = invoice.DeliveryDate,
            PaymentTermDays = invoice.PaymentTermDays,
            CustomerId = invoice.CustomerId,
            Buyer = invoice.Buyer.Copy(),
            BuyerSource = invoice.BuyerSource.Copy(),
            Project = invoice.Project.Copy(),
            Rows = [.. invoice.Rows.OrderBy(r => r.Position).Select(RowForm.Of)],
        };
    }
}

public sealed class RowForm
{
    /// <summary>The saved row, or null for a new one.</summary>
    public int? Id { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public string Quantity { get; set; } = "1";

    public string? Unit { get; set; }

    public string UnitPrice { get; set; } = "0";

    public string Discount { get; set; } = "0";

    public VatKind VatKind { get; set; }

    public decimal? VatRate { get; set; }

    /// <summary>The time entries of a new row, or how many a saved row has.</summary>
    public List<HourClaim> Hours { get; set; } = [];

    public bool FromSource { get; set; }

    /// <summary>The numbers of the row, or null when one of them is not a number.</summary>
    public RowInput? Read() =>
        Input.TryNumber(Quantity, 4, out var quantity) && Input.TryNumber(UnitPrice, 4, out var price) && Input.TryNumber(Discount, 4, out var discount)
            && discount is >= 0m and <= 100m && VatRate is not (< 0m or > 100m) && Fits(quantity, price)
            ? new(quantity, price, discount, VatKind, VatKind == VatKind.Rate ? VatRate : null) : null;

    public static RowForm Of(InvoiceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new()
        {
            Id = row.Id,
            Name = row.Name,
            Description = row.Description,
            Quantity = Text(row.Quantity),
            Unit = row.Unit,
            UnitPrice = Text(row.UnitPrice),
            Discount = Text(row.DiscountPercent),
            VatKind = row.VatKind,
            VatRate = row.VatRate,
            Hours = row.Hours,
            FromSource = row.SourceRowId is not null,
        };
    }

    /// <summary>A number for an input, by the language of the page and without extra zeros.</summary>
    public static string Text(decimal value) => value.ToString("0.####", CultureInfo.CurrentCulture);

    /// <summary>An amount for an input, always with cents.</summary>
    public static string Cents(decimal value) => value.ToString("0.00", CultureInfo.CurrentCulture);

    /// <summary>Whether the product stays inside the largest amount. The factors are inside it already.</summary>
    public static bool Fits(decimal quantity, decimal price) => Math.Abs(quantity * price) <= Money.Max;
}
