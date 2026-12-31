using Invoicing.Auth;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;

namespace Invoicing;

/// <summary>A small fictitious company for trying the application out, in Finnish or English. Added only to a database without users.</summary>
public static partial class SampleData
{
    /// <summary>The password of every sample user. Documented in the README, so never use the sample data for real work.</summary>
    public const string Password = "sample-password";

    public static async Task AddAsync(IServiceProvider services, string language)
    {
        ArgumentNullException.ThrowIfNull(services);
        string In(string finnish, string english) => language == "en" ? english : finnish;
        await using var db = await services.GetRequiredService<IDbContextFactory<InvoicingDbContext>>().CreateDbContextAsync();
        if (await db.Users.AnyAsync())
        {
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        var settings = await db.Settings.SingleAsync();
        settings.Seller = DemoData.Seller(language);
        void Add(string name, string email, UserRole role)
        {
            var user = new User { Name = name, Email = email, Role = role, Locale = language };
            AccountService.SetPassword(user, Password);
            db.Users.Add(user);
        }
        Add(In("Aino Ylläpitäjä", "Aino Admin"), "admin@example.com", UserRole.Admin);
        Add(In("Lauri Laskuttaja", "Laura Invoicer"), "editor@example.com", UserRole.Editor);
        Add(In("Kati Katselija", "Kate Viewer"), "viewer@example.com", UserRole.Viewer);
        await db.SaveChangesAsync();
        await DemoData.AddAsync(db, services.GetRequiredService<ClockService>().In(TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId)), language, CancellationToken.None);
        await tx.CommitAsync();
        Added(services.GetRequiredService<ILoggerFactory>().CreateLogger("Invoicing.SampleData"));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sample data added. Its users have a published password: do not use this database for real work.")]
    private static partial void Added(ILogger logger);
}
