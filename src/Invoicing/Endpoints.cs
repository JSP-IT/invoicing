using System.Security.Claims;
using Invoicing.Auth;
using Invoicing.Localization;
using Invoicing.Reports;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Invoicing;

/// <summary>HTTP endpoints outside the pages: sign-out, language and report files.</summary>
public static class Endpoints
{
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery, SuiteSettings suite, SuiteTokenStore tokens) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            tokens.Remove(context.User);
            // A session from single sign-on also ends at the provider, which then sends the browser back here.
            var idToken = await SingleSignOn.SessionIdTokenAsync(context);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            SingleSignOn.RememberSignOut(context);
            var endSession = await SingleSignOn.EndSessionUrlAsync(context, suite, idToken);
            return endSession is null ? Results.LocalRedirect("/login") : Results.Redirect(endSession);
        });

        app.MapPost("/language", async (HttpContext context, IAntiforgery antiforgery, SuiteBarClient bar) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            var form = await context.Request.ReadFormAsync();
            var language = Text.Normalize(form["language"]);
            var returnUrl = form["returnUrl"].ToString();
            await LanguageChoice.SaveAsync(context, language);
            // Also when the person has already left the page: the choice holds in the whole suite.
            await bar.ChooseLanguageAsync(context.User, language, CancellationToken.None);
            return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
        });

        app.MapSingleSignOn();

        app.MapGet("/people/{userId:int}/personal-data.json", PersonalDataAsync).RequireAuthorization();

        app.MapGet("/invoices/{id:int}/invoice.pdf", async (int id, ClaimsPrincipal principal, AccountService accounts, InvoiceService invoices, CancellationToken ct) =>
        {
            try
            {
                var (content, name) = await invoices.PdfAsync(await accounts.ActorAsync(principal, ct), id, ct);
                return Results.File(content, "application/pdf", name);
            }
            catch (WorkException e) when (e.Key == "pdf_changed")
            {
                return Results.Problem(Text.Get(Text.CurrentLanguage, "error.pdf_changed"), statusCode: StatusCodes.Status500InternalServerError);
            }
            catch (WorkException)
            {
                return Results.NotFound();
            }
        }).RequireAuthorization();

        app.MapGet("/reports/{kind}.csv", async (string kind, string? from, string? to, ClaimsPrincipal principal, AccountService accounts, ReportService reports, CancellationToken ct) =>
        {
            if (kind is not ("invoices" or "payments") || !SuiteApi.TryGetDay(from, out var first) || !SuiteApi.TryGetDay(to, out var last))
            {
                return Results.NotFound();
            }
            try
            {
                var report = await reports.PeriodAsync(await accounts.ActorAsync(principal, ct), first, last, ct);
                var content = kind == "invoices" ? AccountingCsv.Invoices(report.Invoices, Text.CurrentLanguage) : AccountingCsv.Payments(report.Payments, Text.CurrentLanguage);
                return Results.File(content, "text/csv; charset=utf-8", $"{kind}-{SuiteApi.Day(first)}-{SuiteApi.Day(last)}.csv");
            }
            catch (WorkException)
            {
                return Results.NotFound();
            }
        }).RequireAuthorization();
    }

    private static async Task<IResult> PersonalDataAsync(int userId, ClaimsPrincipal principal, AccountService accounts, PersonalDataService data, CancellationToken ct)
    {
        try
        {
            return Results.File(await data.ExportAsync(await accounts.ActorAsync(principal, ct), userId, ct), "application/json", $"personal-data-{userId}.json");
        }
        catch (WorkException)
        {
            return Results.NotFound();
        }
    }

    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        // Browsers leave tabs and line breaks out of an address, so "/\t/host" would mean "//host".
        && !url.Any(char.IsControl);
}
