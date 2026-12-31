using System.Globalization;
using System.Text;
using Invoicing.Domain;
using Text = Invoicing.Localization.Text;

namespace Invoicing.Reports;

/// <summary>
/// CSV files for accounting. docs/accounting-csv.md describes the columns. The file is UTF-8 with a byte order mark; in
/// Finnish the separator is a semicolon and the decimal mark a comma, in English a comma and a dot, as spreadsheet
/// programs of the language expect. A text that a spreadsheet would read as a formula gets an apostrophe before it.
/// </summary>
public static class AccountingCsv
{
    private static readonly string[] InvoiceColumns =
    [
        "number", "kind", "issue_date", "delivery_date", "due_date", "customer", "customer_number", "business_id", "title", "project", "vat_kind", "vat_rate", "net", "vat", "gross", "currency",
        "reference_number", "credits",
    ];

    private static readonly string[] PaymentColumns = ["payment_date", "amount", "currency", "number", "customer", "customer_number", "reference_number", "note", "recorded_by"];

    /// <summary>A line for each VAT rate of each invoice and credit note. Credit notes have negative amounts.</summary>
    public static byte[] Invoices(IEnumerable<Invoice> invoices, string language)
    {
        ArgumentNullException.ThrowIfNull(invoices);
        var file = new CsvFile(language);
        file.Header(InvoiceColumns);
        foreach (var invoice in invoices)
        {
            foreach (var vat in invoice.Vat.OrderBy(v => v.Kind).ThenByDescending(v => v.Rate))
            {
                file.Row(invoice.Number, Text.Get(language, invoice.Kind == InvoiceKind.CreditNote ? "csv.credit_note" : "csv.invoice"), invoice.IssueDate, invoice.DeliveryDate ?? invoice.IssueDate,
                    invoice.DueDate, invoice.Buyer.Name, invoice.Buyer.CustomerNumber, invoice.Buyer.BusinessId, invoice.Title, invoice.Project.Title,
                    Text.Get(language, "vat." + vat.Kind.ToString().ToLowerInvariant()), vat.Rate, vat.Net, vat.Vat, vat.Net + vat.Vat, invoice.Currency, invoice.ReferenceNumber, invoice.Credits?.Number);
            }
        }
        return file.ToArray();
    }

    /// <summary>A line for each payment that has not been removed. Money paid back is negative.</summary>
    public static byte[] Payments(IEnumerable<(Payment Payment, Invoice Invoice)> payments, string language)
    {
        ArgumentNullException.ThrowIfNull(payments);
        var file = new CsvFile(language);
        file.Header(PaymentColumns);
        foreach (var (payment, invoice) in payments)
        {
            file.Row(payment.Date, payment.Amount, invoice.Currency, invoice.Number, invoice.Buyer.Name, invoice.Buyer.CustomerNumber, invoice.ReferenceNumber, payment.Note, payment.CreatedByName);
        }
        return file.ToArray();
    }

    private sealed class CsvFile(string language)
    {
        private readonly StringBuilder text = new();
        private readonly char separator = Text.Normalize(language) == "fi" ? ';' : ',';

        public void Header(string[] columns) => Row([.. columns.Select(c => Text.Get(language, "csv." + c))]);

        public void Row(params object?[] values) => text.AppendJoin(separator, values.Select(Field)).Append("\r\n");

        public byte[] ToArray() => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];

        private string Field(object? value)
        {
            var field = value switch
            {
                null => "",
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                decimal number => Number(number),
                string word => Safe(word),
                _ => throw new ArgumentException("Unknown type", nameof(value)),
            };
            return field.AsSpan().IndexOfAny(['"', '\r', '\n', separator]) >= 0 ? $"\"{field.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : field;
        }

        private string Number(decimal number)
        {
            var plain = number.ToString("0.00##", CultureInfo.InvariantCulture);
            return separator == ';' ? plain.Replace('.', ',') : plain;
        }

        /// <summary>Numbers of the app are never texts here, so an apostrophe never changes an amount.</summary>
        private static string Safe(string word) => word.Length > 0 && (word[0] is '=' or '+' or '-' or '@' or '\t' or '\r' || word.TrimStart() is ['=' or '+' or '-' or '@', ..]) ? "'" + word : word;
    }
}
