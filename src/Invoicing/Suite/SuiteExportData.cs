using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Invoicing.Auth;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Reports;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Suite;

/// <summary>The export document of the app (integration contract 1, format invoicing-suite-export 1). docs/api.md describes it.</summary>
public sealed record ExportDocument(int Contract, string App, string Format, int FormatVersion, string AppVersion, DateTime ExportedAt,
    IReadOnlyList<ExportUser> Users, ExportData Data, IReadOnlyDictionary<string, int> Counts);

public sealed record ExportUser(string Ref, string Email, string Name, bool Active, ExportPrefs Prefs);

public sealed record ExportPrefs(string? Locale = null, string? TimeZone = null);

public sealed record ExportData(ExportSettings Settings, IReadOnlyList<ExportVatRate> VatRates, IReadOnlyList<ExportCustomer> Customers, IReadOnlyList<ExportInvoice> Invoices,
    IReadOnlyList<ExportAudit> Audit);

public sealed record ExportSettings(Seller Seller, string TimeZone, int PaymentTermDays, string NumberPrefix, long NextNumber);

public sealed record ExportVatRate(decimal Rate, DateOnly? ValidFrom, DateOnly? ValidTo);

public sealed record ExportReference(string App, string Id, string? Title, string? Url);

public sealed record ExportCustomer(int Id, Guid Uid, string Name, bool Person, string? CustomerNumber, string? BusinessId, string? VatId, string? ContactPerson, string? Email, string? Phone,
    string? Address, string? BillingAddress, string? BillingEmail, int? PaymentTermDays, bool Active, ExportReference? Source);

public sealed record ExportInvoice(int Id, Guid Uid, InvoiceKind Kind, InvoiceStatus Status, string Title, string? Reference, string? Notes, string Language, string Currency, bool PricesIncludeVat,
    string? ExemptNote, DateOnly? DeliveryStart, DateOnly? DeliveryDate, int PaymentTermDays, int? CustomerId, Buyer Buyer, ExportReference? BuyerSource, ExportReference? Project, ExportReference? Source,
    int? Credits, string? CreditReason, Seller? Seller, long? Sequence, string? Number, string? ReferenceNumber, DateOnly? IssueDate, DateOnly? DueDate, DateTime? IssuedAt, string? IssuedBy, string? IssuedByName,
    decimal Net, decimal Vat, decimal Gross, DateTime CreatedAt, string? CreatedBy, DateTime UpdatedAt, int Version,
    IReadOnlyList<ExportRow> Rows, IReadOnlyList<ExportVat> VatTotals, IReadOnlyList<ExportPayment> Payments, IReadOnlyList<ExportRequest> Requests, ExportFile? Pdf);

public sealed record ExportRow(int Id, string Name, string? Description, decimal Quantity, string? Unit, decimal UnitPrice, decimal DiscountPercent, VatKind VatKind, decimal? VatRate, decimal Amount,
    string? SourceRowId, int? CreditsRowId, IReadOnlyList<ExportHour> Hours);

public sealed record ExportHour(string App, string EntryId, int EntryVersion, DateOnly Date, int Minutes, DateTime? ReleasedAt);

public sealed record ExportVat(VatKind Kind, decimal? Rate, decimal Net, decimal Vat);

public sealed record ExportPayment(int Id, Guid Uid, DateOnly Date, decimal Amount, string? Note, DateTime CreatedAt, string? CreatedBy, string CreatedByName, DateTime? RemovedAt, string? RemovedByName,
    string? RemovedReason);

/// <summary>The request that made a draft, so that it does not make another one after the move.</summary>
public sealed record ExportRequest(string User, string Key, string Fingerprint);

public sealed record ExportFile(byte[] Content, string Sha256);

public sealed record ExportAudit(long Id, DateTime At, string? Actor, string ActorName, string Action, string? Subject, string? Target, string? Detail);

/// <summary>A document that cannot be imported; the message tells why, in English.</summary>
public sealed class InvalidDocumentException(string message) : Exception(message);

