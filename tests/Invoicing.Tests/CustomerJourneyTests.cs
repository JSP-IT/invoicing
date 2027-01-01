using System.Text;
using System.Text.Json.Nodes;
using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.Playwright;
using static Invoicing.Tests.TestApp;
using static Microsoft.Playwright.Assertions;

namespace Invoicing.Tests;

public sealed class CustomerJourneyTests
{
    /// <summary>The file that Mileage Tracker writes, character for character: its test JourneyFileTest has the same text.</summary>
    internal const string Example = """
        {
        "format":"business-suite/customer-journeys",
        "version":1,
        "app":"mileage-tracker",
        "exportedAt":"2027-02-19T12:00:00Z",
        "from":"2027-02-01",
        "to":"2027-02-28",
        "journeys":[
        {"id":"c2d4-1","version":2,"date":"2027-02-01","origin":"Office","destination":"Customer","purpose":"Visit","meters":12500,"customer":{"app":"customer-management","id":"customer:12","name":"Asunto Oy Koivurinne"},"project":{"app":"project-management","id":"project:5","name":"Club room \"A\"","code":"P-2027-005"}},
        {"id":"c2d4-2","version":1,"date":"2027-02-03","origin":"Office","destination":"Customer","purpose":"Visit","meters":41000,"customer":null,"project":{"app":"project-management","id":"project:12","name":"Site training","code":""}}
        ]
        }

        """;

    private static JourneyFile Read(string text) => SuiteJourneys.Read(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void The_file_of_Mileage_Tracker_is_read()
    {
        var file = Read(Example);
        Assert.Null(file.Problem);
        Assert.Equal((new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28)), (file.From, file.To));
        Assert.Equal(
        [
            new("c2d4-1", 2, new(2027, 2, 1), "Office", "Customer", "Visit", 12500, new("customer-management", "customer:12", "Asunto Oy Koivurinne"), new("project-management", "project:5", "P-2027-005 Club room \"A\"")),
            new("c2d4-2", 1, new(2027, 2, 3), "Office", "Customer", "Visit", 41000, null, new("project-management", "project:12", "Site training")),
        ], file.Journeys);
        Assert.Null(Read("\uFEFF" + Example.Replace("\"purpose\":\"Visit\"", "\"purpose\":\"\",\"colour\":\"red\"", StringComparison.Ordinal)).Problem);
        Assert.Empty(Read("""{"format":"business-suite/customer-journeys","version":1,"app":"mileage-tracker","from":"2027-02-01","to":"2027-02-28","journeys":[]}""").Journeys);
    }

    [Theory]
    [InlineData("id", "\"not an id\"", "id")]
    [InlineData("id", "\"c2d4-1\"", "id")]
    [InlineData("version", "0", "version")]
    [InlineData("date", "\"2027-02-30\"", "date")]
    [InlineData("date", "\"2027-03-01\"", "date")]
    [InlineData("origin", "\" \"", "origin")]
    [InlineData("destination", "null", "destination")]
    [InlineData("purpose", "7", "purpose")]
    [InlineData("meters", "0", "meters")]
    [InlineData("meters", "1.5", "meters")]
    [InlineData("meters", "10000001", "meters")]
    [InlineData("customer", "{\"app\":\"customer-management\",\"id\":\"customer:1\"}", "customer")]
    [InlineData("project", "null", "project")]
    [InlineData("project", "{\"app\":\"Project Management\",\"id\":\"project:1\",\"name\":\"A\"}", "project")]
    public void One_mistake_refuses_the_whole_file_and_tells_where_it_is(string field, string value, string where)
    {
        var file = JsonNode.Parse(Example)!;
        file["journeys"]![1]![field] = JsonNode.Parse(value);
        var read = Read(file.ToJsonString());
        Assert.Equal(("journeys.invalid", "journeys 2: " + where, 0), (read.Problem, read.Where, read.Journeys.Count));
    }

