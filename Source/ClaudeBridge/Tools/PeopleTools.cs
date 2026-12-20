using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace ClaudeBridge
{
    /// <summary>
    /// Combat awareness and squad control, inventories, prisoners and slaves, colony animals and training,
    /// and the game's own log (errors from mods or from the bridge).
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> PeopleTools()
        {
            // ------------------------------------------------------------- combat

            yield return new Tool
            {
                Name = "get_threats",
                Description = "Combat picture: visible hostile pawns (position, faction, weapon, health, downed, what their group is doing, distance to the " +
                              "nearest colonist), fires, and each colonist's fighting state (drafted, weapon, shooting/melee skill, health, fire at will). " +
                              "Fogged enemies are hidden in player mode.",
                InputSchema = Schema.Of(),
                Handler = a => Threats()
            };

            yield return new Tool
            {
                Name = "squad_move",
                Description = "Draft several colonists (comma-separated) and move them to standable cells around x,z, spread out so they do not stack. " +
                              "Use for taking positions behind cover; follow with give_order / use_gizmo for attacks.",
                InputSchema = Schema.Of(
                    Schema.Str("pawns", "Comma-separated colonist names", true),
                    Schema.Int("x", "Centre x", true), Schema.Int("z", "Centre z", true)),
                Handler = SquadMove
            };

            yield return new Tool
            {
                Name = "set_fire_at_will",
                Description = "Turn a drafted colonist's 'fire at will' on or off (off = only shoot when ordered).",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id", true), Schema.Bool("on", "true = fire at will", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    if (p.drafter == null) throw new ToolException(p.LabelShort + " cannot be drafted");
                    p.drafter.FireAtWill = a.Bool("on");
                    return p.LabelShort + ": fire at will " + (p.drafter.FireAtWill ? "on" : "off") + (p.Drafted ? "" : " (applies when drafted)");
                }
            };

            yield return new Tool
            {
                Name = "get_inventory",
                Description = "What a pawn carries: equipped weapon(s), worn apparel with quality and condition, and inventory items (pawn name or thing_id).",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Any pawn id")),
                Handler = a =>
                {
                    Pawn p = PawnArg(a, anyPawn: true);
                    var inv = new Dictionary<string, object>
                    {
                        { "pawn", Clean(p.LabelShort) + " (" + p.thingIDNumber + ")" },
                        { "equipment", p.equipment?.AllEquipmentListForReading.Select(ItemText).ToList() },
                        { "apparel", p.apparel?.WornApparel.Select(x => ItemText(x)).ToList() },
                        { "inventory", p.inventory?.innerContainer.Select(ItemText).ToList() },
                        { "carrying", p.carryTracker?.CarriedThing != null ? ItemText(p.carryTracker.CarriedThing) : null }
                    };
                    var notes = ItemNotes.For(((IEnumerable<Thing>)p.equipment?.AllEquipmentListForReading ?? new List<Thing>())
                        .Concat((IEnumerable<Thing>)p.apparel?.WornApparel ?? new List<Thing>())
                        .Concat((IEnumerable<Thing>)p.inventory?.innerContainer ?? new List<Thing>())
                        .Concat(new[] { p.carryTracker?.CarriedThing }));
                    if (notes != null) inv["item_notes"] = notes;
                    return inv;
                }
            };

            // ------------------------------------------------------------- prisoners & slaves

            yield return new Tool
            {
                Name = "list_prisoners",
                Description = "Prisoners and slaves of the colony: id, position, faction, resistance, will, recruitable, current interactions, health, and " +
                              "the interaction modes available (for set_prisoner_interaction).",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Map map = Util.Map();
                    var list = map.mapPawns.PrisonersOfColonySpawned.Concat(map.mapPawns.SlavesOfColonySpawned).Distinct()
                        .Select(p => DescribePrisoner(p)).ToList();
                    return new Dictionary<string, object>
                    {
                        { "prisoners", list },
                        { "interaction_modes", PrisonerModes().Select(m => m.defName + (m.isNonExclusiveInteraction ? " (can combine)" : "")).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "set_prisoner_interaction",
                Description = "Set what wardens do with a prisoner (thing_id): mode = PrisonerInteractionModeDef defName from list_prisoners, e.g. " +
                              "AttemptRecruit, ReduceResistance, Enslave, Convert, Release, Execution, NoInteraction. Modes marked 'can combine' are " +
                              "toggled with enabled=true/false; the others replace the current main mode.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Prisoner id"), Schema.Str("prisoner", "Prisoner name (instead of thing_id)"), Schema.Str("mode", "Interaction mode defName", true),
                    Schema.Bool("enabled", "For combinable modes (default true)")),
                Handler = SetPrisonerInteraction
            };

            // ------------------------------------------------------------- animals

            yield return new Tool
            {
                Name = "list_animals",
                Description = "Colony animals: id, kind, position, master, follow settings, allowed area, training (learned / wanted / available), health, pregnancy and bonds.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Map map = Util.Map();
                    return map.mapPawns.SpawnedColonyAnimals.Select(DescribeAnimal).ToList();
                }
            };

            yield return new Tool
            {
                Name = "set_animal",
                Description = "Change a colony animal (thing_id): master (colonist name or 'none'), follow_drafted, follow_fieldwork, allowed_area " +
                              "(label or 'unrestricted'), and training: train = TrainableDef defName (Obedience, Release, Rescue, Haul...) with wanted=true/false.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Animal id", true),
                    Schema.Str("master", "Colonist name, or 'none'"),
                    Schema.Bool("follow_drafted", "Follow master when drafted"), Schema.Bool("follow_fieldwork", "Follow master at field work"),
                    Schema.Str("allowed_area", "Area label or 'unrestricted'"),
                    Schema.Str("train", "TrainableDef defName"), Schema.Bool("wanted", "Train it (true) or stop (false)")),
                Handler = SetAnimal
            };

            // ------------------------------------------------------------- log

            yield return new Tool
            {
                Name = "get_log",
                AdminOnly = true,
                Description = "The game's debug log (what the dev log window shows): errors and warnings from the game, mods or the bridge. " +
                              "level: errors (default), warnings (errors + warnings) or all. contains = text filter. last = how many (default 20).",
                InputSchema = Schema.Of(
                    Schema.Enum("level", "Minimum level", false, "errors", "warnings", "all"),
                    Schema.Str("contains", "Only messages containing this text"),
                    Schema.Int("last", "Number of messages (default 20, max 100)")),
                RunsOnMainThread = true,
                Handler = a =>
                {
                    string level = a.Str("level", "errors");
                    string q = a.Str("contains");
                    int last = Math.Max(1, Math.Min(100, a.Int("last", 20)));
                    var msgs = Log.Messages.Where(m =>
                        (level == "all" || m.type == LogMessageType.Error || (level == "warnings" && m.type == LogMessageType.Warning)) &&
                        (string.IsNullOrEmpty(q) || (m.text ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                    return new Dictionary<string, object>
                    {
                        { "matching", msgs.Count },
                        { "messages", msgs.Skip(Math.Max(0, msgs.Count - last)).Select(m =>
                        {
                            string text = m.text ?? "";
                            var d = new Dictionary<string, object> { { "type", m.type.ToString() }, { "text", text.Length > 700 ? text.Substring(0, 700) + "..." : text } };
                            if (m.repeats > 1) d["repeats"] = m.repeats;
                            if (m.type == LogMessageType.Error)
                            {
                                try
                                {
                                    var lines = (m.StackTrace ?? "").Split('\n').Where(l => l.Trim().Length > 0).Take(6).Select(l => l.Trim()).ToList();
                                    if (lines.Count > 0) d["stack"] = lines;
                                }
                                catch { }
                            }
                            return (object)d;
                        }).ToList() }
                    };
                }
            };
        }

        // =================================================================== helpers

        static string ItemText(Thing t)
        {
            if (t == null) return null;
            string s = Clean(t.LabelCap) + " (" + t.thingIDNumber + ")";
            try { if (t.def.useHitPoints) s += " " + Util.Pct((float)t.HitPoints / t.MaxHitPoints) + "% hp"; } catch { }
            return s;
        }

        static object Threats()
        {
            Map map = Util.Map();
            var colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            var hostiles = new List<object>();
            foreach (Thing th in map.listerThings.ThingsInGroup(ThingRequestGroup.Pawn))
            {
                if (!(th is Pawn p) || p.Dead || !p.Spawned) continue;
                if (!GenHostility.HostileTo(p, Faction.OfPlayer)) continue;
                if (!Policy.CanSee(map, p.Position)) continue;
                int dist = colonists.Count == 0 ? -1 : (int)colonists.Min(c => c.Position.DistanceTo(p.Position));
                var d = new Dictionary<string, object>
                {
                    { "id", p.thingIDNumber }, { "name", Clean(p.LabelShort) }, { "kind", p.def.defName }, { "pos", Util.Cell(p.Position) },
                    { "faction", p.Faction?.Name ?? (p.RaceProps.Animal ? "wild animal" : "none") },
                    { "weapon", p.equipment?.Primary?.def.defName }, { "health_pct", Util.Pct(p.health.summaryHealth.SummaryHealthPercent) },
                    { "downed", p.Downed }, { "nearest_colonist_dist", dist }
                };
                try { var lord = p.GetLord(); if (lord?.LordJob != null) d["group_doing"] = lord.LordJob.GetType().Name.Replace("LordJob_", ""); } catch { }
                if (p.InMentalState) d["mental_state"] = p.MentalStateDef?.defName;
                hostiles.Add(d);
            }
            var fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire).Where(f => Policy.CanSee(map, f.Position)).ToList();
            var squad = colonists.Select(c => new Dictionary<string, object>
            {
                { "name", c.LabelShort }, { "pos", Util.Cell(c.Position) }, { "drafted", c.Drafted },
                { "fire_at_will", c.drafter?.FireAtWill }, { "weapon", c.equipment?.Primary?.def.defName },
                { "shooting", c.skills?.GetSkill(SkillDefOf.Shooting)?.TotallyDisabled == true ? "disabled" : (object)c.skills?.GetSkill(SkillDefOf.Shooting)?.Level },
                { "melee", c.skills?.GetSkill(SkillDefOf.Melee)?.Level },
                { "health_pct", Util.Pct(c.health.summaryHealth.SummaryHealthPercent) }, { "downed", c.Downed },
                { "violence_disabled", c.WorkTagIsDisabled(WorkTags.Violent) }
            }).ToList();
            return new Dictionary<string, object>
            {
                { "hostiles", hostiles }, { "hostile_count", hostiles.Count },
                { "fires", fires.Count }, { "fire_cells", fires.Take(20).Select(f => Util.Cell(f.Position)).ToList() },
                { "colonists", squad }
            };
        }

        static object SquadMove(Args a)
        {
            Map map = Util.Map();
            var pawns = a.ReqStr("pawns").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Select(Util.FindColonist).Distinct().ToList();
            IntVec3 centre = Util.ReadCell(a);
            if (!Policy.CanSee(map, centre)) throw new ToolException("That cell is under the fog of war.");
            var taken = new HashSet<IntVec3>();
            var done = new List<string>();
            foreach (Pawn p in pawns)
            {
                if (p.drafter == null) { done.Add(p.LabelShort + ": cannot be drafted"); continue; }
                IntVec3 spot = IntVec3.Invalid;
                foreach (IntVec3 c in GenRadial.RadialCellsAround(centre, 6f, true))
                {
                    if (!c.InBounds(map) || taken.Contains(c) || !c.Standable(map) || !Policy.CanSee(map, c)) continue;
                    if (!p.CanReach(c, PathEndMode.OnCell, Danger.Deadly)) continue;
                    spot = c; break;
                }
                if (!spot.IsValid) { done.Add(p.LabelShort + ": no reachable standable cell near " + Util.Cell(centre)); continue; }
                taken.Add(spot);
                if (!p.Drafted) p.drafter.Drafted = true;
                p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, spot));
                done.Add(p.LabelShort + " -> " + Util.Cell(spot));
            }
            return done;
        }

        // ---- prisoners (interaction API changed across versions, so it is called by name)

        static object CallGuest(Pawn p, string method, params object[] args)
        {
            MethodInfo m = p.guest.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length);
            if (m == null) throw new ToolException("This RimWorld version has no guest." + method);
            return m.Invoke(p.guest, args);
        }

        static List<PrisonerInteractionModeDef> PrisonerModes() =>
            DefDatabase<PrisonerInteractionModeDef>.AllDefs.OrderBy(m => m.listOrder).ToList();

        static Dictionary<string, object> DescribePrisoner(Pawn p)
        {
            var d = new Dictionary<string, object>
            {
                { "id", p.thingIDNumber }, { "name", Clean(p.LabelShort) }, { "pos", Util.Cell(p.Position) },
                { "status", p.IsSlaveOfColony ? "slave" : "prisoner" }, { "faction", p.Faction?.Name },
                { "health_pct", Util.Pct(p.health.summaryHealth.SummaryHealthPercent) }, { "downed", p.Downed }
            };
            if (p.guest != null)
            {
                d["resistance"] = Math.Round(p.guest.resistance, 1);
                d["will"] = Math.Round(p.guest.will, 1);
                try { d["recruitable"] = p.guest.Recruitable; } catch { }
                try
                {
                    var on = PrisonerModes().Where(m => (bool)CallGuest(p, "IsInteractionEnabled", m)).Select(m => m.defName).ToList();
                    d["interactions"] = on;
                }
                catch
                {
                    try { d["interactions"] = (CallGuest(p, "get_ExclusiveInteractionMode") as Def)?.defName; } catch { }
                }
                if (p.IsSlaveOfColony) d["slave_mode"] = p.guest.slaveInteractionMode?.defName;
            }
            return d;
        }

        static object SetPrisonerInteraction(Args a)
        {
            Map map = Util.Map();
            Pawn p = a.Has("thing_id") ? Util.FindThingById(map, a.Int("thing_id")) as Pawn
                   : a.Has("prisoner") ? Util.FindAnyPawn(map, a.Str("prisoner"))
                   : throw new ToolException("Pass thing_id or prisoner (name).");
            if (p == null || p.guest == null || !p.IsPrisonerOfColony)
                throw new ToolException((p?.LabelShort ?? "That thing") + " is not a prisoner of the colony (list_prisoners).");
            PrisonerInteractionModeDef mode = PrisonerModes().FirstOrDefault(m => string.Equals(m.defName, a.ReqStr("mode"), StringComparison.OrdinalIgnoreCase)
                                                                                  || string.Equals(m.label, a.ReqStr("mode"), StringComparison.OrdinalIgnoreCase));
            if (mode == null) throw new ToolException("Unknown mode '" + a.ReqStr("mode") + "'. Modes: " + string.Join(", ", PrisonerModes().Select(m => m.defName)));
            if (mode.isNonExclusiveInteraction) CallGuest(p, "ToggleNonExclusiveInteraction", mode, a.Bool("enabled", true));
            else CallGuest(p, "SetExclusiveInteraction", mode);
            return DescribePrisoner(p);
        }

        // ---- animals

        static Dictionary<string, object> DescribeAnimal(Pawn p)
        {
            var d = new Dictionary<string, object>
            {
                { "id", p.thingIDNumber }, { "name", Clean(p.LabelShort) }, { "kind", p.def.defName }, { "pos", Util.Cell(p.Position) },
                { "health_pct", Util.Pct(p.health.summaryHealth.SummaryHealthPercent) }, { "downed", p.Downed },
                { "master", p.playerSettings?.Master?.LabelShort },
                { "follow_drafted", p.playerSettings?.followDrafted }, { "follow_fieldwork", p.playerSettings?.followFieldwork },
                { "area", p.playerSettings?.AreaRestrictionInPawnCurrentMap?.Label ?? "unrestricted" }
            };
            if (p.training != null)
            {
                var tr = new List<object>();
                foreach (TrainableDef td in DefDatabase<TrainableDef>.AllDefs)
                {
                    AcceptanceReport can;
                    try { can = p.training.CanAssignToTrain(td); } catch { continue; }
                    if (!can.Accepted && !p.training.HasLearned(td)) continue;
                    tr.Add(td.defName + (p.training.HasLearned(td) ? " (learned)" : "") + (p.training.GetWanted(td) ? " (wanted)" : ""));
                }
                d["training"] = tr;
            }
            try
            {
                var preg = p.health.hediffSet.hediffs.FirstOrDefault(h => h.def.defName.StartsWith("Pregnant"));
                if (preg != null) d["pregnant_pct"] = Util.Pct(preg.Severity);
            }
            catch { }
            try
            {
                var bonds = p.relations?.DirectRelations.Where(r => r.def == PawnRelationDefOf.Bond).Select(r => r.otherPawn.LabelShort).ToList();
                if (bonds != null && bonds.Count > 0) d["bonded_to"] = bonds;
            }
            catch { }
            return d;
        }

        static object SetAnimal(Args a)
        {
            Map map = Util.Map();
            if (!(Util.FindThingById(map, a.ReqInt("thing_id")) is Pawn p) || !p.RaceProps.Animal || p.Faction != Faction.OfPlayer)
                throw new ToolException("Thing " + a.ReqInt("thing_id") + " is not a colony animal (list_animals).");
            var done = new List<string>();
            // Validate everything first so a failing part does not leave the others half-applied.
            TrainableDef trainDef = null;
            if (a.Has("train"))
            {
                if (p.training == null) throw new ToolException(p.LabelShort + " cannot be trained");
                trainDef = Util.Def<TrainableDef>(a.Str("train"));
                AcceptanceReport can0 = p.training.CanAssignToTrain(trainDef);
                if (!can0.Accepted) throw new ToolException(p.LabelShort + " cannot learn " + trainDef.defName + ": " + (can0.Reason ?? "not possible for this animal").TrimEnd('.') + ". Nothing was changed.");
            }
            if (a.Has("master") && !string.Equals(a.Str("master"), "none", StringComparison.OrdinalIgnoreCase))
            {
                Pawn m0 = Util.FindColonist(a.Str("master"));
                if (!TrainableUtility.CanBeMaster(m0, p, true)) throw new ToolException(m0.LabelShort + " cannot be " + p.LabelShort + "'s master (Animals skill too low). Nothing was changed.");
                if (TrainableDefOf.Obedience != null && p.training != null && !p.training.HasLearned(TrainableDefOf.Obedience))
                    throw new ToolException(p.LabelShort + " has not learned Obedience, so it cannot have a master. Nothing was changed.");
            }
            if (a.Has("master"))
            {
                string m = a.Str("master");
                if (string.Equals(m, "none", StringComparison.OrdinalIgnoreCase)) { p.playerSettings.Master = null; done.Add("no master"); }
                else
                {
                    Pawn master = Util.FindColonist(m);
                    if (!TrainableUtility.CanBeMaster(master, p, true)) throw new ToolException(master.LabelShort + " cannot be " + p.LabelShort + "'s master (Animals skill too low, or not allowed).");
                    p.playerSettings.Master = master;
                    if (p.playerSettings.Master != master) throw new ToolException("The game refused " + master.LabelShort + " as master (see get_log).");
                    done.Add("master " + master.LabelShort);
                }
            }
            if (a.Has("follow_drafted")) { p.playerSettings.followDrafted = a.Bool("follow_drafted"); done.Add("follow drafted " + p.playerSettings.followDrafted); }
            if (a.Has("follow_fieldwork")) { p.playerSettings.followFieldwork = a.Bool("follow_fieldwork"); done.Add("follow fieldwork " + p.playerSettings.followFieldwork); }
            if (a.Has("allowed_area"))
            {
                string name = a.Str("allowed_area");
                if (string.Equals(name, "unrestricted", StringComparison.OrdinalIgnoreCase)) { p.playerSettings.AreaRestrictionInPawnCurrentMap = null; done.Add("area unrestricted"); }
                else
                {
                    var areas = map.areaManager.AllAreas.Where(x => x.AssignableAsAllowed()).ToList();
                    Area ar = areas.FirstOrDefault(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase));
                    if (ar == null) throw new ToolException("No allowed area '" + name + "'. Areas: " + string.Join(", ", areas.Select(x => x.Label)));
                    p.playerSettings.AreaRestrictionInPawnCurrentMap = ar; done.Add("area " + ar.Label);
                }
            }
            if (trainDef != null)
            {
                p.training.SetWantedRecursive(trainDef, a.Bool("wanted", true));
                done.Add(trainDef.defName + (a.Bool("wanted", true) ? " wanted" : " not wanted"));
            }
            if (done.Count == 0) throw new ToolException("Nothing to change.");
            var d = DescribeAnimal(p);
            d["changes"] = done;
            return d;
        }

        // =================================================================== windows opened by a tool call

        /// <summary>Windows open before a call, so CallTool can report any that the call opened.</summary>
        public static HashSet<Window> WindowSnapshot()
        {
            var set = new HashSet<Window>();
            if (Find.WindowStack != null) foreach (Window w in Find.WindowStack.Windows) set.Add(w);
            return set;
        }

        public static string NewWindowsNote(HashSet<Window> before)
        {
            if (before == null || Find.WindowStack == null) return null;
            var notes = new List<string>();
            var wins = Find.WindowStack.Windows;
            for (int i = 0; i < wins.Count; i++)
            {
                Window w = wins[i];
                if (before.Contains(w) || w is FloatMenu || w is MainTabWindow || w.GetType().Name.StartsWith("ImmediateWindow")) continue;
                string tn = w.GetType().Name;
                if (tn == "EditWindow_Log") { notes.Add("the dev log window opened (an error was logged; see get_log)"); continue; }
                string text = (ReadMember(w, "text") ?? "").ToString();
                if (text.Length > 300) text = text.Substring(0, 300) + "...";
                notes.Add("window " + i + " " + tn + (w.forcePause ? " (PAUSES THE GAME)" : "") + (text.Length > 0 ? ": " + text.StripTags() : ""));
            }
            return notes.Count == 0 ? null : "\nNOTE: this call opened " + string.Join("; ", notes) + ". Use list_windows / click_dialog_button / close_dialog.";
        }
    }
}
