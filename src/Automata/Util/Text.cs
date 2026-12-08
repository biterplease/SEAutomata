using System;
using System.Text;

namespace Automata.Core.Util
{
    /// <summary>
    /// Player-facing text from the core. The core can't use the game's MyStringId, so it names strings by their resx
    /// key (<see cref="CoreStrings"/>); the mod sets <see cref="Resolver"/> to its localization (MyTexts), and the
    /// strings stay declared in the mod's Util/Strings files (the resx generator reads them). Without a resolver
    /// (tests) the key itself is the format.
    /// </summary>
    public static class Text
    {
        /// <summary>Resx key to the localized format string.</summary>
        public static Func<string, string> Resolver;

        public static string T(string key)
        {
            Func<string, string> r = Resolver;
            return r != null ? r(key) : key;
        }

        public static string F(string key, params object[] args)
        {
            string format = T(key);
            try { return string.Format(format, args); }
            catch (FormatException) { return format; }
        }

        public static StringBuilder AppendText(this StringBuilder sb, string key, params object[] args)
        {
            return sb.Append(F(key, args));
        }
    }

    /// <summary>
    /// Resx keys of the player-facing strings the core uses. Each must be declared in the mod's Util/Strings
    /// (CoreStringsTests checks), so it is translated with the rest.
    /// </summary>
    public static class CoreStrings
    {
        public const string Common_AtOf = "Common_AtOf";                                     // "{0} at {1} of {2}"
        public const string Common_DebugDrawCustomRoutesWithinM = "Common_DebugDrawCustomRoutesWithinM";
        public const string Common_DebugDrawLanesWithinM = "Common_DebugDrawLanesWithinM";
        public const string Common_Something = "Common_Something";                           // "something"
        public const string Drone_ClearanceMCandidatesTurnChecks = "Drone_ClearanceMCandidatesTurnChecks";
        public const string Drone_MHullMAcross = "Drone_MHullMAcross";
        public const string Drone_MM = "Drone_MM";
        public const string Drone_NoRoomMOff = "Drone_NoRoomMOff";
        public const string Drone_NoRoomToTurnWithin = "Drone_NoRoomToTurnWithin";
        public const string Drone_Tight = "Drone_Tight";                                     // "tight: {0}"
    }
}
