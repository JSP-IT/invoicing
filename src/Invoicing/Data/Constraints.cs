using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Invoicing.Data;

/// <summary>
/// Rules that the database keeps itself, also for requests at the same moment and for a program that bypasses the
/// application: an issued invoice, its rows, its VAT totals and its PDF do not change, numbers have no gaps, a payment is
/// only marked removed, a time entry is on one live invoice, and a line of the audit trail does not change. Example
/// invoices have no running number and can be deleted. The texts are part of the first migration: a change needs a new migration.
/// </summary>
public static class Constraints
{
    public const string Locked = "invoice_locked";
    public const string Gap = "number_gap";
    public const string PaymentLocked = "payment_locked";
    public const string AppendOnly = "append_only";
    public const string HourTwice = "IX_HourClaims_Live";

    /// <summary>The namespace of the PostgreSQL advisory locks that put changes in line.</summary>
    private const int LockSpace = 1231975500;

    /// <summary>The columns of an issued invoice that may still change: its settlement, and links that a deletion clears.</summary>
    public static readonly IReadOnlyList<string> Changing =
        ["PaidTotal", "CreditedTotal", "Settlement", "Version", "UpdatedUtc", "CustomerId", "CreatedById", "IssuedById"];

    /// <summary>The columns of an issued invoice that never change. A test compares the two lists to the model.</summary>
    public static readonly IReadOnlyList<string> Fixed =
    [
        "Id", "Uid", "Kind", "Status", "Title", "Reference", "Notes", "Language", "Currency", "PricesIncludeVat", "ExemptNote", "DeliveryStart", "DeliveryDate",
        "PaymentTermDays", "CreditsId", "CreditReason", "Sequence", "Number", "ReferenceNumber", "IssueDate", "DueDate", "IssuedUtc", "IssuedByName",
        "NetTotal", "VatTotal", "GrossTotal", "CreatedUtc", "IsDemo",
        "Buyer_Name", "Buyer_CustomerNumber", "Buyer_BusinessId", "Buyer_BusinessKey", "Buyer_VatId", "Buyer_ContactPerson", "Buyer_Email", "Buyer_Phone",
        "Buyer_Address", "Buyer_BillingAddress", "BuyerSource_App", "BuyerSource_Id", "BuyerSource_Title", "BuyerSource_Url",
        "Project_App", "Project_Id", "Project_Title", "Project_Url", "Source_App", "Source_Id", "Source_Title", "Source_Url",
        "Seller_Name", "Seller_BusinessId", "Seller_VatId", "Seller_VatRegistered", "Seller_Address", "Seller_Email", "Seller_Phone", "Seller_Website",
        "Seller_Iban", "Seller_Bic", "Seller_Terms",
    ];

