using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Build order waves (0.13.4). The whole base is still placed in one go, but blueprints in later groups are held
    /// forbidden until every blueprint of the earlier groups is built, so one builder finishes the beds and the stove
    /// before laying 400 floor tiles (Maw day 4: no stove yet, all floors done). The player's equivalent is forbidding
    /// and unforbidding blueprints by hand; the bridge only unforbids what it forbade itself.
    /// </summary>
    public static partial class Tools
    {
        static List<string> buildOrder;                       // groups, in order; "*" = everything not named
        static readonly HashSet<int> heldByOrder = new HashSet<int>();
        static Game buildOrderGame;
        static int buildOrderLastTick = -1;

        static IEnumerable<Tool> BuildOrderTools()
        {
            yield return new Tool
            {
                Name = "build_order",
                Description = "Build in waves without placing in waves: action=set order='beds,kitchen,prison,walls,*,floors' holds every later group's blueprints " +
                              "forbidden until all blueprints of the earlier groups are built, then releases the next group by itself. Groups: beds, walls (walls and doors), " +
                              "doors, floors, kitchen (stoves, butcher tables), prison (prisoner beds), workbenches, power, light, furniture, storage, or any part of a defName/label; " +
                              "'*' = everything not named (default: last). action=show for the current wave, action=clear to release everything. Lasts until cleared or the game is reloaded.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "set", "show", "clear"),
                    Schema.Str("order", "Comma list of groups, first built first (set)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    switch (a.ReqStr("action"))
                    {
                        case "set":
                        {
                            var groups = a.ReqStr("order").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).ToList();
                            if (groups.Count < 2) throw new ToolException("Give at least two groups, e.g. order=beds,kitchen,walls,*,floors");
                            if (!groups.Contains("*")) groups.Add("*");
                            buildOrder = groups;
                            buildOrderGame = Current.Game;
                            BuildOrderTick(force: true);
                            return BuildOrderStatus(map);
                        }
                        case "clear":
                        {
                            int n = ReleaseHeld(map, -1);
                            buildOrder = null;
                            return "Build order cleared; released " + n + " held blueprint(s).";
                        }
                        default: return BuildOrderStatus(map);
                    }
                }
            };
        }

        static int GroupOf(Thing bp)
        {
            BuildableDef d = bp.def.entityDefToBuild;
            ThingDef td = d as ThingDef;
            int star = buildOrder.IndexOf("*");
            for (int i = 0; i < buildOrder.Count; i++)
            {
                string g = buildOrder[i];
                if (g == "*") continue;
                bool hit;
                switch (g)
                {
                    case "beds": case "bed": hit = td != null && td.IsBed; break;
                    case "walls": case "wall": hit = td != null && (Builder.IsWallLike(td) || td.IsDoor); break;
                    case "doors": case "door": hit = td != null && td.IsDoor; break;
                    case "floors": case "floor": hit = d is TerrainDef; break;
                    case "kitchen": hit = td != null && td.IsWorkTable && td.AllRecipes.Any(r => r.products != null && r.products.Any(p => p.thingDef != null && p.thingDef.IsIngestible) || r.defName.IndexOf("Butcher", StringComparison.OrdinalIgnoreCase) >= 0); break;
                    case "prison": hit = td != null && td.IsBed && bp.GetRoom() != null && bp.GetRoom().IsPrisonCell; break;
                    case "workbenches": case "benches": hit = td != null && td.IsWorkTable; break;
                    case "power": hit = td != null && (td.HasComp(typeof(CompPowerPlant)) || td.HasComp(typeof(CompPowerBattery)) || td.EverTransmitsPower && td.building != null && td.building.isPowerConduit); break;
                    case "light": case "lights": hit = td != null && td.HasComp(typeof(CompGlower)); break;
                    case "storage": hit = td != null && td.building != null && td.building.fixedStorageSettings != null; break;
                    case "furniture": hit = td != null && !Builder.IsWallLike(td) && !td.IsDoor && td.building != null; break;
                    default: hit = d.defName.IndexOf(g, StringComparison.OrdinalIgnoreCase) >= 0 || (d.label ?? "").IndexOf(g, StringComparison.OrdinalIgnoreCase) >= 0; break;
                }
                if (hit) return i;
            }
            return star;
        }

        static List<Thing> PlayerBlueprints(Map map) =>
            map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
               .Where(t => t.Faction == Faction.OfPlayer).Distinct().ToList();

        static int ReleaseHeld(Map map, int upToGroup)
        {
            int n = 0;
            foreach (Thing t in PlayerBlueprints(map))
            {
                if (!heldByOrder.Contains(t.thingIDNumber)) continue;
                if (upToGroup >= 0 && buildOrder != null && GroupOf(t) > upToGroup) continue;
                t.SetForbidden(false, warnOnFail: false);
                heldByOrder.Remove(t.thingIDNumber);
                n++;
            }
            if (upToGroup < 0) heldByOrder.Clear();
            return n;
        }

        /// <summary>Called from EventLog.Poll: about every 250 ticks, release the next wave when the current one is done.</summary>
        public static void BuildOrderTick(bool force = false)
        {
            if (buildOrder == null) return;
            if (buildOrderGame != Current.Game) { buildOrder = null; heldByOrder.Clear(); return; }
            Map map = Find.CurrentMap;
            if (map == null) return;
            int now = Find.TickManager.TicksGame;
            if (!force && buildOrderLastTick >= 0 && now - buildOrderLastTick < 250 && now >= buildOrderLastTick) return;
            buildOrderLastTick = now;
            var bps = PlayerBlueprints(map);
            if (bps.Count == 0) { buildOrder = null; heldByOrder.Clear(); EventLog.AddCustom("BuildOrder", "Build order finished", "Every blueprint is built."); return; }
            int active = bps.Min(GroupOf);
            foreach (Thing t in bps)
            {
                int g = GroupOf(t);
                if (g > active)
                {
                    if (!t.IsForbidden(Faction.OfPlayer)) { t.SetForbidden(true, warnOnFail: false); heldByOrder.Add(t.thingIDNumber); }
                }
                else if (heldByOrder.Contains(t.thingIDNumber)) { t.SetForbidden(false, warnOnFail: false); heldByOrder.Remove(t.thingIDNumber); }
            }
        }

        static object BuildOrderStatus(Map map)
        {
            if (buildOrder == null) return "No build order set (build_order action=set order=...).";
            var bps = PlayerBlueprints(map);
            var counts = buildOrder.Select((g, i) => g + ": " + bps.Count(t => GroupOf(t) == i)).ToList();
            int active = bps.Count == 0 ? -1 : bps.Min(GroupOf);
            return new Dictionary<string, object>
            {
                { "order", buildOrder }, { "remaining_per_group", counts },
                { "building_now", active >= 0 ? buildOrder[active] : "nothing left" },
                { "held_forbidden", heldByOrder.Count }
            };
        }
    }
}
