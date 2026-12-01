using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Open windows and dialogs (message boxes from the game or other mods such as Hospitality), and quitting the game.
    /// A dialog can hold the game paused without any letter, so get_game_state reports them too.
    /// </summary>
    public static partial class Tools
    {
        static readonly string[] DialogTextFields = { "title", "text", "buttonAText", "buttonBText", "buttonCText", "buttonADestructive" };

        static object ReadMember(object o, string name)
        {
            var t = o.GetType();
            while (t != null)
            {
                var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null) return f.GetValue(o);
                t = t.BaseType;
            }
            return null;
        }

        static Dictionary<string, object> DescribeWindow(Window w, int index)
        {
            var d = new Dictionary<string, object>
            {
                { "index", index },
                { "type", w.GetType().FullName },
                { "layer", w.layer.ToString() },
                { "forces_pause", w.forcePause }
            };
            foreach (string name in DialogTextFields)
            {
                object v;
                try { v = ReadMember(w, name); } catch { v = null; }
                if (v == null) continue;
                string s = v.ToString();
                if (!string.IsNullOrWhiteSpace(s)) d[name] = s.Length > 600 ? s.Substring(0, 600) + "..." : s;
            }
            if (w is Dialog_NodeTree)
            {
                try
                {
                    object node = ReadMember(w, "curNode");
                    if (node != null)
                    {
                        object txt = ReadMember(node, "text");
                        if (txt != null && !string.IsNullOrWhiteSpace(txt.ToString()))
                        {
                            string t = txt.ToString();
                            d["text"] = t.Length > 1200 ? t.Substring(0, 1200) + "..." : t;
                        }
                        var opts = new List<object>();
                        if (ReadMember(node, "options") is System.Collections.IEnumerable list)
                        {
                            int n = 0;
                            foreach (object o in list)
                            {
                                var od = new Dictionary<string, object> { { "option", n++ }, { "label", (ReadMember(o, "text") ?? "").ToString() } };
                                if (ReadMember(o, "disabled") is bool dis && dis) { od["disabled"] = true; od["why"] = (ReadMember(o, "disabledReason") ?? "").ToString(); }
                                opts.Add(od);
                            }
                        }
                        d["options"] = opts;
                    }
                }
                catch (Exception e) { d["options_error"] = e.Message; }
            }
            return d;
        }

        /// <summary>Windows that can block play (dialogs, message boxes, other mods' windows). Empty when none.</summary>
        public static List<Dictionary<string, object>> OpenDialogs()
        {
            var list = new List<Dictionary<string, object>>();
            if (Find.WindowStack == null) return list;
            bool playing = Current.ProgramState == ProgramState.Playing;
            var wins = Find.WindowStack.Windows;
            for (int i = 0; i < wins.Count; i++)
            {
                var w = wins[i];
                string tn = w.GetType().Name;
                // Normal tabs and overlays are not dialogs.
                if (w is MainTabWindow || tn.StartsWith("ImmediateWindow")) continue;
                // On the main menu and the New Colony screens the pages themselves are not dialogs; message boxes on top of them are.
                if (!playing && (w is Page || tn.IndexOf("MainMenu", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (!(tn.StartsWith("Dialog") || w.forcePause)) continue;
                list.Add(DescribeWindow(w, i));
            }
            return list;
        }

        /// <summary>The window an index-less dialog call means: the given index, or the topmost open dialog (one with options if asked).</summary>
        static int DialogIndex(Args a, bool needOptions)
        {
            var wins = Find.WindowStack.Windows;
            if (a.Has("index"))
            {
                int i = a.Int("index");
                if (i < 0 || i >= wins.Count) throw new ToolException("No window at index " + i + ". Use get_open_dialogs.");
                return i;
            }
            var open = OpenDialogs();
            for (int k = open.Count - 1; k >= 0; k--)
            {
                int i = (int)open[k]["index"];
                if (!needOptions || open[k].ContainsKey("options")) return i;
            }
            throw new ToolException(needOptions ? "No open dialog with options. Use get_open_dialogs." : "No open dialog. Use get_open_dialogs.");
        }

        static IEnumerable<Tool> DialogTools()
        {
            yield return new Tool
            {
                Name = "get_open_dialogs",
                Description = "List open dialogs and message boxes (from the game or mods like Hospitality) that may be holding the game paused: " +
                              "type, title, text, and button labels. Use when play_for stops with paused_by_user_or_game or get_game_state shows open_dialogs.",
                InputSchema = Schema.Of(),
                Handler = a => OpenDialogs()
            };

            yield return new Tool
            {
                Name = "click_dialog_button",
                Description = "Press button A, B or C of an open message box (see get_open_dialogs for the labels) by window index. " +
                              "Runs the button's action and closes the window. Only works on windows with message-box buttons.",
                InputSchema = Schema.Of(
                    Schema.Int("index", "Window index from get_open_dialogs (default: the topmost open dialog)"),
                    Schema.Str("button", "A, B or C, or the button's label (e.g. Confirm, Go back)", true)),
                Handler = a =>
                {
                    var w = Find.WindowStack.Windows[DialogIndex(a, false)];
                    string req = a.ReqStr("button").Trim();
                    string b = req.ToUpperInvariant();
                    if (b != "A" && b != "B" && b != "C")
                    {
                        // Accept the label shown on the button (hints and get_open_dialogs show labels, not letters).
                        b = null; var seen = new List<string>();
                        foreach (string x in new[] { "A", "B", "C" })
                        {
                            string lab = ReadMember(w, "button" + x + "Text")?.ToString();
                            if (string.IsNullOrEmpty(lab)) continue;
                            seen.Add(x + "=" + lab);
                            if (string.Equals(lab.Trim(), req, StringComparison.OrdinalIgnoreCase)) { b = x; break; }
                        }
                        if (b == null) throw new ToolException("No button labelled '" + req + "'. Buttons: " + (seen.Count > 0 ? string.Join(", ", seen) : "none") + ".");
                    }
                    object label = ReadMember(w, "button" + b + "Text");
                    if (label == null || string.IsNullOrEmpty(label.ToString()))
                        throw new ToolException("This window has no button " + b + ". It may need close_dialog instead.");
                    var act = ReadMember(w, "button" + b + "Action") as Action;
                    try { act?.Invoke(); } finally { w.Close(); }
                    return "Pressed " + b + " (" + label + ") on " + w.GetType().Name;
                }
            };

            yield return new Tool
            {
                Name = "close_dialog",
                Description = "Close an open window by index (as the X or Escape would). Use when a dialog has no usable buttons.",
                InputSchema = Schema.Of(Schema.Int("index", "Window index from get_open_dialogs (default: the topmost open dialog)")),
                Handler = a =>
                {
                    var w = Find.WindowStack.Windows[DialogIndex(a, false)];
                    if (!w.closeOnClickedOutside && !w.doCloseX && !w.forcePause && !(w.GetType().Name.StartsWith("Dialog")))
                        throw new ToolException("Refusing to close " + w.GetType().Name + ": it does not look like a dialog.");
                    string n = w.GetType().Name;
                    w.Close();
                    return "Closed " + n;
                }
            };

            yield return new Tool
            {
                Name = "choose_dialog_option",
                Description = "Pick an option in an event/choice dialog (a Dialog_NodeTree, e.g. visitors arriving, quest and incident choices). " +
                              "Use get_open_dialogs for the window index and the option numbers. Runs the option exactly as clicking it would.",
                InputSchema = Schema.Of(
                    Schema.Int("index", "Window index from get_open_dialogs (default: the topmost dialog with options)"),
                    Schema.Int("option", "Option number from get_open_dialogs", true)),
                Handler = a =>
                {
                    var w = Find.WindowStack.Windows[DialogIndex(a, true)];
                    object node = ReadMember(w, "curNode");
                    var list = node == null ? null : ReadMember(node, "options") as System.Collections.IList;
                    if (list == null) throw new ToolException("This window has no options. Use click_dialog_button or close_dialog.");
                    int n = a.Int("option");
                    if (n < 0 || n >= list.Count) throw new ToolException("Option must be 0.." + (list.Count - 1));
                    object opt = list[n];
                    if (ReadMember(opt, "disabled") is bool dis && dis)
                        throw new ToolException("That option is disabled: " + ReadMember(opt, "disabledReason"));
                    string label = (ReadMember(opt, "text") ?? "").ToString();
                    var m = opt.GetType().GetMethod("Activate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (m != null) m.Invoke(opt, null);
                    else
                    {
                        (ReadMember(opt, "action") as Action)?.Invoke();
                        w.Close();
                    }
                    return "Chose option " + n + " (" + label + ")";
                }
            };

            yield return new Tool
            {
                Name = "name_colony",
                Description = "Name the player's faction and/or the colony settlement, and close the game's 'name your faction and settlement' " +
                              "dialog if it is open (quick-start colonies keep re-opening it, which pauses the game). Omitted names stay as they are.",
                InputSchema = Schema.Of(
                    Schema.Str("faction", "New faction name"),
                    Schema.Str("settlement", "New settlement (colony) name")),
                Handler = a =>
                {
                    Util.Map();
                    var done = new List<string>();
                    string fn = a.Str("faction", null), sn = a.Str("settlement", null);
                    if (!string.IsNullOrWhiteSpace(fn)) { Faction.OfPlayer.Name = fn; done.Add("faction=" + fn); }
                    if (!string.IsNullOrWhiteSpace(sn) && Find.CurrentMap.Parent is Settlement st)
                    {
                        st.Name = sn;
                        // The game re-opens its naming dialog until the settlement is marked as named by the player.
                        var nf = typeof(Settlement).GetField("namedByPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (nf != null) nf.SetValue(st, true);
                        done.Add("settlement=" + sn + (nf == null ? " (could not mark it as player-named; the dialog may reopen)" : ""));
                    }
                    int closed = 0;
                    foreach (var w in Find.WindowStack.Windows.ToList())
                        if (w.GetType().Name.StartsWith("Dialog_NamePlayerFaction") || w.GetType().Name.StartsWith("Dialog_NamePlayerSettlement")) { w.Close(); closed++; }
                    return (done.Count == 0 ? "No names changed" : "Set " + string.Join(", ", done)) + "; closed " + closed + " naming dialog(s).";
                }
            };

            yield return new Tool
            {
                Name = "quit_game",
                RunsOnMainThread = true,
                Description = "Close RimWorld entirely. Save first (save_game). Requires confirm=true. The bridge goes offline, so the game " +
                              "must be restarted by hand afterwards (needed to load a rebuilt DLL).",
                InputSchema = Schema.Of(Schema.Bool("confirm", "Must be true", true)),
                Handler = a =>
                {
                    if (!a.Bool("confirm")) throw new ToolException("Pass confirm=true after saving. This closes the game.");
                    MainThread.Instance.StartCoroutine(QuitSoon());
                    return "Quitting RimWorld in about one second. The bridge will go offline.";
                }
            };
        }

        static System.Collections.IEnumerator QuitSoon()
        {
            float end = UnityEngine.Time.realtimeSinceStartup + 1f;
            while (UnityEngine.Time.realtimeSinceStartup < end) yield return null;
            UnityEngine.Application.Quit();
        }
    }
}
