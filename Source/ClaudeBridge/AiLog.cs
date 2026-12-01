using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using RimWorld;
using UnityEngine;
using Verse;

namespace ClaudeBridge
{
    /// <summary>One thing Claude did through the bridge (a tool call), with where in the world it happened.</summary>
    public class AiLogEntry
    {
        public int seq;
        public int tick;
        public string date = "";
        public string tool = "";
        public bool isRead;
        public bool error;
        public string args = "";
        public string result = "";
        public string summary = "";
        public bool hasCell;
        public int mapId = -1;
        public int x1, z1, x2, z2;
        public string where = "";
        public float arrowUntil;
    }

    public class AiWait
    {
        public string label = "";
        public int startTick;
        public float hours; // 0 = open ended
    }

    /// <summary>
    /// The "AI log": a record of every bridge action (what Claude changed and, optionally, what it looked at),
    /// with the cell or area it affected, arrows in the world pointing at those places, and a timer section
    /// (current play_for run and things Claude is waiting on). Everything here runs on the main thread.
    /// </summary>
    public static class AiLog
    {
        public const int MaxEntries = 500;
        public static readonly List<AiLogEntry> Entries = new List<AiLogEntry>();
        public static readonly List<AiWait> Waits = new List<AiWait>();
        static readonly List<AiLogEntry> arrowing = new List<AiLogEntry>();
        static readonly Dictionary<string, int[]> planBounds = new Dictionary<string, int[]>();
        static int nextSeq = 1;
        static Game trackedGame;

        // ---- timer state (play_for / play_start)
        public static bool RunActive;
        public static int RunStartTick = -1;
        public static float RunHours;
        public static string RunSpeed = "";
        public static string RunReason;
        public static double RunDone;

        static readonly Regex readName = new Regex(
            "^(get_|list_|find_|inspect_|check_|query_|screenshot|plan_view|trade_list|world_object_gizmos|read_|describe_|play_status|ai_log_read|show_ai_log_entries)",
            RegexOptions.Compiled);

        public static bool IsRead(string tool) => readName.IsMatch(tool ?? "");

        static void ResetIfNewGame()
        {
            if (ReferenceEquals(trackedGame, Current.Game)) return;
            trackedGame = Current.Game;
            Entries.Clear(); Waits.Clear(); arrowing.Clear(); planBounds.Clear();
            nextSeq = 1;
            RunActive = false; RunStartTick = -1; RunReason = null;
        }

        // ------------------------------------------------------------------ recording

        /// <summary>Called by the MCP server after every tool call (on any thread); never throws.</summary>
        public static void RecordSafe(string tool, Dictionary<string, object> args, object result, bool error)
        {
            try { MainThread.Invoke(() => { Record(tool, args, result, error); return true; }, 5000); }
            catch { }
        }

        static void Record(string tool, Dictionary<string, object> args, object result, bool error)
        {
            if (Current.ProgramState != ProgramState.Playing) return;
            ResetIfNewGame();
            var s = ClaudeBridgeMod.Settings;
            if (s == null) return;
            if (args == null) args = new Dictionary<string, object>();
            if (!error) LearnPlanBounds(tool, args, result);

            bool read = IsRead(tool);
            if (read ? !s.logReads : !s.logChanges) return;

            var e = new AiLogEntry { seq = nextSeq++, tool = tool, isRead = read, error = error };
            try { e.tick = Find.TickManager.TicksGame; e.date = Util.DateString(); } catch { }
            e.args = Clip(SafeJson(args), 500);
            e.result = result is ToolImage ? "(picture)" : Clip(result is string str ? str : SafeJson(result), 700);
            e.summary = Summarize(tool, args, error);
            try { Locate(e, tool, args); } catch { }

            Entries.Add(e);
            if (Entries.Count > MaxEntries) Entries.RemoveRange(0, Entries.Count - MaxEntries);
            if (e.hasCell && !read && s.autoArrows) AddArrow(e, 10f);
        }

        static string SafeJson(object o)
        {
            try { return Json.Serialize(o); } catch { return Convert.ToString(o); }
        }

        static string Clip(string t, int max)
        {
            if (t == null) return "";
            t = t.Replace("\r", " ").Replace("\n", " ");
            return t.Length <= max ? t : t.Substring(0, max) + "...";
        }

