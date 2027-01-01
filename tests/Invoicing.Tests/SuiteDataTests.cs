using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

/// <summary>An organisation with a bit of everything, for the example data and for moving to another installation.</summary>
internal static class Organisation
{
    public static async Task FillAsync(TestApp app)
    {
        await using (var db = await app.DbAsync())
        {
            // Gaps in the numbers, so that people have other numbers in the new installation.
            var gone = new User { Name = "Gone", Email = "gone@example.com" };
            db.Users.Add(gone);
            await db.SaveChangesAsync();
            db.Users.Remove(gone);
            await db.SaveChangesAsync();
        }
        var ada = await app.PersonAsync("Ada", UserRole.Admin);
        var eero = await app.PersonAsync("Eero", zone: "Europe/London");
        await app.Admin.SaveUserAsync(ada, null, new() { Name = "Leaver", Email = "leaver@example.com", Password = "a long enough password", IsActive = false, Locale = "en" });
        await app.SellerAsync();
        var settings = await app.Admin.SettingsAsync();
        await app.Admin.SaveSettingsAsync(ada, new() { Seller = settings.Seller, TimeZoneId = "Europe/Stockholm", PaymentTermDays = 10, NumberPrefix = "L-", NextNumber = 500 });
        await app.Admin.SaveVatRateAsync(ada, null, "17,5", new(2027, 1, 1), null);
        var northwind = await app.Customers.SaveAsync(eero, new()
        {
            Name = "Northwind",
            BusinessId = "1234567-8",
            Address = "Street 1\n00100 Helsinki",
            BillingEmail = "invoices@example.com",
            PaymentTermDays = 21,
            Source = new() { App = "customer-management", Id = "customer:12", Title = "Northwind Oy", Url = "https://customers.old.example/customers/12" },
        });
        await app.Customers.SaveAsync(eero, new() { Name = "Old", IsActive = false, IsPerson = true });

        var form = Form(62m, 100.25m, -5m);
        form.Take(await app.Customers.GetAsync(eero, northwind));
        (form.Notes, form.DeliveryStart, form.DeliveryDate) = ("user:1 \"ä\"", new(2027, 1, 4), new(2027, 1, 29));
        form.Project = new() { App = "project-management", Id = "project:5", Title = "Website renewal", Url = "https://projects.old.example/projects/5" };
        form.Rows[0].Quantity = RowForm.Text(7.5m);
        form.Rows[0].Hours = [new() { App = "timesheet", EntryId = "entry:a", EntryVersion = 3, Date = new(2027, 1, 11), Minutes = 450 }];
        form.Rows[1].Hours = [new() { App = "mileage-tracker", EntryId = "c2d4-1", EntryVersion = 2, Date = new(2027, 1, 11) }];
        var first = await app.IssuedAsync(eero, form, new(new Dictionary<(string, string), int> { [("timesheet", "entry:a")] = 3 }));
        await app.Invoices.AddPaymentAsync(eero, first.Id, Today, 100m, "First");
        await app.Invoices.AddPaymentAsync(eero, first.Id, Today, 50m, "Wrong");
        await app.Invoices.RemovePaymentAsync(ada, first.Id, (await app.GetAsync(eero, first.Id)).Payments.MaxBy(p => p.Id)!.Id, "Of another invoice");
        await app.Invoices.CreditAsync(eero, first.Id, [new(first.Rows.Single(r => r.Hours.Exists(h => h.App == "timesheet")).Id, 465m)], "Made again", freeHours: true);
        var draft = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(1m));
        await using (var db = await app.DbAsync())
        {
            var invoice = await db.Invoices.SingleAsync(i => i.Id == draft);
            invoice.Source = new() { App = "quotation-calculator", Id = "quote:42", Title = "Q-42", Url = "https://quotes.old.example/quotes/42" };
            db.DraftRequests.Add(new() { UserId = eero.UserId, Key = "quote:42", Fingerprint = new('a', 64), InvoiceId = draft });
            await db.SaveChangesAsync();
        }
        await app.IssuedAsync(ada, 10m);
    }

    public static async Task<JsonObject> ExportAsync(TestApp app)
    {
        await using var db = await app.DbAsync();
        return JsonSerializer.SerializeToNode(await SuiteExportData.ExportAsync(db, app.Clocks.UtcNow, default), SuiteExportData.Json)!.AsObject();
    }

    public static async Task<ImportOutcome> ImportAsync(TestApp app, JsonObject document)
    {
        var users = document["users"].Deserialize<List<ExportUser>>(SuiteExportData.Json)!;
        var data = document["data"].Deserialize<ExportData>(SuiteExportData.Json)!;
        SuiteExportData.RequireRows(users, data);
        SuiteExportData.Validate(users, data);
        await using var db = await app.DbAsync();
        return await SuiteExportData.ImportAsync(db, users, data, "export-1", app.Clocks.UtcNow, default);
    }

    public static async Task AddDemoAsync(TestApp app, string language = "fi")
    {
        await using var db = await app.DbAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await DemoData.RemoveAsync(db, default);
        await DemoData.AddAsync(db, app.Clocks.In(TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki")), language, default);
        await tx.CommitAsync();
    }
}

public sealed class DemoDataTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task The_set_is_replaced_and_removed_and_the_organisations_own_data_stays()
    {
        await Organisation.FillAsync(app);
        var before = (await Organisation.ExportAsync(app)).ToJsonString();
        await Organisation.AddDemoAsync(app);
        int count;
        await using (var db = await app.DbAsync())
        {
            count = await DemoData.CountAsync(db, default);
            var ada = Actor.For(await db.Users.SingleAsync(u => u.Name == "Ada"));
            // An example person cannot be changed into one who signs in.
            var person = await db.Users.FirstAsync(u => u.IsDemo);
            Assert.EndsWith("@demo.invalid", person.Email, StringComparison.Ordinal);
            await RefusedAsync("demo_user", () => app.Admin.SaveUserAsync(ada, person.Id, new() { Name = "X", Email = person.Email, Password = "a long enough password" }));
            Assert.Equal("DemoUser", (await app.Accounts.LinkSingleSignOnAsync("s", person.Email, true, "X", UserRole.Admin, "fi", signIn: true)).Outcome.ToString());
        }
        await Organisation.AddDemoAsync(app, "en");
        await using (var db = await app.DbAsync())
        {
            Assert.Equal(count, await DemoData.CountAsync(db, default));
            Assert.Equal(6, await db.Invoices.CountAsync(i => i.Number!.StartsWith("DEMO-")));
            await DemoData.RemoveAsync(db, default);
            Assert.Equal(0, await DemoData.CountAsync(db, default));
        }
        Assert.Equal(before, (await Organisation.ExportAsync(app)).ToJsonString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    [InlineData(18)]
    [InlineData(48)]
    [InlineData(326)]
    public async Task The_set_fits_every_day_and_is_never_from_the_future(int days)
    {
        app.Time.Now = StartTime.AddDays(days).Date.AddMinutes(1).AddHours(-2);
        await Organisation.AddDemoAsync(app);
        await using var db = await app.DbAsync();
        var now = app.Time.Now.UtcDateTime;
        Assert.All(await db.AuditEntries.Where(a => a.IsDemo).ToListAsync(), e => Assert.True(e.Utc <= now));
        Assert.All(await db.Invoices.ToListAsync(), i => Assert.True(i.CreatedUtc <= now && (i.IssuedUtc is null || i.IssuedUtc <= now)));
        // The sums that are kept are those of the rows, the payments and the credit notes.
        foreach (var invoice in await InvoiceService.Whole(db.Invoices).ToListAsync())
        {
            Assert.Equal((invoice.NetTotal, invoice.VatTotal), (invoice.Vat.Sum(v => v.Net), invoice.Vat.Sum(v => v.Vat)));
            Assert.Equal(invoice.NetTotal, invoice.Rows.Sum(r => r.Amount));
            Assert.Equal(invoice.PaidTotal, invoice.Payments.Sum(p => p.Amount));
        }
    }
}

public sealed partial class SuiteExportTests : IAsyncLifetime
{
    private TestApp old = null!;
    private TestApp fresh = null!;

    public async ValueTask InitializeAsync()
    {
        (old, fresh) = (await CreateAsync(), await CreateAsync());
        await Organisation.FillAsync(old);
    }

    public async ValueTask DisposeAsync()
    {
        await old.DisposeAsync();
        await fresh.DisposeAsync();
    }

    [Fact]
    public async Task A_round_trip_gives_the_same_document_and_leaves_the_example_data_and_secrets_out()
    {
        var plain = (await Organisation.ExportAsync(old)).ToJsonString();
        await Organisation.AddDemoAsync(old);
        var document = await Organisation.ExportAsync(old);
        Assert.Equal(plain, document.ToJsonString());
        await using (var source = await old.DbAsync())
        {
            var hash = (await source.Users.SingleAsync(u => u.Name == "Leaver")).PasswordHash;
            Assert.True(hash.Length > 20 && !plain.Contains(JsonSerializer.Serialize(hash, SuiteExportData.Json), StringComparison.Ordinal));
        }
        Assert.DoesNotContain("demo.invalid", plain, StringComparison.Ordinal);

        // The person who imports is there already, with the address in another case in the document.
        await fresh.PersonAsync("Somebody");
        await fresh.PersonAsync("Eero", zone: "Europe/London");
        await Organisation.AddDemoAsync(fresh);
        document["users"]!.AsArray().Single(u => (string?)u!["name"] == "Eero")!["email"] = "EERO@Example.com";
        var outcome = await Organisation.ImportAsync(fresh, document);
        Assert.Equal((0, 1, 2), (outcome.Blocking.Count, outcome.UsersMatched, outcome.UsersCreated));

        var again = await Organisation.ExportAsync(fresh);
        // People have new numbers here, so the refs are compared by address.
        Assert.Equal(ByAddress(JsonNode.Parse(plain)!.AsObject()), ByAddress(again));
        await using var db = await fresh.DbAsync();
        Assert.Equal(0, await DemoData.CountAsync(db, default));
        Assert.Equal("export-1", (await db.Settings.SingleAsync()).LastImportId);
        Assert.All(await db.Users.Where(u => u.Name != "Eero" && u.Name != "Somebody").ToListAsync(), u => Assert.Equal((UserRole.Viewer, false, (string?)null), (u.Role, u.HasPassword, u.OidcSubject)));

        // The work goes on: the same sums, the next number, and the same PDF.
        var eero = Actor.For(await db.Users.SingleAsync(u => u.Name == "Eero"));
        var (before, after) = (await db.Invoices.OrderBy(i => i.Id).ToListAsync(), await (await old.DbAsync()).Invoices.Where(i => !i.IsDemo).OrderBy(i => i.Id).ToListAsync());
        Assert.Equal(after.Select(i => (i.Number, i.PaidTotal, i.CreditedTotal, i.Settlement, i.OpenAmount)), before.Select(i => (i.Number, i.PaidTotal, i.CreditedTotal, i.Settlement, i.OpenAmount)));
        Assert.Equal((await old.Invoices.PdfAsync(eero, before[0].Id)).Content, (await fresh.Invoices.PdfAsync(eero, before[0].Id)).Content);
        Assert.Equal("L-503", (await fresh.IssuedAsync(eero, 10m)).Number);
        await fresh.Invoices.AddPaymentAsync(eero, before[0].Id, Today, 1m, null);
        await fresh.Customers.SaveAsync(eero, new() { Name = "New" });
        // The imported invoice is locked, and its freed hours can be invoiced here.
        await RefusedAsync("invoice_locked", () => fresh.Invoices.SaveDraftAsync(eero, before[0].Id, before[0].Version, Form(1m)));
        var form = Form(1m);
        form.Rows[0].Hours = [new() { App = "timesheet", EntryId = "entry:a", EntryVersion = 3, Date = Today, Minutes = 450 }];
        await fresh.Invoices.SaveDraftAsync(eero, null, 0, form);
    }

    /// <summary>The document without what is this installation's own, and with each person's address in place of the ref.</summary>
    private static string ByAddress(JsonObject document)
    {
        var users = document["users"]!.AsArray().ToDictionary(u => (string)u!["ref"]!, u => (string)u!["email"]!);
        var people = users.Values.Where(e => e != "somebody@example.com").Order(StringComparer.Ordinal);
        var text = string.Join('\n', people) + document["data"]!.ToJsonString() + document["counts"]!.ToJsonString();
        return Ref().Replace(text, m => users[m.Value]);
    }

    [GeneratedRegex(@"(?<=["":,])u\d+\b")]
    private static partial Regex Ref();

    [Fact]
    public async Task An_app_with_records_of_its_own_refuses_the_import_and_keeps_them()
    {
        var eero = await fresh.PersonAsync("Eero");
        await fresh.Customers.SaveAsync(eero, new() { Name = "Mine" });
        await fresh.Invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        var outcome = await Organisation.ImportAsync(fresh, await Organisation.ExportAsync(old));
        Assert.Equal([("customers", 1), ("invoices", 1)], outcome.Blocking.Select(b => (b.Key, b.Value)));
        await using var db = await fresh.DbAsync();
        Assert.Equal((1, 1, 1), (await db.Users.CountAsync(), await db.Customers.CountAsync(), await db.Invoices.CountAsync()));
    }

    [Fact]
    public async Task A_document_that_is_not_valid_is_refused_before_anything_is_written()
    {
        var valid = await Organisation.ExportAsync(old);
        // The invoices are: an issued one with payments and a credit, its credit note, a draft and another issued one.
        (string Path, string Value, string Problem)[] broken =
        [
            ("data.settings.timeZone", "\"Nowhere\"", "settings"),
            ("data.settings.nextNumber", "504", "gap"),
            ("data.settings.seller.iban", "\"FI2112345600000786\"", "iban"),
            ("data.settings.seller", "null", "seller"),
            ("data.vatRates.0.rate", "101", "vatRates"),
            ("data.customers.0.source.url", "\"javascript:alert(1)\"", "source"),
            ("data.customers.1.id", "1", "customers"),
            ("data.customers.0.name", "\"\"", "name"),
            ("data.invoices.0", "null", "null"),
            ("data.invoices.0.rows.0", "null", "null"),
            ("data.invoices.0.customerId", "77", "customerId"),
            ("data.invoices.0.issuedBy", "\"nobody\"", "issuedBy"),
            ("data.invoices.0.net", "1", "totals"),
            ("data.invoices.0.sequence", "499", "gap"),
            ("data.invoices.0.number", "\"L-502\"", "same number"),
            ("data.invoices.0.pdf", "null", "missing"),
            ("data.invoices.0.pdf.content", "\"AAAA\"", "sha256"),
            ("data.invoices.0.currency", "\"SEK\"", "detail"),
            ("data.invoices.0.status", "\"paid\"", "status"),
            ("data.invoices.0.payments.0.amount", "0", "payment"),
            ("data.invoices.0.rows.1.id", "1", "row"),
            ("data.invoices.0.rows.0.vatRate", "-1", "row"),
            ("data.invoices.1.credits", "99", "credits"),
            ("data.invoices.1.rows.0.creditsRowId", "99", "credits"),
            ("data.invoices.2.number", "\"L-503\"", "draft"),
            ("data.invoices.2.rows.0.vatKind", "7", "vatKind"),
            ("data.invoices.2.requests.0.user", "\"nobody\"", "request"),
            ("data.audit.0.action", "\"<b>\"", "audit"),
            ("users.0.email", "\"not an address\"", "email"),
            ("users.1.ref", "\"u2\"", "ref"),
        ];
        foreach (var (path, value, problem) in broken)
        {
            var document = valid.DeepClone().AsObject();
            JsonNode at = document;
            var keys = path.Split('.');
            foreach (var key in keys[..^1])
            {
                at = int.TryParse(key, out var index) ? at[index]! : at[key]!;
            }
            if (int.TryParse(keys[^1], out var last))
            {
                at[last] = JsonNode.Parse(value);
            }
            else
            {
                at[keys[^1]] = JsonNode.Parse(value);
            }
            var refused = await Record.ExceptionAsync(() => Organisation.ImportAsync(fresh, document));
            Assert.True(refused is InvalidDocumentException or JsonException && refused.Message.Contains(problem, StringComparison.OrdinalIgnoreCase), $"{path} = {value}: {refused?.Message ?? "accepted"}");
        }
        await using var db = await fresh.DbAsync();
        Assert.False(await db.Users.AnyAsync());
    }

    [Fact]
    public async Task A_text_that_is_too_long_for_its_column_is_refused_and_everything_stays_as_it_was()
    {
        var document = await Organisation.ExportAsync(old);
        document["data"]!["invoices"]![3]!["rows"]![0]!["name"] = new string('a', InvoiceRow.NameMaxLength + 1);
        Assert.Contains("Name", (await Assert.ThrowsAsync<InvalidDocumentException>(() => Organisation.ImportAsync(fresh, document))).Message, StringComparison.Ordinal);
        await using var db = await fresh.DbAsync();
        Assert.Equal((0, 0, 0, 5), (await db.Users.CountAsync(), await db.Customers.CountAsync(), await db.Invoices.CountAsync(), await db.VatRates.CountAsync()));
    }

    [Theory]
    [InlineData("https://a.example/x/1", "https://long.example/1")]
    [InlineData("https://a.example/y", "https://b.example/y")]
    [InlineData("https://other.example/x", "https://other.example/x")]
    [InlineData(null, null)]
    public void The_longest_beginning_of_an_address_is_rewritten(string? url, string? expected) =>
        Assert.Equal(expected, SuiteData.Rewrite(url, [("https://a.example/x", "https://long.example"), ("https://a.example", "https://b.example")]));
}

public sealed class SuiteDataEndpointTests
{
    private static async Task<HttpResponseMessage> SendAsync(WebApp app, HttpMethod method, string url, string? token, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        request.Content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await app.Client().SendAsync(request);
    }

    [Fact]
    public async Task The_suites_administrator_moves_the_data_to_an_empty_installation()
    {
        using var provider = new FakeOidcProvider();
        await using var app = await WebApp.StartAsync(provider, FakeOidcProvider.Settings(localLogin: false));
        string Token(string role) => provider.Sign(FakeOidcProvider.Person("sub-" + role, role + "@example.com", role));
        foreach (var (method, url) in new[] { ("POST", SuiteData.DemoPath), ("DELETE", SuiteData.DemoPath), ("GET", SuiteData.ExportPath), ("GET", SuiteData.ImportPath), ("POST", SuiteData.ImportPath) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(app, new(method), url, null)).StatusCode);
            var refused = await SendAsync(app, new(method), url, Token("editor"));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            await SingleSignOnTests.ProblemAsync(refused, "forbidden");
        }

        async Task<JsonNode> JsonAsync(HttpMethod method, string url, string role = "admin", JsonNode? body = null, int status = 200)
        {
            var response = await SendAsync(app, method, url, Token(role), body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True((int)response.StatusCode == status, $"{method} {url}: {(int)response.StatusCode} {text}");
            Assert.True(response.Headers.CacheControl!.NoStore);
            return JsonNode.Parse(text)!;
        }

        Assert.Equal("""{"present":false,"items":0}""", (await JsonAsync(HttpMethod.Get, SuiteData.DemoPath, "viewer"))["demo"]!.ToJsonString());
        Assert.True((int)(await JsonAsync(HttpMethod.Post, SuiteData.DemoPath + "?tz=Europe/Helsinki"))["demo"]!["items"]! == 11);
        await JsonAsync(HttpMethod.Post, SuiteData.DemoPath + "?tz=Nowhere", status: 400);
        var status = await JsonAsync(HttpMethod.Get, SuiteData.ImportPath);
        Assert.Equal("""{"contract":1,"app":"invoicing","empty":true,"blocking":{},"demo":true,"accepts":[{"format":"invoicing-suite-export","formatVersions":[1]}],"importedFrom":null}""", status.ToJsonString());

        await using var old = await TestApp.CreateAsync();
        await Organisation.FillAsync(old);
        var body = new JsonObject
        {
            ["contract"] = 1,
            ["exportId"] = "3f0c6b9e",
            ["document"] = await Organisation.ExportAsync(old),
            ["urlRewrites"] = new JsonArray([.. new[] { "customers", "projects", "quotes" }.Select(h => new JsonObject { ["from"] = $"https://{h}.old.example", ["to"] = $"https://{h}.new.example" })]),
        };
        body["document"]!["formatVersion"] = 2;
        Assert.Equal("unsupported_format", (string?)(await JsonAsync(HttpMethod.Post, SuiteData.ImportPath, body: body, status: 400))["error"]);
        body["document"]!["formatVersion"] = 1;
        body["contract"] = 2;
        Assert.Equal("invalid_document", (string?)(await JsonAsync(HttpMethod.Post, SuiteData.ImportPath, body: body, status: 400))["error"]);
        body["contract"] = 1;
        body["document"]!["data"]!["invoices"]![0]!["createdBy"] = "nobody";
        var invalid = await JsonAsync(HttpMethod.Post, SuiteData.ImportPath, body: body, status: 400);
        Assert.Contains("unknown", (string?)invalid["detail"], StringComparison.Ordinal);
        Assert.True((int)(await JsonAsync(HttpMethod.Get, SuiteData.DemoPath))["demo"]!["items"]! == 11);

        body["document"] = await Organisation.ExportAsync(old);
        var imported = await JsonAsync(HttpMethod.Post, SuiteData.ImportPath, body: body);
        Assert.Equal("""{"customers":2,"invoices":4,"payments":2}""", imported["imported"]!.ToJsonString());
        Assert.Equal("""{"matched":0,"created":3}""", imported["users"]!.ToJsonString());
        status = await JsonAsync(HttpMethod.Get, SuiteData.ImportPath);
        Assert.Equal((false, false, "3f0c6b9e"), ((bool)status["empty"]!, (bool)status["demo"]!, (string?)status["importedFrom"]));
        Assert.Equal(4, (int)(await JsonAsync(HttpMethod.Post, SuiteData.ImportPath, body: body, status: 409))["blocking"]!["invoices"]!);

        var export = await JsonAsync(HttpMethod.Get, SuiteData.ExportPath);
        Assert.Equal("https://customers.new.example/customers/12", (string?)export["data"]!["customers"]![0]!["source"]!["url"]);
        Assert.Equal(["https://projects.new.example/projects/5", "https://customers.new.example/customers/12"], new[] { "project", "buyerSource" }.Select(f => (string?)export["data"]!["invoices"]![0]![f]!["url"]));
        Assert.Equal("https://quotes.new.example/quotes/42", (string?)export["data"]!["invoices"]![2]!["source"]!["url"]);
        await using var db = await app.DbAsync();
        Assert.Equal(["suite.demo_added", "suite.imported", "suite.exported"], await db.AuditEntries.Where(a => a.Action.StartsWith("suite.")).OrderBy(a => a.Id).Select(a => a.Action).ToListAsync());
        // The sign-ins here come after the imported trail and are kept.
        Assert.Equal(3, await db.AuditEntries.CountAsync(a => a.Action == "user.sso"));
    }

    [Theory]
    [InlineData(120, HttpStatusCode.BadRequest, "invalid_document")]
    [InlineData(129, HttpStatusCode.RequestEntityTooLarge, "too_large")]
    public async Task An_import_may_be_larger_than_other_requests_but_not_without_limit(int megabytes, HttpStatusCode status, string error)
    {
        using var provider = new FakeOidcProvider();
        await using var app = await WebApp.StartAsync(provider, FakeOidcProvider.Settings(localLogin: false));
        // The in-memory server has no limits, so this needs the real one.
        app.UseKestrel(0);
        app.StartServer();
        // By default the client waits only a second for the server's permission and then sends the body anyway.
        using var client = new HttpClient(new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(app.ClientOptions.BaseAddress, SuiteData.ImportPath));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.Sign(FakeOidcProvider.Person("sub-admin", "admin@example.com", "admin")));
        request.Headers.ExpectContinue = true;
        var body = new byte[megabytes * 1024 * 1024];
        Array.Fill(body, (byte)' ');
        (body[^2], body[^1]) = ((byte)'{', (byte)'}');
        request.Content = new ByteArrayContent(body);
        var response = await client.SendAsync(request);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(error, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]);
    }
}
