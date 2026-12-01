using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace ClaudeBridge
{
    /// <summary>
    /// How-to guides for AI agents, shipped as Markdown files in the mod's Guides/ folder and read from disk on
    /// every request, so they can be edited (or updated through the Workshop) without rebuilding the DLL.
    /// Each file may start with a front matter block (name, description, order), the same shape as a Claude skill.
    /// They reach any agent four ways: the read_guide/list_guides tools (every MCP client), MCP prompts,
    /// MCP resources (rimworld-bridge://guides/NAME), and plain GET http://localhost:PORT/guides/NAME.
    /// </summary>
    public static class Guides
    {
        public const string UriPrefix = "rimworld-bridge://guides/";

        public class Guide
        {
            public string Name;
            public string Description;
            public int Order = 100;
            public string Body;   // Markdown without the front matter
            public string Uri => UriPrefix + Name;
        }

        public static string Folder => string.IsNullOrEmpty(ClaudeBridgeMod.RootDir) ? null : Path.Combine(ClaudeBridgeMod.RootDir, "Guides");

        public static List<Guide> All()
        {
            var list = new List<Guide>();
            string dir = Folder;
            if (dir == null || !Directory.Exists(dir)) return list;
            foreach (string file in Directory.GetFiles(dir, "*.md"))
            {
                try { list.Add(Parse(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file, Encoding.UTF8))); }
                catch { /* an unreadable file is skipped, never fatal */ }
            }
            return list.OrderBy(g => g.Order).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static Guide Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            name = name.Trim();
            if (name.StartsWith(UriPrefix, StringComparison.OrdinalIgnoreCase)) name = name.Substring(UriPrefix.Length);
            if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 3);
            return All().FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        static Guide Parse(string fileName, string text)
        {
            var g = new Guide { Name = fileName, Description = "", Body = text };
            text = text.Replace("\r\n", "\n");
            if (text.StartsWith("---\n"))
            {
                int end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
                if (end > 0)
                {
                    foreach (string line in text.Substring(4, end - 4).Split('\n'))
                    {
                        int colon = line.IndexOf(':');
                        if (colon <= 0) continue;
                        string key = line.Substring(0, colon).Trim().ToLowerInvariant();
                        string val = line.Substring(colon + 1).Trim().Trim('"', '\'');
                        if (key == "name" && val.Length > 0) g.Name = val;
                        else if (key == "description") g.Description = val;
                        else if (key == "order" && int.TryParse(val, out int o)) g.Order = o;
                    }
                    int bodyStart = text.IndexOf('\n', end + 1);
                    text = bodyStart < 0 ? "" : text.Substring(bodyStart + 1);
                }
            }
            g.Body = text.TrimStart('\n');
            return g;
        }

        /// <summary>The headings of a guide, for a table of contents.</summary>
        public static List<string> Headings(Guide g) =>
            g.Body.Split('\n').Where(l => l.StartsWith("## ")).Select(l => l.Substring(3).Trim()).ToList();

        /// <summary>One "## " section whose heading contains <paramref name="query"/>, or null.</summary>
        public static string Section(Guide g, string query)
        {
            var lines = g.Body.Split('\n');
            int start = Array.FindIndex(lines, l => l.StartsWith("## ") && l.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            if (start < 0) return null;
            int end = Array.FindIndex(lines, start + 1, l => l.StartsWith("## "));
            if (end < 0) end = lines.Length;
            return string.Join("\n", lines, start, end - start).TrimEnd();
        }

        /// <summary>The list of guides for the server instructions and tool results.</summary>
        public static string Index()
        {
            var all = All();
            if (all.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var g in all) sb.Append("- ").Append(g.Name).Append(": ").Append(g.Description).Append('\n');
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ plain HTTP, for agents without MCP prompts/resources

        public static bool TryHandleHttp(HttpListenerContext ctx, string path)
        {
            if (ctx.Request.HttpMethod != "GET") return false;
            if (path != "/guides" && !path.StartsWith("/guides/")) return false;
            string port = ctx.Request.Url.Port.ToString();
            if (path == "/guides")
            {
                var sb = new StringBuilder("# RimWorld bridge guides\n\nRead getting-started first.\n\n");
                foreach (var g in All())
                    sb.Append("- [").Append(g.Name).Append("](http://localhost:").Append(port).Append("/guides/").Append(g.Name).Append("): ").Append(g.Description).Append('\n');
                Send(ctx, 200, sb.ToString());
                return true;
            }
            var guide = Get(Uri.UnescapeDataString(path.Substring("/guides/".Length)));
            if (guide == null) Send(ctx, 404, "No such guide. See /guides for the list.\n");
            else Send(ctx, 200, guide.Body);
            return true;
        }

        static void Send(HttpListenerContext ctx, int status, string markdown)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(markdown);
            var resp = ctx.Response;
            resp.StatusCode = status;
            resp.ContentType = "text/markdown; charset=utf-8";
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }
    }
}
