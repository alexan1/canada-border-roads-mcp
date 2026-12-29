using System.Net;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using BorderRoads;

public class ServerTests
{
    private const string Csv = """
        Customs Office;; Location;; Last updated;; Commercial Flow - Canada bound;; Commercial Flow - U.S. bound;; Travellers Flow - Canada bound;; Travellers Flow - U.S. bound;;
        St-Bernard-de-Lacolle;; Saint-Bernard-de-Lacolle, QC/Champlain, NY;; 2026-12-21 20:52 EST;; No Delay;; --;; 15 minutes;; --;;
        Pacific Highway;; Surrey, BC/Blaine, WA;; 2026-12-21 19:20 PDT;; 5 minutes;; --;; 1 hour 10 minutes;; --;;
        Douglas;; Surrey, BC/Blaine, WA;; 2026-12-21 19:20 PDT;; Not Applicable;; --;; No Delay;; --;;
        """;

    private const string Bc = """
        {"events":[
          {"event_type":"CONSTRUCTION","severity":"MINOR","description":"Paving","roads":[{"name":"Highway 1","state":"ALL_LANES_OPEN"}]},
          {"event_type":"ROAD_CONDITION","severity":"MINOR","description":"Compact snow near Hope","roads":[{"name":"Highway 1","state":"ALL_LANES_OPEN"}],"areas":[{"name":"Lower Mainland"}]},
          {"event_type":"ROAD_CONDITION","severity":"MAJOR","description":"Ice","roads":[{"name":"Highway 16"}]},
          {"event_type":"CONSTRUCTION","severity":"MINOR","description":"Bridge work","roads":[{"name":"Highway 1","state":"CLOSED"}],"schedule":{"intervals":["2026-12-20T00:00/"]}},
          {"event_type":"CONSTRUCTION","severity":"MAJOR","description":"Avalanche control","roads":[{"name":"Highway 93","state":"CLOSED"}],"schedule":{"intervals":["2026-12-22T03:00/2026-12-22T04:00"]}},
          {"event_type":"CONSTRUCTION","severity":"MAJOR","description":"Bridge work from Gilbert Road. From 10:00 PM to 6:00 AM PDT the next day.","roads":[{"name":"Other Roads","state":"CLOSED"}],"schedule":{"intervals":["2026-09-15T05:00/2027-01-31T13:00"]}}
        ]}
        """;

    private const string Qc = """
        {"features":[
          {"properties":{"NumeroRoute":199,"NomRoute":"","NomRegion":"Bas-Saint-Laurent—Gaspésie","LocalisationDebutEN":"Cap Gridley","LocalisationFinEN":"Étang-du-Nord","CodeEtatChaussee":"Dm","DescriptionEtatChausseeEN":"Bare and wet","CodeVisibilite":"B","DescriptionVisibiliteEN":"Good"}},
          {"properties":{"NumeroRoute":132,"NomRegion":"Gaspésie","CodeEtatChaussee":"G","DescriptionEtatChausseeEN":"Icy","CodeVisibilite":"R"}}
        ]}
        """;

    private const string Us = """
        [
          {"port_number":"300402","border":"Canadian Border","port_name":"Blaine","crossing_name":"Peace Arch",
           "commercial_vehicle_lanes":{"standard_lanes":{"update_time":"","operational_status":"N/A","delay_minutes":""}},
           "passenger_vehicle_lanes":{"standard_lanes":{"update_time":"At 6:00 pm PST","operational_status":"delay","delay_minutes":"60"}}},
          {"port_number":"021201","border":"Canadian Border","port_name":"Highgate Springs","crossing_name":"",
           "commercial_vehicle_lanes":{"standard_lanes":{"update_time":"At 11:00 pm EST","operational_status":"no delay","delay_minutes":"0"}},
           "passenger_vehicle_lanes":{"standard_lanes":{"update_time":"At 11:00 pm EST","operational_status":"Update Pending","delay_minutes":""}}},
          {"port_number":"999999","border":"Canadian Border","port_name":"Newtown","crossing_name":"",
           "commercial_vehicle_lanes":{"standard_lanes":{}},"passenger_vehicle_lanes":{"standard_lanes":{}}},
          {"port_number":"380001","border":"Canadian Border","port_name":"Detroit","crossing_name":"Ambassador Bridge",
           "commercial_vehicle_lanes":{"standard_lanes":{"update_time":"At 7:00 pm EST","operational_status":"delay","delay_minutes":"20"}},
           "passenger_vehicle_lanes":{"standard_lanes":{"update_time":"At 9:00 pm EST","operational_status":"no delay","delay_minutes":"5"}}},
          {"port_number":"250401","border":"Mexican Border","port_name":"San Ysidro","crossing_name":""}
        ]
        """;

