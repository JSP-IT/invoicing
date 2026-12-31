using System.Globalization;
using System.Net;
using System.Text;
using Invoicing.Domain;
using Invoicing.Work;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

public sealed class AccessTests
{
    /// <summary>
    /// Every page and file, and what it answers to a viewer, an editor and an administrator. Without an account each of
    /// them leads to the sign-in. {invoice} is an issued invoice and {draft} a draft of the editor, {own} the person's own id.
    /// </summary>
    private static readonly (string Route, string Url, int Viewer, int Editor, int Admin)[] Closed =
    [
        ("/", "/", 200, 200, 200),
        ("/", "/?filter=overdue&q=acme&page=3", 200, 200, 200),
        ("/invoices/{Id:int}", "/invoices/{invoice}", 200, 200, 200),
        ("/invoices/{Id:int}", "/invoices/{draft}", 200, 200, 200),
        ("/invoices/new", "/invoices/new", 403, 200, 200),
        ("/invoices/{Id:int}/edit", "/invoices/{draft}/edit", 403, 200, 200),
        ("/invoices/{Id:int}/credit", "/invoices/{invoice}/credit", 403, 200, 200),
        ("/invoices/{id:int}/invoice.pdf", "/invoices/{invoice}/invoice.pdf", 200, 200, 200),
        ("/invoices/{id:int}/invoice.pdf", "/invoices/{draft}/invoice.pdf", 200, 200, 200),
        ("/invoices/{id:int}/invoice.pdf", "/invoices/999/invoice.pdf", 404, 404, 404),
        ("/customers", "/customers", 200, 200, 200),
        ("/reports", "/reports", 200, 200, 200),
        ("/reports/{kind}.csv", "/reports/invoices.csv?from=2027-01-01&to=2027-12-31", 200, 200, 200),
        ("/reports/{kind}.csv", "/reports/payments.csv?from=2027-01-01&to=2027-12-31", 200, 200, 200),
        ("/reports/{kind}.csv", "/reports/customers.csv?from=2027-01-01&to=2027-12-31", 404, 404, 404),
        ("/reports/{kind}.csv", "/reports/invoices.csv?from=2027-02-30&to=2027-12-31", 404, 404, 404),
        ("/account", "/account", 200, 200, 200),
        ("/account/password", "/account/password", 200, 200, 200),
        ("/people/{userId:int}/personal-data.json", "/people/{own}/personal-data.json", 200, 200, 200),
        ("/people/{userId:int}/personal-data.json", "/people/{other}/personal-data.json", 404, 404, 200),
        ("/admin/users", "/admin/users", 403, 403, 200),
        ("/admin/settings", "/admin/settings", 403, 403, 200),
        ("/admin/audit", "/admin/audit", 403, 403, 200),
    ];

    /// <summary>What answers without an account: the sign-in and the pages of errors.</summary>
    private static readonly string[] Open = ["/login", "/setup", "/health", "/status/{Code:int}", "/not-found", "/error"];

