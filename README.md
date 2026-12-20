# Persona Core: AI Plays Your Colony

A RimWorld 1.6 mod that runs an MCP server inside the game, so an AI agent (Claude or any other MCP client) can read your colony and give orders through structured tools instead of clicking on screenshots.

```
Claude Code / Claude Desktop  ──HTTP (MCP)──►  localhost:9790/mcp  ──►  main-thread queue  ──►  RimWorld
```

No Harmony, no other mod dependencies. The server only listens on localhost.

**Steam Workshop:** https://steamcommunity.com/sharedfiles/filedetails/?id=3849147092

**Source code:** https://github.com/JoeOlmond/ClaudeBridge. The Workshop page links here; report bugs and suggest changes in this repository's issues.

## Build (Windows, one time)

1. Install the **.NET SDK** (8 or newer): https://dotnet.microsoft.com/download
2. In a terminal:
   ```
   cd ClaudeBridge\Source\ClaudeBridge
   dotnet build -c Release
   ```
   This downloads the RimWorld reference assemblies (`Krafs.Rimworld.Ref`) from NuGet and writes
   `ClaudeBridge\1.6\Assemblies\ClaudeBridge.dll`.
   - On RimWorld 1.5 instead: `dotnet build -c Release -p:RimWorldVersion=1.5`, and add `<li>1.5</li>` to `About/About.xml`.

## Install

Copy the whole `ClaudeBridge` folder (it must contain `About/` and `1.6/Assemblies/ClaudeBridge.dll`) into
`C:\Program Files (x86)\Steam\steamapps\common\RimWorld\Mods\`, then enable **Persona Core: AI Plays Your Colony** in the in-game mod list.

When the game reaches the main menu, the log (Ctrl+F12 / dev mode) shows:
`[ClaudeBridge] MCP server listening on http://localhost:9790/mcp with N tools`

## Connect Claude

**Claude Code**
```
claude mcp add --transport http rimworld http://localhost:9790/mcp
```

**Claude Desktop** (`claude_desktop_config.json`, needs Node):
```json
{ "mcpServers": { "rimworld": { "command": "npx", "args": ["mcp-remote", "http://localhost:9790/mcp"] } } }
```

Quick test without Claude:
```
curl -s -X POST http://localhost:9790/mcp -H "Content-Type: application/json" -d "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"get_game_state\",\"arguments\":{}}}"
```

## Guides for AI agents (v0.15)

The `Guides/` folder holds how-to guides in Markdown: `getting-started`, `building`, `macros`, `new-colony` and `early-game`. The server reads them from disk on every request, so you can edit them or add your own `.md` files without rebuilding. Each file can start with optional front matter (`name`, `description`, `order`). Any agent can reach them:

- **Tools:** `list_guides` and `read_guide name=... [section=...]`. These work in every MCP client. The `read_guide` description tells the agent to read `getting-started` first.
- **Server instructions:** the `initialize` response lists the guides.
- **MCP prompts:** `prompts/list` and `prompts/get`. Clients such as Claude Code show these as slash commands.
- **MCP resources:** `rimworld-bridge://guides/<name>` (`resources/list` and `resources/read`).
- **Plain HTTP**, for agents without MCP support for prompts or resources: `GET http://localhost:9790/guides` and `/guides/<name>`.

## Tools (v0.3)

| Area | Tools |
|---|---|
| Game & time | `get_game_state`, `set_time`, `play_for` (run N in-game hours then pause; stops early on raids/deaths), `get_events` (letters + player time changes) |
| Outside gameplay | `list_saves`, `load_game`, `save_game`, `quick_start_game`, `go_to_main_menu`, `set_storyteller` |
| Colony | `get_colony_overview`, `list_colonists`, `get_colonist`, `get_research`, `list_workbenches`, `get_alerts` |
| Map & view | `get_map_region` (ASCII), `find_things`, `inspect_cell` (room stats), `screenshot` (real image of an area), `focus_camera` |
| Item notes | `item_note_add` (pros, cons, tips on any kind of thing; kept across colonies), `item_notes`, `item_note_remove`; shown in `find_things`, `get_inventory`, `inspect_thing`, `query_defs` |
| Plans (design before building) | `plan_new`, `plan_add`, `plan_erase`, `plan_transform`, `plan_copy`, `plan_view`, `plan_apply`, `plan_capture`, `plan_list`, `plan_delete` |
| Building | `place_blueprint`, `build_roof`, `create_zone`, `list_buildable`, `query_defs` |
| Pawns | `set_work_priority`, `set_schedule`, `draft`, `move_pawn`, `attack`, `assign_owner` |
| Orders | `designate` (mine, chop, cut, harvest, hunt, tame, deconstruct, haul, cancel), `set_forbidden` |
| Production & research | `add_bill`, `remove_bill`, `set_research` |
| Ideology / Royalty | `get_ideology`, `assign_role`, `list_abilities`, `cast_ability` (psycasts), `check_royal_rooms` |

