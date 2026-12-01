using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge.Design
{
    /// <summary>Compares a design's desired plan with what really exists on the map, so built structures can be altered safely.</summary>
    public sealed class DiffResult
    {
        public int Same, FloorsSame;
        public List<PlanItem> Add = new List<PlanItem>();
        public List<KeyValuePair<PlanItem, Thing>> Change = new List<KeyValuePair<PlanItem, Thing>>();
        public List<KeyValuePair<PlanItem, List<Thing>>> Conflict = new List<KeyValuePair<PlanItem, List<Thing>>>();
        public List<Thing> Extra = new List<Thing>();
        public List<KeyValuePair<IntVec3, string>> FloorAdd = new List<KeyValuePair<IntVec3, string>>();
    }

    public static class DesignDiff
    {
        sealed class Ex { public Thing T; public ThingDef Def; public string Stuff; public Rot4 Rot; public IntVec3 Pos; public CellRect Rect; public bool Built; }

        static IEnumerable<Ex> ExistingIn(Map map, CellRect area)
        {
            var seen = new HashSet<Thing>();
            foreach (IntVec3 c in area)
            {
                if (!c.InBounds(map)) continue;
                foreach (Thing t in c.GetThingList(map))
                {
                    if (!seen.Add(t)) continue;
                    ThingDef td = null; string stuff = null; bool built = false;
                    if (t is Blueprint_Build bp && bp.def.entityDefToBuild is ThingDef bd) { td = bd; stuff = bp.stuffToUse?.defName; }
                    else if (t is Frame fr && fr.def.entityDefToBuild is ThingDef fd) { td = fd; stuff = fr.Stuff?.defName; }
                    else if (t.def.category == ThingCategory.Building && t.Faction == Faction.OfPlayer && !(t is Blueprint) && !(t is Frame)) { td = t.def; stuff = t.Stuff?.defName; built = true; }
                    if (td == null) continue;
                    yield return new Ex { T = t, Def = td, Stuff = stuff, Rot = t.Rotation, Pos = t.Position, Rect = GenAdj.OccupiedRect(t.Position, t.Rotation, td.size), Built = built };
                }
            }
        }

        /// <summary>Rotation only matters for things that look or work differently turned: not walls, doors or plain 1x1 pieces.</summary>
        static bool RotMatters(ThingDef td) => td.rotatable && !td.IsDoor && !Builder.IsWallLike(td) && (td.size.x * td.size.z > 1 || td.hasInteractionCell || (td.building != null && td.building.isSittable) || td.IsBed);

        public static DiffResult Compute(Map map, Plan desired, CellRect area)
        {
            var r = new DiffResult(); var existing = ExistingIn(map, area).ToList(); var accounted = new HashSet<Thing>();
            foreach (PlanItem p in desired.things.Values)
            {
                ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(p.def); if (td == null) { r.Add.Add(p); continue; }
                var rect = GenAdj.OccupiedRect(new IntVec3(p.x, 0, p.z), Builder.ParseRot(p.rot), td.size);
                var over = existing.Where(e => e.Rect.Overlaps(rect)).ToList();
                if (over.Count == 0) { r.Add.Add(p); continue; }
                Ex same = over.FirstOrDefault(e => e.Def == td && e.Pos.x == p.x && e.Pos.z == p.z && (!RotMatters(td) || e.Rot.AsInt == ((p.rot % 4) + 4) % 4) && string.Equals(e.Stuff ?? "", p.stuff ?? "", StringComparison.OrdinalIgnoreCase));
                if (same != null) { r.Same++; foreach (Ex e in over) accounted.Add(e.T); continue; }
                Ex near = over.FirstOrDefault(e => e.Def == td && e.Pos.x == p.x && e.Pos.z == p.z);
                if (near != null) { r.Change.Add(new KeyValuePair<PlanItem, Thing>(p, near.T)); foreach (Ex e in over) accounted.Add(e.T); continue; }
                r.Conflict.Add(new KeyValuePair<PlanItem, List<Thing>>(p, over.Select(e => e.T).ToList())); foreach (Ex e in over) accounted.Add(e.T);
            }
            foreach (Ex e in existing) if (!accounted.Contains(e.T)) r.Extra.Add(e.T);

            foreach (var kv in desired.floors)
            {
                IntVec3 c = Shapes.FromKey(kv.Key); if (!c.InBounds(map)) continue;
                TerrainDef want = DefDatabase<TerrainDef>.GetNamedSilentFail(kv.Value);
                if (want == null) { r.FloorAdd.Add(new KeyValuePair<IntVec3, string>(c, kv.Value)); continue; }
                bool planned = c.GetThingList(map).Any(t => t is Blueprint_Build b && b.def.entityDefToBuild == want || t is Frame f && f.def.entityDefToBuild == want);
                if (c.GetTerrain(map) == want || planned) r.FloorsSame++; else r.FloorAdd.Add(new KeyValuePair<IntVec3, string>(c, kv.Value));
            }
            return r;
        }

        /// <summary>The building a thing is or will become (a blueprint or frame reports what it will build).</summary>
        static string EntityName(Thing t) => t is Blueprint_Build bp ? (bp.def.entityDefToBuild?.defName ?? t.def.defName) : t is Frame fr ? (fr.def.entityDefToBuild?.defName ?? t.def.defName) : t.def.defName;
        static string StuffOf(Thing t) => t is Blueprint_Build bp ? bp.stuffToUse?.defName : t is Frame fr ? fr.Stuff?.defName : t.Stuff?.defName;

        public static Dictionary<string, object> Summarize(DiffResult d, int listMax = 12)
        {
            Func<Thing, string> nm = t => EntityName(t) + (t is Blueprint ? " (blueprint)" : t is Frame ? " (frame)" : "") + " at " + t.Position.x + "," + t.Position.z;
            var res = new Dictionary<string, object>
            {
                { "unchanged", d.Same }, { "to_build", d.Add.Count }, { "to_change", d.Change.Count }, { "conflicts", d.Conflict.Count }, { "extra_on_map", d.Extra.Count },
                { "floors_unchanged", d.FloorsSame }, { "floors_to_lay", d.FloorAdd.Count }
            };
            if (d.Add.Count > 0) res["build_sample"] = d.Add.GroupBy(p => p.def).Select(g => g.Count() + "x " + g.Key).Take(listMax).ToList();
            if (d.Change.Count > 0) res["change_sample"] = d.Change.Take(listMax).Select(kv => EntityName(kv.Value) + " at " + kv.Value.Position.x + "," + kv.Value.Position.z + ": " + (StuffOf(kv.Value) ?? "-") + " -> " + (kv.Key.stuff ?? "-") + (kv.Value is Blueprint || kv.Value is Frame ? " (blueprint)" : "")).ToList();
            if (d.Conflict.Count > 0) res["conflict_sample"] = d.Conflict.Take(listMax).Select(kv => kv.Key.def + " at " + kv.Key.x + "," + kv.Key.z + " overlaps " + string.Join(", ", kv.Value.Select(nm))).ToList();
            if (d.Extra.Count > 0) res["extra_sample"] = d.Extra.GroupBy(t => EntityName(t)).Select(g => g.Count() + "x " + g.Key).Take(listMax).ToList();
            return res;
        }

        /// <summary>A bench/recharger refused because a tree, stump or chunk stands on its interaction cell: order that blocker away
        /// (chop/cut the plant, haul the item) as the player would, and say what was ordered. Mechanitor run: the recharger, gestator
        /// and butcher table were each dropped for days by an oak, its stump and a marble chunk.</summary>
        public static string ClearInteractionCell(Map map, ThingDef td, IntVec3 center, Rot4 rot)
        {
            try
            {
                if (!td.hasInteractionCell) return null;
                IntVec3 ic = ThingUtility.InteractionCellWhenAt(td, center, rot, map);
                if (!ic.InBounds(map)) return null;
                var did = new List<string>();
                foreach (Thing t in ic.GetThingList(map).ToList())
                {
                    if (t is Plant pl)
                    {
                        bool tree = pl.def.plant != null && (pl.def.plant.IsTree || pl.def.defName.IndexOf("Stump", StringComparison.OrdinalIgnoreCase) >= 0);
                        DesignationDef dd = tree ? DesignationDefOf.HarvestPlant : DesignationDefOf.CutPlant;
                        if (map.designationManager.DesignationOn(t, dd) == null) map.designationManager.AddDesignation(new Designation(t, dd));
                        did.Add((tree ? "chop " : "cut ") + Tools.Clean(t.LabelShort));
                    }
                    else if (t.def.category == ThingCategory.Item && t.def.EverHaulable)
                    {
                        if (map.designationManager.DesignationOn(t, DesignationDefOf.Haul) == null) map.designationManager.AddDesignation(new Designation(t, DesignationDefOf.Haul));
                        did.Add("haul " + Tools.Clean(t.LabelShort));
                    }
                }
                return did.Count > 0 ? string.Join(", ", did) + " at " + ic.x + "," + ic.z : null;
            }
            catch { return null; }
        }

        public static Dictionary<string, object> Apply(Map map, DiffResult d, bool replaceChanges, bool replaceConflicts, bool removeExtra, bool force, bool instant = false)
        {
            int placed = 0, floorsLaid = 0, removed = 0, cancelled = 0; var failures = new List<string>(); var pending = new List<string>();
            Func<PlanItem, bool> place = p =>
            {
                try
                {
                    BuildableDef def = Builder.ResolveBuildable(p.def); ThingDef stuff = Builder.ResolveStuff(def, p.stuff);
                    if (Builder.TryPlace(map, def, new IntVec3(p.x, 0, p.z), Builder.ParseRot(p.rot), stuff, QualityCategory.Normal, instant, instant && replaceChanges, out string f, force)) { placed++; return true; }
                    string cleared = null;
                    if (f != null && f.IndexOf("Interaction spot", StringComparison.OrdinalIgnoreCase) >= 0 && def is ThingDef tdi)
                        cleared = ClearInteractionCell(map, tdi, new IntVec3(p.x, 0, p.z), Builder.ParseRot(p.rot));
                    failures.Add(p.def + " @" + p.x + "," + p.z + ": " + f + (cleared != null ? " -> " + cleared : ""));
                    if (cleared != null) pending.Add(p.def + " @" + p.x + "," + p.z + " (its work spot is being cleared: " + cleared + "; run design_apply again afterwards)");
                }
                catch (ToolException e) { failures.Add(p.def + " @" + p.x + "," + p.z + ": " + e.Message); }
                return false;
            };
            foreach (PlanItem p in d.Add) place(p);
            foreach (var kv in d.FloorAdd)
            {
                try
                {
                    BuildableDef def = Builder.ResolveBuildable(kv.Value);
                    if (Builder.TryPlace(map, def, kv.Key, Rot4.North, null, QualityCategory.Normal, instant, false, out string f, force)) floorsLaid++; else failures.Add(kv.Value + " floor @" + kv.Key.x + "," + kv.Key.z + ": " + f);
                }
                catch (ToolException e) { failures.Add(kv.Value + " floor @" + kv.Key.x + "," + kv.Key.z + ": " + e.Message); }
            }
            Action<Thing> dismantle = t =>
            {
                if (t is Blueprint || t is Frame) { t.Destroy(DestroyMode.Cancel); cancelled++; return; }
                var des = new Designator_Deconstruct();
                if (des.CanDesignateThing(t).Accepted) { map.designationManager.AddDesignation(new Designation(t, DesignationDefOf.Deconstruct)); removed++; }
                else failures.Add("cannot deconstruct " + t.def.defName + " at " + t.Position.x + "," + t.Position.z);
            };
            if (d.Change.Count > 0)
            {
                if (replaceChanges)
                    foreach (var kv in d.Change)
                    {
                        Thing old = kv.Value;
                        if (old is Blueprint || old is Frame) { old.Destroy(DestroyMode.Cancel); cancelled++; }   // the game will not replace a blueprint that differs only in material
                        if (!place(kv.Key)) pending.Add(kv.Key.def + " @" + kv.Key.x + "," + kv.Key.z + " (change refused; remove the old one first)");
                    }
                else pending.Add(d.Change.Count + " change(s) not applied (pass replace_changes=true)");
            }
            if (d.Conflict.Count > 0)
            {
                if (replaceConflicts)
                {
                    foreach (var kv in d.Conflict) { foreach (Thing t in kv.Value) dismantle(t); pending.Add(kv.Key.def + " @" + kv.Key.x + "," + kv.Key.z + " (after the old thing is removed)"); }
                }
                else pending.Add(d.Conflict.Count + " conflict(s) not applied (pass replace_conflicts=true to deconstruct what is in the way)");
            }
            if (removeExtra) foreach (Thing t in d.Extra) dismantle(t);
            var res = new Dictionary<string, object> { { "blueprints_placed", placed }, { "floors_queued", floorsLaid }, { "deconstruct_designated", removed }, { "blueprints_cancelled", cancelled }, { "failed", failures.Count } };
            if (failures.Count > 0) res["failures"] = failures.Take(25).ToList();
            if (pending.Count > 0) { res["pending"] = pending.Take(25).ToList(); res["pending_note"] = "Deconstruction takes colonist time. Run design_apply again once it finishes to place what was waiting."; }
            return res;
        }
    }
}
