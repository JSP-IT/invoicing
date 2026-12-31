using System.Text;
using Invoicing.Core;
using Invoicing.Data;
using Invoicing.Domain;
using Invoicing.Reports;
using Invoicing.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using static Invoicing.Tests.TestApp;

namespace Invoicing.Tests;

public sealed class IssuingTests
{
    [Fact]
    public async Task A_draft_has_no_number_and_an_issued_invoice_has_everything()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(100m, 20.10m));
        var draft = await app.GetAsync(eero, id);
        Assert.Equal((InvoiceStatus.Draft, null, null, 120.10m, 30.63m, 150.73m), (draft.Status, draft.Number, draft.IssueDate, draft.NetTotal, draft.VatTotal, draft.GrossTotal));

        await app.Invoices.IssueAsync(eero, id, draft.Version);

        var issued = await app.GetAsync(eero, id);
        Assert.Equal((1001L, "1001", "10016"), (issued.Sequence, issued.Number, issued.ReferenceNumber));
        Assert.Equal((Today, Today.AddDays(14), "Eero"), (issued.IssueDate, issued.DueDate, issued.IssuedByName));
        Assert.Equal(("Seller Ltd", "FI2112345600000785"), (issued.Seller.Name, issued.Seller.Iban));
        Assert.Equal([(25.5m, 120.10m, 30.63m)], issued.Vat.Select(v => (v.Rate!.Value, v.Net, v.Vat)));
        Assert.Equal((InvoiceState.Issued, 150.73m), (issued.State(Today), issued.OpenAmount));
        Assert.Equal(InvoiceState.Overdue, issued.State(Today.AddDays(15)));
        Assert.Equal(InvoiceState.Issued, issued.State(Today.AddDays(14)));
        var (pdf, name) = await app.Invoices.PdfAsync(eero, id);
        Assert.Equal(("%PDF-", "invoice-1001.pdf"), (Encoding.ASCII.GetString(pdf, 0, 5), name.Replace("lasku", "invoice", StringComparison.Ordinal)));
        Assert.Equal((await app.Invoices.GetAsync(eero, id)).Sha256, InvoicePdf.Hash(pdf));
    }

    [Fact]
    public async Task Invoices_issued_at_the_same_moment_get_numbers_without_gaps()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var drafts = new List<int>();
        for (var i = 0; i < 24; i++)
        {
            drafts.Add(await app.Invoices.SaveDraftAsync(eero, null, 0, Form(i % 6 == 5 ? -1m : 10m)));
        }

        // Every sixth is refused, and takes no number with it.
        var results = await Task.WhenAll(drafts.Select(id => Task.Run(async () =>
        {
            try
            {
                return (await app.Invoices.IssueAsync(eero, id, 1)).Sequence;
            }
            catch (WorkException e) when (e.Key == "issue_total")
            {
                return null;
            }
        })));

        Assert.Equal(Enumerable.Range(1001, 20).Select(n => (long?)n), results.Where(r => r is not null).Order());
        await using var db = await app.DbAsync();
        Assert.Equal(1021, (await db.Settings.SingleAsync()).NextNumber);
    }

    [Fact]
    public async Task The_same_draft_is_issued_once()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            try
            {
                await app.Invoices.IssueAsync(eero, id, 1);
                return "issued";
            }
            catch (WorkException e)
            {
                return e.Key;
            }
        })));
        Assert.Single(results, "issued");
        Assert.All(results.Where(r => r != "issued"), r => Assert.True(r is "invoice_locked" or "conflict", r));
        await using var db = await app.DbAsync();
        Assert.Equal(1002, (await db.Settings.SingleAsync()).NextNumber);
        Assert.Equal(1, await db.InvoiceFiles.CountAsync());
    }

    [Fact]
    public async Task What_is_missing_is_told_and_nothing_is_issued()
    {
        await using var app = await CreateAsync();
        var eero = await app.PersonAsync("Eero");
        var form = Form();
        (form.Title, form.Buyer) = ("", new());
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, form);
        Assert.Equal(["issue_seller", "issue_iban", "issue_buyer", "issue_title", "issue_rows", "issue_total"], await app.Invoices.ProblemsAsync(await app.GetAsync(eero, id)));
        await RefusedAsync("issue_seller", () => app.Invoices.IssueAsync(eero, id, 1));

        await app.SellerAsync();
        async Task<IReadOnlyList<string>> ProblemsAsync(Action<InvoiceForm> change)
        {
            var changed = Form(100m);
            change(changed);
            return await app.Invoices.ProblemsAsync(await app.GetAsync(eero, await app.Invoices.SaveDraftAsync(eero, null, 0, changed)));
        }
        Assert.Empty(await ProblemsAsync(_ => { }));
        Assert.Equal(["issue_vat_missing"], await ProblemsAsync(f => f.Rows[0].VatRate = null));
        Assert.Equal(["issue_vat_day"], await ProblemsAsync(f => f.Rows[0].VatRate = 24m));
        // The rate is that of the day of delivery.
        Assert.Empty(await ProblemsAsync(f => (f.Rows[0].VatRate, f.DeliveryDate) = (24m, new(2024, 8, 31))));
        Assert.Equal(["issue_vat_day"], await ProblemsAsync(f => f.DeliveryDate = new(2024, 8, 31)));
        Assert.Equal(["issue_exempt_note"], await ProblemsAsync(f => f.Rows[0].VatKind = VatKind.Exempt));
        Assert.Empty(await ProblemsAsync(f => (f.Rows[0].VatKind, f.ExemptNote) = (VatKind.Exempt, "AVL 34 §")));
        Assert.Equal(["issue_vat_ids"], await ProblemsAsync(f => f.Rows[0].VatKind = VatKind.ReverseCharge));
        Assert.Empty(await ProblemsAsync(f => (f.Rows[0].VatKind, f.Buyer.VatId) = (VatKind.EuSupply, "SE123456789001")));

        await app.SellerAsync(vatRegistered: false);
        Assert.Equal(["issue_not_registered"], await ProblemsAsync(_ => { }));
        Assert.Empty(await ProblemsAsync(f => f.Rows[0].VatKind = VatKind.Exempt));
    }

    [Fact]
    public async Task Changes_made_by_somebody_else_are_not_lost()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        await app.Invoices.SaveDraftAsync(eero, id, 1, InvoiceForm.Of(await app.GetAsync(eero, id)));
        await RefusedAsync("conflict", () => app.Invoices.SaveDraftAsync(eero, id, 1, Form(20m)));
        await RefusedAsync("conflict", () => app.Invoices.IssueAsync(eero, id, 1));
        await RefusedAsync("conflict", () => app.Invoices.DeleteDraftAsync(eero, id, 1));
        await app.Invoices.IssueAsync(eero, id, 2);
        await RefusedAsync("invoice_locked", () => app.Invoices.SaveDraftAsync(eero, id, 4, Form(20m)));
        await RefusedAsync("invoice_locked", () => app.Invoices.DeleteDraftAsync(eero, id, 4));
    }

    [Fact]
    public async Task Rows_are_kept_moved_and_removed()
    {
        await using var app = await CreateAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(1m, 2m, 3m));
        var before = await app.GetAsync(eero, id);
        var form = InvoiceForm.Of(before);
        form.Rows = [form.Rows[2], new() { Name = "New", UnitPrice = "0,5", Quantity = "2", VatRate = 25.5m }, form.Rows[0]];
        await app.Invoices.SaveDraftAsync(eero, id, 1, form);
        var after = await app.GetAsync(eero, id);
        var rows = after.Rows.OrderBy(r => r.Position).ToList();
        Assert.Equal(["Row 3", "New", "Row 1"], rows.Select(r => r.Name));
        Assert.Equal(before.Rows.Single(r => r.Name == "Row 3").Id, rows[0].Id);
        Assert.Equal(5m, after.NetTotal);

        form.Rows[0].Quantity = "1.23456";
        await RefusedAsync("row_numbers", () => app.Invoices.SaveDraftAsync(eero, id, 2, form));
        form.Rows[0].Quantity = "1";
        form.Rows[0].Id = 999;
        await RefusedAsync("conflict", () => app.Invoices.SaveDraftAsync(eero, id, 2, form));
    }

    [Fact]
    public async Task The_numbering_is_chosen_only_before_the_first_invoice()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var (admin, eero) = (await app.PersonAsync("Ada", UserRole.Admin), await app.PersonAsync("Eero"));
        async Task<SettingsForm> SettingsAsync()
        {
            var now = await app.Admin.SettingsAsync();
            return new() { Seller = now.Seller, TimeZoneId = now.TimeZoneId, PaymentTermDays = now.PaymentTermDays, NumberPrefix = now.NumberPrefix, NextNumber = now.NextNumber };
        }
        var form = await SettingsAsync();
        form.NextNumber = 99;
        await RefusedAsync("number_first", () => app.Admin.SaveSettingsAsync(admin, form));
        (form.NextNumber, form.NumberPrefix, form.PaymentTermDays) = (20270001, "L-", 7);
        await app.Admin.SaveSettingsAsync(admin, form);

        Assert.Equal("L-20270001", (await app.IssuedAsync(eero, 10m)).Number);
        form = await SettingsAsync();
        Assert.Equal(20270002, form.NextNumber);
        form.NextNumber++;
        await RefusedAsync("number_started", () => app.Admin.SaveSettingsAsync(admin, form));
        // The text before the number may change, and the series goes on.
        (form.NextNumber, form.NumberPrefix) = (20270002, "");
        await app.Admin.SaveSettingsAsync(admin, form);
        Assert.Equal(("20270002", 20270002L), ((await app.IssuedAsync(eero, 10m)).Number, (await app.IssuedAsync(eero, 10m)).Sequence - 1));
        form.Seller.Iban = "FI21 1234 5600 0007 86";
        await RefusedAsync("iban", () => app.Admin.SaveSettingsAsync(admin, form));
        await RefusedAsync("forbidden", () => app.Admin.SaveSettingsAsync(eero, form));
    }

    [Fact]
    public async Task A_viewer_reads_and_changes_nothing()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var (eero, viewer) = (await app.PersonAsync("Eero"), await app.PersonAsync("Veera", UserRole.Viewer));
        var draft = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        var issued = await app.IssuedAsync(eero, 10m);
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 1m, null);
        Assert.Equal(2, (await app.Invoices.ListAsync(viewer, InvoiceFilter.All, null, 0)).Items.Count);
        var payment = Assert.Single((await app.GetAsync(viewer, issued.Id)).Payments);

        await RefusedAsync("forbidden", () => app.Invoices.SaveDraftAsync(viewer, null, 0, Form(10m)));
        await RefusedAsync("forbidden", () => app.Invoices.SaveDraftAsync(viewer, draft, 1, Form(10m)));
        await RefusedAsync("forbidden", () => app.Invoices.DeleteDraftAsync(viewer, draft, 1));
        await RefusedAsync("forbidden", () => app.Invoices.IssueAsync(viewer, draft, 1));
        await RefusedAsync("forbidden", () => app.Invoices.CreditAsync(viewer, issued.Id, [new(issued.Rows[0].Id, 1m)], "x", false));
        await RefusedAsync("forbidden", () => app.Invoices.AddPaymentAsync(viewer, issued.Id, Today, 1m, null));
        await RefusedAsync("forbidden", () => app.Invoices.RemovePaymentAsync(viewer, issued.Id, payment.Id, "x"));
        await RefusedAsync("forbidden", () => app.Customers.SaveAsync(viewer, new() { Name = "X" }));
        await RefusedAsync("forbidden", () => app.Admin.SaveVatRateAsync(eero, null, "5", null, null));
        await RefusedAsync("forbidden", () => app.Admin.RemoveDemoAsync(eero));
        await RefusedAsync("forbidden", () => app.Admin.AuditAsync(eero, null, 10));
        await RefusedAsync("forbidden", () => app.Admin.UsersAsync(eero));
    }

    [Fact]
    public async Task The_list_filters_and_searches()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var draft = Form(5m);
        draft.Title = "Autumn 100% work";
        await app.Invoices.SaveDraftAsync(eero, null, 0, draft);
        var paid = await app.IssuedAsync(eero, 10m);
        await app.Invoices.AddPaymentAsync(eero, paid.Id, Today, paid.GrossTotal, null);
        await app.IssuedAsync(eero, 20m);
        app.Time.Now = app.Time.Now.AddDays(20);
        var newest = await app.IssuedAsync(eero, 30m);
        await app.Invoices.CreditAsync(eero, newest.Id, [new(newest.Rows[0].Id, 1m)], "Mistake", false);
        async Task<List<string?>> NumbersAsync(InvoiceFilter filter, string? search = null) => [.. (await app.Invoices.ListAsync(eero, filter, search, 0)).Items.Select(i => i.Number)];
        Assert.Equal([null, "1004", "1003", "1002", "1001"], await NumbersAsync(InvoiceFilter.All));
        Assert.Equal([null], await NumbersAsync(InvoiceFilter.Drafts));
        Assert.Equal(["1003", "1002"], await NumbersAsync(InvoiceFilter.Unpaid));
        Assert.Equal(["1002"], await NumbersAsync(InvoiceFilter.Overdue));
        Assert.Equal(["1001"], await NumbersAsync(InvoiceFilter.Paid));
        Assert.Equal(["1004"], await NumbersAsync(InvoiceFilter.CreditNotes));
        Assert.Equal([null], await NumbersAsync(InvoiceFilter.All, "AUTUMN 100%"));
        Assert.Equal(["1002"], await NumbersAsync(InvoiceFilter.All, " 1002"));
        Assert.Empty(await NumbersAsync(InvoiceFilter.All, "%_%"));
    }
}

