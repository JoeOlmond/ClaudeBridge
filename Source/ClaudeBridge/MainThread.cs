using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// RimWorld (like Unity) is not thread-safe. The HTTP server runs on a background thread,
    /// so every read or change of game state is queued here and runs inside Unity's Update()
    /// on the main thread. This behaviour also drives the event log and play_for timers.
    /// </summary>
    public class MainThread : MonoBehaviour
    {
        static readonly ConcurrentQueue<Action> queue = new ConcurrentQueue<Action>();
        static int mainThreadId = -1;
        public static MainThread Instance { get; private set; }

        public static void Install()
        {
            var go = new GameObject("ClaudeBridge.MainThread");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<MainThread>();
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        /// <summary>Run func on the main thread and wait for its result (or throw its exception).</summary>
        public static T Invoke<T>(Func<T> func, int timeoutMs = 15000)
        {
            if (Thread.CurrentThread.ManagedThreadId == mainThreadId) return func();

            T result = default(T);
            Exception error = null;
            using (var done = new ManualResetEvent(false))
            {
                queue.Enqueue(() =>
                {
                    try { result = func(); }
                    catch (Exception e) { error = e; }
                    finally
                    {
                        try { done.Set(); } catch (ObjectDisposedException) { }
                    }
                });
                if (!done.WaitOne(timeoutMs))
                    throw new ToolException("Timed out waiting for the game's main thread. Is RimWorld minimized with 'run in background' off, or stuck loading?");
            }
            if (error != null)
            {
                if (error is ToolException) throw error;
                throw new Exception(error.GetType().Name + ": " + error.Message, error);
            }
            return result;
        }

        int frame;

        void Update()
        {
            // Drain everything queued since the last frame.
            while (queue.TryDequeue(out Action a))
            {
                try { a(); }
                catch (Exception e) { Log.Error("[ClaudeBridge] main-thread task failed: " + e); }
            }

            try { AiLog.Update(); }
            catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] AI log update failed: " + e, 0x5C1A0DF); }

            try { EventLog.Poll(); }
            catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] event poll failed: " + e, 0x5C1A0DE); }

            if (++frame % 120 == 0)
            {
                try { Tools.AdvanceResearchQueue(); }
                catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] research queue failed: " + e, 0x5C1A0E0); }
            }

            if (frame % 60 == 0)
            {
                try { Tools.MacroTick(); }
                catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] macro tick failed: " + e, 0x5C1A0E1); }
            }

            try { CombatAI.Update(); }
            catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] combat AI failed: " + e, 0x5C1A0E2); }

            try { MessageLog.Poll(); }
            catch (Exception e) { Log.ErrorOnce("[ClaudeBridge] message poll failed: " + e, 0x5C1A0DF); }
        }
    }
}
