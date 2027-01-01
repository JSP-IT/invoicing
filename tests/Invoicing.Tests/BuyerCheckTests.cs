using Invoicing.Domain;
using Invoicing.Suite;
using Invoicing.Work;
using Microsoft.Extensions.DependencyInjection;

namespace Invoicing.Tests;

/// <summary>What is told when the customer's details on a draft and in the app that they came from are not the same.</summary>
public sealed class BuyerDetailsTests
{
    private static Buyer Copied() => new()
    {
        Name = "Asunto Oy Koivurinne",
        BusinessId = "1234567-8",
        CustomerNumber = "1012",
        VatId = "FI12345678",
        ContactPerson = "Anna Laine",
        Email = "invoices@example.com",
        Phone = "040 123 4567",
        Address = "Koivukuja 3\n00100 Helsinki",
    };

    private static DirectoryCustomer Same() => new("Asunto Oy Koivurinne")
    {
        App = "customer-management",
        Id = "customer:12",
        Url = "https://customers.example.com/customers/12",
        BusinessId = "1234567-8",
        CustomerNumber = "1012",
        ContactPerson = "Anna Laine",
        Email = "anna.laine@example.com",
        BillingEmail = "invoices@example.com",
        Phone = "040 123 4567",
        Address = "Koivukuja 3\n00100 Helsinki",
        BillingAddress = "",
        PaymentTermDays = 30,
    };

    [Fact]
    public void The_same_details_are_no_change_in_whichever_way_they_are_written()
    {
        var buyer = Copied();
        Assert.Empty(BuyerDetails.Changes(buyer, Same()));
        buyer.Address = "  Koivukuja 3 \r\n00100 Helsinki\r\n\r\n";
        buyer.Name += " ";
        Assert.Empty(BuyerDetails.Changes(buyer, Same()));
        // A billing address that repeats the address is the same as none.
        buyer.BillingAddress = "Koivukuja 3\n00100 Helsinki";
        Assert.Empty(BuyerDetails.Changes(buyer, Same()));
        Assert.Empty(BuyerDetails.Changes(Copied(), Same() with { BillingAddress = "Koivukuja 3\n00100 Helsinki" }));
    }

    [Fact]
    public void Every_changed_detail_is_told_with_the_earlier_and_the_current_one()
    {
        var now = new DirectoryCustomer("Koivurinne Oy")
        {
            BusinessId = "7654321-0",
            CustomerNumber = "2012",
            ContactPerson = "Aino Virtanen",
            Email = "office@example.com",
            BillingEmail = "",
            Phone = "050 765 4321",
            Address = "Koivukuja 5\n00100 Helsinki",
            BillingAddress = "PL 5\n00101 Helsinki",
        };
        Assert.Equal(
        [
            new("customer.name", "Asunto Oy Koivurinne", "Koivurinne Oy"),
            new("customer.business_id", "1234567-8", "7654321-0"),
            new("customer.number", "1012", "2012"),
            new("customer.address", "Koivukuja 3\n00100 Helsinki", "Koivukuja 5\n00100 Helsinki"),
            new("customer.billing_address", "Koivukuja 3\n00100 Helsinki", "PL 5\n00101 Helsinki"),
            new("customer.contact", "Anna Laine", "Aino Virtanen"),
            new("customer.email", "invoices@example.com", "office@example.com"),
            new("customer.phone", "040 123 4567", "050 765 4321"),
        ], BuyerDetails.Changes(Copied(), now));
    }

    [Fact]
    public void A_detail_that_is_empty_or_missing_in_the_app_is_not_a_change_and_stays()
    {
        var buyer = Copied();
        buyer.BillingAddress = "PL 5\n00101 Helsinki";
        var missing = new DirectoryCustomer("Asunto Oy Koivurinne") { App = "contract-reminder", Id = "partner:3" };
        var empty = missing with { BusinessId = "", CustomerNumber = "", ContactPerson = "", Email = "", BillingEmail = "", Phone = "", Address = "", BillingAddress = "" };
        foreach (var little in new[] { missing, empty })
        {
            Assert.Empty(BuyerDetails.Changes(buyer, little));
            // Also when another detail is taken.
            var taken = BuyerDetails.Current(buyer, little with { Name = "Koivurinne Oy" });
            Assert.Equal(("Koivurinne Oy", "1234567-8", "1012", "Anna Laine"), (taken.Name, taken.BusinessId, taken.CustomerNumber, taken.ContactPerson));
            Assert.Equal(("invoices@example.com", "040 123 4567", "Koivukuja 3\n00100 Helsinki", "PL 5\n00101 Helsinki"), (taken.Email, taken.Phone, taken.Address, taken.BillingAddress));
        }
    }

