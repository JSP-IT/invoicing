using System.Globalization;
using Invoicing.Auth;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Suite;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Work;

public sealed class UserForm
{
    public string Name { get; set; } = "";

    public string Email { get; set; } = "";

    public UserRole Role { get; set; }

    public string Locale { get; set; } = "fi";

    public bool IsActive { get; set; } = true;

    /// <summary>A new password, or empty to keep the current one.</summary>
    public string? Password { get; set; }
}

/// <summary>The settings as a person edits them.</summary>
public sealed class SettingsForm
{
    public Seller Seller { get; set; } = new();

    public string? TimeZoneId { get; set; }

    public int PaymentTermDays { get; set; }

    public string? NumberPrefix { get; set; }

    public long NextNumber { get; set; }
}

/// <summary>Users, the seller's details, numbering, VAT rates and the audit trail. Only administrators change them.</summary>
public sealed class AdminService(IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite)
{
    public async Task<List<User>> UsersAsync(Actor actor, CancellationToken ct = default)
    {
        Access.RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().OrderBy(u => u.Name).ToListAsync(ct);
    }

    public Task SaveUserAsync(Actor actor, int? id, UserForm form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(form);
        return SaveAsync(actor, "user", async db =>
        {
            if (!suite.LocalLogin && (id is null || !string.IsNullOrEmpty(form.Password)))
            {
                throw new WorkException("sso_managed");
            }
            var name = Input.Required(form.Name, 100);
            var email = AccountService.NormalizeEmail(form.Email);
            if (email.Length > 255 || !System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email)
            {
                throw new WorkException("email");
            }
            var user = id is null ? null : await db.Users.FindAsync([id], ct) ?? throw new WorkException("not_found");
            if (user is { IsDemo: true })
            {
                throw new WorkException("demo_user");
            }
            if (await db.Users.AnyAsync(u => u.Email == email && u.Id != id, ct))
            {
                throw new WorkException("email_taken");
            }
            // Someone must always be able to manage the application, so administrators cannot shut themselves out.
            if (user?.Id == actor.UserId && (!form.IsActive || form.Role != UserRole.Admin))
            {
                throw new WorkException("own_account");
            }
            if (user is null)
            {
                user = new User { Name = name, Email = email, CreatedUtc = clocks.UtcNow };
                db.Users.Add(user);
            }
            else if (user.Role != form.Role || user.IsActive != form.IsActive)
            {
                user.SecurityStamp = AccountService.NewToken();
            }
            (user.Name, user.Email, user.Role, user.IsActive) = (name, email, form.Role, form.IsActive);
            user.Locale = Localization.Text.Normalize(form.Locale);
            if (!string.IsNullOrEmpty(form.Password))
            {
                if (!AccountService.IsValidPassword(form.Password))
                {
                    throw new WorkException("password");
                }
                AccountService.SetPassword(user, form.Password);
            }
            return (() => user.Id, $"role:{user.Role} active:{(user.IsActive ? "yes" : "no")}{(string.IsNullOrEmpty(form.Password) ? "" : " password:set")}");
        }, ct);
    }

    /// <summary>The person's own time zone; empty for the organisation's time zone.</summary>
    public async Task SaveOwnTimeZoneAsync(Actor actor, string? timeZoneId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var zone = Zone(timeZoneId);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        (await db.Users.SingleAsync(u => u.Id == actor.UserId, ct)).TimeZoneId = zone;
        Audit.Add(db, actor, clocks.UtcNow, "user.time_zone", actor.UserId, string.Create(CultureInfo.InvariantCulture, $"user:{actor.UserId}"), zone);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Settings> SettingsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Settings.AsNoTracking().SingleAsync(ct);
    }