    public static IEnumerable<string> SqliteCreate()
    {
        const string Issued = "EXISTS (SELECT 1 FROM Invoices i WHERE i.Id = {0}.InvoiceId AND i.Status = 1)";
        const string Real = "EXISTS (SELECT 1 FROM Invoices i WHERE i.Id = OLD.InvoiceId AND i.Status = 1 AND i.IsDemo = 0)";
        static string Refuse(string name, string when, string table, string condition, string rule) =>
            $"CREATE TRIGGER inv_{name} BEFORE {when} ON {table} FOR EACH ROW WHEN {condition} BEGIN SELECT RAISE(ABORT, '{rule}'); END;";

        yield return Refuse("insert_issued", "INSERT", "Invoices", "NEW.Status <> 0", Locked);
        yield return Refuse("issued", "UPDATE", "Invoices", $"OLD.Status = 1 AND ({string.Join(" OR ", Fixed.Select(c => $"NEW.{c} IS NOT OLD.{c}"))})", Locked);
        yield return Refuse("issued_delete", "DELETE", "Invoices", "OLD.Status = 1 AND OLD.IsDemo = 0", Locked);
        yield return Refuse("number", "UPDATE", "Invoices", """
            OLD.Status = 0 AND NEW.Status = 1 AND CASE WHEN NEW.IsDemo = 1 THEN NEW.Sequence IS NOT NULL
                ELSE NEW.Sequence IS NULL OR NEW.Sequence <> COALESCE((SELECT MAX(Sequence) + 1 FROM Invoices WHERE Status = 1), NEW.Sequence) END
            """, Gap);
        foreach (var (name, table) in new[] { ("rows", "InvoiceRows"), ("vat", "InvoiceVats") })
        {
            yield return Refuse(name + "_insert", "INSERT", table, string.Format(null, Issued, "NEW"), Locked);
            yield return Refuse(name + "_update", "UPDATE", table, $"{string.Format(null, Issued, "OLD")} OR {string.Format(null, Issued, "NEW")}", Locked);
            yield return Refuse(name + "_delete", "DELETE", table, Real, Locked);
        }
        yield return Refuse("file_update", "UPDATE", "InvoiceFiles", "1", Locked);
        yield return Refuse("file_delete", "DELETE", "InvoiceFiles", Real, Locked);
        yield return Refuse("hours_insert", "INSERT", "HourClaims", "EXISTS (SELECT 1 FROM InvoiceRows r JOIN Invoices i ON i.Id = r.InvoiceId WHERE r.Id = NEW.RowId AND i.Status = 1)", Locked);
        yield return Refuse("hours_update", "UPDATE", "HourClaims", """
            OLD.ReleasedUtc IS NOT NULL OR NEW.ReleasedUtc IS NULL OR NEW.RowId IS NOT OLD.RowId OR NEW.App IS NOT OLD.App OR NEW.EntryId IS NOT OLD.EntryId
                OR NEW.EntryVersion IS NOT OLD.EntryVersion OR NEW.Date IS NOT OLD.Date OR NEW.Minutes IS NOT OLD.Minutes
            """, Locked);
        yield return Refuse("hours_delete", "DELETE", "HourClaims",
            "EXISTS (SELECT 1 FROM InvoiceRows r JOIN Invoices i ON i.Id = r.InvoiceId WHERE r.Id = OLD.RowId AND i.Status = 1 AND i.IsDemo = 0)", Locked);
        yield return Refuse("payment_insert", "INSERT", "Payments", $"NOT {string.Format(null, Issued, "NEW")}", PaymentLocked);
        yield return Refuse("payment_update", "UPDATE", "Payments", """
            NEW.CreatedById IS NOT OLD.CreatedById AND NEW.CreatedById IS NOT NULL OR (NEW.RemovedUtc IS NOT OLD.RemovedUtc AND OLD.RemovedUtc IS NOT NULL)
                OR (OLD.RemovedUtc IS NOT NULL AND (NEW.RemovedByName IS NOT OLD.RemovedByName OR NEW.RemovedReason IS NOT OLD.RemovedReason))
                OR NEW.Id IS NOT OLD.Id OR NEW.Uid IS NOT OLD.Uid OR NEW.InvoiceId IS NOT OLD.InvoiceId OR NEW.Date IS NOT OLD.Date OR NEW.Amount IS NOT OLD.Amount
                OR NEW.Note IS NOT OLD.Note OR NEW.CreatedUtc IS NOT OLD.CreatedUtc OR NEW.CreatedByName IS NOT OLD.CreatedByName
            """, PaymentLocked);
        yield return Refuse("payment_delete", "DELETE", "Payments", Real, PaymentLocked);
        yield return Refuse("audit", "UPDATE", "AuditEntries", """
            NEW.ActorId IS NOT NULL OR NEW.Utc IS NOT OLD.Utc OR NEW.ActorName IS NOT OLD.ActorName OR NEW.Action IS NOT OLD.Action
                OR NEW.SubjectId IS NOT OLD.SubjectId OR NEW.Target IS NOT OLD.Target OR NEW.Detail IS NOT OLD.Detail
            """, AppendOnly);
        foreach (var index in Indexes)
        {
            yield return index;
        }
    }

