using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

/// <summary>The drafts that other apps send, and what the other apps read about invoices, on Wednesday 10 February 2027.</summary>
public sealed class SuiteInvoiceTests : IAsyncLifetime
{
    private const string Quote = """
        {
          "title": "Club room renovation",
          "reference": "Q-2026-0042",
          "customer": { "app": "customer-management", "id": "customer:12", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8", "contactPerson": "Anna Laine", "email": "anna.laine@example.com", "phone": "040 123 4567", "address": "Koivukuja 3\n00100 Helsinki", "billingAddress": "" },
          "currency": "EUR",
          "pricesIncludeVat": false,
          "rows": [
            { "id": "row:7", "name": "Painting", "description": "Two coats", "quantity": "24", "unit": "h", "unitPrice": "62.00", "discountPercent": "0", "vatRate": "25.5" },
            { "id": "row:8", "name": "Paint", "quantity": "1", "unitPrice": "100", "vatRate": null }
          ],
          "project": { "app": "project-management", "id": "project:5", "title": "Club room renovation" },
          "source": { "app": "quotation-calculator", "id": "quote:42", "title": "Q-2026-0042 Club room renovation", "url": "https://quotes.example.com/quotes/42" }
        }
        """;

    private readonly FakeOidcProvider provider = new();
    private WebApp app = null!;
    private Actor eero = null!;

    private InvoiceService Invoices => app.Services.GetRequiredService<InvoiceService>();

    public async ValueTask InitializeAsync()
    {
        app = await WebApp.StartAsync(provider, FakeOidcProvider.Settings(localLogin: false));
        await using (var db = await app.DbAsync())
        {
            await SellerAsync(db);
        }
        eero = Actor.For(await app.UserAsync("Eero"));
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        provider.Dispose();
    }

