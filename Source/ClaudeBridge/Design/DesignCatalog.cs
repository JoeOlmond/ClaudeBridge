using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge.Design
{
    /// <summary>The engine's view of the game: every size, rotation rule and blocking flag comes from the live def database.</summary>
    public sealed class GameCatalog : ICatalog
    {
        readonly Dictionary<string, DefInfo> cache = new Dictionary<string, DefInfo>(StringComparer.OrdinalIgnoreCase);

        public static ThingDef Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(name);
            if (td == null) td = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.category == ThingCategory.Building && (string.Equals(d.defName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(d.label, name, StringComparison.OrdinalIgnoreCase)));
            return td != null && td.category == ThingCategory.Building ? td : null;
        }

        public DefInfo Info(string def)
        {
            if (cache.TryGetValue(def, out DefInfo di)) return di;
            ThingDef td = Find(def);
            if (td != null)
                di = new DefInfo
                {
                    Name = td.defName, W = Math.Max(1, td.size.x), H = Math.Max(1, td.size.z), Rotatable = td.rotatable,
                    Blocks = td.passability != Traversability.Standable,
                    Seat = td.building != null && td.building.isSittable, Bed = td.IsBed,
                    Interaction = td.hasInteractionCell
                };
            cache[def] = di; return di;
        }

        public IEnumerable<string> Suggest(string def)
        {
            if (string.IsNullOrEmpty(def)) return Enumerable.Empty<string>();
            return DefDatabase<ThingDef>.AllDefs.Where(d => d.category == ThingCategory.Building && d.BuildableByPlayer)
                .Select(d => new { d.defName, score = Score(d.defName, d.label, def) }).Where(x => x.score < 99).OrderBy(x => x.score).Take(4).Select(x => x.defName);
        }

        static int Score(string name, string label, string q)
        {
            if (name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (label != null && label.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)) return 0;
            if (q.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            int d = Lev(name.ToLowerInvariant(), q.ToLowerInvariant());
            return d <= 3 ? d + 1 : 99;
        }

        static int Lev(string a, string b)
        {
            var dp = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) dp[i, 0] = i; for (int j = 0; j <= b.Length; j++) dp[0, j] = j;
            for (int i = 1; i <= a.Length; i++) for (int j = 1; j <= b.Length; j++)
                    dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return dp[a.Length, b.Length];
        }
    }

    /// <summary>Everything the AI can learn about what exists to build with. Roles are derived from def properties, never from names.</summary>
    public static class DesignCatalogQuery
    {
        public static readonly string[] Roles = { "wall", "door", "bed", "seat", "table", "workbench", "light", "storage", "decor", "power_source", "power_user", "temperature", "research", "medical", "security", "misc" };

        public static List<string> RolesOf(ThingDef td)
        {
            var r = new List<string>();
            try
            {
                if (Builder.IsWallLike(td)) r.Add("wall");
                if (td.IsDoor) r.Add("door");
                if (td.IsBed) r.Add("bed");
                if (td.building != null && td.building.isSittable) r.Add("seat");
                if (td.surfaceType == SurfaceType.Eat) r.Add("table");
                if (td.IsWorkTable) r.Add("workbench");
                if (td.GetCompProperties<CompProperties_Glower>() != null) r.Add("light");
                if (typeof(Building_Storage).IsAssignableFrom(td.thingClass) || (td.building != null && td.building.fixedStorageSettings != null)) r.Add("storage");
                var pw = td.GetCompProperties<CompProperties_Power>();
                if (pw != null) r.Add(pw.PowerConsumption < 0 || pw.compClass == typeof(CompPowerPlant) ? "power_source" : "power_user");
                if (typeof(Building_Cooler).IsAssignableFrom(td.thingClass) || typeof(Building_Heater).IsAssignableFrom(td.thingClass)) r.Add("temperature");
                if (typeof(Building_ResearchBench).IsAssignableFrom(td.thingClass)) r.Add("research");
                if (td.IsBed && td.GetStatValueAbstract(StatDefOf.MedicalTendQualityOffset) > 0f) r.Add("medical");
                if (typeof(Building_TurretGun).IsAssignableFrom(td.thingClass) || (td.building != null && td.building.IsTurret)) r.Add("security");
                if (td.GetStatValueAbstract(StatDefOf.Beauty) > 0.5f || td.HasComp(typeof(CompArt))) r.Add("decor");
            }
            catch { }
            if (r.Count == 0) r.Add("misc");
            return r;
        }

        static string Research(BuildableDef d)
        {
            try
            {
                if (d.IsResearchFinished) return "done";
                var need = d.researchPrerequisites?.Where(p => !p.IsFinished).Select(p => p.label).ToList();
                return need != null && need.Count > 0 ? "needs " + string.Join(", ", need) : "locked";
            }
            catch { return "?"; }
        }

        public static Dictionary<string, object> DescribeThing(ThingDef td, bool detail)
        {
            var d = new Dictionary<string, object>
            {
                { "def", td.defName }, { "label", td.label }, { "size", td.size.x + "x" + td.size.z }, { "roles", RolesOf(td) },
                { "rotatable", td.rotatable }, { "blocks_movement", td.passability != Traversability.Standable }, { "research", Research(td) }
            };
            if (td.MadeFromStuff) d["stuff"] = string.Join(", ", td.stuffCategories.Select(c => c.defName));
            var cost = new List<string>();
            try { foreach (ThingDefCountClass c in td.CostList ?? new List<ThingDefCountClass>()) cost.Add(c.thingDef.defName + " " + c.count); if (td.MadeFromStuff && td.costStuffCount > 0) cost.Add("stuff " + td.costStuffCount); } catch { }
            if (cost.Count > 0) d["cost"] = string.Join(", ", cost);
            if (td.hasInteractionCell) d["has_work_side"] = true;
            // Animal beds: which animals fit (a sleeping box is too small for a boomalope; the rescue refusal does not say so).
            if (td.IsBed && td.building != null && !td.building.bed_humanlike) { d["animal_bed"] = true; d["max_body_size"] = td.building.bed_maxBodySize; }
            if (detail)
            {
                try { d["beauty"] = Math.Round(td.GetStatValueAbstract(StatDefOf.Beauty), 1); } catch { }
                try { var pw = td.GetCompProperties<CompProperties_Power>(); if (pw != null) d["power_watts"] = pw.PowerConsumption < 0 ? "+" + (-pw.PowerConsumption) : "-" + pw.PowerConsumption; } catch { }
                try { if (td.IsWorkTable) d["recipes"] = td.AllRecipes.Where(r => r.AvailableNow).Select(r => r.label).Take(12).ToList(); } catch { }
                try { if (td.building != null && td.building.isSittable) d["comfort"] = Math.Round(td.GetStatValueAbstract(StatDefOf.Comfort), 2); } catch { }
                try { d["designation"] = td.designationCategory?.defName; } catch { }
            }
            return d;
        }

        public static IEnumerable<ThingDef> Buildings(bool includeLocked)
        {
            foreach (ThingDef td in DefDatabase<ThingDef>.AllDefs)
            {
                if (td.category != ThingCategory.Building || !td.BuildableByPlayer) continue;
                if (td.IsBlueprint || td.IsFrame) continue;
                if (!includeLocked && !td.IsResearchFinished && !Policy.GodMode) continue;
                yield return td;
            }
        }

        public static Dictionary<string, object> Floors(string query, bool includeLocked, int limit)
        {
            var rows = new List<object>();
            foreach (TerrainDef t in DefDatabase<TerrainDef>.AllDefs.Where(x => x.BuildableByPlayer || x.designationCategory != null).OrderBy(x => x.defName))
            {
                if (!includeLocked && !t.IsResearchFinished && !Policy.GodMode) continue;
                if (!string.IsNullOrEmpty(query) && t.defName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 && (t.label ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var d = new Dictionary<string, object> { { "def", t.defName }, { "label", t.label }, { "research", Research(t) } };
                try { d["beauty"] = Math.Round(t.GetStatValueAbstract(StatDefOf.Beauty), 1); } catch { }
                try { d["cleanliness"] = Math.Round(t.GetStatValueAbstract(StatDefOf.Cleanliness), 1); } catch { }
                try { d["fertility"] = Math.Round(t.fertility, 2); } catch { }
                try { var c = new List<string>(); foreach (ThingDefCountClass x in t.CostList ?? new List<ThingDefCountClass>()) c.Add(x.thingDef.defName + " " + x.count); if (t.costStuffCount > 0) c.Add("stuff " + t.costStuffCount); if (c.Count > 0) d["cost"] = string.Join(", ", c); } catch { }
                rows.Add(d); if (rows.Count >= limit) break;
            }
            return new Dictionary<string, object> { { "floors", rows }, { "note", "Use these defNames for zone floors and theme floors. Floors with a stuff cost take the zone's stuff." } };
        }

        public static Dictionary<string, object> Stuff(Map map, string query)
        {
            var rows = new List<object>();
            foreach (ThingDef s in DefDatabase<ThingDef>.AllDefs.Where(d => d.IsStuff).OrderBy(d => d.defName))
            {
                if (!string.IsNullOrEmpty(query) && s.defName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 && (s.label ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                int stock = 0, onMap = 0;
                try { stock = map.resourceCounter.GetCount(s); onMap = map.listerThings.ThingsOfDef(s).Where(t => t.Spawned).Sum(t => t.stackCount); } catch { }
                rows.Add(new Dictionary<string, object>
                {
                    { "def", s.defName }, { "label", s.label }, { "categories", string.Join(", ", s.stuffProps.categories.Select(c => c.defName)) },
                    { "stockpiled", stock }, { "on_map", onMap }
                });
            }
            return new Dictionary<string, object> { { "stuff", rows }, { "note", "A building lists the stuff categories it accepts (Woody, Metallic, Stony, Fabric, Leathery). Pick a stuff whose category matches and that you actually have." } };
        }

        /// <summary>Default structural defs (walls and doors) found in the game, offered when a theme does not name its own.</summary>
        public static Dictionary<string, object> Structure()
        {
            var walls = Buildings(true).Where(Builder.IsWallLike).Select(d => d.defName).ToList();
            var doors = Buildings(true).Where(d => d.IsDoor).Select(d => d.defName).ToList();
            var fences = Buildings(true).Where(d => d.fillPercent < 0.5f && d.passability == Traversability.Standable && d.defName.IndexOf("Gate", StringComparison.OrdinalIgnoreCase) >= 0).Select(d => d.defName).ToList();
            return new Dictionary<string, object>
            {
                { "wall_defs", walls }, { "door_defs", doors }, { "gate_defs", fences },
                { "note", "Name the ones you want in a theme: {wall:{def,stuff}, door:{def,stuff}, gate:{def,stuff}, furniture_stuff, floors:{default, <room type>: def or [defs]}, path_floor}. Door types 'arch' and 'wide' are open gaps and need no def." }
            };
        }

        public static string DefaultWall() => Buildings(true).Where(Builder.IsWallLike).OrderBy(d => d.defName == "Wall" ? 0 : 1).Select(d => d.defName).FirstOrDefault();
        public static string DefaultDoor() => Buildings(true).Where(d => d.IsDoor).OrderBy(d => d.defName == "Door" ? 0 : 1).Select(d => d.defName).FirstOrDefault();

        public static string BestStuff(ThingDef def, Map map, string preferred)
        {
            if (!def.MadeFromStuff) return null;
            if (!string.IsNullOrEmpty(preferred))
            {
                ThingDef s = DefDatabase<ThingDef>.GetNamedSilentFail(preferred);
                if (s != null && s.IsStuff && def.stuffCategories.Any(c => s.stuffProps.categories.Contains(c))) return s.defName;
            }
            // otherwise the most plentiful valid material the colony owns, else the game's default
            ThingDef best = null; int bestN = -1;
            foreach (ThingDef s in DefDatabase<ThingDef>.AllDefs.Where(d => d.IsStuff && def.stuffCategories.Any(c => d.stuffProps.categories.Contains(c))))
            {
                int n = 0; try { n = map.resourceCounter.GetCount(s); } catch { }
                if (n > bestN) { bestN = n; best = s; }
            }
            ThingDef dflt = GenStuff.DefaultStuffFor(def);
            if (bestN <= 0 && dflt != null) return dflt.defName;
            return (best ?? dflt)?.defName;
        }

        public static object Query(Map map, Args a)
        {
            string kind = a.Str("kind", "buildings").ToLowerInvariant();
            string q = a.Str("query"); string role = (a.Str("role") ?? "").ToLowerInvariant();
            bool locked = a.Bool("include_locked"); int limit = Math.Max(1, Math.Min(200, a.Int("limit", 40))); int offset = Math.Max(0, a.Int("offset", 0));
            if (kind == "floors") return Floors(q, locked, limit);
            if (kind == "stuff") return Stuff(map, q);
            if (kind == "structure") return Structure();
            if (kind == "roles") return new Dictionary<string, object> { { "roles", Roles }, { "note", "role filters derive from def properties: seat=can be sat on, bed=sleeping spot, table=eating surface, workbench=has bills, light=glows, storage=holds items, decor=beauty or art..." } };
            if (kind != "buildings") throw new ToolException("kind must be buildings, floors, stuff, structure or roles");

            var all = Buildings(locked).ToList();
            var rows = new List<Dictionary<string, object>>();
            foreach (ThingDef td in all.OrderBy(t => t.defName))
            {
                var roles = RolesOf(td);
                if (role.Length > 0 && role != "any" && !roles.Contains(role)) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = td.defName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (td.label ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!hit && td.IsWorkTable) { try { hit = td.AllRecipes.Any(r => (r.label ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0); } catch { } }
                    if (!hit) continue;
                }
                rows.Add(DescribeThing(td, a.Bool("detail")));
            }
            return new Dictionary<string, object>
            {
                { "total_matches", rows.Count }, { "showing", Math.Min(limit, Math.Max(0, rows.Count - offset)) + " from offset " + offset },
                { "buildings", rows.Skip(offset).Take(limit).Cast<object>().ToList() },
                { "tip", "Use 'def' values directly in room rules (e.g. \"" + (rows.Count > 0 ? rows[0]["def"] : "Bed") + " wall:left\"). Sizes are real: the engine reads them from the game. Filter with role=, query=, detail=true for beauty/power/recipes." }
            };
        }
    }
}
