using System;
using System.IO;
using System.Reflection;
using Automata.Core.Util;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Util
{
    [TestClass]
    public class CoreStringsTests
    {
        [TestMethod]
        public void Every_Core_String_Is_Declared_In_The_Mod()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Automata.sln"))) dir = Path.GetDirectoryName(dir);
            Assert.IsNotNull(dir);
            string strings = Path.Combine(dir, "Automata", "Data", "Scripts", "Automata", "Util", "Strings");
            if (!Directory.Exists(strings)) strings = Path.Combine(dir, "src", "Automata.Mod", "Data", "Scripts", "Automata", "Util", "Strings");
            string all = "";
            foreach (string f in Directory.GetFiles(strings, "*.cs")) all += File.ReadAllText(f);
            foreach (FieldInfo field in typeof(CoreStrings).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                string key = (string)field.GetValue(null);
                Assert.AreEqual(field.Name, key, "a key is its field name");
                StringAssert.Contains(all, "\"{LOC:" + key + "}\"", key + " is not declared in the mod's Util/Strings");
            }
        }

        [TestMethod]
        public void Without_Resolver_The_Key_Is_The_Format()
        {
            Assert.AreEqual(CoreStrings.Drone_Tight, Text.T(CoreStrings.Drone_Tight));
        }
    }
}
