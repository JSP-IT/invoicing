using System.Globalization;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Suite;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Work;

/// <summary>The organisation's own customer register. Everyone signed in reads it; editors and administrators change it.</summary>
public sealed class CustomerService(IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks)
{
    public async Task<List<Customer>> ListAsync(Actor actor, bool activeOnly, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Customers.AsNoTracking().Where(c => !activeOnly || c.IsActive).OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);
    }

    public async Task<Customer> GetAsync(Actor actor, int id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new WorkException("not_found");
    }

    /// <summary>Saves a customer, a new one when the id is 0. Invoices that have been made keep the details they have.</summary>
    public async Task<int> SaveAsync(Actor actor, Customer form, CancellationToken ct = default)
    {
        Access.RequireEditor(actor);
        ArgumentNullException.ThrowIfNull(form);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, 0, ct);
        var customer = form.Id == 0 ? new() { Name = "" } : await db.Customers.SingleOrDefaultAsync(c => c.Id == form.Id, ct) ?? throw new WorkException("not_found");
        if (form.Source is { IsSet: true, App: { } app, Id: { } source } && await db.Customers.AnyAsync(c => c.Id != form.Id && !c.IsDemo && c.Source.App == app && c.Source.Id == source, ct))
        {
            throw new WorkException("customer_linked");
        }
        customer.Name = Input.Required(form.Name, 200);
        customer.IsPerson = form.IsPerson;
        customer.CustomerNumber = Input.Optional(form.CustomerNumber, 40);
        customer.BusinessId = Input.Optional(form.BusinessId, 50);
        customer.VatId = Input.Optional(form.VatId, 20);
        customer.ContactPerson = Input.Optional(form.ContactPerson, 150);
        customer.Email = Input.Optional(form.Email, 255);
        customer.Phone = Input.Optional(form.Phone, 50);
        customer.Address = Input.Optional(form.Address, 500);
        customer.BillingAddress = Input.Optional(form.BillingAddress, 500);
        customer.BillingEmail = Input.Optional(form.BillingEmail, 255);
        customer.PaymentTermDays = form.PaymentTermDays is null or (>= 0 and <= 365) ? form.PaymentTermDays : throw new WorkException("payment_term");
        customer.IsActive = form.IsActive;
        customer.Source = form.Source.Copy();
        if (form.Id == 0)
        {
            db.Customers.Add(customer);
        }
        await InvoiceService.SaveAsync(db, ct);
        Audit.Add(db, actor, clocks.UtcNow, "customer.saved", null, string.Create(CultureInfo.InvariantCulture, $"customer:{customer.Id}"),
            $"active:{(customer.IsActive ? "yes" : "no")}{(customer.Source.IsSet ? $" from:{customer.Source.App}/{customer.Source.Id}" : "")}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return customer.Id;
    }

    /// <summary>
    /// The customer that a draft of another app is for: the one taken from the same record, one with the same business ID,
    /// or a new one. A customer that is here already is not changed, and example customers are never used.
    /// </summary>
    internal static async Task<Customer> ForDraftAsync(InvoicingDbContext db, Customer details, CancellationToken ct)
    {
        Customer? known = null;
        if (details.Source is { App: { } app, Id: { } id })
        {
            known = await db.Customers.Where(c => !c.IsDemo && c.Source.App == app && c.Source.Id == id).OrderBy(c => c.Id).FirstOrDefaultAsync(ct);
        }
        if (known is null && Buyer.Key(details.BusinessId) is { } key)
        {
            // The register is small, and SQL has no common way to leave out white space.
            known = (await db.Customers.Where(c => !c.IsDemo && c.BusinessId != null).OrderBy(c => c.Id).ToListAsync(ct)).Find(c => Buyer.Key(c.BusinessId) == key);
        }
        if (known is null)
        {
            db.Customers.Add(details);
        }
        return known ?? details;
    }

    /// <summary>The details that the other app has, on top of the form. What it does not know stays.</summary>
    public static void Take(Customer form, DirectoryCustomer source)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(source);
        static string? Or(string? value, string? before) => string.IsNullOrWhiteSpace(value) ? before : value;
        form.Name = source.Name;
        form.IsPerson = source.IsPerson;
        form.CustomerNumber = Or(source.CustomerNumber, form.CustomerNumber);
        form.BusinessId = Or(source.BusinessId, form.BusinessId);
        form.ContactPerson = Or(source.ContactPerson, form.ContactPerson);
        form.Email = Or(source.Email, form.Email);
        form.Phone = Or(source.Phone, form.Phone);
        form.Address = Or(source.Address, form.Address);
        // An empty one means that it is the same as the address.
        form.BillingAddress = source.BillingAddress is null ? form.BillingAddress : Or(source.BillingAddress, null);
        form.BillingEmail = Or(source.BillingEmail, form.BillingEmail);
        form.PaymentTermDays = source.PaymentTermDays ?? form.PaymentTermDays;
        if (source.App is not null)
        {
            form.Source = new() { App = source.App, Id = source.Id, Title = source.Name, Url = source.Url };
        }
    }
}
