# Dota2Assistant

A real-time Dota 2 assistant that will suggest hero picks during the draft and items during the game.

It reads the game through Valve's official **Game State Integration (GSI)**: Dota 2 posts JSON about your match to a local HTTP endpoint. Nothing reads or touches the game's memory.

## Status

| Step | What | State |
|------|------|-------|
| 1 | GSI receiver: Minimal API that receives and logs the live game state | ✅ done |
| 2 | Hero and item data from OpenDota / STRATZ, cached locally | ⏳ next |
| 3 | Pick suggester (enemy picks entered manually) | |
| 4 | Item suggestions based on gold and enemy heroes | |
| 5 | Overlay window, screen recognition of enemy picks, LLM explanations | |

## Project layout

```
gsi/                                   Dota 2 config file (copy into the game folder)
samples/                               Example GSI payloads for testing without the game
src/Dota2Assistant.Api                 Minimal API that receives GSI (http://localhost:5050)
src/Dota2Assistant.Core                GSI models, state store, change detection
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

Then start Dota 2. The console logs changes as they happen:

```
Match phase: DOTA_GAMERULES_STATE_HERO_SELECTION -> DOTA_GAMERULES_STATE_GAME_IN_PROGRESS
Hero picked: npc_dota_hero_axe
Hero reached level 11
Item acquired: item_black_king_bar (slot3)
Item gone: item_magic_wand (slot3)
```

## Endpoints

| Method | Path | Purpose |
|--------|------|---------|
| GET | `/` | Health check |
| POST | `/gsi` | Dota 2 posts the game state here |
| GET | `/state` | Latest parsed state (hero, gold, items, abilities...) |
| GET | `/state/raw` | Exactly what Dota 2 sent last, for discovering new fields (includes the auth token, local use only) |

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
