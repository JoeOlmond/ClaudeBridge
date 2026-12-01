using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// The plan (design) system: draw a structure with shape tools, preview it against the real map
    /// (validity + cost), adjust, then apply it in one go. Nothing touches the map until plan_apply.
    /// </summary>
    public static partial class Tools
    {
        const string PlanSymbolsThings = "ABEFGIJKLMNOPQRSUVWYZ0123456789";   // avoids map glyphs C D H T X
        const string PlanSymbolsFloors = "cefhjklmnoqrtuvwxyz";               // avoids map glyphs a b g i p s

        static IEnumerable<Tool> PlanTools()
        {
            yield return new Tool
            {
                Name = "plan_new",
                Description = "Start a new plan (a design that is NOT placed on the map yet). Draw into it with plan_add, check it with plan_view, " +
                              "build it with plan_apply. Plans are saved and can be reused as templates (plan_apply with an offset).",
                InputSchema = Schema.Of(Schema.Str("name", "Plan name", true), Schema.Str("notes", "What it is for"),
                                        Schema.Bool("overwrite", "Replace an existing plan with this name")),
                Handler = a =>
                {
                    string name = a.ReqStr("name");
                    if (PlanStore.All.ContainsKey(name) && !a.Bool("overwrite"))
                        throw new ToolException("A plan named '" + name + "' already exists (overwrite=true to replace it)");
                    PlanStore.All[name] = new Plan { name = name, notes = a.Str("notes") };
                    PlanStore.Save();
                    return "Created plan '" + name + "'";
                }
            };

            var addProps = new List<Dictionary<string, object>>
            {
                Schema.Str("name", "Plan name", true),
                Schema.Str("def", "Building or floor defName (Wall, Door, Bed, GoldTile...), a comma list to pick one at random per cell " +
                                  "(e.g. 'PlantPot,SculptureSmall' or 'TileMarble,TileGranite' for mixed floors), or 'roof'", true),
                Schema.Str("stuff", "Material defName (BlocksMarble, Steel, WoodLog, Gold...)"),
                Schema.Int("rotation", "0=north 1=east 2=south 3=west (default 0)"),
                Schema.Bool("random_rotation", "Random rotation per item"),
                Schema.Int("face_x", "Rotate each item to face this x (with face_z)"),
                Schema.Int("face_z", "Rotate each item to face this z"),
                Schema.Enum("quality", "Quality when built instantly in god mode", false, "awful", "poor", "normal", "good", "excellent", "masterwork", "legendary")
            };
            addProps.Add(Schema.Bool("force", "Allow this drawing to remove already-planned buildings it overlaps (refused by default)"));
            addProps.AddRange(Shapes.SchemaProps());

            yield return new Tool
            {
                Name = "plan_add",
                Description = "Draw into a plan with a shape. A Door drawn onto a planned wall takes that cell, and drawing the same building again is fine. " +
                              "Anything else that would overlap and remove an already-planned building (a bench over a wall, a bed over a table) is REFUSED and " +
                              "nothing is drawn, unless force=true. Floors and roof are separate layers. " + Shapes.Help,
                InputSchema = Schema.Of(addProps.ToArray()),
                Handler = PlanAdd
            };

            var eraseProps = new List<Dictionary<string, object>>
            {
                Schema.Str("name", "Plan name", true),
                Schema.Enum("layer", "What to erase (default all). furniture = buildings except walls, doors, fences and columns", false, "all", "things", "furniture", "floors", "roof"),
                Schema.Bool("force", "Allow erasing walls, doors, fences and columns with layer all/things (refused by default)")
            };
            eraseProps.AddRange(Shapes.SchemaProps());

            yield return new Tool
            {
                Name = "plan_erase",
                Description = "Erase part of a plan using any shape. Buildings are removed if any cell of their footprint is erased. " +
                              "Use layer=furniture to move furniture without touching the shell; erasing walls or doors needs force=true.",
                InputSchema = Schema.Of(eraseProps.ToArray()),
                Handler = a =>
                {
                    Plan p = PlanStore.Get(a.ReqStr("name"));
                    string layer = a.Str("layer", "all").ToLowerInvariant();
                    if (layer == "floor") layer = "floors";
                    if (layer != "all" && layer != "things" && layer != "furniture" && layer != "floors" && layer != "roof")
                        throw new ToolException("Unknown layer '" + layer + "'. Valid layers: all (default), things (buildings and furniture, walls included), furniture (no walls/doors), floors, roof.");
                    var cells = new HashSet<long>(Shapes.FromArgs(a).Select(c => Shapes.Key(c.x, c.z)));
                    int t = 0, f = 0, r = 0;
                    string wallNote = "";
                    if (layer == "all" || layer == "things" || layer == "furniture")
                    {
                        var occ = p.Occupancy();
                        var victims = new HashSet<long>(cells.Where(occ.ContainsKey).Select(k => occ[k]));
                        Func<long, bool> isShell = v => IsShellPiece((BuildableDef)DefDatabase<ThingDef>.GetNamedSilentFail(p.things[v].def));
                        if (layer == "furniture") victims.RemoveWhere(v => isShell(v));
                        else if (!a.Bool("force"))
                        {
                            var shell = victims.Where(isShell).Select(v => p.things[v].def + "@" + p.things[v].x + "," + p.things[v].z).ToList();
                            if (shell.Count > 0)
                                throw new ToolException("Nothing erased: this would remove " + shell.Count + " wall/door piece(s) (" + string.Join(", ", shell.Take(10)) +
                                    "). Use layer=furniture to erase only furniture, or force=true to erase the shell too.");
                        }
                        foreach (long v in victims) if (p.things.Remove(v)) t++;
                        if (t > 0 && layer != "furniture") wallNote = " (walls and doors included; plan_view to check the outline)";
                    }
                    if (layer == "all" || layer == "floors") foreach (long k in cells) if (p.floors.Remove(k)) f++;
                    if (layer == "all" || layer == "roof") foreach (long k in cells) if (p.roof.Remove(k)) r++;
                    PlanStore.Save();
                    return "Erased " + t + " buildings, " + f + " floor cells, " + r + " roof cells" + wallNote;
                }
            };

            yield return new Tool
            {
                Name = "plan_transform",
                Description = "Move, rotate (clockwise 90/180/270) and/or mirror a whole plan. Rotation and mirroring pivot on the plan's " +
                              "center unless pivot_x/pivot_z are given; item rotations follow. Even-sized furniture can shift a cell; check plan_view.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Plan name", true),
                    Schema.Int("dx", "Move along x"), Schema.Int("dz", "Move along z"),
                    Schema.Int("rotate", "Clockwise degrees: 0, 90, 180, 270"),
                    Schema.Enum("mirror", "Mirror across the vertical (x) or horizontal (z) axis", false, "none", "x", "z"),
                    Schema.Int("pivot_x", "Pivot x"), Schema.Int("pivot_z", "Pivot z")),
                Handler = a =>
                {
                    Plan p = PlanStore.Get(a.ReqStr("name"));
                    if (p.Empty) throw new ToolException("Plan is empty");
                    CellRect b = p.Bounds();
                    int deg = a.Int("rotate", 0);
                    if (deg % 90 != 0) throw new ToolException("rotate must be a multiple of 90");
                    string mirror = a.Str("mirror", "none").ToLowerInvariant();
                    p.Transform(a.Int("dx"), a.Int("dz"), deg / 90, mirror == "x", mirror == "z",
                        a.Int("pivot_x", (b.minX + b.maxX) / 2), a.Int("pivot_z", (b.minZ + b.maxZ) / 2));
                    PlanStore.Save();
                    CellRect nb = p.Bounds();
                    return "Transformed '" + p.name + "'. New bounds x " + nb.minX + ".." + nb.maxX + ", z " + nb.minZ + ".." + nb.maxZ;
                }
            };

            yield return new Tool
            {
                Name = "plan_copy",
                Description = "Duplicate a plan under a new name (e.g. to keep a template and edit the copy).",
                InputSchema = Schema.Of(Schema.Str("name", "Source plan", true), Schema.Str("new_name", "New plan name", true)),
                Handler = a =>
                {
                    Plan src = PlanStore.Get(a.ReqStr("name"));
                    string nn = a.ReqStr("new_name");
                    Plan copy = Plan.FromJson((Dictionary<string, object>)Json.Parse(Json.Serialize(src.ToJson())));
                    copy.name = nn;
                    PlanStore.All[nn] = copy;
                    PlanStore.Save();
                    return "Copied '" + src.name + "' to '" + nn + "'";
                }
            };

            yield return new Tool
            {
                Name = "plan_view",
                Description = "Preview a plan over the real map: ASCII grid (planned buildings as uppercase symbols, floors lowercase, '!' = " +
                              "cannot be placed there), a legend, every problem with its reason, total material cost vs. what the colony " +
                              "has stored, and total work. offset_x/offset_z preview it somewhere else (template stamping).",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Plan name", true),
                    Schema.Int("offset_x", "Shift by x"), Schema.Int("offset_z", "Shift by z"),
                    Schema.Int("margin", "Cells of surrounding map to show (default 2)")),
                Handler = PlanView
            };

            yield return new Tool
            {
                Name = "plan_apply",
                Description = "Build a plan: floors first, then walls and doors, then furniture, then roof. Places blueprints for colonists " +
                              "(or builds instantly when god mode is on). Cells that fail are skipped and reported. offset_x/offset_z stamp " +
                              "it elsewhere. Run plan_view first.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Plan name", true),
                    Schema.Int("offset_x", "Shift by x"), Schema.Int("offset_z", "Shift by z"),
                    Schema.Bool("instant", "Build instantly (god mode only; default on in god mode)"),
                    Schema.Bool("replace", "Instant mode: allow overwriting existing buildings"),
                    Schema.Bool("force", "Allow blueprints to replace different blueprints or frames already on the map (refused by default and listed in failures)"),
                    Schema.Bool("include_roof", "Also roof the planned roof cells (default true)"),
                    Schema.Enum("phase", "all (default) | shell = floors, walls, doors and roof only | furniture = everything else. " +
                                         "Applying the shell first stops colonists hauling materials to furniture while walls are unfinished.", false, "all", "shell", "furniture")),
                Handler = PlanApply
            };

            yield return new Tool
            {
                Name = "plan_capture",
                Description = "Make a plan from what already exists in a rectangle (player buildings, blueprints, built floors, constructed roof) " +
                              "— e.g. to copy a room as a template and stamp it elsewhere with plan_apply offsets.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "New plan name (overwrites)", true),
                    Schema.Int("x", "Corner x", true), Schema.Int("z", "Corner z", true),
                    Schema.Int("x2", "Opposite corner x", true), Schema.Int("z2", "Opposite corner z", true)),
                Handler = PlanCapture
            };

            yield return new Tool
            {
                Name = "plan_list",
                Description = "List saved plans with their size, bounds and notes.",
                InputSchema = Schema.Of(),
                Handler = a => PlanStore.All.Values.Select(p =>
                {
                    CellRect b = p.Bounds();
                    return (object)new Dictionary<string, object>
                    {
                        { "name", p.name }, { "notes", p.notes }, { "buildings", p.things.Count }, { "floor_cells", p.floors.Count },
                        { "roof_cells", p.roof.Count },
                        { "bounds", p.Empty ? null : "x " + b.minX + ".." + b.maxX + ", z " + b.minZ + ".." + b.maxZ }
                    };
                }).ToList()
            };

            yield return new Tool
            {
                Name = "plan_delete",
                Description = "Delete a saved plan.",
                InputSchema = Schema.Of(Schema.Str("name", "Plan name", true)),
                Handler = a =>
                {
                    Plan p = PlanStore.Get(a.ReqStr("name"));
                    PlanStore.All.Remove(p.name);
                    PlanStore.Save();
                    return "Deleted plan '" + p.name + "'";
                }
            };
        }

        // ------------------------------------------------------------------ handlers

        static object PlanAdd(Args a)
        {
            Map map = Util.Map();
            Plan p = PlanStore.Get(a.ReqStr("name"));
            string defArg = a.ReqStr("def");
            List<IntVec3> cells = Shapes.FromArgs(a);

            if (defArg.Equals("roof", StringComparison.OrdinalIgnoreCase))
            {
                int before = p.roof.Count;
                foreach (IntVec3 c in cells) p.roof.Add(Shapes.Key(c.x, c.z));
                PlanStore.Save();
                return "Added " + (p.roof.Count - before) + " roof cells (" + p.roof.Count + " total)";
            }

            // Resolve every option up front so a typo fails before anything is drawn.
            var options = new List<KeyValuePair<BuildableDef, ThingDef>>();
            foreach (string name in defArg.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                BuildableDef def = Builder.ResolveBuildable(name.Trim(), forPlan: true);
                options.Add(new KeyValuePair<BuildableDef, ThingDef>(def, Builder.ResolveStuff(def, a.Str("stuff"))));
            }
            if (options.Count == 0) throw new ToolException("No def given");

            var rng = new Random(a.Int("seed", 12345));
            bool face = a.Has("face_x") && a.Has("face_z");
            bool randomRot = a.Bool("random_rotation");
            int baseRot = a.Int("rotation", 0);
            string quality = a.Str("quality");
            int things = 0, floors = 0, replaced = 0;
            var replacedList = new List<string>();
            var conflicts = new List<string>();
            bool force = a.Bool("force");
            var snapshotThings = new Dictionary<long, PlanItem>(p.things);
            var snapshotFloors = new Dictionary<long, string>(p.floors);
            string firstFootprint = null;

            foreach (IntVec3 c in cells)
            {
                if (!c.InBounds(map)) continue;
                var opt = options.Count == 1 ? options[0] : options[rng.Next(options.Count)];
                if (opt.Key is TerrainDef)
                {
                    p.floors[Shapes.Key(c.x, c.z)] = opt.Key.defName;
                    floors++;
                    continue;
                }
                int rot = face ? Shapes.FacingRot(c, a.Int("face_x"), a.Int("face_z")) : randomRot ? rng.Next(4) : baseRot;
                var item = new PlanItem
                {
                    def = opt.Key.defName, stuff = opt.Value?.defName, x = c.x, z = c.z, rot = ((rot % 4) + 4) % 4, quality = quality
                };
                if (firstFootprint == null)
                {
                    CellRect fp = CellRect.FromCellList(Plan.Footprint(item));
                    firstFootprint = "x " + fp.minX + ".." + fp.maxX + ", z " + fp.minZ + ".." + fp.maxZ;
                }
                if (!force) conflicts.AddRange(p.Conflicts(item));
                replaced += p.AddThing(item, replacedList);
                things++;
            }
            if (conflicts.Count > 0)
            {
                p.things = snapshotThings;
                p.floors = snapshotFloors;
                throw new ToolException("Nothing drawn: this would remove already-planned " + string.Join(", ", conflicts.Distinct().Take(12)) +
                    (conflicts.Count > 12 ? ", ..." : "") + (firstFootprint != null ? ". Footprint of the first item: " + firstFootprint : "") +
                    ". Move it (multi-cell furniture covers more than the cell you give), plan_erase the old item first, or pass force=true to replace.");
            }
            PlanStore.Save();
            CellRect b = p.Bounds();
            var res = new Dictionary<string, object>
            {
                { "added_buildings", things }, { "added_floor_cells", floors }, { "replaced_planned_buildings", replaced },
                { "plan_totals", p.things.Count + " buildings, " + p.floors.Count + " floor cells, " + p.roof.Count + " roof cells" },
                { "bounds", p.Empty ? null : "x " + b.minX + ".." + b.maxX + ", z " + b.minZ + ".." + b.maxZ }
            };
            if (firstFootprint != null) res["footprint_of_first_item"] = firstFootprint;
            if (replacedList.Count > 0)
                res["WARNING_overwrote"] = "This placement overwrote already-planned items (" + string.Join(", ", replacedList.Take(12)) +
                                           (replacedList.Count > 12 ? ", ..." : "") + "). Check footprint_of_first_item; multi-cell furniture covers more than the cell you gave.";
            return res;
        }

        /// <summary>Resolved plan entry ready to validate or place.</summary>
        class Resolved
        {
            public BuildableDef def;
            public ThingDef stuff;
            public IntVec3 cell;
            public Rot4 rot;
            public QualityCategory quality;
            public string error; // resolution problem (unknown def, bad material, research)
        }

        static List<Resolved> ResolvePlan(Plan p, int ox, int oz, bool forApply)
        {
            var list = new List<Resolved>();
            foreach (var kv in p.floors)
            {
                IntVec3 c = Shapes.FromKey(kv.Key);
                var r = new Resolved { cell = new IntVec3(c.x + ox, 0, c.z + oz), rot = Rot4.North, quality = QualityCategory.Normal };
                try { r.def = Builder.ResolveBuildable(kv.Value, forPlan: !forApply); }
                catch (ToolException e) { r.error = e.Message; r.def = DefDatabase<TerrainDef>.GetNamedSilentFail(kv.Value); }
                list.Add(r);
            }
            foreach (PlanItem it in p.things.Values)
            {
                var r = new Resolved { cell = new IntVec3(it.x + ox, 0, it.z + oz), rot = Builder.ParseRot(it.rot), quality = Builder.ParseQuality(it.quality) };
                try
                {
                    r.def = Builder.ResolveBuildable(it.def, forPlan: !forApply);
                    r.stuff = Builder.ResolveStuff(r.def, it.stuff);
                }
                catch (ToolException e)
                {
                    r.error = e.Message;
                    r.def = r.def ?? DefDatabase<ThingDef>.GetNamedSilentFail(it.def);
                }
                list.Add(r);
            }
            return list.OrderBy(r => r.def == null ? 9 : Builder.BuildOrder(r.def)).ToList();
        }

        static object PlanView(Args a)
        {
            Map map = Util.Map();
            Plan p = PlanStore.Get(a.ReqStr("name"));
            if (p.Empty) return "Plan '" + p.name + "' is empty.";
            int ox = a.Int("offset_x"), oz = a.Int("offset_z"), margin = Math.Max(0, Math.Min(10, a.Int("margin", 2)));
            bool instant = Policy.GodMode;

            var items = ResolvePlan(p, ox, oz, forApply: false);
            var symbols = new Dictionary<string, char>();
            var legend = new Dictionary<string, object>();
            var counts = new Dictionary<char, int>();
            var cellChar = new Dictionary<long, char>();
            var problems = new List<string>();
            var bad = new HashSet<long>();
            var cost = new Dictionary<ThingDef, int>();
            float work = 0f;

            foreach (Resolved r in items)
            {
                string key = r.def == null ? "?" : r.def.defName + (r.stuff != null ? " (" + r.stuff.defName + ")" : "");
                bool isFloor = r.def is TerrainDef;
                if (!symbols.TryGetValue(key, out char sym))
                {
                    string pool = isFloor ? PlanSymbolsFloors : PlanSymbolsThings;
                    int used = symbols.Count(kv => (kv.Value >= 'a' && kv.Value <= 'z') == isFloor);
                    sym = used < pool.Length ? pool[used] : (isFloor ? '_' : '*');
                    symbols[key] = sym;
                }
                counts[sym] = (counts.TryGetValue(sym, out int cnt) ? cnt : 0) + 1;
                legend[sym.ToString()] = key + " x" + counts[sym];

                IEnumerable<IntVec3> footprint = r.def is ThingDef td ? GenAdj.OccupiedRect(r.cell, r.rot, td.size).Cells : new[] { r.cell };
                string failure = r.error;
                if (failure == null && r.def != null)
                    Builder.CanPlace(map, r.def, r.cell, r.rot, r.stuff, instant, false, out failure);
                foreach (IntVec3 c in footprint)
                {
                    long k = Shapes.Key(c.x, c.z);
                    if (!isFloor || !cellChar.ContainsKey(k)) cellChar[k] = sym; // buildings draw over floors
                    if (failure != null) bad.Add(k);
                }
                if (failure != null) problems.Add(key + " @" + Util.Cell(r.cell) + ": " + failure);

                if (r.def != null && r.error == null)
                {
                    try
                    {
                        foreach (ThingDefCountClass tc in r.def.CostListAdjusted(r.stuff, false))
                            cost[tc.thingDef] = (cost.TryGetValue(tc.thingDef, out int n) ? n : 0) + tc.count;
                        work += r.def.GetStatValueAbstract(StatDefOf.WorkToBuild, r.stuff);
                    }
                    catch { /* cost is informational */ }
                }
            }

            // Draw the area: plan over the real map.
            CellRect b = p.Bounds();
            b = CellRect.FromLimits(b.minX + ox - margin, b.minZ + oz - margin, b.maxX + ox + margin, b.maxZ + oz + margin).ClipInsideMap(map);
            if (b.Width > 100 || b.Height > 100)
                return new Dictionary<string, object> { { "note", "Plan area is " + b.Width + "x" + b.Height + "; too big to draw. Problems listed only." }, { "problems", problems.Take(40).ToList() } };
            var sb = new StringBuilder();
            var dummy = new List<string>();
            for (int z = b.maxZ; z >= b.minZ; z--)
            {
                sb.Append(z.ToString().PadLeft(3)).Append(' ');
                for (int x = b.minX; x <= b.maxX; x++)
                {
                    long k = Shapes.Key(x, z);
                    if (bad.Contains(k)) sb.Append('!');
                    else if (cellChar.TryGetValue(k, out char ch)) sb.Append(ch);
                    else
                    {
                        char g = Glyph(map, new IntVec3(x, 0, z), dummy);
                        sb.Append(g == '"' ? '.' : g); // keep the overlay readable
                    }
                }
                sb.Append('\n');
            }

            var counter = map.resourceCounter;
            return new Dictionary<string, object>
            {
                { "plan", p.name }, { "notes", p.notes },
                { "x_range", b.minX + ".." + b.maxX }, { "z_range", b.minZ + ".." + b.maxZ + " (top row is z=" + b.maxZ + ")" },
                { "grid", sb.ToString() },
                { "legend", legend },
                { "map_glyphs", "Unplanned cells use the get_map_region legend (# wall, ^ rock, T tree, ~ water, C colonist...). Roof is not drawn." },
                { "roof_cells", p.roof.Count },
                { "placeable", items.Count - problems.Count + " of " + items.Count },
                { "problems", problems.Take(40).ToList() },
                { "cost", cost.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key.defName, kv =>
                    {
                        int stored = counter.GetCount(kv.Key);
                        int onMap = map.listerThings.ThingsOfDef(kv.Key).Where(t => t.Spawned).Sum(t => t.stackCount);
                        int have = Math.Max(stored, onMap);
                        return (object)(kv.Value + " (stockpiled " + stored + ", total on map " + onMap + (have < kv.Value ? ", SHORT by " + (kv.Value - have) : ", enough") + ")");
                    }) },
                { "cost_note", "Other plans/blueprints still waiting to be built will draw on the same materials; add up every plan's cost before applying more." },
                { "total_work", Math.Round(work) },
                { "mode", instant ? "god mode: plan_apply builds instantly" : "plan_apply places blueprints for colonists" }
            };
        }

        static object PlanApply(Args a)
        {
            Map map = Util.Map();
            Plan p = PlanStore.Get(a.ReqStr("name"));
            if (p.Empty) throw new ToolException("Plan is empty");
            int ox = a.Int("offset_x"), oz = a.Int("offset_z");
            bool god = Policy.GodMode;
            bool instant = a.Bool("instant", god);
            if (instant) Policy.RequireGod("instant=true");
            bool replace = a.Bool("replace");
            if (replace) Policy.RequireGod("replace=true");

            string phase = a.Str("phase", "all").ToLowerInvariant();
            int placed = 0, skippedByPhase = 0, alreadyThere = 0;
            var failures = new List<string>();
            foreach (Resolved r in ResolvePlan(p, ox, oz, forApply: true))
            {
                if (r.error != null || r.def == null) { failures.Add(Util.Cell(r.cell) + ": " + (r.error ?? "unknown def")); continue; }
                if (phase != "all")
                {
                    bool shell = r.def is TerrainDef || IsShellPiece(r.def);
                    if ((phase == "shell") != shell) { skippedByPhase++; continue; }
                }
                if (Builder.TryPlace(map, r.def, r.cell, r.rot, r.stuff, r.quality, instant, replace, out string failure, a.Bool("force"))) placed++;
                else if (failure != null && failure.IndexOf("dentical", StringComparison.OrdinalIgnoreCase) >= 0) alreadyThere++;
                else failures.Add(r.def.defName + " @" + Util.Cell(r.cell) + ": " + failure);
            }

            int roofed = 0;
            if (a.Bool("include_roof", true) && phase != "furniture")
            {
                foreach (long k in p.roof)
                {
                    IntVec3 c = Shapes.FromKey(k);
                    c = new IntVec3(c.x + ox, 0, c.z + oz);
                    if (!c.InBounds(map)) continue;
                    if (instant) map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    else map.areaManager.BuildRoof[c] = true;
                    roofed++;
                }
            }

            var result = new Dictionary<string, object>
            {
                { instant ? "built" : "blueprints_placed", placed },
                { "roof_cells", roofed + (instant ? " roofed" : " marked for colonists to roof") },
                { "failed", failures.Count }
            };
            if (alreadyThere > 0) result["already_there"] = alreadyThere;
            if (phase != "all") result["phase"] = phase + " (" + skippedByPhase + " items left for the other phase)";
            if (failures.Count > 0) result["failures"] = failures.Take(25).ToList();
            return result;
        }

        /// <summary>Walls, doors, fences, columns: the parts that make up the building envelope.</summary>
        static bool IsShellPiece(BuildableDef d)
        {
            if (!(d is ThingDef td)) return false;
            if (td.IsDoor) return true;
            string n = td.defName;
            if (n == "Wall" || n == "Fence" || n == "FenceGate" || n == "Column") return true;
            return td.graphicData != null && (td.graphicData.linkFlags & LinkFlags.Wall) != 0;
        }

        static object PlanCapture(Args a)
        {
            Map map = Util.Map();
            string name = a.ReqStr("name");
            CellRect rect = Util.ReadRect(a, 10000);
            var p = new Plan { name = name, notes = "Captured from x " + rect.minX + ".." + rect.maxX + ", z " + rect.minZ + ".." + rect.maxZ };
            var seen = new HashSet<Thing>();
            foreach (IntVec3 c in rect.Cells)
            {
                foreach (Thing t in c.GetThingList(map))
                {
                    if (!seen.Add(t) || t.Position != c) continue;
                    if (t is Blueprint_Build bp && bp.def.entityDefToBuild is BuildableDef bdef)
                    {
                        if (bdef is TerrainDef) p.floors[Shapes.Key(c.x, c.z)] = bdef.defName;
                        else p.AddThing(new PlanItem { def = bdef.defName, stuff = bp.stuffToUse?.defName, x = c.x, z = c.z, rot = t.Rotation.AsInt });
                        continue;
                    }
                    if (t.def.category != ThingCategory.Building || t.Faction != Faction.OfPlayer || t is Blueprint || t is Frame) continue;
                    string q = t.TryGetQuality(out QualityCategory qc) ? qc.ToString().ToLowerInvariant() : null;
                    p.AddThing(new PlanItem { def = t.def.defName, stuff = t.Stuff?.defName, x = c.x, z = c.z, rot = t.Rotation.AsInt, quality = q });
                }
                TerrainDef terrain = c.GetTerrain(map);
                if (terrain != null && terrain.designationCategory != null) p.floors[Shapes.Key(c.x, c.z)] = terrain.defName;
                if (map.roofGrid.RoofAt(c) == RoofDefOf.RoofConstructed) p.roof.Add(Shapes.Key(c.x, c.z));
            }
            PlanStore.All[name] = p;
            PlanStore.Save();
            return "Captured '" + name + "': " + p.things.Count + " buildings, " + p.floors.Count + " floor cells, " + p.roof.Count + " roof cells";
        }
    }
}
