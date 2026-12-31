using Invoicing.Data;
using Invoicing.Domain;
using Microsoft.EntityFrameworkCore;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

public sealed class MigrationTests
{
    [Fact]
    public async Task The_migrations_make_the_database_of_the_model_with_its_settings_and_rates()
    {
        await using var app = await CreateAsync();
        await using var db = await app.DbAsync();
        Assert.Equal(UsesPostgres, db.Database.IsNpgsql());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        // Nothing happens when they are run again.
        await db.Database.MigrateAsync();

        var settings = await db.Settings.SingleAsync();
        var plain = new Settings();
        Assert.Equal((plain.TimeZoneId, plain.PaymentTermDays, plain.NumberPrefix, plain.NextNumber, true), (settings.TimeZoneId, settings.PaymentTermDays, settings.NumberPrefix, settings.NextNumber, settings.Seller.VatRegistered));
        var rates = await db.VatRates.ToListAsync();
        // The rates of Finland, from the Tax Administration.
        foreach (var (day, expected) in new[] { (new DateOnly(2024, 8, 31), new[] { 24m, 14m, 10m }), (new(2024, 9, 1), [25.5m, 14m, 10m]), (new(2025, 12, 31), [25.5m, 14m, 10m]), (new(2026, 1, 1), [25.5m, 13.5m, 10m]) })
        {
            Assert.Equal(expected, rates.Where(r => r.IsValidOn(day)).Select(r => r.Rate).OrderDescending());
        }
    }

    [Fact]
    public void Amounts_are_whole_numbers_on_both_databases()
    {
        using var sqlite = new SqliteInvoicingDbContext(new DbContextOptionsBuilder<SqliteInvoicingDbContext>().UseSqlite("Data Source=:memory:").Options);
        using var postgres = new PostgresInvoicingDbContext(new DbContextOptionsBuilder<PostgresInvoicingDbContext>().UseNpgsql("Host=none").Options);
        foreach (InvoicingDbContext db in new InvoicingDbContext[] { sqlite, postgres })
        {
            var decimals = db.Model.GetEntityTypes().SelectMany(e => e.GetFlattenedProperties()).Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(decimal)).ToList();
            Assert.True(decimals.Count > 10);
            Assert.All(decimals, p => Assert.Contains(p.GetColumnType(), new[] { "INTEGER", "bigint" }));
        }
    }
}