    private string Token(string role) => provider.Sign(FakeOidcProvider.Person("sub-" + role, role + "@example.com", role));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? role, HttpContent? body = null, string? key = null, string language = "en")
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative)) { Content = body };
        request.Headers.Authorization = role is null ? null : new AuthenticationHeaderValue("Bearer", Token(role));
        request.Headers.TryAddWithoutValidation("Accept-Language", language);
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }
        return await app.Client().SendAsync(request);
    }

    private async Task<(HttpResponseMessage Response, JsonNode Body)> PostAsync(JsonNode draft, string role = "editor", string? key = null)
    {
        var response = await SendAsync(HttpMethod.Post, InvoiceDrafts.Path, role, new StringContent(draft.ToJsonString(), Encoding.UTF8, "application/json"), key);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return (response, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    private async Task<string> GetAsync(string url, string role = "viewer", string language = "en")
    {
        var response = await SendAsync(HttpMethod.Get, url, role, language: language);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode} {text}");
        Assert.True(response.Headers.CacheControl!.NoStore);
        // As text without escapes, so that the expected answers can be read.
        return JsonNode.Parse(text)!.ToJsonString(SuiteExportData.Json);
    }

    private static JsonNode Draft(Action<JsonNode>? change = null)
    {
        var draft = JsonNode.Parse(Quote)!;
        change?.Invoke(draft);
        return draft;
    }

    [Fact]
    public async Task Every_endpoint_is_open_only_to_its_roles()
    {
        (string Method, string Url, int Viewer, int Editor, int Admin)[] table =
        [
            ("GET", "/api/suite/summary", 200, 200, 200),
            ("GET", "/api/suite/feed?date=2027-02-10", 200, 200, 200),
            ("GET", "/api/suite/agenda?from=2027-02-10&to=2027-02-11", 200, 200, 200),
            ("GET", "/api/suite/notifications", 200, 200, 200),
            ("GET", "/api/suite/project-invoices?ids=project:5", 200, 200, 200),
            ("GET", "/api/suite/customer-records?customer=customer:12&refs=invoicing/customer:1", 200, 200, 200),
            ("GET", "/api/suite/cashflow?from=2027-02-01&to=2027-02-28", 200, 200, 200),
            ("GET", "/api/suite/recorded-payments?from=2027-02-01&to=2027-02-28", 200, 200, 200),
            ("GET", "/api/suite/invoiced-time?from=2027-02-01&to=2027-02-28", 200, 200, 200),
            ("GET", "/api/suite/source-invoices?app=contract-reminder&id=contract:17", 200, 200, 200),
            // An empty body is refused only after the role.
            ("POST", "/api/suite/invoice-drafts", 403, 400, 400),
            ("GET", "/api/suite/demo", 200, 200, 200),
            ("POST", "/api/suite/demo", 403, 403, 200),
            ("DELETE", "/api/suite/demo", 403, 403, 200),
            ("PUT", "/api/suite/demo/links", 403, 403, 400),
            ("GET", "/api/suite/export", 403, 403, 200),
            ("GET", "/api/suite/import", 403, 403, 200),
            ("POST", "/api/suite/import", 403, 403, 400),
        ];
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/suite/", StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.RoutePattern.RawText}"));
        Assert.Equal(routes.Order(StringComparer.Ordinal), table.Select(t => $"{t.Method} {t.Url.Split('?')[0]}").Order(StringComparer.Ordinal));

        foreach (var (method, url, viewer, editor, admin) in table)
        {
            foreach (var (role, expected) in new[] { (null, 401), ("guest", 403), ("viewer", viewer), ("editor", editor), ("admin", admin) })
            {
                var answer = await SendAsync(new(method), url, role, method == "POST" ? new StringContent("", Encoding.UTF8, "application/json") : null);
                Assert.Equal((method, url, role, expected), (method, url, role, (int)answer.StatusCode));
            }
        }
    }

    [Fact]
    public async Task A_draft_has_the_details_and_the_references_of_the_request()
    {
        var (response, body) = await PostAsync(Draft(), key: "quotation-calculator:quote:42:invoice:1");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("""{"contract":1,"app":"invoicing","draft":{"id":"invoice:1","title":"Club room renovation","status":"draft","url":"http://invoicing.example.test/invoices/1"}}""", body.ToJsonString());

        var (invoice, _, _, _) = await Invoices.GetAsync(eero, 1);
        Assert.Equal((InvoiceStatus.Draft, null, "Q-2026-0042", 1588m), (invoice.Status, invoice.Number, invoice.Reference, invoice.NetTotal));
        Assert.Equal(("quotation-calculator", "quote:42", "https://quotes.example.com/quotes/42"), (invoice.Source.App, invoice.Source.Id, invoice.Source.Url));
        Assert.Equal(("project-management", "project:5", "Club room renovation"), (invoice.Project.App, invoice.Project.Id, invoice.Project.Title));
        Assert.Equal(("Asunto Oy Koivurinne", "Koivukuja 3\n00100 Helsinki", null, "customer:12"), (invoice.Buyer.Name, invoice.Buyer.Address, invoice.Buyer.BillingAddress, invoice.BuyerSource.Id));
        Assert.Equal([("row:7", 24m, "h", 62m, 25.5m), ("row:8", 1m, null, 100m, null)], invoice.Rows.OrderBy(r => r.Position).Select(r => (r.SourceRowId, r.Quantity, r.Unit, r.UnitPrice, r.VatRate)));
        // The rate that the sender did not know stops the issuing until a person gives it.
        Assert.Equal(["issue_vat_missing"], await Invoices.ProblemsAsync(invoice));

        // The customer is added once. A known one keeps its own details, and gives its term of payment.
        await using (var db = await app.DbAsync())
        {
            var customer = await db.Customers.SingleAsync();
            Assert.Equal(("customer-management", "customer:12", "1234567-8"), (customer.Source.App, customer.Source.Id, customer.BusinessId));
            (customer.Name, customer.PaymentTermDays, customer.VatId) = ("Own name", 30, "FI12345678");
            await db.SaveChangesAsync();
        }
        foreach (var (change, name) in new (Action<JsonNode>, string)[]
        {
            (d => d["customer"]!["name"] = "By id", "By id"),
            (d => (d["customer"]!["app"], d["customer"]!["id"], d["customer"]!["businessId"], d["customer"]!["name"]) = (null, null, "1234567 - 8", "By business ID"), "By business ID"),
        })
        {
            var (_, made) = await PostAsync(Draft(d =>
            {
                change(d);
                d["repeat"] = true;
            }));
            var again = (await Invoices.GetAsync(eero, int.Parse(((string)made["draft"]!["id"]!).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture))).Invoice;
            Assert.Equal((name, 30, "FI12345678"), (again.Buyer.Name, again.PaymentTermDays, again.Buyer.VatId));
        }
        await using var after = await app.DbAsync();
        Assert.Equal("Own name", (await after.Customers.SingleAsync()).Name);
        Assert.Equal(3, await after.AuditEntries.CountAsync(a => a.Action == "invoice.received"));
    }

    [Fact]
    public async Task The_same_request_makes_one_draft_and_the_same_rows_are_invoiced_once()
    {
        const string key = "quotation-calculator:quote:42:invoice:1";
        // At the same moment too.
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostAsync(Draft(), key: key)));
        Assert.Single(answers, a => a.Response.StatusCode == HttpStatusCode.Created);
        foreach (var (response, body) in answers.Where(a => a.Response.StatusCode != HttpStatusCode.Created))
        {
            Assert.Equal((HttpStatusCode.OK, "true"), (response.StatusCode, response.Headers.GetValues("Idempotent-Replayed").Single()));
            Assert.Equal("invoice:1", (string?)body["draft"]!["id"]);
        }
        // Another request with the same key is a mistake, and another person's key is their own.
        var (reused, error) = await PostAsync(Draft(d => d["title"] = "Another"), key: key);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "idempotency_key_reused"), (reused.StatusCode, (string?)error["error"]));
        foreach (var (role, own) in new (string, string?)[] { ("admin", key), ("editor", null), ("editor", "another-key") })
        {
            var (refused, taken) = await PostAsync(Draft(), role, own);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("already_invoiced", (string?)taken["error"]);
            Assert.False(string.IsNullOrEmpty((string?)taken["message"]));
            Assert.Equal("""["row:7","row:8"]""", taken["rows"]!.ToJsonString());
            Assert.Equal("""[{"id":"invoice:1","title":"Club room renovation","status":"draft","url":"http://invoicing.example.test/invoices/1"}]""", taken["existing"]!.ToJsonString());
        }
        // The rest of the rows, the same row ids of another record, and an explicit choice are all fine.
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Draft(d => (d["rows"]![0]!["id"], d["rows"]![1]!["id"]) = ("row:9", "row:10")))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Draft(d => d["source"]!["id"] = "quote:43"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Draft(d => d["repeat"] = true))).Response.StatusCode);
        await using var db = await app.DbAsync();
        Assert.Equal(4, await db.Invoices.CountAsync());
        Assert.Contains(" repeat", (await db.AuditEntries.Where(a => a.Action == "invoice.received").OrderBy(a => a.Id).LastAsync()).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_row_is_free_again_when_its_draft_is_deleted_or_it_has_been_credited_in_full()
    {
        var priced = Draft(d => d["rows"]![1]!["vatRate"] = "25.5");
        await PostAsync(priced.DeepClone());
        await Invoices.DeleteDraftAsync(eero, 1, 1);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(priced.DeepClone())).Response.StatusCode);
        await Invoices.IssueAsync(eero, 2, 1);
        var rows = (await Invoices.GetAsync(eero, 2)).Invoice.Rows.OrderBy(r => r.Position).ToList();
        await Invoices.CreditAsync(eero, 2, [new(rows[0].Id, 1488m), new(rows[1].Id, 99m)], "Mistake", false);
        var (_, taken) = await PostAsync(priced.DeepClone());
        Assert.Equal("""["row:8"]""", taken["rows"]!.ToJsonString());
        Assert.Equal(("invoice:2", "1001 Club room renovation", "issued"), ((string?)taken["existing"]![0]!["id"], (string?)taken["existing"]![0]!["title"], (string?)taken["existing"]![0]!["status"]));
        await Invoices.CreditAsync(eero, 2, [new(rows[1].Id, 1m)], "Mistake", false);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(priced.DeepClone())).Response.StatusCode);
    }

    /// <summary>A draft of two months of a contract, 1000.00 and 200.10 without VAT, whose rows have the ids of its payments.</summary>
    private static JsonNode Contract(Action<JsonNode>? change = null) => Draft(d =>
    {
        d["source"] = new JsonObject { ["app"] = "contract-reminder", ["id"] = "contract:17", ["title"] = "Maintenance", ["url"] = "https://contracts.example.com/contracts/17" };
        foreach (var (row, id, price) in new[] { (d["rows"]![0]!, "contract:17:2027-02-01", "1000.00"), (d["rows"]![1]!, "contract:17:2027-03-01", "200.10") })
        {
            (row["id"], row["quantity"], row["unitPrice"], row["discountPercent"], row["vatRate"]) = (id, "1", price, "0", "25.5");
        }
        change?.Invoke(d);
    });

    private async Task<string> SourceAsync(string id = "contract:17", string app = "contract-reminder", string language = "en") =>
        JsonNode.Parse(await GetAsync($"/api/suite/source-invoices?app={app}&id={id}", language: language))!["items"]!.ToJsonString();

    [Fact]
    public async Task The_invoices_of_a_contract_tell_which_months_are_on_them()
    {
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","more":false,"items":[]}""", await GetAsync("/api/suite/source-invoices?app=contract-reminder&id=contract:17"));
        await PostAsync(Contract());
        const string drafts = """[{"row":"contract:17:2027-02-01","status":"draft","invoice":{"id":"invoice:1","title":"Club room renovation","url":"http://invoicing.example.test/invoices/1"}},{"row":"contract:17:2027-03-01","status":"draft","invoice":{"id":"invoice:1","title":"Club room renovation","url":"http://invoicing.example.test/invoices/1"}}]""";
        Assert.Equal(drafts, await SourceAsync());
        // Only the record that was asked about.
        Assert.Equal(("[]", "[]", "[]"), (await SourceAsync("contract:1"), await SourceAsync("contract:170"), await SourceAsync(app: "quotation-calculator")));
        // A deleted draft frees the months, and so does a credit of the whole row.
        await Invoices.DeleteDraftAsync(eero, 1, 1);
        Assert.Equal("[]", await SourceAsync());
        await PostAsync(Contract());
        await Invoices.IssueAsync(eero, 2, 1);
        Assert.Contains("\"status\":\"issued\",\"invoice\":{\"id\":\"invoice:2\",\"title\":\"1001 Club room renovation\"", await SourceAsync(), StringComparison.Ordinal);
        var rows = (await Invoices.GetAsync(eero, 2)).Invoice.Rows.OrderBy(r => r.Position).ToList();
        await Invoices.CreditAsync(eero, 2, [new(rows[0].Id, 1000m), new(rows[1].Id, 0.10m)], "Mistake", false);
        var left = JsonNode.Parse(await SourceAsync())!.AsArray();
        Assert.Equal("contract:17:2027-03-01", (string?)Assert.Single(left)!["row"]);
        foreach (var query in new[] { "", "?app=contract-reminder", "?id=contract:17", "?app=Contract&id=contract:17", "?app=contract-reminder&id=a%20b" })
        {
            Assert.Equal((query, HttpStatusCode.BadRequest), (query, (await SendAsync(HttpMethod.Get, "/api/suite/source-invoices" + query, "viewer")).StatusCode));
        }
    }

    [Fact]
    public async Task The_forecast_tells_which_month_of_a_contract_an_invoice_is_for()
    {
        async Task<List<string>> CoversAsync() => [.. JsonNode.Parse(await GetAsync("/api/suite/cashflow?from=2027-02-01&to=2027-03-31"))!["covers"]!.AsArray()
            .Select(c => $"{c!["source"]} {c["item"]} {c["amount"]}")];
        // Rounding each month alone would give 251.13 for the second one, and the invoice has the same total.
        await PostAsync(Contract());
        await Invoices.IssueAsync(eero, 1, 1);
        var invoice = (await Invoices.GetAsync(eero, 1)).Invoice;
        var covers = await CoversAsync();
        Assert.Equal(["contract:17 contract:17:2027-02-01 1255.00", "contract:17 contract:17:2027-03-01 251.13"], covers);
        Assert.Equal(1255.00m + 251.13m, invoice.GrossTotal);
        // A credited month leaves its own cover only.
        var rows = invoice.Rows.OrderBy(r => r.Position).ToList();
        await Invoices.CreditAsync(eero, 1, [new(rows[1].Id, 200.10m)], "Mistake", false);
        Assert.Equal(["contract:17 contract:17:2027-02-01 1255.00"], await CoversAsync());

        // A payment that comes only once has the id of the contract itself. The row of a quotation is not a payment.
        await PostAsync(Contract(d =>
        {
            d["source"]!["id"] = "contract:18";
            d["rows"]!.AsArray().RemoveAt(1);
            d["rows"]![0]!["id"] = "contract:18";
        }));
        await Invoices.IssueAsync(eero, 3, 1);
        await IssuedAsync();
        Assert.Equal(["contract:17 contract:17:2027-02-01 1255.00", "contract:18 contract:18 1255.00", "quote:42  1992.94"], await CoversAsync());
    }

    [Fact]
    public async Task Everything_that_is_wrong_in_a_request_is_told_by_its_path()
    {
        (Action<JsonNode> Break, string Path)[] cases =
        [
            (d => d["customer"] = null, "customer"),
            (d => d["customer"]!["name"] = " ", "customer.name"),
            (d => d["customer"]!["name"] = new string('a', 201), "customer.name"),
            (d => d["customer"]!["app"] = "Bad App", "customer.id"),
            (d => d["customer"]!["email"] = 7, "customer.email"),
            (d => d["currency"] = null, "currency"),
            (d => d["currency"] = "SEK", "currency"),
            (d => d["title"] = new string('a', 201), "title"),
            (d => d["reference"] = new string('a', 101), "reference"),
            (d => d["pricesIncludeVat"] = "yes", "pricesIncludeVat"),
            (d => d["repeat"] = 1, "repeat"),
            (d => d["rows"] = new JsonArray(), "rows"),
            (d => d["rows"] = new JsonArray([.. Enumerable.Range(0, 201).Select(i => d["rows"]![0]!.DeepClone())]), "rows"),
            (d => d["rows"]![0] = 7, "rows[0]"),
            (d => d["rows"]![1]!["id"] = "row:7", "rows[1].id"),
            (d => d["rows"]![1]!["id"] = null, "rows[1].id"),
            (d => d["rows"]![0]!["name"] = "", "rows[0].name"),
            (d => d["rows"]![0]!["description"] = new string('a', 2001), "rows[0].description"),
            (d => d["rows"]![0]!["unit"] = new string('a', 31), "rows[0].unit"),
            (d => d["rows"]![0]!["quantity"] = 24, "rows[0].quantity"),
            (d => d["rows"]![0]!["quantity"] = null, "rows[0].quantity"),
            (d => d["rows"]![0]!["unitPrice"] = "62,00", "rows[0].unitPrice"),
            (d => d["rows"]![0]!["unitPrice"] = "1.00001", "rows[0].unitPrice"),
            (d => (d["rows"]![0]!["unitPrice"], d["rows"]![0]!["quantity"]) = ("999999999", "999999999"), "rows[0].unitPrice"),
            (d => d["rows"]![0]!["discountPercent"] = "101", "rows[0].discountPercent"),
            (d => d["rows"]![0]!["vatRate"] = "-1", "rows[0].vatRate"),
            (d => d["project"]!["id"] = "project 5", "project.id"),
            (d => d["source"] = null, "source"),
            (d => d["source"]!["url"] = null, "source.url"),
            (d => d["source"]!["url"] = "javascript:alert(1)", "source.url"),
            (d => d["source"]!["title"] = "", "source.title"),
        ];
        foreach (var (change, path) in cases)
        {
            var (response, body) = await PostAsync(Draft(change));
            Assert.Equal((path, HttpStatusCode.BadRequest, "validation"), (path, response.StatusCode, (string?)body["error"]));
            Assert.Contains(path, body["issues"]!.AsArray().Select(i => (string?)i!["path"]));
            Assert.All(body["issues"]!.AsArray(), i => Assert.False(string.IsNullOrEmpty((string?)i!["message"])));
        }
        var (_, badKey) = await PostAsync(Draft(), key: "not a key");
        Assert.Equal("Idempotency-Key", (string?)badKey["issues"]![0]!["path"]);
        foreach (var text in new[] { "", "{", "[]", "null" })
        {
            var refused = await SendAsync(HttpMethod.Post, InvoiceDrafts.Path, "editor", new StringContent(text, Encoding.UTF8, "application/json"));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_json"), (refused.StatusCode, (string?)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["error"]));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, InvoiceDrafts.Path, "editor", new StringContent(Quote, Encoding.UTF8, "text/plain"))).StatusCode);
        await using var db = await app.DbAsync();
        Assert.Equal((0, 0), (await db.Invoices.CountAsync(), await db.Customers.CountAsync()));
    }

    /// <summary>An issued invoice of the quotation, with VAT 1867.44 + 125.50 of rows from it.</summary>
    private async Task<Invoice> IssuedAsync(string quote = "quote:42", string app = "quotation-calculator")
    {
        var (_, body) = await PostAsync(Draft(d =>
        {
            (d["source"]!["id"], d["source"]!["app"]) = (quote, app);
            d["rows"]![1]!["vatRate"] = "25.5";
        }));
        var id = int.Parse(((string)body["draft"]!["id"]!).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        await Invoices.IssueAsync(eero, id, 1);
        return (await Invoices.GetAsync(eero, id)).Invoice;
    }

    [Fact]
    public async Task The_invoices_of_a_project_have_exactly_the_fields_of_the_contract()
    {
        var first = await IssuedAsync();
        await PostAsync(Draft(d => d["repeat"] = true));
        await Invoices.AddPaymentAsync(eero, first.Id, Today, 93.94m, null);
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","currency":"EUR","items":[{"project":"project:5","count":1,"invoiced":"1588.00","outstanding":"1899.00","drafts":1},{"project":"project:6","count":0,"invoiced":"0.00","outstanding":"0.00","drafts":0}]}""",
            await GetAsync("/api/suite/project-invoices?ids=project:5,project:6"));

        // A credit note is taken off, and what has been paid too much is not outstanding below zero.
        await Invoices.CreditAsync(eero, first.Id, [new(first.Rows[0].Id, 1488m)], "Mistake", false);
        await Invoices.AddPaymentAsync(eero, first.Id, Today, 31.56m, null);
        await Invoices.CreditAsync(eero, first.Id, [new(first.Rows[1].Id, 50m)], "Mistake", false);
        Assert.Contains("""{"project":"project:5","count":1,"invoiced":"50.00","outstanding":"0.00","drafts":1}""", await GetAsync("/api/suite/project-invoices?ids=project:5"), StringComparison.Ordinal);
        Assert.Contains("\"name\":\"Laskutus\"", await GetAsync("/api/suite/project-invoices?ids=project:5", language: "fi"), StringComparison.Ordinal);

        // The same id of another app is another project, and example data is of no real one.
        await PostAsync(Draft(d => (d["project"]!["app"], d["project"]!["id"], d["repeat"]) = ("another-app", "project:6", true)));
        await SendAsync(HttpMethod.Post, "/api/suite/demo", "admin");
        Assert.Contains("""{"project":"project:6","count":0,""", await GetAsync("/api/suite/project-invoices?ids=project:6"), StringComparison.Ordinal);

        foreach (var ids in new[] { "", "?ids=", "?ids=a%20b", "?ids=project:5,", "?ids=" + string.Join(',', Enumerable.Range(1, 51).Select(i => $"project:{i}")) })
        {
            var refused = await SendAsync(HttpMethod.Get, "/api/suite/project-invoices" + ids, "viewer");
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            await SingleSignOnTests.ProblemAsync(refused, "validation");
        }
    }

    private async Task<JsonNode> DemoAsync(HttpMethod method, JsonNode? links = null, string language = "en", HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var body = links is null ? null : new StringContent(links.ToJsonString(), Encoding.UTF8, "application/json");
        var answer = await SendAsync(method, links is null ? SuiteData.DemoPath : SuiteData.DemoLinksPath, "admin", body, language: language);
        Assert.Equal(expected, answer.StatusCode);
        return JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
    }

    [Theory]
    [InlineData("en", "Example Ltd", "Koivurinne Housing Company", "Club room renovation")]
    [InlineData("fi", "Esimerkki Oy", "Asunto Oy Koivurinne", "Kerhohuoneen remontti")]
    public async Task The_example_data_is_linked_to_that_of_the_other_apps(string language, string seller, string housing, string work)
    {
        // The organisation's own records of the same names are left alone.
        var form = Form(10m);
        (form.Title, form.Buyer.Name) = (work + (language == "fi" ? ", 1. osa" : ", first part"), housing);
        var real = await Invoices.SaveDraftAsync(eero, null, 0, form);
        Assert.Null((await DemoAsync(HttpMethod.Get))["demo"]!["records"]);

        var added = (await DemoAsync(HttpMethod.Post, language: language))["demo"]!;
        var page = (string)added["records"]!["invoice-clubroom"]!;
        Assert.StartsWith("http://invoicing.example.test/invoices/", page, StringComparison.Ordinal);
        var id = int.Parse(page.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(added.ToJsonString(), (await DemoAsync(HttpMethod.Get))["demo"]!.ToJsonString());

        // The materials of the accepted quotation, which is 4510.80 altogether, to the customer that every app has.
        var draft = (await Invoices.GetAsync(eero, id)).Invoice;
        Assert.Equal((InvoiceStatus.Draft, 1806.80m, housing, "0000001-9"), (draft.Status, draft.NetTotal, draft.Buyer.Name, draft.Buyer.BusinessId));
        Assert.Equal((false, false, false), (draft.Source.IsSet, draft.Project.IsSet, draft.BuyerSource.IsSet));
        await using (var db = await app.DbAsync())
        {
            Assert.All(await db.Invoices.Where(i => i.IsDemo && i.Status == InvoiceStatus.Issued).ToListAsync(), i => Assert.Equal((seller, "1234567-8"), (i.Seller.Name, i.Seller.BusinessId)));
        }
        Assert.Contains($"\"id\":\"invoice:{id}\"", await GetAsync("/api/suite/customer-records?customer=customer:1&businessId=0000001-9"), StringComparison.Ordinal);

        var links = JsonNode.Parse("""
            {"links": {"customer-koivurinne": "https://customers.example.com/customers/1", "project-clubroom": "https://projects.example.com/projects/2",
              "quotation-clubroom": "https://quotes.example.com/quotes/4", "handover-evening": "https://handovers.example.com/handovers/5"}}
            """)!;
        // An address that does not tell which record it is of links nothing.
        await DemoAsync(HttpMethod.Put, JsonNode.Parse("""{"links": {"quotation-clubroom": "https://quotes.example.com/", "project-clubroom": "https://projects.example.com/projects"}}"""));
        draft = (await Invoices.GetAsync(eero, id)).Invoice;
        Assert.Equal((false, false), (draft.Source.IsSet, draft.Project.IsSet));
        // The same again changes nothing.
        foreach (var _ in new[] { 1, 2 })
        {
            Assert.Equal(added.ToJsonString(), (await DemoAsync(HttpMethod.Put, links))["demo"]!.ToJsonString());
            draft = (await Invoices.GetAsync(eero, id)).Invoice;
            Assert.Equal(("customer-management", "customer:1", housing, "https://customers.example.com/customers/1"), (draft.BuyerSource.App, draft.BuyerSource.Id, draft.BuyerSource.Title, draft.BuyerSource.Url));
            Assert.Equal(("project-management", "project:2", work, "https://projects.example.com/projects/2"), (draft.Project.App, draft.Project.Id, draft.Project.Title, draft.Project.Url));
            Assert.Equal(("quotation-calculator", "quote:4", work, "https://quotes.example.com/quotes/4"), (draft.Source.App, draft.Source.Id, draft.Source.Title, draft.Source.Url));
        }
        // Customer Management finds it also by its own id.
        Assert.Contains($"\"id\":\"invoice:{id}\"", await GetAsync("/api/suite/customer-records?customer=customer:1"), StringComparison.Ordinal);

        // The sale is in the forecast once: the draft is not in it, and the issued invoice covers its part of the quotation.
        var range = $"/api/suite/cashflow?from={Today:yyyy-MM-dd}&to={Today.AddDays(60):yyyy-MM-dd}";
        var forecast = JsonNode.Parse(await GetAsync(range))!;
        Assert.DoesNotContain(forecast["items"]!.AsArray(), i => (string)i!["id"]! == $"invoice:{id}");
        Assert.Empty(forecast["covers"]!.AsArray());
        await Invoices.IssueAsync(eero, id, draft.Version);
        forecast = JsonNode.Parse(await GetAsync(range))!;
        Assert.Equal("2267.53", (string?)forecast["items"]!.AsArray().Single(i => (string)i!["id"]! == $"invoice:{id}")!["amount"]);
        var cover = Assert.Single(forecast["covers"]!.AsArray())!;
        Assert.Equal(($"invoice:{id}", "quotation-calculator", "quote:4", "2267.53"), ((string)cover["by"]!, (string)cover["app"]!, (string)cover["source"]!, (string)cover["amount"]!));

        // An issued invoice does not change, and the customer still does.
        (links["links"]!["customer-koivurinne"], links["links"]!["project-clubroom"]) = ("https://moved.example.com/3", "https://moved.example.com/3");
        Assert.Equal(page, (string?)(await DemoAsync(HttpMethod.Put, links))["demo"]!["records"]!["invoice-clubroom"]);
        Assert.Equal("https://projects.example.com/projects/2", (await Invoices.GetAsync(eero, id)).Invoice.Project.Url);
        await using (var db = await app.DbAsync())
        {
            Assert.Equal([housing], await db.Customers.Where(c => c.Source.Url == "https://moved.example.com/3").Select(c => c.Name).ToListAsync());
        }

        await DemoAsync(HttpMethod.Delete);
        Assert.Equal("""{"present":false,"items":0}""", (await DemoAsync(HttpMethod.Put, links))["demo"]!.ToJsonString());
        Assert.False((await Invoices.GetAsync(eero, real)).Invoice.Source.IsSet);
    }

    [Fact]
    public async Task Links_of_another_shape_are_refused()
    {
        JsonObject Many(int count) => new(Enumerable.Range(0, count).Select(i => KeyValuePair.Create($"key-{i}", (JsonNode?)"https://a.example.com/")));
        foreach (var body in new JsonNode[]
        {
            new JsonArray(), new JsonObject(), new JsonObject { ["links"] = new JsonArray() }, new JsonObject { ["links"] = new JsonObject { ["a"] = 1 } },
            new JsonObject { ["links"] = new JsonObject { ["a"] = "javascript:alert(1)" } }, new JsonObject { ["links"] = new JsonObject { ["a"] = "/invoices/1" } },
            new JsonObject { ["links"] = new JsonObject { ["a"] = "https://a.example.com/" + new string('x', 2000) } }, new JsonObject { ["links"] = Many(101) },
        })
        {
            Assert.Equal("validation", (string?)(await DemoAsync(HttpMethod.Put, body, expected: HttpStatusCode.BadRequest))["error"]);
        }
        await DemoAsync(HttpMethod.Put, new JsonObject { ["links"] = Many(100) });
    }

    /// <summary>A form whose every row has hours of Timesheet: the entry, its version and the day of the work.</summary>
    private static InvoiceForm WithHours(params (string Entry, int Version, DateOnly Day)[] rows)
    {
        var form = Form([.. rows.Select(_ => 62m)]);
        foreach (var (row, (entry, version, day)) in form.Rows.Zip(rows))
        {
            row.Hours = [new() { App = "timesheet", EntryId = entry, EntryVersion = version, Date = day, Minutes = 60 }];
        }
        return form;
    }

    private async Task<string[]> EntriesAsync(string from = "2027-01-01", string to = "2027-01-31") =>
        [.. JsonNode.Parse(await GetAsync($"/api/suite/invoiced-time?from={from}&to={to}"))!["items"]!.AsArray().Select(i => $"{i!["entry"]} {i["status"]} {i["invoice"]!["id"]}")];

    [Fact]
    public async Task The_invoiced_hours_have_exactly_the_fields_of_the_contract()
    {
        // The invoice was made later than the work, and the days of the work count.
        var issued = await Invoices.SaveDraftAsync(eero, null, 0, WithHours(("entry:b", 3, new(2027, 1, 12)), ("entry:a", 1, new(2027, 1, 1)), ("entry:feb", 1, new(2027, 2, 1))));
        await Invoices.IssueAsync(eero, issued, 1, new(null, Unchecked: true));
        var other = WithHours(("entry:c", 2, new(2027, 1, 31)), ("entry:dec", 1, new(2026, 12, 31)), ("entry:x", 1, new(2027, 1, 5)));
        other.Rows[2].Hours[0].App = "another-app";
        await Invoices.SaveDraftAsync(eero, null, 0, other);

        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Laskutus","more":false,"items":[{"entry":"entry:a","version":1,"status":"issued","invoice":{"id":"invoice:1","title":"1001 Acme Oy","url":"http://invoicing.example.test/invoices/1"}},{"entry":"entry:b","version":3,"status":"issued","invoice":{"id":"invoice:1","title":"1001 Acme Oy","url":"http://invoicing.example.test/invoices/1"}},{"entry":"entry:c","version":2,"status":"draft","invoice":{"id":"invoice:2","title":"Acme Oy","url":"http://invoicing.example.test/invoices/2"}}]}""",
            await GetAsync("/api/suite/invoiced-time?from=2027-01-01&to=2027-01-31", language: "fi"));
    }

    [Fact]
    public async Task Hours_that_were_freed_are_not_invoiced()
    {
        var day = new DateOnly(2027, 1, 11);
        var draft = await Invoices.SaveDraftAsync(eero, null, 0, WithHours(("entry:draft", 1, day)));
        var invoice = await Invoices.SaveDraftAsync(eero, null, 0, WithHours(("entry:kept", 1, day), ("entry:freed", 1, day)));
        await Invoices.IssueAsync(eero, invoice, 1, new(null, Unchecked: true));
        Assert.Equal(["entry:draft draft invoice:1", "entry:kept issued invoice:2", "entry:freed issued invoice:2"], await EntriesAsync());

        await Invoices.DeleteDraftAsync(eero, draft, 1);
        var rows = (await Invoices.GetAsync(eero, invoice)).Invoice.Rows.OrderBy(r => r.Position).ToList();
        // A credit note frees the hours only when the person chose so.
        await Invoices.CreditAsync(eero, invoice, [new(rows[0].Id, 62m)], "Mistake", freeHours: false);
        await Invoices.CreditAsync(eero, invoice, [new(rows[1].Id, 62m)], "Mistake", freeHours: true);
        Assert.Equal(["entry:kept issued invoice:2"], await EntriesAsync());

        // Freed hours can be on a new draft, and then they are told once.
        var again = await Invoices.SaveDraftAsync(eero, null, 0, WithHours(("entry:freed", 2, day)));
        Assert.Equal(["entry:kept issued invoice:2", $"entry:freed draft invoice:{again}"], await EntriesAsync());
    }

    [Fact]
    public async Task Invoiced_hours_tell_no_names_of_people_and_nothing_of_example_invoices()
    {
        var customers = app.Services.GetRequiredService<CustomerService>();
        var person = await customers.SaveAsync(eero, new() { Name = "Matti Example", IsPerson = true });
        var day = new DateOnly(2027, 1, 11);
        var form = WithHours(("entry:person", 1, day));
        form.Take(await customers.GetAsync(eero, person));
        await Invoices.SaveDraftAsync(eero, null, 0, form);
        // Typed by hand, without a business ID that would tell that it is an organisation.
        form = WithHours(("entry:typed", 1, day));
        form.Buyer = new() { Name = "Maija Example" };
        await Invoices.SaveDraftAsync(eero, null, 0, form);
        await SendAsync(HttpMethod.Post, "/api/suite/demo", "admin");
        await using (var db = await app.DbAsync())
        {
            var example = await db.Invoices.SingleAsync(i => i.IsDemo && i.Status == InvoiceStatus.Draft);
            form = InvoiceForm.Of((await Invoices.GetAsync(eero, example.Id)).Invoice);
            form.Rows.Add(WithHours(("entry:example", 1, day)).Rows[0]);
            await Invoices.SaveDraftAsync(eero, example.Id, example.Version, form);
        }

        var answer = await GetAsync("/api/suite/invoiced-time?from=2027-01-01&to=2027-01-31");
        Assert.Equal(["Draft: #1", "Draft: #2"], JsonNode.Parse(answer)!["items"]!.AsArray().Select(i => (string?)i!["invoice"]!["title"]));
        Assert.DoesNotContain("Example", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_most_five_thousand_invoiced_hours_are_told_at_a_time()
    {
        var id = await Invoices.SaveDraftAsync(eero, null, 0, WithHours(("entry:last", 1, new(2027, 1, 31))));
        await using var db = await app.DbAsync();
        var row = await db.Invoices.Where(i => i.Id == id).SelectMany(i => i.Rows).SingleAsync();
        row.Hours.AddRange(Enumerable.Range(1, SuiteRecords.MaxInvoicedEntries).Select(n => new HourClaim { App = "timesheet", EntryId = $"entry:{n}", EntryVersion = 1, Date = new(2027, 1, 1 + (n % 30)), Minutes = 1 }));
        await db.SaveChangesAsync();

        async Task<(bool More, int Count, bool HasLast)> AskAsync(string from)
        {
            var answer = JsonNode.Parse(await GetAsync($"/api/suite/invoiced-time?from={from}&to=2027-01-31"))!;
            var items = answer["items"]!.AsArray();
            return ((bool)answer["more"]!, items.Count, items.Any(i => (string?)i!["entry"] == "entry:last"));
        }
        // What is left out is of the last days.
        Assert.Equal((true, 5000, false), await AskAsync("2027-01-01"));
        Assert.Equal((false, 167, true), await AskAsync("2027-01-30"));
    }

    [Fact]
    public async Task The_period_of_invoiced_hours_is_at_most_366_days()
    {
        Assert.Empty(await EntriesAsync("2027-01-01", "2027-01-01"));
        // Both days are included.
        Assert.Empty(await EntriesAsync("2028-01-01", "2028-12-31"));
        foreach (var query in new[] { "", "?from=2027-01-01", "?to=2027-01-01", "?from=1.1.2027&to=2027-01-31", "?from=2027-02-01&to=2027-02-30", "?from=2027-01-02&to=2027-01-01", "?from=2027-01-01&to=2028-01-02" })
        {
            var refused = await SendAsync(HttpMethod.Get, "/api/suite/invoiced-time" + query, "viewer");
            Assert.Equal((query, HttpStatusCode.BadRequest), (query, refused.StatusCode));
            await SingleSignOnTests.ProblemAsync(refused, "validation");
        }
    }

    [Fact]
    public async Task The_records_of_a_customer_are_found_by_id_or_business_id_and_never_by_name()
    {
        await IssuedAsync();
        await PostAsync(Draft(d => (d["customer"]!["app"], d["customer"]!["id"], d["repeat"], d["title"]) = (null, null, true, "Extra work")));
        await PostAsync(Draft(d => (d["customer"]!["app"], d["customer"]!["id"], d["customer"]!["businessId"], d["repeat"]) = ("quotation-calculator", "customer:12", "", true)));
        app.Time.Now = StartTime.AddDays(30);

        // The draft that was typed by hand got the known customer of the business ID, so it is there as well, and first.
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","total":2,"items":[{"id":"invoice:2","kind":"invoice","title":"Extra work","status":"draft","statusText":"Draft","date":"2027-02-10","url":"http://invoicing.example.test/invoices/2"},{"id":"invoice:1","kind":"invoice","title":"1001 Club room renovation","status":"overdue","statusText":"Overdue","date":"2027-02-10","url":"http://invoicing.example.test/invoices/1"}]}""",
            await GetAsync("/api/suite/customer-records?customer=customer:12"));
        // By the business ID, without spaces and case.
        var both = JsonNode.Parse(await GetAsync("/api/suite/customer-records?customer=customer:99&businessId=1234567%20-8&limit=1", language: "fi"))!;
        Assert.Equal((2, 1, "Extra work", "Luonnos", "2027-02-10"), ((int)both["total"]!, both["items"]!.AsArray().Count, (string?)both["items"]![0]!["title"], (string?)both["items"]![0]!["statusText"], (string?)both["items"]![0]!["date"]));
        Assert.Contains("\"total\":0,\"items\":[]", await GetAsync("/api/suite/customer-records?customer=customer:99"), StringComparison.Ordinal);

        foreach (var query in new[] { "", "?customer=customer%2012", "?customer=customer:12&limit=0", "?customer=customer:12&limit=51", "?customer=customer:12&limit=x", "?customer=customer:12&businessId=" + new string('1', 51) })
        {
            await SingleSignOnTests.ProblemAsync(await SendAsync(HttpMethod.Get, "/api/suite/customer-records" + query, "viewer"), "validation");
        }
    }

    [Fact]
    public async Task The_records_of_a_customer_are_found_also_by_the_other_records_of_the_customer()
    {
        foreach (var (source, id) in new[] { ("customer-management", "customer:12"), ("quotation-calculator", "customer:3"), ("customer-management", "customer:8"), (null, null) })
        {
            await PostAsync(Draft(d => (d["customer"]!["app"], d["customer"]!["id"], d["customer"]!["businessId"], d["repeat"], d["title"]) = (source, id, "", true, $"{source}/{id}")));
        }
        int own;
        await using (var db = await app.DbAsync())
        {
            var typed = await db.Invoices.Include(i => i.Customer).SingleAsync(i => i.BuyerSource.Id == null);
            typed.Customer = new Customer { Name = typed.Buyer.Name };
            await db.SaveChangesAsync();
            own = typed.CustomerId!.Value;
        }
        async Task<string> Ids(string refs)
        {
            var body = JsonNode.Parse(await GetAsync("/api/suite/customer-records?customer=customer:12&refs=" + refs))!;
            var ids = body["items"]!.AsArray().Select(i => ((string)i!["id"]!).Split(':')[1]).ToList();
            Assert.Equal(ids.Count, (int)body["total"]!);
            return string.Join(' ', ids);
        }

        Assert.Equal("1", await Ids(""));
        Assert.Equal("2 1", await Ids("quotation-calculator/customer:3"));
        // A customer that was merged into this one, and the customer of this app.
        Assert.Equal("3 1", await Ids("customer-management/customer:8"));
        Assert.Equal("4 1", await Ids($"invoicing/customer:{own}"));
        Assert.Equal("4 3 2 1", await Ids($"quotation-calculator%2Fcustomer%3A3%2Ccustomer-management%2Fcustomer%3A8%2Cinvoicing%2Fcustomer%3A{own}%2Ccustomer-management%2Fcustomer%3A12"));
        // The same id in another app is another record.
        Assert.Equal("1", await Ids($"contract-reminder/customer:3,quotation-calculator/customer:8,invoicing/customer:0{own},invoicing/invoice:{own}"));
        Assert.Equal("1", await Ids(string.Join(',', Enumerable.Range(1, 50).Select(i => $"timesheet/customer:{i}"))));

        foreach (var refs in new[] { "customer:3", "invoicing/", "/customer:3", "Invoicing/customer:3", "invoicing/customer%203", "invoicing/customer:3/4", "invoicing/customer:3,", string.Join(',', Enumerable.Range(1, 51).Select(i => $"timesheet/customer:{i}")) })
        {
            await SingleSignOnTests.ProblemAsync(await SendAsync(HttpMethod.Get, "/api/suite/customer-records?customer=customer:12&refs=" + refs, "viewer"), "validation");
        }
    }

    [Fact]
    public async Task The_recorded_payments_are_told_once_until_they_are_removed()
    {
        const string Month = "/api/suite/recorded-payments?from=2027-02-01&to=2027-02-28";
        async Task<string> ItemsAsync(string url = Month) => string.Join(", ", JsonNode.Parse(await GetAsync(url))!["items"]!.AsArray().Select(i => $"{i!["date"]} {i["direction"]} {i["amount"]}"));
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","currency":"EUR","more":false,"items":[]}""", await GetAsync(Month));
        var invoice = await IssuedAsync();
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today, 992.94m, "First part");
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today.AddDays(-1), 1000m, null);
        await using var db = await app.DbAsync();
        var first = await db.Payments.AsNoTracking().SingleAsync(p => p.Amount == 992.94m);
        // The note is not told. Each payment has an id of its own, which does not change.
        var item = JsonNode.Parse(await GetAsync(Month))!["items"]![0]!.ToJsonString();
        Assert.Equal($$"""{"id":"payment:{{first.Uid}}","source":"invoice:{{invoice.Id}}","direction":"in","date":"2027-02-10","amount":"992.94","title":"1001 Club room renovation","counterparty":"Asunto Oy Koivurinne","url":"http://invoicing.example.test/invoices/{{invoice.Id}}"}""", item);
        Assert.Equal("2027-02-10 in 992.94, 2027-02-09 in 1000.00", await ItemsAsync());
        Assert.Equal("2027-02-09 in 1000.00", await ItemsAsync("/api/suite/recorded-payments?from=2027-02-09&to=2027-02-09"));

        // What was paid too much, after a credit, is money out when it is paid back.
        await Invoices.CreditAsync(eero, invoice.Id, [new(invoice.Rows.Single(r => r.SourceRowId == "row:8").Id, 100m)], "Not used", false);
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today, -125.50m, null);
        Assert.Equal("2027-02-10 out 125.50, 2027-02-10 in 992.94, 2027-02-09 in 1000.00", await ItemsAsync());

        // A payment that was recorded by mistake is removed, and the right one is another payment.
        var refund = await db.Payments.AsNoTracking().SingleAsync(p => p.Amount < 0m);
        await Invoices.RemovePaymentAsync(eero, invoice.Id, refund.Id, "Not paid back");
        await Invoices.RemovePaymentAsync(eero, invoice.Id, first.Id, "Wrong sum");
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today, 867.44m, null);
        Assert.Equal("2027-02-10 in 867.44, 2027-02-09 in 1000.00", await ItemsAsync());
        Assert.DoesNotContain(first.Uid.ToString(), await GetAsync(Month), StringComparison.Ordinal);

        await GetAsync("/api/suite/recorded-payments?from=2027-01-01&to=2029-01-01");
        foreach (var range in new[] { "", "?from=2027-01-01", "?from=2027-01-02&to=2027-01-01", "?from=2027-01-01&to=2029-01-02" })
        {
            await SingleSignOnTests.ProblemAsync(await SendAsync(HttpMethod.Get, "/api/suite/recorded-payments" + range, "viewer"), "invalid_range");
        }
    }

    [Fact]
    public async Task The_forecast_has_the_open_amounts_and_covers_what_the_quotation_promised()
    {
        async Task<(JsonArray Items, string Covers)> CashflowAsync(string range = "from=2027-02-01&to=2027-03-31")
        {
            var node = JsonNode.Parse(await GetAsync("/api/suite/cashflow?" + range))!;
            return (node["items"]!.AsArray(), node["covers"]!.ToJsonString());
        }
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","currency":"EUR","items":[],"covers":[]}""", await GetAsync("/api/suite/cashflow?from=2027-02-01&to=2027-02-28"));
        await PostAsync(Draft(d => d["source"]!["id"] = "quote:41"));
        // A draft covers nothing and is not expected.
        Assert.Equal((0, "[]"), ((await CashflowAsync()).Items.Count, (await CashflowAsync()).Covers));

        var invoice = await IssuedAsync();
        Assert.Equal(1992.94m, invoice.GrossTotal);
        Assert.Equal("""{"contract":1,"app":"invoicing","name":"Invoicing","currency":"EUR","items":[{"id":"invoice:2","source":"invoice:2","direction":"in","date":"2027-02-24","amount":"1992.94","vat":"404.94","title":"1001 Club room renovation","counterparty":"Asunto Oy Koivurinne","status":"issued","probability":null,"url":"http://invoicing.example.test/invoices/2"}],"covers":[{"by":"invoice:2","app":"quotation-calculator","source":"quote:42","amount":"1992.94","date":"2027-02-24","title":"1001 Asunto Oy Koivurinne","url":"http://invoicing.example.test/invoices/2"}]}""",
            await GetAsync("/api/suite/cashflow?from=2027-02-01&to=2027-02-28"));

        // A payment makes the item smaller but not the cover.
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today, 992.94m, null);
        var (items, covers) = await CashflowAsync();
        Assert.Equal(("1000.00", "203.19", "partially_paid"), ((string?)items[0]!["amount"], (string?)items[0]!["vat"], (string?)items[0]!["status"]));
        Assert.Contains("\"amount\":\"1992.94\"", covers, StringComparison.Ordinal);

        // Overdue it is expected today. A credit note makes both smaller.
        app.Time.Now = StartTime.AddDays(20);
        await Invoices.CreditAsync(eero, invoice.Id, [new(invoice.Rows.Single(r => r.SourceRowId == "row:8").Id, 100m)], "Not used", false);
        (items, covers) = await CashflowAsync();
        Assert.Equal(("2027-03-02", "874.50", "overdue"), ((string?)items[0]!["date"], (string?)items[0]!["amount"], (string?)items[0]!["status"]));
        Assert.Contains("\"amount\":\"1867.44\"", covers, StringComparison.Ordinal);
        // Outside the range there is no item, but the cover is there also when the invoice has been paid.
        await Invoices.AddPaymentAsync(eero, invoice.Id, Today, 874.50m, null);
        (items, covers) = await CashflowAsync("from=2028-01-01&to=2028-01-31");
        Assert.Empty(items);
        Assert.Contains("\"amount\":\"1867.44\"", covers, StringComparison.Ordinal);
        await Invoices.CreditAsync(eero, invoice.Id, [new(invoice.Rows.Single(r => r.SourceRowId == "row:7").Id, 1488m)], "All of it", false);
        Assert.Equal("[]", (await CashflowAsync()).Covers);

        // The longest range has 731 days between its ends.
        await GetAsync("/api/suite/cashflow?from=2027-01-01&to=2029-01-01");
        foreach (var range in new[] { "", "?from=2027-01-01", "?from=2027-01-02&to=2027-01-01", "?from=2027-01-01&to=2029-01-02", "?from=1.1.2027&to=2027-01-31" })
        {
            await SingleSignOnTests.ProblemAsync(await SendAsync(HttpMethod.Get, "/api/suite/cashflow" + range, "viewer"), "invalid_range");
        }
    }

    /// <summary>The body and the key as Quotation Calculator makes them, with the row of a discount and texts that are empty.</summary>
    [Fact]
    public async Task What_Quotation_Calculator_sends_is_taken_and_can_be_sent_again_only_on_purpose()
    {
        JsonNode Sent(bool repeat)
        {
            var body = JsonNode.Parse("""
                {
                  "title": "Club room renovation", "reference": "Q-2026-0042",
                  "customer": { "app": "customer-management", "id": "customer:12", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8", "address": "Koivukuja 3" },
                  "currency": "EUR", "pricesIncludeVat": false,
                  "rows": [
                    { "id": "row:Zk3_a-9", "name": "Painting", "description": "", "quantity": "24", "unit": "h", "unitPrice": "62", "discountPercent": "0", "vatRate": "25.5" },
                    { "id": "row:Zk3_a-10", "name": "Colour plan", "description": "", "quantity": "1", "unit": "", "unitPrice": "0", "discountPercent": "0", "vatRate": "25.5" },
                    { "id": "discount:25.5:0f1e2d3c4b5a6978", "name": "Discount", "description": "", "quantity": "1", "unit": "", "unitPrice": "-88", "discountPercent": "0", "vatRate": "25.5" }
                  ],
                  "project": { "app": "project-management", "id": "project:5", "title": "Club room renovation", "url": "https://projects.example.com/projects/5" },
                  "source": { "app": "quotation-calculator", "id": "quote:42", "title": "Q-2026-0042 Club room renovation", "url": "https://quotes.example.com/quotes/42" }
                }
                """)!;
            if (repeat)
            {
                body["repeat"] = true;
            }
            return body;
        }

        const string Key = "quotation-calculator:quote:42:invoice:";
        var (response, made) = await PostAsync(Sent(false), key: Key + "1:00112233445566aa");
        Assert.Equal((HttpStatusCode.Created, "invoice:1"), (response.StatusCode, (string?)made["draft"]!["id"]));
        // The same try again, for example after an answer that was lost.
        (response, made) = await PostAsync(Sent(false), key: Key + "1:00112233445566aa");
        Assert.Equal((HttpStatusCode.OK, "invoice:1"), (response.StatusCode, (string?)made["draft"]!["id"]));
        // The next one is refused until the person says that they want it.
        (response, var refused) = await PostAsync(Sent(false), key: Key + "2:00112233445566aa");
        Assert.Equal((HttpStatusCode.Conflict, "already_invoiced", 3, "invoice:1"),
            (response.StatusCode, (string?)refused["error"], refused["rows"]!.AsArray().Count, (string?)refused["existing"]![0]!["id"]));
        (response, made) = await PostAsync(Sent(true), key: Key + "2:ffeeddccbbaa9988");
        Assert.Equal((HttpStatusCode.Created, "invoice:2"), (response.StatusCode, (string?)made["draft"]!["id"]));

        // When everything has been credited, also the row without a price is free again.
        await Invoices.DeleteDraftAsync(eero, 2, 1);
        await Invoices.IssueAsync(eero, 1, 1);
        var invoice = (await Invoices.GetAsync(eero, 1)).Invoice;
        Assert.Equal((1400m, 1757m), (invoice.NetTotal, invoice.GrossTotal));
        await Invoices.CreditAsync(eero, 1, [.. invoice.Rows.Where(r => r.Amount != 0m).Select(r => new CreditPart(r.Id, r.Amount))], "Sent by mistake", false);
        (response, _) = await PostAsync(Sent(false), key: Key + "3:00112233445566aa");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Rows_added_here_are_not_part_of_what_the_other_app_promised()
    {
        await PostAsync(Draft(d => d["rows"]![1]!["vatRate"] = "13.5"));
        var form = InvoiceForm.Of((await Invoices.GetAsync(eero, 1)).Invoice);
        form.Rows.Add(new() { Name = "Extra", UnitPrice = "500", VatRate = 25.5m });
        await Invoices.SaveDraftAsync(eero, 1, 1, form);
        await Invoices.IssueAsync(eero, 1, 2);
        var answer = JsonNode.Parse(await GetAsync("/api/suite/cashflow?from=2027-02-01&to=2027-02-28"))!;
        Assert.Equal(("2608.44", "1980.94"), ((string?)answer["items"]![0]!["amount"], (string?)answer["covers"]![0]!["amount"]));
        // An invoice that was made here has no source, so it covers nothing.
        await Invoices.IssueAsync(eero, await Invoices.SaveDraftAsync(eero, null, 0, Form(10m)), 1);
        answer = JsonNode.Parse(await GetAsync("/api/suite/cashflow?from=2027-02-01&to=2027-02-28"))!;
        Assert.Equal((2, 1), (answer["items"]!.AsArray().Count, answer["covers"]!.AsArray().Count));
    }
}
