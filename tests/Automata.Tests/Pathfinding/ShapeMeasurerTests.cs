using System;
using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding;
using Automata.Core.Pathfinding.Scene;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Pathfinding
{
    [TestClass]
    public class ShapeMeasurerTests
    {
        /// <summary>A ray caster over solid boxes: a ray reports where it enters a box from outside (like a physics ray).</summary>
        private static ShapeMeasurer.RayCaster BoxCaster(params BoundingBoxD[] solids)
        {
            return (from, to, hits) =>
            {
                hits.Clear();
                foreach (BoundingBoxD b in solids)
                {
                    double t;
                    if (b.Contains(from) == ContainmentType.Contains) continue;   // starts inside: sees no surface
                    if (SegmentEnters(from, to, b, out t)) hits.Add(from + (to - from) * t);
                }
            };
        }

        private static bool SegmentEnters(Vector3D a, Vector3D b, BoundingBoxD box, out double tEnter)
        {
            double t0 = 0, t1 = 1;
            Vector3D d = b - a;
            double[] o = { a.X, a.Y, a.Z }, dd = { d.X, d.Y, d.Z }, lo = { box.Min.X, box.Min.Y, box.Min.Z }, hi = { box.Max.X, box.Max.Y, box.Max.Z };
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(dd[i]) < 1e-12)
                {
                    if (o[i] < lo[i] || o[i] > hi[i]) { tEnter = 0; return false; }
                    continue;
                }
                double ta = (lo[i] - o[i]) / dd[i], tb = (hi[i] - o[i]) / dd[i];
                if (ta > tb) { double s = ta; ta = tb; tb = s; }
                t0 = Math.Max(t0, ta);
                t1 = Math.Min(t1, tb);
                if (t0 > t1) { tEnter = 0; return false; }
            }
            tEnter = t0;
            return true;
        }

        [TestMethod]
        public void Empty_Cell_Measures_Empty()
        {
            BlockShape s = new ShapeMeasurer().Measure(Vector3D.Zero, 2.5, BoxCaster());
            Assert.AreEqual(0, s.Kind);
        }

        [TestMethod]
        public void Full_Cell_Measures_Full()
        {
            BlockShape s = new ShapeMeasurer().Measure(Vector3D.Zero, 2.5, BoxCaster(new BoundingBoxD(Vector3D.Zero, new Vector3D(2.5))));
            Assert.AreEqual(1, s.Kind);
        }

        [TestMethod]
        public void Lower_Half_Slab_Sets_Voxels_It_Touches()
        {
            // solid where y < 1.25 (half the cell): voxel rows 0, 1 and the half-filled row 2. The solids end at the
            // cell's faces: a ray starting inside a solid sees no surface (as in the game), the measurer needs to see them.
            var slab = new BoundingBoxD(Vector3D.Zero, new Vector3D(2.5, 1.25, 2.5));
            BlockShape s = new ShapeMeasurer().Measure(Vector3D.Zero, 2.5, BoxCaster(slab));
            Assert.AreEqual(2, s.Kind);
            const int N = BlockShape.N;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                        Assert.AreEqual(y <= 2, s.Solid(x + N * y + N * N * z), "voxel " + x + "," + y + "," + z);
        }
    }
}
