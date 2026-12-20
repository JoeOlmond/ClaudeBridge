using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace ClaudeBridge
{
    /// <summary>
    /// Debug-only test bench for the combat AI: spawn a hostile group with a chosen behaviour, prepare a colonist
    /// (weapon, wounds, downed, position), and record what the AI does during the fight so a scenario can be judged
    /// from numbers instead of by eye. Used by tests/combat/Run-CombatTests.ps1.
    /// </summary>
    public static class CombatTestRecorder
    {
        public static bool Active;
        public static string Label;
        public static int StartTick, EngageTick = -1, EndTick = -1;
        public static Map Map;
        public static int Rounds, Deferred, MaxDeferred, SearchRounds, Errors;
        public static double MaxMs, TotalMs;
        public static string EndSummary, LastError;
        public static readonly List<string> Postures = new List<string>();
        public static readonly Dictionary<int, Pawn> Ours = new Dictionary<int, Pawn>();
        public static readonly Dictionary<int, float> OurStartHealth = new Dictionary<int, float>();
        public static readonly Dictionary<int, Pawn> Enemies = new Dictionary<int, Pawn>();
        public static readonly Dictionary<int, HashSet<string>> RolesSeen = new Dictionary<int, HashSet<string>>();
        public static readonly Dictionary<int, HashSet<string>> ActionsSeen = new Dictionary<int, HashSet<string>>();
        public static float MaxMeleeShare;
        public static readonly List<KeyValuePair<double, string>> SlowRounds = new List<KeyValuePair<double, string>>();
        public static float MinRatio = float.MaxValue, MaxRatio;
        static string lastPosture;

        public static void Start(Map map, string label)
        {
            Active = true; Label = label; Map = map;
            StartTick = Find.TickManager.TicksGame; EngageTick = -1; EndTick = -1;
            Rounds = Deferred = MaxDeferred = SearchRounds = Errors = 0; MaxMs = TotalMs = 0;
            EndSummary = LastError = null; lastPosture = null;
            MaxMeleeShare = 0f; MinRatio = float.MaxValue; MaxRatio = 0f;
            Postures.Clear(); SlowRounds.Clear(); Ours.Clear(); OurStartHealth.Clear(); RolesSeen.Clear(); ActionsSeen.Clear();
            // Enemies spawned before start are kept (spawn usually comes first); drop ones from another map or game.
            // After a load_game the old pawns are not spawned anywhere, so anything not on this map is from an earlier run.
            foreach (int id in Enemies.Keys.ToList()) if (Enemies[id].MapHeld != map) Enemies.Remove(id);
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
            {
                Ours[p.thingIDNumber] = p;
                OurStartHealth[p.thingIDNumber] = p.health.summaryHealth.SummaryHealthPercent;
            }
            // Only what is an active threat now (dormant insects, sleeping mechs and wild animals stay out of the count).
            foreach (Fighter f in CombatAI.ScanThreats(map)) if (f.pawn != null) Enemies[f.pawn.thingIDNumber] = f.pawn;
        }

        static int Now => Find.TickManager.TicksGame;

        public static void OnRound(CombatAI.Engagement eng)
        {
            if (!Active || eng.map != Map || eng.dry) return;
            if (EngageTick < 0) EngageTick = eng.startTick;
            Rounds++;
            TotalMs += eng.lastMs;
            if (eng.lastMs > MaxMs) MaxMs = eng.lastMs;
            if (eng.lastMs > 3.0)
            {
                SlowRounds.Add(new KeyValuePair<double, string>(eng.lastMs, Secs(Now) + "s " + Math.Round(eng.lastMs, 1) + " ms, slowest step " +
                    Math.Round(eng.slowPartMs, 1) + " ms: " + eng.slowPart));
                SlowRounds.Sort((x, y) => y.Key.CompareTo(x.Key));
                if (SlowRounds.Count > 8) SlowRounds.RemoveAt(SlowRounds.Count - 1);
            }
            Deferred += eng.deferred;
            MaxDeferred = Math.Max(MaxDeferred, eng.deferred);
            MaxMeleeShare = Mathf.Max(MaxMeleeShare, eng.meleeShare);
            if (eng.threats.Count > 0) { MinRatio = Mathf.Min(MinRatio, eng.ratio); MaxRatio = Mathf.Max(MaxRatio, eng.ratio); }
            string pos = eng.watching ? "watching" : eng.posture;
            if (pos != lastPosture)
            {
                lastPosture = pos;
                Postures.Add(Secs(Now) + "s " + pos + (eng.watching ? "" : " (" + eng.postureWhy + ")"));
            }
            bool searching = false;
            foreach (var pl in eng.plans.Values)
            {
                if (pl.pawn == null) continue;
                int id = pl.pawn.thingIDNumber;
                if (!Ours.ContainsKey(id)) { Ours[id] = pl.pawn; OurStartHealth[id] = pl.pawn.health.summaryHealth.SummaryHealthPercent; }
                if (!string.IsNullOrEmpty(pl.role)) Add(RolesSeen, id, pl.role);
                if (!string.IsNullOrEmpty(pl.action)) Add(ActionsSeen, id, Short(pl.action));
                if (pl.searching) searching = true;
            }
            if (searching) SearchRounds++;
            foreach (var f in eng.threats) if (f.pawn != null) Enemies[f.pawn.thingIDNumber] = f.pawn;
        }

        public static void OnEnd(CombatAI.Engagement eng, string summary)
        {
            if (!Active || eng.map != Map || eng.dry) return;
            EndTick = Now;
            EndSummary = summary;
        }

        public static void OnError(Exception e)
        {
            if (!Active) return;
            Errors++;
            LastError = e.GetType().Name + ": " + e.Message;
        }

        static void Add(Dictionary<int, HashSet<string>> d, int id, string s)
        {
            if (!d.TryGetValue(id, out var set)) d[id] = set = new HashSet<string>();
            if (set.Count < 25) set.Add(s);
        }

        // Actions carry cell numbers and names; keep the verb so the set stays small ("move to (12, 40)" -> "move to").
        static string Short(string action)
        {
            int i = action.IndexOfAny(new[] { '(', ':' });
            string s = (i > 0 ? action.Substring(0, i) : action).Trim();
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        static float Secs(int tick) => Mathf.Round((tick - StartTick) / 60f * 10f) / 10f;

        public static Dictionary<string, object> Report()
        {
            if (Map == null) throw new ToolException("No recording. Call combat_test_record action=start first.");
            CombatAI.Engagements.TryGetValue(Map.uniqueID, out var eng);
            int activeHostiles = CombatAI.ScanThreats(Map).Count(f => !f.fleeing);
            var ours = new List<object>();
            int downed = 0, dead = 0, inBed = 0;
            foreach (var kv in Ours)
            {
                Pawn p = kv.Value;
                if (p.Dead) dead++; else if (p.Downed) downed++;
                bool bed = !p.Dead && p.InBed();
                if (bed) inBed++;
                CombatAI.PawnPlan plan = null;
                eng?.plans.TryGetValue(kv.Key, out plan);
                ours.Add(new Dictionary<string, object>
                {
                    { "name", p.LabelShort }, { "id", kv.Key },
                    { "health_start", Util.Pct(OurStartHealth.TryGetValue(kv.Key, out float h0) ? h0 : 1f) },
                    { "health_now", p.Dead ? "dead" : Util.Pct(p.health.summaryHealth.SummaryHealthPercent) },
                    { "downed", !p.Dead && p.Downed }, { "dead", p.Dead }, { "in_bed", bed },
                    { "drafted", !p.Dead && p.Drafted }, { "indoors", !p.Dead && p.Spawned && p.GetRoom() != null && !p.GetRoom().PsychologicallyOutdoors },
                    { "pos", p.Spawned ? Util.Cell(p.Position) : (p.Dead ? "dead" : "not spawned") },
                    { "weapon", p.equipment?.Primary?.LabelShort ?? "none" },
                    { "roles_seen", RolesSeen.TryGetValue(kv.Key, out var r) ? r.ToList() : new List<string>() },
                    { "actions_seen", ActionsSeen.TryGetValue(kv.Key, out var ac) ? ac.ToList() : new List<string>() },
                    { "now", plan == null ? "-" : plan.role + ": " + plan.action + (string.IsNullOrEmpty(plan.reason) ? "" : " (" + plan.reason + ")") },
                });
            }
            int eDead = 0, eDowned = 0, eGone = 0, eFleeing = 0, eActive = 0, ePassive = 0;
            var activeIds = new HashSet<int>(CombatAI.ScanThreats(Map).Where(f => f.pawn != null).Select(f => f.pawn.thingIDNumber));
            var enemyRows = new List<string>();
            foreach (Pawn e in Enemies.Values)
            {
                string st;
                if (e.Dead) { eDead++; st = "dead"; }
                else if (e.Downed) { eDowned++; st = "downed"; }
                else if (!e.Spawned || e.MapHeld != Map) { eGone++; st = "left map"; }
                else if (CombatEval.IsFleeing(e) || !e.HostileTo(Faction.OfPlayer)) { eFleeing++; st = "fleeing"; }
                else if (activeIds.Contains(e.thingIDNumber)) { eActive++; st = "fighting"; }
                else { ePassive++; st = "not an active threat"; }
                Pawn killer = null;
                try { killer = e.Dead ? (e.Corpse?.InnerPawn?.LastAttackedTarget.Thing as Pawn) : null; } catch { }
                string by = "";
                try { var last = e.Dead || e.Downed ? Find.BattleLog.Battles.SelectMany(b => b.Entries).Where(en => en.GetConcerns().Contains(e)).OrderByDescending(en => en.Timestamp).FirstOrDefault() : null; if (last != null) by = " last hit: " + last.ToGameStringFromPOV(e).StripTags(); } catch { }
                enemyRows.Add(Tools.Clean(e.LabelShort) + " [" + e.KindLabel + "] " + st + (e.Spawned ? " at " + Util.Cell(e.Position) : "") + (by.Length > 160 ? by.Substring(0, 160) : by));
            }
            bool started = EngageTick >= 0;
            bool over = started && eng == null;
            var d = new Dictionary<string, object>
            {
                { "label", Label },
                { "elapsed_s", Secs(Now) },
                { "engaged_after_s", started ? (object)Secs(EngageTick) : "not engaged" },
                { "engagement", eng == null ? (started ? "ended" : "none") : (eng.watching ? "watching" : eng.posture) },
                { "ended_after_s", EndTick >= 0 ? (object)Secs(EndTick) : null },
                { "end_summary", EndSummary },
                { "done", over || (!started && activeHostiles == 0 && Enemies.Count > 0) },
                { "active_hostiles", activeHostiles },
                { "enemies", new Dictionary<string, object> { { "total", Enemies.Count }, { "dead", eDead }, { "downed", eDowned }, { "fleeing", eFleeing }, { "left_map", eGone }, { "still_fighting", eActive }, { "passive", ePassive } } },
                { "enemy_list", enemyRows },
                { "ours_summary", new Dictionary<string, object> { { "total", Ours.Count }, { "dead", dead }, { "downed", downed }, { "in_bed", inBed } } },
                { "postures", Postures.ToList() },
                { "ratio_range", MinRatio == float.MaxValue ? null : (object)(Math.Round(MinRatio, 2) + " - " + Math.Round(MaxRatio, 2)) },
                { "max_melee_share", Math.Round(MaxMeleeShare, 2) },
                { "perf", new Dictionary<string, object> { { "rounds", Rounds }, { "worst_ms", Math.Round(MaxMs, 2) }, { "avg_ms", Rounds == 0 ? 0 : Math.Round(TotalMs / Rounds, 2) }, { "deferred_total", Deferred }, { "deferred_max_round", MaxDeferred } } },
                { "slow_rounds", SlowRounds.Select(x => x.Value).ToList() },
                { "no_shot_search_rounds", SearchRounds },
                { "errors", Errors }, { "last_error", LastError },
                { "ours", ours },
                { "ai_log", (eng != null ? eng.log : CombatAI.lastLog).Skip(Math.Max(0, (eng != null ? eng.log : CombatAI.lastLog).Count - 30)).ToList() },
            };
            return d;
        }
    }

    public static partial class Tools
    {
        static IEnumerable<Tool> CombatTestTools()
        {
            yield return new Tool
            {
                Name = "combat_test_spawn",
                DevOnly = true,
                Description = "DEBUG (combat AI tests): spawn a hostile group. kind = PawnKindDef (e.g. Pirate, Mercenary_Gunner, Mercenary_Slasher, " +
                              "Tribal_Warrior, Mech_Lancer, Mech_Scyther, Warg). faction: pirate | tribal | outlander | mechanoid | manhunter (animals, no " +
                              "faction) | part of a faction name; default from the kind. Place at x,z or at a map edge (edge=north|south|east|west). " +
                              "weapon: ThingDef to equip instead of the generated one (none = unarmed). behaviour: assault (attack the colony, default), " +
                              "defend (hold the spawn point), siege (build a siege camp), stand (no orders).",
                InputSchema = Schema.Of(
                    Schema.Str("kind", "PawnKindDef defName", true),
                    Schema.Int("count", "How many (1-40, default 1)"),
                    Schema.Int("x", "Spawn cell x"), Schema.Int("z", "Spawn cell z"),
                    Schema.Enum("edge", "Spawn at the middle of a map edge", false, "north", "south", "east", "west"),
                    Schema.Str("faction", "pirate | tribal | outlander | mechanoid | manhunter | faction name"),
                    Schema.Str("weapon", "Weapon ThingDef, or none"),
                    Schema.Enum("behaviour", "What the group does", false, "assault", "defend", "siege", "stand")),
                Handler = SpawnHostiles
            };

            yield return new Tool
            {
                Name = "combat_test_pawn",
                DevOnly = true,
                Description = "DEBUG (combat AI tests): prepare a colonist. weapon = ThingDef to equip (none = unarmed, the old weapon is destroyed); " +
                              "health_pct = blunt damage to the limbs until overall health is at or below this %; down = damage until downed; " +
                              "x,z = move the pawn there (teleport).",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id", true),
                    Schema.Str("weapon", "Weapon ThingDef, or none"),
                    Schema.Int("health_pct", "Injure down to this health %"),
                    Schema.Bool("down", "Injure until downed"),
                    Schema.Int("x", "Teleport x"), Schema.Int("z", "Teleport z")),
                Handler = PreparePawn
            };

            yield return new Tool
            {
                Name = "combat_test_clear",
                DevOnly = true,
                Description = "DEBUG (combat AI tests): make the current map a clean test ground: removes every hostile pawn (raiders, mechs, insects, " +
                              "manhunters), insect hives, and corpses of those; heal=true also heals every colonist fully.",
                InputSchema = Schema.Of(Schema.Bool("heal", "Heal every colonist too (default true)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    int pawns = 0, hives = 0, corpses = 0, healed = 0;
                    foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                    {
                        if (p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony) continue;
                        bool insect = p.Faction != null && p.Faction == Find.FactionManager.FirstFactionOfDef(FactionDefOf.Insect);
                        if (insect || p.HostileTo(Faction.OfPlayer) || p.InAggroMentalState) { p.Destroy(DestroyMode.Vanish); pawns++; }
                    }
                    foreach (Thing t in map.listerThings.AllThings.ToList())
                    {
                        if (t.def.defName.IndexOf("Hive", StringComparison.OrdinalIgnoreCase) >= 0 && t is Building) { t.Destroy(DestroyMode.Vanish); hives++; }
                        else if (t is Corpse c && c.InnerPawn != null && c.InnerPawn.Faction != Faction.OfPlayer && (c.InnerPawn.RaceProps.Humanlike || c.InnerPawn.RaceProps.IsMechanoid || c.InnerPawn.RaceProps.Insect))
                        { t.Destroy(DestroyMode.Vanish); corpses++; }
                    }
                    if (a.Bool("heal", true))
                        foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                        {
                            foreach (Hediff h in p.health.hediffSet.hediffs.Where(h => h is Hediff_Injury || h.def.isBad && h.def.tendable).ToList()) p.health.RemoveHediff(h);
                            healed++;
                        }
                    return "Removed " + pawns + " hostile pawn(s), " + hives + " hive(s), " + corpses + " corpse(s); healed " + healed + " colonist(s).";
                }
            };

            yield return new Tool
            {
                Name = "combat_test_record",
                DevOnly = true,
                Description = "DEBUG (combat AI tests): action=start begins recording what the combat AI does on the current map (label names the run); " +
                              "action=report gives the outcome so far: whether it engaged and ended, posture timeline, roles each colonist took, " +
                              "our injuries/downs/deaths, enemies dead/downed/fled, round cost (worst/avg ms, pawns deferred), no-shot searches, errors " +
                              "and the AI log. done=true once the engagement is over. action=stop ends recording.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "start | report | stop", true, "start", "report", "stop"),
                    Schema.Str("label", "Name of the run (start)")),
                Handler = a =>
                {
                    switch (a.Str("action"))
                    {
                        case "start":
                            CombatTestRecorder.Start(Util.Map(), a.Str("label", "run"));
                            return "Recording '" + CombatTestRecorder.Label + "': " + CombatTestRecorder.Ours.Count + " colonists, " +
                                   CombatTestRecorder.Enemies.Count + " hostiles on the map.";
                        case "stop":
                            var r = CombatTestRecorder.Report();
                            CombatTestRecorder.Active = false;
                            return r;
                        default:
                            return CombatTestRecorder.Report();
                    }
                }
            };
        }

        static Faction TestFaction(string name, PawnKindDef kind)
        {
            name = (name ?? "").ToLowerInvariant();
            if (name == "manhunter") return null;
            if (name == "" && kind.RaceProps.Animal) return null;
            if (name == "mechanoid" || name == "mech" || (name == "" && kind.RaceProps.IsMechanoid)) return Faction.OfMechanoids;
            var fm = Find.FactionManager;
            IEnumerable<Faction> hostile = fm.AllFactions.Where(f => !f.IsPlayer && !f.defeated && f.HostileTo(Faction.OfPlayer) && !f.Hidden);
            Faction pick = null;
            if (name == "") pick = null;
            else if (name == "pirate") pick = hostile.FirstOrDefault(f => f.def.defName.IndexOf("Pirate", StringComparison.OrdinalIgnoreCase) >= 0);
            else if (name == "tribal") pick = hostile.FirstOrDefault(f => f.def.defName.StartsWith("Tribe"));
            else if (name == "outlander") pick = hostile.FirstOrDefault(f => f.def.defName.StartsWith("Outlander"));
            else pick = fm.AllFactions.FirstOrDefault(f => !f.IsPlayer && ((f.Name ?? "").ToLowerInvariant().Contains(name) || f.def.defName.ToLowerInvariant().Contains(name)));
            pick = pick ?? hostile.FirstOrDefault(f => f.def.humanlikeFaction) ?? fm.RandomEnemyFaction();
            if (pick == null) throw new ToolException("No hostile faction found for '" + name + "'.");
            return pick;
        }

        static IntVec3 EdgeCell(Map map, string edge)
        {
            IntVec3 s = map.Size;
            IntVec3 c;
            switch (edge)
            {
                case "north": c = new IntVec3(s.x / 2, 0, s.z - 3); break;
                case "south": c = new IntVec3(s.x / 2, 0, 2); break;
                case "east": c = new IntVec3(s.x - 3, 0, s.z / 2); break;
                default: c = new IntVec3(2, 0, s.z / 2); break;
            }
            foreach (IntVec3 cc in GenRadial.RadialCellsAround(c, 30f, true))
                if (cc.InBounds(map) && cc.Standable(map) && map.reachability.CanReachColony(cc)) return cc;
            return c;
        }

        static object SpawnHostiles(Args a)
        {
            Map map = Util.Map();
            PawnKindDef kind = Util.Def<PawnKindDef>(a.ReqStr("kind"));
            int count = Math.Max(1, Math.Min(40, a.Int("count", 1)));
            IntVec3 at = a.Has("edge") ? EdgeCell(map, a.Str("edge")) : Util.ReadCell(a);
            if (!at.InBounds(map)) throw new ToolException("Spawn cell " + Util.Cell(at) + " is off the map.");
            Faction fac = TestFaction(a.Str("faction"), kind);
            bool manhunter = fac == null;
            ThingDef weapon = null; bool unarmed = false;
            if (a.Has("weapon"))
            {
                if (a.Str("weapon").Equals("none", StringComparison.OrdinalIgnoreCase)) unarmed = true;
                else { weapon = Util.Def<ThingDef>(a.Str("weapon")); if (!weapon.IsWeapon) throw new ToolException(weapon.defName + " is not a weapon."); }
            }

            var pawns = new List<Pawn>();
            var cells = GenRadial.RadialCellsAround(at, 8f, true).Where(c => c.InBounds(map) && c.Standable(map) && c.GetFirstPawn(map) == null).ToList();
            for (int i = 0; i < count; i++)
            {
                Pawn p = (Pawn)CallBest(typeof(PawnGenerator), null, "GeneratePawn", kind, fac);
                if (unarmed) p.equipment?.DestroyAllEquipment();
                else if (weapon != null) Equip(p, weapon);
                IntVec3 spot = i < cells.Count ? cells[i] : at;
                GenSpawn.Spawn(p, spot, map, WipeMode.Vanish);
                pawns.Add(p);
                CombatTestRecorder.Enemies[p.thingIDNumber] = p;
            }

            string behaviour = a.Str("behaviour", "assault");
            string note;
            if (manhunter)
            {
                foreach (Pawn p in pawns) p.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.ManhunterPermanent, null, true);
                note = "manhunter (no faction; behaviour ignored)";
            }
            else if (behaviour == "stand") note = "no lord: standing";
            else
            {
                LordJob job;
                if (behaviour == "defend") job = (LordJob)MakeWithDefaults(typeof(LordJob_DefendPoint), at);
                else if (behaviour == "siege") job = (LordJob)MakeWithDefaults(typeof(LordJob_Siege), fac, at, 300f);
                else job = (LordJob)MakeWithDefaults(typeof(LordJob_AssaultColony), fac);
                LordMaker.MakeNewLord(fac, job, map, pawns);
                note = behaviour;
            }
            return new Dictionary<string, object>
            {
                { "spawned", pawns.Select(p => p.LabelShort + " (" + p.thingIDNumber + ", " + (p.equipment?.Primary?.def.defName ?? "unarmed") + ")").ToList() },
                { "at", Util.Cell(at) }, { "faction", fac?.Name ?? "none (manhunter)" }, { "behaviour", note },
            };
        }

        /// <summary>Constructs `type` with the given leading arguments, filling every other parameter with its default value
        /// (lord job constructors gain optional parameters between game versions).</summary>
        static object MakeWithDefaults(Type type, params object[] leading)
        {
            foreach (ConstructorInfo ci in type.GetConstructors().OrderBy(c => c.GetParameters().Length))
            {
                var ps = ci.GetParameters();
                if (ps.Length < leading.Length) continue;
                var args = new object[ps.Length];
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (i < leading.Length)
                    {
                        object v = leading[i];
                        Type pt = Nullable.GetUnderlyingType(ps[i].ParameterType) ?? ps[i].ParameterType;
                        if (v != null && !pt.IsInstanceOfType(v)) { ok = false; break; }
                        args[i] = v;
                    }
                    else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                    else { ok = false; break; }
                }
                if (ok) return ci.Invoke(args);
            }
            throw new ToolException("No usable constructor for " + type.Name + " in this game version.");
        }

        static void Equip(Pawn p, ThingDef weapon)
        {
            if (p.equipment == null) throw new ToolException(p.LabelShort + " cannot hold weapons.");
            p.equipment.DestroyAllEquipment();
            var w = (ThingWithComps)ThingMaker.MakeThing(weapon, weapon.MadeFromStuff ? GenStuff.DefaultStuffFor(weapon) : null);
            p.equipment.AddEquipment(w);
        }

        static object PreparePawn(Args a)
        {
            Map map = Util.Map();
            Pawn p = Util.FindColonist(a.ReqStr("pawn"));
            var done = new List<string>();
            if (a.Has("weapon"))
            {
                if (a.Str("weapon").Equals("none", StringComparison.OrdinalIgnoreCase)) { p.equipment?.DestroyAllEquipment(); done.Add("unarmed"); }
                else { ThingDef w = Util.Def<ThingDef>(a.Str("weapon")); if (!w.IsWeapon) throw new ToolException(w.defName + " is not a weapon."); Equip(p, w); done.Add("equipped " + w.defName); }
            }
            if (a.Has("x") || a.Has("z"))
            {
                IntVec3 c = Util.ReadCell(a);
                if (!c.InBounds(map) || !c.Standable(map)) throw new ToolException(Util.Cell(c) + " is not standable.");
                p.jobs?.StopAll();
                p.DeSpawn();
                GenSpawn.Spawn(p, c, map);
                done.Add("moved to " + Util.Cell(c));
            }
            if (a.Has("health_pct"))
            {
                float target = Mathf.Clamp(a.Int("health_pct"), 5, 100) / 100f;
                var parts = p.health.hediffSet.GetNotMissingParts().Where(bp =>
                    bp.def.tags.Contains(BodyPartTagDefOf.MovingLimbCore) || bp.def.tags.Contains(BodyPartTagDefOf.ManipulationLimbCore) ||
                    bp.def.tags.Contains(BodyPartTagDefOf.MovingLimbSegment) || bp.def.tags.Contains(BodyPartTagDefOf.ManipulationLimbSegment)).ToList();
                int guard = 0;
                while (p.health.summaryHealth.SummaryHealthPercent > target && !p.Dead && guard++ < 80 && parts.Count > 0)
                {
                    BodyPartRecord part = parts.RandomElement();
                    if (p.health.hediffSet.PartIsMissing(part)) { parts.Remove(part); continue; }
                    p.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 3f, 0f, -1f, null, part));
                }
                done.Add("health now " + Util.Pct(p.health.summaryHealth.SummaryHealthPercent) + (p.Downed ? " (downed)" : ""));
            }
            if (a.Bool("down") && !p.Downed)
            {
                CallBest(typeof(HealthUtility), null, "DamageUntilDowned", p);
                done.Add(p.Downed ? "downed" : "could not down");
            }
            if (done.Count == 0) throw new ToolException("Nothing to do: pass weapon, health_pct, down or x/z.");
            return p.LabelShort + ": " + string.Join(", ", done);
        }
    }
}
