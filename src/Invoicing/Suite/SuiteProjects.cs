using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Invoicing.Suite;

/// <summary>
/// A project of Project Management, with what an invoice needs of it. The hourly rate is without VAT, and null when it is
/// not set or the person may not see it.
/// </summary>
public sealed record SuiteProject(string Id, string Name, string? Code, decimal? HourlyRate, string? Currency, string? Url)
{
    public string Title => Code is null ? Name : $"{Code} {Name}";
}

/// <summary>The projects found, or the key of the message that tells why there is no answer.</summary>
public sealed record ProjectsResult(IReadOnlyList<SuiteProject> Projects, string? Problem = null);

/// <summary>Looks projects up in Project Management at SUITE_PROJECTS_URL (integration contract 1), for the project and the hourly rate of an invoice.</summary>
public sealed partial class SuiteProjects(SuiteSettings suite, SuiteCalls calls)
{
    /// <summary>The app that owns the projects. Only its ids are accepted.</summary>
    public const string App = "project-management";

    public const string HttpClientName = "suite-projects";
    public const int MaxQuery = 100;

    private const int MaxResults = 20;

    public bool Enabled => suite.ProjectsEnabled;

    public Task<ProjectsResult> SearchAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query = query.Trim();
        return query.Length > MaxQuery ? Task.FromResult(new ProjectsResult([])) : AskAsync(user, $"q={Uri.EscapeDataString(query)}&limit={MaxResults}", language, ct);
    }

    /// <summary>One project now, for its hourly rate, or null.</summary>
    public async Task<SuiteProject?> FindAsync(ClaimsPrincipal user, string id, string language, CancellationToken ct = default) =>
        SuiteIds.IsId(id) ? (await AskAsync(user, "ids=" + Uri.EscapeDataString(id), language, ct)).Projects.FirstOrDefault(p => p.Id == id) : null;

    private async Task<ProjectsResult> AskAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Enabled)
        {
            return new([]);
        }
        var answer = await calls.GetAsync(user, HttpClientName, $"{suite.ProjectsUrl}/api/suite/projects?{query}", language, Parse, ct);
        return new(answer.Value ?? [], answer.Problem switch
        {
            null => null,
            SuiteCallProblem.SignIn => "directory.sign_in",
            SuiteCallProblem.NoAccess => "projects.no_access",
            _ => "projects.unavailable",
        });
    }

    /// <summary>The projects that fit the contract, or null when the answer is something else.</summary>
    internal static List<SuiteProject>? Parse(JsonElement root) =>
        SuiteCalls.Items(root, SuiteIds.MaxIds) is not (App, _, var items) ? null
        : [.. from item in items
              let id = SuiteCalls.Line(item, "id", 80)
              let name = SuiteCalls.Line(item, "name", 200)
              where SuiteIds.IsId(id) && name is { Length: > 0 }
              let currency = SuiteCalls.Line(item, "currency", 3)
              select new SuiteProject(id, name, SuiteCalls.Line(item, "code", 30) is { Length: > 0 } code ? code : null,
                  SuiteCalls.Number(item, "hourlyRate") is { } rate and >= 0m ? rate : null, currency is not null && CurrencyPattern().IsMatch(currency) ? currency : null, SuiteCalls.Url(item))];

    [GeneratedRegex(@"^[A-Z]{3}\z")]
    private static partial Regex CurrencyPattern();
}