/// <summary>The result of an import: refused because of the app's own records (<see cref="Blocking"/>), or done.</summary>
public sealed record ImportOutcome(IReadOnlyDictionary<string, int> Blocking, int UsersMatched = 0, int UsersCreated = 0);

/// <summary>
/// Reads and writes everything the organisation has in the app. Example data, passwords, sessions and single sign-on
/// subjects are never in a document. Records keep their ids, but people do not: they are matched by email address.
/// </summary>
public static partial class SuiteExportData
{
    public const string Format = "invoicing-suite-export";
    public const int FormatVersion = 1;

    /// <summary>Steps of the audit trail that are about this installation (exports, imports, example data) and stay in it.</summary>
    public const string InstallationActions = "suite.";

    /// <summary>Far more than any sum here, and well inside what the database stores.</summary>
    private const decimal MaxTotal = 1_000_000_000_000m;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // A missing or null value that must be there is an error, not a zero.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static async Task<ExportDocument> ExportAsync(InvoicingDbContext db, DateTime utcNow, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        // One transaction, so that a change made meanwhile is either wholly in the document or not at all.
        await using var tx = await db.Database.BeginTransactionAsync(db.Database.IsNpgsql() ? System.Data.IsolationLevel.RepeatableRead : System.Data.IsolationLevel.Serializable, ct);
        var users = await db.Users.AsNoTracking().Where(u => !u.IsDemo).OrderBy(u => u.Id).ToListAsync(ct);
        var known = users.Select(u => u.Id).ToHashSet();
        string Ref(int id) => string.Create(CultureInfo.InvariantCulture, $"u{id}");
        string? Known(int? id) => id is { } i && known.Contains(i) ? Ref(i) : null;
        string People(string number) => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? Ref(id) : number;

        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        var rates = await db.VatRates.AsNoTracking().OrderBy(r => r.Id).ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Where(c => !c.IsDemo).OrderBy(c => c.Id).ToListAsync(ct);
        var invoices = await InvoiceService.Whole(db.Invoices.AsNoTracking()).Where(i => !i.IsDemo).OrderBy(i => i.Id).ToListAsync(ct);
        var files = await db.InvoiceFiles.AsNoTracking().Where(f => !f.Invoice.IsDemo).ToDictionaryAsync(f => f.InvoiceId, ct);
        var requests = (await db.DraftRequests.AsNoTracking().OrderBy(r => r.Id).ToListAsync(ct)).ToLookup(r => r.InvoiceId);
        var audit = await db.AuditEntries.AsNoTracking().Where(a => !a.IsDemo && !a.Action.StartsWith(InstallationActions)).OrderBy(a => a.Id).ToListAsync(ct);
        await tx.CommitAsync(ct);

