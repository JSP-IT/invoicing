using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Invoicing.Data;

/// <summary>Chooses SQLite or PostgreSQL from the configuration and registers the matching context.</summary>
public static class DatabaseProvider
{
    public static void AddInvoicingDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = (configuration["Database:Provider"] ?? "sqlite").Trim().ToLowerInvariant();
        var connectionString = configuration.GetConnectionString("Default");

        switch (provider)
        {
            case "sqlite":
                connectionString ??= "Data Source=invoicing.db";
                services.AddDbContextFactory<SqliteInvoicingDbContext>(o => o.UseSqlite(connectionString));
                services.AddSingleton<IDbContextFactory<InvoicingDbContext>, Adapter<SqliteInvoicingDbContext>>();
                break;
            case "postgres" or "postgresql" or "pgsql":
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException("ConnectionStrings__Default is required for PostgreSQL.");
                }
                services.AddDbContextFactory<PostgresInvoicingDbContext>(o => o.UseNpgsql(connectionString));
                services.AddSingleton<IDbContextFactory<InvoicingDbContext>, Adapter<PostgresInvoicingDbContext>>();
                break;
            default:
                throw new InvalidOperationException($"Unknown Database:Provider '{provider}'. Use sqlite or postgres.");
        }
    }

    private sealed class Adapter<T>(IDbContextFactory<T> inner) : IDbContextFactory<InvoicingDbContext>
        where T : InvoicingDbContext
    {
        public InvoicingDbContext CreateDbContext() => inner.CreateDbContext();
    }
}

/// <summary>Used by "dotnet ef migrations add ... --context SqliteInvoicingDbContext".</summary>
public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteInvoicingDbContext>
{
    public SqliteInvoicingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteInvoicingDbContext>().UseSqlite("Data Source=design.db").Options);
}

/// <summary>Used by "dotnet ef migrations add ... --context PostgresInvoicingDbContext".</summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresInvoicingDbContext>
{
    public PostgresInvoicingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresInvoicingDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
