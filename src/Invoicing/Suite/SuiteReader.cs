using System.Globalization;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Suite;

/// <summary>What the dashboard shows about invoices. Everyone with a role sees every invoice, as on the pages.</summary>
public sealed class SuiteReader(IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite)
{
    public const string Overdue = "invoice_overdue";
    public const string Paid = "invoice_paid";

    /// <summary>Steps of others that the feed tells, with the key of the title.</summary>
    private static readonly string[] Steps = ["invoice.issued", "invoice.credited", "invoice.received", "payment.added"];

    /// <summary>Overdue and unpaid invoices and drafts, counted with the queries of the invoice list.</summary>
    public async Task<List<SummaryItem>> SummaryAsync(SuiteCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var today = await clocks.TodayAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var overdue = await InvoiceService.Overdue(db.Invoices, today).CountAsync(ct);
        var unpaid = await InvoiceService.Unpaid(db.Invoices).CountAsync(ct);
        var drafts = await db.Invoices.CountAsync(i => i.Status == InvoiceStatus.Draft, ct);
        SummaryItem Item(string id, int value, string tone, string filter) => new(id, caller.T("suite." + id), value, value > 0 ? tone : "neutral", $"{suite.PublicUrl}/?filter={filter}");
        return [Item("overdue", overdue, "danger", "overdue"), Item("unpaid", unpaid, "neutral", "unpaid"), Item("drafts", drafts, "neutral", "drafts")];
    }

    /// <summary>
    /// Unpaid invoices on their due dates. An invoice stays on its day until it is settled. With <paramref name="all"/>
    /// everybody's, otherwise those that the person made or issued.
    /// </summary>
    public async Task<List<FeedItem>> AgendaAsync(SuiteCaller caller, DateOnly from, DateOnly to, ZoneClock clock, bool all, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(clock);
        // The organisation's day tells what is overdue, as in the summary and on the pages.
        var (today, me) = (await clocks.TodayAsync(ct), caller.User.Id);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invoices = await InvoiceService.Unpaid(db.Invoices.AsNoTracking()).Where(i => i.DueDate >= from && i.DueDate <= to && (all || i.CreatedById == me || i.IssuedById == me))
            .OrderBy(i => i.DueDate).ToListAsync(ct);
        // The nearest days are kept.
        return [.. invoices.OrderBy(i => Math.Abs(i.DueDate!.Value.DayNumber - today.DayNumber)).ThenBy(i => i.Id).Take(SuiteApi.MaxAgendaItems).OrderBy(i => i.DueDate).ThenBy(i => i.Id)
            .Select(i => new FeedItem($"due:{Id(i.Id)}", "agenda", Rfc3339(clock.StartOfDay(i.DueDate!.Value), clock.Zone), true,
                Limit(caller.T(i.DueDate < today ? "suite.agenda.overdue" : "suite.agenda.due", i.Number, i.Buyer.Name), 160), Detail(caller, i),
                i.DueDate < today ? "danger" : i.DueDate == today ? "warning" : "neutral", InvoiceDrafts.Page(suite, i.Id), IsMine(i, me)))];
    }

