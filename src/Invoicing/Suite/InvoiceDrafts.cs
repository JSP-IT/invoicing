using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;
using Text = Invoicing.Localization.Text;

namespace Invoicing.Suite;

/// <summary>A field of a request that is not valid. The path is that of the request, such as "rows[0].name".</summary>
public sealed record DraftIssue(string Path, string Message);

public sealed record DraftAnswer(string Id, string Title, string Status, string Url);

public sealed record DraftResponse(int Contract, string App, DraftAnswer Draft);

/// <summary>An invoice that already has some of the rows.</summary>
public sealed record ExistingInvoice(string Id, string Title, string Status, string Url);

public sealed record DraftError(string Error, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DraftIssue>? Issues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Rows = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExistingInvoice>? Existing = null);

/// <summary>
/// The invoice draft endpoint (integration contract 1): another app sends the rows of its record, such as an accepted
/// quotation, and gets the address of a draft. Nothing is issued or sent. A row that is on a live invoice already is
/// refused until the person confirms it.
/// </summary>
public static partial class InvoiceDrafts
{
    public const string Path = "/api/suite/invoice-drafts";
    public const int MaxRows = 200;

    /// <summary>The most invoices that a refusal tells. The answer must stay small enough for the sender.</summary>
    private const int MaxExisting = 20;

