using System.Globalization;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Suite;

/// <summary>
/// The example data that the suite's administrator adds and removes: fictitious customers and their invoices in every
/// state. Every row is marked, and only marked rows are removed. Example invoices have a seller and numbers of their own,
/// so they never take a number of the real series, and their PDF says that they are examples.
/// </summary>
public static class DemoData
{
    public static async Task<int> CountAsync(InvoicingDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Users.CountAsync(u => u.IsDemo, ct) + await db.Customers.CountAsync(c => c.IsDemo, ct) + await db.Invoices.CountAsync(i => i.IsDemo, ct);
    }

    /// <summary>Removes the marked rows. The caller has a transaction. A real invoice of an example customer is kept with its own details.</summary>
    public static async Task RemoveAsync(InvoicingDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Invoices.Where(i => i.IsDemo && i.CreditsId != null).ExecuteDeleteAsync(ct);
        await db.Invoices.Where(i => i.IsDemo).ExecuteDeleteAsync(ct);
        await db.Customers.Where(c => c.IsDemo).ExecuteDeleteAsync(ct);
        await db.AuditEntries.Where(a => a.IsDemo).ExecuteDeleteAsync(ct);
        await db.Users.Where(u => u.IsDemo).ExecuteDeleteAsync(ct);
    }

    /// <summary>The seller of the example invoices.</summary>
    public static Seller Seller(string language) => new()
    {
        Name = Text.Get(language, "demo.seller"),
        BusinessId = "1234567-8",
        VatId = "FI12345678",
        Address = Text.Get(language, "demo.seller_address"),
        Email = "invoices@demo.invalid",
        Phone = "040 000 0000",
        Iban = "FI2112345600000785",
        Bic = "NDEAFIHH",
        Terms = Text.Get(language, "demo.terms"),
    };