    public static IEnumerable<string> PostgresCreate() =>
    [
        $"""
        CREATE FUNCTION inv_invoice() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF TG_OP = 'INSERT' THEN
                IF NEW."Status" <> 0 THEN RAISE EXCEPTION '{Locked}'; END IF;
                RETURN NEW;
            END IF;
            IF TG_OP = 'DELETE' THEN
                IF OLD."Status" = 1 AND NOT OLD."IsDemo" THEN RAISE EXCEPTION '{Locked}'; END IF;
                RETURN OLD;
            END IF;
            IF OLD."Status" = 1 AND (to_jsonb(NEW) - ARRAY[{string.Join(", ", Changing.Select(c => $"'{c}'"))}])
                    IS DISTINCT FROM (to_jsonb(OLD) - ARRAY[{string.Join(", ", Changing.Select(c => $"'{c}'"))}])
            THEN RAISE EXCEPTION '{Locked}'; END IF;
            IF OLD."Status" = 0 AND NEW."Status" = 1 THEN
                IF NEW."IsDemo" THEN
                    IF NEW."Sequence" IS NOT NULL THEN RAISE EXCEPTION '{Gap}'; END IF;
                ELSE
                    PERFORM pg_advisory_xact_lock({LockSpace}, 0);
                    IF NEW."Sequence" IS NULL OR NEW."Sequence" <> COALESCE((SELECT MAX("Sequence") + 1 FROM "Invoices" WHERE "Status" = 1), NEW."Sequence")
                    THEN RAISE EXCEPTION '{Gap}'; END IF;
                END IF;
            END IF;
            RETURN NEW; END $$;
        """,
        """CREATE TRIGGER inv_invoice BEFORE INSERT OR UPDATE OR DELETE ON "Invoices" FOR EACH ROW EXECUTE FUNCTION inv_invoice();""",
        // Example data may be deleted. A row that goes with its invoice does not see the invoice any more.
        $"""
        CREATE FUNCTION inv_part() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF TG_OP <> 'INSERT' AND EXISTS (SELECT 1 FROM "Invoices" i WHERE i."Id" = OLD."InvoiceId" AND i."Status" = 1 AND (TG_OP = 'UPDATE' OR NOT i."IsDemo"))
            THEN RAISE EXCEPTION '{Locked}'; END IF;
            IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
            IF EXISTS (SELECT 1 FROM "Invoices" i WHERE i."Id" = NEW."InvoiceId" AND i."Status" = 1) THEN RAISE EXCEPTION '{Locked}'; END IF;
            RETURN NEW; END $$;
        """,
        """CREATE TRIGGER inv_part BEFORE INSERT OR UPDATE OR DELETE ON "InvoiceRows" FOR EACH ROW EXECUTE FUNCTION inv_part();""",
        """CREATE TRIGGER inv_part BEFORE INSERT OR UPDATE OR DELETE ON "InvoiceVats" FOR EACH ROW EXECUTE FUNCTION inv_part();""",
        $"""
        CREATE FUNCTION inv_file() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF TG_OP = 'UPDATE' OR EXISTS (SELECT 1 FROM "Invoices" i WHERE i."Id" = OLD."InvoiceId" AND i."Status" = 1 AND NOT i."IsDemo")
            THEN RAISE EXCEPTION '{Locked}'; END IF;
            RETURN OLD; END $$;
        """,
        """CREATE TRIGGER inv_file BEFORE UPDATE OR DELETE ON "InvoiceFiles" FOR EACH ROW EXECUTE FUNCTION inv_file();""",
        $"""
        CREATE FUNCTION inv_hours() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF TG_OP = 'UPDATE' THEN
                IF OLD."ReleasedUtc" IS NOT NULL OR NEW."ReleasedUtc" IS NULL OR (to_jsonb(NEW) - 'ReleasedUtc') IS DISTINCT FROM (to_jsonb(OLD) - 'ReleasedUtc')
                THEN RAISE EXCEPTION '{Locked}'; END IF;
                RETURN NEW;
            END IF;
            IF TG_OP = 'INSERT' THEN
                IF EXISTS (SELECT 1 FROM "InvoiceRows" r JOIN "Invoices" i ON i."Id" = r."InvoiceId" WHERE r."Id" = NEW."RowId" AND i."Status" = 1)
                THEN RAISE EXCEPTION '{Locked}'; END IF;
                RETURN NEW;
            END IF;
            IF EXISTS (SELECT 1 FROM "InvoiceRows" r JOIN "Invoices" i ON i."Id" = r."InvoiceId" WHERE r."Id" = OLD."RowId" AND i."Status" = 1 AND NOT i."IsDemo")
            THEN RAISE EXCEPTION '{Locked}'; END IF;
            RETURN OLD; END $$;
        """,
        """CREATE TRIGGER inv_hours BEFORE INSERT OR UPDATE OR DELETE ON "HourClaims" FOR EACH ROW EXECUTE FUNCTION inv_hours();""",
        $"""
        CREATE FUNCTION inv_payment() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF TG_OP = 'INSERT' THEN
                IF NOT EXISTS (SELECT 1 FROM "Invoices" i WHERE i."Id" = NEW."InvoiceId" AND i."Status" = 1) THEN RAISE EXCEPTION '{PaymentLocked}'; END IF;
                RETURN NEW;
            END IF;
            IF TG_OP = 'DELETE' THEN
                IF EXISTS (SELECT 1 FROM "Invoices" i WHERE i."Id" = OLD."InvoiceId" AND i."Status" = 1 AND NOT i."IsDemo") THEN RAISE EXCEPTION '{PaymentLocked}'; END IF;
                RETURN OLD;
            END IF;
            IF (to_jsonb(NEW) - ARRAY['CreatedById', 'RemovedUtc', 'RemovedByName', 'RemovedReason'])
                    IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['CreatedById', 'RemovedUtc', 'RemovedByName', 'RemovedReason'])
                OR (NEW."CreatedById" IS DISTINCT FROM OLD."CreatedById" AND NEW."CreatedById" IS NOT NULL)
                OR (OLD."RemovedUtc" IS NOT NULL AND (NEW."RemovedUtc" IS DISTINCT FROM OLD."RemovedUtc" OR NEW."RemovedByName" IS DISTINCT FROM OLD."RemovedByName"
                    OR NEW."RemovedReason" IS DISTINCT FROM OLD."RemovedReason"))
            THEN RAISE EXCEPTION '{PaymentLocked}'; END IF;
            RETURN NEW; END $$;
        """,
        """CREATE TRIGGER inv_payment BEFORE INSERT OR UPDATE OR DELETE ON "Payments" FOR EACH ROW EXECUTE FUNCTION inv_payment();""",
        // Only the person of a step may be cleared, when their user is deleted.
        $"""
        CREATE FUNCTION inv_append_only() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            IF NEW."ActorId" IS NOT NULL OR (to_jsonb(NEW) - 'ActorId') IS DISTINCT FROM (to_jsonb(OLD) - 'ActorId')
            THEN RAISE EXCEPTION '{AppendOnly}'; END IF;
            RETURN NEW; END $$;
        """,
        """CREATE TRIGGER inv_audit BEFORE UPDATE ON "AuditEntries" FOR EACH ROW EXECUTE FUNCTION inv_append_only();""",
        .. Indexes,
    ];

