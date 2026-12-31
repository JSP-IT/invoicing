using System.Text.Json;
using System.Text.Json.Serialization;
using Invoicing.Data;
using Invoicing.Work;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Invoicing.Suite;

/// <summary>Whether example data is stored, how many rows of it there are, and the pages of the records that other apps link to.</summary>
public sealed record DemoState(bool Present, int Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Records = null);

public sealed record DemoResponse(int Contract, string App, DemoState Demo);

/// <summary>A format of export document that the import reads.</summary>
public sealed record ImportFormat(string Format, IReadOnlyList<int> FormatVersions);

/// <summary>Whether the app can take an import.</summary>
public sealed record ImportStatus(int Contract, string App, bool Empty, IReadOnlyDictionary<string, int> Blocking, bool Demo,
    IReadOnlyList<ImportFormat> Accepts, string? ImportedFrom);

/// <summary>How many people of the document were matched to existing users and how many were added.</summary>
public sealed record ImportedUsers(int Matched, int Created);

public sealed record ImportResponse(int Contract, string App, IReadOnlyDictionary<string, int> Imported, ImportedUsers Users);

/// <summary>A refused import, with the reason in English in <paramref name="Detail"/>.</summary>
public sealed record ImportError(string Error, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, int>? Blocking = null);

/// <summary>
/// The endpoints with which the suite's administrator adds and removes example data and moves the organisation's data to
/// another installation (integration contract 1). Each step goes to the audit trail.
/// </summary>
public static partial class SuiteData
{
    public const string DemoPath = "/api/suite/demo";
    public const string DemoLinksPath = DemoPath + "/links";
    public const string ExportPath = "/api/suite/export";
    public const string ImportPath = "/api/suite/import";

    /// <summary>The largest import request. The PDF files make the document larger than those of most apps.</summary>
    public const long MaxImportBytes = 128L * 1024 * 1024;

    /// <summary>The most links to other apps' example records in one request, and the longest address.</summary>
    public const int MaxDemoLinks = 100;
    public const int MaxDemoUrl = 2000;

