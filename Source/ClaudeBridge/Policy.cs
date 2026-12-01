using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// What the bridge is allowed to do. Without debug mode the bridge only does what a player could:
    /// no instant building, no unresearched or uncraftable buildings, no dev quick start,
    /// and no information from under the fog of war. Debug features need RimWorld's Development mode AND the
    /// mod setting "Allow debug tools"; instant building additionally needs god mode.
    /// </summary>
    public static class Policy
    {
        public static bool DevMode => Prefs.DevMode && (ClaudeBridgeMod.Settings?.allowDebugTools ?? true);

        /// <summary>Settings and debug-log tools: debug mode plus an explicit opt-in in the mod settings.</summary>
        public static bool AdminTools => DevMode && (ClaudeBridgeMod.Settings?.allowAdminTools ?? false);

        public static void RequireAdmin(string what)
        {
            RequireDev(what);
            if (!AdminTools)
                throw new ToolException(what + " is disabled. The user must turn on 'Allow settings and log tools' in Options → Mod settings → Claude Bridge " +
                    "(it is off by default, and only works while debug mode is on).");
        }

        public static bool GodMode => DevMode && DebugSettings.godMode;

        public static string Describe()
        {
            if (GodMode) return "debug + god mode: debug tools and instant building allowed" + (AdminTools ? "; settings/log tools on" : "");
            if (DevMode) return "debug mode: debug tools allowed (turn on god mode for instant building)";
            if (Prefs.DevMode) return "player mode (dev mode is on, but 'Allow debug tools' is off in the Claude Bridge settings)";
            return "player mode: only actions a player could take";
        }

        public static void RequireDev(string what)
        {
            if (DevMode) return;
            throw new ToolException(what + " is a debug feature. " + (Prefs.DevMode
                ? "Turn on 'Allow debug tools' in Options → Mod settings → Claude Bridge."
                : "Turn on Development mode in RimWorld's options (and keep 'Allow debug tools' on in the Claude Bridge settings).") +
                " Without it the bridge only does what a player could.");
        }

        public static void RequireGod(string what)
        {
            RequireDev(what);
            if (!DebugSettings.godMode)
                throw new ToolException(what + " needs god mode (the mask icon at the right end of the dev toolbar).");
        }

        /// <summary>A player can't see or target what's under the fog of war; debug mode can.</summary>
        public static bool CanSee(Map map, IntVec3 c) => DevMode || !c.Fogged(map);
    }
}
