using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Work;

/// <summary>The invoices and the payments of a period, and the VAT by rate.</summary>
public sealed record PeriodReport(DateOnly From, DateOnly To, IReadOnlyList<Invoice> Invoices, IReadOnlyList<(Payment Payment, Invoice Invoice)> Payments, IReadOnlyList<VatTotal> Vat);

/// <summary>Reports by period: invoices by their date, payments by the day of the payment. Everyone signed in reads them. Example data is left out.</summary>
public sealed class ReportService(IDbContextFactory<InvoicingDbContext> dbFactory)
{
    /// <summary>The longest period, from the first day to the last.</summary>
    public const int MaxDays = 1100;

    public async Task<PeriodReport> PeriodAsync(Actor actor, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (to < from || to.DayNumber - from.DayNumber > MaxDays)
        {
            throw new WorkException("period");
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invoices = await db.Invoices.AsNoTrackingWithIdentityResolution().Include(i => i.Vat).Include(i => i.Credits)
            .Where(i => i.Status == InvoiceStatus.Issued && !i.IsDemo && i.IssueDate >= from && i.IssueDate <= to).OrderBy(i => i.Sequence).AsSplitQuery().ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().Where(p => p.RemovedUtc == null && p.Date >= from && p.Date <= to)
            .Join(db.Invoices.AsNoTracking().Where(i => !i.IsDemo), p => p.InvoiceId, i => i.Id, (p, i) => new { Payment = p, Invoice = i })
            .OrderBy(r => r.Payment.Date).ThenBy(r => r.Payment.Id).ToListAsync(ct);
        var vat = invoices.SelectMany(i => i.Vat).GroupBy(v => (v.Kind, v.Rate)).OrderBy(g => g.Key.Kind).ThenByDescending(g => g.Key.Rate)
            .Select(g => new VatTotal(g.Key.Kind, g.Key.Rate, g.Sum(v => v.Net), g.Sum(v => v.Vat))).ToList();
        return new(from, to, invoices, [.. payments.Select(r => (r.Payment, r.Invoice))], vat);
    }
}
