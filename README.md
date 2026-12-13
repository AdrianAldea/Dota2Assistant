# Dota2Assistant

A real-time Dota 2 assistant that will suggest hero picks during the draft and items during the game.

It reads the game through Valve's official **Game State Integration (GSI)**: Dota 2 posts JSON about your match to a local HTTP endpoint. Nothing reads or touches the game's memory.

## Status

| Step | What | State |
|------|------|-------|
| 1 | GSI receiver: Minimal API that receives and logs the live game state | ✅ done |
| 2 | Hero, matchup and item data from OpenDota, cached locally and refreshed daily | ✅ done |
| 3 | Pick suggester with a draft page (enemy picks entered manually) | ✅ done |
| 4 | Item suggestions based on your hero, gold, items and the enemy heroes | ✅ done |
| 5 | "Ask Claude" explanations of picks and items | ✅ done |
| 6 | Always-on-top overlay window (Windows) | ✅ done |
| 7 | Detect enemy picks automatically (experimental) | ✅ done, needs a real-match test |

## Project layout

```
gsi/                                   Dota 2 config file (copy into the game folder)
samples/                               Example GSI payloads for testing without the game
src/Dota2Assistant.Api                 Minimal API (http://localhost:5050), draft page and overlay page
src/Dota2Assistant.Core                GSI models, OpenDota data, pick and item suggesters,
                                       Claude coach, enemy detection
src/Dota2Assistant.Overlay             Windows launcher for the always-on-top overlay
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

Open **http://localhost:5050** for the draft page. Then start Dota 2. The console logs changes as they happen, with real names once the hero data is loaded:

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
| GET | `/` | Draft page |
| GET | `/health` | Health check |
| POST | `/gsi` | Dota 2 posts the game state here |
| GET | `/state` | Latest parsed state (hero, gold, items, abilities...) |
| GET | `/state/raw` | Exactly what Dota 2 sent last, for discovering new fields (includes the auth token, local use only) |
| GET | `/data/status` | Whether hero/item data is loaded, when it was downloaded, download progress |
| POST | `/data/refresh` | Download fresh data now (runs in the background) |
| GET | `/heroes` | All heroes with public win rate |
| GET | `/heroes/{hero}` | One hero. `{hero}` can be `2`, `axe`, `Axe` or `npc_dota_hero_axe` |
| GET | `/heroes/{hero}/matchups?top=10&minGames=30` | Enemies this hero does best and worst against |
| GET | `/heroes/{hero}/items?top=8` | Most bought items per stage: start, early, mid, late |
| POST | `/draft/suggest` | Ranked picks for a draft (see below) |
| GET | `/draft/config` | Current scoring settings and comfort heroes |
| GET/PUT | `/draft/current` | The draft entered on the page (used for counter items) |
| GET | `/coach/status` | Whether an Anthropic API key is set, and which model |
| POST | `/coach/draft` | Claude's advice on which hero to pick (same body as `/draft/suggest`) |
| GET | `/coach/items` | Claude's advice on what to buy, from the live game |
| GET | `/detect/status` | What automatic enemy detection last saw (experimental) |
| GET | `/items/suggest` | What to buy next. Uses the live game and the saved draft; override with `?hero=axe&gold=2500&time=900&owned=item_blink&enemies=Riki,Lion` |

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

## Draft page and pick suggestions

Open **http://localhost:5050** during hero selection, for example on a second monitor or on your phone (use your PC's IP instead of localhost and change `Urls` to `http://0.0.0.0:5050`).

- Click **Enemies**, **Your team** or **Bans**, then click heroes. Or type a name and press **Enter**. **Tab** switches row, and clicking a slot removes the hero.
- Suggestions update instantly. Click one to see its win rate against each enemy.
- **Role** filters by OpenDota roles. **Your heroes** get a small bonus, marked with ★.
- The header shows the live game phase and your hero from Dota 2.
- The draft, role and your heroes are remembered in the browser.

How a hero is scored:

```
score = Σ over enemies (win rate vs enemy − hero's average win rate)   ← counters
      + 0.5 × (public win rate − 50%)                                   ← strength in the patch
      + 3% if it's one of your heroes
```

Matchups with few games are pulled toward the hero's average (`PriorGames`), so 8 wins out of 10 games doesn't beat 260 out of 400. Subtracting the hero's own average separates "good against these enemies" from "strong in general".

You can set your heroes permanently in `appsettings.json`:

