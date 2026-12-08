using System;
using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Threading;

namespace Automata.Core.Collections
{
    /// <summary>
    /// Dynamic AABB tree (Box2D-style, AVL rotations), mirrors the members of VRage's MyDynamicAABBTreeD the mod uses.
    /// Leaves store fattened boxes (grown by the extension) so small moves don't touch the tree. Nodes live in one
    /// array; queries recurse (depth = tree height) and don't allocate.
    ///
    /// Thread safety like VRage's tree: queries take a read lock, changes a write lock, so searches on worker threads
    /// can read a tree the main thread updates.
    /// </summary>
    public sealed class MyDynamicAABBTreeD
    {
        private const int NULL = -1;

        private struct Node
        {
            public BoundingBoxD Box;
            public object UserData;
            public uint Flags;
            public int Parent;   // also the next free node while on the free list
            public int Child1, Child2;
            public int Height;   // leaf 0, free -1

            public bool IsLeaf { get { return Child1 == NULL; } }
        }

        private readonly Vector3D extension;
        private readonly double multiplier;
        private Node[] nodes;
        private int root = NULL, freeList, nodeCount;
        private readonly ReadWriteGate gate = new ReadWriteGate();

        /// <param name="extension">How much each leaf's box is grown on every side.</param>
        /// <param name="aabbMultiplier">How far ahead a move's displacement grows the box.</param>
        public MyDynamicAABBTreeD(Vector3D extension, double aabbMultiplier = 1.0)
        {
            this.extension = extension;
            multiplier = aabbMultiplier;
            nodes = new Node[16];
            InitFreeList(0);
        }

        public int CountLeaves { get; private set; }

        public int AddProxy(ref BoundingBoxD box, object userData, uint flags, bool rebalance = true)
        {
            gate.EnterWrite();
            try
            {
                int id = Allocate();
                nodes[id].Box = new BoundingBoxD(box.Min - extension, box.Max + extension);
                nodes[id].UserData = userData;
                nodes[id].Flags = flags;
                nodes[id].Height = 0;
                Insert(id);
                CountLeaves++;
                return id;
            }
            finally { gate.ExitWrite(); }
        }

        public void RemoveProxy(int id)
        {
            gate.EnterWrite();
            try
            {
                Remove(id);
                Free(id);
                CountLeaves--;
            }
            finally { gate.ExitWrite(); }
        }

        /// <summary>Moves a proxy; false when its fat box still holds the new box (nothing changed).</summary>
        public bool MoveProxy(int id, ref BoundingBoxD box, Vector3D displacement)
        {
            gate.EnterWrite();
            try
            {
                if (nodes[id].Box.Contains(ref box) == ContainmentType.Contains) return false;
                Remove(id);
                BoundingBoxD b = new BoundingBoxD(box.Min - extension, box.Max + extension);
                Vector3D d = displacement * multiplier;
                if (d.X < 0) b.Min.X += d.X; else b.Max.X += d.X;
                if (d.Y < 0) b.Min.Y += d.Y; else b.Max.Y += d.Y;
                if (d.Z < 0) b.Min.Z += d.Z; else b.Max.Z += d.Z;
                nodes[id].Box = b;
                Insert(id);
                return true;
            }
            finally { gate.ExitWrite(); }
        }

        public T GetUserData<T>(int id) { return (T)nodes[id].UserData; }

        public BoundingBoxD GetAabb(int id) { return nodes[id].Box; }

        public void Clear()
        {
            gate.EnterWrite();
            try
            {
                for (int i = 0; i < nodes.Length; i++) nodes[i].UserData = null;
                root = NULL;
                CountLeaves = 0;
                nodeCount = 0;
                InitFreeList(0);
            }
            finally { gate.ExitWrite(); }
        }

        /// <summary>Adds the user data of every leaf whose (fat) box overlaps <paramref name="box"/>.</summary>
        public void OverlapAllBoundingBox<T>(ref BoundingBoxD box, List<T> result, uint requiredFlags = 0, bool clear = true)
        {
            if (clear) result.Clear();
            gate.EnterRead();
            try
            {
                if (root != NULL) QueryBox(root, ref box, result, requiredFlags);
            }
            finally { gate.ExitRead(); }
        }

