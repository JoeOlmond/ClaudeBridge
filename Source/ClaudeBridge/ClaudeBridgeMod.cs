using UnityEngine;
using Verse;

namespace ClaudeBridge
{
    public class ClaudeBridgeSettings : ModSettings
    {
        public int port = 9790;
        public bool autoPauseOnThreats = true;
        public bool forceRunInBackground = true;
        public bool allowDebugTools = true;
        public bool allowAdminTools = false;
        public bool logChanges = true;
        public bool logReads = true;
        public bool autoArrows = true;
        public bool clickArrows = true;
        public bool showLogButton = true;
        // Combat AI (see Combat/CombatAI.cs)
        public string combatMode = "auto";           // off | auto | manual
        public string combatAggression = "balanced"; // cautious | balanced | aggressive
        public float combatRetreatHealth = 0.45f;
        public bool combatRescue = true;
        public bool combatShelter = true;
        public bool combatPickupWeapons = true;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref port, "port", 9790);
            Scribe_Values.Look(ref autoPauseOnThreats, "autoPauseOnThreats", true);
            Scribe_Values.Look(ref forceRunInBackground, "forceRunInBackground", true);
            Scribe_Values.Look(ref allowDebugTools, "allowDebugTools", true);
            Scribe_Values.Look(ref allowAdminTools, "allowAdminTools", false);
            Scribe_Values.Look(ref logChanges, "logChanges", true);
            Scribe_Values.Look(ref logReads, "logReads", true);
            Scribe_Values.Look(ref autoArrows, "autoArrows", true);
            Scribe_Values.Look(ref clickArrows, "clickArrows", true);
            Scribe_Values.Look(ref showLogButton, "showLogButton", true);
            Scribe_Values.Look(ref combatMode, "combatMode", "auto");
            Scribe_Values.Look(ref combatAggression, "combatAggression", "balanced");
            Scribe_Values.Look(ref combatRetreatHealth, "combatRetreatHealth", 0.45f);
            Scribe_Values.Look(ref combatRescue, "combatRescue", true);
            Scribe_Values.Look(ref combatShelter, "combatShelter", true);
            Scribe_Values.Look(ref combatPickupWeapons, "combatPickupWeapons", true);
        }
    }

    public class ClaudeBridgeMod : Mod
    {
        public static ClaudeBridgeSettings Settings;
        /// <summary>The mod's folder (holds Guides/).</summary>
        public static string RootDir;
        string portBuffer;

        public ClaudeBridgeMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ClaudeBridgeSettings>();
            RootDir = content.RootDir;
            // Start once every mod has loaded, on the main thread.
            LongEventHandler.ExecuteWhenFinished(() =>
            {
                MainThread.Install();
                if (Settings.forceRunInBackground)
                {
                    // Otherwise the game (and our main-thread queue) freezes whenever RimWorld loses focus.
                    // Setting the game's own pref keeps RimWorld from turning it back off.
                    Prefs.RunInBackground = true;
                    Application.runInBackground = true;
                }
                McpServer.Start(Settings.port);
            });
        }

        public override string SettingsCategory() => "Claude Bridge";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var list = new Listing_Standard();
            list.Begin(inRect);
            list.Label("MCP endpoint: http://localhost:" + Settings.port + "/mcp  (" + (McpServer.Running ? "running" : "stopped") + ")");
            list.Gap();
            list.TextFieldNumericLabeled("Port (restart RimWorld to apply)", ref Settings.port, ref portBuffer, 1024, 65535);
            list.CheckboxLabeled("Auto-pause when a threat, death or bad event letter arrives", ref Settings.autoPauseOnThreats,
                "Gives Claude time to react. Recommended on.");
            list.CheckboxLabeled("Keep running when RimWorld is not the focused window", ref Settings.forceRunInBackground,
                "Required for Claude to act while you're in another window.");
            list.CheckboxLabeled("Allow debug tools when Development mode is on", ref Settings.allowDebugTools,
                "Debug tools: instant building (god mode), spawning crafted furniture, ultrafast speed, quick start, seeing through fog. " +
                "Without Development mode (or with this off) Claude can only do what a player could.");
            list.CheckboxLabeled("Allow settings and log tools (needs debug mode)", ref Settings.allowAdminTools,
                "Lets Claude read the game's debug log and read/change mod settings. Off by default; only works while debug mode is on.");
            list.CheckboxLabeled("AI log: record changes Claude makes", ref Settings.logChanges, "Building, orders, trades, settings... shown in the in-game AI log window.");
            list.CheckboxLabeled("AI log: record lookups (reads)", ref Settings.logReads, "get_*, list_*, find_* and other read-only calls.");
            list.CheckboxLabeled("AI log: arrow in the world when an action happens", ref Settings.autoArrows, "Points at the building or spot Claude just changed.");
            list.CheckboxLabeled("AI log: arrow when you click an entry", ref Settings.clickArrows, "Clicking a log entry jumps the camera there and points an arrow.");
            list.CheckboxLabeled("Show the 'AI log' button in the top-left corner", ref Settings.showLogButton);
            list.Gap();
            bool combatAuto = Settings.combatMode == "auto";
            list.CheckboxLabeled("Combat AI: take control of fighters automatically when hostiles appear", ref combatAuto,
                "Drafts fighters, picks cover, focus-fires, pulls back the wounded, hides non-combatants and rescues the downed. " +
                "Off = it only fights when Claude calls combat_engage. Any order you give a pawn yourself puts that pawn in your hands for 20 seconds.");
            if (combatAuto && Settings.combatMode != "auto") Settings.combatMode = "auto";
            if (!combatAuto && Settings.combatMode == "auto") Settings.combatMode = "manual";
            if (list.ButtonText("Combat AI aggression: " + Settings.combatAggression + " (click to change)"))
                Settings.combatAggression = Settings.combatAggression == "cautious" ? "balanced" : Settings.combatAggression == "balanced" ? "aggressive" : "cautious";
            list.Label("Combat AI pulls a fighter back below " + Mathf.RoundToInt(Settings.combatRetreatHealth * 100f) + "% health");
            Settings.combatRetreatHealth = list.Slider(Settings.combatRetreatHealth, 0.1f, 0.9f);
            list.Label("Current mode: " + Policy.Describe());
            list.Gap();
            list.Label("Connect Claude Code with:");
            list.Label("claude mcp add --transport http rimworld http://localhost:" + Settings.port + "/mcp");
            list.End();
        }
    }
}
