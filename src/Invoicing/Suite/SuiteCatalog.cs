using System.Security.Claims;
using System.Text.Json;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Work;

namespace Invoicing.Suite;

/// <summary>A priced item of a price list.</summary>
public sealed record CatalogItem(string Id, string List, string Name, string Description, string Unit, decimal Price, string Currency, decimal? VatRate, bool VatIncluded)
{
    /// <summary>
    /// A row of the item for an invoice, or null when the price cannot be used: another currency, or a price that is given
    /// the other way than the invoice's and has no VAT rate to count it with.
    /// </summary>
    public RowForm? Row(bool pricesIncludeVat, bool vatRegistered)
    {
        var rate = VatRate is > 0m ? VatRate : null;
        if (Currency != Invoice.Euro || (VatIncluded != pricesIncludeVat && VatRate is null))
        {
            return null;
        }
        var price = VatIncluded == pricesIncludeVat ? Price : pricesIncludeVat ? InvoiceMath.WithVat(Price, rate ?? 0m) : InvoiceMath.WithoutVat(Price, rate);
        return new()
        {
            Name = Name,
            Description = Description.Length > 0 ? Description : null,
            Unit = Unit.Length > 0 ? Unit : null,
            UnitPrice = RowForm.Text(price),
            VatKind = !vatRegistered || VatRate == 0m ? VatKind.Exempt : VatKind.Rate,
            VatRate = vatRegistered ? rate : null,
        };
    }
}

/// <summary>The items found, or the key of the message that tells why there is no answer.</summary>
public sealed record CatalogResult(IReadOnlyList<CatalogItem> Items, string? Problem = null);

/// <summary>Searches the price lists of Price List Builder at SUITE_CATALOG_URL (integration contract 1).</summary>
public sealed class SuiteCatalog(SuiteSettings suite, SuiteCalls calls)
{
    public const string HttpClientName = "suite-catalog";
    public const int MaxQuery = 100;

    private const string App = "price-list-builder";
    private const int MaxResults = 20;

    public bool Enabled => suite.CatalogEnabled;

    public async Task<CatalogResult> SearchAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(query);
        query = query.Trim();
        if (!Enabled || query.Length > MaxQuery)
        {
            return new([]);
        }
        var answer = await calls.GetAsync(user, HttpClientName, $"{suite.CatalogUrl}/api/suite/catalog?q={Uri.EscapeDataString(query)}&limit={MaxResults}", language, Parse, ct);
        return new(answer.Value ?? [], answer.Problem switch
        {
            null => null,
            SuiteCallProblem.SignIn => "directory.sign_in",
            SuiteCallProblem.NoAccess => "catalog.no_access",
            _ => "catalog.unavailable",
        });
    }

    /// <summary>The items that fit the contract, or null when the answer is something else. The answer has no name of the app.</summary>
    internal static List<CatalogItem>? Parse(JsonElement root) =>
        root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("contract", out var contract) || contract.ValueKind != JsonValueKind.Number || contract.GetDouble() != 1
            || SuiteCalls.Line(root, "app", 40) != App || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array ? null
        : [.. items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Take(MaxResults).Select(Item).OfType<CatalogItem>()];

    private static CatalogItem? Item(JsonElement item)
    {
        var vat = item.TryGetProperty("vatRate", out var given) && given.ValueKind != JsonValueKind.Null;
        var rate = vat ? SuiteCalls.Number(item, "vatRate") : null;
        return SuiteCalls.Line(item, "id", 80) is { } id && SuiteIds.IsId(id) && SuiteCalls.Line(item, "name", 200) is { Length: > 0 } name
            && item.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Object && SuiteCalls.Line(list, "name", 200) is { } listName
            && SuiteCalls.Lines(item, "description", 2000) is { } description && SuiteCalls.Line(item, "unit", 30) is { } unit && SuiteCalls.Number(item, "price") is { } price
            && SuiteCalls.Line(item, "currency", 3) is { Length: 3 } currency && (!vat || rate is >= 0m and <= 100m)
            && item.TryGetProperty("vatIncluded", out var included) && included.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? new(id, listName, name, description, unit, price, currency, rate, item.GetProperty("vatIncluded").GetBoolean()) : null;
    }
}
