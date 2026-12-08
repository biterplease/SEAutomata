using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Automata.Core.Pathfinding;
using Automata.Simulation;

namespace Automata.Benchmarks
{
    /// <summary>One scenario's numbers over the runs (work counts are the same every run: the plans are deterministic).</summary>
    internal sealed class Row
    {
        public string Name, Result;
        public double MainMedian, MainP95, SearchMedian, TotalMedian, TotalP95, AllocKB, Length;
        public int Checks, Rays, Blocks, Waypoints, Calls;
    }

    internal static class Program
    {
        private const double REGRESSION = 0.10;     // slower by more than this...
        private const double NOISE_MS = 0.05;       // ...and by more than this (sub-0.05 ms medians are timer noise)
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static bool allocs;

        private static int Main(string[] args)
        {
            int runs = 30, warmup = 3;
            string label = "", file = null, only = null;
            bool write = true;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--runs": runs = int.Parse(args[++i], Inv); break;
                    case "--warmup": warmup = int.Parse(args[++i], Inv); break;
                    case "--label": label = args[++i]; break;
                    case "--file": file = args[++i]; break;
                    case "--only": only = args[++i]; break;
                    case "--no-write": write = false; break;
                    default: Console.Error.WriteLine("usage: [--runs N] [--warmup N] [--label text] [--file benchmark.md] [--only scenario] [--no-write]"); return 2;
                }
            }
            string root = RepoRoot();
            file = file ?? Path.Combine(root ?? ".", "benchmark.md");
            try { AppDomain.MonitoringIsEnabled = true; allocs = true; PlanRun.AllocatedBytes = () => AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize; }
            catch (NotImplementedException) { allocs = false; }   // (Mono)
            Automata.Core.Util.Logging.Log.Sink = null;

            var rows = new List<Row>();
            foreach (var s in Scenarios.All())
            {
                if (only != null && s.Name != only) continue;
                rows.Add(Measure(s, runs, warmup));
                var r = rows[rows.Count - 1];
                Console.WriteLine("{0,-16} {1,-8} total {2,8:F3} ms (p95 {3,8:F3}), main {4,8:F3}, search {5,8:F3}, {6} checks, {7} rays, {8} wps",
                    r.Name, r.Result, r.TotalMedian, r.TotalP95, r.MainMedian, r.SearchMedian, r.Checks, r.Rays, r.Waypoints);
            }

