using System.Net;
using System.Security.Claims;
using System.Text;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Invoicing.Tests;

/// <summary>The other apps of the suite: each host answers what the test gave it, and an unknown host is down.</summary>
public sealed class FakeApps : HttpMessageHandler
{
    public const string ProjectsUrl = "http://projects.example.test";
    public const string CustomersUrl = "http://customers.example.test";
    public const string PartnersUrl = "http://contracts.example.test";
    public const string PricesUrl = "http://prices.example.test";
    public const string TimeUrl = "http://time.example.test";

    public const string Projects = """
        {"contract": 1, "app": "project-management", "name": "Project Management", "items": [
          {"id": "project:5", "code": "P-2027-005", "name": "Club room renovation", "status": "active", "billable": true, "hourlyRate": "62.00", "currency": "EUR",
           "customer": {"app": "customer-management", "id": "customer:12", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8"},
           "url": "https://projects.example.com/projects/5"},
          {"id": "project:6", "code": "", "name": "Own office", "status": "planned", "hourlyRate": 62.5, "customer": null, "url": "javascript:alert(1)"},
          {"id": "project 7", "code": "P-2027-007", "name": "Bad id"}, {"id": "project:8", "name": ""}, null]}
        """;

    public const string Customers = """
        {"contract": 1, "app": "customer-management", "name": "Customer Management", "items": [
          {"id": "customer:12", "kind": "organization", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8", "customerNumber": "1012", "contactPerson": "Anna Laine",
           "email": "anna.laine@example.com", "phone": "040 123 4567", "address": "Koivukuja 3\n00100 Helsinki", "billingAddress": "PL 5\n00101 Helsinki", "billingEmail": "invoices@example.com",
           "paymentTermDays": 21, "url": "https://customers.example.com/customers/12", "mergedFrom": ["customer:3", "customer 4"]},
          {"id": "customer 13", "name": "Bad id"}, {"id": "customer:14", "name": ""}, null]}
        """;

    public const string Partners = """
        {"contract": 1, "app": "contract-reminder", "name": "Contract Reminder", "items": [
          {"id": "partner:3", "name": "Koivurinne", "businessId": 7, "paymentTermDays": 999, "url": "javascript:alert(1)"}]}
        """;

    public const string Prices = """
        {"contract": 1, "app": "price-list-builder", "items": [
          {"id": "product:1", "list": {"id": "list:1", "name": "Work 2027"}, "code": "P-1", "name": "Painting", "description": "Two coats", "unit": "h", "price": "62.00", "currency": "EUR", "vatRate": "25.5", "vatIncluded": false},
          {"id": "product:2", "list": {"id": "list:1", "name": "Shop"}, "code": "", "name": "Lamp", "description": "", "unit": "pcs", "price": "12.55", "currency": "EUR", "vatRate": "25.5", "vatIncluded": true},
          {"id": "product:3", "list": {"id": "list:1", "name": "Shop"}, "code": "", "name": "Krona", "description": "", "unit": "", "price": "5", "currency": "SEK", "vatRate": null, "vatIncluded": false},
          {"id": "product:4", "list": {"id": "list:1", "name": "Shop"}, "name": "Number as a number", "description": "", "unit": "", "price": 5, "currency": "EUR", "vatRate": null, "vatIncluded": false}, 7]}
        """;

    public const string Time = """
        {"contract": 1, "app": "timesheet", "name": "Timesheet", "more": true, "items": [
          {"id": "entry:a", "version": 3, "date": "2027-01-11", "minutes": 450, "person": "Aino Example", "description": "Painting\nTwo coats",
           "project": {"id": "project:5", "app": "project-management", "code": "P-2027-005", "name": "Club room renovation"},
           "customer": {"id": "customer:12", "app": "customer-management", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8"}},
          {"id": "entry:b", "version": 1, "date": "2027-01-12", "minutes": 60, "person": "", "description": "", "project": {"id": "project:5", "app": "timesheet", "code": "", "name": "The same id of another app"}, "customer": null},
          {"id": "entry:a", "version": 9, "date": "2027-01-11", "minutes": 1, "person": "", "description": "The same entry again"},
          {"id": "entry:c", "version": 0, "date": "2027-01-12", "minutes": 60}, {"id": "entry:d", "version": 1, "date": "12.1.2027", "minutes": 60}, {"id": "entry:e", "version": 1, "date": "2027-01-12", "minutes": 1441}]}
        """;

