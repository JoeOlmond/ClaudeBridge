using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>Registry of every tool exposed over MCP. Each area lives in its own partial file.</summary>
    public static partial class Tools
    {
        static List<Tool> all;

        public static List<Tool> All
        {
            get
            {
                if (all == null)
                {
                    var list = new List<Tool>();
                    list.AddRange(TimeTools());
                    list.AddRange(ColonyTools());
                    list.AddRange(MapTools());
                    list.AddRange(OrderTools());
                    list.AddRange(RoyaltyTools());
                    list.AddRange(PlanTools());
                    list.AddRange(ViewTools());
                    list.AddRange(GameTools());
                    list.AddRange(DialogTools());
                    list.AddRange(ZoneTools());
                    list.AddRange(LetterTools());
                    list.AddRange(ControlTools());
                    list.AddRange(ManageTools());
                    list.AddRange(PeopleTools());
                    list.AddRange(InfoTools());
                    list.AddRange(WorldTools());
                    list.AddRange(DlcTools());
                    list.AddRange(ShellTools());
                    list.AddRange(CheckTools());
                    list.AddRange(LogTools());
                    list.AddRange(GearTools());
                    list.AddRange(BuildOrderTools());
                    list.AddRange(MacroToolDefs());
                    list.AddRange(CombatTools());
                    list.AddRange(CombatTestTools());
                    list.AddRange(DesignToolDefs());
                    list.AddRange(NoteTools());
                    list.AddRange(GuideTools());
                    all = list;
                }
                return all;
            }
        }

        // ------------------------------------------------------------------ game & time

        static IEnumerable<Tool> TimeTools()
        {
            yield return new Tool
            {
                Name = "get_game_state",
                Description = "Where the game is (main menu, loading, playing), whether it is paused, speed, date, and the latest event number. Cheap; call first.",
                InputSchema = Schema.Of(),
                Handler = a => GameState()
            };

            yield return new Tool
            {
                Name = "set_time",
                Description = "Pause, unpause, or set game speed. speed: paused, normal (1x), fast (3x), superfast (6x), ultrafast (the fastest, 15x; the preferred speed). " +
                              "No stop time is needed: the game simply keeps running at that speed until you pause it. With stop_on_events (default true) an important letter (raid, death, bad event) pauses it. " +
                              "Check get_game_state afterwards: if speed reads lower than asked, this game version refused it.",
                InputSchema = Schema.Of(Schema.Enum("speed", "Target speed", true, "paused", "normal", "fast", "superfast", "ultrafast"),
                    Schema.Bool("stop_on_events", "Pause automatically when an important letter arrives (default true)")),
                Handler = a =>
                {
                    Util.Map();
                    EventLog.PlayUntilTick = -1;
                    EventLog.PlayDeadlineRealtime = -1f;
                    EventLog.AlwaysStopOnImportant = a.Bool("stop_on_events", true);
                    TimeSpeed sp = ParseSpeed(a.ReqStr("speed"));
                    if (sp == TimeSpeed.Paused) EventLog.StopPlay("set_time paused"); else EventLog.SetSpeed(sp);
                    return GameState();
                }
            };

            yield return new Tool
            {
                Name = "play_for",
                Description = "Let the game run for some in-game hours (1 hour = 2500 ticks, 1 day = 24 hours) and then pause. " +
                              "Stops early if an important letter arrives (raid, death, bad event) unless stop_on_events=false, " +
                              "or after max_real_seconds. Returns the events that happened. Give orders first, then call this.",
                InputSchema = Schema.Of(
                    Schema.Num("hours", "In-game hours to run (0.1 to 72)", true),
                    Schema.Enum("speed", "Speed while running (default ultrafast, the fastest)", false, "normal", "fast", "superfast", "ultrafast"),
                    Schema.Bool("stop_on_events", "Stop early on important letters (default true)"),
                    Schema.Int("max_real_seconds", "Wall-clock cap (default 90, max 300)"),
                    Schema.Bool("include_macro_events", "Also list Macro started/finished events (default false)")),
                RunsOnMainThread = false, // waits on this (HTTP) thread, polls the main thread
                Handler = PlayFor
            };

            yield return new Tool
            {
                Name = "get_events",
                Description = "Letters (raids, deaths, mental breaks, visitors, quests...) logged since event number `since` (default: last 20).",
                InputSchema = Schema.Of(Schema.Int("since", "Return events with seq greater than this"),
                    Schema.Bool("include_macro_events", "Also list Macro started/finished events (default false)")),
                Handler = a =>
                {
                    int since = a.Has("since") ? a.Int("since") : Math.Max(0, EventLog.LatestSeq - 20);
                    return new Dictionary<string, object>
                    {
                        { "latest_seq", EventLog.LatestSeq },
                        { "events", EventLog.Since(since).Where(e => a.Bool("include_macro_events") || e.kind != "Macro").Select(e => e.ToJson()).ToList() }
                    };
                }
            };
        }

        static Dictionary<string, object> GameState()
        {
            var d = new Dictionary<string, object>
            {
                { "program_state", Current.ProgramState.ToString() },
                { "bridge_mode", Policy.Describe() }
            };
            if (Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null)
            {
                var tm = Find.TickManager;
                d["paused"] = tm.Paused;
                if (tm.Paused) d["pause_source"] = PauseSource();
                if (PawnsFinder.AllMaps_FreeColonistsSpawned.Count == 0 && tm.TicksGame < GenDate.TicksPerHour) d["colonists_note"] = "Colonists are still arriving (drop pods land in the first hour).";
                d["speed"] = tm.CurTimeSpeed.ToString();
                d["tick"] = tm.TicksGame;
                d["date"] = Util.DateString();
                d["map"] = Find.CurrentMap.Parent?.LabelCap.ToString();
                d["map_size"] = Find.CurrentMap.Size.x + "x" + Find.CurrentMap.Size.z;
                d["colonists"] = PawnsFinder.AllMaps_FreeColonistsSpawned.Count;
                d["latest_event_seq"] = EventLog.LatestSeq;
                d["latest_message_seq"] = MessageLog.LatestSeq;
                d["maps"] = Find.Maps.Count;
                d["auto_pause_on_threats"] = ClaudeBridgeMod.Settings.autoPauseOnThreats;
                d["god_mode"] = Policy.GodMode;
                var dlg = OpenDialogs();
                if (dlg.Count > 0) { d["open_dialogs"] = dlg; d["note"] = "A dialog is open and may be holding the game paused. See get_open_dialogs / click_dialog_button / close_dialog."; }
            }
            else if (LongEventHandler.AnyEventNowOrWaiting)
            {
                d["note"] = "The game is loading. Try again in a few seconds.";
            }
            else
            {
                d["note"] = "No game loaded. Ask the user to start or load a colony.";
            }
            return d;
        }

        static TimeSpeed ParseSpeed(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "paused": case "pause": return TimeSpeed.Paused;
                case "normal": case "1": return TimeSpeed.Normal;
                case "fast": case "2": return TimeSpeed.Fast;
                case "superfast": case "3": return TimeSpeed.Superfast;
                case "ultrafast": case "4": return TimeSpeed.Ultrafast;
                default: throw new ToolException("Unknown speed '" + s + "'");
            }
        }

        static int playBusy;

        static object PlayFor(Args a)
        {
            // One play_for at a time: they share one global clock target, so overlapping calls corrupt each other.
            // (A client-side timeout does not stop the call that is already running here.)
            if (System.Threading.Interlocked.CompareExchange(ref playBusy, 1, 0) != 0)
                throw new ToolException("Another play_for is still running (a call whose client timed out keeps running here for up to " +
                    "max_real_seconds). Wait for it, poll get_game_state, or call set_time speed=paused to stop it, then retry.");
            if (MainThread.Invoke(() => EventLog.PlayUntilTick >= 0 && Current.ProgramState == ProgramState.Playing && !Find.TickManager.Paused))
            {
                System.Threading.Interlocked.Exchange(ref playBusy, 0);
                throw new ToolException("A play_start run is in progress. Poll play_status, or set_time speed=paused to stop it.");
            }
            AsyncPlayStartTick = -1;
            try { return PlayForInner(a); }
            finally { System.Threading.Interlocked.Exchange(ref playBusy, 0); }
        }

        static object PlayForInner(Args a)
        {
            float hours = a.Float("hours");
            if (hours < 0.1f || hours > 72f) throw new ToolException("hours must be between 0.1 and 72");
            TimeSpeed speed = ParseSpeed(a.Str("speed", "ultrafast"));
            bool stopOnEvents = a.Bool("stop_on_events", true);
            int maxSeconds = Math.Max(5, Math.Min(300, a.Int("max_real_seconds", 90)));
            bool includeMacro = a.Bool("include_macro_events");

            int startSeq = 0, startTick = 0, startMsg = 0;
            MainThread.Invoke(() =>
            {
                Util.Map();
                startSeq = EventLog.LatestSeq;
                startMsg = MessageLog.LatestSeq;
                startTick = Find.TickManager.TicksGame;
                EventLog.StopOnImportant = stopOnEvents;
                EventLog.PlayUntilTick = startTick + (int)(hours * GenDate.TicksPerHour);
                EventLog.PlayDeadlineRealtime = UnityEngine.Time.realtimeSinceStartup + maxSeconds + 2f;
                EventLog.SetSpeed(speed);
                AiLog.RunBegin(hours, speed.ToString());
                return true;
            });

            var started = DateTime.UtcNow;
            string reason = "time_elapsed";
            while (true)
            {
                Thread.Sleep(250);
                bool stillRunning = MainThread.Invoke(() =>
                    Current.ProgramState == ProgramState.Playing && EventLog.PlayUntilTick >= 0 && !Find.TickManager.Paused);
                if (!stillRunning)
                {
                    bool important = MainThread.Invoke(() => EventLog.LastImportantSeq > startSeq);
                    bool reachedEnd = MainThread.Invoke(() =>
                        Current.ProgramState == ProgramState.Playing && Find.TickManager.TicksGame >= startTick + (int)(hours * GenDate.TicksPerHour));
                    reason = reachedEnd ? "time_elapsed" : important ? "important_event"
                        : MainThread.Invoke(() => CsPauseWhy());
                    break;
                }
                if ((DateTime.UtcNow - started).TotalSeconds > maxSeconds)
                {
                    reason = "max_real_seconds";
                    break;
                }
            }

            return MainThread.Invoke(() =>
            {
                if (Current.ProgramState == ProgramState.Playing) EventLog.StopPlay();
                else EventLog.PlayUntilTick = -1;
                int elapsed = Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame - startTick : 0;
                AiLog.RunEnd(reason);
                return new Dictionary<string, object>
                {
                    { "stopped_because", reason },
                    { "hours_elapsed", Math.Round(elapsed / (double)GenDate.TicksPerHour, 2) },
                    { "date", Util.DateString() },
                    { "events", EventLog.Since(startSeq).Where(e => includeMacro || e.kind != "Macro").Select(e => e.ToJson()).ToList() },
                    { "messages", MessageLog.Since(startMsg).Select(m => m["text"]).Take(40).ToList() },
                    { "new_warnings", (Tools.NewWarningsNote() ?? "").Replace("\nNEW WARNINGS: ", "") }
                };
            });
        }
    }
}
