using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Invoicing.Auth;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Work;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Invoicing.Suite;

/// <summary>One number on the dashboard.</summary>
public sealed record SummaryItem(string Id, string Label, int Value, string Tone, string Url);

public sealed record SummaryResponse(int Contract, string App, IReadOnlyList<SummaryItem> Items);

/// <summary>One item of the dashboard's "Today" feed or of the agenda. It is the person's own, or waits for them, when Mine is true.</summary>
public sealed record FeedItem(string Id, string Kind, string Time, bool AllDay, string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail, string Tone, string Url, bool Mine);

public sealed record FeedResponse(int Contract, string App, string Date, IReadOnlyList<FeedItem> Items);

public sealed record AgendaResponse(int Contract, string App, string From, string To, IReadOnlyList<FeedItem> Items);

public sealed record NotificationKind(string Id, string Label);

public sealed record NotificationItem(string Id, string Kind, string Severity, string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail, string Time, string Url);

public sealed record NotificationsResponse(int Contract, string App, IReadOnlyList<NotificationKind> Kinds, IReadOnlyList<NotificationItem> Items);

/// <summary>A person whose access token passed every check, and the language of the answer.</summary>
public sealed record SuiteCaller(User User, string Language)
{
    public Actor Actor => Actor.For(User);

    public string T(string key, params object?[] args) => args.Length == 0 ? Text.Get(Language, key) : Text.Format(Language, key, args);
}

/// <summary>
/// The endpoints that the dashboard of Business Suite reads (integration contract 1), with the person's own access
/// token.
/// </summary>
public static partial class SuiteApi
{
    public const int MaxFeedItems = 50;
    public const int MaxAgendaItems = 500;
    public const int MaxNotifications = 100;

