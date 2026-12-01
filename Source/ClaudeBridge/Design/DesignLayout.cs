using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeBridge.Design
{
    /// <summary>
    /// Turns a list of room specs (written by the AI) into zones using one of a few packing algorithms.
    /// Nothing about WHICH rooms exist, what they contain, or how they look is decided here.
    /// </summary>
    internal static class Layout
    {
        sealed class P { public int X0, Z0, X1, Z1; public RoomSpec R; public bool Ext, Corr; public int W => X1 - X0 + 1; public int H => Z1 - Z0 + 1; }

        public static Output Generate(Input inp)
        {
            Output best = null; int bestScore = int.MaxValue; const int Attempts = 30;
            for (int a = 0; a < Attempts; a++)
            {
                var gw = new List<string>();
                List<Zone> zs = Make(inp, (inp.LayoutSeed + a * 7919), gw, out int placed, out int wanted);
                var o = new Assembler(inp, zs).Build();
                o.Attempts = a + 1;
                o.LayoutNote = "layout attempt " + (a + 1) + "/" + Attempts + ": " + placed + "/" + wanted + " rooms placed";
                foreach (string w in gw) o.Warnings.Insert(0, w);
                int score = o.Unreach * 100 + gw.Count * 50 + o.TerrainWarnings.Count * 10 + (wanted - placed) * 200;
                if (best == null || score < bestScore) { best = o; bestScore = score; }
                if (score == 0) return o;
            }
            best.LayoutNote += " (best of " + Attempts + "; " + (bestScore >= 100 ? "not fully clean" : "minor issues remain") + ")";
            return best;
        }

        static List<Zone> Make(Input inp, int seed, List<string> warns, out int placedCount, out int wanted)
        {
            var R = new Rng((uint)seed);
            var rooms = new List<RoomSpec>();
            foreach (RoomSpec e in inp.Rooms)
                for (int k = 0; k < Math.Max(1, e.Count); k++)
                    rooms.Add(new RoomSpec
                    {
                        Type = e.Type, Name = e.Name, Door = e.Door, Doors = e.Doors, Rules = e.Rules, Stuff = e.Stuff, Shape = e.Shape, Floor = e.Floor, Near = e.Near,
                        Open = e.Open, Hub = e.Hub, Path = e.Path, MapZone = e.MapZone, HasOpen = e.HasOpen,
                        W = new[] { R.Int(e.W[0], e.W[1]) }, H = new[] { R.Int(e.H[0], e.H[1]) }
                    });
            wanted = rooms.Count;
            var closed = rooms.Where(r => !r.Open && !r.Path).OrderByDescending(r => r.W[0] * r.H[0] + (R.Next() - 0.5) * 12).ToList();
            var open = rooms.Where(r => r.Open || r.Path).ToList();
            var placed = new List<P>();
            int W = inp.W, H = inp.H;
            Func<int, int, byte> tr = (x, z) => inp.Terrain == null ? Terr.Ok : inp.Terrain[z * W + x];
            Func<int, int, int, int, bool, bool> clear = (x0, z0, x1, z1, closedRoom) =>
            {
                if (inp.Terrain == null) return true;
                int m = closedRoom ? 1 : 0;
                for (int z = z0 - m; z <= z1 + m; z++) for (int x = x0 - m; x <= x1 + m; x++)
                    {
                        if (x < 0 || z < 0 || x >= W || z >= H) return false;
                        byte t = tr(x, z); if (Terr.Hard(t) || Terr.Soft(t)) return false;
                    }
                return true;
            };
            // Rooms keep a 2-cell margin from the design edge (room for paths and outside doors). A room that only fits with a
            // 1-cell margin (e.g. a 9x9 room in an 11x11 design) may use 1, so a design sized just around its room still works.
            Func<int, int, int> margin = (size, total) => total - size >= 4 ? 2 : 1;
            Func<int, int, int, int, bool> inB = (x0, z0, x1, z1) =>
            {
                int mx = margin(x1 - x0 + 1, W), mz = margin(z1 - z0 + 1, H);
                return x0 >= mx && z0 >= mz && x1 <= W - 1 - mx && z1 <= H - 1 - mz;
            };
            Func<int, int, int, int, int, List<P>, bool> clash = (x0, z0, x1, z1, gap, list) => list.Any(p => x0 <= p.X1 + gap && p.X0 <= x1 + gap && z0 <= p.Z1 + gap && p.Z0 <= z1 + gap);
            Action<int, int, RoomSpec, bool> put = (x0, z0, r, ext) => placed.Add(new P { X0 = x0, Z0 = z0, X1 = x0 + r.W[0] - 1, Z1 = z0 + r.H[0] - 1, R = r, Ext = ext });
            string mode = (inp.Mode ?? "blob").ToLowerInvariant();

            // good centre: if terrain is known, start near the buildable cell closest to the middle
            int cx = W / 2, cz = H / 2;

            if (mode == "blob" && closed.Count > 0)
            {
                RoomSpec f = closed[0]; bool ok = false;
                for (int t = 0; t < 120 && !ok; t++)
                {
                    int x0 = (int)Math.Round(cx - f.W[0] / 2.0) + (t < 20 ? R.Int(-4, 4) : R.Int(-W / 3, W / 3));
                    int z0 = (int)Math.Round(cz - f.H[0] / 2.0) + (t < 20 ? R.Int(-3, 3) : R.Int(-H / 3, H / 3));
                    int x1 = x0 + f.W[0] - 1, z1 = z0 + f.H[0] - 1;
                    if (inB(x0, z0, x1, z1) && clear(x0, z0, x1, z1, true)) { put(x0, z0, f, false); ok = true; }
                }
                // Random tries can miss when only a few positions fit (a design sized tightly around its room, or a small
                // buildable patch): scan every position, nearest the centre first. Deterministic, so layouts stay stable.
                if (!ok)
                {
                    var best = Enumerable.Range(0, W).SelectMany(x0 => Enumerable.Range(0, H).Select(z0 => new[] { x0, z0 }))
                        .Where(q => inB(q[0], q[1], q[0] + f.W[0] - 1, q[1] + f.H[0] - 1) && clear(q[0], q[1], q[0] + f.W[0] - 1, q[1] + f.H[0] - 1, true))
                        .OrderBy(q => Math.Abs(q[0] + f.W[0] / 2.0 - cx) + Math.Abs(q[1] + f.H[0] / 2.0 - cz)).FirstOrDefault();
                    if (best != null) { put(best[0], best[1], f, false); ok = true; }
                }
                if (!ok)
                    warns.Add(f.W[0] + 2 > W || f.H[0] + 2 > H
                        ? "could not place the first room (" + f.Type + ", " + f.W[0] + "x" + f.H[0] + "): the design (" + W + "x" + H + ") must be at least " +
                          (f.W[0] + 2) + "x" + (f.H[0] + 2) + " (one free cell around each room; " + (f.W[0] + 4) + "x" + (f.H[0] + 4) + " leaves room for paths)"
                        : "could not place the first room (" + f.Type + ") on buildable ground");
                if (ok)
                    foreach (RoomSpec r in closed.Skip(1))
                    {
                        bool done = false;
                        for (int t = 0; t < 150 && !done; t++)
                        {
                            P A = R.Pick(placed); string side = R.Pick(new[] { "n", "e", "s", "w" }); int x0, z0;
                            int w = r.W[0], h = r.H[0];
                            if (side == "e" || side == "w") { x0 = side == "e" ? A.X1 + 2 : A.X0 - 1 - w; z0 = R.Int(A.Z0 - (h - 3), A.Z1 - 2); }
                            else { z0 = side == "n" ? A.Z1 + 2 : A.Z0 - 1 - h; x0 = R.Int(A.X0 - (w - 3), A.X1 - 2); }
                            int x1 = x0 + w - 1, z1 = z0 + h - 1;
                            if (inB(x0, z0, x1, z1) && !clash(x0, z0, x1, z1, 1, placed) && clear(x0, z0, x1, z1, true)) { put(x0, z0, r, false); done = true; }
                        }
                        if (!done) warns.Add("could not place " + r.Type + " (no room or the ground is blocked)");
                    }
            }
            else if (mode == "grid" && closed.Count > 0)
            {
                int maxW = R.Int(30, 42); var rows = new List<List<RoomSpec>>(); var cur = new List<RoomSpec>(); int cw = 0;
                foreach (RoomSpec r in R.Shuffle(closed))
                {
                    if (cur.Count > 0 && cw + 1 + r.W[0] > maxW) { rows.Add(cur); cur = new List<RoomSpec>(); cw = 0; }
                    cur.Add(r); cw += r.W[0] + (cur.Count > 1 ? 1 : 0);
                }
                if (cur.Count > 0) rows.Add(cur);
                var rowH = rows.Select(rw => rw.Max(r => r.H[0])).ToList(); var rowW = rows.Select(rw => rw.Sum(r => r.W[0]) + rw.Count - 1).ToList();
                int totH = rowH.Sum() + rows.Count - 1, x0 = (int)Math.Round(cx - rowW.Max() / 2.0), ztop = (int)Math.Round(cz + totH / 2.0) - 1;
                for (int ri = 0; ri < rows.Count; ri++)
                {
                    int x = x0;
                    foreach (RoomSpec r in rows[ri])
                    {
                        r.H = new[] { rowH[ri] }; int z0 = ztop - rowH[ri] + 1;
                        if (inB(x, z0, x + r.W[0] - 1, ztop) && clear(x, z0, x + r.W[0] - 1, ztop, true)) put(x, z0, r, false); else warns.Add("could not place " + r.Type + " in the grid (terrain)");
                        x += r.W[0] + 1;
                    }
                    ztop -= rowH[ri] + 1;
                }
            }
            else if (mode == "strip" && closed.Count > 0)
            {
                var north = new List<RoomSpec>(); var south = new List<RoomSpec>();
                var shuf = R.Shuffle(closed); for (int i = 0; i < shuf.Count; i++) (i % 2 == 0 ? north : south).Add(shuf[i]);
                int ch = R.Int(2, 3); Func<List<RoomSpec>, int> rowW = a => a.Count == 0 ? 0 : a.Sum(r => r.W[0] + 1) - 1;
                int len = Math.Max(Math.Max(rowW(north), rowW(south)), 6);
                int mn = north.Count == 0 ? 0 : north.Max(r => r.H[0]), ms = south.Count == 0 ? 0 : south.Max(r => r.H[0]);
                int x0 = (int)Math.Round(cx - len / 2.0), zs = (int)Math.Round(cz - (mn + ms + ch + 2) / 2.0);
                int cz0 = zs + ms + 1, cz1 = cz0 + ch - 1;
                var corr = inp.Corridor != null ? new RoomSpec { Type = inp.Corridor.Type, Name = inp.Corridor.Name, Rules = inp.Corridor.Rules, Floor = inp.Corridor.Floor, Stuff = inp.Corridor.Stuff, Doors = inp.Corridor.Doors, Door = inp.Corridor.Door } : new RoomSpec { Type = "corridor" };
                corr.W = new[] { len }; corr.H = new[] { ch }; if (corr.Door == null) corr.Door = R.Pick(new[] { "left", "right" });
                bool all = clear(x0, cz0, x0 + len - 1, cz1, true);
                int x = x0; foreach (RoomSpec r in north) { int z0 = cz1 + 2; if (inB(x, z0, x + r.W[0] - 1, z0 + r.H[0] - 1) && clear(x, z0, x + r.W[0] - 1, z0 + r.H[0] - 1, true)) put(x, z0, r, false); else warns.Add("could not place " + r.Type + " (terrain)"); x += r.W[0] + 1; }
                x = x0; foreach (RoomSpec r in south) { int z1 = cz0 - 2, z0 = z1 - r.H[0] + 1; if (inB(x, z0, x + r.W[0] - 1, z1) && clear(x, z0, x + r.W[0] - 1, z1, true)) put(x, z0, r, false); else warns.Add("could not place " + r.Type + " (terrain)"); x += r.W[0] + 1; }
                if (!all) warns.Add("the corridor crosses ground that cannot be built on");
                placed.Add(new P { X0 = x0, Z0 = cz0, X1 = x0 + len - 1, Z1 = cz1, R = corr, Corr = true });
            }
            else if (mode == "scatter")
            {
                foreach (RoomSpec r in closed)
                {
                    bool ok = false;
                    for (int t = 0; t < 250 && !ok; t++)
                    {
                        int x0 = R.Int(4, W - r.W[0] - 5), z0 = R.Int(4, H - r.H[0] - 5), x1 = x0 + r.W[0] - 1, z1 = z0 + r.H[0] - 1;
                        if (!clash(x0, z0, x1, z1, 3, placed) && clear(x0, z0, x1, z1, true)) { put(x0, z0, r, true); ok = true; }
                    }
                    if (!ok) warns.Add("could not place " + r.Type);
                }
            }

            var closedPlaced = placed.Where(p => !p.R.Open && !p.R.Path).ToList();
            var openPlaced = new List<P>();
            foreach (RoomSpec r in open)
            {
                bool ok = false;
                for (int t = 0; t < 160 && !ok; t++)
                {
                    int w = r.W[0], h = r.H[0], x0, z0;
                    var cl = closedPlaced.Where(p => !p.Corr).ToList();
                    if (cl.Count > 0 && t < 100)
                    {
                        P A = null;
                        if (!string.IsNullOrEmpty(r.Near)) { var nn = cl.Where(p => string.Equals(p.R.Type, r.Near, StringComparison.OrdinalIgnoreCase) || string.Equals(p.R.Name, r.Near, StringComparison.OrdinalIgnoreCase)).ToList(); if (nn.Count > 0 && R.Chance(0.7)) A = R.Pick(nn); }
                        if (A == null) A = R.Pick(cl);
                        string side = R.Pick(new[] { "n", "e", "s", "w" });
                        if (side == "e" || side == "w") { x0 = side == "e" ? A.X1 + 3 : A.X0 - 2 - w; z0 = R.Int(A.Z0 - h + 2, A.Z1 - 1); }
                        else { z0 = side == "n" ? A.Z1 + 3 : A.Z0 - 2 - h; x0 = R.Int(A.X0 - w + 2, A.X1 - 1); }
                    }
                    else { x0 = R.Int(3, W - w - 4); z0 = R.Int(3, H - h - 4); }
                    int x1 = x0 + w - 1, z1 = z0 + h - 1;
                    if (inB(x0, z0, x1, z1) && !clash(x0, z0, x1, z1, 2, closedPlaced) && !clash(x0, z0, x1, z1, 1, openPlaced) && clear(x0, z0, x1, z1, false))
                    { var p = new P { X0 = x0, Z0 = z0, X1 = x1, Z1 = z1, R = r }; placed.Add(p); openPlaced.Add(p); ok = true; }
                }
                if (!ok) warns.Add("could not place " + r.Type + " (no free buildable ground)");
            }
            placedCount = placed.Count(p => !p.Corr);

            // ---- turn placements into zones
            var zones = new List<Zone>(); int nextId = 1; var shapes = new[] { "ellipse", "triangle", "octagon" };
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (P p in placed)
            {
                RoomSpec r = p.R; int w = p.W, h = p.H; string kind = "rect";
                if (!r.Open && !r.Path && !p.Corr) kind = !string.IsNullOrEmpty(r.Shape) && r.Shape != "any" ? r.Shape : (r.Shape == "any" || (inp.Shapes == "any" && R.Chance(0.45))) ? R.Pick(shapes) : "rect";
                var z = new Zone { Id = nextId++, Type = r.Type, Stuff = r.Stuff, Rules = r.Rules ?? "", Doors = r.Doors ?? "", Open = r.Open, Path = r.Path, Hub = r.Hub, MapZone = r.MapZone };
                counts[r.Type] = (counts.TryGetValue(r.Type, out int cnt) ? cnt : 0) + 1;
                z.Name = !string.IsNullOrEmpty(r.Name) ? r.Name : r.Type + " " + counts[r.Type];
                if (kind == "octagon")
                {
                    int c = Math.Max(1, (int)Math.Round(Math.Min(w, h) / 3.0)); double x0 = p.X0, z0 = p.Z0, x1 = p.X1 + 1, z1 = p.Z1 + 1;
                    z.Kind = "poly";
                    z.Pts = new List<double[]> { new[] { x0 + c, z0 }, new[] { x1 - c, z0 }, new[] { x1, z0 + c }, new[] { x1, z1 - c }, new[] { x1 - c, z1 }, new[] { x0 + c, z1 }, new[] { x0, z1 - c }, new[] { x0, z0 + c } };
                }
                else { z.Kind = kind == "ellipse" || kind == "triangle" ? kind : "rect"; z.X0 = p.X0; z.Z0 = p.Z0; z.X1 = p.X1; z.Z1 = p.Z1; if (kind == "triangle") z.Rot = R.Int(0, 3); }
                z.Door = r.Door ?? (p.Ext ? "auto" : "none"); if (r.Open || r.Path) z.Door = "none";
                z.Floor = r.Floor;
                if (z.Floor == null && !r.Path)
                {
                    List<string> fl = inp.Theme.Floors.TryGetValue(r.Type, out var l) ? l : (inp.Theme.Floors.TryGetValue("default", out var d) ? d : null);
                    z.Floor = fl != null && fl.Count > 0 ? R.Pick(fl) : inp.Theme.FloorDefault;
                    if (r.Open && !inp.Theme.Floors.ContainsKey(r.Type)) z.Floor = null;   // yards/farms keep the natural ground unless the theme says otherwise
                }
                if (r.Path && z.Floor == null) z.Floor = inp.Theme.PathFloor;
                zones.Add(z);
            }
            if (!zones.Any(z => !z.Open && !z.Path && z.Door != "none") && zones.Any(z => !z.Open && !z.Path))
            {
                var first = zones.Where(z => !z.Open && !z.Path && z.Type != "corridor").OrderByDescending(z => (z.X1 - z.X0 + 1) * (z.Z1 - z.Z0 + 1)).FirstOrDefault() ?? zones.First(z => !z.Open && !z.Path);
                first.Door = "auto";
            }
            return zones;
        }
    }
}
