using System.Globalization;

namespace Invoicing.Core;

/// <summary>
/// The Finnish reference number of an invoice, the account number check and the 54 digits of the bank bar code
/// (version 4), by the guides of Finance Finland. docs/invoice-requirements.md has the sources.
/// </summary>
public static class BankReference
{
    private const int MaxStem = 19;

    /// <summary>The reference number: the digits and a check digit (weights 7, 3 and 1 from the right, up to the next ten).</summary>
    public static string Create(long stem)
    {
        var digits = stem.ToString(CultureInfo.InvariantCulture);
        ArgumentOutOfRangeException.ThrowIfLessThan(stem, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits.Length, MaxStem);
        return digits + CheckDigit(digits);
    }

    public static bool IsValid(string? reference) =>
        reference is { Length: >= 4 and <= MaxStem + 1 } && reference.All(char.IsAsciiDigit) && reference[0] != '0' && reference[^1] - '0' == CheckDigit(reference[..^1]);

    /// <summary>In groups of five digits from the right: "12 34561".</summary>
    public static string Format(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var first = reference.Length % 5;
        var groups = Enumerable.Range(0, reference.Length / 5).Select(i => reference.Substring(first + (i * 5), 5));
        return string.Join(' ', first > 0 ? groups.Prepend(reference[..first]) : groups);
    }

    /// <summary>The account number without spaces and in capitals.</summary>
    public static string NormalizeIban(string? iban) => string.Concat((iban ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    /// <summary>Whether a normalised IBAN has the right form and check digits (ISO 13616, modulo 97).</summary>
    public static bool IsIban(string iban)
    {
        ArgumentNullException.ThrowIfNull(iban);
        if (iban.Length is < 15 or > 34 || !iban.All(char.IsAsciiLetterOrDigit) || !char.IsAsciiLetterUpper(iban[0]) || !char.IsAsciiLetterUpper(iban[1])
            || !char.IsAsciiDigit(iban[2]) || !char.IsAsciiDigit(iban[3]) || (iban.StartsWith("FI", StringComparison.Ordinal) && iban.Length != 18))
        {
            return false;
        }
        var remainder = 0;
        foreach (var c in iban[4..] + iban[..4])
        {
            remainder = char.IsAsciiDigit(c) ? ((remainder * 10) + (c - '0')) % 97 : ((remainder * 100) + (c - 'A' + 10)) % 97;
        }
        return remainder == 1;
    }

    /// <summary>In groups of four: "FI79 4405 2020 0360 82".</summary>
    public static string FormatIban(string iban)
    {
        ArgumentNullException.ThrowIfNull(iban);
        return string.Join(' ', iban.Chunk(4).Select(c => new string(c)));
    }

    /// <summary>
    /// The 54 digits of the bank bar code, which the web banks take as a "virtual bar code". Null for an account outside
    /// Finland, an amount that does not fit, or a missing reference.
    /// </summary>
    public static string? BarCode(string iban, decimal amount, string? reference, DateOnly due)
    {
        ArgumentNullException.ThrowIfNull(iban);
        if (!iban.StartsWith("FI", StringComparison.Ordinal) || !IsIban(iban) || !iban[2..].All(char.IsAsciiDigit) || !IsValid(reference) || amount is <= 0m or > 999_999.99m)
        {
            return null;
        }
        var cents = (long)(amount * 100m);
        return string.Create(CultureInfo.InvariantCulture, $"4{iban[2..]}{cents:D8}000{reference!.PadLeft(20, '0')}{due:yyMMdd}");
    }

    private static int CheckDigit(string digits)
    {
        ReadOnlySpan<int> weights = [7, 3, 1];
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            sum += (digits[digits.Length - 1 - i] - '0') * weights[i % 3];
        }
        return (10 - (sum % 10)) % 10;
    }
}
