using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using Verse;

namespace ClaudeBridge.Design
{
    /// <summary>Live terrain data for the blueprinter: what the ground at each cell can (not) hold.</summary>
    public static class DesignTerrain
    {
        public static byte Classify(Map map, IntVec3 c, bool includeExisting)
        {
            if (!c.InBounds(map)) return Terr.Other;
            if (!Policy.CanSee(map, c)) return Terr.Fog;
            TerrainDef t = c.GetTerrain(map);
            Building edifice = null;
            try { edifice = c.GetEdifice(map); } catch { }
            if (edifice != null && edifice.def.building != null && (edifice.def.building.isNaturalRock || edifice.def.building.isResourceRock)) return Terr.Rock;
            if (t != null && t.IsWater) return t.passability == Traversability.Impassable ? Terr.DeepWater : Terr.ShallowWater;
            if (t != null && t.passability == Traversability.Impassable) return Terr.Other;
            foreach (Thing th in c.GetThingList(map))
            {
                if (th is Blueprint || th is Frame) { if (!includeExisting) return Terr.Existing; continue; }
                if (th.def.category != ThingCategory.Building) continue;
                if (th.Faction != Faction.OfPlayer) return Terr.Existing;   // ruins, ancient hydrants and other things that are not ours: always in the way
                if (!includeExisting) return Terr.Existing;
            }
            if (t != null)
            {
                bool heavy = true;
                try { heavy = t.affordances != null && t.affordances.Contains(TerrainAffordanceDefOf.Heavy); } catch { }
                if (!heavy) return Terr.Marsh;   // soft ground (marsh, mud): walkable but cannot carry walls
            }
            return Terr.Ok;
        }

        public static void Scan(Map map, int ox, int oz, int w, int h, bool includeExisting, out byte[] terrain, out float[] fertility)
        {
            terrain = new byte[w * h]; fertility = new float[w * h];
            for (int z = 0; z < h; z++)
                for (int x = 0; x < w; x++)
                {
                    var c = new IntVec3(ox + x, 0, oz + z); int k = z * w + x;
                    terrain[k] = Classify(map, c, includeExisting);
                    try { fertility[k] = c.InBounds(map) ? map.fertilityGrid.FertilityAt(c) : 0f; } catch { fertility[k] = 1f; }
                }
        }

        static char Glyph(byte t)
        {
            switch (t)
            {
                case Terr.Rock: return '^'; case Terr.DeepWater: return '~'; case Terr.ShallowWater: return '-'; case Terr.Marsh: return '"';
                case Terr.Fog: return '?'; case Terr.Existing: return '#'; case Terr.Other: return '!'; default: return '.';
            }
        }

