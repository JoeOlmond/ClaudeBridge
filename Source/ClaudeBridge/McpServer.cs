using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Minimal MCP server over the "Streamable HTTP" transport (JSON responses only, no SSE stream).
    /// POST /mcp with JSON-RPC 2.0: initialize, ping, tools/*, prompts/* and resources/* (the guides, see Guides.cs).
    /// </summary>
    /// <summary>A tool result that is an image (PNG), returned to the client as MCP image content.</summary>
    public class ToolImage
    {
        public byte[] Png;
        public string Text;
    }

    public static class McpServer
    {
        const string ServerName = "rimworld-claude-bridge";
        public const string Version = "0.15.0";
        const string ServerVersion = Version;
        const string DefaultProtocol = "2025-06-18";

        const string Instructions =
            "You are connected to a live RimWorld game. Coordinates are map cells (x to the east, z to the north). " +
            "Start with get_game_state, then get_colony_overview and list_colonists. Use get_map_region to see an area " +
            "before building. The game is usually paused while you think: give orders, then call play_for to let time pass, " +
            "then read get_events for what happened. Pawns can be named by short name or by id. " +
            "For structures, draw a plan (plan_new, plan_add, plan_view) and build it with plan_apply instead of placing and cancelling. " +
            "For whole bases, rooms and anything that should adapt to the terrain, use the blueprinter: read design_help, then design_terrain, design_catalog, design_create / design_update / design_capture, design_diff and design_apply. " +
            "The user can watch everything you do, in plain English, at http://localhost:9790/ . " +
            "Use screenshot to see what an area actually looks like. At the main menu use list_saves / load_game / quick_start_game.";

        /// <summary>The fixed instructions plus the guides currently in the mod's Guides folder.</summary>
        static string FullInstructions()
        {
            string index = "";
            try { index = Guides.Index(); } catch { }
            if (index.Length == 0) return Instructions;
            return "Before your first action, read the getting-started guide (read_guide name=getting-started). " + Instructions +
                   "\n\nGuides (read_guide name=<name>; also offered as MCP prompts and resources):\n" + index;
        }

        static HttpListener listener;
        static Thread thread;
        public static bool Running => listener != null && listener.IsListening;

        public static void Start(int port)
        {
            try
            {
                listener = new HttpListener();
                listener.Prefixes.Add("http://localhost:" + port + "/");
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();
                thread = new Thread(Loop) { IsBackground = true, Name = "ClaudeBridge.Http" };
                thread.Start();
                Log.Message("[ClaudeBridge] MCP server listening on http://localhost:" + port + "/mcp with " + Tools.All.Count + " tools");
            }
            catch (Exception e)
            {
                Log.Error("[ClaudeBridge] Could not start MCP server on port " + port + ": " + e.Message);
                listener = null;
            }
        }

        static void Loop()
        {
            while (listener != null && listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
            }
        }

        static void Handle(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;

                // DNS-rebinding protection: browsers send Origin; only allow local pages.
                string origin = req.Headers["Origin"];
                if (!string.IsNullOrEmpty(origin) && !IsLocalOrigin(origin))
                {
                    Respond(ctx, 403, null);
                    return;
                }

                string path = req.Url.AbsolutePath.TrimEnd('/');
                if (WebUi.TryHandle(ctx, path)) return;   // the local web UI: http://localhost:<port>/
                if (Guides.TryHandleHttp(ctx, path)) return;   // agent guides as Markdown: /guides, /guides/<name>
                if (path != "/mcp" && path != "")
                {
                    Respond(ctx, 404, null);
                    return;
                }

                if (req.HttpMethod == "DELETE") { Respond(ctx, 200, null); return; }
                if (req.HttpMethod != "POST") { Respond(ctx, 405, null); return; }

                string body;
                using (var r = new StreamReader(req.InputStream, Encoding.UTF8)) body = r.ReadToEnd();

                object parsed;
                try { parsed = Json.Parse(body); }
                catch (Exception e)
                {
                    Respond(ctx, 400, Json.Serialize(Error(null, -32700, "Parse error: " + e.Message)));
                    return;
                }

                if (parsed is List<object> batch)
                {
                    var responses = batch.OfType<Dictionary<string, object>>().Select(HandleMessage).Where(x => x != null).ToList();
                    if (responses.Count == 0) Respond(ctx, 202, null);
                    else Respond(ctx, 200, Json.Serialize(responses));
                }
                else if (parsed is Dictionary<string, object> msg)
                {
                    var resp = HandleMessage(msg);
                    if (resp == null) Respond(ctx, 202, null);
                    else Respond(ctx, 200, Json.Serialize(resp));
                }
                else Respond(ctx, 400, Json.Serialize(Error(null, -32600, "Invalid request")));
            }
            catch (Exception e)
            {
                Log.Warning("[ClaudeBridge] request failed: " + e);
                try { Respond(ctx, 500, null); } catch { }
            }
        }

        static bool IsLocalOrigin(string origin)
        {
            try
            {
                string host = new Uri(origin).Host;
                return host == "localhost" || host == "127.0.0.1" || host == "[::1]";
            }
            catch { return false; }
        }

        /// <returns>The JSON-RPC response, or null for notifications.</returns>
        static Dictionary<string, object> HandleMessage(Dictionary<string, object> msg)
        {
            msg.TryGetValue("id", out object id);
            msg.TryGetValue("method", out object methodObj);
            string method = methodObj as string;
            bool isNotification = !msg.ContainsKey("id");
            msg.TryGetValue("params", out object pObj);
            var p = pObj as Dictionary<string, object> ?? new Dictionary<string, object>();

            if (method == null) return isNotification ? null : Error(id, -32600, "Missing method");
            if (isNotification) return null; // notifications/initialized, notifications/cancelled, ...

            switch (method)
            {
                case "initialize":
                {
                    p.TryGetValue("protocolVersion", out object pv);
                    return Result(id, new Dictionary<string, object>
                    {
                        { "protocolVersion", pv as string ?? DefaultProtocol },
                        { "capabilities", new Dictionary<string, object>
                            {
                                { "tools", new Dictionary<string, object> { { "listChanged", false } } },
                                { "prompts", new Dictionary<string, object> { { "listChanged", false } } },
                                { "resources", new Dictionary<string, object> { { "listChanged", false }, { "subscribe", false } } }
                            } },
                        { "serverInfo", new Dictionary<string, object> { { "name", ServerName }, { "version", ServerVersion } } },
                        { "instructions", FullInstructions() }
                    });
                }
                case "prompts/list":
                    return Result(id, new Dictionary<string, object>
                    {
                        { "prompts", Guides.All().Select(g => (object)new Dictionary<string, object>
                            { { "name", g.Name }, { "title", "RimWorld guide: " + g.Name }, { "description", g.Description } }).ToList() }
                    });
                case "prompts/get":
                {
                    p.TryGetValue("name", out object pn);
                    var g = Guides.Get(pn as string);
                    if (g == null) return Error(id, -32602, "Unknown prompt: " + pn);
                    return Result(id, new Dictionary<string, object>
                    {
                        { "description", g.Description },
                        { "messages", new List<object> { new Dictionary<string, object>
                            {
                                { "role", "user" },
                                { "content", new Dictionary<string, object> { { "type", "text" }, { "text", "Follow this guide while playing RimWorld through the bridge.\n\n" + g.Body } } }
                            } } }
                    });
                }
                case "resources/list":
                    return Result(id, new Dictionary<string, object>
                    {
                        { "resources", Guides.All().Select(g => (object)new Dictionary<string, object>
                            {
                                { "uri", g.Uri }, { "name", g.Name }, { "title", "RimWorld guide: " + g.Name },
                                { "description", g.Description }, { "mimeType", "text/markdown" }
                            }).ToList() }
                    });
                case "resources/templates/list":
                    return Result(id, new Dictionary<string, object> { { "resourceTemplates", new List<object>() } });
                case "resources/read":
                {
                    p.TryGetValue("uri", out object uo);
                    var g = Guides.Get(uo as string);
                    if (g == null) return Error(id, -32002, "Resource not found: " + uo);
                    return Result(id, new Dictionary<string, object>
                    {
                        { "contents", new List<object> { new Dictionary<string, object> { { "uri", g.Uri }, { "mimeType", "text/markdown" }, { "text", g.Body } } } }
                    });
                }
                case "ping":
                    return Result(id, new Dictionary<string, object>());
                case "tools/list":
                    return Result(id, new Dictionary<string, object> { { "tools", Tools.All.Select(t => t.Describe()).ToList() } });
                case "tools/call":
                    return Result(id, CallTool(p));
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }

        /// <summary>Call a tool by name from inside the bridge (macros). Goes through the same checks, warnings and AI log as an MCP call.</summary>
        public static string CallToolText(string name, Dictionary<string, object> args, out bool isError)
        {
            var p = new Dictionary<string, object> { { "name", name }, { "arguments", args ?? new Dictionary<string, object>() } };
            var r = CallTool(p);
            isError = r.TryGetValue("isError", out object e) && e is bool b && b;
            var sb = new StringBuilder();
            if (r.TryGetValue("content", out object c) && c is List<object> list)
                foreach (object o in list)
                    if (o is Dictionary<string, object> d && d.TryGetValue("text", out object t)) sb.Append(t).Append('\n');
            return sb.ToString().TrimEnd();
        }

        static Dictionary<string, object> CallTool(Dictionary<string, object> p)
        {
            p.TryGetValue("name", out object nameObj);
            p.TryGetValue("arguments", out object argsObj);
            string name = nameObj as string;
            Tool tool = Tools.All.FirstOrDefault(t => t.Name == name);
            if (tool == null) return ToolResult("Unknown tool: " + name, true);

            var rawArgs = argsObj as Dictionary<string, object> ?? new Dictionary<string, object>();
            string warning;
            try { warning = NormalizeArgs(tool, rawArgs); }
            catch (ToolException e) { return ToolResult(e.Message, true); }
            var args = new Args(rawArgs);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ActivityLog.Begin(name, rawArgs);
            try
            {
                if (tool.AdminOnly) MainThread.Invoke(() => { Policy.RequireAdmin(tool.Name); return true; });
                else if (tool.DevOnly) MainThread.Invoke(() => { Policy.RequireDev(tool.Name); return true; });
                string windowNote = null;
                object result = tool.RunsOnMainThread
                    ? MainThread.Invoke(() =>
                    {
                        // Report windows the call opened (a message box can silently pause the game).
                        var before = Tools.WindowSnapshot();
                        int msgBefore = MessageLog.LatestSeq;
                        object r = tool.Handler(args);
                        try { windowNote = Tools.NewWindowsNote(before); } catch { windowNote = null; }
                        // Messages the game showed during the call (refusals such as "Only beds in enclosed spaces...").
                        try
                        {
                            MessageLog.Poll();
                            var msgs = MessageLog.Since(msgBefore).Select(m => (m["text"] ?? "").ToString()).Where(t => t.Length > 0).Distinct().Take(5).ToList();
                            if (msgs.Count > 0) windowNote = (windowNote ?? "") + "\nGAME MESSAGES: " + string.Join(" | ", msgs);
                        }
                        catch { }
                        // Problems that appeared (or were never reported), such as a conduit line with no generator.
                        if (tool.Name != "check_colony")
                        {
                            try { windowNote = (windowNote ?? "") + (Tools.NewWarningsNote() ?? ""); } catch { }
                        }
                        return r;
                    })
                    : tool.Handler(args);
                AiLog.RecordSafe(name, rawArgs, result, false);
                ActivityLog.Record(name, rawArgs, result, false, clock.ElapsedMilliseconds);
                if (result is ToolImage img)
                {
                    var content = new List<object>
                    {
                        new Dictionary<string, object> { { "type", "image" }, { "data", Convert.ToBase64String(img.Png) }, { "mimeType", "image/png" } }
                    };
                    string imgText = (warning ?? "") + (img.Text ?? "");
                    if (imgText.Length > 0)
                        content.Add(new Dictionary<string, object> { { "type", "text" }, { "text", imgText } });
                    return new Dictionary<string, object> { { "content", content }, { "isError", false } };
                }
                return ToolResult((warning ?? "") + (result is string s ? s : Json.Serialize(result)) + (windowNote ?? ""), false);
            }
            catch (ToolException e)
            {
                AiLog.RecordSafe(name, rawArgs, e.Message, true);
                ActivityLog.Record(name, rawArgs, e.Message, true, clock.ElapsedMilliseconds);
                return ToolResult(e.Message, true);
            }
            catch (Exception e)
            {
                Log.Warning("[ClaudeBridge] tool " + name + " threw: " + e);
                AiLog.RecordSafe(name, rawArgs, e.Message, true);
                ActivityLog.Record(name, rawArgs, "Internal error: " + e.Message, true, clock.ElapsedMilliseconds);
                return ToolResult("Internal error in " + name + ": " + e.Message, true);
            }
            finally { ActivityLog.End(); }
        }

        /// <summary>Colonist-name aliases, plus a warning (never silent) for arguments the tool doesn't declare.</summary>
        static string NormalizeArgs(Tool tool, Dictionary<string, object> args)
        {
            var props = (tool.InputSchema != null && tool.InputSchema.TryGetValue("properties", out object po))
                ? po as Dictionary<string, object> : null;
            if (props == null) return null;
            if (props.ContainsKey("pawn") && !args.ContainsKey("pawn"))
                foreach (string alias in new[] { "colonist", "name", "id", "pawn_id" })
                    if (args.TryGetValue(alias, out object v) && !props.ContainsKey(alias)) { args["pawn"] = v; args.Remove(alias); break; }
            // Common short forms, and names other tools use for the same thing.
            foreach (var pair in new[] {
                new[] { "thick", "thickness" }, new[] { "id", "thing_id" }, new[] { "query", "filter" }, new[] { "filter", "query" },
                new[] { "limit", "last" }, new[] { "last", "limit" }, new[] { "work", "work_type" }, new[] { "quest_id", "id" },
                new[] { "choice", "index" }, new[] { "index", "choice" }, new[] { "enabled", "on" }, new[] { "prisoner", "thing_id" },
                new[] { "target", "target_id" }, new[] { "thing_id", "workbench_id" }, new[] { "id", "workbench_id" },
                new[] { "index", "option" }, new[] { "option", "index" }, new[] { "label", "button" } })
                if (props.ContainsKey(pair[1]) && !props.ContainsKey(pair[0]) && args.ContainsKey(pair[0]) && !args.ContainsKey(pair[1]))
                { args[pair[1]] = args[pair[0]]; args.Remove(pair[0]); }
            // Unknown arguments refuse the call: running without a filter or flag the caller meant to pass returns
            // plausible but wrong data, or (set_manual_priorities enabled=true) does the opposite of what was asked.
            var unknown = args.Keys.Where(k => !props.ContainsKey(k)).ToList();
            if (unknown.Count > 0)
                throw new ToolException("Refused: unknown argument(s) " + string.Join(", ", unknown) + " for " + tool.Name +
                    ". Nothing was done. Valid arguments: " + string.Join(", ", props.Keys) + ".");
            // Required arguments must be present (a missing boolean used to default to false).
            if (tool.InputSchema.TryGetValue("required", out object ro) && ro is List<object> req)
            {
                var missing = req.Select(r => r as string).Where(r => r != null && (!args.ContainsKey(r) || args[r] == null)).ToList();
                if (missing.Count > 0)
                    throw new ToolException("Refused: missing required argument(s) " + string.Join(", ", missing) + " for " + tool.Name + ". Nothing was done.");
            }
            // Enum values: case-insensitive, 'list' and 'show' accepted for each other; anything else refuses.
            foreach (var kv in props)
            {
                if (!(kv.Value is Dictionary<string, object> pd) || !pd.TryGetValue("enum", out object eo) || !(eo is List<object> en)) continue;
                if (!args.TryGetValue(kv.Key, out object v) || !(v is string sv)) continue;
                var names = en.Select(x => x as string).Where(x => x != null).ToList();
                string hit = names.FirstOrDefault(n => string.Equals(n, sv, StringComparison.OrdinalIgnoreCase));
                if (hit == null && string.Equals(sv, "list", StringComparison.OrdinalIgnoreCase)) hit = names.FirstOrDefault(n => n == "show");
                if (hit == null && string.Equals(sv, "show", StringComparison.OrdinalIgnoreCase)) hit = names.FirstOrDefault(n => n == "list");
                if (hit == null)
                    throw new ToolException("Refused: " + kv.Key + "='" + sv + "' is not valid for " + tool.Name + ". Use one of: " + string.Join(", ", names) + ".");
                args[kv.Key] = hit;
            }
            return null;
        }

        static Dictionary<string, object> ToolResult(string text, bool isError) => new Dictionary<string, object>
        {
            { "content", new List<object> { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } },
            { "isError", isError }
        };

        static Dictionary<string, object> Result(object id, object result) => new Dictionary<string, object>
        {
            { "jsonrpc", "2.0" }, { "id", id }, { "result", result }
        };

        static Dictionary<string, object> Error(object id, int code, string message) => new Dictionary<string, object>
        {
            { "jsonrpc", "2.0" }, { "id", id },
            { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } }
        };

        static void Respond(HttpListenerContext ctx, int status, string json)
        {
            var resp = ctx.Response;
            resp.StatusCode = status;
            if (json != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                resp.ContentType = "application/json; charset=utf-8";
                resp.ContentLength64 = bytes.Length;
                resp.OutputStream.Write(bytes, 0, bytes.Length);
            }
            resp.OutputStream.Close();
        }
    }
}