    public Dictionary<string, (HttpStatusCode Status, string Body)> Answers { get; } = new()
    {
        [ProjectsUrl] = (HttpStatusCode.OK, Projects),
        [CustomersUrl] = (HttpStatusCode.OK, Customers),
        [PartnersUrl] = (HttpStatusCode.OK, Partners),
        [PricesUrl] = (HttpStatusCode.OK, Prices),
        [TimeUrl] = (HttpStatusCode.OK, Time),
    };

    /// <summary>A host that takes the connection and never answers.</summary>
    public string? Silent { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<(string Url, string? Authorization, string? Language)> Requests { get; } = new();

    public static Dictionary<string, string> Settings(bool localLogin)
    {
        var settings = FakeOidcProvider.Settings(localLogin);
        settings["SUITE_DIRECTORY_URL"] = $"{CustomersUrl}/, {PartnersUrl}";
        settings["SUITE_PROJECTS_URL"] = ProjectsUrl;
        settings["SUITE_CATALOG_URL"] = PricesUrl;
        settings["SUITE_BILLABLE_TIME_URL"] = TimeUrl;
        return settings;
    }

    public void AddTo(IServiceCollection services)
    {
        foreach (var name in new[] { SuiteDirectory.HttpClientName, SuiteProjects.HttpClientName, SuiteCatalog.HttpClientName, SuiteTime.HttpClientName })
        {
            services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new ForwardingHandler(this));
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Headers.AcceptLanguage.ToString()));
        var host = request.RequestUri.GetLeftPart(UriPartial.Authority);
        if (host == Silent)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
        }
        return Answers.TryGetValue(host, out var answer)
            ? new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"), Headers = { Location = new("https://evil.example/") } }
            : throw new HttpRequestException("Connection refused (test).");
    }
}

/// <summary>What the app reads from the others: customers, projects, prices and hours.</summary>
public sealed class ConnectedAppsTests : IAsyncLifetime
{
    private readonly FakeOidcProvider provider = new();
    private readonly FakeApps apps = new();
    private WebApp app = null!;
    private User ada = null!;
    private ClaimsPrincipal person = null!;

    public async ValueTask InitializeAsync()
    {
        app = await WebApp.StartAsync(provider, FakeApps.Settings(localLogin: true), apps.AddTo);
        ada = await app.UserAsync("Ada", UserRole.Admin);
        person = WithTokens(app, ada);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        apps.Dispose();
        provider.Dispose();
    }

    /// <summary>A signed-in person whose session has tokens for the other apps.</summary>
    internal static ClaimsPrincipal WithTokens(WebApp app, User user)
    {
        var principal = Auth.AccountService.Principal(user);
        var session = app.Services.GetRequiredService<SuiteTokenStore>().Add(user.Id, new() { AccessToken = "token-of-ada", AccessTokenExpiresAt = app.Time.GetUtcNow().AddMinutes(5) });
        ((ClaimsIdentity)principal.Identity!).AddClaim(new(SuiteTokenStore.SessionClaim, session));
        return principal;
    }

    private T Get<T>() where T : notnull => app.Services.GetRequiredService<T>();

    /// <summary>One question to each app, by its address, with the key of the message when there is no answer.</summary>
    private Dictionary<string, Func<ClaimsPrincipal, Task<string?>>> Questions() => new()
    {
        [FakeApps.ProjectsUrl] = async p => (await Get<SuiteProjects>().SearchAsync(p, "club", "en")).Problem,
        [FakeApps.PricesUrl] = async p => (await Get<SuiteCatalog>().SearchAsync(p, "paint", "en")).Problem,
        [FakeApps.TimeUrl] = async p => (await Get<SuiteTime>().SearchAsync(p, new(2027, 1, 1), new(2027, 1, 31), null, "en")).Problem,
    };

