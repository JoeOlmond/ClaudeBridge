# The blueprinter (v0.13.0)

A design system for whole bases, rooms and anything that should adapt to the real map. It replaces "draw every cell by hand" with
**the AI writes a design as data; the bridge turns it into a validated plan on live terrain.**

Design principles

* **Nothing is premade.** No built-in room types, themes, layouts or furniture lists. The AI authors rooms, themes and layouts as data and can save them
  (`design_asset`) for reuse and editing.
* **Nothing is hardcoded.** Every building, floor and material comes from the game's own def database (`design_catalog`): real sizes, what a thing
  does (bed, seat, workbench, light, storage...), what it costs, whether it is researched. Rotations are derived from each def (working side, seat
  direction, bed head), never guessed.
* **Terrain is live.** Rock, deep and shallow water, marsh, fog, existing buildings and soil fertility are read from the map. Rooms and paths are placed on
  buildable ground; anything that still lands on bad ground is reported in `terrain_warnings` (farms also get soil warnings).
* **Designs persist and can be edited,** and **already-built structures can be captured, edited and changed** (diff / replace / remove).
* **Watch it live:** `http://localhost:9790/` shows what the AI is doing in plain English, its designs, and a map of where it acted.

## Tools

| Tool | What it does |
|---|---|
| `design_help` | The full reference (document format, rule language, door rules, ops). |
| `design_catalog` | What exists: `kind=buildings` (filter `role=bed/seat/table/workbench/light/storage/decor/power_*/temperature/research/medical/security/door/wall`, `query=` name/label/recipe), `floors`, `stuff` (with colony stock), `structure`, `roles`. |
| `design_terrain` | Live terrain: a region as ASCII + counts + fertility, or `find_site=true` to find the best window of a given size. |
| `design_asset` | Save / get / list / delete AI-authored **room templates** and **themes**. |
| `design_create` | Generate a design from a document (rooms and/or zones, theme, layout, paths, seeds) on live terrain; validate; store; compile a plan `design:<name>`. |
| `design_get` / `design_update` | Read a design; edit it with ops (`set_zone`, `add_zone`, `move_zone`, `add_item`, `replace_stuff`, `replace_def`, `replace_floor`, `freeze`, `relayout`...). Every edit is versioned. |
| `design_capture` | Turn an existing structure (a rectangle, or the walled area around a cell) into an editable design. |
| `design_diff` / `design_apply` | Compare a design with the map; build it. Safe by default (only adds). `replace_changes`, `replace_conflicts`, `remove_extra` alter what is already built. |
| `design_manage` | List, delete, copy, `history`, `restore` a version. |

Compiled plans work with the existing `plan_view` / `plan_apply` / `plan_transform` tools.

## Typical session

```
design_help
design_terrain  find_site=true w=64 h=44
design_catalog  role=bed ; role=seat ; query=cook role=workbench ; kind=floors ; kind=stuff
design_asset    save room bedroom {rules:"Bed wall:left pos=mid\nEndTable beside:Bed\nStandingLamp corner:any", floor:"WoodPlankFloor"}
design_create   name=base design={ rooms:["bedroom 5x5 x3", "kitchen 7x7", ...], theme:{...}, paths:{mode:"tree"} }
   -> read warnings / terrain_warnings, fix with design_update
design_diff base ; design_apply base
```

Altering something already built:

```
design_capture  name=hall x=.. z=.. x2=.. z2=..          (or room_at=true with one cell)
design_update   name=hall ops=[{op:"replace_stuff", from:"WoodLog", to:"BlocksGranite", scope:"walls"}, {op:"move_item", x:3, z:4, dx:2, dz:0}]
design_diff     hall
design_apply    hall replace_changes=true                 (remove_extra / replace_conflicts for removals)
```

Removals and replacements only ever **deconstruct** (colonist work); nothing is deleted instantly. Anything refused or still pending is listed, and
`design_apply` can simply be run again once deconstruction has finished.

## The design document

All coordinates are **design-local**: x east, z north, (0,0) = south-west cell, `map = anchor + local`. Results quote map coordinates.

```jsonc
{
  "anchor": {"x": 120, "z": 80}, "size": {"w": 64, "h": 44}, "seed": 7, "layout_seed": 101, "connect": true,
  "layout": {"mode": "blob|strip|grid|scatter", "shapes": "rect|any", "corridor": {/* room object, strip mode */}},
  "paths":  {"mode": "tree|loop|hub|none", "width": 3, "wander": 15, "road": false},
  "theme":  "savedName" | { "wall": {"def":"Wall","stuff":"WoodLog"}, "door": {...}, "gate": {...},
                            "furniture_stuff": "WoodLog", "floors": {"default":"...", "bedroom": ["...","..."]}, "path_floor": "..." },
  "rooms":  ["bedroom 5x5 x3 door=auto", {"type":"kitchen","w":"6..8","h":7,"rules":"...","doors":"...","map_zone":{"type":"growing","plant":"Plant_Rice"}}],
  "zones":  [{"id":1,"name":"...","type":"...","kind":"rect|ellipse|triangle|poly|line|cells","box":[x0,z0,x1,z1],"open":false,"floor":"...","rules":"...","doors":"..."}],
  "explicit": {"items":[...], "doors":[...], "walls":[...], "floors":[...]}
}
```