        private void QueryBox<T>(int id, ref BoundingBoxD box, List<T> result, uint requiredFlags)
        {
            while (true)
            {
                if (!nodes[id].Box.Intersects(ref box)) return;
                if (nodes[id].IsLeaf)
                {
                    if ((nodes[id].Flags & requiredFlags) == requiredFlags) result.Add((T)nodes[id].UserData);
                    return;
                }
                QueryBox(nodes[id].Child1, ref box, result, requiredFlags);
                id = nodes[id].Child2;   // tail: no recursion for the second child
            }
        }

        public void OverlapAllBoundingSphere<T>(ref BoundingSphereD sphere, List<T> result, bool clear = true)
        {
            if (clear) result.Clear();
            gate.EnterRead();
            try
            {
                if (root != NULL) QuerySphere(root, ref sphere, result);
            }
            finally { gate.ExitRead(); }
        }

        private void QuerySphere<T>(int id, ref BoundingSphereD sphere, List<T> result)
        {
            while (true)
            {
                if (!nodes[id].Box.Intersects(ref sphere)) return;
                if (nodes[id].IsLeaf) { result.Add((T)nodes[id].UserData); return; }
                QuerySphere(nodes[id].Child1, ref sphere, result);
                id = nodes[id].Child2;
            }
        }

        /// <summary>Height of the tree (0 for one leaf, -1 empty): tests check balance with it.</summary>
        public int Height { get { return root == NULL ? -1 : nodes[root].Height; } }

        // ----- node pool -----

        private void InitFreeList(int from)
        {
            for (int i = from; i < nodes.Length - 1; i++) { nodes[i].Parent = i + 1; nodes[i].Height = -1; }
            nodes[nodes.Length - 1].Parent = NULL;
            nodes[nodes.Length - 1].Height = -1;
            freeList = from;
        }

        private int Allocate()
        {
            if (freeList == NULL)
            {
                int old = nodes.Length;
                Array.Resize(ref nodes, old * 2);
                InitFreeList(old);
            }
            int id = freeList;
            freeList = nodes[id].Parent;
            nodes[id].Parent = NULL;
            nodes[id].Child1 = NULL;
            nodes[id].Child2 = NULL;
            nodes[id].Height = 0;
            nodeCount++;
            return id;
        }

        private void Free(int id)
        {
            nodes[id].UserData = null;
            nodes[id].Parent = freeList;
            nodes[id].Height = -1;
            freeList = id;
            nodeCount--;
        }

        // ----- insertion / removal (Box2D b2DynamicTree) -----

        private static double Perimeter(ref BoundingBoxD b)
        {
            Vector3D s = b.Max - b.Min;
            return s.X * s.Y + s.Y * s.Z + s.Z * s.X;   // surface area / 2: the 3D cost metric
        }

        private static BoundingBoxD Union(ref BoundingBoxD a, ref BoundingBoxD b)
        {
            return new BoundingBoxD(Vector3D.Min(a.Min, b.Min), Vector3D.Max(a.Max, b.Max));
        }

        private void Insert(int leaf)
        {
            if (root == NULL)
            {
                root = leaf;
                nodes[leaf].Parent = NULL;
                return;
            }

            BoundingBoxD leafBox = nodes[leaf].Box;
            int index = root;
            while (!nodes[index].IsLeaf)
            {
                int c1 = nodes[index].Child1, c2 = nodes[index].Child2;
                double area = Perimeter(ref nodes[index].Box);
                BoundingBoxD combined = Union(ref nodes[index].Box, ref leafBox);
                double combinedArea = Perimeter(ref combined);
                double cost = 2 * combinedArea;
                double inheritance = 2 * (combinedArea - area);

                double cost1 = ChildCost(c1, ref leafBox) + inheritance;
                double cost2 = ChildCost(c2, ref leafBox) + inheritance;
                if (cost < cost1 && cost < cost2) break;
                index = cost1 < cost2 ? c1 : c2;
            }

            int sibling = index;
            int oldParent = nodes[sibling].Parent;
            int newParent = Allocate();
            nodes[newParent].Parent = oldParent;
            nodes[newParent].UserData = null;
            nodes[newParent].Box = Union(ref leafBox, ref nodes[sibling].Box);
            nodes[newParent].Height = nodes[sibling].Height + 1;
            nodes[newParent].Child1 = sibling;
            nodes[newParent].Child2 = leaf;
            nodes[sibling].Parent = newParent;
            nodes[leaf].Parent = newParent;
            if (oldParent != NULL)
            {
                if (nodes[oldParent].Child1 == sibling) nodes[oldParent].Child1 = newParent;
                else nodes[oldParent].Child2 = newParent;
            }
            else root = newParent;

            Refit(nodes[leaf].Parent);
        }

