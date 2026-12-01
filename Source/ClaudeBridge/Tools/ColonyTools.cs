using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> ColonyTools()
        {
            yield return new Tool
            {
                Name = "get_colony_overview",
                Description = "Colony summary for the current map: date, season, weather, temperature, wealth, food, silver, power, " +
                              "stockpiled resources, colonist status at a glance, and active threats.",
                InputSchema = Schema.Of(),
                Handler = a => ColonyOverview()
            };

            yield return new Tool
            {
                Name = "list_colonists",
                Description = "All free colonists: id, position, current activity, mood, needs, health, mental state, drafted.",
                InputSchema = Schema.Of(),
                Handler = a => PawnsFinder.AllMaps_FreeColonistsSpawned.Select(p => PawnSummary(p)).ToList()
            };

            yield return new Tool
            {
                Name = "get_colonist",
                Description = "Full detail for one colonist: skills and passions, traits, work priorities, health conditions, gear, and needs. " +
                              "brief=true returns a short version: traits, skills at level 6+ or with a passion, enabled work, what they cannot do, weapon, conditions.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist short name or id", true), Schema.Bool("brief", "Compact result")),
                Handler = a => a.Bool("brief") ? CsPawnBrief(Util.FindColonist(a.ReqStr("pawn"))) : PawnDetail(Util.FindColonist(a.ReqStr("pawn")))
            };

            yield return new Tool
            {
                Name = "get_research",
                Description = "Current research project with progress, and projects that can be started now.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    ResearchProjectDef cur = Find.ResearchManager.GetProject();
                    return new Dictionary<string, object>
                    {
                        { "current", cur == null ? null : new Dictionary<string, object>
                            { { "defName", cur.defName }, { "label", cur.LabelCap.ToString() }, { "progress_pct", Util.Pct(cur.ProgressPercent) } } },
                        { "available", DefDatabase<ResearchProjectDef>.AllDefs
                            .Where(r => r.CanStartNow && !r.IsFinished)
                            .OrderBy(r => r.CostApparent)
                            .Select(r => new Dictionary<string, object>
                            {
                                { "defName", r.defName }, { "label", r.LabelCap.ToString() },
                                { "cost", r.CostApparent }, { "progress_pct", Util.Pct(r.ProgressPercent) },
                                { "tech", r.techLevel.ToString() }
                            }).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "list_workbenches",
                Description = "Every player building that takes bills (stoves, crafting spots, tables...): id, position, current bills, and recipes available now.",
                InputSchema = Schema.Of(Schema.Bool("include_recipes", "Include available recipe defNames (default true)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    bool withRecipes = a.Bool("include_recipes", true);
                    return map.listerBuildings.allBuildingsColonist
                        .Where(b => b is IBillGiver)
                        .Select(b =>
                        {
                            var giver = (IBillGiver)b;
                            var d = new Dictionary<string, object>
                            {
                                { "id", b.thingIDNumber }, { "def", b.def.defName }, { "label", b.LabelCap.ToString() },
                                { "pos", Util.Cell(b.Position) },
                                { "bills", giver.BillStack.Bills.Select(BillJson).ToList() }
                            };
                            if (withRecipes)
                                d["recipes"] = b.def.AllRecipes.Where(r => r.AvailableNow).Select(r => r.defName).ToList();
                            return d;
                        }).ToList();
                }
            };
        }

        static Dictionary<string, object> BillJson(Bill bill)
        {
            var d = new Dictionary<string, object> { { "label", bill.LabelCap.ToString() }, { "recipe", bill.recipe.defName }, { "suspended", bill.suspended } };
            if (bill is Bill_Production bp)
            {
                d["mode"] = bp.repeatMode?.defName;
                d["repeat_count"] = bp.repeatCount;
                d["target_count"] = bp.targetCount;
            }
            return d;
        }

        static Dictionary<string, object> ColonyOverview()
        {
            Map map = Util.Map();
            var counter = map.resourceCounter;

            var resources = counter.AllCountedAmounts
                .Where(kv => kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .Take(40)
                .ToDictionary(kv => kv.Key.defName, kv => (object)kv.Value);

            float storedPower = 0f, powerGain = 0f;
            foreach (PowerNet net in map.powerNetManager.AllNetsListForReading)
            {
                if (!net.hasPowerSource) continue;
                storedPower += net.CurrentStoredEnergy();
                powerGain += net.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick;
            }

            var hostiles = map.mapPawns.AllPawnsSpawned
                .Where(p => !p.Dead && !p.Downed && p.HostileTo(Faction.OfPlayer) && Policy.CanSee(map, p.Position))
                .ToList();

            // resourceCounter only counts items sitting in stockpiles/shelves; also report what's lying around.
            var loose = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                .Where(t => t.def.category == ThingCategory.Item && Policy.CanSee(map, t.Position) && !t.IsInValidStorage())
                .ToList();
            var looseHome = loose.Where(t => map.areaManager.Home[t.Position]).ToList();

            var colonists = PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => p.Map == map).ToList();
            int colonistCount = Math.Max(1, colonists.Count);

            return new Dictionary<string, object>
            {
                { "date", Util.DateString() },
                { "season", GenLocalDate.Season(map).LabelCap().ToString() },
                { "weather", map.weatherManager.curWeather?.LabelCap.ToString() },
                { "outdoor_temp_c", Math.Round(map.mapTemperature.OutdoorTemp, 1) },
                { "wealth", Math.Round(map.wealthWatcher.WealthTotal) },
                { "silver", counter.Silver },
                { "food_nutrition", Math.Round(counter.TotalHumanEdibleNutrition, 1) },
                { "food_days_estimate", FoodDaysForOverview(map) },
                { "power_net_watts", Math.Round(powerGain) },
                { "power_stored_wd", Math.Round(storedPower) },
                { "colonists", colonists.Select(p => new Dictionary<string, object>
                    {
                        { "name", p.LabelShort }, { "id", p.thingIDNumber },
                        { "doing", JobReport(p) + (p.Drafted ? " [DRAFTED]" : "") + (Find.TickManager.Paused ? " (as of the last tick; the game is paused)" : "") }, { "mood_pct", p.needs?.mood == null ? (object)null : Util.Pct(p.needs.mood.CurLevelPercentage) },
                        { "health_pct", Util.Pct(p.health.summaryHealth.SummaryHealthPercent) },
                        { "flags", Flags(p) }
                    }).ToList() },
                { "prisoners", map.mapPawns.PrisonersOfColonySpawned.Select(p => p.LabelShort).ToList() },
                { "colony_animals", map.mapPawns.SpawnedColonyAnimals.Count },
                { "hostiles", hostiles.Count == 0 ? (object)"none" : hostiles
                    .GroupBy(p => p.Faction?.Name ?? p.KindLabel)
                    .Select(g => new Dictionary<string, object>
                    {
                        { "group", g.Key }, { "count", g.Count() },
                        { "near", Util.Cell(g.First().Position) }
                    }).ToList() },
                { "resources", resources },
                { "resources_note", "resources/silver/food count only items in storage. Loose items are listed below; use find_things kind=items for details." },
                { "loose_items_in_home_area", looseHome
                    .GroupBy(t => t.def.defName)
                    .OrderByDescending(g => g.Sum(t => t.stackCount))
                    .Take(25)
                    .ToDictionary(g => g.Key, g => (object)(g.Sum(t => t.stackCount) + (g.Any(t => t.IsForbidden(Faction.OfPlayer)) ? " (forbidden)" : ""))) },
                { "latest_event_seq", EventLog.LatestSeq }
            };
        }

        static List<string> Flags(Pawn p)
        {
            var f = new List<string>();
            if (p.Drafted) f.Add("drafted");
            if (p.Downed) f.Add("downed");
            if (p.InMentalState) f.Add("mental:" + p.MentalStateDef.label);
            if (p.health.hediffSet.BleedRateTotal > 0.01f) f.Add("bleeding");
            if (p.needs?.food != null && p.needs.food.Starving) f.Add("starving");
            if (p.health.HasHediffsNeedingTend()) f.Add("needs_tending");
            return f;
        }

        static string JobReport(Pawn p)
        {
            try { return p.jobs?.curDriver?.GetReport()?.CapitalizeFirst() ?? "idle"; }
            catch { return p.CurJobDef?.defName ?? "idle"; }
        }

        static object NeedPct(Need n) => n == null ? (object)null : Util.Pct(n.CurLevelPercentage);

        static Dictionary<string, object> PawnSummary(Pawn p)
        {
            return new Dictionary<string, object>
            {
                { "name", p.LabelShort }, { "id", p.thingIDNumber }, { "pos", Util.Cell(p.Position) },
                { "doing", JobReport(p) },
                { "mood_pct", NeedPct(p.needs?.mood) },
                { "food_pct", NeedPct(p.needs?.food) },
                { "rest_pct", NeedPct(p.needs?.rest) },
                { "joy_pct", NeedPct(p.needs?.joy) },
                { "health_pct", Util.Pct(p.health.summaryHealth.SummaryHealthPercent) },
                { "flags", Flags(p) }
            };
        }

        static Dictionary<string, object> CsPawnBrief(Pawn p)
        {
            var d = PawnSummary(p);
            d["age"] = p.ageTracker.AgeBiologicalYears;
            d["title"] = p.story == null ? null : p.story.TitleCap.ToString();
            d["traits"] = p.story == null || p.story.traits == null ? null : p.story.traits.allTraits.Select(t => t.LabelCap.ToString()).ToList();
            if (p.skills != null)
                d["skills"] = p.skills.skills.Where(sk => sk.TotallyDisabled || sk.Level >= 6 || sk.passion != Passion.None)
                    .ToDictionary(sk => sk.def.defName, sk => (object)(sk.TotallyDisabled ? "X" : sk.Level + (sk.passion == Passion.Major ? "**" : sk.passion == Passion.Minor ? "*" : "")));
            if (p.workSettings != null && p.workSettings.EverWork)
            {
                d["work"] = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.visible && !p.WorkTypeIsDisabled(w) && p.workSettings.GetPriority(w) > 0)
                    .ToDictionary(w => w.defName, w => (object)p.workSettings.GetPriority(w));
                d["incapable_of"] = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.visible && p.WorkTypeIsDisabled(w)).Select(w => w.defName).ToList();
            }
            d["weapon"] = p.equipment == null || p.equipment.Primary == null ? null : p.equipment.Primary.LabelCap.ToString();
            d["health_conditions"] = p.health.hediffSet.hediffs.Where(h => h.Visible).Select(h => h.LabelCap.ToString()).ToList();
            return d;
        }

        static Dictionary<string, object> PawnDetail(Pawn p)
        {
            var d = PawnSummary(p);
            d["full_name"] = p.Name?.ToStringFull;
            d["age"] = p.ageTracker.AgeBiologicalYears;
            d["gender"] = p.gender.ToString();
            d["title"] = p.story?.TitleCap;
            d["traits"] = p.story?.traits?.allTraits.Select(t => t.LabelCap.ToString()).ToList();
            d["skills"] = p.skills?.skills.Select(s => new Dictionary<string, object>
            {
                { "skill", s.def.defName }, { "level", s.TotallyDisabled ? (object)"disabled" : s.Level },
                { "passion", s.passion.ToString() }
            }).ToList();
            if (p.workSettings != null && p.workSettings.EverWork)
            {
                d["manual_priorities"] = Find.PlaySettings.useWorkPriorities;
                d["work"] = DefDatabase<WorkTypeDef>.AllDefsListForReading
                    .Where(w => w.visible)
                    .OrderByDescending(w => w.naturalPriority)
                    .ToDictionary(w => w.defName, w => p.WorkTypeIsDisabled(w) ? (object)"disabled" : p.workSettings.GetPriority(w));
            }
            d["health_conditions"] = p.health.hediffSet.hediffs
                .Where(h => h.Visible)
                .Select(h => h.LabelCap + (h.Part != null ? " (" + h.Part.LabelCap + ")" : "") + (h.TendableNow() ? " [needs tending]" : ""))
                .ToList();
            d["weapon"] = p.equipment?.Primary?.LabelCap;
            d["apparel"] = p.apparel?.WornApparel.Select(x => x.LabelCap).ToList();
            d["inventory"] = p.inventory?.innerContainer.Select(x => x.LabelCap).ToList();
            d["mood_thoughts"] = MoodThoughts(p);
            return d;
        }

        static List<string> MoodThoughts(Pawn p)
        {
            var result = new List<string>();
            if (p.needs?.mood?.thoughts == null) return result;
            var thoughts = new List<Thought>();
            p.needs.mood.thoughts.GetDistinctMoodThoughtGroups(thoughts);
            foreach (Thought t in thoughts.OrderBy(t => p.needs.mood.thoughts.MoodOffsetOfGroup(t)))
            {
                float off = p.needs.mood.thoughts.MoodOffsetOfGroup(t);
                if (Math.Abs(off) < 0.5f) continue;
                result.Add((off > 0 ? "+" : "") + Math.Round(off) + " " + t.LabelCap);
                if (result.Count >= 12) break;
            }
            return result;
        }
    }
}