    public Task SaveSettingsAsync(Actor actor, SettingsForm form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(form);
        return SaveAsync(actor, "settings", async db =>
        {
            await Constraints.LockAsync(db, 0, ct);
            var settings = await db.Settings.SingleAsync(ct);
            var iban = BankReference.NormalizeIban(form.Seller.Iban);
            if (iban.Length > 0 && !BankReference.IsIban(iban))
            {
                throw new WorkException("iban");
            }
            settings.Seller = new()
            {
                Name = Input.Optional(form.Seller.Name, 150) ?? "",
                BusinessId = Input.Optional(form.Seller.BusinessId, 50),
                VatId = Input.Optional(form.Seller.VatId, 20),
                VatRegistered = form.Seller.VatRegistered,
                Address = Input.Optional(form.Seller.Address, 500),
                Email = Input.Optional(form.Seller.Email, 255),
                Phone = Input.Optional(form.Seller.Phone, 50),
                Website = Input.Optional(form.Seller.Website, 200),
                Iban = iban.Length > 0 ? iban : null,
                Bic = Input.Optional(form.Seller.Bic, 11)?.ToUpperInvariant(),
                Terms = Input.Optional(form.Seller.Terms, 500),
            };
            settings.TimeZoneId = Zone(form.TimeZoneId) ?? throw new WorkException("time_zone");
            settings.PaymentTermDays = form.PaymentTermDays is >= 0 and <= 365 ? form.PaymentTermDays : throw new WorkException("payment_term");
            settings.NumberPrefix = Input.Optional(form.NumberPrefix, 10) is not { } prefix ? ""
                : prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '/') ? prefix : throw new WorkException("number_prefix");
            if (form.NextNumber != settings.NextNumber)
            {
                // After the first one the series continues by itself, so that no number is missing or used twice.
                if (await db.Invoices.AnyAsync(i => i.Sequence != null, ct))
                {
                    throw new WorkException("number_started");
                }
                settings.NextNumber = form.NextNumber is >= Domain.Settings.MinNumber and <= Domain.Settings.MaxNumber ? form.NextNumber : throw new WorkException("number_first");
            }
            return (() => settings.Id, string.Create(CultureInfo.InvariantCulture, $"time_zone:{settings.TimeZoneId} term:{settings.PaymentTermDays} next:{settings.NumberPrefix}{settings.NextNumber}"));
        }, ct);
    }

    public async Task<List<VatRate>> VatRatesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return [.. (await db.VatRates.AsNoTracking().ToListAsync(ct)).OrderByDescending(r => r.ValidTo ?? DateOnly.MaxValue).ThenByDescending(r => r.Rate)];
    }

    /// <summary>Saves a VAT rate, a new one when the id is null. Invoices keep the rates they have.</summary>
    public Task SaveVatRateAsync(Actor actor, int? id, string? rate, DateOnly? from, DateOnly? to, CancellationToken ct = default) =>
        SaveAsync(actor, "vat_rate", async db =>
        {
            if (!Input.TryNumber(rate, 4, out var percent) || percent is <= 0m or > 100m)
            {
                throw new WorkException("vat_rate");
            }
            if (from is { } start && to is { } end && end < start)
            {
                throw new WorkException("vat_dates");
            }
            var saved = id is null ? new() : await db.VatRates.FindAsync([id], ct) ?? throw new WorkException("not_found");
            (saved.Rate, saved.ValidFrom, saved.ValidTo) = (percent, from, to);
            if (id is null)
            {
                db.VatRates.Add(saved);
            }
            return (() => saved.Id, string.Create(CultureInfo.InvariantCulture, $"rate:{percent:0.####} from:{from:yyyy-MM-dd} to:{to:yyyy-MM-dd}"));
        }, ct);

    public Task DeleteVatRateAsync(Actor actor, int id, CancellationToken ct = default) =>
        SaveAsync(actor, "vat_rate", async db =>
        {
            var rate = await db.VatRates.FindAsync([id], ct) ?? throw new WorkException("not_found");
            db.VatRates.Remove(rate);
            return (() => id, string.Create(CultureInfo.InvariantCulture, $"rate:{rate.Rate:0.####}"));
        }, ct, "deleted");

    /// <summary>Whether example data is stored, so that the settings can offer to remove it.</summary>
    public async Task<bool> HasDemoAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Invoices.AnyAsync(i => i.IsDemo, ct) || await db.Customers.AnyAsync(c => c.IsDemo, ct);
    }

    public async Task RemoveDemoAsync(Actor actor, CancellationToken ct = default)
    {
        Access.RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DemoData.RemoveAsync(db, ct);
        Audit.Add(db, actor, clocks.UtcNow, "suite.demo_removed", null, "suite");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>A page of the audit trail, the newest first; before is the last id of the page above it.</summary>
    public async Task<List<AuditEntry>> AuditAsync(Actor actor, long? before, int count, CancellationToken ct = default)
    {
        Access.RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.AuditEntries.AsNoTracking().Where(a => before == null || a.Id < before).OrderByDescending(a => a.Id).Take(count).ToListAsync(ct);
    }

    private static string? Zone(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null
        : ZoneClock.TryFindZone(id.Trim(), out var zone) && zone.HasIanaId ? zone.Id
        : throw new WorkException("time_zone");

    private async Task SaveAsync(Actor actor, string kind, Func<InvoicingDbContext, Task<(Func<int> Id, string Detail)>> change, CancellationToken ct, string action = "saved")
    {
        Access.RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (id, detail) = await change(db);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Someone took the same name, code, address or project of the other app at the same moment.
            throw new WorkException("conflict");
        }
        Audit.Add(db, actor, clocks.UtcNow, $"{kind}.{action}", kind == "user" ? id() : null,
            string.Create(CultureInfo.InvariantCulture, $"{kind}:{id()}"), detail);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
