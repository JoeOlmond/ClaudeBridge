using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>One thing the AI did, already phrased for a human. Safe to hand to the web UI.</summary>
    public sealed class ActivityEntry
    {
        public int seq;
        public string time;          // real time, ISO 8601 UTC
        public string date = "";     // in-game date
        public string tool = "";
        public string kind = "look"; // look | change | design | time | error
        public string text = "";     // the sentence
        public List<string> details = new List<string>();
        public string args = "", result = "";
        public bool ok = true;
        public long ms;
        public int[] area;           // map x1,z1,x2,z2 when the action had a place
        public string design;        // design name when it concerned one

        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>
            {
                { "seq", seq }, { "time", time }, { "date", date }, { "tool", tool }, { "kind", kind }, { "text", text }, { "details", details },
                { "args", args }, { "result", result }, { "ok", ok }, { "ms", ms }
            };
            if (area != null) d["area"] = area.Select(v => (object)v).ToList();
            if (design != null) d["design"] = design;
            return d;
        }
    }

    /// <summary>
    /// A complete, human-readable record of every tool call, independent of the in-game AI log window.
    /// Thread-safe (written from the HTTP thread, read by the web UI), capped in memory and appended to a file so it survives restarts.
    /// </summary>
    public static class ActivityLog
    {
        const int MaxMemory = 3000;
        static readonly object sync = new object();
        static readonly List<ActivityEntry> entries = new List<ActivityEntry>();
        static int nextSeq = 1;
        static bool loaded;
        static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "ClaudeBridgeActivity.jsonl");

        // ---- what is happening right now (set by the HTTP thread, read by the UI)
        public static volatile string RunningTool;
        public static DateTime RunningSince;
        public static string RunningText;

        // ---- game snapshot, refreshed on the main thread every half second
        public static readonly Dictionary<string, object> Status = new Dictionary<string, object>();
        static float nextStatus;

        static void EnsureLoaded()
        {
            if (loaded) return; loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath).Reverse().Take(1500).Reverse())
                {
                    if (!(Json.Parse(line) is Dictionary<string, object> d)) continue;
                    var e = new ActivityEntry
                    {
                        seq = nextSeq++, time = Str(d, "time"), date = Str(d, "date"), tool = Str(d, "tool"), kind = Str(d, "kind"), text = Str(d, "text"), args = Str(d, "args"), result = Str(d, "result"),
                        ok = !d.TryGetValue("ok", out object ok) || !(ok is bool b) || b, ms = d.TryGetValue("ms", out object ms) && ms is double msd ? (long)msd : 0, design = Str(d, "design")
                    };
                    if (d.TryGetValue("details", out object de) && de is List<object> dl) e.details = dl.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToList();
                    if (d.TryGetValue("area", out object ar) && ar is List<object> al && al.Count == 4) e.area = al.Select(x => (int)Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray();
                    e.details.Insert(0, "(from an earlier session)"); entries.Add(e);
                }
            }
            catch (Exception ex) { Log.Warning("[ClaudeBridge] could not load activity history: " + ex.Message); }
        }

        static string Str(Dictionary<string, object> d, string k) => d.TryGetValue(k, out object v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";

        public static void Begin(string tool, Dictionary<string, object> args)
        {
            RunningTool = tool; RunningSince = DateTime.UtcNow;
            try { RunningText = Narrator.Starting(tool, args); } catch { RunningText = tool; }
        }

        public static void End() { RunningTool = null; RunningText = null; }

        /// <summary>Record a finished call. Never throws.</summary>
        public static void Record(string tool, Dictionary<string, object> args, object result, bool error, long ms)
        {
            try
            {
                args = args ?? new Dictionary<string, object>();
                var e = Narrator.Describe(tool, args, result, error);
                e.time = DateTime.UtcNow.ToString("o"); e.tool = tool; e.ok = !error; e.ms = ms;
                e.args = Clip(Json.Serialize(args), 700);
                e.result = result is ToolImage ? "(picture)" : Clip(result is string s ? s : Json.Serialize(result), 2500);
                lock (sync)
                {
                    EnsureLoaded();
                    e.date = Convert.ToString(Status.TryGetValue("date", out object dt) ? dt : "", CultureInfo.InvariantCulture);
                    e.seq = nextSeq++;
                    entries.Add(e);
                    if (entries.Count > MaxMemory) entries.RemoveRange(0, entries.Count - MaxMemory);
                    try { File.AppendAllText(FilePath, Json.Serialize(e.ToJson()) + "\n", Encoding.UTF8); } catch { }
                }
            }
            catch (Exception ex) { Log.Warning("[ClaudeBridge] activity log failed: " + ex.Message); }
        }

        public static List<ActivityEntry> Since(int seq, int limit)
        {
            lock (sync) { EnsureLoaded(); return entries.Where(e => e.seq > seq).Take(limit).ToList(); }
        }

        public static int Latest { get { lock (sync) { EnsureLoaded(); return entries.Count == 0 ? 0 : entries[entries.Count - 1].seq; } } }

        /// <summary>Last N entries (for first page load).</summary>
        public static List<ActivityEntry> Tail(int n)
        {
            lock (sync) { EnsureLoaded(); return entries.Skip(Math.Max(0, entries.Count - n)).ToList(); }
        }

        static string Clip(string t, int max) { if (t == null) return ""; t = t.Replace("\r", " "); return t.Length <= max ? t : t.Substring(0, max) + "..."; }

        // ------------------------------------------------------------------ main thread snapshot

        public static void Tick()
        {
            if (UnityEngine.Time.realtimeSinceStartup < nextStatus) return;
            nextStatus = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            try
            {
                var s = new Dictionary<string, object>
                {
                    { "program_state", Current.ProgramState.ToString() }, { "mode", Policy.Describe() }, { "version", McpServer.Version }, { "tools", Tools.All.Count }
                };
                if (Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null)
                {
                    var tm = Find.TickManager;
                    s["date"] = Util.DateString(); s["paused"] = tm.Paused; s["speed"] = tm.CurTimeSpeed.ToString(); s["tick"] = tm.TicksGame;
                    s["colonists"] = PawnsFinder.AllMaps_FreeColonistsSpawned.Count; s["map"] = Find.CurrentMap.Parent?.LabelCap.ToString();
                    s["map_w"] = Find.CurrentMap.Size.x; s["map_z"] = Find.CurrentMap.Size.z;
                    try
                    {
                        var cols = PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => p.Map == Find.CurrentMap).ToList();
                        if (cols.Count > 0) { s["focus_x"] = (int)cols.Average(p => p.Position.x); s["focus_z"] = (int)cols.Average(p => p.Position.z); }
                    }
                    catch { }
                    var run = new Dictionary<string, object> { { "active", AiLog.RunActive }, { "hours", AiLog.RunHours }, { "speed", AiLog.RunSpeed }, { "reason", AiLog.RunReason } };
                    if (AiLog.RunActive && AiLog.RunStartTick >= 0) run["done_hours"] = Math.Round((tm.TicksGame - AiLog.RunStartTick) / (double)GenDate.TicksPerHour, 2);
                    s["run"] = run;
                    var waits = new List<object>(); AiLog.TimerInfo(out string runLabel, out float prog, new List<string>());
                    foreach (AiWait w in AiLog.Waits.ToList()) waits.Add(w.label + (w.hours > 0 ? " (" + w.hours.ToString("0.#", CultureInfo.InvariantCulture) + " h)" : ""));
                    var lines = new List<string>(); AiLog.TimerInfo(out _, out _, lines); foreach (string l in lines.Where(l => l.Contains("blueprint"))) waits.Add(l.Replace("Waiting: ", ""));
                    s["waiting"] = waits;
                }
                lock (sync) { Status.Clear(); foreach (var kv in s) Status[kv.Key] = kv.Value; }
            }
            catch { }
        }

        public static Dictionary<string, object> StatusSnapshot()
        {
            var d = new Dictionary<string, object>();
            lock (sync) foreach (var kv in Status) d[kv.Key] = kv.Value;
            string rt = RunningTool;
            if (rt != null) d["running"] = new Dictionary<string, object> { { "tool", rt }, { "text", RunningText ?? rt }, { "seconds", Math.Round((DateTime.UtcNow - RunningSince).TotalSeconds, 1) } };
            d["latest_seq"] = Latest; d["designs"] = Design.DesignStore.Names().Count;
            return d;
        }
    }
}
