# Dota2Assistant

A real-time Dota 2 assistant that will suggest hero picks during the draft and items during the game.

It reads the game through Valve's official **Game State Integration (GSI)**: Dota 2 posts JSON about your match to a local HTTP endpoint. Nothing reads or touches the game's memory.

## Status

| Step | What | State |
|------|------|-------|
| 1 | GSI receiver: Minimal API that receives and logs the live game state | ✅ done |
| 2 | Hero, matchup and item data from OpenDota, cached locally and refreshed daily | ✅ done |
| 3 | Pick suggester (enemy picks entered manually) | ⏳ next |
| 4 | Item suggestions based on gold and enemy heroes | |
| 5 | Overlay window, screen recognition of enemy picks, LLM explanations | |

## Project layout

```
gsi/                                   Dota 2 config file (copy into the game folder)
samples/                               Example GSI payloads for testing without the game
src/Dota2Assistant.Api                 Minimal API that receives GSI (http://localhost:5050)
src/Dota2Assistant.Core                GSI models, state store, change detection,
                                       OpenDota client, hero/item data cache
tests/Dota2Assistant.Core.Tests        xUnit tests
```

## Setup

Requires the .NET 10 SDK.

### 1. Install the GSI config in Dota 2

Copy `gsi/gamestate_integration_dota2assistant.cfg` into:

```
<Steam>\steamapps\common\dota 2 beta\game\dota\cfg\gamestate_integration\
```

Create the `gamestate_integration` folder if it doesn't exist. The default Steam path is `C:\Program Files (x86)\Steam`.

### 2. Add the launch option

In Steam, right-click Dota 2 → **Properties** → **Launch options**, and add:

```
-gamestateintegration
```

### 3. Run the API

```bash
dotnet run --project src/Dota2Assistant.Api
```

Then start Dota 2. The console logs changes as they happen, with real names once the hero data is loaded:

```
Match phase: DOTA_GAMERULES_STATE_HERO_SELECTION -> DOTA_GAMERULES_STATE_GAME_IN_PROGRESS
Hero picked: Axe
Hero reached level 11
Item acquired: Black King Bar (slot3)
Item gone: Magic Wand (slot3)
```

## Endpoints

| Method | Path | Purpose |
|--------|------|---------|
| GET | `/` | Health check |
| POST | `/gsi` | Dota 2 posts the game state here |
| GET | `/state` | Latest parsed state (hero, gold, items, abilities...) |
| GET | `/state/raw` | Exactly what Dota 2 sent last, for discovering new fields (includes the auth token, local use only) |
| GET | `/data/status` | Whether hero/item data is loaded, when it was downloaded, download progress |
| POST | `/data/refresh` | Download fresh data now (runs in the background) |
| GET | `/heroes` | All heroes with public win rate |
| GET | `/heroes/{hero}` | One hero. `{hero}` can be `2`, `axe`, `Axe` or `npc_dota_hero_axe` |
| GET | `/heroes/{hero}/matchups?top=10&minGames=30` | Enemies this hero does best and worst against |
| GET | `/heroes/{hero}/items?top=8` | Most bought items per stage: start, early, mid, late |

## Hero and item data (OpenDota)

On first start the API downloads hero stats, items, matchups and item builds from the [OpenDota API](https://docs.opendota.com/). That's about 250 requests, spaced out to respect the free rate limit, so **the first download takes about 5 minutes**. Watch `/data/status` for progress.

The data is saved to `%LOCALAPPDATA%\Dota2Assistant\dota-data.json`, loads instantly on later starts, and is downloaded again once it's older than 24 hours. If one hero fails to download, its previous data is kept.

Settings in `appsettings.json` under `OpenDota`:

| Setting | Default | Meaning |
|---------|---------|---------|
| `ApiKey` | empty | Optional OpenDota key for higher limits |
| `MinRequestInterval` | `00:00:01.100` | Pause between requests |
| `RefreshAfter` | `1.00:00:00` | Max age of the cache (1 day) |
| `CachePath` | empty | Custom cache file location |

Matchup numbers come from OpenDota's high-level match data, usually a few hundred games per pair. They're a good signal but not exact, so `minGames` filters out pairs with too few games.

## Testing without the game

Open `src/Dota2Assistant.Api/Dota2Assistant.Api.http` in Visual Studio or Rider and send the requests. They post the payloads from `samples/`.

```bash
dotnet test
```

## Auth token

Dota 2 sends the token from the cfg file with every update, and the API rejects anything else. The default `dota2assistant-local-token` is fine for local use. To change it, edit both:

- `gsi/gamestate_integration_dota2assistant.cfg` → `auth.token`
- `src/Dota2Assistant.Api/appsettings.json` → `Gsi:AuthToken`

## Limitations

As a player, GSI only reports **your own** hero, items and stats. It doesn't report enemy picks or enemy items (only spectators get the full draft). Step 3 will start with entering enemy picks manually.

## License

MIT
