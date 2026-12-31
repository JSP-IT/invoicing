using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Invoicing.Domain;
using Invoicing.Work;

namespace Invoicing.Suite;

/// <summary>A record that a time entry is for: its app and id, and its name.</summary>
public sealed record TimeTarget(string App, string Id, string Name);

/// <summary>An approved billable time entry of Timesheet.</summary>
public sealed record TimeEntry(string Id, int Version, DateOnly Date, int Minutes, string Person, string Description, TimeTarget? Project, TimeTarget? Customer);

/// <summary>The entries, whether there were more, or the key of the message that tells why there is no answer.</summary>
public sealed record TimeResult(IReadOnlyList<TimeEntry> Entries, bool More = false, string? Problem = null);

/// <summary>
/// Reads approved billable hours from Timesheet at SUITE_BILLABLE_TIME_URL (integration contract 1), with the person's
/// own token. Which hours have been invoiced is known only here.
/// </summary>
public sealed class SuiteTime(SuiteSettings suite, SuiteCalls calls)
{
    public const string App = "timesheet";
    public const string HttpClientName = "suite-time";

    /// <summary>The longest range, from the first day to the last.</summary>
    public const int MaxDays = 366;

    private const int MaxEntries = 1000;

    /// <summary>A thousand entries with their descriptions are more than an ordinary answer.</summary>
    private const int MaxBytes = 4 * 1024 * 1024;

    public bool Enabled => suite.BillableTimeEnabled;

    /// <summary>
    /// The entries of the days, of one project when it is given. The project's app is compared too: other apps have ids that
    /// look the same.
    /// </summary>
    public async Task<TimeResult> SearchAsync(ClaimsPrincipal user, DateOnly from, DateOnly to, RecordRef? project, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Enabled || to < from || to.DayNumber - from.DayNumber >= MaxDays)
        {
            return new([]);
        }
        var query = $"from={SuiteApi.Day(from)}&to={SuiteApi.Day(to)}" + (project is { App: SuiteProjects.App, Id: { } id } ? "&project=" + Uri.EscapeDataString(id) : "");
        var result = await AskAsync(user, query, language, ct);
        return project is { App: { } app, Id: { } wanted } ? result with { Entries = [.. result.Entries.Where(e => e.Project is { } p && p.App == app && p.Id == wanted)] } : result;
    }

    /// <summary>What Timesheet says now about the hours of an invoice, 50 at a time. No versions when it does not answer.</summary>
    public async Task<HoursCheck> CheckAsync(ClaimsPrincipal user, IEnumerable<HourClaim> hours, string language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(hours);
        var versions = new Dictionary<(string App, string EntryId), int>();
        foreach (var ids in hours.Where(h => h.App == App).Select(h => h.EntryId).Distinct(StringComparer.Ordinal).Chunk(SuiteIds.MaxIds))
        {
            var answer = await AskAsync(user, "ids=" + Uri.EscapeDataString(string.Join(',', ids)), language, ct);
            if (!Enabled || answer.Problem is not null)
            {
                return new(null);
            }
            foreach (var entry in answer.Entries.Where(e => ids.Contains(e.Id, StringComparer.Ordinal)))
            {
                versions[(App, entry.Id)] = entry.Version;
            }
        }
        return new(versions);
    }

    private async Task<TimeResult> AskAsync(ClaimsPrincipal user, string query, string language, CancellationToken ct)
    {
        if (!Enabled)
        {
            return new([]);
        }
        var answer = await calls.GetAsync(user, HttpClientName, $"{suite.BillableTimeUrl}/api/suite/billable-time?{query}", language, Parse, ct, MaxBytes);
        return answer.Value ?? new([], Problem: answer.Problem switch
        {
            SuiteCallProblem.SignIn => "directory.sign_in",
            SuiteCallProblem.NoAccess => "hours.no_access",
            _ => "hours.unavailable",
        });
    }

    /// <summary>The entries that fit the contract, or null when the answer is something else.</summary>
    internal static TimeResult? Parse(JsonElement root) =>
        SuiteCalls.Items(root, MaxEntries) is not (App, _, var items) ? null
        : new([.. items.Select(Entry).OfType<TimeEntry>().DistinctBy(e => e.Id)], root.TryGetProperty("more", out var more) && more.ValueKind == JsonValueKind.True);

    private static TimeEntry? Entry(JsonElement item) =>
        SuiteCalls.Line(item, "id", 80) is { } id && SuiteIds.IsId(id)
        && item.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number > 0
        && DateOnly.TryParseExact(SuiteCalls.Line(item, "date", 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && item.TryGetProperty("minutes", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var minutes) && minutes is > 0 and <= 1440
            ? new(id, number, date, minutes, SuiteCalls.Line(item, "person", 200) ?? "", SuiteCalls.Lines(item, "description", 2000) ?? "", Target(item, "project"), Target(item, "customer"))
            : null;

    private static TimeTarget? Target(JsonElement item, string name) =>
        item.TryGetProperty(name, out var target) && target.ValueKind == JsonValueKind.Object && SuiteCalls.Line(target, "app", 40) is { } app && SuiteIds.IsApp(app)
        && SuiteCalls.Line(target, "id", 80) is { } id && SuiteIds.IsId(id) ? new(app, id, SuiteCalls.Line(target, "name", 200) ?? "") : null;
}
