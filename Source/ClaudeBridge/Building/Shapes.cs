using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Design-suite shape generators. Every shape returns map cells (x, z). Outlines are always
    /// 4-connected so a wall drawn with them closes a room (RimWorld rooms leak through diagonal gaps).
    /// </summary>
    public static class Shapes
    {
        public const int MaxCells = 5000;

        public const string Help =
            "shape: single (x,z) | line (x,z → x2,z2, any angle; thickness) | rect (x,z → x2,z2; fill, bevel=N cuts corners, " +
            "radius=N rounds corners) | ellipse/circle (center x,z; radius, radius_z; fill) | arc (center x,z; radius; start_angle, " +
            "end_angle in degrees, 0=east, 90=north; thickness) | polygon (points='x1,z1;x2,z2;...'; fill) | scatter (random cells in " +
            "rect x,z → x2,z2; count or density 0-1; min_spacing; seed) | grid (every spacing_x/spacing_z cells in rect x,z → x2,z2). " +
            "Outlines are wall-safe (4-connected).";

        /// <summary>The shape parameters as schema properties, shared by place_blueprint and plan_add.</summary>
        public static Dictionary<string, object>[] SchemaProps() => new[]
        {
            Schema.Enum("shape", "Shape (default single)", false, "single", "line", "rect", "ellipse", "circle", "arc", "polygon", "scatter", "grid", "rect_outline", "filled_rect"),
            Schema.Int("x", "x (start, corner, or center)", true), Schema.Int("z", "z (start, corner, or center)", true),
            Schema.Int("x2", "End/opposite-corner x"), Schema.Int("z2", "End/opposite-corner z"),
            Schema.Bool("fill", "Filled instead of outline (rect, ellipse, polygon)"),
            Schema.Int("bevel", "rect: cut each corner diagonally by N cells"),
            Schema.Int("radius", "ellipse/arc radius; rect: corner rounding radius"),
            Schema.Int("radius_z", "ellipse: radius along z (default = radius)"),
            Schema.Int("thickness", "line/arc/outline thickness in cells (default 1)"),
            Schema.Num("start_angle", "arc start, degrees (0=east, 90=north)"),
            Schema.Num("end_angle", "arc end, degrees, counter-clockwise from start"),
            Schema.Str("points", "polygon vertices 'x1,z1;x2,z2;...'"),
            Schema.Int("count", "scatter: number of cells"),
            Schema.Num("density", "scatter: fraction of cells 0-1 (if no count)"),
            Schema.Int("min_spacing", "scatter: minimum distance between picks"),
            Schema.Int("seed", "scatter/random def choice seed (default fixed)"),
            Schema.Int("spacing_x", "grid: step along x (default 2)"),
            Schema.Int("spacing_z", "grid: step along z (default spacing_x)")
        };

        public static List<IntVec3> FromArgs(Args a)
        {
            string shape = a.Str("shape", "single").ToLowerInvariant();
            bool poly = shape == "polygon"; // polygon takes its cells from points, so x/z are optional
            int x = poly ? a.Int("x", 0) : a.ReqInt("x"), z = poly ? a.Int("z", 0) : a.ReqInt("z");
            int x2 = a.Int("x2", x), z2 = a.Int("z2", z);
            int thickness = Math.Max(1, a.Int("thickness", 1));
            bool fill = a.Bool("fill");
            HashSet<long> cells;

            switch (shape)
            {
                case "single": cells = new HashSet<long> { Key(x, z) }; break;
                case "line": cells = Line(x, z, x2, z2); break;
                case "rect_outline": cells = Rect(x, z, x2, z2, a.Int("bevel"), a.Int("radius"), false, thickness); break;
                case "filled_rect": cells = Rect(x, z, x2, z2, a.Int("bevel"), a.Int("radius"), true, thickness); break;
                case "rect": cells = Rect(x, z, x2, z2, a.Int("bevel"), a.Int("radius"), fill, thickness); break;
                case "circle":
                case "ellipse":
                {
                    int r = a.Int("radius", 0);
                    if (r <= 0) throw new ToolException("ellipse needs radius >= 1 (x,z is the center)");
                    cells = Ellipse(x, z, r, a.Int("radius_z", r), fill, thickness);
                    break;
                }
                case "arc":
                {
                    int r = a.Int("radius", 0);
                    if (r <= 0) throw new ToolException("arc needs radius >= 1 (x,z is the center)");
                    cells = Arc(x, z, r, a.Float("start_angle", 0f), a.Float("end_angle", 180f), thickness);
                    break;
                }
                case "polygon": cells = Polygon(ParsePoints(a.ReqStr("points")), fill, thickness); break;
                case "scatter":
                    cells = Scatter(x, z, x2, z2, a.Int("count", -1), a.Float("density", 0.2f), a.Int("min_spacing", 0), a.Int("seed", 12345));
                    break;
                case "grid":
                {
                    int sx = Math.Max(1, a.Int("spacing_x", 2));
                    cells = Grid(x, z, x2, z2, sx, Math.Max(1, a.Int("spacing_z", sx)));
                    break;
                }
                default: throw new ToolException("Unknown shape '" + shape + "'. " + Help);
            }

            // Thicken lines and arcs; outlines already handle thickness themselves.
            if (thickness > 1 && (shape == "line")) cells = Thicken(cells, thickness);

            if (cells.Count > MaxCells) throw new ToolException("Shape covers " + cells.Count + " cells (max " + MaxCells + ")");
            return cells.Select(FromKey).OrderBy(c => c.z).ThenBy(c => c.x).ToList();
        }

        // ------------------------------------------------------------------ primitives

        public static long Key(int x, int z) => ((long)x << 32) | (uint)z;
        public static IntVec3 FromKey(long k) => new IntVec3((int)(k >> 32), 0, (int)(uint)(k & 0xFFFFFFFF));

        /// <summary>Bresenham line, made 4-connected by adding a cell at every diagonal step.</summary>
        public static HashSet<long> Line(int x0, int z0, int x1, int z1)
        {
            var s = new HashSet<long>();
            int dx = Math.Abs(x1 - x0), dz = Math.Abs(z1 - z0);
            int sx = x0 < x1 ? 1 : -1, sz = z0 < z1 ? 1 : -1;
            int err = dx - dz;
            int x = x0, z = z0;
            s.Add(Key(x, z));
            while (x != x1 || z != z1)
            {
                int e2 = 2 * err;
                bool stepX = e2 > -dz, stepZ = e2 < dx;
                if (stepX && stepZ)
                {
                    // Diagonal step: add the corner cell so walls stay closed.
                    err -= dz; x += sx;
                    s.Add(Key(x, z));
                    err += dx; z += sz;
                }
                else if (stepX) { err -= dz; x += sx; }
                else { err += dx; z += sz; }
                s.Add(Key(x, z));
            }
            return s;
        }

        static HashSet<long> Thicken(HashSet<long> cells, int thickness)
        {
            int lo = -(thickness - 1) / 2, hi = thickness / 2;
            var s = new HashSet<long>();
            foreach (long k in cells)
            {
                IntVec3 c = FromKey(k);
                for (int i = lo; i <= hi; i++)
                    for (int j = lo; j <= hi; j++)
                        s.Add(Key(c.x + i, c.z + j));
            }
            return s;
        }

        /// <summary>The cells of a filled region that touch the outside (8-neighbourhood), so the band is 4-connected.</summary>
        static HashSet<long> Boundary(HashSet<long> filled, int thickness)
        {
            var result = new HashSet<long>();
            var layer = new HashSet<long>(filled);
            for (int t = 0; t < thickness && layer.Count > 0; t++)
            {
                var edge = new HashSet<long>();
                foreach (long k in layer)
                {
                    IntVec3 c = FromKey(k);
                    bool onEdge = false;
                    for (int i = -1; i <= 1 && !onEdge; i++)
                        for (int j = -1; j <= 1 && !onEdge; j++)
                            if ((i != 0 || j != 0) && !layer.Contains(Key(c.x + i, c.z + j))) onEdge = true;
                    if (onEdge) edge.Add(k);
                }
                result.UnionWith(edge);
                layer.ExceptWith(edge);
            }
            return result;
        }

        public static HashSet<long> Rect(int x0, int z0, int x1, int z1, int bevel, int radius, bool fill, int thickness)
        {
            int minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1), minZ = Math.Min(z0, z1), maxZ = Math.Max(z0, z1);
            bevel = Math.Max(0, bevel);
            radius = Math.Max(0, radius);
            var s = new HashSet<long>();
            for (int x = minX; x <= maxX; x++)
                for (int z = minZ; z <= maxZ; z++)
                {
                    int dx = Math.Min(x - minX, maxX - x), dz = Math.Min(z - minZ, maxZ - z);
                    if (bevel > 0 && dx + dz < bevel) continue; // cut the corner triangle
                    if (radius > 0 && dx < radius && dz < radius)
                    {
                        // Inside the rounded corner's circle (measured from cell centers)?
                        double cx = radius - dx - 0.5, cz = radius - dz - 0.5;
                        if (cx * cx + cz * cz > radius * radius) continue;
                    }
                    s.Add(Key(x, z));
                }
            return fill ? s : Boundary(s, thickness);
        }

        public static HashSet<long> Ellipse(int cx, int cz, int rx, int rz, bool fill, int thickness)
        {
            var s = new HashSet<long>();
            double ax = rx + 0.5, az = rz + 0.5;
            for (int x = cx - rx; x <= cx + rx; x++)
                for (int z = cz - rz; z <= cz + rz; z++)
                {
                    double nx = (x - cx) / ax, nz = (z - cz) / az;
                    if (nx * nx + nz * nz <= 1.0) s.Add(Key(x, z));
                }
            return fill ? s : Boundary(s, thickness);
        }

        public static HashSet<long> Arc(int cx, int cz, int r, float startDeg, float endDeg, int thickness)
        {
            HashSet<long> ring = Ellipse(cx, cz, r, r, false, thickness);
            double start = Norm(startDeg), sweep = endDeg - startDeg;
            if (sweep < 0) sweep += 360.0 * Math.Ceiling(-sweep / 360.0);
            if (sweep >= 360) return ring;
            var s = new HashSet<long>();
            foreach (long k in ring)
            {
                IntVec3 c = FromKey(k);
                double ang = Norm(Math.Atan2(c.z - cz, c.x - cx) * 180.0 / Math.PI);
                double rel = ang - start;
                if (rel < 0) rel += 360;
                if (rel <= sweep) s.Add(k);
            }
            return s;
        }

        static double Norm(double deg)
        {
            deg %= 360.0;
            return deg < 0 ? deg + 360.0 : deg;
        }

        public static List<IntVec3> ParsePoints(string text)
        {
            var pts = new List<IntVec3>();
            foreach (string part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] xy = part.Split(',');
                if (xy.Length != 2 || !int.TryParse(xy[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int px)
                                   || !int.TryParse(xy[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pz))
                    throw new ToolException("Bad point '" + part + "'. Use 'x1,z1;x2,z2;...'");
                pts.Add(new IntVec3(px, 0, pz));
            }
            if (pts.Count < 2) throw new ToolException("polygon needs at least 2 points");
            return pts;
        }

        public static HashSet<long> Polygon(List<IntVec3> pts, bool fill, int thickness)
        {
            // Edges (closed loop) always included so thin shapes don't vanish.
            var edges = new HashSet<long>();
            for (int i = 0; i < pts.Count; i++)
            {
                IntVec3 a = pts[i], b = pts[(i + 1) % pts.Count];
                edges.UnionWith(Line(a.x, a.z, b.x, b.z));
            }
            if (pts.Count < 3) return thickness > 1 ? Thicken(edges, thickness) : edges;

            int minX = pts.Min(p => p.x), maxX = pts.Max(p => p.x), minZ = pts.Min(p => p.z), maxZ = pts.Max(p => p.z);
            var filled = new HashSet<long>(edges);
            for (int x = minX; x <= maxX; x++)
                for (int z = minZ; z <= maxZ; z++)
                    if (Inside(pts, x, z)) filled.Add(Key(x, z));
            return fill ? filled : Boundary(filled, thickness);
        }

        /// <summary>Even-odd test at the cell center.</summary>
        static bool Inside(List<IntVec3> pts, int x, int z)
        {
            bool inside = false;
            double px = x, pz = z;
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                double xi = pts[i].x, zi = pts[i].z, xj = pts[j].x, zj = pts[j].z;
                if ((zi > pz) != (zj > pz) && px < (xj - xi) * (pz - zi) / (zj - zi) + xi) inside = !inside;
            }
            return inside;
        }

        public static HashSet<long> Scatter(int x0, int z0, int x1, int z1, int count, float density, int minSpacing, int seed)
        {
            int minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1), minZ = Math.Min(z0, z1), maxZ = Math.Max(z0, z1);
            var all = new List<long>();
            for (int x = minX; x <= maxX; x++)
                for (int z = minZ; z <= maxZ; z++) all.Add(Key(x, z));
            var rng = new Random(seed);
            // Fisher-Yates shuffle, then take greedily respecting spacing.
            for (int i = all.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                long t = all[i]; all[i] = all[j]; all[j] = t;
            }
            int want = count >= 0 ? count : (int)Math.Round(all.Count * Math.Max(0f, Math.Min(1f, density)));
            var picked = new HashSet<long>();
            var pickedCells = new List<IntVec3>();
            foreach (long k in all)
            {
                if (picked.Count >= want) break;
                IntVec3 c = FromKey(k);
                if (minSpacing > 0 && pickedCells.Any(p => Math.Max(Math.Abs(p.x - c.x), Math.Abs(p.z - c.z)) < minSpacing)) continue;
                picked.Add(k);
                pickedCells.Add(c);
            }
            return picked;
        }

        public static HashSet<long> Grid(int x0, int z0, int x1, int z1, int sx, int sz)
        {
            int minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1), minZ = Math.Min(z0, z1), maxZ = Math.Max(z0, z1);
            var s = new HashSet<long>();
            for (int x = minX; x <= maxX; x += sx)
                for (int z = minZ; z <= maxZ; z += sz) s.Add(Key(x, z));
            return s;
        }

        /// <summary>Rotation that makes a thing at c face the point (fx, fz): 0 north, 1 east, 2 south, 3 west.</summary>
        public static int FacingRot(IntVec3 c, int fx, int fz)
        {
            int dx = fx - c.x, dz = fz - c.z;
            if (Math.Abs(dx) >= Math.Abs(dz)) return dx >= 0 ? 1 : 3;
            return dz >= 0 ? 0 : 2;
        }
    }
}
