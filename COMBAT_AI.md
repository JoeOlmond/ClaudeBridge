# Combat AI (bridge 0.14.6)

Source: `Source/ClaudeBridge/Combat/CombatEval.cs` (numbers), `Combat/CombatAI.cs` (decisions), `Tools/CombatTools.cs` (tools).
Runs from `MainThread.Update` every ~20 game ticks while the game is unpaused. It writes nothing to the save file.

## What it reads (only what a player can see; fogged enemies are ignored)
- **Weapon:** range, min range, damage, burst, warmup and cooldown → damage per second; armor penetration; damage type (sharp/blunt); explosive splash.
- **Accuracy:** shooter accuracy per cell, the weapon's touch/short/medium/long accuracy, weather, target size, and **cover** at the target cell (`CoverUtility`), using the same calculation as `ShotReport`.
- **Armor:** sharp and blunt, weighted by how much of the body each piece covers, as in the gear tab. Expected damage through armor ≈ 1 − 0.75 × (armor − penetration).
- **Staying power:** health, body size, pain and bleeding (mechs get no pain/bleed penalty).
- **Speed and intent:** move speed; fleeing, sieging (mortars), staging (raid gathering at the edge), animal/mech/turret.

## Posture (re-checked every 3 s)
Force ratio = (our damage rate × our hit points) ÷ (theirs) (Lanchester), scaled by the aggression setting.

