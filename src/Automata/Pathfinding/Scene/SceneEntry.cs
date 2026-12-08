using System.Collections.Generic;
using Automata.Collections;
using Automata.Geometry;

namespace Automata.Pathfinding.Scene
{
    /// <summary>
    /// One obstacle the pathfinder knows: a grid (its blocks in a tree, grid coordinates) or an asteroid (its voxel
    /// storage). The checks read only this (matrices included), never the game: a search on another thread reads a
    /// copy captured on the main thread.
    /// </summary>
    public sealed class SceneEntry
    {
        public long EntityId;
        /// <summary>Null for grids.</summary>
        public IVoxelStorage Voxels;
        public bool Voxel { get { return Voxels != null; } }

        /// <summary>Grid: block boxes in grid coordinates, user data the <see cref="SceneBlock"/>. Null for asteroids.</summary>
        public MyDynamicAABBTreeD Blocks;
        /// <summary>Grid: the world matrix and its inverse, and the cell size (2.5 large, 0.5 small).</summary>
        public MatrixD World = MatrixD.Identity, Inv = MatrixD.Identity;
        public double GridSize = 2.5;
        /// <summary>A static grid: a block in the way stays there.</summary>
        public bool Static;
        /// <summary>Changes of the block tree: a check made against one version holds while it is the same.</summary>
        public int Version;
        /// <summary>World box (broad phase).</summary>
        public BoundingBoxD Box;
        /// <summary>For logs: the grid's or asteroid's name.</summary>
        public string Name;

        public override string ToString() { return Name ?? (Voxel ? "asteroid " : "grid ") + EntityId; }
    }

    /// <summary>
    /// What the scene checks read: the live scene on the main thread, a snapshot on a worker, or a simulated scene in
    /// tests. Same seam as the mod's ISceneView, game types replaced by the entries above.
    /// </summary>
    public interface ISceneView
    {
        /// <summary>Makes sure the obstacles in the sphere are known (looked up if needed).</summary>
        void Ensure(BoundingSphereD sphere, int now);
        /// <summary>Entries whose world box overlaps <paramref name="box"/> (<paramref name="result"/> is cleared first).</summary>
        void Overlapping(ref BoundingBoxD box, List<SceneEntry> result, int now);
        /// <summary>The grid's block tree (built if needed); null for asteroids.</summary>
        MyDynamicAABBTreeD BlocksOf(SceneEntry e);
    }
}
