namespace Invoicing.Core.Tests;

public sealed class InvoiceMathTests
{
    private static RowInput Row(decimal quantity, decimal price, decimal? rate = 25.5m, decimal discount = 0m, VatKind kind = VatKind.Rate) => new(quantity, price, discount, kind, kind == VatKind.Rate ? rate : null);

    [Theory]
    [InlineData("0.005", "0.01")]
    [InlineData("-0.005", "-0.01")]
    [InlineData("2.675", "2.68")]
    [InlineData("2.674999", "2.67")]
    public void Halves_of_a_cent_round_away_from_zero(string amount, string expected) => Assert.Equal(D(expected), Money.Round(D(amount)));

    [Theory]
    [InlineData("3", "0.335", "0", "1.01")]
    [InlineData("24", "62", "0", "1488.00")]
    [InlineData("12", "14.9", "7.5", "165.39")]
    [InlineData("0.3333", "99.99", "0", "33.33")]
    [InlineData("1", "-150", "0", "-150.00")]
    [InlineData("5", "10", "100", "0")]
    public void A_row_is_rounded_before_and_after_the_discount(string quantity, string price, string discount, string expected) =>
        Assert.Equal(D(expected), InvoiceMath.RowAmount(Row(D(quantity), D(price), discount: D(discount))));

    [Fact]
    public void Vat_is_counted_once_for_a_rate_and_not_row_by_row()
    {
        // Row by row the VAT would be 3 × 0.03 = 0.09.
        var totals = InvoiceMath.Calculate([Row(1, 0.1m), Row(1, 0.1m), Row(1, 0.1m)], pricesIncludeVat: false);
        Assert.Equal([new VatTotal(VatKind.Rate, 25.5m, 0.30m, 0.08m)], totals.Vat);
        Assert.Equal((0.30m, 0.08m, 0.38m), (totals.Net, totals.VatAmount, totals.Gross));
    }

    [Fact]
    public void Prices_with_vat_keep_their_sum()
    {
        var totals = InvoiceMath.Calculate([Row(3, 9.99m), Row(1, 20m, 13.5m)], pricesIncludeVat: true);
        Assert.Equal([new VatTotal(VatKind.Rate, 25.5m, 23.88m, 6.09m), new VatTotal(VatKind.Rate, 13.5m, 17.62m, 2.38m)], totals.Vat);
        Assert.Equal(49.97m, totals.Gross);
    }

    [Fact]
    public void Sales_without_vat_have_groups_of_their_own_after_the_rates()
    {
        var totals = InvoiceMath.Calculate([Row(1, 10m, kind: VatKind.EuSupply), Row(1, 5m, kind: VatKind.Exempt), Row(1, 7m, kind: VatKind.ReverseCharge), Row(1, 100m, 10m), Row(1, 100m), Row(1, 3m, null)], pricesIncludeVat: false);
        Assert.Equal([(VatKind.Rate, 25.5m, 25.50m), (VatKind.Rate, 10m, 10m), (VatKind.Rate, null, 0m), (VatKind.Exempt, null, 0m), (VatKind.ReverseCharge, null, 0m), (VatKind.EuSupply, null, 0m)],
            totals.Vat.Select(v => (v.Kind, v.Rate, v.Vat)));
    }

    [Fact]
    public void The_sum_of_the_parts_is_always_the_whole()
    {
        // Every combination of small prices and quantities, both ways: net + VAT is the total to the cent.
        foreach (var included in new[] { false, true })
        {
            for (var cents = 1; cents <= 400; cents++)
            {
                var totals = InvoiceMath.Calculate([Row(1.3333m, cents / 100m), Row(2, cents / 1000m, 13.5m, 3m)], included);
                Assert.Equal(totals.Gross, totals.Net + totals.VatAmount);
                Assert.Equal(included ? totals.Gross : totals.Net, totals.Rows.Sum());
                Assert.All(totals.Vat, v => Assert.True(Money.HasDecimals(v.Net, 2) && Money.HasDecimals(v.Vat, 2)));
            }
        }
    }

    [Fact]
    public void A_price_changes_between_the_two_ways()
    {
        Assert.Equal(77.81m, InvoiceMath.WithVat(62m, 25.5m));
        Assert.Equal(62m, InvoiceMath.WithoutVat(77.81m, 25.5m));
        Assert.Equal(7.9602m, InvoiceMath.WithoutVat(9.99m, 25.5m));
    }

