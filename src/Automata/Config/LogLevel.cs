using System;

namespace Automata.Core.Config
{
    /// <summary>Log levels (flags: the server's LogLevel is a set, e.g. Error|Warning).</summary>
    [Flags]
    public enum LogLevel : byte
    {
        Quiet = 0,
        Verbose = 1,
        Info = 2,
        Debug = 4,
        Warning = 8,
        Error = 16
    }
}
