using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> CombatTools()
        {
            yield return new Tool
            {
                Name = "get_combat_status",
                Description = "The combat AI's view of the current map: every visible threat (weapon range, damage per second, armor penetration, armor, " +
                              "hit points, speed, tags like animal/mech/turret/siege/fleeing, and a danger score), our fighters with their role " +
                              "(ranged, melee, retreat, support, noncombatant, turret) and what each is doing and why, the force ratio, the chosen posture " +
                              "(assault, defend, fallback, shelter, withdraw) with its reason, and the decision log. With no engagement running it is a dry " +
                              "run: the same assessment without giving orders. detail=true lists more threats and the full log.",
                InputSchema = Schema.Of(Schema.Bool("detail", "Longer lists and the full decision log (default false)")),
                Handler = a => CombatAI.Report(Util.Map(), a.Bool("detail"))
            };

            yield return new Tool
            {
                Name = "combat_config",
                Description = "Configure the combat AI. mode: auto (default; takes over fighters whenever hostiles appear on any colony map, including raids, " +
                              "manhunters, mech clusters waking, sieges and enemies on a caravan's map), manual (only fights after combat_engage), off. " +
                              "aggression: cautious (values cover and safety, assaults only with a big edge), balanced, aggressive (accepts more incoming fire, " +
                              "attacks sooner). retreat_health: health % below which a fighter pulls back (default 45). rescue_downed, shelter_noncombatants, " +
                              "pickup_weapons: switch those behaviours. exclude/include: a pawn the AI must leave alone (or hand back). rally_x/rally_z: the " +
                              "defensive rally point on the current map (defend and fallback hold around it); clear_rally=true goes back to automatic (middle of " +
                              "the home area). Settings persist in the mod settings; exclusions and rally points last until the game is restarted.",
                InputSchema = Schema.Of(
                    Schema.Enum("mode", "auto | manual | off", false, "auto", "manual", "off"),
                    Schema.Enum("aggression", "cautious | balanced | aggressive", false, "cautious", "balanced", "aggressive"),
                    Schema.Int("retreat_health", "Pull back below this health % (10-90)"),
                    Schema.Bool("rescue_downed", "Carry downed colonists to bed when it is safe"),
                    Schema.Bool("shelter_noncombatants", "Draft pacifists and children who can be drafted and move them indoors away from the fight"),
                    Schema.Bool("pickup_weapons", "Unarmed fighters pick up the best safe weapon nearby"),
                    Schema.Str("exclude", "Colonist name or id the AI must not control"),
                    Schema.Str("include", "Colonist name or id to give back to the AI"),
                    Schema.Int("rally_x", "Rally point x on the current map"),
                    Schema.Int("rally_z", "Rally point z on the current map"),
                    Schema.Bool("clear_rally", "Forget the rally point on the current map")),
                Handler = a =>
                {
                    var s = ClaudeBridgeMod.Settings;
                    var changed = new List<string>();
                    if (a.Has("mode")) { s.combatMode = a.Str("mode"); changed.Add("mode=" + s.combatMode); }
                    if (a.Has("aggression")) { s.combatAggression = a.Str("aggression"); changed.Add("aggression=" + s.combatAggression); }
                    if (a.Has("retreat_health"))
                    {
                        int v = a.Int("retreat_health");
                        if (v < 10 || v > 90) throw new ToolException("retreat_health must be 10-90 (a percentage).");
                        s.combatRetreatHealth = v / 100f; changed.Add("retreat_health=" + v + "%");
                    }
                    if (a.Has("rescue_downed")) { s.combatRescue = a.Bool("rescue_downed"); changed.Add("rescue_downed=" + s.combatRescue); }
                    if (a.Has("shelter_noncombatants")) { s.combatShelter = a.Bool("shelter_noncombatants"); changed.Add("shelter_noncombatants=" + s.combatShelter); }
                    if (a.Has("pickup_weapons")) { s.combatPickupWeapons = a.Bool("pickup_weapons"); changed.Add("pickup_weapons=" + s.combatPickupWeapons); }
                    if (a.Has("exclude")) { Pawn p = Util.FindColonist(a.Str("exclude")); CombatAI.Excluded.Add(p.thingIDNumber); changed.Add("excluded " + p.LabelShort); }
                    if (a.Has("include")) { Pawn p = Util.FindColonist(a.Str("include")); CombatAI.Excluded.Remove(p.thingIDNumber); changed.Add("included " + p.LabelShort); }
                    if (a.Has("rally_x") || a.Has("rally_z"))
                    {
                        Map map = Util.Map();
                        IntVec3 c = Util.ReadCell(a, "rally_x", "rally_z");
                        if (!c.Standable(map)) throw new ToolException("Rally point " + Util.Cell(c) + " is not standable; pick an open floor cell.");
                        if (!Policy.CanSee(map, c)) throw new ToolException("Rally point " + Util.Cell(c) + " is under the fog of war.");
                        CombatAI.RallyPoints[map.uniqueID] = c;
                        if (CombatAI.Engagements.TryGetValue(map.uniqueID, out var eng)) eng.rally = c;
                        changed.Add("rally=" + Util.Cell(c));
                    }
                    if (a.Bool("clear_rally"))
                    {
                        Map map = Util.Map();
                        CombatAI.RallyPoints.Remove(map.uniqueID);
                        if (CombatAI.Engagements.TryGetValue(map.uniqueID, out var eng)) eng.rally = CombatAI.FindRally(map);
                        changed.Add("rally cleared (automatic)");
                    }
                    s.Write();
                    var r = new Dictionary<string, object>
                    {
                        { "changed", changed.Count == 0 ? "nothing (pass a setting to change it)" : string.Join(", ", changed) },
                        { "mode", s.combatMode }, { "aggression", s.combatAggression }, { "retreat_health_pct", Util.Pct(s.combatRetreatHealth) },
                        { "rescue_downed", s.combatRescue }, { "shelter_noncombatants", s.combatShelter }, { "pickup_weapons", s.combatPickupWeapons },
                    };
                    if (CombatAI.Excluded.Count > 0)
                        r["excluded"] = PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => CombatAI.Excluded.Contains(p.thingIDNumber)).Select(p => p.LabelShort).ToList();
                    if (Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null)
                    {
                        IntVec3 rally = CombatAI.FindRally(Find.CurrentMap);
                        if (rally.IsValid) r["rally_point"] = Util.Cell(rally) + (CombatAI.RallyPoints.ContainsKey(Find.CurrentMap.uniqueID) ? " (set)" : " (automatic)");
                    }
                    return r;
                }
            };

            yield return new Tool
            {
                Name = "combat_engage",
                Description = "Start (or re-steer) the combat AI on the current map now, whatever the mode. Use it to attack an outpost, camp or " +
                              "enemy settlement after a caravan arrives (switch_map there first), to storm a siege camp, or to force a posture. " +
                              "posture: auto (the AI decides from the force ratio; default), assault (advance as a group to each weapon's best range, " +
                              "melee charges gunners), defend (hold covered cells around the rally point), fallback (tighter, indoors where possible), " +
                              "shelter (everyone indoors, shoot only what comes in), withdraw (bunch up and back away from the enemy). " +
                              "objective_x/objective_z: a cell to advance on while no enemy is visible (fogged buildings of an outpost); the " +
                              "engagement ends 10 s after the objective is reached and nothing hostile is in sight. Read get_combat_status afterwards, " +
                              "then let time run (play_for); the AI acts while the game is unpaused.",
                InputSchema = Schema.Of(
                    Schema.Enum("posture", "auto (default), assault, defend, fallback, shelter, withdraw", false, "auto", "assault", "defend", "fallback", "shelter", "withdraw"),
                    Schema.Int("objective_x", "Cell to advance on (optional)"),
                    Schema.Int("objective_z", "Cell to advance on (optional)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    IntVec3? obj = null;
                    if (a.Has("objective_x") || a.Has("objective_z")) obj = Util.ReadCell(a, "objective_x", "objective_z");
                    string posture = a.Str("posture", "auto");
                    if (obj == null && CombatAI.ScanThreats(map).Count == 0 && !CombatAI.Engagements.ContainsKey(map.uniqueID))
                        throw new ToolException("No visible hostiles on " + map.Parent?.LabelCap + " and no objective given. Pass objective_x/objective_z to advance on a spot (an outpost's buildings under fog), or switch_map to the map with the enemy.");
                    CombatAI.RequestEngage(map, posture, obj);
                    var r = CombatAI.Report(map, false);
                    r["note"] = "Engaged. The AI gives orders while the game runs; any order you give a pawn yourself hands that pawn to you for 20 s. combat_disengage stops it.";
                    return r;
                }
            };

            yield return new Tool
            {
                Name = "combat_disengage",
                Description = "Stop the combat AI's engagement on the current map and undraft every pawn it drafted. In auto mode it starts again by itself " +
                              "if hostiles are still visible; set combat_config mode=manual first to keep it off.",
                InputSchema = Schema.Of(),
                Handler = a => CombatAI.Disengage(Util.Map(), "stopped by combat_disengage") + (CombatAI.Mode == "auto" && CombatAI.ScanThreats(Util.Map()).Count > 0
                    ? " NOTE: mode is auto and hostiles are still visible, so it will engage again on the next tick. Use combat_config mode=manual to keep it off." : "")
            };
        }
    }
}
