using System.Globalization;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Reports;
using Invoicing.Suite;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Work;

/// <summary>What the list shows.</summary>
public enum InvoiceFilter
{
    All,
    Drafts,
    Unpaid,
    Overdue,
    Paid,
    CreditNotes,
}

/// <summary>What the app that has the hours said just before issuing.</summary>
/// <param name="Versions">The current version of each entry that is still approved, by app and id; null when the app did not answer.</param>
/// <param name="Unchecked">The person chose to issue without the check.</param>
public sealed record HoursCheck(IReadOnlyDictionary<(string App, string EntryId), int>? Versions, bool Unchecked = false);

/// <summary>A part of a row that is credited, by amount. The amount includes VAT when the invoice's prices do.</summary>
public sealed record CreditPart(int RowId, decimal Amount);

/// <summary>An invoice with the invoices that belong to it.</summary>
public sealed record InvoiceView(Invoice Invoice, IReadOnlyList<Invoice> CreditNotes, IReadOnlyDictionary<int, decimal> CreditedByRow, string? Sha256);

/// <summary>
/// Drafts, issuing, credit notes and payments. Everyone signed in reads; editors and administrators change. Everything
/// that gives a number or moves money happens in one transaction, in line with the others.
/// </summary>
public sealed class InvoiceService(IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks)
{
    public const int PageSize = 50;

    /// <summary>The page of the list that fits the filter and the search, the newest first, and whether there are more.</summary>
    public async Task<(List<Invoice> Items, bool More)> ListAsync(Actor actor, InvoiceFilter filter, string? search, int page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var today = await clocks.TodayAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var query = db.Invoices.AsNoTracking();
        query = filter switch
        {
            InvoiceFilter.Drafts => query.Where(i => i.Status == InvoiceStatus.Draft),
            InvoiceFilter.Unpaid => Unpaid(query),
            InvoiceFilter.Overdue => Overdue(query, today),
            InvoiceFilter.Paid => query.Where(i => i.Status == InvoiceStatus.Issued && i.Kind == InvoiceKind.Invoice && i.Settlement == Settlement.Paid),
            InvoiceFilter.CreditNotes => query.Where(i => i.Kind == InvoiceKind.CreditNote),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL, where the database's own lower() is used.
            var text = search.Trim().ToLowerInvariant();
            query = query.Where(i => i.Title.ToLower().Contains(text) || i.Buyer.Name.ToLower().Contains(text) || i.Number!.ToLower().Contains(text)
                || i.Reference!.ToLower().Contains(text) || i.ReferenceNumber!.Contains(text));
#pragma warning restore CA1304, CA1311, CA1862
        }
        // Drafts first, because they wait for somebody.
        var items = await query.OrderBy(i => i.Status).ThenByDescending(i => i.IssueDate).ThenByDescending(i => i.Id)
            .Skip(Math.Max(0, page) * PageSize).Take(PageSize + 1).ToListAsync(ct);
        return (items[..Math.Min(items.Count, PageSize)], items.Count > PageSize);
    }

    /// <summary>Issued invoices that wait for money. The lists, the summary and the agenda all use these two.</summary>
    public static IQueryable<Invoice> Unpaid(IQueryable<Invoice> invoices) =>
        invoices.Where(i => i.Status == InvoiceStatus.Issued && i.Kind == InvoiceKind.Invoice && (i.Settlement == Settlement.Open || i.Settlement == Settlement.PartiallyPaid));

    public static IQueryable<Invoice> Overdue(IQueryable<Invoice> invoices, DateOnly today) => Unpaid(invoices).Where(i => i.DueDate < today);