    [Theory]
    [InlineData("", "journeys.not_journeys")]
    [InlineData("[]", "journeys.not_journeys")]
    [InlineData("Date,Vehicle,From", "journeys.not_journeys")]
    [InlineData("""{"format":"jsp-it/mileage-tracker-backup","version":3}""", "journeys.not_journeys")]
    [InlineData("""{"format":"business-suite/customer-journeys","version":2,"app":"mileage-tracker"}""", "journeys.newer")]
    [InlineData("""{"format":"business-suite/customer-journeys","app":"mileage-tracker"}""", "journeys.invalid")]
    [InlineData("""{"format":"business-suite/customer-journeys","version":1,"app":"timesheet"}""", "journeys.not_journeys")]
    [InlineData("""{"format":"business-suite/customer-journeys","version":1,"app":"mileage-tracker","from":"2027-02-28","to":"2027-02-01","journeys":[]}""", "journeys.invalid")]
    [InlineData("""{"format":"business-suite/customer-journeys","version":1,"app":"mileage-tracker","from":"2027-02-01","to":"2027-02-28","journeys":{}}""", "journeys.invalid")]
    [InlineData("""{"format":"business-suite/customer-journeys","version":1,"app":"mileage-tracker","from":"2027-02-01","to":"2027-02-28","journeys":[{"id":"\ud800"}]}""", "journeys.not_journeys")]
    public void Something_else_is_not_read(string text, string problem) => Assert.Equal(problem, Read(text).Problem);

    [Fact]
    public void A_file_that_is_cut_or_not_text_or_too_large_is_not_read()
    {
        Assert.Equal("journeys.not_journeys", Read(Example[..400]).Problem);
        Assert.Equal("journeys.not_journeys", SuiteJourneys.Read([0xff, 0xfe, 0x7b, 0x00]).Problem);
        Assert.Equal("journeys.too_large", SuiteJourneys.Read(new byte[SuiteJourneys.MaxBytes + 1]).Problem);
        // The same name twice could hide what the person saw somewhere else.
        Assert.Equal("journeys.not_journeys", Read(Example.Replace("\"meters\":12500", "\"meters\":12500,\"meters\":99000", StringComparison.Ordinal)).Problem);
    }

    private static InvoiceForm With(params string[] journeys)
    {
        var form = Form(0.9m);
        form.Rows[0].Hours = [.. journeys.Select(id => new HourClaim { App = SuiteJourneys.App, EntryId = id, EntryVersion = 1, Date = Today })];
        return form;
    }

    [Fact]
    public async Task A_journey_is_on_one_live_invoice_and_a_credit_or_a_deleted_draft_frees_it()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var draft = await app.Invoices.SaveDraftAsync(eero, null, 0, With("a", "b"));
        await RefusedAsync("hours_taken", () => app.Invoices.SaveDraftAsync(eero, null, 0, With("b")));
        Assert.Equal(["a", "b"], (await app.Invoices.ClaimedAsync(eero, SuiteJourneys.App, ["a", "b", "c"])).Keys.Order());
        // An entry of Timesheet can have the same id.
        var hours = Form(1m);
        hours.Rows[0].Hours = [new() { App = SuiteTime.App, EntryId = "a", EntryVersion = 1, Date = Today, Minutes = 60 }];
        await app.Invoices.SaveDraftAsync(eero, null, 0, hours);

        await app.Invoices.DeleteDraftAsync(eero, draft, 1);
        // Nobody can be asked about journeys, so nothing is checked before the invoice is issued.
        var issued = await app.IssuedAsync(eero, With("a"));
        Assert.Equal(InvoiceStatus.Issued, issued.Status);
        await RefusedAsync("hours_taken", () => app.Invoices.SaveDraftAsync(eero, null, 0, With("a")));
        await app.Invoices.CreditAsync(eero, issued.Id, [new(issued.Rows[0].Id, 0.9m)], "Mistake", freeHours: true);
        await app.Invoices.SaveDraftAsync(eero, null, 0, With("a"));
    }

    [Fact]
    public async Task Hours_on_the_same_invoice_are_still_checked()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var form = With("a");
        form.Rows[0].Hours.Add(new() { App = SuiteTime.App, EntryId = "entry:1", EntryVersion = 1, Date = Today, Minutes = 60 });
        await RefusedAsync("hours_unchecked", () => app.IssuedAsync(eero, form));
    }
}