    [Fact]
    public void Taking_the_details_leaves_nothing_to_tell_and_the_payment_term_as_it_is()
    {
        var form = new InvoiceForm { CustomerId = 7, Buyer = Copied(), BuyerSource = new() { App = "customer-management", Id = "customer:3", Title = "Old" }, PaymentTermDays = 7 };
        // The billing address was written out as the same, and goes with the address to the new one.
        form.Buyer.BillingAddress = form.Buyer.Address;
        var now = Same() with { Name = "Koivurinne Oy", Address = "Koivukuja 5\n00100 Helsinki", ContactPerson = "" };
        form.Take(now);
        Assert.Empty(BuyerDetails.Changes(form.Buyer, now));
        Assert.Equal(("Koivurinne Oy", "Koivukuja 5\n00100 Helsinki", null, "Anna Laine", "FI12345678"), (form.Buyer.Name, form.Buyer.Address, form.Buyer.BillingAddress, form.Buyer.ContactPerson, form.Buyer.VatId));
        // The record that is left after a merge, and the same customer of the register.
        Assert.Equal(("customer:12", "Koivurinne Oy", "https://customers.example.com/customers/12", 7, (int?)7), (form.BuyerSource.Id, form.BuyerSource.Title, form.BuyerSource.Url, form.PaymentTermDays, form.CustomerId));
    }

    /// <summary>The pages as they come from the server, before the browser is connected and anything is asked.</summary>
    [Fact]
    public async Task Only_a_draft_is_compared_and_only_for_those_who_can_change_it()
    {
        using var provider = new FakeOidcProvider();
        using var apps = new FakeApps();
        await using var app = await WebApp.StartAsync(provider, FakeApps.Settings(localLogin: true), apps.AddTo);
        await using (var db = await app.DbAsync())
        {
            await TestApp.SellerAsync(db);
        }
        var invoices = app.Services.GetRequiredService<InvoiceService>();
        var eero = await app.UserAsync("Eero");
        var editor = await app.SignInAsync(eero);
        var viewer = await app.SignInAsync(await app.UserAsync("Veera", UserRole.Viewer));
        async Task<int> DraftAsync(RecordRef source)
        {
            var form = TestApp.Form(100m);
            form.BuyerSource = source;
            return await invoices.SaveDraftAsync(Actor.For(eero), null, 0, form);
        }
        static async Task<bool> ComparesAsync(HttpClient client, string url) => (await client.GetStringAsync(url)).Contains("id=\"buyer-check\"", StringComparison.Ordinal);

        var linked = await DraftAsync(new() { App = "customer-management", Id = "customer:12" });
        Assert.True(await ComparesAsync(editor, $"/invoices/{linked}"));
        Assert.True(await ComparesAsync(editor, $"/invoices/{linked}/edit"));
        Assert.False(await ComparesAsync(viewer, $"/invoices/{linked}"));
        // A customer that was typed has no record to compare with, and an address alone is not one.
        foreach (var source in new RecordRef[] { new(), new() { App = "customer-management", Url = "https://customers.example.com/customers/12" } })
        {
            var typed = await DraftAsync(source);
            Assert.False(await ComparesAsync(editor, $"/invoices/{typed}"));
            Assert.False(await ComparesAsync(editor, $"/invoices/{typed}/edit"));
        }
        await invoices.IssueAsync(Actor.For(eero), linked, 1);
        Assert.False(await ComparesAsync(editor, $"/invoices/{linked}"));
        Assert.False(await ComparesAsync(editor, $"/invoices/{linked}/edit"));

        // The links of the example data are only for opening the page.
        var example = await DraftAsync(new() { App = "customer-management", Id = "customer:12" });
        await using (var db = await app.DbAsync())
        {
            (await db.Invoices.FindAsync(example))!.IsDemo = true;
            await db.SaveChangesAsync();
        }
        Assert.False(await ComparesAsync(editor, $"/invoices/{example}"));
        Assert.False(await ComparesAsync(editor, $"/invoices/{example}/edit"));
        // The page did not wait for any answer.
        Assert.Empty(apps.Requests);
    }

    [Fact]
    public async Task Alone_the_app_compares_nothing()
    {
        await using var app = await WebApp.StartAsync();
        var eero = await app.UserAsync("Eero");
        var form = TestApp.Form(100m);
        form.BuyerSource = new() { App = "customer-management", Id = "customer:12" };
        var id = await app.Services.GetRequiredService<InvoiceService>().SaveDraftAsync(Actor.For(eero), null, 0, form);
        Assert.DoesNotContain("buyer-check", await (await app.SignInAsync(eero)).GetStringAsync($"/invoices/{id}/edit"), StringComparison.Ordinal);
    }
}
