using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge.Design
{
    /// <summary>Reads a structure that already exists on the map (built or blueprinted) into an editable design document.</summary>
    public static class DesignCapture
    {

        public static Dictionary<string, object> Capture(Map map, CellRect rect, bool includeBlueprints, string name)
        {
            if (rect.Width > 150 || rect.Height > 150) throw new ToolException("Capture area is " + rect.Width + "x" + rect.Height + "; the maximum is 150x150");
            int ox = rect.minX, oz = rect.minZ, w = rect.Width, h = rect.Height;
            var walls = new List<object>(); var doors = new List<object>(); var items = new List<object>(); var floors = new List<object>();
            var kind = new byte[w * h];                    // 0 open, 1 wall, 2 door
            var floorAt = new string[w * h];
            var seen = new HashSet<Thing>();
            var wallDefs = new Dictionary<string, int>(); var doorDefs = new Dictionary<string, int>(); var furnStuff = new Dictionary<string, int>();
            var roleCount = new Dictionary<int, Dictionary<string, int>>();
            var thingsHere = new List<Tuple<ThingDef, CellRect>>();

            foreach (IntVec3 c in rect)
            {
                if (!Policy.CanSee(map, c)) continue;
                int k = (c.z - oz) * w + (c.x - ox);
                TerrainDef terr = c.GetTerrain(map);
                if (terr != null && terr.designationCategory != null) floorAt[k] = terr.defName;
                foreach (Thing t in c.GetThingList(map))
                {
                    if (!seen.Add(t)) continue;
                    ThingDef td = null; string stuff = null; int rot = t.Rotation.AsInt; IntVec3 pos = t.Position;
                    if (t is Blueprint_Build bp && includeBlueprints && bp.def.entityDefToBuild is ThingDef bd) { td = bd; stuff = bp.stuffToUse?.defName; }
                    else if (t is Frame fr && includeBlueprints && fr.def.entityDefToBuild is ThingDef fd) { td = fd; stuff = fr.Stuff?.defName; }
                    else if (t.def.category == ThingCategory.Building && t.Faction == Faction.OfPlayer && !(t is Blueprint) && !(t is Frame)) { td = t.def; stuff = t.Stuff?.defName; }
                    else if (t is Blueprint_Build bp2 && bp2.def.entityDefToBuild is TerrainDef bt && includeBlueprints) { floorAt[k] = bt.defName; continue; }
                    if (td == null) continue;
                    CellRect r = GenAdj.OccupiedRect(pos, new Rot4(rot), td.size);
                    int lx = r.minX - ox, lz = r.minZ - oz;
                    if (Builder.IsWallLike(td)) { walls.Add(Pt(lx, lz, td.defName, stuff)); if (lx >= 0 && lz >= 0 && lx < w && lz < h) kind[lz * w + lx] = 1; Inc(wallDefs, td.defName + "|" + stuff); }
                    else if (td.IsDoor) { var d = Pt(lx, lz, td.defName, stuff); d["type"] = "door"; doors.Add(d); if (lx >= 0 && lz >= 0 && lx < w && lz < h) kind[lz * w + lx] = 2; Inc(doorDefs, td.defName + "|" + stuff); }
                    else
                    {
                        items.Add(new Dictionary<string, object> { { "def", td.defName }, { "stuff", stuff }, { "x", lx }, { "z", lz }, { "rot", rot } });
                        if (stuff != null) Inc(furnStuff, stuff);
                        thingsHere.Add(Tuple.Create(td, new CellRect(lx, lz, r.Width, r.Height)));
                    }
                }
            }

            // ---- rooms: connected stretches of non-wall, non-door cells that do not touch the edge of the area
            var comp = new int[w * h]; var zones = new List<object>(); int nextId = 1;
            for (int s = 0; s < w * h; s++)
            {
                if (kind[s] != 0 || comp[s] != 0) continue;
                var cells = new List<int>(); var stack = new Stack<int>(); stack.Push(s); comp[s] = -1; bool touchesEdge = false;
                while (stack.Count > 0)
                {
                    int k = stack.Pop(); cells.Add(k); int x = k % w, z = k / w;
                    if (x == 0 || z == 0 || x == w - 1 || z == h - 1) touchesEdge = true;
                    foreach (int[] d in new[] { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } })
                    {
                        int nx = x + d[0], nz = z + d[1]; if (nx < 0 || nz < 0 || nx >= w || nz >= h) continue; int n = nz * w + nx;
                        if (kind[n] != 0 || comp[n] != 0) continue; comp[n] = -1; stack.Push(n);
                    }
                }
                if (touchesEdge || cells.Count < 2) { foreach (int k in cells) comp[k] = -2; continue; }
                int id = nextId++; foreach (int k in cells) comp[k] = id;
                string floor = cells.Where(k => floorAt[k] != null).GroupBy(k => floorAt[k]).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                var contents = new Dictionary<string, int>();
                foreach (var th in thingsHere) if (cells.Any(k => th.Item2.Contains(new IntVec3(k % w, 0, k / w)))) Inc(contents, th.Item1.defName);
                var rz = new Dictionary<string, object>
                {
                    { "id", id }, { "name", "room " + id }, { "type", "room" }, { "kind", "cells" }, { "explicit_walls", true }, { "door", "none" },
                    { "cells", cells.Select(k => (object)new List<object> { k % w, k / w }).ToList() },
                    { "extra", new Dictionary<string, object> { { "contents", string.Join(", ", contents.OrderByDescending(kv => kv.Value).Select(kv => kv.Value + "x " + kv.Key)) } } }
                };
                if (floor != null) rz["floor"] = floor;
                zones.Add(rz);
            }
            // floors that differ from the room floor, or lie outside any room (paths, porches)
            for (int k = 0; k < w * h; k++)
            {
                string f = floorAt[k]; if (f == null) continue;
                int id = comp[k]; string roomFloor = null;
                if (id > 0) { var zd = zones.OfType<Dictionary<string, object>>().FirstOrDefault(q => DesignDoc.Int(q["id"]) == id); roomFloor = zd != null && zd.TryGetValue("floor", out object rf) ? rf as string : null; }
                if (id > 0 && f == roomFloor) continue;
                floors.Add(new Dictionary<string, object> { { "x", k % w }, { "z", k / w }, { "def", f } });
            }

            var theme = new Dictionary<string, object>();
            string wd = Top(wallDefs); if (wd != null) { var p = wd.Split('|'); theme["wall"] = Def(p[0], p.Length > 1 ? p[1] : null); }
            string dd = Top(doorDefs); if (dd != null) { var p = dd.Split('|'); theme["door"] = Def(p[0], p.Length > 1 ? p[1] : null); }
            string fs = Top(furnStuff); if (fs != null) theme["furniture_stuff"] = fs;

            return new Dictionary<string, object>
            {
                { "name", name }, { "notes", "Captured from the map: x " + rect.minX + ".." + rect.maxX + ", z " + rect.minZ + ".." + rect.maxZ + ". Everything is explicit; edit with design_update." },
                { "captured", true }, { "anchor", new Dictionary<string, object> { { "x", ox }, { "z", oz } } },
                { "size", new Dictionary<string, object> { { "w", w }, { "h", h } } }, { "connect", false },
                { "paths", new Dictionary<string, object> { { "mode", "none" } } }, { "theme", theme }, { "zones", zones },
                { "explicit", new Dictionary<string, object> { { "walls", walls }, { "doors", doors }, { "items", items }, { "floors", floors } } }
            };
        }

        static Dictionary<string, object> Pt(int x, int z, string def, string stuff) => new Dictionary<string, object> { { "x", x }, { "z", z }, { "def", def }, { "stuff", stuff } };
        static Dictionary<string, object> Def(string def, string stuff) => new Dictionary<string, object> { { "def", def }, { "stuff", stuff } };
        static void Inc(Dictionary<string, int> d, string k) { d[k] = d.TryGetValue(k, out int n) ? n + 1 : 1; }
        static string Top(Dictionary<string, int> d) => d.Count == 0 ? null : d.OrderByDescending(kv => kv.Value).First().Key;
    }
}
