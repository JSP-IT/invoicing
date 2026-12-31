namespace Invoicing.Domain;

/// <summary>The roles, least privileged first. The single sign-on role names are these in lower case.</summary>
public enum UserRole
{
    /// <summary>Sees invoices, customers and reports.</summary>
    Viewer = 0,

    /// <summary>Also makes and issues invoices and credit notes, and records payments.</summary>
    Editor = 1,

    /// <summary>Also manages users, the seller's details, numbering and VAT rates, and sees the audit log.</summary>
    Admin = 2,
}

public sealed class User
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Stored in lower case; unique.</summary>
    public required string Email { get; set; }

    /// <summary>Empty for users who sign in only through single sign-on.</summary>
    public string PasswordHash { get; set; } = "";

    /// <summary>The subject ("sub") of the linked single sign-on account, or null; unique.</summary>
    public string? OidcSubject { get; set; }

    public UserRole Role { get; set; } = UserRole.Viewer;

    /// <summary>User interface language: "fi" or "en".</summary>
    public string Locale { get; set; } = "fi";

    public bool IsActive { get; set; } = true;

    /// <summary>IANA time zone of the person, or null for the organisation's time zone.</summary>
    public string? TimeZoneId { get; set; }

    /// <summary>Changes when the password changes or the account is deactivated, which ends existing sessions.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public int FailedLogins { get; set; }

    public DateTime? LockedUntilUtc { get; set; }

    public DateTime? LastLoginUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// A fictitious person of the Business Suite demo data, which removes it again. Demo users cannot sign in: they
    /// have no password, are inactive and are never linked to a single sign-on account.
    /// </summary>
    public bool IsDemo { get; set; }

    public bool IsAdmin => Role == UserRole.Admin;

    public bool HasPassword => PasswordHash.Length > 0;
}
