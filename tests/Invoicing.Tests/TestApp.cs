using Invoicing.Auth;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Invoicing.Tests;

public sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// The services on a database of their own: a copy of one migrated database, so that a test does not run the migrations.
/// SQLite by default; with INV_TEST_POSTGRES set to a connection string, PostgreSQL.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    /// <summary>Wednesday 10 February 2027, 12:00 in Helsinki (UTC+2).</summary>
    public static readonly DateTimeOffset StartTime = new(2027, 2, 10, 10, 0, 0, TimeSpan.Zero);

    public static readonly DateOnly Today = new(2027, 2, 10);

    private static readonly string? Server = Environment.GetEnvironmentVariable("INV_TEST_POSTGRES");
    private static readonly Lazy<Task<string>> Template = new(CreateTemplateAsync);
    private static readonly SemaphoreSlim Copying = new(1);

    private readonly ServiceProvider provider;
    private readonly string database;

    private TestApp(ServiceProvider provider, string database) => (this.provider, this.database) = (provider, database);

    public static bool UsesPostgres => !string.IsNullOrEmpty(Server);

    public ManualTime Time => provider.GetRequiredService<ManualTime>();

    public InvoiceService Invoices => provider.GetRequiredService<InvoiceService>();

    public CustomerService Customers => provider.GetRequiredService<CustomerService>();

    public ReportService Reports => provider.GetRequiredService<ReportService>();

    public IServiceProvider Services => provider;

    public ClockService Clocks => provider.GetRequiredService<ClockService>();

    public PersonalDataService PersonalData => provider.GetRequiredService<PersonalDataService>();

    public AccountService Accounts => provider.GetRequiredService<AccountService>();

    public AdminService Admin => provider.GetRequiredService<AdminService>();

    public Task<InvoicingDbContext> DbAsync() => provider.GetRequiredService<IDbContextFactory<InvoicingDbContext>>().CreateDbContextAsync();

    public static async Task<TestApp> CreateAsync()
    {
        var name = await CreateDatabaseAsync();
        return new(Provider(name), name);
    }

    /// <summary>A migrated, empty database for the caller to delete with <see cref="DropDatabaseAsync"/>.</summary>
    internal static async Task<string> CreateDatabaseAsync()
    {
        var template = await Template.Value;
        var name = NewName();
        if (UsesPostgres)
        {
            // PostgreSQL copies a database only while nobody else copies it.
            await Copying.WaitAsync();
            try
            {
                await AdminAsync($"CREATE DATABASE \"{name}\" TEMPLATE \"{template}\"");
            }
            finally
            {
                Copying.Release();
            }
        }
        else
        {
            File.Copy(template, name);
        }
        return name;
    }

    public async Task<Actor> PersonAsync(string name, UserRole role = UserRole.Editor, string? zone = null)
    {
        await using var db = await DbAsync();
        var user = new User { Name = name, Email = name.ToLowerInvariant() + "@example.com", Role = role, TimeZoneId = zone };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return Actor.For(user);
    }

    /// <summary>The seller's details, so that invoices can be issued.</summary>
    public async Task SellerAsync(bool vatRegistered = true)
    {
        await using var db = await DbAsync();
        await SellerAsync(db, vatRegistered);
    }

    internal static async Task SellerAsync(InvoicingDbContext db, bool vatRegistered = true)
    {
        (await db.Settings.SingleAsync()).Seller = new()
        {
            Name = "Seller Ltd",
            BusinessId = "7654321-0",
            VatId = "FI76543210",
            VatRegistered = vatRegistered,
            Address = "Myyjänkatu 1\n00100 Helsinki",
            Iban = "FI2112345600000785",
            Bic = "NDEAFIHH",
        };
        await db.SaveChangesAsync();
    }

    /// <summary>A draft form with a customer and one row for each price, with VAT of 25.5 %.</summary>
    public static InvoiceForm Form(params decimal[] prices) => new()
    {
        Title = "Work",
        Buyer = new() { Name = "Acme Oy", BusinessId = "1234567-8", Address = "Ostajankuja 2\n00200 Helsinki" },
        Rows = [.. prices.Select((p, i) => new RowForm { Name = $"Row {i + 1}", UnitPrice = RowForm.Text(p), VatRate = 25.5m })],
    };

    /// <summary>An issued invoice of one row for each price.</summary>
    public async Task<Invoice> IssuedAsync(Actor actor, params decimal[] prices) => await IssuedAsync(actor, Form(prices));

    public async Task<Invoice> IssuedAsync(Actor actor, InvoiceForm form, HoursCheck? hours = null)
    {
        var id = await Invoices.SaveDraftAsync(actor, null, 0, form);
        await Invoices.IssueAsync(actor, id, 1, hours);
        return await GetAsync(actor, id);
    }

    public async Task<Invoice> GetAsync(Actor actor, int id) => (await Invoices.GetAsync(actor, id)).Invoice;

    public static async Task RefusedAsync(string key, Func<Task> action) => Assert.Equal(key, (await Assert.ThrowsAsync<WorkException>(action)).Key);

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        await DropDatabaseAsync(database);
    }

    internal static async Task DropDatabaseAsync(string database)
    {
        if (UsesPostgres)
        {
            await AdminAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
            return;
        }
        foreach (var file in new[] { database, database + "-wal", database + "-shm" })
        {
            File.Delete(file);
        }
    }

    private static string NewName() =>
        UsesPostgres ? $"inv_test_{Guid.NewGuid():N}" : Path.Combine(Path.GetTempPath(), $"inv-test-{Guid.NewGuid():N}.db");

    private static async Task<string> CreateTemplateAsync()
    {
        var name = NewName();
        await using (var services = Provider(name))
        await using (var db = await services.GetRequiredService<IDbContextFactory<InvoicingDbContext>>().CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (UsesPostgres)
            {
                AdminAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)").GetAwaiter().GetResult();
            }
            else
            {
                File.Delete(name);
            }
        };
        return name;
    }

    internal static Dictionary<string, string?> Settings(string database) =>
        UsesPostgres
            ? new()
            {
                ["Database:Provider"] = "postgres",
                ["ConnectionStrings:Default"] = new NpgsqlConnectionStringBuilder(Server) { Database = database, Pooling = false }.ConnectionString,
            }
            : new()
            {
                ["ConnectionStrings:Default"] = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ConnectionString,
            };

    private static ServiceProvider Provider(string database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInvoicingDatabase(new ConfigurationBuilder().AddInMemoryCollection(Settings(database)).Build());
        services.AddSingleton(new ManualTime(StartTime));
        services.AddSingleton<TimeProvider>(sp => sp.GetRequiredService<ManualTime>());
        services.AddSingleton(new SuiteSettings());
        services.AddSingleton<AccountService>();
        services.AddWorkServices();
        return services.BuildServiceProvider();
    }

    private static async Task AdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Server) { Database = "postgres", Pooling = false }.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Only names this class made up.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