    private static decimal D(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class CreditMathTests
{
    private static readonly decimal Rate = 25.5m;

    private static CreditRow Row(decimal amount, decimal credit, decimal before = 0m, decimal? rate = 25.5m) => new(VatKind.Rate, rate, amount, before, credit);

    [Fact]
    public void A_full_credit_is_exactly_the_invoice()
    {
        VatTotal[] original = [new(VatKind.Rate, Rate, 0.30m, 0.08m)];
        var (problem, totals) = CreditMath.Calculate([Row(0.10m, 0.10m), Row(0.10m, 0.10m), Row(0.10m, 0.10m)], original, [], false);
        Assert.Equal(CreditProblem.None, problem);
        Assert.Equal(original, totals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Credits_in_parts_leave_no_cent_behind(bool included)
    {
        for (var cents = 101; cents < 260; cents++)
        {
            var amount = cents / 100m;
            var original = InvoiceMath.Group([(VatKind.Rate, Rate, amount)], included);
            var credited = new List<VatTotal>();
            var before = 0m;
            foreach (var part in new[] { 0.33m, 0.33m, amount - 0.66m })
            {
                var (problem, totals) = CreditMath.Calculate([Row(amount, part, before)], original, credited, included);
                Assert.Equal(CreditProblem.None, problem);
                credited.AddRange(totals);
                before += part;
            }
            Assert.Equal((original[0].Net, original[0].Vat), (credited.Sum(c => c.Net), credited.Sum(c => c.Vat)));
            Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(amount, 0.01m, before)], original, credited, included).Problem);
        }
    }

    [Fact]
    public void Nothing_and_too_much_are_refused()
    {
        VatTotal[] original = [new(VatKind.Rate, Rate, 100m, 25.5m)];
        Assert.Equal(CreditProblem.Empty, CreditMath.Calculate([Row(100m, 0m)], original, [], false).Problem);
        Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(100m, 100.01m)], original, [], false).Problem);
        Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(100m, 60m, 50m)], original, [new(VatKind.Rate, Rate, 50m, 12.75m)], false).Problem);
        Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(100m, -1m)], original, [], false).Problem);
    }

    [Fact]
    public void A_discount_row_is_credited_with_its_own_sign()
    {
        // 200 less a discount of 50.
        VatTotal[] original = [new(VatKind.Rate, Rate, 150m, 38.25m)];
        var whole = CreditMath.Calculate([Row(200m, 200m), Row(-50m, -50m)], original, [], false);
        Assert.Equal((CreditProblem.None, 188.25m), (whole.Problem, whole.Totals.Sum(t => t.Gross)));
        // Without the discount more would be given back than was invoiced.
        Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(200m, 200m), Row(-50m, 0m)], original, [], false).Problem);
        Assert.Equal(CreditProblem.TooLarge, CreditMath.Calculate([Row(200m, 0m), Row(-50m, 10m)], original, [], false).Problem);
        // The discount alone would make the invoice larger.
        Assert.NotEqual(CreditProblem.None, CreditMath.Calculate([Row(200m, 0m), Row(-50m, -50m)], original, [], false).Problem);
    }

    [Fact]
    public void Only_the_rate_of_the_credited_row_changes()
    {
        VatTotal[] original = [new(VatKind.Rate, Rate, 100m, 25.5m), new(VatKind.Rate, 13.5m, 10m, 1.35m)];
        var (_, totals) = CreditMath.Calculate([Row(100m, 0m), Row(10m, 10m, rate: 13.5m)], original, [], false);
        Assert.Equal([new VatTotal(VatKind.Rate, 13.5m, 10m, 1.35m)], totals);
    }
}

public sealed class BankReferenceTests
{
    [Theory]
    // The example of Finance Finland, and the reference numbers of its bar code guide.
    [InlineData(123456, "1234561")]
    [InlineData(86851625961989, "868516259619897")]
    [InlineData(55958224329467, "559582243294671")]
    [InlineData(1001, "10016")]
    public void The_check_digit_is_that_of_the_banks(long stem, string expected)
    {
        Assert.Equal(expected, BankReference.Create(stem));
        Assert.True(BankReference.IsValid(expected));
        Assert.False(BankReference.IsValid(expected[..^1] + (expected[^1] == '9' ? '0' : (char)(expected[^1] + 1))));
    }

    [Theory]
    [InlineData("123")]
    [InlineData("")]
    [InlineData("12A4561")]
    [InlineData("123456789012345678901")]
    public void Other_texts_are_not_reference_numbers(string text) => Assert.False(BankReference.IsValid(text));

    [Fact]
    public void Numbers_are_shown_in_groups()
    {
        Assert.Equal("12 34561", BankReference.Format("1234561"));
        Assert.Equal("FI21 1234 5600 0007 85", BankReference.FormatIban("FI2112345600000785"));
    }

    [Fact]
    public void An_iban_is_checked()
    {
        Assert.True(BankReference.IsIban("FI2112345600000785"));
        Assert.True(BankReference.IsIban(BankReference.NormalizeIban("fi21 1234 5600 0007 85")));
        Assert.True(BankReference.IsIban("DE89370400440532013000"));
        Assert.False(BankReference.IsIban("FI2112345600000786"));
        Assert.False(BankReference.IsIban("FI21123456000007"));
        Assert.False(BankReference.IsIban("not an iban"));
    }

    [Fact]
    public void The_bar_code_is_that_of_the_guide()
    {
        // The examples of the bar code guide of Finance Finland, version 5.3.
        Assert.Equal("479440520200360820048831500000000868516259619897100612", BankReference.BarCode("FI7944052020036082", 4883.15m, "868516259619897", new(2010, 6, 12)));
        Assert.Equal("458101710000001220004829900000000559582243294671120131", BankReference.BarCode("FI5810171000000122", 482.99m, "559582243294671", new(2012, 1, 31)));
        Assert.Null(BankReference.BarCode("DE89370400440532013000", 10m, "1234561", new(2027, 1, 31)));
        Assert.Null(BankReference.BarCode("FI5810171000000122", 1_000_000m, "1234561", new(2027, 1, 31)));
        Assert.Null(BankReference.BarCode("FI5810171000000122", 10m, null, new(2027, 1, 31)));
    }
}
