using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

/// <summary>What the dashboard is told, from Wednesday 10 February 2027, 12:00 in Helsinki.</summary>
public sealed class SuiteReaderTests : IAsyncLifetime
{
    private const string Url = "https://invoicing.example.com";

    private static readonly DateTime LongAgo = StartTime.UtcDateTime.AddDays(-60);

    private TestApp app = null!;
    private SuiteReader reader = null!;
    private Actor eero = null!;
    private Actor sanna = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        await app.SellerAsync();
        reader = new(app.Services.GetRequiredService<IDbContextFactory<InvoicingDbContext>>(), app.Clocks, new SuiteSettings { PublicUrl = Url });
        eero = await app.PersonAsync("Eero");
        sanna = await app.PersonAsync("Sanna");
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<SuiteCaller> CallerAsync(Actor actor, string language = "en")
    {
        await using var db = await app.DbAsync();
        return new(await db.Users.AsNoTracking().SingleAsync(u => u.Id == actor.UserId), language);
    }

    private static TimeZoneInfo Zone(string id = "Europe/Helsinki") => TimeZoneInfo.FindSystemTimeZoneById(id);

    private async Task<List<(string Id, int Value, string Tone, string Url)>> SummaryAsync(Actor actor) =>
        [.. (await reader.SummaryAsync(await CallerAsync(actor), default)).Select(i => (i.Id, i.Value, i.Tone, i.Url))];

    private async Task<List<FeedItem>> FeedAsync(Actor actor, DateOnly? day = null, string zone = "Europe/Helsinki") =>
        await reader.FeedAsync(await CallerAsync(actor), day ?? Today, app.Clocks.In(Zone(zone)), default);

    private async Task<List<FeedItem>> AgendaAsync(Actor actor, bool all = true, string language = "en") =>
        await reader.AgendaAsync(await CallerAsync(actor, language), Today.AddDays(-30), Today.AddDays(60), app.Clocks.In(Zone()), all, default);

    private async Task<List<NotificationItem>> NotificationsAsync(Actor actor, DateTime? since = null)
    {
        var caller = await CallerAsync(actor);
        var items = await reader.NotificationsAsync(caller, since ?? LongAgo, default);
        var kinds = SuiteReader.Kinds(caller).Select(k => k.Id).ToList();
        Assert.All(items, i => Assert.Contains(i.Kind, kinds));
        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
        return items;
    }

    private async Task<Invoice> IssuedAsync(Actor actor, int term, decimal price = 100m)
    {
        var form = Form(price);
        form.PaymentTermDays = term;
        return await app.IssuedAsync(actor, form);
    }

    private Task PayAsync(Actor actor, Invoice invoice, decimal amount) => app.Invoices.AddPaymentAsync(actor, invoice.Id, DateOnly.FromDateTime(app.Clocks.UtcNow), amount, null);

    [Theory]
    [InlineData(UserRole.Viewer)]
    [InlineData(UserRole.Editor)]
    [InlineData(UserRole.Admin)]
    public async Task The_numbers_of_every_role_are_those_of_the_agenda_and_of_the_list(UserRole role)
    {
        var me = await app.PersonAsync("Me", role);
        Assert.Equal([("overdue", 0, "neutral", Url + "/?filter=overdue"), ("unpaid", 0, "neutral", Url + "/?filter=unpaid"), ("drafts", 0, "neutral", Url + "/?filter=drafts")], await SummaryAsync(me));

        await IssuedAsync(eero, 3);
        await IssuedAsync(sanna, 0);
        await PayAsync(eero, await IssuedAsync(eero, 5), 25.5m);
        await PayAsync(eero, await IssuedAsync(eero, 5), 125.5m);
        await IssuedAsync(eero, 30);
        await app.Invoices.SaveDraftAsync(eero, null, 0, Form(1m));
        app.Time.Now = StartTime.AddDays(5);

        Assert.Equal([("overdue", 2, "danger", Url + "/?filter=overdue"), ("unpaid", 4, "neutral", Url + "/?filter=unpaid"), ("drafts", 1, "neutral", Url + "/?filter=drafts")], await SummaryAsync(me));
        var agenda = await AgendaAsync(me);
        Assert.Equal(["danger", "danger", "warning", "neutral"], agenda.Select(i => i.Tone));
        foreach (var (filter, tones) in new[] { (InvoiceFilter.Overdue, new[] { "danger" }), (InvoiceFilter.Unpaid, ["danger", "warning", "neutral"]) })
        {
            Assert.Equal((await app.Invoices.ListAsync(me, filter, null, 0)).Items.Select(i => $"due:{i.Id}").Order(), agenda.Where(i => tones.Contains(i.Tone)).Select(i => i.Id).Order());
        }
        // Everybody sees every invoice, but only those that the person made are theirs.
        Assert.All(agenda, i => Assert.False(i.Mine));
        Assert.Empty(await AgendaAsync(me, all: false));
        Assert.Equal([false, true, true, true], (await AgendaAsync(eero)).Select(i => i.Mine));
        Assert.Equal(3, (await AgendaAsync(eero, all: false)).Count);
        Assert.All(await AgendaAsync(eero, all: false), i => Assert.True(i.Mine));
    }