    /// <summary>The longest period of the agenda, from the first day to the last.</summary>
    public const int MaxAgendaDays = 92;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/suite/summary", (HttpContext http, SuiteReader reader, CancellationToken ct) =>
            RunAsync(http, refusal: null, async caller => Results.Json(new SummaryResponse(1, SuiteSettings.App, await reader.SummaryAsync(caller, ct))))).AllowAnonymous();

        app.MapGet("/api/suite/feed", (HttpContext http, SuiteReader reader, ClockService clocks, string? date, string? tz, CancellationToken ct) =>
            RunAsync(http, refusal: null, async caller =>
            {
                if (await ZoneAsync(clocks, caller, tz, ct) is not { } clock)
                {
                    return Invalid(caller, ZoneProblem);
                }
                var day = clock.Today;
                if (!string.IsNullOrEmpty(date) && !TryGetDay(date, out day))
                {
                    return Invalid(caller, "date must be a date in the form YYYY-MM-DD.");
                }
                return Results.Json(new FeedResponse(1, SuiteSettings.App, Day(day), await reader.FeedAsync(caller, day, clock, ct)));
            })).AllowAnonymous();

        // Any other scope is the same as none.
        app.MapGet("/api/suite/agenda", (HttpContext http, SuiteReader reader, ClockService clocks, string? from, string? to, string? tz, string? scope, CancellationToken ct) =>
            RunAsync(http, refusal: null, async caller =>
            {
                if (await ZoneAsync(clocks, caller, tz, ct) is not { } clock)
                {
                    return Invalid(caller, ZoneProblem);
                }
                return TryGetDay(from, out var first) && TryGetDay(to, out var last) && last >= first && last.DayNumber - first.DayNumber <= MaxAgendaDays
                    ? Results.Json(new AgendaResponse(1, SuiteSettings.App, Day(first), Day(last), await reader.AgendaAsync(caller, first, last, clock, scope == "all", ct)))
                    : Invalid(caller, "from and to must be dates in the form YYYY-MM-DD, in this order and at most 92 days apart.");
            })).AllowAnonymous();

        app.MapGet("/api/suite/notifications", (HttpContext http, SuiteReader reader, ClockService clocks, string? since, CancellationToken ct) =>
            RunAsync(http, refusal: null, async caller => TryGetSince(since, clocks.UtcNow, out var from)
                ? Results.Json(new NotificationsResponse(1, SuiteSettings.App, SuiteReader.Kinds(caller), await reader.NotificationsAsync(caller, from, ct)))
                : Invalid(caller, "since must be an RFC 3339 date and time with an offset, such as 2026-11-12T08:00:00Z."))).AllowAnonymous();
    }

    internal static bool TryGetDay(string? text, out DateOnly day) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    internal static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Any other address under /api answers a plain 404, not a page.</summary>
    public static void MapUnknown(IEndpointRouteBuilder app) =>
        app.Map("/api/{**path}", (HttpContext http) =>
        {
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }
            return Results.NotFound();
        }).AllowAnonymous();

    public const string ZoneProblem = "tz must be an IANA time zone, such as Europe/Helsinki.";

    /// <summary>
    /// The checks of every suite endpoint: 404 when single sign-on is off, 401 for a missing or invalid access token, 503
    /// when the provider cannot be reached, and 403 for a person without a role or with a closed account. The role comes
    /// from the token, and a new user may be created. With <paramref name="refusal"/>, the key of the message, only people
    /// with at least the role <paramref name="needed"/> pass.
    /// </summary>
    internal static async Task<IResult> RunAsync(HttpContext http, string? refusal, Func<SuiteCaller, Task<IResult>> answer, UserRole needed = UserRole.Admin)
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }
        var services = http.RequestServices;
        var suite = services.GetRequiredService<SuiteSettings>();
        if (!suite.Enabled)
        {
            return Results.NotFound();
        }
        var language = SingleSignOn.Language(http.Request.Headers.AcceptLanguage.ToString(), services.GetRequiredService<IConfiguration>()["App:DefaultLanguage"] ?? "fi");
        IResult Refuse(int status, string code, string key, string title) => SuiteErrors.Problem(status, code, Text.Get(language, key), title);

        http.Response.Headers.CacheControl = "no-store";
        var result = await http.AuthenticateAsync(SingleSignOn.BearerScheme);
        if (result.Failure is not null && !await ProviderAnswersAsync(services, http.RequestAborted))
        {
            return Refuse(StatusCodes.Status503ServiceUnavailable, "unavailable", "error.api_unavailable", "The single sign-on provider is not reachable.");
        }
        var identity = result.Succeeded ? SsoIdentity.FromClaims(result.Principal, suite.ClientId) : null;
        if (identity is null)
        {
            http.Response.Headers.WWWAuthenticate = result.None ? "Bearer" : "Bearer error=\"invalid_token\"";
            return result.None
                ? Refuse(StatusCodes.Status401Unauthorized, "unauthorized", "error.suite_unauthorized", "A bearer token is required.")
                : Refuse(StatusCodes.Status401Unauthorized, "invalid_token", "error.suite_invalid_token", "The token is not valid.");
        }
        var (user, _, _) = await SingleSignOn.ResolveAsync(services.GetRequiredService<AccountService>(), identity, language, signIn: false, http.RequestAborted);
        if (user is null)
        {
            return Refuse(StatusCodes.Status403Forbidden, "forbidden", "sso.no_access", "No access to this app.");
        }
        return refusal is not null && user.Role < needed
            ? Refuse(StatusCodes.Status403Forbidden, "forbidden", refusal, "The role does not allow this.")
            : await answer(new SuiteCaller(user, language));
    }

    /// <summary>
    /// Whether the provider's keys can be read. Without them every token fails its signature check, which would look like
    /// a bad token. Once read, the keys are in memory, so this makes no request.
    /// </summary>
    private static async Task<bool> ProviderAnswersAsync(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(SingleSignOn.BearerScheme);
        try
        {
            await options.ConfigurationManager!.GetConfigurationAsync(ct);
            return true;
        }
        catch (Exception e) when (SingleSignOn.IsUnavailable(e) && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    internal static IResult Invalid(SuiteCaller caller, string problem) =>
        SuiteErrors.Problem(StatusCodes.Status400BadRequest, "validation", caller.T("error.api_validation"), problem);

    /// <summary>The clock of the tz parameter, or the person's own without it; null for an unknown time zone.</summary>
    internal static async Task<ZoneClock?> ZoneAsync(ClockService clocks, SuiteCaller caller, string? tz, CancellationToken ct) =>
        string.IsNullOrEmpty(tz) ? await clocks.ForAsync(caller.Actor, ct)
        : tz.Length <= 64 && ZoneClock.TryFindZone(tz, out var zone) && zone.HasIanaId ? clocks.In(zone) : null;

    /// <summary>Reads since, an RFC 3339 time. Without it, 30 days before now.</summary>
    public static bool TryGetSince(string? since, DateTime utcNow, out DateTime from)
    {
        from = utcNow.AddDays(-30);
        if (string.IsNullOrEmpty(since))
        {
            return true;
        }
        if (since.Length > 40 || !Rfc3339Pattern().IsMatch(since)
            || !DateTimeOffset.TryParse(since.ToUpperInvariant(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return false;
        }
        from = parsed.UtcDateTime;
        return true;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d+)?([Zz]|[+-]\d{2}:\d{2})$")]
    private static partial Regex Rfc3339Pattern();
}
