using System.Globalization;
using System.Text.RegularExpressions;

namespace Invoicing.Suite;

/// <summary>The ids that the suite's apps use for each other's records (integration contract 1).</summary>
public static partial class SuiteIds
{
    /// <summary>The most ids in one request.</summary>
    public const int MaxIds = 50;

    public static bool IsId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static bool IsApp(string? app) => app is not null && AppPattern().IsMatch(app);

    /// <summary>The id of an invoice or a credit note.</summary>
    public static string Invoice(int id) => string.Create(CultureInfo.InvariantCulture, $"invoice:{id}");

    /// <summary>The number of a record at the end of the address of its page, or null when the address does not have one.</summary>
    public static string? Number(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && NumberPattern().Match(address.AbsolutePath) is { Success: true } number ? number.Groups[1].Value : null;

    /// <summary>Reads a list of 1 to 50 ids separated by commas.</summary>
    public static bool TryGetList(string? text, out List<string> ids)
    {
        ids = [.. (text ?? "").Split(',').Distinct(StringComparer.Ordinal)];
        return ids.Count <= MaxIds && ids.TrueForAll(IsId);
    }

    /// <summary>Reads an optional list of at most 50 records of apps as app/id, separated by commas.</summary>
    public static bool TryGetRefs(string? text, out List<string> refs)
    {
        refs = string.IsNullOrEmpty(text) ? [] : [.. text.Split(',').Distinct(StringComparer.Ordinal)];
        return refs.Count <= MaxIds && refs.TrueForAll(r => r.Split('/') is [var app, var id] && IsApp(app) && IsId(id));
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.:-]{1,80}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"/([0-9]{1,18})/?\z")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")]
    private static partial Regex AppPattern();
}
