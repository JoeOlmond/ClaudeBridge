using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ClaudeBridge.Design
{
    public static class ZoneShapes
    {
        /// <summary>Cells (k = z*W+x) a zone covers. Polygon vertices are cell CORNERS: [0,0],[5,0],[5,5],[0,5] covers cells 0..4.</summary>
        public static List<int> Raster(Zone z, int W, int H)
        {
            var res = new List<int>();
            if (z.Kind == "cells") { foreach (var c in z.Cells) if (c[0] >= 0 && c[1] >= 0 && c[0] < W && c[1] < H) res.Add(c[1] * W + c[0]); return res; }
            if (z.Kind == "line") return RasterLine(z, W, H);
            int x0, z0, x1, z1;
            if (z.Kind == "poly")
            {
                if (z.Pts.Count < 3) return res;
                x0 = (int)Math.Floor(z.Pts.Min(p => p[0])); x1 = (int)Math.Ceiling(z.Pts.Max(p => p[0]));
                z0 = (int)Math.Floor(z.Pts.Min(p => p[1])); z1 = (int)Math.Ceiling(z.Pts.Max(p => p[1]));
            }
            else { x0 = z.X0; x1 = z.X1; z0 = z.Z0; z1 = z.Z1; }
            for (int zz = Math.Max(0, z0); zz <= Math.Min(H - 1, z1); zz++)
                for (int xx = Math.Max(0, x0); xx <= Math.Min(W - 1, x1); xx++)
                    if (Inside(z, xx + 0.5, zz + 0.5)) res.Add(zz * W + xx);
            return res;
        }

        public static bool Inside(Zone z, double px, double pz)
        {
            if (z.Kind == "poly")
            {
                bool c = false; var P = z.Pts;
                for (int i = 0, j = P.Count - 1; i < P.Count; j = i++)
                    if ((P[i][1] > pz) != (P[j][1] > pz) && px < (P[j][0] - P[i][0]) * (pz - P[i][1]) / (P[j][1] - P[i][1]) + P[i][0]) c = !c;
                return c;
            }
            double w = z.X1 - z.X0 + 1, h = z.Z1 - z.Z0 + 1;
            if (z.Kind == "rect") return px > z.X0 && px < z.X1 + 1 && pz > z.Z0 && pz < z.Z1 + 1;
            if (z.Kind == "ellipse") { double dx = (px - (z.X0 + w / 2)) / (w / 2), dz = (pz - (z.Z0 + h / 2)) / (h / 2); return dx * dx + dz * dz <= 1; }
            // triangle: apex points north at rot 0, then rotates clockwise in 90 degree steps
            double a = (px - z.X0) / w - 0.5, b = (pz - z.Z0) / h - 0.5;
            for (int i = 0; i < (((z.Rot % 4) + 4) % 4); i++) { double t = a; a = -b; b = t; }
            return b >= -0.5 && b <= 0.5 && Math.Abs(a) <= (0.5 - b) / 2;
        }

        static List<int> RasterLine(Zone z, int W, int H)
        {
            var set = new HashSet<int>(); double th = ((Math.Max(1, z.Width)) - 1) / 2.0 + 0.75; var P = z.Pts;
            for (int s = 0; s < P.Count - 1; s++)
            {
                double ax = P[s][0] + 0.5, az = P[s][1] + 0.5, bx = P[s + 1][0] + 0.5, bz = P[s + 1][1] + 0.5, dx = bx - ax, dz = bz - az, l2 = dx * dx + dz * dz;
                for (int zz = Math.Max(0, (int)Math.Floor(Math.Min(az, bz) - th)); zz <= Math.Min(H - 1, (int)Math.Ceiling(Math.Max(az, bz) + th)); zz++)
                    for (int xx = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx) - th)); xx <= Math.Min(W - 1, (int)Math.Ceiling(Math.Max(ax, bx) + th)); xx++)
                    {
                        double px = xx + 0.5, pz = zz + 0.5, t = l2 > 0 ? ((px - ax) * dx + (pz - az) * dz) / l2 : 0; t = Math.Max(0, Math.Min(1, t));
                        if (Math.Sqrt((px - (ax + t * dx)) * (px - (ax + t * dx)) + (pz - (az + t * dz)) * (pz - (az + t * dz))) <= th) set.Add(zz * W + xx);
                    }
            }
            return set.ToList();
        }
    }

    public static class Engine
    {
        /// <summary>Generate zones from Input.Rooms if needed, then wall, door, path and furnish them.</summary>
        public static Output Run(Input inp)
        {
            if (inp.Catalog == null) throw new ArgumentException("Input.Catalog is required");
            bool relayout = (inp.Zones.Count == 0 || inp.ForceRelayout) && inp.Rooms.Count > 0;
            if (!relayout) return new Assembler(inp, inp.Zones).Build();
            return Layout.Generate(inp);
        }
    }

    internal sealed partial class Assembler
    {
        readonly Input I; readonly List<Zone> zones; readonly int W, H, N; Rng R;
        readonly Output O = new Output();
        byte[] T; short[] zid; int[] occ; bool[] blk, res; short[] pz; byte[] dkind;
        List<int>[] cells; double[][] cen;
        readonly List<int> walls = new List<int>();
        readonly List<PlacedItem> items = new List<PlacedItem>();
        readonly List<PlacedDoor> doors = new List<PlacedDoor>();
        readonly List<string> warn = new List<string>();
        readonly Dictionary<string, DefInfo> infoCache = new Dictionary<string, DefInfo>(StringComparer.OrdinalIgnoreCase);
        static readonly int[][] D4 = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } };
        static readonly int[][] D8 = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 }, new[] { 1, 1 }, new[] { 1, -1 }, new[] { -1, 1 }, new[] { -1, -1 } };

        public Assembler(Input inp, List<Zone> zs)
        {
            I = inp; zones = zs; W = inp.W; H = inp.H; N = W * H; R = new Rng((uint)inp.Seed);
        }

        int At(int x, int z) => (x < 0 || z < 0 || x >= W || z >= H) ? -1 : z * W + x;
        byte Tr(int k) => I.Terrain == null || k < 0 ? Terr.Ok : I.Terrain[k];
        bool Hard(int k) => Terr.Hard(Tr(k));
        bool Soft(int k) => Terr.Soft(Tr(k));
        bool Outdoors(int k) => k >= 0 && (T[k] == Cell.Out || T[k] == Cell.Yard || T[k] == Cell.Path) && !Hard(k) && !Soft(k);
        string Mxy(int k) => (I.OriginX + k % W) + "," + (I.OriginZ + k / W);
        string Label(Zone z) => string.IsNullOrEmpty(z.Name) ? (z.Type + " #" + z.Id).Trim() : z.Name;
        char Opp(char c) => c == 'n' ? 's' : c == 's' ? 'n' : c == 'e' ? 'w' : 'e';

        DefInfo Info(string def)
        {
            if (!infoCache.TryGetValue(def, out DefInfo di)) { di = I.Catalog.Info(def); infoCache[def] = di; }
            return di;
        }

        static readonly Dictionary<string, int[]> SideDir = new Dictionary<string, int[]>
        {
            { "left", new[] { -1, 0 } }, { "right", new[] { 1, 0 } }, { "top", new[] { 0, 1 } }, { "bottom", new[] { 0, -1 } }
        };

        public Output Build()
        {
            T = new byte[N]; zid = new short[N]; occ = new int[N]; blk = new bool[N]; res = new bool[N]; pz = new short[N]; dkind = new byte[N];
            for (int k = 0; k < N; k++) { zid[k] = -1; occ[k] = -1; }
            cells = new List<int>[zones.Count]; cen = new double[zones.Count][];
            for (int i = 0; i < zones.Count; i++)
            {
                cells[i] = ZoneShapes.Raster(zones[i], W, H);
                double sx = 0, sz = 0; foreach (int k in cells[i]) { sx += k % W + 0.5; sz += k / W + 0.5; }
                int n = Math.Max(1, cells[i].Count); cen[i] = new[] { sx / n, sz / n };
            }

            // ---- closed rooms: floors
            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i]; if (z.Open || z.Path) continue;
                foreach (int k in cells[i]) if (zid[k] < 0) { zid[k] = (short)i; T[k] = Cell.Floor; }
            }
            // A closed room reaching the design edge has no cell outside it for the wall ring: its edge cells become the wall
            // (Spiritfold #16: a pen filling the whole design got no walls).
            for (int k = 0; k < N; k++)
            {
                if (T[k] != Cell.Floor || zid[k] < 0 || zones[zid[k]].ExplicitWalls) continue;
                int x = k % W, z = k / W;
                if (x == 0 || z == 0 || x == W - 1 || z == H - 1) { T[k] = Cell.Wall; walls.Add(k); zid[k] = -1; }
            }
            // ---- walls: explicit ones first, then a ring around rooms that want automatic walls
            foreach (ExWall ew in I.Ex.Walls) { int k = At(ew.X, ew.Z); if (k >= 0 && T[k] != Cell.Floor) { if (T[k] != Cell.Wall) walls.Add(k); T[k] = Cell.Wall; O.ExWalls[k] = ew; } }
            for (int z = 0; z < H; z++)
                for (int x = 0; x < W; x++)
                {
                    int k = z * W + x; if (T[k] == Cell.Floor || T[k] == Cell.Wall) continue;
                    bool near = false;
                    foreach (int[] d in D8) { int n = At(x + d[0], z + d[1]); if (n >= 0 && T[n] == Cell.Floor && !zones[zid[n]].ExplicitWalls) { near = true; break; } }
                    if (near) { T[k] = Cell.Wall; walls.Add(k); }
                }
            // ---- yards (open zones) and hand-drawn paths
            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i]; if (!z.Open || z.Path) continue;
                foreach (int k in cells[i]) if (zid[k] < 0 && T[k] != Cell.Wall && !Hard(k)) { zid[k] = (short)i; T[k] = Cell.Yard; }
            }
            for (int i = 0; i < zones.Count; i++)
            {
                if (!zones[i].Path) continue;
                foreach (int k in cells[i]) if (T[k] == Cell.Out && !Hard(k)) { T[k] = Cell.Path; pz[k] = (short)(i + 1); }
            }
            foreach (ExFloor ef in I.Ex.Floors) { int k = At(ef.X, ef.Z); if (k >= 0) O.ExFloors[k] = ef.Def; }

            ExplicitDoors();
            ExplicitItems();
            PlaceDoors();
            for (int d = 0; d < doors.Count; d++)
                foreach (int[] c in doors[d].Cells)
                    foreach (int[] dd in D4)
                        for (int s = 1; s <= 2; s++) { int n = At(c[0] + dd[0] * s, c[1] + dd[1] * s); if (n >= 0 && T[n] != Cell.Wall) res[n] = true; }
            RoutePaths();
            Furnish();

            var fin = Reach();
            int unreach = 0; for (int k = 0; k < N; k++) if (T[k] == Cell.Floor && !blk[k] && !fin.seen[k]) unreach++;
            TerrainChecks();

            O.W = W; O.H = H; O.T = T; O.ZoneOf = zid; O.PathOwner = pz; O.Zones = zones; O.Items = items; O.Doors = doors; O.Warnings = warn; O.Unreach = unreach;
            return O;
        }

        // ------------------------------------------------------------------------------ explicit layer

        void ExplicitDoors()
        {
            foreach (ExDoor ed in I.Ex.Doors)
            {
                int k = At(ed.X, ed.Z); if (k < 0) continue;
                var pd = new PlacedDoor { Type = string.IsNullOrEmpty(ed.Type) ? "door" : ed.Type, Def = ed.Def, Stuff = ed.Stuff };
                pd.Cells.Add(new[] { ed.X, ed.Z });
                bool wl = At(ed.X - 1, ed.Z) >= 0 && T[At(ed.X - 1, ed.Z)] == Cell.Wall && At(ed.X + 1, ed.Z) >= 0 && T[At(ed.X + 1, ed.Z)] == Cell.Wall;
                pd.Axis = wl ? 'h' : 'v';
                foreach (int[] d in D4)
                {
                    int a = At(ed.X - d[0], ed.Z - d[1]), b = At(ed.X + d[0], ed.Z + d[1]);
                    if (a >= 0 && b >= 0 && T[a] == Cell.Floor && (T[b] == Cell.Out || T[b] == Cell.Yard || T[b] == Cell.Path)) { pd.Dx = d[0]; pd.Dz = d[1]; pd.Ext = true; pd.ZoneA = zid[a]; break; }
                }
                T[k] = Cell.Door; dkind[k] = (byte)(Array.IndexOf(DoorKind.Names, pd.Type) + 1); if (dkind[k] == 0) dkind[k] = 1;
                doors.Add(pd);
            }
        }

        void ExplicitItems()
        {
            foreach (ExItem ei in I.Ex.Items)
            {
                DefInfo di = Info(ei.Def);
                if (di == null) { warn.Add("existing item " + ei.Def + " is not a known building (kept as 1x1)"); di = new DefInfo { Name = ei.Def }; }
                bool sw = ((ei.Rot % 2) + 2) % 2 == 1; int w = sw ? di.H : di.W, h = sw ? di.W : di.H;
                var it = new PlacedItem { Def = ei.Def, Stuff = ei.Stuff, X = ei.X, Z = ei.Z, W = w, H = h, Rot = ((ei.Rot % 4) + 4) % 4, Explicit = true };
                int idx = items.Count; items.Add(it);
                for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) { int k = At(ei.X + i, ei.Z + j); if (k >= 0) { occ[k] = idx; if (di.Blocks) blk[k] = true; } }
                int ck = At(ei.X, ei.Z); if (ck >= 0) it.ZoneId = zid[ck];
            }
        }

        // ------------------------------------------------------------------------------ doors

        List<PlacedDoor> pairDoorsPlaced = new List<PlacedDoor>();

        class Run { public List<int[]> Cells = new List<int[]>(); public int Dx, Dz; public bool Vert; }

        List<Run> SplitRuns(List<int[]> arr, bool vert, int dx, int dz)
        {
            var runs = new List<Run>(); if (arr.Count == 0) return runs;
            arr = vert ? arr.OrderBy(c => c[1]).ToList() : arr.OrderBy(c => c[0]).ToList();
            var cur = new Run { Dx = dx, Dz = dz, Vert = vert }; cur.Cells.Add(arr[0]);
            for (int j = 1; j < arr.Count; j++)
            {
                int d = vert ? arr[j][1] - arr[j - 1][1] : arr[j][0] - arr[j - 1][0];
                if (d == 1) cur.Cells.Add(arr[j]); else { runs.Add(cur); cur = new Run { Dx = dx, Dz = dz, Vert = vert }; cur.Cells.Add(arr[j]); }
            }
            runs.Add(cur); return runs;
        }

        List<Run> ExtRuns(int zi, string side)
        {
            var groups = new Dictionary<string, List<int[]>>();
            foreach (int wk in walls)
            {
                if (T[wk] != Cell.Wall) continue; int x = wk % W, z = wk / W;
                foreach (int[] d in D4)
                {
                    int a = At(x - d[0], z - d[1]), b = At(x + d[0], z + d[1]);
                    // A wall on the design edge opens onto the map outside the design: that counts as open ground (Spiritfold #16).
                    if (a < 0 || zid[a] != zi || T[a] != Cell.Floor || (b >= 0 && !Outdoors(b))) continue;
                    if (side != "auto") { if (!SideDir.TryGetValue(side, out int[] s) || s[0] != d[0] || s[1] != d[1]) continue; }
                    string key = d[0] + "," + d[1] + "," + (d[0] != 0 ? x : z);
                    if (!groups.TryGetValue(key, out var l)) groups[key] = l = new List<int[]>();
                    l.Add(new[] { x, z });
                }
            }
            var runs = new List<Run>();
            foreach (var kv in groups) { string[] p = kv.Key.Split(','); int dx = int.Parse(p[0]), dz = int.Parse(p[1]); runs.AddRange(SplitRuns(kv.Value, dx != 0, dx, dz)); }
            return runs;
        }

        bool NearDoor(List<int[]> cs, int d)
        {
            foreach (int[] c in cs) foreach (PlacedDoor o in doors) foreach (int[] oc in o.Cells) if (Math.Max(Math.Abs(c[0] - oc[0]), Math.Abs(c[1] - oc[1])) <= d) return true;
            return false;
        }

        List<int[]> PickInRun(Run run, int width, string pos)
        {
            int L = run.Cells.Count; if (L < width) return null;
            int lo = 0, hi = L - width; if (L >= width + 2) { lo = 1; hi = L - width - 1; }
            var opts = new List<int>(); for (int s = lo; s <= hi; s++) opts.Add(s);
            Func<int, double> centre = s => Math.Abs(s + (width - 1) / 2.0 - (L - 1) / 2.0);
            IEnumerable<int> ordered = pos == "rand" ? R.Shuffle(opts) : pos == "start" ? opts : pos == "end" ? Enumerable.Reverse(opts) : opts.OrderBy(centre);
            foreach (int s in ordered)
            {
                var cs = run.Cells.Skip(s).Take(width).ToList();
                if (!NearDoor(cs, 2)) return cs;
            }
            return null;
        }

        List<double[]> PtsFor(string name)
        {
            var l = new List<double[]>();
            if (name == "path") { for (int k = 0; k < N; k++) if (T[k] == Cell.Path) l.Add(new[] { k % W + 0.5, k / W + 0.5 }); return l; }
            for (int i = 0; i < zones.Count; i++) if (string.Equals(zones[i].Type, name, StringComparison.OrdinalIgnoreCase) || string.Equals(zones[i].Name, name, StringComparison.OrdinalIgnoreCase)) l.Add(cen[i]);
            return l;
        }
        static double Dist2(double[] p, List<double[]> pts) { double m = 1e9; foreach (var q in pts) m = Math.Min(m, Math.Abs(p[0] - q[0]) + Math.Abs(p[1] - q[1])); return m; }

        PlacedDoor AddDoor(List<int[]> cs, string type, int zi, int zj, bool ext, char axis, int dx, int dz)
        {
            var pd = new PlacedDoor { Type = type, Ext = ext, Axis = axis, Dx = dx, Dz = dz, ZoneA = zi, ZoneB = zj };
            foreach (int[] c in cs) { int k = c[1] * W + c[0]; T[k] = Cell.Door; dkind[k] = (byte)(Array.IndexOf(DoorKind.Names, type) + 1); pd.Cells.Add(new[] { c[0], c[1] }); }
            doors.Add(pd); return pd;
        }

        void PlaceDoors()
        {
            var zdoors = new List<List<DoorSpec>>();
            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i];
                if (!string.IsNullOrWhiteSpace(z.Doors)) zdoors.Add(RuleParser.ParseDoors(z.Doors, warn, Label(z)));
                else if (!z.Open && !z.Path && z.Door != "none" && !string.IsNullOrEmpty(z.Door)) zdoors.Add(new List<DoorSpec> { new DoorSpec { Kind = "ext", Side = RuleParser.Norm(z.Door) } });
                else zdoors.Add(new List<DoorSpec>());
            }
            bool anyPath = false; for (int k = 0; k < N && !anyPath; k++) if (T[k] == Cell.Path) anyPath = true;

            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i]; if (z.Open || z.Path) continue;
                foreach (DoorSpec spec in zdoors[i])
                {
                    if (spec.Kind != "ext") continue;
                    string toward = spec.Toward ?? (spec.Away == null && anyPath ? "path" : null);
                    var tp = toward != null ? PtsFor(toward) : null; var ap = spec.Away != null ? PtsFor(spec.Away) : null;
                    for (int n = 0; n < spec.N; n++)
                    {
                        var runs = ExtRuns(i, spec.Side).Where(r => r.Cells.Count >= spec.Width).ToList();
                        if (runs.Count == 0) { warn.Add(Label(z) + ": no wall long enough (or no open ground outside) for a " + spec.Type + " of width " + spec.Width + " (" + spec.Side + ")"); break; }
                        Func<Run, double> score = run =>
                        {
                            int[] m = run.Cells[run.Cells.Count >> 1]; var o = new[] { m[0] + run.Dx + 0.5, m[1] + run.Dz + 0.5};
                            double s = run.Cells.Count + R.Next() * 2;
                            if (tp != null && tp.Count > 0) s = -Dist2(o, tp) + run.Cells.Count * 0.1;
                            if (ap != null && ap.Count > 0) s = Dist2(o, ap);
                            return s;
                        };
                        bool done = false;
                        foreach (Run run in runs.OrderByDescending(score))
                        {
                            var cs = PickInRun(run, spec.Width, spec.Pos);
                            if (cs != null) { AddDoor(cs, spec.Type, i, -1, true, run.Vert ? 'v' : 'h', run.Dx, run.Dz); done = true; break; }
                        }
                        if (!done) { warn.Add(Label(z) + ": no free spot for an exterior " + spec.Type); break; }
                    }
                }
            }

            // openings between touching rooms
            var groups = new Dictionary<string, Tuple<int, int, bool, List<int[]>>>();
            foreach (int wk in walls)
            {
                if (T[wk] != Cell.Wall) continue; int x = wk % W, zz = wk / W;
                foreach (int[] d in new[] { new[] { 1, 0 }, new[] { 0, 1 } })
                {
                    int a = At(x - d[0], zz - d[1]), b = At(x + d[0], zz + d[1]);
                    if (a < 0 || b < 0 || T[a] != Cell.Floor || T[b] != Cell.Floor || zid[a] == zid[b]) continue;
                    int za = Math.Min(zid[a], zid[b]), zb = Math.Max(zid[a], zid[b]); bool vert = d[0] != 0;
                    string key = za + "_" + zb + "_" + (vert ? "v" + x : "h" + zz);
                    if (!groups.TryGetValue(key, out var g)) groups[key] = g = Tuple.Create(za, zb, vert, new List<int[]>());
                    g.Item4.Add(new[] { x, zz });
                }
            }
            var pairs = new Dictionary<string, List<Run>>();
            foreach (var g in groups.Values)
            {
                string pk = g.Item1 + "_" + g.Item2;
                if (!pairs.TryGetValue(pk, out var l)) pairs[pk] = l = new List<Run>();
                l.AddRange(SplitRuns(g.Item4, g.Item3, g.Item3 ? 1 : 0, g.Item3 ? 0 : 1));
            }
            var cfg = new Dictionary<string, DoorSpec>(); var none = new HashSet<string>();
            for (int i = 0; i < zones.Count; i++)
                foreach (DoorSpec d in zdoors[i])
                {
                    if (d.Kind == "ext") continue;
                    for (int j = 0; j < zones.Count; j++)
                    {
                        if (j == i) continue; Zone o = zones[j];
                        bool match = d.Target == "all" || string.Equals(d.Target, o.Type, StringComparison.OrdinalIgnoreCase) || d.Target == "#" + o.Id || string.Equals(d.Target, o.Name, StringComparison.OrdinalIgnoreCase);
                        if (!match) continue;
                        string key = Math.Min(i, j) + "_" + Math.Max(i, j);
                        if (cfg.ContainsKey(key) || none.Contains(key)) continue;
                        if (d.Kind == "nolink") none.Add(key); else cfg[key] = d;
                    }
                }
            var defLink = new DoorSpec { Kind = "link", Target = "all" };
            foreach (var kv in pairs)
            {
                string pk = kv.Key; if (none.Contains(pk)) continue;
                string[] ab = pk.Split('_'); int za = int.Parse(ab[0]), zb = int.Parse(ab[1]);
                DoorSpec c; bool explicitCfg = cfg.TryGetValue(pk, out c);
                if (!explicitCfg)
                {
                    if (!I.Connect || string.Equals(zones[za].Type, zones[zb].Type, StringComparison.OrdinalIgnoreCase)) continue;
                    c = defLink;
                }
                var runs = kv.Value.Where(r => r.Cells.Count >= c.Width).OrderByDescending(r => r.Cells.Count).ToList();
                int placed = 0;
                for (int n = 0; n < c.N; n++)
                {
                    bool ok = false;
                    foreach (Run run in runs) { var cs = PickInRun(run, c.Width, c.Pos); if (cs != null) { AddDoor(cs, c.Type, za, zb, false, run.Vert ? 'v' : 'h', run.Dx, run.Dz); ok = true; placed++; break; } }
                    if (!ok) break;
                }
                if (placed == 0 && explicitCfg) warn.Add(Label(zones[za]) + " <-> " + Label(zones[zb]) + ": no room for the requested opening");
            }
        }

        // ------------------------------------------------------------------------------ movement / reachability

        sealed class ReachResult { public bool[] seen; public int cnt; }

        ReachResult Reach()
        {
            var seen = new bool[N]; var q = new Stack<int>(); int cnt = 0;
            Action<int> seed = k => { if (k >= 0 && !seen[k] && !blk[k] && (T[k] == Cell.Out || T[k] == Cell.Yard || T[k] == Cell.Path) && !Hard(k)) { seen[k] = true; q.Push(k); } };
            for (int x = 0; x < W; x++) { seed(At(x, 0)); seed(At(x, H - 1)); }
            for (int z = 0; z < H; z++) { seed(At(0, z)); seed(At(W - 1, z)); }
            while (q.Count > 0)
            {
                int k = q.Pop(); if (T[k] == Cell.Floor || T[k] == Cell.Yard) cnt++;
                int x = k % W, z = k / W;
                foreach (int[] d in D4)
                {
                    int n = At(x + d[0], z + d[1]); if (n < 0 || seen[n] || blk[n] || T[n] == Cell.Wall || Tr(n) == Terr.Rock || Tr(n) == Terr.DeepWater) continue;
                    seen[n] = true; q.Push(n);
                }
            }
            return new ReachResult { seen = seen, cnt = cnt };
        }

        // ------------------------------------------------------------------------------ auto paths

        void RoutePaths()
        {
            string pmode = (I.PathMode ?? "tree").ToLowerInvariant();
            if (pmode == "none") return;
            int pw = Math.Max(1, I.PathWidth); double wander = I.PathWander;
            var noise = new double[N];
            for (int k = 0; k < N; k++) noise[k] = R.Next() * wander * 2 + (unchecked((uint)(k * 2654435761u)) % 1000) / 1e5;
            Func<int, bool> pass = k => { byte t = T[k]; return (t == Cell.Out || t == Cell.Path || t == Cell.Yard) && !blk[k] && !Hard(k); };

            List<int> Route(List<int> starts, Func<int, bool> goal, double pcost)
            {
                var dist = new double[N]; var prev = new int[N];
                for (int k = 0; k < N; k++) { dist[k] = 1e9; prev[k] = -1; }
                var heap = new SortedSet<Tuple<double, int>>(Comparer<Tuple<double, int>>.Create((a, b) => { int c = a.Item1.CompareTo(b.Item1); return c != 0 ? c : a.Item2.CompareTo(b.Item2); }));
                foreach (int s in starts) { dist[s] = 0; heap.Add(Tuple.Create(0.0, s)); }
                while (heap.Count > 0)
                {
                    var top = heap.Min; heap.Remove(top); double c = top.Item1; int k = top.Item2;
                    if (c > dist[k]) continue;
                    if (goal(k)) { var p = new List<int>(); for (int q = k; q >= 0; q = prev[q]) p.Add(q); return p; }
                    int x = k % W, z = k / W;
                    foreach (int[] d in D4)
                    {
                        int n = At(x + d[0], z + d[1]); if (n < 0 || !pass(n)) continue;
                        double step = T[n] == Cell.Path ? pcost : T[n] == Cell.Yard ? 0.7 : 1 + noise[n];
                        if (Soft(n)) step += 2.5;   // wading through shallow water / marsh is allowed but unattractive
                        double nc = c + step;
                        if (nc < dist[n]) { dist[n] = nc; prev[n] = k; heap.Add(Tuple.Create(nc, n)); }
                    }
                }
                return null;
            }
            void Mark(List<int> p)
            {
                int r = (pw - 1) >> 1;
                foreach (int k in p)
                {
                    int x = k % W, z = k / W;
                    for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++) { int n = At(x + dx, z + dz); if (n >= 0 && T[n] == Cell.Out && !Hard(n)) T[n] = Cell.Path; }
                }
            }

            var ext = doors.Where(d => d.Ext).ToList();
            Func<PlacedDoor, int> outOf = d => { int[] c = d.Cells[d.Cells.Count >> 1]; return At(c[0] + d.Dx, c[1] + d.Dz); };
            int hubZone = zones.FindIndex(z => z.Hub && z.Open);
            PlacedDoor hubDoor = null;
            if (hubZone < 0 && ext.Count > 0) hubDoor = ext.OrderByDescending(d => d.ZoneA >= 0 ? cells[d.ZoneA].Count : 0).First();
            double[] hubPt = hubZone >= 0 ? cen[hubZone] : hubDoor != null ? new[] { outOf(hubDoor) % W + 0.5, outOf(hubDoor) / W + 0.5 } : null;
            if (hubPt == null) return;
            Func<int, double> man = k => Math.Abs(k % W + 0.5 - hubPt[0]) + Math.Abs(k / W + 0.5 - hubPt[1]);
            if (hubDoor != null) { int k0 = outOf(hubDoor); if (k0 >= 0 && pass(k0)) Mark(new List<int> { k0 }); }
            Func<int, bool> goalFn = k => T[k] == Cell.Path || (hubZone >= 0 && zid[k] == hubZone && T[k] == Cell.Yard);

            var nodes = new List<Tuple<int, string>>();
            foreach (PlacedDoor d in ext)
            {
                if (d == hubDoor) continue; int k = outOf(d);
                if (k >= 0 && pass(k)) nodes.Add(Tuple.Create(k, d.ZoneA >= 0 ? Label(zones[d.ZoneA]) : "door"));
                else warn.Add((d.ZoneA >= 0 ? Label(zones[d.ZoneA]) : "a door") + ": the door opens onto a blocked cell, no path");
            }
            for (int j = 0; j < zones.Count; j++)
            {
                Zone z = zones[j]; if (!z.Open || z.Path || j == hubZone) continue;
                var ys = cells[j].Where(k => T[k] == Cell.Yard).ToList(); if (ys.Count == 0) continue;
                nodes.Add(Tuple.Create(ys.OrderBy(man).First(), Label(z)));
            }
            foreach (var nd in nodes.OrderBy(n => man(n.Item1)))
            {
                var p = Route(new List<int> { nd.Item1 }, goalFn, 0.25);
                if (p != null) Mark(p); else warn.Add(nd.Item2 + ": no route for a path (blocked by rock, water or buildings)");
            }
            if (pmode == "loop" && nodes.Count >= 3)
            {
                Tuple<int, string> ba = null, bb = null; int bd = -1;
                for (int t = 0; t < 30; t++)
                {
                    var a = R.Pick(nodes); var b = R.Pick(nodes); int d = Math.Abs(a.Item1 % W - b.Item1 % W) + Math.Abs(a.Item1 / W - b.Item1 / W);
                    if (a != b && d > bd) { bd = d; ba = a; bb = b; }
                }
                if (ba != null && bd >= 10) { int target = bb.Item1; var p = Route(new List<int> { ba.Item1 }, k => k == target, 0.9); if (p != null) Mark(p); }
            }
            if (I.PathRoad)
            {
                var starts = new List<int>(); for (int k = 0; k < N; k++) if (T[k] == Cell.Path || (hubZone >= 0 && zid[k] == hubZone && T[k] == Cell.Yard)) starts.Add(k);
                if (starts.Count > 0)
                {
                    var p = Route(starts, k => { int x = k % W, z = k / W; return (x == 0 || z == 0 || x == W - 1 || z == H - 1) && T[k] == Cell.Out; }, 0.2);
                    if (p != null) Mark(p); else warn.Add("no route for a road to the edge of the design area");
                }
            }
        }

        // ------------------------------------------------------------------------------ terrain checks

        string Summ(IEnumerable<int> ks)
        {
            var l = ks.ToList(); if (l.Count == 0) return "";
            int x0 = l.Min(k => k % W), x1 = l.Max(k => k % W), z0 = l.Min(k => k / W), z1 = l.Max(k => k / W);
            return x0 == x1 && z0 == z1 ? "at " + (I.OriginX + x0) + "," + (I.OriginZ + z0) : "x " + (I.OriginX + x0) + ".." + (I.OriginX + x1) + ", z " + (I.OriginZ + z0) + ".." + (I.OriginZ + z1);
        }

        void TerrainChecks()
        {
            if (I.Terrain == null) return;
            var tw = O.TerrainWarnings;
            Func<IEnumerable<int>, string> kinds = ks => string.Join(", ", ks.GroupBy(k => Tr(k)).Where(g => g.Key != Terr.Ok).Select(g => g.Count() + " " + Terr.Name(g.Key)));
            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i]; if (z.Path) continue;
                var bad = cells[i].Where(k => Hard(k) || Soft(k)).ToList();
                if (bad.Count > 0)
                {
                    string what = z.Open ? "an open area" : "a room";
                    tw.Add(Label(z) + ": " + bad.Count + " of its " + cells[i].Count + " cells are on ground that cannot hold " + what + " (" + kinds(bad) + ") " + Summ(bad) + ". Move it, shrink it, or regenerate the layout.");
                }
                if (!z.Open)
                {
                    var wb = walls.Where(k => zones.Count > 0 && T[k] == Cell.Wall && (Hard(k) || Soft(k)) && NearZone(k, i)).ToList();
                    if (wb.Count > 0) tw.Add(Label(z) + ": " + wb.Count + " wall cell(s) would stand on " + kinds(wb) + " " + Summ(wb) + " (walls cannot be built there).");
                }
                if (z.MapZone != null && z.MapZone.TryGetValue("type", out object zt) && string.Equals(zt as string, "growing", StringComparison.OrdinalIgnoreCase) && I.Fertility != null)
                {
                    var ok = cells[i].Where(k => !Hard(k) && !Soft(k)).ToList();
                    if (ok.Count > 0)
                    {
                        double avg = ok.Average(k => (double)I.Fertility[k]); int dead = ok.Count(k => I.Fertility[k] <= 0.01f);
                        if (dead > 0) tw.Add(Label(z) + ": " + dead + " of " + ok.Count + " farm cells have no fertility (gravel, sand or rock floor) " + Summ(ok.Where(k => I.Fertility[k] <= 0.01f)) + ".");
                        if (avg < 0.85) tw.Add(Label(z) + ": poor soil, average fertility " + avg.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " (normal soil is 1.00; crops grow slowly). Consider a richer-soil site.");
                    }
                }
            }
            var pathBad = Enumerable.Range(0, N).Where(k => T[k] == Cell.Path && Soft(k)).ToList();
            if (pathBad.Count > 0) tw.Add(pathBad.Count + " path cell(s) cross " + kinds(pathBad) + " " + Summ(pathBad) + ": pawns will wade slowly there and no floor can be laid.");
            var fog = 0; for (int k = 0; k < N; k++) if (Tr(k) == Terr.Fog && T[k] != Cell.Out) fog++;
            if (fog > 0) tw.Add(fog + " cell(s) of this design lie in unexplored fog; blueprints cannot be placed there until it is revealed.");
            var exist = 0; for (int k = 0; k < N; k++) if (Tr(k) == Terr.Existing && T[k] != Cell.Out) exist++;
            if (exist > 0) tw.Add(exist + " cell(s) of this design overlap existing buildings, blueprints or ruins (design_capture + design_diff if you mean to alter your own structure).");
        }

        bool NearZone(int k, int zi)
        {
            int x = k % W, z = k / W;
            foreach (int[] d in D8) { int n = At(x + d[0], z + d[1]); if (n >= 0 && zid[n] == zi && T[n] == Cell.Floor) return true; }
            return false;
        }
    }

    /// <summary>ASCII picture of a design (north up) so the AI can see what it built before touching the map.</summary>
    public static class Preview
    {
        public static string Render(Output o, out Dictionary<string, string> legend)
        {
            legend = new Dictionary<string, string>();
            const string syms = "ABEFGIJKLMNOPQRSUVWYZ0123456789";
            var sym = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase);
            var ik = new char[o.W * o.H];
            foreach (PlacedItem it in o.Items)
            {
                if (!sym.TryGetValue(it.Def, out char c)) { c = sym.Count < syms.Length ? syms[sym.Count] : '*'; sym[it.Def] = c; legend[c.ToString()] = it.Def; }
                for (int j = 0; j < it.H; j++) for (int i = 0; i < it.W; i++) { int x = it.X + i, z = it.Z + j; if (x >= 0 && z >= 0 && x < o.W && z < o.H) ik[z * o.W + x] = c; }
            }
            int x0 = o.W, x1 = -1, z0 = o.H, z1 = -1;
            for (int k = 0; k < o.W * o.H; k++) if (o.T[k] != Cell.Out) { int x = k % o.W, z = k / o.W; x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z); }
            if (x1 < 0) return "(empty)";
            var sb = new StringBuilder();
            for (int z = z1; z >= z0; z--)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int k = z * o.W + x; char ch;
                    if (ik[k] != 0) ch = ik[k];
                    else switch (o.T[k])
                        {
                            case Cell.Wall: ch = '#'; break;
                            case Cell.Floor: ch = '.'; break;
                            case Cell.Door: ch = new[] { ' ', 'D', 'a', 'g', 'w' }[Math.Min(4, Math.Max(1, (int)DoorCharIndex(o, x, z)))]; break;
                            case Cell.Yard: ch = ':'; break;
                            case Cell.Path: ch = ','; break;
                            default: ch = ' '; break;
                        }
                    sb.Append(ch);
                }
                sb.Append('\n');
            }
            legend["#"] = "wall"; legend["."] = "floor"; legend["D"] = "door"; legend["a"] = "arch opening"; legend["g"] = "gate"; legend["w"] = "wide opening"; legend[":"] = "yard / open zone"; legend[","] = "path";
            return sb.ToString();
        }

        static int DoorCharIndex(Output o, int x, int z)
        {
            foreach (PlacedDoor d in o.Doors) foreach (int[] c in d.Cells) if (c[0] == x && c[1] == z) return Array.IndexOf(DoorKind.Names, d.Type) + 1;
            return 1;
        }
    }
}
