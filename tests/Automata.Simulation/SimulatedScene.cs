using System.Collections.Generic;
using Automata.Core.Collections;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding.Scene;

namespace Automata.Simulation
{
    /// <summary>
    /// A built scene: every obstacle is known up front (Ensure does nothing), entries in a broad-phase tree like the
    /// mod's live scene. Counts queries so tests and benchmarks can compare work, not only time.
    /// </summary>
    public sealed class SimulatedScene : ILiveScene
    {
        private readonly MyDynamicAABBTreeD broad = new MyDynamicAABBTreeD(new Vector3D(2.0), 1.0);
        private readonly List<SceneEntry> entries = new List<SceneEntry>();

        public IReadOnlyList<SceneEntry> Entries { get { return entries; } }
        public int OverlapQueries { get; private set; }

        internal void Add(SceneEntry e)
        {
            entries.Add(e);
            BoundingBoxD box = e.Box;
            broad.AddProxy(ref box, e, 0u);
        }

        public void Ensure(BoundingSphereD sphere, int now) { }

        public void Overlapping(ref BoundingBoxD box, List<SceneEntry> result, int now)
        {
            OverlapQueries++;
            broad.OverlapAllBoundingBox(ref box, result, 0u, true);
        }

        public MyDynamicAABBTreeD BlocksOf(SceneEntry e) { return e.Blocks; }

        /// <summary>The entry with this id, null if none.</summary>
        public SceneEntry Find(long entityId)
        {
            for (int i = 0; i < entries.Count; i++) if (entries[i].EntityId == entityId) return entries[i];
            return null;
        }

        // ILiveScene: everything is built up front and nothing changes unless a test says so
        public bool BuildStep(SceneEntry e, double budgetMs, System.Diagnostics.Stopwatch clock) { return true; }
        public int RemovalVersion { get; set; }
        public void Refresh(SceneEntry e) { }
        public void Update(int now) { }
        public void Clear() { }
        public int Lookups { get { return OverlapQueries; } }
        public int TreesBuilt { get { return 0; } }
        public int BlocksIndexed { get { return 0; } }
        public double BuildMs { get { return 0; } }

        /// <summary>Whether world point <paramref name="p"/> is inside a block's cells or rock (ground truth for tests).</summary>
        public bool Solid(Vector3D p)
        {
            var hits = new List<SceneEntry>();
            var pb = new BoundingBoxD(p, p);
            broad.OverlapAllBoundingBox(ref pb, hits);
            var blocks = new List<SceneBlock>();
            foreach (SceneEntry e in hits)
            {
                if (e.Voxel)
                {
                    Vector3D l = p - e.Voxels.Origin;
                    var vb = new BoundingBoxD(l, l + new Vector3D(1e-6));
                    if (e.Voxels.Intersect(ref vb) != ContainmentType.Disjoint) return true;
                    continue;
                }
                Vector3D local = Vector3D.Transform(p, e.Inv);
                var lb = new BoundingBoxD(local, local);
                e.Blocks.OverlapAllBoundingBox(ref lb, blocks);
                foreach (SceneBlock b in blocks)
                    if (b.Box(e.GridSize).Contains(local) == ContainmentType.Contains) return true;
            }
            return false;
        }
    }
}
