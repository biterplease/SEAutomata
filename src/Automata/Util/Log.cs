using System;
using Automata.Core.Config;

namespace Automata.Core.Util.Logging
{
    /// <summary>Where log lines go: the mod writes them to its log file; tests collect them.</summary>
    public interface ILogSink
    {
        /// <summary>One formatted line (no prefix: the sink adds level and time).</summary>
        void Write(LogLevel level, string line);
    }

    /// <summary>
    /// The logging facade the core and the mod call. Nothing is written until a sink is set (the mod's session sets its
    /// file writer and the server's level). Keep every Debug call gated on its own line:
    /// <c>if (Log.DebugEnabled) Log.Debug(...);</c> (arguments aren't built when debug is off; the no-log deploy strips
    /// these lines).
    /// </summary>
    public static class Log
    {
        private static ILogSink sink;

        /// <summary>The levels written (flags).</summary>
        public static LogLevel Level = LogLevel.Error | LogLevel.Warning;

        /// <summary>
        /// Lines starting "&lt;kind&gt; {0}" with an entity id as the first argument get the entity's nickname with the id
        /// ("Grndr1 (1234)"); the mod sets this to its nickname lookup.
        /// </summary>
        public static Func<long, string> Nickname;

        private static readonly string[] IdPrefixes = { "Drone {0}", "Orchestrator {0}", "LC {0}", "MS {0}", "CC {0}", "Scan {0}", "VNet: {0}", "DroneControllerBlock {0}" };

        public static ILogSink Sink { get { return sink; } set { sink = value; } }
        public static bool IsInitialized { get { return sink != null; } }

        /// <summary>Debug lines are written: check before building costly ones.</summary>
        public static bool DebugEnabled { get { return sink != null && (Level & LogLevel.Debug) != 0; } }

        public static bool IsLevelEnabled(LogLevel level) { return sink != null && (Level & level) != 0; }

        public static void Verbose(string msg, params object[] args) { Write(LogLevel.Verbose, msg, args); }
        public static void Info(string msg, params object[] args) { Write(LogLevel.Info, msg, args); }
        public static void Debug(string msg, params object[] args) { Write(LogLevel.Debug, msg, args); }
        public static void Warning(string msg, params object[] args) { Write(LogLevel.Warning, msg, args); }
        public static void Error(string msg, params object[] args) { Write(LogLevel.Error, msg, args); }
        public static void Error(Exception ex) { Write(LogLevel.Error, ex.ToString(), null); }

        private static void Write(LogLevel level, string msg, object[] args)
        {
            ILogSink s = sink;
            if (s == null || (Level & level) == 0) return;
            string line = args != null && args.Length > 0 ? string.Format(msg, WithNickname(msg, args)) : msg;
            s.Write(level, line);
        }

        private static object[] WithNickname(string msg, object[] args)
        {
            Func<long, string> nick = Nickname;
            if (nick == null || !(args[0] is long)) return args;
            for (int i = 0; i < IdPrefixes.Length; i++)
            {
                if (!msg.StartsWith(IdPrefixes[i], StringComparison.Ordinal)) continue;
                long id = (long)args[0];
                string name = null;
                try { name = nick(id); } catch (Exception) { }
                if (string.IsNullOrEmpty(name) || name == "-" || name[0] == '#') return args;
                var copy = (object[])args.Clone();
                copy[0] = name + " (" + id + ")";
                return copy;
            }
            return args;
        }
    }
}