        private double ChildCost(int child, ref BoundingBoxD leafBox)
        {
            BoundingBoxD u = Union(ref leafBox, ref nodes[child].Box);
            if (nodes[child].IsLeaf) return Perimeter(ref u);
            return Perimeter(ref u) - Perimeter(ref nodes[child].Box);
        }

        private void Remove(int leaf)
        {
            if (leaf == root)
            {
                root = NULL;
                return;
            }
            int parent = nodes[leaf].Parent;
            int grand = nodes[parent].Parent;
            int sibling = nodes[parent].Child1 == leaf ? nodes[parent].Child2 : nodes[parent].Child1;
            if (grand != NULL)
            {
                if (nodes[grand].Child1 == parent) nodes[grand].Child1 = sibling;
                else nodes[grand].Child2 = sibling;
                nodes[sibling].Parent = grand;
                Free(parent);
                Refit(grand);
            }
            else
            {
                root = sibling;
                nodes[sibling].Parent = NULL;
                Free(parent);
            }
            nodes[leaf].Parent = NULL;
        }

        /// <summary>Walks up from <paramref name="index"/>, rebalancing and refitting boxes and heights.</summary>
        private void Refit(int index)
        {
            while (index != NULL)
            {
                index = Balance(index);
                int c1 = nodes[index].Child1, c2 = nodes[index].Child2;
                nodes[index].Height = 1 + Math.Max(nodes[c1].Height, nodes[c2].Height);
                nodes[index].Box = Union(ref nodes[c1].Box, ref nodes[c2].Box);
                index = nodes[index].Parent;
            }
        }

        /// <summary>One AVL rotation at <paramref name="a"/> when its children's heights differ by more than 1; returns the subtree's new root.</summary>
        private int Balance(int a)
        {
            if (nodes[a].IsLeaf || nodes[a].Height < 2) return a;
            int b = nodes[a].Child1, c = nodes[a].Child2;
            int balance = nodes[c].Height - nodes[b].Height;
            if (balance > 1) return Rotate(a, c, b, true);
            if (balance < -1) return Rotate(a, b, c, false);
            return a;
        }

        /// <summary>Lifts <paramref name="up"/> (child of <paramref name="a"/>) above it; <paramref name="other"/> is a's other child.</summary>
        private int Rotate(int a, int up, int other, bool upIsChild2)
        {
            int f = nodes[up].Child1, g = nodes[up].Child2;

            nodes[up].Child1 = a;
            nodes[up].Parent = nodes[a].Parent;
            nodes[a].Parent = up;
            int ap = nodes[up].Parent;
            if (ap != NULL)
            {
                if (nodes[ap].Child1 == a) nodes[ap].Child1 = up;
                else nodes[ap].Child2 = up;
            }
            else root = up;

            // keep the taller grandchild under 'up', hand the shorter to 'a'
            int keep = nodes[f].Height > nodes[g].Height ? f : g;
            int give = keep == f ? g : f;
            nodes[up].Child2 = keep;
            if (upIsChild2) nodes[a].Child2 = give; else nodes[a].Child1 = give;
            nodes[give].Parent = a;

            nodes[a].Box = Union(ref nodes[other].Box, ref nodes[give].Box);
            nodes[a].Height = 1 + Math.Max(nodes[other].Height, nodes[give].Height);
            nodes[up].Box = Union(ref nodes[a].Box, ref nodes[keep].Box);
            nodes[up].Height = 1 + Math.Max(nodes[a].Height, nodes[keep].Height);
            return up;
        }
    }
}
