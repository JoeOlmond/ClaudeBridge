using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Zones (list, edit, delete), stockpile filters and priority, and a debug tool to destroy loose things.
    /// Found missing while playing: chunks inside the house could not be moved out because every stockpile accepted them.
    /// </summary>
    public static partial class Tools
    {
        static Zone FindZone(Map map, string name)
        {
            var zones = map.zoneManager.AllZones;
            var z = zones.FirstOrDefault(q => string.Equals(q.label, name, StringComparison.OrdinalIgnoreCase))
                    ?? zones.FirstOrDefault(q => q.label.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (z == null) throw new ToolException("No zone named '" + name + "'. Zones: " + string.Join(", ", zones.Select(q => q.label)));
            return z;
        }

        static void ApplyFilterTokens(ThingFilter f, string tokens, bool allow)
        {
            foreach (string raw in tokens.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim();
                var cat = DefDatabase<ThingCategoryDef>.AllDefs.FirstOrDefault(c => string.Equals(c.defName, t, StringComparison.OrdinalIgnoreCase));
                if (cat != null) { f.SetAllow(cat, allow); continue; }
                var td = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(c => string.Equals(c.defName, t, StringComparison.OrdinalIgnoreCase));
                if (td == null) throw new ToolException("'" + t + "' is neither a ThingCategoryDef nor a ThingDef defName (try query_defs type=thing, or categories like Chunks, Foods, ResourcesRaw, StoneBlocks, Corpses).");
                f.SetAllow(td, allow);
            }
        }

        static Dictionary<string, object> DescribeZone(Zone z)
        {
            var cells = z.Cells;
            var d = new Dictionary<string, object>
            {
                { "name", z.label },
                { "type", z is Zone_Growing ? "growing" : z is Zone_Stockpile ? "stockpile" : z.GetType().Name },
                { "cells", cells.Count },
                { "bounds", cells.Count == 0 ? "" : "x " + cells.Min(c => c.x) + ".." + cells.Max(c => c.x) + ", z " + cells.Min(c => c.z) + ".." + cells.Max(c => c.z) }
            };
            if (z is Zone_Growing g) d["plant"] = g.GetPlantDefToGrow()?.defName;
            if (z is Zone_Stockpile s)
            {
                d["priority"] = s.settings.Priority.ToString();
                var f = s.settings.filter;
                var allowed = f.AllowedThingDefs.ToList();
                d["allows_count"] = allowed.Count;
                d["allows_sample"] = string.Join(", ", allowed.Take(14).Select(x => x.defName));
                d["allows_chunks"] = allowed.Any(x => x.defName.StartsWith("Chunk"));
                d["allows_corpses"] = allowed.Any(x => x.IsCorpse);
            }
            return d;
        }

        static IEnumerable<Tool> ZoneTools()
        {
            yield return new Tool
            {
                Name = "list_zones",
                Description = "List the colony's zones: name, type, cell count, bounds, growing plant, stockpile priority and what a stockpile allows.",
                InputSchema = Schema.Of(),
                Handler = a => Util.Map().zoneManager.AllZones.Select(DescribeZone).ToList()
            };

            yield return new Tool
            {
                Name = "set_zone",
                Description = "Edit a zone by name (see list_zones): rename it, delete it, change a stockpile's priority " +
                              "(Low, Normal, Preferred, Important, Critical) or a growing zone's plant. Deleting leaves items where they are.",
                InputSchema = Schema.Of(
                    Schema.Str("zone", "Zone name (or part of it)", true),
                    Schema.Str("rename", "New name"),
                    Schema.Bool("delete", "Delete the zone"),
                    Schema.Str("priority", "Stockpile priority"),
                    Schema.Str("plant", "Growing zone: plant defName")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    Zone z = FindZone(map, a.ReqStr("zone"));
                    if (a.Bool("delete")) { string n = z.label; z.Delete(); return "Deleted zone " + n; }
                    var done = new List<string>();
                    if (!string.IsNullOrWhiteSpace(a.Str("rename"))) { z.label = a.Str("rename"); done.Add("renamed to " + z.label); }
                    if (!string.IsNullOrWhiteSpace(a.Str("priority")))
                    {
                        if (!(z is Zone_Stockpile sp)) throw new ToolException("Only stockpiles have a priority");
                        if (!Enum.TryParse(a.Str("priority"), true, out StoragePriority p) || p == StoragePriority.Unstored)
                            throw new ToolException("priority must be Low, Normal, Preferred, Important or Critical");
                        sp.settings.Priority = p; done.Add("priority " + p);
                    }
                    if (!string.IsNullOrWhiteSpace(a.Str("plant")))
                    {
                        if (!(z is Zone_Growing gz)) throw new ToolException("Only growing zones have a plant");
                        gz.SetPlantDefToGrow(Util.Def<ThingDef>(a.Str("plant"))); done.Add("plant " + a.Str("plant"));
                    }
                    return done.Count == 0 ? "Nothing changed. Give rename, priority, plant or delete=true." : z.label + ": " + string.Join(", ", done);
                }
            };

            yield return new Tool
            {
                Name = "set_stockpile_filter",
                Description = "Set what a stockpile zone OR a storage building (shelf, bookcase... by thing_id) accepts. mode: allow_all or disallow_all first (optional), then allow / disallow = comma list of " +
                              "ThingCategoryDef or ThingDef defNames (Chunks, Foods, ResourcesRaw, StoneBlocks, Corpses, Weapons, Apparel, MealSurvivalPack...). " +
                              "Example for a food store: mode=disallow_all, allow=Foods. For a rock dump: allow=Chunks only. For a bedroom shelf that must not take meat: thing_id=<shelf> disallow=Foods. " +
                              "priority sets the storage priority (Low, Normal, Preferred, Important, Critical).",
                InputSchema = Schema.Of(
                    Schema.Str("zone", "Stockpile zone name (or give thing_id)"),
                    Schema.Int("thing_id", "Storage building id (shelf etc.) instead of a zone"),
                    Schema.Enum("mode", "Reset first", false, "allow_all", "disallow_all"),
                    Schema.Str("allow", "Comma list to allow"),
                    Schema.Str("disallow", "Comma list to disallow"),
                    Schema.Str("priority", "Storage priority: Low, Normal, Preferred, Important, Critical")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    StorageSettings settings;
                    Func<object> describe;
                    if (a.Has("thing_id"))
                    {
                        Thing t = map.listerThings.AllThings.FirstOrDefault(x => x.thingIDNumber == a.Int("thing_id"))
                            ?? throw new ToolException("No thing with id " + a.Int("thing_id"));
                        if (!(t is IStoreSettingsParent ssp) || ssp.GetStoreSettings() == null)
                            throw new ToolException(t.LabelCap + " is not a storage building.");
                        if (t.Faction != Faction.OfPlayer) throw new ToolException(t.LabelCap + " does not belong to the colony.");
                        settings = ssp.GetStoreSettings();
                        describe = () => t.LabelCap + " (" + t.thingIDNumber + ") at " + Util.Cell(t.Position) + ": priority " + settings.Priority +
                            ", allows " + settings.filter.AllowedDefCount + " kinds of thing (" + settings.filter.Summary + ")";
                    }
                    else
                    {
                        if (!(FindZone(map, a.ReqStr("zone")) is Zone_Stockpile sp)) throw new ToolException("Not a stockpile zone (for a shelf or other storage building pass thing_id)");
                        settings = sp.settings;
                        describe = () => DescribeZone(sp);
                    }
                    if (a.Has("priority"))
                    {
                        if (!Enum.TryParse(a.Str("priority"), true, out StoragePriority pr)) throw new ToolException("priority must be Low, Normal, Preferred, Important or Critical");
                        settings.Priority = pr;
                    }
                    var f = settings.filter;
                    string mode = a.Str("mode");
                    if (mode == "allow_all") f.SetAllowAll(null);
                    else if (mode == "disallow_all") f.SetDisallowAll();
                    if (!string.IsNullOrWhiteSpace(a.Str("allow"))) ApplyFilterTokens(f, a.Str("allow"), true);
                    if (!string.IsNullOrWhiteSpace(a.Str("disallow"))) ApplyFilterTokens(f, a.Str("disallow"), false);
                    return describe();
                }
            };

            yield return new Tool
            {
                Name = "destroy_things",
                DevOnly = true,
                Description = "DEBUG: destroy loose things in a rectangle (like the dev 'destroy' tool). kind: items (default), filth, plants. " +
                              "def = optional substring of defName/label (e.g. 'Chunk'). Never touches pawns or buildings. " +
                              "Use for map clutter that colonists should not have to haul, such as rock chunks inside the house.",
                InputSchema = Schema.Of(
                    Schema.Int("x", "Corner x", true), Schema.Int("z", "Corner z", true),
                    Schema.Int("x2", "Opposite corner x"), Schema.Int("z2", "Opposite corner z"),
                    Schema.Enum("kind", "What to destroy", false, "items", "filth", "plants"),
                    Schema.Str("def", "Substring of defName or label")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    var rect = Util.ReadRect(a, 2500);
                    string kind = a.Str("kind", "items"), filter = a.Str("def");
                    if (kind != "items" && kind != "filth" && kind != "plants") throw new ToolException("kind must be items, filth or plants");
                    var counts = new Dictionary<string, int>();
                    foreach (IntVec3 c in rect)
                        foreach (Thing t in map.thingGrid.ThingsListAt(c).ToList())
                        {
                            bool ok = kind == "items" ? t.def.category == ThingCategory.Item
                                    : kind == "filth" ? t is Filth
                                    : kind == "plants" ? t.def.category == ThingCategory.Plant
                                    : throw new ToolException("kind must be items, filth or plants");
                            if (!ok || t is Pawn || t is Corpse && kind != "items") continue;
                            if (!string.IsNullOrEmpty(filter) && t.def.defName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                                && t.LabelNoCount.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            counts[t.def.defName] = (counts.TryGetValue(t.def.defName, out int n) ? n : 0) + 1;
                            t.Destroy();
                        }
                    if (counts.Count == 0)
                    {
                        int nItems = 0, nPlants = 0, nFilth = 0;
                        foreach (IntVec3 cell in rect)
                            foreach (Thing th in map.thingGrid.ThingsListAt(cell))
                            {
                                if (th is Pawn) continue;
                                if (th.def.category == ThingCategory.Item) nItems++;
                                else if (th.def.category == ThingCategory.Plant) nPlants++;
                                if (th is Filth) nFilth++;
                            }
                        return "Nothing matched kind=" + kind + (string.IsNullOrEmpty(filter) ? "" : " def~" + filter) + ". In this rectangle: " + nItems + " items, " +
                               nPlants + " plants, " + nFilth + " filth. Pick kind=items|plants|filth to match what is there.";
                    }
                    return "Destroyed: " + string.Join(", ", counts.Select(k => k.Value + " x " + k.Key));
                }
            };
        }
    }
}
