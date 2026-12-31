using System.Text.RegularExpressions;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Reports;
using Invoicing.Work;
using MigraDoc.DocumentObjectModel.IO;

namespace Invoicing.Tests;

/// <summary>
/// The texts on the page, and that every point docs/invoice-requirements.md says the PDF covers is there. The texts
/// are read from the document before it is drawn: in the file itself they are glyphs of the embedded font.
/// </summary>
public sealed partial class InvoicePdfTests
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    private static string Plain(string text) => Space().Replace(text, " ").Replace('−', '-');

    private static void Has(Invoice invoice, params string[] texts)
    {
        var page = Plain(DdlWriter.WriteToString(InvoicePdf.Compose(invoice)));
        Assert.Equal([], texts.Where(t => !page.Contains(Plain(t), StringComparison.Ordinal)));
    }

    private static void HasNot(Invoice invoice, params string[] texts)
    {
        var page = Plain(DdlWriter.WriteToString(InvoicePdf.Compose(invoice)));
        Assert.Equal([], texts.Where(t => page.Contains(Plain(t), StringComparison.Ordinal)));
    }

    private static InvoiceForm Form(string language) => new()
    {
        Title = "Kevään työt",
        Language = language,
        PaymentTermDays = 14,
        DeliveryStart = new(2027, 1, 1),
        DeliveryDate = new(2027, 1, 31),
        Reference = "PO-77",
        Buyer = new() { Name = "Ostaja Oy", BusinessId = "1234567-8", VatId = "SE556012579001", Address = "Ostajankuja 2\n00200 Helsinki" },
        Rows =
        [
            new() { Name = "Suunnittelu", Quantity = "2,5", Unit = "h", UnitPrice = "100", Discount = "10", VatRate = 25.5m },
            new() { Name = "Ruoka", UnitPrice = "50", VatRate = 13.5m },
            new() { Name = "Rakennustyö", UnitPrice = "200", VatKind = VatKind.ReverseCharge },
            new() { Name = "Tavara", UnitPrice = "300", VatKind = VatKind.EuSupply },
            new() { Name = "Hoito", UnitPrice = "40", VatKind = VatKind.Exempt },
        ],
        ExemptNote = "AVL 34 §",
    };

    [Fact]
    public async Task The_page_has_what_the_law_asks_for_in_Finnish()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SellerAsync();
        var invoice = await app.IssuedAsync(await app.PersonAsync("Ella"), Form("fi"));

        Has(invoice,
            "LASKU", "1001", "10.2.2027", "24.2.2027", "1.1.2027 – 31.1.2027", "PO-77",
            "Seller Ltd", "Myyjänkatu 1", "00100 Helsinki", "7654321-0", "FI76543210",
            "Ostaja Oy", "Ostajankuja 2", "1234567-8", "SE556012579001",
            // Kind, quantity, price without VAT, discount and rate of a row.
            "Suunnittelu", "2,5 h", "100,00 €", "10 %", "25,5 %", "225,00 €",
            // The VAT of each rate, and the total.
            "57,38 €", "13,5 %", "6,75 €", "879,13 €",
            "Käännetty verovelvollisuus", "72 a §", "AVL 34 §",
            "FI21 1234 5600 0007 85", "NDEAFIHH", "10016");
        HasNot(invoice, "ESIMERKKI", "LUONNOS");
    }

    [Fact]
    public async Task The_page_has_the_same_in_English()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SellerAsync();
        var invoice = await app.IssuedAsync(await app.PersonAsync("Ella"), Form("en"));

        Has(invoice,
            "INVOICE", "1001", "Suunnittelu", "2.5 h", "€100.00", "25.5%", "€57.38", "€879.13", "Reverse charge",
            "section 72 a", "AVL 34 §", "Reference number", "10016");
    }

    [Fact]
    public async Task A_seller_outside_the_VAT_register_shows_no_VAT()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SellerAsync(vatRegistered: false);
        var form = Form("fi");
        form.Rows = [new() { Name = "Työ", UnitPrice = "100", VatKind = VatKind.Exempt }];
        form.ExemptNote = null;
        var invoice = await app.IssuedAsync(await app.PersonAsync("Ella"), form);

        Has(invoice, "100,00 €", Localization.Text.Get("fi", "pdf.note_not_registered"));
        HasNot(invoice, "25,5 %", "Verokanta");
    }

    [Fact]
    public async Task A_credit_note_names_the_invoice_it_changes_and_a_draft_says_that_it_is_one()
    {
        await using var app = await TestApp.CreateAsync();
        await app.SellerAsync();
        var ella = await app.PersonAsync("Ella");
        var invoice = await app.IssuedAsync(ella, Form("fi"));
        var credit = await app.GetAsync(ella, await app.Invoices.CreditAsync(ella, invoice.Id, [new(invoice.Rows[0].Id, 25m)], "Väärä hinta", false));
        Has(credit, "HYVITYSLASKU", "1002", "1001", "10.2.2027", "Väärä hinta", "-25,00 €", "-31,38 €");
        HasNot(credit, "Eräpäivä", "FI21 1234 5600 0007 85");

        var draft = await app.GetAsync(ella, await app.Invoices.SaveDraftAsync(ella, null, 0, Form("fi")));
        Has(draft, "LUONNOS");
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(InvoicePdf.Render(draft)), StringComparison.Ordinal);
    }
}
