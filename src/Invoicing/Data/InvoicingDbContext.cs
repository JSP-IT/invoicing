using Invoicing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Invoicing.Data;

/// <summary>
/// The application's database. Each provider has its own subclass with its own migrations, because migrations are
/// provider-specific; the model is the same.
/// </summary>
public class InvoicingDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<InvoiceRow> InvoiceRows => Set<InvoiceRow>();

    public DbSet<InvoiceVat> InvoiceVats => Set<InvoiceVat>();

    public DbSet<InvoiceFile> InvoiceFiles => Set<InvoiceFile>();

    public DbSet<HourClaim> HourClaims => Set<HourClaim>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<DraftRequest> DraftRequests => Set<DraftRequest>();

    public DbSet<VatRate> VatRates => Set<VatRate>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Settings> Settings => Set<Settings>();

    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTime in the model is UTC. SQLite does not store the kind, so it is restored on reading.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.Property(u => u.Name).HasMaxLength(100);
            user.Property(u => u.Email).HasMaxLength(255);
            user.Property(u => u.PasswordHash).HasMaxLength(200);
            user.Property(u => u.Locale).HasMaxLength(5);
            user.Property(u => u.TimeZoneId).HasMaxLength(64);
            user.Property(u => u.SecurityStamp).HasMaxLength(64);
            user.Property(u => u.OidcSubject).HasMaxLength(255);
            user.HasIndex(u => u.Email).IsUnique();
            user.HasIndex(u => u.OidcSubject).IsUnique();
            user.Ignore(u => u.IsAdmin);
            user.Ignore(u => u.HasPassword);
        });

        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Name).HasMaxLength(200);
            customer.Property(c => c.CustomerNumber).HasMaxLength(40);
            customer.Property(c => c.BusinessId).HasMaxLength(50);
            customer.Property(c => c.VatId).HasMaxLength(20);
            customer.Property(c => c.ContactPerson).HasMaxLength(150);
            customer.Property(c => c.Email).HasMaxLength(255);
            customer.Property(c => c.Phone).HasMaxLength(50);
            customer.Property(c => c.Address).HasMaxLength(500);
            customer.Property(c => c.BillingAddress).HasMaxLength(500);
            customer.Property(c => c.BillingEmail).HasMaxLength(255);
            customer.ComplexProperty(c => c.Source, Reference);
            customer.HasIndex(c => c.Name);
            customer.HasIndex(c => c.Uid).IsUnique();
        });

        modelBuilder.Entity<Invoice>(invoice =>
        {
            invoice.Property(i => i.Title).HasMaxLength(200);
            invoice.Property(i => i.Reference).HasMaxLength(100);
            invoice.Property(i => i.Notes).HasMaxLength(Invoice.NotesMaxLength);
            invoice.Property(i => i.Language).HasMaxLength(5);
            invoice.Property(i => i.Currency).HasMaxLength(3);
            invoice.Property(i => i.ExemptNote).HasMaxLength(300);
            invoice.Property(i => i.CreditReason).HasMaxLength(500);
            invoice.Property(i => i.Number).HasMaxLength(40);
            invoice.Property(i => i.ReferenceNumber).HasMaxLength(20);
            invoice.Property(i => i.IssuedByName).HasMaxLength(100);
            invoice.Property(i => i.Version).IsConcurrencyToken();
            invoice.ComplexProperty(i => i.Buyer, buyer =>
            {
                buyer.Property(b => b.Name).HasMaxLength(200);
                buyer.Property(b => b.CustomerNumber).HasMaxLength(40);
                buyer.Property(b => b.BusinessId).HasMaxLength(50);
                buyer.Property(b => b.BusinessKey).HasMaxLength(50);
                buyer.Property(b => b.VatId).HasMaxLength(20);
                buyer.Property(b => b.ContactPerson).HasMaxLength(150);
                buyer.Property(b => b.Email).HasMaxLength(255);
                buyer.Property(b => b.Phone).HasMaxLength(50);
                buyer.Property(b => b.Address).HasMaxLength(500);
                buyer.Property(b => b.BillingAddress).HasMaxLength(500);
            });
            invoice.ComplexProperty(i => i.Seller, SellerDetails);
            invoice.ComplexProperty(i => i.BuyerSource, Reference);
            invoice.ComplexProperty(i => i.Project, Reference);
            invoice.ComplexProperty(i => i.Source, Reference);
            invoice.HasIndex(i => i.Uid).IsUnique();
            invoice.HasIndex(i => i.Sequence).IsUnique();
            invoice.HasIndex(i => i.Number).IsUnique();
            invoice.HasIndex(i => new { i.Status, i.Settlement, i.DueDate });
            invoice.HasIndex(i => i.IssueDate);
            invoice.HasOne(i => i.Customer).WithMany().OnDelete(DeleteBehavior.SetNull);
            invoice.HasOne(i => i.Credits).WithMany().HasForeignKey(i => i.CreditsId).OnDelete(DeleteBehavior.Restrict);
            invoice.HasOne<User>().WithMany().HasForeignKey(i => i.CreatedById).OnDelete(DeleteBehavior.SetNull);
            invoice.HasOne<User>().WithMany().HasForeignKey(i => i.IssuedById).OnDelete(DeleteBehavior.SetNull);
            invoice.HasMany(i => i.Rows).WithOne().HasForeignKey(r => r.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            invoice.HasMany(i => i.Vat).WithOne().HasForeignKey(v => v.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            invoice.HasMany(i => i.Payments).WithOne().HasForeignKey(p => p.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            invoice.Ignore(i => i.IsDraft);
            invoice.Ignore(i => i.OpenAmount);
            invoice.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Invoices_Issued", "\"Status\" = 0 OR (\"Number\" IS NOT NULL AND \"IssueDate\" IS NOT NULL AND \"DueDate\" IS NOT NULL AND \"IssuedUtc\" IS NOT NULL)");
                // A credit note corrects an invoice; an invoice is never credited more than its total.
                t.HasCheckConstraint("CK_Invoices_Kind", "(\"Kind\" = 0 AND \"CreditsId\" IS NULL) OR (\"Kind\" = 1 AND \"CreditsId\" IS NOT NULL AND \"GrossTotal\" <= 0)");
                t.HasCheckConstraint("CK_Invoices_Credited", "\"CreditedTotal\" = 0 OR (\"CreditedTotal\" > 0 AND \"CreditedTotal\" <= \"GrossTotal\")");
            });
        });

        modelBuilder.Entity<InvoiceRow>(row =>
        {
            row.Property(r => r.Name).HasMaxLength(InvoiceRow.NameMaxLength);
            row.Property(r => r.Description).HasMaxLength(InvoiceRow.DescriptionMaxLength);
            row.Property(r => r.Unit).HasMaxLength(InvoiceRow.UnitMaxLength);
            row.Property(r => r.SourceRowId).HasMaxLength(80);
            row.HasIndex(r => r.CreditsRowId);
            row.HasMany(r => r.Hours).WithOne(h => h.Row).HasForeignKey(h => h.RowId).OnDelete(DeleteBehavior.Cascade);
            row.Ignore(r => r.Input);
        });

        modelBuilder.Entity<InvoiceVat>(vat => vat.Ignore(v => v.Total));

        modelBuilder.Entity<HourClaim>(hour =>
        {
            hour.Property(h => h.App).HasMaxLength(40);
            hour.Property(h => h.EntryId).HasMaxLength(80);
            hour.HasIndex(h => new { h.App, h.EntryId }, Constraints.HourTwice).IsUnique().HasFilter("\"ReleasedUtc\" IS NULL");
        });

        modelBuilder.Entity<Payment>(payment =>
        {
            payment.Property(p => p.Note).HasMaxLength(Payment.NoteMaxLength);
            payment.Property(p => p.CreatedByName).HasMaxLength(100);
            payment.Property(p => p.RemovedByName).HasMaxLength(100);
            payment.Property(p => p.RemovedReason).HasMaxLength(Payment.NoteMaxLength);
            payment.HasIndex(p => p.Uid).IsUnique();
            payment.HasIndex(p => p.Date);
            payment.HasOne<User>().WithMany().HasForeignKey(p => p.CreatedById).OnDelete(DeleteBehavior.SetNull);
            payment.Ignore(p => p.IsRemoved);
            payment.ToTable(t => t.HasCheckConstraint("CK_Payments_Amount", "\"Amount\" <> 0"));
        });

        modelBuilder.Entity<InvoiceFile>(file =>
        {
            file.HasKey(f => f.InvoiceId);
            file.Property(f => f.Sha256).HasMaxLength(64);
            file.HasOne(f => f.Invoice).WithOne().HasForeignKey<InvoiceFile>(f => f.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DraftRequest>(request =>
        {
            request.Property(r => r.Key).HasMaxLength(80);
            request.Property(r => r.Fingerprint).HasMaxLength(64);
            request.HasIndex(r => new { r.UserId, r.Key }).IsUnique();
            request.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            // The key goes with a deleted draft, so that the draft can be made again.
            request.HasOne(r => r.Invoice).WithMany().OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VatRate>(rate =>
        {
            rate.HasIndex(r => new { r.Rate, r.ValidFrom }).IsUnique();
            // The rates of Finland. docs/invoice-requirements.md has the source; an administrator keeps them up to date.
            rate.HasData(
                new VatRate { Id = 1, Rate = 25.5m, ValidFrom = new(2024, 9, 1) },
                new VatRate { Id = 2, Rate = 24m, ValidFrom = new(2013, 1, 1), ValidTo = new(2024, 8, 31) },
                new VatRate { Id = 3, Rate = 13.5m, ValidFrom = new(2026, 1, 1) },
                new VatRate { Id = 4, Rate = 14m, ValidFrom = new(2013, 1, 1), ValidTo = new(2025, 12, 31) },
                new VatRate { Id = 5, Rate = 10m, ValidFrom = new(2013, 1, 1) });
        });

        modelBuilder.Entity<AuditEntry>(entry =>
        {
            entry.Property(e => e.ActorName).HasMaxLength(100);
            entry.Property(e => e.Action).HasMaxLength(40);
            entry.Property(e => e.Target).HasMaxLength(60);
            entry.Property(e => e.Detail).HasMaxLength(AuditEntry.DetailMaxLength);
            entry.HasIndex(e => e.Utc);
            entry.HasIndex(e => new { e.SubjectId, e.Utc });
            entry.HasOne<User>().WithMany().HasForeignKey(e => e.ActorId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<EndedSession>(ended =>
        {
            ended.Property(e => e.SessionId).HasMaxLength(255);
            ended.Property(e => e.Subject).HasMaxLength(255);
            ended.HasIndex(e => e.SessionId);
            ended.HasIndex(e => e.Subject);
        });

        modelBuilder.Entity<Settings>(settings =>
        {
            // The single row is added by the first migration.
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.ComplexProperty(s => s.Seller, SellerDetails);
            settings.Property(s => s.TimeZoneId).HasMaxLength(64);
            settings.Property(s => s.NumberPrefix).HasMaxLength(10);
            settings.Property(s => s.LastImportId).HasMaxLength(Domain.Settings.ImportIdMaxLength);
        });

        StoreDecimalsAsWholeNumbers(modelBuilder);
    }

    private static void Reference(ComplexPropertyBuilder<RecordRef> reference)
    {
        reference.Property(r => r.App).HasMaxLength(40);
        reference.Property(r => r.Id).HasMaxLength(80);
        reference.Property(r => r.Title).HasMaxLength(200);
        reference.Property(r => r.Url).HasMaxLength(RecordRef.UrlMaxLength);
        reference.Ignore(r => r.IsSet);
    }

    private static void SellerDetails(ComplexPropertyBuilder<Seller> seller)
    {
        seller.Property(s => s.Name).HasMaxLength(150);
        seller.Property(s => s.BusinessId).HasMaxLength(50);
        seller.Property(s => s.VatId).HasMaxLength(20);
        seller.Property(s => s.Address).HasMaxLength(500);
        seller.Property(s => s.Email).HasMaxLength(255);
        seller.Property(s => s.Phone).HasMaxLength(50);
        seller.Property(s => s.Website).HasMaxLength(200);
        seller.Property(s => s.Iban).HasMaxLength(34);
        seller.Property(s => s.Bic).HasMaxLength(11);
        seller.Property(s => s.Terms).HasMaxLength(500);
    }

    /// <summary>
    /// SQLite has no decimal type, so amounts are stored as cents, and quantities, prices and percentages with four decimals,
    /// as whole numbers on both databases. No amount is ever a floating-point number.
    /// </summary>
    private static void StoreDecimalsAsWholeNumbers(ModelBuilder modelBuilder)
    {
        string[] fine = [nameof(InvoiceRow.Quantity), nameof(InvoiceRow.UnitPrice), nameof(InvoiceRow.DiscountPercent), nameof(InvoiceRow.VatRate), nameof(VatRate.Rate)];
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()).Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?)))
        {
            property.SetValueConverter(fine.Contains(property.Name) ? new ScaledConverter(10_000m) : new ScaledConverter(100m));
        }
    }

    private sealed class ScaledConverter(decimal scale) : ValueConverter<decimal, long>(v => decimal.ToInt64(decimal.Round(v * scale)), v => v / scale);

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v == null ? null : v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime(),
        v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
}

public sealed class SqliteInvoicingDbContext(DbContextOptions<SqliteInvoicingDbContext> options) : InvoicingDbContext(options);

public sealed class PostgresInvoicingDbContext(DbContextOptions<PostgresInvoicingDbContext> options) : InvoicingDbContext(options);
