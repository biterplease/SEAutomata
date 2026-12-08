using System.Collections.Generic;
#if AUTOMATA_CORE
using Automata.Core.Geometry;
using Automata.Core.Collections;
#else
using VRageMath;
#endif

namespace Automata.Core.Pathfinding.Scene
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
        /// <summary>
        /// Changes whenever the grid's blocks change (added, removed, split); stays the same across a new entry for the
        /// same grid while they don't (the planner keeps per-grid work, e.g. lattice windows, by it).
        /// </summary>
        public long BlocksStamp;
        /// <summary>World box (broad phase).</summary>
        public BoundingBoxD Box;
        /// <summary>For logs: the grid's or asteroid's name.</summary>
        public string Name;
        /// <summary>Grid: its first and last cell (grid coordinates), as the game's grid Min / Max.</summary>
        public Vector3I Min, Max;
        /// <summary>Closed or being closed: drop it, its trees may be gone.</summary>
        public volatile bool Closed;
        /// <summary>Grid: has physics (a projection or ghost has none and is no obstacle).</summary>
        public bool HasPhysics = true;
        /// <summary>Snapshot entries: the live entry this one was copied from.</summary>
        public SceneEntry Source;
        /// <summary>Snapshot entries copy the live entry's matrices; the live scene reads them once per frame.</summary>
        public int MatrixFrame = int.MinValue;
        /// <summary>Grid: its velocity (m/s) when last read: a moving grid is no lasting obstacle.</summary>
        public Vector3D LinearVelocity;
        /// <summary>Asteroid: its storage name, for logs and the sweep cache.</summary>
        public string StorageName;
        /// <summary>The game adapter's object for this entry (the grid or voxel map), opaque here; null in the simulator.</summary>
        public object Handle;

        /// <summary>A copy for a search on another thread: same trees and storage, matrices and box as they are now.</summary>
        public SceneEntry Snapshot()
        {
            var c = (SceneEntry)MemberwiseClone();
            c.Source = this;
            return c;
        }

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

    /// <summary>
    /// The scene on the main thread (the mod's LocalScene over the game; the simulator's own): what the planner reads
    /// besides queries - building block trees in steps, what changed, counters for the logs.
    /// </summary>
    public interface ILiveScene : ISceneView
    {
        /// <summary>Builds part of the grid's block tree within the budget; true once built.</summary>
        bool BuildStep(SceneEntry e, double budgetMs, System.Diagnostics.Stopwatch clock);
        /// <summary>Counts what can open a way (blocks removed, grids split, obstacles closed).</summary>
        int RemovalVersion { get; }
        /// <summary>Reads the entry's box, matrices and static flag from the game now (main thread).</summary>
        void Refresh(SceneEntry e);
        /// <summary>Drops stale entries (called every tick).</summary>
        void Update(int now);
        void Clear();
        /// <summary>For the logs: area lookups, trees built, blocks indexed, ms building.</summary>
        int Lookups { get; }
        int TreesBuilt { get; }
        int BlocksIndexed { get; }
        double BuildMs { get; }
    }
}
