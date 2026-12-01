using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    public class Tool
    {
        public string Name;
        public string Description;
        public Dictionary<string, object> InputSchema;
        public Func<Args, object> Handler;
        public bool RunsOnMainThread = true;
        /// <summary>Whole tool needs debug mode (see Policy).</summary>
        public bool DevOnly;
        /// <summary>Needs debug mode AND the mod setting "Allow settings and log tools" (off by default).</summary>
        public bool AdminOnly;

        public Dictionary<string, object> Describe() => new Dictionary<string, object>
        {
            { "name", Name }, { "description", (AdminOnly ? "[DEBUG MODE + 'Allow settings and log tools' CONFIG ONLY] " : DevOnly ? "[DEBUG MODE ONLY] " : "") + Description }, { "inputSchema", InputSchema }
        };
    }

    /// <summary>JSON-schema builder: Schema.Of(P.Int("x", "cell x", true), ...)</summary>
    public static class Schema
    {
        public static Dictionary<string, object> Of(params Dictionary<string, object>[] props)
        {
            var properties = new Dictionary<string, object>();
            var required = new List<object>();
            foreach (var p in props)
            {
                string name = (string)p["__name"];
                bool req = (bool)p["__req"];
                p.Remove("__name");
                p.Remove("__req");
                properties[name] = p;
                if (req) required.Add(name);
            }
            var s = new Dictionary<string, object> { { "type", "object" }, { "properties", properties } };
            if (required.Count > 0) s["required"] = required;
            return s;
        }

        static Dictionary<string, object> Prop(string name, string type, string desc, bool req) =>
            new Dictionary<string, object> { { "__name", name }, { "__req", req }, { "type", type }, { "description", desc } };

        public static Dictionary<string, object> Str(string n, string d, bool req = false) => Prop(n, "string", d, req);
        public static Dictionary<string, object> Int(string n, string d, bool req = false) => Prop(n, "integer", d, req);
        public static Dictionary<string, object> Num(string n, string d, bool req = false) => Prop(n, "number", d, req);
        public static Dictionary<string, object> Bool(string n, string d, bool req = false) => Prop(n, "boolean", d, req);
        public static Dictionary<string, object> Arr(string n, string d, bool req = false) => Prop(n, "array", d, req);
        public static Dictionary<string, object> Obj(string n, string d, bool req = false) => Prop(n, "object", d, req);

        public static Dictionary<string, object> Enum(string n, string d, bool req, params string[] values)
        {
            var p = Prop(n, "string", d, req);
            p["enum"] = values.Cast<object>().ToList();
            return p;
        }
    }

    public static class Util
    {
        public static Map Map()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null)
                throw new ToolException("No colony map is loaded. Start or load a game first (get_game_state shows where the game is).");
            return Find.CurrentMap;
        }

        /// <summary>Colony mechanoids on the map whose race can do this work type (Biotech: RaceProps.mechEnabledWorkTypes).
        /// A Constructoid builds and a Lifter hauls with no work settings at all, so checks that only look at colonists
        /// reported "nobody has Construction enabled" all through the Mechanitor run.</summary>
        public static List<Pawn> ColonyMechsFor(Map map, WorkTypeDef wt)
        {
            if (map == null || wt == null) return new List<Pawn>();
            return map.mapPawns.AllPawnsSpawned
                .Where(p => p.RaceProps != null && p.RaceProps.IsMechanoid && p.Faction == Faction.OfPlayer && !p.Dead && !p.Downed && p.RaceProps?.mechEnabledWorkTypes != null && p.RaceProps.mechEnabledWorkTypes.Contains(wt))
                .ToList();
        }

        public static string DateString()
        {
            Map map = Find.CurrentMap;
            if (map == null) return null;
            var longLat = Find.WorldGrid.LongLatOf(map.Tile);
            return GenDate.DateFullStringAt(Find.TickManager.TicksAbs, longLat) + ", " + GenLocalDate.HourOfDay(map) + "h";
        }

        public static string Cell(IntVec3 c) => c.x + "," + c.z;

        public static IntVec3 ReadCell(Args a, string xKey = "x", string zKey = "z")
        {
            var c = new IntVec3(a.ReqInt(xKey), 0, a.ReqInt(zKey));
            if (!c.InBounds(Map())) throw new ToolException("Cell " + Cell(c) + " is outside the map (size " + Map().Size.x + "x" + Map().Size.z + ")");
            return c;
        }

        /// <summary>Rectangle from x,z to x2,z2 (inclusive). x2/z2 default to x/z.</summary>
        public static CellRect ReadRect(Args a, int maxCells = 4000)
        {
            int x = a.ReqInt("x"), z = a.ReqInt("z");
            int x2 = a.Int("x2", x), z2 = a.Int("z2", z);
            var rect = CellRect.FromLimits(Math.Min(x, x2), Math.Min(z, z2), Math.Max(x, x2), Math.Max(z, z2)).ClipInsideMap(Map());
            if (rect.Area == 0) throw new ToolException("Rectangle is outside the map");
            if (rect.Area > maxCells) throw new ToolException("Rectangle too large (" + rect.Area + " cells, max " + maxCells + ")");
            return rect;
        }

        public static Pawn FindColonist(string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ToolException("Missing pawn name or id");
            var pawns = PawnsFinder.AllMaps_FreeColonistsSpawned.ToList();
            Pawn p = null;
            if (int.TryParse(key, out int id)) p = pawns.FirstOrDefault(x => x.thingIDNumber == id);
            if (p == null) p = pawns.FirstOrDefault(x => string.Equals(x.LabelShort, key, StringComparison.OrdinalIgnoreCase));
            if (p == null) p = pawns.FirstOrDefault(x => x.Name != null && string.Equals(x.Name.ToStringFull, key, StringComparison.OrdinalIgnoreCase));
            if (p == null) p = pawns.FirstOrDefault(x => x.LabelShort.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0);
            // 0.13.6: first name or nickname ("Zane" for Zane Dolovite, whose short label is "Dolovite").
            if (p == null) p = pawns.FirstOrDefault(x => x.Name is NameTriple nt && (string.Equals(nt.First, key, StringComparison.OrdinalIgnoreCase) || string.Equals(nt.Nick, key, StringComparison.OrdinalIgnoreCase) || string.Equals(nt.Last, key, StringComparison.OrdinalIgnoreCase)));
            if (p == null)
                throw new ToolException("No spawned colonist matches '" + key + "'. Colonists: " + string.Join(", ", pawns.Select(x => x.LabelShort + " (" + x.thingIDNumber + ")")));
            return p;
        }

        /// <summary>Any visible spawned pawn on the current map (colonist, prisoner, guest, hostile, animal) by id or name.</summary>
        public static Pawn FindAnyPawn(Map map, string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ToolException("Missing pawn name or id");
            var pawns = map.mapPawns.AllPawnsSpawned.Where(x => !x.Dead && Policy.CanSee(map, x.Position)).ToList();
            Pawn p = null;
            if (int.TryParse(key, out int id)) p = pawns.FirstOrDefault(x => x.thingIDNumber == id);
            if (p == null) p = pawns.FirstOrDefault(x => string.Equals(x.LabelShort, key, StringComparison.OrdinalIgnoreCase));
            if (p == null) p = pawns.FirstOrDefault(x => x.Name != null && string.Equals(x.Name.ToStringFull, key, StringComparison.OrdinalIgnoreCase));
            if (p == null) p = pawns.FirstOrDefault(x => x.RaceProps.Humanlike && x.LabelShort.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0);
            if (p == null) throw new ToolException("No visible pawn matches '" + key + "' (find_things kind=pawns lists everyone).");
            return p;
        }

        public static Thing FindThingById(Map map, int id)
        {
            Thing t = map.listerThings.AllThings.FirstOrDefault(x => x.thingIDNumber == id);
            if (t == null || (t.Spawned && !Policy.CanSee(map, t.Position))) throw new ToolException("No visible thing with id " + id + " on the current map");
            return t;
        }

        public static T Def<T>(string defName) where T : Def
        {
            T def = DefDatabase<T>.GetNamedSilentFail(defName);
            if (def == null)
            {
                // Be forgiving about case and labels.
                def = DefDatabase<T>.AllDefs.FirstOrDefault(d =>
                    string.Equals(d.defName, defName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.label, defName, StringComparison.OrdinalIgnoreCase));
            }
            if (def == null) throw new ToolException("Unknown " + typeof(T).Name + " '" + defName + "'");
            return def;
        }

        public static float Pct(float f) => (float)Math.Round(f * 100f, 0);
    }
}