    public async Task<InvoiceView> GetAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invoice = await Whole(db.Invoices.AsNoTrackingWithIdentityResolution()).Include(i => i.Credits).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new WorkException("not_found");
        var notes = await db.Invoices.AsNoTracking().Include(i => i.Rows).Where(i => i.CreditsId == id).OrderBy(i => i.Id).ToListAsync(ct);
        return new(invoice, notes, CreditedRows(notes), await db.InvoiceFiles.Where(f => f.InvoiceId == id).Select(f => f.Sha256).SingleOrDefaultAsync(ct));
    }

    /// <summary>The steps of an invoice in the audit trail, the newest first.</summary>
    public async Task<List<AuditEntry>> HistoryAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var target = Audit.Invoice(id);
        return await db.AuditEntries.AsNoTracking().Where(a => a.Target == target).OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
    }

    /// <summary>Which of the time entries or journeys are on a live invoice, with the invoice.</summary>
    public async Task<Dictionary<string, Invoice>> ClaimedAsync(Actor actor, string app, IReadOnlyCollection<string> entries, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.HourClaims.AsNoTracking().Where(h => h.App == app && h.ReleasedUtc == null && entries.Contains(h.EntryId))
            .Join(db.Invoices, h => h.Row.InvoiceId, i => i.Id, (h, i) => new { h.EntryId, Invoice = i }).ToDictionaryAsync(h => h.EntryId, h => h.Invoice, ct);
    }

    /// <summary>An empty form with the organisation's own payment term.</summary>
    public async Task<InvoiceForm> NewFormAsync(string language, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return new() { Language = Text.Normalize(language), PaymentTermDays = (await db.Settings.AsNoTracking().SingleAsync(ct)).PaymentTermDays, Rows = [new()] };
    }

    /// <summary>Saves a draft, a new one when <paramref name="id"/> is null. Hours can only be added with new rows.</summary>
    public async Task<int> SaveDraftAsync(Actor actor, int? id, int version, InvoiceForm form, CancellationToken ct = default)
    {
        Access.RequireEditor(actor);
        ArgumentNullException.ThrowIfNull(form);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Invoice invoice;
        if (id is { } existing)
        {
            invoice = await DraftAsync(db, existing, version, ct);
        }
        else
        {
            invoice = new() { CreatedUtc = clocks.UtcNow, CreatedById = actor.UserId, Version = 0 };
            db.Invoices.Add(invoice);
        }
        await ApplyAsync(db, invoice, form, ct);
        invoice.Version++;
        invoice.UpdatedUtc = clocks.UtcNow;
        await SaveAsync(db, ct);
        Audit.Add(db, actor, clocks.UtcNow, id is null ? "invoice.created" : "invoice.updated", null, Audit.Invoice(invoice.Id),
            string.Create(CultureInfo.InvariantCulture, $"rows:{invoice.Rows.Count} total:{Audit.Amount(invoice.GrossTotal)} hours:{invoice.Rows.Sum(r => r.Hours.Count)}"));
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        return invoice.Id;
    }

    /// <summary>Deletes a draft. Its hours and the rows of its source are free again.</summary>
    public async Task DeleteDraftAsync(Actor actor, int id, int version, CancellationToken ct = default)
    {
        Access.RequireEditor(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var invoice = await DraftAsync(db, id, version, ct);
        Audit.Add(db, actor, clocks.UtcNow, "invoice.deleted", null, Audit.Invoice(id),
            string.Create(CultureInfo.InvariantCulture, $"total:{Audit.Amount(invoice.GrossTotal)} hours:{invoice.Rows.Sum(r => r.Hours.Count)}"));
        db.Invoices.Remove(invoice);
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>What the draft still needs, and the seller's details and dates it would get now.</summary>
    public async Task<IReadOnlyList<string>> ProblemsAsync(Invoice invoice, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        return IssueCheck.Problems(invoice, settings.Seller, await db.VatRates.AsNoTracking().ToListAsync(ct), await clocks.TodayAsync(ct));
    }

    /// <summary>
    /// Gives the draft its number and date, and makes and keeps its PDF, all in one transaction: when anything fails, no
    /// number is used. Hours must have been checked with the app that has them.
    /// </summary>
    public async Task<Invoice> IssueAsync(Actor actor, int id, int version, HoursCheck? hours = null, CancellationToken ct = default)
    {
        Access.RequireEditor(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, 0, ct);
        var invoice = await DraftAsync(db, id, version, ct);
        var settings = await db.Settings.SingleAsync(ct);
        var today = await clocks.TodayAsync(ct);
        if (IssueCheck.Problems(invoice, settings.Seller, await db.VatRates.AsNoTracking().ToListAsync(ct), today) is [var problem, ..])
        {
            throw new WorkException(problem);
        }
        CheckHours(invoice, hours);
        await FinishAsync(db, actor.UserId, actor.Name, invoice, settings, today, clocks.UtcNow, ct);
        Audit.Add(db, actor, clocks.UtcNow, "invoice.issued", null, Audit.Invoice(id),
            $"number:{invoice.Number} total:{Audit.Amount(invoice.GrossTotal)}{(hours is { Unchecked: true } && invoice.Rows.Exists(r => r.Hours.Count > 0) ? " hours:unchecked" : "")}");
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        return invoice;
    }

    /// <summary>
    /// Makes and issues a credit note of parts of an issued invoice. Hours of the rows that are credited in full become
    /// free only with <paramref name="freeHours"/>.
    /// </summary>
    public async Task<int> CreditAsync(Actor actor, int id, IReadOnlyCollection<CreditPart> parts, string? reason, bool freeHours, CancellationToken ct = default)
    {
        Access.RequireEditor(actor);
        ArgumentNullException.ThrowIfNull(parts);
        var why = Input.Required(reason, 500, "credit_reason");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, 0, ct);
        await Constraints.LockAsync(db, id, ct);
        var original = await Whole(db.Invoices).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new WorkException("not_found");
        if (original.IsDraft || original.Kind != InvoiceKind.Invoice)
        {
            throw new WorkException("credit_state");
        }
        var earlier = await db.Invoices.AsNoTracking().Include(i => i.Rows).Include(i => i.Vat).Where(i => i.CreditsId == id).ToListAsync(ct);
        var credited = CreditedRows(earlier);
        var wanted = parts.GroupBy(p => p.RowId).ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));
        if (wanted.Keys.Except(original.Rows.Select(r => r.Id)).Any() || wanted.Values.Any(a => !Money.HasDecimals(a, 2)))
        {
            throw new WorkException("credit_too_large");
        }
        var rows = original.Rows.OrderBy(r => r.Position).Select(r => (Row: r, Part: new CreditRow(r.VatKind, r.VatRate, r.Amount, credited.GetValueOrDefault(r.Id), wanted.GetValueOrDefault(r.Id)))).ToList();
        var (problem, totals) = CreditMath.Calculate([.. rows.Select(r => r.Part)], [.. original.Vat.Select(v => v.Total)],
            [.. earlier.SelectMany(e => e.Vat).Select(v => v.Total with { Net = -v.Net, Vat = -v.Vat })], original.PricesIncludeVat);
        if (problem != CreditProblem.None)
        {
            throw new WorkException(problem == CreditProblem.Empty ? "credit_empty" : "credit_too_large");
        }

        var today = await clocks.TodayAsync(ct);
        var note = new Invoice
        {
            Kind = InvoiceKind.CreditNote,
            CreditsId = id,
            Credits = original,
            CreditReason = why,
            Title = original.Title,
            Reference = original.Reference,
            Language = original.Language,
            Currency = original.Currency,
            PricesIncludeVat = original.PricesIncludeVat,
            ExemptNote = original.ExemptNote,
            DeliveryStart = original.DeliveryStart,
            DeliveryDate = original.DeliveryDate ?? original.IssueDate,
            PaymentTermDays = 0,
            CustomerId = original.CustomerId,
            Buyer = original.Buyer.Copy(),
            BuyerSource = original.BuyerSource.Copy(),
            Project = original.Project.Copy(),
            NetTotal = -totals.Sum(t => t.Net),
            VatTotal = -totals.Sum(t => t.Vat),
            GrossTotal = -totals.Sum(t => t.Gross),
            CreatedUtc = clocks.UtcNow,
            CreatedById = actor.UserId,
            UpdatedUtc = clocks.UtcNow,
            IsDemo = original.IsDemo,
        };
        foreach (var (row, part) in rows.Where(r => r.Part.Credit != 0m))
        {
            // A whole row is taken back as it was; a part of one as a single amount.
            var whole = part.Credit == part.Amount;
            note.Rows.Add(new()
            {
                Position = note.Rows.Count + 1,
                Name = row.Name,
                Description = row.Description,
                Quantity = whole ? -row.Quantity : -1m,
                Unit = whole ? row.Unit : null,
                UnitPrice = whole ? row.UnitPrice : part.Credit,
                DiscountPercent = whole ? row.DiscountPercent : 0m,
                VatKind = row.VatKind,
                VatRate = row.VatRate,
                Amount = -part.Credit,
                CreditsRowId = row.Id,
            });
        }
        note.Vat = [.. totals.Select(t => new InvoiceVat { Kind = t.Kind, Rate = t.Rate, Net = -t.Net, Vat = -t.Vat })];
        db.Invoices.Add(note);
        await SaveAsync(db, ct);

        var settings = await db.Settings.SingleAsync(ct);
        // The seller of the invoice, also when the settings have changed since.
        await FinishAsync(db, actor.UserId, actor.Name, note, settings, today, clocks.UtcNow, ct, original.Seller);
        original.CreditedTotal -= note.GrossTotal;
        original.Settle();
        original.Version++;
        original.UpdatedUtc = clocks.UtcNow;
        var freed = 0;
        if (freeHours)
        {
            foreach (var hour in rows.Where(r => r.Part.Credit != 0m && r.Part.Credit == r.Part.Remaining).SelectMany(r => r.Row.Hours).Where(h => h.ReleasedUtc is null))
            {
                hour.ReleasedUtc = clocks.UtcNow;
                freed++;
            }
        }
        Audit.Add(db, actor, clocks.UtcNow, "invoice.credited", null, Audit.Invoice(id),
            string.Create(CultureInfo.InvariantCulture, $"credit_note:{note.Id} number:{note.Number} total:{Audit.Amount(-note.GrossTotal)} freed_hours:{freed}"));
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
        return note.Id;
    }

    /// <summary>Records money received, or paid back with a negative amount when too much has been paid.</summary>
    public Task AddPaymentAsync(Actor actor, int id, DateOnly date, decimal amount, string? note, CancellationToken ct = default) =>
        SettleAsync(actor, id, async (db, invoice) =>
        {
            var text = Input.Optional(note, Payment.NoteMaxLength);
            if (amount == 0m || !Money.HasDecimals(amount, 2))
            {
                throw new WorkException("payment_amount");
            }
            if (amount > 0m ? amount > invoice.OpenAmount : amount < Math.Min(0m, invoice.OpenAmount))
            {
                throw new WorkException(amount > 0m ? "payment_too_large" : "refund_too_large");
            }
            if (date > await clocks.TodayAsync(ct) || date < invoice.IssueDate!.Value.AddYears(-5))
            {
                throw new WorkException("payment_date");
            }
            invoice.Payments.Add(new() { Date = date, Amount = amount, Note = text, CreatedUtc = clocks.UtcNow, CreatedById = actor.UserId, CreatedByName = actor.Name });
            return ("payment.added", $"amount:{Audit.Amount(amount)} date:{date:yyyy-MM-dd}");
        }, ct);

    /// <summary>Marks a payment removed. It stays on the page with who removed it and why.</summary>
    public Task RemovePaymentAsync(Actor actor, int id, int paymentId, string? reason, CancellationToken ct = default) =>
        SettleAsync(actor, id, (_, invoice) =>
        {
            var why = Input.Required(reason, Payment.NoteMaxLength, "payment_reason");
            var payment = invoice.Payments.Find(p => p.Id == paymentId && !p.IsRemoved) ?? throw new WorkException("not_found");
            (payment.RemovedUtc, payment.RemovedByName, payment.RemovedReason) = (clocks.UtcNow, actor.Name, why);
            return Task.FromResult(("payment.removed", $"amount:{Audit.Amount(payment.Amount)} date:{payment.Date:yyyy-MM-dd}"));
        }, ct);

    /// <summary>
    /// The PDF: for an issued invoice the one that was kept, after checking that it has not changed; for a draft a preview
    /// that says so.
    /// </summary>
    public async Task<(byte[] Content, string Name)> PdfAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invoice = await Whole(db.Invoices.AsNoTrackingWithIdentityResolution()).Include(i => i.Credits).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new WorkException("not_found");
        if (!invoice.IsDraft)
        {
            var file = await db.InvoiceFiles.AsNoTracking().SingleAsync(f => f.InvoiceId == id, ct);
            return InvoicePdf.Hash(file.Content) == file.Sha256 ? (file.Content, FileName(invoice)) : throw new WorkException("pdf_changed");
        }
        invoice.Seller = (await db.Settings.AsNoTracking().SingleAsync(ct)).Seller;
        invoice.IssueDate = await clocks.TodayAsync(ct);
        invoice.DueDate = invoice.IssueDate.Value.AddDays(invoice.PaymentTermDays);
        SetTotals(invoice);
        return (InvoicePdf.Render(invoice), FileName(invoice));
    }

    /// <summary>How much of each row credit notes have taken, with the sign of the row.</summary>
    internal static Dictionary<int, decimal> CreditedRows(IEnumerable<Invoice> creditNotes) =>
        creditNotes.Where(n => !n.IsDraft).SelectMany(n => n.Rows).Where(r => r.CreditsRowId is not null).GroupBy(r => r.CreditsRowId!.Value).ToDictionary(g => g.Key, g => -g.Sum(r => r.Amount));

    internal static IQueryable<Invoice> Whole(IQueryable<Invoice> invoices) =>
        invoices.Include(i => i.Rows).ThenInclude(r => r.Hours).Include(i => i.Vat).Include(i => i.Payments).AsSplitQuery();

    /// <summary>The numbers, the dates, the seller and the PDF. The caller has the lock and saves the rest.</summary>
    internal static async Task FinishAsync(InvoicingDbContext db, int issuerId, string issuerName, Invoice invoice, Settings settings, DateOnly today, DateTime utcNow, CancellationToken ct, Seller? seller = null)
    {
        invoice.Seller = (seller ?? settings.Seller).Copy();
        if (invoice.IsDemo)
        {
            // Example invoices never take a number of the real series.
            var used = await db.Invoices.CountAsync(i => i.IsDemo && i.Number != null, ct);
            invoice.Number = string.Create(CultureInfo.InvariantCulture, $"{Text.Get(invoice.Language, "demo.number")}-{used + 1}");
            invoice.ReferenceNumber = null;
        }
        else
        {
            invoice.Sequence = settings.NextNumber;
            invoice.Number = settings.NumberPrefix + settings.NextNumber.ToString(CultureInfo.InvariantCulture);
            invoice.ReferenceNumber = invoice.Kind == InvoiceKind.Invoice ? BankReference.Create(settings.NextNumber) : null;
            settings.NextNumber++;
        }
        invoice.IssueDate = today;
        invoice.DueDate = today.AddDays(invoice.PaymentTermDays);
        invoice.IssuedUtc = utcNow;
        invoice.IssuedById = issuerId;
        invoice.IssuedByName = issuerName;
        if (invoice.Kind == InvoiceKind.Invoice)
        {
            SetTotals(invoice);
        }
        var pdf = InvoicePdf.Render(invoice);
        db.InvoiceFiles.Add(new() { InvoiceId = invoice.Id, Content = pdf, Sha256 = InvoicePdf.Hash(pdf) });
        // The parts first: the database takes none after the status changes.
        await SaveAsync(db, ct);
        invoice.Status = InvoiceStatus.Issued;
        invoice.Version++;
        invoice.UpdatedUtc = utcNow;
        await SaveAsync(db, ct);
    }

    internal static void SetTotals(Invoice invoice)
    {
        var rows = invoice.Rows.OrderBy(r => r.Position).ToList();
        var totals = InvoiceMath.Calculate([.. rows.Select(r => r.Input)], invoice.PricesIncludeVat);
        foreach (var (row, amount) in rows.Zip(totals.Rows))
        {
            row.Amount = amount;
        }
        (invoice.NetTotal, invoice.VatTotal, invoice.GrossTotal) = (totals.Net, totals.VatAmount, totals.Gross);
        invoice.Vat.Clear();
        invoice.Vat.AddRange(totals.Vat.Select(v => new InvoiceVat { Kind = v.Kind, Rate = v.Rate, Net = v.Net, Vat = v.Vat }));
    }

    /// <summary>Saves, and tells a rule that the database refused in the person's words.</summary>
    internal static async Task SaveAsync(InvoicingDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e)
        {
            throw new WorkException(Constraints.Violated(e) switch
            {
                Constraints.HourTwice => "hours_taken",
                Constraints.Locked => "invoice_locked",
                _ => "conflict",
            });
        }
    }

    private async Task SettleAsync(Actor actor, int id, Func<InvoicingDbContext, Invoice, Task<(string Action, string Detail)>> change, CancellationToken ct)
    {
        Access.RequireEditor(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, id, ct);
        var invoice = await db.Invoices.Include(i => i.Payments).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new WorkException("not_found");
        if (invoice.IsDraft || invoice.Kind != InvoiceKind.Invoice)
        {
            throw new WorkException("payment_state");
        }
        var (action, detail) = await change(db, invoice);
        invoice.PaidTotal = invoice.Payments.Where(p => !p.IsRemoved).Sum(p => p.Amount);
        invoice.Settle();
        invoice.Version++;
        invoice.UpdatedUtc = clocks.UtcNow;
        Audit.Add(db, actor, clocks.UtcNow, action, null, Audit.Invoice(id), detail);
        await SaveAsync(db, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<Invoice> DraftAsync(InvoicingDbContext db, int id, int version, CancellationToken ct)
    {
        await Constraints.LockAsync(db, id, ct);
        var invoice = await Whole(db.Invoices).SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new WorkException("not_found");
        return !invoice.IsDraft ? throw new WorkException("invoice_locked") : invoice.Version != version ? throw new WorkException("conflict") : invoice;
    }

    private static async Task ApplyAsync(InvoicingDbContext db, Invoice invoice, InvoiceForm form, CancellationToken ct)
    {
        invoice.Title = Input.Optional(form.Title, 200) ?? "";
        invoice.Reference = Input.Optional(form.Reference, 100);
        invoice.Notes = Input.Optional(form.Notes, Invoice.NotesMaxLength);
        invoice.Language = Text.Normalize(form.Language);
        invoice.PricesIncludeVat = form.PricesIncludeVat;
        invoice.ExemptNote = Input.Optional(form.ExemptNote, 300);
        if (form.DeliveryStart is { } start && (form.DeliveryDate is not { } end || end < start))
        {
            throw new WorkException("delivery");
        }
        (invoice.DeliveryStart, invoice.DeliveryDate) = (form.DeliveryStart == form.DeliveryDate ? null : form.DeliveryStart, form.DeliveryDate);
        invoice.PaymentTermDays = form.PaymentTermDays is >= 0 and <= 365 ? form.PaymentTermDays : throw new WorkException("payment_term");
        if (form.CustomerId is { } customer && !await db.Customers.AnyAsync(c => c.Id == customer, ct))
        {
            throw new WorkException("not_found");
        }
        invoice.CustomerId = form.CustomerId;
        invoice.Buyer = Read(form.Buyer);
        invoice.BuyerSource = form.BuyerSource.Copy();
        invoice.Project = form.Project.Copy();
        if (form.Rows.Count > Invoice.MaxRows)
        {
            throw new WorkException("too_many_rows");
        }

        var kept = form.Rows.Select(r => r.Id).OfType<int>().ToHashSet();
        if (kept.Except(invoice.Rows.Select(r => r.Id)).Any())
        {
            throw new WorkException("conflict");
        }
        invoice.Rows.RemoveAll(r => !kept.Contains(r.Id));
        var position = 0;
        foreach (var typed in form.Rows)
        {
            var row = typed.Id is { } id ? invoice.Rows.Find(r => r.Id == id)! : null;
            if (row is null)
            {
                row = new() { Hours = [.. typed.Hours.Select(h => new HourClaim { App = h.App, EntryId = h.EntryId, EntryVersion = h.EntryVersion, Date = h.Date, Minutes = h.Minutes })] };
                invoice.Rows.Add(row);
            }
            var numbers = typed.Read() ?? throw new WorkException("row_numbers");
            row.Position = ++position;
            row.Name = Input.Optional(typed.Name, InvoiceRow.NameMaxLength, "row_name") ?? "";
            row.Description = Input.Optional(typed.Description, InvoiceRow.DescriptionMaxLength);
            row.Unit = Input.Optional(typed.Unit, InvoiceRow.UnitMaxLength);
            (row.Quantity, row.UnitPrice, row.DiscountPercent, row.VatKind, row.VatRate) = numbers;
        }
        SetTotals(invoice);
    }

    private static Buyer Read(Buyer typed) => new()
    {
        Name = Input.Optional(typed.Name, 200) ?? "",
        CustomerNumber = Input.Optional(typed.CustomerNumber, 40),
        BusinessId = Input.Optional(typed.BusinessId, 50),
        BusinessKey = Buyer.Key(typed.BusinessId),
        VatId = Input.Optional(typed.VatId, 20),
        ContactPerson = Input.Optional(typed.ContactPerson, 150),
        Email = Input.Optional(typed.Email, 255),
        Phone = Input.Optional(typed.Phone, 50),
        Address = Input.Optional(typed.Address, 500),
        BillingAddress = Input.Optional(typed.BillingAddress, 500),
    };

    /// <summary>Refuses hours that are no longer approved or have changed, and hours that nobody has checked.</summary>
    private static void CheckHours(Invoice invoice, HoursCheck? check)
    {
        // Journeys came in a file, so there is no app to ask.
        var hours = invoice.Rows.SelectMany(r => r.Hours).Where(h => h.App != SuiteJourneys.App).ToList();
        if (hours.Count == 0 || check is { Unchecked: true })
        {
            return;
        }
        if (check?.Versions is not { } versions)
        {
            throw new WorkException("hours_unchecked");
        }
        if (hours.Exists(h => !versions.TryGetValue((h.App, h.EntryId), out var version) || version != h.EntryVersion))
        {
            throw new WorkException("hours_changed");
        }
    }

    private static string FileName(Invoice invoice)
    {
        var name = Text.Get(invoice.Language, invoice.Kind == InvoiceKind.CreditNote ? "pdf.file_credit_note" : "pdf.file_invoice");
        var number = invoice.Number ?? string.Create(CultureInfo.InvariantCulture, $"{Text.Get(invoice.Language, "pdf.file_draft")}-{invoice.Id}");
        return $"{name}-{string.Concat(number.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))}.pdf";
    }
}
