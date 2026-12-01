using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> LogTools()
        {
            yield return new Tool
            {
                Name = "show_ai_log",
                Description = "Open (or close) the in-game AI log window: everything Claude did through the bridge, arrows to where it happened, " +
                              "a timer section and a list of what Claude is waiting on. action: open (default), close, toggle.",
                InputSchema = Schema.Of(Schema.Enum("action", "open (default), close or toggle", false, "open", "close", "toggle")),
                Handler = a =>
                {
                    if (Current.ProgramState != ProgramState.Playing) throw new ToolException("No game is running.");
                    string act = a.Str("action", "open");
                    if (act == "toggle") AiLog.Toggle();
                    else if (act == "close") { var w = Find.WindowStack.WindowOfType<Window_AiLog>(); if (w != null) w.Close(); }
                    else AiLog.Open();
                    return "AI log window " + (Find.WindowStack.WindowOfType<Window_AiLog>() != null ? "is open." : "is closed.");
                }
            };

            yield return new Tool
            {
                Name = "get_ai_log",
                Description = "Read the AI log (what Claude did through the bridge): seq, game date, tool, arguments, result, and where it happened. " +
                              "kind: all (default), changes or reads. last = how many (default 20, max 100).",
                InputSchema = Schema.Of(
                    Schema.Enum("kind", "Which entries", false, "all", "changes", "reads"),
                    Schema.Int("last", "Number of entries (default 20, max 100)")),
                Handler = a =>
                {
                    string kind = a.Str("kind", "all");
                    int last = Math.Max(1, Math.Min(100, a.Int("last", 20)));
                    var list = AiLog.Entries.Where(e => kind == "all" || (kind == "reads" ? e.isRead : !e.isRead)).ToList();
                    return new Dictionary<string, object>
                    {
                        { "total", list.Count },
                        { "entries", list.Skip(Math.Max(0, list.Count - last)).Select(e => (object)new Dictionary<string, object>
                            {
                                { "seq", e.seq }, { "date", e.date }, { "tool", e.tool }, { "kind", e.isRead ? "read" : "change" },
                                { "failed", e.error }, { "args", e.args }, { "result", e.result.Length > 300 ? e.result.Substring(0, 300) + "..." : e.result },
                                { "where", e.where }
                            }).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "ai_wait",
                Description = "Tell the AI log's timer section what Claude is waiting on (shown with how long it has waited). " +
                              "action: add (label, optional hours it should take), clear (label, or everything if no label), list.",
                InputSchema = Schema.Of(
                    Schema.Enum("action", "add, clear or list", true, "add", "clear", "list"),
                    Schema.Str("label", "What is being waited on, e.g. 'pod loading'"),
                    Schema.Num("hours", "Expected in-game hours (optional)")),
                Handler = a =>
                {
                    if (Current.ProgramState != ProgramState.Playing) throw new ToolException("No game is running.");
                    string act = a.ReqStr("action");
                    string label = a.Str("label", "");
                    if (act == "add")
                    {
                        if (label.Length == 0) throw new ToolException("label is required to add a wait.");
                        AiLog.Waits.RemoveAll(w => string.Equals(w.label, label, StringComparison.OrdinalIgnoreCase));
                        AiLog.Waits.Add(new AiWait { label = label, startTick = Find.TickManager.TicksGame, hours = a.Has("hours") ? a.Float("hours") : 0f });
                    }
                    else if (act == "clear")
                    {
                        if (label.Length == 0) AiLog.Waits.Clear();
                        else AiLog.Waits.RemoveAll(w => string.Equals(w.label, label, StringComparison.OrdinalIgnoreCase));
                    }
                    return AiLog.Waits.Select(w => w.label + (w.hours > 0 ? " (" + w.hours + " h)" : "")).ToList();
                }
            };
        }
    }
}