| Situation | Posture |
|---|---|
| Home, ratio ≥ 2.6 | **assault** (but **defend** if most enemies are melee: let them run into fire) |
| Home, 0.85 – 2.6, or a raid still gathering | **defend**: covered cells within 14 of the rally point |
| Home, 0.4 – 0.85 | **fallback**: within 9 of rally, indoors preferred |
| Home, < 0.4 | **shelter**: everyone indoors, shoot only what comes in |
| Manhunters | **defend** with melee guards (doorway blocking) if ratio ≥ 1.4, otherwise **shelter** (animals can't open doors) |
| Siege | **assault** the camp if ratio ≥ 0.7 (mortars win a waiting game) |
| Away map (outpost, camp, ambush) | **assault** ≥ 0.9, **defend** ≥ 0.45, else **withdraw** |

## Per pawn (each thinks every ~1.3 s; at once if attacked in melee)
- **Ranged:** scores every reachable cell within ~10 steps: expected damage on the best target − risk × incoming fire (with cover) − melee enemies that can reach the cell within 6 s, + cover against threats still out of range, − travel, − doorways/water/fire, + posture terms (rally leash, group cohesion, the weapon's best range). It moves only for a clear gain; otherwise it focus-fires (damage per second × danger ÷ hit points left, with a bonus for finishing a target, a penalty for overkill, a bonus for keeping the current target, and a penalty when an ally is in the firing line). It backs away from a melee attacker when it is the faster of the two.
- **Melee:** charges the enemy with the best expected exchange (its damage against ours, weighted by danger, travel time and fire taken on the way); doubled for enemies on our shooters, and higher for gunners. Otherwise it guards 3 cells in front of the shooters, toward the threat, in cover, and blocks doorways against animals.
- **Retreat** (health below the threshold, pain > 55%, heavy bleeding): moves out of the line of fire, indoors; once out of danger it is undrafted so the game sends it to bed and a doctor.
- **Support** (unarmed adult): picks up the best weapon lying away from the enemy, otherwise shelters.
- **Non-combatant** (pacifist; children are left to the game): drafted and moved indoors, away from the enemy. Pawns starving in a long shelter are released to eat.
- **Rescue:** a downed colonist more than 12 cells from any enemy, and not in a shooter's line of fire, is carried to a bed by the nearest free pawn (support pawns first).
- **Player override:** any order you give a pawn yourself puts that pawn in your hands for 20 s.
- **End:** 10 s after the last hostile is seen (or once the objective is reached). Pawns the AI drafted are released, and a summary goes to the events and the AI log.

## Tools
- `get_combat_status [detail]`: the threats, our side, roles, actions and reasons, the ratio, the posture and the log. Without an engagement it is a dry run that gives no orders.
- `combat_config mode=auto|manual|off aggression=cautious|balanced|aggressive retreat_health=45 rescue_downed shelter_noncombatants pickup_weapons exclude= include= rally_x= rally_z= clear_rally`
- `combat_engage [posture] [objective_x objective_z]`: fight now on the current map (outposts: `switch_map` first; give an objective for buildings still under fog).
- `combat_disengage`

Also in Options → Mod settings → Persona Core: auto on/off, aggression, and retreat health.

## Known limits / ideas
- No grenades, psycasts or abilities; no turret building; no use of doors as deliberate chokepoints beyond guard scoring.
- Mortar fire is not dodged (no roof preference outside fallback/shelter).
- Live-tested 2026-11-29 on DeepStone_raid1 (one melee raider): auto engage, watching at range, cover moves, forced assault advancing as a group, melee charge, weapon pickup, disengage and release all worked. Not yet tested: manhunter shelter, rescue of a downed colonist, outposts (combat_engage with an objective), large ranged raids, sieges.

## 0.15.1: research pass (written, NOT yet compiled or live-tested)
Research sources: RimWorld wiki (Combat, Cover, Defense tactics, Friendly fire), plus game-AI literature (Killzone's
dynamic cell scoring, F.E.A.R. squad delegation, tactical influence maps). What the AI already did well: scoring cells
with the game's own cover and shot-line calls, focus fire, kiting, posture by Lanchester force ratio. Gaps found and fixed:
- **Cost.** The flood fill scanned its open list linearly (O(n²) per pawn) and the shot-line search ran for every
  cell × threat. Now: binary heap flood; shot-line results cached per round (same shooter, cell, target);
  a 3 ms soft budget per round, oldest-waiting pawns think first, the rest wait one round (urgent melee cases never wait).
  `get_combat_status` shows `perf` (round ms, worst ms, pawns deferred, cache hits).
- **Friendly fire.** The wiki says a shooter fires safely over allies within 5 cells of itself and only misses can hit them.
  The old check penalised allies 1.5+ cells away. Now only an ally more than 5 cells along the line counts.
- **Funnel.** Only one pawn per cell can strike a target, so the open sides of a cell decide how many melee enemies reach it
  at once. A `meleeShare` (share of enemy danger that has to close to melee) now penalises open cells for shooters and
  makes melee guards hold corridors and door mouths. This is the main lever for beating a raid stronger than the colony.
Still missing (ideas, in rough value order): grenade and molotov throws at stacked melee groups; dodging mortar fire;
EMP use against mechanoids; luring raiders through an airlock of doors (they cannot open doors); real chokepoint
detection that picks a door to hold from the base layout; a replay harness to compare versions on the same raid.

## Watching (0.14.1)
At home, while every non-fleeing hostile is more than 55 cells from the colonists and the rally point (and none is sieging), fighters keep working. If a threat drifts back beyond 70 cells, the pawns the AI drafted are released.

## Fixes from the first live test
- 0.14.1: logs and other raw materials count as weapons in the game's Weapon group; only real equippable weapons are picked up (0.14.5 also excludes anything that is stuff).
- 0.14.3: the assault cohesion anchor sits 6 cells ahead of the group toward the enemy (the plain centroid pinned everyone in place).
- 0.14.4: a fixed move margin (0.35) instead of 20% of the score; large absolute offsets froze assaults.
- 0.14.5: fleeing enemies don't keep anyone drafted at home.
- 0.14.6 (user report: a pawn was drafted where it could not hit the raider):
  - Shot checks use the game's own `Verb.TryFindShootLineFromTo` (range, leaning, walls) for cell choice and for firing; plain line of sight disagreed near walls.
  - Cover counts fully only where the pawn can fight from; a wall that blocks every shot counts as concealment, at 0.2.
  - Before contact, an overwatch term values cells with a clear view of the enemy's approach.
  - Each enemy's position is predicted at our arrival time plus 1.5 s of aiming (speed toward its path destination).
  - No-shot watchdog: 3 s with an enemy within range + 20 and nothing to shoot → search 18 steps, leash relaxed by the weapon's range, move for any gain, logged.
  - Retest on the same raid: 11 in-range samples, none holding without a shot.
