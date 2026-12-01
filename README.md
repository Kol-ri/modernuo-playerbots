# modernuo-playerbots

Simulated players for a [ModernUO](https://github.com/modernuo/ModernUO) shard. Bots are
real `PlayerMobile` characters that live in the world: they have jobs, walk between
towns, mines, forges and dungeons, trade with NPC and player vendors, die and get
resurrected, and chat with nearby players, optionally through a local LLM (KoboldCpp).

## Parts

| Folder | What it does | Depends on |
|---|---|---|
| `PlayerBots/` (core) | Bot bodies and profiles, the think loop, jobs (socialite, crafter, miner, adventurer, merchant, builder), economy, travel, chat and LLM replies, GM commands. Works completely on its own. | ModernUO |
| `PlayerBots.<Name>/` (add-ons) | Optional behaviour that plugs into the core. Each add-on lives in its own folder and is switched on or off with its own setting. | the core |

The core never references an add-on. An add-on implements `IBotAddon`
(`PlayerBots/BotAddons.cs`) and registers itself from its `Configure()`. That interface
lets it take a bot's think tick, see player speech first, drive a bot with
`BotBrain.TakeControl`/`ReleaseControl`, react to a bot being removed, and add text to
`[BotList`. Deleting an add-on's folder removes it completely.

## Requirements

- A ModernUO source checkout (3.10.x) and the .NET SDK it targets. ModernUO compiles
  content into `UOContent.dll`; it does not load scripts at start-up, so every change
  needs a rebuild and a restart.
- Optional: [KoboldCpp](https://github.com/LostRuins/koboldcpp), or any server with an
  OpenAI-compatible `/v1/chat/completions` endpoint, for LLM chat. Without it, bots
  answer with canned lines.
- Bots only work where there are spawn points and waypoints. `[BotAutoWaypoints` and
  `[BotAddTownSpawns` create a starting set from the world (see "First run").

## Install

Everything goes under `Projects/UOContent/` so it compiles into `UOContent.dll`. The
usual place is `Projects/UOContent/Custom/PlayerBots`.

### Core only

```sh
# As a git submodule (recommended)
git submodule add -b main https://github.com/Kol-ri/modernuo-playerbots Projects/UOContent/Custom/PlayerBots
# or copy the repository there, keeping only the PlayerBots/ folder
```

Delete or leave out any `PlayerBots.*` add-on folders you do not want: a folder that is
not there is not compiled. Then build and start the server:

```sh
dotnet build Projects/Application/Application.csproj -c Release
cd Distribution && dotnet ModernUO.dll
```

### Core + add-ons

Keep the add-on folders next to `PlayerBots/`, apply any ModernUO patch the add-on's
section below asks for, and rebuild. Each add-on has an `enabled` setting, so you can
turn it off without removing its files.

### First run

1. Log in with a GameMaster (or higher) account.
2. `[BotAutoWaypoints` (Administrator) creates Hangout, Forge, Mine and Dungeon waypoints
   on every facet in `playerBots.facets`.
3. On each facet, `[BotAddTownSpawns` adds a spawn point at every town.
4. `[BotPopulate 20` creates bots, or set `playerBots.autoPopulateTarget` to keep a
   population topped up at start-up.
5. `[BotCheckWaypoints` reports waypoints bots cannot use; `[BotCheckWaypoints fix` removes
   or narrows them.

### Data files

Written to `Distribution/Data/PlayerBots/` (next to `ModernUO.dll`):

| File | Holds | Written by |
|---|---|---|
| `bots.json` | Bot profiles: persona, job, memory, home. The bodies themselves are in the world save. | the server, whenever bots are created, deleted or change |
| `spawnpoints.json` | Where new bots may appear | `[BotAddSpawn`, `[BotAddTownSpawns`, `[BotResetFacet`, `[BotRetireFacet` |
| `waypoints.json` | Places bots go to work | `[BotAddWaypoint`, `[BotAutoWaypoints`, `[BotCheckWaypoints fix`, ... |

`bots.json` belongs to one shard and must match that shard's world save. Do not commit it
or copy it between shards: a profile whose body is missing is dropped at start-up, and a
body without a profile becomes a statue.

## Configuration

Every setting is optional. Add the ones you want to change to the `"settings"` block of
`Distribution/Configuration/modernuo.json` (values are strings, like every ModernUO
setting) and restart. The code only reads these keys, never writes them, so the file only
holds what you override.

```json
"playerBots.facets": "Trammel",
"playerBots.autoPopulateTarget": "200",
"playerBots.llmBaseUrl": "http://192.168.1.10:5001/v1",
```

### Core (`playerBots.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Master switch. Off = no bots start and the speech hook is not installed. |
| `maxBots` | `500` | Most bots `[BotCreate`, `[BotPopulate` and auto-populate will create. |
| `autoPopulateTarget` | `0` | At start-up, create bots until this many exist (never above `maxBots`). Only tops up. 0 = off. |
| `maxActive` | `0` | Only this many bots get a brain; the rest stay hidden and idle until the cap is raised. For a test shard. 0 = no cap. |
| `devCommands` | `false` | Registers test-only GM commands (`[GoBot`). |
| `facets` | `Felucca,Trammel` | Comma-separated facets bots live on. "Both" spawn points and waypoints apply to each. |
| `disabledJobs` | *(empty)* | Comma-separated jobs never given to new bots, e.g. `socialite`. Existing bots keep theirs. |
| `pauseWhenEmpty` | `true` | Bots freeze while no player is online. |
| `thinkIntervalMs` | `400` | How often each bot thinks. |
| `idleThinkMultiplier` | `10` | With no player within `playerNearbyRange`, think this many times less often. 0 = off. |
| `playerNearbyRange` | `40` | Tiles. |
| `llmEnabled` | `true` | LLM chat. Off = canned lines. `[BotLlm on\|off` overrides it until restart. |
| `llmBaseUrl` | `http://127.0.0.1:5001/v1` | **KoboldCpp address**: its OpenAI-compatible API root. From inside Docker use the host's LAN IP or the container name, not 127.0.0.1. |
| `llmModel` | `koboldcpp` | Model name sent in requests; KoboldCpp ignores it. |
| `llmMaxTokens` | `60` | Reply length cap. |
| `llmTemperature` | `0.8` | |
| `llmTimeoutSeconds` | `30` | |
| `llmMaxConcurrent` | `2` | Requests in flight across all bots. Extra requests are dropped, not queued. |
| `hearingRange` | `12` | Tiles within which bots hear speech. |
| `replyCooldownSeconds` | `6` | Minimum time between replies from one bot. |
| `typingMsPerChar` | `60` | Fake typing delay. |
| `maxMemoryNotes` | `12` | Remembered events per bot. |
| `shopRange` | `2` | How close a bot must be to a player vendor to buy. |
| `farTravelTiles` | `40` | Trips longer than this are fast travel when nobody can see the bot. |
| `farTravelMsPerTile` | `350` | Fast-travel time per tile. |
| `walkTimeoutSeconds` | `150` | Give up a walk step and re-plan after this. |
| `vendorSearchRange` | `80` | How far from home to look for vendors, bankers and player shops. |
| `maxWorkDistance` | `800` | How far from home a waypoint may be. |
| `pickFromAllWaypoints` | `Mine` | Waypoint kinds picked from every waypoint in range, not the 3 nearest. |
| `goldPayoutPercent` | `100` | Scales all gold bots earn. The main lever against inflation. |
| `workCycleSeconds` | `12` | One mining swing / craft / hunt round. |
| `minerCyclesPerTrip` | `12` | |
| `crafterCyclesPerTrip` | `8` | |
| `adventurerCyclesPerTrip` | `12` | |
| `adventurerGoldMin` / `adventurerGoldMax` | `10` / `60` | Gold per hunting round, before `goldPayoutPercent`. |
| `ingotsToSell` | `30` | A miner sells once it holds this many. |
| `oreToSmelt` | `24` | |
| `crafterIngotsWanted` | `100` | Ingots a crafter buys at once. |
| `houseDeedCost` | `45000` | What a builder pays for a house deed. |
| `reviveDelaySeconds` | `30` | Time spent as a ghost (inactive; see "Known issues"). |
| `reviveGoldLossPercent` | `10` | Fee taken from pack gold on resurrection. |

## GM commands

| Command | Access | What it does |
|---|---|---|
| `[BotList` | GameMaster | Lists active bots: job, location, facet. |
| `[GoBot` | GameMaster | Teleports you to the nearest active bot. Only with `devCommands`. |
| `[BotCreate <name> [job]` | GameMaster | Creates a bot at your feet. No job = the first job not in `disabledJobs`. |
| `[BotPopulate <count> [here [radius]]` | GameMaster | Creates many bots over the spawn points, or around you. |
| `[BotDelete <name>` | GameMaster | Deletes a bot and its body. |
| `[BotUnstick [range]` | GameMaster | Sends bots near you home. |
| `[BotAddSpawn [radius]` | GameMaster | Adds your location as a spawn point. |
| `[BotAddTownSpawns [radius]` | GameMaster | Adds a spawn point at every town on your facet. |
| `[BotAddWaypoint <kind> [label] [this]` | GameMaster | Adds your location as a waypoint (Mine, Forge, Tree, Dungeon, Hangout, BuildSite). |
| `[BotListWaypoints` / `[BotRemoveWaypoint <n>` / `[BotClearWaypoints <kind>` | GameMaster | Manage waypoints. |
| `[BotCheckWaypoints [fix]` | GameMaster | Tests every waypoint. |
| `[BotLlm [on\|off]` | Administrator | Shows or toggles LLM chat until restart. |
| `[BotDeleteFacet [confirm]` | Administrator | Deletes every bot, active or idle, on your facet. Without `confirm` it only counts. |
| `[BotAutoWaypoints` | Administrator | Builds waypoints from the world. |
| `[BotRetireFacet <facet>` | Administrator | Deletes a facet's bots, waypoints and spawn points. |
| `[BotResetFacet <facet> [confirm]` | Administrator | Rebuilds a replaced facet's waypoints and spawn points; keeps its bots. |

## Branches

- `main`: stable. What production shards run.
- `dev`: tested work, merged into `main` with `--ff-only` when a shard publishes.
- `feature/<name>`: one per new feature, branched from `dev` and merged back into `dev`
  once it has been tested on a dev shard.

## Known issues

- **A bot that dies is deleted.** Bot bodies are created without the `Mobile.Player` flag,
  and ModernUO deletes any non-player mobile when it dies, so the bot never becomes a ghost:
  the ghost-and-revive code (`reviveDelaySeconds`, `reviveGoldLossPercent`) does not run,
  and the bot's profile is dropped at the next start-up. Setting the flag is not a one-line
  fix: ModernUO moves every `Player` mobile to the Internal map when the world loads (as a
  logged-out character), and the flag also changes notoriety and guard behaviour.

## License

Copyright (C) 2026 Kolri

modernuo-playerbots is free software, licensed under the GNU General Public License,
version 3 (GPL-3.0). The full text is in [`LICENSE`](LICENSE).

It is built for [ModernUO](https://github.com/modernuo/ModernUO), which is also licensed
under GPL-3.0: the module compiles into ModernUO's `UOContent.dll` and uses its APIs.
Code copied or adapted from ModernUO keeps its original copyright notice.

This program is free software: you can redistribute it and/or modify it under the terms
of the GNU General Public License as published by the Free Software Foundation, version 3
of the License.

This program is distributed in the hope that it will be useful, but WITHOUT ANY
WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See the GNU General Public License for more details.
