using System.Security.Cryptography;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Localization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using Text = Invoicing.Localization.Text;

namespace Invoicing.Reports;

/// <summary>
/// The invoice or credit note as a PDF, in Finnish or English, with the font in the file. docs/invoice-requirements.md
/// tells which mark of the VAT Act is where. The library cannot make a tagged PDF, and the app does not claim one.
/// </summary>
public static class InvoicePdf
{
    private static readonly Color Ink = new(0x22, 0x26, 0x2e);
    private static readonly Color Muted = new(0x5b, 0x62, 0x6e);
    private static readonly Color Rule = new(0xd5, 0xd9, 0xe0);
    private static readonly Color Stripe = new(0xf5, 0xf6, 0xf8);
    private static readonly Color Accent = new(0x0f, 0x76, 0x6e);
    private static readonly Color Alert = new(0xb9, 0x1c, 0x1c);

    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public static byte[] Render(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        LatoFontResolver.EnsureRegistered();
        var renderer = new PdfDocumentRenderer { Document = Compose(invoice) };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return output.ToArray();
    }

    /// <summary>What is written on the page, before it is drawn: the tests read the texts from here.</summary>
    internal static Document Compose(Invoice invoice)
    {
        var language = invoice.Language;
        string Pdf(string key, params object?[] args) => args.Length == 0 ? Text.Get(language, "pdf." + key) : Text.Format(language, "pdf." + key, args);
        var credit = invoice.Kind == InvoiceKind.CreditNote;

        var doc = new Document();
        doc.Info.Title = $"{Pdf(credit ? "credit_note" : "invoice")} {invoice.Number}".TrimEnd();
        doc.Info.Subject = invoice.Title;
        doc.Info.Author = invoice.Seller.Name;
        DefineStyles(doc);
        var section = doc.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromMillimeter(16);
        section.PageSetup.BottomMargin = Unit.FromMillimeter(26);
        section.PageSetup.LeftMargin = Unit.FromMillimeter(20);
        section.PageSetup.RightMargin = Unit.FromMillimeter(20);
        section.PageSetup.FooterDistance = Unit.FromMillimeter(9);

        AddFooter(section, invoice, Pdf);
        if (invoice.IsDemo || invoice.Number is null)
        {
            var warning = section.AddParagraph(Pdf(invoice.IsDemo ? "example" : "draft"));
            warning.Format.Font.Bold = true;
            warning.Format.Font.Color = Alert;
            warning.Format.Alignment = ParagraphAlignment.Center;
            warning.Format.SpaceAfter = Unit.FromMillimeter(4);
        }
        AddHeader(section, invoice, Pdf);
        var title = section.AddParagraph(invoice.Title, "Heading");
        title.Format.SpaceBefore = Unit.FromMillimeter(7);
        if (invoice.Notes is { } notes)
        {
            AddLines(section.AddParagraph(), notes);
            section.LastParagraph!.Format.SpaceAfter = Unit.FromMillimeter(3);
        }
        if (credit)
        {
            section.AddParagraph(Pdf("credits", invoice.Credits?.Number, invoice.Credits?.IssueDate is { } day ? Formats.Date(day, language) : ""));
            section.AddParagraph(Pdf("credit_reason", invoice.CreditReason)).Format.SpaceAfter = Unit.FromMillimeter(3);
        }
        AddRows(section, invoice, Pdf);
        AddTotals(section, invoice, Pdf);
        AddTaxNotes(section, invoice, Pdf);
        if (!credit)
        {
            AddPayment(section, invoice, Pdf);
        }
        return doc;
    }

