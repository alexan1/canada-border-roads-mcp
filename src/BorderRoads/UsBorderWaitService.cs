using System.Globalization;
using System.Text.Json;

namespace BorderRoads;

/// <summary>Waits to enter the US from Canada, from the US Customs and Border Protection (CBP) feed.</summary>
public class UsBorderWaitService(HttpClient http, FeedCache cache, TimeProvider clock)
{
    public const string Direction = "Entering the US";
    public const string Url = "https://bwt.cbp.gov/api/bwtnew";

    // CBP names only the US side. This adds the Canadian town, so "Surrey" or "BC" finds these crossings too.
    // A port that is missing here is still returned, but without its Canadian side.
    private static readonly Dictionary<string, string> CanadianSide = new()
    {
        ["011501"] = "St. Stephen, NB", ["011502"] = "St. Stephen, NB", ["011503"] = "St. Stephen, NB",
        ["010601"] = "Belleville, NB", ["L01901"] = "Edmundston, NB",
        ["010401"] = "Saint-Théophile, QC", ["021101"] = "Stanhope, QC", ["020901"] = "Stanstead, QC",
        ["021201"] = "Saint-Armand, QC", ["071201"] = "Saint-Bernard-de-Lacolle, QC",
        ["070401"] = "Cornwall, ON", ["070101"] = "Prescott, ON", ["070801"] = "Lansdowne, ON",
        ["090101"] = "Fort Erie, ON", ["090102"] = "Niagara Falls, ON", ["090103"] = "Niagara Falls, ON",
        ["090104"] = "Queenston, ON", ["380201"] = "Sarnia, ON", ["380001"] = "Windsor, ON",
        ["380002"] = "Windsor, ON", ["380102"] = "Windsor, ON", ["380301"] = "Sault Ste. Marie, ON",
        ["360401"] = "Fort Frances, ON", ["340101"] = "Emerson, MB", ["331001"] = "Coutts, AB",
        ["300901"] = "Huntingdon, BC", ["302301"] = "Aldergrove, BC", ["300401"] = "Surrey, BC",
        ["300402"] = "Surrey, BC", ["300403"] = "Delta, BC",
    };

    public async Task<Feed<List<BorderWait>>> GetAsync(CancellationToken ct)
    {
        var feed = await cache.GetAsync("CBP border wait", TimeSpan.FromMinutes(5), async c =>
        {
            await using var stream = await http.GetStreamAsync(Url, c);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: c);
            return Parse(doc.RootElement, clock.GetUtcNow());
        }, ct);
        var now = clock.GetUtcNow();
        return new(feed.Data.Select(w => w with { AgeMinutes = BorderWaitService.Age(w.LastUpdated, now) }).ToList(),
            feed.FetchedAt, feed.Warning);
    }

    public static List<BorderWait> Parse(JsonElement ports, DateTimeOffset now)
    {
        var waits = new List<BorderWait>();
        foreach (var port in ports.EnumerateArray())
        {
            if (Str(port, "border") != "Canadian Border") continue; // the feed also has the Mexican border

            var town = Str(port, "port_name");
            var crossing = Str(port, "crossing_name");
            var canada = CanadianSide.GetValueOrDefault(Str(port, "port_number"), "");
            var cars = port.GetProperty("passenger_vehicle_lanes").GetProperty("standard_lanes");
            var trucks = port.GetProperty("commercial_vehicle_lanes").GetProperty("standard_lanes");

            waits.Add(new BorderWait(
                Direction, crossing == "" ? town : crossing,
                canada == "" ? town : $"{canada}/{town}",
                canada.Split(',')[^1].Trim(),
                Wait(cars), Minutes(cars), Wait(trucks), Minutes(trucks),
                Oldest(Str(cars, "update_time"), Str(trucks, "update_time"), now), null));
        }
        return waits.Count > 0 ? waits : throw new FormatException("The US border feed has no Canadian crossings.");
    }

    /// <summary>Null means the feed gives no number (closed or not reported). It never means zero.</summary>
    private static int? Minutes(JsonElement lanes) =>
        Str(lanes, "operational_status").ToLowerInvariant() is "delay" or "no delay" &&
        int.TryParse(Str(lanes, "delay_minutes"), out var minutes) ? minutes : null;

    private static string Wait(JsonElement lanes) =>
        Minutes(lanes) switch
        {
            0 => "No Delay",
            { } minutes => $"{minutes} minutes",
            null => Str(lanes, "operational_status") is { Length: > 0 } status ? status : "Unknown",
        };

    /// <summary>Cars and trucks can be reported at different times. The older one is used, so neither looks newer than it is.</summary>
    private static string Oldest(string cars, string trucks, DateTimeOffset now) =>
        new[] { cars, trucks }.Where(t => t != "").Select(t => Timestamp(t, now))
            .MaxBy(t => BorderWaitService.Age(t, now) ?? -1) ?? "";

    /// <summary>
    /// Turns "At 4:57 pm EST" into "2026-12-29 16:57 EST". The feed gives no date, so this uses the
    /// latest day on which that time has already passed. A report over a day old would look newer than it is.
    /// </summary>
    public static string Timestamp(string text, DateTimeOffset now)
    {
        var value = text.Replace("At ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("noon", "12:00 pm", StringComparison.OrdinalIgnoreCase)
            .Replace("midnight", "12:00 am", StringComparison.OrdinalIgnoreCase).Trim();
        var cut = value.LastIndexOf(' ');
        if (cut < 0 || !BorderWaitService.Zones.TryGetValue(value[(cut + 1)..], out var hours) ||
            !TimeOnly.TryParseExact(value[..cut], "h:mm tt", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return text;

        // Allow a few minutes for a clock that runs ahead of ours.
        var latest = now.ToOffset(TimeSpan.FromHours(hours)).AddMinutes(5);
        var day = DateOnly.FromDateTime(latest.DateTime);
        if (time > TimeOnly.FromDateTime(latest.DateTime)) day = day.AddDays(-1);
        return $"{day:yyyy-MM-dd} {time:HH:mm} {value[(cut + 1)..]}";
    }

    private static string Str(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? "" : v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!.Trim(),
        JsonValueKind.Number => v.GetRawText(),
        _ => "",
    };
}