    [Fact]
    public async Task An_overdue_invoice_stays_on_its_day_until_it_has_been_paid()
    {
        var invoice = await IssuedAsync(eero, 7);
        app.Time.Now = StartTime.AddDays(40);
        var late = Assert.Single(await AgendaAsync(eero, language: "fi"));
        Assert.Equal(($"due:{invoice.Id}", "agenda", "2027-02-17T00:00:00+02:00", true, "danger", $"{Url}/invoices/{invoice.Id}", true), (late.Id, late.Kind, late.Time, late.AllDay, late.Tone, late.Url, late.Mine));
        Assert.Contains("1001", late.Title, StringComparison.Ordinal);
        Assert.Contains("Acme Oy", late.Title, StringComparison.Ordinal);
        Assert.Equal("125,50 € · Work", late.Detail);
        await PayAsync(sanna, invoice, 100m);
        Assert.Equal("25,50 € · Work", Assert.Single(await AgendaAsync(eero, language: "fi")).Detail);
        await PayAsync(sanna, invoice, 25.5m);
        Assert.Empty(await AgendaAsync(eero));

        // And a credited one goes the same way.
        var other = await IssuedAsync(eero, 0);
        Assert.Single(await AgendaAsync(eero));
        await app.Invoices.CreditAsync(eero, other.Id, [new(other.Rows[0].Id, 100m)], "Mistake", false);
        Assert.Empty(await AgendaAsync(eero));
    }

    [Fact]
    public async Task The_feed_has_what_others_did_on_that_day_in_the_given_time_zone()
    {
        var invoice = await IssuedAsync(eero, 14);
        Assert.Empty(await FeedAsync(eero));
        var issued = Assert.Single(await FeedAsync(sanna));
        Assert.Equal(("activity", "2027-02-10T12:00:00+02:00", false, "Eero", "neutral", $"{Url}/invoices/{invoice.Id}", false), (issued.Kind, issued.Time, issued.AllDay, issued.Detail, issued.Tone, issued.Url, issued.Mine));
        Assert.StartsWith("step:", issued.Id, StringComparison.Ordinal);

        // 22:30 UTC is already the next day in Helsinki, but not in London.
        app.Time.Now = new(2027, 2, 10, 22, 30, 0, TimeSpan.Zero);
        await app.Invoices.AddPaymentAsync(sanna, invoice.Id, Today, 20m, null);
        Assert.Empty(await FeedAsync(eero));
        var paid = Assert.Single(await FeedAsync(eero, Today.AddDays(1)));
        Assert.Equal(("2027-02-11T00:30:00+02:00", "good", true), (paid.Time, paid.Tone, paid.Mine));
        Assert.Equal(["2027-02-10T22:30:00+00:00"], (await FeedAsync(eero, zone: "Europe/London")).Select(i => i.Time));
        // The due date is there too, first, and the same item as on the agenda.
        Assert.Equal([$"due:{invoice.Id}"], (await FeedAsync(eero, Today.AddDays(14))).Select(i => i.Id));
        Assert.Equal(await AgendaAsync(eero), await FeedAsync(eero, Today.AddDays(14)));

        // Nothing from the future.
        app.Time.Now = StartTime;
        Assert.Empty(await FeedAsync(eero, Today.AddDays(1)));
    }

    [Fact]
    public async Task Notifications_are_of_the_persons_own_invoices_and_have_stable_ids()
    {
        var invoice = await IssuedAsync(eero, 2);
        app.Time.Now = StartTime.AddDays(2);
        Assert.Empty(await NotificationsAsync(eero));
        app.Time.Now = StartTime.AddDays(10);
        // Overdue from the day after the due date, 00:00 in the person's time zone.
        var late = Assert.Single(await NotificationsAsync(eero));
        Assert.Equal(($"overdue:{invoice.Id}", "invoice_overdue", "warning", "2027-02-13T00:00:00+02:00", $"{Url}/invoices/{invoice.Id}"), (late.Id, late.Kind, late.Severity, late.Time, late.Url));
        Assert.Single(await NotificationsAsync(eero, new(2027, 2, 12, 22, 0, 0, DateTimeKind.Utc)));
        Assert.Empty(await NotificationsAsync(eero, new(2027, 2, 12, 22, 0, 1, DateTimeKind.Utc)));
        Assert.Empty(await NotificationsAsync(sanna));

        await PayAsync(sanna, invoice, 125.5m);
        var paid = Assert.Single(await NotificationsAsync(eero));
        Assert.Equal(($"paid:{invoice.Id}", "invoice_paid", "info", "Sanna", "2027-02-20T12:00:00+02:00"), (paid.Id, paid.Kind, paid.Severity, paid.Detail, paid.Time));
        Assert.Empty(await NotificationsAsync(eero, StartTime.UtcDateTime.AddDays(10).AddSeconds(1)));
        // What the person recorded is not news to them.
        await PayAsync(eero, await IssuedAsync(eero, 2), 125.5m);
        Assert.Single(await NotificationsAsync(eero));
    }

