using System;
using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding.Scene;
using Automata.Simulation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Simulation
{
    [TestClass]
    public class SceneBuilderTests
    {
        [TestMethod]
        public void Wall_Cells_Are_Solid_And_Gaps_Free()
        {
            SimulatedScene scene = new SceneBuilder()
                .Grid(MatrixD.CreateWorld(new Vector3D(0, 0, -50))).Fill(new Vector3I(-2, -2, 0), new Vector3I(2, 2, 0)).Done()
                .Build();
            Assert.IsTrue(scene.Solid(new Vector3D(0, 0, -50)));
            Assert.IsTrue(scene.Solid(new Vector3D(6, 6, -50)), "corner cell (2,2) reaches 6.25 m");
            Assert.IsFalse(scene.Solid(new Vector3D(7, 0, -50)));
            Assert.IsFalse(scene.Solid(new Vector3D(0, 0, -45)));
        }

        [TestMethod]
        public void Rotated_Grid_Uses_Its_Matrix()
        {
            // a 1 x 1 x 10 bar along the grid's Z; the grid is turned so its forward is world +X
            MatrixD world = MatrixD.CreateWorld(new Vector3D(100, 0, 0), Vector3D.Right, Vector3D.Up);
            SimulatedScene scene = new SceneBuilder().Grid(world).Fill(new Vector3I(0, 0, -9), Vector3I.Zero).Done().Build();
            Assert.IsTrue(scene.Solid(new Vector3D(120, 0, 0)), "grid forward (-Z) is world +X");
            Assert.IsFalse(scene.Solid(new Vector3D(100, 0, 20)));
        }

        [TestMethod]
        public void Entry_Box_Covers_Rotated_Grid()
        {
            MatrixD world = MatrixD.CreateWorld(new Vector3D(10, 20, 30), Vector3D.Normalize(new Vector3D(1, 1, 0)), Vector3D.Backward);
            SimulatedScene scene = new SceneBuilder().Grid(world).Fill(new Vector3I(-3, -1, -2), new Vector3I(3, 1, 2)).Done().Build();
            SceneEntry e = scene.Entries[0];
            var blocks = new List<SceneBlock>();
            var all = new BoundingBoxD(new Vector3D(-1000), new Vector3D(1000));
            e.Blocks.OverlapAllBoundingBox(ref all, blocks);
            Assert.AreEqual(7 * 3 * 5, blocks.Count);
            foreach (SceneBlock b in blocks)
            {
                Vector3D c = Vector3D.Transform(b.Box(e.GridSize).Center, e.World);
                Assert.AreEqual(ContainmentType.Contains, e.Box.Contains(c));
            }
        }

        [TestMethod]
        public void Overlapping_Blocks_Are_Rejected()
        {
            var g = new SceneBuilder().Grid(MatrixD.Identity).Block(Vector3I.Zero, new Vector3I(1, 1, 1));
            Assert.ThrowsExactly<ArgumentException>(() => g.Block(Vector3I.One, new Vector3I(2, 2, 2)));
        }

        [TestMethod]
        public void Hollow_Box_Is_Open_On_Requested_Face()
        {
            SimulatedScene scene = new SceneBuilder()
                .Grid(MatrixD.Identity).Hollow(new Vector3I(-3, -3, -3), new Vector3I(3, 3, 3), openFaces: 32).Done()   // +Z open
                .Build();
            Assert.IsFalse(scene.Solid(Vector3D.Zero), "inside is empty");
            Assert.IsTrue(scene.Solid(new Vector3D(0, 0, -7.5)), "-Z wall");
            Assert.IsFalse(scene.Solid(new Vector3D(0, 0, 7.5)), "+Z is open");
        }

        [TestMethod]
        public void Asteroid_Is_Solid_Inside_Radius_Only()
        {
            SimulatedScene scene = new SceneBuilder().Asteroid(new Vector3D(0, 0, 500), 30).Build();
            Assert.IsTrue(scene.Solid(new Vector3D(0, 0, 500)));
            Assert.IsTrue(scene.Solid(new Vector3D(28, 0, 500)));
            Assert.IsFalse(scene.Solid(new Vector3D(32, 0, 500)));
            Assert.IsFalse(scene.Solid(new Vector3D(22, 22, 500)), "31 m from the centre");
        }

        [TestMethod]
        public void Rough_Asteroid_Is_Deterministic_Per_Seed()
        {
            DenseVoxelStorage a = DenseVoxelStorage.Sphere(Vector3D.Zero, 20, 0.3, 5);
            DenseVoxelStorage b = DenseVoxelStorage.Sphere(Vector3D.Zero, 20, 0.3, 5);
            DenseVoxelStorage c = DenseVoxelStorage.Sphere(Vector3D.Zero, 20, 0.3, 6);
            bool sameAB = true, sameAC = true;
            for (int z = 0; z < a.Size.Z; z++)
                for (int y = 0; y < a.Size.Y; y++)
                    for (int x = 0; x < a.Size.X; x++)
                    {
                        if (a[x, y, z] != b[x, y, z]) sameAB = false;
                        if (a[x, y, z] != c[x, y, z]) sameAC = false;
                    }
            Assert.IsTrue(sameAB);
            Assert.IsFalse(sameAC);
        }

        [TestMethod]
        public void Voxel_Lod_Read_Averages()
        {
            var s = new DenseVoxelStorage(Vector3D.Zero, new Vector3I(4, 4, 4));
            s[0, 0, 0] = 255; s[1, 0, 0] = 255; s[0, 1, 0] = 255; s[1, 1, 0] = 255;   // half of the first 2x2x2 block
            var data = new byte[1];
            s.ReadContent(1, Vector3I.Zero, Vector3I.Zero, data);
            Assert.AreEqual(127, data[0]);
        }

        [TestMethod]
        public void Voxel_Intersect_States()
        {
            var s = new DenseVoxelStorage(Vector3D.Zero, new Vector3I(8, 8, 8));
            for (int z = 0; z < 4; z++) for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) s[x, y, z] = 255;
            var rock = new BoundingBoxD(new Vector3D(1, 1, 1), new Vector3D(3, 3, 3));
            var edge = new BoundingBoxD(new Vector3D(1, 1, 3), new Vector3D(3, 3, 5));
            var air = new BoundingBoxD(new Vector3D(1, 1, 5), new Vector3D(3, 3, 7));
            Assert.AreEqual(ContainmentType.Contains, s.Intersect(ref rock));
            Assert.AreEqual(ContainmentType.Intersects, s.Intersect(ref edge));
            Assert.AreEqual(ContainmentType.Disjoint, s.Intersect(ref air));
        }
    }
}
