using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Core
{
    /// <summary>
    /// The core is compiled by the game's script compiler (C# 6, ModAPI whitelist) once it is linked into the mod, so
    /// it must not use what the whitelist forbids. A text scan, like SERF's WhitelistTests; the build of the mod with
    /// Mal.Mdk2.ModAnalyzers is the real check. Unlike SERF, Monitor (lock) and Interlocked are allowed: the
    /// pathfinder's worker searches need them; so is System.Diagnostics.Stopwatch (time budgets).
    /// </summary>
    [TestClass]
    public class CoreConstraintsTests
    {
        private static string CoreDir()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Automata.sln"))) dir = Path.GetDirectoryName(dir);
            Assert.IsNotNull(dir, "repository root not found");
            return Path.Combine(dir, "src", "Automata");
        }

        private static IEnumerable<string> SourceFiles()
        {
            foreach (string f in Directory.GetFiles(CoreDir(), "*.cs", SearchOption.AllDirectories))
            {
                string rel = f.Substring(CoreDir().Length);
                if (rel.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                    || rel.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                yield return f;
            }
        }

        // The game's side of "#if AUTOMATA_CORE ... #else using VRageMath; #endif" (the core's math mirrors VRageMath)
        private static readonly Regex GameUsings = new Regex(@"#if AUTOMATA_CORE\r?\n((?:using [\w.]+;\r?\n)+)#else\r?\nusing VRageMath;\r?\n#endif");

        private static string StripCommentsAndStrings(string text)
        {
            text = GameUsings.Replace(text, "$1");
            text = Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline);
            text = Regex.Replace(text, @"//[^\n]*", " ");
            text = Regex.Replace(text, @"@""(?:[^""]|"""")*""", "\"\"");
            text = Regex.Replace(text, @"""(?:\\.|[^""\\])*""", "\"\"");
            text = Regex.Replace(text, @"'(?:\\.|[^'\\])'", "' '");
            return text;
        }

        [TestMethod]
        public void Core_Uses_No_Forbidden_Constructs()
        {
            string[] banned =
            {
                @"System\.IO\.(?!BinaryReader\b|BinaryWriter\b|TextWriter\b)", @"\b(FileStream|StreamReader|StreamWriter|FileInfo|DirectoryInfo|MemoryMappedFile)\b", @"System\.Reflection", @"System\.Diagnostics\.(?!Stopwatch\b)", @"using System\.Diagnostics;", @"System\.Net", @"System\.Xml", @"System\.Linq",
                @"System\.Threading\.Tasks", @"\bReaderWriterLockSlim\b", @"\bSpinWait\b", @"\bVolatile\b", @"\bThreadStatic\b",
                @"\bThread\b", @"\bTask\b", @"\bFile\.", @"\bDirectory\.", @"\bConsole\.", @"\bActivator\b", @"\bAssembly\b",
                @"\bGetType\s*\(", @"\bDateTime\.Now\b", @"\bunsafe\b", @"\bdynamic\s+[A-Za-z_]\w*\s*[=;,)]", @"\basync\b", @"\bawait\b",
                @"\busing\s+(VRage|VRageMath|Sandbox|SpaceEngineers)\b",
                // C# 7+: the game compiles C# 6 (LangVersion 6 catches most; these are belt and braces)
                @"=>\s*throw\b", @"\bout\s+var\b", @"\bis\s+\w+\s+\w+\s*\)", @"\$@?""", @"\bref\s+readonly\b",
            };
            var bad = new List<string>();
            foreach (string file in SourceFiles())
            {
                string text = StripCommentsAndStrings(File.ReadAllText(file));
                foreach (string b in banned)
                    if (Regex.IsMatch(text, b)) bad.Add(Path.GetFileName(file) + ": " + b);
            }
            Assert.IsTrue(bad.Count == 0, "forbidden constructs:\n" + string.Join("\n", bad));
        }

        [TestMethod]
        public void Game_Usings_Are_Only_VRageMath_For_The_Mirrored_Math()
        {
            var bad = new List<string>();
            foreach (string file in SourceFiles())
            {
                string text = File.ReadAllText(file);
                int ifs = Regex.Matches(text, @"#if AUTOMATA_CORE\b").Count;
                if (ifs != GameUsings.Matches(text).Count) bad.Add(Path.GetFileName(file));
                if (ifs > 0 && Regex.IsMatch(GameUsings.Match(text).Groups[1].Value, @"using (?!Automata\.Core\.(Geometry|Collections);)"))
                    bad.Add(Path.GetFileName(file) + " (only Geometry / Collections switch to VRageMath)");
            }
            Assert.IsTrue(bad.Count == 0, "AUTOMATA_CORE blocks must be exactly the mirrored usings / using VRageMath:\n" + string.Join("\n", bad));
        }

        [TestMethod]
        public void Core_Project_Has_No_References_And_Is_CSharp6()
        {
            string proj = File.ReadAllText(Path.Combine(CoreDir(), "Automata.Core.csproj"));
            StringAssert.Contains(proj, "<LangVersion>6</LangVersion>");
            StringAssert.Contains(proj, "<TargetFramework>net48</TargetFramework>");
            StringAssert.Contains(proj, "AUTOMATA_CORE");
            Assert.IsFalse(proj.Contains("<PackageReference"), "no NuGet packages in the core");
            Assert.IsFalse(proj.Contains("<ProjectReference"), "no project references in the core");
            Assert.IsFalse(proj.Contains("<Reference "), "no assembly references in the core");
        }
    }
}