    /// <summary>
    /// Adds the set, with days counted from today: an invoice that is overdue, one due today, one partly paid, one partly
    /// credited, one that has been paid, and a draft.
    /// </summary>
    public static async Task AddAsync(InvoicingDbContext db, ZoneClock clock, string language, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        string Example(string key) => Text.Get(language, "demo." + key);
        var (today, seller) = (clock.Today, Seller(language));
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        var maker = new User { Name = Example("person"), Email = Example("person").ToLowerInvariant().Replace(' ', '.') + "@demo.invalid", Role = UserRole.Editor, Locale = language, IsActive = false, IsDemo = true, CreatedUtc = clock.UtcNow };
        db.Users.Add(maker);
        Customer NewCustomer(string key, string businessId, string number, bool person = false)
        {
            var customer = new Customer
            {
                Name = Example(key),
                IsPerson = person,
                CustomerNumber = number,
                BusinessId = person ? null : businessId,
                ContactPerson = person ? null : Example(key + "_contact"),
                Email = key + "@demo.invalid",
                Address = Example(key + "_address"),
                IsDemo = true,
            };
            db.Customers.Add(customer);
            return customer;
        }
        var housing = NewCustomer("housing", "7654321-0", "D-101");
        var shop = NewCustomer("shop", "2345678-9", "D-102");
        var person = NewCustomer("private", "", "D-103", person: true);
        await db.SaveChangesAsync(ct);

        // During the office hours of the day, but never later than now.
        DateTime At(DateOnly day, int hour) => new[] { clock.StartOfDay(day).AddHours(hour), clock.UtcNow }.Min();
        void Step(string action, Invoice invoice, DateTime at, string? detail = null) => db.AuditEntries.Add(new()
        {
            Utc = at,
            ActorId = maker.Id,
            ActorName = maker.Name,
            Action = action,
            Target = Audit.Invoice(invoice.Id),
            Detail = detail,
            IsDemo = true,
        });
        async Task<Invoice> DraftAsync(string title, Customer customer, int day, int term, params (string Name, decimal Quantity, string Unit, decimal Price, decimal Discount)[] rows)
        {
            var form = new InvoiceForm { PaymentTermDays = term };
            form.Take(customer);
            var at = At(today.AddDays(day), 8);
            var invoice = new Invoice
            {
                Title = Example(title),
                Language = Text.Normalize(language),
                DeliveryDate = today.AddDays(day),
                PaymentTermDays = term,
                CustomerId = customer.Id,
                Buyer = form.Buyer,
                CreatedById = maker.Id,
                CreatedUtc = at,
                UpdatedUtc = at,
                IsDemo = true,
                Rows = [.. rows.Select((r, index) => new InvoiceRow { Position = index + 1, Name = Example(r.Name), Quantity = r.Quantity, Unit = Example(r.Unit), UnitPrice = r.Price, DiscountPercent = r.Discount, VatRate = 25.5m })],
            };
            InvoiceService.SetTotals(invoice);
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync(ct);
            return invoice;
        }
        async Task IssueAsync(Invoice invoice, int day)
        {
            await InvoiceService.FinishAsync(db, maker.Id, maker.Name, invoice, settings, today.AddDays(day), At(today.AddDays(day), 9), ct, seller);
            Step("invoice.issued", invoice, At(today.AddDays(day), 9), $"number:{invoice.Number} total:{Audit.Amount(invoice.GrossTotal)}");
            await db.SaveChangesAsync(ct);
        }
        async Task PayAsync(Invoice invoice, int day, decimal amount)
        {
            invoice.Payments.Add(new() { Date = today.AddDays(day), Amount = amount, CreatedUtc = At(today.AddDays(day), 10), CreatedById = maker.Id, CreatedByName = maker.Name });
            invoice.PaidTotal += amount;
            invoice.Settle();
            invoice.UpdatedUtc = At(today.AddDays(day), 10);
            Step("payment.added", invoice, invoice.UpdatedUtc, $"amount:{Audit.Amount(amount)}");
            await db.SaveChangesAsync(ct);
        }

        var paid = await DraftAsync("inspection", shop, -45, 14, ("inspection", 1m, "each", 390m, 0m), ("report", 3m, "hour", 68m, 0m));
        await IssueAsync(paid, -45);
        await PayAsync(paid, -33, paid.GrossTotal);
        await IssueAsync(await DraftAsync("clubroom", housing, -30, 14, ("painting", 24m, "hour", 62m, 0m), ("materials", 1m, "lot", 480m, 0m), ("travel", 86m, "km", 0.55m, 0m)), -30);
        var credited = await DraftAsync("maintenance", shop, -20, 30, ("maintenance", 1m, "month", 850m, 10m), ("parts", 12m, "each", 14.9m, 0m));
        await IssueAsync(credited, -20);
        await IssueAsync(await DraftAsync("repair", person, -14, 14, ("repair", 5.5m, "hour", 58m, 0m)), -14);
        var part = await DraftAsync("kitchen", housing, -10, 14, ("design", 16m, "hour", 74m, 0m), ("furniture", 1m, "lot", 2450m, 5m));
        await IssueAsync(part, -10);
        await PayAsync(part, -1, Money.Round(part.GrossTotal / 2m));

        // Two of the twelve parts came back.
        var row = credited.Rows.Single(r => r.Quantity == 12m);
        var (net, vat) = (2m * row.UnitPrice, Money.Round(2m * row.UnitPrice * 0.255m));
        var note = new Invoice
        {
            Kind = InvoiceKind.CreditNote,
            CreditsId = credited.Id,
            Credits = credited,
            CreditReason = Example("credit_reason"),
            Title = credited.Title,
            Language = credited.Language,
            DeliveryDate = credited.DeliveryDate,
            PaymentTermDays = 0,
            CustomerId = shop.Id,
            Buyer = credited.Buyer.Copy(),
            CreatedById = maker.Id,
            CreatedUtc = At(today.AddDays(-5), 9),
            NetTotal = -net,
            VatTotal = -vat,
            GrossTotal = -net - vat,
            IsDemo = true,
            Rows = [new() { Position = 1, Name = row.Name, Quantity = -1m, UnitPrice = net, VatRate = 25.5m, Amount = -net, CreditsRowId = row.Id }],
            Vat = [new() { Rate = 25.5m, Net = -net, Vat = -vat }],
        };
        db.Invoices.Add(note);
        await db.SaveChangesAsync(ct);
        await IssueAsync(note, -5);
        credited.CreditedTotal = -note.GrossTotal;
        credited.Settle();
        Step("invoice.credited", credited, At(today.AddDays(-5), 9), string.Create(CultureInfo.InvariantCulture, $"credit_note:{note.Id} number:{note.Number} total:{Audit.Amount(-note.GrossTotal)}"));

        var draft = await DraftAsync("autumn", housing, 0, 14, ("maintenance", 1m, "month", 850m, 0m), ("extra", 6m, "hour", 62m, 0m));
        Step("invoice.created", draft, draft.CreatedUtc);
        await db.SaveChangesAsync(ct);
    }
}