public sealed partial class BrowserTests
{
    /// <summary>The whole way with a real file in a real browser: what is refused, what is shown first, and the second try.</summary>
    [Fact]
    public async Task Journeys_of_a_file_become_rows_once()
    {
        await using var app = new WebApp();
        await app.InitializeAsync();
        app.UseKestrel(0);
        app.StartServer();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = Environment.GetEnvironmentVariable("INV_TEST_BROWSER") ?? "chrome" });
        var context = await browser.NewContextAsync(new() { BaseURL = app.ClientOptions.BaseAddress.ToString(), Locale = "en-GB", ViewportSize = new() { Width = 1280, Height = 900 } });
        context.SetDefaultTimeout(15_000);
        var page = await context.NewPageAsync();
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) =>
        {
            if (m.Type == "error")
            {
                problems.Add(m.Text);
            }
        };

        Task ChooseAsync(string text) => page.Locator("#j-file").SetInputFilesAsync(new FilePayload { Name = "journeys.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(text) });
        try
        {
            await page.GotoAsync("/");
            await page.FillAsync("#name", "Ada Admin");
            await page.FillAsync("#email", "ada@example.com");
            await page.FillAsync("#password", WebApp.Password);
            await page.ClickAsync("button.btn-block");
            await page.GotoAsync("/invoices/new");
            await page.FillAsync("#e-name", "Asunto Oy Koivurinne");
            await page.ClickAsync("#add-journeys");
            await ChooseAsync("Date,Vehicle");
            await Expect(page.GetByText("This is not a file of customer journeys, or it is damaged.")).ToBeVisibleAsync();
            await ChooseAsync(CustomerJourneyTests.Example.Replace("41000", "0", StringComparison.Ordinal));
            await Expect(page.GetByText("Place: journeys 2: meters")).ToBeVisibleAsync();
            await Expect(page.Locator("#j-found")).ToHaveCountAsync(0);

            await ChooseAsync(CustomerJourneyTests.Example);
            await Expect(page.Locator("#j-found tbody tr")).ToHaveCountAsync(2);
            await page.SelectOptionAsync("#j-target", new SelectOptionValue { Label = "Asunto Oy Koivurinne (1)" });
            await Expect(page.Locator("#j-found tbody tr")).ToHaveCountAsync(1);
            await page.SelectOptionAsync("#j-target", "");
            await page.GetByLabel("Choose all journeys").CheckAsync();
            await Shot(page, "journeys");
            await page.ClickAsync("#j-add");
            await Expect(page.GetByText("Give the price of a kilometre.")).ToBeVisibleAsync();
            await page.GetByLabel("Choose 3 Feb 2027").UncheckAsync();
            await page.FillAsync("#j-price", "0.90");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add 1 journey, 12.5 km" }).ClickAsync();
            await Expect(page.Locator("#r-name-0")).ToHaveValueAsync("Journey Office – Customer");
            await Expect(page.Locator("#r-quantity-0")).ToHaveValueAsync("12.5");
            await Expect(page.Locator("#r-quantity-0")).Not.ToBeEditableAsync();
            await Expect(page.Locator("#r-text-0")).ToHaveValueAsync("1 Feb 2027, Visit");
            await Expect(page.Locator("#invoice-form")).ToContainTextAsync("€11.25");
            await page.ClickAsync("#save");
            await page.WaitForURLAsync(url => !url.EndsWith("/new", StringComparison.Ordinal));
            await Expect(page.GetByText("A journey from Mileage Tracker")).ToBeVisibleAsync();
            var invoice = new Uri(page.Url).AbsolutePath;

            // The same file for the next invoice: the journey is on the first one, and the other is one row.
            await page.GotoAsync("/invoices/new");
            await page.ClickAsync("#add-journeys");
            await ChooseAsync(CustomerJourneyTests.Example);
            await Expect(page.Locator($"#j-found a[href='{invoice}']")).ToBeVisibleAsync();
            await Expect(page.Locator("#j-found tbody input")).ToHaveCountAsync(1);
            await page.GetByLabel("Choose all journeys").CheckAsync();
            await page.FillAsync("#j-price", "0,90");
            await page.CheckAsync("#j-combined");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add 1 journey, 41 km" }).ClickAsync();
            await Expect(page.Locator("#r-name-0")).ToHaveValueAsync("Journeys");
            await page.ClickAsync("#add-journeys");
            await ChooseAsync(CustomerJourneyTests.Example);
            await Expect(page.Locator("#j-found")).ToContainTextAsync("On this draft already");
            await Expect(page.Locator("#j-found tbody input")).ToHaveCountAsync(0);
            Assert.Empty(problems);
        }
        catch (Exception e)
        {
            await Shot(page, "journeys-failure");
            throw new InvalidOperationException($"At {page.Url}\n{string.Join('\n', problems)}", e);
        }
    }
}