    /// <summary>Indexes on the parts of a reference, which the model cannot describe.</summary>
    private static readonly string[] Indexes =
    [
        """CREATE INDEX "IX_Invoices_Source" ON "Invoices" ("Source_App", "Source_Id");""",
        """CREATE INDEX "IX_Invoices_Project" ON "Invoices" ("Project_App", "Project_Id");""",
        """CREATE INDEX "IX_Invoices_BuyerSource" ON "Invoices" ("BuyerSource_App", "BuyerSource_Id");""",
        """CREATE INDEX "IX_Invoices_BusinessKey" ON "Invoices" ("Buyer_BusinessKey");""",
    ];

    /// <summary>
    /// Puts changes in line until the transaction ends: those of one invoice by its id, and with 0 everything that gives
    /// numbers or looks for duplicates. SQLite has one writer at a time and needs nothing.
    /// </summary>
    public static async Task LockAsync(InvoicingDbContext db, int invoiceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockSpace}, {invoiceId})", ct);
        }
    }

    /// <summary>The rule the database refused a change for, or null for another error.</summary>
    public static string? Violated(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            var text = e switch
            {
                PostgresException { ConstraintName: { Length: > 0 } name } => name,
                PostgresException pg => pg.MessageText,
                SqliteException sqlite => sqlite.Message,
                _ => "",
            };
            foreach (var rule in new[] { Locked, Gap, PaymentLocked, AppendOnly, HourTwice })
            {
                if (text.Contains(rule, StringComparison.Ordinal))
                {
                    return rule;
                }
            }
            // SQLite names the columns of a unique index, not the index.
            if (text.Contains("UNIQUE constraint failed: HourClaims.App", StringComparison.Ordinal))
            {
                return HourTwice;
            }
        }
        return null;
    }
}
