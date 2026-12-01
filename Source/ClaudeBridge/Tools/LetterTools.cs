using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// The letter stack (the envelopes at the right of the screen). Some letters carry a choice, such as accepting a
    /// pod-crash refugee or a wanderer; opening one shows a dialog that get_open_dialogs / choose_dialog_option can answer.
    /// </summary>
    public static partial class Tools
    {
        static Dictionary<string, object> DescribeLetter(Letter l, int index)
        {
            var d = new Dictionary<string, object>
            {
                { "index", index },
                { "label", Clean(l.Label.ToString()) },
                { "type", l.GetType().Name },
                { "def", l.def?.defName },
                { "age_hours", Math.Round((Find.TickManager.TicksGame - l.arrivalTick) / (double)GenDate.TicksPerHour, 1) },
                { "can_dismiss", l.CanDismissWithRightClick }
            };
            try
            {
                object txt = ReadMember(l, "text");
                if (txt != null && !string.IsNullOrWhiteSpace(txt.ToString()))
                {
                    string t = NameTags.Replace(txt.ToString().StripTags(), "");
                    d["text"] = t.Length > 900 ? t.Substring(0, 900) + "..." : t;
                }
                d["has_choices"] = l is ChoiceLetter;
            }
            catch (Exception e) { d["text_error"] = e.Message; }
            return d;
        }

        static IEnumerable<Tool> LetterTools()
        {
            yield return new Tool
            {
                Name = "list_letters",
                Description = "List the letters waiting in the letter stack (index, label, text, and the choice labels for choice letters). " +
                              "Some need an answer (accept a refugee, join offers, quests). Open one with open_letter.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    var list = Find.LetterStack.LettersListForReading;
                    return list.Select((l, i) => DescribeLetter(l, i)).ToList();
                }
            };

            yield return new Tool
            {
                Name = "open_letter",
                Description = "Open a letter as clicking it would. A choice letter then shows a dialog: read it with get_open_dialogs and answer with " +
                              "choose_dialog_option. Returns the dialogs now open.",
                InputSchema = Schema.Of(Schema.Int("index", "Letter index from list_letters", true)),
                Handler = a =>
                {
                    Util.Map();
                    var list = Find.LetterStack.LettersListForReading;
                    int i = a.Int("index");
                    if (i < 0 || i >= list.Count) throw new ToolException("No letter at index " + i + ". Use list_letters (" + list.Count + " letters).");
                    string label = Clean(list[i].Label.ToString());
                    list[i].OpenLetter();
                    return new Dictionary<string, object> { { "opened", label }, { "open_dialogs", OpenDialogs() } };
                }
            };

            yield return new Tool
            {
                Name = "dismiss_letter",
                Description = "Remove a letter from the stack without opening it (only letters a player could right-click away).",
                InputSchema = Schema.Of(Schema.Int("index", "Letter index from list_letters", true)),
                Handler = a =>
                {
                    Util.Map();
                    var list = Find.LetterStack.LettersListForReading;
                    int i = a.Int("index");
                    if (i < 0 || i >= list.Count) throw new ToolException("No letter at index " + i + ". Use list_letters.");
                    var l = list[i];
                    if (!l.CanDismissWithRightClick) throw new ToolException("This letter needs an answer; use open_letter.");
                    string label = Clean(l.Label.ToString());
                    Find.LetterStack.RemoveLetter(l);
                    return "Dismissed '" + label + "'";
                }
            };
        }
    }
}
