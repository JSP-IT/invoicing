using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Invoicing.Data;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Work;

/// <summary>What the application keeps about one of its users, as one JSON file for that person.</summary>
public sealed class PersonalDataService(IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Finnish letters stay readable. The file is downloaded, never shown inside a page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The person's own data, or for an administrator anyone's. An export made for someone else goes to the audit trail.</summary>
    public async Task<byte[]> ExportAsync(Actor actor, int userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var person = userId == actor.UserId || actor.IsAdmin ? await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct) : null;
        if (person is null)
        {
            throw new WorkException("not_found");
        }
        var audit = await db.AuditEntries.AsNoTracking().Where(a => a.SubjectId == userId || a.ActorId == userId).OrderBy(a => a.Id).ToListAsync(ct);
        var data = new
        {
            ExportedUtc = clocks.UtcNow,
            Person = new { person.Id, person.Name, person.Email, person.Role, person.Locale, person.TimeZoneId, person.IsActive, person.CreatedUtc, person.LastLoginUtc },
            AuditTrail = audit.Select(a => new { a.Utc, By = a.ActorName, a.Action, a.Target, Detail = a.SubjectId == userId ? a.Detail : null }),
        };
        if (userId != actor.UserId)
        {
            Audit.Add(db, actor, clocks.UtcNow, "personal_data.exported", userId, $"user:{userId}");
            await db.SaveChangesAsync(ct);
        }
        return JsonSerializer.SerializeToUtf8Bytes(data, Json);
    }
}