    [Fact]
    public async Task Every_route_is_open_only_to_its_roles()
    {
        await using var app = await WebApp.StartAsync();
        var people = new[] { await app.UserAsync("Veera", UserRole.Viewer), await app.UserAsync("Eero"), await app.UserAsync("Ada", UserRole.Admin) };
        var other = await app.UserAsync("Olli");
        await using (var db = await app.DbAsync())
        {
            await SellerAsync(db);
        }
        var invoices = app.Services.GetRequiredService<InvoiceService>();
        var eero = Actor.For(people[1]);
        var issued = await invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        await invoices.IssueAsync(eero, issued, 1);
        var draft = await invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        string Address(string url, User person) => url.Replace("{invoice}", issued.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{draft}", draft.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{own}", person.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{other}", other.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>() is not { } methods || methods.HttpMethods.Contains("GET"))
            // The app's own files, such as styles and scripts, are the same for everybody.
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor>() is null)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Where(r => !r.StartsWith("/_", StringComparison.Ordinal) && !r.Contains("{**", StringComparison.Ordinal)).Distinct().ToList();
        // The interfaces of the suite are not there when the app is alone.
        var suite = routes.Where(r => r.StartsWith("/api/suite", StringComparison.Ordinal) || r.StartsWith("/auth/", StringComparison.Ordinal) || r.StartsWith(Suite.SuiteBarClient.Path, StringComparison.Ordinal)).ToList();
        Assert.Equal([], routes.Except(suite).Except(Closed.Select(c => c.Route)).Except(Open));
        Assert.Equal([], Closed.Select(c => c.Route).Except(routes));

        var nobody = app.Client();
        foreach (var url in Closed.Select(c => Address(c.Url, people[0])))
        {
            var response = await nobody.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location!.PathAndQuery.StartsWith("/login", StringComparison.Ordinal), $"{url}: {response.StatusCode}");
        }
        foreach (var (index, person) in people.Index())
        {
            var client = await app.SignInAsync(person);
            foreach (var (_, url, viewer, editor, admin) in Closed)
            {
                var expected = new[] { viewer, editor, admin }[index];
                Assert.Equal((person.Name, url, expected), (person.Name, url, (int)(await client.GetAsync(Address(url, person))).StatusCode));
            }
            foreach (var url in suite)
            {
                // The page asks for its bar, and gets none.
                Assert.Equal((person.Name, url, url == Suite.SuiteBarClient.Path ? HttpStatusCode.NoContent : HttpStatusCode.NotFound), (person.Name, url, (await client.GetAsync(url)).StatusCode));
            }
        }
    }

    [Fact]
    public async Task What_is_open_without_an_account_has_the_security_headers()
    {
        await using var app = await WebApp.StartAsync();
        await app.UserAsync("Ada", UserRole.Admin);
        var client = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/_framework/blazor.web.js")).StatusCode);
        var login = await client.GetAsync("/login");
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, login.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", login.Headers.GetValues("X-Content-Type-Options").Single());
        // The first administrator exists, so nobody else can become one.
        Assert.Equal("/login", (await client.GetAsync("/setup")).Headers.Location!.PathAndQuery);
        // Alone the app has no interfaces for other apps.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/suite/summary")).StatusCode);
    }

    [Fact]
    public async Task The_pages_show_only_what_the_role_may_do()
    {
        await using var app = await WebApp.StartAsync();
        await using (var db = await app.DbAsync())
        {
            await SellerAsync(db);
        }
        var (veera, eero) = (await app.UserAsync("Veera", UserRole.Viewer), await app.UserAsync("Eero"));
        var invoices = app.Services.GetRequiredService<InvoiceService>();
        var draft = await invoices.SaveDraftAsync(Actor.For(eero), null, 0, Form(10m));
        var (viewer, editor) = (await app.SignInAsync(veera), await app.SignInAsync(eero));
        var page = string.Create(CultureInfo.InvariantCulture, $"/invoices/{draft}");
        Assert.Contains("issue-button", await editor.GetStringAsync(page), StringComparison.Ordinal);
        Assert.DoesNotContain("issue-button", await viewer.GetStringAsync(page), StringComparison.Ordinal);
        Assert.Contains("/invoices/new", await editor.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.DoesNotContain("/invoices/new", await viewer.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("new-customer", await editor.GetStringAsync("/customers"), StringComparison.Ordinal);
        Assert.DoesNotContain("new-customer", await viewer.GetStringAsync("/customers"), StringComparison.Ordinal);
        // The apps of the suite that have not been set are not offered.
        var form = await editor.GetStringAsync("/invoices/new");
        Assert.All(new[] { "add-hours", "add-catalog", "p-find", "projects.example" }, part => Assert.DoesNotContain(part, form, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stored_pdf_that_was_changed_is_not_given()
    {
        await using var app = await WebApp.StartAsync();
        await using (var db = await app.DbAsync())
        {
            await SellerAsync(db);
        }
        var eero = await app.UserAsync("Eero");
        var invoices = app.Services.GetRequiredService<InvoiceService>();
        var id = await invoices.SaveDraftAsync(Actor.For(eero), null, 0, Form(10m));
        await invoices.IssueAsync(Actor.For(eero), id, 1);
        var client = await app.SignInAsync(eero);
        var url = string.Create(CultureInfo.InvariantCulture, $"/invoices/{id}/invoice.pdf");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(await client.GetByteArrayAsync(url), 0, 5));
        await using (var db = await app.DbAsync())
        {
            // Somebody with full rights to the database takes the rule away.
            await db.Database.ExecuteSqlRawAsync(UsesPostgres ? "DROP TRIGGER inv_file ON \"InvoiceFiles\"" : "DROP TRIGGER inv_file_update");
            await db.InvoiceFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.Content, new byte[] { 1, 2, 3 }));
        }
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync(url)).StatusCode);
    }
}