public sealed class ImmutabilityTests
{
    private static async Task<string?> SqlAsync(TestApp app, string sql)
    {
        await using var db = await app.DbAsync();
        try
        {
#pragma warning disable EF1002 // The statements of these tests.
            await db.Database.ExecuteSqlRawAsync(sql);
#pragma warning restore EF1002
            return null;
        }
        catch (Exception e) when (e is System.Data.Common.DbException)
        {
            return Constraints.Violated(e) ?? e.Message;
        }
    }

    [Fact]
    public async Task The_database_keeps_an_issued_invoice_as_it_was()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var issued = await app.IssuedAsync(eero, 100m, 50m);
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 10m, null);
        var draft = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(1m));
        var row = issued.Rows[0].Id;

        await using (var db = await app.DbAsync())
        {
            var entity = db.Model.FindEntityType(typeof(Invoice))!;
            var table = StoreObjectIdentifier.Table("Invoices");
            var columns = entity.GetFlattenedProperties().Select(p => p.GetColumnName(table)!).ToList();
            // Every column is either one of those that never change or one of those that may, and never both.
            Assert.Equal(columns.Order(StringComparer.Ordinal), Constraints.Fixed.Concat(Constraints.Changing).Order(StringComparer.Ordinal));
            foreach (var property in entity.GetFlattenedProperties().Where(p => Constraints.Fixed.Contains(p.GetColumnName(table)!) && p.Name != "Id"))
            {
                var other = property.ClrType switch
                {
                    var t when t == typeof(bool) => UsesPostgres ? $"NOT \"{property.GetColumnName(table)}\"" : $"1 - \"{property.GetColumnName(table)}\"",
                    var t when t == typeof(DateOnly?) || t == typeof(DateOnly) => "'2001-01-01'",
                    var t when t == typeof(DateTime?) || t == typeof(DateTime) => "'2001-01-01 00:00:00+00'",
                    var t when t == typeof(Guid) => "'00000000-0000-0000-0000-000000000001'",
                    var t when t == typeof(string) => "'x'",
                    _ => "77",
                };
                Assert.Equal((property.GetColumnName(table), Constraints.Locked), (property.GetColumnName(table), await SqlAsync(app, $"UPDATE \"Invoices\" SET \"{property.GetColumnName(table)}\" = {other} WHERE \"Id\" = {issued.Id}")));
            }
        }
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"DELETE FROM \"Invoices\" WHERE \"Id\" = {issued.Id}"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"UPDATE \"InvoiceRows\" SET \"UnitPrice\" = 1 WHERE \"Id\" = {row}"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"DELETE FROM \"InvoiceRows\" WHERE \"Id\" = {row}"));
        // Neither can a row move from a draft to an issued invoice.
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"UPDATE \"InvoiceRows\" SET \"InvoiceId\" = {issued.Id} WHERE \"InvoiceId\" = {draft}"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"UPDATE \"InvoiceVats\" SET \"Vat\" = 0 WHERE \"InvoiceId\" = {issued.Id}"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, $"DELETE FROM \"InvoiceVats\" WHERE \"InvoiceId\" = {issued.Id}"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, "UPDATE \"InvoiceFiles\" SET \"Sha256\" = 'x'"));
        Assert.Equal(Constraints.Locked, await SqlAsync(app, "DELETE FROM \"InvoiceFiles\""));
        Assert.Equal(Constraints.PaymentLocked, await SqlAsync(app, "UPDATE \"Payments\" SET \"Amount\" = 5"));
        Assert.Equal(Constraints.PaymentLocked, await SqlAsync(app, "DELETE FROM \"Payments\""));
        Assert.Equal(Constraints.AppendOnly, await SqlAsync(app, "UPDATE \"AuditEntries\" SET \"Action\" = 'x'"));
        // An issued invoice cannot be made without issuing it, and a number cannot be skipped.
        Assert.Equal(Constraints.Gap, await SqlAsync(app, $"UPDATE \"Invoices\" SET \"Status\" = 1, \"Sequence\" = 1003, \"Number\" = '1003', \"IssueDate\" = '2027-01-01', \"DueDate\" = '2027-01-01', \"IssuedUtc\" = '2027-01-01 00:00:00+00' WHERE \"Id\" = {draft}"));
        Assert.NotNull(await SqlAsync(app, $"UPDATE \"Invoices\" SET \"CreditedTotal\" = \"GrossTotal\" + 1 WHERE \"Id\" = {issued.Id}"));

        // The settlement may still change, and a draft is free.
        Assert.Null(await SqlAsync(app, $"UPDATE \"InvoiceRows\" SET \"UnitPrice\" = 1 WHERE \"InvoiceId\" = {draft}"));
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 5m, null);
        var (content, _) = await app.Invoices.PdfAsync(eero, issued.Id);
        Assert.Equal((await app.Invoices.GetAsync(eero, issued.Id)).Sha256, InvoicePdf.Hash(content));
    }

    [Fact]
    public async Task Later_changes_of_the_customer_and_the_seller_do_not_touch_an_issued_invoice()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var customer = await app.Customers.SaveAsync(eero, new() { Name = "Acme Oy", BusinessId = "1234567-8", Address = "Old street", PaymentTermDays = 30 });
        var form = Form(10m);
        form.Take(await app.Customers.GetAsync(eero, customer));
        var issued = await app.IssuedAsync(eero, form);
        Assert.Equal(30, issued.PaymentTermDays);
        var before = (await app.Invoices.PdfAsync(eero, issued.Id)).Content;

        await app.Customers.SaveAsync(eero, new() { Id = customer, Name = "New name Oy", Address = "New street" });
        await using (var db = await app.DbAsync())
        {
            (await db.Settings.SingleAsync()).Seller.Name = "New seller";
            await db.SaveChangesAsync();
        }

        var after = await app.GetAsync(eero, issued.Id);
        Assert.Equal(("Acme Oy", "Old street", "Seller Ltd"), (after.Buyer.Name, after.Buyer.Address, after.Seller.Name));
        Assert.Equal(before, (await app.Invoices.PdfAsync(eero, issued.Id)).Content);
        // The credit note is from the same seller as the invoice.
        var note = await app.GetAsync(eero, await app.Invoices.CreditAsync(eero, issued.Id, [new(issued.Rows[0].Id, 10m)], "Mistake", false));
        Assert.Equal(("Acme Oy", "Seller Ltd"), (note.Buyer.Name, note.Seller.Name));
    }

    [Fact]
    public async Task The_audit_trail_survives_a_deleted_user_and_a_deleted_draft()
    {
        await using var app = await CreateAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(10m));
        await app.Invoices.DeleteDraftAsync(eero, id, 1);
        await using var db = await app.DbAsync();
        await db.Users.Where(u => u.Id == eero.UserId).ExecuteDeleteAsync();
        Assert.Equal([("invoice.created", null, "Eero"), ("invoice.deleted", null, "Eero")], (await db.AuditEntries.OrderBy(a => a.Id).ToListAsync()).Select(a => (a.Action, a.ActorId, a.ActorName)));
        Assert.Empty(await db.InvoiceRows.ToListAsync());
    }
}

