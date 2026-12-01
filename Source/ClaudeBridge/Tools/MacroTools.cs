using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>A saved script: a list of steps, each a normal bridge tool call or a small control step (if, repeat, wait...).</summary>
    public class MacroDef
    {
        public string name;
        public string description = "";
        public List<object> steps = new List<object>();
        public List<object> parameters = new List<object>(); // documentation only: names of the args the script reads
        public double everyHours;
        public bool onEvent;
        public bool enabled;
        public int lastRunTick = -1;
        public int lastEventSeq;

        public Dictionary<string, object> ToJson(bool full)
        {
            var d = new Dictionary<string, object>
            {
                { "name", name }, { "description", description }, { "params", parameters }, { "step_count", steps.Count },
                { "every_hours", everyHours }, { "on_important_event", onEvent }, { "trigger_enabled", enabled }
            };
            if (full) d["steps"] = steps;
            return d;
        }
    }

    public class MacroRun
    {
        public int id;
        public string macro;
        public string by = "user";
        public string state = "running"; // running | finished | stopped | error
        public volatile bool cancel;
        public string error;
        public int steps, calls;
        public string startDate, endDate, currentStep;
        public object result;
        public readonly List<string> log = new List<string>();
        public Dictionary<string, object> vars = new Dictionary<string, object>();
    }

    class MacroReturn : Exception { public object Value; public MacroReturn(object v) : base("return") { Value = v; } }
    class MacroCancelled : Exception { public MacroCancelled() : base("stopped") { } }

    public static partial class Tools
    {
        const int MaxMacroSteps = 5000, MaxMacroCalls = 3000, MaxConcurrentMacros = 3;
        static readonly Dictionary<string, MacroDef> macros = new Dictionary<string, MacroDef>(StringComparer.OrdinalIgnoreCase);
        static bool macrosLoaded;
        static readonly List<MacroRun> macroRuns = new List<MacroRun>();
        static int nextMacroRunId = 1;
        static readonly object macroLock = new object();

        // Macros cannot edit macros or shut the game: keeps a script from rewriting itself or running away.
        static readonly HashSet<string> macroBlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "macro_save", "macro_delete", "macro_trigger", "macro_run", "quit_game" };

        static readonly string[] macroStepKinds = { "call", "set", "if", "repeat", "while", "foreach", "wait_hours", "wait_seconds", "log", "run", "stop", "return" };

        static string MacroFile { get { return Path.Combine(GenFilePaths.ConfigFolderPath, "ClaudeBridgeMacros.json"); } }

        // ------------------------------------------------------------------ storage

        static void MacroLoad()
        {
            lock (macroLock)
            {
                if (macrosLoaded) return;
                macrosLoaded = true;
                try
                {
                    if (!File.Exists(MacroFile)) return;
                    var list = Json.Parse(File.ReadAllText(MacroFile)) as List<object>;
                    if (list == null) return;
                    foreach (object o in list)
                    {
                        var d = o as Dictionary<string, object>;
                        if (d == null || !d.ContainsKey("name")) continue;
                        var m = new MacroDef { name = Convert.ToString(d["name"]) };
                        if (d.ContainsKey("description")) m.description = Convert.ToString(d["description"]);
                        if (d.ContainsKey("steps") && d["steps"] is List<object>) m.steps = (List<object>)d["steps"];
                        if (d.ContainsKey("params") && d["params"] is List<object>) m.parameters = (List<object>)d["params"];
                        if (d.ContainsKey("every_hours")) m.everyHours = ToDouble(d["every_hours"]);
                        if (d.ContainsKey("on_important_event")) m.onEvent = d["on_important_event"] is bool && (bool)d["on_important_event"];
                        if (d.ContainsKey("trigger_enabled")) m.enabled = d["trigger_enabled"] is bool && (bool)d["trigger_enabled"];
                        macros[m.name] = m;
                    }
                }
                catch (Exception e) { Log.Warning("[ClaudeBridge] could not read macros: " + e.Message); }
            }
        }

        static void MacroSave()
        {
            lock (macroLock)
            {
                try { File.WriteAllText(MacroFile, Json.Serialize(macros.Values.Select(m => (object)m.ToJson(true)).ToList())); }
                catch (Exception e) { Log.Warning("[ClaudeBridge] could not save macros: " + e.Message); }
            }
        }

        static MacroDef MacroGet(string name)
        {
            MacroLoad();
            MacroDef m;
            if (!macros.TryGetValue(name ?? "", out m))
                throw new ToolException("No macro '" + name + "'. Saved: " + (macros.Count == 0 ? "(none)" : string.Join(", ", macros.Keys)));
            return m;
        }

        // ------------------------------------------------------------------ validation

        static void MacroValidate(List<object> steps, string path, List<string> problems, int depth)
        {
            if (depth > 12) { problems.Add(path + ": nested too deeply"); return; }
            for (int i = 0; i < steps.Count; i++)
            {
                string where = path + (i + 1);
                var st = steps[i] as Dictionary<string, object>;
                if (st == null) { problems.Add(where + ": a step must be an object like {\"call\":\"tool\",\"args\":{...}}"); continue; }
                string kind = macroStepKinds.FirstOrDefault(k => st.ContainsKey(k));
                if (kind == null) { problems.Add(where + ": no step kind. Use one of: " + string.Join(", ", macroStepKinds)); continue; }
                if (kind == "call")
                {
                    string tn = Convert.ToString(st["call"]);
                    if (!All.Any(t => t.Name == tn)) problems.Add(where + ": unknown tool '" + tn + "'");
                    else if (macroBlocked.Contains(tn)) problems.Add(where + ": tool '" + tn + "' cannot be called from a macro" + (tn == "macro_run" ? " (use the 'run' step)" : ""));
                    if (st.ContainsKey("args") && !(st["args"] is Dictionary<string, object>)) problems.Add(where + ": args must be an object");
                }
                if (kind == "if")
                {
                    if (!(st.ContainsKey("then") && st["then"] is List<object>)) problems.Add(where + ": 'if' needs a 'then' list");
                    else MacroValidate((List<object>)st["then"], where + ".then.", problems, depth + 1);
                    if (st.ContainsKey("else") && st["else"] is List<object>) MacroValidate((List<object>)st["else"], where + ".else.", problems, depth + 1);
                }
                if (kind == "repeat" || kind == "while" || kind == "foreach")
                {
                    if (!(st.ContainsKey("do") && st["do"] is List<object>)) problems.Add(where + ": '" + kind + "' needs a 'do' list");
                    else MacroValidate((List<object>)st["do"], where + ".do.", problems, depth + 1);
                }
            }
        }

        // ------------------------------------------------------------------ values, variables, conditions

        static bool TryDouble(object o, out double d)
        {
            d = 0;
            if (o is double) { d = (double)o; return true; }
            if (o is int) { d = (int)o; return true; }
            if (o is long) { d = (long)o; return true; }
            if (o is float) { d = (float)o; return true; }
            var s = o as string;
            return s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        static double ToDouble(object o) { double d; return TryDouble(o, out d) ? d : 0; }

        static object MacroResolve(Dictionary<string, object> vars, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string[] parts = path.Trim().TrimStart('$').Split('.');
            object cur;
            if (!vars.TryGetValue(parts[0], out cur)) return null;
            for (int i = 1; i < parts.Length; i++)
            {
                if (cur == null) return null;
                var dict = cur as Dictionary<string, object>;
                var list = cur as List<object>;
                if (dict != null) { object nv; cur = dict.TryGetValue(parts[i], out nv) ? nv : null; }
                else if (list != null)
                {
                    int idx;
                    if (int.TryParse(parts[i], out idx)) cur = idx >= 0 && idx < list.Count ? list[idx] : null;
                    else if (parts[i] == "count" || parts[i] == "length") cur = (double)list.Count;
                    else return null;
                }
                else return null;
            }
            return cur;
        }

        static readonly Regex macroVarRx = new Regex(@"\$\{([^}]+)\}|\$([A-Za-z_][A-Za-z0-9_\.]*)", RegexOptions.Compiled);

        static object MacroSubst(object v, Dictionary<string, object> vars)
        {
            var s = v as string;
            if (s != null)
            {
                Match whole = macroVarRx.Match(s);
                if (whole.Success && whole.Length == s.Length)
                    return MacroResolve(vars, whole.Groups[1].Success ? whole.Groups[1].Value : whole.Groups[2].Value);
                return macroVarRx.Replace(s, m =>
                {
                    object r = MacroResolve(vars, m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
                    if (r == null) return "";
                    return r is string ? (string)r : (r is double ? ((double)r).ToString("0.##", CultureInfo.InvariantCulture) : Json.Serialize(r));
                });
            }
            var dict = v as Dictionary<string, object>;
            if (dict != null)
            {
                var o = new Dictionary<string, object>();
                foreach (var kv in dict) o[kv.Key] = MacroSubst(kv.Value, vars);
                return o;
            }
            var list = v as List<object>;
            if (list != null) return list.Select(x => MacroSubst(x, vars)).ToList();
            return v;
        }

        static bool MacroEquals(object a, object b)
        {
            double x, y;
            if (TryDouble(a, out x) && TryDouble(b, out y) && !(a is string && b is string)) return Math.Abs(x - y) < 1e-9;
            if (a is bool && b is bool) return (bool)a == (bool)b;
            if (a == null || b == null) return a == null && b == null;
            return string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        }

        static bool MacroTruthy(object o)
        {
            if (o == null) return false;
            if (o is bool) return (bool)o;
            if (o is string) return ((string)o).Length > 0 && !string.Equals((string)o, "false", StringComparison.OrdinalIgnoreCase);
            if (o is double) return (double)o != 0;
            var l = o as List<object>; if (l != null) return l.Count > 0;
            var d = o as Dictionary<string, object>; if (d != null) return d.Count > 0;
            return true;
        }

        static bool MacroEval(object cond, Dictionary<string, object> vars)
        {
            var s = cond as string;
            if (s != null) return MacroTruthy(MacroResolve(vars, s));
            var c = cond as Dictionary<string, object>;
            if (c == null) return MacroTruthy(cond);
            if (c.ContainsKey("all")) return ((c["all"] as List<object>) ?? new List<object>()).All(x => MacroEval(x, vars));
            if (c.ContainsKey("any")) return ((c["any"] as List<object>) ?? new List<object>()).Any(x => MacroEval(x, vars));
            if (c.ContainsKey("not")) return !MacroEval(c["not"], vars);
            if (!c.ContainsKey("var")) throw new ToolException("A condition needs 'var' (with 'op' and 'value'), or all/any/not.");
            object left = MacroResolve(vars, Convert.ToString(c["var"]));
            string op = c.ContainsKey("op") ? Convert.ToString(c["op"]) : "truthy";
            object right = c.ContainsKey("value") ? MacroSubst(c["value"], vars) : null;
            double lx, rx;
            switch (op)
            {
                case "truthy": return MacroTruthy(left);
                case "exists": return left != null;
                case "empty": return !MacroTruthy(left) || (left is List<object> && ((List<object>)left).Count == 0);
                case "==": case "=": case "eq": return MacroEquals(left, right);
                case "!=": case "ne": return !MacroEquals(left, right);
                case ">": return TryDouble(left, out lx) && TryDouble(right, out rx) && lx > rx;
                case "<": return TryDouble(left, out lx) && TryDouble(right, out rx) && lx < rx;
                case ">=": return TryDouble(left, out lx) && TryDouble(right, out rx) && lx >= rx;
                case "<=": return TryDouble(left, out lx) && TryDouble(right, out rx) && lx <= rx;
                case "contains":
                    var ll = left as List<object>;
                    if (ll != null) return ll.Any(x => MacroEquals(x, right));
                    return left != null && right != null && Convert.ToString(left, CultureInfo.InvariantCulture).IndexOf(Convert.ToString(right, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase) >= 0;
                default: throw new ToolException("Unknown condition op '" + op + "'. Use truthy, exists, empty, ==, !=, >, <, >=, <=, contains.");
            }
        }

        /// <summary>Tool results are JSON text plus optional trailing notes; parse the JSON part, keep the notes separately.</summary>
        static object MacroParseResult(string text, out string notes)
        {
            notes = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return "";
            if (t[0] == '{' || t[0] == '[')
            {
                try { return Json.Parse(t); }
                catch
                {
                    int end = t.LastIndexOf(t[0] == '{' ? '}' : ']');
                    if (end > 0)
                    {
                        try { object r = Json.Parse(t.Substring(0, end + 1)); notes = t.Substring(end + 1).Trim(); return r; }
                        catch { }
                    }
                }
            }
            return t;
        }

        // ------------------------------------------------------------------ execution (runs on its own thread)

        static void MacroLog(MacroRun run, string line)
        {
            lock (run.log) { run.log.Add(line); if (run.log.Count > 200) run.log.RemoveAt(0); }
        }

        static void MacroSteps(MacroRun run, List<object> steps, string path, int depth)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (run.cancel) throw new MacroCancelled();
                if (++run.steps > MaxMacroSteps) throw new ToolException("Step limit (" + MaxMacroSteps + ") reached; the macro was stopped.");
                string where = path + (i + 1);
                run.currentStep = where;
                MacroStep(run, (Dictionary<string, object>)steps[i], where, depth);
            }
        }

        static void MacroStep(MacroRun run, Dictionary<string, object> st, string where, int depth)
        {
            string kind = macroStepKinds.First(k => st.ContainsKey(k));
            var vars = run.vars;
            switch (kind)
            {
                case "call":
                {
                    string tn = Convert.ToString(st["call"]);
                    if (macroBlocked.Contains(tn)) throw new ToolException(where + ": tool '" + tn + "' cannot be called from a macro");
                    if (++run.calls > MaxMacroCalls) throw new ToolException("Tool-call limit (" + MaxMacroCalls + ") reached; the macro was stopped.");
                    var args = st.ContainsKey("args") ? (Dictionary<string, object>)MacroSubst(st["args"], vars) : new Dictionary<string, object>();
                    bool isErr;
                    string text = McpServer.CallToolText(tn, args, out isErr);
                    // A macro (often a trigger such as fire_watch) that pauses the game must say so: play_for used to report only
                    // "the bridge paused it (set_time paused)" when fire_watch stopped a run for 42 burning cells.
                    if (!isErr && tn == "set_time" && args.TryGetValue("speed", out object spd) && string.Equals(Convert.ToString(spd), "paused", StringComparison.OrdinalIgnoreCase))
                        EventLog.LastBridgePauseReason = "macro '" + run.macro + "' (" + run.by + ") paused it at step " + where + "; macro_status shows its result";
                    if (isErr)
                    {
                        bool cont = st.ContainsKey("continue_on_error") && MacroTruthy(st["continue_on_error"]);
                        vars["last_error"] = text;
                        MacroLog(run, where + " " + tn + " ERROR: " + MacroTrim(text, 160));
                        if (!cont) throw new ToolException(where + ": " + tn + " failed: " + text);
                        if (st.ContainsKey("save")) vars[Convert.ToString(st["save"])] = null;
                        break;
                    }
                    string notes;
                    object parsed = MacroParseResult(text, out notes);
                    vars["last"] = parsed;
                    vars["last_notes"] = notes;
                    vars["last_error"] = null;
                    if (st.ContainsKey("save")) vars[Convert.ToString(st["save"])] = parsed;
                    if (st.ContainsKey("log_result") && MacroTruthy(st["log_result"])) MacroLog(run, where + " " + tn + " -> " + MacroTrim(text, 300));
                    break;
                }
                case "set":
                {
                    string name = Convert.ToString(st["set"]);
                    if (st.ContainsKey("add"))
                        vars[name] = ToDouble(vars.ContainsKey(name) ? vars[name] : null) + ToDouble(MacroSubst(st["add"], vars));
                    else vars[name] = st.ContainsKey("value") ? MacroSubst(st["value"], vars) : null;
                    break;
                }
                case "if":
                {
                    if (MacroEval(st["if"], vars)) MacroSteps(run, (List<object>)st["then"], where + ".then.", depth);
                    else if (st.ContainsKey("else") && st["else"] is List<object>) MacroSteps(run, (List<object>)st["else"], where + ".else.", depth);
                    break;
                }
                case "repeat":
                {
                    int n = (int)Math.Min(1000, ToDouble(MacroSubst(st["repeat"], vars)));
                    for (int k = 0; k < n; k++)
                    {
                        vars["i"] = (double)k;
                        MacroSteps(run, (List<object>)st["do"], where + ".do.", depth);
                    }
                    break;
                }
                case "while":
                {
                    int max = st.ContainsKey("max") ? (int)Math.Min(5000, ToDouble(st["max"])) : 200;
                    int k = 0;
                    while (MacroEval(st["while"], vars))
                    {
                        if (++k > max) throw new ToolException(where + ": 'while' ran more than " + max + " times (raise 'max' if intended)");
                        vars["i"] = (double)(k - 1);
                        MacroSteps(run, (List<object>)st["do"], where + ".do.", depth);
                        Thread.Sleep(50);
                    }
                    break;
                }
                case "foreach":
                {
                    var list = MacroResolve(vars, Convert.ToString(st["foreach"])) as List<object>;
                    string asName = st.ContainsKey("as") ? Convert.ToString(st["as"]) : "item";
                    if (list == null) break;
                    int k = 0;
                    foreach (object item in list.Take(1000).ToList())
                    {
                        vars[asName] = item;
                        vars["i"] = (double)k++;
                        MacroSteps(run, (List<object>)st["do"], where + ".do.", depth);
                    }
                    break;
                }
                case "wait_hours":
                    MacroWaitHours(run, ToDouble(MacroSubst(st["wait_hours"], vars)), st.ContainsKey("speed") ? Convert.ToString(st["speed"]) : null);
                    break;
                case "wait_seconds":
                {
                    double secs = Math.Min(600, ToDouble(MacroSubst(st["wait_seconds"], vars)));
                    DateTime end = DateTime.UtcNow.AddSeconds(secs);
                    while (DateTime.UtcNow < end) { if (run.cancel) throw new MacroCancelled(); Thread.Sleep(200); }
                    break;
                }
                case "log":
                    MacroLog(run, Convert.ToString(MacroSubst(st["log"], vars)));
                    break;
                case "run":
                {
                    if (depth >= 4) throw new ToolException(where + ": macros nested more than 4 deep");
                    MacroDef other = MacroGet(Convert.ToString(st["run"]));
                    var saved = vars;
                    var child = new Dictionary<string, object>();
                    var passed = st.ContainsKey("args") ? (Dictionary<string, object>)MacroSubst(st["args"], vars) : new Dictionary<string, object>();
                    foreach (var kv in passed) child[kv.Key] = kv.Value;
                    child["args"] = passed;
                    run.vars = child;
                    object ret = null;
                    try { MacroSteps(run, other.steps, other.name + ":", depth + 1); }
                    catch (MacroReturn r) { ret = r.Value; }
                    finally { run.vars = saved; }
                    if (st.ContainsKey("save")) saved[Convert.ToString(st["save"])] = ret;
                    break;
                }
                case "stop":
                case "return":
                {
                    object val = st.ContainsKey("value") ? MacroSubst(st["value"], vars) : (st.ContainsKey("reason") ? MacroSubst(st["reason"], vars) : st[kind]);
                    throw new MacroReturn(val);
                }
            }
        }

        static string MacroTrim(string s, int n) { s = (s ?? "").Replace("\n", " "); return s.Length <= n ? s : s.Substring(0, n) + "..."; }

        static void MacroWaitHours(MacroRun run, double hours, string speed)
        {
            if (hours <= 0) return;
            if (speed != null)
            {
                bool e;
                string r = McpServer.CallToolText("set_time", new Dictionary<string, object> { { "speed", speed } }, out e);
                if (e) throw new ToolException("wait_hours could not set speed " + speed + ": " + r);
            }
            int start = MainThread.Invoke(() =>
            {
                if (Current.ProgramState != ProgramState.Playing) throw new ToolException("wait_hours: the game is not running (main menu or loading).");
                return Find.TickManager.TicksGame;
            });
            int target = start + (int)(hours * GenDate.TicksPerHour);
            int last = start;
            DateTime lastMove = DateTime.UtcNow;
            while (true)
            {
                if (run.cancel) throw new MacroCancelled();
                Thread.Sleep(250);
                int now = MainThread.Invoke(() => Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame : -1);
                if (now < 0) throw new ToolException("wait_hours: the game stopped running.");
                if (now >= target) return;
                if (now != last) { last = now; lastMove = DateTime.UtcNow; }
                else if ((DateTime.UtcNow - lastMove).TotalSeconds > 30)
                {
                    string why = MainThread.Invoke(() => CsPauseWhy());
                    throw new ToolException("wait_hours: the game clock has not moved for 30 s (" + why + "). Start the clock with set_time or play_start before waiting, or clear the dialog.");
                }
            }
        }

        static MacroRun MacroStart(MacroDef def, Dictionary<string, object> args, string by)
        {
            var run = new MacroRun { macro = def.name, by = by };
            lock (macroLock)
            {
                if (macroRuns.Any(r => r.state == "running" && string.Equals(r.macro, def.name, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolException("Macro '" + def.name + "' is already running. macro_status to watch it, macro_stop to cancel.");
                if (macroRuns.Count(r => r.state == "running") >= MaxConcurrentMacros)
                    throw new ToolException("Already " + MaxConcurrentMacros + " macros running. Wait or macro_stop.");
                run.id = nextMacroRunId++;
                macroRuns.Add(run);
                while (macroRuns.Count > 20) { var old = macroRuns.FirstOrDefault(r => r.state != "running"); if (old == null) break; macroRuns.Remove(old); }
            }
            args = args ?? new Dictionary<string, object>();
            foreach (var kv in args) run.vars[kv.Key] = kv.Value;
            run.vars["args"] = args;
            run.startDate = MainThread.Invoke(() => Util.DateString());
            var thread = new Thread(() => MacroMain(run, def)) { IsBackground = true, Name = "ClaudeBridge.Macro" };
            thread.Start();
            return run;
        }

        static void MacroMain(MacroRun run, MacroDef def)
        {
            try
            {
                MainThread.Invoke(() => { EventLog.AddCustom("Macro", "Macro '" + def.name + "' started (" + run.by + ")", null); return true; });
            }
            catch { }
            try
            {
                MacroSteps(run, def.steps, "", 0);
                run.state = "finished";
            }
            catch (MacroReturn r) { run.result = r.Value; run.state = "finished"; }
            catch (MacroCancelled) { run.state = "stopped"; }
            catch (ToolException e) { run.error = e.Message; run.state = "error"; }
            catch (Exception e) { run.error = e.GetType().Name + ": " + e.Message; run.state = "error"; }
            run.currentStep = null;
            try
            {
                run.endDate = MainThread.Invoke(() => Util.DateString());
                MainThread.Invoke(() => { EventLog.AddCustom("Macro", "Macro '" + def.name + "' " + run.state, run.error); return true; });
            }
            catch { }
            if (run.state == "error" && run.by == "trigger" && def.enabled)
            {
                def.enabled = false; // a trigger that errors switches itself off instead of failing every few hours
                MacroSave();
                MacroLog(run, "Trigger disabled after an error. Fix the macro, then macro_trigger enabled=true.");
            }
        }

        static Game macroTickGame;

        /// <summary>Called from the main thread about once a second: starts macros whose trigger is due.</summary>
        public static void MacroTick()
        {
            // Load saved macros on the first tick: their triggers used to sleep until some macro tool was called after a restart.
            if (!macrosLoaded) { try { MacroLoad(); } catch { return; } }
            if (macros.Count == 0) return;
            if (Current.ProgramState != ProgramState.Playing || Find.TickManager == null) return;
            if (macroTickGame != Current.Game)
            {
                // Triggers are global, so they follow the player into another colony: say so once per game.
                macroTickGame = Current.Game;
                var on = macros.Values.Where(x => x.enabled).Select(x => x.name).ToList();
                if (on.Count > 0)
                    EventLog.AddCustom("MacroTriggers", "Macro triggers active in this game: " + string.Join(", ", on),
                        "Macro triggers are saved with the macros, not the colony, so they carried over. Turn off any that do not belong here: macro_trigger name=... enabled=false.");
            }
            int now = Find.TickManager.TicksGame;
            foreach (MacroDef m in macros.Values.ToList())
            {
                if (!m.enabled) continue;
                bool fire = false;
                var args = new Dictionary<string, object>();
                if (m.everyHours > 0)
                {
                    if (m.lastRunTick < 0 || now < m.lastRunTick) m.lastRunTick = now;
                    else if (now - m.lastRunTick >= (int)(m.everyHours * GenDate.TicksPerHour) && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) fire = true;
                }
                if (m.onEvent && EventLog.LastImportantSeq > m.lastEventSeq)
                {
                    var e = EventLog.Since(m.lastEventSeq).LastOrDefault(x => x.important);
                    m.lastEventSeq = EventLog.LastImportantSeq;
                    if (e != null) { fire = true; args["event_label"] = e.label; args["event_kind"] = e.kind; args["event_where"] = e.where; }
                }
                if (!fire) continue;
                m.lastRunTick = now;
                try { MacroStart(m, args, "trigger"); } catch (ToolException) { }
            }
        }

        // ------------------------------------------------------------------ tools

        static Dictionary<string, object> MacroRunJson(MacroRun r, bool full)
        {
            var d = new Dictionary<string, object>
            {
                { "run_id", r.id }, { "macro", r.macro }, { "state", r.state }, { "started_by", r.by },
                { "steps_done", r.steps }, { "tool_calls", r.calls },
                { "started", r.startDate }, { "ended", r.endDate }, { "current_step", r.currentStep }
            };
            if (r.error != null) d["error"] = r.error;
            if (r.result != null) d["result"] = r.result;
            lock (r.log) d["log"] = full ? r.log.ToList() : r.log.Skip(Math.Max(0, r.log.Count - 25)).ToList();
            if (full) d["vars"] = r.vars;
            return d;
        }

        static MacroRun MacroFindRun(Args a)
        {
            lock (macroLock)
            {
                if (a.Has("run_id")) { int id = a.Int("run_id"); var r = macroRuns.FirstOrDefault(x => x.id == id); if (r == null) throw new ToolException("No run " + id); return r; }
                if (a.Has("name")) { var r2 = macroRuns.LastOrDefault(x => string.Equals(x.macro, a.Str("name"), StringComparison.OrdinalIgnoreCase)); if (r2 == null) throw new ToolException("No run of '" + a.Str("name") + "' yet"); return r2; }
                if (macroRuns.Count == 0) throw new ToolException("No macro has run yet.");
                return macroRuns[macroRuns.Count - 1];
            }
        }

        static IEnumerable<Tool> MacroToolDefs()
        {
            yield return new Tool
            {
                Name = "macro_save",
                Description = "Save (or replace) a named macro: a script of steps that the bridge runs for you, so a routine (fight a fire, check the cook, wait a day and report) costs one call instead of dozens. " +
                              "steps is a list; each step is ONE of: " +
                              "{\"call\":\"tool_name\",\"args\":{...},\"save\":\"var\",\"continue_on_error\":true}  (any bridge tool except macro_* and quit_game); " +
                              "{\"set\":\"var\",\"value\":X} or {\"set\":\"n\",\"add\":1}; " +
                              "{\"if\":COND,\"then\":[...],\"else\":[...]}; {\"repeat\":N,\"do\":[...]}; {\"while\":COND,\"do\":[...],\"max\":200}; {\"foreach\":\"listvar\",\"as\":\"item\",\"do\":[...]}; " +
                              "{\"wait_hours\":H,\"speed\":\"ultrafast\"} (in-game time; optional speed sets the clock first); {\"wait_seconds\":S}; {\"log\":\"text\"}; " +
                              "{\"run\":\"other_macro\",\"args\":{...},\"save\":\"var\"}; {\"stop\":true,\"value\":X} (ends the macro, X is its result). " +
                              "Variables: write $name or ${name.path.0} anywhere in args/values (a whole-string $x keeps its type, so numbers stay numbers). Run args are variables too. " +
                              "A saved call result is parsed JSON: ${fires.total}, ${cols.0.name}. $last is the latest result, $last_error the latest failure, $i the loop index. " +
                              "COND is {\"var\":\"fires.total\",\"op\":\">\",\"value\":0} with op truthy, exists, empty, ==, !=, >, <, >=, <=, contains; or {\"all\":[...]}, {\"any\":[...]}, {\"not\":COND}. " +
                              "Every call goes through the normal checks (player-mode limits, warnings, AI log). Limits: 5000 steps, 3000 tool calls, 3 macros at once.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Macro name (letters, digits, _ and -)", true),
                    Schema.Arr("steps", "The step list (see description). A JSON string is accepted too.", true),
                    Schema.Str("description", "What it does and which args it reads"),
                    Schema.Arr("params", "Names of the args the macro reads (documentation)")),
                Handler = a =>
                {
                    MacroLoad();
                    string name = a.ReqStr("name").Trim();
                    if (!Regex.IsMatch(name, @"^[A-Za-z0-9_\-]{1,48}$")) throw new ToolException("Macro names use letters, digits, _ and - (max 48).");
                    object raw = a.Raw("steps");
                    if (raw is string) { try { raw = Json.Parse((string)raw); } catch (Exception e) { throw new ToolException("steps is not valid JSON: " + e.Message); } }
                    var steps = raw as List<object>;
                    if (steps == null || steps.Count == 0) throw new ToolException("steps must be a non-empty list of step objects.");
                    var problems = new List<string>();
                    MacroValidate(steps, "", problems, 0);
                    if (problems.Count > 0) throw new ToolException("Macro not saved. Problems: " + string.Join(" | ", problems.Take(12)));
                    bool replaced = macros.ContainsKey(name);
                    MacroDef m;
                    if (!macros.TryGetValue(name, out m)) { m = new MacroDef { name = name }; macros[name] = m; }
                    m.steps = steps;
                    if (a.Has("description")) m.description = a.Str("description");
                    if (a.Raw("params") is List<object>) m.parameters = (List<object>)a.Raw("params");
                    MacroSave();
                    return "Saved macro '" + name + "' (" + steps.Count + " top-level steps)" + (replaced ? ", replacing the old one" : "") + ". Run it with macro_run.";
                }
            };

            yield return new Tool
            {
                Name = "macro_list",
                Description = "Saved macros with description, params, step count and trigger settings.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    MacroLoad();
                    return new Dictionary<string, object>
                    {
                        { "macros", macros.Values.OrderBy(m => m.name).Select(m => (object)m.ToJson(false)).ToList() },
                        { "file", MacroFile }
                    };
                }
            };

            yield return new Tool
            {
                Name = "macro_get",
                Description = "Full definition of one macro, steps included.",
                InputSchema = Schema.Of(Schema.Str("name", "Macro name", true)),
                Handler = a => MacroGet(a.ReqStr("name")).ToJson(true)
            };

            yield return new Tool
            {
                Name = "macro_delete",
                Description = "Delete a saved macro.",
                InputSchema = Schema.Of(Schema.Str("name", "Macro name", true)),
                Handler = a =>
                {
                    MacroDef m = MacroGet(a.ReqStr("name"));
                    macros.Remove(m.name);
                    MacroSave();
                    return "Deleted macro '" + m.name + "'";
                }
            };

            yield return new Tool
            {
                Name = "macro_run",
                Description = "Start a saved macro and return at once with a run_id. args is an object whose keys become variables inside the macro. " +
                              "wait_seconds (max 40) waits for it to finish first, so short macros return their result in one call. Poll macro_status for long ones.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Macro name", true),
                    Schema.Obj("args", "Variables for the macro, e.g. {\"pawn\":\"Mara\"}"),
                    Schema.Int("wait_seconds", "Wait up to this long for it to finish (0-40, default 0)")),
                RunsOnMainThread = false,
                Handler = a =>
                {
                    MacroDef def = MacroGet(a.ReqStr("name"));
                    MainThread.Invoke(() => { Util.Map(); return true; });
                    MacroRun run = MacroStart(def, a.Raw("args") as Dictionary<string, object>, "user");
                    int wait = Math.Max(0, Math.Min(40, a.Int("wait_seconds", 0)));
                    DateTime end = DateTime.UtcNow.AddSeconds(wait);
                    while (wait > 0 && run.state == "running" && DateTime.UtcNow < end) Thread.Sleep(200);
                    return MacroRunJson(run, false);
                }
            };

            yield return new Tool
            {
                Name = "macro_status",
                Description = "State of a macro run (default: the latest): running / finished / stopped / error, the step it is on, its log lines and result. " +
                              "wait_seconds (max 40) waits until it stops or the time is up. include_vars adds every variable.",
                InputSchema = Schema.Of(
                    Schema.Int("run_id", "Run id from macro_run (default: latest run)"),
                    Schema.Str("name", "Or: the latest run of this macro"),
                    Schema.Int("wait_seconds", "Wait up to this long for it to stop (0-40)"),
                    Schema.Bool("include_vars", "Include all variables and the whole log")),
                RunsOnMainThread = false,
                Handler = a =>
                {
                    MacroLoad();
                    MacroRun run = MacroFindRun(a);
                    int wait = Math.Max(0, Math.Min(40, a.Int("wait_seconds", 0)));
                    DateTime end = DateTime.UtcNow.AddSeconds(wait);
                    while (wait > 0 && run.state == "running" && DateTime.UtcNow < end) Thread.Sleep(200);
                    return MacroRunJson(run, a.Bool("include_vars", false));
                }
            };

            yield return new Tool
            {
                Name = "macro_stop",
                Description = "Cancel a running macro (run_id or name), or all=true for every running macro. disable_triggers=true also switches every trigger off.",
                InputSchema = Schema.Of(
                    Schema.Int("run_id", "Run to cancel"), Schema.Str("name", "Cancel the running run of this macro"),
                    Schema.Bool("all", "Cancel every running macro"), Schema.Bool("disable_triggers", "Also disable all macro triggers")),
                RunsOnMainThread = false,
                Handler = a =>
                {
                    MacroLoad();
                    int n = 0;
                    lock (macroLock)
                        foreach (var r in macroRuns)
                            if (r.state == "running" && (a.Bool("all") || (a.Has("run_id") && r.id == a.Int("run_id")) || (a.Has("name") && string.Equals(r.macro, a.Str("name"), StringComparison.OrdinalIgnoreCase))))
                            { r.cancel = true; n++; }
                    if (a.Bool("disable_triggers")) { foreach (var m in macros.Values) m.enabled = false; MacroSave(); }
                    return "Asked " + n + " macro run(s) to stop" + (a.Bool("disable_triggers") ? "; all triggers disabled" : "") + ". They stop before their next step.";
                }
            };

            yield return new Tool
            {
                Name = "macro_trigger",
                Description = "Run a macro automatically: every_hours (in-game hours, while the clock is running) and/or on_important_event (a raid, death or other bad letter; the macro gets event_label, event_kind, event_where as variables). " +
                              "enabled=false turns the trigger off. A triggered macro that errors disables its own trigger. Triggers are saved with the macro and need the game to be playing.",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Macro name", true),
                    Schema.Num("every_hours", "Run every N in-game hours (0 = off)"),
                    Schema.Bool("on_important_event", "Run when an important letter arrives"),
                    Schema.Bool("enabled", "Turn the trigger on or off (default true)")),
                Handler = a =>
                {
                    MacroDef m = MacroGet(a.ReqStr("name"));
                    if (a.Has("every_hours")) m.everyHours = Math.Max(0, a.Float("every_hours"));
                    if (a.Has("on_important_event")) m.onEvent = a.Bool("on_important_event");
                    m.enabled = a.Bool("enabled", true);
                    m.lastRunTick = Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame : -1;
                    m.lastEventSeq = EventLog.LastImportantSeq;
                    MacroSave();
                    return m.ToJson(false);
                }
            };
        }
    }
}
