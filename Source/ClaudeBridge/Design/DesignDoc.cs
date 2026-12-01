using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Verse;

namespace ClaudeBridge.Design
{
    /// <summary>
    /// A design is a plain JSON document (so the AI can read and edit it). All coordinates in it are DESIGN-LOCAL:
    /// x grows east, z grows north, (0,0) is the bottom-left cell and map = anchor + local.
    /// </summary>
    public static class DesignDoc
    {
        // ------------------------------------------------------------------ small readers

        public static Dictionary<string, object> Obj(object o) => o as Dictionary<string, object>;
        public static List<object> Arr(object o) => o as List<object>;
        public static double Num(object o, double def = 0)
        {
            if (o is double d) return d; if (o is int i) return i; if (o is long l) return l;
            if (o is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) return r; return def;
        }
        public static int Int(object o, int def = 0) => (int)Math.Round(Num(o, def));
        public static string Str(object o) => o == null ? null : o is string s ? s : Convert.ToString(o, CultureInfo.InvariantCulture);
        public static bool Bool(object o, bool def = false) => o is bool b ? b : o is string s ? s.Equals("true", StringComparison.OrdinalIgnoreCase) : o is double d ? d != 0 : def;
        public static object Get(Dictionary<string, object> d, string k) => d != null && d.TryGetValue(k, out object v) ? v : null;

        /// <summary>5, "5..7", [5,7] or "5x" style → {lo,hi}</summary>
        public static int[] Range(object o, int[] def)
        {
            if (o == null) return def;
            if (o is List<object> l && l.Count >= 1) return new[] { Int(l[0]), Int(l.Count > 1 ? l[1] : l[0]) };
            if (o is string s) { var m = Regex.Match(s, @"^(\d+)(?:\.\.(\d+))?$"); if (m.Success) { int a = int.Parse(m.Groups[1].Value); return new[] { a, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a }; } return def; }
            int v = Int(o); return new[] { v, v };
        }

        // ------------------------------------------------------------------ zones

        public static Zone ZoneFromDict(Dictionary<string, object> d)
        {
            var z = new Zone
            {
                Id = Int(Get(d, "id")), Name = Str(Get(d, "name")) ?? "", Type = Str(Get(d, "type")) ?? "", Kind = (Str(Get(d, "kind")) ?? "rect").ToLowerInvariant(),
                Floor = Str(Get(d, "floor")), Door = Str(Get(d, "door")) ?? "auto", Doors = Str(Get(d, "doors")) ?? "", Rules = Str(Get(d, "rules")) ?? "", Stuff = Str(Get(d, "stuff")),
                Open = Bool(Get(d, "open")), Path = Bool(Get(d, "path")), Hub = Bool(Get(d, "hub")), ExplicitWalls = Bool(Get(d, "explicit_walls")),
                Rot = Int(Get(d, "rot")), Width = Math.Max(1, Int(Get(d, "width"), 1)), MapZone = Obj(Get(d, "map_zone")), Extra = Obj(Get(d, "extra"))
            };
            if (Get(d, "box") is List<object> b && b.Count >= 4) { z.X0 = Int(b[0]); z.Z0 = Int(b[1]); z.X1 = Int(b[2]); z.Z1 = Int(b[3]); }
            if (Get(d, "pts") is List<object> pts) foreach (object p in pts) if (p is List<object> pl && pl.Count >= 2) z.Pts.Add(new[] { Num(pl[0]), Num(pl[1]) });
            if (Get(d, "cells") is List<object> cs) foreach (object c in cs) if (c is List<object> cl && cl.Count >= 2) z.Cells.Add(new[] { Int(cl[0]), Int(cl[1]) });
            if (z.Kind == "rect" && Get(d, "box") == null && z.Pts.Count >= 2 && z.Cells.Count == 0) z.Kind = "poly";
            return z;
        }

