---
name: new-colony
description: Starting a new colony from the main menu with colony_setup - scenario, storyteller, site search, ideoligion, rerolling for a good starting crew - and the checklist before the first unpause.
order: 4
---

# Starting a new colony

This guide covers the main menu up to the first unpause. Do not unpause until the checklist at the end passes.

## 0. Ask first

- Confirm the player's wishes: storyteller, difficulty, scenario, map size, biome.
- Difficulty: use the exact in-game names. If the player names one that isn't listed, ask; don't map it yourself.
- Note what the story needs. Peaceful disables raids, so say so if that matters.

## 1. The setup pages

1. `colony_setup action=start`, then `status` on every page. Read every `NOTE:` and error line.
2. **Scenario:** check that `status` shows the right one before `next`.
3. **Storyteller:** `set storyteller`, `set difficulty`, `set permadeath`. Confirm all three with `status`.
4. **World:** defaults are fine; set `mapSize` if asked. After `next`, generation takes a while; poll `status`.
5. **Site:** search in one call, for example `site value="biome:TemperateForest,temp:12..25,growing:40,no_neighbors,no_pollution"` (or `search:...` for any biome). Results show `growing_days`, `winter_low_c` and `nearest_faction_base`. If `next` returns `blocked_by_confirmation`, read the text and answer with `click_dialog_button`, or pick another site.
6. **Ideoligion:**
   - A fluid ideoligion allows only one normal meme at the start, so pass exactly one to `colony_setup action=set_memes`. The structure meme is kept.
   - Rename the faith to fit with `set field=ideo_name|ideo_adjective|ideo_member_name value=...`.
   - `colony_setup action=set_precept` returns the new precept list.
7. **Starting colonists:** see section 2. Do not press `next` here until the crew passes.
8. **After the last `next`:** wait for the game to load, close the intro dialog (`choose_dialog_option`), then pause at once with `set_time speed=paused`.
9. **Read `get_ideology`** and note any precept that forbids a job or a food. Specialist roles disable work types, so check who covers cooking, building and growing before giving roles. Give roles through the role-change ritual (`assign_role`) once there is a ritual spot.

## 2. Choosing the starting colonists

The crew decides the whole run, so spend the effort here.

**Read each pawn fully:** skills, passions, traits, what they are incapable of, age and health. Never accept a crew blind.

**Coverage across a three-pawn crew:**

- Construction 6+ on someone able to build. A weak builder fails builds and wastes materials.
- Plants 6+ (grower) and Cooking 5+ (cook). One pawn may do both.
- Medicine 5+ (doctor) and Shooting 5+ (hunter and defender).
- At least two pawns able to haul and clean. Intellectual 6+ helps research.
- Passions on the key jobs. A major passion beats a slightly higher level with none.

**Reroll a pawn with any of these:**

- Incapable of Dumb Labor, or of the job only they would do.
- Early-game wreckers: Pyromaniac, Chemical fascination, Wimp, Slothful, Sickly, Gourmand, or Volatile/Depressive stacked with Pessimist.
- A minor as the only builder or doctor.
- Serious health problems.

Good traits include Industrious, Hard worker, Optimist, Sanguine, Tough, Kind, Steadfast, Iron-willed, Fast learner and Green thumb.

**Rerolling:**

- `colony_setup action=randomize_pawn index=N` on the weakest pawn, then re-read. Keep a pawn as soon as they fill a missing role well.
- `colony_setup action=find_crew` rerolls on the server. Use `prefer_traits=` / `avoid_traits=` (a defName, `defName:degree`, or a label). Call it again while `finished=false`. Its `crew_warnings` list gaps such as nobody able to fight fires or cook.
- 20-40 rerolls is normal and cheap compared with a bad run.
- One interesting flaw is fine for a story, as long as the coverage holds. Say which flaw you kept and why.

Report the crew to the player in one message: name, best skills, traits, the role each will take, and any weakness you accepted.

## 3. Checklist before the first unpause

- [ ] Game paused, intro dialog closed.
- [ ] Precepts read; banned jobs and foods noted.
- [ ] `get_colony_overview` and `food_forecast` read; days of food known.
- [ ] Starting items unforbidden: `set_forbidden forbidden=false all=true`. Check with `find_things kind=items forbidden=true` that steel, wood, meals, medicine and weapons are free.
- [ ] Weapons equipped on the shooter and a backup.
- [ ] Work priorities set from skills: the best pawn gets 1 on each key job, and jobs a pawn is skilled 4 or lower in are switched off.
- [ ] Saved as `<Colony>_start`.

Then continue with the `early-game` guide.
