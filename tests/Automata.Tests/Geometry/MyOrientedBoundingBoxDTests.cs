using System;
using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    [TestClass]
    public class MyOrientedBoundingBoxDTests
    {
        private static Quaternion Rot(Vector3D axis, double angle)
        {
            return Quaternion.CreateFromRotationMatrix(MatrixD.CreateFromAxisAngle(Vector3D.Normalize(axis), angle));
        }

        [TestMethod]
        public void Axis_Aligned_Obb_Agrees_With_Aabb()
        {
            var rnd = new Random(1234);
            for (int i = 0; i < 2000; i++)
            {
                var a = RandomBox(rnd);
                var b = RandomBox(rnd);
                var obb = MyOrientedBoundingBoxD.CreateFromBoundingBox(a);
                Assert.AreEqual(a.Intersects(ref b), obb.Intersects(ref b), "case " + i);
            }
        }

        [TestMethod]
        public void Rotated_Box_Misses_Box_Its_Aabb_Would_Hit()
        {
            // unit half-extent cube turned 45 degrees about Y: reaches sqrt(2) along X only at its corners' height band
            var obb = new MyOrientedBoundingBoxD(Vector3D.Zero, Vector3D.One, Rot(Vector3D.Up, Math.PI / 4));
            var nearCorner = new BoundingBoxD(new Vector3D(1.1, -0.5, 1.1), new Vector3D(1.3, 0.5, 1.3));
            Assert.IsTrue(obb.GetAABB().Intersects(ref nearCorner), "the loose world box overlaps");
            Assert.IsFalse(obb.Intersects(ref nearCorner), "the turned box does not");
        }

        [TestMethod]
        public void Edge_Edge_Separation_Is_Found()
        {
            // two long thin bars crossing at right angles, offset in Y by more than their thickness
            var a = new MyOrientedBoundingBoxD(Vector3D.Zero, new Vector3D(5, 0.1, 0.1), Rot(Vector3D.Backward, Math.PI / 4));
            var b = new MyOrientedBoundingBoxD(new Vector3D(0, 0, 0.6), new Vector3D(0.1, 0.1, 5), Rot(Vector3D.Right, Math.PI / 4));
            var c = new MyOrientedBoundingBoxD(new Vector3D(0, 0, 0.1), new Vector3D(0.1, 0.1, 5), Rot(Vector3D.Right, Math.PI / 4));
            Assert.IsFalse(a.Intersects(ref b));
            Assert.IsTrue(a.Intersects(ref c));
        }

        [TestMethod]
        public void Sat_Never_Misses_A_Sampled_Overlap()
        {
            var rnd = new Random(99);
            for (int i = 0; i < 300; i++)
            {
                var a = RandomObb(rnd);
                var b = RandomObb(rnd);
                bool sat = a.Intersects(ref b);
                bool sampled = AnySampleInside(ref a, ref b);
                if (sampled) Assert.IsTrue(sat, "case " + i + ": a sample of b is inside a but SAT says disjoint");
            }
        }

        [TestMethod]
        public void GetAabb_Bounds_Corners_Tightly()
        {
            var obb = new MyOrientedBoundingBoxD(new Vector3D(3, -2, 7), new Vector3D(1, 2, 3), Rot(new Vector3D(1, 2, 3), 0.8));
            MatrixD r = MatrixD.CreateFromQuaternion(obb.Orientation);
            BoundingBoxD exact = BoundingBoxD.CreateInvalid();
            for (int i = 0; i < 8; i++)
            {
                Vector3D c = obb.Center + r.Right * ((i & 1) == 0 ? -1 : 1) * obb.HalfExtent.X
                    + r.Up * ((i & 2) == 0 ? -1 : 1) * obb.HalfExtent.Y + r.Backward * ((i & 4) == 0 ? -1 : 1) * obb.HalfExtent.Z;
                exact.Include(c);
            }
            BoundingBoxD box = obb.GetAABB();
            GeometryAssert.Near(exact.Min, box.Min, 1e-6);
            GeometryAssert.Near(exact.Max, box.Max, 1e-6);
        }

        [TestMethod]
        public void From_Box_And_Matrix_Places_Centre()
        {
            var box = new BoundingBoxD(new Vector3D(0, 0, 0), new Vector3D(2, 2, 2));
            MatrixD m = MatrixD.CreateWorld(new Vector3D(10, 0, 0), Vector3D.Right, Vector3D.Up);
            var obb = new MyOrientedBoundingBoxD(box, m);
            GeometryAssert.Near(Vector3D.Transform(new Vector3D(1, 1, 1), m), obb.Center);
            GeometryAssert.Near(Vector3D.One, obb.HalfExtent);
        }

        [TestMethod]
        public void Contains_Box_States()
        {
            var obb = new MyOrientedBoundingBoxD(Vector3D.Zero, new Vector3D(2), Rot(Vector3D.Up, 0.3));
            var inner = new BoundingBoxD(new Vector3D(-0.5), new Vector3D(0.5));
            var straddle = new BoundingBoxD(new Vector3D(1), new Vector3D(3));
            var outside = new BoundingBoxD(new Vector3D(10), new Vector3D(11));
            Assert.AreEqual(ContainmentType.Contains, obb.Contains(ref inner));
            Assert.AreEqual(ContainmentType.Intersects, obb.Contains(ref straddle));
            Assert.AreEqual(ContainmentType.Disjoint, obb.Contains(ref outside));
        }

        [TestMethod]
        public void Quaternion_Transform_Matches_Matrix()
        {
            Quaternion q = Rot(new Vector3D(-1, 2, 0.5), 1.1);
            var v = new Vector3D(3, -4, 5);
            GeometryAssert.Near(Vector3D.TransformNormal(v, MatrixD.CreateFromQuaternion(q)), Vector3D.Transform(v, q), 1e-9);
            GeometryAssert.Near(v, Vector3D.Transform(Vector3D.Transform(v, q), Quaternion.Inverse(q)), 1e-5);
        }

        private static BoundingBoxD RandomBox(Random rnd)
        {
            var c = new Vector3D(rnd.NextDouble() * 10, rnd.NextDouble() * 10, rnd.NextDouble() * 10);
            var h = new Vector3D(rnd.NextDouble() * 3, rnd.NextDouble() * 3, rnd.NextDouble() * 3);
            return new BoundingBoxD(c - h, c + h);
        }

        private static MyOrientedBoundingBoxD RandomObb(Random rnd)
        {
            var c = new Vector3D(rnd.NextDouble() * 6, rnd.NextDouble() * 6, rnd.NextDouble() * 6);
            var h = new Vector3D(0.2 + rnd.NextDouble() * 2, 0.2 + rnd.NextDouble() * 2, 0.2 + rnd.NextDouble() * 2);
            var axis = new Vector3D(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5);
            return new MyOrientedBoundingBoxD(c, h, Rot(axis, rnd.NextDouble() * Math.PI));
        }

        private static bool AnySampleInside(ref MyOrientedBoundingBoxD a, ref MyOrientedBoundingBoxD b)
        {
            MatrixD r = MatrixD.CreateFromQuaternion(b.Orientation);
            const int n = 6;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++)
                    for (int k = 0; k <= n; k++)
                    {
                        Vector3D p = b.Center + r.Right * ((2.0 * i / n - 1) * b.HalfExtent.X)
                            + r.Up * ((2.0 * j / n - 1) * b.HalfExtent.Y) + r.Backward * ((2.0 * k / n - 1) * b.HalfExtent.Z);
                        if (a.Contains(ref p)) return true;
                    }
            return false;
        }
    }
}