        public static Dictionary<string, object> Describe(Map map, int ox, int oz, int w, int h, bool includeExisting)
        {
            Scan(map, ox, oz, w, h, includeExisting, out byte[] t, out float[] f);
            var counts = new Dictionary<string, int>();
            double fs = 0; int fn = 0;
            for (int k = 0; k < t.Length; k++)
            {
                string n = Terr.Name(t[k]); counts[n] = counts.TryGetValue(n, out int c) ? c + 1 : 1;
                if (t[k] == Terr.Ok) { fs += f[k]; fn++; }
            }
            var sb = new StringBuilder();
            for (int z = h - 1; z >= 0; z--) { for (int x = 0; x < w; x++) sb.Append(Glyph(t[z * w + x])); sb.Append('\n'); }
            int bad = t.Count(v => Terr.Hard(v) || Terr.Soft(v));
            return new Dictionary<string, object>
            {
                { "area", "x " + ox + ".." + (ox + w - 1) + ", z " + oz + ".." + (oz + h - 1) + " (top row is z=" + (oz + h - 1) + ")" },
                { "cells", counts.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                { "buildable_percent", Math.Round(100.0 * (t.Length - bad) / t.Length, 1) },
                { "average_fertility_of_open_ground", fn > 0 ? Math.Round(fs / fn, 2) : 0 },
                { "legend", ". open ground   ^ rock   ~ deep water   - shallow water   \" marsh/soft   ? fog   # existing building   ! unbuildable" },
                { "grid", sb.ToString() }
            };
        }

        /// <summary>Best windows of the given size on the whole map: few rock/water/fog cells, near the colony.</summary>
        public static List<Dictionary<string, object>> FindSites(Map map, int w, int h, int count, bool includeExisting, bool preferFertile = false)
        {
            int mw = map.Size.x, mh = map.Size.z;
            var bad = new int[(mw + 1) * (mh + 1)]; var fert = new double[(mw + 1) * (mh + 1)];
            for (int z = 0; z < mh; z++)
                for (int x = 0; x < mw; x++)
                {
                    var cell = new IntVec3(x, 0, z); byte t = Classify(map, cell, includeExisting);
                    // Existing zones (fields, stockpiles, dumps) are in use: a new site must not land on them (Spiritfold).
                    bool ok = !(Terr.Hard(t) || Terr.Soft(t)) && (includeExisting || map.zoneManager.ZoneAt(cell) == null); int b = ok ? 0 : 1;
                    double f = 0; if (ok) { try { f = map.fertilityGrid.FertilityAt(cell); } catch { f = 1; } }
                    int i = (z + 1) * (mw + 1) + (x + 1);
                    bad[i] = b + bad[z * (mw + 1) + (x + 1)] + bad[(z + 1) * (mw + 1) + x] - bad[z * (mw + 1) + x];
                    fert[i] = f + fert[z * (mw + 1) + (x + 1)] + fert[(z + 1) * (mw + 1) + x] - fert[z * (mw + 1) + x];
                }
            Func<int, int, int> badIn = (x0, z0) => bad[(z0 + h) * (mw + 1) + (x0 + w)] - bad[z0 * (mw + 1) + (x0 + w)] - bad[(z0 + h) * (mw + 1) + x0] + bad[z0 * (mw + 1) + x0];
            Func<int, int, double> fertIn = (x0, z0) => fert[(z0 + h) * (mw + 1) + (x0 + w)] - fert[z0 * (mw + 1) + (x0 + w)] - fert[(z0 + h) * (mw + 1) + x0] + fert[z0 * (mw + 1) + x0];

            // where the colony is: the average of colonists, else the home area, else the map centre
            double fx = mw / 2.0, fz = mh / 2.0;
            try
            {
                var cols = PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => p.Map == map).ToList();
                if (cols.Count > 0) { fx = cols.Average(p => p.Position.x); fz = cols.Average(p => p.Position.z); }
            }
            catch { }

            var found = new List<Tuple<double, int, int, double, double, double>>();
            for (int z0 = 2; z0 + h < mh - 2; z0 += 3)
                for (int x0 = 2; x0 + w < mw - 2; x0 += 3)
                {
                    int b = badIn(x0, z0); double frac = b / (double)(w * h), avgFert = (w * h - b) > 0 ? fertIn(x0, z0) / (w * h - b) : 0;
                    double dist = Math.Sqrt(Math.Pow(x0 + w / 2.0 - fx, 2) + Math.Pow(z0 + h / 2.0 - fz, 2));
                    found.Add(Tuple.Create(frac * 100 + dist * 0.15 + (preferFertile ? (1 - Math.Min(1.2, avgFert) / 1.2) * 40 : 0), x0, z0, frac, dist, avgFert));
                }
            var picks = new List<Dictionary<string, object>>(); var used = new List<int[]>();
            foreach (var f in found.OrderBy(t => t.Item1))
            {
                if (used.Any(u => Math.Abs(u[0] - f.Item2) < w / 2 && Math.Abs(u[1] - f.Item3) < h / 2)) continue;
                used.Add(new[] { f.Item2, f.Item3 });
                picks.Add(new Dictionary<string, object>
                {
                    { "anchor_x", f.Item2 }, { "anchor_z", f.Item3 }, { "covers", "x " + f.Item2 + ".." + (f.Item2 + w - 1) + ", z " + f.Item3 + ".." + (f.Item3 + h - 1) },
                    { "unbuildable_percent", Math.Round(f.Item4 * 100, 1) }, { "distance_from_colonists", Math.Round(f.Item5) }, { "average_fertility", Math.Round(f.Item6, 2) }
                });
                if (picks.Count >= count) break;
            }
            return picks;
        }
    }
}