public sealed class SessionTests
{
    [Fact]
    public async Task A_closed_account_and_a_lost_role_stop_working_in_an_open_session()
    {
        await using var app = await WebApp.StartAsync();
        var admin = await app.UserAsync("Ada", UserRole.Admin);
        var eero = await app.UserAsync("Eero", UserRole.Admin);
        var client = await app.SignInAsync(eero);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/audit")).StatusCode);

        await app.Services.GetRequiredService<AdminService>().SaveUserAsync(Actor.For(admin), eero.Id, new() { Name = "Eero", Email = eero.Email, IsActive = false });

        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebApp.SignInAsync(app.Client(), eero.Email, WebApp.Password)).StatusCode);
    }

    [Fact]
    public async Task Repeated_wrong_passwords_lock_the_account_for_a_while()
    {
        await using var app = await WebApp.StartAsync();
        var eero = await app.UserAsync("Eero");
        var client = app.Client();
        for (var i = 0; i < Auth.AccountService.MaxFailedLogins; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await WebApp.SignInAsync(client, eero.Email, "wrong password")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await WebApp.SignInAsync(client, eero.Email, WebApp.Password)).StatusCode);

        app.Time.Now += Auth.AccountService.LockoutDuration + TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.Redirect, (await WebApp.SignInAsync(client, eero.Email, WebApp.Password)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_and_changing_the_language_need_the_antiforgery_token()
    {
        await using var app = await WebApp.StartAsync();
        var eero = await app.UserAsync("Eero");
        var client = await app.SignInAsync(eero);
        using var empty = new FormUrlEncodedContent([]);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/logout", empty)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/language", empty)).StatusCode);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await WebApp.TokenAsync(client, "/"),
            ["language"] = "fi",
            ["returnUrl"] = "//evil.example",
        });
        var changed = await client.PostAsync("/language", form);
        Assert.Equal("/", changed.Headers.Location!.OriginalString);
        Assert.Contains("Laskut", await client.GetStringAsync("/"), StringComparison.Ordinal);
        await using var db = await app.DbAsync();
        Assert.Equal("fi", (await db.Users.SingleAsync(u => u.Id == eero.Id)).Locale);
    }

    [Fact]
    public async Task Changing_the_password_ends_the_other_sessions()
    {
        await using var app = await WebApp.StartAsync();
        var eero = await app.UserAsync("Eero");
        var here = await app.SignInAsync(eero);
        var elsewhere = await app.SignInAsync(eero);
        async Task<string> ChangeAsync(string current, string next)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "password",
                ["__RequestVerificationToken"] = await FormTokenAsync(here),
                ["Input.Current"] = current,
                ["Input.New"] = next,
                ["Input.Repeat"] = next,
            });
            return await (await here.PostAsync("/account/password", form)).Content.ReadAsStringAsync();
        }
        Assert.Contains("current password is wrong", await ChangeAsync("not the password", "another long one"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync("/")).StatusCode);
        Assert.Contains("Password changed", await ChangeAsync(WebApp.Password, "another long one"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await elsewhere.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/")).StatusCode);
    }

    private static Task<string> FormTokenAsync(HttpClient client) => WebApp.TokenAsync(client, "/account/password");
}