    private static void DefineStyles(Document doc)
    {
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = LatoFontResolver.FamilyName;
        normal.Font.Size = 9.5;
        normal.Font.Color = Ink;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.12;

        var heading = doc.Styles.AddStyle("Heading", StyleNames.Normal);
        heading.Font.Size = 12.5;
        heading.Font.Bold = true;
        heading.ParagraphFormat.SpaceAfter = Unit.FromMillimeter(2.5);

        var label = doc.Styles.AddStyle("Label", StyleNames.Normal);
        label.Font.Size = 8;
        label.Font.Bold = true;
        label.Font.Color = Muted;

        var small = doc.Styles.AddStyle("Small", StyleNames.Normal);
        small.Font.Size = 8;
        small.Font.Color = Muted;
    }

    /// <summary>The seller, the customer, and the facts of the invoice beside them.</summary>
    private static void AddHeader(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        var language = invoice.Language;
        var seller = invoice.Seller;
        var table = section.AddTable();
        table.AddColumn(Unit.FromMillimeter(88));
        table.AddColumn(Unit.FromMillimeter(82));
        var top = table.AddRow();
        var name = top.Cells[0].AddParagraph(seller.Name);
        name.Format.Font.Size = 14;
        name.Format.Font.Bold = true;
        name.Format.Font.Color = Accent;
        var kind = top.Cells[1].AddParagraph(t(invoice.Kind == InvoiceKind.CreditNote ? "credit_note" : "invoice", []).ToUpper(Text.Culture(language)));
        kind.Format.Font.Size = 17;
        kind.Format.Font.Bold = true;
        kind.Format.Font.Color = Accent;
        kind.Format.SpaceAfter = Unit.FromMillimeter(2);

        var row = table.AddRow();
        AddLines(row.Cells[0], seller.Address);
        AddFact(row.Cells[0], t("business_id", []), seller.BusinessId);
        AddFact(row.Cells[0], t("vat_id", []), seller.VatId);

        var to = row.Cells[0].AddParagraph(t("to", []));
        to.Style = "Label";
        to.Format.SpaceBefore = Unit.FromMillimeter(9);
        var buyer = invoice.Buyer;
        row.Cells[0].AddParagraph().AddFormattedText(buyer.Name, TextFormat.Bold);
        AddLines(row.Cells[0], buyer.ContactPerson, buyer.Address);
        AddFact(row.Cells[0], t("business_id", []), buyer.BusinessId);
        AddFact(row.Cells[0], t("vat_id", []), buyer.VatId);
        if (buyer.BillingAddress is { } billing)
        {
            var send = row.Cells[0].AddParagraph(t("billing_address", []));
            send.Style = "Label";
            send.Format.SpaceBefore = Unit.FromMillimeter(2);
            AddLines(row.Cells[0], billing);
        }

        var facts = row.Cells[1].Elements.AddTable();
        facts.LeftPadding = 0;
        facts.AddColumn(Unit.FromMillimeter(34));
        facts.AddColumn(Unit.FromMillimeter(46));
        void Fact(string key, string? value, bool strong = false)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }
            var line = facts.AddRow();
            line.TopPadding = Unit.FromMillimeter(0.4);
            var label = line.Cells[0].AddParagraph(t(key, []));
            label.Format.Font.Color = Muted;
            var text = line.Cells[1].AddParagraph(value);
            text.Format.Font.Bold = strong;
        }

        Fact("number", invoice.Number ?? "–", strong: true);
        Fact("date", invoice.IssueDate is { } issued ? Formats.Date(issued, language) : null);
        Fact(invoice.DeliveryStart is null ? "delivery_date" : "delivery_period", (invoice.DeliveryStart, invoice.DeliveryDate) switch
        {
            ({ } from, { } until) => $"{Formats.Date(from, language)} – {Formats.Date(until, language)}",
            (null, { } single) => Formats.Date(single, language),
            // The law asks for the day only when it is not the date of the invoice.
            _ => null,
        });
        if (invoice.Kind == InvoiceKind.Invoice)
        {
            Fact("due_date", invoice.DueDate is { } due ? Formats.Date(due, language) : null, strong: true);
            Fact("term", t("term_days", [invoice.PaymentTermDays]));
        }
        Fact("customer_number", buyer.CustomerNumber);
        Fact("your_reference", invoice.Reference);
    }

    private static void AddRows(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        var language = invoice.Language;
        var rows = invoice.Rows.OrderBy(r => r.Position).ToList();
        var discount = rows.Exists(r => r.DiscountPercent != 0m);
        var vat = invoice.Seller.VatRegistered;
        var gross = invoice.PricesIncludeVat && vat;
        var columns = new List<(string Header, double Mm, bool Right, Func<InvoiceRow, string> Value)>
        {
            (t("quantity", []), 24, true, r => $"{Formats.Number(r.Quantity, language)} {r.Unit}".Trim()),
            // The price without VAT is always there, because the law asks for it.
            (t(vat ? "unit_price_net" : "unit_price", []), 24, true, r => Formats.Price(gross && r.VatKind == VatKind.Rate ? InvoiceMath.WithoutVat(r.UnitPrice, r.VatRate) : r.UnitPrice, language)),
        };
        if (gross)
        {
            columns.Add((t("unit_price_gross", []), 22, true, r => Formats.Price(r.UnitPrice, language)));
        }
        if (discount)
        {
            columns.Add((t("discount", []), 15, true, r => r.DiscountPercent == 0m ? "" : Formats.Percent(r.DiscountPercent, language)));
        }
        if (vat)
        {
            columns.Add((t("vat", []), 17, true, r => r.VatKind switch
            {
                VatKind.Rate => r.VatRate is { } rate ? Formats.Percent(rate, language) : "–",
                VatKind.ReverseCharge => t("short_reverse", []),
                VatKind.EuSupply => t("short_eu", []),
                _ => t("short_exempt", []),
            }));
        }
        columns.Add((t(!vat ? "amount" : gross ? "amount_gross" : "amount_net", []), 27, true, r => Formats.Money(r.Amount, language)));

        var table = section.AddTable();
        // From edge to edge: otherwise the padding is outside the margins.
        table.Rows.LeftIndent = 0;
        table.LeftPadding = Unit.FromMillimeter(1.2);
        table.RightPadding = Unit.FromMillimeter(1.2);
        table.TopPadding = Unit.FromMillimeter(1.3);
        table.BottomPadding = Unit.FromMillimeter(1.3);
        table.AddColumn(Unit.FromMillimeter(170 - columns.Sum(c => c.Mm)));
        foreach (var column in columns)
        {
            table.AddColumn(Unit.FromMillimeter(column.Mm)).Format.Alignment = ParagraphAlignment.Right;
        }
        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Shading.Color = Accent;
        header.Format.Font.Bold = true;
        header.Format.Font.Color = Colors.White;
        header.Format.Font.Size = 8;
        header.VerticalAlignment = VerticalAlignment.Bottom;
        header.Cells[0].AddParagraph(t("description", []));
        for (var i = 0; i < columns.Count; i++)
        {
            header.Cells[i + 1].AddParagraph(columns[i].Header);
        }
        foreach (var row in rows)
        {
            var line = table.AddRow();
            if (row.Position % 2 == 0)
            {
                line.Shading.Color = Stripe;
            }
            line.Cells[0].AddParagraph(row.Name);
            if (row.Description is { } description)
            {
                var more = line.Cells[0].AddParagraph();
                more.Style = "Small";
                AddLines(more, description);
            }
            for (var i = 0; i < columns.Count; i++)
            {
                line.Cells[i + 1].AddParagraph(columns[i].Value(row));
            }
        }
        table.SetEdge(0, table.Rows.Count - 1, table.Columns.Count, 1, Edge.Bottom, BorderStyle.Single, 0.75, Rule);
    }

    /// <summary>The amounts without VAT and the VAT by rate, and the total.</summary>
    private static void AddTotals(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        var language = invoice.Language;
        section.AddParagraph().Format.SpaceAfter = Unit.FromMillimeter(1);
        var table = section.AddTable();
        table.Rows.LeftIndent = 0;
        table.TopPadding = Unit.FromMillimeter(0.9);
        table.BottomPadding = Unit.FromMillimeter(0.9);
        table.RightPadding = Unit.FromMillimeter(1.2);
        table.AddColumn(Unit.FromMillimeter(62));
        foreach (var width in new[] { 36, 24, 24, 24 })
        {
            table.AddColumn(Unit.FromMillimeter(width)).Format.Alignment = ParagraphAlignment.Right;
        }
        if (invoice.Seller.VatRegistered)
        {
            var header = table.AddRow();
            header.Format.Font.Size = 8;
            header.Format.Font.Bold = true;
            header.Format.Font.Color = Muted;
            foreach (var (cell, key) in new[] { (1, "vat"), (2, "net"), (3, "vat_amount"), (4, "gross") })
            {
                header.Cells[cell].AddParagraph(t(key, []));
            }
            foreach (var vat in invoice.Vat.OrderBy(v => v.Kind).ThenByDescending(v => v.Rate))
            {
                var line = table.AddRow();
                line.Cells[1].AddParagraph(vat.Kind switch
                {
                    VatKind.Rate => vat.Rate is { } rate ? Formats.Percent(rate, language) : "–",
                    VatKind.ReverseCharge => t("reverse", []),
                    VatKind.EuSupply => t("eu", []),
                    _ => t("exempt", []),
                });
                line.Cells[2].AddParagraph(Formats.Money(vat.Net, language));
                // Without VAT there is no amount to show, not even a zero.
                line.Cells[3].AddParagraph(vat.Kind == VatKind.Rate ? Formats.Money(vat.Vat, language) : "–");
                line.Cells[4].AddParagraph(Formats.Money(vat.Net + vat.Vat, language));
            }
            var sums = table.AddRow();
            sums.Cells[1].AddParagraph(t("sums", []));
            sums.Cells[2].AddParagraph(Formats.Money(invoice.NetTotal, language));
            sums.Cells[3].AddParagraph(Formats.Money(invoice.VatTotal, language));
            sums.Cells[4].AddParagraph(Formats.Money(invoice.GrossTotal, language));
            for (var i = 1; i < 5; i++)
            {
                sums.Cells[i].Borders.Top.Width = 0.75;
                sums.Cells[i].Borders.Top.Color = Rule;
            }
        }
        var total = table.AddRow();
        total.Cells[1].MergeRight = 1;
        total.Cells[3].MergeRight = 1;
        total.Cells[1].AddParagraph(t(invoice.Kind == InvoiceKind.CreditNote ? "total_credit" : "total", []));
        total.Cells[3].AddParagraph($"{Formats.Money(invoice.GrossTotal, language)}");
        total.Format.Font.Bold = true;
        total.Format.Font.Size = 12;
        total.Format.Font.Color = Accent;
        total.TopPadding = Unit.FromMillimeter(2);
        // Never split the totals over two pages.
        table.Rows[0].KeepWith = table.Rows.Count - 1;
    }

    /// <summary>The marks that the law asks for sales where the seller does not pay the VAT.</summary>
    private static void AddTaxNotes(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        void Note(string text)
        {
            var paragraph = section.AddParagraph(text);
            paragraph.Format.SpaceBefore = Unit.FromMillimeter(2);
        }

        if (!invoice.Seller.VatRegistered)
        {
            Note(t("note_not_registered", []));
            return;
        }
        var kinds = invoice.Rows.Select(r => r.VatKind).ToHashSet();
        if (kinds.Contains(VatKind.ReverseCharge))
        {
            Note(t("note_reverse", []));
        }
        if (kinds.Contains(VatKind.EuSupply))
        {
            Note(t("note_eu", []));
        }
        if (kinds.Contains(VatKind.Exempt) && invoice.ExemptNote is { } note)
        {
            Note(note);
        }
    }

    private static void AddPayment(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        var (language, seller) = (invoice.Language, invoice.Seller);
        section.AddParagraph().Format.SpaceAfter = Unit.FromMillimeter(4);
        var table = section.AddTable();
        table.Borders.Width = 0.75;
        table.Borders.Color = Rule;
        table.Rows.LeftIndent = 0;
        table.LeftPadding = Unit.FromMillimeter(2);
        table.TopPadding = Unit.FromMillimeter(1.6);
        table.BottomPadding = Unit.FromMillimeter(1.6);
        foreach (var width in new[] { 62, 48, 28, 32 })
        {
            table.AddColumn(Unit.FromMillimeter(width));
        }
        var row = table.AddRow();
        void Cell(int cell, string label, string value, string? more = null)
        {
            row.Cells[cell].AddParagraph(label).Style = "Label";
            row.Cells[cell].AddParagraph().AddFormattedText(value, TextFormat.Bold);
            if (more is not null)
            {
                row.Cells[cell].AddParagraph(more);
            }
        }

        var example = invoice.IsDemo ? t("do_not_pay", []) : null;
        Cell(0, "IBAN", example ?? (seller.Iban is { } iban ? BankReference.FormatIban(iban) : "–"), seller.Bic is { } bic && example is null ? $"BIC {bic}" : null);
        Cell(1, t("reference_number", []), invoice.ReferenceNumber is { } reference ? BankReference.Format(reference) : "–");
        Cell(2, t("due_date", []), invoice.DueDate is { } due ? Formats.Date(due, language) : "–");
        Cell(3, t("to_pay", []), Formats.Money(invoice.GrossTotal, language));
        if (!invoice.IsDemo && seller.Iban is { } account && invoice.DueDate is { } day && BankReference.BarCode(account, invoice.GrossTotal, invoice.ReferenceNumber, day) is { } digits)
        {
            var code = section.AddParagraph();
            code.Format.SpaceBefore = Unit.FromMillimeter(2);
            code.AddFormattedText(t("bar_code", []) + " ", "Small");
            code.AddFormattedText(digits, "Small");
        }
        if (seller.Terms is { } terms)
        {
            var paragraph = section.AddParagraph();
            paragraph.Format.SpaceBefore = Unit.FromMillimeter(2);
            AddLines(paragraph, terms);
        }
    }

    private static void AddFooter(Section section, Invoice invoice, Func<string, object?[], string> t)
    {
        var seller = invoice.Seller;
        var paragraph = section.Footers.Primary.AddParagraph();
        paragraph.Style = "Small";
        paragraph.Format.Alignment = ParagraphAlignment.Center;
        paragraph.Format.Borders.Top.Width = 0.5;
        paragraph.Format.Borders.Top.Color = Rule;
        paragraph.Format.Borders.DistanceFromTop = Unit.FromMillimeter(2);
        paragraph.AddText(string.Join("   ·   ", new[] { seller.Name, seller.Phone, seller.Email, seller.Website }.Where(v => !string.IsNullOrEmpty(v))));
        paragraph.AddLineBreak();
        paragraph.AddText($"{t(invoice.Kind == InvoiceKind.CreditNote ? "credit_note" : "invoice", [])} {invoice.Number}   ·   {t("page", [])} ");
        paragraph.AddPageField();
        paragraph.AddText(" / ");
        paragraph.AddNumPagesField();
    }

    /// <summary>A price with two decimals, or up to four when it has them.</summary>
    private static void AddFact(Cell cell, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            cell.AddParagraph($"{label} {value}");
        }
    }

    private static void AddLines(Cell cell, params string?[] values)
    {
        foreach (var line in values.OfType<string>().SelectMany(v => v.Split('\n')).Where(l => l.Length > 0))
        {
            cell.AddParagraph(line);
        }
    }

    private static void AddLines(Paragraph paragraph, string text)
    {
        foreach (var (index, line) in text.Split('\n').Index())
        {
            if (index > 0)
            {
                paragraph.AddLineBreak();
            }
            paragraph.AddText(line);
        }
    }
}
