using System.Security.Claims;
using System.Text.Json;

namespace Invoicing.Suite;

/// <summary>A customer that another app of the suite knows. Without <see cref="App"/> only the details are known, not the record they are from.</summary>
public sealed record DirectoryCustomer(string Name)
{
    public string? App { get; init; }

    public string? Id { get; init; }

    public string? Url { get; init; }

    public bool IsPerson { get; init; }

    public string BusinessId { get; init; } = "";

    public string? CustomerNumber { get; init; }

    public string? ContactPerson { get; init; }

    public string? Email { get; init; }

    public string? Phone { get; init; }

    public string? Address { get; init; }

    /// <summary>Null when the app does not tell it, empty when it is the same as the address.</summary>
    public string? BillingAddress { get; init; }

    public string? BillingEmail { get; init; }

    public int? PaymentTermDays { get; init; }

    /// <summary>The old ids of customers that were merged into this one.</summary>
    public IReadOnlyList<string> MergedFrom { get; init; } = [];
}

/// <summary>The customers that one app gave, with the app's name in the language of the search.</summary>
public sealed record DirectoryApp(string App, string Name, IReadOnlyList<DirectoryCustomer> Customers);

/// <summary>The customers found, by app, and the key of the message that tells what is missing.</summary>
public sealed record DirectoryResult(IReadOnlyList<DirectoryApp> Apps, string? Problem = null);

/// <summary>
/// Looks customers up in the apps at SUITE_DIRECTORY_URL (Customer Management, Quotation Calculator, Contract Reminder;
/// integration contract 1), so that a customer is not typed twice. The apps are asked at the same time, and one that
/// does not answer never hides the others.
/// </summary>
public sealed class SuiteDirectory(SuiteSettings suite, SuiteCalls calls)
{
    public const string HttpClientName = "suite-directory";
    public const int MaxQuery = 100;

    private const int MaxResults = 20;

    public bool Enabled => suite.DirectoryEnabled;

    public async Task<DirectoryResult> SearchAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(query);
        query = query.Trim();
        return !Enabled || query.Length is 0 or > MaxQuery ? new([]) : Read(await AskAsync(user, $"q={Uri.EscapeDataString(query)}&limit={MaxResults}", language, ct));
    }

    /// <summary>The customer's details now, by the reference that is kept of it; null when the app no longer gives it.</summary>
    public async Task<(DirectoryCustomer? Customer, string? Problem)> LookupAsync(ClaimsPrincipal user, string app, string id, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Enabled || !SuiteIds.IsId(id))
        {
            return (null, null);
        }
        var answer = Read(await AskAsync(user, "ids=" + Uri.EscapeDataString(id), language, ct));
        var asked = answer.Apps.FirstOrDefault(a => a.App == app);
        if (asked is null)
        {
            return (null, answer.Problem ?? "directory.no_record");
        }
        // An older app ignores ids and answers with other customers. Then nobody can tell what the record is now.
        return asked.Customers.Any(c => c.Id != id && !c.MergedFrom.Contains(id)) ? (null, "directory.no_lookup")
            : asked.Customers is [var customer, ..] ? (customer, null) : (null, "directory.no_record");
    }

    private Task<SuiteAnswer<DirectoryApp>[]> AskAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct) =>
        Task.WhenAll(suite.DirectoryUrls.Select(url => calls.GetAsync(user, HttpClientName, $"{url}/api/suite/directory?{query}", language, Parse, ct)));

    private static DirectoryResult Read(SuiteAnswer<DirectoryApp>[] answers)
    {
        var found = answers.Select(a => a.Value).OfType<DirectoryApp>().ToList();
        // An app where the person has no role is left out without a word, when another one answers.
        var problems = answers.Select(a => a.Problem).OfType<SuiteCallProblem>().Where(p => found.Count == 0 || p != SuiteCallProblem.NoAccess).ToList();
        return new(found, problems.Count == 0 ? null
            : found.Count > 0 ? "directory.partial"
            : problems.Contains(SuiteCallProblem.SignIn) ? "directory.sign_in"
            : problems.Contains(SuiteCallProblem.Unavailable) ? "directory.unavailable" : "directory.no_access");
    }

    /// <summary>The entries that fit the contract and this app's own form, or null when the answer is something else.</summary>
    internal static DirectoryApp? Parse(JsonElement root) =>
        SuiteCalls.Items(root, SuiteIds.MaxIds) is not var (app, source, items) ? null
        : new(app, source, [.. from item in items
                               let id = SuiteCalls.Line(item, "id", 80)
                               let name = SuiteCalls.Line(item, "name", 200)
                               where SuiteIds.IsId(id) && name is { Length: > 0 }
                               select new DirectoryCustomer(name)
                               {
                                   App = app,
                                   Id = id,
                                   Url = SuiteCalls.Url(item),
                                   IsPerson = SuiteCalls.Line(item, "kind", 20) == "person",
                                   BusinessId = SuiteCalls.Line(item, "businessId", 50) ?? "",
                                   CustomerNumber = SuiteCalls.Line(item, "customerNumber", 40),
                                   ContactPerson = SuiteCalls.Line(item, "contactPerson", 150),
                                   Email = SuiteCalls.Line(item, "email", 255),
                                   Phone = SuiteCalls.Line(item, "phone", 50),
                                   Address = SuiteCalls.Lines(item, "address", 500),
                                   BillingAddress = SuiteCalls.Lines(item, "billingAddress", 500),
                                   BillingEmail = SuiteCalls.Line(item, "billingEmail", 255),
                                   PaymentTermDays = item.TryGetProperty("paymentTermDays", out var term) && term.ValueKind == JsonValueKind.Number
                                       && term.TryGetInt32(out var days) && days is >= 0 and <= 365 ? days : null,
                                   MergedFrom = item.TryGetProperty("mergedFrom", out var merged) && merged.ValueKind == JsonValueKind.Array
                                       ? [.. merged.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString()!).Where(SuiteIds.IsId).Take(SuiteIds.MaxIds)] : [],
                               }]);
}
