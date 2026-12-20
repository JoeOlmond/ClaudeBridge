# Combat AI test findings, 2026-12-18 (bridge 0.15.1)

Run: `results/2026-12-18_*` on save `CombatTest_Base` (DeepStone day 5, 3 colonists, hive removed). 12 of 16 scenarios ran
(stopped before override, aggressive, cautious, manual_mode). Behaviour checks passed: engaging, watching far raiders,
retreat of a wounded pawn, weapon pickup, sheltering from manhunters and from overwhelming raids, no exceptions.

## Real problems found (the AI)
1. **Too slow per round.** 9 of 12 scenarios had a round over 25 ms (worst 54 ms; budget is 3 ms). Cost is one pawn's cell
   scoring (30-38 ms for a single pawn, searching or just moving), sometimes "build our side" (12-16 ms). The 3 ms budget
   only checks between pawns, so it never stops one expensive pawn.
2. **Posture flapping → pawns run back and forth** (seen by the user too). Pickup changed posture 10 times in 3 minutes
   (defend/assault/defend/fallback/shelter/fallback/...); small_ranged flipped assault/defend at ratio 2.3-2.6 around the 2.6
   threshold. Every change re-targets every pawn. Pawns walking to a cell were also redirected every think (new pick
   compared with the cell they were crossing, not their destination).
3. **Suicidal melee charges.** First run of lone_melee: Yana (unarmed, picked up a knife) charged a club warrior and his
   dog alone and died; the charge rule only needed value > 0.2, and a losing exchange could not veto it.
4. **Shooters without a shot for a long time** (up to 79-245 s "no clear shot yet") while a colonist fought in melee within
   rifle range, or while enemies held a point. Needs a closer look: the reason per threat (range/line/leash) is not logged.
5. **Rescue does not finish.** "Wolfen rescues Bashkire" re-issued 7 times until Wolfen went down; in rescue the downed
   colonist bled out. A started rescue is replaced on the next think instead of being left to run.
6. **Release churn.** "wounded and out of danger: released for treatment" and "starving in shelter: released to eat" repeat
   every think for the same pawn: released, re-drafted, released again.
7. **combat_engage with an objective does not advance** when enemies are visible: the ratio picked fallback/shelter and the
   squad never moved on the objective (the objective only drives posture while nothing hostile is visible).
8. Deaths: Bashkire died in pickup (2 pirates), Dolovite in rescue; several downs in most raids. Partly the small colony
   (3 colonists, ~45 hp each), partly items 2-5.

## Problems in the test setup (not the AI)
- Recorder kept enemies from earlier runs after load_game (enemy totals 22-55). Fixed in CombatTestTools.cs.
- Mechs spawned at the north edge (125,247) never came into view, so the "mechs" run fought a stray hostile sparrow instead
  and was mislabelled "manhunters". Spawn mechs closer / check the edge cell is reachable and unfogged.
- The base map has a hostile sparrow/animals that join fights; clear them in the base save.
- Some expectations were too strict for a 3-colonist base (siege at ratio 0.33 correctly held instead of storming;
  big_ranged 8 ms budget). Recalibrate per scenario, or use a 5-6 colonist base.

## Fixes written (compile, NOT yet loaded in game or retested)
- Posture: ratio smoothed on a log scale; a posture is kept at least 10 s unless the odds change x1.8 (item 2).
- Walking pawns are only redirected if the new cell beats their destination clearly (item 2).
- Melee charge needs a fair exchange (with numbers on each side counted) unless the enemy is on a shooter or a downed
  colonist (item 3).
- Per-pawn cell scoring stops after 4 ms (nearest cells first); the no-shot search only scores cells in range of a threat (item 1).
- Per-step timing in every round (`slow_rounds` in the report) and pawn-think exceptions now counted.
Open: items 4-7, "build our side" cost.

## Rerun with the first fixes (results/2026-12-18_1818)
Only 6 scenarios ran: during "mechs" every colonist went down (1 dead), the game clock froze at 135 s and RimWorld closed
(a `.pending` marker appeared in the Crashes folder at 19:50; the log has not been read yet).
- **Posture flapping fixed** in raids: 2-3 changes per fight instead of up to 10. Still flaps in big_ranged between
  "watching" and "defend" (the 55/70-cell watching switch is outside the dwell rule; a stray animal counted as "manhunters").
- **Round time unchanged** (worst 28-45 ms) although averages are 1-2 ms. The slow step moves around: any pawn "moving to",
  or "build our side" (45 ms once). The 4 ms cell cap never triggered, so the cost is outside cell scoring, and the spikes
  look like garbage-collector pauses or first-call compilation, not the AI's own work. Next: record GC collections per
  round to tell them apart before optimising.
- **Mechs:** 4 mechs vs 3 colonists chose shelter; mechs walk through doors, so shelter did not protect anyone
  (1 dead, 3 downed). Shelter needs a mech-aware variant (hold a choke and fight, or flee).
- Release churn still present (28-30 repeated lines); the fix for it and for rescue churn is written but not yet loaded.