public sealed class CreditTests
{
    [Fact]
    public async Task A_full_credit_takes_the_invoice_back_as_it_was()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var form = Form(33.33m, 0.1m, -5m);
        (form.Rows[0].Quantity, form.Rows[1].VatRate) = ("3", 13.5m);
        var issued = await app.IssuedAsync(eero, form);
        var id = await app.Invoices.CreditAsync(eero, issued.Id, [.. issued.Rows.Select(r => new CreditPart(r.Id, r.Amount))], " Wrong customer ", false);

        var note = await app.GetAsync(eero, id);
        Assert.Equal((InvoiceKind.CreditNote, 1002L, issued.Id, "Wrong customer", null), (note.Kind, note.Sequence, note.CreditsId, note.CreditReason, note.ReferenceNumber));
        Assert.Equal((-issued.NetTotal, -issued.VatTotal, -issued.GrossTotal), (note.NetTotal, note.VatTotal, note.GrossTotal));
        Assert.Equal(issued.Rows.OrderBy(r => r.Position).Select(r => (-r.Quantity, r.UnitPrice, -r.Amount)), note.Rows.OrderBy(r => r.Position).Select(r => (r.Quantity, r.UnitPrice, r.Amount)));
        Assert.Equal(InvoiceState.CreditNote, note.State(Today));
        var credited = await app.GetAsync(eero, issued.Id);
        Assert.Equal((InvoiceState.Credited, 0m), (credited.State(Today.AddDays(99)), credited.OpenAmount));
        await RefusedAsync("credit_too_large", () => app.Invoices.CreditAsync(eero, issued.Id, [new(issued.Rows[0].Id, 0.01m)], "Again", false));
        await RefusedAsync("credit_state", () => app.Invoices.CreditAsync(eero, id, [new(note.Rows[0].Id, 1m)], "Credit of a credit", false));
    }

    [Fact]
    public async Task Parts_never_take_more_than_is_left()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var issued = await app.IssuedAsync(eero, 100m, 50m);
        var (first, second) = (issued.Rows[0].Id, issued.Rows[1].Id);
        await app.Invoices.CreditAsync(eero, issued.Id, [new(first, 40m)], "Part", false);
        var now = await app.Invoices.GetAsync(eero, issued.Id);
        Assert.Equal((50.20m, 138.05m, 40m), (now.Invoice.CreditedTotal, now.Invoice.OpenAmount, now.CreditedByRow[first]));
        await RefusedAsync("credit_too_large", () => app.Invoices.CreditAsync(eero, issued.Id, [new(first, 60.01m)], "Too much", false));
        await RefusedAsync("credit_too_large", () => app.Invoices.CreditAsync(eero, issued.Id, [new(first, 40m), new(first, 40m)], "Twice in one", false));
        await RefusedAsync("credit_too_large", () => app.Invoices.CreditAsync(eero, issued.Id, [new(9999, 1m)], "Unknown row", false));
        await RefusedAsync("credit_too_large", () => app.Invoices.CreditAsync(eero, issued.Id, [new(first, 0.001m)], "Decimals", false));
        await RefusedAsync("credit_empty", () => app.Invoices.CreditAsync(eero, issued.Id, [new(first, 0m)], "Nothing", false));
        await RefusedAsync("credit_reason", () => app.Invoices.CreditAsync(eero, issued.Id, [new(first, 1m)], " ", false));

        // At the same moment two of three fit.
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            try
            {
                await app.Invoices.CreditAsync(eero, issued.Id, [new(first, 30m), new(second, 20m)], "Together", false);
                return "ok";
            }
            catch (WorkException e)
            {
                return e.Key;
            }
        })));
        Assert.Equal(["credit_too_large", "ok", "ok"], results.Order());
        await app.Invoices.CreditAsync(eero, issued.Id, [new(second, 10m)], "The rest", false);
        var all = await app.Invoices.GetAsync(eero, issued.Id);
        Assert.Equal((all.Invoice.GrossTotal, 0m, Settlement.Credited), (all.Invoice.CreditedTotal, all.Invoice.OpenAmount, all.Invoice.Settlement));
        Assert.Equal((all.Invoice.NetTotal, all.Invoice.VatTotal), (-all.CreditNotes.Sum(n => n.NetTotal), -all.CreditNotes.Sum(n => n.VatTotal)));
        await using var db = await app.DbAsync();
        Assert.Equal(Enumerable.Range(1001, 5).Select(n => (long?)n), await db.Invoices.OrderBy(i => i.Sequence).Select(i => i.Sequence).ToListAsync());
    }
}

