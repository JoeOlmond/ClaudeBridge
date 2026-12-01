using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeBridge.Design;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// The blueprinter: AI-authored designs (rooms, themes, layouts) compiled against the live def database and live terrain,
    /// stored, edited, captured from existing structures, diffed against the map and applied.
    /// </summary>
    public static partial class Tools
    {
        /// <summary>Which game a design was applied in: designs are stored for every colony, but anchors and 'built' belong to one.</summary>
        static string DesignGameKey()
        {
            try { return Find.World?.info == null ? null : Find.World.info.persistentRandomValue + ":" + Find.World.info.seedString + ":" + (Find.CurrentMap?.Tile.ToString() ?? ""); }
            catch { return null; }
        }

        static bool SameGame(Dictionary<string, object> d)
        {
            string k = DesignGameKey();
            return k != null && d.TryGetValue("built_game", out object g) && g as string == k;
        }

        static IEnumerable<Tool> DesignToolDefs()
        {
            yield return new Tool
            {
                Name = "design_help",
                Description = "Reference for the blueprinter (design_* tools): document format, furniture rule language, door rules, edit ops and the workflow. Read it once before your first design_create.",
                InputSchema = Schema.Of(),
                Handler = a => DesignHelp.Text
            };

            yield return new Tool
            {
                Name = "design_catalog",
                Description = "Discover what can be built, straight from the game's def database (nothing is hardcoded): kind=buildings (default; filter with role=bed|seat|table|workbench|light|storage|decor|power_source|power_user|temperature|research|medical|security|door|wall and query= substring of name, label or a workbench recipe), " +
                              "kind=floors, kind=stuff (materials with colony stock), kind=structure (wall/door defs), kind=roles. Rows give the real size, rotatability, cost, research state and what the thing does. include_locked=true also lists unresearched things.",
                InputSchema = Schema.Of(
                    Schema.Enum("kind", "What to list", false, "buildings", "floors", "stuff", "structure", "roles"),
                    Schema.Str("role", "Building role filter"), Schema.Str("query", "Substring of defName, label or (workbenches) recipe label"),
                    Schema.Bool("include_locked", "Include things whose research is not done"), Schema.Bool("detail", "Add beauty, power, recipes, comfort"),
                    Schema.Int("limit", "Max rows (default 40, max 200)"), Schema.Int("offset", "Skip rows")),
                Handler = a => DesignCatalogQuery.Query(Util.Map(), a)
            };

            yield return new Tool
            {
                Name = "design_terrain",
                Description = "Live terrain for planning: rock walls, deep/shallow water, marsh, fog, existing buildings and soil fertility. Give x,z,w,h for a region (ASCII map + counts), " +
                              "or find_site=true (with w,h = the design size, default 64x44) to get the best build sites on the map (least rock/water, near the colonists).",
                InputSchema = Schema.Of(
                    Schema.Int("x", "West edge (map x)"), Schema.Int("z", "South edge (map z)"), Schema.Int("w", "Width (max 120)"), Schema.Int("h", "Height (max 120)"),
                    Schema.Bool("find_site", "Search the whole map for the best window of size w x h"), Schema.Int("count", "How many sites (default 3)"),
                    Schema.Bool("include_existing", "Treat existing buildings as buildable ground (default false)"), Schema.Bool("prefer_fertile", "Weight site search toward good soil (for farms)")),
                Handler = a =>
                {
                    Map map = Util.Map(); int w = Math.Max(4, Math.Min(120, a.Int("w", 64))), h = Math.Max(4, Math.Min(120, a.Int("h", 44)));
                    if (a.Bool("find_site"))
                        return new Dictionary<string, object> { { "design_size", w + "x" + h }, { "sites", DesignTerrain.FindSites(map, w, h, Math.Max(1, Math.Min(8, a.Int("count", 3))), a.Bool("include_existing"), a.Bool("prefer_fertile")) }, { "tip", "Pass anchor_x/anchor_z of a site to design_create (or leave them out and it picks the best one itself)." } };
                    int x = a.Has("x") ? a.Int("x") : map.Size.x / 2 - w / 2, z = a.Has("z") ? a.Int("z") : map.Size.z / 2 - h / 2;
                    return DesignTerrain.Describe(map, x, z, w, h, a.Bool("include_existing"));
                }
            };

            yield return new Tool
            {
                Name = "design_asset",
                Description = "Save, read, list or delete reusable AI-authored assets. kind=room: a room template {rules, floor, door, doors, w, h, open, stuff, shape, near, map_zone, notes} that rooms in a design reference by type/template. " +
                              "kind=theme: {wall:{def,stuff}, door:{def,stuff}, gate:{def,stuff}, furniture_stuff, floors:{default, <roomType>: def or [defs]}, path_floor}. Nothing is built in; everything here was written by you.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "save", "get", "list", "delete"), Schema.Enum("kind", "Asset kind (list: omit for both)", false, "room", "theme"),
                    Schema.Str("name", "Asset name"), Schema.Obj("data", "The asset (for save)")),
                Handler = a =>
                {
                    string action = a.ReqStr("action"), kind = a.Str("kind"), name = a.Str("name");
                    if (kind == null && action != "list") throw new ToolException("kind=room or kind=theme is needed for " + action + ".");
                    if (kind == null) return new[] { "room", "theme" }.ToDictionary(k => k, k => (object)DesignStore.Assets(k).ToDictionary(kv => kv.Key, kv => (object)(DesignDoc.Str(DesignDoc.Get(kv.Value, "notes")) ?? "(no notes)")));
                    switch (action)
                    {
                        case "list": return DesignStore.Assets(kind).ToDictionary(kv => kv.Key, kv => (object)(DesignDoc.Str(DesignDoc.Get(kv.Value, "notes")) ?? "(no notes)"));
                        case "get": return DesignStore.Asset(kind, name) ?? throw new ToolException("No " + kind + " asset '" + name + "'");
                        case "delete": return DesignStore.DeleteAsset(kind, name ?? "") ? "Deleted " + kind + " '" + name + "'" : throw new ToolException("No " + kind + " asset '" + name + "'");
                        case "save":
                            if (string.IsNullOrEmpty(name)) throw new ToolException("save needs a name");
                            var data = a.Raw("data") as Dictionary<string, object> ?? throw new ToolException("save needs data:{...}");
                            var warns = ValidateAsset(kind, data);
                            DesignStore.PutAsset(kind, name, data);
                            return new Dictionary<string, object> { { "saved", kind + " '" + name + "'" }, { "summary", "Saved " + kind + " " + name }, { "warnings", warns } };
                        default: throw new ToolException("action must be save, get, list or delete");
                    }
                }
            };

            yield return new Tool
            {
                Name = "design_create",
                Description = "Create (or overwrite) a design from a document you write (see design_help): rooms and/or zones, theme, layout, paths, seeds. The engine generates the layout on live terrain (avoiding rock and water), walls, doors, paths and furnishes rooms from your rules using real defs; " +
                              "it validates reachability and retries, stores the design, and compiles a plan named 'design:<name>' (view with plan_view, build with design_apply). " +
                              "Leave anchor out to auto-pick the best site. Returns warnings, terrain_warnings and an ASCII preview.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Design name", true), Schema.Obj("design", "The design document (rooms, zones, theme, layout, paths, seed...)", true),
                    Schema.Int("anchor_x", "Map x of the design's south-west corner"), Schema.Int("anchor_z", "Map z of the design's south-west corner"),
                    Schema.Bool("overwrite", "Replace an existing design with this name"), Schema.Bool("preview", "Include the ASCII preview (default true)")),
                Handler = DesignCreate
            };

            yield return new Tool
            {
                Name = "design_get",
                Description = "Read a saved design: its document (so you can edit it), zones with contents, warnings, ASCII preview. document=false returns just the summary.",
                InputSchema = Schema.Of(Schema.Str("name", "Design name", true), Schema.Bool("document", "Include the full JSON document (default true)"), Schema.Bool("preview", "Include the ASCII preview (default true)")),
                Handler = a =>
                {
                    string name = a.ReqStr("name"); var doc = DesignStore.Get(name);
                    var rep = CompileDesign(name, DesignStore.Clone(doc), false, false, store: false);
                    if (a.Bool("document", true)) rep["document"] = doc;
                    if (!a.Bool("preview", true)) { rep.Remove("preview"); rep.Remove("legend"); }
                    return rep;
                }
            };

            yield return new Tool
            {
                Name = "design_update",
                Description = "Edit a saved design with ops (see design_help): set, set_zone, add_zone, remove_zone, move_zone, add_room, set_rooms, relayout, freeze, add_item, remove_item, move_item, replace_stuff, replace_def, replace_floor. " +
                              "Recompiles the plan afterwards and keeps a version history. Coordinates are design-local. Tip: 'freeze' first if you want to hand-edit a generated design without anything reshuffling.",
                InputSchema = Schema.Of(Schema.Str("name", "Design name", true), Schema.Arr("ops", "List of op objects", true), Schema.Str("label", "Short note for the history"), Schema.Bool("preview", "Include the ASCII preview")),
                Handler = a =>
                {
                    string name = a.ReqStr("name"); var doc = DesignStore.Clone(DesignStore.Get(name));
                    var ops = a.Raw("ops") as List<object> ?? throw new ToolException("ops must be a list");
                    var r = DesignOps.Apply(doc, ops);
                    var rep = CompileDesign(name, doc, r.Relayout, r.Freeze, store: true, label: a.Str("label") ?? "edit", log: r.Log, fresh: r.Relayout);
                    rep["changes"] = r.Log; if (!a.Bool("preview")) { rep.Remove("preview"); rep.Remove("legend"); }
                    return rep;
                }
            };

            yield return new Tool
            {
                Name = "design_capture",
                Description = "Turn an existing structure into an editable design: reads walls, doors, furniture, floors and blueprints in a rectangle (or the walled area around a cell with room_at) into explicit data and rooms. " +
                              "Then edit with design_update, compare with design_diff and change the real structure with design_apply.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "New design name", true), Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"), Schema.Int("x2", "Opposite corner x"), Schema.Int("z2", "Opposite corner z"),
                    Schema.Bool("room_at", "Use x,z as a cell inside a room: capture that whole walled structure (flood fill from the cell)"), Schema.Int("margin", "Extra cells around (default 1)"),
                    Schema.Bool("include_blueprints", "Also read blueprints and frames (default true)"), Schema.Bool("overwrite", "Replace an existing design")),
                Handler = a =>
                {
                    Map map = Util.Map(); string name = a.ReqStr("name");
                    if (DesignStore.Has(name) && !a.Bool("overwrite")) throw new ToolException("A design named '" + name + "' exists (overwrite=true)");
                    CellRect rect;
                    if (a.Bool("room_at")) rect = RoomBounds(map, Util.ReadCell(a), 150);
                    else rect = Util.ReadRect(a, 150 * 150);
                    int m = Math.Max(0, Math.Min(6, a.Int("margin", 1)));
                    rect = CellRect.FromLimits(rect.minX - m, rect.minZ - m, rect.maxX + m, rect.maxZ + m).ClipInsideMap(map);
                    var doc = DesignCapture.Capture(map, rect, a.Bool("include_blueprints", true), name);
                    doc["built"] = true; doc["built_game"] = DesignGameKey();
                    var rep = CompileDesign(name, doc, false, false, store: true, label: "captured");
                    rep["summary"] = "Captured " + (doc["zones"] as List<object>).Count + " room(s) from x " + rect.minX + ".." + rect.maxX + ", z " + rect.minZ + ".." + rect.maxZ + " into design '" + name + "'";
                    return rep;
                }
            };

            yield return new Tool
            {
                Name = "design_diff",
                Description = "Compare a design with what exists on the map (read-only): what is unchanged, what would be built, changed (material/rotation), what conflicts with existing buildings, and what is on the map but not in the design (extra).",
                InputSchema = Schema.Of(Schema.Str("name", "Design name", true), Schema.Int("offset_x", "Shift the design by x"), Schema.Int("offset_z", "Shift the design by z")),
                Handler = a => DiffOrApply(a, apply: false)
            };

            yield return new Tool
            {
                Name = "design_apply",
                Description = "Build a design on the map: places blueprints (colonists build them) for what is missing, lays floors, and creates growing/stockpile zones the design asks for. Safe by default: it only ADDS. " +
                              "To alter built structures pass replace_changes=true (new material/rotation over the old), replace_conflicts=true (deconstruct different buildings in the way) and/or remove_extra=true (deconstruct things not in the design). " +
                              "dry_run=true shows the diff only. Run design_diff first.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Design name", true), Schema.Int("offset_x", "Shift the design by x"), Schema.Int("offset_z", "Shift the design by z"),
                    Schema.Bool("dry_run", "Only report what would happen"), Schema.Bool("replace_changes", "Replace existing buildings whose material/rotation differs"),
                    Schema.Bool("replace_conflicts", "Deconstruct different buildings that are in the way"), Schema.Bool("remove_extra", "Deconstruct buildings that are not in the design"),
                    Schema.Bool("create_zones", "Create the game zones the design asks for (default true)"), Schema.Bool("force", "Allow blueprints to replace blueprints/frames already placed"), Schema.Bool("instant", "God mode only: build instantly instead of placing blueprints")),
                Handler = a => DiffOrApply(a, apply: !a.Bool("dry_run"))
            };

            yield return new Tool
            {
                Name = "design_manage",
                Description = "List, delete, copy, show history of, or restore a version of saved designs. history shows every saved version with what changed; restore index=N brings one back (and recompiles).",
                InputSchema = Schema.Of(Schema.Enum("action", "What to do", true, "list", "delete", "copy", "history", "restore"), Schema.Str("name", "Design name"), Schema.Str("new_name", "For copy"), Schema.Int("index", "History version for restore")),
                Handler = a =>
                {
                    string action = a.ReqStr("action"), name = a.Str("name");
                    switch (action)
                    {
                        case "list": return DesignStore.Names().Select(n => { var d = DesignStore.Get(n); return (object)new Dictionary<string, object> { { "name", n }, { "zones", (d.TryGetValue("zones", out object z) ? (z as List<object>)?.Count : 0) ?? 0 }, { "anchor", d.TryGetValue("anchor", out object an) ? an : null }, { "notes", d.TryGetValue("notes", out object nt) ? nt : null }, { "built", d.TryGetValue("built", out object b) && b is bool bb && bb && (SameGame(d) || !d.ContainsKey("built_game")) }, { "game", SameGame(d) ? "this game" : d.ContainsKey("built_game") ? "another game (anchor and built flag refer to that colony)" : "unknown (saved before 0.13.4; design_apply here tags it)" } }; }).ToList();
                        case "delete":
                            if (!DesignStore.Delete(name ?? "")) throw new ToolException("No design '" + name + "'");
                            PlanStore.All.Remove("design:" + name); PlanStore.Save(); DesignView.Remove(name); return "Deleted design '" + name + "' (buildings already placed on the map are untouched)";
                        case "copy":
                        {
                            var c = DesignStore.Clone(DesignStore.Get(name ?? "")); string nn = a.ReqStr("new_name"); c["built"] = false;
                            return CompileDesign(nn, c, false, false, store: true, label: "copied from " + name);
                        }
                        case "history":
                            return DesignStore.History(name ?? "").Select((v, i) => (object)new Dictionary<string, object> { { "index", i }, { "time", v.time }, { "label", v.label }, { "summary", v.summary } }).ToList();
                        case "restore":
                        {
                            var doc = DesignStore.Restore(name ?? "", a.ReqInt("index"));
                            var cur = DesignStore.Get(name); if (cur.TryGetValue("built", out object bflag)) doc["built"] = bflag;
                            return CompileDesign(name, doc, false, false, store: true, label: "restored version " + a.Int("index"));
                        }
                        default: throw new ToolException("action must be list, delete, copy, history or restore");
                    }
                }
            };
        }

        // ------------------------------------------------------------------ handlers

        /// <summary>Loose things that block construction but are not terrain: rock chunks inside the footprint need hauling first.</summary>
        static void ObstacleWarnings(Map map, Output o, DesignDoc.Prepared prep)
        {
            int chunks = 0; IntVec3 first = IntVec3.Invalid;
            for (int k = 0; k < o.T.Length; k++)
            {
                if (o.T[k] == Cell.Out) continue;
                var c = new IntVec3(prep.AnchorX + k % o.W, 0, prep.AnchorZ + k / o.W); if (!c.InBounds(map)) continue;
                foreach (Thing t in c.GetThingList(map)) if (t.def.category == ThingCategory.Item && ChunkUtil.IsChunk(t.def)) { if (chunks++ == 0) first = c; break; }
            }
            if (chunks > 0) o.TerrainWarnings.Add(chunks + " rock chunk(s) lie inside the footprint (first at " + first.x + "," + first.z + "); construction there is blocked until they are hauled away: designate order=haul only=chunks area=home (and keep a chunks-only dump zone).");
        }

        /// <summary>Used by the web UI: render a saved design's picture without saving anything.</summary>
        public static void RenderDesignView(string name) => CompileDesign(name, DesignStore.Clone(DesignStore.Get(name)), false, false, store: false);

        static List<string> ValidateAsset(string kind, Dictionary<string, object> data)
        {
            var w = new List<string>();
            if (kind == "room")
            {
                var cat = new GameCatalog(); var warn = new List<string>();
                var rules = RuleParser.Parse(DesignDoc.Str(DesignDoc.Get(data, "rules")), warn, "template");
                foreach (var r in rules) foreach (var d in r.Defs) if (cat.Info(d.Key) == null) w.Add("rule uses unknown building '" + d.Key + "' (" + string.Join(", ", cat.Suggest(d.Key)) + ")");
                w.AddRange(warn);
                RuleParser.ParseDoors(DesignDoc.Str(DesignDoc.Get(data, "doors")), w, "template");
            }
            else
            {
                foreach (string k in new[] { "wall", "door", "gate" })
                    if (DesignDoc.Get(data, k) is Dictionary<string, object> o && DesignDoc.Str(DesignDoc.Get(o, "def")) is string def && DefDatabase<ThingDef>.GetNamedSilentFail(def) == null) w.Add(k + " def '" + def + "' does not exist");
                if (DesignDoc.Get(data, "floors") is Dictionary<string, object> fl)
                    foreach (var kv in fl) foreach (string f in (kv.Value is List<object> l ? l.Select(DesignDoc.Str) : new[] { DesignDoc.Str(kv.Value) }))
                            if (f != null && DefDatabase<TerrainDef>.GetNamedSilentFail(f) == null) w.Add("floor '" + f + "' does not exist");
            }
            return w;
        }

        static object DesignCreate(Args a)
        {
            Map map = Util.Map(); string name = a.ReqStr("name");
            if (DesignStore.Has(name) && !a.Bool("overwrite")) throw new ToolException("A design named '" + name + "' already exists (overwrite=true to replace it, or design_update to edit it)");
            var doc = DesignStore.Clone(a.Raw("design") as Dictionary<string, object> ?? throw new ToolException("design must be an object (see design_help)"));
            if (!doc.ContainsKey("rooms") && !doc.ContainsKey("zones")) throw new ToolException("The design needs 'rooms' (specs to generate) and/or 'zones'");
            var size = doc.TryGetValue("size", out object so) ? so as Dictionary<string, object> : null;
            int w = Math.Max(8, Math.Min(150, DesignDoc.Int(DesignDoc.Get(size, "w"), 64))), h = Math.Max(8, Math.Min(150, DesignDoc.Int(DesignDoc.Get(size, "h"), 44)));
            doc["size"] = new Dictionary<string, object> { { "w", w }, { "h", h } };
            List<Dictionary<string, object>> sites = null;
            if (a.Has("anchor_x") && a.Has("anchor_z")) doc["anchor"] = new Dictionary<string, object> { { "x", a.Int("anchor_x") }, { "z", a.Int("anchor_z") } };
            else if (!doc.ContainsKey("anchor"))
            {
                sites = DesignTerrain.FindSites(map, w, h, 3, false);
                if (sites.Count == 0) throw new ToolException("No " + w + "x" + h + " area of the map is clear enough to build on. Make the design smaller (size) or give anchor_x/anchor_z.");
                doc["anchor"] = new Dictionary<string, object> { { "x", sites[0]["anchor_x"] }, { "z", sites[0]["anchor_z"] } };
            }
            var rep = CompileDesign(name, doc, relayout: !doc.ContainsKey("zones") || (doc["zones"] as List<object>)?.Count == 0, freeze: false, store: true, label: "created", fresh: true);
            if (sites != null) { rep["auto_site"] = "no anchor given: picked the best site"; rep["other_sites"] = sites.Skip(1).Cast<object>().ToList(); }
            if (!a.Bool("preview", true)) { rep.Remove("preview"); rep.Remove("legend"); }
            return rep;
        }

        /// <summary>Compile a document: generate/validate on live terrain, write it back, make the plan, return a report.</summary>
        static Dictionary<string, object> CompileDesign(string name, Dictionary<string, object> doc, bool relayout, bool freeze, bool store, string label = null, List<string> log = null, bool fresh = false)
        {
            Map map = Util.Map();
            bool existing = !(fresh || relayout);   // existing buildings are only obstacles while a design is being laid out; afterwards they are (probably) its own
            var prep = DesignDoc.ToInput(doc, map, true, existing);
            prep.Input.ForceRelayout = relayout;
            Output o = Engine.Run(prep.Input);
            ObstacleWarnings(map, o, prep);
            DesignDoc.WriteZonesBack(doc, o);
            if (freeze) DesignOps.Freeze(doc, o, prep);
            var cr = DesignCompile.ToPlan(o, prep, map, "design:" + name);
            if (store)
            {
                PlanStore.All[cr.Plan.name] = cr.Plan; PlanStore.Save();
                DesignStore.Put(name, doc, label, (log != null && log.Count > 0 ? string.Join("; ", log) : label) ?? "");
            }
            return Report(name, doc, o, prep, cr, store);
        }

        static Dictionary<string, object> Report(string name, Dictionary<string, object> doc, Output o, DesignDoc.Prepared prep, CompileResult cr, bool stored)
        {
            int ax = prep.AnchorX, az = prep.AnchorZ, W = o.W;
            int x0 = o.W, x1 = -1, z0 = o.H, z1 = -1;
            for (int k = 0; k < o.T.Length; k++) if (o.T[k] != Cell.Out) { int x = k % W, z = k / W; x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z); }
            var zones = o.Zones.Select((z, i) =>
            {
                int cells = 0; for (int k = 0; k < o.T.Length; k++) if (o.ZoneOf[k] == i) cells++;
                var contents = o.Items.Where(it => it.ZoneId == i).GroupBy(it => it.Def).Select(g => g.Count() + "x " + g.Key);
                return (object)new Dictionary<string, object> { { "id", z.Id }, { "name", z.Name }, { "type", z.Type }, { "kind", z.Kind }, { "cells", cells }, { "floor", z.Floor }, { "contents", string.Join(", ", contents) } };
            }).ToList();
            string preview = Preview.Render(o, out var legend);
            var warns = o.Warnings.Concat(cr.Warnings).Concat(prep.Warnings).Distinct().ToList();
            DesignView.Set(name, doc, o, prep, cr, warns);
            var rep = new Dictionary<string, object>
            {
                { "design", name }, { "plan", "design:" + name }, { "stored", stored },
                { "anchor", "x " + ax + ", z " + az + " (map = anchor + local)" },
                { "footprint", x1 < 0 ? "empty" : "x " + (ax + x0) + ".." + (ax + x1) + ", z " + (az + z0) + ".." + (az + z1) + "  (" + (x1 - x0 + 1) + "x" + (z1 - z0 + 1) + ")" },
                { "reachable", o.Unreach == 0 }, { "layout", o.LayoutNote }, { "zones", zones },
                { "counts", cr.Counts.ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                { "warnings", warns }, { "terrain_warnings", o.TerrainWarnings },
                { "summary", (stored ? "Design '" + name + "': " : "Design '" + name + "' (not saved): ") + o.Zones.Count + " zones, " + cr.Counts.GetValueOrDefault("furniture") + " furniture, " + cr.Counts.GetValueOrDefault("walls") + " wall cells, " + cr.Counts.GetValueOrDefault("doors") + " doors" + (o.TerrainWarnings.Count > 0 ? ", " + o.TerrainWarnings.Count + " terrain warning(s)" : "") },
                { "preview", preview }, { "legend", legend },
                { "next", "plan_view name=design:" + name + " to check against the map, design_diff name=" + name + ", then design_apply name=" + name }
            };
            if (cr.MapZones.Count > 0) rep["game_zones"] = cr.MapZones.Select(z => z.Type + (z.Plant != null ? " (" + z.Plant + ")" : "") + " " + z.Cells.Count + " cells").ToList();
            return rep;
        }

        static object DiffOrApply(Args a, bool apply)
        {
            Map map = Util.Map(); string name = a.ReqStr("name");
            var doc = DesignStore.Clone(DesignStore.Get(name));
            int dx = a.Int("offset_x"), dz = a.Int("offset_z");
            if (dx != 0 || dz != 0)
            {
                var an = doc.TryGetValue("anchor", out object ao) ? ao as Dictionary<string, object> : null;
                doc["anchor"] = new Dictionary<string, object> { { "x", DesignDoc.Int(DesignDoc.Get(an, "x")) + dx }, { "z", DesignDoc.Int(DesignDoc.Get(an, "z")) + dz } };
            }
            var prep = DesignDoc.ToInput(doc, map, true, true);   // existing buildings are expected here
            Output o = Engine.Run(prep.Input);
            var cr = DesignCompile.ToPlan(o, prep, map, "design:" + name);
            if (cr.Plan.Empty) throw new ToolException("The design compiles to nothing");
            CellRect b = cr.Plan.Bounds(); CellRect area = CellRect.FromLimits(b.minX - 1, b.minZ - 1, b.maxX + 1, b.maxZ + 1).ClipInsideMap(map);
            DiffResult diff = DesignDiff.Compute(map, cr.Plan, area);
            var res = new Dictionary<string, object> { { "design", name }, { "area", "x " + area.minX + ".." + area.maxX + ", z " + area.minZ + ".." + area.maxZ }, { "diff", DesignDiff.Summarize(diff) } };
            if (o.TerrainWarnings.Count > 0) res["terrain_warnings"] = o.TerrainWarnings;
            if (cr.Warnings.Count > 0) res["warnings"] = cr.Warnings;
            if (!apply)
            {
                res["summary"] = "Diff for '" + name + "': " + diff.Add.Count + " to build, " + diff.Change.Count + " to change, " + diff.Conflict.Count + " conflicts, " + diff.Extra.Count + " extra, " + diff.Same + " unchanged";
                res["dry_run"] = true; return res;
            }
            bool instant = a.Bool("instant"); if (instant) Policy.RequireGod("instant=true");
            var applied = DesignDiff.Apply(map, diff, a.Bool("replace_changes"), a.Bool("replace_conflicts"), a.Bool("remove_extra"), a.Bool("force"), instant);
            res["applied"] = applied;
            // The player's Build tool adds each blueprint to the Home area; do the same for the whole footprint so auto-roofing,
            // 'designate area=home' chunk hauling and the chunk warning cover the base (Mechanitor run: 22 chunks inside the base were missed).
            try
            {
                int added = 0;
                foreach (IntVec3 c in area) if (c.InBounds(map) && !map.areaManager.Home[c]) { map.areaManager.Home[c] = true; added++; }
                if (added > 0) res["home_area_added"] = added + " cell(s)";
            }
            catch { }
            if (a.Bool("create_zones", true) && cr.MapZones.Count > 0) res["zones_created"] = cr.MapZones.Select(z => MakeGameZone(map, z)).ToList();
            doc["built"] = true; doc["built_game"] = DesignGameKey(); DesignStore.Put(name, doc, "applied", "applied to the map");
            res["summary"] = "Applied '" + name + "': " + applied["blueprints_placed"] + (instant ? " buildings built instantly, " : " blueprints placed, ") + applied["floors_queued"] + (instant ? " floor cells laid" : " floor cells queued") +
                             (DesignDoc.Int(applied["deconstruct_designated"]) > 0 ? ", " + applied["deconstruct_designated"] + " deconstruct orders" : "") + (DesignDoc.Int(applied["failed"]) > 0 ? ", " + applied["failed"] + " failed" : "");
            return res;
        }

        static string MakeGameZone(Map map, MapZoneRequest req)
        {
            try
            {
                Designator des;
                switch (req.Type)
                {
                    case "stockpile": des = new Designator_ZoneAddStockpile_Resources(); break;
                    case "dumping": des = new Designator_ZoneAddStockpile_Dumping(); break;
                    case "growing": des = new Designator_ZoneAdd_Growing(); break;
                    default: return req.Type + ": unknown game zone type";
                }
                Find.Selector.ClearSelection();
                var valid = req.Cells.Where(c => c.InBounds(map) && des.CanDesignateCell(c).Accepted).ToList();
                if (valid.Count == 0) return req.Type + " zone '" + req.Name + "': no valid cells (blocked, fogged, already zoned or infertile)";
                des.DesignateMultiCell(valid);
                Verse.Zone zone = map.zoneManager.ZoneAt(valid[0]);
                if (zone != null && !string.IsNullOrEmpty(req.Name)) { try { zone.label = req.Name; } catch { } }
                if (zone is Zone_Growing g && !string.IsNullOrEmpty(req.Plant)) { var plant = DefDatabase<ThingDef>.GetNamedSilentFail(req.Plant); if (plant?.plant != null) g.SetPlantDefToGrow(plant); }
                if (req.ChunksOnly && zone is Zone_Stockpile sp) { sp.settings.filter.SetDisallowAll(); foreach (ThingDef d in DefDatabase<ThingDef>.AllDefs) if (ChunkUtil.IsChunk(d)) sp.settings.filter.SetAllow(d, true); }
                return req.Type + " zone '" + (zone?.label ?? req.Name) + "': " + valid.Count + " of " + req.Cells.Count + " cells";
            }
            catch (Exception e) { return req.Type + " zone failed: " + e.Message; }
        }

        /// <summary>Bounding box of the walled structure around a cell: flood fill outward through everything except wall-like buildings.</summary>
        static CellRect RoomBounds(Map map, IntVec3 start, int max)
        {
            var seen = new HashSet<IntVec3> { start }; var q = new Queue<IntVec3>(); q.Enqueue(start);
            int x0 = start.x, x1 = start.x, z0 = start.z, z1 = start.z; var walls = new List<IntVec3>();
            while (q.Count > 0)
            {
                IntVec3 c = q.Dequeue();
                foreach (IntVec3 d in new[] { IntVec3.East, IntVec3.West, IntVec3.North, IntVec3.South })
                {
                    IntVec3 n = c + d; if (!n.InBounds(map) || seen.Contains(n)) continue;
                    bool wall = n.GetThingList(map).Any(t => (t.def.category == ThingCategory.Building || t is Blueprint || t is Frame) && (Builder.IsWallLike(t.def) || (t is Blueprint_Build bp && bp.def.entityDefToBuild is ThingDef bt && Builder.IsWallLike(bt))) || (n.GetEdifice(map)?.def.building?.isNaturalRock ?? false));
                    bool door = n.GetThingList(map).Any(t => t.def.IsDoor);
                    seen.Add(n);
                    if (wall) { x0 = Math.Min(x0, n.x); x1 = Math.Max(x1, n.x); z0 = Math.Min(z0, n.z); z1 = Math.Max(z1, n.z); continue; }
                    if (door) { x0 = Math.Min(x0, n.x); x1 = Math.Max(x1, n.x); z0 = Math.Min(z0, n.z); z1 = Math.Max(z1, n.z); continue; }
                    if (seen.Count > max * max) throw new ToolException("That cell is not enclosed by walls (the flood fill escaped); give an explicit rectangle instead");
                    q.Enqueue(n);
                }
            }
            return CellRect.FromLimits(x0, z0, x1, z1);
        }
    }
}
