using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Outside play: the New Colony screens, game options, mods and their settings, save files; non-blocking play;
    /// and debug-mode helpers for testing (spawn, incidents, heal, needs).
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> ShellTools()
        {
            yield return new Tool
            {
                Name = "colony_setup",
                Description = "Drive the New Colony screens step by step. action: start (from the main menu), status (current page, its settings and choices; " +
                              "the pawn page lists every candidate with skills, passions, traits and what they cannot do; ideology pages list memes and precepts), " +
                              "set (field + value on the current page: scenario name, storyteller/difficulty defName, seedString, planetCoverage, rainfall, " +
                              "temperature, population, selectedIdeo, ...; on the ideoligion pages ideo_name / ideo_adjective / ideo_member_name rename the faith), " +
                              "site (value = tile id, 'random', or a search such as 'biome:TemperateForest,river,hills:SmallHills,temp:12..25,growing:40,no_neighbors,no_pollution,tries:300'; 'search:...' for any biome; results show growing_days, winter_low_c, nearest_faction_base), " +
                              "randomize_pawn (index), swap_pawn (index with a left-behind pawn 'with'), " +
                              "set_xenotype (value = XenotypeDef defName or label, e.g. Dirtmole; index = one pawn, omitted = every slot incl. left-behind; rerolls them and later rerolls keep it), " +
                              "find_crew (rerolls and swaps pawns on the server until the selected crew covers the wanted skills and has no avoided traits: " +
                              "skills 'Construction:6,Plants:5,Cooking:5,Medicine:5,Shooting:5', avoid_traits, prefer_traits, min_age, attempts (max 25 per call; call again if finished=false)), " +
                              "set_memes (value = comma list of MemeDef defNames for the open meme dialog), " +
                              "new_ideo (fixed Custom page: make the new ideoligion and open the structure picker), open_memes (value Structure|Normal: reopen the meme picker), " +
                              "precept_options (ideoligion page: every issue with its precept choices, current and blocked marked; value filters by issue/precept name), " +
                              "set_precept (value = comma list of PreceptDef defNames; each replaces the precept of the same issue), next, back. " +
                              "After the last page the game generates the map; poll get_game_state.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "start", "status", "set", "site", "randomize_pawn", "swap_pawn", "set_xenotype", "find_crew", "set_memes", "new_ideo", "open_memes", "precept_options", "set_precept", "next", "back"),
                    Schema.Str("field", "Field name (set)"), Schema.Str("value", "Value (set), tile or search (site), meme defNames (set_memes)"),
                    Schema.Int("index", "Pawn index (randomize_pawn, swap_pawn)"), Schema.Int("with", "Other pawn index (swap_pawn)"),
                    Schema.Str("skills", "find_crew: wanted skills as Name:minLevel list (default Construction:6,Plants:5,Cooking:5,Medicine:5,Shooting:5)"),
                    Schema.Str("avoid_traits", "find_crew: traits to avoid, by defName, defName:degree (Industriousness:-2) or label (Slothful). Default Pyromaniac,Wimp,Slothful,DrugDesire,ChemicalFascination"),
                    Schema.Str("prefer_traits", "find_crew: traits that raise a pawn's score (same forms as avoid_traits), e.g. Psychopath,Bloodlust,Cannibal"),
                    Schema.Int("min_age", "find_crew: minimum age of selected pawns (default 18)"), Schema.Int("attempts", "find_crew: max rerolls per call (default 20, max 25)")),
                Handler = ColonySetup
            };

            yield return new Tool
            {
                Name = "list_options",
                Description = "Game options (Prefs) that can be read and set: autosave interval, run in background, pause on load, temperature units, volumes...",
                InputSchema = Schema.Of(),
                Handler = a => PrefProps().ToDictionary(p => p.Name, p => { try { return (object)p.GetValue(null)?.ToString(); } catch { return null; } })
            };

            yield return new Tool
            {
                Name = "set_option",
                Description = "Set a game option from list_options (name + value). Development mode cannot be changed by the bridge.",
                InputSchema = Schema.Of(Schema.Str("name", "Option name", true), Schema.Str("value", "New value", true)),
                Handler = a =>
                {
                    PropertyInfo p = PrefProps().FirstOrDefault(x => string.Equals(x.Name, a.ReqStr("name"), StringComparison.OrdinalIgnoreCase));
                    if (p == null) throw new ToolException("No option '" + a.ReqStr("name") + "'. Options: " + string.Join(", ", PrefProps().Select(x => x.Name)));
                    object v = ConvertValue(p.PropertyType, a.ReqStr("value"));
                    p.SetValue(null, v);
                    try { Prefs.Save(); } catch { }
                    return p.Name + " = " + p.GetValue(null);
                }
            };

            yield return new Tool
            {
                Name = "list_mods",
                Description = "Running mods in load order (name, packageId) and which have a settings page (open it with open_mod_settings).",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    var withSettings = new HashSet<ModContentPack>(LoadedModManager.ModHandles.Where(m => !string.IsNullOrEmpty(SafeSettingsCategory(m))).Select(m => m.Content));
                    return LoadedModManager.RunningModsListForReading.Select(m => (object)(m.Name + " [" + m.PackageIdPlayerFacing + "]" + (withSettings.Contains(m) ? " (settings)" : ""))).ToList();
                }
            };

            yield return new Tool
            {
                Name = "open_mod_settings",
                Description = "Open a mod's settings window (mod name or packageId). Then read/change it with inspect_window, set_window_text and window_action.",
                InputSchema = Schema.Of(Schema.Str("mod", "Mod name or packageId", true)),
                Handler = a =>
                {
                    string q = a.ReqStr("mod");
                    Mod m = LoadedModManager.ModHandles.FirstOrDefault(x => string.Equals(x.Content.Name, q, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Content.PackageIdPlayerFacing, q, StringComparison.OrdinalIgnoreCase))
                            ?? LoadedModManager.ModHandles.FirstOrDefault(x => x.Content.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (m == null || string.IsNullOrEmpty(SafeSettingsCategory(m))) throw new ToolException("No mod with settings matches '" + q + "' (list_mods).");
                    Find.WindowStack.Add(new Dialog_ModSettings(m));
                    return "Opened settings for " + m.Content.Name + ". Use list_windows.";
                }
            };

            yield return new Tool
            {
                Name = "get_mod_settings",
                AdminOnly = true,
                Description = "Read a mod's saved settings (the values behind its settings window): every field of its settings object.",
                InputSchema = Schema.Of(Schema.Str("mod", "Mod name or packageId", true)),
                Handler = a =>
                {
                    Mod m = ModArg(a.ReqStr("mod"));
                    object st = ReadMember(m, "modSettings");
                    if (st == null) throw new ToolException(m.Content.Name + " has no loaded settings object.");
                    return new Dictionary<string, object> { { "mod", m.Content.Name }, { "settings_class", st.GetType().Name }, { "fields", ObjectFields(st, typeof(ModSettings), null) } };
                }
            };

            yield return new Tool
            {
                Name = "set_mod_setting",
                AdminOnly = true,
                Description = "Change one field of a mod's settings (see get_mod_settings) and save it to disk. Values: true/false, numbers, enum names, defNames.",
                InputSchema = Schema.Of(Schema.Str("mod", "Mod name or packageId", true), Schema.Str("field", "Field name", true), Schema.Str("value", "New value", true)),
                Handler = a =>
                {
                    Mod m = ModArg(a.ReqStr("mod"));
                    object st = ReadMember(m, "modSettings");
                    if (st == null) throw new ToolException(m.Content.Name + " has no loaded settings object.");
                    if (m.Content.PackageIdPlayerFacing.IndexOf("claudebridge", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        (a.ReqStr("field").IndexOf("debug", StringComparison.OrdinalIgnoreCase) >= 0 || a.ReqStr("field").IndexOf("admin", StringComparison.OrdinalIgnoreCase) >= 0))
                        throw new ToolException("The bridge cannot change its own debug or admin permissions; the user sets it in the mod settings.");
                    FieldInfo f = null;
                    for (Type t = st.GetType(); t != null && f == null && t != typeof(ModSettings); t = t.BaseType)
                        f = t.GetField(a.ReqStr("field"), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (f == null) throw new ToolException("No field '" + a.ReqStr("field") + "'. Fields: " + string.Join(", ", ObjectFields(st, typeof(ModSettings), null).Keys));
                    f.SetValue(st, ConvertValue(f.FieldType, a.ReqStr("value")));
                    m.WriteSettings();
                    return m.Content.Name + ": " + f.Name + " = " + f.GetValue(st);
                }
            };

            yield return new Tool
            {
                Name = "manage_save",
                Description = "Rename or delete a save file (name from list_saves). Deleting cannot be undone and needs confirm=true.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "What to do", true, "rename", "delete"), Schema.Str("name", "Save name", true),
                    Schema.Str("new_name", "New name (rename)"), Schema.Bool("confirm", "Required for delete")),
                RunsOnMainThread = true,
                Handler = a =>
                {
                    string name = a.ReqStr("name");
                    FileInfo f = GenFilePaths.AllSavedGameFiles.FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x.Name), name, StringComparison.OrdinalIgnoreCase));
                    if (f == null) throw new ToolException("No save named '" + name + "' (list_saves).");
                    if (a.ReqStr("action") == "delete")
                    {
                        if (!a.Bool("confirm")) throw new ToolException("Deleting a save cannot be undone. Pass confirm=true if the user agreed.");
                        f.Delete();
                        return "Deleted save " + name;
                    }
                    string nn = a.ReqStr("new_name");
                    if (nn.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ToolException("Invalid characters in new_name");
                    string dest = GenFilePaths.FilePathForSavedGame(nn);
                    if (File.Exists(dest)) throw new ToolException("A save named '" + nn + "' already exists");
                    f.MoveTo(dest);
                    return "Renamed " + name + " to " + nn;
                }
            };

            yield return new Tool
            {
                Name = "play_start",
                Description = "Start the clock and return at once (no 45-second limit). Poll play_status (wait_seconds sleeps for you). Same stopping rules as play_for; " +
                              "play_for and play_start cannot overlap. hours is OPTIONAL: leave it out to run at the chosen speed with no stop time until an important letter, a dialog, or set_time paused stops it. Default speed is ultrafast (the fastest).",
                InputSchema = Schema.Of(
                    Schema.Num("hours", "In-game hours (0.1 to 240). Omit for no stop time (runs until stopped or an important event)"),
                    Schema.Enum("speed", "Speed (default ultrafast)", false, "normal", "fast", "superfast", "ultrafast"),
                    Schema.Bool("stop_on_events", "Stop on important letters (default true)")),
                Handler = a =>
                {
                    Util.Map();
                    bool openEnded = !a.Has("hours") || a.Float("hours") <= 0f;
                    float hours = openEnded ? OpenEndedHours : a.Float("hours");
                    if (!openEnded && (hours < 0.1f || hours > 240f)) throw new ToolException("hours must be between 0.1 and 240 (or omit hours for no stop time)");
                    if (playBusy != 0 || EventLog.PlayUntilTick >= 0)
                        return new Dictionary<string, object> { { "already_running", true }, { "status", CsPlayStatus(true) },
                            { "note", "A play_start/play_for run is already active, so nothing new was started. Keep polling play_status wait_seconds, or set_time paused to stop it." } };
                    AsyncPlayStartTick = Find.TickManager.TicksGame;
                    AsyncPlayStartSeq = EventLog.LatestSeq;
                    AsyncPlayStartMsg = MessageLog.LatestSeq;
                    AsyncPlayHours = hours;
                    EventLog.StopOnImportant = a.Bool("stop_on_events", true);
                    EventLog.PlayUntilTick = AsyncPlayStartTick + (int)(hours * GenDate.TicksPerHour);
                    EventLog.PlayDeadlineRealtime = -1f;
                    TimeSpeed want = ParseSpeed(a.Str("speed", "ultrafast"));
                    EventLog.SetSpeed(want);
                    AiLog.RunBegin(hours, Find.TickManager.CurTimeSpeed.ToString());
                    string spd = Find.TickManager.CurTimeSpeed == want ? "" : " NOTE: asked for " + want + " but the game is at " + Find.TickManager.CurTimeSpeed + "; this version refused the speed.";
                    return (openEnded ? "Running with no stop time (until an important event, a dialog, or set_time paused)" : "Running " + hours + " h") + " from " + Util.DateString() + " at " + Find.TickManager.CurTimeSpeed + ". Poll play_status." + spd;
                }
            };

            yield return new Tool
            {
                Name = "play_status",
                Description = "Progress of a play_start run: running or why it stopped, hours done, date, events and messages since it started. " +
                              "wait_seconds (max 40) sleeps inside the game until the run stops or the time is up, so one call replaces a polling loop. " +
                              "brief=true returns event labels and fewer messages only.",
                InputSchema = Schema.Of(
                    Schema.Int("wait_seconds", "Wait here up to this many seconds (0-40) for the run to stop"),
                    Schema.Bool("brief", "Short result: event labels only, at most 12 messages")),
                RunsOnMainThread = false, // waits on this (HTTP) thread, polls the main thread
                Handler = a =>
                {
                    int wait = Math.Max(0, Math.Min(40, a.Int("wait_seconds", 0)));
                    bool brief = a.Bool("brief");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    object res;
                    while (true)
                    {
                        res = MainThread.Invoke(() => CsPlayStatus(brief));
                        if (wait == 0 || sw.Elapsed.TotalSeconds >= wait) break;
                        var dres = res as Dictionary<string, object>;
                        if (dres == null || !"running".Equals(dres["state"])) break;
                        System.Threading.Thread.Sleep(500);
                    }
                    return res;
                }
            };

            // ------------------------------------------------------------- debug helpers

            yield return new Tool
            {
                Name = "spawn_thing",
                DevOnly = true,
                Description = "DEBUG: spawn items or a pawn kind near x,z: def (ThingDef or PawnKindDef defName), count, stuff, quality. For testing only.",
                InputSchema = Schema.Of(
                    Schema.Str("def", "ThingDef or PawnKindDef defName", true), Schema.Int("x", "x", true), Schema.Int("z", "z", true),
                    Schema.Int("count", "How many (default 1)"), Schema.Str("stuff", "Material defName"),
                    Schema.Enum("quality", "Quality", false, "awful", "poor", "normal", "good", "excellent", "masterwork", "legendary"),
                    Schema.Bool("player_faction", "Pawns join the colony (default false = no faction / wild)")),
                Handler = SpawnThing
            };

            yield return new Tool
            {
                Name = "trigger_incident",
                DevOnly = true,
                Description = "DEBUG: fire an incident on the current map (IncidentDef defName, e.g. RaidEnemy, TraderCaravanArrival, OrbitalTraderArrival, " +
                              "WandererJoin, Eclipse, HerdMigration). points = threat points (optional). Without def, lists incident defs.",
                InputSchema = Schema.Of(Schema.Str("def", "IncidentDef defName"), Schema.Num("points", "Threat points"),
                    Schema.Bool("force", "Fire even if the incident's conditions are not met (can create broken events)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    if (!a.Has("def")) return DefDatabase<IncidentDef>.AllDefs.Where(d => d.TargetAllowed(map)).Select(d => d.defName).OrderBy(s => s).ToList();
                    IncidentDef def = Util.Def<IncidentDef>(a.Str("def"));
                    IncidentParms parms = StorytellerUtility.DefaultParmsNow(def.category, map);
                    if (a.Has("points")) parms.points = a.Float("points");
                    if (!a.Bool("force") && !def.Worker.CanFireNow(parms))
                        throw new ToolException(def.defName + " cannot happen now (its conditions are not met, e.g. a needed building or relic is missing). " +
                                                "force=true fires it anyway, which can create a broken event.");
                    parms.forced = true;
                    bool ok = def.Worker.TryExecute(parms);
                    return ok ? "Fired " + def.defName : throw new ToolException(def.defName + " could not fire now (conditions not met).");
                }
            };

            yield return new Tool
            {
                Name = "heal_pawn",
                DevOnly = true,
                Description = "DEBUG: heal a pawn: all = remove every injury and disease (keeps permanent scars unless scars=true); otherwise fixes the worst condition.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id"), Schema.Bool("all", "Heal everything"), Schema.Bool("scars", "Also remove permanent scars")),
                Handler = a =>
                {
                    Pawn p = PawnArg(a, anyPawn: true);
                    if (!a.Bool("all"))
                    {
                        object r = CallBest(typeof(HealthUtility), null, "FixWorstHealthCondition", p);
                        return p.LabelShort + ": " + Clean(r?.ToString() ?? "nothing to fix");
                    }
                    var remove = p.health.hediffSet.hediffs.Where(h => h is Hediff_Injury && (a.Bool("scars") || !h.IsPermanent())
                                                                   || h.def.makesSickThought || h.def.lethalSeverity > 0 && !(h is Hediff_Injury)).ToList();
                    foreach (Hediff h in remove) p.health.RemoveHediff(h);
                    return p.LabelShort + ": removed " + remove.Count + " condition(s): " + string.Join(", ", remove.Select(h => h.def.defName).Distinct());
                }
            };

            yield return new Tool
            {
                Name = "set_need",
                DevOnly = true,
                Description = "DEBUG: set a pawn's need (Food, Rest, Joy, Mood, Beauty, Comfort...) to a percentage 0-100.",
                InputSchema = Schema.Of(Schema.Str("pawn", "Colonist name or id"), Schema.Int("thing_id", "Pawn id"), Schema.Str("need", "NeedDef defName", true), Schema.Num("pct", "0-100", true)),
                Handler = a =>
                {
                    Pawn p = PawnArg(a, anyPawn: true);
                    Need n = p.needs?.AllNeeds.FirstOrDefault(x => string.Equals(x.def.defName, a.ReqStr("need"), StringComparison.OrdinalIgnoreCase));
                    if (n == null) throw new ToolException("No need '" + a.ReqStr("need") + "'. Needs: " + string.Join(", ", p.needs?.AllNeeds.Select(x => x.def.defName) ?? new string[0]));
                    n.CurLevelPercentage = Math.Max(0f, Math.Min(1f, a.Float("pct") / 100f));
                    return p.LabelShort + ": " + n.def.defName + " = " + Util.Pct(n.CurLevelPercentage) + "%";
                }
            };
        }

        // =================================================================== helpers

        static int AsyncPlayStartTick = -1, AsyncPlayStartSeq, AsyncPlayStartMsg;
        static float AsyncPlayHours;
        const float OpenEndedHours = 2000f;

        static string SafeSettingsCategory(Mod m) { try { return m.SettingsCategory(); } catch { return null; } }

        static Mod ModArg(string q)
        {
            Mod m = LoadedModManager.ModHandles.FirstOrDefault(x => string.Equals(x.Content.Name, q, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Content.PackageIdPlayerFacing, q, StringComparison.OrdinalIgnoreCase))
                    ?? LoadedModManager.ModHandles.FirstOrDefault(x => x.Content.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (m == null) throw new ToolException("No loaded mod matches '" + q + "' (list_mods).");
            return m;
        }

        static IEnumerable<PropertyInfo> PrefProps() =>
            typeof(Prefs).GetProperties(BindingFlags.Static | BindingFlags.Public)
                .Where(p => p.CanRead && p.CanWrite && p.GetSetMethod() != null && p.Name != "DevMode" && p.Name != "TestMapSizes" &&
                            (p.PropertyType == typeof(bool) || p.PropertyType == typeof(int) || p.PropertyType == typeof(float) || p.PropertyType == typeof(string) || p.PropertyType.IsEnum));

        static object ConvertValue(Type t, string v)
        {
            try
            {
                if (t == typeof(string)) return v;
                if (t == typeof(bool)) return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";
                if (t == typeof(int)) return int.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                if (t == typeof(float)) return float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                if (t.IsEnum) return Enum.Parse(t, v, true);
                if (typeof(Def).IsAssignableFrom(t))
                {
                    Def d = GenDefDatabase.GetDefSilentFail(t, v, false);
                    if (d == null) throw new ToolException("No " + t.Name + " '" + v + "'. Options: " + string.Join(", ", GenDefDatabase.GetAllDefsInDatabaseForDef(t).Select(x => x.defName).Take(60)));
                    return d;
                }
            }
            catch (ToolException) { throw; }
            catch (Exception e) { throw new ToolException("Cannot convert '" + v + "' to " + t.Name + ": " + e.Message + (t.IsEnum ? ". Values: " + string.Join(", ", Enum.GetNames(t)) : "")); }
            throw new ToolException("Fields of type " + t.Name + " cannot be set this way.");
        }

        /// <summary>Call the overload of a method whose leading parameters accept these arguments, filling the rest with defaults.</summary>
        static object CallBest(Type type, object target, string name, params object[] leading)
        {
            var flags = (target == null ? BindingFlags.Static : BindingFlags.Instance) | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (MethodInfo m in type.GetMethods(flags).Where(x => x.Name == name).OrderBy(x => x.GetParameters().Length))
            {
                var ps = m.GetParameters();
                if (ps.Length < leading.Length) continue;
                bool ok = true;
                var args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    if (i < leading.Length)
                    {
                        if (leading[i] != null && !ps[i].ParameterType.IsInstanceOfType(leading[i])) { ok = false; break; }
                        args[i] = leading[i];
                    }
                    else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                    else if (!ps[i].ParameterType.IsValueType) args[i] = null;
                    else { ok = false; break; }
                }
                if (!ok) continue;
                try { return m.Invoke(target, args); }
                catch (TargetInvocationException e) { throw new ToolException(name + " failed: " + (e.InnerException?.Message ?? e.Message)); }
            }
            throw new ToolException("This RimWorld version has no usable " + type.Name + "." + name);
        }

        static Page CurrentPage()
        {
            var wins = Find.WindowStack?.Windows;
            if (wins == null) return null;
            for (int i = wins.Count - 1; i >= 0; i--) if (wins[i] is Page p) return p;
            return null;
        }

        // =================================================================== colony setup helpers (v0.10)

        static int CsSkillLevel(Pawn p, string skill)
        {
            SkillDef def = DefDatabase<SkillDef>.GetNamedSilentFail(skill);
            SkillRecord r = def == null || p.skills == null ? null : p.skills.GetSkill(def);
            if (r == null || r.TotallyDisabled) return -1;
            return r.Level;
        }

        static string CsSkillText(Pawn p, string skill)
        {
            SkillDef def = DefDatabase<SkillDef>.GetNamedSilentFail(skill);
            SkillRecord r = def == null || p.skills == null ? null : p.skills.GetSkill(def);
            if (r == null) return "?";
            if (r.TotallyDisabled) return "X";
            return r.Level + (r.passion == Passion.Major ? "**" : r.passion == Passion.Minor ? "*" : "");
        }

        static double CsSkillScore(Pawn p, string skill, int min)
        {
            SkillDef def = DefDatabase<SkillDef>.GetNamedSilentFail(skill);
            SkillRecord r = def == null || p.skills == null ? null : p.skills.GetSkill(def);
            if (r == null || r.TotallyDisabled) return -3;
            double passion = r.passion == Passion.Major ? 2.5 : r.passion == Passion.Minor ? 1 : 0;
            return Math.Min(r.Level, min + 3) + passion;
        }

        static Dictionary<string, object> CsPawnSetupInfo(Pawn x, int i, int selectedCount)
        {
            var skills = new Dictionary<string, object>();
            foreach (SkillDef sd in DefDatabase<SkillDef>.AllDefs) skills[sd.defName] = CsSkillText(x, sd.defName);
            string incapable = null;
            try { incapable = x.story.DisabledWorkTagsBackstoryAndTraits.ToString(); } catch { }
            return new Dictionary<string, object>
            {
                { "i", i }, { "selected", i < selectedCount }, { "name", x.Name == null ? null : x.Name.ToStringFull },
                { "age", x.ageTracker == null ? 0 : x.ageTracker.AgeBiologicalYears },
                { "xenotype", x.genes == null ? null : x.genes.XenotypeLabelCap.ToString() },
                { "title", x.story == null ? null : x.story.TitleCap.ToString() },
                { "traits", x.story == null || x.story.traits == null ? null : x.story.traits.allTraits.Select(t =>
                    {
                        string key = t.def.defName + (t.Degree != 0 ? ":" + t.Degree : "");
                        string lbl = null; try { lbl = t.Label; } catch { }
                        return string.IsNullOrEmpty(lbl) || string.Equals(lbl, t.def.defName, StringComparison.OrdinalIgnoreCase) ? key : key + " (" + lbl + ")";
                    }).ToList() },
                { "skills", skills }, { "incapable_of", incapable },
                // 0.13.3: name the body part ("Removed" alone said nothing: it was a missing finger/toe).
                { "conditions", x.health == null ? null : x.health.hediffSet.hediffs.Where(h => h.Visible).Select(h => h.LabelCap.ToString() + (h.Part != null ? " (" + h.Part.Label + ")" : "")).ToList() }
            };
        }

        static object CsFindCrew(Args a, Page p)
        {
            if (!(p is Page_ConfigureStartingPawns)) throw new ToolException("Not on the pawn page.");
            var gi = Find.GameInitData;
            int count = gi.startingPawnCount;
            var need = new Dictionary<string, int>();
            foreach (string part in a.Str("skills", "Construction:6,Plants:5,Cooking:5,Medicine:5,Shooting:5").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split(':');
                string name = kv[0].Trim();
                if (DefDatabase<SkillDef>.GetNamedSilentFail(name) == null) throw new ToolException("No skill '" + name + "'. Skills: " + string.Join(", ", DefDatabase<SkillDef>.AllDefs.Select(x => x.defName)));
                need[name] = kv.Length > 1 ? int.Parse(kv[1].Trim()) : 5;
            }
            var avoid = new HashSet<string>(a.Str("avoid_traits", "Pyromaniac,Wimp,Slothful,DrugDesire,ChemicalFascination")
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
            int minAge = a.Int("min_age", 18);
            // 0.13.3: at most 25 rerolls and 3 s per call. Each reroll generates a pawn and renders its portrait; 150 of them
            // back to back inside one frame preceded a VK_ERROR_DEVICE_LOST crash on 1.7 (2026-11-28). Call again to continue.
            int attempts = Math.Max(1, Math.Min(25, a.Int("attempts", 20)));
            var prefer = new HashSet<string>(a.Str("prefer_traits", "")
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
            Func<Pawn, bool> bad = x => (x.ageTracker != null && x.ageTracker.AgeBiologicalYears < minAge)
                                        || (x.story != null && x.story.traits != null && x.story.traits.allTraits.Any(t => CsTraitAvoided(t, avoid)));
            Func<Pawn, double> score = x => need.Sum(kv => CsSkillScore(x, kv.Key, kv.Value))
                                            + (prefer.Count == 0 || x.story == null || x.story.traits == null ? 0 : 4 * x.story.traits.allTraits.Count(t => CsTraitAvoided(t, prefer)));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int used = 0;
            bool success = false, timeUp = false;
            List<string> unmet = new List<string>(), prefMissing = new List<string>();
            Func<Pawn, string, bool> HasTrait = (x, pt) => x.story != null && x.story.traits != null && x.story.traits.allTraits.Any(t => CsTraitAvoided(t, new HashSet<string>(new[] { pt }, StringComparer.OrdinalIgnoreCase)));
            while (true)
            {
                var sel = Enumerable.Range(0, count).Select(i => gi.startingAndOptionalPawns[i]).ToList();
                unmet = need.Where(kv => !sel.Any(x => !bad(x) && CsSkillLevel(x, kv.Key) >= kv.Value)).Select(kv => kv.Key).ToList();
                int haulers = sel.Count(x => !x.WorkTypeIsDisabled(WorkTypeDefOf.Hauling) && !x.WorkTypeIsDisabled(WorkTypeDefOf.Cleaning));
                // Preferred traits are goals too (0.13.4): each one must appear in the crew, or attempts run out.
                prefMissing = prefer.Where(pt => !sel.Any(x => HasTrait(x, pt))).ToList();
                if (unmet.Count == 0 && prefMissing.Count == 0 && !sel.Any(bad) && haulers >= Math.Min(2, count)) { success = true; break; }
                if (used >= attempts) break;
                if (sw.Elapsed.TotalSeconds > 3) { timeUp = true; break; }
                // Replace the pawn that adds the least: bad pawns first, then those who uniquely cover nothing, then the lowest score.
                int victim = -1;
                double best = double.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    Pawn x = sel[i];
                    int unique = need.Count(kv => CsSkillLevel(x, kv.Key) >= kv.Value && !sel.Any(y => y != x && !bad(y) && CsSkillLevel(y, kv.Key) >= kv.Value))
                               + prefer.Count(pt => HasTrait(x, pt) && !sel.Any(y => y != x && HasTrait(y, pt)));
                    double value = (bad(x) ? -1000 : 0) + unique * 100 + score(x);
                    if (value < best) { best = value; victim = i; }
                }
                int swapWith = -1;
                double swapScore = score(sel[victim]);
                for (int j = count; j < gi.startingAndOptionalPawns.Count; j++)
                {
                    Pawn y = gi.startingAndOptionalPawns[j];
                    if (bad(y)) continue;
                    double sc = score(y);
                    if (sc > swapScore + 1) { swapScore = sc; swapWith = j; }
                }
                if (swapWith >= 0)
                {
                    Pawn tmp = gi.startingAndOptionalPawns[victim];
                    gi.startingAndOptionalPawns[victim] = gi.startingAndOptionalPawns[swapWith];
                    gi.startingAndOptionalPawns[swapWith] = tmp;
                }
                else CallBest(typeof(StartingPawnUtility), null, "RandomizePawn", victim);
                used++;
            }
            var crewNow = Enumerable.Range(0, count).Select(i => gi.startingAndOptionalPawns[i]).ToList();
            var crewWarnings = new List<string>();
            foreach (WorkTypeDef wt in new[] { WorkTypeDefOf.Firefighter, WorkTypeDefOf.Hauling, WorkTypeDefOf.Cleaning, WorkTypeDefOf.Doctor,
                         DefDatabase<WorkTypeDef>.GetNamedSilentFail("Cooking"), DefDatabase<WorkTypeDef>.GetNamedSilentFail("Construction"),
                         DefDatabase<WorkTypeDef>.GetNamedSilentFail("Growing"), DefDatabase<WorkTypeDef>.GetNamedSilentFail("Warden") })
            {
                if (wt == null) continue;
                int able = crewNow.Count(x => !x.WorkTypeIsDisabled(wt));
                if (able == 0) crewWarnings.Add("nobody can do " + wt.labelShort);
                else if (able == 1 && count > 2 && (wt == WorkTypeDefOf.Hauling || wt == WorkTypeDefOf.Firefighter)) crewWarnings.Add("only one pawn can do " + wt.labelShort);
            }
            foreach (Pawn x in crewNow)
            {
                var cant = new[] { WorkTypeDefOf.Hauling, WorkTypeDefOf.Cleaning, WorkTypeDefOf.Firefighter }.Where(w => x.WorkTypeIsDisabled(w)).Select(w => w.labelShort).ToList();
                if (cant.Count >= 2) crewWarnings.Add((x.Name?.ToStringShort ?? "?") + " cannot do " + string.Join(", ", cant));
            }
            return new Dictionary<string, object>
            {
                { "success", success }, { "finished", success }, { "attempts_used", used },
                { "unmet_skills", unmet }, { "wanted", need.Select(kv => kv.Key + ":" + kv.Value).ToList() },
                { "preferred_traits_found", prefer.Where(pt => crewNow.Any(x => HasTrait(x, pt))).ToList() },
                { "preferred_traits_missing", prefer.Where(pt => !crewNow.Any(x => HasTrait(x, pt))).ToList() },
                { "crew_warnings", crewWarnings },
                { "crew", Enumerable.Range(0, count).Select(i => (object)CsPawnSetupInfo(gi.startingAndOptionalPawns[i], i, count)).ToList() },
                { "note", success ? "Crew meets every wanted skill with no avoided trait. Read the crew entries before accepting." :
                          "Not matched yet (" + (timeUp ? "3 s budget" : "25 rerolls per call") + "); call find_crew again to keep going, relax skills, or accept the best." }
            };
        }

        // Matches a trait against an avoid list by defName ("Industriousness"), defName:degree ("Industriousness:-2") or degree label ("Slothful").
        static bool CsTraitAvoided(Trait t, HashSet<string> avoid)
        {
            if (avoid.Contains(t.def.defName)) return true;
            if (avoid.Contains(t.def.defName + ":" + t.Degree)) return true;
            string label = null;
            try { label = t.Label; } catch { }
            if (!string.IsNullOrEmpty(label) && avoid.Contains(label)) return true;
            try { var dd = t.CurrentData; if (dd != null && !string.IsNullOrEmpty(dd.label) && avoid.Contains(dd.label)) return true; } catch { }
            return false;
        }

        static Dictionary<string, object> CsTileInfo(PlanetTile tile)
        {
            var d = new Dictionary<string, object> { { "tile", (int)tile } };
            object t = null;
            try { t = Find.WorldGrid[tile]; } catch { }
            try { d["biome"] = Find.WorldGrid[tile].PrimaryBiome == null ? null : Find.WorldGrid[tile].PrimaryBiome.defName; } catch { }
            if (t != null)
            {
                try { object h = ReadMember(t, "hilliness"); if (h != null) d["hilliness"] = h.ToString(); } catch { }
                try
                {
                    // Rivers are a field in some versions and a property (possibly on a base class) in others: scan every member whose name mentions "river".
                    bool found = false, hasRiver = false;
                    var seen = new List<string>();
                    for (Type tt = t.GetType(); tt != null && !found; tt = tt.BaseType)
                    {
                        foreach (FieldInfo fi in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                            if (fi.Name.IndexOf("river", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                seen.Add(fi.Name);
                                var coll = fi.GetValue(t) as System.Collections.ICollection;
                                if (coll != null) { found = true; hasRiver = coll.Count > 0; break; }
                            }
                        if (found) break;
                        foreach (PropertyInfo pi in tt.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                            if (pi.Name.IndexOf("river", StringComparison.OrdinalIgnoreCase) >= 0 && pi.GetIndexParameters().Length == 0)
                            {
                                seen.Add(pi.Name);
                                object pv = null; try { pv = pi.GetValue(t, null); } catch { }
                                // 1.7: SurfaceTile.Rivers is an enumerable, not an ICollection (0.13.3).
                                if (pv is System.Collections.IEnumerable en && !(pv is string)) { found = true; hasRiver = en.Cast<object>().Any(); break; }
                                if (pv == null && pi.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(pi.PropertyType)) { found = true; hasRiver = false; break; }
                            }
                    }
                    if (found) d["river"] = hasRiver;
                    else d["river_unreadable"] = "no readable river member on " + t.GetType().Name + (seen.Count > 0 ? " (saw: " + string.Join(", ", seen) + ")" : "");
                }
                catch { }
                try { object tv = ReadMember(t, "temperature"); if (tv != null) d["avg_temp_c"] = tv; } catch { }
                try { object rf = ReadMember(t, "rainfall"); if (rf != null) d["rainfall_mm"] = rf; } catch { }
                try { object pv = ReadMember(t, "pollution"); if (pv is float pf) d["pollution_pct"] = Math.Round(pf * 100); } catch { }
            }
            // 0.13.4: what the site page shows before 'next' asks for confirmation.
            try { d["growing_days"] = GenTemperature.TwelfthsInAverageTemperatureRange(tile, 6f, 42f).Count * 5; } catch { }
            try { d["winter_low_c"] = Math.Round(GenTemperature.MinTemperatureAtTile(tile)); d["summer_high_c"] = Math.Round(GenTemperature.MaxTemperatureAtTile(tile)); } catch { }
            try
            {
                float best = float.MaxValue; string who = null;
                foreach (Settlement s in Find.WorldObjects.Settlements)
                {
                    if (s.Faction == null || s.Faction.IsPlayer) continue;
                    float dist = Find.WorldGrid.ApproxDistanceInTiles(tile, s.Tile);
                    if (dist < best) { best = dist; who = Clean(s.LabelCap) + " (" + Clean(s.Faction.Name) + ")"; }
                }
                if (who != null) { d["nearest_faction_base_tiles"] = Math.Round(best, 1); d["nearest_faction_base"] = who; d["near_faction_base"] = best <= 8f; }
            }
            catch { }
            return d;
        }

        static bool CsNum(Dictionary<string, object> info, string key, out double v)
        {
            v = 0;
            return info.TryGetValue(key, out object o) && o != null && double.TryParse(Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v);
        }

        static object CsIdeoSummary(Page p)
        {
            Ideo ideo = CsFindIdeo(p);
            if (ideo == null) return null;
            return new Dictionary<string, object>
            {
                { "name", ideo.name }, { "memes", ideo.memes.Select(m => m.defName).ToList() },
                { "precepts", ideo.PreceptsListForReading.Select(pr => pr.def.defName + ": " + pr.Label).ToList() }
            };
        }

        // 0.13.3: precept editing on the ideoligion pages (what the player does with the precept boxes on Customize).
        static List<MemeDef> CsMemeList(object o, string field)
        {
            try { return ReadMember(o, field) as List<MemeDef>; } catch { return null; }
        }

        static string CsPreceptBlocked(Ideo ideo, PreceptDef def)
        {
            var req = CsMemeList(def, "requiredMemes");
            if (req != null && req.Count > 0 && !req.Any(m => ideo.memes.Contains(m)))
                return "needs one of the memes " + string.Join("/", req.Select(m => m.defName));
            foreach (MemeDef m in ideo.memes)
            {
                // A meme can demand one precept out of a group (Pain is virtue -> Pain_Idealized); replacing it would break the meme.
                object ro = null; try { ro = ReadMember(m, "requireOne"); } catch { }
                if (ro is System.Collections.IEnumerable groups)
                    foreach (object g in groups)
                    {
                        var list = (g as System.Collections.IEnumerable)?.Cast<object>().OfType<PreceptDef>().ToList();
                        if (list == null || list.Count == 0 || list.Contains(def)) continue;
                        if (def.issue != null && list.Any(x => x.issue == def.issue) && ideo.PreceptsListForReading.Any(pr => list.Contains(pr.def)))
                            return "meme " + m.defName + " requires one of " + string.Join("/", list.Select(x => x.defName));
                    }
            }
            return null;
        }

        static object CsPreceptOptions(Ideo ideo, string filter)
        {
            var rows = new List<object>();
            var issues = DefDatabase<IssueDef>.AllDefs.Where(i => DefDatabase<PreceptDef>.AllDefs.Any(d => d.issue == i && d.visible)).ToList();
            foreach (IssueDef issue in issues)
            {
                if (!string.IsNullOrEmpty(filter) && issue.defName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && !DefDatabase<PreceptDef>.AllDefs.Any(d => d.issue == issue && d.defName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                var cur = ideo.PreceptsListForReading.Where(pr => pr.def.issue == issue).Select(pr => pr.def.defName).ToList();
                if (cur.Count == 0 && string.IsNullOrEmpty(filter)) continue;
                var opts = DefDatabase<PreceptDef>.AllDefs.Where(d => d.issue == issue && d.visible).Select(d =>
                {
                    string why = CsPreceptBlocked(ideo, d);
                    return d.defName + (cur.Contains(d.defName) ? " [current]" : "") + (why != null ? " [blocked: " + why + "]" : "");
                }).ToList();
                rows.Add(issue.defName + ": " + string.Join(", ", opts));
            }
            return rows;
        }

        static object CsSetPrecepts(Ideo ideo, string value)
        {
            var done = new List<string>();
            foreach (string raw in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string key = raw.Trim();
                PreceptDef def = DefDatabase<PreceptDef>.GetNamedSilentFail(key);
                if (def == null) throw new ToolException("No precept '" + key + "'. Use action=precept_options (value=<issue or part of a name>) for the choices.");
                if (def.issue == null) throw new ToolException(key + " has no issue (roles, rituals and buildings are not edited here).");
                string why = CsPreceptBlocked(ideo, def);
                if (why != null) { done.Add(key + ": refused, " + why); continue; }
                var old = ideo.PreceptsListForReading.Where(pr => pr.def.issue == def.issue).ToList();
                if (old.Any(pr => pr.def == def)) { done.Add(key + ": already set"); continue; }
                bool multi = false; try { multi = (bool)(ReadMember(def.issue, "allowMultiplePrecepts") ?? false); } catch { }
                if (!multi) foreach (Precept pr in old) CallBest(typeof(Ideo), ideo, "RemovePrecept", pr, true);
                Precept np = (Precept)CallBest(typeof(PreceptMaker), null, "MakePrecept", def);
                CallBest(typeof(Ideo), ideo, "AddPrecept", np, true);
                done.Add(key + ": set" + (multi ? "" : old.Count > 0 ? " (replaced " + string.Join(", ", old.Select(o => o.def.defName)) + ")" : ""));
            }
            try { CallBest(typeof(Ideo), ideo, "RecachePrecepts"); } catch { }
            return done;
        }

        static Ideo CsFindIdeo(Page p)
        {
            Ideo ideo = null;
            for (Type t = p.GetType(); t != null && ideo == null && t != typeof(Page); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (typeof(Ideo).IsAssignableFrom(f.FieldType))
                    {
                        try { ideo = f.GetValue(p) as Ideo; } catch { }
                        if (ideo != null) break;
                    }
            if (ideo == null)
            {
                try { Faction pf = Faction.OfPlayerSilentFail; if (pf != null && pf.ideos != null) ideo = pf.ideos.PrimaryIdeo; } catch { }
            }
            return ideo;
        }

        static Scenario CsPageScenario(Page p, out FieldInfo field)
        {
            field = null;
            for (Type t = p.GetType(); t != null && t != typeof(Page); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (f.FieldType == typeof(Scenario)) { field = f; return f.GetValue(p) as Scenario; }
            return null;
        }

        static Window CsMemeDialog()
        {
            var wins = Find.WindowStack == null ? null : Find.WindowStack.Windows;
            return wins == null ? null : wins.FirstOrDefault(w => w.GetType().Name == "Dialog_ChooseMemes");
        }

        static object CsMemeDialogInfo(Window w)
        {
            string cat = null;
            try { object c = ReadMember(w, "memeCategory"); if (c != null) cat = c.ToString(); } catch { }
            List<string> options = DefDatabase<MemeDef>.AllDefs.Where(m => cat == null || m.category.ToString() == cat).Select(m => m.defName + " (" + m.label + ")").ToList();
            return new Dictionary<string, object> { { "category", cat }, { "options", options }, { "hint", "colony_setup action=set_memes value=<defName>[,<defName>...]" } };
        }

        // Why is the clock stopped? Names the window that pauses the game (research finished, naming dialog, Options menu) or says the pause came from the player.
        public static string CsPauseWhy()
        {
            try
            {
                var names = Find.WindowStack.Windows.Where(w => w.forcePause).Select(w => w.GetType().Name).Distinct().ToList();
                if (names.Count > 0) return "blocked_by_dialog: " + string.Join(", ", names) + " (get_open_dialogs / click_dialog_button / close_dialog; the Options or Menu window also pauses)";
                if (OpenDialogs().Count > 0) return "blocked_by_dialog (see get_open_dialogs)";
            }
            catch { }
            return "paused_by_user_or_game (" + PauseSource() + ")";
        }

        /// <summary>Best available explanation of why the clock is not running.</summary>
        public static string PauseSource()
        {
            var why = new List<string>();
            try
            {
                var tm = Find.TickManager;
                if (tm == null) return "no game";
                if (tm.CurTimeSpeed == TimeSpeed.Paused)
                {
                    if (EventLog.LastExternalPauseTick >= 0 && EventLog.LastExternalPauseTick == tm.TicksGame)
                        why.Add("speed set to Paused outside the bridge at " + EventLog.LastExternalPauseDate + " (the user pressed pause/space, or the game's own auto-pause on a letter or alert)");
                    else if (EventLog.LastBridgePauseTick == tm.TicksGame)
                        why.Add("the bridge paused it (" + (EventLog.LastBridgePauseReason ?? "stop") + ")");
                    else why.Add("speed is Paused");
                }
                else why.Add("speed is " + tm.CurTimeSpeed + " but the clock is held");
                var fp = Find.WindowStack?.Windows.Where(w => w.forcePause).Select(w => w.GetType().Name).Distinct().ToList();
                if (fp != null && fp.Count > 0) why.Add("force-paused by window(s) " + string.Join(", ", fp));
                var lp = typeof(LongEventHandler).GetProperty("ForcePause", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (lp != null && lp.GetValue(null, null) is bool lfp && lfp) why.Add("a long event (loading/generating) holds the clock");
                else if (LongEventHandler.AnyEventNowOrWaiting) why.Add("a long event is running");
                if (!UnityEngine.Application.isFocused && !UnityEngine.Application.runInBackground) why.Add("the game window lost focus and 'run in background' is off");
                if (tm.CurTimeSpeed != TimeSpeed.Paused && (fp == null || fp.Count == 0) && why.Count == 1)
                    why.Add("no window, long event or focus loss explains it: probably a mod's force-pause; the user can clear it in the game window");
            }
            catch (Exception e) { why.Add("could not inspect: " + e.Message); }
            return string.Join("; ", why);
        }

        static object CsPlayStatus(bool brief)
        {
            Util.Map();
            if (AsyncPlayStartTick < 0) return "No play_start run since the last play_for. Use play_start.";
            bool running = EventLog.PlayUntilTick >= 0 && !Find.TickManager.Paused;
            double done = AsyncPlayStartTick < 0 ? 0 : (Find.TickManager.TicksGame - AsyncPlayStartTick) / (double)GenDate.TicksPerHour;
            string state = running ? "running" : done >= AsyncPlayHours - 0.01 ? "finished" : EventLog.LastImportantSeq > AsyncPlayStartSeq ? "stopped: important event"
                         : "stopped: " + CsPauseWhy();
            object events;
            if (brief)
                events = EventLog.Since(AsyncPlayStartSeq).Where(e => e.kind != "Macro").Select(e =>
                {
                    var j = e.ToJson() as IDictionary<string, object>;
                    return j != null && j.ContainsKey("label") ? j["label"] : (object)"event";
                }).ToList();
            else events = EventLog.Since(AsyncPlayStartSeq).Where(e => e.kind != "Macro").Select(e => e.ToJson()).ToList();
            return new Dictionary<string, object>
            {
                { "state", state }, { "hours_done", Math.Round(done, 2) }, { "hours_asked", AsyncPlayHours >= OpenEndedHours ? (object)"until stopped" : AsyncPlayHours }, { "date", Util.DateString() },
                { "events", events },
                { "messages", MessageLog.Since(AsyncPlayStartMsg).Select(m => m["text"]).Take(brief ? 12 : 40).ToList() }
            };
        }

        static object PageStatus(Page p)
        {
            var d = new Dictionary<string, object> { { "page", p.GetType().Name } };
            try { d["title"] = p.PageTitle; } catch { }
            // CanDoNext is not called here: on some pages it acts (world generation, storyteller creation, messages).
            d["fields"] = ObjectFields(p, typeof(Page), null);
            if (p is Page_SelectScenario)
            {
                d["scenarios"] = ScenarioLister.AllScenarios().Select(s => s.name).ToList();
                try { FieldInfo sf; Scenario cur = CsPageScenario(p, out sf); d["selected_scenario"] = cur == null ? null : cur.name; } catch { }
            }
            if (Find.Scenario != null && !(p is Page_SelectScenario)) { try { d["scenario"] = Find.Scenario.name; } catch { } }
            if (Find.GameInitData != null)
                d["setup"] = new Dictionary<string, object>
                {
                    { "permadeath", Find.GameInitData.permadeathChosen ? (object)Find.GameInitData.permadeath : "not chosen" },
                    { "mapSize", Find.GameInitData.mapSize }, { "startingPawnCount", Find.GameInitData.startingPawnCount }
                };
            if (p is Page_SelectStoryteller)
            {
                d["storytellers"] = DefDatabase<StorytellerDef>.AllDefs.Where(s => s.listVisible).Select(s => s.defName).ToList();
                d["difficulties"] = DefDatabase<DifficultyDef>.AllDefs.Select(s => s.defName + " (label: " + s.label + ")").ToList();
            }
            if (p is Page_SelectStartingSite)
            {
                try { d["selected_tile"] = (int)Find.WorldInterface.SelectedTile; } catch { }
                d["hint"] = "Use action=site value=random, a tile id, biome:<BiomeDefName or any>[,river][,hills:<Hilliness>][,temp:min..max][,growing:<days>][,no_neighbors][,no_pollution][,tries:N] (or search:<filters> for any biome); then next.";
            }
            if (p is Page_ConfigureStartingPawns)
            {
                int cnt = Find.GameInitData.startingPawnCount;
                d["pawns"] = Find.GameInitData.startingAndOptionalPawns.Select((x, i) => i + ": " + x.Name?.ToStringFull + ", " + x.ageTracker?.AgeBiologicalYears + ", " + x.story?.TitleCap
                    + (i < cnt ? "" : " (left behind)")).ToList();
                d["crew"] = Find.GameInitData.startingAndOptionalPawns.Select((x, i) => (object)CsPawnSetupInfo(x, i, cnt)).ToList();
            }
            if (p.GetType().Name.IndexOf("Ideo", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try { object ideo = CsIdeoSummary(p); if (ideo != null) d["ideo"] = ideo; } catch { }
                if (p.GetType().Name == "Page_ConfigureIdeo" && ReadMember(p, "ideo") == null)
                    d["hint"] = "No ideoligion selected yet: colony_setup action=new_ideo makes one and opens the structure meme picker.";
            }
            try { Window md = CsMemeDialog(); if (md != null) d["meme_dialog"] = CsMemeDialogInfo(md); } catch { }
            return d;
        }

        static object ColonySetup(Args a)
        {
            string act = a.ReqStr("action").ToLowerInvariant();
            if (act == "start")
            {
                if (Current.ProgramState != ProgramState.Entry) throw new ToolException("Go to the main menu first (go_to_main_menu).");
                if (CurrentPage() != null) return PageStatus(CurrentPage());
                Find.WindowStack.Add(new Page_SelectScenario());
                return PageStatus(CurrentPage());
            }
            Page p = CurrentPage();
            if (p == null) throw new ToolException("No New Colony page is open. Use action=start from the main menu" +
                (Current.ProgramState == ProgramState.Playing ? " (a game is running; maybe the colony is already made)" : "") + ".");
            switch (act)
            {
                case "status": return PageStatus(p);
                case "set":
                {
                    string field = a.ReqStr("field"), value = a.ReqStr("value");
                    FieldInfo f = null;
                    // 0.13.4: rename the ideoligion (its name is generated before the memes, so a cannibal faith can be 'Faith of Spiritualism').
                    if (field.StartsWith("ideo_", StringComparison.OrdinalIgnoreCase))
                    {
                        Ideo ideo = CsFindIdeo(p);
                        if (ideo == null) throw new ToolException("No ideoligion on this page (current: " + p.GetType().Name + "). Rename it on the ideoligion page.");
                        string member = field.Equals("ideo_name", StringComparison.OrdinalIgnoreCase) ? "name"
                            : field.Equals("ideo_adjective", StringComparison.OrdinalIgnoreCase) ? "adjective"
                            : field.Equals("ideo_member_name", StringComparison.OrdinalIgnoreCase) ? "memberName" : null;
                        if (member == null) throw new ToolException("Ideoligion fields: ideo_name, ideo_adjective, ideo_member_name.");
                        FieldInfo inf = typeof(Ideo).GetField(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (inf == null) throw new ToolException("This game version's Ideo has no '" + member + "' field.");
                        string oldName = inf.GetValue(ideo) as string;
                        inf.SetValue(ideo, value);
                        try { CallBest(typeof(Ideo), ideo, "RegenerateDescription", true); } catch { }
                        var rs = (Dictionary<string, object>)PageStatus(p);
                        rs["set"] = field + ": '" + oldName + "' -> '" + value + "'";
                        return rs;
                    }
                    if (p is Page_SelectScenario && string.Equals(field, "scenario", StringComparison.OrdinalIgnoreCase))
                    {
                        // 0.13.3: the page keeps its choice in a private Scenario field (curScen); 'scenario' used to error.
                        FieldInfo sf; CsPageScenario(p, out sf);
                        if (sf != null) field = sf.Name;
                    }
                    for (Type t = p.GetType(); t != null && f == null && t != typeof(Page); t = t.BaseType)
                        f = t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    object owner = p;
                    if (f == null && Find.GameInitData != null)
                    {
                        // Choices kept outside the page (permadeath, map size, starting pawn count...).
                        f = typeof(GameInitData).GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        owner = Find.GameInitData;
                        if (f != null && f.Name == "permadeath")
                        {
                            Find.GameInitData.permadeathChosen = true;
                            Find.GameInitData.permadeath = (bool)ConvertValue(typeof(bool), value);
                            return PageStatus(p);
                        }
                    }
                    if (f == null) throw new ToolException("No field '" + field + "' on " + p.GetType().Name + " or GameInitData. Page fields: " +
                        string.Join(", ", ObjectFields(p, typeof(Page), null).Keys) + "; setup fields: permadeath, mapSize, startingPawnCount");
                    object v;
                    if (f.FieldType == typeof(Scenario))
                    {
                        v = ScenarioLister.AllScenarios().FirstOrDefault(s => string.Equals(s.name, value, StringComparison.OrdinalIgnoreCase));
                        if (v == null) throw new ToolException("No scenario '" + value + "'. Scenarios: " + string.Join(", ", ScenarioLister.AllScenarios().Select(s => s.name)));
                    }
                    else v = ConvertValue(f.FieldType, value);
                    f.SetValue(owner, v);
                    // The storyteller page keeps the difficulty values separately.
                    if (v is DifficultyDef dd)
                    {
                        FieldInfo vals = p.GetType().GetField("difficultyValues", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        if (vals != null) vals.SetValue(p, new Difficulty(dd));
                    }
                    // Confirm what took (set field=scenario used to return the page with no word on whether it worked).
                    var res0 = (Dictionary<string, object>)PageStatus(p);
                    object now0 = f.GetValue(owner);
                    string shown = now0 is Scenario sc0 ? sc0.name : now0 is Def df0 ? df0.defName : Convert.ToString(now0, System.Globalization.CultureInfo.InvariantCulture);
                    res0["set"] = (field == f.Name ? field : field + " (" + f.Name + ")") + " = " + shown;
                    return res0;
                }
                case "site":
                {
                    if (!(p is Page_SelectStartingSite)) throw new ToolException("Not on the site page (current: " + p.GetType().Name + ").");
                    string v = a.Str("value", "random");
                    PlanetTile tile;
                    Dictionary<string, object> info = null;
                    int tries = 0;
                    bool matched = true;
                    if (v.StartsWith("biome:", StringComparison.OrdinalIgnoreCase) || v.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = v.Substring(v.IndexOf(':') + 1).Split(',');
                        string biome = v.StartsWith("biome:", StringComparison.OrdinalIgnoreCase) ? parts[0].Trim() : "any";
                        bool wantRiver = false, noNeighbors = false, noPollution = false;
                        string hill = null;
                        int maxTries = 400;
                        double tMin = double.MinValue, tMax = double.MaxValue, minGrow = 0;
                        foreach (string part in parts.Skip(v.StartsWith("biome:", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                        {
                            string q = part.Trim();
                            if (q.Length == 0) continue;
                            if (q.Equals("river", StringComparison.OrdinalIgnoreCase)) wantRiver = true;
                            else if (q.Equals("no_neighbors", StringComparison.OrdinalIgnoreCase)) noNeighbors = true;
                            else if (q.Equals("no_pollution", StringComparison.OrdinalIgnoreCase)) noPollution = true;
                            else if (q.StartsWith("hills:", StringComparison.OrdinalIgnoreCase)) hill = q.Substring(6).Trim();
                            else if (q.StartsWith("tries:", StringComparison.OrdinalIgnoreCase)) maxTries = int.Parse(q.Substring(6).Trim());
                            else if (q.StartsWith("growing:", StringComparison.OrdinalIgnoreCase)) minGrow = double.Parse(q.Substring(8).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                            else if (q.StartsWith("temp:", StringComparison.OrdinalIgnoreCase))
                            {
                                string[] r = q.Substring(5).Split(new[] { ".." }, StringSplitOptions.None);
                                if (r.Length != 2) throw new ToolException("temp filter is temp:min..max in C (average temperature), e.g. temp:12..25");
                                if (r[0].Trim().Length > 0) tMin = double.Parse(r[0], System.Globalization.CultureInfo.InvariantCulture);
                                if (r[1].Trim().Length > 0) tMax = double.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture);
                            }
                            else throw new ToolException("Unknown site filter '" + q + "'. Filters: river, hills:<Hilliness>, temp:min..max, growing:<days>, no_neighbors, no_pollution, tries:N.");
                        }
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        tile = TileFinder.RandomStartingTile();
                        for (tries = 1; tries <= maxTries; tries++)
                        {
                            info = CsTileInfo(tile);
                            if (wantRiver && info.ContainsKey("river_unreadable"))
                                throw new ToolException("The river filter is not supported on this game version: " + info["river_unreadable"] + ". Search without 'river' and check the map after landing, or tell the user.");
                            object bo, ro, ho;
                            info.TryGetValue("biome", out bo);
                            info.TryGetValue("river", out ro);
                            info.TryGetValue("hilliness", out ho);
                            double temp, grow, poll;
                            matched = (biome.Equals("any", StringComparison.OrdinalIgnoreCase) || string.Equals(bo as string, biome, StringComparison.OrdinalIgnoreCase))
                                      && (!wantRiver || (ro is bool && (bool)ro))
                                      && (hill == null || string.Equals(ho == null ? null : ho.ToString(), hill, StringComparison.OrdinalIgnoreCase))
                                      && (!CsNum(info, "avg_temp_c", out temp) || (temp >= tMin && temp <= tMax))
                                      && (minGrow <= 0 || (CsNum(info, "growing_days", out grow) && grow >= minGrow))
                                      && (!noNeighbors || !(info.TryGetValue("near_faction_base", out object nb) && nb is bool nbb && nbb))
                                      && (!noPollution || !CsNum(info, "pollution_pct", out poll) || poll <= 0);
                            if (matched || sw.Elapsed.TotalSeconds > 10) break;
                            tile = TileFinder.RandomStartingTile();
                        }
                    }
                    else
                    {
                        tile = v == "random" ? TileFinder.RandomStartingTile() : new PlanetTile(int.Parse(v));
                        info = CsTileInfo(tile);
                    }
                    Find.WorldInterface.SelectedTile = tile;
                    var st = (Dictionary<string, object>)PageStatus(p);
                    foreach (var kv in info) st[kv.Key] = kv.Value;
                    if (tries > 0) { st["site_tries"] = tries; st["matched"] = matched; if (!matched) st["note"] = "No tile matched within the time budget; call again to keep searching."; }
                    return st;
                }
                case "set_xenotype":
                {
                    // 0.13.6: the pawn page's xenotype selector. Sets the generation request of one slot (index) or of every
                    // slot, selected and left behind (no index), so rerolls and find_crew swaps keep the xenotype; then rerolls.
                    if (!(p is Page_ConfigureStartingPawns)) throw new ToolException("Not on the pawn page.");
                    if (!ModsConfig.BiotechActive) throw new ToolException("Xenotypes need Biotech.");
                    string key = a.ReqStr("value").Trim();
                    XenotypeDef xt = DefDatabase<XenotypeDef>.GetNamedSilentFail(key)
                                     ?? DefDatabase<XenotypeDef>.AllDefs.FirstOrDefault(x => string.Equals(x.label, key, StringComparison.OrdinalIgnoreCase));
                    if (xt == null) throw new ToolException("No xenotype '" + key + "'. Xenotypes: " + string.Join(", ", DefDatabase<XenotypeDef>.AllDefs.Select(x => x.defName)));
                    var all = Find.GameInitData.startingAndOptionalPawns;
                    int only = a.Int("index", -1);
                    if (only >= all.Count) throw new ToolException("index must be 0.." + (all.Count - 1));
                    var done = new List<int>();
                    var failed = new List<string>();
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (only >= 0 && i != only) continue;
                        try
                        {
                            PawnGenerationRequest req = StartingPawnUtility.GetGenerationRequest(i);
                            req.ForcedXenotype = xt;
                            req.ForcedCustomXenotype = null;
                            StartingPawnUtility.SetGenerationRequest(i, req);
                            CallBest(typeof(StartingPawnUtility), null, "RandomizePawn", i);
                            done.Add(i);
                        }
                        catch (Exception e) { failed.Add(i + ": " + (e.InnerException ?? e).Message); }
                    }
                    var res = (Dictionary<string, object>)PageStatus(p);
                    res["set_xenotype"] = xt.defName + " on pawns " + string.Join(",", done) + " (rerolled)";
                    if (failed.Count > 0) res["failed"] = failed;
                    return res;
                }
                case "randomize_pawn":
                {
                    if (!(p is Page_ConfigureStartingPawns)) throw new ToolException("Not on the pawn page.");
                    CallBest(typeof(StartingPawnUtility), null, "RandomizePawn", a.ReqInt("index"));
                    return PageStatus(p);
                }
                case "swap_pawn":
                {
                    if (!(p is Page_ConfigureStartingPawns)) throw new ToolException("Not on the pawn page.");
                    var list = Find.GameInitData.startingAndOptionalPawns;
                    int i = a.ReqInt("index"), j = a.ReqInt("with");
                    if (i < 0 || j < 0 || i >= list.Count || j >= list.Count || i == j) throw new ToolException("index and with must be two different pawn numbers 0.." + (list.Count - 1));
                    Pawn tmp = list[i]; list[i] = list[j]; list[j] = tmp;
                    return PageStatus(p);
                }
                case "find_crew": return CsFindCrew(a, p);
                case "new_ideo":
                case "open_memes":
                {
                    // 0.13.3: the fixed (non-fluid) Custom page opens with no ideoligion selected and no meme dialog
                    // (the player clicks the "new ideoligion" row). new_ideo makes one; open_memes reopens the meme picker.
                    if (p.GetType().Name != "Page_ConfigureIdeo" && p.GetType().Name != "Page_ConfigureFluidIdeo")
                        throw new ToolException("Not on the ideoligion customize page (current: " + p.GetType().Name + ").");
                    Ideo ideo = ReadMember(p, "ideo") as Ideo;
                    bool initial = false;
                    if (act == "new_ideo" || ideo == null)
                    {
                        CallBest(p.GetType(), p, "SelectOrMakeNewIdeo", new object[] { null });
                        ideo = ReadMember(p, "ideo") as Ideo;
                        initial = true;
                        if (ideo == null) throw new ToolException("SelectOrMakeNewIdeo made no ideoligion on this game version.");
                    }
                    if (CsMemeDialog() == null)
                    {
                        string cat = a.Str("value", initial ? "Structure" : "Normal");
                        Type dt = typeof(Page).Assembly.GetType("RimWorld.Dialog_ChooseMemes");
                        ConstructorInfo ci = dt?.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
                        if (ci == null) throw new ToolException("No Dialog_ChooseMemes constructor on this game version.");
                        var ps = ci.GetParameters();
                        var args = new object[ps.Length];
                        for (int i = 0; i < ps.Length; i++)
                        {
                            Type pt = ps[i].ParameterType;
                            if (typeof(Ideo).IsAssignableFrom(pt)) args[i] = ideo;
                            else if (pt.IsEnum) args[i] = Enum.Parse(pt, cat, true);
                            else if (pt == typeof(bool)) args[i] = ps[i].Name == "initialSelection" ? initial : false;
                            else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                            else args[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                        }
                        Find.WindowStack.Add((Window)ci.Invoke(args));
                    }
                    return PageStatus(p);
                }
                case "precept_options":
                case "set_precept":
                {
                    Ideo ideo = CsFindIdeo(p);
                    if (ideo == null || p.GetType().Name.IndexOf("Ideo", StringComparison.OrdinalIgnoreCase) < 0)
                        throw new ToolException("Open the ideoligion customize page first (current: " + p.GetType().Name + ").");
                    if (act == "precept_options") return new Dictionary<string, object> { { "ideo", ideo.name }, { "issues", CsPreceptOptions(ideo, a.Str("value", "")) },
                        { "hint", "colony_setup action=set_precept value=<PreceptDef>[,<PreceptDef>...] replaces the precept of the same issue" } };
                    // Apply first, then read the page (the status used to be read before the change and showed the old precepts).
                    object preceptResults = CsSetPrecepts(ideo, a.ReqStr("value"));
                    var res = (Dictionary<string, object>)PageStatus(p);
                    res["precept_results"] = preceptResults;
                    return res;
                }
                case "set_memes":
                {
                    Window w = CsMemeDialog();
                    if (w == null) throw new ToolException("No meme dialog is open. On the fluid ideoligion page the dialog opens first for the structure; status shows meme_dialog when it is open.");
                    var picked = new List<MemeDef>();
                    foreach (string raw in a.ReqStr("value").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string key = raw.Trim();
                        MemeDef m = DefDatabase<MemeDef>.GetNamedSilentFail(key) ?? DefDatabase<MemeDef>.AllDefs.FirstOrDefault(x => string.Equals(x.label, key, StringComparison.OrdinalIgnoreCase));
                        if (m == null) throw new ToolException("No meme '" + key + "'. Open dialog offers: " + string.Join(", ", ((List<string>)((Dictionary<string, object>)CsMemeDialogInfo(w))["options"]).Take(40)));
                        picked.Add(m);
                    }
                    FieldInfo nf = w.GetType().GetField("newMemes", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    List<MemeDef> memeList = nf == null ? null : nf.GetValue(w) as List<MemeDef>;
                    if (memeList == null) throw new ToolException("This version's meme dialog has no newMemes list. Fields: " + string.Join(", ", ObjectFields(w, typeof(Window), null).Keys));
                    // Keep the structure meme when only normal memes are passed (set_memes value=Rancher used to drop Animist).
                    string keptStructure = null;
                    if (!picked.Any(m => m.category == MemeCategory.Structure))
                    {
                        Ideo cur = null; try { cur = CsFindIdeo(p); } catch { }
                        var st0 = memeList.Where(m => m.category == MemeCategory.Structure).ToList();
                        if (st0.Count == 0 && cur != null) st0 = cur.memes.Where(m => m.category == MemeCategory.Structure).ToList();
                        if (st0.Count > 0) { picked.InsertRange(0, st0); keptStructure = string.Join(", ", st0.Select(m => m.defName)); }
                    }
                    memeList.Clear();
                    memeList.AddRange(picked);
                    CallBest(w.GetType(), w, "TryAccept");
                    bool stillOpen = Find.WindowStack.Windows.Contains(w);
                    var res = (Dictionary<string, object>)PageStatus(p);
                    res["requested_memes"] = picked.Select(x => x.defName).ToList();
                    if (keptStructure != null) res["kept_structure"] = keptStructure;
                    // Role and precept names are generated from the memes; regenerate them so no 'ERR:' label is left over.
                    try
                    {
                        Ideo ideoNow = CsFindIdeo(p);
                        if (ideoNow != null)
                            foreach (Precept pr in ideoNow.PreceptsListForReading.ToList())
                                if ((pr.Label ?? "").StartsWith("ERR", StringComparison.OrdinalIgnoreCase) || (pr.Label ?? "").Contains("ERR:"))
                                    try { CallBest(pr.GetType(), pr, "RegenerateName"); } catch { }
                    }
                    catch { }
                    if (stillOpen)
                    {
                        res["accepted"] = false;
                        res["warning"] = "The meme dialog is still open: the game did not accept " + picked.Count + " meme(s) (" + string.Join(", ", picked.Select(x => x.defName)) + "). " +
                                         "A fluid ideoligion starts with only 1 normal meme (more are added later in the game), and conflicting memes are refused. Try one meme, or check the dialog with inspect_window.";
                    }
                    else res["accepted"] = true;
                    return res;
                }
                case "next":
                {
                    bool can = true;
                    try { can = (bool)CallBest(p.GetType(), p, "CanDoNext"); } catch { }
                    if (!can && p is Page_CreateWorldParams && Find.WindowStack.Windows.Contains(p) && LongEventHandler.AnyEventNowOrWaiting)
                        return "World generation started (this page continues by itself). Poll colony_setup status until the site page opens.";
                    if (!can)
                    {
                        string why = string.Join(" | ", MessageLog.Since(Math.Max(0, MessageLog.LatestSeq - 3)).Select(m => m["text"]));
                        throw new ToolException("The page will not continue yet" + (why.Length > 0 ? ": " + why : "") +
                            ". (Storyteller page: set difficulty AND field=permadeath value=false|true. Site page: action=site.)");
                    }
                    string before = p.GetType().Name;
                    if (p is Page_CreateWorldParams)
                        return "World generation started (this page continues by itself). Poll colony_setup status until the site page opens.";
                    var winsBefore = new HashSet<Window>(Find.WindowStack.Windows);
                    CallBest(p.GetType(), p, "DoNext");
                    Page now = CurrentPage();
                    // A confirmation box (site near a faction base, pollution, cold) stops the page: say so instead of
                    // returning the unchanged page status.
                    var opened = Find.WindowStack.Windows.Where(w => !winsBefore.Contains(w) && !(w is Page) && !w.GetType().Name.StartsWith("ImmediateWindow")).ToList();
                    if (opened.Count > 0 && (now == p || now == null))
                    {
                        Window box = opened.Last();
                        int bi = Find.WindowStack.Windows.IndexOf(box);
                        var bd = DescribeWindow(box, bi);
                        var buttons = new[] { "buttonAText", "buttonBText", "buttonCText" }.Where(bd.ContainsKey).Select(k => bd[k]).ToList();
                        return new Dictionary<string, object>
                        {
                            { "blocked_by_confirmation", true }, { "page", before }, { "window_index", bi },
                            { "text", bd.ContainsKey("text") ? bd["text"] : bd.ContainsKey("title") ? bd["title"] : box.GetType().Name },
                            { "buttons", buttons },
                            { "hint", "click_dialog_button button=<label or A/B/C> (e.g. the confirm button to continue, or go back to pick another site)." }
                        };
                    }
                    if (now == null) return "Finished the setup pages (" + before + "). The game is generating; poll get_game_state.";
                    return PageStatus(now);
                }
                case "back":
                    CallBest(p.GetType(), p, "DoBack");
                    return CurrentPage() == null ? "Back at the main menu." : PageStatus(CurrentPage());
                default: throw new ToolException("Unknown action");
            }
        }

        static object SpawnThing(Args a)
        {
            Map map = Util.Map();
            IntVec3 c = Util.ReadCell(a);
            int count = Math.Max(1, Math.Min(5000, a.Int("count", 1)));
            string name = a.ReqStr("def");
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(name);
            if (kind != null)
            {
                var made = new List<string>();
                for (int i = 0; i < Math.Min(count, 30); i++)
                {
                    Faction fac = a.Bool("player_faction") ? Faction.OfPlayer : null;
                    // Signatures differ between versions: bind at run time.
                    Pawn p = (Pawn)CallBest(typeof(PawnGenerator), null, "GeneratePawn", kind, fac);
                    IntVec3 spot = c;
                    foreach (IntVec3 cc in GenRadial.RadialCellsAround(c, 5f, true))
                        if (cc.InBounds(map) && cc.Standable(map)) { spot = cc; break; }
                    GenSpawn.Spawn(p, spot, map, WipeMode.Vanish);
                    made.Add(p.LabelShort + " (" + p.thingIDNumber + ")");
                }
                return "Spawned " + string.Join(", ", made);
            }
            ThingDef def = Util.Def<ThingDef>(name);
            ThingDef stuff = def.MadeFromStuff ? (a.Has("stuff") ? Util.Def<ThingDef>(a.Str("stuff")) : GenStuff.DefaultStuffFor(def)) : null;
            int left = count, stacks = 0;
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(c, 8f, true))
            {
                if (left <= 0) break;
                if (!cell.InBounds(map) || !cell.Standable(map) || cell.GetFirstItem(map) != null) continue;
                Thing t = ThingMaker.MakeThing(def, stuff);
                t.stackCount = Math.Min(left, def.stackLimit);
                if (a.Has("quality")) t.TryGetComp<CompQuality>()?.SetQuality(Builder.ParseQuality(a.Str("quality")), ArtGenerationContext.Colony);
                GenSpawn.Spawn(t, cell, map, WipeMode.Vanish);
                left -= t.stackCount; stacks++;
            }
            return "Spawned " + (count - left) + " " + def.defName + " in " + stacks + " stack(s) near " + Util.Cell(c) + (left > 0 ? " (" + left + " did not fit)" : "");
        }
    }
}
