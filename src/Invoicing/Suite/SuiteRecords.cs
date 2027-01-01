using System.Globalization;
using System.Text.Json.Serialization;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Suite;

/// <summary>The invoices of a project. Invoiced is without VAT and outstanding with it.</summary>
public sealed record ProjectInvoices(string Project, int Count, string Invoiced, string Outstanding, int Drafts);

public sealed record ProjectInvoicesResponse(int Contract, string App, string Name, string Currency, IReadOnlyList<ProjectInvoices> Items);

public sealed record CustomerRecord(string Id, string Kind, string Title, string Status, string StatusText, string Date, string Url);

public sealed record CustomerRecordsResponse(int Contract, string App, string Name, int Total, IReadOnlyList<CustomerRecord> Items);

/// <summary>
/// An expected payment. It has no "origin": a cover also takes the place of records whose origin it covers, so an invoice
/// that named the quotation it was made from could be covered by itself.
/// </summary>
public sealed record CashflowItem(string Id, string Source, string Direction, string Date, string Amount, string? Vat, string Title, string Counterparty, string Status, int? Probability, string Url);

/// <summary>
/// So much, with VAT, of what the record of the other app promised is on the invoice now, with the invoice's due date, name
/// and address. The item is one payment of a repeating record, such as the month of a contract, when the draft told it.
/// </summary>
public sealed record CashflowCover(string By, string App, string Source, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Item, string Amount, string Date, string Title, string Url);

public sealed record CashflowResponse(int Contract, string App, string Name, string Currency, IReadOnlyList<CashflowItem> Items, IReadOnlyList<CashflowCover> Covers);

public sealed record InvoiceLink(string Id, string Title, string Url);

/// <summary>A time entry of Timesheet that is on an invoice, with the version that was taken. The status is "draft" or "issued".</summary>
public sealed record InvoicedEntry(string Entry, int Version, string Status, InvoiceLink Invoice);

public sealed record InvoicedTimeResponse(int Contract, string App, string Name, bool More, IReadOnlyList<InvoicedEntry> Items);

/// <summary>A row of a record of another app that is on an invoice, with the id that the other app gave it and the invoice's status.</summary>
public sealed record InvoicedRow(string Row, string Status, InvoiceLink Invoice);

public sealed record SourceInvoicesResponse(int Contract, string App, string Name, bool More, IReadOnlyList<InvoicedRow> Items);

/// <summary>A payment that was recorded on an invoice: money in, or out when too much was paid back.</summary>
public sealed record RecordedPayment(string Id, string Source, string Direction, string Date, string Amount, string Title, string Counterparty, string Url);

public sealed record RecordedPaymentsResponse(int Contract, string App, string Name, string Currency, bool More, IReadOnlyList<RecordedPayment> Items);

/// <summary>
/// What the other apps read about invoices (integration contract 1): a project's sums, a customer's invoices, the expected
/// and the recorded payments, the hours that are on an invoice, and the invoices that were made from a record of another app.
/// </summary>
public static class SuiteRecords
{
    public const string ProjectsPath = "/api/suite/project-invoices";
    public const string CustomerPath = "/api/suite/customer-records";
    public const string CashflowPath = "/api/suite/cashflow";
    public const string InvoicedTimePath = "/api/suite/invoiced-time";
    public const string PaymentsPath = "/api/suite/recorded-payments";
    public const string SourcePath = "/api/suite/source-invoices";

    /// <summary>The most rows in one answer about a record of another app.</summary>
    public const int MaxSourceRows = 2000;

    /// <summary>The app that owns the customers' ids.</summary>
    public const string CustomerApp = "customer-management";

    /// <summary>The longest range of the forecast, from the first day to the last.</summary>
    public const int MaxCashflowDays = 731;
    public const int MaxCashflowItems = 2000;

