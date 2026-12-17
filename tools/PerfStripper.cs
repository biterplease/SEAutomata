using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

// The measurement code of the mod's C# source (e.g. Pathfinding\RouteStats.cs): every block between `#if PERF` and its
// `#endif`. Keep ('keep' true, deploy_local): only the directive lines go, the code stays (an `#else` part goes). Remove
// ('keep' false, the published mod): the block goes with its code (an `#else` part stays). The game never sees PERF
// either way. Other directives are left as they are (nesting counted). PERF only as `#if PERF` alone on its line: any
// other use (`#if !PERF`, `#elif PERF`, `#if PERF && X`) or an unbalanced block is reported (Error), nothing changed.
// C# 5 only (Add-Type in Windows PowerShell 5.1).
public static class PerfStripper
{
    /// <summary>`#if PERF` blocks met by the last Strip.</summary>
    public static int Blocks;
    /// <summary>The last Strip's problem (its text is returned unchanged); null: none.</summary>
    public static string Error;

    private static readonly Regex IfPerf = new Regex(@"^\s*#\s*if\s+PERF\s*(//.*)?$");
    private static readonly Regex Directive = new Regex(@"^\s*#\s*(if|elif|else|endif)\b");
    private static readonly Regex MentionsPerf = new Regex(@"\bPERF\b");

    private sealed class Frame
    {
        public bool Perf;
        public bool InElse;
    }

    public static string Strip(string src, bool keep)
    {
        Blocks = 0;
        Error = null;
        var sb = new StringBuilder(src.Length);
        var stack = new List<Frame>();
        int i = 0, n = src.Length, lineNo = 0;
        while (i < n)
        {
            int e = src.IndexOf('\n', i);
            int end = e < 0 ? n : e + 1;   // with its line break
            string line = src.Substring(i, end - i);
            string text = line.TrimEnd('\r', '\n');
            i = end;
            lineNo++;
            bool shown = Shown(stack, keep);
            Match d = Directive.Match(text);
            if (!d.Success)
            {
                if (shown) sb.Append(line);
                continue;
            }
            string kind = d.Groups[1].Value;
            if (kind == "if")
            {
                if (IfPerf.IsMatch(text)) { stack.Add(new Frame { Perf = true }); Blocks++; continue; }
                if (MentionsPerf.IsMatch(text)) return Fail(src, lineNo, "PERF only as '#if PERF' alone on its line");
                stack.Add(new Frame());
                if (shown) sb.Append(line);
                continue;
            }
            if (stack.Count == 0) return Fail(src, lineNo, "#" + kind + " without #if");
            var top = stack[stack.Count - 1];
            if (kind == "elif")
            {
                if (top.Perf || MentionsPerf.IsMatch(text)) return Fail(src, lineNo, "#elif with PERF");
                if (shown) sb.Append(line);
                continue;
            }
            if (kind == "else")
            {
                if (top.Perf) { top.InElse = true; continue; }
                if (shown) sb.Append(line);
                continue;
            }
            // #endif
            stack.RemoveAt(stack.Count - 1);
            if (!top.Perf && Shown(stack, keep)) sb.Append(line);
        }
        if (stack.Count > 0) return Fail(src, lineNo, stack.Count + " #if without #endif");
        return sb.ToString();
    }

    // The code here goes to the output: every PERF block it is in shows this part (keep: the #if part; not: the #else part)
    private static bool Shown(List<Frame> stack, bool keep)
    {
        for (int k = 0; k < stack.Count; k++)
            if (stack[k].Perf && stack[k].InElse == keep) return false;
        return true;
    }

    private static string Fail(string src, int line, string why)
    {
        Error = "line " + line + ": " + why;
        return src;
    }
}