        static string Summarize(string tool, Dictionary<string, object> args, bool error)
        {
            var parts = new List<string>();
            foreach (var kv in args)
            {
                string v = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "";
                if (v.Length > 28) v = v.Substring(0, 28) + "..";
                parts.Add(kv.Key + "=" + v);
                if (parts.Count >= 5) break;
            }
            string text = string.Join(" ", parts.ToArray());
            if (error) text = "FAILED  " + text;
            return Clip(text, 95);
        }

        // ------------------------------------------------------------------ where did it happen

        static bool TryInt(Dictionary<string, object> a, string k, out int v)
        {
            v = 0;
            if (a == null || !a.TryGetValue(k, out object o) || o == null) return false;
            if (o is int i) { v = i; return true; }
            if (o is long l) { v = (int)l; return true; }
            if (o is double d) { v = (int)Math.Round(d); return true; }
            return int.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
        }

        static string Str(Dictionary<string, object> a, string k)
        {
            return a != null && a.TryGetValue(k, out object o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : null;
        }

        static void LearnPlanBounds(string tool, Dictionary<string, object> args, object result)
        {
            if (tool == null || !tool.StartsWith("plan_")) return;
            string name = Str(args, "name");
            if (name == null) return;
            if (tool == "plan_new") { planBounds.Remove(name); return; }
            var d = result as Dictionary<string, object>;
            if (d == null || !d.TryGetValue("bounds", out object bo) || !(bo is string bs)) return;
            Match m = Regex.Match(bs, @"x\s*(-?\d+)\.\.(-?\d+),\s*z\s*(-?\d+)\.\.(-?\d+)");
            if (!m.Success) return;
            planBounds[name] = new[]
            {
                int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)
            };
        }

        static void Locate(AiLogEntry e, string tool, Dictionary<string, object> a)
        {
            Map map = Find.CurrentMap;
            if (map == null) return;
            int x1 = 0, z1 = 0, x2 = 0, z2 = 0;
            bool found = false;

            string planName = Str(a, "name");
            if (tool == "plan_apply" && planName != null && planBounds.TryGetValue(planName, out int[] b))
            {
                TryInt(a, "offset_x", out int ox);
                TryInt(a, "offset_z", out int oz);
                x1 = b[0] + ox; x2 = b[1] + ox; z1 = b[2] + oz; z2 = b[3] + oz;
                found = true;
            }
            if (!found && TryInt(a, "x", out int x) && TryInt(a, "z", out int z))
            {
                x1 = x2 = x; z1 = z2 = z;
                if (TryInt(a, "x2", out int xx)) x2 = xx;
                if (TryInt(a, "z2", out int zz)) z2 = zz;
                found = true;
            }
            if (!found && TryInt(a, "thing_id", out int id))
            {
                Thing t = map.listerThings.AllThings.FirstOrDefault(th => th.thingIDNumber == id);
                if (t != null && t.Spawned)
                {
                    CellRect r = t.OccupiedRect();
                    x1 = r.minX; x2 = r.maxX; z1 = r.minZ; z2 = r.maxZ;
                    found = true;
                }
            }
            if (!found)
            {
                foreach (string key in new[] { "pawn", "negotiator", "colonist" })
                {
                    string v = Str(a, key);
                    if (string.IsNullOrEmpty(v)) continue;
                    try
                    {
                        Pawn p = Util.FindColonist(v.Split(',')[0].Trim());
                        if (p != null && p.Spawned) { x1 = x2 = p.Position.x; z1 = z2 = p.Position.z; found = true; break; }
                    }
                    catch { }
                }
            }
            if (!found) return;

            int sx = map.Size.x - 1, sz = map.Size.z - 1;
            int ax = Mathf.Clamp(Math.Min(x1, x2), 0, sx), bx = Mathf.Clamp(Math.Max(x1, x2), 0, sx);
            int az = Mathf.Clamp(Math.Min(z1, z2), 0, sz), bz = Mathf.Clamp(Math.Max(z1, z2), 0, sz);
            e.x1 = ax; e.x2 = bx; e.z1 = az; e.z2 = bz;
            e.mapId = map.uniqueID;
            e.hasCell = true;
            e.where = (ax == bx ? ax.ToString() : ax + "-" + bx) + "," + (az == bz ? az.ToString() : az + "-" + bz);
        }