public sealed class PaymentTests
{
    [Fact]
    public async Task Payments_settle_an_invoice_and_a_removed_one_leaves_its_trace()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var issued = await app.IssuedAsync(eero, 100m);
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 25.5m, "First");
        Assert.Equal(InvoiceState.PartiallyPaid, (await app.GetAsync(eero, issued.Id)).State(Today));
        Assert.Equal(InvoiceState.Overdue, (await app.GetAsync(eero, issued.Id)).State(Today.AddDays(15)));
        await RefusedAsync("payment_too_large", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 100.01m, null));
        await RefusedAsync("payment_amount", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 0m, null));
        await RefusedAsync("payment_amount", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 0.001m, null));
        await RefusedAsync("payment_date", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today.AddDays(1), 1m, null));
        await RefusedAsync("refund_too_large", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today, -1m, null));
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 100m, "Rest");
        var paid = await app.GetAsync(eero, issued.Id);
        Assert.Equal((InvoiceState.Paid, 0m), (paid.State(Today.AddDays(99)), paid.OpenAmount));

        var last = paid.Payments.MaxBy(p => p.Id)!.Id;
        await RefusedAsync("payment_reason", () => app.Invoices.RemovePaymentAsync(eero, issued.Id, last, " "));
        await app.Invoices.RemovePaymentAsync(eero, issued.Id, last, "Wrong invoice");
        await RefusedAsync("not_found", () => app.Invoices.RemovePaymentAsync(eero, issued.Id, last, "Again"));
        var after = await app.GetAsync(eero, issued.Id);
        Assert.Equal((InvoiceState.PartiallyPaid, 100m), (after.State(Today), after.OpenAmount));
        Assert.Equal(("Eero", "Wrong invoice", 100m), after.Payments.Where(p => p.IsRemoved).Select(p => (p.RemovedByName, p.RemovedReason, p.Amount)).Single());
        Assert.Equal(["payment.removed", "payment.added", "payment.added", "invoice.issued", "invoice.created"], (await app.Invoices.HistoryAsync(eero, issued.Id)).Select(a => a.Action));
        var draft = await app.Invoices.SaveDraftAsync(eero, null, 0, Form(1m));
        await RefusedAsync("payment_state", () => app.Invoices.AddPaymentAsync(eero, draft, Today, 1m, null));
    }

    [Fact]
    public async Task Money_is_paid_back_only_when_too_much_has_been_paid()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var issued = await app.IssuedAsync(eero, 100m);
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 125.5m, null);
        await app.Invoices.CreditAsync(eero, issued.Id, [new(issued.Rows[0].Id, 20m)], "Too expensive", false);
        Assert.Equal((-25.1m, Settlement.Paid), ((await app.GetAsync(eero, issued.Id)).OpenAmount, (await app.GetAsync(eero, issued.Id)).Settlement));
        await RefusedAsync("refund_too_large", () => app.Invoices.AddPaymentAsync(eero, issued.Id, Today, -25.11m, null));
        await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, -25.1m, "Paid back");
        Assert.Equal(0m, (await app.GetAsync(eero, issued.Id)).OpenAmount);
    }

    [Fact]
    public async Task Payments_at_the_same_moment_do_not_pay_too_much()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var issued = await app.IssuedAsync(eero, 100m);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            try
            {
                await app.Invoices.AddPaymentAsync(eero, issued.Id, Today, 50m, null);
                return "ok";
            }
            catch (WorkException e)
            {
                return e.Key;
            }
        })));
        Assert.Equal(2, results.Count(r => r == "ok"));
        Assert.Equal(100m, (await app.GetAsync(eero, issued.Id)).PaidTotal);
    }
}

