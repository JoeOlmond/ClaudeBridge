using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeBridge.Design
{
    /// <summary>
    /// Edits to a saved design. Each op returns a plain-English line, which is also what the web UI shows the user.
    /// All coordinates are design-local (map = anchor + local).
    /// </summary>
    public static class DesignOps
    {
        public sealed class Result { public List<string> Log = new List<string>(); public bool Relayout, Freeze; }

        static Dictionary<string, object> D(object o) => o as Dictionary<string, object>;
        static List<object> L(object o) => o as List<object>;
        static string S(object o) => DesignDoc.Str(o);

        static List<object> ZoneList(Dictionary<string, object> doc)
        {
            if (!(doc.TryGetValue("zones", out object z) && z is List<object> l)) { l = new List<object>(); doc["zones"] = l; }
            return l;
        }

        static Dictionary<string, object> FindZone(Dictionary<string, object> doc, object refv)
        {
            string r = S(refv); if (r == null) throw new ToolException("zone reference missing (use the zone id or name)");
            string idStr = r.StartsWith("#") ? r.Substring(1) : r;
            foreach (var z in ZoneList(doc).OfType<Dictionary<string, object>>())
                if (S(z.TryGetValue("id", out object id) ? id : null) == idStr || string.Equals(S(z.TryGetValue("name", out object n) ? n : null), r, StringComparison.OrdinalIgnoreCase)) return z;
            throw new ToolException("No zone '" + r + "'. Zones: " + string.Join(", ", ZoneList(doc).OfType<Dictionary<string, object>>().Select(z => "#" + S(z["id"]) + " " + S(z.TryGetValue("name", out object n) ? n : ""))));
        }

        static string ZName(Dictionary<string, object> z) => "'" + S(z.TryGetValue("name", out object n) ? n : "") + "' (#" + S(z["id"]) + ")";

        static Dictionary<string, object> Explicit(Dictionary<string, object> doc)
        {
            if (!(doc.TryGetValue("explicit", out object e) && e is Dictionary<string, object> ed)) { ed = new Dictionary<string, object>(); doc["explicit"] = ed; }
            return ed;
        }

        static List<object> ExList(Dictionary<string, object> doc, string key)
        {
            var e = Explicit(doc); if (!(e.TryGetValue(key, out object l) && l is List<object> list)) { list = new List<object>(); e[key] = list; }
            return list;
        }

        public static Result Apply(Dictionary<string, object> doc, List<object> ops)
        {
            var res = new Result();
            foreach (object o in ops)
            {
                var op = D(o); if (op == null) throw new ToolException("each op must be an object like {\"op\":\"set_zone\",...}");
                string name = (S(op.TryGetValue("op", out object nm) ? nm : null) ?? "").ToLowerInvariant();
                Func<string, object> g = k => op.TryGetValue(k, out object v) ? v : null;
                switch (name)
                {
                    case "set":
                        SetPath(doc, S(g("path")), g("value")); res.Log.Add("Set " + S(g("path")) + " = " + Short(g("value"))); break;

                    case "set_zone":
                    {
                        var z = FindZone(doc, g("zone")); var f = D(g("fields")) ?? throw new ToolException("set_zone needs fields:{...}");
                        foreach (var kv in f) { if (kv.Value == null) z.Remove(kv.Key); else z[kv.Key] = kv.Value; }
                        res.Log.Add("Changed " + ZName(z) + ": " + string.Join(", ", f.Keys)); break;
                    }
                    case "add_zone":
                    {
                        var nz = D(g("zone")) ?? throw new ToolException("add_zone needs zone:{...}");
                        var list = ZoneList(doc); int id = list.OfType<Dictionary<string, object>>().Select(z => DesignDoc.Int(z.TryGetValue("id", out object i) ? i : 0)).DefaultIfEmpty(0).Max() + 1;
                        nz = DesignStore.Clone(nz); nz["id"] = id; if (!nz.ContainsKey("name")) nz["name"] = (S(nz.TryGetValue("type", out object t) ? t : null) ?? "zone") + " " + id;
                        list.Add(nz); res.Log.Add("Added zone " + ZName(nz)); break;
                    }
                    case "remove_zone":
                    {
                        var z = FindZone(doc, g("zone")); ZoneList(doc).Remove(z); res.Log.Add("Removed zone " + ZName(z)); break;
                    }
                    case "move_zone":
                    {
                        var z = FindZone(doc, g("zone")); int dx = DesignDoc.Int(g("dx")), dz = DesignDoc.Int(g("dz")); Shift(z, dx, dz);
                        res.Log.Add("Moved " + ZName(z) + " by " + dx + " east, " + dz + " north"); break;
                    }
                    case "add_room":
                    {
                        if (g("place") is bool pl0 && pl0 || g("at") != null)
                        {
                            // 0.13.4: place one new room beside the existing zones without touching them (relayout would move a built base).
                            res.Log.Add(PlaceRoom(doc, g("room"), g("at") as List<object>));
                            break;
                        }
                        if (!(doc.TryGetValue("rooms", out object rl) && rl is List<object> rooms)) { rooms = new List<object>(); doc["rooms"] = rooms; }
                        rooms.Add(g("room")); res.Log.Add("Added room spec " + Short(g("room")) + " (use relayout to regenerate positions, or add_room place=true to drop it beside the existing rooms without moving them)"); break;
                    }
                    case "set_rooms": doc["rooms"] = g("rooms"); res.Log.Add("Replaced the room list"); break;
                    case "relayout": res.Relayout = true; res.Log.Add("Regenerating the layout from the room list"); break;
                    case "freeze": res.Freeze = true; res.Log.Add("Freezing generated furniture, doors, walls and paths into explicit data"); break;

                    case "add_item":
                    {
                        var it = new Dictionary<string, object> { { "def", g("def") }, { "stuff", g("stuff") }, { "x", g("x") }, { "z", g("z") }, { "rot", g("rot") ?? 0.0 } };
                        ExList(doc, "items").Add(it); res.Log.Add("Added " + S(g("def")) + " at " + S(g("x")) + "," + S(g("z"))); break;
                    }
                    case "remove_item":
                    {
                        var list = ExList(doc, "items"); int n = 0; int x = DesignDoc.Int(g("x"), int.MinValue), z = DesignDoc.Int(g("z"), int.MinValue); string def = S(g("def"));
                        n = list.RemoveAll(i => { var d = D(i); if (d == null) return false; bool at = x == int.MinValue || (DesignDoc.Int(d["x"]) == x && DesignDoc.Int(d["z"]) == z); bool dm = def == null || string.Equals(S(d["def"]), def, StringComparison.OrdinalIgnoreCase); return at && dm && (x != int.MinValue || def != null); });
                        res.Log.Add("Removed " + n + " explicit item(s)" + (n == 0 ? " (none matched; rule-placed furniture is removed by editing the zone's rules or freezing first)" : "")); break;
                    }
                    case "move_item":
                    {
                        int x = DesignDoc.Int(g("x")), z = DesignDoc.Int(g("z")), n = 0;
                        foreach (var i in ExList(doc, "items").OfType<Dictionary<string, object>>().Where(i => DesignDoc.Int(i["x"]) == x && DesignDoc.Int(i["z"]) == z)) { i["x"] = x + DesignDoc.Int(g("dx")); i["z"] = z + DesignDoc.Int(g("dz")); if (g("rot") != null) i["rot"] = g("rot"); n++; }
                        res.Log.Add("Moved " + n + " item(s) from " + x + "," + z); break;
                    }
                    case "replace_stuff": res.Log.Add(ReplaceStuff(doc, S(g("from")), S(g("to")), (S(g("scope")) ?? "all").ToLowerInvariant())); break;
                    case "replace_def": res.Log.Add(ReplaceText(doc, S(g("from")), S(g("to")), "building")); break;
                    case "replace_floor": res.Log.Add(ReplaceText(doc, S(g("from")), S(g("to")), "floor")); break;
                    default: throw new ToolException("Unknown op '" + name + "'. Ops: set, set_zone, add_zone, remove_zone, move_zone, add_room, set_rooms, relayout, freeze, add_item, remove_item, move_item, replace_stuff, replace_def, replace_floor");
                }
            }
            return res;
        }

        /// <summary>Put one room spec into the design as an explicit zone in free space, leaving every other zone where it is.</summary>
        static string PlaceRoom(Dictionary<string, object> doc, object roomObj, List<object> at)
        {
            var warns = new List<string>();
            RoomSpec r = DesignDoc.RoomFromObj(roomObj, warns) ?? throw new ToolException("add_room needs room: a spec object or line (\"workshop 7x7\").");
            int w = r.W[1], h = r.H[1];
            var size = DesignDoc.Get(doc, "size") as Dictionary<string, object> ?? new Dictionary<string, object>();
            int W = DesignDoc.Int(DesignDoc.Get(size, "w"), 64), H = DesignDoc.Int(DesignDoc.Get(size, "h"), 44);
            var zones = ZoneList(doc).OfType<Dictionary<string, object>>().Select(DesignDoc.ZoneFromDict).ToList();
            var boxes = new List<int[]>();
            foreach (var z in zones)
            {
                if (z.Kind == "rect" || z.Kind == "ellipse" || z.Kind == "triangle") boxes.Add(new[] { Math.Min(z.X0, z.X1), Math.Min(z.Z0, z.Z1), Math.Max(z.X0, z.X1), Math.Max(z.Z0, z.Z1) });
                else if (z.Pts.Count > 0) boxes.Add(new[] { (int)Math.Floor(z.Pts.Min(p => p[0])), (int)Math.Floor(z.Pts.Min(p => p[1])), (int)Math.Ceiling(z.Pts.Max(p => p[0])), (int)Math.Ceiling(z.Pts.Max(p => p[1])) });
                else if (z.Cells.Count > 0) boxes.Add(new[] { z.Cells.Min(c => c[0]), z.Cells.Min(c => c[1]), z.Cells.Max(c => c[0]), z.Cells.Max(c => c[1]) });
            }
            bool Free(int x0, int z0) =>
                x0 >= 1 && z0 >= 1 && x0 + w - 1 <= W - 2 && z0 + h - 1 <= H - 2 &&
                !boxes.Any(b => x0 - 1 <= b[2] && x0 + w >= b[0] && z0 - 1 <= b[3] && z0 + h >= b[1]);
            int px, pz;
            if (at != null && at.Count >= 2)
            {
                px = DesignDoc.Int(at[0]); pz = DesignDoc.Int(at[1]);
                if (!Free(px, pz)) throw new ToolException("A " + w + "x" + h + " room at " + px + "," + pz + " overlaps another zone or leaves the design (size " + W + "x" + H + "). Pick another 'at' or omit it.");
            }
            else
            {
                // Near the room named in 'near' (type or name), else near the middle of what exists.
                double cx = W / 2.0, cz = H / 2.0;
                var near = string.IsNullOrEmpty(r.Near) ? null : zones.FirstOrDefault(z => string.Equals(z.Type, r.Near, StringComparison.OrdinalIgnoreCase) || string.Equals(z.Name, r.Near, StringComparison.OrdinalIgnoreCase));
                if (near != null) { cx = (near.X0 + near.X1) / 2.0; cz = (near.Z0 + near.Z1) / 2.0; }
                else if (boxes.Count > 0) { cx = boxes.Average(b => (b[0] + b[2]) / 2.0); cz = boxes.Average(b => (b[1] + b[3]) / 2.0); }
                int best = -1, bx = 0, bz = 0; double bd = double.MaxValue;
                for (int z0 = 1; z0 + h - 1 <= H - 2; z0++)
                    for (int x0 = 1; x0 + w - 1 <= W - 2; x0++)
                    {
                        if (!Free(x0, z0)) continue;
                        // Prefer sitting next to an existing room (a one-cell gap), then closeness.
                        bool touches = boxes.Any(b => x0 - 2 <= b[2] && x0 + w + 1 >= b[0] && z0 - 2 <= b[3] && z0 + h + 1 >= b[1]);
                        double d = Math.Pow(x0 + w / 2.0 - cx, 2) + Math.Pow(z0 + h / 2.0 - cz, 2) - (touches ? 10000 : 0);
                        if (d < bd) { bd = d; bx = x0; bz = z0; best = 1; }
                    }
                if (best < 0) throw new ToolException("No free " + w + "x" + h + " space inside the design (size " + W + "x" + H + "). Enlarge it first: {\"op\":\"set\",\"path\":\"size.w\",\"value\":" + (W + w + 4) + "} (the existing rooms keep their local positions).");
                px = bx; pz = bz;
            }
            var list = ZoneList(doc);
            int id = list.OfType<Dictionary<string, object>>().Select(z => DesignDoc.Int(z.TryGetValue("id", out object i) ? i : 0)).DefaultIfEmpty(0).Max() + 1;
            var nz = new Dictionary<string, object>
            {
                { "id", id }, { "name", r.Name ?? r.Type + " " + id }, { "type", r.Type }, { "kind", "rect" },
                { "box", new List<object> { px, pz, px + w - 1, pz + h - 1 } }
            };
            if (!string.IsNullOrEmpty(r.Rules)) nz["rules"] = r.Rules;
            if (!string.IsNullOrEmpty(r.Floor)) nz["floor"] = r.Floor;
            if (!string.IsNullOrEmpty(r.Door)) nz["door"] = r.Door;
            if (!string.IsNullOrEmpty(r.Doors)) nz["doors"] = r.Doors;
            if (!string.IsNullOrEmpty(r.Stuff)) nz["stuff"] = r.Stuff;
            if (r.Open) nz["open"] = true; if (r.Path) nz["path"] = true; if (r.Hub) nz["hub"] = true;
            if (r.MapZone != null) nz["map_zone"] = r.MapZone;
            list.Add(nz);
            return "Placed new room " + ZName(nz) + " " + w + "x" + h + " at local " + px + "," + pz + " (other rooms unchanged)" + (warns.Count > 0 ? "; " + string.Join("; ", warns) : "") +
                   ". Check design_diff, then design_apply (add-only by default).";
        }

        static string Short(object o) { string s = o is string str ? str : Json.Serialize(o); return s.Length > 80 ? s.Substring(0, 80) + "..." : s; }

        static void Shift(Dictionary<string, object> z, int dx, int dz)
        {
            if (z.TryGetValue("box", out object b) && b is List<object> bl && bl.Count >= 4) { bl[0] = DesignDoc.Int(bl[0]) + dx; bl[1] = DesignDoc.Int(bl[1]) + dz; bl[2] = DesignDoc.Int(bl[2]) + dx; bl[3] = DesignDoc.Int(bl[3]) + dz; }
            foreach (string k in new[] { "pts", "cells" })
                if (z.TryGetValue(k, out object p) && p is List<object> pl) foreach (var pt in pl.OfType<List<object>>()) { pt[0] = DesignDoc.Num(pt[0]) + dx; pt[1] = DesignDoc.Num(pt[1]) + dz; }
        }

        public static void SetPath(Dictionary<string, object> doc, string path, object value)
        {
            if (string.IsNullOrEmpty(path)) throw new ToolException("set needs a path like theme.wall.stuff");
            string[] parts = path.Split('.'); object cur = doc;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string p = parts[i];
                if (cur is Dictionary<string, object> d) { if (!(d.TryGetValue(p, out object next) && (next is Dictionary<string, object> || next is List<object>))) { next = new Dictionary<string, object>(); d[p] = next; } cur = next; }
                else if (cur is List<object> l && int.TryParse(p, out int idx) && idx >= 0 && idx < l.Count) cur = l[idx];
                else throw new ToolException("Cannot walk '" + path + "' at '" + p + "'");
            }
            string last = parts[parts.Length - 1];
            if (cur is Dictionary<string, object> dd) { if (value == null) dd.Remove(last); else dd[last] = value; }
            else if (cur is List<object> ll && int.TryParse(last, out int li) && li >= 0 && li < ll.Count) ll[li] = value;
            else throw new ToolException("Cannot set '" + path + "'");
        }

        static string ReplaceStuff(Dictionary<string, object> doc, string from, string to, string scope)
        {
            if (from == null || to == null) throw new ToolException("replace_stuff needs from and to");
            int n = 0; bool all = scope == "all";
            Func<string, bool> sc = s => all || scope == s;
            var ex = D(doc.TryGetValue("explicit", out object e) ? e : null);
            if (ex != null)
            {
                foreach (var pair in new[] { new[] { "walls", "walls" }, new[] { "doors", "doors" }, new[] { "items", "items" } })
                    if (sc(pair[1]) && ex.TryGetValue(pair[0], out object l) && l is List<object> list)
                        foreach (var it in list.OfType<Dictionary<string, object>>()) if (string.Equals(S(it.TryGetValue("stuff", out object st) ? st : null), from, StringComparison.OrdinalIgnoreCase)) { it["stuff"] = to; n++; }
            }
            var th = D(doc.TryGetValue("theme", out object t) ? t : null);
            if (th != null && sc("theme") || th != null && all)
            {
                foreach (string k in new[] { "wall", "door", "gate" }) if (th.TryGetValue(k, out object w) && D(w) != null && string.Equals(S(D(w).TryGetValue("stuff", out object s) ? s : null), from, StringComparison.OrdinalIgnoreCase)) { D(w)["stuff"] = to; n++; }
                if (string.Equals(S(th.TryGetValue("furniture_stuff", out object fs) ? fs : null), from, StringComparison.OrdinalIgnoreCase)) { th["furniture_stuff"] = to; n++; }
            }
            foreach (var z in ZoneList(doc).OfType<Dictionary<string, object>>())
            {
                if (string.Equals(S(z.TryGetValue("stuff", out object zs) ? zs : null), from, StringComparison.OrdinalIgnoreCase) && (all || scope == "items")) { z["stuff"] = to; n++; }
                if (z.TryGetValue("rules", out object r) && r is string rs && rs.Contains("stuff=" + from) && (all || scope == "items")) { z["rules"] = rs.Replace("stuff=" + from, "stuff=" + to); n++; }
            }
            return "Replaced material " + from + " with " + to + " in " + n + " place(s) (scope " + scope + ")";
        }

        static string ReplaceText(Dictionary<string, object> doc, string from, string to, string what)
        {
            if (from == null || to == null) throw new ToolException("replace needs from and to");
            int n = 0;
            Action<List<object>, string> swap = (list, key) => { foreach (var it in list.OfType<Dictionary<string, object>>()) if (string.Equals(S(it.TryGetValue(key, out object v) ? v : null), from, StringComparison.OrdinalIgnoreCase)) { it[key] = to; n++; } };
            var ex = D(doc.TryGetValue("explicit", out object e) ? e : null);
            if (what == "building")
            {
                if (ex != null) foreach (string k in new[] { "walls", "doors", "items" }) if (ex.TryGetValue(k, out object l) && l is List<object> list) swap(list, "def");
                var th = D(doc.TryGetValue("theme", out object t) ? t : null);
                if (th != null) foreach (string k in new[] { "wall", "door", "gate" }) if (th.TryGetValue(k, out object w) && D(w) != null && string.Equals(S(D(w).TryGetValue("def", out object s) ? s : null), from, StringComparison.OrdinalIgnoreCase)) { D(w)["def"] = to; n++; }
                foreach (var z in ZoneList(doc).OfType<Dictionary<string, object>>())
                    if (z.TryGetValue("rules", out object r) && r is string rs) { string nr = System.Text.RegularExpressions.Regex.Replace(rs, @"(?<![\w])" + System.Text.RegularExpressions.Regex.Escape(from) + @"(?![\w])", to); if (nr != rs) { z["rules"] = nr; n++; } }
                foreach (var rm in (doc.TryGetValue("rooms", out object rl) ? rl as List<object> : null) ?? new List<object>())
                    if (D(rm) != null && D(rm).TryGetValue("rules", out object rr) && rr is string rrs) { string nr = System.Text.RegularExpressions.Regex.Replace(rrs, @"(?<![\w])" + System.Text.RegularExpressions.Regex.Escape(from) + @"(?![\w])", to); if (nr != rrs) { D(rm)["rules"] = nr; n++; } }
            }
            else
            {
                if (ex != null && ex.TryGetValue("floors", out object fl) && fl is List<object> fll) swap(fll, "def");
                foreach (var z in ZoneList(doc).OfType<Dictionary<string, object>>()) if (string.Equals(S(z.TryGetValue("floor", out object f) ? f : null), from, StringComparison.OrdinalIgnoreCase)) { z["floor"] = to; n++; }
                var th = D(doc.TryGetValue("theme", out object t) ? t : null);
                if (th != null)
                {
                    if (string.Equals(S(th.TryGetValue("path_floor", out object pf) ? pf : null), from, StringComparison.OrdinalIgnoreCase)) { th["path_floor"] = to; n++; }
                    if (th.TryGetValue("floors", out object fo) && D(fo) != null)
                        foreach (var key in D(fo).Keys.ToList()) { var v = D(fo)[key]; if (v is string vs && string.Equals(vs, from, StringComparison.OrdinalIgnoreCase)) { D(fo)[key] = to; n++; } else if (v is List<object> vl) for (int i = 0; i < vl.Count; i++) if (string.Equals(S(vl[i]), from, StringComparison.OrdinalIgnoreCase)) { vl[i] = to; n++; } }
                }
            }
            return "Replaced " + what + " " + from + " with " + to + " in " + n + " place(s)";
        }

        /// <summary>Bake everything the engine generated into explicit data, so later edits cannot reshuffle it.</summary>
        public static void Freeze(Dictionary<string, object> doc, Output o, DesignDoc.Prepared prep)
        {
            var items = ExList(doc, "items"); var doors = ExList(doc, "doors"); var walls = ExList(doc, "walls"); var floors = ExList(doc, "floors");
            foreach (PlacedItem it in o.Items.Where(i => !i.Explicit))
            {
                Verse.ThingDef td = GameCatalog.Find(it.Def);
                int rot = it.Rot >= 0 ? it.Rot : td != null ? DesignCompile.DeriveRot(td, it, 0, 0) : 0;   // final rotation, derived from the def's own data
                items.Add(new Dictionary<string, object> { { "def", it.Def }, { "stuff", it.Stuff }, { "x", it.X }, { "z", it.Z }, { "rot", rot } });
            }
            var hadDoor = new HashSet<long>(prep.Input.Ex.Doors.Select(d => (long)d.X << 32 | (uint)d.Z));
            foreach (PlacedDoor d in o.Doors) foreach (int[] c in d.Cells) if (!hadDoor.Contains((long)c[0] << 32 | (uint)c[1])) doors.Add(new Dictionary<string, object> { { "x", c[0] }, { "z", c[1] }, { "type", d.Type }, { "def", d.Def }, { "stuff", d.Stuff } });
            var hadWall = new HashSet<long>(prep.Input.Ex.Walls.Select(w => (long)w.X << 32 | (uint)w.Z));
            for (int k = 0; k < o.T.Length; k++)
            {
                int x = k % o.W, z = k / o.W;
                if (o.T[k] == Cell.Wall && !hadWall.Contains((long)x << 32 | (uint)z)) walls.Add(new Dictionary<string, object> { { "x", x }, { "z", z } });
                if (o.T[k] == Cell.Path && !o.ExFloors.ContainsKey(k)) { string f = o.PathOwner[k] > 0 ? o.Zones[o.PathOwner[k] - 1].Floor : prep.Theme.PathFloor; if (f != null && o.PathOwner[k] == 0) floors.Add(new Dictionary<string, object> { { "x", x }, { "z", z }, { "def", f } }); }
            }
            foreach (var z in o.Zones) { z.Rules = ""; z.Doors = ""; z.Door = "none"; if (!z.Open && !z.Path) z.ExplicitWalls = true; }
            doc["connect"] = false; var paths = D(doc.TryGetValue("paths", out object p) ? p : null) ?? new Dictionary<string, object>(); paths["mode"] = "none"; paths["road"] = false; doc["paths"] = paths;
            doc["zones"] = o.Zones.Select(z => (object)DesignDoc.ZoneToDict(z)).ToList();
            doc["rooms"] = new List<object>();
        }
    }
}