    [Fact]
    public void Every_kind_and_feed_text_exists_in_both_languages()
    {
        foreach (var language in Text.Languages)
        {
            var texts = Text.All(language);
            Assert.All(new[] { SuiteReader.Overdue, SuiteReader.Paid }, k => Assert.Contains("suite.kind." + k, texts));
            Assert.All(new[] { "invoice_issued", "invoice_credited", "invoice_received", "payment_added" }, k => Assert.Contains("suite.feed." + k, texts));
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("2026-11-12T08:00:00Z", true)]
    [InlineData("2026-11-12t08:00:00.5+02:00", true)]
    [InlineData("2026-11-12", false)]
    [InlineData("2026-11-12T08:00:00", false)]
    [InlineData("2026-13-12T08:00:00Z", false)]
    [InlineData("yesterday", false)]
    public void Since_is_an_rfc_3339_time(string? since, bool valid) => Assert.Equal(valid, SuiteApi.TryGetSince(since, StartTime.UtcDateTime, out _));
}

public sealed class SuiteEndpointTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private async Task<HttpResponseMessage> GetAsync(string url, string? token, string language = "en")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, UriKind.Relative));
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Accept-Language", language);
        return await fixture.App.Client().SendAsync(request);
    }

    private string Token(string name, params string[] roles) => fixture.Provider.Sign(FakeOidcProvider.Person("sub-" + name, name + "@example.com", roles));

    [Theory]
    [InlineData("/api/suite/summary", "items")]
    [InlineData("/api/suite/feed?date=2027-02-10&tz=Europe/Helsinki", "items")]
    [InlineData("/api/suite/agenda?from=2027-02-10&to=2027-02-11&scope=all", "items")]
    [InlineData("/api/suite/notifications?since=2027-01-01T00:00:00Z", "kinds")]
    [InlineData("/api/suite/invoiced-time?from=2027-01-01&to=2027-01-31", "items")]
    public async Task An_endpoint_checks_the_token_and_the_role_and_answers_in_both_languages(string url, string list)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(url, Token("nobody", "guest"))).StatusCode);

        // The dashboard's token is for several clients.
        var claims = FakeOidcProvider.Person("sub-lead", "lead@example.com", "editor");
        claims["aud"] = new[] { "suite-portal", FakeOidcProvider.ClientId };
        var labels = new List<string>();
        foreach (var language in new[] { "en", "fi" })
        {
            var response = await GetAsync(url, fixture.Provider.Sign(claims), language);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((1, "invoicing"), (body.GetProperty("contract").GetInt32(), body.GetProperty("app").GetString()));
            labels.Add(body.GetProperty(list).ToString());
        }
        Assert.True((list == "items" && !url.Contains("summary", StringComparison.Ordinal)) || labels[0] != labels[1]);

        // The first request adds the person, but it is not a sign-in.
        await using var db = await fixture.App.DbAsync();
        var user = await db.Users.SingleAsync(u => u.OidcSubject == "sub-lead");
        Assert.Equal((UserRole.Editor, (DateTime?)null), (user.Role, user.LastLoginUtc));
    }

    [Theory]
    [InlineData("/api/suite/feed?date=10.2.2027")]
    [InlineData("/api/suite/feed?date=2027-02-30")]
    [InlineData("/api/suite/feed?date=2027-02-10&tz=Mars/Olympus")]
    [InlineData("/api/suite/agenda")]
    [InlineData("/api/suite/agenda?from=2027-02-10")]
    [InlineData("/api/suite/agenda?from=2027-02-10&to=2027-02-30")]
    [InlineData("/api/suite/agenda?from=2027-02-10&to=2027-02-09")]
    [InlineData("/api/suite/agenda?from=2027-02-10&to=2027-05-14")]
    [InlineData("/api/suite/agenda?from=2027-02-10&to=2027-02-10&tz=Mars/Olympus")]
    [InlineData("/api/suite/notifications?since=yesterday")]
    public async Task A_bad_parameter_is_refused(string url)
    {
        var response = await GetAsync(url, Token("params", "viewer"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await SingleSignOnTests.ProblemAsync(response, "validation");
    }

    [Fact]
    public async Task The_agenda_tells_its_period_and_the_longest_one_is_92_days()
    {
        var response = await GetAsync("/api/suite/agenda?from=2027-02-10&to=2027-05-13&scope=other", Token("agenda", "viewer"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("2027-02-10", "2027-05-13", 0), (body.GetProperty("from").GetString(), body.GetProperty("to").GetString(), body.GetProperty("items").GetArrayLength()));
    }

    [Fact]
    public async Task The_provider_must_be_reachable_the_first_time()
    {
        using var down = new FakeOidcProvider { Unreachable = true };
        await using var app = await WebApp.StartAsync(down, FakeOidcProvider.Settings(localLogin: false));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/suite/summary", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", down.Sign(FakeOidcProvider.Person("sub-x", "x@example.com", "viewer")));
        var response = await app.Client().SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await SingleSignOnTests.ProblemAsync(response, "unavailable");
    }
}
