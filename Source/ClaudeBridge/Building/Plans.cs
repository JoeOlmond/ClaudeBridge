using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Verse;

namespace ClaudeBridge
{
    /// <summary>One planned building at a cell (its center cell, as RimWorld positions things).</summary>
    public class PlanItem
    {
        public string def;
        public string stuff;
        public int x, z, rot;
        public string quality;

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            { "def", def }, { "stuff", stuff }, { "x", x }, { "z", z }, { "rot", rot }, { "quality", quality }
        };

        public static PlanItem FromJson(Dictionary<string, object> d)
        {
            var a = new Args(d);
            return new PlanItem { def = a.Str("def"), stuff = a.Str("stuff"), x = a.Int("x"), z = a.Int("z"), rot = a.Int("rot"), quality = a.Str("quality") };
        }
    }

    /// <summary>
    /// A design drawn before anything touches the map: buildings (one per footprint), floors (one per cell)
    /// and roof cells, all in absolute map coordinates. Later additions replace overlapping earlier ones,
    /// so a door drawn onto a planned wall simply takes that cell.
    /// </summary>
    public class Plan
    {
        public string name;
        public string notes;
        public Dictionary<long, PlanItem> things = new Dictionary<long, PlanItem>();
        public Dictionary<long, string> floors = new Dictionary<long, string>();
        public HashSet<long> roof = new HashSet<long>();

        /// <summary>Every cell covered by a planned building's footprint → that building's key.</summary>
        public Dictionary<long, long> Occupancy()
        {
            var occ = new Dictionary<long, long>();
            foreach (var kv in things)
                foreach (IntVec3 c in Footprint(kv.Value))
                    occ[Shapes.Key(c.x, c.z)] = kv.Key;
            return occ;
        }

        public static IEnumerable<IntVec3> Footprint(PlanItem it)
        {
            BuildableDef def = (BuildableDef)DefDatabase<ThingDef>.GetNamedSilentFail(it.def) ?? DefDatabase<TerrainDef>.GetNamedSilentFail(it.def);
            IntVec2 size = def != null ? Builder.Size(def) : new IntVec2(1, 1);
            return GenAdj.OccupiedRect(new IntVec3(it.x, 0, it.z), Builder.ParseRot(it.rot), size).Cells;
        }

        static BuildableDef DefOf(string name) =>
            (BuildableDef)DefDatabase<ThingDef>.GetNamedSilentFail(name) ?? DefDatabase<TerrainDef>.GetNamedSilentFail(name);

        /// <summary>Planned buildings that adding it would remove and that are not a harmless swap (same building again, or a door into a wall).</summary>
        public List<string> Conflicts(PlanItem it)
        {
            var occ = Occupancy();
            var keys = new HashSet<long>();
            foreach (IntVec3 c in Footprint(it))
                if (occ.TryGetValue(Shapes.Key(c.x, c.z), out long owner)) keys.Add(owner);
            var res = new List<string>();
            BuildableDef nd = DefOf(it.def);
            foreach (long k in keys)
            {
                PlanItem old = things[k];
                if (Builder.HarmlessReplace(nd, DefOf(old.def))) continue;
                res.Add(old.def + "@" + old.x + "," + old.z);
            }
            return res;
        }

        /// <summary>Add a building, removing any planned buildings its footprint overlaps. Returns how many were replaced.</summary>
        public int AddThing(PlanItem it, List<string> replacedDefs = null)
        {
            var occ = Occupancy();
            var victims = new HashSet<long>();
            foreach (IntVec3 c in Footprint(it))
                if (occ.TryGetValue(Shapes.Key(c.x, c.z), out long owner)) victims.Add(owner);
            foreach (long v in victims)
            {
                if (replacedDefs != null && things.TryGetValue(v, out PlanItem old)) replacedDefs.Add(old.def + "@" + Shapes.FromKey(v).x + "," + Shapes.FromKey(v).z);
                things.Remove(v);
            }
            things[Shapes.Key(it.x, it.z)] = it;
            return victims.Count;
        }

        public bool Empty => things.Count == 0 && floors.Count == 0 && roof.Count == 0;

        public CellRect Bounds()
        {
            var cells = new List<IntVec3>();
            foreach (var it in things.Values) cells.AddRange(Footprint(it));
            cells.AddRange(floors.Keys.Select(Shapes.FromKey));
            cells.AddRange(roof.Select(Shapes.FromKey));
            if (cells.Count == 0) return CellRect.Empty;
            return CellRect.FromLimits(cells.Min(c => c.x), cells.Min(c => c.z), cells.Max(c => c.x), cells.Max(c => c.z));
        }

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            { "name", name }, { "notes", notes },
            { "things", things.Values.Select(t => (object)t.ToJson()).ToList() },
            { "floors", floors.Select(kv => (object)new Dictionary<string, object>
                { { "x", Shapes.FromKey(kv.Key).x }, { "z", Shapes.FromKey(kv.Key).z }, { "def", kv.Value } }).ToList() },
            { "roof", roof.Select(k => (object)(Shapes.FromKey(k).x + "," + Shapes.FromKey(k).z)).ToList() }
        };

        public static Plan FromJson(Dictionary<string, object> d)
        {
            var p = new Plan { name = d.TryGetValue("name", out object n) ? n as string : "unnamed", notes = d.TryGetValue("notes", out object no) ? no as string : null };
            if (d.TryGetValue("things", out object t) && t is List<object> tl)
                foreach (var o in tl.OfType<Dictionary<string, object>>())
                {
                    PlanItem it = PlanItem.FromJson(o);
                    p.things[Shapes.Key(it.x, it.z)] = it;
                }
            if (d.TryGetValue("floors", out object f) && f is List<object> fl)
                foreach (var o in fl.OfType<Dictionary<string, object>>())
                {
                    var a = new Args(o);
                    p.floors[Shapes.Key(a.Int("x"), a.Int("z"))] = a.Str("def");
                }
            if (d.TryGetValue("roof", out object r) && r is List<object> rl)
                foreach (var o in rl.OfType<string>())
                {
                    string[] xz = o.Split(',');
                    if (xz.Length == 2 && int.TryParse(xz[0], out int rx) && int.TryParse(xz[1], out int rz)) p.roof.Add(Shapes.Key(rx, rz));
                }
            return p;
        }

        /// <summary>Move, rotate (90° steps, counter-clockwise like the compass 0=N→3=W) or mirror the whole plan around a pivot.</summary>
        public void Transform(int dx, int dz, int quarterTurnsCW, bool mirrorX, bool mirrorZ, int px, int pz)
        {
            Func<int, int, IntVec3> map = (x, z) =>
            {
                int rx = x - px, rz = z - pz;
                if (mirrorX) rx = -rx;
                if (mirrorZ) rz = -rz;
                for (int i = 0; i < ((quarterTurnsCW % 4) + 4) % 4; i++) { int t = rx; rx = rz; rz = -t; } // 90° clockwise: (x,z) → (z,-x)
                return new IntVec3(rx + px + dx, 0, rz + pz + dz);
            };
            Func<int, int> mapRot = r =>
            {
                if (mirrorX && (r == 1 || r == 3)) r = 4 - r;
                if (mirrorZ && (r == 0 || r == 2)) r = 2 - r;
                return (r + quarterTurnsCW) % 4;
            };

            var newThings = new Dictionary<long, PlanItem>();
            foreach (PlanItem it in things.Values)
            {
                IntVec3 c = map(it.x, it.z);
                newThings[Shapes.Key(c.x, c.z)] = new PlanItem { def = it.def, stuff = it.stuff, quality = it.quality, x = c.x, z = c.z, rot = mapRot(((it.rot % 4) + 4) % 4) };
            }
            things = newThings;
            floors = floors.ToDictionary(kv => { IntVec3 c = map(Shapes.FromKey(kv.Key).x, Shapes.FromKey(kv.Key).z); return Shapes.Key(c.x, c.z); }, kv => kv.Value);
            roof = new HashSet<long>(roof.Select(k => { IntVec3 c = map(Shapes.FromKey(k).x, Shapes.FromKey(k).z); return Shapes.Key(c.x, c.z); }));
        }
    }

    /// <summary>All plans, saved to a JSON file in RimWorld's config folder so they survive restarts.</summary>
    public static class PlanStore
    {
        static Dictionary<string, Plan> plans;

        static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "ClaudeBridgePlans.json");

        public static Dictionary<string, Plan> All
        {
            get
            {
                if (plans == null) Load();
                return plans;
            }
        }

        public static Plan Get(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ToolException("Missing plan name");
            if (!All.TryGetValue(name, out Plan p))
                throw new ToolException("No plan named '" + name + "'. Plans: " + (All.Count == 0 ? "(none)" : string.Join(", ", All.Keys)));
            return p;
        }

        static void Load()
        {
            plans = new Dictionary<string, Plan>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return;
                if (Json.Parse(File.ReadAllText(FilePath)) is List<object> list)
                    foreach (var o in list.OfType<Dictionary<string, object>>())
                    {
                        Plan p = Plan.FromJson(o);
                        plans[p.name] = p;
                    }
            }
            catch (Exception e)
            {
                Log.Warning("[ClaudeBridge] Could not load plans from " + FilePath + ": " + e.Message);
            }
        }

        public static void Save()
        {
            try
            {
                File.WriteAllText(FilePath, Json.Serialize(All.Values.Select(p => (object)p.ToJson()).ToList()));
            }
            catch (Exception e)
            {
                Log.Warning("[ClaudeBridge] Could not save plans: " + e.Message);
            }
        }
    }
}
