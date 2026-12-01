using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Colony problem detection. The same checks back check_colony, get_power's "problems", and the automatic
    /// "NEW WARNINGS" note that McpServer appends to any tool result when a new problem appears (e.g. a conduit line that
    /// is not connected to a generator). Also list_pawns (everyone on the map) and a debug quest giver.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> CheckTools()
        {
            yield return new Tool
            {
                Name = "check_colony",
                Description = "Run every problem check now: power (consumers on a grid with no generator or battery charge, buildings not connected " +
                              "to any grid, conduit lines that connect nothing, generators out of fuel), blueprints that cannot be built (missing materials, " +
                              "no builder), unroofed beds and workbenches, colonists with no bed, loose rock chunks in the home area with no haul order, food under 2 days, " +
                              "nobody able to cook, starving colony animals, growing zones that cannot be sown, perishable food rotting in warm storage, forbidden items on the map, " +
                              "a waiting bestower, plus the game's own high-priority alerts. " +
                              "New problems are also reported automatically after any tool call.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    var w = ColonyWarnings();
                    return new Dictionary<string, object> { { "count", w.Count }, { "warnings", w.Select(x => x.Value).ToList() } };
                }
            };

            yield return new Tool
            {
                Name = "list_pawns",
                Description = "Everyone on the current map, grouped: colonists (quest lodgers marked), prisoners, slaves, guests/visitors (with trader flag and faction), wild people, " +
                              "hostiles, colony animals, wild animals (count). Use the ids with trade_open, give_order, inspect_thing...",
                InputSchema = Schema.Of(Schema.Bool("include_wild", "List wild animals individually (default false)")),
                Handler = a => ListPawns(a.Bool("include_wild"))
            };

            yield return new Tool
            {
                Name = "give_quest",
                DevOnly = true,
                Description = "DEBUG: generate a quest from a QuestScriptDef (as the storyteller would) and offer it, so it can be accepted or declined. " +
                              "Without script, lists the root quest scripts that can run now.",
                InputSchema = Schema.Of(Schema.Str("script", "QuestScriptDef defName"), Schema.Num("points", "Threat points (default: current)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    float pts = a.Has("points") ? a.Float("points") : StorytellerUtility.DefaultThreatPointsNow(map);
                    if (!a.Has("script"))
                        return DefDatabase<QuestScriptDef>.AllDefs.Where(q => q.IsRootAny).Where(q =>
                        {
                            try { return (bool)CallBest(typeof(QuestScriptDef), q, "CanRun", pts, map); } catch { return false; }
                        }).Select(q => q.defName).OrderBy(s => s).ToList();
                    QuestScriptDef def = Util.Def<QuestScriptDef>(a.Str("script"));
                    bool can;
                    try { can = (bool)CallBest(typeof(QuestScriptDef), def, "CanRun", pts, map); } catch { can = true; }
                    if (!can) throw new ToolException(def.defName + " cannot run now (its conditions are not met). Call without script for the list.");
                    var q2 = CallBest(typeof(QuestUtility), null, "GenerateQuestAndMakeAvailable", def, pts) as Quest;
                    if (q2 == null) throw new ToolException("The game did not generate the quest (see get_log).");
                    return DescribeQuest(q2);
                }
            };
        }

        // =================================================================== checks

        /// <summary>Current problems as (stable key, text). Keys let McpServer report only new ones.</summary>
        public static List<KeyValuePair<string, string>> ColonyWarnings()
        {
            var w = new List<KeyValuePair<string, string>>();
            Map map = Find.CurrentMap;
            if (Current.ProgramState != ProgramState.Playing || map == null) return w;
            void Add(string key, string text) => w.Add(new KeyValuePair<string, string>(key, text));

            try { foreach (var p in PowerProblems(map)) Add(p.Key, p.Value); } catch { }

            // Beds and workbenches under the open sky (rain spoils quality, mood penalty).
            try
            {
                bool WallsPending(IntVec3 c)
                {
                    // A room still being built: wall/door blueprints or frames close by.
                    foreach (IntVec3 n in GenRadial.RadialCellsAround(c, 9f, true))
                        if (n.InBounds(map))
                            foreach (Thing t in n.GetThingList(map))
                                if ((t is Blueprint || t is Frame) && t.def.entityDefToBuild is ThingDef bd && bd.building != null && (bd.passability == Traversability.Impassable || bd.IsDoor))
                                    return true;
                    return false;
                }
                int pendingRooms = 0; IntVec3 pendingAt = IntVec3.Invalid;
                foreach (Building b in map.listerBuildings.allBuildingsColonist)
                {
                    bool battery = b.GetComp<CompPowerBattery>() != null;
                    if (!(b.def.IsBed || b.def.IsWorkTable || battery) || b.def.building == null) continue;
                    if (b.def.IsBed && b is Building_Bed bed && bed.Medical) continue;
                    if (b.Position.Roofed(map) || b.def.defName == "SleepingSpot") continue;
                    Room room = b.GetRoom();
                    bool enclosed = room != null && !room.PsychologicallyOutdoors && !room.TouchesMapEdge;
                    if (!enclosed && WallsPending(b.Position)) { pendingRooms++; if (!pendingAt.IsValid) pendingAt = b.Position; continue; }
                    Add("unroofed:" + b.thingIDNumber, Clean(b.LabelCap) + " (" + b.thingIDNumber + ") at " + Util.Cell(b.Position) + " has no roof" +
                        (battery ? ": batteries short out and explode in rain; move it indoors or build a roof (build_roof)." : enclosed ? " (the room is enclosed: build_roof over it)." : "."));
                }
                if (pendingRooms > 0)
                    Add("room_pending", pendingRooms + " bed(s)/bench(es) stand in rooms whose walls are still blueprints (first at " + Util.Cell(pendingAt) + "); the roof comes by itself once the walls are built.");
            }
            catch { }

            // Rock chunks lying in the base: colonists never haul a chunk unless it is designated for hauling.
            try
            {
                var loose = ChunkUtil.LooseInBase(map);
                if (loose.Count > 0)
                {
                    Thing f = loose[0];
                    Add("chunks_in_base", loose.Count + " rock chunk(s) lie in the home area with no haul order (first at " + Util.Cell(f.Position) +
                        "). Colonists never move chunks on their own: designate order=haul only=chunks area=home (and have a chunks-only dump zone).");
                }
            }
            catch { }

            // Colonists without a bed.
            try
            {
                foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                    if (p.ownership?.OwnedBed == null && p.RaceProps.Humanlike && !IsLodger(p))
                        Add("nobed:" + p.thingIDNumber, p.LabelShort + " has no bed (sleeps on the ground: mood penalty).");
            }
            catch { }

            // Blueprints that cannot finish.
            try
            {
                var bps = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                    .Where(t => t.Faction == Faction.OfPlayer).ToList();
                if (bps.Count > 0)
                {
                    bool anyBuilder = map.mapPawns.FreeColonistsSpawned.Any(p => !p.Downed && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction) && p.workSettings != null && p.workSettings.WorkIsActive(WorkTypeDefOf.Construction))
                        || Util.ColonyMechsFor(map, WorkTypeDefOf.Construction).Count > 0;
                    if (!anyBuilder) Add("nobuilder", bps.Count + " blueprint(s) but nobody has Construction enabled.");
                    var need = new Dictionary<ThingDef, int>();
                    foreach (Thing t in bps)
                    {
                        var cost = t is Frame f ? f.TotalMaterialCost() : ((Blueprint)t).TotalMaterialCost();
                        foreach (var c in cost)
                        {
                            int delivered = t is Frame f2 ? f2.resourceContainer.TotalStackCountOfDef(c.thingDef) : 0;
                            need[c.thingDef] = (need.TryGetValue(c.thingDef, out int n) ? n : 0) + Math.Max(0, c.count - delivered);
                        }
                    }
                    foreach (var kv in need.Where(kv => kv.Value > 0))
                    {
                        int have = map.listerThings.ThingsOfDef(kv.Key).Where(t => !t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);
                        if (have < kv.Value) Add("short:" + kv.Key.defName, "Blueprints need " + kv.Value + " " + kv.Key.defName + " but only " + have + " allowed on the map (blueprint_status).");
                    }
                }
            }
            catch { }

            // Food.
            try
            {
                // Same count as food_forecast (all edible food on the map, human meat when the colony eats it).
                float food = ColonyFood(map, out _, out _, out _, out _, out float perDay);
                if (map.IsPlayerHome && perDay > 0 && food / perDay < 2f) Add("food", "Food for only " + Math.Round(food / perDay, 1) + " days (food_forecast).");
            }
            catch { }

            // Nobody can cook (a specialist role or an incapability can silently remove the only cook).
            try
            {
                var cooking = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Cooking");
                var cols = map.mapPawns.FreeColonistsSpawned.Where(p => !p.IsSlaveOfColony).ToList();
                if (cooking != null && cols.Count > 0 && !cols.Any(p => !p.WorkTypeIsDisabled(cooking) && p.workSettings != null && p.workSettings.WorkIsActive(cooking)))
                    Add("nocook", "Nobody can cook: no colonist has Cooking enabled (check work priorities and specialist roles, which disable work types).");
            }
            catch { }

            // Colony mechs low on energy or dormant (Mechanitor run: an Agrihand and a Militor wandered at 7% beside an empty recharger,
            // and a Constructoid sat dormant at 0% for a day; nothing warned).
            try
            {
                var mechs = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps != null && p.RaceProps.IsMechanoid && p.Faction == Faction.OfPlayer && !p.Dead).ToList();
                if (mechs.Count > 0)
                {
                    var chargers = map.listerBuildings.allBuildingsColonist.Where(b => b is Building_MechCharger).ToList();
                    var dormant = mechs.Where(p => p.CurJobDef != null && p.CurJobDef.defName == "SelfShutdown").ToList();
                    var low = mechs.Where(p => !dormant.Contains(p) && p.needs?.energy != null && p.needs.energy.CurLevelPercentage < 0.15f
                                               && (p.CurJobDef == null || p.CurJobDef.defName != "MechCharge")).ToList();
                    if (chargers.Count == 0)
                        Add("mech_nocharger", mechs.Count + " colony mech(s) but no mech recharger: they will run down and shut down. Build one (BasicRecharger) on a powered grid.");
                    if (dormant.Count > 0)
                        Add("mech_dormant", dormant.Count + " mech(s) dormant with no energy (" + string.Join(", ", dormant.Take(5).Select(p => Clean(p.LabelShort) + " @" + Util.Cell(p.Position))) +
                            "): they cannot walk to a recharger. list_orders pawn=<colonist> target_id=<mech id> -> 'Carry ... to recharger'.");
                    if (low.Count > 0)
                    {
                        int freeChargers = chargers.Count(b => (b as IThingHolder)?.GetDirectlyHeldThings()?.Count == 0);
                        Add("mech_low_energy", low.Count + " mech(s) under 15% energy and not charging (" +
                            string.Join(", ", low.Take(6).Select(p => Clean(p.LabelShort) + " " + Math.Round(p.needs.energy.CurLevelPercentage * 100) + "%")) +
                            "). Rechargers: " + chargers.Count + " (" + freeChargers + " free)." +
                            (chargers.Count > 0 && chargers.Count * 3 < mechs.Count ? " Too few rechargers for " + mechs.Count + " mechs: build another." : "") +
                            " To force it: set_mech_work_mode mode=Recharge for their group, then back to Work.");
                    }
                }
            }
            catch { }

            // Mech gestator jammed with toxic wastepacks that no stockpile accepts (gestation stops until they are carried out).
            try
            {
                ThingDef waste = DefDatabase<ThingDef>.GetNamedSilentFail("Wastepack");
                if (waste != null)
                {
                    bool storable = map.haulDestinationManager.AllGroupsListForReading.Any(g => g.Settings?.filter != null && g.Settings.filter.Allows(waste));
                    foreach (Building b in map.listerBuildings.allBuildingsColonist)
                    {
                        if (b.def.defName.IndexOf("Gestator", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var held = (b as IThingHolder)?.GetDirectlyHeldThings();
                        int n = held == null ? 0 : held.Where(t => t.def == waste).Sum(t => t.stackCount);
                        if (n > 0)
                            Add("gestator_waste", Clean(b.LabelShort) + " @" + Util.Cell(b.Position) + " holds " + n + " toxic wastepack(s)" +
                                (storable ? "; haulers must carry them out before the next gestation." :
                                 " and NO stockpile accepts wastepacks, so gestation is stuck: create_zone type=dumping away from the base, then set_stockpile_filter zone=<it> mode=disallow_all allow=Wastepack."));
                    }
                }
            }
            catch { }

            // Colony animals starving (usually a grazed-out pen).
            try
            {
                var hungry = map.mapPawns.SpawnedColonyAnimals.Where(p => p.needs?.food != null &&
                    (p.needs.food.CurLevelPercentage < 0.05f || p.health.hediffSet.HasHediff(HediffDefOf.Malnutrition))).ToList();
                if (hungry.Count > 0)
                    Add("starving_animals", hungry.Count + " colony animal(s) are starving (" + string.Join(", ", hungry.Take(5).Select(p => Clean(p.LabelShort) + " @" + Util.Cell(p.Position))) +
                        "). A pen with too little grass for its herd: enlarge it, open a second pen, or put hay/kibble in a stockpile inside the pen.");
            }
            catch { }

            // Growing zones where little or nothing can be sown (covered by buildings/floors, infertile, or wrong plant).
            try
            {
                foreach (Zone_Growing gz in map.zoneManager.AllZones.OfType<Zone_Growing>())
                {
                    ThingDef plant = gz.GetPlantDefToGrow();
                    if (plant?.plant == null || gz.cells.Count == 0) continue;
                    int bad = gz.cells.Count(c => c.GetEdifice(map) != null || map.fertilityGrid.FertilityAt(c) < plant.plant.fertilityMin
                                                  || (c.Roofed(map) && !plant.plant.cavePlant && plant.plant.interferesWithRoof));
                    if (bad * 2 >= gz.cells.Count)
                        Add("unsowable:" + gz.ID, "Growing zone '" + gz.label + "' (" + plant.label + "): " + bad + " of " + gz.cells.Count +
                            " cells cannot be sown (building, floor, roof or infertile soil). Move or delete the zone.");
                }
            }
            catch { }

            // Perishable food stored somewhere warm (rots within days instead of keeping frozen).
            try
            {
                int warmCount = 0; IntVec3 warmAt = IntVec3.Invalid; float warmTemp = 0;
                foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
                {
                    var rot = t.TryGetComp<CompRottable>();
                    if (rot == null || t.def.IsCorpse || !t.IsInValidStorage()) continue;
                    float temp = t.AmbientTemperature;
                    if (temp > 4f && rot.TicksUntilRotAtCurrentTemp < 3 * GenDate.TicksPerDay)
                    {
                        warmCount += t.stackCount;
                        if (!warmAt.IsValid) { warmAt = t.Position; warmTemp = temp; }
                    }
                }
                if (warmCount > 0)
                    Add("warm_food", warmCount + " perishable food item(s) in storage will rot within 3 days (e.g. at " + Util.Cell(warmAt) + ", " + Math.Round(warmTemp) +
                        "C). Keep raw meat and meals in a room cooled below 0C (cooler target, power at night) and off shelves in warm rooms.");
            }
            catch { }

            // Useful things lying forbidden (raid drops, gifts, quest rewards, loot).
            try
            {
                var forb = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                    .Where(t => t.def.category == ThingCategory.Item && !t.def.IsCorpse && !ChunkUtil.IsChunk(t.def) && t.IsForbidden(Faction.OfPlayer)
                                && Policy.CanSee(map, t.Position) && !t.Position.Fogged(map)).ToList();
                if (forb.Count > 0)
                    Add("forbidden_items", forb.Count + " item stack(s) lie forbidden on the map (first: " + Clean(forb[0].LabelCap) + " at " + Util.Cell(forb[0].Position) +
                        "). find_things kind=items forbidden=true, then set_forbidden forbidden=false on what the colony can use.");
            }
            catch { }

            // On a raided camp / site map: loot still sitting in buildings. Reforming the caravan closes the map and the loot is lost.
            try
            {
                if (!map.IsPlayerHome)
                {
                    // Gibbet cages and graves holding only corpses are not loot.
                    var loot = LootContainers(map).Where(t => t.Faction != Faction.OfPlayer && !ContainerContents(t).All(x => x is Corpse)).ToList();
                    int looseItems = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                        .Count(t => t.def.category == ThingCategory.Item && !t.def.IsCorpse && !ChunkUtil.IsChunk(t.def) && Policy.CanSee(map, t.Position));
                    if (loot.Count > 0 || looseItems > 0)
                        Add("loot_left", "Loot on this map: " + loot.Count + " building(s) still hold items (first: " + (loot.Count > 0 ? Clean(loot[0].LabelCap) + " at " + Util.Cell(loot[0].Position) : "-") +
                            ") and " + looseItems + " loose item stack(s). Open crates (list_orders on the crate, 'Open'), unforbid, and carry what fits (form_caravan items=) BEFORE reforming: leaving closes the map and the loot is gone.");
                }
            }
            catch { }

            // Quest shuttles: waiting for passengers/cargo (Autoload off), or fully loaded and waiting for the player to press Send.
            try
            {
                foreach (Thing t in map.listerThings.AllThings.Where(x => x is ThingWithComps))
                {
                    var comp = ((ThingWithComps)t).AllComps.FirstOrDefault(c => c.GetType().Name == "CompShuttle");
                    if (comp == null) continue;
                    bool loaded = ReadMember(comp, "AllRequiredThingsLoaded") as bool? ?? false;
                    bool autoload = ReadMember(comp, "Autoload") as bool? ?? false;
                    // Only shuttles that need the colony: a bestower's shuttle waiting for its own guards is not our job.
                    var reqPawns = (ReadMember(comp, "requiredPawns") as System.Collections.IEnumerable)?.OfType<Pawn>().ToList() ?? new List<Pawn>();
                    var reqItems = (ReadMember(comp, "requiredItems") as System.Collections.ICollection);
                    bool needsColony = reqPawns.Any(rp => rp.Faction == Faction.OfPlayer || rp.IsPrisonerOfColony || rp.IsSlaveOfColony || IsLodger(rp))
                                       || (reqItems != null && reqItems.Count > 0) || (reqPawns.Count == 0 && t.Faction == Faction.OfPlayer);
                    if (!needsColony) continue;
                    if (loaded)
                        Add("shuttle_ready:" + t.thingIDNumber, Clean(t.LabelCap) + " (" + t.thingIDNumber + ") at " + Util.Cell(t.Position) +
                            " has everything it needs: press its Send gizmo (use_gizmo label=Send) to finish the quest.");
                    else if (!autoload)
                        Add("shuttle_wait:" + t.thingIDNumber, Clean(t.LabelCap) + " (" + t.thingIDNumber + ") at " + Util.Cell(t.Position) +
                            " is waiting for required passengers or cargo and Autoload is off: press its Autoload gizmo.");
                }
            }
            catch { }

            // A bestower (or other royal shuttle) is waiting: the ceremony expires if nobody starts it.
            try
            {
                foreach (var al in AllGameAlerts())
                    if (al.Key.IndexOf("Bestower", StringComparison.OrdinalIgnoreCase) >= 0)
                        Add("bestower", "A bestower is waiting: start the ceremony from the bestower's gizmo (list_gizmos on the bestower -> Dialog_BeginRitual -> window_action Start) before it leaves.");
            }
            catch { }

            // 0.13.4: chunks marked for hauling that nobody hauls (Maw: 31 chunks 'already marked' for 8 days).
            try
            {
                int now = Find.TickManager.TicksGame;
                var marked = map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Haul)
                    .Where(d => d.target.HasThing && ChunkUtil.IsChunk(d.target.Thing.def)).Select(d => d.target.Thing.thingIDNumber).ToList();
                var set = new HashSet<int>(marked);
                foreach (int id in haulMarkedSince.Keys.ToList()) if (!set.Contains(id)) haulMarkedSince.Remove(id);
                foreach (int id in marked) if (!haulMarkedSince.ContainsKey(id)) haulMarkedSince[id] = now;
                int stale = haulMarkedSince.Count(kv => now - kv.Value > 2 * GenDate.TicksPerDay);
                if (stale > 0)
                    Add("chunks_unhauled", stale + " chunk(s) have been marked for hauling for over 2 days and are still lying there. Haulers are busy elsewhere: " +
                        "raise Hauling priority for an idle colonist (set_work_priority work_type=Hauling priority=1) and check a stockpile or dump accepts chunks.");
            }
            catch { }

            // 0.13.4: corpses a butcher bill wants, lying unbutchered (Maw: a meal bill above it kept the cook busy for 30 h).
            try
            {
                int now = Find.TickManager.TicksGame;
                var butcherBills = map.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>()
                    .SelectMany(b => b.BillStack.Bills.Select(bl => new { b, bl }))
                    .Where(x => x.bl.ShouldDoNow() && x.bl.recipe != null && (x.bl.recipe.defName.IndexOf("Butcher", StringComparison.OrdinalIgnoreCase) >= 0
                                || (x.bl.recipe.specialProducts != null && x.bl.recipe.specialProducts.Contains(SpecialProductType.Butchery)))).ToList();
                var seen = new HashSet<int>();
                foreach (Thing c in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                {
                    if (!(c is Corpse corpse) || c.IsForbidden(Faction.OfPlayer) || !Policy.CanSee(map, c.Position)) continue;
                    if (!butcherBills.Any(x => x.bl.ingredientFilter.Allows(c) && x.bl.IsFixedOrAllowedIngredient(c))) continue;
                    seen.Add(c.thingIDNumber);
                    if (!corpseSince.ContainsKey(c.thingIDNumber)) corpseSince[c.thingIDNumber] = now;
                }
                foreach (int id in corpseSince.Keys.ToList()) if (!seen.Contains(id)) corpseSince.Remove(id);
                var old = corpseSince.Where(kv => now - kv.Value > GenDate.TicksPerDay / 2).ToList();
                if (old.Count > 0)
                    Add("unbutchered", old.Count + " corpse(s) a butcher bill accepts have waited over 12 h. Bills run top-down: if a meal bill with a high target sits above, " +
                        "the cook never reaches the butcher table. Move the butcher bill to the top (edit_bill move=top) or lower the meal target; give_order 'Prioritize butchering' works too.");
            }
            catch { }

            // 0.13.4: wounded colonists nobody tends, and downed people bleeding out.
            try
            {
                var untended = map.mapPawns.FreeColonistsSpawned.Where(p => HealthAIUtility.ShouldBeTendedNowByPlayer(p)).ToList();
                if (untended.Count > 0)
                {
                    var doc = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed && !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && !untended.Contains(p)).OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Medicine)?.Level ?? 0).FirstOrDefault();
                    Add("untended:" + string.Join(",", untended.Select(p => p.thingIDNumber).OrderBy(i => i)),
                        "Needs tending: " + string.Join(", ", untended.Select(p => Clean(p.LabelShort) + (p.Downed ? " (downed)" : p.InBed() ? " (in bed)" : " (walking: a doctor only tends a walking pawn when told or when the pawn lies down)"))) +
                        (doc != null ? ". Order it: list_orders pawn=" + doc.LabelShort + " target_id=" + untended[0].thingIDNumber + " then give_order label=Tend." : ". Nobody can doctor."));
                }
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(x => x.Downed && !x.Dead && x.RaceProps.Humanlike && Policy.CanSee(map, x.Position)))
                {
                    int ticks = HealthUtility.TicksUntilDeathDueToBloodLoss(p);
                    if (ticks < GenDate.TicksPerHour * 12 && p.health.hediffSet.BleedRateTotal > 0.01f)
                        Add("bleeding:" + p.thingIDNumber, Clean(p.LabelShort) + " (" + (p.IsColonist ? "colonist" : p.IsPrisonerOfColony ? "prisoner" : p.Faction?.Name ?? "no faction") + ") is downed at " + Util.Cell(p.Position) +
                            " and bleeds out in about " + Math.Round(ticks / (double)GenDate.TicksPerHour, 1) + " h: tend first (list_orders target_id=" + p.thingIDNumber + "), then rescue or capture.");
                }
            }
            catch { }

            // 0.13.4: heatstroke / hypothermia building up.
            try
            {
                foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                    foreach (Hediff h in p.health.hediffSet.hediffs)
                        if ((h.def == HediffDefOf.Heatstroke || h.def == HediffDefOf.Hypothermia) && h.Severity >= 0.2f)
                            Add("temp:" + p.thingIDNumber + ":" + h.def.defName, Clean(p.LabelShort) + " has " + h.def.label + " (" + Util.Pct(h.Severity) + "%) at " + Math.Round(p.AmbientTemperature) +
                                "C. Move them somewhere " + (h.def == HediffDefOf.Heatstroke ? "cooler" : "warmer") + " (allowed area over a cooled/heated room, set_pawn_settings) or fix the room temperature (set_temperature).");
            }
            catch { }

            // The game's own important alerts.
            try
            {
                foreach (var al in ActiveGameAlerts())
                    Add("alert:" + al.Key, "Alert: " + al.Value);
            }
            catch { }
            return w;
        }

        static readonly Dictionary<int, int> haulMarkedSince = new Dictionary<int, int>();
        static readonly Dictionary<int, int> corpseSince = new Dictionary<int, int>();

        static bool IsLodger(Pawn p) { try { return p.IsQuestLodger(); } catch { return false; } }

        /// <summary>High-priority alerts the game is showing (Alerts readout), read by reflection.</summary>
        static List<KeyValuePair<string, string>> ActiveGameAlerts() => AllGameAlerts(AlertPriority.High);

        /// <summary>Every active alert at or above minPriority, as (alert class name, label).</summary>
        static List<KeyValuePair<string, string>> AllGameAlerts(AlertPriority minPriority = AlertPriority.Medium)
        {
            var res = new List<KeyValuePair<string, string>>();
            object ui = Find.UIRoot;
            object readout = ui == null ? null : ReadMember(ui, "alerts");
            var list = readout == null ? null : ReadMember(readout, "activeAlerts") as System.Collections.IEnumerable;
            if (list == null) return res;
            foreach (object o in list)
            {
                if (!(o is Alert al)) continue;
                if (al.Priority < minPriority) continue;
                string label;
                try { label = Clean(al.GetLabel()); } catch { label = al.GetType().Name; }
                res.Add(new KeyValuePair<string, string>(al.GetType().Name, label));
            }
            return res;
        }

        static List<KeyValuePair<string, string>> PowerProblems(Map map)
        {
            var w = new List<KeyValuePair<string, string>>();
            foreach (PowerNet net in map.powerNetManager.AllNetsListForReading)
            {
                var consumers = net.powerComps.Where(c => c.Props.PowerConsumption > 0).ToList();
                var anchor = net.transmitters.FirstOrDefault()?.parent ?? (Thing)consumers.FirstOrDefault()?.parent;
                string where = anchor != null ? " near " + Util.Cell(anchor.Position) : "";
                bool producing = net.powerComps.Any(c => c.PowerOutput > 0) || net.CurrentStoredEnergy() > 0.01f;
                if (consumers.Count > 0 && !producing)
                    w.Add(new KeyValuePair<string, string>("nopower:" + string.Join(",", consumers.Select(c => c.parent.thingIDNumber).OrderBy(i => i).Take(5)),
                        "No power: " + string.Join(", ", consumers.Take(6).Select(c => Clean(c.parent.LabelCap) + " (" + c.parent.thingIDNumber + ")")) +
                        " are on a grid" + where + " with no working generator or charged battery. Connect it to a generator with conduits."));
                // A generator on its own net powering nothing (Spiritfold: a wood-fired generator on a separate grid while the main grid ran short).
                if (consumers.Count == 0 && net.batteryComps.Count == 0 && net.powerComps.Any(c => c.PowerOutput > 0 || c.Props.PowerConsumption < 0))
                {
                    var gen = net.powerComps.First(c => c.PowerOutput > 0 || c.Props.PowerConsumption < 0).parent;
                    w.Add(new KeyValuePair<string, string>("idlegen:" + gen.thingIDNumber,
                        Clean(gen.LabelCap) + " (" + gen.thingIDNumber + ") at " + Util.Cell(gen.Position) + " is on a grid with no consumers or batteries: its power goes nowhere. Run a conduit to the main grid."));
                }
                if (net.powerComps.Count == 0 && net.batteryComps.Count == 0 && net.transmitters.Count > 0)
                    w.Add(new KeyValuePair<string, string>("deadconduit:" + net.transmitters[0].parent.thingIDNumber,
                        "Conduit line" + where + " (" + net.transmitters.Count + " pieces) connects nothing: no generator or consumer touches it."));
            }
            foreach (Building b in map.listerBuildings.allBuildingsColonist)
            {
                var c = b.GetComp<CompPowerTrader>();
                if (c == null) continue;
                if (c.PowerNet == null && c.Props.PowerConsumption > 0)
                    w.Add(new KeyValuePair<string, string>("unconnected:" + b.thingIDNumber,
                        Clean(b.LabelCap) + " (" + b.thingIDNumber + ") at " + Util.Cell(b.Position) + " is not connected to any power grid (no conduit within reach)."));
                var fuel = b.GetComp<CompRefuelable>();
                if (fuel != null && c.Props.PowerConsumption < 0 && !fuel.HasFuel)
                    w.Add(new KeyValuePair<string, string>("nofuel:" + b.thingIDNumber, Clean(b.LabelCap) + " (" + b.thingIDNumber + ") is out of fuel and produces nothing."));
            }
            return w;
        }

        // Keys already reported automatically, per game, so each problem is mentioned once until it goes away and comes back.
        static readonly HashSet<string> reportedWarnings = new HashSet<string>();
        static Game reportedFor;

        /// <summary>Called by McpServer after a tool call (main thread): text for problems that are new since the last report.</summary>
        public static string NewWarningsNote()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return null;
            if (reportedFor != Current.Game) { reportedFor = Current.Game; reportedWarnings.Clear(); }
            var now = ColonyWarnings();
            var keys = new HashSet<string>(now.Select(x => x.Key));
            reportedWarnings.RemoveWhere(k => !keys.Contains(k)); // fixed problems can be reported again if they return
            var fresh = now.Where(x => reportedWarnings.Add(x.Key)).Select(x => x.Value).ToList();
            if (fresh.Count == 0) return null;
            return "\nNEW WARNINGS: " + string.Join(" | ", fresh.Take(8)) + (fresh.Count > 8 ? " | (+" + (fresh.Count - 8) + " more: check_colony)" : "");
        }

        // =================================================================== pawns

        static object ListPawns(bool includeWild)
        {
            Map map = Util.Map();
            string P(Pawn p) => Clean(p.LabelShort) + " (" + p.thingIDNumber + ") " + Util.Cell(p.Position) + (p.Downed ? " downed" : "");
            var all = map.listerThings.ThingsInGroup(ThingRequestGroup.Pawn).OfType<Pawn>().Where(p => p.Spawned && !p.Dead && Policy.CanSee(map, p.Position)).ToList();
            var guests = all.Where(p => p.RaceProps.Humanlike && p.Faction != null && p.Faction != Faction.OfPlayer && !p.IsPrisonerOfColony && !GenHostility.HostileTo(p, Faction.OfPlayer)).ToList();
            bool Lodger(Pawn p) { try { return p.IsQuestLodger(); } catch { return false; } }
            return new Dictionary<string, object>
            {
                { "colonists", all.Where(p => p.IsColonist && !p.IsSlaveOfColony).Select(p => P(p) + (Lodger(p) ? " QUEST LODGER (leaves when the quest ends; not a permanent colonist)" : "")).ToList() },
                { "wild_people", all.Where(p => p.RaceProps.Humanlike && p.Faction == null && !p.IsPrisonerOfColony && !GenHostility.HostileTo(p, Faction.OfPlayer)).Select(P).ToList() },
                { "prisoners", all.Where(p => p.IsPrisonerOfColony).Select(P).ToList() },
                { "slaves", all.Where(p => p.IsSlaveOfColony).Select(P).ToList() },
                { "colony_mechs", all.Where(p => p.RaceProps.IsMechanoid && p.Faction == Faction.OfPlayer).Select(P).ToList() },
                { "guests", guests.Select(p => P(p) + " [" + (p.Faction?.Name ?? "no faction") + "]" + (p.trader?.traderKind != null ? " TRADER (" + p.trader.traderKind.defName + ")" : "")).ToList() },
                { "hostiles", all.Where(p => GenHostility.HostileTo(p, Faction.OfPlayer) && !p.IsPrisonerOfColony).Select(p => P(p) + " [" + (p.Faction?.Name ?? (p.RaceProps.Animal ? "animal" : "none")) + "]").ToList() },
                { "colony_animals", all.Where(p => p.RaceProps.Animal && p.Faction == Faction.OfPlayer).Select(P).ToList() },
                { "wild_animals", includeWild ? (object)all.Where(p => p.RaceProps.Animal && p.Faction == null && !GenHostility.HostileTo(p, Faction.OfPlayer)).Select(P).ToList()
                                              : all.Count(p => p.RaceProps.Animal && p.Faction == null) }
            };
        }
    }
}