        public static Dictionary<string, object> ZoneToDict(Zone z)
        {
            var d = new Dictionary<string, object> { { "id", z.Id }, { "name", z.Name }, { "type", z.Type }, { "kind", z.Kind } };
            if (z.Kind == "rect" || z.Kind == "ellipse" || z.Kind == "triangle") d["box"] = new List<object> { z.X0, z.Z0, z.X1, z.Z1 };
            if (z.Kind == "triangle") d["rot"] = z.Rot;
            if (z.Kind == "poly" || z.Kind == "line") d["pts"] = z.Pts.Select(p => (object)new List<object> { p[0], p[1] }).ToList();
            if (z.Kind == "line") d["width"] = z.Width;
            if (z.Kind == "cells") d["cells"] = z.Cells.Select(c => (object)new List<object> { c[0], c[1] }).ToList();
            if (z.Open) d["open"] = true; if (z.Path) d["path"] = true; if (z.Hub) d["hub"] = true; if (z.ExplicitWalls) d["explicit_walls"] = true;
            if (!string.IsNullOrEmpty(z.Floor)) d["floor"] = z.Floor;
            if (!string.IsNullOrEmpty(z.Door) && z.Door != "auto") d["door"] = z.Door;
            if (!string.IsNullOrWhiteSpace(z.Doors)) d["doors"] = z.Doors;
            if (!string.IsNullOrWhiteSpace(z.Rules)) d["rules"] = z.Rules;
            if (!string.IsNullOrEmpty(z.Stuff)) d["stuff"] = z.Stuff;
            if (z.MapZone != null) d["map_zone"] = z.MapZone;
            if (z.Extra != null) d["extra"] = z.Extra;
            return d;
        }

        // ------------------------------------------------------------------ rooms (specs) and templates

        public static RoomSpec RoomFromObj(object o, List<string> warns)
        {
            Dictionary<string, object> d;
            if (o is string line) d = ParseRoomLine(line, warns);
            else d = Obj(o);
            if (d == null) return null;
            string type = Str(Get(d, "type")) ?? Str(Get(d, "template")) ?? "room";
            var tpl = DesignStore.Asset("room", Str(Get(d, "template")) ?? type);
            Func<string, object> pick = k => d.TryGetValue(k, out object v) && v != null ? v : (tpl != null && tpl.TryGetValue(k, out object tv) ? tv : null);
            var r = new RoomSpec
            {
                Type = type, Name = Str(Get(d, "name")), Door = Str(pick("door")), Doors = Str(pick("doors")), Rules = Str(pick("rules")), Stuff = Str(pick("stuff")),
                Shape = Str(pick("shape")), Floor = Str(pick("floor")), Near = Str(pick("near")), Count = Math.Max(1, Int(Get(d, "count"), 1)),
                W = Range(pick("w"), new[] { 6, 6 }), H = Range(pick("h"), new[] { 6, 6 }), Open = Bool(pick("open")), Hub = Bool(pick("hub")), Path = Bool(pick("path")),
                MapZone = Obj(pick("map_zone"))
            };
            if (Get(d, "size") is string sz) { var m = Regex.Match(sz, @"^(\d+)(?:\.\.(\d+))?x(\d+)(?:\.\.(\d+))?$"); if (m.Success) { r.W = new[] { int.Parse(m.Groups[1].Value), m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : int.Parse(m.Groups[1].Value) }; r.H = new[] { int.Parse(m.Groups[3].Value), m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : int.Parse(m.Groups[3].Value) }; } }
            if (r.W[1] < r.W[0]) r.W = new[] { r.W[1], r.W[0] }; if (r.H[1] < r.H[0]) r.H = new[] { r.H[1], r.H[0] };
            r.W = new[] { Math.Max(3, r.W[0]), Math.Max(3, r.W[1]) }; r.H = new[] { Math.Max(3, r.H[0]), Math.Max(3, r.H[1]) };
            return r;
        }

