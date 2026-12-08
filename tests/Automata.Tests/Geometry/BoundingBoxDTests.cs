using System;
using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    [TestClass]
    public class BoundingBoxDTests
    {
        private static readonly BoundingBoxD Unit = new BoundingBoxD(Vector3D.Zero, Vector3D.One);

        [TestMethod]
        public void Invalid_Box_Becomes_Point_After_Include()
        {
            BoundingBoxD b = BoundingBoxD.CreateInvalid();
            b.Include(new Vector3D(2, 3, 4));
            Assert.AreEqual(new Vector3D(2, 3, 4), b.Min);
            Assert.AreEqual(new Vector3D(2, 3, 4), b.Max);
        }

        [TestMethod]
        public void Contains_Box_Reports_All_Three_States()
        {
            Assert.AreEqual(ContainmentType.Contains, Unit.Contains(new BoundingBoxD(new Vector3D(0.2), new Vector3D(0.8))));
            Assert.AreEqual(ContainmentType.Intersects, Unit.Contains(new BoundingBoxD(new Vector3D(0.5), new Vector3D(1.5))));
            Assert.AreEqual(ContainmentType.Disjoint, Unit.Contains(new BoundingBoxD(new Vector3D(2), new Vector3D(3))));
        }

        [TestMethod]
        public void Touching_Boxes_Intersect()
        {
            Assert.IsTrue(Unit.Intersects(new BoundingBoxD(new Vector3D(1, 0, 0), new Vector3D(2, 1, 1))));
        }

        [TestMethod]
        public void Intersect_Is_The_Overlap()
        {
            BoundingBoxD o = Unit.Intersect(new BoundingBoxD(new Vector3D(0.5), new Vector3D(2)));
            Assert.AreEqual(new Vector3D(0.5), o.Min);
            Assert.AreEqual(Vector3D.One, o.Max);
        }

        [TestMethod]
        public void Distance_Is_Zero_Inside_And_Euclidean_Outside()
        {
            Assert.AreEqual(0.0, Unit.Distance(new Vector3D(0.5)));
            Assert.AreEqual(5.0, Unit.Distance(new Vector3D(4, 5, 0.5)), 1e-12);
        }

        [TestMethod]
        public void TransformFast_Bounds_All_Rotated_Corners()
        {
            var b = new BoundingBoxD(new Vector3D(-1, -2, -3), new Vector3D(4, 5, 6));
            MatrixD m = MatrixD.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D(1, 1, 1)), 0.9);
            m.Translation = new Vector3D(10, 0, -10);
            BoundingBoxD t = b.TransformFast(m);
            BoundingBoxD exact = BoundingBoxD.CreateInvalid();
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3D((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
                exact.Include(Vector3D.Transform(c, m));
            }
            GeometryAssert.Near(exact.Min, t.Min);
            GeometryAssert.Near(exact.Max, t.Max);
        }

        [TestMethod]
        public void FromSphere_Bounds_The_Sphere()
        {
            BoundingBoxD b = BoundingBoxD.CreateFromSphere(new BoundingSphereD(new Vector3D(1, 2, 3), 2));
            Assert.AreEqual(new Vector3D(-1, 0, 1), b.Min);
            Assert.AreEqual(new Vector3D(3, 4, 5), b.Max);
        }
    }
}
