using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;
using GamePolicy = RimWorld.Policy;

namespace ClaudeBridge
{
    /// <summary>
    /// Colony management: outfit/food/drug/reading policies, per-pawn settings (medical care, self-tend, hostility,
    /// allowed area), health and surgery, full bill settings, and diagnostics (stuck blueprints, food forecast).
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> ManageTools()
        {
            // ------------------------------------------------------------- policies

            yield return new Tool
            {
                Name = "list_policies",
                Description = "List assign-tab policies: apparel (outfits), food, drug and reading, with who uses each and what they allow. kind narrows to one.",
                InputSchema = Schema.Of(Schema.Enum("kind", "Policy kind (default all)", false, "apparel", "food", "drug", "reading")),
                Handler = a =>
                {
                    Util.Map();
                    var kinds = a.Has("kind") ? new[] { NormKind(a.Str("kind")) } : new[] { "apparel", "food", "drug", "reading" };
                    var res = new Dictionary<string, object>();
                    foreach (string k in kinds)
                        res[k] = AllPolicies(k).Select(p => DescribePolicy(k, p, false)).ToList();
                    return res;
                }
            };

            yield return new Tool
            {
                Name = "set_pawn_policy",
                Description = "Assign a colonist (or prisoner/slave by thing_id) an apparel, food, drug or reading policy by label.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id (or thing_id)"), Schema.Int("thing_id", "Pawn id (prisoners, slaves)"),
                    Schema.Enum("kind", "Policy kind", true, "apparel", "food", "drug", "reading"),
                    Schema.Str("policy", "Policy label", true)),
                Handler = a =>
                {
                    Pawn p = PawnArg(a);
                    string k = NormKind(a.ReqStr("kind"));
                    GamePolicy pol = FindPolicy(k, a.ReqStr("policy"));
                    switch (k)
                    {
                        case "apparel":
                            if (p.outfits == null) throw new ToolException(p.LabelShort + " has no apparel policy");
                            p.outfits.CurrentApparelPolicy = (ApparelPolicy)pol; break;
                        case "food":
                            if (p.foodRestriction == null) throw new ToolException(p.LabelShort + " has no food policy");
                            p.foodRestriction.CurrentFoodPolicy = (FoodPolicy)pol; break;
                        case "drug":
                            if (p.drugs == null) throw new ToolException(p.LabelShort + " has no drug policy");
                            p.drugs.CurrentPolicy = (DrugPolicy)pol; break;
                        case "reading":
                            if (p.reading == null) throw new ToolException(p.LabelShort + " has no reading policy");
                            p.reading.CurrentPolicy = (ReadingPolicy)pol; break;
                    }
                    return p.LabelShort + ": " + k + " policy = " + pol.label;
                }
            };

            yield return new Tool
            {
                Name = "edit_policy",
                Description = "Create, copy, rename, delete or change an apparel, food or reading policy. create=true makes a new one (copy_from to start from " +
                              "another). Filter changes: mode allow_all/disallow_all first, then allow/disallow = comma list of ThingCategoryDef or ThingDef " +
                              "defNames (e.g. Apparel_Utility, Headgear, MealSurvivalPack, Foods). For drugs use edit_drug_policy.",
                InputSchema = Schema.Of(
                    Schema.Enum("kind", "Policy kind", true, "apparel", "food", "reading"),
                    Schema.Str("policy", "Policy label (new label when create=true)", true),
                    Schema.Bool("create", "Make a new policy"), Schema.Str("copy_from", "Copy settings from this policy"),
                    Schema.Str("rename", "New label"), Schema.Bool("delete", "Delete the policy"),
                    Schema.Enum("mode", "Reset the filter first", false, "allow_all", "disallow_all"),
                    Schema.Str("allow", "Comma list to allow"), Schema.Str("disallow", "Comma list to disallow")),
                Handler = EditPolicy
            };

            yield return new Tool
            {
                Name = "edit_drug_policy",
                Description = "Create or change a drug policy entry. create=true makes a new policy (copy_from optional). For a drug (ThingDef defName, e.g. Beer, " +
                              "Smokeleaf, Penoxycyline, Luciferium, GoJuice): for_joy, for_addiction, scheduled + days_frequency, take_to_inventory, " +
                              "only_if_mood_below / only_if_joy_below (0-1).",
                InputSchema = Schema.Of(
                    Schema.Str("policy", "Policy label", true),
                    Schema.Bool("create", "Make a new policy"), Schema.Str("copy_from", "Copy from this policy"),
                    Schema.Str("rename", "New label"), Schema.Bool("delete", "Delete the policy"),
                    Schema.Str("drug", "Drug ThingDef defName"),
                    Schema.Bool("for_joy", "Allow for recreation"), Schema.Bool("for_addiction", "Allow to satisfy addiction"),
                    Schema.Bool("scheduled", "Take on a schedule"), Schema.Num("days_frequency", "Days between scheduled doses"),
                    Schema.Int("take_to_inventory", "Carry this many"),
                    Schema.Num("only_if_mood_below", "0-1"), Schema.Num("only_if_joy_below", "0-1")),
                Handler = EditDrugPolicy
            };

            // ------------------------------------------------------------- pawn settings & health

            yield return new Tool
            {
                Name = "set_pawn_settings",
                Description = "Change a pawn's settings: medical_care (none, no_meds, herbal, normal, best), self_tend, hostility (attack, flee, ignore), " +
                              "allowed_area (area label, or 'unrestricted'). Works on colonists, and on prisoners/animals via thing_id where the game allows.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id (prisoners, animals)"),
                    Schema.Enum("medical_care", "Best medicine allowed", false, "none", "no_meds", "herbal", "normal", "best"),
                    Schema.Bool("self_tend", "Allow self-tending"),
                    Schema.Enum("hostility", "Response to threats", false, "attack", "flee", "ignore"),
                    Schema.Str("allowed_area", "Area label or 'unrestricted'")),
                Handler = SetPawnSettings
            };

            yield return new Tool
            {
                Name = "get_health",
                Description = "Full health of a pawn (colonist name, or thing_id for prisoners/animals/visitors): every condition with body part, severity, " +
                              "tended / needs tending, bleeding, pain and immunity race; totals for pain and bleeding; capacities (consciousness, moving...); " +
                              "medical care setting; queued surgeries.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Any pawn id")),
                Handler = a => DescribeHealth(PawnArg(a, anyPawn: true))
            };

            yield return new Tool
            {
                Name = "list_surgeries",
                Description = "Operations available on a pawn right now (research done), with the body parts each can target. Use add_surgery to queue one.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Prisoner/animal id")),
                Handler = a =>
                {
                    Pawn p = PawnArg(a);
                    return AvailableSurgeries(p).Select(s => new Dictionary<string, object>
                    {
                        { "recipe", s.Key.defName }, { "label", Clean(s.Key.LabelCap) },
                        { "parts", s.Value == null ? null : s.Value.Select(bp => bp.Label).Distinct().ToList() }
                    }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "add_surgery",
                Description = "Queue an operation (recipe defName from list_surgeries) on a pawn; part = body part label for operations that target one. " +
                              "A doctor does it when the pawn is in bed and ingredients are available.",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Prisoner/animal id"),
                    Schema.Str("recipe", "Recipe defName or label", true), Schema.Str("part", "Body part label (e.g. left leg, heart)")),
                Handler = AddSurgery
            };

            yield return new Tool
            {
                Name = "remove_surgery",
                Description = "Remove a queued operation by its index in get_health's surgeries list.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id"), Schema.Int("index", "Surgery index", true)),
                Handler = a =>
                {
                    Pawn p = PawnArg(a);
                    var bills = p.health.surgeryBills;
                    int i = a.ReqInt("index");
                    if (i < 0 || i >= bills.Count) throw new ToolException("No surgery at index " + i + " (" + bills.Count + " queued)");
                    Bill b = bills[i];
                    bills.Delete(b);
                    return "Removed " + Clean(b.LabelCap);
                }
            };

            // ------------------------------------------------------------- bills

            yield return new Tool
            {
                Name = "edit_bill",
                Description = "Change a workbench bill (workbench_id + index from list_workbenches) like the bill config window: mode (forever/count/until) and count, " +
                              "pause_when_satisfied + unpause_at, suspended, radius (ingredient search), skill_min/skill_max, worker (colonist name or 'any'), " +
                              "store (best, floor, or a stockpile zone label), ingredients allow/disallow (+ ingredients_mode), move (up, down, top, bottom).",
                InputSchema = Schema.Of(
                    Schema.Int("workbench_id", "Workbench thing id", true), Schema.Int("index", "Bill index", true),
                    Schema.Enum("mode", "Repeat mode", false, "forever", "count", "until"), Schema.Int("count", "N for count/until"),
                    Schema.Bool("pause_when_satisfied", "Until-mode: pause at target"), Schema.Int("unpause_at", "Until-mode: resume below this"),
                    Schema.Bool("suspended", "Suspend the bill"), Schema.Num("radius", "Ingredient search radius (999 = unlimited)"),
                    Schema.Int("skill_min", "Minimum worker skill"), Schema.Int("skill_max", "Maximum worker skill"),
                    Schema.Str("worker", "Colonist name, or 'any'"), Schema.Str("store", "best, floor, or stockpile zone label"),
                    Schema.Enum("ingredients_mode", "Reset ingredient filter first", false, "allow_all", "disallow_all"),
                    Schema.Str("ingredients_allow", "Comma list of ThingDef/category to allow"),
                    Schema.Str("ingredients_disallow", "Comma list to disallow"),
                    Schema.Enum("move", "Reorder", false, "up", "down", "top", "bottom")),
                Handler = EditBill
            };

            // ------------------------------------------------------------- diagnostics

            yield return new Tool
            {
                Name = "blueprint_status",
                Description = "Why construction is stuck. For blueprints/frames (one thing_id, a rectangle, or all on the map): materials still needed vs. " +
                              "available (total, allowed, reachable), things blocking the spot, who can build it, and the game's own refusal reason " +
                              "for the first capable builder. Ends with a summary of the shortfalls.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "One blueprint or frame"),
                    Schema.Int("x", "Corner x"), Schema.Int("z", "Corner z"), Schema.Int("x2", "Opposite x"), Schema.Int("z2", "Opposite z"),
                    Schema.Int("limit", "Max entries to detail (default 25)"),
                    Schema.Bool("brief", "Only the counts, builders and material verdicts, no per-blueprint details"),
                    Schema.Str("def", "Only blueprints/frames of this building or floor (defName or label, e.g. Bed)"),
                    Schema.Bool("cut_plants", "Add cut orders on plants blocking a blueprint (default true; the game builders only clear marked plants)")),
                Handler = BlueprintStatus
            };

            yield return new Tool
            {
                Name = "food_forecast",
                Description = "How long the colony's food lasts: edible food on the map by kind (meals, raw, other) with nutrition, forbidden amounts, " +
                              "daily need of colonists (and prisoners), days left, and growing zones with average growth.",
                InputSchema = Schema.Of(),
                Handler = a => FoodForecast()
            };
        }

        // =================================================================== policies

        static string NormKind(string k)
        {
            switch ((k ?? "").ToLowerInvariant())
            {
                case "apparel": case "outfit": case "outfits": return "apparel";
                case "food": case "food_restriction": return "food";
                case "drug": case "drugs": return "drug";
                case "reading": case "books": return "reading";
                default: throw new ToolException("kind must be apparel, food, drug or reading");
            }
        }

        static List<GamePolicy> AllPolicies(string k)
        {
            Game g = Current.Game;
            switch (k)
            {
                case "apparel": return g.outfitDatabase.AllOutfits.Cast<GamePolicy>().ToList();
                case "food": return g.foodRestrictionDatabase.AllFoodRestrictions.Cast<GamePolicy>().ToList();
                case "drug": return g.drugPolicyDatabase.AllPolicies.Cast<GamePolicy>().ToList();
                default: return g.readingPolicyDatabase.AllReadingPolicies.Cast<GamePolicy>().ToList();
            }
        }

        static GamePolicy FindPolicy(string k, string label)
        {
            var all = AllPolicies(k);
            GamePolicy p = all.FirstOrDefault(x => string.Equals(x.label, label, StringComparison.OrdinalIgnoreCase))
                       ?? all.FirstOrDefault(x => x.label.IndexOf(label, StringComparison.OrdinalIgnoreCase) >= 0);
            if (p == null) throw new ToolException("No " + k + " policy '" + label + "'. Policies: " + string.Join(", ", all.Select(x => x.label)));
            return p;
        }

        static GamePolicy PawnPolicy(Pawn p, string k)
        {
            switch (k)
            {
                case "apparel": return p.outfits?.CurrentApparelPolicy;
                case "food": return p.foodRestriction?.CurrentFoodPolicy;
                case "drug": return p.drugs?.CurrentPolicy;
                default: return p.reading?.CurrentPolicy;
            }
        }

        static Dictionary<string, object> DescribePolicy(string k, GamePolicy pol, bool full)
        {
            var d = new Dictionary<string, object> { { "label", pol.label } };
            var users = PawnsFinder.AllMaps_SpawnedPawnsInFaction(Faction.OfPlayer).Concat(PawnsFinder.AllMaps_PrisonersOfColonySpawned)
                .Where(p => PawnPolicy(p, k) == pol).Select(p => p.LabelShort).Distinct().ToList();
            d["used_by"] = users;
            ThingFilter f = (pol as ApparelPolicy)?.filter ?? (pol as FoodPolicy)?.filter ?? (pol as ReadingPolicy)?.defFilter;
            if (f != null)
            {
                var allowed = f.AllowedThingDefs.ToList();
                d["allows_count"] = allowed.Count;
                d["allows_sample"] = string.Join(", ", allowed.Take(full ? 60 : 12).Select(x => x.defName));
            }
            if (pol is DrugPolicy dp)
            {
                var entries = new List<object>();
                for (int i = 0; i < dp.Count; i++)
                {
                    DrugPolicyEntry e = dp[i];
                    if (!full && !e.allowedForJoy && !e.allowedForAddiction && !e.allowScheduled && e.takeToInventory == 0) continue;
                    entries.Add(new Dictionary<string, object>
                    {
                        { "drug", e.drug?.defName }, { "for_joy", e.allowedForJoy }, { "for_addiction", e.allowedForAddiction },
                        { "scheduled", e.allowScheduled }, { "days_frequency", e.daysFrequency }, { "take_to_inventory", e.takeToInventory },
                        { "only_if_mood_below", e.onlyIfMoodBelow }, { "only_if_joy_below", e.onlyIfJoyBelow }
                    });
                }
                d[full ? "entries" : "active_entries"] = entries;
            }
            return d;
        }

        static GamePolicy MakePolicy(string k)
        {
            Game g = Current.Game;
            switch (k)
            {
                case "apparel": return g.outfitDatabase.MakeNewOutfit();
                case "food": return g.foodRestrictionDatabase.MakeNewFoodRestriction();
                case "drug": return g.drugPolicyDatabase.MakeNewDrugPolicy();
                default: return g.readingPolicyDatabase.MakeNewReadingPolicy();
            }
        }

        static AcceptanceReport DeletePolicy(string k, GamePolicy pol)
        {
            Game g = Current.Game;
            switch (k)
            {
                case "apparel": return g.outfitDatabase.TryDelete((ApparelPolicy)pol);
                case "food": return g.foodRestrictionDatabase.TryDelete((FoodPolicy)pol);
                case "drug": return g.drugPolicyDatabase.TryDelete((DrugPolicy)pol);
                default: return g.readingPolicyDatabase.TryDelete((ReadingPolicy)pol);
            }
        }

        /// <summary>Shared create/copy/rename/delete. Returns null when the policy was deleted.</summary>
        static GamePolicy PolicyBasics(string k, Args a, List<string> done)
        {
            string label = a.ReqStr("policy");
            GamePolicy pol;
            if (a.Bool("create"))
            {
                if (AllPolicies(k).Any(x => string.Equals(x.label, label, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolException("A " + k + " policy named '" + label + "' already exists");
                pol = MakePolicy(k);
                pol.label = label;
                done.Add("created");
            }
            else pol = FindPolicy(k, label);

            if (a.Has("copy_from"))
            {
                string keep = pol.label;
                pol.CopyFrom(FindPolicy(k, a.Str("copy_from")));
                pol.label = keep;
                done.Add("copied from " + a.Str("copy_from"));
            }
            if (a.Bool("delete"))
            {
                AcceptanceReport r = DeletePolicy(k, pol);
                if (!r.Accepted) throw new ToolException("Cannot delete: " + r.Reason);
                done.Add("deleted " + pol.label);
                return null;
            }
            if (!string.IsNullOrWhiteSpace(a.Str("rename"))) { pol.label = a.Str("rename"); done.Add("renamed"); }
            return pol;
        }

        static object EditPolicy(Args a)
        {
            Util.Map();
            string k = NormKind(a.ReqStr("kind"));
            if (k == "drug") throw new ToolException("Use edit_drug_policy for drug policies.");
            var done = new List<string>();
            GamePolicy pol = PolicyBasics(k, a, done);
            if (pol == null) return string.Join(", ", done);
            ThingFilter f = (pol as ApparelPolicy)?.filter ?? (pol as FoodPolicy)?.filter ?? (pol as ReadingPolicy)?.defFilter;
            string mode = a.Str("mode");
            if (mode == "allow_all") { f.SetAllowAll(null); done.Add("allow all"); }
            else if (mode == "disallow_all") { f.SetDisallowAll(); done.Add("disallow all"); }
            if (!string.IsNullOrWhiteSpace(a.Str("allow"))) { ApplyFilterTokens(f, a.Str("allow"), true); done.Add("allowed " + a.Str("allow")); }
            if (!string.IsNullOrWhiteSpace(a.Str("disallow"))) { ApplyFilterTokens(f, a.Str("disallow"), false); done.Add("disallowed " + a.Str("disallow")); }
            var d = DescribePolicy(k, pol, true);
            d["changes"] = done;
            return d;
        }

        static object EditDrugPolicy(Args a)
        {
            Util.Map();
            var done = new List<string>();
            GamePolicy p0 = PolicyBasics("drug", a, done);
            if (p0 == null) return string.Join(", ", done);
            var pol = (DrugPolicy)p0;
            if (a.Has("drug"))
            {
                ThingDef drug = Util.Def<ThingDef>(a.Str("drug"));
                DrugPolicyEntry e;
                try { e = pol[drug]; } catch { e = null; }
                if (e == null) throw new ToolException(drug.defName + " is not in drug policies (not a drug?)");
                if (a.Has("for_joy")) e.allowedForJoy = a.Bool("for_joy");
                if (a.Has("for_addiction")) e.allowedForAddiction = a.Bool("for_addiction");
                if (a.Has("scheduled")) e.allowScheduled = a.Bool("scheduled");
                if (a.Has("days_frequency")) e.daysFrequency = Math.Max(0.1f, a.Float("days_frequency"));
                if (a.Has("take_to_inventory")) { e.takeToInventory = Math.Max(0, a.Int("take_to_inventory")); e.takeToInventoryTempBuffer = null; }
                if (a.Has("only_if_mood_below")) e.onlyIfMoodBelow = Math.Max(0f, Math.Min(1f, a.Float("only_if_mood_below")));
                if (a.Has("only_if_joy_below")) e.onlyIfJoyBelow = Math.Max(0f, Math.Min(1f, a.Float("only_if_joy_below")));
                done.Add("updated " + drug.defName);
            }
            var d = DescribePolicy("drug", pol, false);
            d["changes"] = done;
            return d;
        }

        // =================================================================== pawn settings & health

        static Pawn PawnArg(Args a, bool anyPawn = false)
        {
            Map map = Util.Map();
            Pawn p;
            if (a.Has("thing_id"))
            {
                p = Util.FindThingById(map, a.Int("thing_id")) as Pawn;
                if (p == null) throw new ToolException("Thing " + a.Int("thing_id") + " is not a pawn");
            }
            else if (a.Has("pawn"))
            {
                // Colonists first; for health and other any-pawn tools also prisoners, guests and downed enemies by name.
                try { p = Util.FindColonist(a.Str("pawn")); }
                catch (ToolException) { p = Util.FindAnyPawn(map, a.Str("pawn")); }
            }
            else throw new ToolException("Pass pawn or thing_id.");
            if (!anyPawn && !(p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony || p.IsSlaveOfColony))
                throw new ToolException(p.LabelShort + " is not yours (colonist, prisoner, slave or colony animal).");
            return p;
        }

        static object SetPawnSettings(Args a)
        {
            Pawn p = PawnArg(a);
            if (p.playerSettings == null) throw new ToolException(p.LabelShort + " has no player settings");
            var done = new List<string>();
            if (a.Has("medical_care"))
            {
                MedicalCareCategory c;
                switch (a.Str("medical_care").ToLowerInvariant())
                {
                    case "none": c = MedicalCareCategory.NoCare; break;
                    case "no_meds": c = MedicalCareCategory.NoMeds; break;
                    case "herbal": c = MedicalCareCategory.HerbalOrWorse; break;
                    case "normal": c = MedicalCareCategory.NormalOrWorse; break;
                    case "best": c = MedicalCareCategory.Best; break;
                    default: throw new ToolException("medical_care must be none, no_meds, herbal, normal or best");
                }
                p.playerSettings.medCare = c; done.Add("medical care " + c);
            }
            if (a.Has("self_tend")) { p.playerSettings.selfTend = a.Bool("self_tend"); done.Add("self-tend " + p.playerSettings.selfTend); }
            if (a.Has("hostility"))
            {
                HostilityResponseMode m;
                switch (a.Str("hostility").ToLowerInvariant())
                {
                    case "attack": m = HostilityResponseMode.Attack; break;
                    case "flee": m = HostilityResponseMode.Flee; break;
                    case "ignore": m = HostilityResponseMode.Ignore; break;
                    default: throw new ToolException("hostility must be attack, flee or ignore");
                }
                p.playerSettings.hostilityResponse = m; done.Add("hostility " + m);
            }
            if (a.Has("allowed_area"))
            {
                string name = a.Str("allowed_area");
                if (string.Equals(name, "unrestricted", StringComparison.OrdinalIgnoreCase) || name == "")
                { p.playerSettings.AreaRestrictionInPawnCurrentMap = null; done.Add("area unrestricted"); }
                else
                {
                    var areas = p.Map.areaManager.AllAreas.Where(x => x.AssignableAsAllowed()).ToList();
                    Area ar = areas.FirstOrDefault(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase));
                    if (ar == null) throw new ToolException("No allowed area '" + name + "'. Areas: " + string.Join(", ", areas.Select(x => x.Label)) + " (or 'unrestricted')");
                    p.playerSettings.AreaRestrictionInPawnCurrentMap = ar; done.Add("area " + ar.Label);
                }
            }
            if (done.Count == 0) throw new ToolException("Nothing to change. Pass medical_care, self_tend, hostility or allowed_area.");
            return p.LabelShort + ": " + string.Join(", ", done);
        }

        static object DescribeHealth(Pawn p)
        {
            var h = p.health;
            var conds = new List<object>();
            foreach (Hediff hd in h.hediffSet.hediffs)
            {
                if (!hd.Visible) continue;
                var d = new Dictionary<string, object> { { "label", Clean(hd.LabelCap) }, { "part", hd.Part?.Label ?? "whole body" } };
                try { d["severity"] = Math.Round(hd.Severity, 2); } catch { }
                try { if (hd.IsTended()) d["tended"] = true; } catch { }
                try { if (hd.TendableNow(false)) d["needs_tending"] = true; } catch { }
                try { if (hd.BleedRate > 0) d["bleeding_per_day"] = Math.Round(hd.BleedRate, 2); } catch { }
                try { if (hd.PainOffset > 0) d["pain"] = Math.Round(hd.PainOffset, 2); } catch { }
                try { if (hd.IsPermanent()) d["permanent"] = true; } catch { }
                try
                {
                    var imm = hd.TryGetComp<HediffComp_Immunizable>();
                    if (imm != null) { d["immunity"] = Math.Round(imm.Immunity, 2); d["note"] = "immunity must reach 1 before severity does"; }
                }
                catch { }
                conds.Add(d);
            }
            var caps = new Dictionary<string, object>();
            foreach (PawnCapacityDef c in DefDatabase<PawnCapacityDef>.AllDefs)
            {
                if (p.RaceProps.Humanlike ? !c.showOnHumanlikes : !c.showOnAnimals) continue;
                try { caps[c.defName] = Util.Pct(h.capacities.GetLevel(c)); } catch { }
            }
            var surg = new List<object>();
            for (int i = 0; i < h.surgeryBills.Count; i++)
            {
                Bill b = h.surgeryBills[i];
                surg.Add(new Dictionary<string, object> { { "index", i }, { "label", Clean(b.LabelCap) }, { "part", (b as Bill_Medical)?.Part?.Label }, { "suspended", b.suspended } });
            }
            return new Dictionary<string, object>
            {
                { "pawn", Clean(p.LabelShort) + " (" + p.thingIDNumber + ")" },
                { "summary_health_pct", Util.Pct(h.summaryHealth.SummaryHealthPercent) },
                { "downed", h.Downed }, { "in_pain_shock", h.InPainShock },
                { "pain_total", Math.Round(h.hediffSet.PainTotal, 2) }, { "bleeding_per_day", Math.Round(h.hediffSet.BleedRateTotal, 2) },
                { "needs_tending", h.HasHediffsNeedingTend(false) },
                { "medical_care", p.playerSettings?.medCare.ToString() }, { "self_tend", p.playerSettings?.selfTend },
                { "capacities_pct", caps }, { "conditions", conds }, { "surgeries", surg }
            };
        }

        static List<KeyValuePair<RecipeDef, List<BodyPartRecord>>> AvailableSurgeries(Pawn p)
        {
            var list = new List<KeyValuePair<RecipeDef, List<BodyPartRecord>>>();
            foreach (RecipeDef r in p.def.AllRecipes)
            {
                try
                {
                    if (!r.AvailableNow) continue;
                    if (r.targetsBodyPart)
                    {
                        var parts = r.Worker.GetPartsToApplyOn(p, r).Where(bp => r.AvailableOnNow(p, bp)).ToList();
                        if (parts.Count > 0) list.Add(new KeyValuePair<RecipeDef, List<BodyPartRecord>>(r, parts));
                    }
                    else if (r.AvailableOnNow(p, null)) list.Add(new KeyValuePair<RecipeDef, List<BodyPartRecord>>(r, null));
                }
                catch { }
            }
            return list;
        }

        static object AddSurgery(Args a)
        {
            Pawn p = PawnArg(a);
            string key = a.ReqStr("recipe");
            var avail = AvailableSurgeries(p);
            var match = avail.Where(x => string.Equals(x.Key.defName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(Clean(x.Key.LabelCap), key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
                throw new ToolException("'" + key + "' is not available on " + p.LabelShort + " now. Available: " + string.Join(", ", avail.Select(x => x.Key.defName)));
            RecipeDef r = match[0].Key;
            BodyPartRecord part = null;
            if (r.targetsBodyPart)
            {
                var parts = match[0].Value;
                string want = a.Str("part");
                if (string.IsNullOrEmpty(want))
                {
                    if (parts.Count == 1) part = parts[0];
                    else throw new ToolException("Pass part. Choices: " + string.Join(", ", parts.Select(x => x.Label).Distinct()));
                }
                else
                {
                    var hits = parts.Where(x => string.Equals(x.Label, want, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hits.Count == 0) hits = parts.Where(x => x.Label.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    if (hits.Count == 0) throw new ToolException("No part '" + want + "'. Choices: " + string.Join(", ", parts.Select(x => x.Label).Distinct()));
                    if (hits.Select(x => x.Label).Distinct().Count() > 1) throw new ToolException("'" + want + "' matches: " + string.Join(", ", hits.Select(x => x.Label).Distinct()));
                    part = hits[0];
                }
            }
            // sendMessages=false: the game would otherwise open a pausing message box about missing skills; it is reported here instead.
            Bill_Medical bill = HealthCardUtility.CreateSurgeryBill(p, r, part, null, false);
            if (bill == null) throw new ToolException("The game did not create the surgery bill (see get_messages).");
            string result = "Queued " + Clean(bill.LabelCap) + (part != null ? " on " + part.Label : "") + " for " + p.LabelShort +
                   ". It needs a doctor, a bed and: " + string.Join(", ", r.ingredients.Select(i => i.Summary));
            if (r.skillRequirements != null && r.skillRequirements.Count > 0)
            {
                var doctors = p.Map.mapPawns.FreeColonistsSpawned.Where(c => c != p && !c.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)).ToList();
                if (!doctors.Any(c => r.PawnSatisfiesSkillRequirements(c)))
                    result += "\nWARNING: nobody can do it. It needs " + string.Join(", ", r.skillRequirements.Select(sr => sr.Summary)) +
                              "; doctors: " + string.Join(", ", doctors.Select(c => c.LabelShort + " Medicine " + c.skills?.GetSkill(SkillDefOf.Medicine)?.Level)) + ".";
            }
            return result;
        }

        // =================================================================== bills

        static Dictionary<string, object> DescribeBill(Bill b, int i)
        {
            var d = new Dictionary<string, object>
            {
                { "index", i }, { "label", Clean(b.LabelCap) }, { "recipe", b.recipe?.defName }, { "suspended", b.suspended },
                { "radius", b.ingredientSearchRadius >= 999f ? "unlimited" : (object)Math.Round(b.ingredientSearchRadius) },
                { "skill_range", b.allowedSkillRange.min + "-" + b.allowedSkillRange.max },
                { "worker", b.PawnRestriction?.LabelShort ?? "any" },
                { "store", b.GetStoreMode()?.defName }
            };
            if (b is Bill_Production bp)
            {
                d["mode"] = bp.repeatMode == BillRepeatModeDefOf.RepeatCount ? "count " + bp.repeatCount
                          : bp.repeatMode == BillRepeatModeDefOf.TargetCount ? "until " + bp.targetCount : "forever";
                if (bp.repeatMode == BillRepeatModeDefOf.TargetCount)
                {
                    d["pause_when_satisfied"] = bp.pauseWhenSatisfied;
                    d["unpause_at"] = bp.unpauseWhenYouHave;
                    d["paused"] = bp.paused;
                }
            }
            try
            {
                var allowed = b.ingredientFilter.AllowedThingDefs.ToList();
                d["ingredients_allowed"] = allowed.Count <= 12 ? string.Join(", ", allowed.Select(x => x.defName)) : allowed.Count + " kinds";
            }
            catch { }
            return d;
        }

        static void SetStoreModeCompat(Bill b, BillStoreModeDef mode, object group)
        {
            // The parameter type changed between versions (SlotGroup vs ISlotGroup); bind at run time.
            MethodInfo m = b.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(x => x.Name == "SetStoreMode" && x.GetParameters().Length == 2);
            if (m == null) throw new ToolException("This RimWorld version has no Bill.SetStoreMode(mode, group)");
            m.Invoke(b, new[] { mode, group });
        }

        static object EditBill(Args a)
        {
            Map map = Util.Map();
            Thing t = Util.FindThingById(map, a.ReqInt("workbench_id"));
            if (!(t is IBillGiver giver)) throw new ToolException(t.LabelCap + " does not take bills");
            int i = a.ReqInt("index");
            if (i < 0 || i >= giver.BillStack.Count) throw new ToolException("No bill at index " + i + " (" + giver.BillStack.Count + " bills)");
            Bill b = giver.BillStack[i];
            var bp = b as Bill_Production;
            var done = new List<string>();

            if (a.Has("mode") || a.Has("count"))
            {
                if (bp == null) throw new ToolException("This bill has no repeat mode");
                string mode = a.Str("mode", bp.repeatMode == BillRepeatModeDefOf.RepeatCount ? "count" : bp.repeatMode == BillRepeatModeDefOf.TargetCount ? "until" : "forever").ToLowerInvariant();
                int count = Math.Max(1, a.Int("count", mode == "until" ? bp.targetCount : bp.repeatCount));
                switch (mode)
                {
                    case "count": bp.repeatMode = BillRepeatModeDefOf.RepeatCount; bp.repeatCount = count; break;
                    case "until": bp.repeatMode = BillRepeatModeDefOf.TargetCount; bp.targetCount = count; break;
                    case "forever": bp.repeatMode = BillRepeatModeDefOf.Forever; break;
                    default: throw new ToolException("mode must be forever, count or until");
                }
                done.Add("mode " + mode);
            }
            if (a.Has("pause_when_satisfied")) { if (bp == null) throw new ToolException("Not a production bill"); bp.pauseWhenSatisfied = a.Bool("pause_when_satisfied"); done.Add("pause_when_satisfied"); }
            if (a.Has("unpause_at")) { if (bp == null) throw new ToolException("Not a production bill"); bp.unpauseWhenYouHave = Math.Max(0, a.Int("unpause_at")); done.Add("unpause_at"); }
            if (a.Has("suspended")) { b.suspended = a.Bool("suspended"); done.Add(b.suspended ? "suspended" : "resumed"); }
            if (a.Has("radius")) { b.ingredientSearchRadius = Math.Max(3f, Math.Min(999f, a.Float("radius"))); done.Add("radius"); }
            if (a.Has("skill_min") || a.Has("skill_max"))
            {
                int lo = Math.Max(0, Math.Min(20, a.Int("skill_min", b.allowedSkillRange.min)));
                int hi = Math.Max(lo, Math.Min(20, a.Int("skill_max", b.allowedSkillRange.max)));
                b.allowedSkillRange = new IntRange(lo, hi); done.Add("skill " + lo + "-" + hi);
            }
            if (a.Has("worker"))
            {
                string w = a.Str("worker");
                if (string.Equals(w, "any", StringComparison.OrdinalIgnoreCase)) b.SetAnyPawnRestriction();
                else b.SetPawnRestriction(Util.FindColonist(w));
                done.Add("worker " + w);
            }
            if (a.Has("store"))
            {
                string s = a.Str("store");
                if (string.Equals(s, "best", StringComparison.OrdinalIgnoreCase)) SetStoreModeCompat(b, BillStoreModeDefOf.BestStockpile, null);
                else if (string.Equals(s, "floor", StringComparison.OrdinalIgnoreCase)) SetStoreModeCompat(b, BillStoreModeDefOf.DropOnFloor, null);
                else
                {
                    if (!(FindZone(map, s) is Zone_Stockpile sp)) throw new ToolException("'" + s + "' is not a stockpile zone");
                    SetStoreModeCompat(b, BillStoreModeDefOf.SpecificStockpile, sp.slotGroup);
                }
                done.Add("store " + s);
            }
            string im = a.Str("ingredients_mode");
            if (im == "allow_all") { b.ingredientFilter.SetAllowAll(null); done.Add("ingredients allow all"); }
            else if (im == "disallow_all") { b.ingredientFilter.SetDisallowAll(); done.Add("ingredients disallow all"); }
            if (!string.IsNullOrWhiteSpace(a.Str("ingredients_allow"))) { ApplyFilterTokens(b.ingredientFilter, a.Str("ingredients_allow"), true); done.Add("ingredients allowed"); }
            if (!string.IsNullOrWhiteSpace(a.Str("ingredients_disallow"))) { ApplyFilterTokens(b.ingredientFilter, a.Str("ingredients_disallow"), false); done.Add("ingredients disallowed"); }
            if (a.Has("move"))
            {
                int idx = giver.BillStack.IndexOf(b), n = giver.BillStack.Count;
                int offset;
                switch (a.Str("move").ToLowerInvariant())
                {
                    case "up": offset = -1; break;
                    case "down": offset = 1; break;
                    case "top": offset = -idx; break;
                    case "bottom": offset = n - 1 - idx; break;
                    default: throw new ToolException("move must be up, down, top or bottom");
                }
                for (int s = 0; s < Math.Abs(offset); s++) giver.BillStack.Reorder(b, Math.Sign(offset));
                done.Add("moved " + a.Str("move"));
            }
            if (done.Count == 0) throw new ToolException("Nothing to change.");
            var d = DescribeBill(b, giver.BillStack.IndexOf(b));
            d["changes"] = done;
            // Echo each requested ingredient: allowed yes/no ('117 kinds allowed' said nothing about the item asked for).
            var asked = new List<string>();
            foreach (string key in new[] { "ingredients_allow", "ingredients_disallow" })
                if (!string.IsNullOrWhiteSpace(a.Str(key)))
                    foreach (string tok in a.Str(key).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()))
                    {
                        ThingDef td = DefDatabase<ThingDef>.GetNamedSilentFail(tok);
                        ThingCategoryDef tc = td == null ? DefDatabase<ThingCategoryDef>.GetNamedSilentFail(tok) : null;
                        if (td != null) asked.Add(tok + ": " + (b.ingredientFilter.Allows(td) ? "allowed" : "NOT allowed") + (b.recipe.fixedIngredientFilter != null && !b.recipe.fixedIngredientFilter.Allows(td) ? " (this recipe never takes it)" : ""));
                        else if (tc != null) asked.Add(tok + " (category): " + tc.DescendantThingDefs.Count(x => b.ingredientFilter.Allows(x)) + " of " + tc.DescendantThingDefs.Count() + " allowed");
                        else asked.Add(tok + ": unknown def or category");
                    }
            if (asked.Count > 0) d["requested_ingredients"] = asked;
            return d;
        }

        // =================================================================== diagnostics

        static readonly MethodInfo CanConstructMI = typeof(GenConstruct).GetMethods(BindingFlags.Static | BindingFlags.Public)
            .Where(m => m.Name == "CanConstruct")
            .FirstOrDefault(m => { var ps = m.GetParameters(); return ps.Length >= 3 && ps[2].ParameterType == typeof(bool); });

        static string ConstructRefusal(Thing t, Pawn p)
        {
            if (CanConstructMI == null) return null;
            try
            {
                JobFailReason.Clear();
                var ps = CanConstructMI.GetParameters();
                var args = new object[ps.Length];
                args[0] = t; args[1] = p; args[2] = true;
                for (int i = 3; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType == typeof(bool) ? (object)false : null);
                bool ok = (bool)CanConstructMI.Invoke(null, args);
                if (ok) return null;
                return JobFailReason.HaveReason ? Clean(JobFailReason.Reason) : "the game refuses (no reason given: often reserved, forbidden, or unreachable)";
            }
            catch (Exception e) { return "check failed: " + e.GetType().Name; }
        }

        static object BlueprintStatus(Args a)
        {
            Map map = Util.Map();
            List<Thing> targets;
            if (a.Has("thing_id"))
            {
                Thing t = Util.FindThingById(map, a.Int("thing_id"));
                if (!(t is Blueprint) && !(t is Frame)) throw new ToolException(t.LabelCap + " is not a blueprint or frame");
                targets = new List<Thing> { t };
            }
            else
            {
                IEnumerable<Thing> all = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame));
                if (a.Has("x"))
                {
                    CellRect r = Util.ReadRect(a, 100000);
                    all = all.Where(t => r.Contains(t.Position));
                }
                targets = all.Where(t => t.Faction == Faction.OfPlayer && Policy.CanSee(map, t.Position)).Distinct().ToList();
                if (a.Has("def"))
                {
                    string want = a.Str("def");
                    targets = targets.Where(t => { BuildableDef bd = t.def.entityDefToBuild; return bd != null && (string.Equals(bd.defName, want, StringComparison.OrdinalIgnoreCase) || string.Equals(bd.label, want, StringComparison.OrdinalIgnoreCase)); }).ToList();
                    if (targets.Count == 0) return "No player blueprints or frames of " + want + " there.";
                }
            }
            if (targets.Count == 0) return "No player blueprints or frames there.";

            var colonists = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed && !p.Dead).ToList();
            var builders = colonists.Where(p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction) && p.workSettings != null && p.workSettings.WorkIsActive(WorkTypeDefOf.Construction)).ToList();
            builders.AddRange(Util.ColonyMechsFor(map, WorkTypeDefOf.Construction));   // Constructoids build with no work settings

            // Material stock on the map (one pass).
            var stock = new Dictionary<ThingDef, int[]>(); // total, allowed, allowed+reachable(by any builder or colonist)
            Pawn reacher = builders.FirstOrDefault() ?? colonists.FirstOrDefault();
            int limit = Math.Max(1, Math.Min(100, a.Int("limit", 25)));
            var needTotals = new Dictionary<ThingDef, int>();
            var details = new List<object>();
            int stuckNoMaterial = 0, blocked = 0, refused = 0, plantBlocked = 0;

            int[] Stock(ThingDef def)
            {
                if (stock.TryGetValue(def, out int[] s)) return s;
                s = new int[3];
                foreach (Thing it in map.listerThings.ThingsOfDef(def))
                {
                    if (!it.Spawned || it.Position.Fogged(map)) continue;
                    s[0] += it.stackCount;
                    if (it.IsForbidden(Faction.OfPlayer)) continue;
                    s[1] += it.stackCount;
                    if (reacher != null && reacher.CanReach(it, PathEndMode.ClosestTouch, Danger.Deadly)) s[2] += it.stackCount;
                }
                stock[def] = s;
                return s;
            }

            foreach (Thing t in targets)
            {
                List<ThingDefCountClass> cost = t is Frame fr ? fr.TotalMaterialCost() : ((Blueprint)t).TotalMaterialCost();
                var mats = new List<object>();
                bool missing = false;
                foreach (ThingDefCountClass c in cost)
                {
                    int delivered = t is Frame f2 ? f2.resourceContainer.TotalStackCountOfDef(c.thingDef) : 0;
                    int need = Math.Max(0, c.count - delivered);
                    if (need == 0) continue;
                    needTotals[c.thingDef] = (needTotals.TryGetValue(c.thingDef, out int nt) ? nt : 0) + need;
                    int[] s = Stock(c.thingDef);
                    if (s[2] < need) missing = true;
                    mats.Add(new Dictionary<string, object> { { "def", c.thingDef.defName }, { "needed", need }, { "on_map", s[0] }, { "allowed", s[1] }, { "reachable", s[2] } });
                }
                Thing blocker = null;
                try { blocker = GenConstruct.FirstBlockingThing(t, null); } catch { }
                string refusal = builders.Count > 0 ? ConstructRefusal(t, builders[0]) : null;
                // Plants in the footprint with no cut order block construction for good (builders only clear marked plants).
                var plantsHere = new List<string>();
                foreach (IntVec3 pc in t.OccupiedRect())
                    foreach (Thing pt in pc.GetThingList(map))
                        if (pt is Plant && map.designationManager.DesignationOn(pt, DesignationDefOf.CutPlant) == null && map.designationManager.DesignationOn(pt, DesignationDefOf.HarvestPlant) == null)
                        {
                            bool blocksIt; try { blocksIt = GenConstruct.BlocksConstruction(t, pt); } catch { blocksIt = true; }
                            if (blocksIt) plantsHere.Add(Clean(pt.LabelShort) + " (" + pt.thingIDNumber + ")");
                        }
                int plantsMarked = 0;
                if (plantsHere.Count > 0 && a.Bool("cut_plants", true)) plantsMarked = Builder.MarkBlockingPlants(map, t);
                if (plantsHere.Count > 0) plantBlocked++;
                if (missing) stuckNoMaterial++;
                if (blocker != null) blocked++;
                if (refusal != null) refused++;
                if (details.Count < limit)
                {
                    var d = new Dictionary<string, object>
                    {
                        { "id", t.thingIDNumber }, { "what", Clean(t.LabelCap) }, { "pos", Util.Cell(t.Position) },
                        { "kind", t is Frame ? "frame" : "blueprint" }
                    };
                    if (t is Frame f3) d["work_left"] = Math.Round(f3.WorkLeft);
                    if (mats.Count > 0) d["materials"] = mats;
                    if (blocker != null) d["blocked_by"] = Clean(blocker.LabelCap) + " (" + blocker.thingIDNumber + ") at " + Util.Cell(blocker.Position);
                    if (t.IsForbidden(Faction.OfPlayer)) d["forbidden"] = true;
                    if (refusal != null) d["first_builder_refusal"] = builders[0].LabelShort + ": " + refusal;
                    if (plantsHere.Count > 0) d["blocked_by_plants"] = string.Join(", ", plantsHere) + (plantsMarked > 0 ? ": cut orders added now" : ": no cut order; designate order=cut on them");
                    details.Add(d);
                }
            }

            var shortages = needTotals.Select(kv =>
            {
                int[] s = Stock(kv.Key);
                string verdict = s[2] >= kv.Value ? "ok" : s[0] >= kv.Value ? (s[1] >= kv.Value ? "SHORT: enough exists but some is unreachable" : "SHORT: enough exists but some is forbidden") : "SHORT: not enough on the map";
                return new Dictionary<string, object> { { "def", kv.Key.defName }, { "needed_all", kv.Value }, { "reachable", s[2] }, { "allowed", s[1] }, { "on_map", s[0] }, { "verdict", verdict } };
            }).OrderBy(d => (string)d["verdict"] == "ok" ? 1 : 0).ToList();

            var result = new Dictionary<string, object>
            {
                { "count", targets.Count },
                { "builders", builders.Select(p => p.LabelShort + " (Construction " + p.skills?.GetSkill(SkillDefOf.Construction)?.Level + ")").ToList() },
                { "no_builders", builders.Count == 0 ? "Nobody has Construction enabled: set_work_priority" : null },
                { "materials_summary", shortages },
                { "stuck_on_materials", stuckNoMaterial }, { "blocked_by_things", blocked }, { "refused_by_game", refused }, { "blocked_by_unmarked_plants", plantBlocked },
                { "details", details }
            };
            if (a.Bool("brief")) result.Remove("details");
            return result;
        }

        /// <summary>
        /// Whether the colony eats human meat without a fuss: a colonist with the Cannibal trait, or the primary
        /// ideoligion accepting or wanting cannibalism. Then human meat counts as food (Maw: 71 human meat were left out).
        /// </summary>
        public static bool ColonyEatsHumanMeat(Map map)
        {
            try
            {
                if (map.mapPawns.FreeColonistsSpawned.Any(p => p.story?.traits != null && p.story.traits.allTraits.Any(t => t.def.defName == "Cannibal"))) return true;
                Ideo ideo = Faction.OfPlayer.ideos?.PrimaryIdeo;
                if (ideo != null && ideo.PreceptsListForReading.Any(pr => pr.def.defName.StartsWith("Cannibalism_") &&
                        (pr.def.defName.Contains("Acceptable") || pr.def.defName.Contains("Preferred") || pr.def.defName.Contains("Required") || pr.def.defName.Contains("Strong"))))
                    return true;
            }
            catch { }
            return false;
        }

        /// <summary>One food count for check_colony, get_colony_overview and food_forecast (they used to disagree).</summary>
        public static float ColonyFood(Map map, out float meals, out float raw, out float other, out float forbidden, out float perDay, Dictionary<string, float> kinds = null)
        {
            meals = raw = other = forbidden = 0;
            bool humanOk = ColonyEatsHumanMeat(map);
            foreach (Thing t in map.listerThings.AllThings)
            {
                if (!t.Spawned || t.def.category != ThingCategory.Item || !t.def.IsNutritionGivingIngestible) continue;
                var ing = t.def.ingestible;
                if (ing == null || !ing.HumanEdible || t.def.IsCorpse || t.def.IsDrug) continue;
                if (t.Position.Fogged(map)) continue;
                if (!humanOk && FoodUtility.IsHumanlikeCorpseOrHumanlikeMeat(t, t.def)) continue;
                float n = t.GetStatValue(StatDefOf.Nutrition, true, -1) * t.stackCount;
                if (t.IsForbidden(Faction.OfPlayer)) { forbidden += n; continue; }
                if (ing.preferability >= FoodPreferability.MealAwful) meals += n;
                else if (ing.preferability == FoodPreferability.RawBad || ing.preferability == FoodPreferability.RawTasty) raw += n;
                else other += n;
                if (kinds != null) kinds[t.def.defName] = (kinds.TryGetValue(t.def.defName, out float k) ? k : 0) + t.stackCount;
            }
            var eaters = map.mapPawns.FreeColonistsSpawned.Concat(map.mapPawns.PrisonersOfColonySpawned).Where(p => p.needs?.food != null).ToList();
            perDay = eaters.Sum(p => p.needs.food.FoodFallPerTick) * GenDate.TicksPerDay;
            return meals + raw + other;
        }

        static object FoodDaysForOverview(Map map)
        {
            float total = ColonyFood(map, out _, out _, out _, out _, out float perDay);
            return perDay > 0 ? Math.Round(total / perDay, 1) : (object)null;
        }

        static object FoodForecast()
        {
            Map map = Util.Map();
            var kinds = new Dictionary<string, float>();
            float total = ColonyFood(map, out float meals, out float raw, out float other, out float forbidden, out float perDay, kinds);
            var eaters = map.mapPawns.FreeColonistsSpawned.Concat(map.mapPawns.PrisonersOfColonySpawned).Where(p => p.needs?.food != null).ToList();
            var zones = map.zoneManager.AllZones.OfType<Zone_Growing>().Select(z =>
            {
                var plants = z.Cells.Select(c => c.GetPlant(map)).Where(pl => pl != null && pl.def == z.GetPlantDefToGrow()).ToList();
                return new Dictionary<string, object>
                {
                    { "zone", z.label }, { "plant", z.GetPlantDefToGrow()?.defName }, { "cells", z.CellCount }, { "planted", plants.Count },
                    { "avg_growth_pct", plants.Count == 0 ? 0 : Util.Pct(plants.Average(pl => pl.Growth)) },
                    // Colonists harvest a zone's crop only when it is fully grown; 'harvestable' plants below that are not picked.
                    { "mature_ready", plants.Count(pl => pl.LifeStage == PlantLifeStage.Mature && pl.HarvestableNow) },
                    { "harvestable_early_not_picked", plants.Count(pl => pl.HarvestableNow && pl.LifeStage != PlantLifeStage.Mature) }
                };
            }).ToList();
            return new Dictionary<string, object>
            {
                { "nutrition_meals", Math.Round(meals, 1) }, { "nutrition_raw", Math.Round(raw, 1) }, { "nutrition_other", Math.Round(other, 1) },
                { "nutrition_forbidden", Math.Round(forbidden, 1) },
                { "eaters", eaters.Count }, { "need_per_day", Math.Round(perDay, 2) },
                { "days_left", perDay > 0 ? Math.Round(total / perDay, 1) : (object)null },
                { "human_meat_counted", ColonyEatsHumanMeat(map) },
                { "note", "Raw food usually needs cooking to avoid food poisoning and mood penalties; growing zones show future food." },
                { "items", kinds.OrderByDescending(kv => kv.Value).Take(15).ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                { "growing_zones", zones }
            };
        }
    }
}