```json
"Draft": {
  "ComfortHeroes": ["Axe", "Lion", "Juggernaut"],
  "ComfortBonus": 0.03,
  "StrengthWeight": 0.5,
  "PriorGames": 40
}
```

Ally synergy isn't scored yet: OpenDota doesn't offer pair data cheaply. That's a candidate for a later step.

## Item suggestions

When the game starts, the page switches to the **Items** tab by itself. It refreshes every 3 seconds with your hero, gold and items from Dota 2, and the enemies you entered in the draft.

Each suggestion combines two things:

- **Popular**: what players buy on your hero now and in the next stage. Stages are start (before the horn), early (0–10 min), mid (10–25) and late.
- **Counters**: items that answer what the enemies do, from a hand-written list in `src/Dota2Assistant.Core/Items`. `EnemyThreats.cs` lists what each hero brings (invisible, magic damage, disables, silences, healing, evasion, illusions, physical burst, escapes, passives, buffs) and `ItemRules.cs` lists which items answer each one. Counter items your hero rarely buys count for less, except ones that suit anyone (BKB, Dust, Sentries, Ghost Scepter).

Items you have, and the parts they were built from, are never suggested. Plain components like Ogre Axe only show before the horn. The cost shown is what's left after the components you already hold, and **BUY NOW** means you have the gold.

The threat list covers 68 heroes. Heroes not listed simply add no counters, so add them to `EnemyThreats.cs` as you find gaps.

## Ask Claude (optional)

The **Ask Claude** buttons on the Picks and Items tabs turn the suggestions into a short tip, like *"Pick Necrophos: his heal-blocking ult and sustain punish Anti-Mage and Medusa."*

- Our own code still calculates everything. Claude gets only those numbers and is told not to invent statistics.
- It only runs when you click, and asking the same question again comes from a cache, so the cost is tiny. Haiku is the default model.
- It's optional: without a key the rest of the app works the same.

To enable it, get an API key from the [Claude Console](https://platform.claude.com/) and store it outside the repo:

```bash
dotnet user-secrets set "Anthropic:ApiKey" "sk-ant-..." --project src/Dota2Assistant.Api
```

Or set the `ANTHROPIC_API_KEY` environment variable. To change the model, set `Anthropic:Model` in `appsettings.json`.

## Overlay (Windows)

A small always-on-top window over Dota 2. It shows the top picks during hero selection and the top items during the game, switching on its own.

1. In Dota 2, set **Display mode** to **Borderless window**. Nothing can draw over exclusive fullscreen.
2. Start the API, then the overlay:

```bash
dotnet run --project src/Dota2Assistant.Api
dotnet run --project src/Dota2Assistant.Overlay
```

It opens `/overlay.html` in a borderless Microsoft Edge app window (Edge ships with Windows, so nothing to install), puts it in the top-right corner and keeps it on top. Press Ctrl+C in its console, or close the window, to stop it.

Options:

| Option | Default | |
|---|---|---|
| `--x`, `--y` | top-right, 120 | Position in pixels |
| `--width`, `--height` | 340, 420 | Size |
| `--opacity` | 0.9 | 0.2 (see-through) to 1 |
| `--click-through` | off | Clicks pass through to the game |
| `--url` | http://localhost:5050 | API address |

You can also just open http://localhost:5050/overlay.html on a second monitor or a phone.

## Automatic enemy detection (experimental)

Instead of typing the enemy heroes, the API can fill them in for you:

1. When you join a match, Dota writes the game server's id to `game/dota/server_log.txt`.
2. The API sends that id to Valve's realtime match stats (Steam Web API), which list every player's hero and team.
3. Heroes on the other team become your enemies, heroes on yours your allies. The draft page and the overlay update on their own.

It uses only a file Dota writes and an official Steam API; nothing reads or touches the game's memory.

**Experimental:** Valve doesn't document this API for public matches, so it hasn't been checked against a real match yet. The parser is deliberately lenient, and `/detect/status` shows the server id, the result, and the start of Valve's raw response, so it can be adjusted quickly. It doesn't work in local bot games, which have no server. Typing heroes on the page always works.

To try it, get a Steam Web API key at https://steamcommunity.com/dev/apikey and set:

```bash
dotnet user-secrets set "Detection:Enabled" "true" --project src/Dota2Assistant.Api
dotnet user-secrets set "Detection:SteamApiKey" "YOUR_KEY" --project src/Dota2Assistant.Api
```

If Dota isn't in the default Steam folder, also set `Detection:DotaPath` to the folder that contains `game`.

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
