#:package Microsoft.Playwright@1.66.1
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property RestorePackagesWithLockFile=false
#:property ManagePackageVersionsCentrally=false

// Takes the README's screenshots with Google Chrome, in English (docs/screenshots) or Finnish (docs/screenshots/fi, the
// same names). Start the application with the sample data in the same language (DEFAULT_LANGUAGE) first:
//   dotnet run scripts/screenshots.cs http://localhost:8080 en
using Microsoft.Playwright;

if (args is not [var address, "en" or "fi"])
{
    Console.Error.WriteLine("Usage: dotnet run scripts/screenshots.cs <address> en|fi");
    return 1;
}
var language = args[1];
var folder = Path.Combine(Directory.GetCurrentDirectory(), "docs", "screenshots", language == "fi" ? "fi" : "");
using var playwright = await Playwright.CreateAsync();
// Chrome takes the format of its time fields from the environment.
await using var browser = await playwright.Chromium.LaunchAsync(new()
{
    Channel = "chrome",
    Env = new Dictionary<string, string>(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
        .Select(e => KeyValuePair.Create((string)e.Key, (string)e.Value!)).Where(e => e.Key != "LANGUAGE"))
    { ["LANGUAGE"] = language == "fi" ? "fi" : "en_GB" },
});

async Task<IPage> SignInAsync(string user, ColorScheme theme = ColorScheme.Light, int width = 1280)
{
    var context = await browser.NewContextAsync(new() { BaseURL = address, ColorScheme = theme, Locale = language == "fi" ? "fi-FI" : "en-GB", ViewportSize = new() { Width = width, Height = 800 } });
    var page = await context.NewPageAsync();
    await page.GotoAsync("/login");
    await page.FillAsync("#email", user + "@example.com");
    await page.FillAsync("#password", "sample-password");
    await page.ClickAsync("button.btn-block");
    await page.WaitForSelectorAsync("fieldset.ready:enabled");
    if (await page.EvaluateAsync<string>("document.documentElement.lang") != language)
    {
        throw new InvalidOperationException($"The application is not in the language {language}: set DEFAULT_LANGUAGE.");
    }
    return page;
}

async Task ShootAsync(IPage page, string url, string name, bool fullPage = true)
{
    await page.GotoAsync(url);
    await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = fullPage });
    Console.WriteLine(name);
}

// The sample invoices are found by their state, because their texts are in the language of the data.
async Task<string> FindAsync(IPage page, string filter)
{
    await page.GotoAsync("/?filter=" + filter);
    return (await page.Locator(".invoices tbody a").First.GetAttributeAsync("href"))!;
}

var editor = await SignInAsync("editor");
await ShootAsync(editor, "/", "invoices");
var overdue = await FindAsync(editor, "overdue");
await ShootAsync(editor, overdue, "invoice");
await ShootAsync(editor, overdue + "/credit", "credit");
var draft = await FindAsync(editor, "drafts");
// As tall as the form: the save button stays at the bottom of the window.
await editor.SetViewportSizeAsync(1280, 1900);
await ShootAsync(editor, draft + "/edit", "edit");
await ShootAsync(await SignInAsync("editor", ColorScheme.Dark), overdue, "invoice-dark");
await ShootAsync(await SignInAsync("editor", width: 390), "/", "invoices-phone");
await ShootAsync(await SignInAsync("admin"), "/admin/settings", "settings");

// The first page of the PDF, drawn with pdftoppm (poppler-utils).
var pdf = Path.GetTempFileName();
await File.WriteAllBytesAsync(pdf, await (await editor.APIRequest.GetAsync(address + overdue + "/invoice.pdf")).BodyAsync());
using (var draw = System.Diagnostics.Process.Start("pdftoppm", ["-r", "90", "-png", "-singlefile", pdf, Path.Combine(folder, "pdf")]))
{
    await draw.WaitForExitAsync();
}
File.Delete(pdf);
Console.WriteLine("pdf");
return 0;
