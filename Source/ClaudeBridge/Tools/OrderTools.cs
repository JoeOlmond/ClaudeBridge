using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> OrderTools()
        {
            // ------------------------------------------------------------- pawns

            yield return new Tool
            {
                Name = "set_work_priority",
                Description = "Set a colonist's priority for a work type (e.g. Cooking, Construction, Growing, Mining, Doctor, Hauling, Research). " +
                              "priority: 1 (highest) to 4, or 0 to disable. Turns on manual priorities if needed.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist short name or id", true),
                    Schema.Str("work_type", "WorkTypeDef defName or label", true),
                    Schema.Int("priority", "0-4", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    WorkTypeDef w = DefDatabase<WorkTypeDef>.GetNamedSilentFail(a.ReqStr("work_type"))
                        ?? DefDatabase<WorkTypeDef>.AllDefs.FirstOrDefault(x => string.Equals(x.labelShort, a.ReqStr("work_type"), StringComparison.OrdinalIgnoreCase) || string.Equals(x.label, a.ReqStr("work_type"), StringComparison.OrdinalIgnoreCase));
                    if (w == null) throw new ToolException("No work type '" + a.ReqStr("work_type") + "'. Valid: " + string.Join(", ", DefDatabase<WorkTypeDef>.AllDefs.Select(x => x.defName)));
                    int prio = a.ReqInt("priority");
                    if (prio < 0 || prio > 4) throw new ToolException("priority must be 0-4");
                    // The disabled-work cache can be stale right after a role change, so refresh it and also ask the ideo role directly.
                    p.Notify_DisabledWorkTypesChanged();
                    Precept_Role heldRole = ModsConfig.IdeologyActive ? p.Ideo?.GetRole(p) : null;
                    bool roleBlocks = heldRole != null && heldRole.DisabledWorkTypes.Contains(w);
                    if (prio > 0 && (p.WorkTypeIsDisabled(w) || roleBlocks))
                    {
                        string why = roleBlocks ? "their role " + heldRole.LabelCap + " forbids it" : string.Join("; ", p.GetReasonsForDisabledWorkType(w).Select(s => s.StripTags()));
                        throw new ToolException(p.LabelShort + " cannot do " + w.labelShort + (string.IsNullOrEmpty(why) ? "" : " (" + why + ")") +
                            ". Give it to someone else; if nobody can, check_colony will say so.");
                    }
                    // Any non-zero number needs manual priorities: with them off the game stores 3 for every enabled job
                    // (Maw: priority 1 reported "the game kept 3", priority 2 seemed to work).
                    bool turnedOn = false;
                    if (prio > 0 && !Find.PlaySettings.useWorkPriorities) { Find.PlaySettings.useWorkPriorities = true; turnedOn = true; }
                    p.workSettings.SetPriority(w, prio);
                    int actual = p.workSettings.GetPriority(w);
                    return p.LabelShort + ": " + w.defName + " = " + actual + (actual != prio ? " (the game kept " + actual + ", not " + prio + ")" : "") + (turnedOn ? " (manual priorities were off; turned them on)" : "");
                }
            };

            yield return new Tool
            {
                Name = "draft",
                Description = "Draft (combat control) or undraft a colonist. Drafted colonists stop working and obey move orders; they shoot enemies in range.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist short name or id", true), Schema.Bool("drafted", "true to draft, false to release", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    if (p.drafter == null) throw new ToolException(p.LabelShort + " cannot be drafted");
                    p.drafter.Drafted = a.Bool("drafted");
                    return p.LabelShort + (p.Drafted ? " drafted" : " undrafted");
                }
            };

            yield return new Tool
            {
                Name = "move_pawn",
                Description = "Order a drafted colonist to walk to a cell (drafts them if needed).",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist short name or id", true), Schema.Int("x", "x", true), Schema.Int("z", "z", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    IntVec3 c = Util.ReadCell(a);
                    if (!c.Standable(p.Map)) throw new ToolException("Cell " + Util.Cell(c) + " is not standable");
                    if (!p.CanReach(c, PathEndMode.OnCell, Danger.Deadly)) throw new ToolException(p.LabelShort + " cannot reach " + Util.Cell(c));
                    if (p.drafter != null && !p.Drafted) p.drafter.Drafted = true;
                    p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, c));
                    return p.LabelShort + " moving to " + Util.Cell(c);
                }
            };

            yield return new Tool
            {
                Name = "attack",
                Description = "Order a drafted colonist to attack a target pawn or thing by id (melee if no ranged weapon).",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist short name or id", true), Schema.Int("target_id", "Thing id from find_things / get_map_region", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    Thing target = Util.FindThingById(p.Map, a.ReqInt("target_id"));
                    if (p.drafter != null && !p.Drafted) p.drafter.Drafted = true;
                    bool ranged = p.equipment?.Primary != null && p.equipment.Primary.def.IsRangedWeapon;
                    Job job = JobMaker.MakeJob(ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, target);
                    p.jobs.TryTakeOrderedJob(job);
                    return p.LabelShort + (ranged ? " shooting " : " meleeing ") + target.LabelShort;
                }
            };

            // ------------------------------------------------------------- designations

            yield return new Tool
            {
                Name = "designate",
                Description = "Mark a rectangle (x,z to x2,z2) for work, exactly like the Orders menu: mine, chop (trees), cut (all plants), " +
                              "harvest (ripe crops/bushes), hunt, tame, deconstruct, haul, cancel. Only valid cells are marked. " +
                              "Rock chunks are NEVER hauled unless they carry a haul order: use order=haul only=chunks (with a rectangle or area=home) " +
                              "to mark every loose chunk there that is not already in a stockpile. area=home works for any order and covers the whole home area.",
                InputSchema = Schema.Of(
                    Schema.Enum("order", "Order type", true, "mine", "chop", "cut", "harvest", "hunt", "tame", "deconstruct", "haul", "cancel"),
                    Schema.Int("x", "Corner x (not needed with area=home)"), Schema.Int("z", "Corner z (not needed with area=home)"),
                    Schema.Int("x2", "Opposite corner x (default x)"), Schema.Int("z2", "Opposite corner z (default z)"),
                    Schema.Enum("only", "haul: chunks = only rock/slag chunks (skips chunks already stored); items = only items, not buildings", false, "chunks", "items"),
                    Schema.Enum("area", "home = the whole home area instead of a rectangle", false, "home"),
                    Schema.Str("target_id", "One thing (or a comma list of ids) instead of a rectangle: an animal to hunt/tame, a tree to chop, a building to deconstruct, an item to haul")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    string order = a.ReqStr("order").ToLowerInvariant();
                    string only = (a.Str("only") ?? "").ToLowerInvariant();
                    bool home = string.Equals(a.Str("area"), "home", StringComparison.OrdinalIgnoreCase);
                    if (a.Has("target_id")) return DesignateThings(map, order, a.Str("target_id"));
                    if (!home && !(a.Has("x") && a.Has("z"))) throw new ToolException("Give x and z (and x2, z2) for a rectangle, area=home, or target_id.");
                    List<IntVec3> cells = home ? map.areaManager.Home.ActiveCells.ToList()
                                               : Util.ReadRect(a, only == "" ? 4000 : 62500).Cells.ToList();
                    if (cells.Count == 0) throw new ToolException("The home area is empty.");

                    if (only != "")
                    {
                        if (order != "haul") throw new ToolException("only= works with order=haul.");
                        var hauler = new Designator_Haul();
                        int marked = 0, already = 0, stored = 0;
                        Thing sample = null;
                        var seen = new HashSet<Thing>();
                        foreach (IntVec3 c in cells)
                        {
                            if (!c.InBounds(map) || !Policy.CanSee(map, c)) continue;
                            foreach (Thing t in c.GetThingList(map).ToList())
                            {
                                if (!seen.Add(t) || t.def.category != ThingCategory.Item) continue;
                                if (only == "chunks" && !ChunkUtil.IsChunk(t.def)) continue;
                                if (map.designationManager.DesignationOn(t, DesignationDefOf.Haul) != null) { already++; continue; }
                                if (t.IsInValidStorage()) { stored++; continue; }
                                if (!hauler.CanDesignateThing(t).Accepted) continue;
                                hauler.DesignateThing(t);
                                if (sample == null) sample = t;
                                marked++;
                            }
                        }
                        string note = "";
                        if (sample != null && !map.zoneManager.AllZones.OfType<Zone_Stockpile>().Any(z => z.settings.AllowedToAccept(sample)))
                            note = " WARNING: no stockpile accepts these; colonists will just drop them nearby. Create one: create_zone type=dumping chunks_only=true.";
                        return "Marked " + marked + " " + (only == "chunks" ? "chunks" : "items") + " for hauling (" + already + " already marked, " + stored + " already in storage)." + note;
                    }

                    CellRect bounds = CellRect.FromCellList(cells);
                    if (order == "cancel")
                    {
                        if (home) throw new ToolException("cancel needs a rectangle.");
                        return CancelOrders(map, bounds);
                    }
                    Designator des = MakeDesignator(order);
                    int msgBefore = MessageLog.LatestSeq;
                    int before = CountDesignations(map, bounds), bBefore = CountBuildings(map, bounds);
                    des.DesignateMultiCell(cells);
                    int after = CountDesignations(map, bounds), bAfter = CountBuildings(map, bounds);
                    string refusal = GameRefusals(msgBefore);
                    return "Added " + Math.Max(0, after - before) + " order(s); " + after + " order(s) in that area now" +
                           (bBefore != bAfter ? "; buildings: " + bBefore + " -> " + bAfter + (Policy.GodMode ? " (god mode acts instantly)" : " (buildings with no work to remove go at once)") : "") +
                           (order == "haul" ? " (tip: only=chunks marks just the rock chunks)" : "") +
                           (refusal != null ? ". GAME REFUSED OR WARNED: " + refusal : "");
                }
            };

            yield return new Tool
            {
                Name = "set_forbidden",
                Description = "Forbid or allow (unforbid) items: in a rectangle (x,z..x2,z2), the whole visible map (all=true), or by id (ids=). " +
                              "def= limits it to one ThingDef. Items dropped by raiders, pods and crash sites start forbidden: set_forbidden forbidden=false all=true is the wake-up sweep.",
                InputSchema = Schema.Of(
                    Schema.Bool("forbidden", "true to forbid, false to allow", true),
                    Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"),
                    Schema.Int("x2", "Opposite corner x"), Schema.Int("z2", "Opposite corner z"),
                    Schema.Bool("all", "Every visible item on the map (no rectangle)"),
                    Schema.Str("ids", "Comma list of item ids"),
                    Schema.Str("def", "Only this ThingDef (defName)"),
                    Schema.Bool("include_corpses", "all=true: also corpses (default false)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    bool forbid = a.Bool("forbidden");
                    var changed = new Dictionary<string, int[]>();
                    int already = 0;
                    ThingDef only = a.Has("def") ? Util.Def<ThingDef>(a.Str("def")) : null;
                    bool corpses = a.Bool("include_corpses");
                    IEnumerable<Thing> pool;
                    if (a.Has("ids"))
                        pool = a.Str("ids").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => Util.FindThingById(map, int.Parse(s.Trim()))).ToList();
                    else if (a.Bool("all"))
                        pool = map.listerThings.AllThings.Where(t => t.Spawned && t.def.category == ThingCategory.Item && Policy.CanSee(map, t.Position)
                                                                    && (corpses || !(t is Corpse))).ToList();
                    else
                    {
                        if (!a.Has("x") || !a.Has("z")) throw new ToolException("Give x,z (x2,z2) for a rectangle, all=true for the whole map, or ids=.");
                        pool = Util.ReadRect(a).Cells.SelectMany(c => c.GetThingList(map).ToList()).ToList();
                    }
                    foreach (Thing t in pool)
                            if (t.def.category == ThingCategory.Item && t.def.HasComp(typeof(CompForbiddable)) && (only == null || t.def == only))
                            {
                                if (t.IsForbidden(Faction.OfPlayer) == forbid) { already++; continue; }
                                t.SetForbidden(forbid, warnOnFail: false);
                                int[] e;
                                if (!changed.TryGetValue(t.def.defName, out e)) { e = new int[2]; changed[t.def.defName] = e; }
                                e[0]++;
                                e[1] += t.stackCount;
                            }
                    int stacks = changed.Values.Sum(v => v[0]);
                    return (forbid ? "Forbade " : "Allowed ") + stacks + " stacks (" +
                           string.Join(", ", changed.OrderByDescending(k => k.Value[1]).Take(12).Select(k => k.Key + " x" + k.Value[1])) + ")" +
                           (already > 0 ? "; " + already + " stacks there were already " + (forbid ? "forbidden" : "allowed") : "");
                }
            };

            yield return new Tool
            {
                Name = "assign_owner",
                Description = "Assign a colonist as owner of a bed or throne (thing id). Royal rooms only count a throne assigned to the titled pawn.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist short name or id", true), Schema.Int("thing_id", "Bed or throne id", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    Thing t = Util.FindThingById(p.Map, a.ReqInt("thing_id"));
                    if (t is Building_Throne throne) { p.ownership.ClaimThrone(throne); return p.LabelShort + " now owns " + throne.LabelCap; }
                    if (t is Building_Bed bed) { p.ownership.ClaimBedIfNonMedical(bed); return p.LabelShort + " now owns " + bed.LabelCap; }
                    throw new ToolException(t.LabelCap + " is not a bed or throne");
                }
            };

            // ------------------------------------------------------------- building

            yield return new Tool
            {
                Name = "list_buildable",
                Description = "Buildings and furniture the colony can build now (research done), grouped by architect category. " +
                              "Pass category (e.g. Structure, Furniture, Production, Power, Security, Temperature, Misc) to see one group with costs.",
                InputSchema = Schema.Of(Schema.Str("category", "DesignationCategoryDef defName; omit for a list of categories")),
                Handler = a =>
                {
                    var defs = DefDatabase<ThingDef>.AllDefs.Where(d => d.BuildableByPlayer && d.IsResearchFinished && d.designationCategory != null);
                    string cat = a.Str("category");
                    if (string.IsNullOrEmpty(cat))
                        return defs.GroupBy(d => d.designationCategory.defName)
                                   .ToDictionary(g => g.Key, g => (object)g.Select(d => d.defName).ToList());
                    return defs.Where(d => string.Equals(d.designationCategory.defName, cat, StringComparison.OrdinalIgnoreCase))
                        .Select(d => new Dictionary<string, object>
                        {
                            { "defName", d.defName }, { "label", d.LabelCap.ToString() },
                            { "size", d.size.x + "x" + d.size.z },
                            { "stuff", d.MadeFromStuff ? d.stuffCategories.Select(s => s.defName).ToList() : null },
                            { "stuff_amount", d.MadeFromStuff ? (object)d.CostStuffCount : null },
                            { "cost", d.CostList?.Select(c => c.thingDef.defName + " x" + c.count).ToList() },
                            { "work", Math.Round(d.GetStatValueAbstract(StatDefOf.WorkToBuild)) }
                        }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "place_blueprint",
                Description = "Place construction blueprints directly (for one-off items; use plans for whole structures). " +
                              "Colonists with Construction enabled build them. With god mode on, builds instantly. " +
                              "rotation 0=north 1=east 2=south 3=west, or face_x/face_z to face a point. stuff = material. " + Shapes.Help,
                InputSchema = Schema.Of(PlaceBlueprintProps()),
                Handler = PlaceBlueprint
            };

            yield return new Tool
            {
                Name = "build_roof",
                Description = "Roof (or un-roof) a rectangle. With god mode on this is instant; otherwise it marks the 'build roof' / 'no roof' area " +
                              "and colonists do the work. Roofs need walls or columns within 6 cells to stay up.",
                InputSchema = Schema.Of(
                    Schema.Int("x", "Corner x", true), Schema.Int("z", "Corner z", true),
                    Schema.Int("x2", "Opposite corner x"), Schema.Int("z2", "Opposite corner z"),
                    Schema.Bool("remove", "true to remove roof instead")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    CellRect rect = Util.ReadRect(a);
                    bool remove = a.Bool("remove");
                    int n = 0;
                    foreach (IntVec3 c in rect.Cells)
                    {
                        if (Policy.GodMode)
                            map.roofGrid.SetRoof(c, remove ? null : RoofDefOf.RoofConstructed);
                        else
                        {
                            map.areaManager.BuildRoof[c] = !remove;
                            map.areaManager.NoRoof[c] = remove;
                        }
                        n++;
                    }
                    return (Policy.GodMode ? (remove ? "Removed roof on " : "Roofed ") : (remove ? "Marked no-roof on " : "Marked build-roof on ")) + n + " cells";
                }
            };

            yield return new Tool
            {
                Name = "create_zone",
                Description = "Create a stockpile or growing zone over a rectangle. For growing, plant = ThingDef defName (Plant_Rice, Plant_Potato, Plant_Corn, Plant_Healroot...). " +
                              "chunks_only=true makes a stockpile/dumping zone that accepts only rock and slag chunks (a new dumping zone does not take chunks by default). " +
                              "Remember chunks still need designate order=haul only=chunks before anyone carries them.",
                InputSchema = Schema.Of(
                    Schema.Enum("type", "Zone type", true, "stockpile", "dumping", "growing"),
                    Schema.Int("x", "Corner x", true), Schema.Int("z", "Corner z", true),
                    Schema.Int("x2", "Opposite corner x", true), Schema.Int("z2", "Opposite corner z", true),
                    Schema.Str("plant", "Plant defName for growing zones"),
                    Schema.Bool("chunks_only", "Stockpile/dumping: accept only chunks"),
                    Schema.Str("name", "Name for the new zone (default: the game's numbered name)")),
                Handler = CreateZone
            };

            // ------------------------------------------------------------- bills & research

            yield return new Tool
            {
                Name = "add_bill",
                Description = "Add a production bill to a workbench (id from list_workbenches). mode: forever, count (do N times), until (until you have N).",
                InputSchema = Schema.Of(
                    Schema.Int("workbench_id", "Workbench thing id", true),
                    Schema.Str("recipe", "RecipeDef defName from list_workbenches", true),
                    Schema.Enum("mode", "Repeat mode (default forever)", false, "forever", "count", "until"),
                    Schema.Int("count", "N for count/until modes")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    Thing t = Util.FindThingById(map, a.ReqInt("workbench_id"));
                    if (!(t is IBillGiver giver)) throw new ToolException(t.LabelCap + " does not take bills");
                    RecipeDef recipe = Util.Def<RecipeDef>(a.ReqStr("recipe"));
                    if (!t.def.AllRecipes.Contains(recipe)) throw new ToolException(t.LabelCap + " cannot do " + recipe.defName);
                    if (!recipe.AvailableNow) throw new ToolException(recipe.defName + " is not available yet (research?)");
                    Bill bill = recipe.MakeNewBill();
                    string modeNote = "";
                    if (bill is Bill_Production bp)
                    {
                        // A count with no mode means "do it N times" (Mechanitor run: count=1 without mode made three Forever gestation bills).
                        string mode = a.Str("mode", a.Has("count") ? "count" : "forever").ToLowerInvariant();
                        int count = Math.Max(1, a.Int("count", 1));
                        switch (mode)
                        {
                            case "count": bp.repeatMode = BillRepeatModeDefOf.RepeatCount; bp.repeatCount = count; modeNote = " [do " + count + " time(s)]"; break;
                            case "until": bp.repeatMode = BillRepeatModeDefOf.TargetCount; bp.targetCount = count; modeNote = " [until you have " + count + "]"; break;
                            default: bp.repeatMode = BillRepeatModeDefOf.Forever; modeNote = " [FOREVER: repeats until removed]"; break;
                        }
                    }
                    giver.BillStack.AddBill(bill);
                    return "Added bill '" + bill.LabelCap + "'" + modeNote + " to " + t.LabelCap + " (id " + t.thingIDNumber + ")";
                }
            };

            yield return new Tool
            {
                Name = "remove_bill",
                Description = "Remove a bill from a workbench by its index in list_workbenches (0-based).",
                InputSchema = Schema.Of(Schema.Int("workbench_id", "Workbench thing id", true), Schema.Int("index", "Bill index", true)),
                Handler = a =>
                {
                    Thing t = Util.FindThingById(Util.Map(), a.ReqInt("workbench_id"));
                    if (!(t is IBillGiver giver)) throw new ToolException(t.LabelCap + " does not take bills");
                    int i = a.ReqInt("index");
                    if (i < 0 || i >= giver.BillStack.Count) throw new ToolException("No bill at index " + i);
                    Bill bill = giver.BillStack[i];
                    giver.BillStack.Delete(bill);
                    return "Removed " + bill.LabelCap;
                }
            };

            yield return new Tool
            {
                Name = "set_research",
                Description = "Set the current research project (defName from get_research).",
                InputSchema = Schema.Of(Schema.Str("project", "ResearchProjectDef defName", true)),
                Handler = a =>
                {
                    Util.Map();
                    ResearchProjectDef r = Util.Def<ResearchProjectDef>(a.ReqStr("project"));
                    if (r.IsFinished) throw new ToolException(r.defName + " is already finished");
                    if (!r.CanStartNow) throw new ToolException(r.defName + " cannot be started yet: " + string.Join("; ", Tools.ResearchBlockers(r)));
                    Find.ResearchManager.SetCurrentProject(r);
                    return "Researching " + r.LabelCap;
                }
            };
        }

        /// <summary>Cancel designations, blueprints and frames in a rectangle. Unlike the game's cancel tool in god mode,
        /// this never removes finished buildings.</summary>
        static object CancelOrders(Map map, CellRect rect)
        {
            int des = 0, bps = 0, frames = 0;
            var seen = new HashSet<Thing>();
            foreach (IntVec3 c in rect.Cells)
            {
                if (!Policy.CanSee(map, c)) continue;
                foreach (Designation d in map.designationManager.AllDesignationsAt(c).ToList()) { map.designationManager.RemoveDesignation(d); des++; }
                foreach (Thing t in c.GetThingList(map).ToList())
                {
                    if (!seen.Add(t)) continue;
                    foreach (Designation d in map.designationManager.AllDesignationsOn(t).ToList()) { map.designationManager.RemoveDesignation(d); des++; }
                    if (t.Faction != Faction.OfPlayer) continue;
                    if (t is Blueprint) { t.Destroy(DestroyMode.Cancel); bps++; }
                    else if (t is Frame) { t.Destroy(DestroyMode.Cancel); frames++; }
                }
            }
            return "Cancelled " + des + " order(s), " + bps + " blueprint(s), " + frames + " frame(s) (materials in frames are dropped). Buildings are never removed by cancel.";
        }

        /// <summary>Messages the game showed since seq (refusals like 'requires level 7 in Animals'), or null.</summary>
        static string GameRefusals(int sinceSeq)
        {
            try
            {
                MessageLog.Poll();
                var msgs = MessageLog.Since(sinceSeq).Select(m => (m["text"] ?? "").ToString()).Where(t => t.Length > 0).Distinct().Take(4).ToList();
                return msgs.Count == 0 ? null : string.Join(" | ", msgs);
            }
            catch { return null; }
        }

        /// <summary>designate with target_id: the same designator a click on that one thing uses, with the game's reason when it refuses.</summary>
        static object DesignateThings(Map map, string order, string ids)
        {
            Designator des = MakeDesignator(order);
            var done = new List<string>();
            var refused = new List<string>();
            int msgBefore = MessageLog.LatestSeq;
            foreach (string raw in ids.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(raw.Trim(), out int id)) throw new ToolException("target_id must be thing ids (comma list), got '" + raw + "'");
                Thing t = Util.FindThingById(map, id);
                AcceptanceReport r = des.CanDesignateThing(t);
                if (!r.Accepted)
                {
                    refused.Add(Clean(t.LabelShort) + " (" + id + "): " + (string.IsNullOrEmpty(r.Reason) ? "the game does not allow '" + order + "' on it" : Clean(r.Reason)));
                    continue;
                }
                int before = map.designationManager.AllDesignationsOn(t).Count();
                des.DesignateThing(t);
                int after = t.Spawned ? map.designationManager.AllDesignationsOn(t).Count() : 0;
                done.Add(Clean(t.LabelShort) + " (" + id + ")" + (after > before ? "" : t.Spawned ? " (no new order: already designated?)" : " (removed at once)"));
            }
            string game = GameRefusals(msgBefore);
            var res = new Dictionary<string, object> { { "order", order }, { "designated", done } };
            if (refused.Count > 0) res["refused"] = refused;
            if (game != null) res["game_says"] = game;
            if (done.Count == 0 && refused.Count > 0) throw new ToolException("Nothing designated. " + string.Join("; ", refused) + (game != null ? " Game: " + game : ""));
            return res;
        }

        static int CountDesignations(Map map, CellRect rect)
        {
            // Each designation once: AllDesignationsAt already includes designations on things standing there,
            // so adding AllDesignationsOn counted a hunted animal twice ('0 -> 2' for one animal).
            var seen = new HashSet<Designation>();
            foreach (IntVec3 c in rect.Cells)
            {
                foreach (Designation d in map.designationManager.AllDesignationsAt(c)) seen.Add(d);
                foreach (Thing t in c.GetThingList(map))
                    if (t.Position == c) foreach (Designation d in map.designationManager.AllDesignationsOn(t)) seen.Add(d);
            }
            return seen.Count;
        }

        static int CountBlueprints(Map map, CellRect rect)
        {
            var seen = new HashSet<Thing>();
            foreach (IntVec3 c in rect.Cells)
                foreach (Thing t in c.GetThingList(map))
                    if (t is Blueprint || t is Frame) seen.Add(t);
            return seen.Count;
        }

        static int CountBuildings(Map map, CellRect rect)
        {
            var seen = new HashSet<Thing>();
            foreach (IntVec3 c in rect.Cells)
                foreach (Thing t in c.GetThingList(map))
                    if (t.def.category == ThingCategory.Building) seen.Add(t);
            return seen.Count;
        }

        static Designator MakeDesignator(string order)
        {
            switch (order.ToLowerInvariant())
            {
                case "mine": return new Designator_Mine();
                case "chop": return new Designator_PlantsHarvestWood();
                case "cut": return new Designator_PlantsCut();
                case "harvest": return new Designator_PlantsHarvest();
                case "hunt": return new Designator_Hunt();
                case "tame": return new Designator_Tame();
                case "deconstruct": return new Designator_Deconstruct();
                case "haul": return new Designator_Haul();
                case "cancel": return new Designator_Cancel();
                default: throw new ToolException("Unknown order '" + order + "'");
            }
        }

        static Dictionary<string, object>[] PlaceBlueprintProps()
        {
            var props = new List<Dictionary<string, object>>
            {
                Schema.Str("def", "ThingDef or TerrainDef defName, e.g. Wall, Door, Bed, Campfire, WoodPlankFloor", true),
                Schema.Str("stuff", "Material defName"),
                Schema.Int("rotation", "0-3"),
                Schema.Int("face_x", "Face this x (with face_z)"), Schema.Int("face_z", "Face this z"),
                Schema.Bool("instant", "Build instantly (god mode only; default on in god mode)"),
                Schema.Enum("quality", "Quality for instant builds", false, "awful", "poor", "normal", "good", "excellent", "masterwork", "legendary"),
                Schema.Bool("replace", "Instant mode: allow overwriting existing buildings"),
                Schema.Bool("force", "Allow this blueprint to replace a different blueprint or frame already placed in its footprint (refused by default; a door into a wall or the same building again is always fine)")
            };
            props.AddRange(Shapes.SchemaProps());
            return props.ToArray();
        }

        static object PlaceBlueprint(Args a)
        {
            Map map = Util.Map();
            BuildableDef def = Builder.ResolveBuildable(a.ReqStr("def"));
            ThingDef stuff = Builder.ResolveStuff(def, a.Str("stuff"));
            List<IntVec3> cells = Shapes.FromArgs(a);
            if (cells.Count > 1500) throw new ToolException("Too many cells (" + cells.Count + "), max 1500. Use a plan for big builds.");
            if (a.Bool("replace")) Policy.RequireGod("replace=true");

            bool god = Policy.GodMode;
            bool instant = a.Bool("instant", god);
            if (instant) Policy.RequireGod("instant=true");
            QualityCategory quality = Builder.ParseQuality(a.Str("quality", "normal"));
            bool face = a.Has("face_x") && a.Has("face_z");
            int baseRot = a.Int("rotation", 0);

            int placed = 0;
            var failures = new List<string>();
            foreach (IntVec3 c in cells)
            {
                Rot4 rot = Builder.ParseRot(face ? Shapes.FacingRot(c, a.Int("face_x"), a.Int("face_z")) : baseRot);
                if (Builder.TryPlace(map, def, c, rot, stuff, quality, instant, a.Bool("replace"), out string failure, a.Bool("force"))) placed++;
                else failures.Add(Util.Cell(c) + ": " + failure);
            }

            var result = new Dictionary<string, object>
            {
                { instant ? "built" : "placed", placed }, { "def", def.defName }, { "stuff", stuff?.defName }
            };
            if (failures.Count > 0)
            {
                result["failed"] = failures.Count;
                result["failures"] = failures.Take(15).ToList();
            }
            return result;
        }

        static object CreateZone(Args a)
        {
            Map map = Util.Map();
            CellRect rect = Util.ReadRect(a, 2500);
            string type = a.ReqStr("type").ToLowerInvariant();

            ThingDef plant = null;
            if (type == "growing" && a.Has("plant"))
            {
                plant = Util.Def<ThingDef>(a.Str("plant"));
                if (plant.plant == null) throw new ToolException(plant.defName + " is not a plant");
            }

            Designator des;
            switch (type)
            {
                case "stockpile": des = new Designator_ZoneAddStockpile_Resources(); break;
                case "dumping": des = new Designator_ZoneAddStockpile_Dumping(); break;
                case "growing": des = new Designator_ZoneAdd_Growing(); break;
                default: throw new ToolException("Unknown zone type '" + type + "'");
            }

            // Zone designators extend the selected zone, so make sure nothing is selected.
            Find.Selector.ClearSelection();
            var valid = rect.Cells.Where(c => des.CanDesignateCell(c).Accepted).ToList();
            if (valid.Count == 0) throw new ToolException("No valid cells for a " + type + " zone in that rectangle (blocked, fogged, already zoned, or infertile)");
            des.DesignateMultiCell(valid);

            Zone zone = map.zoneManager.ZoneAt(valid[0]);
            if (zone != null && a.Has("name"))
            {
                string nm = a.Str("name");
                if (map.zoneManager.AllZones.Any(z => z != zone && string.Equals(z.label, nm, StringComparison.OrdinalIgnoreCase))) throw new ToolException("A zone named " + nm + " already exists (the zone was created as " + zone.label + ").");
                zone.label = nm;
            }
            if (zone is Zone_Growing g && plant != null) g.SetPlantDefToGrow(plant);
            bool chunksOnly = a.Bool("chunks_only");
            if (chunksOnly)
            {
                if (!(zone is Zone_Stockpile sp)) throw new ToolException("chunks_only needs type=stockpile or dumping (the zone was still created: " + zone?.label + ")");
                sp.settings.filter.SetDisallowAll();
                foreach (ThingDef d in DefDatabase<ThingDef>.AllDefs)
                    if (ChunkUtil.IsChunk(d)) sp.settings.filter.SetAllow(d, true);
            }

            return new Dictionary<string, object>
            {
                { "zone", zone?.label }, { "cells", zone?.CellCount ?? 0 }, { "skipped_cells", rect.Area - valid.Count },
                { "plant", (zone as Zone_Growing)?.GetPlantDefToGrow()?.defName },
                { "accepts_chunks", (zone as Zone_Stockpile)?.settings.filter.AllowedThingDefs.Any(ChunkUtil.IsChunk) },
                { "chunks_only", chunksOnly ? (object)true : null }
            };
        }
    }
}
