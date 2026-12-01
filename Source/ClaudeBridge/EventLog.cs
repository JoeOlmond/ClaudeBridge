using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace ClaudeBridge
{
    /// <summary>
    /// Watches the letter stack (raids, deaths, mental breaks, quests, ...) every frame and keeps
    /// a numbered log Claude can page through with get_events(since). Also implements the
    /// bounded "run the clock then pause" used by play_for, and auto-pause on threats.
    /// Everything here runs on the main thread.
    /// </summary>
    public static class EventLog
    {
        public class Entry
        {
            public int seq;
            public int tick;
            public string date;
            public string kind;      // letter def name, e.g. ThreatBig, NegativeEvent
            public bool important;   // threat / death / negative event
            public string label;
            public string text;
            public string where;     // "x,z" of the primary look target, if any

            public Dictionary<string, object> ToJson() => new Dictionary<string, object>
            {
                { "seq", seq }, { "tick", tick }, { "date", date }, { "kind", kind },
                { "important", important }, { "label", label }, { "text", text }, { "where", where }
            };
        }

        const int MaxEntries = 300;
        static readonly List<Entry> entries = new List<Entry>();
        static readonly HashSet<int> seenLetterIds = new HashSet<int>();
        static Game trackedGame;
        static int nextSeq = 1;

        // play_for state
        public static int PlayUntilTick = -1;
        public static float PlayDeadlineRealtime = -1f; // Time.realtimeSinceStartup; enforced here even if the HTTP thread dies
        public static bool StopOnImportant;
        /// <summary>set_time with no stop time: while the game runs at any speed, an important letter pauses it.</summary>
        public static bool AlwaysStopOnImportant;
        public static int LastImportantSeq;

        // Detecting time-control changes made by the player or other mods.
        static TimeSpeed lastSeenSpeed = TimeSpeed.Paused;
        static bool lastSeenPaused = true;
        static bool bridgeChangedSpeed;

        /// <summary>All bridge code changes speed through here, so other changes can be told apart.</summary>
        public static void SetSpeed(TimeSpeed speed)
        {
            Find.TickManager.CurTimeSpeed = speed;
            bridgeChangedSpeed = true;
        }

        public static void StopPlay() => StopPlay("stop");

        public static void StopPlay(string reason)
        {
            PlayUntilTick = -1;
            PlayDeadlineRealtime = -1f;
            SetSpeed(TimeSpeed.Paused);
            try { LastBridgePauseTick = Find.TickManager.TicksGame; LastBridgePauseReason = reason; } catch { }
        }

        // Who paused last (for get_game_state / play results).
        public static int LastExternalPauseTick = -1;
        public static string LastExternalPauseDate;
        public static int LastBridgePauseTick = -1;
        public static string LastBridgePauseReason;

        // Watching pawns for changes a letter does not announce: someone turning hostile, a bestower landing.
        static readonly HashSet<int> knownNonHostile = new HashSet<int>();
        static readonly HashSet<int> knownBestowers = new HashSet<int>();
        static int lastPawnScanTick = -1;

        /// <summary>An event that stops play like a threat letter does.</summary>
        public static Entry AddImportant(string kind, string label, string text, string where)
        {
            Entry e = AddCustom(kind, label, text);
            e.important = true;
            e.where = where;
            LastImportantSeq = e.seq;
            bool autoPause = ClaudeBridgeMod.Settings.autoPauseOnThreats;
            if (autoPause || (PlayUntilTick >= 0 && StopOnImportant) || (AlwaysStopOnImportant && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused))
                StopPlay(kind);
            return e;
        }

        static void ScanPawns()
        {
            int now = Find.TickManager.TicksGame;
            if (lastPawnScanTick >= 0 && now - lastPawnScanTick < 60 && now >= lastPawnScanTick) return;
            bool first = lastPawnScanTick < 0 || now < lastPawnScanTick;
            lastPawnScanTick = now;
            var stillThere = new HashSet<int>();
            foreach (Map map in Find.Maps)
            {
                if (!map.IsPlayerHome && map.mapPawns.FreeColonistsSpawnedCount == 0) continue;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                {
                    if (p.Dead || !p.RaceProps.Humanlike && !p.RaceProps.Animal) continue;
                    int id = p.thingIDNumber;
                    bool hostile = p.HostileTo(Faction.OfPlayer);
                    if (!hostile)
                    {
                        // Colony animals that go manhunter, visitors who refuse arrest, betrayers, berserk colonists.
                        knownNonHostile.Add(id);
                        stillThere.Add(id);
                    }
                    else if (knownNonHostile.Contains(id))
                    {
                        knownNonHostile.Remove(id);
                        if (!first && (p.RaceProps.Humanlike || p.Faction == Faction.OfPlayer || p.InMentalState))
                            AddImportant("PawnTurnedHostile", Tools.Clean(p.LabelShort) + " turned hostile" + (p.InMentalState ? " (" + Tools.Clean(p.MentalStateDef?.label) + ")" : ""),
                                Tools.Clean(p.LabelCap) + " is now hostile to the colony at " + Util.Cell(p.Position) + ". This is combat or story: hand fights to the user.",
                                Util.Cell(p.Position));
                    }
                    // A bestower landing (Royalty): the ceremony expires if nobody starts it.
                    try
                    {
                        string lj = p.GetLord()?.LordJob?.GetType().Name ?? "";
                        if (lj.IndexOf("Bestow", System.StringComparison.OrdinalIgnoreCase) >= 0 && knownBestowers.Add(id) && !first)
                            AddImportant("BestowerArrived", "Bestower arrived: " + Tools.Clean(p.LabelShort),
                                "A bestower landed for a ceremony. Start it from the bestower's gizmo (list_gizmos thing_id=" + id +
                                " -> 'Start bestowing ceremony' -> window_action Start) before it leaves.", Util.Cell(p.Position));
                    }
                    catch { }
                }
            }
            if (knownNonHostile.Count > 4000) knownNonHostile.IntersectWith(stillThere);
        }

        // Fire in the home area: the game only shows a Critical alert (no letter), so play_for ran on while the Mechanitor
        // base burned for 4 game hours. Raise one important event when fires appear; re-arm once they are all out.
        static readonly HashSet<int> mapsOnFire = new HashSet<int>();
        static int lastFireScanTick = -1;

        static void ScanFires()
        {
            int now = Find.TickManager.TicksGame;
            if (lastFireScanTick >= 0 && now - lastFireScanTick < 120 && now >= lastFireScanTick) return;
            lastFireScanTick = now;
            foreach (Map map in Find.Maps)
            {
                if (!map.IsPlayerHome) continue;
                var fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire);
                int inHome = 0; IntVec3 first = IntVec3.Invalid;
                foreach (Thing f in fires)
                {
                    if (!f.Spawned || !map.areaManager.Home[f.Position]) continue;
                    if (inHome == 0) first = f.Position;
                    inHome++;
                }
                if (inHome == 0) { mapsOnFire.Remove(map.uniqueID); continue; }
                if (mapsOnFire.Add(map.uniqueID))
                    AddImportant("Fire", "Fire in the home area (" + inHome + " cell(s))",
                        "Fire at " + Util.Cell(first) + (inHome > 1 ? " and " + (inHome - 1) + " other cell(s)" : "") +
                        ". Make sure someone has Firefighter enabled (pyromaniacs cannot), then step time in short runs until find_things kind=fires is empty.",
                        Util.Cell(first));
            }
        }

        public static int LatestSeq => nextSeq - 1;

        public static List<Entry> Since(int seq) => entries.Where(e => e.seq > seq).ToList();

        public static void Poll()
        {
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || Find.LetterStack == null)
                return;

            if (trackedGame != Current.Game)
            {
                // New or loaded game: letters already on screen count as history, not new events.
                trackedGame = Current.Game;
                seenLetterIds.Clear();
                knownNonHostile.Clear();
                knownBestowers.Clear();
                lastPawnScanTick = -1;
                mapsOnFire.Clear();
                lastFireScanTick = -1;
                LastExternalPauseTick = -1;
                LastBridgePauseTick = -1;
                PlayUntilTick = -1;
                PlayDeadlineRealtime = -1f;
                AlwaysStopOnImportant = false;
                lastSeenSpeed = Find.TickManager.CurTimeSpeed;
                lastSeenPaused = Find.TickManager.CurTimeSpeed == TimeSpeed.Paused;
                foreach (Letter l in Find.LetterStack.LettersListForReading)
                {
                    seenLetterIds.Add(l.ID);
                    Add(l);
                }
            }
            else
            {
                foreach (Letter l in Find.LetterStack.LettersListForReading)
                {
                    if (!seenLetterIds.Add(l.ID)) continue;
                    Entry e = Add(l);
                    if (e.important)
                    {
                        LastImportantSeq = e.seq;
                        bool autoPause = ClaudeBridgeMod.Settings.autoPauseOnThreats;
                        if (autoPause || (PlayUntilTick >= 0 && StopOnImportant) || (AlwaysStopOnImportant && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused))
                            StopPlay("important_letter");
                    }
                }
            }

            try { ScanPawns(); } catch { }
            try { ScanFires(); } catch { }
            try { Tools.BuildOrderTick(); } catch { }

            if (PlayUntilTick >= 0 && Find.TickManager.TicksGame >= PlayUntilTick)
                StopPlay("time_elapsed");
            if (PlayDeadlineRealtime >= 0f && UnityEngine.Time.realtimeSinceStartup >= PlayDeadlineRealtime)
                StopPlay("max_real_seconds");

            // Record pause/unpause/speed changes that the bridge didn't make (the player, or another mod).
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            bool paused = speed == TimeSpeed.Paused; // ignore dialogs that force-pause without changing speed
            if (!bridgeChangedSpeed && speed != lastSeenSpeed)
            {
                string what = paused ? "paused the game" : "set speed to " + speed;
                AddCustom("TimeControl", "Player or another mod " + what,
                    "Time was changed outside the bridge. If you were waiting in play_for, check the date.");
                if (PlayUntilTick >= 0 && paused) { PlayUntilTick = -1; PlayDeadlineRealtime = -1f; }
                if (paused) { LastExternalPauseTick = Find.TickManager.TicksGame; LastExternalPauseDate = Util.DateString(); }
            }
            bridgeChangedSpeed = false;
            lastSeenSpeed = speed;
            lastSeenPaused = paused;
        }

        public static Entry AddCustom(string kind, string label, string text)
        {
            var e = new Entry
            {
                seq = nextSeq++,
                tick = Find.TickManager.TicksGame,
                date = Util.DateString(),
                kind = kind,
                important = false,
                label = label,
                text = text
            };
            entries.Add(e);
            if (entries.Count > MaxEntries) entries.RemoveAt(0);
            return e;
        }

        static Entry Add(Letter l)
        {
            string text = null;
            if (l is ChoiceLetter cl)
            {
                try { text = Tools.Clean(cl.Text.Resolve()); } catch { text = null; }
            }
            string where = null;
            try
            {
                if (l.lookTargets != null && l.lookTargets.Any)
                {
                    GlobalTargetInfo t = l.lookTargets.PrimaryTarget;
                    if (t.IsValid && t.Cell.IsValid) where = t.Cell.x + "," + t.Cell.z;
                }
            }
            catch { where = null; }

            var e = new Entry
            {
                seq = nextSeq++,
                tick = Find.TickManager.TicksGame,
                date = Util.DateString(),
                kind = l.def?.defName,
                important = IsImportant(l.def),
                label = Tools.Clean(l.Label.Resolve()),
                text = text,
                where = where
            };
            entries.Add(e);
            if (entries.Count > MaxEntries) entries.RemoveAt(0);
            return e;
        }

        static bool IsImportant(LetterDef def)
        {
            return def == LetterDefOf.ThreatBig || def == LetterDefOf.ThreatSmall
                || def == LetterDefOf.NegativeEvent || def == LetterDefOf.Death;
        }
    }
}
