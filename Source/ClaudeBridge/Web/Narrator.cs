using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClaudeBridge
{
    /// <summary>Turns a raw tool call into a sentence a person can read: what the AI did, where, and how it went.</summary>
    public static class Narrator
    {
        static readonly Regex lookRx = new Regex("^(get_|list_|find_|inspect_|check_|query_|read_|describe_|screenshot|plan_view|trade_list|world_object_gizmos|play_status|design_catalog|design_terrain|design_help|design_diff|macro_status|macro_list|macro_get)", RegexOptions.Compiled);

        // ------------------------------------------------------------------ small readers

        static object G(object d, string k) => d is Dictionary<string, object> m && m.TryGetValue(k, out object v) ? v : null;
        static string S(object o) => o == null ? null : o is string s ? s : Convert.ToString(o, CultureInfo.InvariantCulture);
        static string A(Dictionary<string, object> a, string k) => S(G(a, k));
        static bool Has(Dictionary<string, object> a, string k) => G(a, k) != null;
        static int I(object o, int def = 0) { if (o is double d) return (int)Math.Round(d); if (o is int i) return i; if (o is string s && int.TryParse(s, out int r)) return r; return def; }
        static string Num(object o) => o is double d ? d.ToString("0.##", CultureInfo.InvariantCulture) : S(o);
        static string Q(string s) => s == null ? "" : "'" + s + "'";
        static string Plural(int n, string one, string many = null) => n + " " + (n == 1 ? one : many ?? one + "s");
        static List<string> L(object o) => (o as List<object>)?.Select(S).Where(x => !string.IsNullOrEmpty(x)).ToList() ?? new List<string>();

        static int[] RectArgs(Dictionary<string, object> a)
        {
            if (!Has(a, "x") || !Has(a, "z")) return null;
            int x = I(G(a, "x")), z = I(G(a, "z")), x2 = Has(a, "x2") ? I(G(a, "x2")) : x, z2 = Has(a, "z2") ? I(G(a, "z2")) : z;
            return new[] { Math.Min(x, x2), Math.Min(z, z2), Math.Max(x, x2), Math.Max(z, z2) };
        }

        static readonly Regex rectRx = new Regex(@"x\s*(-?\d+)\.\.(-?\d+),\s*z\s*(-?\d+)\.\.(-?\d+)");
        static int[] RectText(string t)
        {
            if (t == null) return null; var m = rectRx.Match(t); if (!m.Success) return null;
            return new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[4].Value) };
        }

        static string Where(int[] r) => r == null ? "" : r[0] == r[2] && r[1] == r[3] ? " at " + r[0] + "," + r[1] : " at x " + r[0] + ".." + r[2] + ", z " + r[1] + ".." + r[3];

        // ------------------------------------------------------------------ the running banner

        public static string Starting(string tool, Dictionary<string, object> a)
        {
            a = a ?? new Dictionary<string, object>();
            switch (tool)
            {
                case "design_create": return "Designing " + Q(A(a, "name")) + ": generating the layout on live terrain";
                case "design_update": return "Editing design " + Q(A(a, "name"));
                case "design_apply": return "Applying design " + Q(A(a, "name")) + " to the map";
                case "design_capture": return "Reading an existing structure into design " + Q(A(a, "name"));
                case "design_terrain": return "Surveying the terrain";
                case "play_for": return "Letting " + Num(G(a, "hours")) + " game hours pass";
                case "play_start": return "Running the game";
                case "plan_apply": return "Placing blueprints for plan " + Q(A(a, "name"));
                default: return "Running " + tool;
            }
        }

        // ------------------------------------------------------------------ the finished sentence

        public static ActivityEntry Describe(string tool, Dictionary<string, object> a, object result, bool error)
        {
            var e = new ActivityEntry { tool = tool };
            e.kind = tool.StartsWith("design_") && !lookRx.IsMatch(tool) ? "design" : lookRx.IsMatch(tool) ? "look" : tool == "set_time" || tool.StartsWith("play_") ? "time" : "change";
            if (error) e.kind = "error";
            e.design = tool.StartsWith("design_") ? A(a, "name") : null;
            string name = A(a, "name");
            string failed = error ? (result as string) : null;
            e.area = RectArgs(a);
            try { e.text = Text(tool, a, result, e); } catch { e.text = null; }
            if (string.IsNullOrEmpty(e.text)) e.text = Fallback(tool, a);
            if (error)
            {
                string tried = Starting(tool, a); if (tried.StartsWith("Running ")) tried = Fallback(tool, a);
                string why = string.IsNullOrEmpty(failed) ? "" : failed.Split('\n')[0];
                e.text = "Could not complete: " + char.ToLowerInvariant(tried[0]) + tried.Substring(1) + (why.Length > 0 ? " — " + Clip(why, 200) : "");
                if (!string.IsNullOrEmpty(failed) && failed.Length > why.Length) e.details.Insert(0, Clip(failed, 400));
            }
            if (e.area == null) { e.area = RectText(S(G(result, "footprint"))) ?? RectText(S(G(result, "area"))) ?? RectText(S(G(result, "bounds"))); }
            // warnings the game or the blueprinter raised are worth showing under any call
            foreach (string w in L(G(result, "terrain_warnings")).Take(6)) e.details.Add("terrain: " + Clip(w, 220));
            foreach (string w in L(G(result, "warnings")).Take(6)) e.details.Add("warning: " + Clip(w, 220));
            foreach (string w in L(G(result, "changes")).Take(10)) e.details.Add("• " + w);
            return e;
        }

        static string Clip(string t, int n) => t == null ? "" : t.Length <= n ? t : t.Substring(0, n) + "...";

        static string Fallback(string tool, Dictionary<string, object> a)
        {
            string nice = tool.Replace('_', ' ');
            if (tool.StartsWith("get_")) nice = "Looked at " + tool.Substring(4).Replace('_', ' ');
            else if (tool.StartsWith("list_")) nice = "Listed " + tool.Substring(5).Replace('_', ' ');
            else if (tool.StartsWith("find_")) nice = "Searched for " + tool.Substring(5).Replace('_', ' ');
            else if (tool.StartsWith("set_")) nice = "Changed " + tool.Substring(4).Replace('_', ' ');
            else nice = "Ran " + nice;
            var parts = a.Where(kv => kv.Value != null && !(kv.Value is Dictionary<string, object>) && !(kv.Value is List<object>)).Take(4).Select(kv => kv.Key + "=" + Clip(S(kv.Value), 24));
            string p = string.Join(", ", parts);
            return p.Length > 0 ? nice + " (" + p + ")" : nice;
        }

        static string Text(string tool, Dictionary<string, object> a, object r, ActivityEntry e)
        {
            string name = A(a, "name"); string sum = S(G(r, "summary"));
            switch (tool)
            {
                // ---------------------------------------------------------------- looking
                case "get_game_state": return "Checked the game state";
                case "get_colony_overview": return "Looked at the colony overview";
                case "list_colonists": return "Listed the colonists";
                case "get_colonist": return "Looked closely at " + (A(a, "pawn") ?? A(a, "name") ?? "a colonist");
                case "get_map_region": return "Looked at the map" + Where(RectArgs(a));
                case "find_things": return "Searched the map for " + (A(a, "def") ?? A(a, "kind") ?? "things") + (Has(a, "area") ? " in the " + A(a, "area") + " area" : "");
                case "inspect_cell": return "Inspected the cell" + Where(RectArgs(a));
                case "screenshot": return "Took a screenshot" + Where(RectArgs(a));
                case "check_colony": return "Checked the colony for problems";
                case "get_events": return "Read recent events";
                case "get_alerts": return "Checked the alerts";
                case "get_research": return "Looked at the research tree";
                case "plan_view": return "Previewed plan " + Q(name) + " over the real map" + (S(G(r, "placeable")) != null ? " (" + S(G(r, "placeable")) + " placeable)" : "");
                case "design_help": return "Read the blueprinter reference";
                case "design_catalog":
                {
                    string what = A(a, "kind") ?? "buildings"; string f = string.Join(" ", new[] { A(a, "role"), A(a, "query") != null ? Q(A(a, "query")) : null }.Where(x => x != null));
                    int n = I(G(r, "total_matches"), -1);
                    return "Browsed the game's " + what + " catalog" + (f.Length > 0 ? " for " + f : "") + (n >= 0 ? " (" + n + " match" + (n == 1 ? "" : "es") + ")" : "");
                }
                case "design_terrain":
                    if (Has(a, "find_site")) { var sites = G(r, "sites") as List<object>; return "Searched the whole map for a good build site" + (sites != null && sites.Count > 0 ? ": best is at " + S(G(sites[0], "anchor_x")) + "," + S(G(sites[0], "anchor_z")) + " (" + S(G(sites[0], "unbuildable_percent")) + "% unbuildable)" : ""); }
                    e.details.Add(S(G(r, "legend")) ?? ""); return "Surveyed the terrain (rock, water, soil)" + (S(G(r, "area")) != null ? " " + S(G(r, "area")).Split('(')[0].Trim() : "") + (S(G(r, "buildable_percent")) != null ? ": " + S(G(r, "buildable_percent")) + "% buildable" : "");
                case "design_diff":
                {
                    var d = G(r, "diff"); Diff(d, e);
                    int c = sum != null ? sum.IndexOf(':') : -1;
                    return "Compared design " + Q(name) + " with the map: " + (c >= 0 ? sum.Substring(c + 1).Trim() : sum ?? "");
                }

                // ---------------------------------------------------------------- designing
                case "design_asset":
                {
                    string act = A(a, "action"), kind = A(a, "kind");
                    if (act == "save") { e.kind = "design"; return "Saved a reusable " + kind + " template named " + Q(name); }
                    if (act == "delete") return "Deleted the " + kind + " template " + Q(name);
                    return act == "list" ? "Listed saved " + kind + " templates" : "Read the " + kind + " template " + Q(name);
                }
                case "design_create":
                case "design_get":
                case "design_update":
                case "design_capture":
                {
                    string verb = tool == "design_create" ? "Created design" : tool == "design_update" ? "Edited design" : tool == "design_capture" ? "Captured an existing structure as design" : "Read design";
                    if (tool == "design_get") e.kind = "look";
                    foreach (string z in ZoneLines(r)) e.details.Add(z);
                    string lay = S(G(r, "layout")); if (lay != null) e.details.Add(lay);
                    if (S(G(r, "auto_site")) != null) e.details.Add(S(G(r, "auto_site")));
                    if (G(r, "reachable") is bool ok && !ok) e.details.Add("Some rooms are not reachable");
                    if (tool == "design_capture" && sum != null) return sum;
                    return verb + " " + Q(name) + (sum != null ? " — " + sum.Substring(sum.IndexOf(':') >= 0 ? sum.IndexOf(':') + 1 : 0).Trim() : "");
                }
                case "design_apply":
                {
                    var d = G(r, "diff"); Diff(d, e);
                    var ap = G(r, "applied"); foreach (string p in L(G(ap, "pending"))) e.details.Add("waiting: " + p); foreach (string f in L(G(ap, "failures")).Take(6)) e.details.Add("failed: " + Clip(f, 200));
                    foreach (string z in L(G(r, "zones_created"))) e.details.Add("game zone: " + z);
                    if (Has(a, "dry_run") && A(a, "dry_run") == "True") return "Checked what applying " + Q(name) + " would do (dry run)";
                    return sum ?? "Applied design " + Q(name) + " to the map";
                }
                case "design_manage":
                {
                    string act = A(a, "action");
                    if (act == "history") return "Looked at the edit history of " + Q(name);
                    if (act == "list") return "Listed the saved designs";
                    if (act == "copy") return "Copied design " + Q(name) + " to " + Q(A(a, "new_name"));
                    if (act == "restore") return "Restored version " + A(a, "index") + " of design " + Q(name);
                    return "Deleted design " + Q(name);
                }

                // ---------------------------------------------------------------- plans and building
                case "plan_new": return "Started a new plan " + Q(name) + (A(a, "notes") != null ? " (" + A(a, "notes") + ")" : "");
                case "plan_add":
                {
                    string def = A(a, "def"); string shape = A(a, "shape") ?? "shape"; int th = I(G(r, "added_buildings")), fl = I(G(r, "added_floor_cells"));
                    return "Drew " + (th > 0 ? Plural(th, "building") + " (" + def + ")" : fl > 0 ? Plural(fl, "floor cell") + " (" + def + ")" : def) + " into plan " + Q(name) + " using a " + shape;
                }
                case "plan_erase": return "Erased part of plan " + Q(name) + (S(r) != null ? ": " + S(r) : "");
                case "plan_transform": return "Moved/rotated plan " + Q(name);
                case "plan_copy": return "Copied plan " + Q(name) + " to " + Q(A(a, "new_name"));
                case "plan_capture": return "Captured the existing structure" + Where(RectArgs(a)) + " as plan " + Q(name);
                case "plan_delete": return "Deleted plan " + Q(name);
                case "plan_apply":
                {
                    int bp = I(G(r, "blueprints_placed")) + I(G(r, "built")); int fail = I(G(r, "failed"));
                    foreach (string f in L(G(r, "failures")).Take(6)) e.details.Add("failed: " + Clip(f, 200));
                    return "Placed " + Plural(bp, "blueprint") + " for plan " + Q(name) + (fail > 0 ? ", " + fail + " failed" : "") + " — colonists will build them";
                }
                case "place_blueprint": return "Placed a blueprint for " + (A(a, "def") ?? "a building") + Where(RectArgs(a));
                case "create_zone": return "Created a " + A(a, "type") + " zone" + (A(a, "plant") != null ? " for " + A(a, "plant") : "") + Where(RectArgs(a)) + (S(G(r, "cells")) != null ? " (" + S(G(r, "cells")) + " cells)" : "");
                case "designate": return "Marked " + (A(a, "order") ?? "an order") + (A(a, "only") != null ? " (" + A(a, "only") + ")" : "") + Where(RectArgs(a));
                case "set_forbidden": return (A(a, "forbidden") == "False" ? "Unforbade" : "Forbade") + " items" + Where(RectArgs(a));
                case "build_roof": return "Marked a roof" + Where(RectArgs(a));

                // ---------------------------------------------------------------- colonists
                case "set_work_priority": return "Set " + (A(a, "pawn") ?? "a colonist") + "'s " + A(a, "work") + " priority to " + A(a, "priority");
                case "set_schedule": return "Changed " + (A(a, "pawn") ?? "a colonist") + "'s schedule";
                case "draft": return (A(a, "drafted") == "False" ? "Undrafted " : "Drafted ") + (A(a, "pawn") ?? "a colonist");
                case "move_pawn": return "Sent " + (A(a, "pawn") ?? "a colonist") + " to " + A(a, "x") + "," + A(a, "z");
                case "attack": return (A(a, "pawn") ?? "A colonist") + " attacks";
                case "add_bill": return "Added a bill for " + A(a, "recipe") + " (" + (A(a, "mode") ?? "forever") + ")";
                case "remove_bill": return "Removed a bill";
                case "set_research": return "Set research to " + A(a, "project");
                case "assign_owner": return "Assigned " + (A(a, "pawn") ?? "someone") + " to a bed or room";

                // ---------------------------------------------------------------- time and saving
                case "set_time": return "Set game speed to " + A(a, "speed");
                case "play_for":
                {
                    string why = S(G(r, "stopped_because")); string h = S(G(r, "hours_elapsed"));
                    foreach (string m in L(G(r, "messages")).Take(6)) e.details.Add("game: " + Clip(m, 160));
                    foreach (var ev in (G(r, "events") as List<object>) ?? new List<object>()) e.details.Add("event: " + Clip(S(G(ev, "label")) ?? S(G(ev, "text")) ?? Clip(Json.Serialize(ev), 120), 160));
                    return "Let " + (h ?? Num(G(a, "hours"))) + " game hours pass" + (why != null && why != "time_elapsed" ? " (stopped early: " + why.Replace('_', ' ') + ")" : "");
                }
                case "play_start": return "Started running the game";
                case "save_game": return "Saved the game" + (A(a, "name") != null ? " as " + Q(A(a, "name")) : "");
                case "load_game": return "Loaded the save " + Q(A(a, "name"));
                case "ai_wait": return A(a, "action") == "clear" ? "Cleared the wait list" : "Is waiting for: " + A(a, "label");
                case "macro_run": return "Ran the macro " + Q(name);
                case "macro_save": return "Saved the macro " + Q(name);
                default: return null;
            }
        }

        static IEnumerable<string> ZoneLines(object r)
        {
            var zs = G(r, "zones") as List<object>; if (zs == null) yield break;
            foreach (object z in zs.Take(14))
            {
                string c = S(G(z, "contents")); string nm = S(G(z, "name")) ?? S(G(z, "type"));
                yield return nm + (S(G(z, "floor")) != null ? " [" + S(G(z, "floor")) + "]" : "") + " — " + S(G(z, "cells")) + " cells" + (string.IsNullOrEmpty(c) ? "" : ": " + Clip(c, 120));
            }
            if (zs.Count > 14) yield return "…and " + (zs.Count - 14) + " more rooms";
        }

        static void Diff(object d, ActivityEntry e)
        {
            if (d == null) return;
            e.details.Add("unchanged " + S(G(d, "unchanged")) + " · to build " + S(G(d, "to_build")) + " · to change " + S(G(d, "to_change")) + " · conflicts " + S(G(d, "conflicts")) + " · extra on map " + S(G(d, "extra_on_map")) + " · floors to lay " + S(G(d, "floors_to_lay")));
            foreach (string k in new[] { "build_sample", "change_sample", "conflict_sample", "extra_sample" }) foreach (string s in L(G(d, k)).Take(4)) e.details.Add(k.Replace("_sample", "") + ": " + Clip(s, 160));
        }
    }
}