### Blueprinter (v0.13) and the live web UI

`design_*` tools generate whole bases and rooms from AI-written data, on live terrain, using only defs discovered in the game (nothing premade, nothing
hardcoded), and can capture and alter already-built structures. Full guide: [BLUEPRINTER.md](BLUEPRINTER.md) (or the `design_help` tool).

Open **http://localhost:9790/** while the game runs to watch what the AI is doing: a plain-English activity log with a replay slider, its designs, and a live map
with its actions overlaid.

**First in-game test (v0.13.0):** restart RimWorld, confirm `initialize` reports `0.13.0`, open the web UI, then ask Claude to run `design_help`,
`design_terrain find_site=true`, `design_catalog role=bed`, a small `design_create`, `plan_view name=design:<name>`, `design_diff`, `design_apply`. Report any
tool that errors. The previous DLL is saved in `Backup_0.12.0/` if you need to roll back.

**v0.13.1 (from the Spiritfold test colony, see `claude/spiritfold-findings.md`):**
- `assign_role` now opens the role change ritual instead of assigning instantly (direct assignment is debug-only).
- New tools: `set_temperature` and `drop_gear`.
- `find_things` gains `pawns`/`corpses` kinds and `name`/`forbidden`/`wild` filters.
- `set_stockpile_filter` works on shelves (`thing_id`) and sets `priority`.
- `check_colony` warns about no cook, starving animals, unsowable zones, food rotting in warm storage, forbidden items, and a waiting bestower.
- `set_work_priority` respects ideoligion roles.
- Name lookup works for prisoners and guests.
- `choose_reward index=` works as an alias of `choice`.
- The blueprinter places a room in a design only 2 cells larger than it.

The 0.13.0 DLL is saved in `Backup_0.13.0/`.

### Plans and shape tools

Plans are designs that don't touch the map until `plan_apply`. Draw with shapes, check with `plan_view` (ASCII overlay on the real map,
`!` marks cells that can't be built, with reasons, material cost vs. stock, total work), then apply. Plans are saved in RimWorld's
config folder (`ClaudeBridgePlans.json`) and work as templates (`plan_apply` with `offset_x`/`offset_z`, `plan_transform` to rotate/mirror,
`plan_capture` to copy an existing room).

Shapes (also usable directly in `place_blueprint`): `single`, `line` (any angle, thickness), `rect` (outline or fill, `bevel` cut corners,
`radius` rounded corners), `ellipse`/`circle`, `arc` (start/end angle), `polygon` (`points`), `scatter` (random, `count`/`density`,
`min_spacing`, `seed`), `grid` (`spacing_x`/`spacing_z`). Outlines are 4-connected, so curved and bevelled walls still close rooms.
A comma list of defs picks one at random per cell; `random_rotation` and `face_x`/`face_z` control rotation.

### Screenshots

`screenshot` points the camera at an area, hides the UI for one frame, reads the screen and restores the view. The image comes back as MCP
image content with a faint grid every 10 cells. RimWorld must be visible (not minimized).

## Settings

Options → Mod Settings → Persona Core: port, auto-pause on threat letters (on by default), and keep running when unfocused (on by default; without it, Claude's calls time out when RimWorld isn't the active window).

## How it works

- `McpServer` — `HttpListener` on a background thread speaking MCP "Streamable HTTP" (JSON-RPC 2.0, JSON responses, no SSE).
- `MainThread` — every tool call is queued and run in Unity's `Update()`, because RimWorld isn't thread-safe.
- `EventLog` — watches the letter stack each frame and numbers events so Claude can ask "what happened since #42?".
- Orders go through the game's own designators and `GenConstruct`, so they behave exactly like player input.

## Roadmap ideas

- Harmony hooks for Messages (the top-left notices), alerts, and quest acceptance
- Screenshot tool for checking layouts
- Medical / food / outfit policies, prisoner interaction, caravans and trade
- A supervisor/reflection loop and a notes file on the agent side

## Licence

Copyright (c) 2026 Joe Olmond. Licensed under [Creative Commons Attribution 4.0 International (CC BY 4.0)](LICENSE).

You may copy, share, reuse and modify this mod (code, guides and docs), for any purpose including commercial, as long as you give credit:

- name **Joe Olmond** as the original author,
- link to https://github.com/JoeOlmond/ClaudeBridge,
- and say if you changed anything.
