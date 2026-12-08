using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    [TestClass]
    public class Vector3DTests
    {
        [TestMethod]
        public void Cross_Right_Up_Is_Backward()
        {
            Assert.AreEqual(Vector3D.Backward, Vector3D.Cross(Vector3D.Right, Vector3D.Up));
        }

        [TestMethod]
        public void Normalize_Returns_Previous_Length()
        {
            var v = new Vector3D(3, 0, 4);
            Assert.AreEqual(5.0, v.Normalize(), 1e-12);
            Assert.AreEqual(1.0, v.Length(), 1e-12);
        }

        [TestMethod]
        public void Normalize_Zero_Stays_Zero()
        {
            var v = Vector3D.Zero;
            Assert.AreEqual(0.0, v.Normalize());
            Assert.AreEqual(Vector3D.Zero, v);
        }

        [TestMethod]
        public void Reject_Removes_Component_Along_Direction()
        {
            Vector3D r = Vector3D.Reject(new Vector3D(2, 3, 0), Vector3D.Up);
            Assert.AreEqual(new Vector3D(2, 0, 0), r);
        }

        [TestMethod]
        public void PerpendicularVector_Is_Unit_And_Orthogonal()
        {
            foreach (var v in new[] { Vector3D.Right, Vector3D.Up, new Vector3D(1, 2, 3), new Vector3D(0, 0, -5) })
            {
                Vector3D p = Vector3D.CalculatePerpendicularVector(v);
                Assert.AreEqual(1.0, p.Length(), 1e-9);
                Assert.AreEqual(0.0, Vector3D.Dot(Vector3D.Normalize(v), p), 1e-9);
            }
        }

        [TestMethod]
        public void DistanceSquared_Matches_Distance()
        {
            var a = new Vector3D(1, 2, 3); var b = new Vector3D(4, 6, 3);
            Assert.AreEqual(25.0, Vector3D.DistanceSquared(a, b), 1e-12);
            Assert.AreEqual(5.0, Vector3D.Distance(a, b), 1e-12);
        }
    }
}