public sealed class HoursTests
{
    private static InvoiceForm With(params (string Id, int Version)[] entries)
    {
        var form = Form(62m);
        form.Rows[0].Hours = [.. entries.Select(e => new HourClaim { App = "timesheet", EntryId = e.Id, EntryVersion = e.Version, Date = Today, Minutes = 60 })];
        return form;
    }

    private static HoursCheck Now(params (string Id, int Version)[] entries) => new(entries.ToDictionary(e => ("timesheet", e.Id), e => e.Version));

    [Fact]
    public async Task The_same_hours_are_on_one_live_invoice()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var first = await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:1", 1), ("entry:2", 1)));
        await RefusedAsync("hours_taken", () => app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:3", 1), ("entry:2", 1))));
        Assert.Equal([("entry:2", first)], (await app.Invoices.ClaimedAsync(eero, "timesheet", ["entry:2", "entry:3"])).Select(c => (c.Key, c.Value.Id)));
        // Also at the same moment, whoever comes first.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            try
            {
                await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:9", 1)));
                return "ok";
            }
            catch (WorkException e)
            {
                return e.Key;
            }
        })));
        Assert.Equal(["hours_taken", "hours_taken", "hours_taken", "hours_taken", "hours_taken", "ok"], results.Order());

        // A deleted draft frees them, and so does a removed row.
        await app.Invoices.DeleteDraftAsync(eero, first, 1);
        var second = await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:1", 1)));
        await app.Invoices.SaveDraftAsync(eero, second, 1, Form(1m));
        await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:1", 1)));
    }

    [Fact]
    public async Task Hours_are_checked_before_the_invoice_is_issued()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        var id = await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:1", 2)));
        await RefusedAsync("hours_unchecked", () => app.Invoices.IssueAsync(eero, id, 1));
        await RefusedAsync("hours_unchecked", () => app.Invoices.IssueAsync(eero, id, 1, new(null)));
        await RefusedAsync("hours_changed", () => app.Invoices.IssueAsync(eero, id, 1, Now()));
        await RefusedAsync("hours_changed", () => app.Invoices.IssueAsync(eero, id, 1, Now(("entry:1", 3))));
        await RefusedAsync("hours_changed", () => app.Invoices.IssueAsync(eero, id, 1, new(new Dictionary<(string, string), int> { [("other-app", "entry:1")] = 2 })));
        await app.Invoices.IssueAsync(eero, id, 1, Now(("entry:1", 2)));

        // Without an answer the person can take the responsibility, and it is written down.
        var other = await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:2", 1)));
        await app.Invoices.IssueAsync(eero, other, 1, new(null, Unchecked: true));
        Assert.EndsWith("hours:unchecked", (await app.Invoices.HistoryAsync(eero, other))[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credit_note_frees_hours_only_when_asked_and_only_of_whole_rows()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var eero = await app.PersonAsync("Eero");
        async Task<Invoice> IssuedAsync(string entry) => await app.IssuedAsync(eero, With((entry, 1)), Now((entry, 1)));

        var kept = await IssuedAsync("entry:1");
        await app.Invoices.CreditAsync(eero, kept.Id, [new(kept.Rows[0].Id, 62m)], "Mistake", freeHours: false);
        await RefusedAsync("hours_taken", () => app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:1", 1))));

        var part = await IssuedAsync("entry:2");
        await app.Invoices.CreditAsync(eero, part.Id, [new(part.Rows[0].Id, 60m)], "Part", freeHours: true);
        await RefusedAsync("hours_taken", () => app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:2", 1))));
        await app.Invoices.CreditAsync(eero, part.Id, [new(part.Rows[0].Id, 2m)], "The rest", freeHours: true);
        var again = await app.Invoices.SaveDraftAsync(eero, null, 0, With(("entry:2", 1)));
        Assert.NotEqual(part.Id, again);
        // The first invoice still tells which hours it had.
        Assert.NotNull(Assert.Single((await app.GetAsync(eero, part.Id)).Rows[0].Hours).ReleasedUtc);
    }
}

public sealed class ReportTests
{
    [Fact]
    public async Task A_period_has_its_invoices_credits_and_payments()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var viewer = await app.PersonAsync("Veera", UserRole.Viewer);
        var eero = await app.PersonAsync("Eero");
        var first = await app.IssuedAsync(eero, 100m);
        app.Time.Now = app.Time.Now.AddDays(30);
        var later = Today.AddDays(30);
        var form = Form(10m);
        (form.Buyer.Name, form.Title) = ("=HYPERLINK(\"http://evil.example\")", "Work; \"extra\"");
        var second = await app.IssuedAsync(eero, form);
        await app.Invoices.CreditAsync(eero, first.Id, [new(first.Rows[0].Id, 20m)], "Part", false);
        await app.Invoices.AddPaymentAsync(eero, first.Id, later, 50m, "+358 note");
        await app.Invoices.AddPaymentAsync(eero, second.Id, later, 1m, null);
        await app.Invoices.RemovePaymentAsync(eero, second.Id, (await app.GetAsync(eero, second.Id)).Payments[0].Id, "Mistake");
        await using (var db = await app.DbAsync())
        {
            await Suite.DemoData.AddAsync(db, new ZoneClock(TimeZoneInfo.Utc, app.Time), "en", CancellationToken.None);
        }

        var report = await app.Reports.PeriodAsync(viewer, later, later);
        Assert.Equal(["1002", "1003"], report.Invoices.Select(i => i.Number));
        Assert.Equal([new VatTotal(VatKind.Rate, 25.5m, -10m, -2.55m)], report.Vat);
        Assert.Equal([50m], report.Payments.Select(p => p.Payment.Amount));

        var fi = Encoding.UTF8.GetString(AccountingCsv.Invoices(report.Invoices, "fi"));
        Assert.Equal(new[]
        {
            "\uFEFFNumero;Laji;Päiväys;Toimituspäivä;Eräpäivä;Asiakas;Asiakasnumero;Y-tunnus;Aihe;Projekti;Verokohtelu;ALV %;Veroton;Vero;Verollinen;Valuutta;Viitenumero;Hyvittää laskun",
            "1002;Lasku;2027-03-12;2027-03-12;2027-03-26;\"'=HYPERLINK(\"\"http://evil.example\"\")\";;1234567-8;\"Work; \"\"extra\"\"\";;ALV;25,50;10,00;2,55;12,55;EUR;10029;",
            "1003;Hyvityslasku;2027-03-12;2027-02-10;2027-03-12;Acme Oy;;1234567-8;Work;;ALV;25,50;-20,00;-5,10;-25,10;EUR;;1001",
            "",
        }, fi.Split("\r\n"));
        var en = Encoding.UTF8.GetString(AccountingCsv.Payments(report.Payments, "en"));
        Assert.Equal(new[] { "\uFEFFPayment date,Amount,Currency,Number,Customer,Customer number,Reference number,Note,Recorded by", "2027-03-12,50.00,EUR,1001,Acme Oy,,10016,'+358 note,Eero", "" }, en.Split("\r\n"));

        await RefusedAsync("period", () => app.Reports.PeriodAsync(viewer, later, Today));
        await RefusedAsync("period", () => app.Reports.PeriodAsync(viewer, Today, Today.AddDays(ReportService.MaxDays + 1)));
        Assert.Equal(2, (await app.Reports.PeriodAsync(viewer, later, later)).Vat.Count(v => v.Rate == 25.5m) + 1);
    }
}

public sealed class DemoTests
{
    [Fact]
    public async Task Example_invoices_never_take_a_real_number_and_can_be_removed()
    {
        await using var app = await CreateAsync();
        await app.SellerAsync();
        var (admin, eero) = (await app.PersonAsync("Ada", UserRole.Admin), await app.PersonAsync("Eero"));
        var real = await app.IssuedAsync(eero, 10m);
        await using (var db = await app.DbAsync())
        {
            await Suite.DemoData.AddAsync(db, new ZoneClock(TimeZoneInfo.Utc, app.Time), "en", CancellationToken.None);
        }
        var demo = (await app.Invoices.ListAsync(eero, InvoiceFilter.All, null, 0)).Items.Where(i => i.IsDemo).ToList();
        Assert.Equal(["DEMO-1", "DEMO-2", "DEMO-3", "DEMO-4", "DEMO-5", "DEMO-6", null], demo.OrderBy(i => i.Number is null).ThenBy(i => i.Number).Select(i => i.Number));
        Assert.All(demo, i => Assert.Null(i.Sequence));
        Assert.Equal([InvoiceState.Draft, InvoiceState.Issued, InvoiceState.Issued, InvoiceState.PartiallyPaid, InvoiceState.Overdue, InvoiceState.Paid, InvoiceState.CreditNote],
            demo.Select(i => i.State(Today)).OrderBy(s => (s == InvoiceState.CreditNote, s)));

        // The real series goes on as if they were not there, also after an example draft has been issued.
        var draft = demo.Single(i => i.IsDraft);
        Assert.Equal("DEMO-7", (await app.Invoices.IssueAsync(eero, draft.Id, draft.Version)).Number);
        Assert.Equal("1002", (await app.IssuedAsync(eero, 10m)).Number);
        // A real invoice of an example customer stays, with the details it has.
        var form = Form(5m);
        form.Take((await app.Customers.ListAsync(eero, true)).First(c => c.IsDemo));
        var kept = await app.IssuedAsync(eero, form);

        Assert.True(await app.Admin.HasDemoAsync());
        await app.Admin.RemoveDemoAsync(admin);
        Assert.False(await app.Admin.HasDemoAsync());
        Assert.Equal([kept.Id, real.Id + 0], (await app.Invoices.ListAsync(eero, InvoiceFilter.All, null, 0)).Items.Select(i => i.Id).Where(i => i == kept.Id || i == real.Id));
        Assert.Equal((null, form.Buyer.Name), ((await app.GetAsync(eero, kept.Id)).CustomerId, (await app.GetAsync(eero, kept.Id)).Buyer.Name));
        await using var after = await app.DbAsync();
        Assert.Equal((3, 0, 0), (await after.Invoices.CountAsync(), await after.Customers.CountAsync(), await after.Users.CountAsync(u => u.IsDemo)));
    }
}
