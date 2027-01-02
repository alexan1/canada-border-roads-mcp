using System.Text.Json;
using System.Text.RegularExpressions;

namespace BorderRoads;

/// <summary>
/// Road surface conditions for Ontario, Alberta and Manitoba. The provinces' own APIs need a key. Esri Canada
/// republishes them every 15 minutes in public ArcGIS layers that do not.
/// </summary>
public partial class EsriRoadService(HttpClient http, FeedCache cache, TimeProvider clock)
{
    private const string Root = "https://services.arcgis.com/wjcPoefzjpzCgffS/arcgis/rest/services/";

    private static readonly Dictionary<string, (string Name, string Layer)> Layers = new()
    {
        ["ON"] = ("Ontario 511", Root + "Ontario_511/FeatureServer/3"),
        ["AB"] = ("511 Alberta", Root + "Alberta511/FeatureServer/3"),
        ["MB"] = ("Manitoba 511", Root + "Manitoba_511/FeatureServer/4"),
    };

    /// <summary>
    /// A layer keeps answering with its last rows if Esri stops updating it, as happened to Saskatchewan's.
    /// Older rows than this are refused instead of being shown as current.
    /// </summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(3);

    public Task<Feed<List<RoadReport>>> GetAsync(string province, CancellationToken ct)
    {
        var (name, layer) = Layers[province];
        return cache.GetAsync(name, TimeSpan.FromMinutes(5), async c =>
        {
            using (var info = await LoadAsync(layer + "?f=json", c))
            {
                var edited = info.RootElement.GetProperty("editingInfo").GetProperty("dataLastEditDate").GetInt64();
                if (clock.GetUtcNow() - DateTimeOffset.FromUnixTimeMilliseconds(edited) > MaxAge)
                    throw new StaleFeedException();
            }

            var all = new List<RoadReport>();
            while (true)
            {
                using var page = await LoadAsync(
                    $"{layer}/query?where=1%3D1&outFields=*&returnGeometry=false&orderByFields=OBJECTID&resultOffset={all.Count}&f=json", c);
                var rows = Parse(page.RootElement.GetProperty("features")).ToList();
                all.AddRange(rows);
                var more = page.RootElement.TryGetProperty("exceededTransferLimit", out var m) && m.ValueKind == JsonValueKind.True;
                if (!more || rows.Count == 0) break;
            }
            return all.Count > 0 ? all : throw new FormatException($"The {name} layer is empty.");
        }, ct);
    }

    private async Task<JsonDocument> LoadAsync(string url, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(url, ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public static IEnumerable<RoadReport> Parse(JsonElement features)
    {
        foreach (var f in features.EnumerateArray())
        {
            var a = f.GetProperty("attributes");
            // Ontario names its columns differently and has no secondary conditions.
            var primary = Expand(Str(a, "Primary_Condition") ?? Str(a, "Condition") ?? "No Report");
            var secondary = Str(a, "Secondary_Conditions");
            if (Str(a, "Drifting") == "Yes") secondary = "Drifting snow";
            var visibility = Str(a, "Visibility");
            var closed = Text.Contains(primary, "closed");
            var road = Str(a, "RoadwayName") ?? "";
            yield return new RoadReport(
                road.Length > 0 && char.IsDigit(road[0]) ? $"Highway {road}" : road,
                Str(a, "LocationDescription") ?? "", Str(a, "AreaName") ?? Str(a, "Region") ?? "", "ROAD_CONDITION",
                secondary is null ? primary : $"{primary} ({secondary.Replace(",", ", ")})",
                visibility, closed ? "closed now" : null, null, null, null, Str(a, "LastUpdated"),
                (closed ? 100 : Rank(Text.Normalize(primary)))
                + Text.Normalize(visibility) switch { "zero" => 35, "poor" => 10, "fair" or "reduced" => 5, _ => 0 });
        }
    }

    // The same scale as Quebec's codes in RoadConditionService.
    private static int Rank(string condition)
    {
        if (condition.Contains("not recommended")) return 60;
        if (condition.StartsWith("bare")) return condition.Contains("wet") ? 5 : 0;
        if (condition == "no report") return 0;
        var partly = condition.Contains("partly");
        if (condition.Contains("ice") || condition.Contains("icy")) return partly ? 25 : 40;
        if (condition.Contains("snow") || condition.Contains("covered")) return partly ? 20 : 30;
        return 10;
    }

    // Alberta shortens its terms: "Ptly Cvd Snw".
    private static string Expand(string condition) =>
        condition.Replace("Ptly", "Partly").Replace("Cvd", "Covered").Replace("Snw", "Snow");

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && s.Trim().Length > 0
            ? Spaces().Replace(s.Trim(), " ") : null;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

public class StaleFeedException() : Exception("The source has stopped updating.");