        /// <summary>"bedroom 5x5 x3 open door=auto floor=X near=type shape=ellipse doortype=gate doorwidth=2"</summary>
        static Dictionary<string, object> ParseRoomLine(string line, List<string> warns)
        {
            string[] t = Regex.Split(line.Trim(), @"\s+"); if (t.Length == 0 || t[0].Length == 0 || t[0][0] == '#') return null;
            var d = new Dictionary<string, object> { { "type", t[0] } };
            string doorType = null; int doorWidth = 0;
            for (int i = 1; i < t.Length; i++)
            {
                string s = t[i]; Match m;
                if ((m = Regex.Match(s, @"^\d+(\.\.\d+)?x\d+(\.\.\d+)?$")).Success) d["size"] = s;
                else if ((m = Regex.Match(s, @"^x(\d+)$")).Success) d["count"] = double.Parse(m.Groups[1].Value);
                else if (s == "open") d["open"] = true; else if (s == "hub") d["hub"] = true; else if (s == "path") d["path"] = true;
                else if ((m = Regex.Match(s, @"^(\w+)=(.+)$")).Success)
                {
                    string k = m.Groups[1].Value, v = m.Groups[2].Value;
                    if (k == "doortype") doorType = v; else if (k == "doorwidth") doorWidth = int.Parse(v);
                    else if (k == "door" || k == "floor" || k == "near" || k == "shape" || k == "stuff" || k == "template" || k == "name") d[k] = v;
                    else warns?.Add("room line \"" + line + "\": unknown option " + s);
                }
                else warns?.Add("room line \"" + line + "\": unknown option " + s);
            }
            if (doorType != null || doorWidth > 0) d["doors"] = "ext side=" + (d.TryGetValue("door", out object dv) ? RuleParser.Norm(dv as string) : "auto") + " type=" + (doorType ?? "door") + " width=" + Math.Max(1, doorWidth);
            return d;
        }

        // ------------------------------------------------------------------ theme

        public static Theme ThemeFromObj(object o, List<string> warns)
        {
            var th = new Theme();
            Dictionary<string, object> d = o is string name ? DesignStore.Asset("theme", name) : Obj(o);
            if (o is string nm && d == null) { warns?.Add("theme '" + nm + "' is not saved (design_asset kind=theme); using defaults"); }
            if (d == null) return th;
            th.Raw = d;
            var w = Obj(Get(d, "wall")); if (w != null) { th.WallDef = Str(Get(w, "def")); th.WallStuff = Str(Get(w, "stuff")); }
            foreach (string k in new[] { "door", "gate" })
            {
                var od = Obj(Get(d, k)); if (od == null) continue;
                th.Openings[k] = new Opening { Def = Str(Get(od, "def")), Stuff = Str(Get(od, "stuff")) };
            }
            th.FurnStuff = Str(Get(d, "furniture_stuff")); th.PathFloor = Str(Get(d, "path_floor"));
            if (Get(d, "floors") is Dictionary<string, object> fl)
                foreach (var kv in fl)
                {
                    var list = kv.Value is List<object> l ? l.Select(Str).Where(x => x != null).ToList() : new List<string> { Str(kv.Value) };
                    if (kv.Key.Equals("default", StringComparison.OrdinalIgnoreCase)) { th.FloorDefault = list.FirstOrDefault(); th.Floors["default"] = list; }
                    else th.Floors[kv.Key] = list;
                }
            return th;
        }

        // ------------------------------------------------------------------ the whole document → engine input

        public sealed class Prepared
        {
            public Input Input; public Theme Theme; public int AnchorX, AnchorZ; public List<string> Warnings = new List<string>();
        }

