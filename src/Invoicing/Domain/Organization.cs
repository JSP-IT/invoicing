namespace Invoicing.Domain;

/// <summary>Where a record came from: an app of the suite, the record's id there, its name at that moment and its page.</summary>
public sealed class RecordRef
{
    public const int UrlMaxLength = 500;

    public string? App { get; set; }

    public string? Id { get; set; }

    public string? Title { get; set; }

    public string? Url { get; set; }

    public bool IsSet => App is not null && Id is not null;

    public bool Is(string app, string id) => App == app && Id == id;

    public RecordRef Copy() => new() { App = App, Id = Id, Title = Title, Url = Url };
}

/// <summary>A customer of the organisation's own register. An invoice copies the details, so later changes do not touch it.</summary>
public sealed class Customer
{
    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public required string Name { get; set; }

    /// <summary>A private person. Only tells how the customer is shown; the invoice is the same.</summary>
    public bool IsPerson { get; set; }

    public string? CustomerNumber { get; set; }

    public string? BusinessId { get; set; }

    public string? VatId { get; set; }

    public string? ContactPerson { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Address { get; set; }

    /// <summary>Where invoices are sent, or null when it is the same as <see cref="Address"/>.</summary>
    public string? BillingAddress { get; set; }

    public string? BillingEmail { get; set; }

    /// <summary>Days to pay, or null for the organisation's own term.</summary>
    public int? PaymentTermDays { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>The customer in another app of the suite, when it was taken from there.</summary>
    public RecordRef Source { get; set; } = new();

    public bool IsDemo { get; set; }
}

/// <summary>A VAT rate that can be chosen for a sale on the days it is in force.</summary>
public sealed class VatRate
{
    public int Id { get; set; }

    /// <summary>In percent, such as 25.5.</summary>
    public decimal Rate { get; set; }

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    public bool IsValidOn(DateOnly day) => (ValidFrom is not { } from || day >= from) && (ValidTo is not { } to || day <= to);
}

/// <summary>Organisation-wide settings, stored as a single row: the seller's details that new invoices copy, and the numbering.</summary>
public sealed class Settings
{
    public const int ImportIdMaxLength = 100;

    /// <summary>The smallest first number: a reference number needs three digits before its check digit.</summary>
    public const long MinNumber = 100;

    public const long MaxNumber = 999_999_999_999;

    public int Id { get; set; } = 1;

    public Seller Seller { get; set; } = new();

    public string TimeZoneId { get; set; } = "Europe/Helsinki";

    public int PaymentTermDays { get; set; } = 14;

    /// <summary>Letters before the number, such as "L-". The numbers after it are one series, whatever the prefix is.</summary>
    public string NumberPrefix { get; set; } = "";

    /// <summary>The number that the next invoice or credit note gets when it is issued.</summary>
    public long NextNumber { get; set; } = 1001;

    /// <summary>The id of the suite export that was last imported here, or null.</summary>
    public string? LastImportId { get; set; }
}

/// <summary>One entry of the audit trail. The database refuses changes to entries.</summary>
public sealed class AuditEntry
{
    public const int DetailMaxLength = 2000;

    public long Id { get; set; }

    public DateTime Utc { get; set; }

    public int? ActorId { get; set; }

    /// <summary>The person's name at the time, or "System".</summary>
    public required string ActorName { get; set; }

    public required string Action { get; set; }

    /// <summary>The user it is about, or null.</summary>
    public int? SubjectId { get; set; }

    /// <summary>What it is about, such as "invoice:12".</summary>
    public string? Target { get; set; }

    public string? Detail { get; set; }

    public bool IsDemo { get; set; }
}