    private const string DemoRefusal = "error.suite_demo_admin";
    private const string ExportRefusal = "error.suite_export_admin";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(DemoPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, CancellationToken ct) =>
            SuiteApi.RunAsync(http, refusal: null, async _ =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await DemoAsync(http, db, ct);
            })).AllowAnonymous();

        app.MapPost(DemoPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, string? tz, CancellationToken ct) =>
            SuiteApi.RunAsync(http, DemoRefusal, async caller =>
            {
                if (await SuiteApi.ZoneAsync(clocks, caller, tz, ct) is not { } clock)
                {
                    return SuiteApi.Invalid(caller, SuiteApi.ZoneProblem);
                }
                return await ChangeDemoAsync(http, dbFactory, caller, clock.UtcNow, "suite.demo_added", db => DemoData.AddAsync(db, clock, caller.Language, ct), ct);
            })).AllowAnonymous();

        app.MapDelete(DemoPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, CancellationToken ct) =>
            SuiteApi.RunAsync(http, DemoRefusal, caller => ChangeDemoAsync(http, dbFactory, caller, clocks.UtcNow, "suite.demo_removed", _ => Task.CompletedTask, ct))).AllowAnonymous();

        app.MapPut(DemoLinksPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, CancellationToken ct) =>
            SuiteApi.RunAsync(http, DemoRefusal, async caller =>
            {
                if (await LinksAsync(http, ct) is not { } links)
                {
                    return SuiteApi.Invalid(caller, $"links must be an object of at most {MaxDemoLinks} http or https addresses of at most {MaxDemoUrl} characters.");
                }
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await Constraints.LockAsync(db, 0, ct);
                await DemoData.LinkAsync(db, links, ct);
                await tx.CommitAsync(ct);
                return await DemoAsync(http, db, ct);
            })).AllowAnonymous();

        app.MapGet(ExportPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, CancellationToken ct) =>
            SuiteApi.RunAsync(http, ExportRefusal, async caller =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var document = await SuiteExportData.ExportAsync(db, clocks.UtcNow, ct);
                Audit.Add(db, caller.Actor, clocks.UtcNow, "suite.exported", null, "suite");
                await db.SaveChangesAsync(ct);
                return Results.Json(document, SuiteExportData.Json);
            })).AllowAnonymous();

        app.MapGet(ImportPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, CancellationToken ct) =>
            SuiteApi.RunAsync(http, ExportRefusal, async _ =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var blocking = await SuiteExportData.BlockingAsync(db, ct);
                return Results.Json(new ImportStatus(1, SuiteSettings.App, blocking.Count == 0, blocking, await DemoData.CountAsync(db, ct) > 0,
                    [new(SuiteExportData.Format, [SuiteExportData.FormatVersion])], (await db.Settings.AsNoTracking().SingleAsync(ct)).LastImportId));
            })).AllowAnonymous();

        app.MapPost(ImportPath, (HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, CancellationToken ct) =>
            SuiteApi.RunAsync(http, ExportRefusal, caller => ImportAsync(http, caller, dbFactory, clocks, ct)))
            .AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes));
    }

    private static async Task<IResult> DemoAsync(HttpContext http, InvoicingDbContext db, CancellationToken ct)
    {
        var items = await DemoData.CountAsync(db, ct);
        var records = await DemoData.RecordsAsync(db, http.RequestServices.GetRequiredService<SuiteSettings>(), ct);
        return Results.Json(new DemoResponse(1, SuiteSettings.App, new(items > 0, items, records.Count > 0 ? records : null)));
    }

    /// <summary>The links of a request, <c>{"links": {"key": "https://…"}}</c>, or null for a body that is not that.</summary>
    private static async Task<Dictionary<string, string>?> LinksAsync(HttpContext http, CancellationToken ct)
    {
        try
        {
            using var body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("links", out var given) || given.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var links = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var link in given.EnumerateObject())
            {
                if (link.Value.ValueKind != JsonValueKind.String || link.Value.GetString() is not { Length: <= MaxDemoUrl } url || !SuiteExportData.IsHttpUrl(url))
                {
                    return null;
                }
                links[link.Name] = url;
            }
            return links.Count <= MaxDemoLinks ? links : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes the earlier set and, when asked to, adds a new one, in one transaction.</summary>
    private static async Task<IResult> ChangeDemoAsync(HttpContext http, IDbContextFactory<InvoicingDbContext> dbFactory, SuiteCaller caller, DateTime now, string action,
        Func<InvoicingDbContext, Task> add, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Constraints.LockAsync(db, 0, ct);
        await DemoData.RemoveAsync(db, ct);
        await add(db);
        Audit.Add(db, caller.Actor, now, action, null, "suite");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await DemoAsync(http, db, ct);
    }

    private static async Task<IResult> ImportAsync(HttpContext http, SuiteCaller caller, IDbContextFactory<InvoicingDbContext> dbFactory, ClockService clocks, CancellationToken ct)
    {
        IResult Invalid(string detail) => Results.Json(new ImportError("invalid_document", caller.T("error.suite_invalid_document"), detail), statusCode: StatusCodes.Status400BadRequest);
        try
        {
            using var body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            var (exportId, document, rewrites) = Request(body.RootElement);
            if (!Supported(document))
            {
                return Results.Json(new ImportError("unsupported_format", caller.T("error.suite_unsupported_format")), statusCode: StatusCodes.Status400BadRequest);
            }
            var users = Part<List<ExportUser>>(document, "users");
            var data = Part<ExportData>(document, "data");
            SuiteExportData.RequireRows(users, data);
            ExportReference? Moved(ExportReference? reference) => reference is null ? null : reference with { Url = Rewrite(reference.Url, rewrites) };
            data = data with
            {
                Customers = [.. data.Customers.Select(c => c with { Source = Moved(c.Source) })],
                Invoices = [.. data.Invoices.Select(i => i with { BuyerSource = Moved(i.BuyerSource), Project = Moved(i.Project), Source = Moved(i.Source) })],
            };
            SuiteExportData.Validate(users, data);

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var outcome = await SuiteExportData.ImportAsync(db, users, data, exportId, clocks.UtcNow, ct);
            if (outcome.Blocking.Count > 0)
            {
                return Results.Json(new ImportError("not_empty", caller.T("error.suite_not_empty"), Blocking: outcome.Blocking), statusCode: StatusCodes.Status409Conflict);
            }
            Audit.Add(db, caller.Actor, clocks.UtcNow, "suite.imported", null, "suite", exportId);
            await db.SaveChangesAsync(ct);
            return Results.Json(new ImportResponse(1, SuiteSettings.App, SuiteExportData.Counts(data), new(outcome.UsersMatched, outcome.UsersCreated)));
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return SuiteErrors.Problem(e.StatusCode, "too_large", caller.T("error.suite_too_large"), "The request body is too large.");
        }
        catch (JsonException e)
        {
            return Invalid(e.Message);
        }
        catch (InvalidDocumentException e)
        {
            return Invalid(e.Message);
        }
        catch (DbUpdateException)
        {
            return Invalid("The database refused a record of the document.");
        }
    }

    private static (string ExportId, JsonElement Document, List<(string From, string To)> Rewrites) Request(JsonElement root)
    {
        InvalidDocumentException Wrong(string text) => new(text);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("contract", out var contract) || contract.ValueKind != JsonValueKind.Number || contract.GetDouble() != 1)
        {
            throw Wrong("The body must be a JSON object with contract 1.");
        }
        if (!root.TryGetProperty("exportId", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= Domain.Settings.ImportIdMaxLength } exportId)
        {
            throw Wrong($"exportId must be a string of 1 to {Domain.Settings.ImportIdMaxLength} characters.");
        }
        if (!root.TryGetProperty("document", out var document) || document.ValueKind != JsonValueKind.Object)
        {
            throw Wrong("document must be an export document.");
        }
        var rewrites = new List<(string From, string To)>();
        if (root.TryGetProperty("urlRewrites", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                throw Wrong("urlRewrites must be a list.");
            }
            foreach (var item in list.EnumerateArray())
            {
                string? Url(string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var url) && url.ValueKind == JsonValueKind.String
                    && SuiteExportData.IsHttpUrl(url.GetString()) ? url.GetString() : null;
                rewrites.Add((Url("from"), Url("to")) is ({ } from, { } to) ? (from, to) : throw Wrong("urlRewrites: from and to must be http or https addresses."));
            }
        }
        return (exportId, document, [.. rewrites.OrderByDescending(r => r.From.Length)]);
    }

    private static bool Supported(JsonElement document) =>
        document.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == SuiteExportData.Format
        && document.TryGetProperty("formatVersion", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number)
        && number is >= 1 and <= SuiteExportData.FormatVersion;

    private static T Part<T>(JsonElement document, string name)
        where T : class =>
        (document.TryGetProperty(name, out var part) ? part.Deserialize<T>(SuiteExportData.Json) : null) ?? throw new InvalidDocumentException($"The document needs {name}.");

    /// <summary>The address with the longest matching beginning replaced.</summary>
    internal static string? Rewrite(string? url, IEnumerable<(string From, string To)> rewrites)
    {
        foreach (var (from, to) in rewrites)
        {
            if (url?.StartsWith(from, StringComparison.Ordinal) == true)
            {
                return to + url[from.Length..];
            }
        }
        return url;
    }
}
