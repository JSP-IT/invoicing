using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Invoicing.Tests;

/// <summary>The whole work of an organisation in a real browser: Google Chrome by default, or the channel in INV_TEST_BROWSER.</summary>
public sealed partial class BrowserTests
{
    [Fact]
    public async Task An_invoice_is_made_issued_paid_and_credited_and_a_viewer_reads_it()
    {
        await using var app = new WebApp();
        await app.InitializeAsync();
        app.UseKestrel(0);
        app.StartServer();
        var address = app.ClientOptions.BaseAddress.ToString();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = Environment.GetEnvironmentVariable("INV_TEST_BROWSER") ?? "chrome" });
        var problems = new List<string>();
        var pages = new List<IPage>();

        async Task<IPage> OpenAsync()
        {
            var context = await browser.NewContextAsync(new() { BaseURL = address, Locale = "en-GB", ViewportSize = new() { Width = 1280, Height = 900 } });
            context.SetDefaultTimeout(15_000);
            var page = await context.NewPageAsync();
            page.Console += (_, m) =>
            {
                if (m.Type == "error")
                {
                    problems.Add(m.Text);
                }
            };
            page.PageError += (_, e) => problems.Add(e);
            pages.Add(page);
            return page;
        }

        async Task<IPage> SignInAsync(string email)
        {
            var page = await OpenAsync();
            await page.GotoAsync("/login");
            await page.FillAsync("#email", email);
            await page.FillAsync("#password", WebApp.Password);
            await page.ClickAsync("button.btn-block");
            await Expect(page.Locator("#i-search")).ToBeVisibleAsync();
            return page;
        }

        try
        {
            // The first administrator sets the organisation up.
            var admin = await OpenAsync();
            await admin.GotoAsync("/");
            await Expect(admin).ToHaveURLAsync(SetupUrl());
            await admin.FillAsync("#name", "Ada Admin");
            await admin.FillAsync("#email", "ada@example.com");
            await admin.FillAsync("#password", WebApp.Password);
            await admin.ClickAsync("button.btn-block");
            foreach (var (name, email, role) in new[] { ("Eero Editor", "eero@example.com", "Editor"), ("Veera Viewer", "veera@example.com", "Viewer") })
            {
                await admin.FillAsync("#u-name", name);
                await admin.FillAsync("#u-email", email);
                await admin.SelectOptionAsync("#u-role", role);
                await admin.FillAsync("#u-password", WebApp.Password);
                await admin.ClickAsync("form .btn-primary");
                await Expect(admin.GetByRole(AriaRole.Cell, new() { Name = email })).ToBeVisibleAsync();
            }

            // A draft can be made at once, but not issued before the seller's details are there.
            var eero = await SignInAsync("eero@example.com");
            await eero.GetByRole(AriaRole.Link, new() { Name = "New invoice" }).ClickAsync();
            await eero.FillAsync("#e-name", "Acme Oy");
            await eero.FillAsync("#e-business", "1234567-8");
            await eero.FillAsync("#e-address", "Ostajankuja 2\n00200 Helsinki");
            await eero.CheckAsync("#e-register");
            await eero.FillAsync("#e-title", "Club room renovation");
            if (await eero.Locator("#r-name-0").CountAsync() == 0)
            {
                await eero.ClickAsync("#add-row");
            }
            await eero.FillAsync("#r-name-0", "Painting");
            await eero.FillAsync("#r-quantity-0", "24");
            await eero.FillAsync("#r-unit-0", "h");
            await eero.FillAsync("#r-price-0", "62.00");
            await eero.SelectOptionAsync("#r-vat-0", "25.5");
            await eero.ClickAsync("#add-row");
            await eero.FillAsync("#r-name-1", "Paint");
            await eero.FillAsync("#r-price-1", "99,995");
            await eero.SelectOptionAsync("#r-vat-1", "25.5");
            await eero.FillAsync("#r-discount-1", "10");
            await eero.FocusAsync("#r-name-1");
            // 1,488.00 and 90.00 (89.9955), with VAT.
            await Expect(eero.Locator("#invoice-form")).ToContainTextAsync("€1,980.39");
            await Shot(eero, "edit");
            await eero.ClickAsync("#save");
            await Expect(eero.Locator("#issue-problems")).ToBeVisibleAsync();
            await Expect(eero.Locator("#issue-button")).ToHaveCountAsync(0);

            await admin.GotoAsync("/admin/settings");
            await admin.FillAsync("#s-name", "Seller Ltd");
            await admin.FillAsync("#s-business", "7654321-0");
            await admin.FillAsync("#s-vatid", "FI76543210");
            await admin.FillAsync("#s-address", "Myyjänkatu 1\n00100 Helsinki");
            await admin.FillAsync("#s-iban", "FI21 1234 5600 0007 85");
            await admin.ClickAsync("#settings-form .btn-primary");
            await Expect(admin.GetByRole(AriaRole.Status).First).ToBeVisibleAsync();

            await eero.ReloadAsync();
            await eero.ClickAsync("#issue-button");
            await Expect(eero.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("1001");
            await Expect(eero.Locator("#open-amount")).ToContainTextAsync("€1,980.39");
            await Expect(eero.GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true })).ToHaveCountAsync(0);

            // A payment is recorded with the keyboard alone, removed with a reason and recorded again.
            await eero.FillAsync("#p-amount", "980.39");
            await eero.FillAsync("#p-note", "Bank");
            await eero.Keyboard.PressAsync("Enter");
            await Expect(eero.Locator("#open-amount")).ToContainTextAsync("€1,000.00");
            await eero.GetByRole(AriaRole.Button, new() { Name = "Remove the payment €980.39" }).ClickAsync();
            await eero.FillAsync("#p-reason", "Of another invoice");
            await eero.ClickAsync("#payments .btn-danger");
            await Expect(eero.Locator("#payments")).ToContainTextAsync("Removed by Eero Editor: Of another invoice");
            await Expect(eero.Locator("#open-amount")).ToContainTextAsync("€1,980.39");
            await Shot(eero, "invoice");

            // The paint was not used: the credit note gets the next number.
            await eero.GetByRole(AriaRole.Link, new() { Name = "Credit", Exact = true }).ClickAsync();
            await eero.GetByLabel("Credit of the row Paint", new() { Exact = true }).FillAsync("90");
            await eero.FillAsync("#c-reason", "The paint was not used.");
            await eero.GetByRole(AriaRole.Button, new() { Name = "Make the credit note" }).ClickAsync();
            await Expect(eero.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("1002");
            await eero.GetByRole(AriaRole.Link, new() { Name = "1001", Exact = true }).First.ClickAsync();
            await Expect(eero.Locator("#open-amount")).ToContainTextAsync("€1,867.44");

            // The viewer finds the invoice and gets its PDF and the CSV of the period, but no buttons to change anything.
            var veera = await SignInAsync("veera@example.com");
            await veera.FillAsync("#i-search", "acme");
            await veera.Keyboard.PressAsync("Enter");
            await veera.GetByRole(AriaRole.Link, new() { Name = "1001", Exact = true }).ClickAsync();
            await Expect(veera.Locator("#open-amount")).ToContainTextAsync("€1,867.44");
            await Expect(veera.Locator("#payment-form")).ToHaveCountAsync(0);
            var pdf = await veera.APIRequest.GetAsync(new Uri(veera.Url).AbsolutePath + "/invoice.pdf");
            Assert.Equal(("application/pdf", "%PDF-"), (pdf.Headers["content-type"], System.Text.Encoding.ASCII.GetString(await pdf.BodyAsync(), 0, 5)));
            if (Shots is { } folder)
            {
                await File.WriteAllBytesAsync(Path.Combine(folder, "invoice.pdf"), await pdf.BodyAsync());
            }
            await veera.ClickAsync("nav a[href='/reports']");
            await veera.FillAsync("#r-from", "2027-02-01");
            await veera.FillAsync("#r-to", "2027-02-28");
            await veera.GetByRole(AriaRole.Button, new() { Name = "Show" }).ClickAsync();
            await Expect(veera.GetByRole(AriaRole.Link, new() { Name = "1002", Exact = true })).ToBeVisibleAsync();
            // The invoices are there already for the period the page opened with, so the link tells when the chosen one is shown.
            await Expect(veera.Locator("#r-invoices-csv")).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("from=2027-02-01&to=2027-02-28"));
            var download = await veera.RunAndWaitForDownloadAsync(() => veera.ClickAsync("#r-invoices-csv"));
            Assert.Equal("invoices-2027-02-01-2027-02-28.csv", download.SuggestedFilename);
            var lines = await File.ReadAllLinesAsync(await download.PathAsync());
            Assert.Equal(3, lines.Length);
            Assert.StartsWith("1001,Invoice,2027-02-10,", lines[1], StringComparison.Ordinal);

            // On a phone nothing is wider than the screen.
            await eero.SetViewportSizeAsync(390, 844);
            foreach (var (address1, sign) in new[] { ("/", "#i-search"), ("/invoices/1", "#open-amount"), ("/invoices/1/credit", "#credit-all"), ("/invoices/new", "#save"), ("/customers", "#new-customer"), ("/reports", "#r-from") })
            {
                await eero.GotoAsync(address1);
                await Expect(eero.Locator(sign)).ToBeVisibleAsync();
                await Shot(eero, "phone" + address1.Replace('/', '-'));
                Assert.Equal([], (await TooWideAsync(eero)).Select(e => $"{address1}: {e}"));
            }
            Assert.Empty(problems);
        }
        catch (Exception e)
        {
            var state = new List<string>();
            foreach (var page in pages)
            {
                state.Add($"--- {page.Url}\n{await page.Locator("body").InnerTextAsync()}");
            }
            throw new InvalidOperationException($"{e.Message}\nConsole: {string.Join('\n', problems)}\n{string.Join('\n', state)}", e);
        }
    }

    private static Task<string[]> TooWideAsync(IPage page) => page.EvaluateAsync<string[]>("""
        document.documentElement.scrollWidth <= window.innerWidth ? []
            : [...document.querySelectorAll('body *')].filter(e => e.getBoundingClientRect().right > window.innerWidth + 1).map(e => `${e.tagName}.${e.className}`)
        """);

    private static string? Shots => Environment.GetEnvironmentVariable("INV_TEST_SHOTS");

    private static async Task Shot(IPage page, string name)
    {
        if (Shots is { } folder)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = true });
        }
    }

    [GeneratedRegex("/setup$")]
    private static partial Regex SetupUrl();
}