`rooms` are specs the layout generator turns into `zones` (which are then stored and stay stable). Give `zones` directly for exact shapes and positions.
`explicit` holds hand-placed or captured things; `freeze` converts everything the engine generated into explicit data so it can be hand-edited
without anything reshuffling.

### Furniture rules (per room/zone, one per line)

`DefName[|Alt*weight] tokens...` Sizes come from the game. Anchors: `wall:left|right|top|bottom|any`, `corner:tl|tr|bl|br|any`, `center`, `random`,
`grid:sx,sz`, `ring:a..b`, `pos:x,z`. Relations: `around:Def`, `at:Def.front|back|north|...`, `beside:Def`, `near:Def dist=N` (Def may be `Door`),
constraint `away:Def:N`. Randomness: `offset:-3..3,-1..1`, `jitter=N`, `n=2..5`, `chance=0.5`, `density=0.06`, `Def|Alt*2`. Others: `mirror=x|y|xy`,
`quad=`, `xr=`/`yr=`, `minwall=`/`maxwall=`/`notwall`, `minarea=`..., `rot=h|v`, `stuff=`, `gap=`, `pos=mid|start|end|rand`.
Working sides (workbenches, stoves) are kept clear; chairs face their table; a placement that would wall off part of a room is refused.

### Door rules (per zone)

`ext side=bottom type=gate width=3 n=1 pos=mid toward=path|<room type> away=<room type>`  
`link <room type>|#id|all type=arch width=3 n=1`  `nolink <room type>|all`  
Types: `door`, `gate` (use the theme's defs), `arch`, `wide` (open gaps). Openings sit mid-wall on straight runs, away from corners and each other,
and face hand-drawn paths when there are any.

## Terrain awareness

Per cell: rock, deep water, shallow water, marsh, fog, existing building, other unbuildable. The layout generator only uses buildable ground (with a one-cell
wall margin) and retries up to 30 layouts; paths route around rock and deep water and wade (with a cost) through shallow water. Remaining problems are reported
with real map coordinates, e.g. `kitchen 1: 6 of its 49 cells are on ground that cannot hold a room (6 rock) x 131..132, z 98..101`.

## Web UI (http://localhost:9790/)

* **Activity**: every tool call in plain English ("Placed 412 blueprints for plan 'x' — colonists will build them"), colour-coded (changes, designs, time, lookups,
  errors), with details, warnings, location chips (jump to the map), a "Now" banner (running action, timed run progress, what it is waiting on), filters,
  search, grouped lookups, a raw-call expander and a **replay slider** to see the log as it was at any earlier moment. History survives restarts
  (`ClaudeBridgeActivity.jsonl` in RimWorld's config folder).
* **Designs**: each design drawn over the terrain it was planned on, with warnings, rooms, version history and the JSON document.
* **Map**: a live character map of the area (terrain, walls, blueprints, colonists) with design footprints and the AI's recent actions overlaid.
  Hover a cell to see what the AI did there.

It is served by the bridge's own listener, localhost only (requests with a non-local `Host` are refused), read-only.

## Files

`Source/ClaudeBridge/Design/` — `DesignTypes.cs`, `DesignEngine.cs`, `DesignFurnish.cs`, `DesignLayout.cs` (the engine: pure C#, no game references);
`DesignCatalog.cs`, `DesignTerrain.cs`, `DesignDoc.cs`, `DesignCompile.cs`, `DesignCapture.cs`, `DesignDiff.cs`, `DesignOps.cs`, `DesignStore.cs`, `DesignHelp.cs` (game side).  
`Source/ClaudeBridge/Tools/DesignTools.cs` — the tools. `Source/ClaudeBridge/Web/` — `ActivityLog.cs`, `Narrator.cs`, `WebUi.cs`, `ui.html`.  
Saved data: `ClaudeBridgeDesigns.json` (designs, templates, themes, history) and `ClaudeBridgeActivity.jsonl` in RimWorld's config folder.

## Testing status

Verified outside the game: the engine compiles standalone and passes its tests (200 layouts across all modes reachable, deterministic, never on rock/water,
terrain warnings correct, explicit/captured structures honoured); the whole mod compiles against the RimWorld 1.6 references with 0 errors; the web UI was
exercised against mock data produced by the real engine and narrator. **Not yet verified in a running game:** the game-side adapters (def catalog, terrain
scan, compile to blueprints, capture, diff/apply, zone creation) and the live HTTP endpoints. See "First in-game test" in the README.
