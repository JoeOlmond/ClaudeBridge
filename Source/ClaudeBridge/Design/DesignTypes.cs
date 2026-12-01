using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClaudeBridge.Design
{
    // The design engine has NO knowledge of RimWorld and NO built-in rooms, themes or furniture.
    // Everything it places comes from defs the caller resolves through ICatalog (the game's own def database),
    // and every room / layout / theme is authored by the caller (the AI) as data.
    // Coordinates: x grows east, z grows NORTH, origin = bottom-left cell of the design area.

    public sealed class Rng
    {
        uint a;
        public Rng(uint seed) { a = seed; }
        public double Next()
        {
            unchecked
            {
                a += 0x6D2B79F5u;
                uint t = (a ^ (a >> 15)) * (1u | a);
                t = (t + (t ^ (t >> 7)) * (61u | t)) ^ t;
                return (t ^ (t >> 14)) / 4294967296.0;
            }
        }
        public int Int(int lo, int hi) => hi <= lo ? lo : lo + (int)Math.Floor(Next() * (hi - lo + 1));
        public double Range(double lo, double hi) => lo + Next() * (hi - lo);
        public bool Chance(double p) => Next() < p;
        public T Pick<T>(IList<T> l) => l[(int)Math.Floor(Next() * l.Count)];
        public List<T> Shuffle<T>(IEnumerable<T> src)
        {
            var l = src.ToList();
            for (int i = l.Count - 1; i > 0; i--) { int j = (int)Math.Floor(Next() * (i + 1)); var t = l[i]; l[i] = l[j]; l[j] = t; }
            return l;
        }
    }

    /// <summary>What the engine needs to know about a buildable thing. Filled from the game's def database.</summary>
    public sealed class DefInfo
    {
        public string Name;
        public int W = 1, H = 1;          // size at rotation north
        public bool Rotatable = true;
        public bool Blocks = true;        // pawns cannot walk through it
        public bool Seat;                 // sat on: its front is the direction the sitter faces
        public bool Bed;                  // sleeping spot: its rotation points to the FEET, the pillow is the opposite end
        public bool Interaction;          // has a cell a pawn must stand on (workbench, stove...)
    }

    public interface ICatalog
    {
        /// <summary>Null when the def does not exist.</summary>
        DefInfo Info(string def);
        /// <summary>Close matches for a def name that was not found (for helpful warnings).</summary>
        IEnumerable<string> Suggest(string def);
    }

    public sealed class Zone
    {
        public int Id;
        public string Name = "", Type = "", Kind = "rect", Floor, Door = "auto", Doors = "", Rules = "", Stuff;
        public bool Open, Path, Hub, ExplicitWalls;
        public int X0, Z0, X1, Z1, Rot, Width = 1;
        public List<double[]> Pts = new List<double[]>();
        public List<int[]> Cells = new List<int[]>();
        public Dictionary<string, object> MapZone;   // optional: also create a growing / stockpile / dumping zone in the game
        public Dictionary<string, object> Extra;     // anything else the caller wants to keep with the zone
    }

    public sealed class Opening { public string Def, Stuff; }

    public sealed class Theme
    {
        public string WallDef, WallStuff, FurnStuff, PathFloor, FloorDefault;
        public Dictionary<string, Opening> Openings = new Dictionary<string, Opening>(StringComparer.OrdinalIgnoreCase); // door/gate; arch & wide are plain gaps
        public Dictionary<string, List<string>> Floors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); // by zone type
        public Dictionary<string, object> Raw;
    }

    public sealed class RoomSpec
    {
        public string Type = "room", Name, Door, Doors, Rules, Stuff, Shape, Floor, Near;
        public int[] W = { 6, 6 }, H = { 6, 6 };
        public int Count = 1;
        public bool Open, Hub, Path, HasOpen;
        public Dictionary<string, object> MapZone;
    }

    public sealed class ExItem { public string Def, Stuff; public int X, Z, Rot; }
    public sealed class ExDoor { public int X, Z; public string Type = "door", Def, Stuff; }
    public sealed class ExWall { public int X, Z; public string Def, Stuff; }
    public sealed class ExFloor { public int X, Z; public string Def; }
    public sealed class Explicit
    {
        public List<ExItem> Items = new List<ExItem>();
        public List<ExDoor> Doors = new List<ExDoor>();
        public List<ExWall> Walls = new List<ExWall>();
        public List<ExFloor> Floors = new List<ExFloor>();
    }

    public sealed class Input
    {
        public int W = 64, H = 44, Seed = 7, LayoutSeed = 101;
        public List<RoomSpec> Rooms = new List<RoomSpec>();
        public List<Zone> Zones = new List<Zone>();
        public string Mode = "blob", Shapes = "rect";
        public RoomSpec Corridor;
        public string PathMode = "tree";
        public int PathWidth = 3;
        public double PathWander = 0.15;
        public bool PathRoad, Connect = true;
        public Theme Theme = new Theme();
        public Explicit Ex = new Explicit();
        public byte[] Terrain;           // z*W+x, one of Terr.* (live from the map); null = everything buildable
        public float[] Fertility;        // z*W+x soil fertility (1.0 = normal soil); used to judge farms
        public int OriginX, OriginZ;     // map cell of design cell (0,0); only used to quote real map coordinates in messages
        public ICatalog Catalog;
        public bool ForceRelayout;       // regenerate zones from Rooms even if Zones exist
    }

    public sealed class PlacedItem
    {
        public string Def, Stuff;
        public int X, Z, W, H, ZoneId = -1;
        public int Rot = -1;             // -1 = not decided; the compiler derives it from Face and the def
        public char Face = 's';          // direction its front / working side points
        public bool Explicit;
    }

    public sealed class PlacedDoor
    {
        public List<int[]> Cells = new List<int[]>();
        public string Type = "door", Def, Stuff;
        public char Axis = 'h';          // 'h' = lies in a horizontal wall, 'v' = in a vertical wall
        public int Dx, Dz;               // direction inside -> outside (exterior) or zoneA -> zoneB
        public int ZoneA = -1, ZoneB = -1;
        public bool Ext;
    }

    public sealed class Output
    {
        public int W, H;
        public byte[] T;                 // cell kinds, see Cell
        public short[] ZoneOf;           // closed/yard zone owning the cell, -1 none
        public short[] PathOwner;        // 1 + zone index for hand-drawn paths, 0 = automatic path
        public List<Zone> Zones = new List<Zone>();
        public List<PlacedItem> Items = new List<PlacedItem>();
        public List<PlacedDoor> Doors = new List<PlacedDoor>();
        public Dictionary<int, ExWall> ExWalls = new Dictionary<int, ExWall>();
        public Dictionary<int, string> ExFloors = new Dictionary<int, string>();
        public List<string> Warnings = new List<string>();
        public int Unreach, Attempts = 1;
        public string LayoutNote;
        /// <summary>Problems caused by the real terrain (rock, water, fog, poor soil...), already phrased in map coordinates.</summary>
        public List<string> TerrainWarnings = new List<string>();
    }

    public static class Cell { public const byte Out = 0, Wall = 1, Floor = 2, Door = 3, Yard = 4, Path = 5; }

    /// <summary>Live terrain classes read from the map (see DesignTerrain in the game adapter).</summary>
    public static class Terr
    {
        public const byte Ok = 0, Rock = 1, DeepWater = 2, ShallowWater = 3, Marsh = 4, Fog = 5, Other = 6, Existing = 7;
        /// <summary>Nothing can be built here at all.</summary>
        public static bool Hard(byte c) => c == Rock || c == DeepWater || c == Fog || c == Other || c == Existing;
        /// <summary>Pawns can wade through, but walls cannot stand here.</summary>
        public static bool Soft(byte c) => c == ShallowWater || c == Marsh;
        public static string Name(byte c)
        {
            switch (c)
            {
                case Rock: return "rock";
                case DeepWater: return "deep water";
                case ShallowWater: return "shallow water";
                case Marsh: return "marsh";
                case Fog: return "unexplored (fog)";
                case Existing: return "an existing building";
                case Other: return "unbuildable ground";
                default: return "open ground";
            }
        }
    }
    public static class DoorKind { public static readonly string[] Names = { "door", "arch", "gate", "wide" }; }

    // ---------------------------------------------------------------------------------------------- rule language

    public sealed class RelSpec { public string Kind, Side = "any"; public string[] Defs; public int Dist = 2; }

    public sealed class Rule
    {
        public List<KeyValuePair<string, double>> Defs = new List<KeyValuePair<string, double>>();
        public string Anchor = "center", Side = "any", Pos = "mid", Rot = "auto", Mirror, Quad, Stuff;
        public int NKind;                // 0 = number, 1 = each, 2 = all
        public int NLo = 1, NHi = 1;
        public bool NSet, GapSet;
        public double Chance = 1, Density;
        public int Gap = 1, Jitter, MinWall, MaxWall = 99, MinArea, MaxArea, MinW, MinH;
        public int[][] Off = { new[] { 0, 0 }, new[] { 0, 0 } };
        public int[] Grid;
        public double[] Ring, Xr, Yr;
        public int[] At;                 // absolute cell (design coords) for anchor "pos:x,z"
        public RelSpec Rel;
        public List<KeyValuePair<string[], int>> Away = new List<KeyValuePair<string[], int>>();
        public string Raw;
    }

    public sealed class DoorSpec
    {
        public string Kind = "ext", Target, Side = "auto", Type = "door", Pos = "mid", Toward, Away;
        public int Width = 1, N = 1;
    }

    public static class RuleParser
    {
        static readonly Regex Size = new Regex(@"^(\d+)(?:\.\.(\d+))?x(\d+)(?:\.\.(\d+))?$");
        static readonly Regex RelRx = new Regex(@"^(at|around|beside|near|away):([\w|]+)(?:[.:](\w+))?$");

        static int[] Rg(string a, string b) { int lo = int.Parse(a); return new[] { lo, b == null || b == "" ? lo : int.Parse(b) }; }

        public static List<Rule> Parse(string text, List<string> warn, string zname)
        {
            var outl = new List<Rule>();
            if (string.IsNullOrWhiteSpace(text)) return outl;
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l[0] == '#') continue;
                string[] t = Regex.Split(l, @"\s+");
                var r = new Rule { Raw = l };
                foreach (string x in t[0].Split('|'))
                {
                    string[] p = x.Split('*');
                    double w = 1;
                    if (p.Length > 1) double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out w);
                    r.Defs.Add(new KeyValuePair<string, double>(p[0], w));
                }
                for (int i = 1; i < t.Length; i++)
                {
                    string s = t[i];
                    // quad:ne and friends: accept a colon for the key=value modifiers too (Spiritfold #5).
                    { var cm = Regex.Match(s, @"^(quad|rot|mirror|jitter|chance|density|gap|minwall|maxwall|minarea|maxarea|minw|minh|stuff|dist|xr|yr):(.+)$"); if (cm.Success) s = cm.Groups[1].Value + "=" + cm.Groups[2].Value; }
                    Match m;
                    if (Size.IsMatch(s)) { /* sizes come from the def itself; accepted and ignored for compatibility */ }
                    else if (s == "center") r.Anchor = "center";
                    else if (s == "random") r.Anchor = "random";
                    else if (s == "edge") { r.Anchor = "wall"; r.Side = "any"; }
                    else if (s == "notwall") r.MinWall = 1;
                    else if (s == "n=each") { r.NKind = 1; r.NSet = true; }
                    else if (s == "n=all") { r.NKind = 2; r.NSet = true; }
                    else if ((m = Regex.Match(s, @"^n=(\d+)(?:\.\.(\d+))?$")).Success) { r.NKind = 0; r.NLo = int.Parse(m.Groups[1].Value); r.NHi = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : r.NLo; r.NSet = true; }
                    else if ((m = Regex.Match(s, @"^(wall|corner):(\w+)$")).Success) { r.Anchor = m.Groups[1].Value; r.Side = Norm(m.Groups[2].Value); }
                    else if ((m = Regex.Match(s, @"^grid:(\d+),(\d+)$")).Success) { r.Anchor = "grid"; r.Grid = new[] { Math.Max(1, int.Parse(m.Groups[1].Value)), Math.Max(1, int.Parse(m.Groups[2].Value)) }; }
                    else if ((m = Regex.Match(s, @"^ring:(\d+)(?:\.\.(\d+))?$")).Success) { r.Anchor = "ring"; double a = int.Parse(m.Groups[1].Value); r.Ring = new[] { a, (m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a) + 0.99 }; }
                    else if ((m = Regex.Match(s, @"^pos:(-?\d+),(-?\d+)$")).Success) { r.Anchor = "at"; r.At = new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value) }; }
                    else if ((m = Regex.Match(s, @"^offset:(-?\d+)(?:\.\.(-?\d+))?,(-?\d+)(?:\.\.(-?\d+))?$")).Success)
                        r.Off = new[] { Rg(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null), Rg(m.Groups[3].Value, m.Groups[4].Success ? m.Groups[4].Value : null) };
                    else if ((m = Regex.Match(s, @"^jitter=(\d+)$")).Success) r.Jitter = int.Parse(m.Groups[1].Value);
                    else if ((m = Regex.Match(s, @"^chance=([\d.]+)$")).Success) r.Chance = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    else if ((m = Regex.Match(s, @"^density=([\d.]+)$")).Success) r.Density = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    else if ((m = Regex.Match(s, @"^gap=(\d+)$")).Success) { r.Gap = int.Parse(m.Groups[1].Value); r.GapSet = true; }
                    else if ((m = Regex.Match(s, @"^pos=(\w+)$")).Success) r.Pos = m.Groups[1].Value;
                    else if ((m = Regex.Match(s, @"^rot=(\w+)$")).Success) r.Rot = m.Groups[1].Value;
                    else if ((m = Regex.Match(s, @"^mirror=(x|y|z|xy)$")).Success) r.Mirror = m.Groups[1].Value;
                    else if ((m = Regex.Match(s, @"^quad=(\w+)$")).Success) r.Quad = m.Groups[1].Value;
                    else if ((m = Regex.Match(s, @"^xr=(\d+)\.\.(\d+)$")).Success) r.Xr = new[] { int.Parse(m.Groups[1].Value) / 100.0, int.Parse(m.Groups[2].Value) / 100.0 };
                    else if ((m = Regex.Match(s, @"^yr=(\d+)\.\.(\d+)$")).Success) r.Yr = new[] { int.Parse(m.Groups[1].Value) / 100.0, int.Parse(m.Groups[2].Value) / 100.0 };
                    else if ((m = Regex.Match(s, @"^minwall=(\d+)$")).Success) r.MinWall = int.Parse(m.Groups[1].Value);
                    else if ((m = Regex.Match(s, @"^maxwall=(\d+)$")).Success) r.MaxWall = int.Parse(m.Groups[1].Value);
                    else if ((m = Regex.Match(s, @"^(minarea|maxarea|minw|minh)=(\d+)$")).Success)
                    {
                        int v = int.Parse(m.Groups[2].Value);
                        switch (m.Groups[1].Value) { case "minarea": r.MinArea = v; break; case "maxarea": r.MaxArea = v; break; case "minw": r.MinW = v; break; default: r.MinH = v; break; }
                    }
                    else if ((m = Regex.Match(s, @"^stuff=([\w]+)$")).Success) r.Stuff = m.Groups[1].Value;
                    else if ((m = Regex.Match(s, @"^dist=(\d+)$")).Success) { pendingDist = int.Parse(m.Groups[1].Value); if (r.Rel != null) r.Rel.Dist = pendingDist; }
                    else if ((m = RelRx.Match(s)).Success)
                    {
                        string[] defs = m.Groups[2].Value.Split('|');
                        if (m.Groups[1].Value == "away")
                        {
                            int n = 2; if (m.Groups[3].Success) int.TryParse(m.Groups[3].Value, out n); if (n <= 0) n = 2;
                            r.Away.Add(new KeyValuePair<string[], int>(defs, n));
                        }
                        else { r.Rel = new RelSpec { Kind = m.Groups[1].Value, Defs = defs, Side = (m.Groups[3].Success ? m.Groups[3].Value : "any").ToLowerInvariant() }; r.Anchor = "rel"; }
                    }
                    else warn.Add(zname + ": unknown token \"" + s + "\" in \"" + l + "\"");
                }
                if (r.Anchor == "grid" && !r.NSet) r.NKind = 2;
                if (r.Rel != null) { if (pendingDist > 0) r.Rel.Dist = pendingDist; if (!r.GapSet) r.Gap = 0; }
                pendingDist = 0;
                outl.Add(r);
            }
            return outl;
        }

        [ThreadStatic] static int pendingDist;

        /// <summary>left/right/top/bottom and compass words → l/r/t/b style words the engine uses.</summary>
        public static string Norm(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "west": return "left";
                case "east": return "right";
                case "north": return "top";
                case "south": return "bottom";
                default: return (s ?? "").ToLowerInvariant();
            }
        }

        public static List<DoorSpec> ParseDoors(string text, List<string> warn, string zname)
        {
            var outl = new List<DoorSpec>();
            if (string.IsNullOrWhiteSpace(text)) return outl;
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l[0] == '#') continue;
                string[] t = Regex.Split(l, @"\s+");
                string kind = t[0];
                if (kind != "ext" && kind != "link" && kind != "nolink") { warn.Add(zname + ": unknown door rule \"" + l + "\""); continue; }
                var d = new DoorSpec { Kind = kind };
                for (int i = 1; i < t.Length; i++)
                {
                    string s = t[i];
                    var m = Regex.Match(s, @"^(\w+)=([\w#|]+)$");
                    if (!m.Success) { if (kind != "ext" && i == 1) d.Target = s; else warn.Add(zname + ": unknown door token \"" + s + "\""); continue; }
                    string k = m.Groups[1].Value, v = m.Groups[2].Value;
                    switch (k)
                    {
                        case "width": d.Width = Math.Max(1, int.Parse(v)); break;
                        case "n": d.N = Math.Max(1, int.Parse(v)); break;
                        case "side": d.Side = Norm(v); break;
                        case "type": d.Type = v.ToLowerInvariant(); break;
                        case "pos": d.Pos = v; break;
                        case "toward": d.Toward = v; break;
                        case "away": d.Away = v; break;
                        default: warn.Add(zname + ": unknown door token \"" + s + "\""); break;
                    }
                }
                if (Array.IndexOf(DoorKind.Names, d.Type) < 0) { warn.Add(zname + ": unknown door type \"" + d.Type + "\" (use door, arch, gate or wide)"); d.Type = "door"; }
                if (kind != "ext" && d.Target == null) d.Target = "all";
                outl.Add(d);
            }
            return outl;
        }
    }
}
