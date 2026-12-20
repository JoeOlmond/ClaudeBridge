using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Short notes the agent attaches to a kind of thing (a ThingDef: item, weapon, apparel, drug, building...):
    /// pros, cons and tips ("to use X do Y", "X is best in Y"). Keyed by defName, so they hold for every copy of it,
    /// and kept in RimWorld's config folder beside the plans, so what was learned carries over to every colony.
    /// Safe to call from any thread.
    /// </summary>
    public static class ItemNotes
    {
        public static readonly string[] Sections = { "pros", "cons", "tips" };
        public const int MaxPerSection = 12;
        public const int MaxLength = 300;

        public class Note
        {
            public string defName, label, updated;
            public Dictionary<string, List<string>> lines = Sections.ToDictionary(s => s, s => new List<string>());

            public bool Empty => lines.Values.All(l => l.Count == 0);

            public Dictionary<string, object> ToJson()
            {
                var d = new Dictionary<string, object> { { "def", defName } };
                if (!string.IsNullOrEmpty(label)) d["label"] = label;
                foreach (string s in Sections) if (lines[s].Count > 0) d[s] = lines[s].Cast<object>().ToList();
                if (!string.IsNullOrEmpty(updated)) d["updated"] = updated;
                return d;
            }

            /// <summary>Compact form for listings: section -> lines, nothing else.</summary>
            public Dictionary<string, object> Brief()
            {
                var d = new Dictionary<string, object>();
                foreach (string s in Sections) if (lines[s].Count > 0) d[s] = lines[s].Cast<object>().ToList();
                return d;
            }
        }

        static readonly object Sync = new object();
        static Dictionary<string, Note> notes;

        static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "ClaudeBridgeItemNotes.json");

        static void EnsureLoaded()
        {
            if (notes != null) return;
            notes = new Dictionary<string, Note>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return;
                if (!(Json.Parse(File.ReadAllText(FilePath)) is Dictionary<string, object> root)) return;
                foreach (var kv in root)
                {
                    if (!(kv.Value is Dictionary<string, object> o)) continue;
                    var n = new Note
                    {
                        defName = kv.Key,
                        label = o.TryGetValue("label", out object l) ? l as string : null,
                        updated = o.TryGetValue("updated", out object u) ? u as string : null
                    };
                    foreach (string s in Sections)
                        if (o.TryGetValue(s, out object v) && v is List<object> list)
                            n.lines[s].AddRange(list.OfType<string>());
                    if (!n.Empty) notes[kv.Key] = n;
                }
            }
            catch (Exception e) { Log.Warning("[ClaudeBridge] Could not load item notes: " + e.Message); }
        }

        static void Save()
        {
            try
            {
                var root = notes.Values.OrderBy(n => n.defName).ToDictionary(n => n.defName, n =>
                {
                    var j = n.ToJson();
                    j.Remove("def");
                    return (object)j;
                });
                File.WriteAllText(FilePath, Json.Serialize(root));
            }
            catch (Exception e) { Log.Warning("[ClaudeBridge] Could not save item notes: " + e.Message); }
        }

        public static Note Get(string defName)
        {
            if (string.IsNullOrEmpty(defName)) return null;
            lock (Sync) { EnsureLoaded(); return notes.TryGetValue(defName, out Note n) ? n : null; }
        }

        public static List<Note> All()
        {
            lock (Sync) { EnsureLoaded(); return notes.Values.OrderBy(n => n.defName).ToList(); }
        }

        public static int Count { get { lock (Sync) { EnsureLoaded(); return notes.Count; } } }

        /// <summary>Add lines to a def's note (or replace a section's lines). Returns the note after the change.</summary>
        public static Note Add(ThingDef def, Dictionary<string, List<string>> add, bool replace, string date)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (!notes.TryGetValue(def.defName, out Note n)) n = new Note { defName = def.defName };
                n.label = def.label;
                foreach (var kv in add)
                {
                    var target = n.lines[kv.Key];
                    if (replace) target.Clear();
                    foreach (string raw in kv.Value)
                    {
                        string line = (raw ?? "").Trim();
                        if (line.Length == 0) continue;
                        if (line.Length > MaxLength) throw new ToolException("A note line is limited to " + MaxLength + " characters (this one has " + line.Length + "). Keep notes short.");
                        if (target.Any(x => string.Equals(x, line, StringComparison.OrdinalIgnoreCase))) continue;
                        if (target.Count >= MaxPerSection) throw new ToolException(def.defName + " already has " + MaxPerSection + " " + kv.Key + ". Remove or merge some first (item_note_remove, or replace=true).");
                        target.Add(line);
                    }
                }
                n.updated = date;
                if (n.Empty) notes.Remove(def.defName); else notes[def.defName] = n;
                Save();
                return n;
            }
        }

        /// <summary>Remove one line (section + 1-based index or text match), a whole section, or the whole note.</summary>
        public static string Remove(string defName, string section, int index, string match)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (!notes.TryGetValue(defName, out Note n)) throw new ToolException("No notes on " + defName + ".");
                string what;
                if (section == null && match == null)
                {
                    notes.Remove(defName);
                    what = "all notes on " + defName;
                }
                else
                {
                    var secs = section != null ? new[] { section } : Sections;
                    what = null;
                    foreach (string s in secs)
                    {
                        var l = n.lines[s];
                        if (index > 0 && section != null)
                        {
                            if (index > l.Count) throw new ToolException(defName + " has only " + l.Count + " " + s + ".");
                            what = s + " #" + index + ": \"" + l[index - 1] + "\"";
                            l.RemoveAt(index - 1);
                            break;
                        }
                        if (match != null)
                        {
                            int i = l.FindIndex(x => x.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0);
                            if (i < 0) continue;
                            what = s + ": \"" + l[i] + "\"";
                            l.RemoveAt(i);
                            break;
                        }
                        what = "all " + s + " (" + l.Count + ")";
                        l.Clear();
                    }
                    if (what == null) throw new ToolException("No note line on " + defName + " contains '" + match + "'.");
                    if (n.Empty) notes.Remove(defName);
                }
                Save();
                return what;
            }
        }

        /// <summary>Notes for the defs of these things, keyed by defName (null when none have notes). For listings.</summary>
        public static Dictionary<string, object> For(IEnumerable<Thing> things)
        {
            return ForDefs(things.Where(t => t != null).Select(t => t is MinifiedThing m && m.InnerThing != null ? m.InnerThing.def : t.def));
        }

        public static Dictionary<string, object> ForDefs(IEnumerable<Def> defs)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (notes.Count == 0) return null;
                var d = new Dictionary<string, object>();
                foreach (Def def in defs)
                    if (def != null && !d.ContainsKey(def.defName) && notes.TryGetValue(def.defName, out Note n))
                        d[def.defName] = n.Brief();
                return d.Count == 0 ? null : d;
            }
        }
    }
}
