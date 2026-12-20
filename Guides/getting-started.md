---
name: getting-started
description: Read first. How the bridge works: the play loop, waiting efficiently, game speed, strict arguments, the warnings appended to results, player vs debug mode, dialogs and common pitfalls.
order: 1
---

# Playing RimWorld through the bridge

The bridge is a RimWorld mod that runs an MCP server inside the game (`http://localhost:9790/mcp` by default). Through its tools you can read the colony and give orders the way a player would. A human (the player) is usually watching. They can see every action in plain English at `http://localhost:9790/`, and in the in-game "AI log" window. Mention the web page to them when you start.

`tools/list` is the live list of what the bridge can do. Tool descriptions are accurate; read them when unsure.

## Ask the player first

Before a new game or a long session, find out what the player wants: a story they watch, a colony they co-manage, a test. Ask about difficulty, how much you should decide on your own, and whether you or they handle fights. Their wishes override every default in these guides.

## The play loop

1. **Where are we?** `get_game_state`. At the main menu use `list_saves` then `load_game`, or start a new colony (see the `new-colony` guide). Poll until `program_state` is Playing.
2. **Read:** `get_colony_overview`, `check_colony`, `list_colonists`, `get_colonist`, `get_map_region`, `find_things`, `inspect_cell`, `food_forecast`, `get_research`, `screenshot`.
3. **Order:** work priorities, `designate`, zones, bills, research, building (see the `building` guide), drafting.
4. **Let time pass:** `play_for` (a few in-game hours) or `play_start` then `play_status wait_seconds=40`. Then `get_events` since the last event number you saw.
5. **Save** at milestones: `save_game`.

Pawns can be named by short name or by id. Coordinates are map cells: x to the east, z to the north.

## Item notes: write down what you learn about things

When you learn something about a kind of item, weapon, apparel, drug, food or building that the game does not spell out, attach it as a note: `item_note_add def=<defName or label>` with `pros`, `cons` and/or `tips` (arrays of short lines). Tips are the "how": *to use X, first do Y*; *X is best used in Y*; *X needs Y researched*. Notes belong to the def, so every copy shows them, and they are kept across colonies and saves.

They come back on their own: `find_things`, `get_inventory`, `inspect_thing` and `query_defs` add an `item_notes` entry for anything that has notes. Read them before deciding how to use something. `item_notes` lists or searches them (`on_map=true` for what is on this map); `item_note_remove` drops a line that proved wrong. Keep each line one fact; don't record what the item's own description already says.

## Act in bursts, then wait

Do not hover over the game polling every few seconds. That wastes calls and context for no progress.

1. **Act:** issue every order that is ready in one go, reading each result for warnings.
2. **Register the wait:** `ai_wait action=add label="..." hours=N` for what you are waiting on (blueprints, crops, research, healing). The player sees it in the AI log.
3. **Wait** in one long, cheap call. Pick the length from the job: short for one blueprint, long for farms and research.
4. **Wake and check once:** `get_events`, the notes appended to results, `check_colony`, then `ai_wait action=clear`. If nothing moved, find what is blocked before waiting again.
5. **Act again.** Queue a big batch of work before each wait so the wait is productive.

Rules for waiting:

- **One run at a time.** Never start `play_for` or `play_start` while another run is active. If your client timed out, the run is still going inside the game: poll `get_game_state` or `play_status` until it is idle.
- **Any stop that is not `time_elapsed` ends the wait.** Read the events and decide before letting more time pass. A raid, a betrayal, a mental break, a join offer or a quest needs a decision.
- **Never wait blind.** A custom wait loop must surface every event the run returns, and check `list_letters` for open choice letters afterwards.
- **Time-sensitive situations need short steps:** a ceremony, a guest waiting for a shuttle, a heat wave, a prisoner arriving. Wake every 1-2 in-game hours, not 24.
- A run that stops at 0 hours with the game paused needs explaining. The stop reason and `get_game_state.pause_source` name the cause: the player, an auto-pause, or a dialog. `get_open_dialogs` shows what is open.

