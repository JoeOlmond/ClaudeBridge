using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// DLC readouts and controls: Royalty (titles, favor, permits, psylink, psyfocus), Ideology (rituals and their
    /// readiness), Biotech (genes, xenotype, mechanitor bandwidth, control groups and work modes), Anomaly (monolith level,
    /// held entities, study), plus inspect_thing, a generic reader for any thing and its components (grav engines, mod buildings...).
    /// Actions such as starting a ritual, calling a permit or launching a gravship go through use_gizmo and the window tools.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> DlcTools()
        {
            yield return new Tool
            {
                Name = "inspect_thing",
                Description = "Everything readable about one thing or pawn (thing_id): the game's own inspect-pane text, its fields, and each component's fields " +
                              "(fuel, power, progress, containment, study, gravship parts, mod data...). Use when no specific tool covers it.",
                InputSchema = Schema.Of(Schema.Int("thing_id", "Thing id", true), Schema.Str("contains", "Only fields whose name contains this")),
                Handler = a =>
                {
                    Thing t = Util.FindThingById(Util.Map(), a.ReqInt("thing_id"));
                    string q = a.Str("contains");
                    var d = new Dictionary<string, object> { { "thing", Clean(t.LabelCap) + " (" + t.thingIDNumber + ")" }, { "def", t.def.defName }, { "class", t.GetType().Name } };
                    try { d["inspect"] = Clean(t.GetInspectString()); } catch { }
                    var itemNotes = ItemNotes.For(new[] { t });
                    if (itemNotes != null) d["item_notes"] = itemNotes.Values.First();
                    d["fields"] = ObjectFields(t, typeof(Thing), q);
                    if (t is ThingWithComps twc)
                    {
                        var comps = new Dictionary<string, object>();
                        foreach (ThingComp c in twc.AllComps)
                        {
                            var f = ObjectFields(c, typeof(ThingComp), q);
                            string key = c.GetType().Name;
                            if (comps.ContainsKey(key)) key += "#" + comps.Count;
                            if (f.Count > 0 || q == null) comps[key] = f;
                        }
                        d["comps"] = comps;
                    }
                    return d;
                }
            };

            yield return new Tool
            {
                Name = "get_royalty",
                Description = "Royalty for a pawn: titles per faction, favor (honor), permit points and permits (cooldowns), psylink level, psyfocus, " +
                              "neural heat and psychic sensitivity. Call permits with use_gizmo (the permit buttons on the pawn).",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id")),
                Handler = a =>
                {
                    if (!ModsConfig.RoyaltyActive) throw new ToolException("Royalty is not active.");
                    if (!a.Has("pawn") && !a.Has("thing_id"))
                    {
                        // No pawn: the colony's titles at a glance (used to error 'Pass pawn or thing_id').
                        Map m0 = Util.Map();
                        return new Dictionary<string, object>
                        {
                            { "colony_titles", PawnsFinder.AllMaps_FreeColonists.Where(x => x.royalty != null && x.royalty.AllTitlesForReading.Count > 0)
                                .Select(x => x.LabelShort + ": " + string.Join(", ", x.royalty.AllTitlesForReading.Select(t => Clean(t.def.LabelCap) + " [" + t.def.defName + "] (" + t.faction?.Name + ")"))).ToList() },
                            { "note", "Pass pawn= for favor, permits and psylink details." }
                        };
                    }
                    Pawn p = PawnArg(a, anyPawn: true);
                    var d = new Dictionary<string, object> { { "pawn", p.LabelShort } };
                    if (p.royalty != null)
                    {
                        // Label first: the defName can differ from what the game shows (Spiritfold read 'Yeoman' after a 'Novice' letter).
                        d["titles"] = p.royalty.AllTitlesForReading.Select(t => Clean(t.def.LabelCap) + " [" + t.def.defName + "] (" + t.faction?.Name + ")").ToList();
                        d["favor"] = Find.FactionManager.AllFactionsVisible.Where(f => p.royalty.GetFavor(f) > 0 || p.royalty.GetCurrentTitle(f) != null)
                            .ToDictionary(f => f.Name, f => (object)p.royalty.GetFavor(f));
                        d["permit_points"] = Find.FactionManager.AllFactionsVisible.Where(f => p.royalty.GetCurrentTitle(f) != null)
                            .ToDictionary(f => f.Name, f => (object)p.royalty.GetPermitPoints(f));
                        d["permits"] = p.royalty.AllFactionPermits.Select(fp => fp.Permit.defName + (fp.OnCooldown ? " (cooldown)" : "")).ToList();
                    }
                    d["psylink_level"] = PawnUtility.GetPsylinkLevel(p);
                    if (p.psychicEntropy != null)
                    {
                        if (p.psychicEntropy.CurrentPsyfocus >= 0) d["psyfocus_pct"] = Util.Pct(p.psychicEntropy.CurrentPsyfocus);
                        d["neural_heat"] = Math.Round(p.psychicEntropy.EntropyValue) + "/" + Math.Round(p.psychicEntropy.MaxEntropy);
                        d["psychic_sensitivity_pct"] = Util.Pct(p.psychicEntropy.PsychicSensitivity);
                    }
                    return d;
                }
            };

            yield return new Tool
            {
                Name = "royal_permits",
                Description = "Royal permits (Royalty tab -> Permits), as a player picks them: list every permit of a faction for a titled pawn with cost, " +
                              "prerequisite and whether it can be taken now; choose=<RoyalTitlePermitDef defName> takes one with the pawn's permit points " +
                              "(the 'Permit choice ready' alert). Use a permit later with use_gizmo on the pawn.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Titled colonist", true), Schema.Str("faction", "Faction name (default: the pawn's first title faction)"),
                    Schema.Str("choose", "Permit defName to take")),
                Handler = a =>
                {
                    if (!ModsConfig.RoyaltyActive) throw new ToolException("Royalty is not active.");
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    if (p.royalty == null || p.royalty.AllTitlesForReading.Count == 0) throw new ToolException(p.LabelShort + " has no royal title.");
                    Faction fac = a.Has("faction")
                        ? Find.FactionManager.AllFactions.FirstOrDefault(f => (f.Name ?? "").IndexOf(a.Str("faction"), StringComparison.OrdinalIgnoreCase) >= 0)
                        : p.royalty.AllTitlesForReading[0].faction;
                    if (fac == null) throw new ToolException("No faction '" + a.Str("faction") + "'.");
                    int points = p.royalty.GetPermitPoints(fac);
                    var owned = new HashSet<RoyalTitlePermitDef>(p.royalty.AllFactionPermits.Where(fp => fp.Faction == fac).Select(fp => fp.Permit));
                    RoyalTitleDef title = p.royalty.GetCurrentTitle(fac);
                    string Why(RoyalTitlePermitDef pd)
                    {
                        if (owned.Contains(pd)) return "owned";
                        if (pd.permitPointCost <= 0) return "granted by the title, not chosen";
                        if (pd.permitPointCost > points) return "needs " + pd.permitPointCost + " points (has " + points + ")";
                        if (pd.prerequisite != null && !owned.Contains(pd.prerequisite)) return "needs " + pd.prerequisite.defName + " first";
                        if (pd.minTitle != null && (title == null || title.seniority < pd.minTitle.seniority)) return "needs title " + Clean(pd.minTitle.LabelCap);
                        try { if (pd.faction != null && pd.faction != fac.def) return "other faction"; } catch { }
                        return null;
                    }
                    var perms = DefDatabase<RoyalTitlePermitDef>.AllDefs.Where(pd => { try { return pd.faction == null || pd.faction == fac.def; } catch { return true; } }).ToList();
                    if (a.Has("choose"))
                    {
                        RoyalTitlePermitDef pick = perms.FirstOrDefault(pd => string.Equals(pd.defName, a.Str("choose"), StringComparison.OrdinalIgnoreCase)
                                                                             || string.Equals(Clean(pd.LabelCap), a.Str("choose"), StringComparison.OrdinalIgnoreCase));
                        if (pick == null) throw new ToolException("No permit '" + a.Str("choose") + "' for " + fac.Name + ". Call without choose for the list.");
                        string why = Why(pick);
                        if (why != null) throw new ToolException("Cannot take " + pick.defName + ": " + why + ".");
                        CallBest(typeof(Pawn_RoyaltyTracker), p.royalty, "AddPermit", pick, fac);
                        return p.LabelShort + " took the permit " + Clean(pick.LabelCap) + " (" + pick.permitPointCost + " points; " + p.royalty.GetPermitPoints(fac) + " left).";
                    }
                    return new Dictionary<string, object>
                    {
                        { "pawn", p.LabelShort }, { "faction", fac.Name }, { "title", title == null ? null : Clean(title.LabelCap) }, { "permit_points", points },
                        { "permits", perms.Select(pd => { string w = Why(pd); return pd.defName + " (" + Clean(pd.LabelCap) + ", cost " + pd.permitPointCost + ")" + (w == null ? " AVAILABLE" : " [" + w + "]"); }).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "list_rituals",
                Description = "Ideology rituals and ceremonies of the player's ideoligions: whether one is due (obligations), anytime or not, time since last, " +
                              "repeat penalty. Start one with use_gizmo on its ritual spot/altar, then the ritual window (inspect_window / window_action).",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    if (!ModsConfig.IdeologyActive) throw new ToolException("Ideology is not active.");
                    var ideos = Faction.OfPlayer.ideos?.AllIdeos ?? Enumerable.Empty<Ideo>();
                    return ideos.Select(i => (object)new Dictionary<string, object>
                    {
                        { "ideo", i.name },
                        { "rituals", i.PreceptsListForReading.OfType<Precept_Ritual>().Select(r =>
                        {
                            var d = new Dictionary<string, object> { { "ritual", Clean(r.LabelCap) }, { "def", r.def.defName }, { "anytime", r.isAnytime } };
                            if (r.activeObligations != null && r.activeObligations.Count > 0) d["due_now"] = r.activeObligations.Count + " obligation(s)";
                            if (r.lastFinishedTick > 0) d["days_since_last"] = Math.Round(r.TicksSinceLastPerformed / (double)GenDate.TicksPerDay, 1);
                            if (r.RepeatPenaltyActive) d["repeat_penalty"] = r.RepeatPenaltyTimeLeft;
                            return (object)d;
                        }).ToList() }
                    }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "get_genes",
                Description = "Biotech genes of a pawn: xenotype, endogenes and xenogenes with label and active/overridden state. query_defs type=gene filter=<defName> gives a gene's full effect text.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id")),
                Handler = a =>
                {
                    Pawn p = PawnArg(a, anyPawn: true);
                    if (!ModsConfig.BiotechActive || p.genes == null) throw new ToolException("Biotech is not active or this pawn has no genes.");
                    string G(Gene g) => g.def.defName + " (" + g.def.label + ")" + (g.Active ? "" : g.Overridden ? " (overridden)" : " (inactive)");
                    return new Dictionary<string, object>
                    {
                        { "pawn", p.LabelShort }, { "xenotype", p.genes.XenotypeLabelCap },
                        { "endogenes", p.genes.Endogenes.Select(G).ToList() }, { "xenogenes", p.genes.Xenogenes.Select(G).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "list_mechs",
                Description = "Mechanitors and their mechs: bandwidth used/total, control groups with work mode and members, and the available work modes.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Map map = Util.Map();
                    if (!ModsConfig.BiotechActive) throw new ToolException("Biotech is not active.");
                    var res = map.mapPawns.FreeColonistsSpawned.Where(p => p.mechanitor != null).Select(p => (object)new Dictionary<string, object>
                    {
                        { "mechanitor", p.LabelShort }, { "bandwidth", p.mechanitor.UsedBandwidth + "/" + p.mechanitor.TotalBandwidth },
                        { "groups", p.mechanitor.controlGroups.Select(g => (object)new Dictionary<string, object>
                        {
                            { "index", g.Index }, { "work_mode", g.WorkMode?.defName },
                            { "mechs", g.MechsForReading.Select(m => m.LabelShort + " (" + m.thingIDNumber + ") " + Util.Pct(m.needs?.energy?.CurLevelPercentage ?? 0) + "% energy").ToList() }
                        }).ToList() }
                    }).ToList();
                    return new Dictionary<string, object> { { "mechanitors", res }, { "work_modes", DefDatabase<MechWorkModeDef>.AllDefs.Select(w => w.defName).ToList() } };
                }
            };

            yield return new Tool
            {
                Name = "set_mech_work_mode",
                Description = "Set a mechanitor's control group work mode (Work, Escort, Recharge, SelfShutdown...).",
                InputSchema = Schema.Of(Schema.Str("mechanitor", "Colonist name", true), Schema.Int("group", "Control group index", true), Schema.Str("mode", "MechWorkModeDef defName", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("mechanitor"));
                    if (p.mechanitor == null) throw new ToolException(p.LabelShort + " is not a mechanitor");
                    var g = p.mechanitor.controlGroups.FirstOrDefault(x => x.Index == a.ReqInt("group"));
                    if (g == null) throw new ToolException("No control group " + a.ReqInt("group") + ". Groups: " + string.Join(", ", p.mechanitor.controlGroups.Select(x => x.Index)));
                    MechWorkModeDef mode = Util.Def<MechWorkModeDef>(a.ReqStr("mode"));
                    g.SetWorkMode(mode);
                    return p.LabelShort + " group " + g.Index + ": " + mode.defName;
                }
            };

            yield return new Tool
            {
                Name = "get_anomaly",
                Description = "Anomaly state: monolith level, and every held entity (platform, containment strength, study progress, escaping). " +
                              "Change study/containment with use_gizmo on the entity or platform.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Map map = Util.Map();
                    if (!ModsConfig.AnomalyActive) throw new ToolException("Anomaly is not active.");
                    var anom = Find.Anomaly;
                    var held = new List<object>();
                    foreach (Building_HoldingPlatform pl in map.listerBuildings.AllBuildingsColonistOfClass<Building_HoldingPlatform>())
                    {
                        Pawn e = pl.HeldPawn;
                        var d = new Dictionary<string, object> { { "platform", pl.thingIDNumber }, { "pos", Util.Cell(pl.Position) }, { "entity", e == null ? null : e.LabelShort + " (" + e.thingIDNumber + ")" } };
                        try { d["containment_strength"] = Math.Round(pl.GetComp<CompEntityHolder>().ContainmentStrength); } catch { }
                        if (e != null)
                        {
                            var st = e.GetComp<CompStudiable>();
                            if (st != null) { d["study_enabled"] = st.studyEnabled; d["study_pct"] = Util.Pct(st.ProgressPercent); }
                            var tgt = e.GetComp<CompHoldingPlatformTarget>();
                            if (tgt != null) { d["containment_mode"] = tgt.containmentMode.ToString(); if (tgt.isEscaping) d["ESCAPING"] = true; }
                        }
                        held.Add(d);
                    }
                    return new Dictionary<string, object> { { "monolith_level", anom?.Level }, { "level_def", anom?.LevelDef?.defName }, { "held_entities", held } };
                }
            };
        }

        /// <summary>Readable fields of an object, walking base classes down to (not including) stopAt.</summary>
        static Dictionary<string, object> ObjectFields(object o, Type stopAt, string contains)
        {
            var d = new Dictionary<string, object>();
            for (Type t = o.GetType(); t != null && t != stopAt && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.Name.StartsWith("<") || d.ContainsKey(f.Name)) continue;
                    if (contains != null && f.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (typeof(Delegate).IsAssignableFrom(f.FieldType) || (f.FieldType.Namespace ?? "").StartsWith("UnityEngine")) continue;
                    object v;
                    try { v = FieldValue(f.GetValue(o)); } catch { continue; }
                    if (v != null) d[f.Name] = v;
                    else if (contains != null) { try { object raw = f.GetValue(o); if (raw != null) d[f.Name] = "<" + raw.GetType().Name + ">"; } catch { } }
                    if (d.Count >= 80) return d;
                }
            return d;
        }
    }
}
