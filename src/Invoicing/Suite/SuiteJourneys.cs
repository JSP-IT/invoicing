using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Invoicing.Suite;

/// <summary>A journey that was made for a customer or a project. It has no price and nothing of the driver's compensation.</summary>
public sealed record CustomerJourney(string Id, int Version, DateOnly Date, string Origin, string Destination, string Purpose, int Meters, TimeTarget? Customer, TimeTarget? Project);

/// <summary>The journeys of a file, or the key of the message that tells why it is not read, and where the mistake is.</summary>
public sealed record JourneyFile(DateOnly From, DateOnly To, IReadOnlyList<CustomerJourney> Journeys, string? Problem = null, string? Where = null)
{
    public static JourneyFile Refused(string problem, string? where = null) => new(default, default, [], problem, where);
}

/// <summary>
/// Reads the journeys that a person has exported from Mileage Tracker (format business-suite/customer-journeys, version 1).
/// The person chooses the file, so nothing connects anywhere, and it works alone and in isolated mode too. Which journeys
/// have been invoiced is known only here.
/// </summary>
public static class SuiteJourneys
{
    public const string App = "mileage-tracker";
    public const string Format = "business-suite/customer-journeys";
    public const int Version = 1;
    public const int MaxJourneys = 5000;
    public const int MaxBytes = 4 * 1024 * 1024;

    private const int MaxMeters = 10_000_000;

    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 16 };

    /// <summary>Checks the whole file. One mistake is enough to refuse it, and fields that are not known are ignored.</summary>
    public static JourneyFile Read(ReadOnlySpan<byte> file)
    {
        if (file.Length > MaxBytes)
        {
            return JourneyFile.Refused("journeys.too_large");
        }
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(file);
            using var json = JsonDocument.Parse(text.TrimStart('\uFEFF'), Strict);
            return Read(json.RootElement);
        }
        // Text that is not UTF-8, JSON that is not valid, and an escape that is half of a character.
        catch (Exception e) when (e is DecoderFallbackException or JsonException or InvalidOperationException)
        {
            return JourneyFile.Refused("journeys.not_journeys");
        }
    }

    private static JourneyFile Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || SuiteCalls.Line(root, "format", 60) != Format || SuiteCalls.Line(root, "app", 40) != App)
        {
            return JourneyFile.Refused("journeys.not_journeys");
        }
        if (Whole(root, "version", 1, int.MaxValue) is not { } version)
        {
            return JourneyFile.Refused("journeys.invalid", "version");
        }
        if (version > Version)
        {
            return JourneyFile.Refused("journeys.newer");
        }
        if (Day(root, "from") is not { } from || Day(root, "to") is not { } to || to < from)
        {
            return JourneyFile.Refused("journeys.invalid", "from, to");
        }
        if (!root.TryGetProperty("journeys", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxJourneys)
        {
            return JourneyFile.Refused("journeys.invalid", "journeys");
        }
        var journeys = new List<CustomerJourney>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, item) in list.EnumerateArray().Index())
        {
            var (journey, wrong) = Journey(item, from, to);
            if (journey is null || !ids.Add(journey.Id))
            {
                return JourneyFile.Refused("journeys.invalid", string.Create(CultureInfo.InvariantCulture, $"journeys {index + 1}: {wrong ?? "id"}"));
            }
            journeys.Add(journey);
        }
        return new(from, to, journeys);
    }

    private static (CustomerJourney? Journey, string? Wrong) Journey(JsonElement item, DateOnly from, DateOnly to)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return (null, "{}");
        }
        if (SuiteCalls.Line(item, "id", 80) is not { } id || !SuiteIds.IsId(id))
        {
            return (null, "id");
        }
        if (Whole(item, "version", 1, int.MaxValue) is not { } version)
        {
            return (null, "version");
        }
        if (Day(item, "date") is not { } date || date < from || date > to)
        {
            return (null, "date");
        }
        if (SuiteCalls.Line(item, "origin", 120) is not { Length: > 0 } origin)
        {
            return (null, "origin");
        }
        if (SuiteCalls.Line(item, "destination", 120) is not { Length: > 0 } destination)
        {
            return (null, "destination");
        }
        if (SuiteCalls.Line(item, "purpose", 200) is not { } purpose)
        {
            return (null, "purpose");
        }
        if (Whole(item, "meters", 1, MaxMeters) is not { } meters)
        {
            return (null, "meters");
        }
        if (!Target(item, "customer", out var customer))
        {
            return (null, "customer");
        }
        // A journey of nobody cannot be told to belong to an invoice.
        return !Target(item, "project", out var project) || (customer is null && project is null)
            ? (null, "project")
            : (new(id, version, date, origin, destination, purpose, meters, customer, project), null);
    }

    /// <summary>False when there is something that is not a customer or a project. None at all is fine.</summary>
    private static bool Target(JsonElement item, string name, out TimeTarget? target)
    {
        target = null;
        if (!item.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (value.ValueKind != JsonValueKind.Object || SuiteCalls.Line(value, "app", 40) is not { } app || !SuiteIds.IsApp(app)
            || SuiteCalls.Line(value, "id", 80) is not { } id || !SuiteIds.IsId(id) || SuiteCalls.Line(value, "name", 200) is not { Length: > 0 } title)
        {
            return false;
        }
        target = new(app, id, SuiteCalls.Line(value, "code", 30) is { Length: > 0 } code ? $"{code} {title}" : title);
        return true;
    }

    private static int? Whole(JsonElement of, string name, int min, int max) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max ? number : null;

    private static DateOnly? Day(JsonElement of, string name) =>
        DateOnly.TryParseExact(SuiteCalls.Line(of, name, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
