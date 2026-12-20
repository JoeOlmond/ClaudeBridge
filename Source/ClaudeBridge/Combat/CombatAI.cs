using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    /// <summary>
    /// The combat AI. While a fight is on (raid, manhunters, mech attack, or an assault on an enemy site),
    /// it drafts the colony's fighters and runs them like a careful player would:
    ///  - reads every visible threat (weapon, range, damage, armor penetration, armor, health, speed, intent);
    ///  - weighs our side against theirs (Lanchester: damage rate x staying power) and picks a posture:
    ///    assault, defend, fallback, shelter or withdraw;
    ///  - gives every shooter the best reachable cell (cover from each threat, hit chance on the best target,
    ///    incoming fire, distance from charging melee enemies, group cohesion, travel time) and a focus-fire target;
    ///  - sends melee fighters to intercept whatever is closing on our shooters, or to hold a guard spot in front of them;
    ///  - pulls back the wounded, hides non-combatants, rescues the downed when it is safe, arms the unarmed;
    ///  - ends the engagement once nothing hostile has been seen for 10 seconds and releases the pawns it drafted.
    /// It only uses what a player can see (no fogged enemies) and only player orders (draft, move, attack, rescue, equip).
    /// Runs on the main thread from MainThread.Update; no save data.
    /// </summary>
    public static class CombatAI
    {
        // ------------------------------------------------------------------ settings

        public static string Mode => ClaudeBridgeMod.Settings?.combatMode ?? "auto";
        public static string Aggression => ClaudeBridgeMod.Settings?.combatAggression ?? "balanced";
        static float RiskWeight => Aggression == "cautious" ? 1.6f : Aggression == "aggressive" ? 0.6f : 1f;
        static float AggrRatio => Aggression == "cautious" ? 0.75f : Aggression == "aggressive" ? 1.4f : 1f;
        public static float RetreatHealth => ClaudeBridgeMod.Settings?.combatRetreatHealth ?? 0.45f;

        public static readonly HashSet<int> Excluded = new HashSet<int>();
        public static readonly Dictionary<int, IntVec3> RallyPoints = new Dictionary<int, IntVec3>(); // map uniqueID -> cell

        // ------------------------------------------------------------------ state

        public class PawnPlan
        {
            public Pawn pawn;
            public string role = "";
            public string action = "";
            public string reason = "";
            public Thing target;
            public IntVec3 dest = IntVec3.Invalid;
            public Job issued;
            public int nextThink;
            public int manualUntil = -1;
            public float cellScore;
            public bool draftedByAI;
            public int lastShotTick = -1;    // last round it had a real target
            public bool searching;           // the no-shot watchdog is widening its search
            public int releasedUntil = -1;   // released to eat or for treatment: left alone until then unless an enemy comes close
        }

        public class Engagement
        {
            public Map map;
            public int startTick, lastThreatTick, nextPostureTick;
            public string posture = "defend";
            public string postureWhy = "";
            public string forcedPosture;           // set by combat_engage
            public IntVec3 objective = IntVec3.Invalid;
            public IntVec3 rally = IntVec3.Invalid;
            public float ratio, ourPower, theirPower;
            public float ratioSmooth = -1f;      // exponential average of the ratio, so one shot or one step into cover does not flip the posture
            public int postureSinceTick;
            public float ratioAtPosture = 1f;
            public bool manual;
            public bool watching;
            public bool dry;                     // assessment only (get_combat_status with no engagement)
            public List<Fighter> top = new List<Fighter>(); // most dangerous threats, refreshed each round
            public float avgDanger = 1f;
            public float meleeShare;             // share of the enemy's danger that must close to melee (0..1); high = funnel them
            public double lastMs, maxMs;         // cost of one thinking round, for the performance report
            public int deferred;                 // pawns whose turn was pushed to the next round by the time budget (last round)
            public string slowPart; public double slowPartMs; // costliest single step of the last round (phase or pawn), for tests
            public void Part(string what, double ms) { if (ms > slowPartMs) { slowPartMs = ms; slowPart = what; } }
            public int peakThreats;
            public readonly HashSet<int> seenEnemies = new HashSet<int>();
            public readonly Dictionary<int, PawnPlan> plans = new Dictionary<int, PawnPlan>();
            public readonly List<string> log = new List<string>();
            public List<Fighter> threats = new List<Fighter>();
            public List<Fighter> ours = new List<Fighter>();
            public readonly HashSet<IntVec3> claimed = new HashSet<IntVec3>();
            public readonly List<string> downedOurs = new List<string>();

            public void Note(string s)
            {
                string line = Util.DateString() + " " + s;
                log.Add(line);
                if (log.Count > 60) log.RemoveAt(0);
            }
        }

        public static readonly Dictionary<int, Engagement> Engagements = new Dictionary<int, Engagement>();
        static readonly HashSet<int> manualRequests = new HashSet<int>();
        static int lastTick = -1;
        static Game lastGame;

        // ------------------------------------------------------------------ main loop

        public static void Update()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.Maps == null) return;
            if (Current.Game != lastGame) { Engagements.Clear(); manualRequests.Clear(); lastGame = Current.Game; }
            if (Mode == "off" && Engagements.Count == 0 && manualRequests.Count == 0) return;
            int t = Find.TickManager.TicksGame;
            if (t == lastTick) return;              // paused, or nothing new since the last look
            if (lastTick >= 0 && t - lastTick < 20 && t > lastTick) return;
            lastTick = t;

            foreach (Map map in Find.Maps.ToList())
            {
                try { UpdateMap(map, t); }
                catch (Exception e) { CombatTestRecorder.OnError(e); Log.ErrorOnce("[ClaudeBridge] combat AI failed on map " + map + ": " + e, 0x5C1A0F0 + map.uniqueID); }
            }
            foreach (int id in Engagements.Keys.ToList())
                if (Find.Maps.All(m => m.uniqueID != id)) Engagements.Remove(id);
        }

        static void UpdateMap(Map map, int t)
        {
            if (map.mapPawns.FreeColonistsSpawnedCount == 0) { Engagements.Remove(map.uniqueID); return; }
            Engagements.TryGetValue(map.uniqueID, out Engagement eng);
            if (eng == null && Mode != "auto" && !manualRequests.Contains(map.uniqueID)) return;
            if (eng != null && Mode == "off" && !eng.manual) { End(eng, "combat AI switched off"); return; }

            List<Fighter> threats = ScanThreats(map);
            if (eng == null)
            {
                bool requested = manualRequests.Remove(map.uniqueID);
                if (threats.Count == 0) return;
                eng = Start(map, requested);
            }
            if (threats.Count > 0) eng.lastThreatTick = t;
            else if (eng.objective.IsValid)
            {
                // Objective counts as taken once the group stands on it with nothing hostile in sight.
                IntVec3 c = Centroid(map.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed && eng.plans.ContainsKey(p.thingIDNumber)).Select(p => p.Position));
                if (c.IsValid && c.DistanceTo(eng.objective) <= 12f)
                {
                    eng.Note("Objective " + Util.Cell(eng.objective) + " reached, nothing hostile in sight");
                    eng.objective = IntVec3.Invalid;
                    eng.lastThreatTick = t;
                }
            }
            if (threats.Count == 0 && !eng.objective.IsValid && t - eng.lastThreatTick > 600) { End(eng, "no hostiles seen for 10 seconds"); return; }

            eng.threats = threats;
            foreach (var f in threats) eng.seenEnemies.Add(f.thing.thingIDNumber);
            eng.peakThreats = Math.Max(eng.peakThreats, threats.Count);
            Think(eng, t);
            CombatTestRecorder.OnRound(eng);
        }

        static readonly Dictionary<int, IntVec3> pendingObjective = new Dictionary<int, IntVec3>();

        public static Engagement Start(Map map, bool manual, string posture = null, IntVec3? objective = null)
        {
            var eng = new Engagement { map = map, startTick = Find.TickManager.TicksGame, manual = manual };
            eng.lastThreatTick = eng.startTick;
            if (posture != null && posture != "auto") eng.forcedPosture = posture;
            if (objective.HasValue) eng.objective = objective.Value;
            else if (pendingObjective.TryGetValue(map.uniqueID, out IntVec3 o)) eng.objective = o;
            pendingObjective.Remove(map.uniqueID);
            eng.rally = FindRally(map);
            Engagements[map.uniqueID] = eng;
            eng.Note("Engagement started on " + map.Parent?.LabelCap + (manual ? " (ordered)" : " (automatic)"));
            Announce(eng, "Combat AI engaged", null);
            return eng;
        }

        public static void RequestEngage(Map map, string posture, IntVec3? objective)
        {
            if (Engagements.TryGetValue(map.uniqueID, out Engagement eng))
            {
                eng.manual = true;
                eng.forcedPosture = posture == null || posture == "auto" ? null : posture;
                if (objective.HasValue) eng.objective = objective.Value;
                eng.nextPostureTick = 0;
                return;
            }
            Start(map, true, posture, objective);
        }

        public static string Disengage(Map map, string why)
        {
            if (!Engagements.TryGetValue(map.uniqueID, out Engagement eng)) return "No engagement on this map.";
            return End(eng, why);
        }

        static string End(Engagement eng, string why)
        {
            Engagements.Remove(eng.map.uniqueID);
            int released = 0;
            foreach (PawnPlan pl in eng.plans.Values)
            {
                Pawn p = pl.pawn;
                if (!pl.draftedByAI || p == null || p.Dead || !p.Spawned || p.drafter == null) continue;
                if (p.Drafted) { p.drafter.Drafted = false; released++; }
            }
            int stillHostile = ScanThreats(eng.map).Count;
            int gone = eng.seenEnemies.Count - stillHostile;
            string summary = "Engagement over (" + why + "). Enemies seen: " + eng.seenEnemies.Count + ", no longer fighting: " + Math.Max(0, gone) +
                             ". Our downed: " + (eng.downedOurs.Count == 0 ? "none" : string.Join(", ", eng.downedOurs)) +
                             ". Released " + released + " pawn(s) the AI drafted.";
            eng.Note(summary);
            CombatTestRecorder.OnEnd(eng, summary);
            lastSummary = summary;
            lastLog = eng.log.ToList();
            Announce(eng, "Combat AI: engagement over", summary);
            return summary;
        }

        public static string lastSummary;
        public static List<string> lastLog = new List<string>();

        static void Announce(Engagement eng, string label, string text)
        {
            if (eng.dry) return;
            try { EventLog.AddCustom("CombatAI", label, text ?? (eng.posture + ": " + eng.postureWhy)); } catch { }
            try
            {
                var args = new Dictionary<string, object>();
                IntVec3 c = eng.threats.Count > 0 ? eng.threats[0].pos : eng.rally;
                if (c.IsValid) { args["x"] = c.x; args["z"] = c.z; }
                AiLog.RecordSafe("combat_ai", args, label + (text != null ? ": " + text : ""), false);
            }
            catch { }
        }

        // ------------------------------------------------------------------ threats

        public static List<Fighter> ScanThreats(Map map)
        {
            var seen = new HashSet<Thing>();
            var list = new List<Fighter>();
            void Consider(Thing th)
            {
                if (th == null || !th.Spawned || th.Destroyed || !seen.Add(th)) return;
                if (!Policy.CanSee(map, th.Position)) return;
                if (th is Pawn p)
                {
                    if (p.Dead || p.Downed || p.IsPrisonerOfColony) return;
                    if (!p.HostileTo(Faction.OfPlayer)) return;
                }
                else if (!th.HostileTo(Faction.OfPlayer)) return;
                list.Add(CombatEval.Read(th));
            }
            foreach (IAttackTarget at in map.attackTargetsCache.TargetsHostileToColony.ToList())
            {
                try { if (GenHostility.IsActiveThreatToPlayer(at)) Consider(at.Thing); } catch { }
            }
            // Manhunters and berserkers sometimes reach the cache a moment late.
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                if (p.InAggroMentalState && p.HostileTo(Faction.OfPlayer)) Consider(p);
            return list;
        }

        // ------------------------------------------------------------------ the round

        static void Think(Engagement eng, int t)
        {
            Map map = eng.map;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CombatEval.ClearCache();
            eng.slowPart = null; eng.slowPartMs = 0;
            BuildOurSide(eng);
            eng.Part("build our side", sw.Elapsed.TotalMilliseconds);
            double mark = sw.Elapsed.TotalMilliseconds;
            ScoreDanger(eng);
            eng.Part("score danger", sw.Elapsed.TotalMilliseconds - mark);
            {
                var live = eng.threats.Where(e => !e.fleeing).ToList();
                float tot = live.Sum(e => e.danger);
                eng.meleeShare = tot <= 0f ? 0f : live.Where(e => !e.IsRanged).Sum(e => e.danger) / tot;
            }
            eng.top = eng.threats.OrderByDescending(x => x.danger).Take(10).ToList();
            eng.avgDanger = eng.threats.Count == 0 ? 1f : Mathf.Max(0.1f, eng.threats.Average(e => e.danger));

            if (t >= eng.nextPostureTick)
            {
                mark = sw.Elapsed.TotalMilliseconds;
                ChoosePosture(eng);
                eng.Part("choose posture", sw.Elapsed.TotalMilliseconds - mark);
                eng.nextPostureTick = t + 180;
            }

            eng.claimed.Clear();
            foreach (var f in eng.threats) f.plannedDamage = 0f;
            // Re-seed focus-fire bookkeeping from orders still running.
            foreach (PawnPlan pl in eng.plans.Values)
                if (pl.target != null && !pl.target.Destroyed && pl.pawn != null && pl.pawn.CurJob == pl.issued)
                {
                    var tf = eng.threats.FirstOrDefault(x => x.thing == pl.target);
                    var me = eng.ours.FirstOrDefault(x => x.pawn == pl.pawn);
                    if (tf != null && me != null) tf.plannedDamage += Mathf.Max(CombatEval.RangedDamageRate(me, me.pos, tf, tf.pos, map), CombatEval.MeleeDamageRate(me, tf)) * 3f;
                    if (pl.dest.IsValid) eng.claimed.Add(pl.dest);
                }

            // Downed colonists: note them once.
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                if (p.Downed && !eng.downedOurs.Contains(p.LabelShort)) { eng.downedOurs.Add(p.LabelShort); eng.Note(p.LabelShort + " is down"); }

            if (eng.forcedPosture != null || eng.objective.IsValid) eng.watching = false;
            // Watching: hostiles far off and not besieging (a lone raider wandering at the map edge, a camp not yet moving).
            // Fighters keep working until something comes within 55 cells; above 70 the AI lets its draftees go back to work.
            if (map.IsPlayerHome && eng.forcedPosture == null && !eng.objective.IsValid && eng.threats.Count > 0 && !eng.threats.Any(e => e.sieging))
            {
                var colonyCells = map.mapPawns.FreeColonistsSpawned.Select(p => p.Position).ToList();
                if (eng.rally.IsValid) colonyCells.Add(eng.rally);
                // Fleeing enemies are let go at home, so they don't keep anyone drafted.
                float nearest = eng.threats.Where(e => !e.isTurret && !e.fleeing).Select(e => NearestDist(e.pos, colonyCells)).DefaultIfEmpty(999f).Min();
                bool wasWatching = eng.watching;
                eng.watching = nearest > (wasWatching ? 55f : 70f);
                if (eng.watching)
                {
                    if (!wasWatching) eng.Note("Watching: nearest hostile is " + Mathf.RoundToInt(nearest) + " cells out; colonists keep working until it comes within 55");
                    foreach (PawnPlan pl in eng.plans.Values)
                    {
                        if (pl.draftedByAI && pl.pawn != null && pl.pawn.Spawned && pl.pawn.Drafted && pl.manualUntil < t) { pl.pawn.drafter.Drafted = false; pl.draftedByAI = false; }
                        pl.action = "working (watching)"; pl.reason = "nearest hostile " + Mathf.RoundToInt(nearest) + " cells away";
                        pl.target = null; pl.dest = IntVec3.Invalid;
                    }
                    return;
                }
                if (wasWatching) { eng.Note("Hostile within 55 cells: taking positions"); Announce(eng, "Combat AI: taking positions", "nearest hostile " + Mathf.RoundToInt(nearest) + " cells away"); }
            }

            var groupCentroid = Centroid(eng.ours.Where(o => o.pawn != null && Role(eng, o.pawn) != "retreat").Select(o => o.pos));

            // Pawns that waited longest think first, so the time budget below never starves the same pawn twice.
            var order = eng.ours.OrderBy(o => o.pawn != null && eng.plans.TryGetValue(o.pawn.thingIDNumber, out PawnPlan q) ? q.nextThink : -1).ToList();
            eng.deferred = 0;
            foreach (Fighter me in order)
            {
                Pawn p = me.pawn;
                if (p == null) continue; // turrets fight on their own
                if (!eng.plans.TryGetValue(p.thingIDNumber, out PawnPlan plan))
                    eng.plans[p.thingIDNumber] = plan = new PawnPlan { pawn = p };

                // A player order we did not give puts the pawn in manual control for 20 seconds.
                Job cur = p.CurJob;
                if (cur != null && cur.playerForced && cur != plan.issued && cur.def != JobDefOf.Wait_Combat)
                {
                    if (plan.manualUntil < t) eng.Note(p.LabelShort + ": player order seen, hands off for 20 s");
                    plan.manualUntil = t + 1200;
                    plan.issued = cur;
                }
                if (plan.manualUntil > t) { plan.action = "manual (player order)"; continue; }

                bool urgent = me.pawn.mindState?.meleeThreat != null && plan.role != "melee";
                // A rescue in progress is left to finish (re-thinking it replaced the carry job and the rescue started over).
                if (!urgent && p.CurJobDef == JobDefOf.Rescue && p.CurJob == plan.issued) continue;
                // Released to eat or for treatment: leave them be for a while, or they get drafted back as soon as they
                // step out of the shelter and released again on the next think.
                if (!urgent && t < plan.releasedUntil && !p.Drafted &&
                    NearestDist(p.Position, eng.threats.Where(e => !e.fleeing).Select(e => e.pos)) > 10f) continue;
                if (t < plan.nextThink && !urgent && !TargetGone(plan)) continue;
                // Time budget: a big fight must never stall the game. Over budget, the rest wait one more round
                // (they keep their current orders), except pawns in melee trouble.
                if (!urgent && sw.Elapsed.TotalMilliseconds > ThinkBudgetMs) { eng.deferred++; continue; }
                plan.nextThink = t + 75 + (p.thingIDNumber % 4) * 8;

                string role = Role(eng, p);
                if (role != plan.role) { plan.role = role; }
                double pawnStart = sw.Elapsed.TotalMilliseconds;
                try
                {
                    switch (role)
                    {
                        case "ranged": ThinkRanged(eng, me, plan, groupCentroid); break;
                        case "melee": ThinkMelee(eng, me, plan, groupCentroid); break;
                        case "retreat": ThinkRetreat(eng, me, plan); break;
                        case "support": ThinkSupport(eng, me, plan); break;
                        case "noncombatant": ThinkShelter(eng, me, plan, "non-combatant"); break;
                    }
                }
                catch (Exception e)
                {
                    CombatTestRecorder.OnError(e);
                    Log.ErrorOnce("[ClaudeBridge] combat AI pawn think failed for " + p.LabelShort + ": " + e, 0x5C1A100 + p.thingIDNumber % 1000);
                }
                eng.Part(p.LabelShort + " " + role + (plan.searching ? " (no-shot search)" : "") + ": " + plan.action, sw.Elapsed.TotalMilliseconds - pawnStart);
            }

            // Rescue: one free pawn at a time per downed colonist, only where it is safe.
            mark = sw.Elapsed.TotalMilliseconds;
            if (ClaudeBridgeMod.Settings?.combatRescue ?? true) TryRescues(eng, t);
            eng.Part("rescues", sw.Elapsed.TotalMilliseconds - mark);

            eng.lastMs = sw.Elapsed.TotalMilliseconds;
            if (eng.lastMs > eng.maxMs) eng.maxMs = eng.lastMs;
        }

        /// <summary>Hard limit on scoring cells for one pawn in one think.</summary>
        const double PawnCellBudgetMs = 4.0;

        /// <summary>Soft limit on one thinking round (rounds run about 3 times per game second).</summary>
        const double ThinkBudgetMs = 3.0;

        static bool TargetGone(PawnPlan plan)
        {
            if (plan.target == null) return false;
            if (plan.target.Faction == Faction.OfPlayer) return false; // a rescue, not a kill
            if (plan.target.Destroyed || !plan.target.Spawned) return true;
            return plan.target is Pawn tp && (tp.Downed || tp.Dead);
        }

        // ------------------------------------------------------------------ our side

        static void BuildOurSide(Engagement eng)
        {
            Map map = eng.map;
            eng.ours = new List<Fighter>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p.Faction != Faction.OfPlayer || p.Dead || p.Downed) continue;
                if (!(p.IsColonist || (p.RaceProps.IsMechanoid && p.drafter != null))) continue;
                if (Excluded.Contains(p.thingIDNumber)) continue;
                if (p.InMentalState) continue;
                eng.ours.Add(CombatEval.Read(p));
            }
            // Our turrets count toward the force ratio but take no orders.
            foreach (Building b in map.listerBuildings.allBuildingsColonist)
            {
                if (!(b is Building_TurretGun tg) || !tg.Spawned) continue;
                var pc = tg.GetComp<CompPowerTrader>();
                if (pc != null && !pc.PowerOn) continue;
                eng.ours.Add(CombatEval.Read(tg));
            }
        }

        static string Role(Engagement eng, Pawn p)
        {
            if (p.WorkTagIsDisabled(WorkTags.Violent)) return "noncombatant";
            if (p.RaceProps.Humanlike && !p.DevelopmentalStage.Adult()) return "noncombatant";
            float health = p.health.summaryHealth.SummaryHealthPercent;
            float pain = p.RaceProps.IsFlesh ? p.health.hediffSet.PainTotal : 0f;
            float bleed = p.RaceProps.IsFlesh ? p.health.hediffSet.BleedRateTotal : 0f;
            if (health < RetreatHealth || pain > 0.55f || bleed > 0.45f) return "retreat";
            if (CombatEval.RangedVerb(p) != null) return "ranged";
            if (p.equipment?.Primary != null || p.RaceProps.IsMechanoid || !p.RaceProps.Humanlike) return "melee";
            // Unarmed human: arm up if possible, otherwise brawl only when we clearly win.
            return eng.posture == "assault" && eng.ratio > 3f ? "melee" : "support";
        }

        // ------------------------------------------------------------------ assessment

        static void ScoreDanger(Engagement eng)
        {
            float ourArmor = eng.ours.Count == 0 ? 0.2f : eng.ours.Average(o => o.armorSharp);
            foreach (Fighter e in eng.threats)
            {
                float d = CombatEval.NominalDps(e, ourArmor);
                if (e.fleeing) d *= 0.1f;
                if (e.explosive) d *= 1.3f;
                if (e.sieging) d *= 1.4f;               // mortars punish waiting
                // Closing on us matters more than standing at the map edge.
                float near = NearestDist(e.pos, eng.ours.Where(o => o.pawn != null).Select(o => o.pos));
                d *= Mathf.Lerp(1.5f, 0.8f, Mathf.InverseLerp(4f, 50f, near));
                // Somebody hitting a downed colonist or a shooter in melee goes to the top of the list.
                if (e.pawn?.CurJob?.targetA.Thing is Pawn victim && victim.Faction == Faction.OfPlayer && (victim.Downed || e.pawn.Position.AdjacentTo8Way(victim.Position)))
                    d *= 1.6f;
                e.danger = Mathf.Max(0.05f, d);
            }
        }

        static void ChoosePosture(Engagement eng)
        {
            Map map = eng.map;
            float ourArmor = eng.ours.Count == 0 ? 0.2f : eng.ours.Average(o => o.armorSharp);
            float theirArmor = eng.threats.Count == 0 ? 0.2f : eng.threats.Average(o => o.armorSharp);
            float ourDps = eng.ours.Where(o => o.pawn == null || Role(eng, o.pawn) == "ranged" || Role(eng, o.pawn) == "melee").Sum(o => CombatEval.NominalDps(o, theirArmor));
            float ourHp = eng.ours.Sum(o => o.ehp);
            float theirDps = eng.threats.Where(e => !e.fleeing).Sum(e => CombatEval.NominalDps(e, ourArmor));
            float theirHp = eng.threats.Where(e => !e.fleeing).Sum(e => e.ehp);
            eng.ourPower = ourDps * ourHp;
            eng.theirPower = theirDps * theirHp;
            eng.ratio = eng.theirPower <= 0.01f ? 99f : eng.ourPower / eng.theirPower;
            // Smooth on a log scale (ratios run from 0.05 to 99): a raider stepping out of view or one wound must not
            // swing the whole squad between postures. Big changes still get through within two or three checks.
            float lr = Mathf.Log(Mathf.Clamp(eng.ratio, 0.01f, 99f));
            eng.ratioSmooth = eng.ratioSmooth < 0f ? lr : Mathf.Lerp(eng.ratioSmooth, lr, 0.4f);
            float r = Mathf.Exp(eng.ratioSmooth) * AggrRatio;

            string old = eng.posture, why;
            bool home = map.IsPlayerHome;
            var active = eng.threats.Where(e => !e.fleeing).ToList();
            bool animalsOnly = active.Count > 0 && active.All(e => e.isAnimal);
            bool siege = active.Any(e => e.sieging);
            bool staging = active.Count > 0 && active.All(e => e.staging);
            bool meleeHeavy = active.Count > 0 && active.Count(e => !e.IsRanged) * 2 > active.Count;
            string p;

            if (eng.forcedPosture != null) { p = eng.forcedPosture; why = "ordered by combat_engage"; }
            else if (active.Count == 0 && eng.objective.IsValid) { p = "assault"; why = "no hostiles visible; advancing on the objective"; }
            else if (active.Count == 0) { p = old; why = "only fleeing or no enemies visible"; }
            else if (!home)
            {
                if (r < 0.45f) { p = "withdraw"; why = "badly outmatched away from home (ratio " + eng.ratio.ToString("0.00") + "); pull together and consider leaving the map"; }
                else if (r < 0.9f) { p = "defend"; why = "away from home and not stronger; hold a covered line and let them come"; }
                else { p = "assault"; why = "away from home with the upper hand (ratio " + eng.ratio.ToString("0.00") + ")"; }
            }
            else if (animalsOnly)
            {
                if (r >= 1.4f) { p = "defend"; why = "manhunters we can handle: firing line with melee guards in front"; }
                else { p = "shelter"; why = "manhunters too strong (ratio " + eng.ratio.ToString("0.00") + "): get indoors behind doors, animals cannot open them"; }
            }
            else if (siege)
            {
                p = r >= 0.7f ? "assault" : "defend";
                why = r >= 0.7f ? "siege: mortars win a waiting game, so we attack the camp" : "siege but too strong to storm; hold in cover (consider asking allies for help)";
            }
            else if (staging && r < 3f) { p = "defend"; why = "raiders are gathering; take covered positions and wait for them"; }
            else if (r >= 2.6f) { p = "assault"; why = "we clearly outmatch them (ratio " + eng.ratio.ToString("0.00") + ")"; }
            else if (r >= 0.85f) { p = "defend"; why = "even fight (ratio " + eng.ratio.ToString("0.00") + "): hold cover near the base and let them walk into fire"; }
            else if (r >= 0.4f) { p = "fallback"; why = "they are stronger (ratio " + eng.ratio.ToString("0.00") + "): fall back to the inner rally point, indoors where possible"; }
            else { p = "shelter"; why = "heavily outmatched (ratio " + eng.ratio.ToString("0.00") + "): hide indoors and only shoot what comes through the door"; }

            if (meleeHeavy && p == "assault" && home && eng.forcedPosture == null) { p = "defend"; why += "; mostly melee enemies, so shooters stay put and let them run into fire"; }

            // Dwell: every posture change re-targets every pawn, so pawns ran back and forth under fire when the ratio sat
            // near a threshold. Keep a posture at least 10 s unless the odds moved a lot (x1.8 either way) since it was chosen.
            int now = Find.TickManager.TicksGame;
            if (p != old && eng.forcedPosture == null && active.Count > 0 && eng.log.Count > 1 && now - eng.postureSinceTick < 600)
            {
                float change = eng.ratioAtPosture <= 0f ? 99f : r / eng.ratioAtPosture;
                if (change < 1.8f && change > 1f / 1.8f) { p = old; why = eng.postureWhy; }
            }
            if (p != old || eng.postureSinceTick == 0) { eng.postureSinceTick = now; eng.ratioAtPosture = r; }

            eng.posture = p;
            eng.postureWhy = why;
            if (p != old || eng.log.Count <= 1)
            {
                eng.Note("Posture " + p.ToUpperInvariant() + ": " + why);
                if (p != old) Announce(eng, "Combat AI posture: " + p, why);
            }
        }

        // ------------------------------------------------------------------ shooters

        static void ThinkRanged(Engagement eng, Fighter me, PawnPlan plan, IntVec3 groupCentroid)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            if (eng.posture == "shelter")
            {
                // Hide first; once in place, shoot whatever shows up in the doorway.
                if (IsShelter(map, p.Position) && p.CurJobDef != JobDefOf.Goto && TryShootFromHere(eng, me, plan, false)) return;
                ThinkShelter(eng, me, plan, "sheltering");
                return;
            }

            // Kite: a melee enemy next to us and we are faster -> step back toward friends.
            Fighter clinch = eng.threats.Where(e => !e.IsRanged && e.pawn != null && e.pos.DistanceTo(p.Position) <= 2.5f).OrderBy(e => e.pos.DistanceTo(p.Position)).FirstOrDefault();
            if (clinch != null && me.speed > clinch.speed * 1.15f)
            {
                IntVec3 away = BestCell(eng, me, plan, groupCentroid, 7, kiteFrom: clinch);
                if (away.IsValid && away != p.Position) { Move(eng, plan, away, "kiting away from " + clinch.label + " (faster than it)"); return; }
            }

            int t = Find.TickManager.TicksGame;
            if (plan.lastShotTick < 0) plan.lastShotTick = t;

            // No-shot watchdog: a shooter with enemies close by and nothing to fire at for 3 seconds (and not already
            // walking somewhere) looks further afield, with the rally/cohesion leash relaxed by its weapon's range,
            // and takes any cell that gives a shot.
            bool enemyNear = eng.threats.Any(e => !e.fleeing && e.pos.DistanceTo(p.Position) <= me.range + 20f);
            bool walking = p.CurJobDef == JobDefOf.Goto && p.CurJob == plan.issued;
            bool stuck = enemyNear && !walking && t - plan.lastShotTick > 180;
            if (stuck && !plan.searching)
                eng.Note(p.LabelShort + ": no shot from " + Util.Cell(p.Position) + " for " + ((t - plan.lastShotTick) / 60) + " s, looking for a firing position");
            plan.searching = stuck;

            float radius = stuck ? 18f : eng.posture == "assault" ? 10f : eng.posture == "fallback" ? 8f : 9f;
            float leashBonus = stuck ? me.range : 0f;
            IntVec3 best = BestCell(eng, me, plan, groupCentroid, radius, null, leashBonus);
            if (best.IsValid && best != p.Position)
            {
                // Walking to a cell already: judge the new pick against where we are going, not against the cell we
                // happen to be crossing (that comparison redirected pawns every think and made them zigzag under fire).
                bool goingThere = walking && plan.dest.IsValid && plan.dest != best && plan.dest.Standable(map);
                float here = goingThere
                    ? ScoreCell(eng, me, plan.dest, groupCentroid, plan.dest.DistanceTo(p.Position), null, out _, leashBonus) + 0.25f
                    : ScoreCell(eng, me, p.Position, groupCentroid, 0f, null, out _, leashBonus);
                if (goingThere && plan.cellScore <= here + 0.35f) { plan.action = "moving to " + Util.Cell(plan.dest); return; }
                // Moving costs shooting time: only move for a clear gain.
                // (A fixed margin: scores carry large absolute offsets, e.g. distance to a far objective, so a relative one froze assaults.)
                // A stuck shooter moves for any gain, as long as the new cell has a shot or a view of the approach.
                float margin = stuck ? 0.05f : 0.35f;
                if (plan.cellScore > here + margin)
                {
                    Move(eng, plan, best, (stuck ? "had no shot; " : "") + plan.reason);
                    return;
                }
            }
            if (TryShootFromHere(eng, me, plan, true))
            {
                plan.lastShotTick = t;
                plan.searching = false;
            }
            else
            {
                plan.action = "holding " + Util.Cell(p.Position);
                plan.reason = eng.threats.Count == 0 ? "no target visible"
                    : (stuck ? "no shot and no better cell within 18 steps" : "no clear shot yet (" + ((t - plan.lastShotTick) / 60) + " s)");
            }
        }

        static bool TryShootFromHere(Engagement eng, Fighter me, PawnPlan plan, bool log)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            Fighter best = null;
            float bestVal = 0f, bestRate = 0f;
            foreach (Fighter e in eng.threats)
            {
                float d = e.pos.DistanceTo(p.Position);
                if (map.IsPlayerHome && e.fleeing && d > 12f) continue; // let them run
                if (!CombatEval.CanShoot(me, p.Position, e.pos, map)) continue; // the game's own shot line
                float rate = CombatEval.RangedDamageRate(me, p.Position, e, e.pos, map);
                if (rate <= 0f) continue;
                float left = Mathf.Max(2f, e.ehp - e.plannedDamage);
                // Damage per second against how dangerous it is and how quickly it drops; finishing blows are worth more.
                float val = rate * e.danger / left;
                if (e.plannedDamage > 0f && e.plannedDamage < e.ehp) val *= 1.25f;   // focus fire
                if (e.plannedDamage >= e.ehp * 1.2f) val *= 0.35f;                    // already dead on paper
                if (e.thing == plan.target) val *= 1.3f;                             // switching targets restarts the aim
                if (FriendInLine(eng, p, p.Position, e.pos)) val *= 0.4f;             // don't shoot through our own line
                if (val > bestVal) { bestVal = val; best = e; bestRate = rate; }
            }
            if (best == null) return false;
            best.plannedDamage += bestRate * 3f;
            Pawn tp = best.pawn;
            if (plan.target == best.thing && p.CurJob != null && p.CurJob == plan.issued && p.CurJobDef == JobDefOf.AttackStatic) return true;
            EnsureDrafted(plan);
            Job j = JobMaker.MakeJob(JobDefOf.AttackStatic, best.thing);
            j.playerForced = true;
            if (p.jobs.TryTakeOrderedJob(j))
            {
                plan.issued = j;
                plan.target = best.thing;
                plan.action = "shooting " + best.label;
                plan.reason = "hit " + Mathf.RoundToInt(CombatEval.HitChance(me, p.Position, best.pos, best.bodySize, map) * 100f) + "%, " +
                              bestRate.ToString("0.0") + " dmg/s on a target worth " + best.danger.ToString("0.0") + ", " + Mathf.RoundToInt(best.ehp) + " hp left";
            }
            return true;
        }

        /// <summary>Best reachable cell for a fighter. Scores every cell within `radius` path steps.</summary>
        static IntVec3 BestCell(Engagement eng, Fighter me, PawnPlan plan, IntVec3 groupCentroid, float radius, Fighter kiteFrom, float leashBonus = 0f)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            Dictionary<IntVec3, float> reach = Flood(map, p, p.Position, radius);
            IntVec3 best = IntVec3.Invalid;
            float bestScore = float.MinValue;
            string bestWhy = "";
            // Cost guard: the wide no-shot search scored ~1000 cells x 6 threats of shot-line checks (30 ms for one pawn).
            // A shooter searching for a shot only needs cells within its range of some threat; and scoring stops after
            // a few ms, nearest cells first, keeping the best found so far.
            bool needShot = leashBonus > 0f && me.IsRanged;
            var near = needShot ? eng.top.Take(6).Select(e => e.pos).ToList() : null;
            var cells = reach.OrderBy(kv => kv.Value);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var kv in cells)
            {
                IntVec3 c = kv.Key;
                if (watch.Elapsed.TotalMilliseconds > PawnCellBudgetMs && best.IsValid) break;
                if (needShot && c != p.Position && !near.Any(t => t.DistanceTo(c) <= me.range + 1f)) continue;
                if (c != p.Position && !Usable(eng, p, c)) continue;
                float s = ScoreCell(eng, me, c, groupCentroid, kv.Value, kiteFrom, out string why, leashBonus);
                if (c == p.Position && leashBonus <= 0f) s += 0.3f; // stability (not for a shooter stuck without a shot)
                if (s > bestScore) { bestScore = s; best = c; bestWhy = why; }
            }
            plan.cellScore = bestScore;
            plan.reason = bestWhy;
            return best;
        }

        /// <summary>
        /// How good `c` is for shooter `me`: outgoing expected damage on the best target, minus incoming expected damage
        /// (ranged fire with cover counted, plus melee enemies that can reach the cell soon), plus cover against threats
        /// out of range (so a defensive line faces the right way before they arrive), minus travel, cohesion and posture penalties.
        /// </summary>
        static float ScoreCell(Engagement eng, Fighter me, IntVec3 c, IntVec3 groupCentroid, float travel, Fighter kiteFrom, out string why, float leashBonus = 0f)
        {
            Map map = eng.map;
            float outBest = 0f, outSum = 0f, incoming = 0f, coverScore = 0f, meleeRisk = 0f, watch = 0f;
            Fighter bestT = null;
            float avgDanger = eng.avgDanger;
            // When we get there (plus time to aim), where will each enemy be? A charging raider is not where it is now.
            float arrive = travel / Mathf.Max(1f, me.speed) + 1.5f;
            int considered = 0;
            foreach (Fighter e in eng.top)
            {
                if (++considered > 6) break; // the six most dangerous decide where to stand
                IntVec3 tpos = e.PredictPos(arrive);
                float d = tpos.DistanceTo(c);
                // Real shot lines (range, leaning around corners, walls), both ways.
                bool canHit = me.IsRanged && CombatEval.CanShoot(me, c, tpos, map);
                bool canBeHit = e.IsRanged && CombatEval.CanShoot(e, tpos, c, map);
                bool sees = canHit || canBeHit || (d <= Mathf.Max(me.range, e.range) + 15f && CombatEval.Los(c, tpos, map));

                if (me.IsRanged && !(map.IsPlayerHome && e.fleeing))
                {
                    if (canHit)
                    {
                        float rate = CombatEval.RangedDamageRate(me, c, e, tpos, map) * e.danger / avgDanger;
                        if (rate > outBest) { outBest = rate; bestT = e; }
                        outSum += rate;
                    }
                    else if (sees && d <= me.range + 15f)
                    {
                        // Overwatch: a clear view down the approach; it becomes a shot as they close in.
                        IntVec3 inRange = d > me.range ? (c.ToVector3Shifted() + (tpos - c).ToVector3().normalized * (me.range - 1f)).ToIntVec3() : tpos;
                        watch = Mathf.Max(watch, 0.35f * CombatEval.RangedDamageRate(me, c, e, inRange, map) * e.danger / avgDanger);
                    }
                }
                if (canBeHit)
                    incoming += CombatEval.RangedDamageRate(e, tpos, me, c, map);
                else if (e.IsRanged && d <= e.range + 10f)
                    incoming += 0.15f * e.rangedDps * CombatEval.ArmorMult(me.ArmorVs(e.rangedArmorStat ?? StatDefOf.ArmorRating_Sharp), e.rangedPen) * 0.3f; // they can step into view

                if (e.pawn != null && !e.fleeing && e.meleeDps > 0.5f && (!e.IsRanged || d < 4f))
                {
                    float ttr = d / Mathf.Max(0.5f, e.speed);
                    float soon = Mathf.Clamp01(1f - ttr / 6f);
                    meleeRisk += CombatEval.MeleeDamageRate(e, me) * soon;
                }
                // Cover facing this threat only counts where we can fight from: a solid wall that blocks every shot
                // is concealment, worth little to a shooter (it is what parked pawns where they could not hit anything).
                float cov = CombatEval.Cover(c, tpos, map);
                coverScore += cov * (sees || !me.IsRanged ? 1f : 0.2f) * e.danger / avgDanger;
            }

            float risk = RiskWeight * Mathf.Clamp(40f / Mathf.Max(5f, me.ehp), 0.6f, 2.5f);
            float score = outBest + 0.25f * (outSum - outBest) + (outBest <= 0f ? watch : 0.2f * watch)
                          - risk * incoming
                          - risk * (me.IsRanged ? 1.3f : 0.4f) * meleeRisk
                          + 1.2f * coverScore / Mathf.Max(1, Math.Min(6, eng.top.Count))
                          - 0.04f * travel;

            // Terrain
            if (c.GetDoor(map) != null) score -= 1.5f;          // a pawn in a doorway holds the door open
            TerrainDef terr = c.GetTerrain(map);
            if (terr != null && terr.IsWater) score -= 0.8f;
            if (c.ContainsStaticFire(map)) score -= 50f;

            // Funnel: against a melee-heavy enemy, every open side is another attacker who can reach us at once
            // (only one pawn per cell can strike a target). A corner or corridor cell makes them queue.
            if (eng.meleeShare > 0.3f && !eng.dry)
                score -= (OpenSides(map, c) - 3) * 0.12f * eng.meleeShare * (me.IsRanged ? 1f : 0.5f);

            // Posture
            string pos = eng.posture;
            if (pos == "defend" || pos == "fallback")
            {
                IntVec3 anchor = eng.rally.IsValid ? eng.rally : groupCentroid;
                float leash = (pos == "fallback" ? 9f : 14f) + leashBonus;
                float da = anchor.IsValid ? c.DistanceTo(anchor) : 0f;
                if (da > leash) score -= (da - leash) * 0.35f;
                if (pos == "fallback" && c.Roofed(map) && !(c.GetRoom(map)?.PsychologicallyOutdoors ?? true)) score += 0.8f;
            }
            else if (pos == "assault" || pos == "withdraw")
            {
                IntVec3 goal = eng.threats.Count > 0 ? ThreatCentroid(eng) : eng.objective;
                if (groupCentroid.IsValid)
                {
                    // Cohesion: no lone heroes. In an assault the group's anchor sits a few cells ahead of its centre,
                    // toward the enemy, so the whole group moves forward together instead of pinning itself in place.
                    IntVec3 center = groupCentroid;
                    if (pos == "assault" && goal.IsValid)
                    {
                        Vector3 dir = (goal - groupCentroid).ToVector3();
                        float len = dir.magnitude;
                        if (len > 1f) center = (groupCentroid.ToVector3Shifted() + dir / len * Mathf.Min(6f, len)).ToIntVec3();
                    }
                    float dg = c.DistanceTo(center);
                    float leash = (pos == "withdraw" ? 5f : 7f) + leashBonus * 0.5f;
                    if (dg > leash) score -= (dg - leash) * 0.3f;
                }
                if (goal.IsValid && pos == "assault" && me.IsRanged)
                {
                    // Close to the range where this weapon does its best work, never closer than needed.
                    // With nothing in sight, just walk onto the objective.
                    bool advancing = eng.threats.Count == 0;
                    float ideal = advancing ? 2f : IdealRange(me);
                    float dGoal = c.DistanceTo(goal);
                    // Out of our own range the pull is strong (close the distance); near the ideal range it is gentle.
                    bool far = advancing || dGoal > me.range + 2f;
                    score -= Mathf.Abs(dGoal - ideal) * (far ? 0.15f : 0.06f);
                }
                if (goal.IsValid && pos == "withdraw") score += c.DistanceTo(goal) * 0.05f;
            }
            if (kiteFrom != null) score += Mathf.Min(c.DistanceTo(kiteFrom.pos), 8f) * 0.8f;

            why = bestT != null
                ? "cell " + Util.Cell(c) + ": best shot on " + bestT.label + " (" + outBest.ToString("0.0") + "), incoming " + (incoming + meleeRisk).ToString("0.0") + " dmg/s, cover " + coverScore.ToString("0.0")
                : watch > 0f ? "cell " + Util.Cell(c) + ": overwatch on the enemy's approach (cover " + coverScore.ToString("0.0") + "), incoming " + (incoming + meleeRisk).ToString("0.0") + " dmg/s"
                : "cell " + Util.Cell(c) + ": covered position (cover " + coverScore.ToString("0.0") + "), incoming " + (incoming + meleeRisk).ToString("0.0") + " dmg/s";
            return score;
        }

        static float IdealRange(Fighter me)
        {
            // Range where expected damage per second peaks for this weapon and shooter, sampled.
            float best = me.range * 0.6f, bestV = 0f;
            for (float d = Mathf.Max(3f, me.minRange + 1f); d <= me.range; d += 2f)
            {
                float h = Mathf.Max(Mathf.Pow(me.accuracy, d), 0.0201f);
                try { h *= me.rangedVerb.verbProps.GetHitChanceFactor(me.rangedVerb.EquipmentSource, d); } catch { }
                // Being further away is worth a little in itself (less incoming, more time before melee arrives).
                float v = h * (1f + d * 0.015f);
                if (v > bestV) { bestV = v; best = d; }
            }
            return best;
        }

        // ------------------------------------------------------------------ melee

        /// <summary>Numbers in melee: other melee enemies near the target join in (an animal with its master, a warband),
        /// our other melee fighters near it share the load.</summary>
        static float MeleeOdds(Engagement eng, Fighter target, Fighter me)
        {
            int theirs = eng.threats.Count(x => x.pawn != null && !x.fleeing && x.meleeDps > 0.5f && x.pos.DistanceTo(target.pos) <= 5f);
            int ours = 1 + eng.ours.Count(o => o.pawn != null && o.pawn != me.pawn && !o.IsRanged && o.meleeDps > 0.5f && o.pos.DistanceTo(target.pos) <= 6f);
            return Mathf.Clamp((float)ours / Mathf.Max(1, theirs), 0.25f, 3f);
        }

        static void ThinkMelee(Engagement eng, Fighter me, PawnPlan plan, IntVec3 groupCentroid)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            if (eng.posture == "shelter") { ThinkShelter(eng, me, plan, "sheltering"); return; }

            var shooters = eng.ours.Where(o => o.pawn != null && o.pawn != p && o.IsRanged).ToList();
            float leash = eng.posture == "assault" ? 30f : eng.posture == "fallback" ? 10f : 16f;
            IntVec3 anchor = eng.posture == "assault" ? p.Position : (eng.rally.IsValid ? eng.rally : groupCentroid);

            Fighter best = null;
            float bestVal = 0f, bestWin = 0f;
            foreach (Fighter e in eng.threats)
            {
                if (e.isTurret && eng.posture != "assault") continue;
                if (e.fleeing && map.IsPlayerHome) continue;
                float d = e.pos.DistanceTo(p.Position);
                bool threatensShooter = shooters.Any(s => s.pos.DistanceTo(e.pos) <= 3f);
                if (anchor.IsValid && e.pos.DistanceTo(anchor) > leash && !threatensShooter) continue;
                if (!p.CanReach(e.thing, PathEndMode.Touch, Danger.Deadly)) continue;
                // Expected exchange: our melee damage vs theirs over the time to settle it.
                float myRate = CombatEval.MeleeDamageRate(me, e);
                float theirRate = Mathf.Max(CombatEval.MeleeDamageRate(e, me), e.IsRanged ? e.rangedDps * 0.25f : 0f);
                float win = (myRate / Mathf.Max(1f, e.ehp)) / Mathf.Max(0.01f, theirRate / Mathf.Max(1f, me.ehp));
                // Running across open ground under fire costs.
                float ttr = d / Mathf.Max(0.5f, me.speed);
                float approachFire = eng.threats.Where(x => x.IsRanged && x != e && x.pos.DistanceTo(e.pos) < x.range).Sum(x => x.rangedDps * 0.25f) * ttr * 0.1f;
                float val = e.danger * Mathf.Clamp(win, 0.1f, 4f) / (1f + ttr * 0.4f) - approachFire * RiskWeight;
                if (threatensShooter) val *= 2f;
                if (e.IsRanged && !e.isTurret) val *= 1.3f;   // gunners are weak up close
                if (val > bestVal) { bestVal = val; best = e; bestWin = win * MeleeOdds(eng, e, me); }
            }

            bool rescueCharge = best != null && (shooters.Any(s => s.pos.DistanceTo(best.pos) <= 4f) ||
                                (best.pawn?.CurJob?.targetA.Thing is Pawn victim && victim.Faction == Faction.OfPlayer && victim.Downed));
            // A charge must be a fight we expect to win (our share of the exchange), unless the enemy is on our shooters
            // or a downed colonist. A knife-armed hauler charged a club warrior and his dog and died while the shooters
            // had no shot past her; against melee raiders the doctrine is to hold and let them run into fire.
            bool fair = best != null && bestWin >= (eng.posture == "assault" ? 0.8f : 1.2f);
            bool charge = best != null && (rescueCharge || (fair && (eng.posture == "assault" || best.pos.DistanceTo(p.Position) <= 9f || !best.IsRanged)));
            if (charge && bestVal > 0.2f)
            {
                if (plan.target == best.thing && p.CurJob == plan.issued && p.CurJobDef == JobDefOf.AttackMelee) return;
                EnsureDrafted(plan);
                Job j = JobMaker.MakeJob(JobDefOf.AttackMelee, best.thing);
                j.playerForced = true;
                if (p.jobs.TryTakeOrderedJob(j))
                {
                    plan.issued = j; plan.target = best.thing; plan.dest = IntVec3.Invalid;
                    plan.action = "charging " + best.label;
                    plan.reason = "melee value " + bestVal.ToString("0.0") + (shooters.Any(s => s.pos.DistanceTo(best.pos) <= 4f) ? ", it is on our shooters" : "");
                    eng.Note(p.LabelShort + " charges " + best.label);
                }
                return;
            }

            // Guard: stand between the shooters and the threat, a few cells ahead, in cover.
            IntVec3 shooterC = Centroid(shooters.Select(s => s.pos));
            if (!shooterC.IsValid) shooterC = anchor.IsValid ? anchor : p.Position;
            IntVec3 threatC = ThreatCentroid(eng);
            IntVec3 guard = shooterC;
            if (threatC.IsValid)
            {
                Vector3 dir = (threatC - shooterC).ToVector3();
                if (dir.sqrMagnitude > 0.01f) guard = (shooterC.ToVector3Shifted() + dir.normalized * 3f).ToIntVec3();
            }
            var reach = Flood(map, p, p.Position, 14f);
            IntVec3 bestCell = IntVec3.Invalid; float bs = float.MinValue;
            foreach (var kv in reach)
            {
                IntVec3 c = kv.Key;
                if (c != p.Position && !Usable(eng, p, c)) continue;
                float s = -c.DistanceTo(guard) * 0.5f - kv.Value * 0.03f;
                foreach (Fighter e in eng.threats.Where(x => x.IsRanged).Take(8)) s += CombatEval.Cover(c, e.pos, map) * 0.4f;
                if (c.GetDoor(map) != null) s += eng.threats.All(x => x.isAnimal) ? 1.0f : -0.5f; // block a doorway against animals
                if (c == p.Position) s += 0.4f;
                // Against a melee rush, hold where few of them can reach us at once: a hallway or the mouth of a door.
                if (eng.meleeShare > 0.4f) s += (8 - OpenSides(map, c)) * 0.2f * eng.meleeShare;
                if (s > bs) { bs = s; bestCell = c; }
            }
            if (bestCell.IsValid && bestCell != p.Position && bestCell.DistanceTo(p.Position) > 1.5f)
                Move(eng, plan, bestCell, "guarding the shooters from the " + Dir(shooterC, threatC) + " side");
            else { plan.action = "guarding " + Util.Cell(p.Position); plan.reason = "waiting for something to come close"; EnsureDrafted(plan); }
        }

        // ------------------------------------------------------------------ wounded, unarmed, non-combatants

        static void ThinkRetreat(Engagement eng, Fighter me, PawnPlan plan)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            float nearest = NearestDist(p.Position, eng.threats.Where(e => !e.fleeing).Select(e => e.pos));
            bool seen = eng.threats.Any(e => e.IsRanged && e.pos.DistanceTo(p.Position) <= e.range && CombatEval.Los(e.pos, p.Position, map));
            if (nearest > 22f && !seen)
            {
                // Safe: let the game's own AI take them to a bed and a doctor.
                if (plan.draftedByAI && p.Drafted) { p.drafter.Drafted = false; plan.releasedUntil = Find.TickManager.TicksGame + 1800; eng.Note(p.LabelShort + " is wounded and out of danger: released for treatment"); }
                plan.action = "wounded, released for treatment";
                plan.reason = "health " + Util.Pct(p.health.summaryHealth.SummaryHealthPercent) + "%";
                return;
            }
            var reach = Flood(map, p, p.Position, 25f);
            IntVec3 best = IntVec3.Invalid; float bs = float.MinValue;
            foreach (var kv in reach)
            {
                IntVec3 c = kv.Key;
                if (c != p.Position && !Usable(eng, p, c)) continue;
                float s = Mathf.Min(NearestDist(c, eng.threats.Select(e => e.pos)), 30f) * 0.3f - kv.Value * 0.02f;
                foreach (Fighter e in eng.threats.Where(x => x.IsRanged).Take(8))
                    if (c.DistanceTo(e.pos) <= e.range && CombatEval.Los(c, e.pos, map)) s -= 3f;
                if (c.Roofed(map) && !(c.GetRoom(map)?.PsychologicallyOutdoors ?? true)) s += 2f;
                if (s > bs) { bs = s; best = c; }
            }
            if (best.IsValid && best != p.Position) Move(eng, plan, best, "wounded (health " + Util.Pct(p.health.summaryHealth.SummaryHealthPercent) + "%): pulling back out of the line of fire");
        }

        static void ThinkSupport(Engagement eng, Fighter me, PawnPlan plan)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            // Unarmed: pick up the best weapon lying somewhere safe.
            if (ClaudeBridgeMod.Settings?.combatPickupWeapons ?? true)
            {
                Thing best = null; float bestV = 0f;
                foreach (Thing w in map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon))
                {
                    if (!w.Spawned || w.IsForbidden(p) || w.ParentHolder is Pawn_EquipmentTracker) continue;
                    // Real weapons only: logs and other raw materials count as improvised clubs in the Weapon group.
                    if (w.def.IsStuff || !(w.def.IsRangedWeapon || w.def.IsMeleeWeapon)) continue;
                    if (w.def.equipmentType != EquipmentType.Primary || w.TryGetComp<CompEquippable>() == null) continue;
                    if (!Policy.CanSee(map, w.Position)) continue;
                    float d = w.Position.DistanceTo(p.Position);
                    if (d > 30f) continue;
                    if (NearestDist(w.Position, eng.threats.Where(e => !e.fleeing).Select(e => e.pos)) < 14f) continue;
                    if (!EquipmentUtility.CanEquip(w, p)) continue;
                    if (!p.CanReserveAndReach(w, PathEndMode.ClosestTouch, Danger.Deadly)) continue;
                    float v = (w.def.IsRangedWeapon ? 2f : 1f) * w.MarketValue / (1f + d * 0.1f);
                    if (v > bestV) { bestV = v; best = w; }
                }
                if (best != null)
                {
                    if (p.CurJobDef == JobDefOf.Equip && p.CurJob?.targetA.Thing == best) return;
                    EnsureDrafted(plan);
                    Job j = JobMaker.MakeJob(JobDefOf.Equip, best);
                    j.playerForced = true;
                    if (p.jobs.TryTakeOrderedJob(j))
                    {
                        plan.issued = j; plan.target = null;
                        plan.action = "arming with " + Tools.Clean(best.LabelShort);
                        plan.reason = "unarmed; the weapon is away from the enemy";
                        eng.Note(p.LabelShort + " goes to pick up " + Tools.Clean(best.LabelShort));
                        return;
                    }
                }
            }
            ThinkShelter(eng, me, plan, "unarmed");
        }

        static void ThinkShelter(Engagement eng, Fighter me, PawnPlan plan, string who)
        {
            Map map = eng.map;
            Pawn p = me.pawn;
            if (!(ClaudeBridgeMod.Settings?.combatShelter ?? true) && who == "non-combatant") { plan.action = "left alone"; plan.reason = "sheltering is off"; return; }
            if (p.drafter == null) { plan.action = "cannot be drafted"; return; }
            if (p.RaceProps.Humanlike && !p.DevelopmentalStage.Adult()) { plan.action = "child: left to the game's own AI"; plan.reason = "children are not drafted"; return; }
            bool safeHere = IsShelter(map, p.Position) && NearestDist(p.Position, eng.threats.Select(e => e.pos)) > 12f;
            if (safeHere && p.Position.GetDoor(map) == null)
            {
                // A long shelter (manhunters can circle for hours): a starving drafted pawn is let go to eat.
                float food = p.needs?.food?.CurLevelPercentage ?? 1f;
                if (plan.draftedByAI && p.Drafted && food < 0.2f)
                {
                    p.drafter.Drafted = false;
                    plan.releasedUntil = Find.TickManager.TicksGame + 1800;
                    plan.action = "released to eat"; plan.reason = "food " + Util.Pct(food) + "% while sheltering";
                    eng.Note(p.LabelShort + " is starving in shelter: released to eat");
                    return;
                }
                if (who == "non-combatant" && !p.Drafted) { plan.action = "already indoors"; plan.reason = "safe room, leaving them be"; return; }
                plan.action = "sheltering at " + Util.Cell(p.Position); plan.reason = who + ": indoors, away from the enemy";
                return;
            }
            var reach = Flood(map, p, p.Position, 40f);
            IntVec3 best = IntVec3.Invalid; float bs = float.MinValue;
            foreach (var kv in reach)
            {
                IntVec3 c = kv.Key;
                if (c != p.Position && !Usable(eng, p, c)) continue;
                if (c.GetDoor(map) != null) continue;
                float s = (IsShelter(map, c) ? 10f : 0f) + Mathf.Min(NearestDist(c, eng.threats.Select(e => e.pos)), 30f) * 0.2f - kv.Value * 0.05f;
                // Shooters sheltering still want to see the door they are guarding.
                if (me.IsRanged && who == "sheltering") foreach (Fighter e in eng.threats.Take(5)) if (c.DistanceTo(e.pos) <= me.range && CombatEval.Los(c, e.pos, map)) s += 0.5f;
                if (s > bs) { bs = s; best = c; }
            }
            if (best.IsValid && best != p.Position) Move(eng, plan, best, who + ": taking shelter " + (IsShelter(map, best) ? "indoors" : "away from the enemy"));
        }

        static bool IsShelter(Map map, IntVec3 c)
        {
            if (!c.Roofed(map)) return false;
            Room r = c.GetRoom(map);
            return r != null && !r.PsychologicallyOutdoors && !r.IsDoorway;
        }

        static void TryRescues(Engagement eng, int t)
        {
            Map map = eng.map;
            foreach (Pawn downed in map.mapPawns.AllPawnsSpawned.Where(x => x.Downed && !x.Dead && (x.IsColonist || x.IsColonyMech)).ToList())
            {
                if (downed.InBed() || downed.ParentHolder is Pawn_CarryTracker) continue;
                if (eng.plans.Values.Any(pl => pl.target == downed && pl.pawn?.CurJob == pl.issued)) continue;
                if (map.mapPawns.FreeColonistsSpawned.Any(r => r.CurJobDef == JobDefOf.Rescue && r.CurJob.targetA.Thing == downed)) continue;
                float danger = NearestDist(downed.Position, eng.threats.Where(e => !e.fleeing).Select(e => e.pos));
                bool exposed = eng.threats.Any(e => e.IsRanged && e.pos.DistanceTo(downed.Position) <= e.range && CombatEval.Los(e.pos, downed.Position, map));
                if (danger < 12f || (exposed && eng.posture != "assault")) continue;
                // Prefer support pawns, then the shooter with the least to do.
                PawnPlan pick = null; float pickD = 999f;
                foreach (PawnPlan pl in eng.plans.Values)
                {
                    Pawn r = pl.pawn;
                    if (r == null || r.Downed || r.Dead || !r.Spawned || r.Map != map || pl.manualUntil > t) continue;
                    if (pl.role == "retreat" || pl.role == "melee" && pl.target != null) continue;
                    if (r.RaceProps.Humanlike && !r.DevelopmentalStage.Adult()) continue;
                    if (!r.CanReserveAndReach(downed, PathEndMode.OnCell, Danger.Deadly)) continue;
                    float d = r.Position.DistanceTo(downed.Position) + (pl.role == "support" || pl.role == "noncombatant" ? 0f : 15f);
                    if (pl.role == "ranged" && pl.target != null) d += 10f;
                    if (d < pickD) { pickD = d; pick = pl; }
                }
                if (pick == null) continue;
                Building_Bed bed = null;
                try { bed = RestUtility.FindBedFor(downed, pick.pawn, false); } catch { }
                if (bed == null) continue;
                Job j = JobMaker.MakeJob(JobDefOf.Rescue, downed, bed);
                j.count = 1;
                j.playerForced = true;
                if (pick.pawn.jobs.TryTakeOrderedJob(j))
                {
                    pick.issued = j; pick.target = downed; pick.nextThink = t + 600;
                    pick.action = "rescuing " + downed.LabelShort;
                    pick.reason = "nearest enemy " + Mathf.RoundToInt(danger) + " cells away, carrying to " + Tools.Clean(bed.LabelShort);
                    eng.Note(pick.pawn.LabelShort + " rescues " + downed.LabelShort);
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static void EnsureDrafted(PawnPlan plan)
        {
            Pawn p = plan.pawn;
            if (p.drafter == null || p.Drafted) return;
            try
            {
                p.drafter.Drafted = true;
                plan.draftedByAI = true;
            }
            catch { }
            if (p.drafter.Drafted) p.drafter.FireAtWill = true;
        }

        static void Move(Engagement eng, PawnPlan plan, IntVec3 c, string why)
        {
            Pawn p = plan.pawn;
            if (plan.dest == c && p.CurJob == plan.issued && p.CurJobDef == JobDefOf.Goto) return;
            if (!p.CanReach(c, PathEndMode.OnCell, Danger.Deadly)) return;
            EnsureDrafted(plan);
            if (!p.Drafted) return;
            Job j = JobMaker.MakeJob(JobDefOf.Goto, c);
            j.playerForced = true;
            if (p.jobs.TryTakeOrderedJob(j))
            {
                plan.issued = j; plan.dest = c; plan.target = null;
                plan.action = "moving to " + Util.Cell(c);
                plan.reason = why;
                eng.claimed.Add(c);
            }
        }

        static bool Usable(Engagement eng, Pawn p, IntVec3 c)
        {
            Map map = eng.map;
            if (eng.claimed.Contains(c)) return false;
            if (!c.Standable(map)) return false;
            if (!Policy.CanSee(map, c)) return false;
            try { if (!map.pawnDestinationReservationManager.CanReserve(c, p, true)) return false; } catch { }
            if (c.GetFirstPawn(map) is Pawn other && other != p) return false;
            return true;
        }

        /// <summary>Path distance (in cells, diagonal 1.41) to every walkable cell within maxCost, respecting doors this pawn can pass.</summary>
        static Dictionary<IntVec3, float> Flood(Map map, Pawn p, IntVec3 start, float maxCost)
        {
            var dist = new Dictionary<IntVec3, float> { [start] = 0f };
            var heap = new MinHeap();
            heap.Push(start, 0f);
            int guard = 0;
            while (heap.Count > 0 && guard++ < 8000)
            {
                IntVec3 cur = heap.Pop(out float bd);
                if (dist.TryGetValue(cur, out float known) && bd > known + 0.0001f) continue; // stale entry
                for (int k = 0; k < 8; k++)
                {
                    IntVec3 n = cur + GenAdj.AdjacentCells[k];
                    if (!n.InBounds(map) || !n.Walkable(map)) continue;
                    Building_Door door = n.GetDoor(map);
                    if (door != null && !door.CanPhysicallyPass(p)) continue;
                    bool diag = k >= 4;
                    if (diag)
                    {
                        // No cutting corners past walls.
                        IntVec3 a = new IntVec3(n.x, 0, cur.z), b = new IntVec3(cur.x, 0, n.z);
                        if (!a.Walkable(map) || !b.Walkable(map)) continue;
                    }
                    float nd = bd + (diag ? 1.41f : 1f) + (n.GetTerrain(map)?.pathCost ?? 0) * 0.02f;
                    if (nd > maxCost) continue;
                    if (dist.TryGetValue(n, out float old) && old <= nd) continue;
                    dist[n] = nd;
                    heap.Push(n, nd);
                }
            }
            return dist;
        }

        /// <summary>Binary min-heap keyed by path cost (the old flood did a linear scan of the open list for every cell).</summary>
        sealed class MinHeap
        {
            readonly List<IntVec3> items = new List<IntVec3>();
            readonly List<float> keys = new List<float>();
            public int Count => items.Count;

            public void Push(IntVec3 c, float key)
            {
                items.Add(c); keys.Add(key);
                int i = items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (keys[parent] <= keys[i]) break;
                    Swap(i, parent); i = parent;
                }
            }

            public IntVec3 Pop(out float key)
            {
                key = keys[0];
                IntVec3 top = items[0];
                int last = items.Count - 1;
                items[0] = items[last]; keys[0] = keys[last];
                items.RemoveAt(last); keys.RemoveAt(last);
                int n = items.Count, i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < n && keys[l] < keys[m]) m = l;
                    if (r < n && keys[r] < keys[m]) m = r;
                    if (m == i) break;
                    Swap(i, m); i = m;
                }
                return top;
            }

            void Swap(int a, int b)
            {
                IntVec3 c = items[a]; items[a] = items[b]; items[b] = c;
                float k = keys[a]; keys[a] = keys[b]; keys[b] = k;
            }
        }

        /// <summary>How many of the 8 neighbours a pawn could walk into (or be attacked from). Low = corridor, doorway or corner.</summary>
        static int OpenSides(Map map, IntVec3 c)
        {
            int n = 0;
            for (int k = 0; k < 8; k++)
            {
                IntVec3 a = c + GenAdj.AdjacentCells[k];
                if (a.InBounds(map) && a.Walkable(map)) n++;
            }
            return n;
        }

        /// <summary>True if one of our pawns stands on or right beside the firing line, closer than the target.</summary>
        static bool FriendInLine(Engagement eng, Pawn shooter, IntVec3 from, IntVec3 to)
        {
            // Only misses can hit an ally, and the game lets a shooter fire safely over allies within 5 cells of itself
            // (RimWorld wiki, Combat). So only a friend farther along the line than that is a real risk.
            float len = from.DistanceTo(to);
            if (len <= 6f) return false;
            Vector3 a = from.ToVector3Shifted(), dir = (to.ToVector3Shifted() - a) / len;
            foreach (Fighter o in eng.ours)
            {
                if (o.pawn == null || o.pawn == shooter) continue;
                Vector3 v = o.pos.ToVector3Shifted() - a;
                float along = Vector3.Dot(v, dir);
                if (along <= 5f || along > len - 1f) continue;
                float off = (v - dir * along).magnitude;
                if (off < 0.9f) return true;
            }
            return false;
        }

        static float NearestDist(IntVec3 c, IEnumerable<IntVec3> others)
        {
            float best = 999f;
            foreach (IntVec3 o in others) { float d = o.DistanceTo(c); if (d < best) best = d; }
            return best;
        }

        static IntVec3 Centroid(IEnumerable<IntVec3> cells)
        {
            int n = 0; long x = 0, z = 0;
            foreach (IntVec3 c in cells) { x += c.x; z += c.z; n++; }
            return n == 0 ? IntVec3.Invalid : new IntVec3((int)(x / n), 0, (int)(z / n));
        }

        static IntVec3 ThreatCentroid(Engagement eng)
        {
            var act = eng.threats.Where(e => !e.fleeing).ToList();
            if (act.Count == 0) act = eng.threats;
            if (act.Count == 0) return eng.objective;
            // Weighted by danger so a single scout does not drag the line.
            float w = 0f, x = 0f, z = 0f;
            foreach (var e in act) { w += e.danger; x += e.pos.x * e.danger; z += e.pos.z * e.danger; }
            return w <= 0f ? act[0].pos : new IntVec3(Mathf.RoundToInt(x / w), 0, Mathf.RoundToInt(z / w));
        }

        static string Dir(IntVec3 from, IntVec3 to)
        {
            if (!from.IsValid || !to.IsValid) return "threat";
            int dx = to.x - from.x, dz = to.z - from.z;
            string ns = dz > Math.Abs(dx) / 2 ? "north" : dz < -Math.Abs(dx) / 2 ? "south" : "";
            string ew = dx > Math.Abs(dz) / 2 ? "east" : dx < -Math.Abs(dz) / 2 ? "west" : "";
            return (ns + ew) == "" ? "threat" : ns + ew;
        }

        /// <summary>Rally point: set by the player, else the middle of the home area snapped to a standable roofed cell.</summary>
        public static IntVec3 FindRally(Map map)
        {
            if (RallyPoints.TryGetValue(map.uniqueID, out IntVec3 r) && r.InBounds(map)) return r;
            IntVec3 c = IntVec3.Invalid;
            if (map.IsPlayerHome)
                c = Centroid(map.areaManager.Home.ActiveCells);
            if (!c.IsValid) c = Centroid(map.mapPawns.FreeColonistsSpawned.Select(p => p.Position));
            if (!c.IsValid) return IntVec3.Invalid;
            IntVec3 found;
            if (CellFinder.TryFindRandomCellNear(c, map, 8, x => x.Standable(map) && x.Roofed(map), out found)) return found;
            if (CellFinder.TryFindRandomCellNear(c, map, 12, x => x.Standable(map), out found)) return found;
            return c;
        }

        public static void SetPendingObjective(Map map, IntVec3 c) { pendingObjective[map.uniqueID] = c; manualRequests.Add(map.uniqueID); }

        // ------------------------------------------------------------------ reporting

        public static Dictionary<string, object> Report(Map map, bool detail)
        {
            var d = new Dictionary<string, object>
            {
                { "mode", Mode }, { "aggression", Aggression }, { "retreat_health_pct", Util.Pct(RetreatHealth) },
                { "rescue_downed", ClaudeBridgeMod.Settings?.combatRescue ?? true },
                { "shelter_noncombatants", ClaudeBridgeMod.Settings?.combatShelter ?? true },
                { "pickup_weapons", ClaudeBridgeMod.Settings?.combatPickupWeapons ?? true },
            };
            if (Excluded.Count > 0) d["excluded_pawns"] = Excluded.ToList();
            Engagements.TryGetValue(map.uniqueID, out Engagement eng);
            Engagement view = eng;
            if (view == null)
            {
                // Dry run: assess without giving orders.
                view = new Engagement { map = map, threats = ScanThreats(map), rally = FindRally(map), dry = true };
                BuildOurSide(view);
                ScoreDanger(view);
                if (view.threats.Count > 0) ChoosePosture(view);
                d["engaged"] = false;
                d["note"] = view.threats.Count == 0
                    ? "No visible hostiles on this map."
                    : (Mode == "auto" ? "Hostiles visible; the AI engages on the next unpaused tick." : "Hostiles visible. Mode is " + Mode + ": call combat_engage to fight them.");
            }
            else
            {
                d["engaged"] = true;
                d["since"] = ((Find.TickManager.TicksGame - eng.startTick) / 60f).ToString("0") + " s";
                d["ordered"] = eng.manual;
                if (eng.watching) d["watching"] = "hostiles are far off; colonists keep working until one comes within 55 cells";
                if (eng.objective.IsValid) d["objective"] = Util.Cell(eng.objective);
                d["perf"] = new Dictionary<string, object>
                {
                    { "round_ms", Math.Round(eng.lastMs, 2) }, { "worst_round_ms", Math.Round(eng.maxMs, 2) },
                    { "pawns_deferred_last_round", eng.deferred }, { "budget_ms", ThinkBudgetMs },
                    { "shot_checks_cached", CombatEval.cacheHits }, { "shot_checks_run", CombatEval.cacheMisses },
                    { "melee_share", Math.Round(eng.meleeShare, 2) },
                };
            }
            d["map"] = map.Parent?.LabelCap.ToString();
            d["posture"] = view.posture;
            d["why"] = view.postureWhy;
            d["force_ratio"] = Math.Round(view.ratio, 2);
            d["our_power"] = Math.Round(view.ourPower, 0);
            d["their_power"] = Math.Round(view.theirPower, 0);
            if (view.rally.IsValid) d["rally_point"] = Util.Cell(view.rally);

            d["threats"] = view.threats.OrderByDescending(e => e.danger).Take(detail ? 40 : 12).Select(e =>
            {
                var r = new Dictionary<string, object>
                {
                    { "id", e.thing.thingIDNumber }, { "label", e.label }, { "pos", Util.Cell(e.pos) },
                    { "danger", Math.Round(e.danger, 1) }, { "hp", Mathf.RoundToInt(e.ehp) },
                    { "armor_sharp_pct", Util.Pct(e.armorSharp) },
                };
                if (e.IsRanged) { r["weapon_range"] = Math.Round(e.range, 1); r["ranged_dps"] = Math.Round(e.rangedDps, 1); r["pen_pct"] = Util.Pct(e.rangedPen); }
                r["melee_dps"] = Math.Round(e.meleeDps, 1);
                if (e.pawn != null) r["speed"] = Math.Round(e.speed, 1);
                var tags = new List<string>();
                if (e.isAnimal) tags.Add("animal"); if (e.isMech) tags.Add("mech"); if (e.isTurret) tags.Add("turret");
                if (e.fleeing) tags.Add("fleeing"); if (e.sieging) tags.Add("siege"); if (e.staging) tags.Add("gathering"); if (e.explosive) tags.Add("explosive");
                if (tags.Count > 0) r["tags"] = string.Join(",", tags);
                return (object)r;
            }).ToList();
            if (view.threats.Count > (detail ? 40 : 12)) d["threats_more"] = view.threats.Count - (detail ? 40 : 12);

            d["our_side"] = view.ours.Select(o =>
            {
                var r = new Dictionary<string, object> { { "label", o.label }, { "pos", Util.Cell(o.pos) } };
                if (o.pawn != null) r["role"] = Role(view, o.pawn);
                else r["role"] = "turret";
                r["hp"] = Mathf.RoundToInt(o.ehp);
                r["armor_sharp_pct"] = Util.Pct(o.armorSharp);
                if (o.IsRanged) { r["weapon_range"] = Math.Round(o.range, 1); r["ranged_dps"] = Math.Round(o.rangedDps, 1); }
                r["melee_dps"] = Math.Round(o.meleeDps, 1);
                if (eng != null && o.pawn != null && eng.plans.TryGetValue(o.pawn.thingIDNumber, out PawnPlan pl))
                {
                    r["doing"] = pl.action;
                    if (!string.IsNullOrEmpty(pl.reason)) r["why"] = pl.reason;
                }
                return (object)r;
            }).ToList();

            if (eng != null) d["log"] = eng.log.Skip(Math.Max(0, eng.log.Count - (detail ? 40 : 12))).ToList();
            else if (lastSummary != null) { d["last_engagement"] = lastSummary; if (detail) d["last_log"] = lastLog; }
            return d;
        }
    }
}