    /// <summary>The most time entries in one answer.</summary>
    public const int MaxInvoicedEntries = 5000;
    private const int DefaultRecords = 20;
    private const string OwnCustomers = SuiteSettings.App + "/customer:";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(ProjectsPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, string? ids, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller => SuiteIds.TryGetList(ids, out var projects)
                ? Results.Json(await ProjectsAsync(dbFactory, caller, projects, ct))
                : SuiteApi.Invalid(caller, $"ids must be 1 to {SuiteIds.MaxIds} ids separated by commas."))).AllowAnonymous();

        app.MapGet(CustomerPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite, string? customer, string? businessId, string? refs, string? limit, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller =>
            {
                var most = DefaultRecords;
                if (!SuiteIds.IsId(customer) || businessId is { Length: > 50 })
                {
                    return SuiteApi.Invalid(caller, "customer must be an id of Customer Management, and businessId at most 50 characters.");
                }
                if (!SuiteIds.TryGetRefs(refs, out var records))
                {
                    return SuiteApi.Invalid(caller, $"refs must be at most {SuiteIds.MaxIds} records as app/id, separated by commas.");
                }
                if (!string.IsNullOrEmpty(limit) && !(int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out most) && most is >= 1 and <= SuiteIds.MaxIds))
                {
                    return SuiteApi.Invalid(caller, $"limit must be from 1 to {SuiteIds.MaxIds}.");
                }
                return Results.Json(await CustomerAsync(dbFactory, caller, suite, await clocks.TodayAsync(ct), customer!, businessId, records, most, ct));
            })).AllowAnonymous();

        app.MapGet(CashflowPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite, string? from, string? to, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller =>
                SuiteApi.TryGetDay(from, out var first) && SuiteApi.TryGetDay(to, out var last) && last >= first && last.DayNumber - first.DayNumber <= MaxCashflowDays
                    ? Results.Json(await CashflowAsync(dbFactory, caller, suite, await clocks.TodayAsync(ct), first, last, ct))
                    : SuiteErrors.Problem(StatusCodes.Status400BadRequest, "invalid_range", caller.T("error.api_validation"),
                        $"from and to must be dates in the form YYYY-MM-DD, in this order and at most {MaxCashflowDays} days apart."))).AllowAnonymous();

        app.MapGet(PaymentsPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, SuiteSettings suite, string? from, string? to, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller =>
                SuiteApi.TryGetDay(from, out var first) && SuiteApi.TryGetDay(to, out var last) && last >= first && last.DayNumber - first.DayNumber <= MaxCashflowDays
                    ? Results.Json(await PaymentsAsync(dbFactory, caller, suite, first, last, ct))
                    : SuiteErrors.Problem(StatusCodes.Status400BadRequest, "invalid_range", caller.T("error.api_validation"),
                        $"from and to must be dates in the form YYYY-MM-DD, in this order and at most {MaxCashflowDays} days apart."))).AllowAnonymous();

        app.MapGet(InvoicedTimePath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, SuiteSettings suite, string? from, string? to, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller =>
                SuiteApi.TryGetDay(from, out var first) && SuiteApi.TryGetDay(to, out var last) && last >= first && last.DayNumber - first.DayNumber < SuiteTime.MaxDays
                    ? Results.Json(await InvoicedTimeAsync(dbFactory, caller, suite, first, last, ct))
                    : SuiteApi.Invalid(caller, $"from and to must be dates in the form YYYY-MM-DD, in this order and at most {SuiteTime.MaxDays} days with both included."))).AllowAnonymous();

        app.MapGet(SourcePath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite, string? app, string? id, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async caller => SuiteIds.IsApp(app) && SuiteIds.IsId(id)
                ? Results.Json(await SourceAsync(dbFactory, caller, suite, await clocks.TodayAsync(ct), app!, id!, ct))
                : SuiteApi.Invalid(caller, "app and id must be those of one record, such as app=contract-reminder and id=contract:17."))).AllowAnonymous();
    }

    /// <summary>
    /// The rows of one record of another app that are on a draft or an issued invoice now. A row whose draft was deleted or
    /// that was credited in full is not there, so the other app can offer it again.
    /// </summary>
    private static async Task<SourceInvoicesResponse> SourceAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, SuiteSettings suite, DateOnly today, string app, string id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = (await InvoiceDrafts.InvoicedRowsAsync(db, app, id, ct)).OrderByDescending(r => r.Invoice.Id).ThenBy(r => r.SourceRowId, StringComparer.Ordinal).ToList();
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), rows.Count > MaxSourceRows,
        [
            .. rows.Take(MaxSourceRows).Select(r => new InvoicedRow(r.SourceRowId, InvoiceDrafts.StatusOf(r.Invoice, today),
                new(SuiteIds.Invoice(r.Invoice.Id), SuiteReader.Limit(InvoiceDrafts.Title(r.Invoice), 200), InvoiceDrafts.Page(suite, r.Invoice.Id)))),
        ]);
    }

    private static async Task<ProjectInvoicesResponse> ProjectsAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, List<string> projects, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Example data is never of a real project.
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.Project.App == SuiteProjects.App && projects.Contains(i.Project.Id!) && !i.IsDemo).ToListAsync(ct);
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), Invoice.Euro,
        [
            .. projects.Select(id =>
            {
                var own = invoices.Where(i => i.Project.Id == id).ToList();
                var issued = own.Where(i => !i.IsDraft).ToList();
                return new ProjectInvoices(id, issued.Count(i => i.Kind == InvoiceKind.Invoice), Amount(issued.Sum(i => i.NetTotal)), Amount(issued.Sum(i => Math.Max(0m, i.OpenAmount))), own.Count - issued.Count);
            }),
        ]);
    }

    /// <summary>
    /// The invoices of a customer of Customer Management. The refs are the customer's other records: a customer of this app,
    /// or the record of another app that the customer of an invoice came from.
    /// </summary>
    private static async Task<CustomerRecordsResponse> CustomerAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, SuiteSettings suite, DateOnly today, string customer,
        string? businessId, List<string> refs, int limit, CancellationToken ct)
    {
        var key = Buyer.Key(businessId);
        List<string> records = [$"{CustomerApp}/{customer}", .. refs];
        var own = refs.Select(OwnCustomer).OfType<int>().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The customer that was chosen for the invoice may have been linked to Customer Management later.
        var query = db.Invoices.AsNoTracking().Where(i => (i.BuyerSource.Id != null && records.Contains(i.BuyerSource.App + "/" + i.BuyerSource.Id))
            || (i.Customer != null && i.Customer.Source.Id != null && records.Contains(i.Customer.Source.App + "/" + i.Customer.Source.Id))
            || (i.CustomerId != null && own.Contains(i.CustomerId.Value)) || (key != null && i.Buyer.BusinessKey == key));
        var total = await query.CountAsync(ct);
        // A draft has no date of its own yet, and is newer than what has been issued.
        var invoices = await query.OrderBy(i => i.Status).ThenByDescending(i => i.IssueDate).ThenByDescending(i => i.Id).Take(limit).ToListAsync(ct);
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), total,
        [
            .. invoices.Select(i =>
            {
                var status = InvoiceDrafts.StatusOf(i, today);
                return new CustomerRecord(SuiteIds.Invoice(i.Id), "invoice", SuiteReader.Limit(InvoiceDrafts.Title(i), 200), status, caller.T("state." + status), SuiteApi.Day(i.IssueDate ?? DateOnly.FromDateTime(i.CreatedUtc)),
                    InvoiceDrafts.Page(suite, i.Id));
            }),
        ]);
    }

    /// <summary>The number of this app's customer in "invoicing/customer:5", or null for another record.</summary>
    private static int? OwnCustomer(string record) =>
        record.StartsWith(OwnCustomers, StringComparison.Ordinal) && int.TryParse(record.AsSpan(OwnCustomers.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && record == string.Create(CultureInfo.InvariantCulture, $"{OwnCustomers}{id}") ? id : null;

    /// <summary>
    /// What is still to be received, on the due date or today when it has passed. The covers tell which promises of other
    /// apps are on issued invoices, whatever the range is and also when the invoice has been paid.
    /// </summary>
    private static async Task<CashflowResponse> CashflowAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, SuiteSettings suite, DateOnly today, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var unpaid = await InvoiceService.Unpaid(db.Invoices.AsNoTracking()).ToListAsync(ct);
        var numbers = unpaid.Where(i => i.CreditedTotal != 0m).Select(i => i.Id).ToList();
        var creditedVat = (await db.Invoices.AsNoTracking().Where(i => i.CreditsId != null && numbers.Contains(i.CreditsId.Value) && i.Status == InvoiceStatus.Issued).ToListAsync(ct))
            .GroupBy(i => i.CreditsId!.Value).ToDictionary(g => g.Key, g => -g.Sum(n => n.VatTotal));
        var items = unpaid.Select(i => (Date: i.DueDate!.Value < today ? today : i.DueDate.Value, Invoice: i)).Where(i => i.Date >= from && i.Date <= to && i.Invoice.OpenAmount > 0m)
            .OrderBy(i => Math.Abs(i.Date.DayNumber - today.DayNumber)).ThenBy(i => i.Invoice.Id).Take(MaxCashflowItems).OrderBy(i => i.Date).ThenBy(i => i.Invoice.Id)
            .Select(i => new CashflowItem(SuiteIds.Invoice(i.Invoice.Id), SuiteIds.Invoice(i.Invoice.Id), "in", SuiteApi.Day(i.Date), Amount(i.Invoice.OpenAmount),
                Amount(OpenVat(i.Invoice, creditedVat.GetValueOrDefault(i.Invoice.Id))), SuiteReader.Limit(InvoiceDrafts.Title(i.Invoice), 160), SuiteReader.Limit(i.Invoice.Buyer.Name, 160),
                InvoiceDrafts.StatusOf(i.Invoice, today), null, InvoiceDrafts.Page(suite, i.Invoice.Id))).ToList();

        var covering = await db.Invoices.AsNoTracking().Include(i => i.Rows)
            .Where(i => i.Status == InvoiceStatus.Issued && i.Kind == InvoiceKind.Invoice && i.Source.App != null && i.Source.Id != null && i.Settlement != Settlement.Credited)
            .OrderByDescending(i => i.Sequence).Take(MaxCashflowItems).ToListAsync(ct);
        var ids = covering.Select(i => i.Id).ToList();
        var credited = InvoiceService.CreditedRows(await db.Invoices.AsNoTracking().Include(i => i.Rows).Where(i => i.CreditsId != null && ids.Contains(i.CreditsId.Value)).ToListAsync(ct));
        var covers = covering.OrderBy(i => i.Id).SelectMany(i => Covers(i, credited).Select(c => (Invoice: i, c.Item, c.Amount))).Where(c => c.Amount > 0m).TakeLast(MaxCashflowItems)
            .Select(c => new CashflowCover(SuiteIds.Invoice(c.Invoice.Id), c.Invoice.Source.App!, c.Invoice.Source.Id!, c.Item, Amount(c.Amount), SuiteApi.Day(c.Invoice.DueDate!.Value),
                SuiteReader.Limit($"{c.Invoice.Number} {c.Invoice.Buyer.Name}", 160), InvoiceDrafts.Page(suite, c.Invoice.Id))).ToList();
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), Invoice.Euro, items, covers);
    }

    /// <summary>
    /// The payments recorded on invoices, by the day of the payment, the newest first. A payment that was removed is not there.
    /// The ids stay the same when the data moves to another installation.
    /// </summary>
    private static async Task<RecordedPaymentsResponse> PaymentsAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, SuiteSettings suite, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await db.Payments.AsNoTracking().Where(p => p.RemovedUtc == null && p.Date >= from && p.Date <= to)
            .Join(db.Invoices, p => p.InvoiceId, i => i.Id, (p, i) => new { Payment = p, Invoice = i })
            .OrderByDescending(f => f.Payment.Date).ThenByDescending(f => f.Payment.Id).Take(MaxCashflowItems + 1).ToListAsync(ct);
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), Invoice.Euro, found.Count > MaxCashflowItems,
        [
            .. found.Take(MaxCashflowItems).Select(f => new RecordedPayment($"payment:{f.Payment.Uid:D}", SuiteIds.Invoice(f.Invoice.Id), f.Payment.Amount > 0m ? "in" : "out",
                SuiteApi.Day(f.Payment.Date), Amount(Math.Abs(f.Payment.Amount)), SuiteReader.Limit(InvoiceDrafts.Title(f.Invoice), 160), SuiteReader.Limit(f.Invoice.Buyer.Name, 160),
                InvoiceDrafts.Page(suite, f.Invoice.Id))),
        ]);
    }

    /// <summary>The VAT in the open amount, in the proportion that it has in what is left after credits.</summary>
    private static decimal OpenVat(Invoice invoice, decimal creditedVat)
    {
        var left = invoice.GrossTotal - invoice.CreditedTotal;
        return left > 0m ? Money.Round(invoice.OpenAmount * (invoice.VatTotal - creditedVat) / left) : 0m;
    }

    /// <summary>
    /// The total, with VAT, of the rows that came from the other app, less their credits. Rows that were added here are not
    /// what the other app promised.
    /// </summary>
    internal static decimal Covered(Invoice invoice, IReadOnlyDictionary<int, decimal> credited) =>
        invoice.Rows.TrueForAll(r => r.SourceRowId is not null) ? invoice.GrossTotal - invoice.CreditedTotal
            : Gross(invoice, invoice.Rows.Where(r => r.SourceRowId is not null), credited);

    /// <summary>
    /// What the invoice covers, by the payment of the other app's record. The cents that rounding each payment alone would
    /// add or lose are in the last one, so that the covers are always as much as the invoice.
    /// </summary>
    internal static List<(string? Item, decimal Amount)> Covers(Invoice invoice, IReadOnlyDictionary<int, decimal> credited)
    {
        var parts = invoice.Rows.Where(r => r.SourceRowId is not null).GroupBy(r => Payment(invoice.Source.Id!, r.SourceRowId!))
            .Select(g => (Item: g.Key, Amount: Gross(invoice, g, credited))).OrderBy(p => p.Item, StringComparer.Ordinal).ToList();
        if (parts.FindLastIndex(p => p.Amount > 0m) is >= 0 and var last)
        {
            parts[last] = (parts[last].Item, parts[last].Amount + Covered(invoice, credited) - parts.Sum(p => p.Amount));
        }
        return parts;
    }

    /// <summary>
    /// The row's id when it is that of a payment in the other app's forecast: the record's own id, or the record's id and
    /// what tells its payments apart, such as contract:17:2027-02-01. The row of a quotation is not a payment.
    /// </summary>
    private static string? Payment(string source, string row) =>
        row == source || row.StartsWith(source + ":", StringComparison.Ordinal) ? row : null;

    private static decimal Gross(Invoice invoice, IEnumerable<InvoiceRow> rows, IReadOnlyDictionary<int, decimal> credited) =>
        InvoiceMath.Group(rows.Select(r => (r.VatKind, r.VatRate, r.Amount - credited.GetValueOrDefault(r.Id))), invoice.PricesIncludeVat).Sum(v => v.Gross);

    /// <summary>
    /// The entries of Timesheet that are on a draft or an issued invoice, by the day of the work. Freed entries are not there,
    /// and neither are those of example invoices, which invoice nobody's hours.
    /// </summary>
    private static async Task<InvoicedTimeResponse> InvoicedTimeAsync(IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, SuiteSettings suite, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await db.HourClaims.AsNoTracking().Where(h => h.App == SuiteTime.App && h.ReleasedUtc == null && h.Date >= from && h.Date <= to)
            .Join(db.Invoices.Where(i => !i.IsDemo), h => h.Row.InvoiceId, i => i.Id, (h, i) => new
            {
                h.Id,
                h.EntryId,
                h.EntryVersion,
                h.Date,
                InvoiceId = i.Id,
                i.Status,
                i.Number,
                i.Buyer.Name,
                // The answer has no names of people, and the register tells who is a private person.
                IsNamed = i.Customer != null ? !i.Customer.IsPerson : i.Buyer.BusinessKey != null,
            })
            .OrderBy(h => h.Date).ThenBy(h => h.Id).Take(MaxInvoicedEntries + 1).ToListAsync(ct);
        string Title(int id, string? number, string? name) => $"{number} {name}".Trim() is { Length: > 0 } title ? SuiteReader.Limit(title, 200)
            : caller.T("invoice.draft_title", string.Create(CultureInfo.InvariantCulture, $"#{id}"));
        return new(1, SuiteSettings.App, SuiteApps.Name(SuiteSettings.App, caller.Language), found.Count > MaxInvoicedEntries,
        [
            .. found.Take(MaxInvoicedEntries).Select(h => new InvoicedEntry(h.EntryId, h.EntryVersion, h.Status == InvoiceStatus.Draft ? "draft" : "issued",
                new(SuiteIds.Invoice(h.InvoiceId), Title(h.InvoiceId, h.Number, h.IsNamed ? h.Name : null), InvoiceDrafts.Page(suite, h.InvoiceId)))),
        ]);
    }

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
