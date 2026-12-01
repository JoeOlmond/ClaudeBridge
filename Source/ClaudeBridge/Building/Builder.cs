using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Shared placement logic used by place_blueprint and plan_apply: resolve defs and materials,
    /// validate a cell, then place a blueprint or (in god mode) build instantly.
    /// </summary>
    public static class Builder
    {
        public static BuildableDef ResolveBuildable(string defName, bool forPlan = false)
        {
            BuildableDef def = (BuildableDef)DefDatabase<ThingDef>.GetNamedSilentFail(defName) ?? DefDatabase<TerrainDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                // Forgiving lookup: case-insensitive defName or label, buildings and floors only.
                def = DefDatabase<ThingDef>.AllDefs.Where(d => d.category == ThingCategory.Building)
                        .Cast<BuildableDef>()
                        .Concat(DefDatabase<TerrainDef>.AllDefs.Cast<BuildableDef>())
                        .FirstOrDefault(d => string.Equals(d.defName, defName, StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(d.label, defName, StringComparison.OrdinalIgnoreCase));
            }
            if (def == null) throw new ToolException("Unknown building or floor '" + defName + "'. Try query_defs type=building or type=floor.");

            if (forPlan) return def; // designs may use things not researched yet; plan_view flags them

            // Crafted furniture (piano, sculptures, ...) has no architect entry; god mode may still spawn it.
            if (def is ThingDef td && !td.BuildableByPlayer && !(Policy.GodMode && td.category == ThingCategory.Building))
                throw new ToolException(def.defName + " is not player-buildable" + (td.Minifiable ? " (it is crafted at a workbench, then installed; debug + god mode can spawn it directly)" : ""));
            if (!def.IsResearchFinished && !Policy.GodMode)
                throw new ToolException(def.defName + " needs research first");
            return def;
        }

        /// <summary>Material for a stuff-made building: the named one (validated) or the game's default. Null for non-stuff defs.</summary>
        public static ThingDef ResolveStuff(BuildableDef def, string stuffName)
        {
            ThingDef thingDef = def as ThingDef;
            if (thingDef == null || !thingDef.MadeFromStuff) return null;
            ThingDef stuff = !string.IsNullOrEmpty(stuffName) ? Util.Def<ThingDef>(stuffName) : GenStuff.DefaultStuffFor(thingDef);
            if (stuff == null || !stuff.IsStuff || !thingDef.stuffCategories.Any(c => stuff.stuffProps.categories.Contains(c)))
                throw new ToolException((stuff?.defName ?? "That material") + " is not a valid material for " + def.defName +
                    ". Valid categories: " + string.Join(", ", thingDef.stuffCategories.Select(c => c.defName)));
            return stuff;
        }

        public static QualityCategory ParseQuality(string q)
        {
            switch ((q ?? "normal").ToLowerInvariant())
            {
                case "awful": return QualityCategory.Awful;
                case "poor": return QualityCategory.Poor;
                case "good": return QualityCategory.Good;
                case "excellent": return QualityCategory.Excellent;
                case "masterwork": return QualityCategory.Masterwork;
                case "legendary": return QualityCategory.Legendary;
                default: return QualityCategory.Normal;
            }
        }

        public static Rot4 ParseRot(int r) => new Rot4(((r % 4) + 4) % 4);

        /// <summary>Placement order so plans build sensibly: floors, then walls/doors, then everything else.</summary>
        public static int BuildOrder(BuildableDef def)
        {
            if (def is TerrainDef) return 0;
            if (def is ThingDef td && (td.IsDoor || (td.passability == Traversability.Impassable && td.fillPercent >= 0.99f))) return 1;
            return 2;
        }

        public static bool IsWallLike(BuildableDef d)
        {
            if (!(d is ThingDef td) || td.IsDoor) return false;
            return td.defName == "Wall" || (td.graphicData != null && (td.graphicData.linkFlags & LinkFlags.Wall) != 0);
        }

        /// <summary>Replacing old with new loses nothing the player meant to keep: the same building again, or a door set into a wall.</summary>
        public static bool HarmlessReplace(BuildableDef newDef, BuildableDef oldDef)
        {
            if (newDef == null || oldDef == null) return false;
            if (newDef == oldDef) return true;
            if (!(newDef is ThingDef nd) || !IsWallLike(oldDef)) return false;
            // Doors, coolers, vents and other wall-mounted buildings belong in a wall (Maw: a cooler in a planned wall needed force=true).
            return nd.IsDoor || IsWallMounted(nd);
        }

        public static bool IsWallMounted(ThingDef d)
        {
            if (d == null || d.building == null) return false;
            if (d.placeWorkers != null && d.placeWorkers.Any(p => p.Name.IndexOf("Cooler", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("Vent", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("WallAttachment", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            if (d.thingClass != null && (d.thingClass.Name.Contains("Cooler") || d.thingClass.Name.Contains("Vent"))) return true;
            return d.building.isAttachment;
        }

        /// <summary>Player blueprints and frames that placing def here would wipe (the game silently replaces overlapping blueprints).</summary>
        public static List<Thing> WouldRemove(Map map, BuildableDef def, IntVec3 c, Rot4 rot)
        {
            var list = new List<Thing>();
            if (def is TerrainDef) return list;
            foreach (IntVec3 oc in GenAdj.OccupiedRect(c, rot, Size(def)).Cells)
            {
                if (!oc.InBounds(map)) continue;
                foreach (Thing t in oc.GetThingList(map))
                {
                    BuildableDef old;
                    if (t is Blueprint_Build bp) old = bp.def.entityDefToBuild;
                    else if (t is Frame fr) old = fr.def.entityDefToBuild;
                    else continue;
                    if (old == null || old is TerrainDef || HarmlessReplace(def, old) || list.Contains(t)) continue;
                    list.Add(t);
                }
            }
            return list;
        }

        public static string Describe(IEnumerable<Thing> things) =>
            string.Join(", ", things.Take(6).Select(t => t.LabelCap + " at " + Util.Cell(t.Position)));

        /// <summary>Can this be placed here? Same rules as the player, plus god-mode overwrite protection and
        /// (unless force) a refusal to wipe a different blueprint or frame already placed in the footprint.</summary>
        public static bool CanPlace(Map map, BuildableDef def, IntVec3 c, Rot4 rot, ThingDef stuff, bool instant, bool replace, out string failure, bool force = false)
        {
            failure = null;
            if (!c.InBounds(map)) { failure = "out of bounds"; return false; }
            if (!force && !instant)
            {
                var victims = WouldRemove(map, def, c, rot);
                if (victims.Count > 0)
                {
                    failure = "would remove already-placed " + Describe(victims) + " (pass force=true to replace it)";
                    return false;
                }
            }
            AcceptanceReport ok = GenConstruct.CanPlaceBlueprintAt(def, c, rot, map, Policy.GodMode, null, null, stuff);
            if (!ok.Accepted)
            {
                failure = ok.Reason;
                if (string.IsNullOrEmpty(failure))
                {
                    Thing blocker = c.InBounds(map) ? c.GetThingList(map).FirstOrDefault(t => t.def.category == ThingCategory.Building || t is Blueprint || t is Frame) : null;
                    failure = blocker != null ? "occupied by " + blocker.LabelCap + " (" + blocker.thingIDNumber + ")" : "blocked (the game gave no reason)";
                }
                return false;
            }
            if (instant && !replace && def is ThingDef thingDef)
            {
                // God-mode spawning wipes whatever is in the footprint, so refuse to overwrite existing buildings.
                foreach (IntVec3 oc in GenAdj.OccupiedRect(c, rot, thingDef.size).Cells)
                {
                    if (!oc.InBounds(map)) continue;
                    Thing blocker = oc.GetThingList(map).FirstOrDefault(t => t.def.category == ThingCategory.Building);
                    if (blocker != null)
                    {
                        failure = "occupied by " + blocker.LabelCap + " at " + Util.Cell(blocker.Position) + " (replace=true overwrites)";
                        return false;
                    }
                }
            }
            return true;
        }

        public static bool TryPlace(Map map, BuildableDef def, IntVec3 c, Rot4 rot, ThingDef stuff, QualityCategory quality,
                                    bool instant, bool replace, out string failure, bool force = false)
        {
            if (instant) Policy.RequireGod("Instant building");
            if (!CanPlace(map, def, c, rot, stuff, instant, replace, out failure, force)) return false;

            if (!instant)
            {
                // The game's own Build tool spawns zero-work buildings (sleeping spots, marriage spots...) at once instead of
                // placing a blueprint; a zero-work frame never completes and is rebuilt forever. Do the same as the player would.
                bool zeroWork = def is ThingDef td0 && def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) <= 0f;
                if (!zeroWork)
                {
                    Blueprint bp = GenConstruct.PlaceBlueprintForBuild(def, c, map, rot, Faction.OfPlayer, stuff);
                    MarkBlockingPlants(map, bp);
                    return true;
                }
            }

            // Same as the game's own god-mode build: spawn the finished thing (or lay the floor) directly.
            if (def is TerrainDef terrain)
            {
                map.terrainGrid.SetTerrain(c, terrain);
                return true;
            }
            var thingDef = (ThingDef)def;
            Thing thing = ThingMaker.MakeThing(thingDef, stuff);
            if (thing.def.CanHaveFaction) thing.SetFactionDirect(Faction.OfPlayer);
            thing.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Colony);
            GenSpawn.Spawn(thing, c, map, rot, WipeMode.Vanish);
            // Fill fuel (braziers, campfires, generators) so the building works right away.
            CompRefuelable fuel = thing.TryGetComp<CompRefuelable>();
            if (fuel != null) fuel.Refuel(fuel.Props.fuelCapacity);
            return true;
        }

        /// <summary>
        /// Cut orders on plants inside a new blueprint's footprint (Maw: four poplars under walls blocked the base for 4 days;
        /// blueprint_status said only "the game refuses"). Returns how many plants were marked.
        /// </summary>
        public static int MarkBlockingPlants(Map map, Thing bp)
        {
            if (bp == null || !bp.Spawned) return 0;
            int n = 0;
            foreach (IntVec3 cell in bp.OccupiedRect())
            {
                if (!cell.InBounds(map)) continue;
                foreach (Thing t in cell.GetThingList(map).ToList())
                {
                    if (!(t is Plant plant)) continue;
                    bool blocks;
                    try { blocks = GenConstruct.BlocksConstruction(bp, plant); } catch { blocks = true; }
                    if (!blocks) continue;
                    var dm = map.designationManager;
                    if (dm.DesignationOn(plant, DesignationDefOf.CutPlant) != null || dm.DesignationOn(plant, DesignationDefOf.HarvestPlant) != null) continue;
                    dm.AddDesignation(new Designation(plant, DesignationDefOf.CutPlant));
                    n++;
                }
            }
            return n;
        }

        public static IntVec2 Size(BuildableDef def) => def is ThingDef td ? td.size : new IntVec2(1, 1);
    }
}