            Dictionary<string, Row> last = File.Exists(file) ? LastRun(File.ReadAllLines(file)) : new Dictionary<string, Row>();
            var notes = new List<string>();
            string section = Section(rows, last, runs, label, root, notes);
            Console.WriteLine();
            Console.WriteLine(section);
            if (write && only == null)
            {
                if (!File.Exists(file)) File.WriteAllText(file, Header());
                File.AppendAllText(file, section);
                Console.WriteLine("appended to " + file);
            }
            return notes.Count > 0 ? 1 : 0;
        }

        private static Row Measure(Scenario s, int runs, int warmup)
        {
            for (int i = 0; i < warmup; i++) PlanRun.Plan(s);
            var main = new double[runs];
            var search = new double[runs];
            var total = new double[runs];
            long bytes = 0;
            PlanRun run = null;
            for (int i = 0; i < runs; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                run = PlanRun.Plan(s);
                bytes += run.Allocated;
                main[i] = run.Ms;
                search[i] = run.SearchMs;
                total[i] = run.Ms + run.SearchMs;
            }
            return new Row
            {
                Name = s.Name,
                Result = run.Result.ToString(),
                MainMedian = Pct(main, 0.5), MainP95 = Pct(main, 0.95),
                SearchMedian = Pct(search, 0.5),
                TotalMedian = Pct(total, 0.5), TotalP95 = Pct(total, 0.95),
                AllocKB = allocs ? bytes / 1024.0 / runs : -1,
                Checks = run.Checks, Rays = run.Rays, Blocks = run.Blocks, Waypoints = run.Waypoints.Count, Calls = run.Calls,
                Length = run.Length(),
            };
        }

        private static double Pct(double[] v, double p)
        {
            var c = (double[])v.Clone();
            Array.Sort(c);
            int i = (int)Math.Ceiling(p * c.Length) - 1;
            return c[Math.Max(0, Math.Min(c.Length - 1, i))];
        }

        // ---- benchmark.md ----
        private const string TABLE_HEAD = "| scenario | result | total ms | total p95 | main ms | search ms | alloc KB | checks | rays | blocks | waypoints | length m | vs last |";

        private static string Header()
        {
            return "# Pathfinding benchmark\n\n"
                + "Every change to the pathfinder (src/Automata/Pathfinding) is benchmarked and compared with the last run here.\n"
                + "Run: `dotnet run -c Release --project tests/Automata.Benchmarks -- --label \"what changed\"` (appends a section; "
                + "exit code 1 when a scenario got more than 10% (and 0.05 ms) slower, or its answer changed; changed work counts are shown).\n\n"
                + "Scenarios: `tests/Automata.Simulation/Scenarios.cs`, each planned on a fresh planner and scene (nothing cached), "
                + "queued searches run inline and timed as `search ms`. Times are medians over the runs; `total` = main thread + search. "
                + "`alloc KB`: allocated while planning (the scene build excluded). Compare runs from the same machine only.\n\n"
                + "In-game numbers (PERF build): the RouteStats CSVs in `%APPDATA%\\SpaceEngineers\\Storage\\Automata_Automata`.\n";
        }

        private static string Section(List<Row> rows, Dictionary<string, Row> last, int runs, string label, string root, List<string> notes)
        {
            var sb = new StringBuilder();
            sb.Append("\n## ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv));
            string commit = root != null ? Git(root, "rev-parse --short HEAD") : null;
            string branch = root != null ? Git(root, "rev-parse --abbrev-ref HEAD") : null;
            if (commit != null) sb.Append(" `").Append(branch).Append('@').Append(commit).Append('`');
            if (root != null && !string.IsNullOrEmpty(Git(root, "status --porcelain -- src"))) sb.Append(" (uncommitted changes)");
            if (label.Length > 0) sb.Append(" - ").Append(label);
            sb.Append('\n').Append('\n');
            sb.Append(string.Format(Inv, "{0} runs per scenario, {1}, {2} logical CPUs.\n\n", runs, System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim(), Environment.ProcessorCount));
            sb.Append(TABLE_HEAD).Append('\n');
            sb.Append("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|").Append('\n');
            foreach (var r in rows)
            {
                Row l;
                string vs = last.TryGetValue(r.Name, out l) ? Compare(r, l, notes) : "new";
                sb.Append(string.Format(Inv, "| {0} | {1} | {2:F3} | {3:F3} | {4:F3} | {5:F3} | {6} | {7} | {8} | {9} | {10} | {11:F1} | {12} |\n",
                    r.Name, r.Result, r.TotalMedian, r.TotalP95, r.MainMedian, r.SearchMedian, r.AllocKB < 0 ? "-" : r.AllocKB.ToString("F0", Inv), r.Checks, r.Rays, r.Blocks, r.Waypoints, r.Length, vs));
            }
            if (notes.Count > 0)
            {
                sb.Append("\n**Check:** ").Append(string.Join("; ", notes)).Append('\n');
            }
            return sb.ToString();
        }

        private static string Compare(Row r, Row l, List<string> notes)
        {
            var parts = new List<string>();
            double d = l.TotalMedian > 0 ? (r.TotalMedian - l.TotalMedian) / l.TotalMedian : 0;
            parts.Add(string.Format(Inv, "{0:+0;-0;0}%", d * 100));
            if (d > REGRESSION && r.TotalMedian - l.TotalMedian > NOISE_MS) { parts.Add("**slower**"); notes.Add(r.Name + " slower " + string.Format(Inv, "{0:F3} -> {1:F3} ms", l.TotalMedian, r.TotalMedian)); }
            if (r.Result != l.Result) { parts.Add("**answer was " + l.Result + "**"); notes.Add(r.Name + " answer " + l.Result + " -> " + r.Result); }
            if (r.Checks != l.Checks || r.Rays != l.Rays || r.Waypoints != l.Waypoints)
                parts.Add(string.Format(Inv, "work {0}/{1}/{2} was {3}/{4}/{5}", r.Checks, r.Rays, r.Waypoints, l.Checks, l.Rays, l.Waypoints));
            return string.Join(", ", parts);
        }

        /// <summary>The rows of the last table in the file, by scenario.</summary>
        private static Dictionary<string, Row> LastRun(string[] lines)
        {
            var result = new Dictionary<string, Row>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i] != TABLE_HEAD) continue;
                result.Clear();
                for (int j = i + 2; j < lines.Length && lines[j].StartsWith("|", StringComparison.Ordinal); j++)
                {
                    string[] c = lines[j].Split('|');
                    if (c.Length < 13) continue;
                    result[c[1].Trim()] = new Row
                    {
                        Name = c[1].Trim(), Result = c[2].Trim(),
                        TotalMedian = D(c[3]), TotalP95 = D(c[4]), MainMedian = D(c[5]), SearchMedian = D(c[6]), AllocKB = D(c[7]),
                        Checks = (int)D(c[8]), Rays = (int)D(c[9]), Blocks = (int)D(c[10]), Waypoints = (int)D(c[11]), Length = D(c[12]),
                    };
                }
            }
            return result;
        }

        private static double D(string s) { double v; return double.TryParse(s.Trim(), NumberStyles.Float, Inv, out v) ? v : 0; }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Automata.sln"))) dir = dir.Parent;
            return dir != null ? dir.FullName : null;
        }

        private static string Git(string root, string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = root, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                string o = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return p.ExitCode == 0 ? o : null;
            }
            catch (Exception) { return null; }
        }
    }
}
