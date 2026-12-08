using System;
using System.Collections.Generic;
using System.Threading;
using Automata.Core.Collections;
using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Collections
{
    [TestClass]
    public class MyDynamicAABBTreeDTests
    {
        private static BoundingBoxD RandomBox(Random rnd, double world, double maxSize)
        {
            var c = new Vector3D(rnd.NextDouble() * world, rnd.NextDouble() * world, rnd.NextDouble() * world);
            var h = new Vector3D(rnd.NextDouble() * maxSize, rnd.NextDouble() * maxSize, rnd.NextDouble() * maxSize);
            return new BoundingBoxD(c - h, c + h);
        }

        [TestMethod]
        public void Empty_Tree_Returns_Nothing()
        {
            var tree = new MyDynamicAABBTreeD(new Vector3D(1));
            var box = new BoundingBoxD(Vector3D.Zero, Vector3D.One);
            var result = new List<string> { "stale" };
            tree.OverlapAllBoundingBox(ref box, result);
            Assert.AreEqual(0, result.Count);
            Assert.AreEqual(-1, tree.Height);
        }

        [TestMethod]
        public void Queries_Match_Brute_Force_Through_Adds_Moves_And_Removes()
        {
            var rnd = new Random(42);
            var ext = new Vector3D(0.5);
            var tree = new MyDynamicAABBTreeD(ext);
            var live = new Dictionary<int, BoundingBoxD>();   // proxy -> the box it was given
            var ids = new Dictionary<int, int>();              // user data -> proxy
            int next = 0;

            for (int step = 0; step < 3000; step++)
            {
                int op = rnd.Next(10);
                if (op < 5 || live.Count == 0)
                {
                    BoundingBoxD b = RandomBox(rnd, 200, 4);
                    int user = next++;
                    int id = tree.AddProxy(ref b, user, 0u);
                    live[id] = b;
                    ids[user] = id;
                }
                else if (op < 8)
                {
                    int id = PickKey(rnd, live);
                    BoundingBoxD b = live[id];
                    var d = new Vector3D(rnd.NextDouble() * 4 - 2, rnd.NextDouble() * 4 - 2, rnd.NextDouble() * 4 - 2);
                    var moved = new BoundingBoxD(b.Min + d, b.Max + d);
                    tree.MoveProxy(id, ref moved, d);
                    live[id] = moved;
                }
                else
                {
                    int id = PickKey(rnd, live);
                    int user = tree.GetUserData<int>(id);
                    tree.RemoveProxy(id);
                    live.Remove(id);
                    ids.Remove(user);
                }

                if (step % 50 == 0) CheckQueries(rnd, tree, live, ext);
            }
            Assert.AreEqual(live.Count, tree.CountLeaves);
            CheckQueries(rnd, tree, live, ext);
        }

        [TestMethod]
        public void Height_Stays_Logarithmic_For_Sorted_Inserts()
        {
            var tree = new MyDynamicAABBTreeD(new Vector3D(0.1));
            for (int i = 0; i < 1024; i++)
            {
                var b = new BoundingBoxD(new Vector3D(i * 3, 0, 0), new Vector3D(i * 3 + 1, 1, 1));   // worst case for an unbalanced tree
                tree.AddProxy(ref b, i, 0u);
            }
            Assert.IsTrue(tree.Height <= 20, "height " + tree.Height);
        }

        [TestMethod]
        public void Sphere_Query_Finds_Boxes_It_Touches()
        {
            var tree = new MyDynamicAABBTreeD(Vector3D.Zero);
            var near = new BoundingBoxD(new Vector3D(2, 0, 0), new Vector3D(3, 1, 1));
            var far = new BoundingBoxD(new Vector3D(20, 0, 0), new Vector3D(21, 1, 1));
            tree.AddProxy(ref near, "near", 0u);
            tree.AddProxy(ref far, "far", 0u);
            var s = new BoundingSphereD(Vector3D.Zero, 2.5);
            var result = new List<string>();
            tree.OverlapAllBoundingSphere(ref s, result);
            CollectionAssert.AreEqual(new[] { "near" }, result);
        }

        [TestMethod]
        public void Required_Flags_Filter_Leaves()
        {
            var tree = new MyDynamicAABBTreeD(Vector3D.Zero);
            var b = new BoundingBoxD(Vector3D.Zero, Vector3D.One);
            tree.AddProxy(ref b, "plain", 0u);
            tree.AddProxy(ref b, "flagged", 2u);
            var result = new List<string>();
            tree.OverlapAllBoundingBox(ref b, result, 2u);
            CollectionAssert.AreEqual(new[] { "flagged" }, result);
        }

        [TestMethod]
        public void Clear_Then_Reuse()
        {
            var tree = new MyDynamicAABBTreeD(Vector3D.Zero);
            var b = new BoundingBoxD(Vector3D.Zero, Vector3D.One);
            for (int i = 0; i < 100; i++) tree.AddProxy(ref b, i, 0u);
            tree.Clear();
            tree.AddProxy(ref b, 7, 0u);
            var result = new List<int>();
            tree.OverlapAllBoundingBox(ref b, result);
            CollectionAssert.AreEqual(new[] { 7 }, result);
        }

        [TestMethod]
        public void Readers_On_Other_Threads_See_A_Consistent_Tree_While_Main_Writes()
        {
            var tree = new MyDynamicAABBTreeD(new Vector3D(0.2));
            var everywhere = new BoundingBoxD(new Vector3D(-1e6), new Vector3D(1e6));
            const int Fixed = 100;
            for (int i = 0; i < Fixed; i++)
            {
                var b = new BoundingBoxD(new Vector3D(i * 3, 0, 0), new Vector3D(i * 3 + 1, 1, 1));
                tree.AddProxy(ref b, -1 - i, 0u);   // negative: never removed
            }
            Exception failure = null;
            bool stop = false;
            var readers = new Thread[3];
            for (int r = 0; r < readers.Length; r++)
            {
                readers[r] = new Thread(() =>
                {
                    var result = new List<int>();
                    try
                    {
                        while (!Volatile.Read(ref stop))
                        {
                            tree.OverlapAllBoundingBox(ref everywhere, result);
                            int fixedSeen = 0;
                            foreach (int u in result) if (u < 0) fixedSeen++;
                            if (fixedSeen != Fixed) throw new Exception("saw " + fixedSeen + " of the fixed leaves");
                        }
                    }
                    catch (Exception e) { failure = e; }
                });
                readers[r].Start();
            }
            var rnd = new Random(3);
            var ids = new List<int>();
            for (int step = 0; step < 20000; step++)
            {
                if (ids.Count < 50 || rnd.Next(2) == 0)
                {
                    var b = new BoundingBoxD(new Vector3D(rnd.Next(300), rnd.Next(300), 0), new Vector3D(300, 300, 1));
                    ids.Add(tree.AddProxy(ref b, step, 0u));
                }
                else
                {
                    int k = rnd.Next(ids.Count);
                    tree.RemoveProxy(ids[k]);
                    ids.RemoveAt(k);
                }
            }
            Volatile.Write(ref stop, true);
            foreach (Thread t in readers) t.Join();
            if (failure != null) Assert.Fail(failure.ToString());
        }

        private static int PickKey(Random rnd, Dictionary<int, BoundingBoxD> d)
        {
            int k = rnd.Next(d.Count);
            foreach (int key in d.Keys) if (k-- == 0) return key;
            throw new InvalidOperationException();
        }

        /// <summary>
        /// The tree answers with fat boxes, so: every proxy whose real box overlaps must be returned, and every
        /// returned proxy must overlap once its box is grown by the extension plus the largest move allowance.
        /// </summary>
        private static void CheckQueries(Random rnd, MyDynamicAABBTreeD tree, Dictionary<int, BoundingBoxD> live, Vector3D ext)
        {
            var result = new List<int>();
            for (int q = 0; q < 20; q++)
            {
                BoundingBoxD query = RandomBox(rnd, 200, 15);
                tree.OverlapAllBoundingBox(ref query, result);
                var got = new HashSet<int>(result);
                foreach (var kv in live)
                {
                    BoundingBoxD b = kv.Value;
                    int user = tree.GetUserData<int>(kv.Key);
                    if (b.Intersects(ref query)) Assert.IsTrue(got.Contains(user), "missed a real overlap");
                    if (got.Contains(user))
                    {
                        BoundingBoxD loose = b.GetInflated(ext + new Vector3D(4));
                        Assert.IsTrue(loose.Intersects(ref query), "returned a box far from the query");
                    }
                }
                Assert.AreEqual(got.Count, result.Count, "duplicates in the result");
            }
        }
    }
}
