using System.Globalization;
using Invoicing.Data;
using Invoicing.Domain;

namespace Invoicing.Work;

/// <summary>A signed-in person who does something.</summary>
public sealed record Actor(int UserId, UserRole Role, string Name)
{
    public bool IsAdmin => Role == UserRole.Admin;

    /// <summary>May make and issue invoices and record payments. Everyone signed in may read them.</summary>
    public bool CanEdit => Role >= UserRole.Editor;

    public static Actor For(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new(user.Id, user.Role, user.Name);
    }
}

/// <summary>A refused action. Each key has a translation "error.{key}".</summary>
public sealed class WorkException(string key) : Exception($"Refused: {key}")
{
    public string Key { get; } = key;
}

/// <summary>Who may do what. Every service asks here, on the server, for every action.</summary>
public static class Access
{
    public static void RequireEditor(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.CanEdit)
        {
            throw new WorkException("forbidden");
        }
    }

    public static void RequireAdmin(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.IsAdmin)
        {
            throw new WorkException("forbidden");
        }
    }
}

/// <summary>Checks and cleans what people type.</summary>
public static class Input
{
    /// <summary>The text without the spaces around it, or null when it is empty. Refuses one that is too long.</summary>
    public static string? Optional(string? value, int max, string refusal = "too_long")
    {
        var text = (value ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return text.Length > max || text.Contains('\0', StringComparison.Ordinal) ? throw new WorkException(refusal) : text.Length > 0 ? text : null;
    }

    public static string Required(string? value, int max, string refusal = "name") => Optional(value, max, refusal) ?? throw new WorkException(refusal);

    /// <summary>Reads a number with a comma or a dot and spaces between thousands, with at most the given number of decimals.</summary>
    public static bool TryNumber(string? text, int decimals, out decimal value)
    {
        var plain = string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c))).Replace(',', '.').Replace('\u2212', '-');
        return decimal.TryParse(plain, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && Core.Money.HasDecimals(value, decimals) && Math.Abs(value) <= Core.Money.Max;
    }
}

/// <summary>Adds steps to the audit trail. Details never have names of customers or free text: they would live on there after a correction.</summary>
public static class Audit
{
    public static void Add(InvoicingDbContext db, Actor actor, DateTime utc, string action, int? subjectId, string target, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actor);
        db.AuditEntries.Add(new AuditEntry
        {
            Utc = utc,
            ActorId = actor.UserId,
            ActorName = actor.Name,
            Action = action,
            SubjectId = subjectId,
            Target = target,
            Detail = detail is { Length: > AuditEntry.DetailMaxLength } ? detail[..AuditEntry.DetailMaxLength] : detail,
        });
    }

    /// <summary>An amount for the trail, always with a dot.</summary>
    public static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Invoice(int id) => string.Create(CultureInfo.InvariantCulture, $"invoice:{id}");
}
