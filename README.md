# Dota2Assistant

A real-time Dota 2 assistant that runs on your Windows PC. It tells you **which hero to pick** against the enemy draft and **what item to buy next** during the game, explains why, and can sit on top of the game as a small overlay.

- **Pick suggestions:** ranks every hero by how well it does against the enemy heroes, how strong it is in the current patch, and whether it's one of your heroes.
- **Item suggestions:** what players buy on your hero at this point of the game, plus items that counter the enemies (BKB against magic and disables, Dust against invisible heroes, and so on). It knows your gold and items live.
- **Overlay:** a small always-on-top window over the game, with hotkeys and a tray icon.
- **Automatic heroes:** the overlay recognizes the heroes at the top of the Dota screen, during hero selection and in the game, and fills in your enemies and allies.
- **Pub stats search (RAG, free):** the coach looks up how heroes do in public games at your rank, from [STRATZ](https://stratz.com), before it writes the game plan, answers "Why?" or answers a question. The stats are turned into short notes, embedded by a local model and searched in a SQLite file on your PC.
- **AI coach (free, runs on your PC):** a local AI model writes a **game plan** for your draft (lane, power spikes, when to fight, who to focus), gives **live tips** at key moments of the match (repeated deaths, Roshan, power spikes, buyback), **reviews each match** afterwards with 3 to 5 concrete things to fix, and turns the suggestions into short tips. Claude can be used instead with an API key.

### Is it allowed?

It reads the game only through Valve's official **Game State Integration (GSI)**: Dota 2 itself sends your match data to a local address. Hero and item statistics come from the public [OpenDota API](https://docs.opendota.com/). The overlay also looks at the hero bar on your screen, like a screenshot tool. Nothing reads, injects into or modifies the game's memory or files.

---

## Contents

**Part 1: Set it up once**
1. [Install what you need](#step-1-install-what-you-need)
2. [Download the code](#step-2-download-the-code)
3. [Tell Dota 2 to send game data](#step-3-tell-dota-2-to-send-game-data)
4. [Add the Dota 2 launch option](#step-4-add-the-dota-2-launch-option)
5. [Set Dota 2 to borderless window](#step-5-set-dota-2-to-borderless-window)
6. [Start the assistant and download hero data](#step-6-start-the-assistant-and-download-hero-data)
7. [Build the overlay](#step-7-build-the-overlay)
8. [Optional: your heroes and the AI coach](#step-8-optional-your-heroes-and-the-ai-coach)

**Part 2: Use it in every match**
- [Before you queue](#before-you-queue) · [Hero selection](#during-hero-selection-pick-a-hero) · [Game plan](#after-the-picks-your-game-plan) · [In the game](#in-the-game-what-to-buy) · [Your hero pool](#your-hero-pool) · [After the game](#after-the-game)

**Part 3: Reference**
- [Turn features on and off](#turn-features-on-and-off) · [Pub stats search (RAG)](#pub-stats-search-rag) · [Overlay controls and options](#overlay-controls-and-options) · [Automatic heroes from the screen](#automatic-heroes-from-the-screen) · [Enemy items from the screen](#enemy-items-from-the-screen) · [Automatic enemy detection (experimental)](#automatic-enemy-detection-experimental) · [Phone or second screen](#using-a-phone-or-second-screen) · [Updating](#updating-to-a-newer-version) · [Configuration](#configuration) · [How it works](#how-it-works) · [API endpoints](#api-endpoints) · [Testing without the game](#testing-without-the-game) · [Model test bench](#model-test-bench) · [Troubleshooting](#troubleshooting) · [Limitations](#limitations) · [Project layout](#project-layout)

---

# Part 1: Set it up once

You do these steps one time. It takes about 15 minutes, most of it waiting for the hero data to download.

## Step 1: Install what you need

1. **Dota 2**, installed through Steam.
2. **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** (x64 installer for Windows). It includes everything the assistant and the overlay need to run.
3. **[Git for Windows](https://git-scm.com/download/win)**, to download the code. (Or use **Code → Download ZIP** on the GitHub page and unzip it.)
4. **Microsoft Edge WebView2**, which the overlay uses to draw its window. It is already part of Windows 10 and 11; if it was removed, get it from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/).

To check the .NET install, open **PowerShell** (Start menu → type `PowerShell`) and run:

```powershell
dotnet --version
```

It should print a number that starts with `10.`.

## Step 2: Download the code

In PowerShell, go to the folder where you keep projects and clone the repository:

```powershell
cd $HOME\source\repos
git clone https://github.com/AdrianAldea/Dota2Assistant.git
cd Dota2Assistant
dotnet build
dotnet test
```

`dotnet build` should end with **Build succeeded**, and the last line of `dotnet test` should say **Passed!**. All the commands below are run from this `Dota2Assistant` folder.

## Step 3: Tell Dota 2 to send game data

Dota 2 sends live game data only to programs listed in a config file in its own folder.

1. Find the Dota 2 folder: in Steam, right-click **Dota 2** → **Manage** → **Browse local files**. Usually it is `C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta`.
2. In it, open `game\dota\cfg`. Create a folder named `gamestate_integration` there if it doesn't exist.
3. Copy `gsi\gamestate_integration_dota2assistant.cfg` from this repository into that folder.

Or do all of it in PowerShell from the repository folder (change the path if Steam is somewhere else):

```powershell
$cfg = "C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta\game\dota\cfg\gamestate_integration"
New-Item -ItemType Directory -Force $cfg
Copy-Item gsi\gamestate_integration_dota2assistant.cfg $cfg
```

The file ends up at `...\dota 2 beta\game\dota\cfg\gamestate_integration\gamestate_integration_dota2assistant.cfg`. If Windows says access is denied, open PowerShell as administrator (right-click it → **Run as administrator**) and try again.

> **Updating from an older version?** Copy the cfg file again and restart Dota 2. The new file turns on game **events**, which the live tips use to know when Roshan died.

## Step 4: Add the Dota 2 launch option

1. In Steam, right-click **Dota 2** → **Properties** → **General**.
2. In **Launch options**, add:

   ```
   -gamestateintegration
   ```

   If something is already there, add it at the end with a space in between.

Dota reads the config file only when it starts, so restart Dota 2 if it was running.

## Step 5: Set Dota 2 to borderless window

Nothing can draw over a game in exclusive fullscreen, so the overlay needs borderless mode:

In Dota 2, open **Settings → Video** and set **Display mode** to **Borderless window**.

You can skip this if you only use the draft page in a browser on a second monitor or phone.

## Step 6: Start the assistant and download hero data

The assistant is a small local web server. Start it from the repository folder:

```powershell
dotnet run --project src/Dota2Assistant.Api
```

Leave this window open while you play. To stop the assistant, press **Ctrl+C** in it.

The first time, it downloads hero stats, matchups and item builds from OpenDota. This takes **about 5 minutes**, and the window shows the progress. You can also open http://localhost:5050/data/status in your browser to watch it. Once it's done, the data is saved in `%LOCALAPPDATA%\Dota2Assistant\dota-data.json`, loads instantly on the next start, and refreshes itself once a day.

When it's ready, open **http://localhost:5050**. You should see the draft page with all heroes.

Quick check that Dota 2 is connected: start Dota 2. Within a few seconds the pill at the top of the draft page changes from **No game detected** to **In menus**. If it doesn't, see [Troubleshooting](#troubleshooting).

## Step 7: Build the overlay

With PowerShell in the repository folder:

```powershell
dotnet publish src/Dota2Assistant.Overlay -c Release
```

This makes a single file:

```
src\Dota2Assistant.Overlay\bin\Release\net10.0-windows\win-x64\publish\Dota2Assistant.Overlay.exe
```

Copy it anywhere you like, or right-click it → **Show more options** → **Send to** → **Desktop (create shortcut)**. Double-click it to start the overlay. A small window appears in the top-right corner, and a gold **D2** icon appears in the system tray (click the **^** next to the clock if you don't see it). If the assistant isn't running yet, the overlay says it's waiting and loads by itself once the assistant starts.

The first time the overlay sees Dota 2 in a match, it downloads the hero portraits it needs to recognize heroes (to `%LOCALAPPDATA%\Dota2Assistant\portraits`). After that it works offline.

You can also run the overlay without building the .exe: `dotnet run --project src/Dota2Assistant.Overlay`.

## Step 8: Optional: your heroes and the AI coach

**Your heroes.** Heroes you play well get a small bonus in pick suggestions and a ★. The assistant finds them by itself: it reads your Steam id from Dota 2 and gets your most played heroes from OpenDota (see [Your hero pool](#your-hero-pool)). You can also add heroes by hand: type them in the **Your heroes** box on the draft page (for example `Axe, Lion, Juggernaut`); your browser remembers them. To make them the default everywhere, including the overlay, set them in `src/Dota2Assistant.Api/appsettings.json`:

```json
"Draft": {
  "ComfortHeroes": ["Axe", "Lion", "Juggernaut"]
}
```

**The AI coach.** The coach writes a **game plan** before the game starts and turns the suggestions into short tips (the **Ask the coach** buttons). The assistant still calculates everything itself: the coach gets those facts (heroes, matchup numbers, enemy threats, item suggestions) and is told not to invent statistics.

By default it uses a **free AI model that runs on your own PC** through [Ollama](https://ollama.com/). Nothing is sent to the internet and nothing costs money. It needs a graphics card with about 6 GB of video memory or more, and about 5 GB of disk space.

1. Install Ollama from **https://ollama.com/download** (skip this if you have it: run `ollama --version` in PowerShell to check).
2. Download the model once (about 5 GB):

   ```powershell
   ollama pull qwen3:8b
   ```

3. That's it. Ollama starts with Windows and runs in the system tray. The first question after a restart takes a few seconds longer while the model loads into video memory; it then stays loaded for 30 minutes (`Ollama:KeepAlive`).

To check it works, open http://localhost:5050/coach/status: it shows the provider and model.

**Using Claude instead (optional, paid).** Claude gives better answers but needs an API key and costs a little per question. Get a key from the [Claude Console](https://platform.claude.com/), store it outside the repository, and switch the provider:

```powershell
dotnet user-secrets set "Anthropic:ApiKey" "sk-ant-..." --project src/Dota2Assistant.Api
dotnet user-secrets set "Coach:Provider" "Claude" --project src/Dota2Assistant.Api
```

Or set the `ANTHROPIC_API_KEY` environment variable and change `Coach:Provider` to `Claude` in `appsettings.json`. Restart the assistant afterwards. Claude uses Haiku for quick tips and Sonnet for the game plan. Same questions are answered from a cache, so asking again costs nothing.

**Pub stats for your rank (optional, free).** The coach can look up matchup and lane statistics from public games at your rank. It needs a free STRATZ token and a small embedding model:

1. Sign in at https://stratz.com with Steam, open **https://stratz.com/api** and copy your token (10,000 requests a day for free; a rebuild uses about 16).
2. Store it outside the repository, and set your rank bracket (`HERALD_GUARDIAN`, `CRUSADER_ARCHON`, `LEGEND_ANCIENT` or `DIVINE_IMMORTAL`; leave it out for all games):

   ```powershell
   dotnet user-secrets set "Stratz:Token" "eyJ..." --project src/Dota2Assistant.Api
   dotnet user-secrets set "Stratz:Bracket" "LEGEND_ANCIENT" --project src/Dota2Assistant.Api
   ```

3. Download the embedding model once (about 600 MB):

   ```powershell
   ollama pull embeddinggemma
   ```

4. Restart the assistant. Within a few minutes it builds the index by itself, and again every week. The **Settings** tab shows its state and has a **Rebuild from STRATZ** button. See [Pub stats search (RAG)](#pub-stats-search-rag) for how it works.

Setup is done.

---

# Part 2: Use it in every match

## Before you queue

1. Open PowerShell in the repository folder and start the assistant:

   ```powershell
   dotnet run --project src/Dota2Assistant.Api
   ```

2. Start the overlay (double-click **Dota2Assistant.Overlay.exe**), or open **http://localhost:5050** on a second monitor, a phone, or with Alt+Tab. You can use both.
3. Start Dota 2. The draft page shows **In menus** and the overlay shows the game phase once Dota connects.
4. Queue as usual.

## During hero selection: pick a hero

While the overlay runs and Dota 2 is the active window, picked heroes fill in by themselves as they appear at the top of the screen. This needs Dota's game data (steps 3 and 4 of the setup), because that tells the assistant which team is yours. You can also **add heroes yourself** on the draft page, for example a hero that wasn't recognized:

When the match is found, the assistant clears the heroes of your last match by itself.

1. Open the draft page: **http://localhost:5050**, or click **Add heroes** / **Edit** in the overlay, or right-click the tray icon → **Open draft page**.
2. The **Enemies** row is selected. Add each enemy hero as they're picked:
   - type part of the name and press **Enter**, or
   - click the hero in the grid.
   After the fifth enemy, it moves on to **Your team** by itself.
3. Add your teammates' heroes in **Your team** and banned heroes in **Bans**. Press **Tab** in the search box to switch rows, or click a row. Click a hero in a row to remove it.
4. The suggestions on the right update instantly. Each one shows:
   - a **score**: the total advantage it gives you against these enemies;
   - a reason, like *"good vs Anti-Mage (+13.2%), Medusa (+11.4%); weak vs Invoker (−2.9%)"*;
   - click a suggestion to see its win rate against each enemy.
5. Narrow them down with **Role** (Carry, Support...) and **Your heroes**.
   Click **Why?** next to a suggestion to have the coach explain the numbers in a sentence or two: which abilities or items win those matchups, for example *"Necrophos' Heartstopper Aura and heal-blocking ultimate punish Anti-Mage, who has no burst to kill him."* The answer is kept, so clicking again on the same draft is instant.
6. Optional: click **Ask the coach which to pick** for a short recommendation.

## After the picks: your game plan

When all heroes are in, the assistant can write a short game plan for **your hero against this draft**, in five parts:

- **Lane:** who you will likely face and how to play the matchup;
- **Power spikes:** the levels and items that make you, and the enemies, strong;
- **When to fight:** when to group up and when to avoid fights;
- **Focus:** which enemy to kill or disable first, and why;
- **Watch out:** the enemy hero or combo most likely to kill you, and what to do about it.

You get it in two places:

- **Overlay:** during strategy time and pre-game it shows the plan by itself, then switches to items when the horn sounds.
- **Draft page:** the **Game plan** tab (it opens by itself at strategy time). **Your hero** is taken from Dota 2; before you have picked, choose it from the list. Click **Get game plan**.

The plan uses the enemies and teammates from the draft, so enter them first (or let the overlay recognize them). A local model needs 10 to 30 seconds to write it, Claude a bit less.

The overlay shows the top 6 picks for the same draft.

You don't have to enter every hero: once the match starts, the overlay fills in all of them from the screen (see the next section). Entering the enemies during the draft gets you pick suggestions; the rest is automatic.

## In the game: what to buy

When the game starts, the draft page switches to the **Items** tab and the overlay switches to items, both by themselves. They update every few seconds.

1. **Click on the Dota 2 window** so it's the active window. While the overlay runs and Dota is active, it reads the hero bar at the top of the screen every 4 seconds and fills in **Enemies** and **Your team**. The draft page and the overlay update by themselves. (Keep the overlay away from that bar so it doesn't cover the portraits.)
2. Look at the overlay or the **Items** tab. It shows:
   - your hero, the stage of the game and your gold;
   - what the enemies bring (invisible, magic damage, disables...);
   - the next items to buy, best first, with why: *"vs Riki (silences), Lion (magic damage, disables) · popular late item on Axe"*;
   - what each costs **after the components you already have**;
   - **BUY NOW** / **BUY** if you can afford it, otherwise how much gold you still need.
3. Items you already have, and the parts they're built from, are never suggested.
4. **The coach's top 3.** The coach also re-ranks that list for your exact game (your items, level, the stage of the game and what the enemies bring) and picks the 3 best, each with a short reason. They're marked ★ in the overlay and shown as **Coach's top 3 for this game** on the Items tab. The coach can only choose from the assistant's own list, so it never invents items or prices. Its first answer for a situation takes a few seconds; until then you see the normal list. Turn it off with **Coach's top 3 items** on the Settings tab.
5. Optional: click **Ask the coach what to buy** on the draft page for a short tip, or **Why?** next to an item to learn what it does against these enemies.

### Ask the coach a question

Press **Ctrl+Alt+A** (or use the tray menu) and type a question. The coach answers from the live game: your hero, level, gold, items, K/D/A, the clock, the enemies and what they bring, the item suggestions, Roshan's timer and the tips it already gave. Dota doesn't send enemy items or positions to players, so the coach says so if your question needs them. The **Items** tab on the draft page has the same question box.

Voice questions aren't supported yet.

### Live tips from the coach

During the match the coach watches the game and gives a **short tip at key moments**. The overlay shows it above the items for 45 seconds, and the **Items** tab on the draft page lists every tip of the match. At most one tip comes every 2 minutes (urgent ones a bit sooner), so it never spams you.

| When | Example |
|---|---|
| You died 3 times within 10 minutes | *"Stay with your team: Lion and Lina can burst you, get Black King Bar next."* |
| Roshan was killed | A minute before the earliest respawn: *"Roshan can be up between 28:00 and 31:00, get vision on the pit."* (Roshan respawns 8 to 11 minutes after it dies.) |
| An enemy goes invisible and you carry no detection (after 8:00) | *"Riki is invisible: carry Dust."* |
| After 30:00, your gold is below the buyback cost | *"Keep 2,100 gold for buyback."* |
| You reach level 6, 12 or 18, or finish a big item (2,500 gold or more) | *"Level 6: Duel is ready. Look for a fight with your team."* |
| You can afford the top item suggestion | *"You can buy Black King Bar now."* |

The rules decide *when* to speak and collect the facts; the AI only writes the sentence. If the AI isn't available (Ollama not running), you still get a plain version of the tip.

Tips don't repeat themselves:

- **Each kind of tip has its own cooldown** (in game time): death tips 5 minutes, detection 10, buyback 5, "you can buy it" 3, enemy items 2.
- **The same advice isn't given twice in 10 minutes**, whichever tip it comes from. Dust, Sentries and Gem count as one piece of advice ("get detection"), so a death tip right after a detection tip names a different counter item.
- **A new death tip needs 3 new deaths** since the last one.
- **Power spikes that had to wait** (another tip came a moment before) are still given up to 2½ minutes later instead of being lost.
- The AI sees the last 3 tips and is told not to repeat them.

Tips fit the moment:

- **Your ultimate as Dota describes it.** The level 6/12/18 tip gets your ultimate's real tooltip text (from OpenDota's ability data), so the AI doesn't describe it from memory. The game plan gets all your abilities and each enemy's ultimate the same way.
- **The game phase.** Every tip knows if it's the laning stage (0–10 min), mid game or late game. After the laning stage, a tip from the AI that talks about last hits or denies is replaced by the plain rule text.

What it **can't** know: as a player, Dota sends only your own data. The coach doesn't see enemy items, who killed you, or where the enemies are, so it never claims to. Turn tips off with **Live tips** on the Settings tab.

While you play:

| Do this | To |
|---|---|
| **Ctrl+Alt+O** | Show or hide the overlay |
| **Ctrl+Alt+C** | Turn click-through on or off. When it's on, your clicks go to the game and the bar on top turns gold. |
| **Ctrl+Alt+A** | Ask the coach a question, for example *"what should I buy next?"* or *"how do I fight Lion?"*. Type, press **Enter**, and the game gets the keyboard back right away; the answer appears in the overlay a few seconds later. **Esc** closes the box. |

If a hero was recognized wrong, fix it on the draft page. Your change stays until a new hero shows up on screen.

## Your hero pool

The **Profile** tab of the draft page shows your most played heroes from the last 180 days, with games, win rate and the bonus each one gets in the pick list. The assistant builds it from [OpenDota](https://www.opendota.com/) once a day, using the Steam id Dota 2 reports when you start a game. To see it before that, type your Steam id (or the number in your Dotabuff or OpenDota link) and click **Refresh**. **Expose Public Match Data** must be on in Dota 2 (Settings → Options → Social), or OpenDota sees no games.

The pick bonus grows with games (full after 30) and with your win rate on the hero (60% gets the full bonus, a poor record gets a quarter). Heroes with fewer than 5 games are left out, and heroes you haven't played for 3 months count half. Heroes you type in yourself always get the full bonus.

**What am I good at?** asks the coach to read your pool: which roles you're strongest at, heroes to play more or less, a gap in your pool with 1 or 2 heroes to fill it, and one habit to work on.

The pool is saved in `%LOCALAPPDATA%\Dota2Assistant\hero-pool.json`. Turn it off with **Hero pool** on the Settings tab.

## After the game

**Your match review.** A few minutes after the game, the coach reviews it by itself and saves it to the **Reviews** tab of the draft page. It gives 3 to 5 lines like *"Problem: Lion killed you 5 times. Fix: buy Black King Bar before 20 minutes."*, ordered by how much they cost the game. It also reads your earlier reviews, and adds a **Habit:** line when the same problem keeps coming back.

The stats come from [OpenDota](https://www.opendota.com/), which needs a few minutes to get the match and longer to parse the replay. The parsed replay adds who killed you, last hits at 10 minutes, time spent dead and item timings. The assistant asks OpenDota to parse it, waits up to 20 minutes, and then reviews with whatever stats are there. Keep the assistant running after the game for that, or review any match later: enter its id on the **Reviews** tab and click **Review match**.

For OpenDota to find you, turn on **Expose Public Match Data** in Dota 2 (Settings → Options → Social). If it's off, the assistant finds you by your hero instead, which works for the match you just played. For an older match, type your hero next to the match id.

Reviews are saved in `%LOCALAPPDATA%\Dota2Assistant\reviews.json`.

Nothing else to do: the draft clears itself when your next match starts. (**Reset draft** on the draft page clears it by hand.) The assistant and the overlay can stay running between games.

When you're done for the day: right-click the tray icon → **Exit** to close the overlay, and press **Ctrl+C** in the assistant's PowerShell window.

---

# Part 3: Reference

## Turn features on and off

Every feature has its own checkbox on the **Settings** tab of the draft page (http://localhost:5050), so you can test them one at a time. A change works at once, on the draft page and in the overlay, without restarting anything, and is kept after a restart (in `%LOCALAPPDATA%\Dota2Assistant\features.json`). **Turn all off** and then ticking just one is the quickest way to try a single feature.

| Checkbox | What turns off |
|---|---|
| Pick suggestions | The Picks tab list and the overlay's picks during hero selection. |
| Item suggestions | The rule-based list on the Items tab and in the overlay. |
| Hero pool | Fetching your games from OpenDota, the Profile tab, and the pick bonus for your pool heroes. Heroes you type in still get it. |
| Ask the coach buttons | "Ask the coach which to pick", "Ask the coach what to buy" and "What am I good at?". |
| "Why?" links | The **Why?** links next to picks and items. |
| Game plan | The Game plan tab and the overlay's plan in strategy time (the overlay shows items instead). |
| Live tips | Tips during the match. The match is still followed, so in-game questions still know about Roshan. |
| Coach's top 3 items | The coach's re-ranked items (★). |
| In-game questions | Ctrl+Alt+A in the overlay and the question box on the Items tab. |
| Match reviews | Automatic reviews after each match and the **Review match** button. Saved reviews still show. |
| Recognize heroes on screen | The overlay reading the top bar. Same switch as the tray menu item. |
| Pub stats search (RAG) | The STRATZ notes in the game plan, "Why?" and in-game questions, the weekly rebuild, and `/knowledge/search`. The prompts are then exactly as before. |
| Read enemy items on screen | The overlay reading the bottom HUD. Same switch as the tray menu item. |
| Record coach questions | **Off by default.** When on, every coach question and answer is saved as a test case for the [model test bench](#model-test-bench). |

A feature that is off answers `403` with "… is turned off" if something still calls it. The old settings `Coach:LiveTips`, `Coach:AutoReview`, `Coach:SmartItems` and `Draft:UseHeroPool` are now only the starting values, used until you change that checkbox.

## Pub stats search (RAG)

RAG (retrieval-augmented generation) means: before the model answers, look up the facts it needs and put them in the prompt. A small local model doesn't know how Axe does against Lion in Legend games this patch, and if you ask, it guesses. With RAG it reads the numbers instead.

The OpenDota matchups the pick list uses come from pro games. These notes come from **public games at your rank**, from [STRATZ](https://stratz.com) (data credit: STRATZ).

### The pipeline

Building the index (once, then every week; `KnowledgeIndexer`):

```
STRATZ GraphQL ──► StratzClient ──► StratzChunker ──► OllamaEmbedder ──► KnowledgeStore
 matchups and      16 requests,      2 notes per         each note         SQLite file,
 lane results      8 heroes each     hero (vs, lane)     becomes a vector  one row per note
```

Answering (every game plan, "Why?" and in-game question; `KnowledgeService.NotesForAsync`):

```
question ("Axe against Lion, Riki: laning stage and matchups")
   │ embed with the same model
   ▼
filter: only notes about the heroes in the draft ──► rank by cosine similarity ──► top 4 notes ──► prompt
```

| Step | File | What to look at |
|---|---|---|
| Fetch | `src/Dota2Assistant.Core/Stratz/StratzClient.cs` | One GraphQL query asks for 8 heroes at once, with aliases (`m2: matchUp(heroId: 2 ...)`), because STRATZ counts requests, not fields. GraphQL errors come inside a 200 answer. |
| Chunk | `src/Dota2Assistant.Core/Knowledge/StratzChunker.cs` | Numbers become sentences ("Axe is weakest against: ..."), because both the model and the embedding model read text. Pairs under 100 games are left out. |
| Embed | `src/Dota2Assistant.Core/Knowledge/OllamaEmbedder.cs` | `POST /api/embed` on Ollama. EmbeddingGemma expects a different prefix for questions and for notes. |
| Store and search | `src/Dota2Assistant.Core/Knowledge/KnowledgeStore.cs`, `VectorMath.cs` | Vectors are normalized once when saved, so a search is one dot product per note. Brute force is fine below about a million notes. |
| Use | `src/Dota2Assistant.Api/Knowledge/KnowledgeService.cs`, `Endpoints/CoachEndpoints.cs` | A failed or slow search never fails the coach: the prompt is then exactly as before. |

Try it in the browser to see what the coach gets: http://localhost:5050/knowledge/search?q=who+wins+the+lane&heroes=Axe,Lion

### Ideas to take it further

- **More sources:** Dota's ability and item texts (already downloaded in `DotaData`), patch notes, or your own past match reviews. Each is a new chunker and a `ReplaceSource` call with its own source name.
- **Measure it:** run the same game plans with the feature on and off and score the answers. That before-and-after number is what makes RAG worth it.
- **Hybrid search:** add a keyword score (BM25) next to the cosine score, so exact hero names count for more.

## Overlay controls and options

A small native app that stays on top of Dota 2. It shows the top picks during hero selection and the top items during the game, and switches by itself. It never takes focus from the game, stays out of the taskbar and Alt+Tab, and remembers where you put it.

| Do this | To |
|---|---|
| **Ctrl+Alt+O** | Show or hide the overlay |
| **Ctrl+Alt+C** | Turn click-through on or off. When it's on, your clicks go to the game and the bar on top turns gold. |
| **Ctrl+Alt+A** | Ask the coach a question, for example *"what should I buy next?"* or *"how do I fight Lion?"*. Type, press **Enter**, and the game gets the keyboard back right away; the answer appears in the overlay a few seconds later. **Esc** closes the box. |
| Drag the thin bar on top | Move the overlay (click-through must be off) |
| Drag the bottom-right corner | Resize it |
| Click **–** on the bar | Hide it (Ctrl+Alt+O or the tray icon brings it back) |
| Double-click the tray icon | Show or hide |
| Right-click the tray icon | Show or hide, click-through, opacity, recognize heroes on screen, read enemy items on screen, open the draft page, reload, reset position, exit |

If another app already uses one of the hotkeys, the overlay says so in a tray notification; use the tray menu instead.

Position, size, opacity, click-through and hero recognition are saved to `%LOCALAPPDATA%\Dota2Assistant\overlay.json` and used next time.

**Options** (they override the saved settings, for example in a shortcut's **Target** box):

| Option | Default | Meaning |
|---|---|---|
| `--x`, `--y` | top-right, `120` | Position in pixels |
| `--width`, `--height` | `340`, `420` | Size in pixels |
| `--opacity` | `0.9` | From `0.2` (see-through) to `1` (solid) |
| `--click-through`, `--no-click-through` | off | Start with click-through on or off |
| `--url` | `http://localhost:5050` | Address of the assistant |
| `--reset` | | Forget the saved settings |

Example: `Dota2Assistant.Overlay.exe --opacity 0.75 --x 20 --y 300 --click-through`

## Automatic heroes from the screen

While the overlay runs and Dota 2 is the active window, it looks at the bar with the ten hero portraits at the top of the screen every 4 seconds, recognizes the heroes, and fills in **Enemies** and **Your team**. It's on by default; turn it off with **Recognize heroes on screen** in the tray menu or on the Settings tab.

- It works during hero selection, strategy time and the game. During hero selection a hero can only be recognized once Dota shows it, and bans are not read.
- It knows which side is yours from Dota's game data (required during hero selection), or in the game from the marks under your allies' portraits (the ultimate diamond, or health bars). Without the game data, it can take until your team has ultimates.
- If you correct a hero on the draft page, your change stays until a new hero shows up.
- Heroes with a special portrait (some arcanas and personas) may not be recognized. Add those yourself.
- The overlay must not cover the hero bar, or it sees itself instead of the portraits.
- Pictures are compared on your PC and not stored or sent anywhere. http://localhost:5050/detect/screen shows the last reading.
- Setting `"SavePickScreens": true` in `%LOCALAPPDATA%\Dota2Assistant\overlay.json` keeps the last 12 screenshots of hero selection in the `pick-screens` folder next to it, to help when something there isn't recognized. It's off by default.

## Enemy items from the screen

Dota doesn't send enemy items to players, but it shows them: **click an enemy hero** (or its portrait in the top bar), and its inventory appears at the bottom of the screen. While the overlay runs, it checks the bottom of the screen every 3 seconds during a match. When it sees an enemy's abilities there, it knows which enemy you selected and reads the items next to them. It's on by default; turn it off with **Read enemy items on screen** in the tray menu or on the Settings tab.

What the items are used for:

- **Item suggestions** count them like the enemy heroes: *SF has Blink Dagger* adds Orchid and Scythe of Vyse, and *Butterfly* adds Monkey King Bar. The reasons say which enemy item it answers.
- **Live tips**: a new big item (2,500 gold or more) or one that changes what you should buy gives a tip, for example *"Shadow Fiend has Blink Dagger. Consider Orchid Malevolence."*
- **Questions** to the coach (Ctrl+Alt+A) and the coach's top 3 items know them, with the time each was first seen.

Good to know:

- An item is only known once you've looked at that enemy. Look at each enemy now and then, for example after a fight or when they show up in lane.
- The items stay for the rest of the match: the assistant can't tell whether an item was sold.
- The overlay downloads the ability and item pictures from Valve's image server once and keeps them in `%LOCALAPPDATA%\Dota2Assistant\abilities` and `items`. Which abilities each hero has comes from OpenDota.
- It finds the icons at any resolution and HUD size, but it hasn't been tuned on many screens yet. If items aren't picked up, set `"SaveItemScreens": true` in `overlay.json`: the overlay keeps the last 12 pictures of the bottom of the screen in the `item-screens` folder, which helps tune it.
- Pictures are compared on your PC and not stored (unless you turn that on) or sent anywhere. http://localhost:5050/detect/items lists what was seen this match.
- Reading the items takes about a second of one CPU core, so each enemy is read at most every 15 seconds.

## Automatic enemy detection (experimental)

Another way to fill in the heroes, without the overlay:

1. When you join a match, Dota writes the game server's ID to `game/dota/server_log.txt`.
2. The assistant sends that ID to Valve's realtime match stats (Steam Web API), which list each player's hero and team.
3. The other team's heroes become your enemies, and your team's become your allies. The draft page and the overlay update by themselves.

To turn it on, get a key at https://steamcommunity.com/dev/apikey and run:

```powershell
dotnet user-secrets set "Detection:Enabled" "true" --project src/Dota2Assistant.Api
dotnet user-secrets set "Detection:SteamApiKey" "YOUR_KEY" --project src/Dota2Assistant.Api
```

If Dota isn't in the default Steam folder, also set `Detection:DotaPath` to the folder that contains `game`.

**Experimental:** Valve doesn't document this API for public matches, and it hasn't been checked in a real match yet. During a match, open http://localhost:5050/detect/status to see what it found, including the start of Valve's raw response. It doesn't work in local bot games, which have no game server. Recognition from the screen and typing heroes on the page always work.

## Using a phone or second screen

The pages work on any device on your home network:

1. In `src/Dota2Assistant.Api/appsettings.json`, change `"Urls"` to `"http://0.0.0.0:5050"`. Leave the address in the Dota cfg file as `localhost`.
2. Restart the assistant and allow port 5050 through Windows Firewall when Windows asks.
3. On the phone, open `http://<your PC's IP>:5050`, or `/overlay.html` for the compact view. Find the IP with `ipconfig`.

The assistant has no login, so only do this on a network you trust.

## Updating to a newer version

```powershell
git pull
dotnet publish src/Dota2Assistant.Overlay -c Release
```

Close the overlay before publishing (Windows can't replace a running .exe), then copy the new .exe over the old one if you moved it. The assistant needs no extra step: `dotnet run` builds the latest code. Your settings, cached data and secrets are stored outside the repository and are kept.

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
| `Draft:ComfortBonus` | `0.03` | Bonus for your heroes (+3%). Heroes from your hero pool get a share of it. |
| `Draft:UseHeroPool` | `true` | Starting value of the **Hero pool** checkbox (Settings tab). |
| `Draft:SteamId` | empty | Your Steam id or account id, for the hero pool. Empty = read it from Dota 2. |
| `Draft:HeroPoolDays` | `180` | How many days of games the hero pool looks at. |
| `Draft:StrengthWeight` | `0.5` | How much patch strength counts compared to counters. |
| `Draft:PriorGames` | `40` | How much to distrust matchups with few games. |
| `Coach:Provider` | `Ollama` | Which AI the coach uses: `Ollama` (free, local) or `Claude` (needs an API key). |
| `Coach:LiveTips` | `true` | Starting value of the **Live tips** checkbox (Settings tab). |
| `Coach:AutoReview` | `true` | Starting value of the **Match reviews** checkbox (Settings tab). |
| `Coach:SmartItems` | `true` | Starting value of the **Coach's top 3 items** checkbox (Settings tab). |
| `Features:Path` | empty | Where the checkboxes are saved. Empty = `%LOCALAPPDATA%\Dota2Assistant\features.json`. |
| `Coach:TipIntervalSeconds` | `120` | At least this long between two tips. Urgent tips (deaths, Roshan) may come after a third of it. |
| `Ollama:BaseUrl` | `http://localhost:11434/` | Where Ollama runs. |
| `Ollama:Model` | `qwen3:8b` | Local model for tips. Download it with `ollama pull`. |
| `Ollama:PlanModel` | empty | Local model for the game plan. Empty = same as `Ollama:Model`. With 16 GB or more of video memory you can try `qwen3:14b`. |
| `Ollama:MaxTokens` / `PlanMaxTokens` | `400` / `900` | Maximum answer length. |
| `Ollama:Think` | `false` | Let the model think first. Better answers, several times slower. |
| `Ollama:KeepAlive` | `30m` | How long the model stays in video memory after a question. |
| `Stratz:Token` | empty | Your free STRATZ API token, for [Pub stats search](#pub-stats-search-rag). Use user-secrets or `STRATZ_API_TOKEN`. |
| `Stratz:Bracket` | empty | Your rank bracket: `HERALD_GUARDIAN`, `CRUSADER_ARCHON`, `LEGEND_ANCIENT` or `DIVINE_IMMORTAL`. Empty = all public games. |
| `Knowledge:EmbedModel` | `embeddinggemma` | Ollama embedding model. Changing it rebuilds the index, since vectors from two models can't be compared. |
| `Knowledge:TopK` | `4` | How many notes go into a prompt. |
| `Knowledge:Path` | empty | The index file. Empty = `%LOCALAPPDATA%\Dota2Assistant\knowledge.db`. |
| `Anthropic:ApiKey` | empty | Claude API key. Use user-secrets or `ANTHROPIC_API_KEY`. |
| `Anthropic:Model` | `claude-haiku-5-5` | Claude model for quick tips. |
| `Anthropic:MaxTokens` | `1500` | Maximum answer length, including the model's thinking. |
| `Anthropic:Effort` | `low` | How hard Claude thinks for quick tips: `low`, `medium` or `high`. |
| `Anthropic:PlanModel` | `claude-sonnet-5-5` | Claude model for the game plan. |
| `Anthropic:PlanMaxTokens` / `PlanEffort` | `4000` / `medium` | Room and effort for the game plan. |
| `Detection:Enabled` | `false` | Turns on automatic enemy detection. |
| `Detection:SteamApiKey` | empty | Steam Web API key for detection. |
| `Detection:DotaPath` | `C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta` | Dota install folder. |
| `Detection:PollSeconds` | `10` | How often detection checks during a match. |

---

## How it works

```
Dota 2 ──(GSI: your hero, gold, items, game phase)──► Dota2Assistant.Api ◄── OpenDota (hero stats, matchups,
                                                          │                   item builds; cached daily)
server_log.txt + Steam realtime stats ──(enemies)────────►│◄── AI coach: Ollama on your PC, or Claude API
                                                          │    (game plan and tips, cached)
STRATZ (pub stats for your rank) ─► notes ─► embeddings ─►│◄── knowledge index (SQLite, searched before the coach answers)
overlay: hero bar on screen ──(all ten heroes)───────────►│
                                                          │
                              draft page (/)  ◄───────────┼───────────►  overlay (/overlay.html)
```

### Pick score

```
score = Σ over enemies (win rate vs enemy − the hero's usual win rate)   ← counters
      + 0.5 × (public win rate − 50%)                                     ← strength in the patch
      + 3% × comfort weight                                                ← your heroes
```

The comfort weight is 1 for heroes you typed in, and for heroes from your [hero pool](#your-hero-pool) it depends on how much and how well you play them.

Subtracting the hero's usual win rate separates "good against these enemies" from "strong in general". Matchups with few games are pulled toward the hero's average (`PriorGames`), so 8 wins out of 10 games doesn't beat 260 out of 400. The matchup data comes from OpenDota's **pro and league matches of the last 12 months**, usually a few hundred games per pair. Pro drafts differ from pubs, and the year spans several patches, so treat it as a strong hint rather than the truth for your games.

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
| GET | `/features` | Every feature and whether it's on (Settings tab) |
| PUT | `/features/{key}` | Turn one on or off. Body `{"on": false}`. Keys: `picks`, `items`, `hero_pool`, `coach_explain`, `why`, `game_plan`, `live_tips`, `smart_items`, `ask`, `reviews`, `screen_heroes`, `screen_items`, `knowledge` |
| POST | `/gsi` | Dota 2 posts the game state here |
| GET | `/state` | Latest game state: hero, gold, items, abilities, and how many seconds ago it arrived |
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
| GET | `/coach/status` | Which AI the coach uses (Ollama or Claude) and whether it is set up |
| POST | `/coach/draft` | The coach's pick advice (same body as `/draft/suggest`) |
| GET | `/coach/items` | The coach's item advice for the live game |
| GET | `/coach/reviews` | Saved match reviews, newest first, and matches still waiting for OpenDota |
| POST | `/coach/review` | Review a match now. Body `{"match_id": 8123456789, "hero": "Axe"}`, or empty for your last match |
| GET | `/coach/items/smart` | The coach's top 3 items for the live game. `202` while it is thinking |
| POST | `/coach/ask` | A question about the live game. Body `{"question":"what should I buy next?"}` |
| POST | `/coach/why/pick` | Why a hero is suggested. Body `{"hero":"Necrophos","enemies":["Anti-Mage"]}` |
| POST | `/coach/why/item` | Why an item is suggested. Body `{"item":"black_king_bar"}`; hero and enemies default to the live game and draft |
| GET | `/coach/tips` | Live tips given in this match, and the Roshan kills seen |
| POST | `/coach/plan` | Game plan. Body `{"hero":"Monkey King","enemies":["Shadow Fiend"],"allies":[]}`; leave fields out to use your hero from Dota 2 and the saved draft |
| GET | `/profile` | Your hero pool: most played heroes, games, win rate and pick bonus |
| POST | `/profile/refresh` | Get the hero pool from OpenDota now. Body `{"steam_id":"76561198012345678"}`, or empty for yours |
| POST | `/coach/profile` | The coach's read of your hero pool: strengths by role and heroes to add |
| GET | `/detect/items` | Enemy items seen on screen this match, with the time first seen |
| POST | `/detect/items` | The overlay sends what it read: `{"hero_id": 11, "items": ["blink"]}` |
| GET | `/detect/items/targets` | What the overlay looks for: the enemies' abilities and the item list |
| GET | `/detect/status` | What automatic enemy detection last saw |
| GET | `/knowledge/status` | The knowledge index: notes, bracket, embedding model, when it was built, rebuild progress |
| POST | `/knowledge/rebuild` | Rebuild the index from STRATZ now (takes a minute or two; follow it on `/knowledge/status`) |
| GET | `/knowledge/search?q=...&heroes=Axe,Lion&top=5` | What the coach would be given for a question, with each note's similarity score |

---

## Testing without the game

- Open `src/Dota2Assistant.Api/Dota2Assistant.Api.http` in Visual Studio or Rider and send the requests. They simulate Dota 2 using the payloads in `samples/`, so you can see the Items tab and the overlay without starting a match. After 2 minutes without a new one, the pages treat Dota as closed, so send it again.
- `/items/suggest` takes query parameters, so you can try any situation:
  `http://localhost:5050/items/suggest?hero=axe&gold=2600&time=720&owned=item_blink&enemies=Riki,Lion`
- Run all the tests with `dotnet test`: about 380 of them, in two projects. `tests/Dota2Assistant.Core.Tests` checks the rules (picks, items, tips, reviews, screen reading). `tests/Dota2Assistant.Api.Tests` starts the assistant in memory with a fake coach and fake hero data, calls the endpoints like the pages do, and runs the background services with a fake clock. GitHub runs them on every pull request (`.github/workflows/tests.yml`).

## Model test bench

The test bench answers "which local model is best for each coach feature?" with numbers instead of guesses. It replays real coach questions from your own games on several Ollama models, times each answer, scores it, and writes a report.

**1. Record some questions.** Tick **Record coach questions** on the Settings tab and play a match or two with the coach features you want to test (game plan, live tips, questions, Why?, items, a review, the hero pool). Every question and answer is saved as one JSON file in `%LOCALAPPDATA%\Dota2Assistant\eval-cases` (or `Coach:RecordFolder`). Untick it when you have enough; 5 to 10 per feature is a good start.

**2. Download the models to compare**, for example `ollama pull gemma4:12b`.

**3. Run the bench** from the repository folder. Start a bot match first, so the models share the graphics card with Dota like in a real game:

```
dotnet run --project tools/Dota2Assistant.Eval -- --models gemma4:12b,qwen3:8b
dotnet run --project tools/Dota2Assistant.Eval -- --models gemma4:12b,qwen3.8:27b --feature reviews --limit 5
```

Options: `--feature <key>` (one feature: `live_tips`, `game_plan`, `reviews`, `ask`, `why`, `smart_items`, `hero_pool`, `coach_explain`), `--limit <n>` (newest n per feature), `--think on|off` (default: on for the game plan, reviews and hero pool), `--repeat <n>`, `--cases <folder>`, `--out <folder>`, `--ollama <url>`.

**4. Read the report** in `%LOCALAPPDATA%\Dota2Assistant\eval-results\<time>`:

| File | What's in it |
|---|---|
| `summary.md` | One row per feature and model: answers, failures, median seconds, tokens per second, share of the model on the GPU (below 100% = partly on the CPU, slow), and the average of each score. |
| `runs.csv` | Every single answer, for Excel or a chart. |
| `answers.md` | Each question with every model's answer under it, and the answer from the real game, to read side by side. |

**Scores (evaluators).** Each evaluator gives an answer a score from 0 to 1. Today there is one, `length`: is the answer short enough to read at that moment (30 words for a live tip, 60 for a question, 250 for a game plan)? New evaluators implement `IEvaluator` (`src/Dota2Assistant.Core/Eval/Evaluators.cs`) and are added to the list in `tools/Dota2Assistant.Eval/Program.cs`. Planned: rule checks from each case's `expect` block (words it must or must not mention), an AI judge (a bigger local model grading 1 to 5), and a blind sheet for you to score by hand.

You can edit a saved case by hand, for example to add `"expect": { "must_mention": ["Black King Bar"], "must_not_mention": ["Pudge"], "max_words": 25 }`.

---

## Troubleshooting

| Problem | What to check |
|---|---|
| The header says **Waiting for Dota 2** or **No game detected** | This is normal while Dota 2 is closed; the pages say so when Dota hasn't sent anything for 2 minutes. Otherwise check that the cfg file is in `...\dota\cfg\gamestate_integration\`, the launch option `-gamestateintegration` is set, and Dota was **restarted** afterwards: it reads the cfg only at startup. |
| The console says *Rejected GSI payload with a wrong or missing auth token* | The token in the cfg file and `Gsi:AuthToken` must be identical. |
| **Hero data is still downloading** | The first download takes about 5 minutes. See http://localhost:5050/data/status. If OpenDota limits you, the assistant keeps the data it had and tries again in 10 minutes; an `OpenDota:ApiKey` helps. |
| Hero or item pictures are missing | They load from Valve's image server, which needs internet access. Names still show. |
| No counter items on the Items tab | Enter the enemy heroes on the Picks tab, or turn on automatic detection. |
| The overlay window doesn't show over the game | Set Dota's display mode to **Borderless window**. Press **Ctrl+Alt+O** in case it's hidden. |
| I can't click or move the overlay | Click-through is on (the bar on top is gold). Press **Ctrl+Alt+C** or use the tray menu. |
| The overlay is off screen | Right-click the tray icon → **Reset position and size**, or start it with `--reset`. |
| The coach says **Ollama is not reachable** | Start Ollama from the Start menu (it then sits in the system tray) and try again. |
| The coach says **the model is not downloaded yet** | Run the `ollama pull ...` command from the message. |
| No review after the game | Open the **Reviews** tab: it says what each match is waiting for. OpenDota can take 10 to 20 minutes on busy days. If it says you weren't found, turn on **Expose Public Match Data** or type your hero. |
| No Roshan tips | Copy the cfg file again (it now has `"events" "1"`) and restart Dota 2. http://localhost:5050/coach/tips lists the Roshan kills the assistant saw. |
| **Ctrl+Alt+A** does nothing, or the game keeps the keyboard | Another app may use the hotkey: use **Ask the coach** in the tray menu. In exclusive fullscreen Windows can't show the overlay; use **Borderless window** (step 5). |
| No live tips at all | Tips come only during the match (after the horn) and at most every 2 minutes. Check **Live tips** on the Settings tab and the assistant's console: each tip is logged as *Live tip at 12:30*. |
| The game plan takes very long | The first question loads the model into video memory. If it stays slow, run `ollama ps`: the **PROCESSOR** column should say `100% GPU`. |
| The coach shows an error with Claude | Check the key with `dotnet user-secrets list --project src/Dota2Assistant.Api` and restart. The message shows Claude's error. |
| The overlay doesn't fill in heroes | Dota 2 must be the active window (click on it), at least one hero must be picked, and the overlay must not cover the heroes at the top. During hero selection it also needs Dota's game data: the header of the draft page must not say **No game detected**. Check **Recognize heroes on screen** on the Settings tab or in the tray menu and see http://localhost:5050/detect/screen. The first time, the overlay needs internet to download the portraits. |
| `dotnet` is not recognized | Install the .NET 10 SDK (step 1) and open a new PowerShell window. |
| Automatic detection finds nothing | Open http://localhost:5050/detect/status. It says what step it's stuck on and shows Valve's response. It doesn't work in bot games. |
| Port 5050 is already in use | Change `Urls` in `appsettings.json` **and** the `uri` in the Dota cfg file, then restart Dota. |

---

## Limitations

- As a player, GSI reports only **your own** hero, items and stats. The overlay recognizes the other heroes on screen once Dota shows them.
- How well a hero pairs with your teammates isn't scored yet.
- Live tips can't use who killed you or enemy positions: Dota doesn't send those to players. Enemy items are known only when the overlay has seen them on screen.
- `EnemyThreats.cs` covers 68 heroes. Heroes not listed add no counter items, so extend the list as you find gaps.
- The STRATZ notes list each hero's 8 best and worst matchups and lanes, so a pair in the middle isn't in them. Embeddings match a note by what it is about (heroes, lanes, counters), not by its numbers, which is why the search first keeps only the notes about the heroes in the draft.
- Matchup data comes from a few hundred pro and league games per pair over the last 12 months, and the popular item builds from the hero's last 100 pro games. That's a good signal, but pubs play differently and patches change things.

---

## Project layout

```
gsi/                                   Dota 2 cfg file (copy into the game folder)
samples/                               Example game states for testing without the game
src/Dota2Assistant.Api                 The assistant: Minimal API (http://localhost:5050),
                                       draft page (wwwroot/index.html), overlay page (wwwroot/overlay.html)
src/Dota2Assistant.Core                Game state models, OpenDota data and cache, pick and item suggesters,
                                       AI coach (Ollama or Claude), enemy detection, STRATZ client (Stratz/),
                                       knowledge index for RAG (Knowledge/)
src/Dota2Assistant.Overlay             Native always-on-top overlay app (WinForms + WebView2, tray icon, hotkeys)
tools/Dota2Assistant.Eval              Model test bench: replays recorded coach questions on local models
tests/Dota2Assistant.Core.Tests        xUnit tests for the rules
tests/Dota2Assistant.Api.Tests         xUnit tests for the endpoints and background services (in memory)
.github/workflows/tests.yml            Runs every test on each pull request
```

Built in steps: (1) game state receiver, (2) OpenDota data, (3) pick suggester and draft page, (4) item suggestions, (5) Ask Claude, (6) overlay, (7) automatic enemy detection, (8) hero recognition from the screen, (9) AI game plan with a free local model, (10) live coach tips, (11) post-match reviews, (12) "Why?" explanations, (13) questions during the game, (14) smarter item builds, (15) hero pool profile, (16) enemy items from the screen, (17) pub stats search (RAG) from STRATZ, (18) model test bench.

## License

MIT