        public static Prepared ToInput(Dictionary<string, object> doc, Map map, bool scanTerrain, bool includeExisting)
        {
            var p = new Prepared(); var warns = p.Warnings;
            var size = Obj(Get(doc, "size"));
            int w = Math.Max(8, Math.Min(150, Int(Get(size, "w"), 64))), h = Math.Max(8, Math.Min(150, Int(Get(size, "h"), 44)));
            var anchor = Obj(Get(doc, "anchor"));
            p.AnchorX = Int(Get(anchor, "x")); p.AnchorZ = Int(Get(anchor, "z"));
            var layout = Obj(Get(doc, "layout")); var paths = Obj(Get(doc, "paths"));
            var inp = new Input
            {
                W = w, H = h, Seed = Int(Get(doc, "seed"), 7), LayoutSeed = Int(Get(doc, "layout_seed"), 101), Connect = Bool(Get(doc, "connect"), true),
                Mode = Str(Get(layout, "mode")) ?? "blob", Shapes = Str(Get(layout, "shapes")) ?? "rect", Catalog = new GameCatalog(), OriginX = p.AnchorX, OriginZ = p.AnchorZ,
                PathMode = Str(Get(paths, "mode")) ?? "tree", PathWidth = Math.Max(1, Int(Get(paths, "width"), 3)), PathWander = Num(Get(paths, "wander"), 15) / 100.0, PathRoad = Bool(Get(paths, "road"))
            };
            if (inp.PathWidth % 2 == 0) inp.PathWidth++;
            inp.Theme = ThemeFromObj(Get(doc, "theme"), warns);
            if (Get(layout, "corridor") != null) inp.Corridor = RoomFromObj(Get(layout, "corridor"), warns);
            if (Get(doc, "rooms") is List<object> rooms) foreach (object r in rooms) { var rs = RoomFromObj(r, warns); if (rs != null) inp.Rooms.Add(rs); }
            if (Get(doc, "zones") is List<object> zs) foreach (object z in zs) { var zd = Obj(z); if (zd != null) inp.Zones.Add(ZoneFromDict(zd)); }
            int nid = inp.Zones.Count == 0 ? 1 : inp.Zones.Max(z => z.Id) + 1; foreach (Zone z in inp.Zones) if (z.Id <= 0) z.Id = nid++;
            var ex = Obj(Get(doc, "explicit"));
            if (ex != null)
            {
                if (Get(ex, "items") is List<object> its) foreach (object o in its) { var d = Obj(o); if (d != null) inp.Ex.Items.Add(new ExItem { Def = Str(Get(d, "def")), Stuff = Str(Get(d, "stuff")), X = Int(Get(d, "x")), Z = Int(Get(d, "z")), Rot = Int(Get(d, "rot")) }); }
                if (Get(ex, "doors") is List<object> ds) foreach (object o in ds) { var d = Obj(o); if (d != null) inp.Ex.Doors.Add(new ExDoor { X = Int(Get(d, "x")), Z = Int(Get(d, "z")), Type = Str(Get(d, "type")) ?? "door", Def = Str(Get(d, "def")), Stuff = Str(Get(d, "stuff")) }); }
                if (Get(ex, "walls") is List<object> ws) foreach (object o in ws) { var d = Obj(o); if (d != null) inp.Ex.Walls.Add(new ExWall { X = Int(Get(d, "x")), Z = Int(Get(d, "z")), Def = Str(Get(d, "def")), Stuff = Str(Get(d, "stuff")) }); }
                if (Get(ex, "floors") is List<object> fs) foreach (object o in fs) { var d = Obj(o); if (d != null) inp.Ex.Floors.Add(new ExFloor { X = Int(Get(d, "x")), Z = Int(Get(d, "z")), Def = Str(Get(d, "def")) }); }
            }
            if (scanTerrain && map != null && Bool(Get(doc, "terrain_check"), true))
            {
                DesignTerrain.Scan(map, p.AnchorX, p.AnchorZ, w, h, includeExisting, out byte[] t, out float[] f);
                inp.Terrain = t; inp.Fertility = f;
            }
            p.Input = inp; p.Theme = inp.Theme; return p;
        }

        public static void WriteZonesBack(Dictionary<string, object> doc, Output o)
        {
            doc["zones"] = o.Zones.Select(z => (object)ZoneToDict(z)).ToList();
            if (o.LayoutNote != null) doc["layout_note"] = o.LayoutNote;
        }
    }
}
