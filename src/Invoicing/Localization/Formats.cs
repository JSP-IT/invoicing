using System.Globalization;

namespace Invoicing.Localization;

/// <summary>Date and time formats, for the current language or a given one (emails and reports).</summary>
public static class Formats
{
    private static string Current => Text.CurrentLanguage;

    private static bool Finnish(string language) => Text.Normalize(language) == "fi";

    /// <summary>"7.12.2026" or "7 Dec 2026".</summary>
    public static string Date(DateOnly date) => Date(date, Current);

    public static string Date(DateOnly date, string language) =>
        date.ToString(Finnish(language) ? "d.M.yyyy" : "d MMM yyyy", Text.Culture(language));

    /// <summary>"09:30" (24-hour clock in both languages).</summary>
    public static string Time(DateTime local) => local.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"7.12.2026 14:30" or "7 Dec 2026 14:30".</summary>
    public static string DateTime(DateTime local) => DateTime(local, Current);

    public static string DateTime(DateTime local, string language) =>
        $"{Date(DateOnly.FromDateTime(local), language)} {Time(local)}";

    /// <summary>"1 234,50 €" or "€1,234.50".</summary>
    public static string Money(decimal amount) => Money(amount, Current);

    public static string Money(decimal amount, string language) => Euros(amount, "N2", language);

    /// <summary>A unit price: like money, with up to four decimals when it has them.</summary>
    public static string Price(decimal price, string language) => Euros(price, "#,0.00##", language);

    private static string Euros(decimal amount, string format, string language)
    {
        var number = Math.Abs(amount).ToString(format, Text.Culture(language));
        var sign = amount < 0m ? "\u2212" : "";
        return Finnish(language) ? $"{sign}{number} €" : $"{sign}€{number}";
    }

    /// <summary>A number without extra zeros, with at most four decimals.</summary>
    public static string Number(decimal value, string language) => value.ToString("#,0.####", Text.Culture(language)).Replace('-', '\u2212');

    /// <summary>"25,5 %" or "25.5%".</summary>
    public static string Percent(decimal value) => Percent(value, Current);

    public static string Percent(decimal value, string language) => Number(value, language) + (Finnish(language) ? " %" : "%");
}
