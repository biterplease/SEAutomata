using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    [TestClass]
    public class Vector3ITests
    {
        [TestMethod]
        public void Floor_Rounds_Toward_Negative_Infinity()
        {
            Assert.AreEqual(new Vector3I(-1, 0, 2), Vector3I.Floor(new Vector3D(-0.5, 0.9, 2.0)));
        }

        [TestMethod]
        public void Clamp_Limits_Each_Axis()
        {
            Assert.AreEqual(new Vector3I(0, 5, 3),
                Vector3I.Clamp(new Vector3I(-4, 9, 3), Vector3I.Zero, new Vector3I(5, 5, 5)));
        }

        [TestMethod]
        public void Cross_X_Y_Is_Z()
        {
            Assert.AreEqual(new Vector3I(0, 0, 1), Vector3I.Cross(new Vector3I(1, 0, 0), new Vector3I(0, 1, 0)));
        }

        [TestMethod]
        public void MinMax_Are_Component_Wise()
        {
            var a = new Vector3I(1, 8, 3); var b = new Vector3I(4, 2, 3);
            Assert.AreEqual(new Vector3I(1, 2, 3), Vector3I.Min(a, b));
            Assert.AreEqual(new Vector3I(4, 8, 3), Vector3I.Max(a, b));
        }
    }
}
