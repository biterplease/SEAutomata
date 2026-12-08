using System.Collections.Generic;
using Automata.Core.Config;
using Automata.Core.Util.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Util
{
    [TestClass]
    [DoNotParallelize]
    public class LogTests
    {
        private sealed class ListSink : ILogSink
        {
            public readonly List<string> Lines = new List<string>();
            public void Write(LogLevel level, string line) { Lines.Add(level + ": " + line); }
        }

        [TestCleanup]
        public void Reset()
        {
            Log.Sink = null;
            Log.Nickname = null;
            Log.Level = LogLevel.Error | LogLevel.Warning;
        }

        [TestMethod]
        public void Nothing_Is_Enabled_Without_A_Sink()
        {
            Log.Level = LogLevel.Debug;
            Assert.IsFalse(Log.DebugEnabled);
        }

        [TestMethod]
        public void Levels_Filter_Lines()
        {
            var sink = new ListSink();
            Log.Sink = sink;
            Log.Level = LogLevel.Warning;
            Log.Debug("hidden {0}", 1);
            Log.Warning("shown {0}", 2);
            CollectionAssert.AreEqual(new[] { "Warning: shown 2" }, sink.Lines);
            Assert.IsFalse(Log.DebugEnabled);
        }

        [TestMethod]
        public void Entity_Lines_Get_Nicknames()
        {
            var sink = new ListSink();
            Log.Sink = sink;
            Log.Level = LogLevel.Debug;
            Log.Nickname = id => id == 42 ? "Grndr1" : null;
            Log.Debug("Drone {0}: loaded {1}", 42L, "ore");
            Log.Debug("Drone {0}: no nickname", 7L);
            CollectionAssert.AreEqual(new[] { "Debug: Drone Grndr1 (42): loaded ore", "Debug: Drone 7: no nickname" }, sink.Lines);
        }
    }
}
