using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        const string MapLegend =
            "C colonist, H hostile, a animal, p other pawn, # wall/impassable building, D door, + other building, " +
            "b blueprint/frame, ^ natural rock (mineable), T tree, \" harvestable plant (crop, berries, healroot), i item, ~ water, X impassable terrain, " +
            "s stockpile zone, g growing zone, ? fogged/unknown, . open ground. Uppercase/lowercase matter.";

        static IEnumerable<Tool> MapTools()
        {
            yield return new Tool
            {
                Name = "get_map_region",
                Description = "ASCII picture of a rectangle of the map plus a list of notable things in it. Rows go north (top) to south, " +
                              "columns west to east. Max 60x60 per call. Default: a 41x41 area around the colonists. " + MapLegend,
                InputSchema = Schema.Of(
                    Schema.Int("x", "West edge (min x)"), Schema.Int("z", "South edge (min z)"),
                    Schema.Int("width", "Width in cells (default 41, max 60)"), Schema.Int("height", "Height in cells (default 41, max 60)"),
                    Schema.Int("x2", "East edge (instead of width)"), Schema.Int("z2", "North edge (instead of height)"),
                    Schema.Enum("layer", "things (default) | terrain (each floor/soil type gets a letter, legend returned) | roof (r = built roof, R = thick/mountain roof)", false, "things", "terrain", "roof")),
                Handler = MapRegion
            };

            yield return new Tool
            {
                Name = "find_things",
                Description = "Find things on the map. kind: items (includes corpses), corpses, containers (crates, caskets, shelves and other buildings that hold items, any faction: the loot of a raided camp), chunks (rock and slag chunks), buildings, blueprints, animals, pawns (every person: colonists, " +
                              "prisoners, guests, hostiles), hostiles, plants, mineables, fires (burning cells; use to find and fight fires). " +
                              "Optional def filter (substring of defName or label), name (substring of a pawn's name/label), forbidden=true/false, wild=true/false (animals: " +
                              "wild vs. the colony's own), a rectangle (x,z,x2,z2) or area=home, and nearest-first sorting from near_x/near_z. " +
                              "Every result has pos \"x,z\" plus numeric x and z (use ${r.results.0.x} in macros); items also say haul_designated and in_storage; animals and pawns say faction/status.",
                InputSchema = Schema.Of(
                    Schema.Enum("kind", "What to look for", true, "items", "corpses", "containers", "chunks", "buildings", "blueprints", "animals", "pawns", "hostiles", "plants", "mineables", "fires"),
                    Schema.Str("name", "Substring of a pawn's name or a thing's label (case-insensitive)"),
                    Schema.Bool("forbidden", "true = only forbidden things, false = only allowed things"),
                    Schema.Bool("wild", "Animals: true = wild only, false = colony animals only"),
                    Schema.Str("faction", "Buildings: colony (default), all, other. Pawns/animals/items: colony, wild (no faction), other, hostile, all, or part of a faction name"),
                    Schema.Int("x", "Rectangle corner x (with z, x2, z2) to search only there"), Schema.Int("z", "Rectangle corner z"),
                    Schema.Int("x2", "Opposite corner x"), Schema.Int("z2", "Opposite corner z"),
                    Schema.Enum("area", "home = only things inside the home area", false, "home"),
                    Schema.Bool("not_haul_designated", "Only things not yet marked for hauling (items/chunks)"),
                    Schema.Str("def", "Substring of defName or label, e.g. 'steel', 'berry', 'Compacted'"),
                    Schema.Int("near_x", "Sort by distance from this x"), Schema.Int("near_z", "Sort by distance from this z"),
                    Schema.Int("limit", "Max results (default 40, max 1000)"), Schema.Int("offset", "Skip this many results (paging; see next_offset)")),
                Handler = FindThings
            };

            yield return new Tool
            {
                Name = "inspect_cell",
                Description = "Everything at one cell: terrain, fertility, roof, temperature of the room, zone, things, and whether it is fogged.",
                InputSchema = Schema.Of(Schema.Int("x", "x", true), Schema.Int("z", "z", true)),
                Handler = a =>
                {
                    Map map = Util.Map();
                    IntVec3 c = Util.ReadCell(a);
                    if (!Policy.CanSee(map, c))
                        return new Dictionary<string, object> { { "cell", Util.Cell(c) }, { "fogged", true }, { "note", "Under the fog of war; a player can't see what's here." } };
                    Room room = c.GetRoom(map);
                    return new Dictionary<string, object>
                    {
                        { "room_stats", RoomStats(room) },
                        { "cell", Util.Cell(c) },
                        { "fogged", c.Fogged(map) },
                        { "terrain", c.GetTerrain(map)?.defName },
                        { "fertility", Math.Round(map.fertilityGrid.FertilityAt(c), 2) },
                        { "designations", map.designationManager.AllDesignationsAt(c).Concat(c.GetThingList(map).SelectMany(t => map.designationManager.AllDesignationsOn(t))).Distinct()
                            .Select(dg => dg.def.defName + (dg.target.HasThing ? " on " + Clean(dg.target.Thing.LabelShort) + " (" + dg.target.Thing.thingIDNumber + ")" : "")).ToList() },
                        { "roof", c.GetRoof(map)?.defName ?? "none" },
                        { "room", room == null || room.PsychologicallyOutdoors ? "outdoors" : room.Role?.label ?? "room" },
                        { "temp_c", Math.Round(c.GetTemperature(map), 1) },
                        { "zone", map.zoneManager.ZoneAt(c)?.label },
                        { "things", c.GetThingList(map).Select(t => new Dictionary<string, object>
                            { { "id", t.thingIDNumber }, { "def", t.def.defName }, { "label", t.LabelCap.ToString() } }).ToList() }
                    };
                }
            };
        }

        /// <summary>Items held by a building: a crate/casket's inner container, or what lies on a storage building's cells.</summary>
        public static List<Thing> ContainerContents(Thing t)
        {
            var res = new List<Thing>();
            if (t is IThingHolder holder)
            {
                ThingOwner owner = holder.GetDirectlyHeldThings();
                if (owner != null) res.AddRange(owner.Where(x => !(x is Pawn)));
            }
            if (t is Building_Storage bs && bs.GetSlotGroup() != null)
                res.AddRange(bs.GetSlotGroup().HeldThings);
            return res;
        }

        /// <summary>Buildings of any faction that hold items: the loot of camps, settlements and ruins.</summary>
        public static IEnumerable<Thing> LootContainers(Map map)
        {
            return map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                .Where(t => Policy.CanSee(map, t.Position) && ContainerContents(t).Count > 0);
        }

        public static Dictionary<string, object> RoomStats(Room room)
        {
            if (room == null || room.PsychologicallyOutdoors) return null;
            var d = new Dictionary<string, object>
            {
                { "role", room.Role?.defName },
                { "cells", room.CellCount },
                { "roofed", !room.OpenRoofCount.Equals(0) ? (object)("open roof cells: " + room.OpenRoofCount) : true }
            };
            foreach (RoomStatDef s in new[] { RoomStatDefOf.Impressiveness, RoomStatDefOf.Wealth, RoomStatDefOf.Space, RoomStatDefOf.Beauty, RoomStatDefOf.Cleanliness })
            {
                float v = room.GetStat(s);
                d[s.defName.ToLowerInvariant()] = Math.Round(v, 1) + " (" + s.GetScoreStage(v)?.label + ")";
            }
            return d;
        }

        static IntVec3 ColonyCenter(Map map)
        {
            var cols = map.mapPawns.FreeColonistsSpawned;
            if (cols.Count == 0) return map.Center;
            return new IntVec3((int)cols.Average(p => p.Position.x), 0, (int)cols.Average(p => p.Position.z));
        }

        static object MapRegion(Args a)
        {
            Map map = Util.Map();
            int w = Math.Max(1, Math.Min(60, a.Has("x2") && a.Has("x") ? Math.Abs(a.Int("x2") - a.Int("x")) + 1 : a.Int("width", 41)));
            int h = Math.Max(1, Math.Min(60, a.Has("z2") && a.Has("z") ? Math.Abs(a.Int("z2") - a.Int("z")) + 1 : a.Int("height", 41)));
            IntVec3 center = ColonyCenter(map);
            int x0 = a.Has("x") ? a.Int("x") : center.x - w / 2;
            int z0 = a.Has("z") ? a.Int("z") : center.z - h / 2;
            var rect = new CellRect(x0, z0, w, h).ClipInsideMap(map);

            string layer = a.Str("layer", "things").ToLowerInvariant();
            if (layer == "terrain" || layer == "roof")
            {
                var letters = new Dictionary<string, char>();
                const string pool = "abcdefghijklmnopqrstuvwxyz0123456789";
                var lsb = new StringBuilder();
                for (int z = rect.maxZ; z >= rect.minZ; z--)
                {
                    lsb.Append(z.ToString().PadLeft(3)).Append(' ');
                    for (int x = rect.minX; x <= rect.maxX; x++)
                    {
                        var c = new IntVec3(x, 0, z);
                        if (!Policy.CanSee(map, c)) { lsb.Append('?'); continue; }
                        if (layer == "roof")
                        {
                            RoofDef rf = map.roofGrid.RoofAt(c);
                            lsb.Append(rf == null ? '.' : rf.isThickRoof ? 'R' : 'r');
                        }
                        else
                        {
                            string tn = c.GetTerrain(map)?.defName ?? "none";
                            if (!letters.TryGetValue(tn, out char ch)) { ch = letters.Count < pool.Length ? pool[letters.Count] : '*'; letters[tn] = ch; }
                            lsb.Append(ch);
                        }
                    }
                    lsb.Append('\n');
                }
                return new Dictionary<string, object>
                {
                    { "layer", layer },
                    { "x_range", rect.minX + ".." + rect.maxX },
                    { "z_range", rect.minZ + ".." + rect.maxZ + " (top row is z=" + rect.maxZ + ")" },
                    { "legend", layer == "roof" ? (object)". none, r built roof, R thick (mountain) roof, ? fogged" : letters.ToDictionary(kv => kv.Value.ToString(), kv => (object)kv.Key) },
                    { "grid", lsb.ToString() }
                };
            }

            var sb = new StringBuilder();
            var notable = new List<string>();
            for (int z = rect.maxZ; z >= rect.minZ; z--)
            {
                sb.Append(z.ToString().PadLeft(3)).Append(' ');
                for (int x = rect.minX; x <= rect.maxX; x++)
                    sb.Append(Glyph(map, new IntVec3(x, 0, z), notable));
                sb.Append('\n');
            }

            return new Dictionary<string, object>
            {
                { "x_range", rect.minX + ".." + rect.maxX },
                { "z_range", rect.minZ + ".." + rect.maxZ + " (top row is z=" + rect.maxZ + ")" },
                { "legend", MapLegend },
                { "grid", sb.ToString() },
                { "notable", notable.Take(80).ToList() }
            };
        }

        static char Glyph(Map map, IntVec3 c, List<string> notable)
        {
            if (!Policy.CanSee(map, c)) return '?';

            Pawn pawn = c.GetFirstPawn(map);
            if (pawn != null)
            {
                notable.Add(pawn.LabelShort + (pawn.Faction != null && pawn.Faction != Faction.OfPlayer ? " [" + pawn.Faction.Name + "]" : "") + " @" + Util.Cell(c));
                if (pawn.IsColonist) return 'C';
                if (pawn.HostileTo(Faction.OfPlayer)) return 'H';
                if (pawn.RaceProps.Animal) return 'a';
                return 'p';
            }

            Building ed = c.GetEdifice(map);
            if (ed != null)
            {
                if (ed.def.building != null && ed.def.building.isNaturalRock) return '^';
                if (ed is Building_Door) return 'D';
                if (ed.Faction == Faction.OfPlayer && ed.def.passability != Traversability.Impassable)
                    notable.Add(ed.LabelCap + " id:" + ed.thingIDNumber + " @" + Util.Cell(c));
                return ed.def.passability == Traversability.Impassable ? '#' : '+';
            }

            List<Thing> things = c.GetThingList(map);
            Thing bp = things.FirstOrDefault(t => t is Blueprint || t is Frame);
            if (bp != null) return 'b';
            Thing building = things.FirstOrDefault(t => t.def.category == ThingCategory.Building);
            if (building != null)
            {
                if (building.Position == c) notable.Add(building.LabelCap + " id:" + building.thingIDNumber + " @" + Util.Cell(c));
                return '+';
            }
            Thing item = things.FirstOrDefault(t => t.def.category == ThingCategory.Item);
            if (item != null) return 'i';
            Plant plant = c.GetPlant(map);
            // Only trees and plants that yield something (crops, berry bushes, healroot) are shown; grass reads as open ground.
            if (plant != null)
            {
                if (plant.def.plant.IsTree) return 'T';
                if (plant.def.plant.harvestedThingDef != null) return '"';
            }

            Zone zone = map.zoneManager.ZoneAt(c);
            if (zone is Zone_Stockpile) return 's';
            if (zone is Zone_Growing) return 'g';

            TerrainDef terrain = c.GetTerrain(map);
            if (terrain.IsWater) return '~';
            if (terrain.passability == Traversability.Impassable) return 'X';
            return '.';
        }

        static object FindThings(Args a)
        {
            Map map = Util.Map();
            string kind = a.ReqStr("kind").ToLowerInvariant();
            string filter = a.Str("def");
            int limit = Math.Max(1, Math.Min(1000, a.Int("limit", 40)));
            int offset = Math.Max(0, a.Int("offset", 0));

            IEnumerable<Thing> things;
            switch (kind)
            {
                case "items": things = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => t.def.category == ThingCategory.Item && Policy.CanSee(map, t.Position)); break;
                case "chunks": things = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => ChunkUtil.IsChunk(t.def) && Policy.CanSee(map, t.Position)); break;
                case "buildings":
                    // Default: the colony's own buildings. faction=all / other also lists camp, settlement and ruin buildings
                    // (raided camps keep their loot in crates and shelves that belong to the camp's faction).
                    string fac = (a.Str("faction") ?? "colony").ToLowerInvariant();
                    things = fac == "colony" ? map.listerBuildings.allBuildingsColonist.Cast<Thing>()
                        : map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                            .Where(t => Policy.CanSee(map, t.Position) && (fac == "all" || t.Faction != Faction.OfPlayer));
                    break;
                case "blueprints": things = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)); break;
                case "corpses": things = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).Where(t => Policy.CanSee(map, t.Position)); break;
                case "containers": things = LootContainers(map); break;
                case "animals": things = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Animal && Policy.CanSee(map, p.Position)).Cast<Thing>(); break;
                case "pawns":
                    // Carried pawns (a captive on a colonist's shoulder) are not spawned; list them at the carrier's cell.
                    things = map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && p.RaceProps.Humanlike && Policy.CanSee(map, p.Position)).Cast<Thing>()
                        .Concat(map.mapPawns.AllPawns.Where(p => !p.Dead && !p.Spawned && p.RaceProps.Humanlike && p.ParentHolder is Pawn_CarryTracker).Cast<Thing>());
                    break;
                case "hostiles": things = map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && p.HostileTo(Faction.OfPlayer) && Policy.CanSee(map, p.Position)).Cast<Thing>(); break;
                case "plants": things = map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).Where(t => Policy.CanSee(map, t.Position)); break;
                case "fires": things = map.listerThings.ThingsOfDef(ThingDefOf.Fire).Where(t => Policy.CanSee(map, t.Position)); break;
                case "mineables": things = map.listerThings.AllThings.Where(t => t.def.mineable && t.def.building != null && t.def.building.mineableThing != null && Policy.CanSee(map, t.Position)); break;
                default: throw new ToolException("Unknown kind '" + kind + "'. Valid kinds: items, corpses, containers, chunks, buildings, blueprints, animals, pawns, hostiles, plants, mineables, fires");
            }

            string nameFilter = a.Str("name");
            if (!string.IsNullOrEmpty(nameFilter))
                things = things.Where(t => (t.LabelNoCount ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0
                                        || (t is Pawn np && np.Name != null && np.Name.ToStringFull.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0));
            if (a.Has("forbidden"))
            {
                bool wantForbidden = a.Bool("forbidden");
                things = things.Where(t => t.IsForbidden(Faction.OfPlayer) == wantForbidden);
            }
            if (a.Has("wild"))
            {
                bool wantWild = a.Bool("wild");
                things = things.Where(t => t is Pawn wp && (wp.Faction == null) == wantWild);
            }
            if (a.Has("faction") && kind != "buildings")
            {
                // 0.13.4: the faction filter used to apply to buildings only (faction=Touay returned colonists too).
                string fq = a.Str("faction");
                things = things.Where(t =>
                {
                    Faction f = t.Faction;
                    switch (fq.ToLowerInvariant())
                    {
                        case "all": return true;
                        case "colony": return f == Faction.OfPlayer || (t is Pawn cp && (cp.IsPrisonerOfColony || cp.IsSlaveOfColony));
                        case "wild": case "none": return f == null && !(t is Pawn wp2 && wp2.IsPrisonerOfColony);
                        case "other": return f != null && f != Faction.OfPlayer;
                        case "hostile": return t is Pawn hp ? hp.HostileTo(Faction.OfPlayer) : f != null && f.HostileTo(Faction.OfPlayer);
                        default: return f != null && (f.Name ?? "").IndexOf(fq, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                });
            }

            if (!string.IsNullOrEmpty(filter))
                things = things.Where(t => t.def.defName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                                        || t.LabelNoCount.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);

            if (a.Has("x") && a.Has("z"))
            {
                int rx = a.Int("x"), rz = a.Int("z"), rx2 = a.Int("x2", rx), rz2 = a.Int("z2", rz);
                var rect = CellRect.FromLimits(Math.Min(rx, rx2), Math.Min(rz, rz2), Math.Max(rx, rx2), Math.Max(rz, rz2));
                things = things.Where(t => rect.Contains(t.Position));
            }
            else if (a.Has("x") != a.Has("z")) throw new ToolException("Give both x and z (and x2, z2) for a rectangle.");
            if (string.Equals(a.Str("area"), "home", StringComparison.OrdinalIgnoreCase))
                things = things.Where(t => map.areaManager.Home[t.Position]);
            if (a.Bool("not_haul_designated"))
                things = things.Where(t => map.designationManager.DesignationOn(t, DesignationDefOf.Haul) == null);

            if (a.Has("near_x") && a.Has("near_z"))
            {
                var near = new IntVec3(a.Int("near_x"), 0, a.Int("near_z"));
                things = things.OrderBy(t => t.Position.DistanceToSquared(near));
            }

            var list = things.ToList();
            var page = list.Skip(offset).Take(limit).ToList();
            var extra = new Dictionary<string, object>();
            if (offset + page.Count < list.Count)
            {
                extra["truncated"] = true;
                extra["next_offset"] = offset + page.Count;
                extra["note"] = "Showing " + page.Count + " of " + list.Count + ". Pass offset=" + (offset + page.Count) + " (and/or a higher limit, max 1000, or a def filter) for the rest.";
            }
            var res = new Dictionary<string, object>
            {
                { "total", list.Count }, { "returned", page.Count }, { "offset", offset },
                { "paging", extra.Count == 0 ? null : extra },
                { "results", page.Select(t =>
                {
                    var d = new Dictionary<string, object>
                    {
                        { "id", t.thingIDNumber }, { "def", t.def.defName }, { "label", Clean(t.LabelCap) },
                        { "pos", Util.Cell(t.Position) }, { "x", t.Position.x }, { "z", t.Position.z }
                    };
                    if (t.stackCount > 1) d["count"] = t.stackCount;
                    if (t.def.category == ThingCategory.Item)
                    {
                        if (map.designationManager.DesignationOn(t, DesignationDefOf.Haul) != null) d["haul_designated"] = true;
                        if (t.IsInValidStorage()) d["in_storage"] = true;
                    }
                    if (t.IsForbidden(Faction.OfPlayer)) d["forbidden"] = true;
                    if (t is Plant pl) d["growth_pct"] = Util.Pct(pl.Growth);
                    if (t is Pawn pw)
                    {
                        if (pw.Downed) d["downed"] = true;
                        d["faction"] = pw.Faction == null ? (pw.RaceProps.Animal ? "wild" : "none") : pw.Faction == Faction.OfPlayer ? "colony" : pw.Faction.Name;
                        if (pw.RaceProps.Humanlike)
                            d["status"] = pw.IsPrisonerOfColony ? "prisoner" : pw.IsSlaveOfColony ? "slave" : pw.IsColonist ? "colonist"
                                        : pw.HostileTo(Faction.OfPlayer) ? "hostile" : pw.Faction == null ? "wild" : pw.GuestStatus != null ? "guest" : "visitor";
                        try { if (pw.IsQuestLodger()) d["quest_lodger"] = true; } catch { }
                        if (!pw.Spawned && pw.ParentHolder is Pawn_CarryTracker ct) { d["carried_by"] = Clean(ct.pawn.LabelShort); d["pos"] = Util.Cell(ct.pawn.Position); d["x"] = ct.pawn.Position.x; d["z"] = ct.pawn.Position.z; }
                        if (pw.RaceProps.Animal && pw.needs?.food != null) d["food_pct"] = Util.Pct(pw.needs.food.CurLevelPercentage);
                    }
                    if (t is Fire fr) d["size"] = Math.Round(fr.fireSize, 2);
                    if (t.def.category == ThingCategory.Building)
                    {
                        if (t.Faction != Faction.OfPlayer) d["faction"] = t.Faction?.Name ?? "none";
                        var held = ContainerContents(t);
                        if (held.Count > 0) d["contents"] = held.Take(12).Select(h => Clean(h.LabelCap)).ToList();
                        if (t is Building_Casket bc) d["can_open"] = bc.CanOpen;
                    }
                    return d;
                }).ToList() }
            };
            // The agent's own notes (pros, cons, tips) on the kinds of things listed, once per def.
            var notes = ItemNotes.For(page.Concat(page.Where(t => t.def.category == ThingCategory.Building).SelectMany(ContainerContents)));
            if (notes != null) res["item_notes"] = notes;
            return res;
        }
    }

    /// <summary>Rock and slag chunks. Unlike other items, colonists only haul them when they carry a Haul designation.</summary>
    public static class ChunkUtil
    {
        static ThingCategoryDef chunksCat;

        public static bool IsChunk(ThingDef d)
        {
            if (d == null || d.category != ThingCategory.Item) return false;
            if (d.defName.StartsWith("Chunk", StringComparison.Ordinal)) return true;
            if (chunksCat == null) chunksCat = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("Chunks");
            if (chunksCat == null || d.thingCategories == null) return false;
            foreach (ThingCategoryDef c in d.thingCategories)
                for (ThingCategoryDef p = c; p != null; p = p.parent)
                    if (p == chunksCat) return true;
            return false;
        }

        /// <summary>Chunks in the home area that nobody will move: not in a stockpile that accepts them and not marked for hauling.</summary>
        public static List<Thing> LooseInBase(Map map)
        {
            return map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                .Where(t => IsChunk(t.def) && t.Spawned && map.areaManager.Home[t.Position]
                            && !t.IsInValidStorage()
                            && map.designationManager.DesignationOn(t, DesignationDefOf.Haul) == null)
                .ToList();
        }
    }
}
