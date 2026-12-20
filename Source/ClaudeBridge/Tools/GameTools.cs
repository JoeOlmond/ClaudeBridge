using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    /// <summary>
    /// Game-level control (saves, loading, new games, storyteller), def lookup, alerts, schedules,
    /// ideology and psycasts/abilities.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> GameTools()
        {
            // ------------------------------------------------------------- outside gameplay

            yield return new Tool
            {
                Name = "list_saves",
                Description = "List RimWorld save files (newest first). Works at the main menu.",
                InputSchema = Schema.Of(Schema.Int("limit", "Max results (default 20)")),
                Handler = a => GenFilePaths.AllSavedGameFiles
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(Math.Max(1, a.Int("limit", 20)))
                    .Select(f => (object)new Dictionary<string, object>
                    {
                        { "name", Path.GetFileNameWithoutExtension(f.Name) },
                        { "saved", f.LastWriteTime.ToString("yyyy-MM-dd HH:mm") },
                        { "size_kb", f.Length / 1024 }
                    }).ToList()
            };

            yield return new Tool
            {
                Name = "load_game",
                Description = "Load a save by name (from list_saves). Works from the main menu or in game (unsaved progress is lost). " +
                              "If the mod list differs, RimWorld shows a confirmation dialog the user may need to answer. " +
                              "Poll get_game_state until program_state is Playing.",
                InputSchema = Schema.Of(Schema.Str("name", "Save name", true)),
                Handler = a =>
                {
                    string name = a.ReqStr("name");
                    var file = GenFilePaths.AllSavedGameFiles.FirstOrDefault(f =>
                        string.Equals(Path.GetFileNameWithoutExtension(f.Name), name, StringComparison.OrdinalIgnoreCase));
                    if (file == null) throw new ToolException("No save named '" + name + "'. Use list_saves.");
                    GameDataSaveLoader.CheckVersionAndLoadGame(Path.GetFileNameWithoutExtension(file.Name));
                    return "Loading '" + Path.GetFileNameWithoutExtension(file.Name) + "'. Poll get_game_state.";
                }
            };

            yield return new Tool
            {
                Name = "save_game",
                Description = "Save the current game under a name (overwrites a save with the same name).",
                InputSchema = Schema.Of(Schema.Str("name", "Save name", true)),
                Handler = a =>
                {
                    Util.Map();
                    string name = GenFile.SanitizedFileName(a.ReqStr("name"));
                    LongEventHandler.QueueLongEvent(() => GameDataSaveLoader.SaveGame(name), "SavingLongEvent", false, null);
                    return "Saving as '" + name + "'";
                }
            };

            yield return new Tool
            {
                Name = "quick_start_game",
                DevOnly = true,
                Description = "From the main menu, start a quick test colony with all defaults (the game's dev 'quick start': standard " +
                              "scenario, random site, generated colonists). For a fully customised new colony, use the New colony screens.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    if (Current.ProgramState != ProgramState.Entry) throw new ToolException("Only works at the main menu. Use go_to_main_menu first (save first!).");
                    LongEventHandler.QueueLongEvent(() =>
                    {
                        Root_Play.SetupForQuickTestPlay();
                        PageUtility.InitGameStart();
                    }, "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
                    return "Generating a quick-start colony. Poll get_game_state.";
                }
            };

            yield return new Tool
            {
                Name = "go_to_main_menu",
                Description = "Leave the current game for the main menu. Unsaved progress is lost unless confirm_unsaved=true is given after saving.",
                InputSchema = Schema.Of(Schema.Bool("confirm_unsaved", "Required: true means you saved or accept losing progress", true)),
                Handler = a =>
                {
                    if (!a.Bool("confirm_unsaved")) throw new ToolException("Save first (save_game), then call again with confirm_unsaved=true.");
                    GenScene.GoToMainMenu();
                    return "Going to the main menu.";
                }
            };

            yield return new Tool
            {
                Name = "set_storyteller",
                Description = "Change the storyteller of the current game (StorytellerDef, e.g. Cassandra, Phoebe, Randy, or a modded one; see query_defs type=storyteller).",
                InputSchema = Schema.Of(Schema.Str("storyteller", "StorytellerDef defName or label", true)),
                Handler = a =>
                {
                    Util.Map();
                    StorytellerDef def = Util.Def<StorytellerDef>(a.ReqStr("storyteller"));
                    Find.Storyteller.def = def;
                    Find.Storyteller.Notify_DefChanged();
                    return "Storyteller is now " + def.LabelCap;
                }
            };

            // ------------------------------------------------------------- lookup

            yield return new Tool
            {
                Name = "query_defs",
                Description = "Search the game's definitions (including modded ones). type: building, floor, item, plant, thing, recipe, " +
                              "research, worktype, trait, hediff, ability, precept, meme, title, storyteller, timeassignment, animal, gene, xenotype (gene/xenotype rows include the description). " +
                              "filter = substring of defName or label.",
                InputSchema = Schema.Of(
                    Schema.Enum("type", "Def type", true, "building", "floor", "item", "plant", "thing", "recipe", "research", "worktype",
                                "trait", "hediff", "ability", "precept", "meme", "title", "storyteller", "timeassignment", "animal", "gene", "xenotype"),
                    Schema.Str("filter", "Substring of defName or label"),
                    Schema.Int("limit", "Max results (default 50)")),
                Handler = QueryDefs
            };

            yield return new Tool
            {
                Name = "get_alerts",
                Description = "The alerts on the right side of the screen (e.g. 'Need colonist beds', 'Starvation', 'Colonist needs rescue'), with explanations.",
                InputSchema = Schema.Of(Schema.Bool("explain", "Include explanations (default true)")),
                Handler = GetAlerts
            };

            // ------------------------------------------------------------- schedules

            yield return new Tool
            {
                Name = "set_schedule",
                Description = "Set a colonist's (or everyone's) schedule for some hours. assignment: Anything, Work, Joy (recreation), Sleep, " +
                              "Meditate (Royalty). hours like '0-5,22-23'. Returns the 24h schedule (A anything, W work, J joy, S sleep, M meditate).",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name/id, or 'all'", true),
                    Schema.Str("hours", "Hours 0-23, ranges and lists: '0-5,22-23'", true),
                    Schema.Str("assignment", "TimeAssignmentDef: Anything, Work, Joy, Sleep, Meditate", true)),
                Handler = SetSchedule
            };

            // ------------------------------------------------------------- ideology

            yield return new Tool
            {
                Name = "get_ideology",
                Description = "The colony's ideoligion: structure, memes, precepts (by issue), roles and who holds them, and each colonist's ideoligion and certainty.",
                InputSchema = Schema.Of(),
                Handler = GetIdeology
            };

            yield return new Tool
            {
                Name = "assign_role",
                Description = "Give a colonist an ideoligion role (leader, moral guide, specialists) the way a player does: through the role change ritual. " +
                              "Opens the game's 'Begin role change' dialog at a ritual spot or altar with the pawn and role preselected; then window_action Start " +
                              "(or pass start=true). The pawn gives a speech while spectators gather, which is the story beat. " +
                              "remove=true unassigns (as the Social tab does). direct=true skips the ritual and needs debug mode.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id", true),
                    Schema.Str("role", "Role label or defName", true),
                    Schema.Int("spot_id", "Ritual spot / altar thing id (default: the nearest valid one)"),
                    Schema.Bool("start", "Start the ritual right away instead of leaving the dialog open (default false)"),
                    Schema.Bool("remove", "Unassign instead"),
                    Schema.Bool("direct", "DEBUG: assign instantly without the ritual")),
                Handler = AssignRole
            };

            // ------------------------------------------------------------- abilities / psycasts

            yield return new Tool
            {
                Name = "list_abilities",
                Description = "A colonist's abilities and psycasts (Royalty, Ideology roles, Biotech genes...), whether each can be used now, " +
                              "and psyfocus / neural heat.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id", true)),
                Handler = ListAbilities
            };

            yield return new Tool
            {
                Name = "cast_ability",
                Description = "Use an ability or psycast. Target a pawn (name or id), a thing id, or a cell (x,z); self-targeted abilities need no target.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Caster name or id", true),
                    Schema.Str("ability", "AbilityDef defName or label", true),
                    Schema.Str("target_pawn", "Target pawn: colonist name, or any pawn id"),
                    Schema.Int("target_id", "Target thing id"),
                    Schema.Int("x", "Target cell x"), Schema.Int("z", "Target cell z")),
                Handler = CastAbility
            };
        }

        // ------------------------------------------------------------------ handlers

        static object QueryDefs(Args a)
        {
            string type = a.ReqStr("type").ToLowerInvariant();
            string filter = a.Str("filter");
            int limit = Math.Max(1, Math.Min(300, a.Int("limit", 50)));
            IEnumerable<Def> defs;
            switch (type)
            {
                case "building": defs = DefDatabase<ThingDef>.AllDefs.Where(d => d.category == ThingCategory.Building && (d.BuildableByPlayer || d.Minifiable)); break;
                case "floor": defs = DefDatabase<TerrainDef>.AllDefs.Where(d => d.designationCategory != null); break;
                case "item": defs = DefDatabase<ThingDef>.AllDefs.Where(d => d.category == ThingCategory.Item); break;
                case "plant": defs = DefDatabase<ThingDef>.AllDefs.Where(d => d.plant != null); break;
                case "animal": defs = DefDatabase<ThingDef>.AllDefs.Where(d => d.race != null && d.race.Animal); break;
                case "thing": defs = DefDatabase<ThingDef>.AllDefs; break;
                case "recipe": defs = DefDatabase<RecipeDef>.AllDefs; break;
                case "research": defs = DefDatabase<ResearchProjectDef>.AllDefs; break;
                case "worktype": defs = DefDatabase<WorkTypeDef>.AllDefs; break;
                case "trait": defs = DefDatabase<TraitDef>.AllDefs; break;
                case "hediff": defs = DefDatabase<HediffDef>.AllDefs; break;
                case "ability": defs = DefDatabase<AbilityDef>.AllDefs; break;
                case "precept": defs = DefDatabase<PreceptDef>.AllDefs; break;
                case "meme": defs = DefDatabase<MemeDef>.AllDefs; break;
                case "title": defs = DefDatabase<RoyalTitleDef>.AllDefs; break;
                case "storyteller": defs = DefDatabase<StorytellerDef>.AllDefs; break;
                case "timeassignment": defs = DefDatabase<TimeAssignmentDef>.AllDefs; break;
                case "gene": defs = DefDatabase<GeneDef>.AllDefs; break;
                case "xenotype": defs = DefDatabase<XenotypeDef>.AllDefs; break;
                default: throw new ToolException("Unknown type '" + type + "'");
            }
            if (!string.IsNullOrEmpty(filter))
                defs = defs.Where(d => d.defName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                                    || (d.label != null && d.label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0));
            var list = defs.ToList();
            return new Dictionary<string, object>
            {
                { "total", list.Count },
                { "results", list.Take(limit).Select(d =>
                {
                    var o = new Dictionary<string, object> { { "defName", d.defName }, { "label", d.label } };
                    if (d is GeneDef || d is XenotypeDef) { string desc = null; try { desc = d is GeneDef gd ? gd.DescriptionFull : d.description; } catch { desc = d.description; } o["description"] = desc; }
                    if (d is ThingDef ntd) { var nn = ItemNotes.Get(ntd.defName); if (nn != null) o["item_notes"] = nn.Brief(); }
                    if (d is XenotypeDef xd && xd.genes != null) o["genes"] = xd.genes.Select(x => x.defName).ToList();
                    if (d is BuildableDef bd)
                    {
                        o["researched"] = bd.IsResearchFinished;
                        if (bd.designationCategory != null) o["category"] = bd.designationCategory.defName;
                        if (d is ThingDef td2 && td2.category == ThingCategory.Building) o["size"] = td2.size.x + "x" + td2.size.z;
                        if (d is TerrainDef) o["beauty"] = Math.Round(bd.GetStatValueAbstract(StatDefOf.Beauty));
                    }
                    return (object)o;
                }).ToList() }
            };
        }

        static object GetAlerts(Args a)
        {
            Util.Map();
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object root = Find.UIRoot;
            object readout = root?.GetType().GetField("alerts", F)?.GetValue(root);
            var active = readout?.GetType().GetField("activeAlerts", F)?.GetValue(readout) as System.Collections.IEnumerable;
            if (active == null) return "Alerts are not available (no game UI).";
            bool explain = a.Bool("explain", true);
            var list = new List<object>();
            foreach (object o in active)
            {
                if (!(o is Alert alert)) continue;
                var d = new Dictionary<string, object> { { "alert", alert.GetLabel() }, { "priority", alert.Priority.ToString() } };
                if (explain)
                {
                    try { d["explanation"] = alert.GetExplanation().ToString().StripTags(); }
                    catch { /* some modded alerts throw when explained off-screen */ }
                }
                list.Add(d);
            }
            return list;
        }

        static object SetSchedule(Args a)
        {
            Util.Map();
            string who = a.ReqStr("pawn");
            List<Pawn> pawns = who.Equals("all", StringComparison.OrdinalIgnoreCase)
                ? PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => p.timetable != null).ToList()
                : new List<Pawn> { Util.FindColonist(who) };
            TimeAssignmentDef assign = Util.Def<TimeAssignmentDef>(a.ReqStr("assignment"));
            var hours = new List<int>();
            foreach (string part in a.ReqStr("hours").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] r = part.Trim().Split('-');
                if (!int.TryParse(r[0], out int h0) || (r.Length > 1 && !int.TryParse(r[1], out _)))
                    throw new ToolException("Bad hours '" + part + "'. Use e.g. '0-5,22-23'");
                int h1 = r.Length > 1 ? int.Parse(r[1]) : h0;
                if (h0 < 0 || h1 > 23 || h1 < h0) throw new ToolException("Hours must be 0-23, low-high");
                for (int h = h0; h <= h1; h++) hours.Add(h);
            }
            var result = new Dictionary<string, object>();
            foreach (Pawn p in pawns)
            {
                if (p.timetable == null) continue;
                foreach (int h in hours) p.timetable.SetAssignment(h, assign);
                result[p.LabelShort] = string.Concat(Enumerable.Range(0, 24).Select(h => p.timetable.GetAssignment(h).defName.Substring(0, 1)));
            }
            return result;
        }

        static object GetIdeology(Args a)
        {
            Util.Map();
            if (!ModsConfig.IdeologyActive) return "The Ideology DLC is not active.";
            Ideo ideo = Faction.OfPlayer.ideos?.PrimaryIdeo;
            if (ideo == null) return "The colony has no ideoligion.";
            return new Dictionary<string, object>
            {
                { "name", ideo.name },
                { "culture", ideo.culture?.label },
                // 0.13.6: which animals the faith venerates (hunting/slaughtering them is a big mood hit).
                { "venerated_animals", ideo.VeneratedAnimals == null ? null : ideo.VeneratedAnimals.Select(t => (object)(t.label + " (" + t.defName + ")")).ToList() },
                { "memes", ideo.memes.Select(m => (object)(m.label + (m.category == MemeCategory.Structure ? " (structure)" : ""))).ToList() },
                { "precepts", ideo.PreceptsListForReading
                    .Where(p => !(p is Precept_Role) && p.def.visible)
                    .Select(p => (object)PreceptLine(p))
                    .ToList() },
                { "roles", ideo.RolesListForReading.Select(r => (object)new Dictionary<string, object>
                    {
                        { "role", r.Label }, { "defName", r.def.defName },
                        { "holders", SafeHolders(r) }
                    }).ToList() },
                { "colonists", PawnsFinder.AllMaps_FreeColonistsSpawned.Select(p => (object)new Dictionary<string, object>
                    {
                        { "name", p.LabelShort }, { "ideo", p.Ideo?.name },
                        { "certainty_pct", p.ideo == null ? (object)null : Util.Pct(p.ideo.Certainty) }
                    }).ToList() }
            };
        }

        /// <summary>"Slavery: acceptable (Slavery_Acceptable) [High]". Precept.Label is often just the issue name, so the
        /// def's own label carries the stance; named precepts (rituals, relics, buildings) keep their custom name.</summary>
        static string PreceptLine(Precept p)
        {
            string issue = p.def.issue?.LabelCap.ToString();
            string name = p.Label;
            string stance = p.def.label;
            string shown = (issue != null && string.Equals(name, p.def.issue.label, StringComparison.OrdinalIgnoreCase)) || string.IsNullOrEmpty(name)
                ? stance : name + (string.IsNullOrEmpty(stance) || stance == name ? "" : " – " + stance);
            return (issue != null ? issue + ": " : "") + shown + " (" + p.def.defName + ") [" + p.def.impact + "]";
        }

        static List<string> SafeHolders(Precept_Role r)
        {
            try { return r.ChosenPawns().Select(p => p.LabelShort).ToList(); }
            catch { return new List<string>(); }
        }

        static object AssignRole(Args a)
        {
            Util.Map();
            if (!ModsConfig.IdeologyActive) throw new ToolException("The Ideology DLC is not active");
            Pawn p = Util.FindColonist(a.ReqStr("pawn"));
            Ideo ideo = p.Ideo ?? throw new ToolException(p.LabelShort + " has no ideoligion");
            string key = a.ReqStr("role");
            Precept_Role role = ideo.RolesListForReading.FirstOrDefault(r =>
                string.Equals(r.Label, key, StringComparison.OrdinalIgnoreCase) || string.Equals(r.def.defName, key, StringComparison.OrdinalIgnoreCase));
            if (role == null)
                throw new ToolException("No role '" + key + "' in " + ideo.name + ". Roles: " + string.Join(", ", ideo.RolesListForReading.Select(r => r.Label)));
            if (a.Bool("remove"))
            {
                role.Unassign(p, true);
                return p.LabelShort + " is no longer " + role.Label;
            }
            if (!role.RequirementsMet(p)) throw new ToolException(p.LabelShort + " does not meet the requirements for " + role.Label);
            if (a.Bool("direct"))
            {
                Policy.RequireDev("assign_role direct=true (skips the role change ritual)");
                role.Assign(p, true);
                return p.LabelShort + " is now " + role.Label + " (assigned directly, no ritual)";
            }

            // The player path: select a ritual spot or altar, press 'Begin role change', pick the pawn and the role, Start.
            Precept_Ritual ritual = ideo.PreceptsListForReading.OfType<Precept_Ritual>().FirstOrDefault(r => r.def.defName == "RoleChange")
                ?? throw new ToolException(ideo.name + " has no role change ritual.");
            Map map = Find.CurrentMap;
            Thing spot;
            if (a.Has("spot_id"))
            {
                spot = map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == a.Int("spot_id"))
                    ?? throw new ToolException("No thing with id " + a.Int("spot_id"));
                if (!ritual.ShouldShowGizmo(new TargetInfo(spot))) throw new ToolException(spot.LabelCap + " cannot host a role change (use a ritual spot, ideogram or altar).");
            }
            else
            {
                spot = map.listerBuildings.allBuildingsColonist.Where(b => { try { return ritual.ShouldShowGizmo(new TargetInfo(b)); } catch { return false; } })
                    .OrderBy(b => b.Position.DistanceToSquared(p.Position)).FirstOrDefault()
                    ?? throw new ToolException("No ritual spot, ideogram or altar for a role change. Build a ritual spot first (it is free).");
            }

            var forced = new Dictionary<string, Pawn> { { "role_changer", p } };
            Window w = ritual.GetRitualBeginWindow(new TargetInfo(spot), null, null, null, forced, p);
            if (w == null) throw new ToolException("The game refused to open the role change dialog for " + p.LabelShort + ".");
            Find.WindowStack.Add(w);
            if (w is Dialog_BeginRitual dlg)
            {
                // The dialog's role picker; private in some versions, so call it by reflection.
                var setRole = typeof(Dialog_BeginRitual).GetMethod("SetRoleToChangeTo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (setRole != null) setRole.Invoke(dlg, new object[] { role });
                else (typeof(Dialog_BeginRitual).GetField("assignments", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(dlg) as RitualRoleAssignments)?.SetRoleChangeSelection(role);
            }
            string where = spot.LabelCap + " (" + spot.thingIDNumber + ") at " + Util.Cell(spot.Position);
            if (a.Bool("start"))
            {
                string res = WindowActionByLabel(w, "Start");
                return "Role change ritual for " + p.LabelShort + " -> " + role.Label + " started at " + where + ". " + res;
            }
            return "Opened the role change dialog at " + where + ": " + p.LabelShort + " -> " + role.Label +
                   ". Check it with inspect_window, then window_action action=Start to begin the ritual.";
        }

        static object ListAbilities(Args a)
        {
            Pawn p = Util.FindColonist(a.ReqStr("pawn"));
            var d = new Dictionary<string, object>();
            if (p.psychicEntropy != null && ModsConfig.RoyaltyActive)
            {
                d["psyfocus_pct"] = Util.Pct(p.psychicEntropy.CurrentPsyfocus);
                d["neural_heat"] = Math.Round(p.psychicEntropy.EntropyValue) + " / " + Math.Round(p.psychicEntropy.MaxEntropy);
            }
            d["abilities"] = (p.abilities?.AllAbilitiesForReading ?? new List<Ability>()).Select(ab =>
            {
                string reason = null;
                bool disabled;
                try { disabled = ab.GizmoDisabled(out reason); } catch { disabled = false; }
                return (object)new Dictionary<string, object>
                {
                    { "defName", ab.def.defName }, { "label", ab.def.label }, { "level", ab.def.level },
                    { "cooldown_ticks", ab.CooldownTicksRemaining },
                    { "usable_now", !disabled }, { "why_not", disabled ? reason?.StripTags() : null }
                };
            }).ToList();
            return d;
        }

        static object CastAbility(Args a)
        {
            Pawn p = Util.FindColonist(a.ReqStr("pawn"));
            string key = a.ReqStr("ability");
            Ability ab = p.abilities?.AllAbilitiesForReading.FirstOrDefault(x =>
                string.Equals(x.def.defName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(x.def.label, key, StringComparison.OrdinalIgnoreCase));
            if (ab == null) throw new ToolException(p.LabelShort + " has no ability '" + key + "'. Use list_abilities.");
            if (ab.GizmoDisabled(out string reason)) throw new ToolException(ab.def.label + " can't be used now: " + reason?.StripTags());

            LocalTargetInfo target;
            if (a.Has("target_pawn"))
            {
                string tp = a.Str("target_pawn");
                Pawn tgt = int.TryParse(tp, out int pid)
                    ? p.Map.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == pid)
                    : p.Map.mapPawns.AllPawnsSpawned.FirstOrDefault(x => string.Equals(x.LabelShort, tp, StringComparison.OrdinalIgnoreCase));
                if (tgt == null || !Policy.CanSee(p.Map, tgt.Position)) throw new ToolException("No visible pawn '" + tp + "' on this map");
                target = tgt;
            }
            else if (a.Has("target_id")) target = Util.FindThingById(p.Map, a.Int("target_id"));
            else if (a.Has("x") && a.Has("z"))
            {
                IntVec3 cell = Util.ReadCell(a);
                if (!Policy.CanSee(p.Map, cell)) throw new ToolException("That cell is under the fog of war");
                target = cell;
            }
            else target = p;

            if (ab.verb != null && !ab.verb.ValidateTarget(target, false))
                throw new ToolException("Invalid target for " + ab.def.label + " (out of range, line of sight, or wrong kind of target)");
            ab.QueueCastingJob(target, target);
            return p.LabelShort + " is casting " + ab.def.label + " on " + (target.HasThing ? target.Thing.LabelShort : Util.Cell(target.Cell));
        }
    }
}