    [Fact]
    public async Task Customers_are_searched_from_every_app_and_untrusted_details_left_out()
    {
        var found = await Get<SuiteDirectory>().SearchAsync(person, " koivu & co ", "fi");
        Assert.Null(found.Problem);
        Assert.Equal(["customer-management", "contract-reminder"], found.Apps.Select(a => a.App));
        var customer = Assert.Single(found.Apps[0].Customers);
        Assert.Equal(("customer:12", "Asunto Oy Koivurinne", "1234567-8", "1012", "Koivukuja 3\n00100 Helsinki", "PL 5\n00101 Helsinki", "invoices@example.com", 21),
            (customer.Id, customer.Name, customer.BusinessId, customer.CustomerNumber, customer.Address, customer.BillingAddress, customer.BillingEmail, customer.PaymentTermDays));
        Assert.Equal(["customer:3"], customer.MergedFrom);
        var partner = Assert.Single(found.Apps[1].Customers);
        Assert.Equal(("partner:3", "", null, null, null), (partner.Id, partner.BusinessId, partner.Url, partner.PaymentTermDays, partner.BillingAddress));
        Assert.Equal(["http://contracts.example.test/api/suite/directory?q=koivu%20%26%20co&limit=20", "http://customers.example.test/api/suite/directory?q=koivu%20%26%20co&limit=20"], apps.Requests.Select(r => r.Url).Order());
        Assert.All(apps.Requests, r => Assert.Equal(("Bearer token-of-ada", "fi"), (r.Authorization, r.Language)));

        // The form takes what the other app knows and keeps the rest.
        var form = new Customer { Name = "Old", VatId = "FI12345678", BillingAddress = "Old", PaymentTermDays = 7 };
        CustomerService.Take(form, customer);
        Assert.Equal(("Asunto Oy Koivurinne", "FI12345678", "PL 5\n00101 Helsinki", 21, "customer-management", "customer:12"), (form.Name, form.VatId, form.BillingAddress, form.PaymentTermDays, form.Source.App, form.Source.Id));
        CustomerService.Take(form, partner);
        Assert.Equal(("1234567-8", "PL 5\n00101 Helsinki", 21), (form.BusinessId, form.BillingAddress, form.PaymentTermDays));
    }

    [Fact]
    public async Task One_app_that_fails_hides_no_other()
    {
        async Task<(string Apps, string? Problem)> SearchAsync()
        {
            var found = await Get<SuiteDirectory>().SearchAsync(person, "koivu", "en");
            return (string.Join(' ', found.Apps.Select(a => $"{a.App}:{a.Customers.Count}")), found.Problem);
        }
        foreach (var (first, second, expected, problem) in new[]
        {
            (HttpStatusCode.NotFound, HttpStatusCode.OK, "contract-reminder:1", "directory.partial"),
            (HttpStatusCode.OK, HttpStatusCode.InternalServerError, "customer-management:1", "directory.partial"),
            // Without a role there the app is simply left out.
            (HttpStatusCode.Forbidden, HttpStatusCode.OK, "contract-reminder:1", null),
            (HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, "", "directory.no_access"),
            (HttpStatusCode.Forbidden, HttpStatusCode.NotFound, "", "directory.unavailable"),
            (HttpStatusCode.Unauthorized, HttpStatusCode.NotFound, "", "directory.sign_in"),
        })
        {
            apps.Answers[FakeApps.CustomersUrl] = (first, FakeApps.Customers);
            apps.Answers[FakeApps.PartnersUrl] = (second, FakeApps.Partners);
            Assert.Equal((expected, problem), await SearchAsync());
        }
        apps.Answers.Remove(FakeApps.CustomersUrl);
        apps.Answers[FakeApps.PartnersUrl] = (HttpStatusCode.OK, FakeApps.Partners);
        Assert.Equal(("contract-reminder:1", "directory.partial"), await SearchAsync());
    }

    [Fact]
    public async Task A_customer_is_looked_up_by_its_id_also_after_a_merge()
    {
        var directory = Get<SuiteDirectory>();
        Assert.Equal((null, "directory.no_record"), await directory.LookupAsync(person, "some-other-app", "customer:12", "en"));
        foreach (var id in new[] { "customer:12", "customer:3" })
        {
            Assert.Equal("customer:12", (await directory.LookupAsync(person, "customer-management", id, "en")).Customer!.Id);
        }
        // Another customer in the answer means that the app does not know the lookup.
        Assert.Equal((null, "directory.no_lookup"), await directory.LookupAsync(person, "customer-management", "customer:99", "en"));
        apps.Answers[FakeApps.CustomersUrl] = (HttpStatusCode.OK, """{"contract": 1, "app": "customer-management", "name": "Customer Management", "items": []}""");
        Assert.Equal((null, "directory.no_record"), await directory.LookupAsync(person, "customer-management", "customer:12", "en"));
        Assert.Contains(apps.Requests, r => r.Url == "http://customers.example.test/api/suite/directory?ids=customer%3A12");
    }

