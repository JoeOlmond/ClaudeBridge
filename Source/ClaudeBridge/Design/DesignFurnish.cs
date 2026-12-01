using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeBridge.Design
{
    internal sealed partial class Assembler
    {
        sealed class ZI { public int Bx0, Bz0, Bx1, Bz1, Bw, Bh, Area; public int[] Wd; }

        sealed class Cand
        {
            public int X, Z, Ww, Hh, Wd; public bool Tl, Tr, Tt, Tb; public double Cx, Cz;
            public bool HasRel; public int RelTi; public char RelSide; public double RelAlong;
        }

        sealed class Placed { public int X, Z, W, H; }

        void Furnish()
        {
            for (int i = 0; i < zones.Count; i++)
            {
                Zone z = zones[i]; if (cells[i].Count == 0 || z.Path) continue;
                if (cells[i].Count < 12 && !z.Open) warn.Add(Label(z) + ": very small (" + cells[i].Count + " cells)");
                int bx0 = W, bz0 = H, bx1 = 0, bz1 = 0;
                foreach (int k in cells[i]) { int x = k % W, zz = k / W; bx0 = Math.Min(bx0, x); bx1 = Math.Max(bx1, x); bz0 = Math.Min(bz0, zz); bz1 = Math.Max(bz1, zz); }
                var wd = new int[N]; for (int k = 0; k < N; k++) wd[k] = 99;
                var q = new List<int>();
                foreach (int k in cells[i])
                {
                    if (zid[k] != i) continue; int x = k % W, zz = k / W;
                    bool edge = false;
                    foreach (int[] d in D4) { int n = At(x + d[0], zz + d[1]); if (n < 0 || zid[n] != i || T[n] == Cell.Wall) { edge = true; break; } }
                    if (edge) { wd[k] = 0; q.Add(k); }
                }
                for (int h = 0; h < q.Count; h++)
                {
                    int k = q[h], x = k % W, zz = k / W;
                    foreach (int[] d in D4) { int n = At(x + d[0], zz + d[1]); if (n >= 0 && zid[n] == i && wd[n] > wd[k] + 1) { wd[n] = wd[k] + 1; q.Add(n); } }
                }
                var zi = new ZI { Bx0 = bx0, Bz0 = bz0, Bx1 = bx1, Bz1 = bz1, Bw = bx1 - bx0 + 1, Bh = bz1 - bz0 + 1, Area = cells[i].Count, Wd = wd };
                // each room draws from its own random stream (seed + room id), so editing one room's rules never reshuffles the others
                R = new Rng(unchecked((uint)(I.Seed * 2654435761u + (uint)z.Id * 40503u + 17u)));
                foreach (Rule r in RuleParser.Parse(z.Rules, warn, Label(z))) ApplyRule(i, z, r, zi);
            }
        }

        // how a candidate footprint relates to an already placed item t
        bool Relate(Cand c, PlacedItem t, RelSpec rel, out char side, out double along)
        {
            side = '\0'; along = 0;
            bool ox = c.X < t.X + t.W && t.X < c.X + c.Ww, oz = c.Z < t.Z + t.H && t.Z < c.Z + c.Hh;
            if (ox && c.Z == t.Z + t.H) side = 'n'; else if (ox && c.Z + c.Hh == t.Z) side = 's';
            else if (oz && c.X + c.Ww == t.X) side = 'w'; else if (oz && c.X == t.X + t.W) side = 'e';
            along = side == 'n' || side == 's' ? c.Cx - (t.X + t.W / 2.0) : c.Cz - (t.Z + t.H / 2.0);
            if (rel.Kind == "near")
            {
                int gx = Math.Max(Math.Max(t.X - (c.X + c.Ww), c.X - (t.X + t.W)), 0), gz = Math.Max(Math.Max(t.Z - (c.Z + c.Hh), c.Z - (t.Z + t.H)), 0), d = Math.Max(gx, gz);
                if (d > rel.Dist) return false;
                if (side == '\0') { double dx = t.X + t.W / 2.0 - c.Cx, dz = t.Z + t.H / 2.0 - c.Cz; side = Math.Abs(dx) > Math.Abs(dz) ? (dx > 0 ? 'w' : 'e') : (dz > 0 ? 's' : 'n'); }
                along = d; return true;
            }
            if (side == '\0') return false;
            if (rel.Kind == "at")
            {
                string want = rel.Side; char w;
                if (want == "front") w = t.Face; else if (want == "back") w = Opp(t.Face);
                else if (want == "any") w = '\0';
                else { string s = RuleParser.Norm(want); w = s == "top" || want == "north" ? 'n' : s == "bottom" || want == "south" ? 's' : s == "right" || want == "east" ? 'e' : s == "left" || want == "west" ? 'w' : want.Length == 1 ? want[0] : '\0'; }
                if (w != '\0' && w != side) return false;
            }
            return true;
        }

        char WallFace(Cand c, string S)
        {
            if (S == "left" && c.Tl) return 'e'; if (S == "right" && c.Tr) return 'w'; if (S == "top" && c.Tt) return 's'; if (S == "bottom" && c.Tb) return 'n';
            return c.Tt ? 's' : c.Tb ? 'n' : c.Tl ? 'e' : c.Tr ? 'w' : '\0';
        }

        int Rr(int[] a) => a[0] == a[1] ? a[0] : a[0] + (int)Math.Floor(R.Next() * (a[1] - a[0] + 1));

        string Wpick(List<KeyValuePair<string, double>> defs)
        {
            double tot = defs.Sum(d => d.Value); if (tot <= 0) return defs[0].Key;
            double v = R.Next() * tot; foreach (var d in defs) { v -= d.Value; if (v < 0) return d.Key; }
            return defs[defs.Count - 1].Key;
        }

        // working-side cells reserved in front of workbenches etc.; only a rule that targets that very item may use them
        readonly Dictionary<int, PlacedItem> frontRes = new Dictionary<int, PlacedItem>();

        bool ZoneOkCell(int k, int i, ICollection<PlacedItem> allowFront = null)
        {
            if (zid[k] != i || !(T[k] == Cell.Floor || T[k] == Cell.Yard) || occ[k] >= 0 || res[k] || Hard(k) || Soft(k)) return false;
            if (frontRes.TryGetValue(k, out PlacedItem owner) && (allowFront == null || !allowFront.Contains(owner))) return false;
            return true;
        }

        void ApplyRule(int i, Zone z, Rule r, ZI zi)
        {
            if ((r.MinArea > 0 && zi.Area < r.MinArea) || (r.MaxArea > 0 && zi.Area > r.MaxArea) || (r.MinW > 0 && zi.Bw < r.MinW) || (r.MinH > 0 && zi.Bh < r.MinH)) return;
            string zname = Label(z);
            foreach (var d in r.Defs)
                if (Info(d.Key) == null)
                {
                    string sug = string.Join(", ", I.Catalog.Suggest(d.Key).Take(4));
                    warn.Add(zname + ": \"" + d.Key + "\" is not a building in this game" + (sug.Length > 0 ? " (did you mean " + sug + "?)" : "") + "; rule skipped. Use design_catalog to list what exists.");
                    return;
                }
            List<PlacedItem> relT = null;
            if (r.Rel != null)
            {
                if (r.Rel.Defs.Length == 1 && r.Rel.Defs[0] == "Door")
                {
                    relT = new List<PlacedItem>();
                    foreach (PlacedDoor pd in doors)
                    {
                        int[] c0 = pd.Cells[0];
                        foreach (int[] d in D4)
                        {
                            int n = At(c0[0] + d[0], c0[1] + d[1]);
                            if (n >= 0 && zid[n] == i && (T[n] == Cell.Floor || T[n] == Cell.Yard)) { relT.Add(new PlacedItem { Def = "Door", X = c0[0], Z = c0[1], W = 1, H = 1, Face = d[0] > 0 ? 'e' : d[0] < 0 ? 'w' : d[1] > 0 ? 'n' : 's' }); break; }
                        }
                    }
                }
                else relT = items.Where(it => r.Rel.Defs.Contains(it.Def, StringComparer.OrdinalIgnoreCase) && it.ZoneId == i).ToList();
                if (relT.Count == 0) { warn.Add(zname + ": \"" + r.Defs[0].Key + "\" needs a " + string.Join("|", r.Rel.Defs) + " in this room first (rules run top to bottom)"); return; }
            }
            int total = r.NKind == 1 ? (relT != null ? relT.Count * (r.Rel.Kind == "around" ? 4 : 1) : 1) : r.NKind == 2 ? 999 : Rr(new[] { r.NLo, r.NHi });
            if (r.Density > 0) total = Math.Max(1, (int)Math.Round(r.Density * zi.Area));
            double cxz = cen[i][0], czz = cen[i][1];
            var allowFront = r.Rel != null && r.Rel.Kind == "at" && (r.Rel.Side == "front" || r.Rel.Side == "any") ? relT : null;
            var placed = new List<Placed>(); var used = new Dictionary<string, int>();
            double ringBase = R.Next() * Math.PI * 2; int ok = 0, wanted = 0;

            for (int n = 0; n < total; n++)
            {
                if (r.Chance < 1 && !R.Chance(r.Chance)) continue;
                wanted++;
                string def = Wpick(r.Defs); DefInfo di = Info(def);
                var cands = new List<Cand>();
                var orients = new List<int[]> { new[] { di.W, di.H } };
                if (di.W != di.H && di.Rotatable) orients.Add(new[] { di.H, di.W });
                foreach (int[] o in orients)
                    for (int zz = zi.Bz0; zz <= zi.Bz1 - o[1] + 1; zz++)
                        for (int x = zi.Bx0; x <= zi.Bx1 - o[0] + 1; x++)
                        {
                            Cand c = FitsAt(i, z, x, zz, o[0], o[1], allowFront); if (c != null) cands.Add(c);
                        }
                string S = r.Side;
                if (r.Anchor == "wall")
                {
                    cands = cands.Where(c => S == "any" ? (c.Tl || c.Tr || c.Tt || c.Tb) : S == "left" ? c.Tl : S == "right" ? c.Tr : S == "top" ? c.Tt : c.Tb).ToList();
                    if (di.W != di.H && r.Rot == "auto")
                    {
                        Func<Cand, bool> par = c =>
                        {
                            char v = S == "any" ? ((c.Tl || c.Tr) && !(c.Tt || c.Tb) ? 'v' : (c.Tt || c.Tb) && !(c.Tl || c.Tr) ? 'h' : '-') : (S == "left" || S == "right" ? 'v' : 'h');
                            return v == '-' || ((v == 'v' ? c.Hh > c.Ww : c.Ww > c.Hh) != di.Bed);   // beds go end-on to the wall (head against it)
                        };
                        var p = cands.Where(par).ToList(); if (p.Count > 0) cands = p;
                    }
                }
                else if (r.Anchor == "corner")
                    cands = cands.Where(c => S == "tl" ? c.Tl && c.Tt : S == "tr" ? c.Tr && c.Tt : S == "bl" ? c.Tl && c.Tb : S == "br" ? c.Tr && c.Tb : (c.Tl || c.Tr) && (c.Tt || c.Tb)).ToList();
                else if (r.Anchor == "ring")
                    cands = cands.Where(c => { double d = Math.Sqrt((c.Cx - cxz) * (c.Cx - cxz) + (c.Cz - czz) * (c.Cz - czz)); return d >= r.Ring[0] && d <= r.Ring[1]; }).ToList();
                else if (r.Anchor == "at")
                    cands = cands.Where(c => c.X == r.At[0] && c.Z == r.At[1]).ToList();
                else if (r.Anchor == "rel")
                {
                    var outc = new List<Cand>();
                    foreach (Cand c in cands)
                    {
                        Cand best = null;
                        for (int ti = 0; ti < relT.Count; ti++)
                            if (Relate(c, relT[ti], r.Rel, out char side, out double along) && (best == null || Math.Abs(along) < Math.Abs(best.RelAlong)))
                                best = new Cand { HasRel = true, RelTi = ti, RelSide = side, RelAlong = along };
                        if (best != null) { c.HasRel = true; c.RelTi = best.RelTi; c.RelSide = best.RelSide; c.RelAlong = best.RelAlong; outc.Add(c); }
                    }
                    cands = outc;
                }
                if (r.Rot == "h") cands = cands.Where(c => c.Ww >= c.Hh).ToList(); else if (r.Rot == "v") cands = cands.Where(c => c.Hh >= c.Ww).ToList();
                if (r.MinWall > 0 || r.MaxWall < 99) cands = cands.Where(c => c.Wd >= r.MinWall && c.Wd <= r.MaxWall).ToList();
                if (r.Quad != null || r.Xr != null || r.Yr != null)
                    cands = cands.Where(c =>
                    {
                        double u = (c.Cx - zi.Bx0) / zi.Bw, v = (c.Cz - zi.Bz0) / zi.Bh;
                        if (r.Xr != null && (u < r.Xr[0] || u > r.Xr[1])) return false; if (r.Yr != null && (v < r.Yr[0] || v > r.Yr[1])) return false;
                        switch (r.Quad)
                        {
                            case "nw": return u < .5 && v >= .5; case "ne": return u >= .5 && v >= .5; case "sw": return u < .5 && v < .5; case "se": return u >= .5 && v < .5;
                            case "n": return v > .66; case "s": return v < .34; case "w": return u < .34; case "e": return u > .66;
                            case "c": return Math.Abs(u - .5) < .25 && Math.Abs(v - .5) < .25; default: return true;
                        }
                    }).ToList();
                foreach (var a in r.Away)
                    cands = cands.Where(c => items.All(it => !a.Key.Contains(it.Def, StringComparer.OrdinalIgnoreCase) || Math.Max(Math.Max(it.X - (c.X + c.Ww), c.X - (it.X + it.W)), Math.Max(it.Z - (c.Z + c.Hh), c.Z - (it.Z + it.H))) >= a.Value)).ToList();
                cands = cands.Where(c => placed.All(p => !(c.X < p.X + p.W + r.Gap && p.X < c.X + c.Ww + r.Gap && c.Z < p.Z + p.H + r.Gap && p.Z < c.Z + c.Hh + r.Gap))).ToList();
                if (r.Anchor == "grid")
                {
                    int sx = r.Grid[0], sz = r.Grid[1], ox = Rr(r.Off[0]), oz = Rr(r.Off[1]);
                    cands = cands.Where(c => (((c.X - zi.Bx0 - ox) % sx) + sx) % sx == 0 && (((c.Z - zi.Bz0 - oz) % sz) + sz) % sz == 0).ToList();
                }
                double jit() => R.Next() * 0.01;
                int offx = Rr(r.Off[0]), offz = Rr(r.Off[1]);
                double ox2 = offx + (r.Jitter > 0 ? R.Range(-r.Jitter, r.Jitter) : 0), oz2 = offz + (r.Jitter > 0 ? R.Range(-r.Jitter, r.Jitter) : 0);
                Func<Cand, double> key;
                if (r.Anchor == "center") key = c => (c.Cx - (cxz + ox2)) * (c.Cx - (cxz + ox2)) + (c.Cz - (czz + oz2)) * (c.Cz - (czz + oz2)) + jit();
                else if (r.Anchor == "wall" && S != "any")
                {
                    bool horiz = S == "left" || S == "right"; Func<Cand, double> ax = c => horiz ? c.Cz : c.Cx; double tgt = horiz ? czz + oz2 : cxz + ox2;
                    key = r.Pos == "start" ? (Func<Cand, double>)(c => ax(c) + jit()) : r.Pos == "end" ? (c => -ax(c) + jit()) : r.Pos == "rand" ? (c => R.Next()) : (c => Math.Abs(ax(c) - tgt) + jit());
                }
                else if (r.Anchor == "rel") key = c => (used.TryGetValue(c.RelTi + "" + c.RelSide, out int u) ? u : 0) * 100 + "nesw".IndexOf(c.RelSide == '\0' ? 'n' : c.RelSide) * 10 + Math.Abs(c.RelAlong) + jit();
                else if (r.Anchor == "grid") key = c => -c.Z * 100 + c.X + jit();
                else if (r.Anchor == "ring")
                {
                    double th = ringBase + n * 2 * Math.PI / (total > 99 ? 8 : Math.Max(total, 1));
                    key = c => { double d = Math.Atan2(c.Cz - czz, c.Cx - cxz) - th; d = Math.Abs(Math.Atan2(Math.Sin(d), Math.Cos(d))); return d + jit(); };
                }
                else key = c => R.Next();
                var sorted = cands.OrderBy(key).Take(40).ToList();
                bool done = false;
                foreach (Cand c in sorted)
                {
                    char face;
                    if (c.HasRel) face = c.RelSide != '\0' ? Opp(c.RelSide) : 's';
                    else
                    {
                        face = WallFace(c, S);
                        if (face == '\0') { double dx = cxz - c.Cx, dz = czz - c.Cz; face = Math.Sqrt(dx * dx + dz * dz) < 1 ? 's' : Math.Abs(dx) > Math.Abs(dz) ? (dx > 0 ? 'e' : 'w') : (dz > 0 ? 'n' : 's'); }
                    }
                    if (di.Bed && c.Ww != c.Hh) face = BedFeet(c, cxz, czz);   // for beds Face is the direction of the FEET
                    var front = di.Interaction ? FrontCells(c, face) : null;
                    if (front != null)
                    {
                        int mid = front.Count == 0 ? -1 : front[front.Count >> 1];
                        if (front.Count == 0 || mid < 0 || !ZoneOkCell(mid, i)) continue;   // the working side must be free open floor
                    }
                    if (!Commit(c, def, di, face, i, r.Stuff ?? z.Stuff, front)) continue;
                    placed.Add(new Placed { X = c.X, Z = c.Z, W = c.Ww, H = c.Hh });
                    if (c.HasRel) { string uk = c.RelTi + "" + c.RelSide; used[uk] = (used.TryGetValue(uk, out int u0) ? u0 : 0) + 1; }
                    ok++; done = true;
                    if (r.Mirror != null)
                    {
                        bool mx = r.Mirror.Contains("x"), mz = r.Mirror.Contains("y") || r.Mirror.Contains("z");
                        int nx = mx ? (int)Math.Round(2 * cxz - c.X - c.Ww) : c.X, nz = mz ? (int)Math.Round(2 * czz - c.Z - c.Hh) : c.Z;
                        Cand m = FitsAt(i, z, nx, nz, c.Ww, c.Hh);
                        if (m != null && (nx != c.X || nz != c.Z))
                        {
                            char fm = face; if (mx && (face == 'e' || face == 'w')) fm = Opp(face); if (mz && (face == 'n' || face == 's')) fm = Opp(face);
                            var mf = di.Interaction ? FrontCells(m, fm) : null;
                            if (Commit(m, def, di, fm, i, r.Stuff ?? z.Stuff, mf)) ok++;
                        }
                    }
                    break;
                }
                if (!done) break;
            }
            if (r.NKind != 2 && ok < wanted) warn.Add(zname + ": \"" + r.Defs[0].Key + "\" placed " + ok + "/" + wanted);
        }

        /// <summary>Which way a bed's feet point: the pillow end goes against a wall when one is at an end, otherwise the feet point toward the room.</summary>
        char BedFeet(Cand c, double cxz, double czz)
        {
            bool vertical = c.Hh > c.Ww;
            int lo = vertical ? At(c.X, c.Z - 1) : At(c.X - 1, c.Z), hi = vertical ? At(c.X, c.Z + c.Hh) : At(c.X + c.Ww, c.Z);   // cells beyond the south/west and north/east ends
            bool loWall = lo < 0 || T[lo] == Cell.Wall, hiWall = hi < 0 || T[hi] == Cell.Wall;
            char feetHi = vertical ? 'n' : 'e', feetLo = vertical ? 's' : 'w';
            if (loWall && !hiWall) return feetHi;            // head at the south/west end, feet toward north/east
            if (hiWall && !loWall) return feetLo;
            double toward = vertical ? czz - c.Cz : cxz - c.Cx;
            return toward >= 0 ? feetHi : feetLo;
        }

        Cand FitsAt(int i, Zone z, int x, int zz, int ww, int hh, ICollection<PlacedItem> allowFront = null)
        {
            bool tl = false, tr = false, tt = false, tb = false; int wd = 99;
            for (int j = 0; j < hh; j++)
                for (int ii = 0; ii < ww; ii++)
                {
                    int xx = x + ii, z2 = zz + j; int k = At(xx, z2); if (k < 0) return null;
                    if (!ZoneOkCell(k, i, allowFront)) return null;
                    wd = Math.Min(wd, WallDist(k, i));
                    Func<int, bool> isW = n => n < 0 || T[n] == Cell.Wall || (z.Open && zid[n] != i);
                    if (isW(At(xx - 1, z2))) tl = true; if (isW(At(xx + 1, z2))) tr = true; if (isW(At(xx, z2 + 1))) tt = true; if (isW(At(xx, z2 - 1))) tb = true;
                }
            return new Cand { X = x, Z = zz, Ww = ww, Hh = hh, Tl = tl, Tr = tr, Tt = tt, Tb = tb, Wd = wd, Cx = x + ww / 2.0, Cz = zz + hh / 2.0 };
        }

        // distance (in cells) from k to the nearest wall / zone edge; computed lazily per zone
        readonly Dictionary<int, int[]> wdCache = new Dictionary<int, int[]>();
        int WallDist(int k, int i)
        {
            if (!wdCache.TryGetValue(i, out int[] wd))
            {
                wd = new int[N]; for (int q = 0; q < N; q++) wd[q] = 99;
                var queue = new List<int>();
                foreach (int c in cells[i])
                {
                    if (zid[c] != i) continue; int x = c % W, z = c / W; bool edge = false;
                    foreach (int[] d in D4) { int n = At(x + d[0], z + d[1]); if (n < 0 || zid[n] != i || T[n] == Cell.Wall) { edge = true; break; } }
                    if (edge) { wd[c] = 0; queue.Add(c); }
                }
                for (int h = 0; h < queue.Count; h++)
                {
                    int c = queue[h], x = c % W, z = c / W;
                    foreach (int[] d in D4) { int n = At(x + d[0], z + d[1]); if (n >= 0 && zid[n] == i && wd[n] > wd[c] + 1) { wd[n] = wd[c] + 1; queue.Add(n); } }
                }
                wdCache[i] = wd;
            }
            return wd[k];
        }

        /// <summary>The strip of cells in front of an item: where a pawn stands to use it.</summary>
        List<int> FrontCells(Cand c, char face)
        {
            var l = new List<int>();
            if (face == 'n') for (int x = c.X; x < c.X + c.Ww; x++) l.Add(At(x, c.Z + c.Hh));
            else if (face == 's') for (int x = c.X; x < c.X + c.Ww; x++) l.Add(At(x, c.Z - 1));
            else if (face == 'e') for (int z = c.Z; z < c.Z + c.Hh; z++) l.Add(At(c.X + c.Ww, z));
            else for (int z = c.Z; z < c.Z + c.Hh; z++) l.Add(At(c.X - 1, z));
            return l;
        }

        bool Commit(Cand c, string def, DefInfo di, char face, int zone, string stuff, List<int> front)
        {
            var ks = new List<int>();
            for (int j = 0; j < c.Hh; j++) for (int ii = 0; ii < c.Ww; ii++) ks.Add(At(c.X + ii, c.Z + j));
            if (di.Blocks)
            {
                var before = Reach(); int fr = ks.Count(k => before.seen[k]);
                int idx0 = items.Count; foreach (int k in ks) { occ[k] = idx0; blk[k] = true; }
                if (Reach().cnt != before.cnt - fr) { foreach (int k in ks) { occ[k] = -1; blk[k] = false; } return false; }
            }
            else { int idx0 = items.Count; foreach (int k in ks) occ[k] = idx0; }
            var placedItem = new PlacedItem { Def = def, Stuff = stuff, X = c.X, Z = c.Z, W = c.Ww, H = c.Hh, Face = face, ZoneId = zone };
            items.Add(placedItem);
            if (front != null) foreach (int k in front) if (k >= 0 && occ[k] < 0) frontRes[k] = placedItem;
            return true;
        }
    }
}
