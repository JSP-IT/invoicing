using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Invoicing.Core;
using Invoicing.Domain;
using Invoicing.Localization;
using Invoicing.Work;

namespace Invoicing.Tests;

public sealed partial class LocalizationTests
{
    [Fact]
    public void Finnish_and_English_have_the_same_keys_and_placeholders()
    {
        var (en, fi) = (Text.All("en"), Text.All("fi"));
        Assert.Equal(en.Keys.Order(), fi.Keys.Order());
        foreach (var (key, value) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(fi[key]), key);
            Assert.Equal(Placeholder().Matches(value).Select(m => m.Value).Order(), Placeholder().Matches(fi[key]).Select(m => m.Value).Order());
        }
    }

    [Fact]
    public void Every_text_and_refusal_in_the_code_exists_and_every_text_is_used()
    {
        var code = string.Concat(Directory.EnumerateFiles(Source(), "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal)).Select(File.ReadAllText));
        var texts = Text.All("en");
        var refusals = Refusal().Matches(code).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("credit_too_large", refusals);
        Assert.Equal([], refusals.Where(k => !texts.ContainsKey("error." + k)));
        Assert.Equal([], Key().Matches(code).Select(m => m.Groups[1].Value).Where(k => !k.EndsWith('.') && !texts.ContainsKey(k)).Distinct());

        string[] built = ["error.", "role.", "language.", "action.", "suite.feed.", "suite.kind.", "demo.", "state.", "filter.", "vat."];
        // The code that has many texts of one kind adds the beginning itself.
        static string Used(string key) => key.Split('.') is ["pdf" or "csv" or "suite", var rest] ? rest : key;
        Assert.Equal([], texts.Keys.Where(k => !built.Any(k.StartsWith) && !code.Contains($"\"{k}\"", StringComparison.Ordinal) && !code.Contains($"\"{Used(k)}\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void Every_value_shown_to_people_has_a_name()
    {
        var texts = Text.All("en");
        static string Snake(string name) => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
        Assert.All(Enum.GetNames<InvoiceState>(), n => Assert.Contains("state." + Snake(n), texts));
        Assert.All(Enum.GetNames<InvoiceFilter>(), n => Assert.Contains("filter." + Snake(n), texts));
        Assert.All(Enum.GetNames<VatKind>().Where(n => n != nameof(VatKind.Rate)), n => Assert.Contains("vat." + n.ToLowerInvariant(), texts));
        Assert.All(Enum.GetNames<UserRole>(), n => Assert.Contains("role." + n.ToLowerInvariant(), texts));
    }

    [Theory]
    [InlineData("125.5", "125,50 EUR", "125.50 EUR")]
    [InlineData("5", "5,00 EUR", "5.00 EUR")]
    [InlineData("0.1234", "0,1234 EUR", "0.1234 EUR")]
    [InlineData("0.125", "0,125 EUR", "0.125 EUR")]
    [InlineData("1234.50", "1\u00a0234,50 EUR", "1,234.50 EUR")]
    [InlineData("-2.5", "\u22122,50 EUR", "\u22122.50 EUR")]
    public void A_price_of_another_app_has_at_least_two_decimals(string price, string finnish, string english)
    {
        var value = decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((finnish, english), (Formats.Price(value, "EUR", "fi"), Formats.Price(value, "EUR", "en")));
    }

    private static string Source([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src", "Invoicing");

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("(?:WorkException|Check|Refuse)\\(\"([a-z_]+)\"\\)")]
    private static partial Regex Refusal();

    [GeneratedRegex("\\bT(?:\\[|\\()\"([a-z_.]+)\"")]
    private static partial Regex Key();
}
