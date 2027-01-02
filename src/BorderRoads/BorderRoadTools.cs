using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace BorderRoads;

public record BorderWaitResult(
    int Matched, List<BorderWait> Crossings, DateTimeOffset FetchedAt,
    string? Warning, string Note, string Attribution);

public record RoadResult(
    string Province, int Matched, int Returned, List<RoadReport> Reports, DateTimeOffset FetchedAt,
    string? Warning, string Note, string Attribution);

[McpServerToolType]
public class BorderRoadTools(BorderWaitService intoCanada, UsBorderWaitService intoUs, RoadConditionService roads, EsriRoadService esriRoads)
{
    [McpServerTool(Name = "get_border_waits", ReadOnly = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Current waits at Canada-US land crossings, in both directions: entering Canada and entering the US. Covers travellers and commercial trucks. Each result says its Direction.")]
    public async Task<BorderWaitResult> GetBorderWaits(
        [Description("'canada' for waits entering Canada, 'us' for waits entering the US. Leave out for both.")] string? direction = null,
        [Description("Part of a crossing or town name on either side, such as 'Peace Bridge', 'Surrey' or 'Detroit'. Leave out for all.")] string? crossing = null,
        [Description("Two-letter Canadian province, such as BC, ON or QC. Leave out for all.")] string? province = null,
        CancellationToken ct = default)
    {
        var (toCanada, toUs) = Text.Normalize(direction) switch
        {
            "" or "both" => (true, true),
            "canada" or "ca" or "entering canada" => (true, false),
            "us" or "usa" or "united states" or "entering the us" => (false, true),
            _ => throw new McpException("Direction must be 'canada' or 'us'. Leave it out for both."),
        };

        // Start both downloads before waiting for either.
        var sources = new List<Task<Feed<List<BorderWait>>>>();
        if (toCanada) sources.Add(Load(() => intoCanada.GetAsync(ct)));
        if (toUs) sources.Add(Load(() => intoUs.GetAsync(ct)));

        // If only one of two sources is down, still answer with the other and say what is missing.
        var feeds = new List<Feed<List<BorderWait>>>();
        var warnings = new List<string>();
        McpException? error = null;
        foreach (var source in sources)
        {
            try
            {
                var feed = await source;
                feeds.Add(feed);
                if (feed.Warning is not null) warnings.Add(feed.Warning);
            }
            catch (McpException ex)
            {
                error = ex;
                warnings.Add(ex.Message);
            }
        }
        if (feeds.Count == 0) throw error!;

        var matches = feeds.SelectMany(f => f.Data)
            .Where(w => string.IsNullOrWhiteSpace(crossing) || Text.Contains($"{w.Crossing} {w.Location}", crossing))
            .Where(w => string.IsNullOrWhiteSpace(province) || w.Province.Equals(province.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new(matches.Count, matches, feeds.Min(f => f.FetchedAt), warnings.Count > 0 ? string.Join(" ", warnings) : null,
            "Waits are estimates for standard lanes, not NEXUS or FAST. Null minutes mean the feed gives no number, not that there is no wait. AgeMinutes is how old each report is; reports can be hours old. The two countries can name the same crossing differently. A crossing that is missing here is not in the feed.",
            "Entering Canada: contains information licensed under the Open Government Licence - Canada (Canada Border Services Agency). Entering the US: U.S. Customs and Border Protection. Neither agency endorses this tool.");
    }

    [McpServerTool(Name = "get_road_conditions", ReadOnly = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Current highway conditions in British Columbia (closures, incidents, weather and winter conditions), or in Alberta, Manitoba, Ontario or Quebec (road surface and visibility by road section, but not incidents). Worst first. Other provinces are not covered.")]
    public async Task<RoadResult> GetRoadConditions(
        [Description("BC, AB, MB, ON or QC.")] string province,
        [Description("Highway number or name, such as '1', 'Highway 99' or '20'. Leave out for all.")] string? road = null,
        [Description("Place or region to look for, such as 'Hope' or 'Gaspésie'. Accents are optional. Leave out for all.")] string? place = null,
        [Description("BC only: also include construction and special events that do not close the road.")] bool includeConstruction = false,
        [Description("Most reports to return, 1 to 100.")] int limit = 25,
        CancellationToken ct = default)
    {
        var code = Text.Normalize(province) switch
        {
            "bc" or "british columbia" => "BC",
            "ab" or "alberta" => "AB",
            "mb" or "manitoba" => "MB",
            "on" or "ontario" => "ON",
            "qc" or "quebec" => "QC",
            _ => throw new McpException("Only BC, AB, MB, ON and QC are covered. Do not infer conditions for other provinces from this tool."),
        };
        var feed = await Load(() => code switch
        {
            "BC" => roads.GetBcAsync(ct),
            "QC" => roads.GetQcAsync(ct),
            _ => esriRoads.GetAsync(code, ct),
        });
        var matches = feed.Data
            .Where(r => includeConstruction || r.Closure is not null || r.Type is not ("CONSTRUCTION" or "SPECIAL_EVENT"))
            .Where(r => string.IsNullOrWhiteSpace(road) || IsOn(r, road))
            .Where(r => string.IsNullOrWhiteSpace(place) || Text.Contains($"{r.Section} {r.Area} {r.Condition}", place))
            .OrderByDescending(r => r.Rank)
            .ToList();
        var shown = matches.Take(Math.Clamp(limit, 1, 100)).ToList();
        var (note, attribution) = code switch
        {
            "BC" => (
                "DriveBC lists events, so no report for a road means nothing was reported, not that it is clear. Closure says whether a road is closed now, closed at set hours, or only planned to close; a closure can be one ramp or short section, so read Condition, which can also mention a closure that Closure misses. Starts and Ends are UTC. Rank is only this server's sort order.",
                "Contains information licensed under the Open Government Licence - British Columbia (DriveBC)."),
            "QC" => (
                "Covers winter surface and visibility only, not closures or accidents: check Quebec 511 for those. Since is when the current condition began. Rank is only this server's sort order.",
                "Source: Ministère des Transports et de la Mobilité durable du Québec, via Données Québec, CC BY 4.0. Reformatted."),
            "ON" => (SurfaceNote("Ontario 511 (511on.ca)"),
                "Contains information licensed under the Open Government Licence - Ontario (Ontario 511), via Esri Canada. Reformatted."),
            "AB" => (SurfaceNote("511 Alberta (511.alberta.ca)"),
                "Source: 511 Alberta, Government of Alberta, via Esri Canada. Reformatted. Free to reproduce for personal and public non-commercial use only; commercial use needs the Government of Alberta's permission."),
            _ => (SurfaceNote("Manitoba 511 (manitoba511.ca)"),
                "Contains information from the Government of Manitoba, licensed under the OpenMB Information and Data Use License (Manitoba.ca/OpenMB), via Esri Canada. Reformatted."),
        };
        return new(code, matches.Count, shown.Count, shown, feed.FetchedAt, feed.Warning, note, attribution);
    }

    private static string SurfaceNote(string official) =>
        $"Covers road surface and visibility only. Collisions, construction and most closures are not included: check {official} for those. 'No Report' means the condition is unknown, not that the road is clear. Updated is the date of each report, which can be days old. Rank is only this server's sort order.";

    // DriveBC files smaller roads under "Other Roads" and names them only in the description.
    private static bool IsOn(RoadReport r, string road) =>
        Text.MatchesRoad(r.Road, road) ||
        (r.Road == "Other Roads" && road.Any(char.IsLetter) && !road.Any(char.IsDigit) && Text.Contains(r.Condition, road));

    // McpException messages reach the AI; other exceptions are hidden behind a generic error.
    private static async Task<T> Load<T>(Func<Task<T>> load)
    {
        try { return await load(); }
        catch (FeedUnavailableException ex) { throw new McpException(ex.Message, ex); }
    }
}
