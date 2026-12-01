using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    /// <summary>
    /// Colony information and housekeeping: rooms, power, wealth, buildings (rotation, owners, storage), a research
    /// queue the bridge keeps, allowed areas, pawn jobs/thoughts/opinions, renaming, banishing, and a build-quality lint.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> InfoTools()
        {
            yield return new Tool
            {
                Name = "list_rooms",
                Description = "Every enclosed room on the map: role (bedroom, kitchen, hospital...), size, temperature, impressiveness, beauty, wealth, space, " +
                              "cleanliness, owners, beds, open roof cells and extents. Rooms under fog are hidden in player mode.",
                InputSchema = Schema.Of(Schema.Bool("include_small", "Include tiny/improper rooms and doorways (default false)")),
                Handler = a => ListRooms(a.Bool("include_small"))
            };

            yield return new Tool
            {
                Name = "get_power",
                Description = "Power grids: for each connected network, production, consumption, net gain, stored energy, batteries, and every powered " +
                              "building with its draw/output and whether it is on. Shows buildings left without power.",
                InputSchema = Schema.Of(),
                Handler = a => PowerReport()
            };

            yield return new Tool
            {
                Name = "get_wealth",
                Description = "Colony wealth (drives raid size): total, items, buildings, floors, pawns.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    var w = Util.Map().wealthWatcher;
                    return new Dictionary<string, object>
                    {
                        { "total", Math.Round(w.WealthTotal) }, { "items", Math.Round(w.WealthItems) }, { "buildings", Math.Round(w.WealthBuildings) },
                        { "floors", Math.Round(w.WealthFloorsOnly) }, { "pawns", Math.Round(w.WealthPawns) }
                    };
                }
            };

            yield return new Tool
            {
                Name = "list_buildings",
                Description = "Colony buildings with id, def, position, rotation (north/east/south/west), material, owners, power state and storage. " +
                              "Filter by def (substring of defName or label) and/or rectangle x,z..x2,z2.",
                InputSchema = Schema.Of(
                    Schema.Str("def", "defName or label substring"),
                    Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"), Schema.Int("x2", "Opposite x"), Schema.Int("z2", "Opposite z"),
                    Schema.Int("limit", "Max results (default 60)")),
                Handler = ListBuildings
            };

            yield return new Tool
            {
                Name = "set_storage",
                Description = "Storage settings of a building that stores things (shelf, bookcase, grave, sarcophagus, hopper, fridge mods...) by thing_id, " +
                              "or of a stockpile zone by zone label: priority (low, normal, preferred, important, critical), mode allow_all/disallow_all, " +
                              "allow / disallow comma lists of ThingCategoryDef or ThingDef defNames.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Storage building id"), Schema.Str("zone", "Stockpile zone label (instead of thing_id)"),
                    Schema.Enum("priority", "Storage priority", false, "low", "normal", "preferred", "important", "critical"),
                    Schema.Enum("mode", "Reset first", false, "allow_all", "disallow_all"),
                    Schema.Str("allow", "Comma list to allow"), Schema.Str("disallow", "Comma list to disallow")),
                Handler = SetStorage
            };

            yield return new Tool
            {
                Name = "research_info",
                Description = "Details of one research project: cost, progress, prerequisites (done or not), required bench, techprints needed/applied, " +
                              "and what it unlocks. Without project: the current project and the bridge's research queue.",
                InputSchema = Schema.Of(Schema.Str("project", "ResearchProjectDef defName or label")),
                Handler = a => a.Has("project") ? ResearchInfo(Util.Def<ResearchProjectDef>(a.Str("project"))) : ResearchQueueState()
            };

            yield return new Tool
            {
                Name = "research_queue",
                Description = "A research queue kept by the bridge (the game has only a current project): add (with all unfinished prerequisites, in order), " +
                              "remove, or clear. When the current project finishes, the bridge starts the next available one automatically.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "add", "remove", "clear", "show"),
                    Schema.Str("project", "ResearchProjectDef defName or label (add/remove)")),
                Handler = ResearchQueueTool
            };

            yield return new Tool
            {
                Name = "manage_area",
                Description = "Allowed areas: create (optional name), rename, delete, or list with cell counts. Paint cells with use_designator " +
                              "AreaAllowedExpand/AreaAllowedClear area=<label>; assign pawns with set_pawn_settings allowed_area.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "list", "create", "rename", "delete"),
                    Schema.Str("area", "Area label (rename/delete)"), Schema.Str("name", "New name (create/rename)")),
                Handler = ManageArea
            };

            yield return new Tool
            {
                Name = "set_manual_priorities",
                Description = "Turn manual work priorities (1-4 numbers) on or off for the whole colony, like the checkbox on the Work tab.",
                InputSchema = Schema.Of(Schema.Bool("on", "true = numbered priorities", true)),
                Handler = a => { Util.Map(); Find.PlaySettings.useWorkPriorities = a.Bool("on"); return "Manual priorities " + (Find.PlaySettings.useWorkPriorities ? "on" : "off"); }
            };

            yield return new Tool
            {
                Name = "pawn_jobs",
                Description = "What a pawn is doing and has queued: current job, its target, the game's report text, queued jobs, drafted/mental state, " +
                              "and for an idle pawn a hint from its enabled work types.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Any pawn id")),
                Handler = a => PawnJobs(PawnArg(a, anyPawn: true))
            };

            yield return new Tool
            {
                Name = "get_social",
                Description = "A pawn's mood breakdown (every thought with its mood effect), opinion of each other colonist (with reasons), and family/relations.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Any pawn id")),
                Handler = a => Social(PawnArg(a, anyPawn: true))
            };

            yield return new Tool
            {
                Name = "rename_pawn",
                Description = "Rename a colonist or colony animal (nick for the short name; first/last for humans).",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id (animals)"),
                    Schema.Str("nick", "Short name"), Schema.Str("first", "First name"), Schema.Str("last", "Last name")),
                Handler = a =>
                {
                    Pawn p = PawnArg(a);
                    string old = p.LabelShort;
                    if (p.Name is NameTriple nt)
                        p.Name = new NameTriple(a.Str("first", nt.First), a.Str("nick", nt.Nick), a.Str("last", nt.Last));
                    else if (a.Has("nick")) p.Name = new NameSingle(a.Str("nick"), false);
                    else throw new ToolException("Pass nick (animals have only one name).");
                    return old + " is now " + p.Name.ToStringFull;
                }
            };

            yield return new Tool
            {
                Name = "banish_pawn",
                Description = "Banish a colonist or colony animal from the colony (they leave and colonists get a mood penalty). Cannot be undone: needs confirm=true.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id"), Schema.Bool("confirm", "Must be true", true)),
                Handler = a =>
                {
                    Pawn p = PawnArg(a);
                    if (!a.Bool("confirm")) throw new ToolException("Banishing cannot be undone. Pass confirm=true if the user agreed.");
                    string n = p.LabelShort;
                    PawnBanishUtility.Banish(p, true);
                    return n + " was banished.";
                }
            };

            yield return new Tool
            {
                Name = "lint_buildings",
                Description = "Check built furniture for the usual design mistakes in a rectangle (or the whole home area): doors on bare ground, beds whose head " +
                              "is not against a wall, dressers/shelves/bookcases not backed by a wall, chairs facing nothing.",
                InputSchema = Schema.Of(Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"), Schema.Int("x2", "Opposite x"), Schema.Int("z2", "Opposite z")),
                Handler = LintBuildings
            };
        }

        // =================================================================== helpers

        /// <summary>Read an IEnumerable member by name (types of some collections changed between 1.6 and 1.7).</summary>
        static IEnumerable ReadEnumerable(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            var p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (p != null) return p.GetValue(o) as IEnumerable;
            return ReadMember(o, name) as IEnumerable;
        }

        static string RotWord(Rot4 r)
        {
            switch (r.AsInt) { case 0: return "north"; case 1: return "east"; case 2: return "south"; default: return "west"; }
        }

        static object ListRooms(bool includeSmall)
        {
            Map map = Util.Map();
            var rooms = ReadEnumerable(map.regionGrid, "AllRooms")?.Cast<Room>().ToList() ?? new List<Room>();
            var res = new List<object>();
            foreach (Room r in rooms)
            {
                try
                {
                    if (r.TouchesMapEdge || r.UsesOutdoorTemperature && !includeSmall) continue;
                    if (!includeSmall && (r.IsDoorway || !r.ProperRoom || r.CellCount < 4)) continue;
                    if (!Policy.DevMode && r.Fogged) continue;
                    var ext = r.ExtentsClose;
                    var d = new Dictionary<string, object>
                    {
                        { "id", r.ID }, { "role", r.GetRoomRoleLabel() }, { "cells", r.CellCount },
                        { "extents", "x " + ext.minX + ".." + ext.maxX + ", z " + ext.minZ + ".." + ext.maxZ },
                        { "temp_c", Math.Round(r.Temperature, 1) },
                        { "impressiveness", Math.Round(r.GetStat(RoomStatDefOf.Impressiveness), 1) },
                        { "beauty", Math.Round(r.GetStat(RoomStatDefOf.Beauty), 2) }, { "wealth", Math.Round(r.GetStat(RoomStatDefOf.Wealth)) },
                        { "space", Math.Round(r.GetStat(RoomStatDefOf.Space), 1) }, { "cleanliness", Math.Round(r.GetStat(RoomStatDefOf.Cleanliness), 2) }
                    };
                    var owners = r.Owners.Select(p => p.LabelShort).ToList();
                    if (owners.Count > 0) d["owners"] = owners;
                    int beds = r.ContainedBeds.Count();
                    if (beds > 0) d["beds"] = beds;
                    if (r.OpenRoofCount > 0) d["open_roof_cells"] = r.OpenRoofCount;
                    res.Add(d);
                }
                catch { }
            }
            return new Dictionary<string, object> { { "count", res.Count }, { "rooms", res } };
        }

        static object PowerReport()
        {
            Map map = Util.Map();
            var nets = new List<object>();
            int idx = 0;
            foreach (PowerNet net in map.powerNetManager.AllNetsListForReading)
            {
                if (net.powerComps.Count == 0 && net.batteryComps.Count == 0) continue;
                float prod = 0, use = 0;
                var items = new List<object>();
                foreach (CompPowerTrader c in net.powerComps)
                {
                    float o = c.PowerOutput;
                    if (o > 0) prod += o; else use += -o;
                    items.Add(new Dictionary<string, object>
                    {
                        { "id", c.parent.thingIDNumber }, { "what", Clean(c.parent.LabelCap) }, { "pos", Util.Cell(c.parent.Position) },
                        { "watts", Math.Round(o) }, { "on", c.PowerOn }
                    });
                }
                float stored = net.CurrentStoredEnergy();
                float gainPerDay = net.CurrentEnergyGainRate() * GenDate.TicksPerDay;
                nets.Add(new Dictionary<string, object>
                {
                    { "net", idx++ }, { "producing_w", Math.Round(prod) }, { "using_w", Math.Round(use) }, { "net_w", Math.Round(prod - use) },
                    { "stored_wd", Math.Round(stored) }, { "batteries", net.batteryComps.Count }, { "has_power_source", net.HasActivePowerSource },
                    { "gain_wd_per_day", Math.Round(gainPerDay) }, { "buildings", items.Take(60).ToList() }
                });
            }
            // Powered buildings not connected to anything.
            var unconnected = map.listerBuildings.allBuildingsColonist
                .Select(b => b.GetComp<CompPowerTrader>()).Where(c => c != null && c.PowerNet == null && c.Props.PowerConsumption > 0)
                .Select(c => Clean(c.parent.LabelCap) + " (" + c.parent.thingIDNumber + ") at " + Util.Cell(c.parent.Position)).ToList();
            return new Dictionary<string, object>
            {
                { "nets", nets }, { "unconnected_consumers", unconnected },
                { "problems", PowerProblems(map).Select(x => x.Value).ToList() }
            };
        }

        static object ListBuildings(Args a)
        {
            Map map = Util.Map();
            string q = a.Str("def");
            int limit = Math.Max(1, Math.Min(300, a.Int("limit", 60)));
            IEnumerable<Building> list = map.listerBuildings.allBuildingsColonist;
            if (!string.IsNullOrEmpty(q)) list = list.Where(b => b.def.defName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || b.LabelCap.ToString().IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (a.Has("x")) { CellRect r = Util.ReadRect(a, 100000); list = list.Where(b => r.Contains(b.Position)); }
            var all = list.ToList();
            var res = all.Take(limit).Select(b =>
            {
                var d = new Dictionary<string, object>
                {
                    { "id", b.thingIDNumber }, { "def", b.def.defName }, { "label", Clean(b.LabelCap) }, { "pos", Util.Cell(b.Position) },
                    { "size", b.def.size.x + "x" + b.def.size.z }
                };
                if (b.def.rotatable) d["rotation"] = RotWord(b.Rotation);
                if (b.Stuff != null) d["stuff"] = b.Stuff.defName;
                var own = b.GetComp<CompAssignableToPawn>();
                if (own != null) d["owners"] = own.AssignedPawnsForReading.Select(p => p.LabelShort).ToList();
                var pw = b.GetComp<CompPowerTrader>();
                if (pw != null) d["power_on"] = pw.PowerOn;
                if (b is IStoreSettingsParent sp && sp.StorageTabVisible) d["storage"] = sp.GetStoreSettings()?.Priority.ToString();
                return (object)d;
            }).ToList();
            return new Dictionary<string, object> { { "total", all.Count }, { "buildings", res } };
        }

        static object SetStorage(Args a)
        {
            Map map = Util.Map();
            StorageSettings st;
            ThingFilter parent = null;
            string what;
            if (a.Has("thing_id"))
            {
                Thing t = Util.FindThingById(map, a.Int("thing_id"));
                if (!(t is IStoreSettingsParent sp) || !sp.StorageTabVisible) throw new ToolException(t.LabelCap + " has no storage settings");
                st = sp.GetStoreSettings(); what = Clean(t.LabelCap);
                parent = sp.GetParentStoreSettings()?.filter;
            }
            else if (a.Has("zone"))
            {
                if (!(FindZone(map, a.Str("zone")) is Zone_Stockpile z)) throw new ToolException("Not a stockpile zone");
                st = z.settings; what = z.label;
                parent = z.GetParentStoreSettings()?.filter;
            }
            else throw new ToolException("Pass thing_id or zone.");
            var done = new List<string>();
            if (a.Has("priority"))
            {
                StoragePriority pr;
                switch (a.Str("priority").ToLowerInvariant())
                {
                    case "low": pr = StoragePriority.Low; break;
                    case "normal": pr = StoragePriority.Normal; break;
                    case "preferred": pr = StoragePriority.Preferred; break;
                    case "important": pr = StoragePriority.Important; break;
                    case "critical": pr = StoragePriority.Critical; break;
                    default: throw new ToolException("priority must be low, normal, preferred, important or critical");
                }
                st.Priority = pr; done.Add("priority " + pr);
            }
            string mode = a.Str("mode");
            if (mode == "allow_all") { st.filter.SetAllowAll(parent); done.Add("allow all"); }
            else if (mode == "disallow_all") { st.filter.SetDisallowAll(); done.Add("disallow all"); }
            if (!string.IsNullOrWhiteSpace(a.Str("allow"))) { ApplyFilterTokens(st.filter, a.Str("allow"), true); done.Add("allowed " + a.Str("allow")); }
            if (!string.IsNullOrWhiteSpace(a.Str("disallow"))) { ApplyFilterTokens(st.filter, a.Str("disallow"), false); done.Add("disallowed " + a.Str("disallow")); }
            var allowed = st.filter.AllowedThingDefs.ToList();
            return new Dictionary<string, object>
            {
                { "storage", what }, { "priority", st.Priority.ToString() }, { "allows_count", allowed.Count },
                { "allows_sample", string.Join(", ", allowed.Take(20).Select(x => x.defName)) }, { "changes", done }
            };
        }

        // ---- research

        public static readonly List<ResearchProjectDef> ResearchQueue = new List<ResearchProjectDef>();

        /// <summary>Called from the main-thread poll: start the next queued project when nothing is being researched.</summary>
        public static void AdvanceResearchQueue()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.ResearchManager == null || ResearchQueue.Count == 0) return;
            ResearchQueue.RemoveAll(r => r == null || r.IsFinished);
            ResearchProjectDef cur = Find.ResearchManager.GetProject();
            if (cur != null && !cur.IsFinished) return;
            ResearchProjectDef next = ResearchQueue.FirstOrDefault(r => r.CanStartNow);
            if (next == null) return;
            Find.ResearchManager.SetCurrentProject(next);
            EventLog.AddCustom("ResearchQueue", "Started research: " + next.LabelCap, "The bridge's research queue started " + next.defName + ".");
        }

        /// <summary>Things that must be studied before this project (Biotech: Standard mechtech needs an analyzed signal chip from a
        /// Diabolus). Read by reflection: the field and the completion check are not in every game version.</summary>
        public static List<string> RequiredAnalyzed(ResearchProjectDef r)
        {
            var res = new List<string>();
            try
            {
                var f = typeof(ResearchProjectDef).GetField("requiredAnalyzed", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (!(f?.GetValue(r) is System.Collections.IEnumerable list)) return res;
                // The project itself knows whether its study requirement is met (AnalyzedThingsRequirementsMet / AnalyzedThingsCompleted).
                // A per-item IsAnalysisComplete(analysisID) check reported the signal chip as done when it was not (tested 2026-11-29).
                string state = "";
                try
                {
                    var met = typeof(ResearchProjectDef).GetProperty("AnalyzedThingsRequirementsMet")?.GetValue(r);
                    var done = typeof(ResearchProjectDef).GetProperty("AnalyzedThingsCompleted")?.GetValue(r);
                    var need = typeof(ResearchProjectDef).GetProperty("RequiredAnalyzedThingCount")?.GetValue(r);
                    if (met is bool mb) state = mb ? " (done)" : " (NOT analyzed" + (done != null && need != null ? ": " + done + " of " + need + " studied" : "") + ")";
                }
                catch { }
                foreach (object o in list)
                    if (o is ThingDef td) res.Add(td.defName + state);
            }
            catch { }
            return res;
        }

        /// <summary>Why a project cannot start, in words (set_research only used to say "missing prerequisites or bench").</summary>
        public static List<string> ResearchBlockers(ResearchProjectDef r)
        {
            var why = new List<string>();
            foreach (var p in (r.prerequisites ?? new List<ResearchProjectDef>()).Concat(r.hiddenPrerequisites ?? new List<ResearchProjectDef>()))
                if (!p.IsFinished) why.Add("prerequisite " + p.defName + " not finished");
            if (r.requiredResearchBuilding != null)
            {
                Map map = Find.CurrentMap;
                bool have = map != null && map.listerBuildings.allBuildingsColonist.Any(b => b.def == r.requiredResearchBuilding);
                if (!have) why.Add("needs a " + r.requiredResearchBuilding.defName + " on the map");
            }
            if (r.TechprintCount > 0 && r.TechprintsApplied < r.TechprintCount)
                why.Add("needs " + (r.TechprintCount - r.TechprintsApplied) + " more techprint(s) applied");
            foreach (string a in RequiredAnalyzed(r))
                if (!a.EndsWith("(done)")) why.Add("must study/analyze " + a.Replace(" (NOT analyzed)", "") +
                    (a.StartsWith("SignalChip") ? " (summon a Diabolus with the mechanitor's mechlink and defeat it for a signal chip)" : ""));
            if (why.Count == 0) why.Add("the game refuses for another reason (Anomaly knowledge, a DLC requirement or a quest)");
            return why;
        }

        static Dictionary<string, object> ResearchInfo(ResearchProjectDef r)
        {
            var d = new Dictionary<string, object>
            {
                { "project", r.defName }, { "label", Clean(r.LabelCap) }, { "finished", r.IsFinished },
                { "cost", Math.Round(r.CostApparent) }, { "progress", Math.Round(r.ProgressApparent) }, { "progress_pct", Util.Pct(r.ProgressPercent) },
                { "can_start_now", r.CanStartNow }, { "tech_level", r.techLevel.ToString() },
                { "prerequisites", (r.prerequisites ?? new List<ResearchProjectDef>()).Concat(r.hiddenPrerequisites ?? new List<ResearchProjectDef>())
                    .Select(p => p.defName + (p.IsFinished ? " (done)" : " (NOT done)")).ToList() },
                { "required_bench", r.requiredResearchBuilding?.defName }
            };
            if (r.TechprintCount > 0) d["techprints"] = r.TechprintsApplied + " of " + r.TechprintCount + " applied";
            var analyzed = RequiredAnalyzed(r);
            if (analyzed.Count > 0) d["required_analyzed"] = analyzed;
            if (!r.IsFinished && !r.CanStartNow) d["blocked_by"] = ResearchBlockers(r);
            try { d["unlocks"] = r.UnlockedDefs.Take(25).Select(x => x.defName).ToList(); } catch { }
            if (ResearchQueue.Contains(r)) d["queued_position"] = ResearchQueue.IndexOf(r);
            return d;
        }

        static object ResearchQueueState()
        {
            Util.Map();
            ResearchProjectDef cur = Find.ResearchManager.GetProject();
            return new Dictionary<string, object>
            {
                { "current", cur == null ? null : cur.defName + " (" + Util.Pct(cur.ProgressPercent) + "%)" },
                { "queue", ResearchQueue.Select(r => r.defName + (r.CanStartNow ? "" : " (waiting on prerequisites/bench)")).ToList() }
            };
        }

        static void AddWithPrereqs(ResearchProjectDef r, HashSet<ResearchProjectDef> seen)
        {
            if (r == null || r.IsFinished || !seen.Add(r)) return;
            foreach (var p in (r.prerequisites ?? new List<ResearchProjectDef>()).Concat(r.hiddenPrerequisites ?? new List<ResearchProjectDef>()))
                AddWithPrereqs(p, seen);
            if (!ResearchQueue.Contains(r)) ResearchQueue.Add(r);
        }

        static object ResearchQueueTool(Args a)
        {
            Util.Map();
            string act = a.ReqStr("action").ToLowerInvariant();
            switch (act)
            {
                case "add":
                {
                    ResearchProjectDef r = Util.Def<ResearchProjectDef>(a.ReqStr("project"));
                    if (r.IsFinished) throw new ToolException(r.defName + " is already finished");
                    AddWithPrereqs(r, new HashSet<ResearchProjectDef>());
                    AdvanceResearchQueue();
                    break;
                }
                case "remove":
                {
                    ResearchProjectDef r = Util.Def<ResearchProjectDef>(a.ReqStr("project"));
                    if (!ResearchQueue.Remove(r)) throw new ToolException(r.defName + " is not in the queue");
                    break;
                }
                case "clear": ResearchQueue.Clear(); break;
                case "show": break;
                default: throw new ToolException("action must be add, remove, clear or show");
            }
            return ResearchQueueState();
        }

        // ---- areas

        static object ManageArea(Args a)
        {
            Map map = Util.Map();
            string act = a.ReqStr("action").ToLowerInvariant();
            var allowed = map.areaManager.AllAreas.Where(x => x.AssignableAsAllowed()).ToList();
            Area Find1(string label)
            {
                Area ar = allowed.FirstOrDefault(x => string.Equals(x.Label, label, StringComparison.OrdinalIgnoreCase));
                if (ar == null) throw new ToolException("No allowed area '" + label + "'. Areas: " + string.Join(", ", allowed.Select(x => x.Label)));
                return ar;
            }
            switch (act)
            {
                case "create":
                {
                    if (!map.areaManager.TryMakeNewAllowed(out Area_Allowed na)) throw new ToolException("The game refused to make another area (limit reached?)");
                    if (!string.IsNullOrWhiteSpace(a.Str("name"))) na.RenamableLabel = a.Str("name");
                    return "Created allowed area '" + na.Label + "'. Paint it with use_designator AreaAllowedExpand area=" + na.Label;
                }
                case "rename":
                {
                    Area ar = Find1(a.ReqStr("area"));
                    string old = ar.Label;
                    ar.RenamableLabel = a.ReqStr("name");
                    return "Renamed '" + old + "' to '" + ar.Label + "'";
                }
                case "delete":
                {
                    Area ar = Find1(a.ReqStr("area"));
                    string n = ar.Label;
                    ar.Delete();
                    return "Deleted area '" + n + "' (pawns restricted to it are now unrestricted)";
                }
                case "list":
                    return map.areaManager.AllAreas.Select(x => new Dictionary<string, object>
                    {
                        { "label", x.Label }, { "cells", x.TrueCount }, { "assignable", x.AssignableAsAllowed() }, { "type", x.GetType().Name }
                    }).ToList();
                default: throw new ToolException("action must be list, create, rename or delete");
            }
        }

        // ---- pawns

        static object PawnJobs(Pawn p)
        {
            var d = new Dictionary<string, object> { { "pawn", Clean(p.LabelShort) + " (" + p.thingIDNumber + ")" }, { "drafted", p.Drafted } };
            if (p.InMentalState) d["mental_state"] = p.MentalStateDef?.defName;
            Job j = p.CurJob;
            if (j != null)
            {
                d["job"] = j.def.defName;
                d["report"] = JobText(p);
                if (j.targetA.IsValid) d["target"] = j.targetA.HasThing ? Clean(j.targetA.Thing.LabelShort) + " (" + j.targetA.Thing.thingIDNumber + ") at " + Util.Cell(j.targetA.Thing.Position) : Util.Cell(j.targetA.Cell);
                if (j.playerForced) d["forced_by_player"] = true;
            }
            var q = new List<string>();
            if (p.jobs?.jobQueue != null)
                for (int i = 0; i < p.jobs.jobQueue.Count; i++) q.Add(p.jobs.jobQueue[i].job.def.defName);
            d["queue"] = q;
            if (j == null || j.def == JobDefOf.Wait || j.def == JobDefOf.Wait_Wander || j.def == JobDefOf.GotoWander)
            {
                if (p.workSettings != null && p.IsColonist)
                    d["enabled_work"] = DefDatabase<WorkTypeDef>.AllDefs.Where(w => !p.WorkTypeIsDisabled(w) && p.workSettings.WorkIsActive(w))
                        .OrderBy(w => p.workSettings.GetPriority(w)).Select(w => w.defName + "=" + p.workSettings.GetPriority(w)).ToList();
                d["idle_hint"] = "Idle or wandering: check blueprint_status (materials), get_alerts, and whether enabled work has targets (zones, bills with ingredients).";
            }
            return d;
        }

        static object Social(Pawn p)
        {
            var d = new Dictionary<string, object> { { "pawn", Clean(p.LabelShort) + " (" + p.thingIDNumber + ")" } };
            if (p.needs?.mood != null)
            {
                d["mood_pct"] = Util.Pct(p.needs.mood.CurLevelPercentage);
                var groups = new List<Thought>();
                p.needs.mood.thoughts.GetDistinctMoodThoughtGroups(groups);
                d["thoughts"] = groups.Select(t =>
                {
                    float off = p.needs.mood.thoughts.MoodOffsetOfGroup(t);
                    return (object)(Clean(t.LabelCap) + " " + (off >= 0 ? "+" : "") + Math.Round(off, 1));
                }).ToList();
                try { d["break_threshold_minor_pct"] = Util.Pct(p.mindState.mentalBreaker.BreakThresholdMinor); } catch { }
            }
            if (p.relations != null)
            {
                var others = p.Map?.mapPawns.FreeColonistsSpawned.Where(o => o != p).ToList() ?? new List<Pawn>();
                d["opinions"] = others.Select(o =>
                {
                    string why = "";
                    try { why = Clean(p.relations.OpinionExplanation(o)).Replace("  ", " "); if (why.Length > 200) why = why.Substring(0, 200) + "..."; } catch { }
                    return (object)new Dictionary<string, object> { { "of", o.LabelShort }, { "opinion", p.relations.OpinionOf(o) }, { "why", why } };
                }).ToList();
                d["relations"] = p.relations.DirectRelations.Select(r => r.def.defName + ": " + r.otherPawn?.LabelShort).ToList();
            }
            return d;
        }

        // ---- lint

        static bool IsWallLike(Map map, IntVec3 c)
        {
            if (!c.InBounds(map)) return true;
            Building e = c.GetEdifice(map);
            return e != null && e.def.passability == Traversability.Impassable;
        }

        static object LintBuildings(Args a)
        {
            Map map = Util.Map();
            CellRect rect;
            if (a.Has("x")) rect = Util.ReadRect(a, 100000);
            else
            {
                var home = map.areaManager.Home.ActiveCells.ToList();
                if (home.Count == 0) throw new ToolException("No home area; pass a rectangle.");
                rect = CellRect.FromLimits(home.Min(c => c.x), home.Min(c => c.z), home.Max(c => c.x), home.Max(c => c.z));
            }
            var issues = new List<object>();
            void Add(Building b, string problem) => issues.Add(new Dictionary<string, object>
                { { "id", b.thingIDNumber }, { "what", Clean(b.LabelCap) }, { "pos", Util.Cell(b.Position) }, { "rotation", RotWord(b.Rotation) }, { "problem", problem } });

            foreach (Building b in map.listerBuildings.allBuildingsColonist.Where(b => rect.Contains(b.Position)).ToList())
            {
                CellRect occ = GenAdj.OccupiedRect(b);
                string dn = b.def.defName;
                if (b.def.IsDoor)
                {
                    TerrainDef t = b.Position.GetTerrain(map);
                    if (t != null && !t.IsFloor) Add(b, "door on bare ground (" + t.defName + "): floor the doorway like the room");
                }
                else if (b.def.IsBed)
                {
                    bool backed = occ.GetEdgeCells(b.Rotation).All(c => IsWallLike(map, c + b.Rotation.FacingCell));
                    if (!backed) Add(b, "bed head is not against a wall");
                }
                else if (dn.IndexOf("Dresser", StringComparison.OrdinalIgnoreCase) >= 0 || dn.IndexOf("Shelf", StringComparison.OrdinalIgnoreCase) >= 0
                         || dn.IndexOf("Bookcase", StringComparison.OrdinalIgnoreCase) >= 0 || dn.IndexOf("Wardrobe", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Rot4 back = b.Rotation.Opposite;
                    bool backed = occ.GetEdgeCells(back).All(c => IsWallLike(map, c + back.FacingCell));
                    if (!backed) Add(b, "not backed by a wall (should sit flush against one, facing the room)");
                }
                else if (b.def.building != null && b.def.building.isSittable)
                {
                    IntVec3 front = b.Position + b.Rotation.FacingCell;
                    Building f = front.InBounds(map) ? front.GetFirstBuilding(map) : null;
                    if (f == null || f.def.building == null || !(f.def.IsTable || f.def.surfaceType != SurfaceType.None || f.def.IsWorkTable))
                        Add(b, "chair faces nothing usable (no table/workbench in front)");
                }
            }
            return new Dictionary<string, object>
            {
                { "area", "x " + rect.minX + ".." + rect.maxX + ", z " + rect.minZ + ".." + rect.maxZ },
                { "issues", issues }, { "count", issues.Count }
            };
        }
    }
}