        var own = customers.Select(c => c.Id).ToHashSet();
        var data = new ExportData(
            new(settings.Seller, settings.TimeZoneId, settings.PaymentTermDays, settings.NumberPrefix, settings.NextNumber),
            [.. rates.Select(r => new ExportVatRate(r.Rate, r.ValidFrom, r.ValidTo))],
            [.. customers.Select(c => new ExportCustomer(c.Id, c.Uid, c.Name, c.IsPerson, c.CustomerNumber, c.BusinessId, c.VatId, c.ContactPerson, c.Email, c.Phone, c.Address, c.BillingAddress, c.BillingEmail,
                c.PaymentTermDays, c.IsActive, From(c.Source)))],
            [.. invoices.Select(i => new ExportInvoice(i.Id, i.Uid, i.Kind, i.Status, i.Title, i.Reference, i.Notes, i.Language, i.Currency, i.PricesIncludeVat, i.ExemptNote, i.DeliveryStart, i.DeliveryDate,
                i.PaymentTermDays, i.CustomerId is { } c && own.Contains(c) ? c : null, i.Buyer, From(i.BuyerSource), From(i.Project), From(i.Source), i.CreditsId, i.CreditReason, i.IsDraft ? null : i.Seller,
                i.Sequence, i.Number, i.ReferenceNumber, i.IssueDate, i.DueDate, i.IssuedUtc, Known(i.IssuedById), i.IssuedByName, i.NetTotal, i.VatTotal, i.GrossTotal, i.CreatedUtc, Known(i.CreatedById), i.UpdatedUtc, i.Version,
                [.. i.Rows.OrderBy(r => r.Position).ThenBy(r => r.Id).Select(r => new ExportRow(r.Id, r.Name, r.Description, r.Quantity, r.Unit, r.UnitPrice, r.DiscountPercent, r.VatKind, r.VatRate, r.Amount, r.SourceRowId, r.CreditsRowId,
                    [.. r.Hours.OrderBy(h => h.Id).Select(h => new ExportHour(h.App, h.EntryId, h.EntryVersion, h.Date, h.Minutes, h.ReleasedUtc))]))],
                [.. i.Vat.OrderBy(v => v.Id).Select(v => new ExportVat(v.Kind, v.Rate, v.Net, v.Vat))],
                [.. i.Payments.OrderBy(p => p.Id).Select(p => new ExportPayment(p.Id, p.Uid, p.Date, p.Amount, p.Note, p.CreatedUtc, Known(p.CreatedById), p.CreatedByName, p.RemovedUtc, p.RemovedByName, p.RemovedReason))],
                [.. requests[i.Id].Where(r => known.Contains(r.UserId)).Select(r => new ExportRequest(Ref(r.UserId), r.Key, r.Fingerprint))],
                files.TryGetValue(i.Id, out var file) ? new(file.Content, file.Sha256) : null))],
            [.. audit.Select(a => new ExportAudit(a.Id, a.Utc, Known(a.ActorId), a.ActorName, a.Action, Known(a.SubjectId), MapPeople(a.Target, People), a.Detail))]);
        var version = typeof(SuiteExportData).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        return new(1, SuiteSettings.App, Format, FormatVersion, version, utcNow,
            [.. users.Select(u => new ExportUser(Ref(u.Id), u.Email, u.Name, u.IsActive, new(u.Locale, u.TimeZoneId)))], data, Counts(data));
    }

    /// <summary>The organisation's own records that would be in the way of an import, by kind. Empty when there are none.</summary>
    public static async Task<Dictionary<string, int>> BlockingAsync(InvoicingDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var counts = new Dictionary<string, int>
        {
            ["customers"] = await db.Customers.CountAsync(c => !c.IsDemo, ct),
            ["invoices"] = await db.Invoices.CountAsync(i => !i.IsDemo, ct),
        };
        return counts.Where(c => c.Value > 0).ToDictionary();
    }

    public static Dictionary<string, int> Counts(ExportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new()
        {
            ["customers"] = data.Customers.Count,
            ["invoices"] = data.Invoices.Count,
            ["payments"] = data.Invoices.Sum(i => i.Payments.Count),
        };
    }

    /// <summary>Refuses a null in place of a row, which the JSON reader lets through.</summary>
    public static void RequireRows(IReadOnlyList<ExportUser> users, ExportData data)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(data);
        IEnumerable<object?>[] lists = [users, data.VatRates, data.Customers, data.Invoices, data.Audit];
        Check(!lists.Any(l => l.Contains(null)), "A list has a null");
        Check(!data.Invoices.Any(i => i.Rows.Contains(null!) || i.VatTotals.Contains(null!) || i.Payments.Contains(null!) || i.Requests.Contains(null!) || i.Rows.Any(r => r.Hours.Contains(null!))), "A list has a null");
    }

    /// <summary>
    /// Checks the whole document before anything is written: ids, references, and the rules that the pages and the database
    /// keep, such as numbers without gaps and credits that are not more than the invoice.
    /// </summary>
    public static void Validate(IReadOnlyList<ExportUser> users, ExportData data)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(data);
        var refs = new HashSet<string>(StringComparer.Ordinal);
        var emails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var user in users)
        {
            var email = AccountService.NormalizeEmail(user.Email);
            Check(user.Ref.Length is > 0 and <= 40 && refs.Add(user.Ref), "users: every ref must be there once");
            Check(email.Length is > 0 and <= 255 && System.Net.Mail.MailAddress.TryCreate(email, out var address) && address.Address == email && emails.Add(email),
                $"user {user.Ref}: email must be an address, and there once");
            Check(user.Name.Length is > 0 and <= 100 && (user.Prefs.Locale is null || Text.Languages.Contains(user.Prefs.Locale)) && (user.Prefs.TimeZone is null || Zone(user.Prefs.TimeZone)),
                $"user {user.Ref}: name, locale or timeZone is not valid");
        }
        var settings = data.Settings;
        Check(Zone(settings.TimeZone) && settings.PaymentTermDays is >= 0 and <= 365 && settings.NumberPrefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '/')
            && settings.NextNumber is >= Settings.MinNumber and <= Settings.MaxNumber + 1, "settings: timeZone, paymentTermDays, numberPrefix or nextNumber is not valid");
        Check(string.IsNullOrEmpty(settings.Seller.Iban) || BankReference.IsIban(settings.Seller.Iban), "settings: iban is not valid");
        Check(data.VatRates.All(r => r.Rate is > 0m and <= 100m && (r.ValidFrom is not { } from || r.ValidTo is not { } to || to >= from)) && data.VatRates.DistinctBy(r => (r.Rate, r.ValidFrom)).Count() == data.VatRates.Count,
            "vatRates: a rate is not valid or is there twice");

        Unique("customers", data.Customers.Select(c => (c.Id, c.Uid)));
        foreach (var c in data.Customers)
        {
            Check(c.Name.Length > 0 && c.PaymentTermDays is null or (>= 0 and <= 365) && Reference(c.Source), $"customer {c.Id}: name, paymentTermDays or source is not valid");
        }
        ValidateInvoices(data, refs);

        Check(data.Audit.All(a => a.Id > 0) && data.Audit.DistinctBy(a => a.Id).Count() == data.Audit.Count, "audit: every id must be there once");
        foreach (var a in data.Audit)
        {
            Check(a.ActorName.Length > 0 && ActionPattern().IsMatch(a.Action) && Utc(a.At) && (a.Actor is null || refs.Contains(a.Actor)) && (a.Subject is null || refs.Contains(a.Subject)),
                $"audit {a.Id}: action, at, actor or subject is not valid");
        }
    }

    private static void ValidateInvoices(ExportData data, HashSet<string> refs)
    {
        Unique("invoices", data.Invoices.Select(i => (i.Id, i.Uid)));
        Unique("payments", data.Invoices.SelectMany(i => i.Payments).Select(p => (p.Id, p.Uid)));
        var rows = new HashSet<int>();
        Check(data.Invoices.SelectMany(i => i.Rows).All(r => r.Id > 0 && rows.Add(r.Id)), "invoices: every row id must be there once");
        var live = data.Invoices.SelectMany(i => i.Rows).SelectMany(r => r.Hours).Where(h => h.ReleasedAt is null).Select(h => (h.App, h.EntryId)).ToList();
        Check(live.Distinct().Count() == live.Count, "invoices: the same hours are on two rows");
        var requests = data.Invoices.SelectMany(i => i.Requests).ToList();
        Check(requests.TrueForAll(r => refs.Contains(r.User)) && requests.DistinctBy(r => (r.User, r.Key)).Count() == requests.Count, "invoices: a request has an unknown user or is there twice");

        var customers = data.Customers.Select(c => c.Id).ToHashSet();
        var byId = data.Invoices.ToDictionary(i => i.Id);
        foreach (var i in data.Invoices)
        {
            var name = $"invoice {i.Id}";
            Check((i.CustomerId is not { } customer || customers.Contains(customer)) && (i.IssuedBy is null || refs.Contains(i.IssuedBy)) && (i.CreatedBy is null || refs.Contains(i.CreatedBy)),
                $"{name}: customerId, issuedBy or createdBy is unknown");
            Check(Reference(i.BuyerSource) && Reference(i.Project) && Reference(i.Source), $"{name}: buyerSource, project or source is not valid");
            Check(i.Currency == Invoice.Euro && Text.Languages.Contains(i.Language) && i.PaymentTermDays is >= 0 and <= 365 && i.Version > 0 && Utc(i.CreatedAt) && Utc(i.UpdatedAt)
                && (i.DeliveryStart is not { } start || i.DeliveryDate >= start), $"{name}: a detail is not valid");
            Check(i.Rows.Count <= Invoice.MaxRows && i.Rows.All(r => r.DiscountPercent is >= 0m and <= 100m && r.VatRate is null or (> 0m and <= 100m) && (r.VatKind == VatKind.Rate || r.VatRate is null)
                && r.Hours.All(h => SuiteIds.IsApp(h.App) && SuiteIds.IsId(h.EntryId) && h.EntryVersion > 0 && (h.App == SuiteJourneys.App ? h.Minutes == 0 : h.Minutes > 0) && (h.ReleasedAt is not { } freed || Utc(freed)))), $"{name}: a row is not valid");
            Check(i.Net == i.VatTotals.Sum(v => v.Net) && i.Vat == i.VatTotals.Sum(v => v.Vat) && i.Gross == i.Net + i.Vat, $"{name}: the totals do not fit together");
            var isCredit = i.Kind == InvoiceKind.CreditNote;
            Check(isCredit ? i.Gross <= 0m && i.Credits is { } credits && byId.GetValueOrDefault(credits) is { Kind: InvoiceKind.Invoice, Status: InvoiceStatus.Issued } original && i.Sequence > original.Sequence
                && i.Rows.All(r => r.CreditsRowId is { } row && original.Rows.Any(o => o.Id == row)) : i.Credits is null && i.Rows.All(r => r.CreditsRowId is null), $"{name}: it credits an invoice that is not valid");
            if (i.Status == InvoiceStatus.Draft)
            {
                Check(!isCredit && i.Sequence is null && i.Number is null && i.Pdf is null && i.Payments.Count == 0 && i.Rows.All(r => r.Hours.All(h => h.ReleasedAt is null)), $"{name}: a draft has parts of an issued invoice");
                continue;
            }
            Check(i is { Sequence: >= Settings.MinNumber, Number.Length: > 0, IssueDate: not null, DueDate: not null, IssuedAt: { } issued, Seller: not null, Pdf: not null } && Utc(issued), $"{name}: a part of an issued invoice is missing");
            Check(InvoicePdf.Hash(i.Pdf!.Content) == i.Pdf.Sha256, $"{name}: the PDF does not match its sha256");
            Check(i.Payments.All(p => p.Amount != 0m && Utc(p.CreatedAt) && (p.CreatedBy is null || refs.Contains(p.CreatedBy)) && (p.RemovedAt is { } gone ? Utc(gone) && p.RemovedByName is not null : p.RemovedByName is null))
                && (!isCredit || i.Payments.Count == 0), $"{name}: a payment is not valid");
            var credited = data.Invoices.Where(c => c.Credits == i.Id).Sum(c => -c.Gross);
            Check(credited >= 0m && credited <= Math.Max(0m, i.Gross), $"{name}: more has been credited than its total");
        }
        var issuedNow = data.Invoices.Where(i => i.Status == InvoiceStatus.Issued).OrderBy(i => i.Sequence).ToList();
        Check(issuedNow.Zip(issuedNow.Skip(1)).All(p => p.Second.Sequence == p.First.Sequence + 1) && (issuedNow.Count == 0 || data.Settings.NextNumber == issuedNow[^1].Sequence + 1), "invoices: the numbers have a gap");
        Check(issuedNow.DistinctBy(i => i.Number).Count() == issuedNow.Count, "invoices: two have the same number");
    }

    /// <summary>
    /// Writes a document that has passed <see cref="Validate"/> in one transaction, after removing the example data.
    /// Refuses, with the counts, when the organisation already has records here.
    /// </summary>
    public static async Task<ImportOutcome> ImportAsync(InvoicingDbContext db, IReadOnlyList<ExportUser> users, ExportData data, string exportId, DateTime utcNow, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(data);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, 0, ct);
        var blocking = await BlockingAsync(db, ct);
        if (blocking.Count > 0)
        {
            return new(blocking);
        }
        await DemoData.RemoveAsync(db, ct);

        var emails = users.Select(u => AccountService.NormalizeEmail(u.Email)).ToList();
        var existing = await db.Users.ToDictionaryAsync(u => u.Email, ct);
        var people = new Dictionary<string, User>(StringComparer.Ordinal);
        foreach (var (user, email) in users.Zip(emails))
        {
            if (!existing.TryGetValue(email, out var local))
            {
                // The lowest role, until single sign-on or an administrator gives another.
                local = new User { Name = user.Name, Email = email, IsActive = user.Active, Locale = Text.Normalize(user.Prefs.Locale ?? "fi"), TimeZoneId = user.Prefs.TimeZone, CreatedUtc = utcNow };
                db.Users.Add(local);
            }
            people[user.Ref] = local;
        }
        var settings = await db.Settings.SingleAsync(ct);
        (settings.Seller, settings.TimeZoneId, settings.PaymentTermDays, settings.NumberPrefix, settings.NextNumber, settings.LastImportId) =
            (data.Settings.Seller.Copy(), data.Settings.TimeZone, data.Settings.PaymentTermDays, data.Settings.NumberPrefix, data.Settings.NextNumber, exportId);
        await db.VatRates.ExecuteDeleteAsync(ct);
        db.VatRates.AddRange(data.VatRates.Select(r => new VatRate { Rate = r.Rate, ValidFrom = r.ValidFrom, ValidTo = r.ValidTo }));
        db.Customers.AddRange(data.Customers.Select(c => new Customer
        {
            Id = c.Id,
            Uid = c.Uid,
            Name = c.Name,
            IsPerson = c.Person,
            CustomerNumber = c.CustomerNumber,
            BusinessId = c.BusinessId,
            VatId = c.VatId,
            ContactPerson = c.ContactPerson,
            Email = c.Email,
            Phone = c.Phone,
            Address = c.Address,
            BillingAddress = c.BillingAddress,
            BillingEmail = c.BillingEmail,
            PaymentTermDays = c.PaymentTermDays,
            IsActive = c.Active,
            Source = To(c.Source),
        }));
        await WriteAsync(db, ct);
        int? Person(string? reference) => reference is null ? null : people[reference].Id;
        string Number(string reference) => people.TryGetValue(reference, out var user) ? user.Id.ToString(CultureInfo.InvariantCulture) : reference;

        // The database takes only drafts, and gives numbers only one after another, so the invoices go through the same steps
        // as when they were made. Credit notes come after the invoices that they refer to.
        var invoices = data.Invoices.ToDictionary(i => i.Id, i => Draft(i, Person));
        foreach (var kind in new[] { InvoiceKind.Invoice, InvoiceKind.CreditNote })
        {
            db.Invoices.AddRange(invoices.Values.Where(i => i.Kind == kind));
            await WriteAsync(db, ct);
        }
        foreach (var from in data.Invoices)
        {
            if (from.Pdf is { } pdf)
            {
                db.InvoiceFiles.Add(new() { InvoiceId = from.Id, Content = pdf.Content, Sha256 = pdf.Sha256 });
            }
            db.DraftRequests.AddRange(from.Requests.Select(r => new DraftRequest { UserId = people[r.User].Id, Key = r.Key, Fingerprint = r.Fingerprint, InvoiceId = from.Id }));
        }
        await WriteAsync(db, ct);
        foreach (var from in data.Invoices.Where(i => i.Status == InvoiceStatus.Issued).OrderBy(i => i.Sequence))
        {
            var invoice = invoices[from.Id];
            (invoice.Status, invoice.Sequence, invoice.Number) = (InvoiceStatus.Issued, from.Sequence, from.Number);
            await WriteAsync(db, ct);
        }
        foreach (var from in data.Invoices.Where(i => i is { Status: InvoiceStatus.Issued, Kind: InvoiceKind.Invoice }))
        {
            var invoice = invoices[from.Id];
            invoice.Payments.AddRange(from.Payments.Select(p => new Payment
            {
                Id = p.Id,
                Uid = p.Uid,
                Date = p.Date,
                Amount = p.Amount,
                Note = p.Note,
                CreatedUtc = p.CreatedAt,
                CreatedById = Person(p.CreatedBy),
                CreatedByName = p.CreatedByName,
                RemovedUtc = p.RemovedAt,
                RemovedByName = p.RemovedByName,
                RemovedReason = p.RemovedReason,
            }));
            db.Payments.AddRange(invoice.Payments);
            invoice.PaidTotal = invoice.Payments.Where(p => !p.IsRemoved).Sum(p => p.Amount);
            invoice.CreditedTotal = invoices.Values.Where(i => i.CreditsId == from.Id).Sum(i => -i.GrossTotal);
            invoice.Settle();
        }

        // The few steps of this installation so far, such as the first sign-in, go after the imported trail.
        var here = await db.AuditEntries.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
        await db.AuditEntries.ExecuteDeleteAsync(ct);
        db.AuditEntries.AddRange(data.Audit.Select(a => new AuditEntry
        {
            Id = a.Id,
            Utc = a.At,
            ActorId = Person(a.Actor),
            ActorName = a.ActorName,
            Action = a.Action,
            SubjectId = Person(a.Subject),
            Target = MapPeople(a.Target, Number),
            Detail = a.Detail,
        }));
        await WriteAsync(db, ct);
        if (db.Database.IsNpgsql())
        {
            // PostgreSQL does not count the given ids; SQLite does.
            foreach (var table in new[] { "Customers", "Invoices", "InvoiceRows", "Payments", "AuditEntries" })
            {
#pragma warning disable EF1002 // The names are the constants above.
                await db.Database.ExecuteSqlRawAsync(
                    $"""SELECT setval(s, GREATEST(nextval(s), (SELECT COALESCE(MAX("Id"), 1) FROM "{table}"))) FROM pg_get_serial_sequence('"{table}"', 'Id') AS s""", ct);
#pragma warning restore EF1002
            }
        }
        foreach (var row in here)
        {
            row.Id = 0;
            db.AuditEntries.Add(row);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        var matched = emails.Count(existing.ContainsKey);
        return new(blocking, matched, users.Count - matched);
    }

    /// <summary>The invoice as a draft, still without its number.</summary>
    private static Invoice Draft(ExportInvoice i, Func<string?, int?> person)
    {
        var buyer = i.Buyer.Copy();
        buyer.BusinessKey = Buyer.Key(buyer.BusinessId);
        return new()
        {
            Id = i.Id,
            Uid = i.Uid,
            Kind = i.Kind,
            Title = i.Title,
            Reference = i.Reference,
            Notes = i.Notes,
            Language = i.Language,
            Currency = i.Currency,
            PricesIncludeVat = i.PricesIncludeVat,
            ExemptNote = i.ExemptNote,
            DeliveryStart = i.DeliveryStart,
            DeliveryDate = i.DeliveryDate,
            PaymentTermDays = i.PaymentTermDays,
            CustomerId = i.CustomerId,
            Buyer = buyer,
            BuyerSource = To(i.BuyerSource),
            Project = To(i.Project),
            Source = To(i.Source),
            CreditsId = i.Credits,
            CreditReason = i.CreditReason,
            Seller = i.Seller?.Copy() ?? new(),
            ReferenceNumber = i.ReferenceNumber,
            IssueDate = i.IssueDate,
            DueDate = i.DueDate,
            IssuedUtc = i.IssuedAt,
            IssuedById = person(i.IssuedBy),
            IssuedByName = i.IssuedByName,
            NetTotal = i.Net,
            VatTotal = i.Vat,
            GrossTotal = i.Gross,
            CreatedUtc = i.CreatedAt,
            CreatedById = person(i.CreatedBy),
            UpdatedUtc = i.UpdatedAt,
            Version = i.Version,
            Rows =
            [
                .. i.Rows.Select((r, index) => new InvoiceRow
                {
                    Id = r.Id,
                    Position = index + 1,
                    Name = r.Name,
                    Description = r.Description,
                    Quantity = r.Quantity,
                    Unit = r.Unit,
                    UnitPrice = r.UnitPrice,
                    DiscountPercent = r.DiscountPercent,
                    VatKind = r.VatKind,
                    VatRate = r.VatRate,
                    Amount = r.Amount,
                    SourceRowId = r.SourceRowId,
                    CreditsRowId = r.CreditsRowId,
                    Hours = [.. r.Hours.Select(h => new HourClaim { App = h.App, EntryId = h.EntryId, EntryVersion = h.EntryVersion, Date = h.Date, Minutes = h.Minutes, ReleasedUtc = h.ReleasedAt })],
                }),
            ],
            Vat = [.. i.VatTotals.Select(v => new InvoiceVat { Kind = v.Kind, Rate = v.Rate, Net = v.Net, Vat = v.Vat })],
        };
    }

    /// <summary>Saves, after checking that every text and number fits its column. SQLite would take a longer text without a word.</summary>
    private static async Task WriteAsync(InvoicingDbContext db, CancellationToken ct)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            foreach (var property in entry.Metadata.GetFlattenedProperties())
            {
                Check(entry.CurrentValues[property] switch
                {
                    string text => text.Length <= (property.GetMaxLength() ?? int.MaxValue) && !text.Contains('\0', StringComparison.Ordinal),
                    decimal number => Math.Abs(number) <= MaxTotal && Money.HasDecimals(number, 4),
                    _ => true,
                }, $"{entry.Metadata.ClrType.Name}: {property.Name} does not fit");
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static ExportReference? From(RecordRef reference) => reference is { App: { } app, Id: { } id } ? new(app, id, reference.Title, reference.Url) : null;

    private static RecordRef To(ExportReference? reference) => reference is null ? new() : new() { App = reference.App, Id = reference.Id, Title = reference.Title, Url = reference.Url };

    private static bool Reference(ExportReference? reference) =>
        reference is null || (SuiteIds.IsApp(reference.App) && SuiteIds.IsId(reference.Id) && (reference.Url is null || IsHttpUrl(reference.Url)));

    /// <summary>
    /// The person's number in a step of the audit trail ("user:12") changed to the document's ref or back, because people
    /// get new numbers in another installation.
    /// </summary>
    private static string? MapPeople(string? target, Func<string, string> map) => target is null ? null : PersonPattern().Replace(target, m => "user:" + map(m.Groups[1].Value));

    private static void Unique(string kind, IEnumerable<(int Id, Guid Uid)> rows)
    {
        var (ids, uids) = (new HashSet<int>(), new HashSet<Guid>());
        foreach (var (id, uid) in rows)
        {
            Check(id > 0 && ids.Add(id) && uid != Guid.Empty && uids.Add(uid), $"{kind}: every id and uid must be there once");
        }
    }

    private static bool Zone(string id) => id.Length <= 64 && ZoneClock.TryFindZone(id, out var zone) && zone.HasIanaId;

    private static bool Utc(DateTime time) => time.Kind == DateTimeKind.Utc;

    internal static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static void Check(bool valid, string problem)
    {
        if (!valid)
        {
            throw new InvalidDocumentException(problem + ".");
        }
    }

    [GeneratedRegex(@"^user:(\w+)\z")]
    private static partial Regex PersonPattern();

    [GeneratedRegex(@"^[a-z_]+\.[a-z_]+\z")]
    private static partial Regex ActionPattern();
}