    /// <summary>200 rows with the longest texts, and some room.</summary>
    private const int MaxBytes = 4 * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost(Path, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite, CancellationToken ct) =>
            SuiteApi.RunAsync(http, "error.suite_editor", caller => ReceiveAsync(http, caller, dbFactory, clocks, suite, ct), UserRole.Editor))
            .AllowAnonymous().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBytes));

    private static async Task<IResult> ReceiveAsync(HttpContext http, SuiteCaller caller, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, SuiteSettings suite, CancellationToken ct)
    {
        IResult Refuse(int status, string code, string key, IReadOnlyList<DraftIssue>? issues = null, IReadOnlyList<string>? rows = null, IReadOnlyList<ExistingInvoice>? existing = null) =>
            Results.Json(new DraftError(code, caller.T(key), issues, rows, existing), statusCode: status);

        JsonDocument body;
        try
        {
            if (!http.Request.HasJsonContentType())
            {
                return Refuse(400, "invalid_json", "error.suite_invalid_json");
            }
            body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
        }
        catch (JsonException)
        {
            return Refuse(400, "invalid_json", "error.suite_invalid_json");
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return SuiteErrors.Problem(e.StatusCode, "too_large", caller.T("error.suite_too_large"), "The request body is too large.");
        }
        using (body)
        {
            if (body.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Refuse(400, "invalid_json", "error.suite_invalid_json");
            }
            var reader = new Reader(caller);
            var key = http.Request.Headers["Idempotency-Key"].ToString();
            if (key.Length > 0 && !KeyPattern().IsMatch(key))
            {
                reader.Wrong("Idempotency-Key", "draft.format");
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var registered = (await db.Settings.AsNoTracking().SingleAsync(ct)).Seller.VatRegistered;
            var draft = reader.Read(body.RootElement, registered);
            if (reader.Issues.Count > 0 || draft is null)
            {
                return Refuse(400, "validation", "error.api_validation", reader.Issues);
            }

            var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(body.RootElement))));
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Two requests for the same rows at the same moment must see each other.
            await Constraints.LockAsync(db, 0, ct);
            if (key.Length > 0 && await db.DraftRequests.Include(r => r.Invoice).SingleOrDefaultAsync(r => r.UserId == caller.User.Id && r.Key == key, ct) is { } earlier)
            {
                if (earlier.Fingerprint != fingerprint)
                {
                    return Refuse(422, "idempotency_key_reused", "error.suite_key_reused");
                }
                http.Response.Headers["Idempotent-Replayed"] = "true";
                return Results.Json(Answer(caller, suite, earlier.Invoice, await clocks.TodayAsync(ct)));
            }
            if (!draft.Repeat && await TakenAsync(db, draft.Invoice, ct) is { Count: > 0 } taken)
            {
                var ids = taken.Select(t => t.SourceRowId).ToHashSet(StringComparer.Ordinal);
                var today = await clocks.TodayAsync(ct);
                return Refuse(409, "already_invoiced", "error.suite_already_invoiced", rows: [.. draft.Invoice.Rows.Select(r => r.SourceRowId!).Where(ids.Contains)],
                    existing: [.. taken.Select(t => t.Invoice).DistinctBy(i => i.Id).OrderBy(i => i.Id).Take(MaxExisting).Select(i => new ExistingInvoice(SuiteIds.Invoice(i.Id), Title(i), StatusOf(i, today), Page(suite, i.Id)))]);
            }

            var invoice = draft.Invoice;
            var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
            var customer = await CustomerService.ForDraftAsync(db, draft.Customer, ct);
            invoice.Customer = customer;
            // The details of the request, and what only the register knows.
            invoice.Buyer.CustomerNumber = customer.CustomerNumber;
            invoice.Buyer.VatId = customer.VatId;
            invoice.Buyer.Address ??= customer.Address;
            invoice.PaymentTermDays = customer.PaymentTermDays ?? settings.PaymentTermDays;
            invoice.Language = Text.Normalize(caller.Language);
            (invoice.CreatedUtc, invoice.UpdatedUtc, invoice.CreatedById) = (clocks.UtcNow, clocks.UtcNow, caller.User.Id);
            InvoiceService.SetTotals(invoice);
            db.Invoices.Add(invoice);
            if (key.Length > 0)
            {
                db.DraftRequests.Add(new() { UserId = caller.User.Id, Key = key, Fingerprint = fingerprint, Invoice = invoice });
            }
            await db.SaveChangesAsync(ct);
            Audit.Add(db, caller.Actor, clocks.UtcNow, "invoice.received", null, Audit.Invoice(invoice.Id),
                string.Create(CultureInfo.InvariantCulture, $"from:{invoice.Source.App}/{invoice.Source.Id} rows:{invoice.Rows.Count} total:{Audit.Amount(invoice.GrossTotal)}{(draft.Repeat ? " repeat" : "")}"));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Json(Answer(caller, suite, invoice, await clocks.TodayAsync(ct)), statusCode: StatusCodes.Status201Created);
        }
    }

    private static async Task<List<(string SourceRowId, Invoice Invoice)>> TakenAsync(InvoicingDbContext db, Invoice draft, CancellationToken ct)
    {
        var wanted = draft.Rows.Select(r => r.SourceRowId!).ToHashSet(StringComparer.Ordinal);
        return [.. (await InvoicedRowsAsync(db, draft.Source.App!, draft.Source.Id!, ct)).Where(r => wanted.Contains(r.SourceRowId))];
    }

    /// <summary>The rows of a record of another app that are on a draft or an issued invoice and have not been credited in full.</summary>
    internal static async Task<List<(string SourceRowId, Invoice Invoice)>> InvoicedRowsAsync(InvoicingDbContext db, string app, string id, CancellationToken ct)
    {
        var invoices = await db.Invoices.AsNoTracking().Include(i => i.Rows).Where(i => !i.IsDemo && i.Kind == InvoiceKind.Invoice && i.Settlement != Settlement.Credited && i.Source.App == app && i.Source.Id == id).ToListAsync(ct);
        var numbers = invoices.Select(i => i.Id).ToList();
        var credited = InvoiceService.CreditedRows(await db.Invoices.AsNoTracking().Include(i => i.Rows).Where(i => i.CreditsId != null && numbers.Contains(i.CreditsId.Value)).ToListAsync(ct));
        return [.. from invoice in invoices
                   from row in invoice.Rows
                   where row.SourceRowId is not null && !(credited.TryGetValue(row.Id, out var gone) && gone == row.Amount)
                   select (row.SourceRowId!, invoice)];
    }

    private static DraftResponse Answer(SuiteCaller caller, SuiteSettings suite, Invoice invoice, DateOnly today) =>
        new(1, SuiteSettings.App, new(SuiteIds.Invoice(invoice.Id), invoice.Title, StatusOf(invoice, today), Page(suite, invoice.Id)));

    internal static string Title(Invoice invoice) => invoice.Number is null ? invoice.Title : $"{invoice.Number} {invoice.Title}".TrimEnd();

    internal static string StatusOf(Invoice invoice, DateOnly today) => JsonNamingPolicy.SnakeCaseLower.ConvertName(invoice.State(today).ToString());

    internal static string Page(SuiteSettings suite, int id) => string.Create(CultureInfo.InvariantCulture, $"{suite.PublicUrl}/invoices/{id}");

    /// <summary>The request without spaces and with its fields in order, so that the same request always has the same fingerprint.</summary>
    private static string Canonical(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(',', element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => JsonSerializer.Serialize(p.Name) + ":" + Canonical(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(',', element.EnumerateArray().Select(Canonical)) + "]",
        JsonValueKind.String => JsonSerializer.Serialize(element.GetString()),
        _ => element.GetRawText(),
    };

    private sealed record Draft(Invoice Invoice, Customer Customer, bool Repeat);

    /// <summary>Reads the request and collects everything that is wrong in it.</summary>
    private sealed class Reader(SuiteCaller caller)
    {
        public List<DraftIssue> Issues { get; } = [];

        public void Wrong(string path, string key, params object?[] args) => Issues.Add(new(path, caller.T(key, args)));

        public Draft? Read(JsonElement root, bool registered)
        {
            var source = Reference(root, "source", required: true);
            var customer = Customer(root);
            var invoice = new Invoice
            {
                Title = Line(root, "title", "title", 200) ?? "",
                Reference = Line(root, "reference", "reference", 100),
                PricesIncludeVat = Flag(root, "pricesIncludeVat"),
            };
            var currency = Line(root, "currency", "currency", 3, required: true);
            if (currency is not null && currency != Invoice.Euro)
            {
                Wrong("currency", "draft.currency");
            }
            invoice.Project = Reference(root, "project", required: false) ?? new();
            Rows(root, invoice, registered);
            var repeat = Flag(root, "repeat");
            if (source is null || customer is null || Issues.Count > 0)
            {
                return null;
            }
            invoice.Source = source;
            if (invoice.Title.Length == 0)
            {
                invoice.Title = source.Title!;
            }
            invoice.BuyerSource = customer.Source.Copy();
            invoice.Buyer = new()
            {
                Name = customer.Name,
                BusinessId = customer.BusinessId,
                BusinessKey = Buyer.Key(customer.BusinessId),
                ContactPerson = customer.ContactPerson,
                Email = customer.Email,
                Phone = customer.Phone,
                Address = customer.Address,
                BillingAddress = customer.BillingAddress,
            };
            return new(invoice, customer, repeat);
        }

        private Customer? Customer(JsonElement root)
        {
            if (!root.TryGetProperty("customer", out var given) || given.ValueKind != JsonValueKind.Object)
            {
                Wrong("customer", "draft.required");
                return null;
            }
            var name = Line(given, "name", "customer.name", 200, required: true);
            var customer = new Customer
            {
                Name = name ?? "",
                BusinessId = Line(given, "businessId", "customer.businessId", 50),
                ContactPerson = Line(given, "contactPerson", "customer.contactPerson", 150),
                Email = Line(given, "email", "customer.email", 255),
                Phone = Line(given, "phone", "customer.phone", 50),
                Address = Lines(given, "address", "customer.address", 500),
                BillingAddress = Lines(given, "billingAddress", "customer.billingAddress", 500),
            };
            // A customer that was typed in the other app has no record of its own anywhere.
            var (app, id) = (Line(given, "app", "customer.app", 40), Line(given, "id", "customer.id", 80));
            if ((app is not null && !SuiteIds.IsApp(app)) || (id is not null && !SuiteIds.IsId(id)))
            {
                Wrong("customer.id", "draft.format");
            }
            else if (app is not null && id is not null)
            {
                customer.Source = new() { App = app, Id = id, Title = name };
            }
            return customer;
        }

        private void Rows(JsonElement root, Invoice invoice, bool registered)
        {
            if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is 0 or > MaxRows)
            {
                Wrong("rows", "draft.rows", MaxRows);
                return;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (index, given) in rows.EnumerateArray().Index())
            {
                var path = string.Create(CultureInfo.InvariantCulture, $"rows[{index}]");
                if (given.ValueKind != JsonValueKind.Object)
                {
                    Wrong(path, "draft.format");
                    continue;
                }
                var id = Line(given, "id", path + ".id", 80, required: true);
                if (id is not null && (!SuiteIds.IsId(id) || !seen.Add(id)))
                {
                    Wrong(path + ".id", "draft.format");
                }
                var quantity = Number(given, "quantity", path, required: true);
                var price = Number(given, "unitPrice", path, required: true);
                var discount = Number(given, "discountPercent", path) ?? 0m;
                var rate = Number(given, "vatRate", path);
                if (discount is < 0m or > 100m)
                {
                    Wrong(path + ".discountPercent", "draft.percent");
                }
                if (rate is < 0m or > 100m)
                {
                    Wrong(path + ".vatRate", "draft.percent");
                }
                if (quantity is { } q && price is { } p && !RowForm.Fits(q, p))
                {
                    Wrong(path + ".unitPrice", "draft.amount");
                }
                invoice.Rows.Add(new()
                {
                    Position = index + 1,
                    SourceRowId = id,
                    Name = Line(given, "name", path + ".name", InvoiceRow.NameMaxLength, required: true) ?? "",
                    Description = Lines(given, "description", path + ".description", InvoiceRow.DescriptionMaxLength),
                    Unit = Line(given, "unit", path + ".unit", InvoiceRow.UnitMaxLength),
                    Quantity = quantity ?? 0m,
                    UnitPrice = price ?? 0m,
                    DiscountPercent = discount,
                    // A rate of zero does not tell why there is no VAT, so the person writes it before issuing.
                    VatKind = !registered || rate == 0m ? VatKind.Exempt : VatKind.Rate,
                    VatRate = registered && rate is > 0m ? rate : null,
                });
            }
        }

        private RecordRef? Reference(JsonElement root, string name, bool required)
        {
            if (!root.TryGetProperty(name, out var given) || given.ValueKind == JsonValueKind.Null)
            {
                if (required)
                {
                    Wrong(name, "draft.required");
                }
                return null;
            }
            if (given.ValueKind != JsonValueKind.Object)
            {
                Wrong(name, "draft.format");
                return null;
            }
            var reference = new RecordRef
            {
                App = Line(given, "app", name + ".app", 40, required: true),
                Id = Line(given, "id", name + ".id", 80, required: true),
                Title = Line(given, "title", name + ".title", 200, required),
                Url = Line(given, "url", name + ".url", 500, required),
            };
            if ((reference.App is not null && !SuiteIds.IsApp(reference.App)) || (reference.Id is not null && !SuiteIds.IsId(reference.Id)))
            {
                Wrong(name + ".id", "draft.format");
            }
            if (reference.Url is not null && !SuiteExportData.IsHttpUrl(reference.Url))
            {
                Wrong(name + ".url", "draft.url");
            }
            return reference;
        }

        private string? Line(JsonElement of, string name, string path, int max, bool required = false) => Take(of, name, path, max, required, SuiteBarClient.Clean);

        private string? Lines(JsonElement of, string name, string path, int max) =>
            Take(of, name, path, max, required: false, t => string.Join('\n', t.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(SuiteBarClient.Clean)).Trim());

        private string? Take(JsonElement of, string name, string path, int max, bool required, Func<string, string> clean)
        {
            var there = of.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
            if (there && value.ValueKind != JsonValueKind.String)
            {
                Wrong(path, "draft.format");
                return null;
            }
            var text = there ? clean(value.GetString()!) : "";
            if (text.Length > max)
            {
                Wrong(path, "draft.length", max);
                return null;
            }
            if (text.Length == 0 && required)
            {
                Wrong(path, "draft.required");
            }
            return text.Length > 0 ? text : null;
        }

        private decimal? Number(JsonElement row, string name, string path, bool required = false)
        {
            if (!row.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (required)
                {
                    Wrong($"{path}.{name}", "draft.required");
                }
                return null;
            }
            if (SuiteCalls.Number(row, name) is { } number)
            {
                return number;
            }
            Wrong($"{path}.{name}", "draft.number");
            return null;
        }

        private bool Flag(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.False)
            {
                return false;
            }
            if (value.ValueKind != JsonValueKind.True)
            {
                Wrong(name, "draft.format");
            }
            return true;
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.:-]{1,80}\z")]
    private static partial Regex KeyPattern();
}
