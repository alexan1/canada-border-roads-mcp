# Canada border and roads MCP server

A small MCP server in C# that lets an AI app answer "can I drive there today?" from official Canadian data.

| Tool | What it answers |
| --- | --- |
| `get_border_waits` | Waits at Canada-US land crossings in both directions, for travellers and trucks |
| `get_road_conditions` | Highway reports for BC (closures, incidents, winter conditions) and for Alberta, Manitoba, Ontario and Quebec (road surface and visibility) |

No API key is needed. Each source is downloaded at most once every five minutes.

## Install

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 10 or later. Add this to your AI app's MCP settings and restart the app:

    {
      "mcpServers": {
        "border-roads": {
          "command": "dotnet",
          "args": ["dnx", "CanadaBorderRoads.Mcp@1.1.0", "--yes", "--allow-roll-forward"]
        }
      }
    }

If the file already lists servers, add only the `border-roads` part. To find the file:

- **Claude Desktop:** Settings > Developer > Edit Config.
- **Google Antigravity:** Plugins > Installed > MCP Servers > Copy Config File Path.

The first start downloads the package from NuGet, so it can take a little longer.

Try asking: "How long is the wait at the Peace Bridge?" or "How is Highway 1 in BC right now?" or "Is Highway 17 snow covered near Marathon, Ontario?"

## Update

Change the version after `@` to the newest one on [NuGet](https://www.nuget.org/packages/CanadaBorderRoads.Mcp) and restart the app.

Keep the version number in the settings. Without it, the .NET 11 SDK can keep running the copy it already downloaded after a new version is out.

## Run it from source

    dotnet publish src/BorderRoads -c Release -o publish

Then use `"args": ["C:\\path\\to\\canada-border-roads-mcp\\publish\\BorderRoads.dll"]` in the settings above.

To run it over HTTP instead, use `dotnet publish/BorderRoads.dll --http`. The address is `http://localhost:5000/mcp`.

## Before hosting it publicly

- `AllowedHosts` in `appsettings.json` accepts only localhost. Add your own domain.
- There is no sign-in or per-user rate limit. Add a rate limit first.

## Limits

- Border waits are for standard lanes, not NEXUS or FAST.
- The US feed gives a time but no date, so a US report over a day old looks newer than it is.
- DriveBC lists events. Check whether a closure is marked as closed now, closed at set hours, or planned. No report for a road does not mean the road is clear.
- Quebec data covers winter surface and visibility, not closures or accidents.
- Alberta, Manitoba and Ontario data covers road surface and visibility, not collisions, construction or most closures. It comes through Esri Canada, which copies it every 15 minutes. If that copy is over three hours old, the server reports the source as unavailable instead of showing old conditions.
- The other provinces and the territories are not covered.
- Check official sources before you drive.

## Tests

    dotnet test

## Data sources

- Contains information licensed under the [Open Government Licence - Canada](https://open.canada.ca/en/open-government-licence-canada): [CBSA border wait times](https://open.canada.ca/data/en/dataset/d4a716f5-a2fc-4c3c-88ed-451fe05900e4).
- [US Customs and Border Protection border wait times](https://catalog.data.gov/dataset/cbp-border-wait-times), listed as a US government work.
- Contains information licensed under the Open Government Licence - British Columbia: [DriveBC Open511](https://api.open511.gov.bc.ca/help).
- Ministère des Transports et de la Mobilité durable du Québec, [winter road conditions](https://www.donneesquebec.ca/recherche/dataset/condition-routiere-hivernale-du-reseau-routier-mtq), CC BY 4.0.
- Contains information licensed under the [Open Government Licence - Ontario](https://www.ontario.ca/page/open-government-licence-ontario): [Ontario 511](https://511on.ca), via [Esri Canada](https://www.arcgis.com/home/item.html?id=6982052d57d944cc9efa0378841fd10a).
- Contains information from the Government of Manitoba, licensed under the [OpenMB Information and Data Use License](https://www.gov.mb.ca/asset_library/en/legal/OpenMB-Information-Data-Use-Licence.pdf): [Manitoba 511](https://www.manitoba511.ca), via [Esri Canada](https://www.arcgis.com/home/item.html?id=0c86269e06024d67a753fd3337c00a02).
- [511 Alberta](https://511.alberta.ca), Government of Alberta, via [Esri Canada](https://www.arcgis.com/home/item.html?id=092290a24e14457fad68ca404f00b477). **Personal and public non-commercial use only.** Commercial use needs the Government of Alberta's [written permission](https://511.alberta.ca/about/about).

<!-- Lets the MCP Registry check who owns the NuGet package. -->
<!-- mcp-name: io.github.alexan1/canada-border-roads-mcp -->
