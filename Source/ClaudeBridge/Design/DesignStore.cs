using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Verse;

namespace ClaudeBridge.Design
{
    public class DesignVersion
    {
        public string time, label, summary, json;
    }

    /// <summary>
    /// Saved designs (the editable source documents), AI-authored room templates and themes, and a version history per design.
    /// Persisted next to the plans in RimWorld's config folder. Safe to read from the web UI thread.
    /// </summary>
    public static class DesignStore
    {
        public static readonly object Sync = new object();
        static Dictionary<string, Dictionary<string, object>> designs;
        static Dictionary<string, Dictionary<string, Dictionary<string, object>>> assets;
        static Dictionary<string, List<DesignVersion>> history;
        public const int MaxVersions = 15;

        static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "ClaudeBridgeDesigns.json");

        static void EnsureLoaded()
        {
            if (designs != null) return;
            designs = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            assets = new Dictionary<string, Dictionary<string, Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
            history = new Dictionary<string, List<DesignVersion>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return;
                if (!(Json.Parse(File.ReadAllText(FilePath)) is Dictionary<string, object> root)) return;
                if (root.TryGetValue("designs", out object d) && d is Dictionary<string, object> dd)
                    foreach (var kv in dd) if (kv.Value is Dictionary<string, object> doc) designs[kv.Key] = doc;
                if (root.TryGetValue("assets", out object a) && a is Dictionary<string, object> aa)
                    foreach (var kind in aa)
                        if (kind.Value is Dictionary<string, object> items)
                        {
                            var m = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                            foreach (var it in items) if (it.Value is Dictionary<string, object> v) m[it.Key] = v;
                            assets[kind.Key] = m;
                        }
                if (root.TryGetValue("history", out object h) && h is Dictionary<string, object> hh)
                    foreach (var kv in hh)
                        if (kv.Value is List<object> list)
                            history[kv.Key] = list.OfType<Dictionary<string, object>>().Select(x => new DesignVersion
                            { time = x.TryGetValue("time", out object t) ? t as string : "", label = x.TryGetValue("label", out object l) ? l as string : "", summary = x.TryGetValue("summary", out object s) ? s as string : "", json = x.TryGetValue("json", out object j) ? j as string : null }).ToList();
            }
            catch (Exception e) { Log.Warning("[ClaudeBridge] Could not load designs: " + e.Message); }
        }

        public static void Save()
        {
            lock (Sync)
            {
                try
                {
                    EnsureLoaded();
                    var root = new Dictionary<string, object>
                    {
                        { "designs", designs.ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                        { "assets", assets.ToDictionary(k => k.Key, k => (object)k.Value.ToDictionary(i => i.Key, i => (object)i.Value)) },
                        { "history", history.ToDictionary(kv => kv.Key, kv => (object)kv.Value.Select(v => (object)new Dictionary<string, object> { { "time", v.time }, { "label", v.label }, { "summary", v.summary }, { "json", v.json } }).ToList()) }
                    };
                    File.WriteAllText(FilePath, Json.Serialize(root));
                }
                catch (Exception e) { Log.Warning("[ClaudeBridge] Could not save designs: " + e.Message); }
            }
        }

        public static List<string> Names() { lock (Sync) { EnsureLoaded(); return designs.Keys.OrderBy(k => k).ToList(); } }
        public static bool Has(string name) { lock (Sync) { EnsureLoaded(); return designs.ContainsKey(name); } }

        public static Dictionary<string, object> Get(string name)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (string.IsNullOrEmpty(name)) throw new ToolException("Missing design name");
                if (!designs.TryGetValue(name, out var d)) throw new ToolException("No design named '" + name + "'. Designs: " + (designs.Count == 0 ? "(none yet; design_create makes one)" : string.Join(", ", designs.Keys)));
                return d;
            }
        }

        public static Dictionary<string, object> Clone(Dictionary<string, object> doc) => (Dictionary<string, object>)Json.Parse(Json.Serialize(doc));

        /// <summary>Store a design; the previous version (if any) goes to the history so every edit can be inspected or restored.</summary>
        public static void Put(string name, Dictionary<string, object> doc, string label, string summary)
        {
            lock (Sync)
            {
                EnsureLoaded();
                doc["name"] = name;
                if (!history.TryGetValue(name, out var list)) history[name] = list = new List<DesignVersion>();
                list.Add(new DesignVersion { time = DateTime.UtcNow.ToString("o"), label = label ?? "edit", summary = summary ?? "", json = Json.Serialize(doc) });
                if (list.Count > MaxVersions) list.RemoveRange(0, list.Count - MaxVersions);
                designs[name] = doc;
            }
            Save();
        }

        public static bool Delete(string name)
        {
            lock (Sync) { EnsureLoaded(); history.Remove(name); bool r = designs.Remove(name); if (r) { } Save(); return r; }
        }

        public static List<DesignVersion> History(string name)
        {
            lock (Sync) { EnsureLoaded(); return history.TryGetValue(name, out var l) ? l.ToList() : new List<DesignVersion>(); }
        }

        public static Dictionary<string, object> Restore(string name, int index)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (!history.TryGetValue(name, out var l) || index < 0 || index >= l.Count) throw new ToolException("No history version " + index + " for '" + name + "'");
                return (Dictionary<string, object>)Json.Parse(l[index].json);
            }
        }

        // ------------------------------------------------------------------ assets (room templates, themes)

        public static Dictionary<string, Dictionary<string, object>> Assets(string kind)
        {
            lock (Sync) { EnsureLoaded(); if (!assets.TryGetValue(kind, out var m)) assets[kind] = m = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase); return m; }
        }

        public static Dictionary<string, object> Asset(string kind, string name)
        {
            lock (Sync) { var m = Assets(kind); return m.TryGetValue(name ?? "", out var v) ? v : null; }
        }

        public static void PutAsset(string kind, string name, Dictionary<string, object> data)
        {
            lock (Sync) { Assets(kind)[name] = data; }
            Save();
        }

        public static bool DeleteAsset(string kind, string name)
        {
            bool r; lock (Sync) { r = Assets(kind).Remove(name); }
            if (r) Save(); return r;
        }
    }
}