## Game speed

Ultrafast is the default for `play_for` and `play_start`. `play_start` with no `hours` runs until an important event, a dialog, or `set_time speed=paused`. Confirm with `get_game_state` that the speed took. Drop to a slower speed only for fine control.

## Arguments are strict

A call with an unknown argument, a missing required one, or an enum value the tool does not list is **refused and nothing is done**. The refusal lists the valid ones. Common aliases are mapped for you (`query`/`filter`, `limit`/`last`, `work`/`work_type`, `choice`/`index`, `target`/`target_id`, `list`/`show`). Fix the call; don't drop the argument.

## Read what the results tell you

The bridge appends notes to tool results. Treat them as the game talking to you:

- `NEW WARNINGS:` problems that appeared since the last call, each reported once (power, beds, food, chunks, forbidden items, stalled blueprints, bleeding colonists...).
- `GAME MESSAGES:` what the game said during the call, often a refusal and its reason.
- `NOTE: this call opened window...` a window may be pausing the game.

Fix the problem or tell the player; don't move on. `check_colony` lists every current problem on demand. If you parse results in code, split these lines off before parsing JSON, and never discard them.

## Player mode and debug mode

`get_game_state` reports `bridge_mode`. **Debug mode** means RimWorld's Development mode is on **and** the mod setting "Allow debug tools" is on.

- In **player mode** the bridge only does what a player could: blueprints only (no instant building), no unresearched buildings, nothing under the fog of war (fogged cells show `?`).
- Play fair. Don't ask the player to turn on debug mode to get past a game limit unless they want a test session.
- `get_log`, `get_mod_settings` and `set_mod_setting` also need the mod setting "Allow settings and log tools". If one refuses, tell the player which setting to turn on.

## Combat

The bridge has its own combat AI (`get_combat_status`, `combat_config`, `combat_engage`, `combat_disengage`). In `auto` mode it fights raids and manhunters at home by itself. Ask the player whether they want that, want to fight themselves, or want you to direct it. Never let long waits run through a fight.

## Dialogs and letters

- Letters: `list_letters`, `open_letter index=`, then `choose_dialog_option`. Join offers and quest offers are open letters; don't let them expire unread.
- Windows: `get_open_dialogs`, `inspect_window`, `click_dialog_button`, `choose_dialog_option`, `close_dialog`, `window_action`. They default to the topmost dialog.
- Quests: `quest_action accept pawn=<colonist>` when the reward is honor or favor. Without a pawn, that reward is lost.

## Pitfalls

- **Forbidden items.** Crash-site goods, raid drops, gifts and rewards arrive forbidden, so blueprints stall "on materials". On every wake-up, sweep the whole map with `set_forbidden forbidden=false all=true`.
- **Rock chunks are never hauled** unless each one is designated. See the `early-game` guide.
- **A blueprint stalled for hours:** read `blueprint_status` (forbidden material, a blocker, a refusal) before waiting again.
- **Work priorities:** give each colonist priority 1 on their best skill and switch off jobs they are bad at. A specialist ideoligion role silently disables some work. After any change, check that someone can still cook, haul, build and fight fires.
- **Batteries and benches go indoors.** Unroofed electrical buildings short out in rain and start fires.
- **Caravans sent home must enter:** after arriving, `caravan_move ... option="Enter <name>"`, then check `list_caravans` is empty.
- Ideoligion roles are given through the role-change ritual (`assign_role` opens it at a ritual spot).

## Reusable routines

Anything you do more than twice (a wake-up summary, a fire check, a morning routine) should become a macro. See the `macros` guide.

## Other guides

`building` (bases with the blueprinter and plans), `macros`, `new-colony` (main menu to first unpause), `early-game` (the first ~15 days). Read them when you reach that stage: `read_guide name=...`, or `section=` for one part.