        // ------------------------------------------------------------------ arrows and jumping

        static MethodInfo arrowM, circleM, jumpM;
        static bool reflected;

        static void Reflect()
        {
            if (reflected) return;
            reflected = true;
            try
            {
                arrowM = typeof(GenDraw).GetMethod("DrawArrowPointingAt", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Vector3), typeof(bool) }, null);
                circleM = typeof(GenDraw).GetMethod("DrawCircleOutline", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Vector3), typeof(float) }, null);
                jumpM = typeof(CameraJumper).GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m =>
                    m.Name == "TryJump" && m.GetParameters().Length >= 2 &&
                    m.GetParameters()[0].ParameterType == typeof(IntVec3) && m.GetParameters()[1].ParameterType == typeof(Map));
            }
            catch { }
        }

        public static void AddArrow(AiLogEntry e, float seconds)
        {
            e.arrowUntil = Time.realtimeSinceStartup + seconds;
            if (!arrowing.Contains(e)) arrowing.Add(e);
        }

        /// <summary>Move the camera to where the entry happened, and point an arrow there.</summary>
        public static void Jump(AiLogEntry e)
        {
            if (!e.hasCell) return;
            Map map = Find.Maps.FirstOrDefault(m => m.uniqueID == e.mapId);
            if (map == null) return;
            Reflect();
            var c = new IntVec3((e.x1 + e.x2) / 2, 0, (e.z1 + e.z2) / 2);
            try
            {
                if (jumpM != null)
                {
                    var ps = jumpM.GetParameters();
                    var args = new object[ps.Length];
                    args[0] = c; args[1] = map;
                    for (int i = 2; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType;
                        object dv = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                        if (pt.IsEnum) args[i] = Enum.ToObject(pt, dv ?? 0);
                        else if (dv != null) args[i] = dv;
                        else args[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                    }
                    jumpM.Invoke(null, args);
                }
            }
            catch { }
            if (ClaudeBridgeMod.Settings.clickArrows) AddArrow(e, 12f);
        }

        /// <summary>Per frame: track the timer and draw arrows. Called from MainThread.Update.</summary>
        public static void Update()
        {
            ActivityLog.Tick();
            if (Current.ProgramState != ProgramState.Playing || Find.TickManager == null) return;
            ResetIfNewGame();
            PollRun();

            if (arrowing.Count == 0) return;
            Reflect();
            Map cur = Find.CurrentMap;
            float now = Time.realtimeSinceStartup;
            for (int i = arrowing.Count - 1; i >= 0; i--)
            {
                AiLogEntry e = arrowing[i];
                if (e.arrowUntil < now) { arrowing.RemoveAt(i); continue; }
                if (cur == null || e.mapId != cur.uniqueID) continue;
                try
                {
                    var c = new IntVec3((e.x1 + e.x2) / 2, 0, (e.z1 + e.z2) / 2);
                    Vector3 pos = c.ToVector3Shifted();
                    if (arrowM != null) arrowM.Invoke(null, new object[] { pos, false });
                    int w = Math.Max(e.x2 - e.x1, e.z2 - e.z1) + 1;
                    if (w > 1 && circleM != null) circleM.Invoke(null, new object[] { pos, w / 2f + 1f });
                }
                catch { arrowing.RemoveAt(i); }
            }
        }

        // ------------------------------------------------------------------ timer

        public static void RunBegin(float hours, string speed)
        {
            if (Current.ProgramState != ProgramState.Playing) return;
            ResetIfNewGame();
            RunActive = true;
            RunStartTick = Find.TickManager.TicksGame;
            RunHours = hours;
            RunSpeed = speed ?? "";
            RunReason = null;
            RunDone = 0;
        }

        public static void RunEnd(string reason)
        {
            if (RunStartTick < 0 || Current.ProgramState != ProgramState.Playing) return;
            RunActive = false;
            RunDone = Math.Max(0, (Find.TickManager.TicksGame - RunStartTick) / (double)GenDate.TicksPerHour);
            RunReason = reason;
        }

        static void PollRun()
        {
            if (!RunActive) return;
            bool running = EventLog.PlayUntilTick >= 0 && !Find.TickManager.Paused;
            if (running) return;
            RunActive = false;
            RunDone = Math.Max(0, (Find.TickManager.TicksGame - RunStartTick) / (double)GenDate.TicksPerHour);
            if (RunReason == null) RunReason = RunDone >= RunHours - 0.01 ? "finished" : "paused or stopped early";
        }

        /// <summary>Lines for the timer section: the run label, its progress (0..1, or -1), and what Claude is waiting on.</summary>
        public static void TimerInfo(out string runLabel, out float progress, List<string> waitLines)
        {
            progress = -1f;
            if (Current.ProgramState != ProgramState.Playing || RunStartTick < 0)
            {
                runLabel = "No timed run yet (play_for / play_start).";
            }
            else if (RunActive)
            {
                double done = Math.Max(0, (Find.TickManager.TicksGame - RunStartTick) / (double)GenDate.TicksPerHour);
                progress = RunHours <= 0 ? 0f : Mathf.Clamp01((float)(done / RunHours));
                runLabel = "Running " + RunSpeed + ": " + done.ToString("0.0", CultureInfo.InvariantCulture) + " / " +
                           RunHours.ToString("0.#", CultureInfo.InvariantCulture) + " in-game hours";
            }
            else
            {
                progress = RunHours <= 0 ? 0f : Mathf.Clamp01((float)(RunDone / RunHours));
                runLabel = "Last run: " + RunDone.ToString("0.0", CultureInfo.InvariantCulture) + " of " +
                           RunHours.ToString("0.#", CultureInfo.InvariantCulture) + " h (" + (RunReason ?? "stopped") + ")";
            }

            if (Current.ProgramState != ProgramState.Playing) return;
            int now = Find.TickManager.TicksGame;
            foreach (AiWait w in Waits)
            {
                double waited = (now - w.startTick) / (double)GenDate.TicksPerHour;
                string t = "Waiting: " + w.label + "  (" + waited.ToString("0.0", CultureInfo.InvariantCulture) + " h";
                if (w.hours > 0) t += " of " + w.hours.ToString("0.#", CultureInfo.InvariantCulture) + (waited >= w.hours ? ", due" : "");
                waitLines.Add(t + ")");
            }
            try
            {
                Map map = Find.CurrentMap;
                if (map != null)
                {
                    int bp = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Count;
                    int fr = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame).Count;
                    if (bp + fr > 0) waitLines.Add("Waiting: " + bp + " blueprint(s) and " + fr + " frame(s) to be built");
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ window

        public static void Toggle()
        {
            var w = Find.WindowStack.WindowOfType<Window_AiLog>();
            if (w != null) w.Close();
            else Find.WindowStack.Add(new Window_AiLog());
        }

        public static void Open()
        {
            if (Find.WindowStack.WindowOfType<Window_AiLog>() == null) Find.WindowStack.Add(new Window_AiLog());
        }
    }

    public class Window_AiLog : Window
    {
        Vector2 scroll;
        static readonly Color readColor = new Color(0.62f, 0.62f, 0.62f);
        static readonly Color errorColor = new Color(1f, 0.45f, 0.4f);

        public Window_AiLog()
        {
            draggable = true;
            resizeable = true;
            doCloseX = true;
            closeOnClickedOutside = false;
            absorbInputAroundWindow = false;
            preventCameraMotion = false;
            forcePause = false;
            focusWhenOpened = false;
            onlyOneOfTypeAllowed = true;
            optionalTitle = "Claude's AI log";
        }

        public override Vector2 InitialSize => new Vector2(560f, 640f);

        public override void DoWindowContents(Rect inRect)
        {
            var s = ClaudeBridgeMod.Settings;
            Text.Font = GameFont.Small;
            float y = inRect.y;

            // ---- timer section
            Widgets.Label(new Rect(inRect.x, y, inRect.width, 24f), "Timer");
            y += 24f;
            var box = new Rect(inRect.x, y, inRect.width, 128f);
            Widgets.DrawMenuSection(box);
            Rect inner = box.ContractedBy(6f);
            var waitLines = new List<string>();
            AiLog.TimerInfo(out string runLabel, out float progress, waitLines);
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 24f), runLabel);
            if (progress >= 0f) Widgets.FillableBar(new Rect(inner.x, inner.y + 26f, inner.width, 16f), progress);
            float wy = inner.y + 46f;
            if (waitLines.Count == 0)
            {
                GUI.color = readColor;
                Widgets.Label(new Rect(inner.x, wy, inner.width, 22f), "Not waiting on anything.");
                GUI.color = Color.white;
            }
            for (int i = 0; i < waitLines.Count && i < 4; i++)
            {
                string line = waitLines[i];
                if (i == 3 && waitLines.Count > 4) line += "  (+" + (waitLines.Count - 4) + " more)";
                Widgets.Label(new Rect(inner.x, wy, inner.width, 22f), line);
                wy += 20f;
            }
            y += 128f + 8f;

            // ---- settings row
            float half = inner.width / 2f;
            bool v1 = s.logChanges, v2 = s.logReads, v3 = s.autoArrows, v4 = s.clickArrows;
            Widgets.CheckboxLabeled(new Rect(inRect.x, y, half, 24f), "Log changes", ref s.logChanges);
            Widgets.CheckboxLabeled(new Rect(inRect.x + half + 6f, y, half - 6f, 24f), "Log lookups (reads)", ref s.logReads);
            y += 24f;
            Widgets.CheckboxLabeled(new Rect(inRect.x, y, half, 24f), "Arrow when it happens", ref s.autoArrows);
            Widgets.CheckboxLabeled(new Rect(inRect.x + half + 6f, y, half - 6f, 24f), "Arrow on click", ref s.clickArrows);
            y += 26f;
            if (v1 != s.logChanges || v2 != s.logReads || v3 != s.autoArrows || v4 != s.clickArrows) s.Write();

            GUI.color = readColor;
            Widgets.Label(new Rect(inRect.x, y, inRect.width - 100f, 22f), AiLog.Entries.Count + " entries (click one with a location to jump there)");
            GUI.color = Color.white;
            if (Widgets.ButtonText(new Rect(inRect.xMax - 90f, y, 90f, 22f), "Clear log")) AiLog.Entries.Clear();
            y += 26f;

            // ---- entries, newest first
            var listRect = new Rect(inRect.x, y, inRect.width, inRect.yMax - y);
            const float rowH = 44f;
            var entries = AiLog.Entries;
            var view = new Rect(0f, 0f, listRect.width - 18f, Math.Max(listRect.height, entries.Count * rowH));
            Widgets.BeginScrollView(listRect, ref scroll, view);
            for (int i = 0; i < entries.Count; i++)
            {
                AiLogEntry e = entries[entries.Count - 1 - i];
                var row = new Rect(0f, i * rowH, view.width, rowH);
                if (row.yMax < scroll.y || row.y > scroll.y + listRect.height) continue;

                Widgets.DrawHighlightIfMouseover(row);
                Color c = e.error ? errorColor : e.isRead ? readColor : Color.white;
                GUI.color = c;
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(row.x + 4f, row.y, row.width - 170f, 22f), e.tool + "   " + e.date);
                if (e.hasCell)
                {
                    TextAnchor old = Text.Anchor;
                    Text.Anchor = TextAnchor.UpperRight;
                    Widgets.Label(new Rect(row.xMax - 166f, row.y, 162f, 22f), "-> " + e.where);
                    Text.Anchor = old;
                }
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(row.x + 4f, row.y + 21f, row.width - 8f, 22f), e.summary);
                Text.Font = GameFont.Small;
                GUI.color = Color.white;

                TooltipHandler.TipRegion(row, e.tool + " " + e.args + "\n\n" + e.result);
                if (Widgets.ButtonInvisible(row) && e.hasCell) AiLog.Jump(e);
            }
            Widgets.EndScrollView();
        }
    }

    /// <summary>Draws the small "AI log" button in the top-left corner while a game is running.</summary>
    public class AiLogGameComponent : GameComponent
    {
        public AiLogGameComponent(Game game) { }

        public override void GameComponentOnGUI()
        {
            var s = ClaudeBridgeMod.Settings;
            if (s == null || !s.showLogButton || Current.ProgramState != ProgramState.Playing) return;
            Text.Font = GameFont.Small;
            if (Widgets.ButtonText(new Rect(8f, 8f, 84f, 26f), "AI log")) AiLog.Toggle();
        }
    }
}
