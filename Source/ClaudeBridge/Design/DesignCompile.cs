using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge.Design
{
    public sealed class MapZoneRequest { public string Type, Plant, Name; public bool ChunksOnly; public List<IntVec3> Cells = new List<IntVec3>(); }

    public sealed class CompileResult
    {
        public Plan Plan;
        public List<string> Warnings = new List<string>();
        public Dictionary<string, int> Counts = new Dictionary<string, int>();
        public List<MapZoneRequest> MapZones = new List<MapZoneRequest>();
    }

    /// <summary>Turns an engine result into a concrete Plan (real defs, materials, rotations, map coordinates).</summary>
    public static class DesignCompile
    {
        static readonly char[] Dirs = { 'n', 'e', 's', 'w' };

        public static CompileResult ToPlan(Output o, DesignDoc.Prepared prep, Map map, string planName)
        {
            var res = new CompileResult { Plan = new Plan { name = planName, notes = "Compiled from design" } };
            var plan = res.Plan; Theme th = prep.Theme; int ax = prep.AnchorX, az = prep.AnchorZ, W = o.W;
            var stuffCache = new Dictionary<string, string>(); var missing = new HashSet<string>();
            Func<ThingDef, string, string> stuffFor = (def, pref) =>
            {
                string key = def.defName + "|" + pref; if (stuffCache.TryGetValue(key, out string s)) return s;
                s = DesignCatalogQuery.BestStuff(def, map, pref); stuffCache[key] = s; return s;
            };
            Func<int, bool> blocked = k => prep.Input.Terrain != null && (Terr.Hard(prep.Input.Terrain[k]) || Terr.Soft(prep.Input.Terrain[k]));
            int skipped = 0;

            string wallDefName = th.WallDef ?? DesignCatalogQuery.DefaultWall();
            string doorDefName = (th.Openings.TryGetValue("door", out var od) ? od.Def : null) ?? DesignCatalogQuery.DefaultDoor();
            string gateDefName = th.Openings.TryGetValue("gate", out var og) && og.Def != null ? og.Def : doorDefName;
            string doorStuffPref = th.Openings.TryGetValue("door", out od) ? od.Stuff : null;
            string gateStuffPref = th.Openings.TryGetValue("gate", out og) && og.Stuff != null ? og.Stuff : doorStuffPref;
            if (wallDefName == null) res.Warnings.Add("no wall building found in this game; walls are skipped");

            Action<PlanItem> add = it => { plan.AddThing(it); };

            // ---- walls
            int walls = 0;
            for (int k = 0; k < o.T.Length; k++)
            {
                if (o.T[k] != Cell.Wall) continue;
                if (blocked(k)) { skipped++; continue; }
                o.ExWalls.TryGetValue(k, out ExWall ew);
                string def = ew?.Def ?? wallDefName; if (def == null) continue;
                ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(def); if (td == null) { if (missing.Add(def)) res.Warnings.Add("wall def '" + def + "' does not exist"); continue; }
                add(new PlanItem { def = td.defName, stuff = stuffFor(td, ew?.Stuff ?? th.WallStuff), x = ax + k % W, z = az + k / W, rot = 0 });
                walls++;
            }
            res.Counts["walls"] = walls;

            // ---- doors / openings
            int dcount = 0, gaps = 0;
            foreach (PlacedDoor d in o.Doors)
            {
                foreach (int[] c in d.Cells)
                {
                    int k = c[1] * W + c[0]; if (blocked(k)) { skipped++; continue; }
                    string def = d.Def; string pref = null;
                    if (d.Type == "door") { def = def ?? doorDefName; pref = doorStuffPref; }
                    else if (d.Type == "gate") { def = def ?? gateDefName; pref = gateStuffPref; }
                    else if (def == null) { gaps++; continue; }          // arch / wide opening: just a gap
                    if (def == null) continue;
                    ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(def); if (td == null) { if (missing.Add(def)) res.Warnings.Add("door def '" + def + "' does not exist"); continue; }
                    add(new PlanItem { def = td.defName, stuff = stuffFor(td, d.Stuff ?? pref ?? th.WallStuff), x = ax + c[0], z = az + c[1], rot = d.Axis == 'v' ? 1 : 0 });
                    dcount++;
                }
            }
            res.Counts["doors"] = dcount; res.Counts["open_gaps"] = gaps;

            // ---- floors
            int floors = 0; var badFloor = new HashSet<string>();
            Func<string, string> okFloor = f => { if (string.IsNullOrEmpty(f)) return null; if (DefDatabase<TerrainDef>.GetNamedSilentFail(f) != null) return f; if (badFloor.Add(f)) res.Warnings.Add("floor '" + f + "' does not exist (design_catalog kind=floors)"); return null; };
            for (int k = 0; k < o.T.Length; k++)
            {
                byte t = o.T[k]; string f = null; o.ExFloors.TryGetValue(k, out string exf);
                int zi = o.ZoneOf[k];
                if (t == Cell.Floor && zi >= 0) f = exf ?? o.Zones[zi].Floor;
                else if (t == Cell.Door) { f = exf; if (f == null) foreach (PlacedDoor d in o.Doors) if (d.Cells.Any(c => c[1] * W + c[0] == k)) { int za = d.ZoneA >= 0 ? d.ZoneA : d.ZoneB; if (za >= 0 && za < o.Zones.Count && !o.Zones[za].Open) f = o.Zones[za].Floor; break; } }
                else if (t == Cell.Yard && zi >= 0) f = exf ?? o.Zones[zi].Floor;
                else if (t == Cell.Path) f = exf ?? (o.PathOwner[k] > 0 ? o.Zones[o.PathOwner[k] - 1].Floor : th.PathFloor);
                else f = exf;
                f = okFloor(f); if (f == null) continue;
                if (blocked(k)) { skipped++; continue; }
                plan.floors[Shapes_Key(ax + k % W, az + k / W)] = f; floors++;
            }
            res.Counts["floor_cells"] = floors;

            // ---- furniture
            int items = 0;
            foreach (PlacedItem it in o.Items)
            {
                ThingDef td = GameCatalog.Find(it.Def); if (td == null) { if (missing.Add(it.Def)) res.Warnings.Add("building '" + it.Def + "' does not exist"); continue; }
                bool bad = false; for (int j = 0; j < it.H && !bad; j++) for (int i = 0; i < it.W; i++) { int k = (it.Z + j) * W + it.X + i; if (k >= 0 && k < o.T.Length && blocked(k)) { bad = true; break; } }
                if (bad) { skipped++; continue; }
                int rot = it.Rot >= 0 ? it.Rot : DeriveRot(td, it, ax, az);
                IntVec3 center = CenterFor(td, rot, ax + it.X, az + it.Z);
                add(new PlanItem { def = td.defName, stuff = stuffFor(td, it.Stuff ?? th.FurnStuff), x = center.x, z = center.z, rot = rot });
                items++;
            }
            res.Counts["furniture"] = items;
            if (skipped > 0) res.Warnings.Add(skipped + " planned cell(s) were skipped because the ground there cannot be built on (see terrain warnings)");

            // ---- game zones (growing / stockpile / dumping) requested by the design
            foreach (Zone z in o.Zones)
            {
                if (z.MapZone == null) continue;
                string type = DesignDoc.Str(DesignDoc.Get(z.MapZone, "type")); if (string.IsNullOrEmpty(type)) continue;
                var req = new MapZoneRequest { Type = type.ToLowerInvariant(), Plant = DesignDoc.Str(DesignDoc.Get(z.MapZone, "plant")), ChunksOnly = DesignDoc.Bool(DesignDoc.Get(z.MapZone, "chunks_only")), Name = z.Name };
                int zi = o.Zones.IndexOf(z);
                for (int k = 0; k < o.T.Length; k++)
                {
                    if (o.ZoneOf[k] != zi) continue; if (o.T[k] != Cell.Floor && o.T[k] != Cell.Yard) continue; if (blocked(k)) continue;
                    // furniture inside a storage room still lets the zone cover the free cells; skip cells under items
                    req.Cells.Add(new IntVec3(ax + k % W, 0, az + k / W));
                }
                if (req.Cells.Count > 0) res.MapZones.Add(req);
            }
            return res;
        }

        static long Shapes_Key(int x, int z) => ClaudeBridge.Shapes.Key(x, z);

        /// <summary>Pick the rotation that puts the working side / seat front where the engine wanted it, using the def's own data.</summary>
        public static int DeriveRot(ThingDef td, PlacedItem it, int ax, int az)
        {
            if (!td.rotatable) return 0;
            bool square = td.size.x == td.size.z;
            bool swapped = !square && it.W == td.size.z && it.H == td.size.x;
            var allowed = new List<int>();
            for (int r = 0; r < 4; r++) if (square || ((r % 2 == 1) == swapped)) allowed.Add(r);
            if (allowed.Count == 0) allowed.AddRange(new[] { 0, 1, 2, 3 });
            int want = Array.IndexOf(Dirs, it.Face); if (want < 0) want = 2;

            if (td.hasInteractionCell)
            {
                int best = allowed[0];
                foreach (int r in allowed)
                {
                    IntVec3 c = CenterFor(td, r, ax + it.X, az + it.Z);
                    IntVec3 ic = c + td.interactionCellOffset.RotatedBy(new Rot4(r));
                    CellRect rect = GenAdj.OccupiedRect(c, new Rot4(r), td.size);
                    int dir = ic.z > rect.maxZ ? 0 : ic.z < rect.minZ ? 2 : ic.x > rect.maxX ? 1 : ic.x < rect.minX ? 3 : -1;
                    if (dir == want) { best = r; break; }
                }
                return best;
            }
            // Wall attachments (wall lamps, wall torches: building.isAttachment, Placeworker_AttachedToWall) point their rotation AT the wall they
            // hang on (verified in game 2026-11-28: a lamp with the wall to its south only places with rot 2), so they get the opposite of the front.
            if (td.building != null && td.building.isAttachment)
            {
                int toWall = (want + 2) % 4;
                return allowed.Contains(toWall) ? toWall : allowed[0];
            }
            // Everything else turns its FRONT toward its rotation: seats, shelves and bookcases (checked in game: rotation North = front faces north),
            // and beds, whose rotation points to the FEET (RimWorld's BedUtility puts the pillow at the opposite end). So rot = the engine's facing.
            return allowed.Contains(want) ? want : allowed[0];
        }

        /// <summary>The cell RimWorld stores as the thing's position for a footprint whose south-west corner is (minX,minZ).</summary>
        public static IntVec3 CenterFor(ThingDef td, int rot, int minX, int minZ)
        {
            var r = new Rot4(((rot % 4) + 4) % 4);
            for (int dz = 0; dz < Math.Max(1, td.size.z) + 1; dz++)
                for (int dx = 0; dx < Math.Max(1, td.size.x) + 1; dx++)
                {
                    var c = new IntVec3(minX + dx, 0, minZ + dz);
                    CellRect rect = GenAdj.OccupiedRect(c, r, td.size);
                    if (rect.minX == minX && rect.minZ == minZ) return c;
                }
            return new IntVec3(minX, 0, minZ);
        }
    }
}