    private sealed class Stub : HttpMessageHandler
    {
        public int Calls;
        public bool Down;
        public string? DownHost;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            var body = r.RequestUri!.Host switch { "www.cbsa-asfc.gc.ca" => Csv, "bwt.cbp.gov" => Us, "api.open511.gov.bc.ca" => Bc, _ => Qc };
            return Task.FromResult(new HttpResponseMessage(Down || DownHost == r.RequestUri.Host ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 22, 2, 52, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Stub _stub = new();
    private readonly Clock _clock = new();
    private readonly BorderRoadTools _tools;

    public ServerTests()
    {
        var http = new HttpClient(_stub);
        var cache = new FeedCache(_clock);
        _tools = new(new BorderWaitService(http, cache, _clock), new UsBorderWaitService(http, cache, _clock), new RoadConditionService(http, cache, _clock));
    }

    [Fact]
    public async Task Border_reads_waits_directions_and_age()
    {
        var w = Assert.Single((await _tools.GetBorderWaits("canada", "lacolle")).Crossings);
        Assert.Equal((15, 0, "QC", 60), (w.TravellerMinutes, w.CommercialMinutes, w.Province, w.AgeMinutes));
    }

    [Fact]
    public async Task Border_missing_number_is_null_and_hours_are_added()
    {
        var bc = (await _tools.GetBorderWaits("canada", province: "bc")).Crossings;
        Assert.Equal(70, bc[0].TravellerMinutes);
        Assert.Null(bc[1].CommercialMinutes);
    }

    [Fact]
    public void Border_changed_columns_fail() =>
        Assert.Throws<FormatException>(() => BorderWaitService.Parse("Name;; Wait\nPeace Bridge;; 5 minutes"));

    [Fact]
    public async Task Both_directions_are_returned_and_found_by_canadian_town()
    {
        var waits = (await _tools.GetBorderWaits(crossing: "Surrey")).Crossings;
        Assert.Equal(["Entering Canada", "Entering Canada", "Entering the US"], waits.Select(w => w.Direction));
        // 18:00 PST is 02:00 UTC, and the test clock says 02:52.
        var us = waits[2];
        Assert.Equal(("Peace Arch", "BC", 60, 52), (us.Crossing, us.Province, us.TravellerMinutes, us.AgeMinutes));
        Assert.Null(us.CommercialMinutes);
    }

    [Fact]
    public async Task Us_skips_mexico_keeps_unknown_ports_and_dates_old_reports_to_yesterday()
    {
        var waits = (await _tools.GetBorderWaits("us")).Crossings;
        Assert.Equal(["Peace Arch", "Highgate Springs", "Newtown", "Ambassador Bridge"], waits.Select(w => w.Crossing));
        Assert.Equal((null, "Update Pending", 0), (waits[1].TravellerMinutes, waits[1].TravellerWait, waits[1].CommercialMinutes));
        Assert.Equal("2026-12-20 23:00 EST", waits[1].LastUpdated); // it is 21:52 EST on the 21st
        Assert.Equal("2026-12-21 19:00 EST", waits[3].LastUpdated); // the older of cars and trucks
        Assert.Equal((null, null), (waits[2].TravellerMinutes, waits[2].AgeMinutes));
    }

    [Theory]
    [InlineData("At Noon EST", "2026-12-21 12:00 EST")]
    [InlineData("At Midnight EST", "2026-12-21 00:00 EST")]
    [InlineData("soon", "soon")]
    public void Us_times_are_read(string text, string expected) =>
        Assert.Equal(expected, UsBorderWaitService.Timestamp(text, _clock.Now));

    [Fact]
    public async Task One_country_down_still_returns_the_other_with_a_warning()
    {
        _stub.DownHost = "bwt.cbp.gov";
        var r = await _tools.GetBorderWaits();
        Assert.Contains("CBP", r.Warning);
        Assert.All(r.Crossings, w => Assert.Equal("Entering Canada", w.Direction));
        await Assert.ThrowsAsync<McpException>(() => _tools.GetBorderWaits("us"));
        await Assert.ThrowsAsync<McpException>(() => _tools.GetBorderWaits("mexico"));
    }

    [Fact]
    public async Task Bc_matches_whole_road_numbers_and_puts_closures_first()
    {
        var r = await _tools.GetRoadConditions("BC", "Highway 1");
        Assert.Equal(["Bridge work", "Compact snow near Hope"], r.Reports.Select(x => x.Condition));
        Assert.Equal("closed now", r.Reports[0].Closure);
        Assert.Equal(3, (await _tools.GetRoadConditions("BC", "1", includeConstruction: true)).Matched);
    }

    [Fact]
    public async Task Bc_closure_follows_its_schedule()
    {
        async Task<List<string?>> Closure(string road) =>
            (await _tools.GetRoadConditions("BC", road)).Reports.Select(x => x.Closure).ToList();
        Assert.Equal(["closed at set hours"], await Closure("Gilbert Road"));
        Assert.Equal(["planned"], await Closure("93")); // 02:52, starts 03:00
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.Equal(["closed now"], await Closure("93"));
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Empty(await Closure("93"));
    }

    [Fact]
    public async Task Qc_sorts_worst_first_and_ignores_accents()
    {
        var r = await _tools.GetRoadConditions("Québec", place: "gaspesie");
        Assert.Equal(["Icy", "Bare and wet"], r.Reports.Select(x => x.Condition));
        Assert.Equal(1, (await _tools.GetRoadConditions("QC", "199")).Matched);
    }

    [Fact]
    public async Task Other_provinces_are_refused() =>
        await Assert.ThrowsAsync<McpException>(() => _tools.GetRoadConditions("ON"));

    [Fact]
    public async Task Cache_limits_calls_then_serves_old_copy_with_warning_then_fails()
    {
        await _tools.GetBorderWaits();
        await _tools.GetBorderWaits();
        Assert.Equal(2, _stub.Calls); // one per country

        _stub.Down = true;
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.NotNull((await _tools.GetBorderWaits()).Warning);

        _clock.Now += TimeSpan.FromHours(1);
        await Assert.ThrowsAsync<McpException>(() => _tools.GetBorderWaits());
    }

    [Fact]
    public async Task Real_client_can_start_the_server_and_list_tools()
    {
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = [typeof(BorderRoadTools).Assembly.Location],
        }));
        Assert.Equal(["get_border_waits", "get_road_conditions"], (await client.ListToolsAsync()).Select(t => t.Name).Order());
    }
}
