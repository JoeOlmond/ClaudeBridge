using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using ClaudeBridge.Design;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    /// <summary>Latest rendered picture of each design, kept in memory so the web UI can show it without touching the game thread.</summary>
    public static class DesignView
    {
        static readonly object sync = new object();
        static readonly Dictionary<string, Dictionary<string, object>> cache = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

        static char Glyph(byte t)
        {
            switch (t) { case Terr.Rock: return '^'; case Terr.DeepWater: return '~'; case Terr.ShallowWater: return '-'; case Terr.Marsh: return '"'; case Terr.Fog: return '?'; case Terr.Existing: return '#'; case Terr.Other: return '!'; default: return '.'; }
        }

        public static void Set(string name, Dictionary<string, object> doc, Output o, DesignDoc.Prepared prep, CompileResult cr, List<string> warnings)
        {
            var t = new StringBuilder(o.T.Length); var tr = prep.Input.Terrain != null ? new StringBuilder(o.T.Length) : null;
            var kind = new Dictionary<int, char>();
            foreach (PlacedDoor d in o.Doors) foreach (int[] c in d.Cells) kind[c[1] * o.W + c[0]] = d.Type == "arch" ? 'a' : d.Type == "gate" ? 'g' : d.Type == "wide" ? 'w' : 'D';
            for (int k = 0; k < o.T.Length; k++)
            {
                char ch;
                switch (o.T[k]) { case Cell.Wall: ch = '#'; break; case Cell.Floor: ch = '.'; break; case Cell.Door: ch = kind.TryGetValue(k, out char dc) ? dc : 'D'; break; case Cell.Yard: ch = ':'; break; case Cell.Path: ch = ','; break; default: ch = ' '; break; }
                t.Append(ch); tr?.Append(Glyph(prep.Input.Terrain[k]));
            }
            var view = new Dictionary<string, object>
            {
                { "name", name }, { "w", o.W }, { "h", o.H }, { "anchor", new Dictionary<string, object> { { "x", prep.AnchorX }, { "z", prep.AnchorZ } } },
                { "t", t.ToString() }, { "zi", o.ZoneOf.Select(v => (object)(int)v).ToList() },
                { "items", o.Items.Select(i => (object)new Dictionary<string, object> { { "def", i.Def }, { "x", i.X }, { "z", i.Z }, { "w", i.W }, { "h", i.H }, { "face", i.Face.ToString() } }).ToList() },
                { "zones", o.Zones.Select((z, i) => (object)new Dictionary<string, object> { { "i", i }, { "id", z.Id }, { "name", z.Name }, { "type", z.Type }, { "floor", z.Floor }, { "open", z.Open }, { "path", z.Path } }).ToList() },
                { "warnings", warnings.Cast<object>().ToList() }, { "terrain_warnings", o.TerrainWarnings.Cast<object>().ToList() },
                { "counts", cr.Counts.ToDictionary(kv => kv.Key, kv => (object)kv.Value) }, { "reachable", o.Unreach == 0 }, { "layout", o.LayoutNote },
                { "updated", DateTime.UtcNow.ToString("o") }
            };
            if (tr != null) view["terrain"] = tr.ToString();
            lock (sync) cache[name] = view;
        }

        public static Dictionary<string, object> Get(string name) { lock (sync) return cache.TryGetValue(name, out var v) ? v : null; }
        public static void Remove(string name) { lock (sync) cache.Remove(name); }
    }

    /// <summary>Serves the local web UI and its JSON endpoints from the bridge's own HTTP listener (localhost only).</summary>
    public static class WebUi
    {
        static string html;

        static string Html()
        {
            if (html != null) return html;
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClaudeBridge.ui.html"))
                using (var r = new StreamReader(s, Encoding.UTF8)) html = r.ReadToEnd();
            }
            catch { html = "<html><body>The UI resource is missing from this build.</body></html>"; }
            return html;
        }

        static bool LocalHost(HttpListenerRequest req)
        {
            string host = req.Headers["Host"] ?? ""; int i = host.LastIndexOf(':'); if (i > 0 && !host.EndsWith("]")) host = host.Substring(0, i);
            return host == "localhost" || host == "127.0.0.1" || host == "[::1]";
        }

        static void Send(HttpListenerContext ctx, int status, string body, string type)
        {
            var resp = ctx.Response; resp.StatusCode = status; byte[] bytes = Encoding.UTF8.GetBytes(body ?? "");
            resp.ContentType = type; resp.Headers["Cache-Control"] = "no-store"; resp.ContentLength64 = bytes.Length; resp.OutputStream.Write(bytes, 0, bytes.Length); resp.OutputStream.Close();
        }
        static void SendJson(HttpListenerContext ctx, object o) => Send(ctx, 200, Json.Serialize(o), "application/json; charset=utf-8");

        static int Q(HttpListenerRequest r, string k, int def) { string v = r.QueryString[k]; return int.TryParse(v, out int n) ? n : def; }

        /// <returns>true when the request was handled here.</returns>
        public static bool TryHandle(HttpListenerContext ctx, string path)
        {
            var req = ctx.Request;
            if (req.HttpMethod != "GET") return false;
            bool page = path == "" || path == "/ui" || path == "/index.html";
            if (!page && !path.StartsWith("/api/")) return false;
            if (!LocalHost(req)) { Send(ctx, 403, "Local access only", "text/plain"); return true; }
            try
            {
                if (page) { Send(ctx, 200, Html(), "text/html; charset=utf-8"); return true; }
                switch (path)
                {
                    case "/api/status": SendJson(ctx, ActivityLog.StatusSnapshot()); return true;
                    case "/api/activity":
                    {
                        int since = Q(req, "since", -1), limit = Math.Max(1, Math.Min(500, Q(req, "limit", 300))), wait = Math.Max(0, Math.Min(25, Q(req, "wait", 0)));
                        List<ActivityEntry> list;
                        if (since < 0) list = ActivityLog.Tail(limit);
                        else
                        {
                            var end = DateTime.UtcNow.AddSeconds(wait);
                            while ((list = ActivityLog.Since(since, limit)).Count == 0 && DateTime.UtcNow < end) Thread.Sleep(150);
                        }
                        SendJson(ctx, new Dictionary<string, object> { { "entries", list.Select(e => (object)e.ToJson()).ToList() }, { "latest", ActivityLog.Latest }, { "status", ActivityLog.StatusSnapshot() } });
                        return true;
                    }
                    case "/api/designs":
                        SendJson(ctx, DesignStore.Names().Select(n =>
                        {
                            var d = DesignStore.Get(n); var h = DesignStore.History(n);
                            return (object)new Dictionary<string, object>
                            {
                                { "name", n }, { "zones", (d.TryGetValue("zones", out object z) ? (z as List<object>)?.Count : 0) ?? 0 }, { "built", d.TryGetValue("built", out object b) && b is bool bb && bb },
                                { "captured", d.TryGetValue("captured", out object c) && c is bool cb && cb }, { "anchor", d.TryGetValue("anchor", out object a) ? a : null }, { "size", d.TryGetValue("size", out object s) ? s : null },
                                { "notes", d.TryGetValue("notes", out object nt) ? nt : null }, { "updated", h.Count > 0 ? h[h.Count - 1].time : null }, { "versions", h.Count }
                            };
                        }).ToList());
                        return true;
                    case "/api/map": SendJson(ctx, MapSnapshot(Q(req, "x", int.MinValue), Q(req, "z", int.MinValue), Q(req, "w", 100), Q(req, "h", 80))); return true;
                }
                if (path.StartsWith("/api/design/"))
                {
                    string name = WebUtility.UrlDecode(path.Substring("/api/design/".Length));
                    if (!DesignStore.Has(name)) { Send(ctx, 404, Json.Serialize(new Dictionary<string, object> { { "error", "no such design" } }), "application/json"); return true; }
                    var view = DesignView.Get(name);
                    if (view == null && Current.ProgramState == ProgramState.Playing) { try { MainThread.Invoke(() => { Tools.RenderDesignView(name); return true; }, 8000); view = DesignView.Get(name); } catch { } }
                    var hist = DesignStore.History(name).Select((v, i) => (object)new Dictionary<string, object> { { "index", i }, { "time", v.time }, { "label", v.label }, { "summary", v.summary } }).ToList();
                    SendJson(ctx, new Dictionary<string, object> { { "name", name }, { "view", view }, { "history", hist }, { "document", DesignStore.Get(name) } });
                    return true;
                }
                Send(ctx, 404, "Not found", "text/plain"); return true;
            }
            catch (Exception e) { try { Send(ctx, 500, Json.Serialize(new Dictionary<string, object> { { "error", e.Message } }), "application/json"); } catch { } return true; }
        }

        /// <summary>A character map of a window of the real map, for the UI's Map tab.</summary>
        static object MapSnapshot(int x, int z, int w, int h)
        {
            if (Current.ProgramState != ProgramState.Playing) return new Dictionary<string, object> { { "error", "no game is loaded" } };
            return MainThread.Invoke(() =>
            {
                Map map = Find.CurrentMap; w = Math.Max(10, Math.Min(160, w)); h = Math.Max(10, Math.Min(160, h));
                if (x == int.MinValue || z == int.MinValue)
                {
                    int fx = map.Size.x / 2, fz = map.Size.z / 2;
                    try { var cols = PawnsFinder.AllMaps_FreeColonistsSpawned.Where(p => p.Map == map).ToList(); if (cols.Count > 0) { fx = (int)cols.Average(p => p.Position.x); fz = (int)cols.Average(p => p.Position.z); } } catch { }
                    x = fx - w / 2; z = fz - h / 2;
                }
                x = Math.Max(0, Math.Min(map.Size.x - w, x)); z = Math.Max(0, Math.Min(map.Size.z - h, z)); w = Math.Min(w, map.Size.x - x); h = Math.Min(h, map.Size.z - z);
                var rows = new List<object>();
                for (int zz = z + h - 1; zz >= z; zz--)
                {
                    var sb = new StringBuilder(w);
                    for (int xx = x; xx < x + w; xx++) sb.Append(MapChar(map, new IntVec3(xx, 0, zz)));
                    rows.Add(sb.ToString());
                }
                return new Dictionary<string, object>
                {
                    { "x", x }, { "z", z }, { "w", w }, { "h", h }, { "rows", rows }, { "map_w", map.Size.x }, { "map_z", map.Size.z },
                    { "legend", ". open  ^ rock  ~ deep water  - shallow  \" marsh  ? fog  # wall  D door  B building  p blueprint/frame  f floor  c colonist  t tree" }
                };
            }, 8000);
        }

        static char MapChar(Map map, IntVec3 c)
        {
            if (!Policy.CanSee(map, c)) return '?';
            var things = c.GetThingList(map);
            foreach (Thing t in things) if (t is Pawn p && p.IsColonist) return 'c';
            foreach (Thing t in things) if (t is Blueprint || t is Frame) return 'p';
            foreach (Thing t in things) if (t.def.IsDoor) return 'D';
            foreach (Thing t in things) if (t.def.category == ThingCategory.Building && t.Faction == Faction.OfPlayer) return Builder.IsWallLike(t.def) ? '#' : 'B';
            byte cls = DesignTerrain.Classify(map, c, true);
            switch (cls) { case Terr.Rock: return '^'; case Terr.DeepWater: return '~'; case Terr.ShallowWater: return '-'; case Terr.Marsh: return '"'; case Terr.Other: return '!'; }
            foreach (Thing t in things) if (t.def.category == ThingCategory.Plant && t.def.plant != null && t.def.plant.IsTree) return 't';
            TerrainDef terr = c.GetTerrain(map); if (terr != null && terr.designationCategory != null) return 'f';
            return '.';
        }
    }
}
