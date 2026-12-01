---
name: building
description: Designing and building bases, rooms and farms with the blueprinter (design_* tools) or hand-drawn plans (plan_* tools), altering what is already built, and a checklist for livable, good-looking rooms.
order: 2
---

# Building

Two systems:

- **The blueprinter (`design_*`)** is for any whole base, set of rooms, farm layout, or change to something already built. It reads the live terrain and lays out rooms, paths, furniture and zones from rules you write.
- **Plans (`plan_*`)** are for one-off pieces you draw shape by shape.

Read `design_help` once per session. It holds the full rule language and document format.

## Principles

- **Plan the whole thing, place it at once, then let the colonists work.** Walls, doors, floors, furniture, lights and zones go in one design and one apply. Don't place a shell first and add furniture later.
- **Never guess a defName or a size.** Every building, floor and material comes from the game's def database, including modded ones. Find real defs with `design_catalog` (`role=bed|seat|table|workbench|light|storage|decor|...`, `query=`, `kind=floors|stuff|structure`). Rows show size, rotatability, cost and research state.
- **Don't add roofs.** The game roofs enclosed rooms by itself.
- **Wood is a good default material.** Wood is easy to gather, so use `WoodLog` for walls, doors and furniture. Save steel for things that need it (stoves, benches, components). Colonists do not fell trees on their own, so when a plan is short of wood, `designate order=chop` a stand of trees nearby.
- **Size rooms for their use.** Rough minimums: a bedroom 5x5 for one person, a barracks 9x9+ for 3-4 beds, a kitchen 7x7, a dining or recreation hall 11x9+, a workshop or lab 7x7, storage 9x9+, a freezer 7x7. Leave walking room around tables, beds and benches.
- Plants in a footprint get cut orders automatically when blueprints are placed.

## Blueprinter workflow

1. **Find a site.** `design_terrain find_site=true w= h=` (add `prefer_fertile=true` when the design has a farm), or `x z w h` to read a region. If you leave `anchor` out of `design_create`, it picks the best site itself.
2. **Look up defs** with `design_catalog`. Save reusable room templates and themes with `design_asset` (`kind=room`, `kind=theme`).
3. **Create:** `design_create name= design={size, seed, layout:{mode:blob|strip|grid|scatter}, paths:{mode:tree|loop|hub|none}, theme, rooms:[...], zones:[...]}`. It generates on live terrain, checks every room is reachable, and compiles the plan `design:<name>`. Read `warnings`, `terrain_warnings`, `reachable` and the ASCII `preview` (north is up).
4. **Check:** `plan_view name=design:<name>` (overlay on the real map) and `design_diff name=`.
5. **Apply once:** `design_apply name=`. It places blueprints and the game zones the design asks for (`map_zone: {type: growing|stockpile|dumping, ...}`) and adds the footprint to the Home area.
6. **Edit** with `design_update ops=[...]`: `set`, `add_room`, `relayout`, `add_item`, `move_item`, `replace_stuff`, `replace_floor`, and more. Every edit is versioned (`design_manage history` / `restore`). To grow a base: `design_update` with `add_room` and `place:true`, then `design_diff`, then `design_apply`. Only what is missing is added.
7. **Altering something already built:** `design_capture` (a rectangle, or `room_at=true`), then `design_update`, `design_diff`, and `design_apply` with `replace_changes`, `replace_conflicts` and/or `remove_extra`. The default is add-only. Removals create deconstruct orders, so apply again later for whatever was pending.

With one or two builders, set a build order right after the apply, so beds and the stove come before hundreds of floor tiles: `build_order action=set order=beds,kitchen,walls,*,floors`. Later groups stay forbidden until earlier ones are built.

Notes:

- Design coordinates are local (x east, z north, (0,0) = south-west cell). Results quote map coordinates.
- Rotations are derived from each def; you don't set them.
- Give a room about 4 cells of spare design space so its door has open ground outside.
- `design_apply` places real blueprints on the player's colony. For experiments, use a small design and say what you placed and where.

## Hand-drawn plans

1. `plan_new name=`.
2. `plan_add`: floors (filled rect or ellipse), walls (`rect` with `bevel`/`radius`, `ellipse`, `arc`, `polygon`), doors on top of walls, and furniture with `rotation` or `face_x`/`face_z`. Use `grid` for columns and lamps, and `scatter` for decor.
3. `plan_view` once: it shows `!` cells with reasons, cost against stock, and total work. Fix every problem with `plan_erase`/`plan_add`, or move the whole plan with `plan_transform`.
4. `plan_apply`, then later `blueprint_status`, a `screenshot`, and `inspect_cell` for room stats.
5. Reuse a room: `plan_capture` it, then `plan_apply` with `offset_x`/`offset_z`.

Plan rules:

- `plan_add` refuses (and draws nothing) when a new item would remove a different planned building. Move the item; use `force=true` only when you mean it.
- `plan_erase layer=furniture` never touches walls or doors.
- Multi-cell furniture covers more than the cell you name. Check `footprint_of_first_item` and `plan_view`.
- With hand plans, facing is your job. A bed's rotation points to its feet, so put the head against the wall. A shelf or seat faces its rotation. A workbench's working side must open into the room.
- Create zones only after the plan is in its final position.

## A room is done when it is livable

Check every build with a `screenshot` and `get_map_region layer=terrain`:

- **Floors** on every cell pawns walk on, doorways included.
- **Light** in every room; heat in cold biomes.
- A bed and storage per colonist; the research bench before research is queued.
- **Furniture against walls, facing sensibly:** chairs facing their table, workbench fronts clear.
- **No rock chunks** inside (see `early-game`).
- **Deliberately attractive:** varied floors, columns, plants, sculptures, and corners rounded enough to see. If you can't take a screenshot, say plainly that appearance is unchecked.
- **Never silently drop part of a plan.** If floors, lights or furniture were cut, tell the player and add them back later.