    [Fact]
    public async Task Projects_prices_and_hours_are_read_as_the_contract_says_and_the_rest_left_out()
    {
        Assert.Equal([new("project:5", "Club room renovation", "P-2027-005", 62m, "EUR", "https://projects.example.com/projects/5"), new("project:6", "Own office", null, null, null, null)],
            (await Get<SuiteProjects>().SearchAsync(person, " club ", "en")).Projects);
        Assert.Equal(62m, (await Get<SuiteProjects>().FindAsync(person, "project:5", "en"))!.HourlyRate);
        Assert.Null(await Get<SuiteProjects>().FindAsync(person, "project:404", "en"));

        var prices = (await Get<SuiteCatalog>().SearchAsync(person, "paint", "en")).Items;
        Assert.Equal(["Painting", "Lamp", "Krona"], prices.Select(i => i.Name));
        var row = prices[0].Row(pricesIncludeVat: false, vatRegistered: true)!;
        Assert.Equal(("Painting", "Two coats", "h", "62", VatKind.Rate, 25.5m), (row.Name, row.Description, row.Unit, row.UnitPrice, row.VatKind, row.VatRate));
        Assert.Equal(("10", "77.81"), (prices[1].Row(false, true)!.UnitPrice, prices[0].Row(true, true)!.UnitPrice.Replace(',', '.')));
        Assert.Equal((VatKind.Exempt, null), (prices[0].Row(false, vatRegistered: false)!.VatKind, prices[0].Row(false, vatRegistered: false)!.VatRate));
        Assert.Null(prices[2].Row(false, true));

        var time = Get<SuiteTime>();
        var (from, to) = (new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31));
        var all = await time.SearchAsync(person, from, to, null, "en");
        Assert.Equal([("entry:a", 3, 450), ("entry:b", 1, 60)], all.Entries.Select(e => (e.Id, e.Version, e.Minutes)));
        Assert.True(all.More);
        // The id alone is not enough: the app of the project must be the same too.
        Assert.Equal(["entry:a"], (await time.SearchAsync(person, from, to, new() { App = "project-management", Id = "project:5" }, "en")).Entries.Select(e => e.Id));
        Assert.Equal(["entry:b"], (await time.SearchAsync(person, from, to, new() { App = "timesheet", Id = "project:5" }, "en")).Entries.Select(e => e.Id));
        Assert.Contains(apps.Requests, r => r.Url == "http://time.example.test/api/suite/billable-time?from=2027-01-01&to=2027-01-31&project=project%3A5");
        // Nothing is asked for a longer time than the contract allows.
        apps.Requests.Clear();
        Assert.Empty((await time.SearchAsync(person, from, from.AddDays(SuiteTime.MaxDays), null, "en")).Entries);
        Assert.Empty(apps.Requests);
    }

    [Fact]
    public async Task Hours_are_checked_fifty_at_a_time()
    {
        var hours = Enumerable.Range(1, 120).Select(i => new HourClaim { App = "timesheet", EntryId = $"entry:{i}" }).Append(new() { App = "timesheet", EntryId = "entry:a" }).Append(new() { App = "other-app", EntryId = "entry:b" });
        var check = await Get<SuiteTime>().CheckAsync(person, hours, "en");
        Assert.Equal([50, 50, 21], apps.Requests.Select(r => Uri.UnescapeDataString(r.Url).Split("ids=")[1].Split(',').Length));
        // The answer has more than was asked for, and only what was asked for counts.
        Assert.Equal([(("timesheet", "entry:a"), 3)], check.Versions!.Select(v => (v.Key, v.Value)));
        apps.Answers.Remove(FakeApps.TimeUrl);
        Assert.Null((await Get<SuiteTime>().CheckAsync(person, hours, "en")).Versions);
    }

    [Fact]
    public async Task An_app_that_fails_gives_a_message_and_never_an_error()
    {
        var kinds = new Dictionary<string, string> { [FakeApps.ProjectsUrl] = "projects", [FakeApps.PricesUrl] = "catalog", [FakeApps.TimeUrl] = "hours" };
        foreach (var (url, ask) in Questions())
        {
            var (kind, good) = (kinds[url], apps.Answers[url].Body);
            Assert.Null(await ask(person));
            var asked = apps.Requests.Count;
            Assert.Equal("directory.sign_in", await ask(Auth.AccountService.Principal(ada)));
            Assert.Equal(asked, apps.Requests.Count);
            foreach (var (status, body, problem) in new[]
            {
                (HttpStatusCode.Unauthorized, "", "directory.sign_in"), (HttpStatusCode.Forbidden, "", kind + ".no_access"), (HttpStatusCode.NotFound, "", kind + ".unavailable"),
                (HttpStatusCode.MethodNotAllowed, "", kind + ".unavailable"), (HttpStatusCode.InternalServerError, "", kind + ".unavailable"),
                // A redirect is not followed.
                (HttpStatusCode.Redirect, "", kind + ".unavailable"),
                (HttpStatusCode.OK, "<html>", kind + ".unavailable"), (HttpStatusCode.OK, "[]", kind + ".unavailable"), (HttpStatusCode.OK, "null", kind + ".unavailable"),
                (HttpStatusCode.OK, good.Replace("\"contract\": 1", "\"contract\": 2", StringComparison.Ordinal), kind + ".unavailable"),
                // The ids are those of one app, so nobody else's are taken.
                (HttpStatusCode.OK, good.Replace("\"contract\": 1, \"app\": \"", "\"contract\": 1, \"app\": \"not-", StringComparison.Ordinal), kind + ".unavailable"),
                // Too large, although it is valid.
                (HttpStatusCode.OK, good + new string(' ', 5 * 1024 * 1024), kind + ".unavailable"),
            })
            {
                apps.Answers[url] = (status, body);
                Assert.Equal((url, status, problem), (url, status, await ask(person)));
            }
            apps.Answers.Remove(url);
            Assert.Equal(kind + ".unavailable", await ask(person));
        }
    }

    [Fact]
    public async Task An_app_that_does_not_answer_is_waited_for_five_seconds()
    {
        apps.Silent = FakeApps.TimeUrl;
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("hours.unavailable", await Questions()[FakeApps.TimeUrl](person));
        Assert.InRange(started.Elapsed.TotalSeconds, 4, 15);
    }

    [Fact]
    public async Task The_form_offers_the_apps_that_are_set()
    {
        var form = await (await app.SignInAsync(ada)).GetStringAsync("/invoices/new");
        Assert.All(new[] { "p-find", "m-find", "add-hours", "add-catalog" }, part => Assert.Contains($"id=\"{part}\"", form, StringComparison.Ordinal));
        Assert.All(new[] { "customers.example.test", "prices.example.test", "token-of-ada" }, part => Assert.DoesNotContain(part, form, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Alone_and_isolated_the_app_has_none_of_it(bool isolated)
    {
        var settings = isolated ? FakeApps.Settings(localLogin: true) : [];
        if (isolated)
        {
            settings["ISOLATED_MODE"] = "true";
        }
        await using var alone = await WebApp.StartAsync(provider, settings, apps.AddTo);
        var user = await alone.UserAsync("Ada", UserRole.Admin);
        var client = await alone.SignInAsync(user);
        var form = await client.GetStringAsync("/invoices/new");
        Assert.All(new[] { "p-find", "m-find", "add-hours", "add-catalog" }, part => Assert.DoesNotContain(part, form, StringComparison.Ordinal));
        foreach (var url in new[] { "/api/suite/summary", "/api/suite/project-invoices?ids=project:5", "/api/suite/cashflow?from=2027-01-01&to=2027-01-31", "/api/suite/invoiced-time?from=2027-01-01&to=2027-01-31", "/api/suite/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        }
        var principal = Auth.AccountService.Principal(user);
        Assert.Empty((await alone.Services.GetRequiredService<SuiteDirectory>().SearchAsync(principal, "koivu", "en")).Apps);
        Assert.Empty((await alone.Services.GetRequiredService<SuiteProjects>().SearchAsync(principal, "club", "en")).Projects);
        Assert.Empty((await alone.Services.GetRequiredService<SuiteCatalog>().SearchAsync(principal, "paint", "en")).Items);
        Assert.Empty((await alone.Services.GetRequiredService<SuiteTime>().SearchAsync(principal, new(2027, 1, 1), new(2027, 1, 2), null, "en")).Entries);
        // Without Timesheet the hours of a draft cannot be checked, and the person is told so.
        Assert.Null((await alone.Services.GetRequiredService<SuiteTime>().CheckAsync(principal, [new() { App = "timesheet", EntryId = "entry:a" }], "en")).Versions);
        Assert.Empty(apps.Requests);
    }

    [Fact]
    public void An_address_that_is_not_one_stops_the_start()
    {
        foreach (var name in new[] { "SUITE_DIRECTORY_URL", "SUITE_CATALOG_URL", "SUITE_BILLABLE_TIME_URL", "SUITE_PROJECTS_URL" })
        {
            var settings = FakeApps.Settings(localLogin: true);
            SuiteSettings Load() => SuiteSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(settings!).Build());
            Assert.Equal([FakeApps.CustomersUrl, FakeApps.PartnersUrl], Load().DirectoryUrls);
            settings[name] = "ftp://files.example.test";
            Assert.Contains(name + " must", Assert.Throws<InvalidOperationException>(Load).Message, StringComparison.Ordinal);
        }
    }
}
