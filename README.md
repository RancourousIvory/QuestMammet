# Quest Mammet

> [!NOTE]
> **AI disclosure:** This plugin was created with the use of AI (Anthropic's Claude).

A Dalamud plugin for clearing every map of quest icons. It works out which quests are left on each map, from the game's
own quest data and your character's quest state. It also checks itself against the offer icons the game draws.

## Commands

`/questmammet` or `/qm` opens it. The server info bar shows the offered quests left on your current map.

## What it does

Allied society quests (716) aren't tracked at all: a quest is one if it has a `BeastTribe`, or is filed under an
"Allied Society Quests" journal section (which also catches the society intro quests).

Every quest is put in exactly one bucket, with the rule that put it there:

| Bucket | Meaning | Counts against the map |
|---|---|---|
| Done | completed | – |
| In progress | accepted | yes |
| Available | every known gate is met, so an offer icon should be showing | yes |
| Locked | waiting on something, which is listed (quest, level, Grand Company, rank, duty, mount) | yes |
| Repeatable | comes back after you do it | no |
| Unavailable | never doable on this character (seasonal, another starting class or city, closed by a choice, no longer offered by any NPC, needs one of those) | no |
| No icon | offered without a map icon | no |

- **Levelling:** pick a class or job (lowest level first in the picker; defaults to the one you're on). It shows every
  quest that job can do right now with its level and EXP, grouped by map, and where it leaves you. Then come the later
  rounds those quests open, by level or by quest chain, up to the level the whole route reaches. EXP is the base quest
  reward (no Armoury or other bonuses).
- **Maps:** expansion → region → map, filtered by expansion and level. Each map lists its offered quests grouped into
  stops (givers near each other), plus what's locked and why. **Flag** puts the map flag on the giver.
- **Next best:** offered quests ranked by how many locked quests they open.
- **Can't clear:** everything that doesn't count, grouped by the rule that excluded it.
- **Settings:** turn the server info bar entry and the live comparison on or off.
- **Checks:** the live comparison with the game's offer icons for the map you're on, the disagreement log, completion
  totals by journal section, and snapshot save/compare.

## Where the answers come from

- Game data, read with Lumina: `Quest` (previous quests and their any/all join, quest locks, duties, level and class
  category, Grand Company, rank, allied society, mount, festival, repeatable, issuer location), `Level`, `Map`,
  `TerritoryType`, `EventIconType`, `ClassJobCategory`, `JournalGenre/Category/Section`, and `ENpcBase` (which quests an NPC still offers).
- Character state, read with FFXIVClientStructs: `QuestManager` (completed, accepted),
  `PlayerState` (levels, first class, Grand Company and rank, mounts), `UIState.IsInstanceContentCompleted`.
- Gates that live only in quest scripts go in [`QuestMammet/Data/rules.json`](QuestMammet/Data/rules.json).
  Each entry needs a reason and the evidence for it.

## Proving it's right

1. **The game's map (decisive).** Stand on a map Quest Mammet calls clear: there should be no quest offer icons. The Checks tab
   compares the game's `Map.UnacceptedQuestMarkers` with the engine for the current map, every 10 s.
2. **Disagreement log.** Every mismatch is kept per character. Use **Export mismatches.json** and attach that file to
   an [issue](https://github.com/RancourousIvory/QuestMammet/issues/new), so the missing rule can be added to `rules.json`.
   Aim: zero disagreements on every map you visit.
3. **Completion totals.** The Checks tab shows completed totals by journal section. Compare them with the in-game Journal.
4. **Snapshots.** Save one before a patch or rule change, then **Compare with last snapshot** to see exactly which quests moved.
5. **Offline harness.** `dotnet run` in `tests\QuestHarness` builds the quest table from the installed game, runs the engine on
   made-up characters and checks the known cases (starting class and city variants, Grand Company quests, any-of
   previous quests, coordinates against Dalamud's `MapUtil`). Quest EXP is checked against the published rewards of 21 quests
   from level 1 to 100 (Console Games Wiki), and the levelling route against its own rules. It writes `review/starting-class.txt` and `review/variants.txt`.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/QuestMammet/issues/new) and say which one you play in.

## Install

Quest Mammet isn't in the official Dalamud plugin list. Add the [Mammet Plugins](https://github.com/RancourousIvory/MammetPlugins) custom repository instead, which covers all of them:

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. Type `/xlplugins`, search for **Quest Mammet** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## Building from source

1. Build: `dotnet build -c Release` in `QuestMammet/` (needs the .NET 10 SDK and XIVLauncher installed).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add
   the full path to `QuestMammet\bin\Release\QuestMammet.dll` in your clone → Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable **Quest Mammet**.

After a rebuild, disable and re-enable the plugin (or turn on auto-reload in the dev plugin list).

## Releasing

Push a version tag such as `v0.1.0.0`. The Release workflow builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`. [MammetPlugins](https://github.com/RancourousIvory/MammetPlugins) picks the new version up from there.

## Layout

- `QuestMammet/QuestData.cs`: Quest sheet → `QuestInfo`, maps, dependents.
- `QuestMammet/Rules.cs`, `Data/rules.json`: hidden gates, with evidence.
- `QuestMammet/Eligibility.cs`: the engine (bucket and rule for every quest).
- `QuestMammet/Planner.cs`: per-map counts, next best, stops.
- `QuestMammet/Levelling.cs`: the levelling route for one EXP bar.
- `QuestMammet/GameFacts.cs`: client memory reads (character facts, offer markers).
- `QuestMammet/LiveCheck.cs`, `Snapshots.cs`: the self-checks.
- `tests/QuestHarness`: offline checks. `tests/Explore`: game-data explorer used while designing.

## License

Quest Mammet is licensed under the [GNU Affero General Public License v3.0](LICENSE).
