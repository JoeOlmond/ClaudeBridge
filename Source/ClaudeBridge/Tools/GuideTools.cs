using System.Collections.Generic;
using System.Linq;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> GuideTools()
        {
            yield return new Tool
            {
                Name = "list_guides",
                Description = "List the how-to guides for playing RimWorld through this bridge (name, what each covers, its sections). " +
                              "Read 'getting-started' with read_guide before your first action in a session.",
                InputSchema = Schema.Of(),
                RunsOnMainThread = false,
                Handler = a =>
                {
                    var all = Guides.All();
                    if (all.Count == 0) return "No guides found (the mod's Guides folder is missing or empty).";
                    return new Dictionary<string, object>
                    {
                        { "guides", all.Select(g => (object)new Dictionary<string, object>
                            {
                                { "name", g.Name }, { "description", g.Description }, { "sections", Guides.Headings(g) }, { "chars", g.Body.Length }
                            }).ToList() },
                        { "hint", "read_guide name=<name>, or add section=<heading text> to read one part of a long guide." }
                    };
                }
            };

            yield return new Tool
            {
                Name = "read_guide",
                Description = "Read a how-to guide for playing RimWorld through this bridge. START HERE: read name=getting-started before your " +
                              "first action in a session; it explains the play loop, waiting, strict arguments and the warnings results carry. " +
                              "Other guides cover building, macros, starting a colony and the early game (list_guides shows them all).",
                InputSchema = Schema.Of(
                    Schema.Str("name", "Guide name, e.g. getting-started, building, macros, new-colony, early-game.", true),
                    Schema.Str("section", "Optional: return only the section whose heading contains this text.")),
                RunsOnMainThread = false,
                Handler = a =>
                {
                    string name = a.Str("name");
                    var g = Guides.Get(name);
                    if (g == null)
                        throw new ToolException("No guide named '" + name + "'. Available: " + string.Join(", ", Guides.All().Select(x => x.Name)) + ".");
                    string section = a.Str("section");
                    if (string.IsNullOrEmpty(section)) return g.Body;
                    string part = Guides.Section(g, section);
                    if (part == null)
                        throw new ToolException("No section matching '" + section + "' in " + g.Name + ". Sections: " + string.Join(" | ", Guides.Headings(g)) + ".");
                    return part;
                }
            };
        }
    }
}
