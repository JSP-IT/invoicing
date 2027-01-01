using System.Net;
using Invoicing.Work;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Invoicing.Tests;

public sealed partial class BrowserTests
{
    /// <summary>A draft whose customer has changed in Customer Management: told, taken or kept, and never in the way.</summary>
    [Fact]
    public async Task Changed_details_of_a_customer_are_told_on_a_draft_and_taken_only_by_the_person()
    {
        using var provider = new FakeOidcProvider();
        using var apps = new FakeApps();
        await using var app = await WebApp.StartAsync(provider, FakeApps.Settings(localLogin: false), apps.AddTo);
        app.UseKestrel(0);
        app.StartServer();
        await using (var db = await app.DbAsync())
        {
            await TestApp.SellerAsync(db);
        }
        var eero = Actor.For(await app.UserAsync("Eero"));
        var customer = await app.Services.GetRequiredService<CustomerService>().SaveAsync(eero, new()
        {
            Name = "Koivurinne",
            BusinessId = "1234567-8",
            Address = "Vanha tie 1\n00100 Helsinki",
            Source = new() { App = "customer-management", Id = "customer:3", Title = "Koivurinne" },
        });
        var invoices = app.Services.GetRequiredService<InvoiceService>();
        var form = TestApp.Form(100m);
        form.Take(await app.Services.GetRequiredService<CustomerService>().GetAsync(eero, customer));
        var id = await invoices.SaveDraftAsync(eero, null, 0, form);

        await using var pages = ProviderPages(provider);
        await pages.StartAsync();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Channel = Environment.GetEnvironmentVariable("INV_TEST_BROWSER") ?? "chrome",
            Args = [$"--host-resolver-rules=MAP invoicing.example.test:80 127.0.0.1:{app.ClientOptions.BaseAddress.Port}, MAP auth.example.test:80 127.0.0.1:{new Uri(pages.Urls.Single()).Port}, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"],
        });
        var context = await browser.NewContextAsync(new() { BaseURL = FakeOidcProvider.PublicUrl, Locale = "en-GB", ViewportSize = new() { Width = 1280, Height = 900 } });
        context.SetDefaultTimeout(15_000);
        var page = await context.NewPageAsync();
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        var check = page.Locator("#buyer-check");
        try
        {
            // The page of the draft tells it before the invoice is issued, and its form has the button.
            await page.GotoAsync($"/invoices/{id}");
            await Expect(check).ToContainTextAsync("The customer has been merged into another in Customer Management: Asunto Oy Koivurinne.");
            await Expect(check).ToContainTextAsync("Now: Asunto Oy Koivurinne");
            await Expect(page.Locator("#issue-button")).ToBeEnabledAsync();
            await Shot(page, "buyer-draft");
            await check.GetByRole(AriaRole.Link, new() { Name = "Edit the draft to take them" }).ClickAsync();

            await Expect(check).ToContainTextAsync("On the draft: Vanha tie 1");
            await Expect(check).ToContainTextAsync("Now: Koivukuja 3");
            await Expect(page.Locator("#e-name")).ToHaveValueAsync("Koivurinne");
            await Shot(page, "buyer-edit");
            await page.SetViewportSizeAsync(390, 844);
            await Shot(page, "phone-buyer-edit");
            Assert.Empty(await TooWideAsync(page));
            await page.FillAsync("#e-title", "Painting");
            await page.ClickAsync("#take-changes");
            await Expect(check).ToContainTextAsync("Check them and save the draft.");
            await Expect(check).ToContainTextAsync("The customer register of this app was not changed.");
            await Expect(check.GetByRole(AriaRole.Status)).ToBeFocusedAsync();
            await Expect(page.Locator("#e-name")).ToHaveValueAsync("Asunto Oy Koivurinne");
            await Expect(page.Locator("#e-email")).ToHaveValueAsync("invoices@example.com");
            await Expect(page.Locator("#e-title")).ToHaveValueAsync("Painting");
            // Nothing is saved before the person saves it.
            Assert.Equal("Koivurinne", (await invoices.GetAsync(eero, id)).Invoice.Buyer.Name);
            // The customer of the register is chosen again: its details are still the earlier ones, and that is told.
            await page.SelectOptionAsync("#e-customer", customer.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await Expect(page.Locator("#e-name")).ToHaveValueAsync("Koivurinne");
            await page.ClickAsync("#take-changes");
            await Expect(page.Locator("#e-name")).ToHaveValueAsync("Asunto Oy Koivurinne");
            await page.ClickAsync("#save");
            await Expect(check).ToContainTextAsync("The customer's details are as in Customer Management.");
            var saved = (await invoices.GetAsync(eero, id)).Invoice;
            Assert.Equal(("Asunto Oy Koivurinne", "customer:12", 14), (saved.Buyer.Name, saved.BuyerSource.Id, saved.PaymentTermDays));
            Assert.Equal("Koivurinne", (await app.Services.GetRequiredService<CustomerService>().GetAsync(eero, customer)).Name);

            // A merge is told, and the remaining record can be taken, also when every detail is the same.
            var remaining = FakeApps.Customers.Replace("\"customer:12\"", "\"customer:20\"", StringComparison.Ordinal).Replace("\"customer:3\"", "\"customer:12\"", StringComparison.Ordinal);
            apps.Answers[FakeApps.CustomersUrl] = (HttpStatusCode.OK, remaining);
            await page.GotoAsync($"/invoices/{id}/edit");
            await Expect(check).ToContainTextAsync("has been merged into another");
            await Expect(check).ToContainTextAsync("The customer's details are as in Customer Management.");
            await page.ClickAsync("#take-changes");
            await Expect(check).ToContainTextAsync("Check them and save the draft.");
            await page.ClickAsync("#save");
            await Expect(page.Locator("#issue-button")).ToBeVisibleAsync();
            Assert.Equal("customer:20", (await invoices.GetAsync(eero, id)).Invoice.BuyerSource.Id);

            // When the other app is away the page says so, and everything else works.
            apps.Answers[FakeApps.CustomersUrl] = (HttpStatusCode.InternalServerError, "");
            await page.ReloadAsync();
            await Expect(check).ToContainTextAsync("could not be compared with Customer Management right now");
            await Expect(page.Locator("#issue-button")).ToBeEnabledAsync();
            // Each reason has its own words, and none of them stops the work.
            apps.Answers[FakeApps.PartnersUrl] = (HttpStatusCode.Forbidden, "");
            foreach (var (status, body, text) in new[]
            {
                (HttpStatusCode.Forbidden, "", "You do not have access to Customer Management"),
                (HttpStatusCode.Unauthorized, "", "Sign in again with single sign-on"),
                // Another customer than the one that was asked for, as an app that does not know the lookup gives.
                (HttpStatusCode.OK, FakeApps.Customers, "The version of Customer Management is too old"),
                (HttpStatusCode.OK, """{"contract": 1, "app": "customer-management", "name": "Customer Management", "items": []}""", "Customer Management did not give this customer"),
            })
            {
                apps.Answers[FakeApps.CustomersUrl] = (status, body);
                await check.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
                await Expect(check).ToContainTextAsync(text);
                await Expect(page.Locator("#issue-button")).ToBeEnabledAsync();
            }
            apps.Answers[FakeApps.CustomersUrl] = (HttpStatusCode.OK, remaining.Replace("040 123 4567", "050 765 4321", StringComparison.Ordinal));
            await check.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
            await Expect(check).ToContainTextAsync("Now: 050 765 4321");

            // The person knows better, and goes on with what the draft has.
            await check.GetByRole(AriaRole.Link).ClickAsync();
            // The page of the draft has the same button to keep the details, so the form must be there first.
            await Expect(page.Locator("#take-changes")).ToBeEnabledAsync();
            await check.GetByRole(AriaRole.Button, new() { Name = "Keep the draft's details" }).ClickAsync();
            await Expect(check).ToContainTextAsync("The draft keeps the details it has.");
            await Expect(page.Locator("#take-changes")).ToHaveCountAsync(0);
            await page.FillAsync("#e-contact", "Somebody Else");
            await page.ClickAsync("#save");
            await Expect(check).ToContainTextAsync("On the draft: Somebody Else");
            await page.ClickAsync("#issue-button");

            // An issued invoice has what it was issued with, and nobody is asked about it any more.
            await Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("1001");
            await Expect(check).ToHaveCountAsync(0);
            apps.Requests.Clear();
            await page.ReloadAsync();
            await Expect(page.Locator("#payment-form button[type=submit]")).ToBeEnabledAsync();
            Assert.Empty(apps.Requests);
            Assert.Equal(("040 123 4567", "Somebody Else"), ((await invoices.GetAsync(eero, id)).Invoice.Buyer.Phone, (await invoices.GetAsync(eero, id)).Invoice.Buyer.ContactPerson));
            Assert.Empty(problems);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"{e.Message}\n{string.Join('\n', problems)}\n--- {page.Url}\n{await page.Locator("body").InnerTextAsync()}", e);
        }
    }
}
