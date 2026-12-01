---
name: early-game
description: The first ~15 in-game days of a colony - day-1 checklist, the starting base, food, chunks, research, alerts, common failures and milestones.
order: 5
---

# The early game (days 1-15)

These rules come from mistakes in earlier playthroughs. Read `getting-started` and `building` first.

## Day 1, before the first unpause

1. **Work priorities from skills.**
   - The best builder gets Construction 1. Never leave a 3-4 builder in charge when a better one exists.
   - The best grower gets Growing 1, the best cook Cooking 1, the best doctor Doctor 1. Put the best Intellectual on Research.
   - Someone must have Hauling and Cleaning on.
   - Hunting only for a pawn holding a ranged weapon.
2. **Equip weapons** from the starting items (`list_orders` / `give_order`). Check with `get_colonist`.
3. **Unforbid everything:** `set_forbidden forbidden=false all=true`. Repeat on every wake-up, because drops, gifts and loot also arrive forbidden.
4. **Run `food_forecast`.** Under 10 days of food means food is the bottleneck.
5. **Choose the home site** on soil or gravel (not rough rock or fog), with fertile soil within ~15 cells for the farm.

## The starting base (placed on day 1, all at once)

Build it with the blueprinter (see `building`) in one design and one `design_apply`.

- **Bedrooms** (5x5 each) or a barracks (9x9+).
- **A kitchen** (7x7) with a stove, and a dining/recreation room with a table, chairs and a horseshoe pin.
- **A lab** with the research bench, and roofed storage (9x9+).
- **Lights** in every room, and floors in walking areas and doorways.
- **Zones in the same design:** a stockpile in the storage room, a chunks-only dump zone outside, and growing zones of about 15-20 cells per colonist (rice for speed, potatoes on poor soil).
- **Build order:** with one or two builders, `build_order action=set order=beds,kitchen,walls,*,floors`.
- **Research:** queue it the hour the bench is finished.
- **Later additions** (cold storage before the first big hunt or harvest, an animal pen, a prison cell) go in as one `design_update` plus `design_apply` each.

## Food

- **Cook bill:** set a "Do until X" simple-meal bill once there is raw food. A bill with no ingredients is not a food plan.
- **Short on food:** if days of food are fewer than days to harvest, hunt (an armed pawn who isn't the cook) or forage now.
- **Hunting:** build a butcher table first.
- **Check daily:** re-run `food_forecast` every day and act when it's under 5 days.
- **Who cooks?** After any role, priority or recruitment change, confirm someone can still cook. `check_colony` warns "Nobody can cook".
- **Carcasses waiting means butcher now.** Lower the meal bill or add a second cook.
- **Cold storage:** raw meat keeps about 2 days above 10C. A freezer needs a cooler (`set_temperature target_c=-5`), enough power at night, and a high-priority stockpile.
- **Harvesting:** don't designate harvest on growing zones. Pawns harvest at full growth; early harvest yields far less.
- **Kitchen hygiene:** keep the kitchen clean to avoid food poisoning.

## Rock chunks

Colonists **never** haul a rock chunk on their own, even when a stockpile accepts it. Each chunk must be designated.

- **A place to put them (day 1):** `create_zone type=dumping chunks_only=true` just outside the base. The result must say `accepts_chunks: true`. Keep chunks out of every other stockpile.
- **The haul order:** `designate order=haul only=chunks area=home`. Repeat after every build, mining job or land clearing.
- **Checking:** `check_colony` reports chunks with no haul order, and `find_things kind=chunks area=home not_haul_designated=true` lists them. Put the haul order in your wake-up macro.
- **Using them:** once a stonecutter's table exists, add a "Make blocks" bill so chunks become building material.

## Research (industrial start)

A typical early order: Electricity (if not known), then Passive cooler / Stonecutting, then Complex furniture, then Microelectronics.

## Alerts: act or explain on every wake-up

Each alert gets an action, or a one-line reason why not: beds, idle colonists, recreation, pens, warm clothes, low food. Never carry the same alert through three wake-ups silently. For "Colonist idle", `pawn_jobs` shows why.

## Failures to watch for

- **"Failed while constructing"** means the builder is too weak. Reassign Construction now.
- **The same blueprint stalled for 6+ hours:** read `blueprint_status` for a forbidden material, a blocker or a refusal.
- **Fire:** keep a pawn able to fight fires and space out fields. `find_things kind=fires` locates burning cells.
- **Defense and prisoners:** build cover before the first raid, and a prison cell (an enclosed room with a bed set for prisoners). To capture a downed raider, tend them first.
- **Heat waves:** a cooled room plus an allowed area keeps pawns alive, but confined pawns stop cooking. Put the stove in the cooled area.
- **Quest shuttles** don't leave on their own. Press Autoload, then Send once it is loaded.

## Keep the player informed

After each milestone, and at least every few wake-ups, give a short update: what the strategy is, what is happening now, and what comes next. If a tool returned something wrong, say which tool, what input, and what was wrong. That helps the mod's author fix it.

## Milestones by day 15

| Day | Milestone |
|---|---|
| 1 | Whole base placed, field planted |
| 2-4 | Beds and bench built, research running |
| By first harvest | Simple meals cooking |
| 5-7 | Base finished, including floors and recreation |
| 10-15 | 15+ days of food stored |

Save at each milestone.
