namespace Invoicing.Core;

/// <summary>Rounding of amounts. docs/calculations.md describes every rule.</summary>
public static class Money
{
    /// <summary>The largest amount of one row, in either direction. It keeps every sum well inside what the database stores.</summary>
    public const decimal Max = 999_999_999.99m;

    /// <summary>To cents, halves away from zero.</summary>
    public static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Whether the number has at most the given number of decimals.</summary>
    public static bool HasDecimals(decimal value, int atMost) => decimal.Round(value, atMost) == value;
}
