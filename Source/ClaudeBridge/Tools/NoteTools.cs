using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>Item notes: the agent's own pros, cons and tips attached to a kind of thing (see ItemNotes).</summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> NoteTools()
        {
            yield return new Tool
            {
                Name = "item_note_add",
                Description = "Attach short notes to a kind of thing (any item, weapon, apparel, drug, food, building...: a defName or label). " +
                              "Three sections: pros, cons, tips (special information needed to use it, e.g. 'to use X, first do Y', 'X is best used in Y'). " +
                              "Notes belong to the def, so every copy shows them, and they are kept across colonies and saves. " +
                              "They show up in find_things, get_inventory, inspect_thing and query_defs. Write one fact per line, from what you learned in play; " +
                              "duplicates are skipped. replace=true replaces the given sections instead of adding to them.",
                InputSchema = Schema.Of(
                    Schema.Str("def", "ThingDef defName or label, e.g. 'Gun_ChargeRifle', 'flake', 'smokeleaf joint'", true),
                    Schema.Arr("pros", "Lines for the pros section (a string or an array of strings)"),
                    Schema.Arr("cons", "Lines for the cons section"),
                    Schema.Arr("tips", "Lines for the tips section: how to use it, where it works best, what it needs"),
                    Schema.Bool("replace", "Replace these sections' lines instead of appending (default false)")),
                Handler = a =>
                {
                    ThingDef def = NoteDef(a.ReqStr("def"));
                    var add = new Dictionary<string, List<string>>();
                    foreach (string s in ItemNotes.Sections)
                    {
                        var lines = NoteLines(a, s);
                        if (lines != null) add[s] = lines;
                    }
                    if (add.Count == 0) throw new ToolException("Give at least one of pros, cons or tips.");
                    string date = Current.ProgramState == ProgramState.Playing ? SafeDate() : DateTime.Now.ToString("yyyy-MM-dd");
                    var n = ItemNotes.Add(def, add, a.Bool("replace"), date);
                    return new Dictionary<string, object> { { "saved", true }, { "note", n.ToJson() } };
                }
            };

            yield return new Tool
            {
                Name = "item_notes",
                Description = "Read item notes (pros, cons, tips). def = one thing's notes; filter = substring of defName, label or note text; " +
                              "neither = every note (on_map=true limits it to defs present on the current map, items and buildings).",
                InputSchema = Schema.Of(
                    Schema.Str("def", "ThingDef defName or label"),
                    Schema.Str("filter", "Substring of defName, label or note text"),
                    Schema.Bool("on_map", "Only defs that exist on the current map (default false)")),
                Handler = a =>
                {
                    if (a.Has("def"))
                    {
                        ThingDef def = NoteDef(a.Str("def"));
                        var n = ItemNotes.Get(def.defName);
                        return n != null ? (object)n.ToJson()
                            : new Dictionary<string, object> { { "def", def.defName }, { "label", def.label }, { "notes", "none yet" }, { "hint", "Add some with item_note_add." } };
                    }
                    IEnumerable<ItemNotes.Note> all = ItemNotes.All();
                    string f = a.Str("filter");
                    if (!string.IsNullOrEmpty(f))
                        all = all.Where(n => n.defName.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                                          || (n.label ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                                          || n.lines.Values.Any(l => l.Any(x => x.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)));
                    if (a.Bool("on_map"))
                    {
                        Map map = Util.Map();
                        var present = new HashSet<string>(map.listerThings.AllThings.Where(t => Policy.CanSee(map, t.Position))
                            .Select(t => t is MinifiedThing m && m.InnerThing != null ? m.InnerThing.def.defName : t.def.defName));
                        all = all.Where(n => present.Contains(n.defName));
                    }
                    var list = all.ToList();
                    return new Dictionary<string, object> { { "total", list.Count }, { "notes", list.Select(n => (object)n.ToJson()).ToList() } };
                }
            };

            yield return new Tool
            {
                Name = "item_note_remove",
                Description = "Remove item notes that turned out wrong or stale. def alone removes every note on it; with section, that whole section; " +
                              "with section and index (1-based), one line; with match, the first line containing that text.",
                InputSchema = Schema.Of(
                    Schema.Str("def", "ThingDef defName or label", true),
                    Schema.Enum("section", "Which section", false, "pros", "cons", "tips"),
                    Schema.Int("index", "1-based line number within the section"),
                    Schema.Str("match", "Remove the first line containing this text")),
                Handler = a =>
                {
                    string name = a.ReqStr("def");
                    // A note may outlive its def (mod removed): accept the stored defName as-is.
                    string defName = ItemNotes.Get(name) != null ? ItemNotes.Get(name).defName : NoteDef(name).defName;
                    string section = a.Str("section")?.ToLowerInvariant();
                    if (section != null && !ItemNotes.Sections.Contains(section)) throw new ToolException("section must be pros, cons or tips");
                    if (a.Has("index") && section == null) throw new ToolException("index needs a section.");
                    string removed = ItemNotes.Remove(defName, section, a.Int("index"), a.Str("match"));
                    var left = ItemNotes.Get(defName);
                    return new Dictionary<string, object> { { "removed", removed }, { "remaining", left?.ToJson() } };
                }
            };
        }

        static ThingDef NoteDef(string name)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name)
                ?? DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => string.Equals(d.defName, name, StringComparison.OrdinalIgnoreCase))
                ?? DefDatabase<ThingDef>.AllDefs.Where(d => d.category == ThingCategory.Item || d.category == ThingCategory.Building)
                       .FirstOrDefault(d => string.Equals(d.label, name, StringComparison.OrdinalIgnoreCase))
                ?? DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => string.Equals(d.label, name, StringComparison.OrdinalIgnoreCase));
            if (def == null) throw new ToolException("Unknown thing '" + name + "'. Use query_defs type=thing filter=... to find its defName.");
            return def;
        }

        static List<string> NoteLines(Args a, string key)
        {
            object v = a.Raw(key);
            if (v == null) return null;
            if (v is string s) return new List<string> { s };
            if (v is List<object> l) return l.Where(x => x != null).Select(x => x as string ?? Convert.ToString(x)).ToList();
            throw new ToolException(key + " must be a string or an array of strings");
        }

        static string SafeDate()
        {
            try { return Util.DateString(); } catch { return DateTime.Now.ToString("yyyy-MM-dd"); }
        }
    }
}