    /// <summary>The due dates of the day, and what others did on it: invoices issued and credited, drafts received and payments recorded.</summary>
    public async Task<List<FeedItem>> FeedAsync(SuiteCaller caller, DateOnly day, ZoneClock clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(clock);
        var (start, end, now, me) = (clock.StartOfDay(day), clock.StartOfDay(day.AddDays(1)), clock.UtcNow, caller.User.Id);
        var due = await AgendaAsync(caller, day, day, clock, all: true, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var steps = await db.AuditEntries.AsNoTracking().Where(a => a.Utc >= start && a.Utc < end && a.Utc <= now && a.ActorId != me && Steps.Contains(a.Action))
            .OrderByDescending(a => a.Id).Take(SuiteApi.MaxFeedItems).ToListAsync(ct);
        var numbers = steps.Select(Number).Distinct().ToList();
        var invoices = await db.Invoices.AsNoTracking().Where(i => numbers.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        return [.. due.Concat(steps.OrderBy(s => s.Utc).ThenBy(s => s.Id).Where(s => invoices.ContainsKey(Number(s))).Select(s =>
        {
            var invoice = invoices[Number(s)];
            return new FeedItem($"step:{Id(s.Id)}", "activity", Rfc3339(s.Utc, clock.Zone), false,
                Limit(caller.T("suite.feed." + s.Action.Replace('.', '_'), invoice.Number ?? invoice.Title, invoice.Buyer.Name), 160), Limit(s.ActorName, 200),
                s.Action == "payment.added" ? "good" : "neutral", InvoiceDrafts.Page(suite, invoice.Id), IsMine(invoice, me));
        })).Take(SuiteApi.MaxFeedItems)];
    }

    public static List<NotificationKind> Kinds(SuiteCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return [new(Overdue, caller.T("suite.kind." + Overdue)), new(Paid, caller.T("suite.kind." + Paid))];
    }

    /// <summary>
    /// The person's own invoices, that they made or issued: one that became overdue, from the day after its due date, and
    /// one whose last payment somebody else recorded.
    /// </summary>
    public async Task<List<NotificationItem>> NotificationsAsync(SuiteCaller caller, DateTime since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var (clock, today, me) = (await clocks.ForAsync(caller.Actor, ct), await clocks.TodayAsync(ct), caller.User.Id);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var mine = db.Invoices.AsNoTracking().Where(i => i.CreatedById == me || i.IssuedById == me);
        var found = new List<(DateTime At, NotificationItem Item)>();
        var oldest = DateOnly.FromDateTime(since).AddDays(-2);
        foreach (var invoice in await InvoiceService.Overdue(mine, today).Where(i => i.DueDate >= oldest).ToListAsync(ct))
        {
            // It arose when the day began, by the organisation's clock, but never after now by the person's.
            var at = clock.StartOfDay(invoice.DueDate!.Value.AddDays(1));
            found.Add((at < clock.UtcNow ? at : clock.UtcNow, new($"overdue:{Id(invoice.Id)}", Overdue, "warning", Limit(caller.T("suite.agenda.overdue", invoice.Number, invoice.Buyer.Name), 160),
                Detail(caller, invoice), Rfc3339(at < clock.UtcNow ? at : clock.UtcNow, clock.Zone), InvoiceDrafts.Page(suite, invoice.Id))));
        }
        var paid = await mine.Where(i => i.Settlement == Settlement.Paid && i.UpdatedUtc >= since)
            .Select(i => new { Invoice = i, Last = i.Payments.Where(p => p.RemovedUtc == null).OrderByDescending(p => p.Id).FirstOrDefault() }).ToListAsync(ct);
        foreach (var row in paid.Where(r => r.Last is not null && r.Last.CreatedById != me))
        {
            found.Add((row.Last!.CreatedUtc, new($"paid:{Id(row.Invoice.Id)}", Paid, "info", Limit(caller.T("suite.notice.paid", row.Invoice.Number, row.Invoice.Buyer.Name), 160),
                Limit(row.Last.CreatedByName, 200), Rfc3339(row.Last.CreatedUtc, clock.Zone), InvoiceDrafts.Page(suite, row.Invoice.Id))));
        }
        return [.. found.Where(f => f.At >= since && f.At <= clock.UtcNow).OrderByDescending(f => f.At).ThenBy(f => f.Item.Id, StringComparer.Ordinal).Take(SuiteApi.MaxNotifications).Select(f => f.Item)];
    }

    private static bool IsMine(Invoice invoice, int me) => invoice.CreatedById == me || invoice.IssuedById == me;

    private static string Detail(SuiteCaller caller, Invoice invoice) =>
        Limit($"{Formats.Money(invoice.OpenAmount, caller.Language)}{(invoice.Title.Length > 0 ? " · " + invoice.Title : "")}", 200);

    /// <summary>The invoice of a step, whose target is "invoice:12".</summary>
    private static int Number(AuditEntry step) => int.TryParse(step.Target?.Split(':')[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>With the offset, to the second: 2026-12-07T10:00:00+02:00.</summary>
    private static string Rfc3339(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    internal static string Limit(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }
        var cut = char.IsHighSurrogate(text[max - 2]) ? max - 2 : max - 1;
        return text[..cut].TrimEnd() + "…";
    }
}
