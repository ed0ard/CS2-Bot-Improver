# Bot Preaim

Bots briefly check common positions as they approach an opening. CS2 decides how to turn the camera. The plugin passes a low-priority target to `CCSBot::SetLookAt` for 0.2 seconds, with a 10° tolerance and the attack flag cleared.

### Install on Windows

Build with the .NET 10 SDK. From the repository root, run

```powershell
dotnet publish addons/counterstrikesharp/plugins/BotPreaim/BotPreaim.csproj -c Release -o out/BotPreaim
```

Copy the published `BotPreaim` folder, including `gamedata.json` and `maps/`, to `game/csgo/addons/counterstrikesharp/plugins/`. Use CounterStrikeSharp 1.0.380 or later. The native binding currently supports Windows x64. A missing signature or a mismatch between the native look state and the CS2 schema disables the plugin for that map and writes the reason to the server log.

Preaim starts enabled. The server console, listen-server host or a CounterStrikeSharp root admin can run `css_bot_preaim off`, `css_bot_preaim on` and `css_bot_preaim status`. The switch lasts until the plugin reloads. Status counts route matches and accepted requests for cover and observed points separately. Counts reset when a map loads or preaim is re-enabled.

### How it picks a point

The bot's position, height and movement direction identify a short route through an opening. The plugin looks up to 50 units ahead along that route. It waits until an opponent could have reached the point, prefers cover, and remembers checked positions for 10 seconds. A view direction check and a short list of world traces skip points already in plain sight.

The plugin yields during combat, utility use, objective interactions and existing look requests. It uses the bot's own state and static map data. It never queries other players for a target. Maps without a matching file play normally.

### Map data

The seven files are compressed UTF-8 JSON. They contain precomputed sightlines for the stock maps. The inputs were CS2 navigation and static world collision, plus positions from our preaim datasets. Dust II uses candidate standing positions. The other six maps use positions observed in demos. Only points referenced by routes are included.

To inspect one file from this directory, run

```sh
python -c "import gzip,json; d=json.load(gzip.open('maps/de_inferno.json.gz')); print(d['map'], len(d['routes']), d['routes'][0])"
```

Each file has `version` 1 and a `map` matching the map name. Coordinates are in Source units.

- `spots` rows contain `[x, y, z, earliest T arrival, earliest CT arrival]`. The position is the final look target. Times are seconds from round start.
- The first `coverCount` rows are cover points. Remaining rows are supplemental positions.
- `routes` rows contain `[startX, startY, startZ, endX, endY, endZ, openings]`. Each opening is a pair of distance from the start and zero-based spot index, sorted by increasing distance.

The offline bake connects the midpoints of the entry and exit shared edges in each walkable area. It samples visibility every 25 units and at the exit, from 62 units above the floor. A point enters the list when it first becomes visible off to the side within 2,000 units. Points visible at the start are skipped. Regenerate affected routes when a map update moves cover or changes sightlines. The runtime matches by map name, so a custom version with the same name may need its own data.
