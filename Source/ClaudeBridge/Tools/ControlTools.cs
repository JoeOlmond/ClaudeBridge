using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Generic control: the same entry points a player uses for almost everything, so the bridge reaches
    /// vanilla, DLC and modded content without a special tool per feature.
    ///  - right-click orders (float menus) for colonists,
    ///  - gizmos (command buttons) on any thing or pawn,
    ///  - every Orders/Zone/Area designator,
    ///  - open float menus, all windows, maps, and the top-left messages.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> ControlTools()
        {
            // ------------------------------------------------------------- right-click orders

            yield return new Tool
            {
                Name = "list_orders",
                Description = "List the right-click order menu a colonist (or several, comma-separated) gets on a cell or thing, exactly as the game builds it: " +
                              "rescue, capture, arrest, tend, equip, wear, eat, haul, strip, prioritize a job, carry to bed, mod orders... " +
                              "Drafted pawns get combat options instead of work options. Use give_order to run one.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id; comma-separate several for a group order", true),
                    Schema.Int("x", "Target cell x (or use target_id)"), Schema.Int("z", "Target cell z"),
                    Schema.Int("target_id", "Thing id to click on (uses its position)")),
                Handler = a =>
                {
                    var opts = OrderOptions(a, out List<Pawn> pawns, out IntVec3 cell);
                    return new Dictionary<string, object>
                    {
                        { "pawns", pawns.Select(p => p.LabelShort).ToList() },
                        { "cell", Util.Cell(cell) },
                        { "options", DescribeOptions(opts) },
                        { "note", opts.Count == 0 ? NoOrdersNote(pawns) : "give_order with label or index" }
                    };
                }
            };

            yield return new Tool
            {
                Name = "give_order",
                Description = "Run one option of a colonist's right-click menu on a cell or thing (see list_orders). Pick by label (case-insensitive, " +
                              "exact or unique substring) or index. The menu is rebuilt at call time, so prefer label.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id; comma-separate several for a group order", true),
                    Schema.Int("x", "Target cell x (or use target_id)"), Schema.Int("z", "Target cell z"),
                    Schema.Int("target_id", "Thing id to click on"),
                    Schema.Str("label", "Option label or a unique part of it"),
                    Schema.Int("index", "Option index from list_orders")),
                Handler = a =>
                {
                    var opts = OrderOptions(a, out List<Pawn> pawns, out IntVec3 cell);
                    FloatMenuOption opt = PickOption(opts, a);
                    RunOption(opt, null);
                    return new Dictionary<string, object>
                    {
                        { "done", Clean(opt.Label) },
                        { "pawns", pawns.Select(p => p.LabelShort + ": " + JobText(p)).ToList() }
                    };
                }
            };

            // ------------------------------------------------------------- gizmos

            yield return new Tool
            {
                Name = "list_gizmos",
                Description = "List the command buttons (gizmos) shown when a thing or pawn is selected: power switch, hold open, bed for prisoners/medical, " +
                              "fire at will, reinstall, copy settings, launch, mod buttons... Toggles show their state. Use use_gizmo to press one.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id (or use thing_id)"),
                    Schema.Int("thing_id", "Any thing or pawn id")),
                Handler = a =>
                {
                    Thing t = GizmoOwner(a);
                    var list = VisibleGizmos(t);
                    return new Dictionary<string, object>
                    {
                        { "thing", Clean(t.LabelCap) + " (" + t.thingIDNumber + ")" },
                        { "gizmos", list.Select((g, i) => DescribeGizmo(g, i)).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "use_gizmo",
                Description = "Press a command button (gizmo) of a thing or pawn, as a click would. Pick by label or index (see list_gizmos). " +
                              "Buttons that ask for a target (target_x/target_z or target_thing_id; second_x/second_z for two-step abilities) are completed " +
                              "with it. If the button opens a menu, the menu's options are returned; pick one with choose_float_menu_option.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id (or use thing_id)"),
                    Schema.Int("thing_id", "Thing or pawn id"),
                    Schema.Str("label", "Gizmo label or a unique part of it"),
                    Schema.Int("index", "Gizmo index from list_gizmos"),
                    Schema.Int("target_x", "Target cell x"), Schema.Int("target_z", "Target cell z"),
                    Schema.Int("target_thing_id", "Target thing id"),
                    Schema.Int("second_x", "Second target x (two-step abilities)"), Schema.Int("second_z", "Second target z"),
                    Schema.Int("target_tile", "World tile target (launching pods, gravships)"), Schema.Int("target_object_id", "World object target"),
                    Schema.Int("rotation", "Placement tools (Install, Reinstall, Build copy): 0 north, 1 east, 2 south, 3 west (default: the tool's current rotation)")),
                Handler = UseGizmo
            };

            // ------------------------------------------------------------- designators

            yield return new Tool
            {
                Name = "list_designators",
                Description = "List every tool in the Architect menu's Orders, Zone and area categories (and any mod category), with names to pass to " +
                              "use_designator: smooth, strip, slaughter, tame, open, claim, extract tree, remove floor, remove roof, home area, allowed areas, " +
                              "snow clear, pollution clear, stockpile/growing zones and zone shrink... Buildings are left out (use place_blueprint).",
                InputSchema = Schema.Of(Schema.Str("category", "DesignationCategoryDef defName (e.g. Orders, Zone); omit for all")),
                Handler = a =>
                {
                    Util.Map();
                    string cat = a.Str("category");
                    var all = AllDesignators().Where(x => cat == null || string.Equals(x.cat.defName, cat, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (all.Count == 0)
                        throw new ToolException("No designators in category '" + cat + "'. Categories: " +
                            string.Join(", ", AllDesignators().Select(x => x.cat.defName).Distinct()));
                    return all.GroupBy(x => x.cat.defName).ToDictionary(g => g.Key, g => (object)g.Select(x =>
                    {
                        var d = new Dictionary<string, object> { { "name", x.name }, { "label", Clean(x.des.LabelCap) } };
                        if (x.des.Disabled) d["disabled"] = x.des.disabledReason ?? true.ToString();
                        if (x.des is Designator_AreaAllowed) d["needs"] = "area (allowed area label)";
                        return (object)d;
                    }).ToList());
                }
            };

            yield return new Tool
            {
                Name = "use_designator",
                Description = "Apply an Architect-menu designator (see list_designators) to a rectangle x,z..x2,z2, or to one thing (thing_id). " +
                              "Only valid, visible cells are used. area = allowed-area label for the allowed-area tools; zone = label of an existing zone " +
                              "to expand (zone-add tools) instead of making a new one.",
                InputSchema = Schema.Of(
                    Schema.Str("designator", "Name or label from list_designators", true),
                    Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"),
                    Schema.Int("x2", "Opposite corner x (default x)"), Schema.Int("z2", "Opposite corner z (default z)"),
                    Schema.Int("thing_id", "Designate this thing instead of cells"),
                    Schema.Str("area", "Allowed area label (allowed-area designators)"),
                    Schema.Str("zone", "Existing zone label to expand (zone designators)")),
                Handler = UseDesignator
            };

            // ------------------------------------------------------------- float menus and windows

            yield return new Tool
            {
                Name = "get_float_menu",
                Description = "Show the options of the open pop-up menu (float menu), e.g. one opened by use_gizmo or by a mod button.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    FloatMenu fm = Find.WindowStack?.FloatMenu;
                    if (fm == null) return "No float menu is open.";
                    return new Dictionary<string, object> { { "options", DescribeOptions(FloatMenuOptions(fm)) } };
                }
            };

            yield return new Tool
            {
                Name = "choose_float_menu_option",
                Description = "Pick an option in the open pop-up menu (see get_float_menu) by label or index, then close the menu.",
                InputSchema = Schema.Of(Schema.Str("label", "Option label or unique part"), Schema.Int("index", "Option index")),
                Handler = a =>
                {
                    FloatMenu fm = Find.WindowStack?.FloatMenu;
                    if (fm == null) throw new ToolException("No float menu is open.");
                    FloatMenuOption opt = PickOption(FloatMenuOptions(fm), a);
                    RunOption(opt, fm);
                    if (Find.WindowStack.Windows.Contains(fm)) fm.Close(false);
                    string bedNote = "";
                    // Bed owner type (For colonists / prisoners / slaves / medical): say what actually took (Spiritfold #51).
                    if (Find.Selector.SingleSelectedThing is Building_Bed sb)
                    {
                        string ownerType = sb.Medical ? "medical" : sb.ForPrisoners ? "prisoners" : sb.ForSlaves ? "slaves" : "colonists";
                        Room room = sb.GetRoom();
                        bedNote = ". Bed " + sb.thingIDNumber + " is now for " + ownerType + (room != null ? "; room: " + Clean(room.Role?.label ?? "none") : "") +
                                  (sb.ForPrisoners && room != null && room.PsychologicallyOutdoors ? " (NOT enclosed: prisoner beds need an enclosed room)" : "");
                    }
                    return "Chose " + Clean(opt.Label) + bedNote;
                }
            };

            yield return new Tool
            {
                Name = "list_windows",
                Description = "List every open window (not only dialogs): type, layer, pause state and any title/text/buttons/options found. " +
                              "Indexes work with click_dialog_button, choose_dialog_option and close_dialog.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    var wins = Find.WindowStack?.Windows;
                    if (wins == null) return new List<object>();
                    var list = new List<object>();
                    for (int i = 0; i < wins.Count; i++)
                    {
                        if (wins[i].GetType().Name.StartsWith("ImmediateWindow")) continue;
                        list.Add(DescribeWindow(wins[i], i));
                    }
                    return list;
                }
            };

            yield return new Tool
            {
                Name = "inspect_window",
                Description = "Look inside any open window (index from list_windows): its readable fields (text, numbers, on/off settings, lists such as " +
                              "mod names or pawn names) and the actions it offers (its button handlers, plus accept = Enter and cancel = Escape). " +
                              "Use for windows the dialog tools cannot read, e.g. the mod-mismatch window or mod settings.",
                InputSchema = Schema.Of(Schema.Int("index", "Window index from list_windows (default: the topmost dialog, else the topmost window)")),
                Handler = a =>
                {
                    Window w = WindowAt(AnyWindowIndex(a));
                    var d = DescribeWindow(w, Find.WindowStack.Windows.IndexOf(w));
                    d["fields"] = WindowFields(w);
                    d["actions"] = WindowActions(w).Select(m => m.Name).Concat(new[] { "accept", "cancel" }).ToList();
                    try { var rit = RitualDialogInfo(w); if (rit != null) d["ritual"] = rit; } catch (Exception e) { d["ritual_error"] = e.Message; }
                    return d;
                }
            };

            yield return new Tool
            {
                Name = "window_action",
                Description = "Run one of a window's actions (see inspect_window), like clicking that button: e.g. HandleLoadAnywayClicked on the mod-mismatch " +
                              "window. accept = the Enter key, cancel = Escape.",
                InputSchema = Schema.Of(Schema.Int("index", "Window index (default: the topmost dialog, else the topmost window)"), Schema.Str("action", "Action name from inspect_window", true)),
                Handler = a =>
                {
                    int i = AnyWindowIndex(a);
                    Window w = WindowAt(i);
                    string act = a.ReqStr("action");
                    string tn = w.GetType().Name;
                    if (string.Equals(act, "accept", StringComparison.OrdinalIgnoreCase)) return AcceptWindow(w, tn);
                    if (string.Equals(act, "cancel", StringComparison.OrdinalIgnoreCase)) { w.OnCancelKeyPressed(); return "Pressed Escape on " + tn; }
                    var acts = WindowActions(w);
                    MethodInfo m = acts.FirstOrDefault(x => string.Equals(x.Name, act, StringComparison.OrdinalIgnoreCase));
                    if (m == null) throw new ToolException("No action '" + act + "' on " + tn + ". Actions: " + string.Join(", ", acts.Select(x => x.Name).Concat(new[] { "accept", "cancel" })));
                    try { m.Invoke(w, null); }
                    catch (TargetInvocationException e) { throw new ToolException(act + " failed: " + (e.InnerException?.Message ?? e.Message)); }
                    bool open = Find.WindowStack.Windows.Contains(w);
                    return "Ran " + m.Name + " on " + tn + (open ? " (window still open)" : " (window closed)");
                }
            };

            yield return new Tool
            {
                Name = "set_window_text",
                Description = "Type into a window's text field (string field name from inspect_window), e.g. a rename box. Then use window_action accept.",
                InputSchema = Schema.Of(Schema.Int("index", "Window index (default: the topmost dialog, else the topmost window)"), Schema.Str("field", "Field name", true), Schema.Str("value", "Text", true)),
                Handler = a =>
                {
                    Window w = WindowAt(AnyWindowIndex(a));
                    string name = a.ReqStr("field");
                    FieldInfo f = WindowFieldInfos(w).FirstOrDefault(x => x.FieldType == typeof(string) && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (f == null) throw new ToolException("No text field '" + name + "'. Text fields: " + string.Join(", ", WindowFieldInfos(w).Where(x => x.FieldType == typeof(string)).Select(x => x.Name)));
                    f.SetValue(w, a.Str("value"));
                    return w.GetType().Name + "." + f.Name + " = " + a.Str("value");
                }
            };

            // ------------------------------------------------------------- maps

            yield return new Tool
            {
                Name = "list_maps",
                Description = "List all loaded maps (home colonies, caravan encounters, quest sites, orbit/space maps) and which one is current. " +
                              "All map tools act on the current map; change it with switch_map.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    return Find.Maps.Select((m, i) => new Dictionary<string, object>
                    {
                        { "index", i }, { "label", m.Parent?.LabelCap.ToString() }, { "current", m == Find.CurrentMap },
                        { "player_home", m.IsPlayerHome }, { "size", m.Size.x + "x" + m.Size.z },
                        { "colonists", m.mapPawns.FreeColonistsSpawnedCount }, { "biome", m.Biome?.defName },
                        { "pocket_map", m.IsPocketMap }
                    }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "switch_map",
                Description = "Make another loaded map current (index from list_maps), like clicking it on the world map or the map tabs.",
                InputSchema = Schema.Of(Schema.Int("index", "Map index from list_maps", true)),
                Handler = a =>
                {
                    Util.Map();
                    int i = a.ReqInt("index");
                    if (i < 0 || i >= Find.Maps.Count) throw new ToolException("Map index must be 0.." + (Find.Maps.Count - 1));
                    Map m = Find.Maps[i];
                    Find.Selector.ClearSelection();
                    Current.Game.CurrentMap = m;
                    return "Current map: " + m.Parent?.LabelCap + " (" + m.Size.x + "x" + m.Size.z + ")";
                }
            };

            // ------------------------------------------------------------- messages

            yield return new Tool
            {
                Name = "get_messages",
                Description = "The short notices shown at the top-left of the screen ('X cannot reach Y', 'Research finished', 'Need a doctor'...), " +
                              "numbered like events. Pass since = last seq you saw (default: last 30).",
                InputSchema = Schema.Of(Schema.Int("since", "Return messages with seq greater than this"), Schema.Int("limit", "Return at most this many (the newest), default all")),
                Handler = a =>
                {
                    int since = a.Has("since") ? a.Int("since") : Math.Max(0, MessageLog.LatestSeq - 30);
                    return new Dictionary<string, object>
                    {
                        { "latest_seq", MessageLog.LatestSeq },
                        { "messages", a.Has("limit") ? MessageLog.Since(since).Skip(Math.Max(0, MessageLog.Since(since).Count - Math.Max(1, a.Int("limit")))).ToList() : MessageLog.Since(since) }
                    };
                }
            };
        }

        // =================================================================== helpers: options

        static readonly System.Text.RegularExpressions.Regex NameTags =
            new System.Text.RegularExpressions.Regex(@"\(\*\w+\)|\(/\w+\)");

        /// <summary>Plain text: no color tags, no (*Name)...(/Name) markup, one line.</summary>
        public static string Clean(string s) => s == null ? "" : NameTags.Replace(s.StripTags(), "").Replace("\n", " ").Trim();

        static List<object> DescribeOptions(List<FloatMenuOption> opts)
        {
            var list = new List<object>();
            for (int i = 0; i < opts.Count; i++)
            {
                var d = new Dictionary<string, object> { { "index", i }, { "label", Clean(opts[i].Label) } };
                if (opts[i].Disabled) d["disabled"] = true;
                list.Add(d);
            }
            return list;
        }

        static List<FloatMenuOption> FloatMenuOptions(FloatMenu fm) =>
            (ReadMember(fm, "options") as List<FloatMenuOption>) ?? new List<FloatMenuOption>();

        /// <summary>Pick by "index" or "label" (exact, then unique substring).</summary>
        static FloatMenuOption PickOption(List<FloatMenuOption> opts, Args a)
        {
            FloatMenuOption opt = PickByLabel(opts, o => Clean(o.Label), a, "option");
            if (opt.Disabled) throw new ToolException("That option is disabled: " + Clean(opt.Label));
            return opt;
        }

        static T PickByLabel<T>(List<T> items, Func<T, string> label, Args a, string what)
        {
            if (items.Count == 0) throw new ToolException("There are no " + what + "s to choose from.");
            string listing = string.Join(" | ", items.Select((x, i) => i + ": " + label(x)).Take(40));
            if (a.Has("index"))
            {
                int i = a.Int("index");
                if (i < 0 || i >= items.Count) throw new ToolException("index must be 0.." + (items.Count - 1) + ". Choices: " + listing);
                if (a.Has("label") && label(items[i]).IndexOf(a.Str("label"), StringComparison.OrdinalIgnoreCase) < 0)
                    throw new ToolException("index " + i + " is '" + label(items[i]) + "', which does not match label '" + a.Str("label") + "'. Choices: " + listing);
                return items[i];
            }
            string q = a.Str("label");
            if (string.IsNullOrEmpty(q)) throw new ToolException("Pass label or index. Choices: " + listing);
            var exact = items.Where(x => string.Equals(label(x), q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count >= 1) return exact[0];
            var part = items.Where(x => label(x).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (part.Count == 1) return part[0];
            if (part.Count > 1)
                throw new ToolException("'" + q + "' matches " + part.Count + " " + what + "s: " + string.Join(" | ", part.Select(label)) + ". Be more specific or use index.");
            throw new ToolException("No " + what + " matches '" + q + "'. Choices: " + listing);
        }

        static void RunOption(FloatMenuOption opt, FloatMenu fm)
        {
            if (fm != null) { opt.Chosen(true, fm); return; }
            if (opt.action == null) throw new ToolException("Option '" + Clean(opt.Label) + "' has no action (it may only be informational).");
            opt.action();
        }

        static string JobText(Pawn p)
        {
            try { return p.jobs?.curDriver?.GetReport()?.StripTags() ?? "idle"; } catch { return p.CurJobDef?.defName ?? "idle"; }
        }

        static List<FloatMenuOption> OrderOptions(Args a, out List<Pawn> pawns, out IntVec3 cell)
        {
            Map map = Util.Map();
            pawns = a.ReqStr("pawn").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Select(Util.FindColonist).Distinct().ToList();
            foreach (Pawn p in pawns)
                if (p.Map != map) throw new ToolException(p.LabelShort + " is on another map. Use list_maps / switch_map first.");
            Thing target = null;
            if (a.Has("target_id"))
            {
                target = Util.FindThingById(map, a.Int("target_id"));
                if (!target.Spawned) throw new ToolException(Clean(target.LabelCap) + " is not on the map (carried or in a container); target what holds it.");
                cell = target.Position;
            }
            else
            {
                if (!a.Has("x") || !a.Has("z")) throw new ToolException("Pass x and z, or target_id.");
                cell = Util.ReadCell(a);
            }
            if (!Policy.CanSee(map, cell)) throw new ToolException("Cell " + Util.Cell(cell) + " is under the fog of war.");

            Find.Selector.ClearSelection();
            foreach (Pawn p in pawns) Find.Selector.Select(p, false, false);
            // Click where the target is drawn (a walking pawn is between cells), then keep only the options about the
            // target: the cell menu also holds options for every other thing on that cell (a second pawn, an item).
            var clickPos = target != null ? target.DrawPos : cell.ToVector3Shifted();
            List<FloatMenuOption> opts = FloatMenuMakerMap.GetOptions(pawns, clickPos, out FloatMenuContext _) ?? new List<FloatMenuOption>();
            if (target != null)
            {
                var others = map.thingGrid.ThingsListAt(cell).Where(t => t != target).ToList();
                string tl = target.LabelShort ?? "";
                opts = opts.Where(o =>
                {
                    Thing rt = o.revalidateClickTarget;
                    if (rt != null) return rt == target;
                    string l = Clean(o.Label);
                    if (tl.Length > 0 && l.IndexOf(tl, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    // Generic options (go here, prioritize cleaning) are kept unless they name another thing on the cell.
                    return !others.Any(t => !string.IsNullOrEmpty(t.LabelShort) && l.IndexOf(t.LabelShort, StringComparison.OrdinalIgnoreCase) >= 0);
                }).GroupBy(o => Clean(o.Label)).Select(g => g.First()).ToList();
            }
            return opts;
        }

        static string NoOrdersNote(List<Pawn> pawns)
        {
            var why = new List<string>();
            foreach (Pawn p in pawns)
            {
                if (p.InMentalState) why.Add(p.LabelShort + " is in a mental state (" + Clean(p.MentalStateDef?.label) + ") and takes no orders");
                else if (p.Downed) why.Add(p.LabelShort + " is downed");
                else if (p.Drafted) why.Add(p.LabelShort + " is drafted: only combat/move options; undraft for work orders");
                else if (!p.Awake()) why.Add(p.LabelShort + " is asleep (orders still work but some need the pawn awake)");
            }
            return "No orders for this target." + (why.Count > 0 ? " " + string.Join("; ", why) + "." : " The game offers nothing here for these pawns (check reachability, skills and the target's state).");
        }

        // =================================================================== helpers: gizmos

        static Thing GizmoOwner(Args a)
        {
            Map map = Util.Map();
            if (a.Has("thing_id")) return Util.FindThingById(map, a.Int("thing_id"));
            if (a.Has("pawn")) return Util.FindColonist(a.Str("pawn"));
            throw new ToolException("Pass pawn or thing_id.");
        }

        static bool IsDevGizmo(Gizmo g)
        {
            string l = (g as Command)?.defaultLabel ?? "";
            return l.StartsWith("DEV", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Debug", StringComparison.OrdinalIgnoreCase);
        }

        static string GizmoLabel(Gizmo g)
        {
            try { return Clean((g as Command)?.LabelCap ?? g.GetType().Name); } catch { return g.GetType().Name; }
        }

        static List<Gizmo> VisibleGizmos(Thing t)
        {
            // Many gizmos only appear for the selected thing, so select it the way a click would.
            Find.Selector.ClearSelection();
            Find.Selector.Select(t, false, false);
            var list = new List<Gizmo>();
            foreach (Gizmo g in t.GetGizmos())
            {
                if (g == null) continue;
                bool visible;
                try { visible = g.Visible; } catch { visible = true; }
                if (!visible) continue;
                if (IsDevGizmo(g) && !Policy.DevMode) continue;
                list.Add(g);
            }
            return list;
        }

        static Dictionary<string, object> DescribeGizmo(Gizmo g, int i)
        {
            var d = new Dictionary<string, object> { { "index", i }, { "label", GizmoLabel(g) }, { "type", g.GetType().Name } };
            if (g is Command_Toggle ct)
            {
                try { d["on"] = ct.isActive?.Invoke(); } catch { }
            }
            string tn = g.GetType().Name;
            if (g is Designator || g is Command_Target || tn.Contains("Target") || tn.Contains("Ability") || tn.Contains("Verb"))
                d["needs_target"] = true;
            if (g.Disabled) d["disabled"] = Clean(g.disabledReason ?? "yes");
            try
            {
                string desc = Clean((g as Command)?.Desc);
                if (!string.IsNullOrEmpty(desc)) d["desc"] = desc.Length > 160 ? desc.Substring(0, 160) + "..." : desc;
            }
            catch { }
            return d;
        }

        static LocalTargetInfo? ReadTarget(Map map, Args a, string xk, string zk, string idk)
        {
            if (idk != null && a.Has(idk)) return new LocalTargetInfo(Util.FindThingById(map, a.Int(idk)));
            if (a.Has(xk) && a.Has(zk))
            {
                var c = new IntVec3(a.Int(xk), 0, a.Int(zk));
                if (!c.InBounds(map)) throw new ToolException("Target " + Util.Cell(c) + " is outside the map");
                if (!Policy.CanSee(map, c)) throw new ToolException("Target " + Util.Cell(c) + " is under the fog of war");
                return new LocalTargetInfo(c);
            }
            return null;
        }

        static object TargeterState(Targeter tg) => (object)tg.targetingSource ?? ReadMember(tg, "action");

        /// <summary>Finish a targeting mode the game started (as a click on the target would). Returns a note.</summary>
        static string CompleteTargeting(LocalTargetInfo target)
        {
            Targeter tg = Find.Targeter;
            object before = TargeterState(tg);
            if (tg.targetingSource != null)
            {
                if (!tg.targetingSource.ValidateTarget(target, true))
                {
                    tg.StopTargeting();
                    throw new ToolException("That target is not valid for this command (see get_messages for the reason).");
                }
                tg.targetingSource.OrderForceTarget(target);
            }
            else
            {
                var act = ReadMember(tg, "action") as Action<LocalTargetInfo>;
                if (act == null) { tg.StopTargeting(); throw new ToolException("The command started targeting but has no target action the bridge can call."); }
                // Check the target the way a click would before running the action.
                Map map = Find.CurrentMap;
                if (ReadMember(tg, "targetParams") is TargetingParameters tp && !tp.CanTarget(target.ToTargetInfo(map), null))
                {
                    tg.StopTargeting();
                    throw new ToolException("That target is not valid for this command (wrong kind of target).");
                }
                if (ReadMember(tg, "targetValidator") is Func<LocalTargetInfo, bool> val && !val(target))
                {
                    tg.StopTargeting();
                    throw new ToolException("That target is not valid for this command.");
                }
                act(target);
            }
            // If the action began a new targeting step (two-step abilities), leave it running for the next target.
            if (tg.IsTargeting && !ReferenceEquals(TargeterState(tg), before)) return "next_target_needed";
            if (tg.IsTargeting) tg.StopTargeting();
            return "targeted " + (target.HasThing ? target.Thing.LabelShort : Util.Cell(target.Cell));
        }

        static object UseGizmo(Args a)
        {
            Map map = Util.Map();
            Thing t = GizmoOwner(a);
            var gizmos = VisibleGizmos(t);
            Gizmo g = PickByLabel(gizmos, GizmoLabel, a, "gizmo");
            if (g.Disabled) throw new ToolException("'" + GizmoLabel(g) + "' is disabled: " + Clean(g.disabledReason));

            LocalTargetInfo? target = ReadTarget(map, a, "target_x", "target_z", "target_thing_id");
            LocalTargetInfo? second = ReadTarget(map, a, "second_x", "second_z", null);
            var result = new Dictionary<string, object> { { "pressed", GizmoLabel(g) }, { "on", Clean(t.LabelCap) } };

            if (g is Designator des)
            {
                if (target == null) throw new ToolException("'" + GizmoLabel(g) + "' needs a target: pass target_x/target_z or target_thing_id.");
                LocalTargetInfo tgt = target.Value;
                AcceptanceReport ok = tgt.HasThing ? des.CanDesignateThing(tgt.Thing) : des.CanDesignateCell(tgt.Cell);
                if (!ok.Accepted) throw new ToolException("Cannot do that there: " + (ok.Reason ?? "not allowed"));
                if (tgt.HasThing) des.DesignateThing(tgt.Thing); else des.DesignateSingleCell(tgt.Cell);
                des.Finalize(true);
                result["result"] = "designated";
                return result;
            }

            var winsBefore = Find.WindowStack.Windows.ToList();
            FloatMenu fmBefore = Find.WindowStack.FloatMenu;
            if (Find.Targeter.IsTargeting) Find.Targeter.StopTargeting();
            Designator desBefore = Find.DesignatorManager.SelectedDesignator;

            g.ProcessInput(new UnityEngine.Event());

            Designator picked = Find.DesignatorManager.SelectedDesignator;
            if (picked != null && picked != desBefore)
            {
                // The button chose a placement tool (Build copy, Reinstall...), which waits for a map click.
                try
                {
                    if (target == null) throw new ToolException("'" + GizmoLabel(g) + "' places something: pass target_x/target_z (cell) or target_thing_id.");
                    LocalTargetInfo tgt = target.Value;
                    if (a.Has("rotation"))
                    {
                        FieldInfo rf = null;
                        for (Type rt = picked.GetType(); rt != null && rf == null; rt = rt.BaseType) rf = rt.GetField("placingRot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                        if (rf == null) throw new ToolException("This placement tool has no rotation.");
                        rf.SetValue(picked, new Rot4(((a.Int("rotation") % 4) + 4) % 4));
                        result["rotation"] = new Rot4(((a.Int("rotation") % 4) + 4) % 4).ToStringHuman();
                    }
                    AcceptanceReport ok = tgt.HasThing ? picked.CanDesignateThing(tgt.Thing) : picked.CanDesignateCell(tgt.Cell);
                    if (!ok.Accepted) throw new ToolException("Cannot place there: " + Clean(ok.Reason ?? "not allowed"));
                    if (tgt.HasThing) picked.DesignateThing(tgt.Thing); else picked.DesignateSingleCell(tgt.Cell);
                    picked.Finalize(true);
                    result["result"] = "placed " + Clean(picked.LabelCap) + " at " + Util.Cell(tgt.Cell);
                }
                finally { Find.DesignatorManager.Deselect(); }
                return result;
            }

            if (g is Command_Toggle ct)
            {
                try { result["now_on"] = ct.isActive?.Invoke(); } catch { }
            }

            if (Find.Targeter.IsTargeting)
            {
                if (target == null)
                {
                    Find.Targeter.StopTargeting();
                    throw new ToolException("'" + GizmoLabel(g) + "' needs a target: pass target_x/target_z or target_thing_id.");
                }
                string note = CompleteTargeting(target.Value);
                if (note == "next_target_needed")
                {
                    if (second == null)
                    {
                        Find.Targeter.StopTargeting();
                        throw new ToolException("'" + GizmoLabel(g) + "' needs a second target: pass second_x/second_z too.");
                    }
                    note = CompleteTargeting(second.Value);
                }
                result["result"] = note;
            }

            if (Find.WorldTargeter.IsTargeting)
            {
                var wt = WorldTargetArg(a);
                if (wt == null) { Find.WorldTargeter.StopTargeting(); throw new ToolException("'" + GizmoLabel(g) + "' needs a world target: target_tile or target_object_id."); }
                result["result"] = CompleteWorldTargeting(wt.Value);
            }

            FloatMenu fm = Find.WindowStack.FloatMenu;
            if (fm != null && fm != fmBefore)
                result["float_menu"] = DescribeOptions(FloatMenuOptions(fm));
            var opened = Find.WindowStack.Windows.Where(w => !winsBefore.Contains(w) && !(w is FloatMenu)).Select(w => w.GetType().Name).ToList();
            if (opened.Count > 0) result["opened_windows"] = opened;
            return result;
        }

        // =================================================================== helpers: generic windows

        /// <summary>Dialog_BeginRitual: who does what (roles, spectators, the prisoner), and the quality forecast a player sees.</summary>
        static Dictionary<string, object> RitualDialogInfo(Window w)
        {
            if (w.GetType().Name.IndexOf("Ritual", StringComparison.OrdinalIgnoreCase) < 0 && w.GetType().Name.IndexOf("LordJob", StringComparison.OrdinalIgnoreCase) < 0) return null;
            object asg = null;
            for (Type t = w.GetType(); t != null && asg == null && t != typeof(Window); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (f.FieldType.Name.IndexOf("Assignments", StringComparison.OrdinalIgnoreCase) >= 0) { asg = f.GetValue(w); if (asg != null) break; }
            var d = new Dictionary<string, object>();
            if (asg != null)
            {
                var roleFor = asg.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(m => m.Name == "RoleForPawn" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(Pawn));
                var rows = new List<object>();
                var parts = asg.GetType().GetProperty("Participants")?.GetValue(asg, null) as System.Collections.IEnumerable;
                if (parts != null)
                    foreach (object o in parts)
                    {
                        if (!(o is Pawn p)) continue;
                        object role = null;
                        try { var ps = roleFor?.GetParameters(); role = roleFor?.Invoke(asg, ps.Length == 1 ? new object[] { p } : new object[] { p, true }); } catch { }
                        string rl = null;
                        try { rl = role == null ? null : Clean((role.GetType().GetProperty("Label")?.GetValue(role, null) ?? ReadMember(role, "label") ?? role.ToString()).ToString()); } catch { }
                        rows.Add(Clean(p.LabelShort) + (p.IsPrisoner ? " (prisoner)" : "") + ": " + (rl ?? "spectator"));
                    }
                d["participants"] = rows;
                d["participant_count"] = rows.Count;
            }
            // Quality forecast: any parameterless method or property returning a float with 'Quality' in its name.
            for (Type t = w.GetType(); t != null && t != typeof(Window); t = t.BaseType)
            {
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (m.Name.IndexOf("Quality", StringComparison.OrdinalIgnoreCase) >= 0 && m.GetParameters().Length == 0 && m.ReturnType == typeof(float) && !d.ContainsKey("expected_quality_pct"))
                        try { d["expected_quality_pct"] = Math.Round((float)m.Invoke(w, null) * 100f); } catch { }
                foreach (PropertyInfo pi in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (pi.Name.IndexOf("Quality", StringComparison.OrdinalIgnoreCase) >= 0 && pi.PropertyType == typeof(float) && pi.GetIndexParameters().Length == 0 && !d.ContainsKey("expected_quality_pct"))
                        try { d["expected_quality_pct"] = Math.Round((float)pi.GetValue(w, null) * 100f); } catch { }
            }
            if (!d.ContainsKey("expected_quality_pct")) d["expected_quality_note"] = "The game shows the forecast on the dialog; this version exposes no quality value to read. More participants and a better spot raise it.";
            return d;
        }

        /// <summary>index if given, else the topmost dialog, else the topmost real window.</summary>
        static int AnyWindowIndex(Args a)
        {
            if (a.Has("index")) return a.Int("index");
            try { return DialogIndex(a, false); } catch (ToolException) { }
            var wins = Find.WindowStack?.Windows;
            if (wins != null)
                for (int k = wins.Count - 1; k >= 0; k--)
                    if (!wins[k].GetType().Name.StartsWith("ImmediateWindow") && !(wins[k] is MainTabWindow_Inspect)) return k;
            throw new ToolException("No open window. Use list_windows.");
        }

        static Window WindowAt(int i)
        {
            var wins = Find.WindowStack?.Windows;
            if (wins == null || i < 0 || i >= wins.Count) throw new ToolException("No window at index " + i + ". Use list_windows.");
            Window w = wins[i];
            string ns = w.GetType().Namespace ?? "";
            if (!Policy.DevMode && (ns.StartsWith("LudeonTK") || w.GetType().Name.IndexOf("Debug", StringComparison.OrdinalIgnoreCase) >= 0))
                throw new ToolException(w.GetType().Name + " is a developer window (debug mode only).");
            return w;
        }

        static IEnumerable<FieldInfo> WindowFieldInfos(Window w)
        {
            for (Type t = w.GetType(); t != null && t != typeof(Window); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!f.Name.StartsWith("<")) yield return f;
        }

        static object FieldValue(object v, int depth = 0)
        {
            if (v == null) return null;
            switch (v)
            {
                case string s: return s.Length > 400 ? s.Substring(0, 400) + "..." : s;
                case bool _: case int _: case float _: case double _: case long _: return v;
                case Enum e: return e.ToString();
                case Def d: return d.defName;
                case Thing t: return Clean(t.LabelShort) + " (" + t.thingIDNumber + ")";
                case Faction fa: return fa.Name;
            }
            if (depth == 0 && v is System.Collections.IEnumerable list && !(v is System.Collections.IDictionary))
            {
                var items = new List<object>();
                foreach (object o in list)
                {
                    object x = FieldValue(o, 1);
                    if (x == null) return null; // a list of things we cannot show
                    items.Add(x);
                    if (items.Count >= 40) { items.Add("..."); break; }
                }
                return items;
            }
            return null;
        }

        static Dictionary<string, object> WindowFields(Window w)
        {
            var d = new Dictionary<string, object>();
            foreach (FieldInfo f in WindowFieldInfos(w))
            {
                if (typeof(Delegate).IsAssignableFrom(f.FieldType) || (f.FieldType.Namespace ?? "").StartsWith("UnityEngine")) continue;
                object v;
                try { v = FieldValue(f.GetValue(w)); } catch { continue; }
                if (v != null && !d.ContainsKey(f.Name)) d[f.Name] = v;
            }
            return d;
        }

        static readonly System.Text.RegularExpressions.Regex ActionName = new System.Text.RegularExpressions.Regex(
            "^(Handle|Accept|Confirm|Cancel|Click|Select|Reset|Randomize|Done|Finish|Next|Back|Go|Apply|Load|Save|Start|Begin|DoNext|DoBack|TryStart|TryAccept)|(Clicked|Pressed|Button)$");

        // accept: Enter alone does nothing for many dialogs (naming windows read the key inside their own GUI code). Call what their Accept button calls.
        static string AcceptWindow(Window w, string tn)
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            // Dialog_GiveName family (faction/settlement/pawn/ship names): validate, Named(), NamedSecond(), close.
            Type gn = null;
            for (Type t = w.GetType(); t != null; t = t.BaseType) if (t.Name == "Dialog_GiveName") { gn = t; break; }
            if (gn != null)
            {
                string cur = gn.GetField("curName", F)?.GetValue(w) as string ?? "";
                bool useSecond = gn.GetField("useSecondName", F)?.GetValue(w) is bool b && b;
                string second = gn.GetField("curSecondName", F)?.GetValue(w) as string ?? "";
                MethodInfo valid = gn.GetMethod("NameIsValid", F, null, new[] { typeof(string) }, null);
                MethodInfo named = gn.GetMethod("Named", F, null, new[] { typeof(string) }, null);
                MethodInfo namedSecond = gn.GetMethod("NamedSecond", F, null, new[] { typeof(string) }, null);
                if (named == null) throw new ToolException("Dialog_GiveName.Named(string) not found on " + tn + "; methods: " + string.Join(", ", gn.GetMethods(F).Select(x => x.Name).Distinct()));
                try
                {
                    if (valid != null)
                    {
                        object rep = valid.Invoke(w, new object[] { cur });
                        var ok = rep?.GetType().GetProperty("Accepted")?.GetValue(rep, null);
                        if (ok is bool okb && !okb)
                            throw new ToolException("The game rejects the name '" + cur + "' (" + (rep?.GetType().GetProperty("Reason")?.GetValue(rep, null) ?? "invalid") + "). Change it with set_window_text.");
                    }
                    named.Invoke(w, new object[] { cur });
                    if (useSecond && namedSecond != null && !string.IsNullOrWhiteSpace(second)) namedSecond.Invoke(w, new object[] { second });
                }
                catch (TargetInvocationException e) { throw new ToolException("accept failed: " + (e.InnerException?.Message ?? e.Message)); }
                if (Find.WindowStack.Windows.Contains(w)) w.Close();
                return "Accepted " + tn + " (name '" + cur + "'" + (useSecond ? ", second name '" + second + "'" : "") + ")";
            }
            // Dialogs with their own accept method (Dialog_ChooseMemes.TryAccept etc.)
            foreach (string mn in new[] { "TryAccept", "Accept", "DoAccept" })
            {
                MethodInfo m = w.GetType().GetMethod(mn, F, null, Type.EmptyTypes, null);
                if (m == null) continue;
                try { m.Invoke(w, null); }
                catch (TargetInvocationException e) { throw new ToolException(mn + " failed: " + (e.InnerException?.Message ?? e.Message)); }
                return "Ran " + mn + " on " + tn + (Find.WindowStack.Windows.Contains(w) ? " (window still open: the game refused, check its fields with inspect_window)" : " (window closed)");
            }
            w.OnAcceptKeyPressed();
            bool open = Find.WindowStack.Windows.Contains(w);
            return "Pressed Enter on " + tn + (open ? " (window still open: this dialog ignores Enter; see inspect_window actions)" : " (window closed)");
        }

        /// <summary>Run a named window action (as window_action does) and describe the result.</summary>
        static string WindowActionByLabel(Window w, string act)
        {
            MethodInfo m = WindowActions(w).FirstOrDefault(x => string.Equals(x.Name, act, StringComparison.OrdinalIgnoreCase));
            if (m == null) return "No '" + act + "' action on " + w.GetType().Name + "; use window_action on the open dialog.";
            try { m.Invoke(w, null); }
            catch (TargetInvocationException e) { return act + " failed: " + (e.InnerException?.Message ?? e.Message); }
            return "Ran " + m.Name + (Find.WindowStack.Windows.Contains(w) ? " (dialog still open: read it with inspect_window)" : " (dialog closed)");
        }

        static List<MethodInfo> WindowActions(Window w)
        {
            var list = new List<MethodInfo>();
            for (Type t = w.GetType(); t != null && t != typeof(Window); t = t.BaseType)
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name.StartsWith("<") || m.IsSpecialName || m.GetParameters().Length != 0 || m.ContainsGenericParameters) continue;
                    if (m.Name == "OnAcceptKeyPressed" || m.Name == "OnCancelKeyPressed") continue; // offered as accept / cancel
                    if (!ActionName.IsMatch(m.Name)) continue;
                    if (list.Any(x => x.Name == m.Name)) continue;
                    list.Add(m);
                }
            return list;
        }

        // =================================================================== helpers: designators

        class DesEntry { public DesignationCategoryDef cat; public Designator des; public string name; }

        static List<DesEntry> AllDesignators()
        {
            var list = new List<DesEntry>();
            var seenDes = new HashSet<string>();
            foreach (DesignationCategoryDef cat in DefDatabase<DesignationCategoryDef>.AllDefs)
            {
                IEnumerable<Designator> top;
                try { top = cat.AllResolvedAndIdeoDesignators.ToList(); } catch { top = cat.AllResolvedDesignators; }
                foreach (Designator d in top)
                {
                    var flat = d is Designator_Dropdown dd ? dd.Elements : new List<Designator> { d };
                    foreach (Designator e in flat)
                    {
                        if (e == null || e is Designator_Place) continue; // buildings: place_blueprint
                        if (!seenDes.Add(e.GetType().FullName + "|" + Clean(e.LabelCap))) continue; // Cancel/Deconstruct repeat in every category
                        bool vis;
                        try { vis = e.Visible; } catch { vis = true; }
                        if (!vis) continue;
                        list.Add(new DesEntry { cat = cat, des = e, name = e.GetType().Name.Replace("Designator_", "") });
                    }
                }
            }
            // Same class used more than once (e.g. paint colours): add the label to keep names unique.
            foreach (var g in list.GroupBy(x => x.name).Where(g => g.Count() > 1))
                foreach (var x in g) x.name = x.name + ":" + Clean(x.des.LabelCap);
            return list;
        }

        static object UseDesignator(Args a)
        {
            Map map = Util.Map();
            var all = AllDesignators();
            string key = a.ReqStr("designator");
            var match = all.Where(x => string.Equals(x.name, key, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(Clean(x.des.LabelCap), key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
                match = all.Where(x => x.name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       Clean(x.des.LabelCap).IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (match.Count == 0) throw new ToolException("No designator '" + key + "'. See list_designators.");
            if (match.Count > 1 && match.Select(x => x.des).Distinct().Count() > 1)
                throw new ToolException("'" + key + "' matches: " + string.Join(", ", match.Select(x => x.name)) + ". Use the exact name.");
            Designator des = match[0].des;
            if (des.Disabled) throw new ToolException(match[0].name + " is disabled: " + Clean(des.disabledReason));

            if (des is Designator_AreaAllowed)
            {
                string area = a.Str("area");
                var areas = map.areaManager.AllAreas.Where(x => x.AssignableAsAllowed()).ToList();
                if (string.IsNullOrEmpty(area)) throw new ToolException("Pass area (allowed area label). Areas: " + string.Join(", ", areas.Select(x => x.Label)));
                Area ar = areas.FirstOrDefault(x => string.Equals(x.Label, area, StringComparison.OrdinalIgnoreCase));
                if (ar == null) throw new ToolException("No allowed area '" + area + "'. Areas: " + string.Join(", ", areas.Select(x => x.Label)));
                Designator_AreaAllowed.selectedArea = ar;
            }

            // Zone-add designators extend the selected zone; select the named one, or nothing for a new zone.
            Find.Selector.ClearSelection();
            Zone expandZone = null;
            if (a.Has("zone"))
            {
                expandZone = map.zoneManager.AllZones.FirstOrDefault(x => string.Equals(x.label, a.Str("zone"), StringComparison.OrdinalIgnoreCase));
                if (expandZone == null) throw new ToolException("No zone '" + a.Str("zone") + "'. Zones: " + string.Join(", ", map.zoneManager.AllZones.Select(x => x.label)));
                if (!(des is Designator_ZoneAdd)) throw new ToolException("zone= only works with zone-add designators (stockpile, dumping, growing...).");
                Find.Selector.Select(expandZone, false, false);
            }

            if (a.Has("thing_id"))
            {
                Thing t = Util.FindThingById(map, a.Int("thing_id"));
                AcceptanceReport ok = des.CanDesignateThing(t);
                if (!ok.Accepted) throw new ToolException("Cannot designate " + t.LabelShort + ": " + (ok.Reason ?? "not allowed"));
                des.DesignateThing(t);
                des.Finalize(true);
                return match[0].name + " on " + t.LabelShort + " (" + t.thingIDNumber + ")";
            }

            if (!a.Has("x") || !a.Has("z")) throw new ToolException("Pass x,z (and x2,z2) or thing_id.");
            CellRect rect = Util.ReadRect(a);
            var valid = new List<IntVec3>();
            string firstReason = null;
            foreach (IntVec3 c in rect.Cells)
            {
                if (!Policy.CanSee(map, c)) continue;
                AcceptanceReport r = des.CanDesignateCell(c);
                if (r.Accepted) valid.Add(c);
                else if (firstReason == null && !string.IsNullOrEmpty(r.Reason)) firstReason = r.Reason;
            }
            if (valid.Count == 0)
                throw new ToolException("No valid cells for " + match[0].name + " in that rectangle" + (firstReason != null ? ": " + Clean(firstReason) : "") + ".");
            int zonesBefore = map.zoneManager.AllZones.Count;
            int expandBefore = expandZone?.CellCount ?? 0;
            // The game's zone tool extends a zone when the first cell given already belongs to it (it then drops that cell).
            if (expandZone != null && expandZone.Cells.Count > 0) valid.Insert(0, expandZone.Cells[0]);
            des.DesignateMultiCell(valid);
            if (expandZone != null) valid.RemoveAt(0);
            var res = new Dictionary<string, object> { { "designator", match[0].name }, { "cells", valid.Count }, { "skipped_cells", rect.Area - valid.Count } };
            if (expandZone != null) res["zone"] = expandZone.label + ": " + expandBefore + " -> " + expandZone.CellCount + " cells";
            if (map.zoneManager.AllZones.Count > zonesBefore)
                res["WARNING_new_zone"] = "Some cells did not touch the existing zone, so the game made a new zone. Use list_zones / set_zone to fix.";
            if (firstReason != null && valid.Count < rect.Area) res["skip_reason_example"] = Clean(firstReason);
            Zone zoneNow = map.zoneManager.ZoneAt(valid[0]);
            if (zoneNow != null) res["zone_at_first_cell"] = zoneNow.label + " (" + zoneNow.CellCount + " cells)";
            return res;
        }
    }

    /// <summary>
    /// Records the top-left messages ('X cannot reach Y', 'Research finished'...). They have no letter and fade after a few
    /// seconds, so the live list is read every frame (by reflection; no Harmony needed).
    /// </summary>
    public static class MessageLog
    {
        static readonly FieldInfo LiveField = typeof(Messages).GetField("liveMessages", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo IdField = typeof(Message).GetField("ID", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly List<Dictionary<string, object>> entries = new List<Dictionary<string, object>>();
        static readonly HashSet<int> seen = new HashSet<int>();
        static int nextSeq = 1;
        const int Max = 300;

        public static int LatestSeq => nextSeq - 1;

        public static List<Dictionary<string, object>> Since(int seq) => entries.Where(e => (int)e["seq"] > seq).ToList();

        public static void Poll()
        {
            if (LiveField == null) return; // also records at the main menu (New Colony page refusals)
            if (!(LiveField.GetValue(null) is List<Message> live)) return;
            foreach (Message m in live)
            {
                int id = IdField != null ? (int)IdField.GetValue(m) : m.GetHashCode();
                if (!seen.Add(id)) continue;
                string where = null;
                try
                {
                    if (m.lookTargets != null && m.lookTargets.Any)
                    {
                        GlobalTargetInfo t = m.lookTargets.PrimaryTarget;
                        if (t.IsValid && t.Cell.IsValid) where = t.Cell.x + "," + t.Cell.z;
                    }
                }
                catch { }
                entries.Add(new Dictionary<string, object>
                {
                    { "seq", nextSeq++ }, { "tick", Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame : 0 }, { "kind", m.def?.defName },
                    { "text", (m.text ?? "").StripTags() }, { "where", where }
                });
                if (entries.Count > Max) entries.RemoveAt(0);
            }
            if (seen.Count > 5000) { seen.Clear(); foreach (Message m in live) if (IdField != null) seen.Add((int)IdField.GetValue(m)); }
        }
    }
}
