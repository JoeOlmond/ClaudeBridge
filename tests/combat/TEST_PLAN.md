# Combat AI test plan (bridge 0.15.1)

Goal: check that the combat AI does what COMBAT_AI.md says it does across the kinds of fight a colony meets, that the
0.15.1 changes (heap flood, shot-line cache, 3 ms budget, friendly-fire rule, melee funnel) work, and that it never
stalls the game or throws. Every scenario runs from the same saved test colony, so runs can be repeated and compared.

## The environment

1. **Test tools in the mod (debug only, `CombatTestTools.cs`):**
   - `combat_test_spawn`: spawns a hostile group (any PawnKindDef) at a cell or a map edge, for a faction
     (`pirate`, `tribal`, `mechanoid`, `outlander`, `manhunter`, or a faction name), with an optional weapon override and a
     behaviour (`assault` the colony, `defend` a point, `siege`, `stand`).
   - `combat_test_pawn`: prepares one colonist: equip a weapon (or none), injure by an amount, down them, move them.
   - `combat_test_record`: `start` snapshots everyone and records every thinking round of the AI (posture changes,
     roles, round cost, pawns deferred, no-shot searches, errors); `report` returns the outcome: time taken, our
     injuries/downs/deaths, enemies killed/downed/fled/left, worst round time, posture timeline, AI log.
2. **A test colony save, `CombatTest_Base`:** a quick-start colony with a small walled compound (doors, a bedroom with
   beds for rescue) and open ground around it. Each scenario loads it fresh.
3. **Runner (`tests/combat/Run-CombatTests.ps1`):** for each scenario in `scenarios.json`: load the base save, run the
   setup calls, start the recorder, let the game run in short steps until the fight ends or a time limit passes, read the
   report, check the pass rules, and write `results/<date>/<scenario>.json` and a summary table.

## Scenarios

| # | Scenario | Setup | What must happen |
|---|---|---|---|
| 1 | Lone melee raider (regression of the 11-29 test) | 1 tribal melee, assault | engages, posture assault or defend, raider downed, no colonist dead |
| 2 | Small ranged raid | 3 pirate gunners from the east | defend, shooters fire (no long no-shot holds), raid broken |
| 3 | Big ranged raid (stress) | 14 mixed pirates | posture fallback/shelter at the low ratio, worst round <= ~8 ms, deferrals happen and clear |
| 4 | Melee rush (funnel) | 8 tribal melee | melee_share > 0.4, posture defend, no mass melee on a shooter in the open |
| 5 | Manhunter pack | 6 wargs (manhunter) | defend with guards or shelter; colonists end inside or alive |
| 6 | Mechanoids | 2 lancers + 2 scythers | armor read (high armor), sensible posture; no crash on mech fighters |
| 7 | Rescue | 1 colonist downed far from a distant raider | the downed colonist is carried to a bed |
| 8 | Retreat | a colonist injured below 45% health, raid arrives | that pawn takes role retreat and leaves the fight |
| 9 | Weapon pickup | a colonist unarmed, a rifle on the ground | support role picks up the rifle |
| 10 | Siege | pirate siege group | sieging tag, posture assault on the camp at a fair ratio |
| 11 | Real raid incident | `trigger_incident RaidEnemy` | staging/watching handled, then the fight |
| 12 | Objective assault | enemies defending a point; `combat_engage objective` | colonists advance, objective reached |
| 13 | Player override | during scenario 2, a manual `move_pawn` | that pawn is left alone for 20 s |
| 14 | Aggression | scenario 2 at cautious and aggressive | aggressive assaults sooner; compare outcomes |
| 15 | Mode manual/off | auto off, raid arrives | nothing happens until `combat_engage` |

Checked in every scenario: no errors from the combat AI in the game log (`get_log`, if allowed), the engagement ends
and the drafted pawns are released, worst round time, and the decision log reads sensibly.

## Pass/fail rules
A scenario fails if a check in its row fails, if the AI throws, if the engagement never ends after the enemies are gone,
or if the game stalls (a round over 25 ms). Outcomes that depend on luck (a colonist dying to a big raid) are reported but
judged on behaviour, not the result alone; repeat runs show the spread.
