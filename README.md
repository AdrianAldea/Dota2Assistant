# Dota2Assistant

A real-time Dota 2 assistant that runs on your PC. It suggests **which hero to pick** against the enemy draft and **what item to buy next** during the game, explains why, and can sit on top of the game as a small overlay.

- **Pick suggestions:** ranks every hero by how well it does against the enemy heroes, how strong it is in the current patch, and whether it's one of your heroes.
- **Item suggestions:** what players buy on your hero at this point of the game, plus items that counter the enemies (BKB against magic and disables, Dust against invisible heroes, and so on). It knows your gold and items live.
- **Ask Claude (optional):** turns the suggestions into a short, readable tip.
- **Overlay (Windows):** a small always-on-top app over the game, with hotkeys and a tray icon.
- **Automatic heroes (Windows):** once the match starts, the overlay recognizes all heroes from the bar at the top of the Dota screen.

### Is it allowed?

It reads the game only through Valve's official **Game State Integration (GSI)**: Dota 2 itself sends your match data to a local address. Hero and item statistics come from the public [OpenDota API](https://docs.opendota.com/). The overlay can also look at the hero bar on your screen, like a screenshot tool. Nothing reads, injects into or modifies the game's memory or files.

---

## Contents

1. [Requirements](#requirements)
2. [One-time setup](#one-time-setup)
3. [How to use it in a match](#how-to-use-it-in-a-match)
4. [Optional extras](#optional-extras): Ask Claude, overlay, automatic enemy detection, phone or second screen
5. [Configuration](#configuration)
6. [How it works](#how-it-works)
7. [API endpoints](#api-endpoints)
8. [Testing without the game](#testing-without-the-game)
9. [Troubleshooting](#troubleshooting)
10. [Limitations](#limitations)
11. [Project layout](#project-layout)

---

## Requirements

- Windows with Dota 2 installed through Steam. The API itself also runs on Linux and macOS; the overlay is Windows only.
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- An internet connection for the first download of hero data (about 5 minutes, then cached)

Optional:
- An [Anthropic API key](https://platform.claude.com/) for **Ask Claude**
- A [Steam Web API key](https://steamcommunity.com/dev/apikey) for **automatic enemy detection**

---

## One-time setup

### 1. Get the code

```bash
git clone https://github.com/AdrianAldea/Dota2Assistant.git
cd Dota2Assistant
dotnet test
```

All tests should pass.

### 2. Tell Dota 2 to send game data

Copy `gsi/gamestate_integration_dota2assistant.cfg` into:

```
C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta\game\dota\cfg\gamestate_integration\
```

Create the `gamestate_integration` folder if it doesn't exist. If Steam is installed somewhere else, use that path instead.

### 3. Add the launch option

In Steam, right-click **Dota 2** → **Properties** → **General** → **Launch options**, and add:

```
-gamestateintegration
```

### 4. Start the assistant and let it download hero data

```bash
dotnet run --project src/Dota2Assistant.Api
```

The first start downloads hero stats, matchups and item builds from OpenDota. It takes about **5 minutes** and you'll see progress in the console. Open http://localhost:5050/data/status to watch it. After that the data is cached and loads instantly; it refreshes itself once a day.

### 5. (Optional) Set your comfort heroes

Edit `src/Dota2Assistant.Api/appsettings.json`:

```json
"Draft": {
  "ComfortHeroes": ["Axe", "Lion", "Juggernaut"]
}
```

They get a small bonus in pick suggestions and a ★. You can also type them on the draft page; that is remembered in your browser.

---

## How to use it in a match

### Before you queue

1. Start the assistant: `dotnet run --project src/Dota2Assistant.Api`
2. Open **http://localhost:5050** in your browser (second monitor, phone, or Alt-Tab).
3. Optional: start the overlay too, see [Overlay](#overlay-windows).
4. Start Dota 2. The header of the page shows **In menus** once the game connects.

### Hero selection: get pick suggestions

The page shows the **Picks** tab. As heroes get picked:

1. Click the **Enemies** row (it's selected by default) and add each enemy hero:
   - type part of the name and press **Enter**, or
   - click the hero in the grid.
2. Add your teammates' heroes in **Your team**, and banned heroes in **Bans**. Press **Tab** to switch rows. Click a hero in a row to remove it.
3. The suggestions on the right update instantly. Each one shows:
   - a **score**: the total advantage it gives you against these enemies;
   - a reason, like *"good vs Anti-Mage (+13.2%), Medusa (+11.4%); weak vs Invoker (−2.9%)"*;
   - click a suggestion to see its win rate against each enemy.
4. Narrow it down with **Role** (Carry, Support...) and **Your heroes**.
5. Optional: click **Ask Claude which to pick** for a short recommendation.

With [automatic detection](#automatic-enemy-detection-experimental) turned on, the enemy and ally rows fill in by themselves.

### In the game: get item suggestions

When the game starts, the page switches to the **Items** tab by itself and updates every 3 seconds. It shows:

- your hero, the stage of the game and your gold;
- what the enemies bring (invisible, magic damage, disables...);
- the next items to buy, best first, with:
  - why: *"vs Riki (silences), Lion (magic damage, disables) · popular late item on Axe"*;
  - what it costs **after the components you already have**;
  - **BUY NOW** if you can afford it, otherwise how much gold you still need.

Items you already have, and the parts they're built from, are never suggested.

Optional: click **Ask Claude what to buy** for a short tip.

The item suggestions use the enemies from the draft, so enter them during hero selection, or turn on automatic detection.

### After the game

Click **Reset draft** before the next match. The assistant can stay running between games.

---

## Optional extras

### Ask Claude

The **Ask Claude** buttons turn the suggestions into a 2–4 sentence tip, for example: *"Pick Necrophos: his heal-blocking ult and sustain punish Anti-Mage and Medusa."*

- The assistant still calculates everything itself. Claude only gets those numbers and is told not to invent statistics.
- It runs only when you click. Asking the same thing again is answered from a cache, so the cost is very small. The default model is Claude Haiku.

To turn it on, get an API key from the [Claude Console](https://platform.claude.com/) and store it outside the repository:

```bash
dotnet user-secrets set "Anthropic:ApiKey" "sk-ant-..." --project src/Dota2Assistant.Api
```

Or set the `ANTHROPIC_API_KEY` environment variable. Restart the assistant afterwards.

### Overlay (Windows)

A small native app that stays on top of Dota 2. It shows the top picks during hero selection and the top items during the game, and switches by itself. It never takes focus from the game, has a tray icon, and remembers where you put it.

1. In Dota 2, go to **Settings → Video** and set **Display mode** to **Borderless window**. Nothing can draw over exclusive fullscreen.
2. Build the overlay once:

   ```bash
   dotnet publish src/Dota2Assistant.Overlay -c Release
   ```

   This makes a single file, `src/Dota2Assistant.Overlay/bin/Release/net10.0-windows/win-x64/publish/Dota2Assistant.Overlay.exe`. Copy it anywhere you like, or pin a shortcut to it.
3. With the assistant running, double-click **Dota2Assistant.Overlay.exe**. A small window appears in the top-right corner and a **D2** icon appears in the system tray. If the assistant isn't running yet, the overlay waits for it and loads by itself once it starts.

You can also run it without building the .exe: `dotnet run --project src/Dota2Assistant.Overlay`.

**Using it during a match**

| Do this | To |
|---|---|
| **Ctrl+Alt+O** | Show or hide the overlay |
| **Ctrl+Alt+C** | Turn click-through on or off. When it's on, your clicks go to the game and the bar on top turns gold. |
| Drag the thin bar on top | Move the overlay (click-through must be off) |
| Drag the bottom-right corner | Resize it |
| Right-click the tray icon | Show or hide, click-through, opacity, open the draft page, reload, reset position, exit |

Position, size, opacity and click-through are saved to `%LOCALAPPDATA%\Dota2Assistant\overlay.json` and used next time.

The overlay shows the page in Microsoft Edge WebView2, which comes with Windows 10 and 11. The .exe needs the .NET 10 Desktop Runtime, which the .NET 10 SDK already includes.

**Options** (they override the saved settings, for example in a shortcut's target):

| Option | Default | Meaning |
|---|---|---|
| `--x`, `--y` | top-right, `120` | Position in pixels |
| `--width`, `--height` | `340`, `420` | Size in pixels |
| `--opacity` | `0.9` | From `0.2` (see-through) to `1` (solid) |
| `--click-through`, `--no-click-through` | off | Start with click-through on or off |
| `--url` | `http://localhost:5050` | Address of the assistant |
| `--reset` | | Forget the saved settings |

Example: `Dota2Assistant.Overlay.exe --opacity 0.75 --x 20 --y 300 --click-through`

### Automatic heroes from the screen

While the overlay runs and Dota 2 is the active window, it looks at the bar with the ten hero portraits at the top of the screen every 4 seconds, recognizes the heroes, and fills in **Enemies** and **Your team**. It's on by default; turn it off with **Recognize heroes on screen** in the tray menu.

- It works from the moment the bar is visible, so after hero selection. **During hero selection you still add heroes yourself.**
- It knows which side is yours from Dota's game data, or from the marks under your allies' portraits (the ultimate diamond, or health bars). Without the game data, it can take until your team has ultimates.
- If you correct a hero on the draft page, your change stays until a new hero shows up.
- Heroes with a special portrait (some arcanas and personas) may not be recognized. Add those yourself.
- Pictures are compared on your PC and not stored or sent anywhere. http://localhost:5050/detect/screen shows the last reading.
- Setting `"SavePickScreens": true` in `%LOCALAPPDATA%\Dota2Assistant\overlay.json` keeps the last 12 screenshots of hero selection in the `pick-screens` folder next to it, to develop recognition for that screen. It's off by default.

### Automatic enemy detection (experimental)

Another way to fill in the enemies, without the overlay:

1. When you join a match, Dota writes the game server's ID to `game/dota/server_log.txt`.
2. The assistant sends that ID to Valve's realtime match stats (Steam Web API), which list each player's hero and team.
3. The other team's heroes become your enemies, and your team's become your allies. The draft page and the overlay update by themselves.

To turn it on, get a key at https://steamcommunity.com/dev/apikey and run:

```bash
dotnet user-secrets set "Detection:Enabled" "true" --project src/Dota2Assistant.Api
dotnet user-secrets set "Detection:SteamApiKey" "YOUR_KEY" --project src/Dota2Assistant.Api
```

If Dota isn't in the default Steam folder, also set `Detection:DotaPath` to the folder that contains `game`.

**Experimental:** Valve doesn't document this API for public matches, and it hasn't been checked in a real match yet. During a match, open http://localhost:5050/detect/status to see what it found, including the start of Valve's raw response. It doesn't work in local bot games, which have no game server. Typing heroes on the page always works.

### Using a phone or second screen

The pages work on any device on your home network:

1. In `src/Dota2Assistant.Api/appsettings.json`, change `"Urls"` to `"http://0.0.0.0:5050"`. Leave the address in the Dota cfg file as `localhost`.
2. Allow port 5050 through Windows Firewall when Windows asks.
3. On the phone, open `http://<your PC's IP>:5050`, or `/overlay.html` for the compact view. Find the IP with `ipconfig`.

The assistant has no login, so only do this on a network you trust.

---

## Configuration

All settings live in `src/Dota2Assistant.Api/appsettings.json`. Keep keys in user-secrets (`dotnet user-secrets set "Section:Key" "value" --project src/Dota2Assistant.Api`) so they never end up in git.

| Setting | Default | Meaning |
|---|---|---|
| `Urls` | `http://localhost:5050` | Where the assistant listens. If you change the port, change it in the Dota cfg file too. |
| `Gsi:AuthToken` | `dota2assistant-local-token` | Must match `auth.token` in the Dota cfg file. |
| `OpenDota:ApiKey` | empty | Optional, for higher OpenDota limits. |
| `OpenDota:MinRequestInterval` | `00:00:01.100` | Pause between OpenDota requests. |
| `OpenDota:RefreshAfter` | `1.00:00:00` | How old the cached data may get (1 day). |
| `OpenDota:CachePath` | empty | Cache file. Empty = `%LOCALAPPDATA%\Dota2Assistant\dota-data.json`. |
| `Draft:ComfortHeroes` | `[]` | Your heroes, for example `["Axe", "Lion"]`. |
| `Draft:ComfortBonus` | `0.03` | Bonus for your heroes (+3%). |
| `Draft:StrengthWeight` | `0.5` | How much patch strength counts compared to counters. |
| `Draft:PriorGames` | `40` | How much to distrust matchups with few games. |
| `Anthropic:ApiKey` | empty | Turns on Ask Claude. Use user-secrets or `ANTHROPIC_API_KEY`. |
| `Anthropic:Model` | `claude-haiku-5-5` | Claude model. |
| `Anthropic:MaxTokens` | `300` | Maximum answer length. |
| `Detection:Enabled` | `false` | Turns on automatic enemy detection. |
| `Detection:SteamApiKey` | empty | Steam Web API key for detection. |
| `Detection:DotaPath` | `C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta` | Dota install folder. |
| `Detection:PollSeconds` | `10` | How often detection checks during a match. |

---

## How it works

```
Dota 2 ──(GSI: your hero, gold, items, game phase)──► Dota2Assistant.Api ◄── OpenDota (hero stats, matchups,
                                                          │                   item builds; cached daily)
server_log.txt + Steam realtime stats ──(enemies)────────►│◄── Claude API (only when you click Ask Claude)
                                                          │
                              draft page (/)  ◄───────────┼───────────►  overlay (/overlay.html)
```

### Pick score

```
score = Σ over enemies (win rate vs enemy − the hero's usual win rate)   ← counters
      + 0.5 × (public win rate − 50%)                                     ← strength in the patch
      + 3% if it's one of your heroes
```

Subtracting the hero's usual win rate separates "good against these enemies" from "strong in general". Matchups with few games are pulled toward the hero's average (`PriorGames`), so 8 wins out of 10 games doesn't beat 260 out of 400. The matchup data comes from OpenDota's high-level matches, usually a few hundred games per pair.

### Item suggestions

Two sources are added together:

- **Popular:** what players buy on your hero in the current and the next stage. The stages are start (before the horn), early (0–10 min), mid (10–25 min) and late.
- **Counters:** items that answer what the enemies bring. `src/Dota2Assistant.Core/Items/EnemyThreats.cs` lists what each hero brings (invisible, magic damage, disables, silences, healing, evasion, illusions, physical burst, escapes, passives, buffs). `ItemRules.cs` lists which items answer each threat. Counter items your hero rarely buys count for less, except ones that suit anyone (BKB, Dust, Sentries, Ghost Scepter).

Items you have and their components are skipped. Plain components like Ogre Axe only appear before the horn. Consumables appear only at the start or as counters (Dust, Sentries).

---

## API endpoints

| Method | Path | Purpose |
|--------|------|---------|
| GET | `/` | Draft page |
| GET | `/overlay.html` | Compact overlay page |
| GET | `/health` | Health check |
| POST | `/gsi` | Dota 2 posts the game state here |
| GET | `/state` | Latest game state: hero, gold, items, abilities |
| GET | `/state/raw` | Exactly what Dota 2 sent last (includes the auth token, local use only) |
| GET | `/data/status` | Whether hero data is loaded, when it was downloaded, download progress |
| POST | `/data/refresh` | Download fresh data now |
| GET | `/heroes` | All heroes with public win rate |
| GET | `/heroes/{hero}` | One hero. `{hero}` can be `2`, `axe`, `Axe` or `npc_dota_hero_axe` |
| GET | `/heroes/{hero}/matchups?top=10&minGames=30` | Who this hero does best and worst against |
| GET | `/heroes/{hero}/items?top=8` | Most bought items per stage |
| POST | `/draft/suggest` | Ranked picks for a draft |
| GET/PUT | `/draft/current` | The current draft (saved by the page or by detection) |
| GET | `/draft/config` | Scoring settings and comfort heroes |
| GET | `/items/suggest` | What to buy next, from the live game and the saved draft. Override with `?hero=axe&gold=2500&time=900&owned=item_blink&enemies=Riki,Lion` |
| GET | `/coach/status` | Whether Ask Claude is set up |
| POST | `/coach/draft` | Claude's pick advice (same body as `/draft/suggest`) |
| GET | `/coach/items` | Claude's item advice for the live game |
| GET | `/detect/status` | What automatic enemy detection last saw |

---

## Testing without the game

- Open `src/Dota2Assistant.Api/Dota2Assistant.Api.http` in Visual Studio or Rider and send the requests. They simulate Dota 2 using the payloads in `samples/`, so you can see the Items tab and the overlay without starting a match.
- `/items/suggest` takes query parameters, so you can try any situation:
  `http://localhost:5050/items/suggest?hero=axe&gold=2600&time=720&owned=item_blink&enemies=Riki,Lion`
- Run the unit tests with `dotnet test`.

---

## Troubleshooting

| Problem | What to check |
|---|---|
| The header says **Waiting for Dota 2** or **No game detected** | The cfg file is in `...\dota\cfg\gamestate_integration\`, the launch option `-gamestateintegration` is set, and Dota was **restarted** afterwards: it reads the cfg only at startup. |
| The console says *Rejected GSI payload with a wrong or missing auth token* | The token in the cfg file and `Gsi:AuthToken` must be identical. |
| **Hero data is still downloading** | The first download takes about 5 minutes. See http://localhost:5050/data/status. If OpenDota limits you, the assistant retries every 10 minutes; an `OpenDota:ApiKey` helps. |
| Hero or item pictures are missing | They load from Valve's image server, which needs internet access. Names still show. |
| No counter items on the Items tab | Enter the enemy heroes on the Picks tab, or turn on automatic detection. |
| The overlay window doesn't show over the game | Set Dota's display mode to **Borderless window**. Press **Ctrl+Alt+O** in case it's hidden. |
| I can't click or move the overlay | Click-through is on (the bar on top is gold). Press **Ctrl+Alt+C** or use the tray menu. |
| The overlay is off screen | Right-click the tray icon → **Reset position and size**, or start it with `--reset`. |
| **Ask Claude** shows an error | Check the key with `dotnet user-secrets list --project src/Dota2Assistant.Api` and restart. The message shows Claude's error. |
| Automatic detection finds nothing | Open http://localhost:5050/detect/status. It says what step it's stuck on and shows Valve's response. It doesn't work in bot games. |
| Port 5050 is already in use | Change `Urls` in `appsettings.json` **and** the `uri` in the Dota cfg file, then restart Dota. |

---

## Limitations

- As a player, GSI reports only **your own** hero, items and stats. The overlay recognizes the other heroes on screen once the match starts; during hero selection, enter them on the page.
- The draft must be entered as it happens. The assistant doesn't see the in-game draft screen.
- How well a hero pairs with your teammates isn't scored yet.
- `EnemyThreats.cs` covers 68 heroes. Heroes not listed add no counter items, so extend the list as you find gaps.
- Matchup data is based on a few hundred high-level games per pair: a good signal, not a guarantee.

---

## Project layout

```
gsi/                                   Dota 2 cfg file (copy into the game folder)
samples/                               Example game states for testing without the game
src/Dota2Assistant.Api                 The assistant: Minimal API (http://localhost:5050),
                                       draft page (wwwroot/index.html), overlay page (wwwroot/overlay.html)
src/Dota2Assistant.Core                Game state models, OpenDota data and cache, pick and item suggesters,
                                       Claude coach, enemy detection
src/Dota2Assistant.Overlay             Native always-on-top overlay app (WinForms + WebView2, tray icon, hotkeys)
tests/Dota2Assistant.Core.Tests        xUnit tests
```

Built in steps: (1) game state receiver, (2) OpenDota data, (3) pick suggester and draft page, (4) item suggestions, (5) Ask Claude, (6) overlay, (7) automatic enemy detection.

## License

MIT
