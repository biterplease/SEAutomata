using System;
using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding.Scene;
using Automata.Core.Pathfinding.World;

namespace Automata.Simulation
{
    /// <summary>
    /// The game services over a simulated scene: rays against block boxes (each block its whole cells, as an armour
    /// cube) and asteroid voxels, no gravity or planets, searches inline. The frame advances only when a test says so.
    /// </summary>
    public sealed class SimulatedWorld : IPathWorld
    {
        private readonly SimulatedScene scene;
        private readonly List<SceneEntry> near = new List<SceneEntry>();
        private readonly List<SceneBlock> blocks = new List<SceneBlock>();
        private readonly Dictionary<long, long> owners = new Dictionary<long, long>();

        public SimulatedWorld(SimulatedScene scene) { this.scene = scene; }

        public int Frame { get; set; }
        public bool IsServer { get { return true; } }
        /// <summary>True: searches are queued and run as "worker" work inside RunParallel (inline, timed), completed on the next Tick.</summary>
        public bool CanRunParallel { get; set; }
        /// <summary>Time spent in RunParallel work (the searches), ms.</summary>
        public double ParallelMs { get; private set; }
        private readonly List<Action> completions = new List<Action>();
        private readonly System.Diagnostics.Stopwatch parallelClock = new System.Diagnostics.Stopwatch();
        /// <summary>Rays cast so far.</summary>
        public int Rays { get; private set; }

        /// <summary>Next frame(s); completes the parallel work done since the last tick (the game runs completions at a tick's start).</summary>
        public void Tick(int frames = 1)
        {
            Frame += frames;
            if (completions.Count == 0) return;
            var run = completions.ToArray();
            completions.Clear();
            foreach (var c in run) c();
        }

        /// <summary>The owner (player id) of a block id, for route memory's per-player links.</summary>
        public void SetOwner(long blockId, long player) { owners[blockId] = player; }

        public void OwnerOf(long blockId, out long player, out long faction)
        {
            faction = 0;
            if (!owners.TryGetValue(blockId, out player)) player = 0;
        }

        public Vector3D NaturalGravity(Vector3D p) { return Vector3D.Zero; }
        public IPlanet ClosestPlanet(Vector3D p) { return null; }
        public SceneEntry EntryOf(long entityId) { return scene.Find(entityId); }

        public SceneBlock BlockAt(SceneEntry grid, Vector3I cell)
        {
            if (grid == null || grid.Blocks == null) return null;
            Vector3D c = (Vector3D)cell * grid.GridSize;
            var box = new BoundingBoxD(c - 0.01, c + 0.01);
            grid.Blocks.OverlapAllBoundingBox(ref box, blocks);
            SceneBlock found = null;
            for (int i = 0; i < blocks.Count && found == null; i++)
            {
                var b = blocks[i];
                if (cell.X >= b.Min.X && cell.Y >= b.Min.Y && cell.Z >= b.Min.Z && cell.X <= b.Max.X && cell.Y <= b.Max.Y && cell.Z <= b.Max.Z) found = b;
            }
            blocks.Clear();
            return found;
        }

        public void RunParallel(Action work, Action done)
        {
            parallelClock.Restart();
            work();
            ParallelMs += parallelClock.Elapsed.TotalMilliseconds;
            completions.Add(done);
        }

        public void CastRay(Vector3D from, Vector3D to, List<RayHit> hits)
        {
            Rays++;
            hits.Clear();
            var box = new BoundingBoxD(Vector3D.Min(from, to), Vector3D.Max(from, to));
            scene.Overlapping(ref box, near, Frame);
            for (int i = 0; i < near.Count; i++)
            {
                var e = near[i];
                if (e.Closed) continue;
                if (e.Voxel) VoxelHit(e, from, to, hits);
                else GridHit(e, from, to, hits);
            }
            near.Clear();
            if (hits.Count > 1)
            {
                Vector3D f = from;
                hits.Sort((a, b) => Vector3D.DistanceSquared(a.Position, f).CompareTo(Vector3D.DistanceSquared(b.Position, f)));
            }
        }

        // The nearest block face the segment enters (grid-local slab test), one hit per grid as physics reports it
        private void GridHit(SceneEntry e, Vector3D from, Vector3D to, List<RayHit> hits)
        {
            Vector3D a = Vector3D.Transform(from, e.Inv), b = Vector3D.Transform(to, e.Inv);
            var lb = new BoundingBoxD(Vector3D.Min(a, b), Vector3D.Max(a, b));
            e.Blocks.OverlapAllBoundingBox(ref lb, blocks);
            double best = double.MaxValue;
            Vector3D bestNormal = Vector3D.Zero;
            Vector3D d = b - a;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].Removed) continue;
                double t;
                Vector3D n;
                if (Slab(blocks[i].Box(e.GridSize), ref a, ref d, out t, out n) && t < best) { best = t; bestNormal = n; }
            }
            blocks.Clear();
            if (best > 1) return;
            hits.Add(new RayHit
            {
                Position = Vector3D.Transform(a + d * best, e.World),
                Normal = Vector3D.TransformNormal(bestNormal, e.World),
                EntityId = e.EntityId,
                Kind = HitKind.Grid,
                HasPhysics = e.HasPhysics,
            });
        }

        // Entry parameter t in [0, 1] of segment a + d t into box, and the face's outward normal (starting inside: t = 0, normal -d)
        private static bool Slab(BoundingBoxD box, ref Vector3D a, ref Vector3D d, out double t, out Vector3D normal)
        {
            double t0 = 0, t1 = 1;
            int axis = -1;
            double sign = 0;
            for (int k = 0; k < 3; k++)
            {
                double o = k == 0 ? a.X : k == 1 ? a.Y : a.Z, v = k == 0 ? d.X : k == 1 ? d.Y : d.Z;
                double lo = k == 0 ? box.Min.X : k == 1 ? box.Min.Y : box.Min.Z, hi = k == 0 ? box.Max.X : k == 1 ? box.Max.Y : box.Max.Z;
                if (Math.Abs(v) < 1e-12)
                {
                    if (o < lo || o > hi) { t = 0; normal = Vector3D.Zero; return false; }
                    continue;
                }
                double ta = (lo - o) / v, tb = (hi - o) / v;
                double s = -1;
                if (ta > tb) { double x = ta; ta = tb; tb = x; s = 1; }
                if (ta > t0) { t0 = ta; axis = k; sign = s; }
                if (tb < t1) t1 = tb;
                if (t0 > t1) { t = 0; normal = Vector3D.Zero; return false; }
            }
            t = t0;
            if (axis < 0) { double len = d.Length(); normal = len > 0 ? -d / len : Vector3D.Zero; }
            else normal = new Vector3D(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0);
            return true;
        }

        // Voxel walk (Amanatides-Woo) through the storage: the first rock face entered, and from inside rock the face it leaves by
        private static void VoxelHit(SceneEntry e, Vector3D from, Vector3D to, List<RayHit> hits)
        {
            var v = e.Voxels as DenseVoxelStorage;
            if (v == null || !v.Alive) return;
            Vector3D a = from - v.Origin, d = to - from;
            double len = d.Length();
            if (len < 1e-9) return;
            Vector3D dir = d / len;
            int x = (int)Math.Floor(a.X), y = (int)Math.Floor(a.Y), z = (int)Math.Floor(a.Z);
            int sx = Math.Sign(dir.X), sy = Math.Sign(dir.Y), sz = Math.Sign(dir.Z);
            double tdx = sx != 0 ? Math.Abs(1 / dir.X) : double.MaxValue, tdy = sy != 0 ? Math.Abs(1 / dir.Y) : double.MaxValue, tdz = sz != 0 ? Math.Abs(1 / dir.Z) : double.MaxValue;
            double tmx = sx > 0 ? (x + 1 - a.X) * tdx : sx < 0 ? (a.X - x) * tdx : double.MaxValue;
            double tmy = sy > 0 ? (y + 1 - a.Y) * tdy : sy < 0 ? (a.Y - y) * tdy : double.MaxValue;
            double tmz = sz > 0 ? (z + 1 - a.Z) * tdz : sz < 0 ? (a.Z - z) * tdz : double.MaxValue;
            bool inside = v[x, y, z] > 127;
            double t = 0;
            Vector3D n = Vector3D.Zero;
            int guard = 0, limit = v.Size.X + v.Size.Y + v.Size.Z + (int)len * 3 + 8;
            while (t <= len && guard++ < limit)
            {
                if (tmx <= tmy && tmx <= tmz) { t = tmx; x += sx; tmx += tdx; n = new Vector3D(-sx, 0, 0); }
                else if (tmy <= tmz) { t = tmy; y += sy; tmy += tdy; n = new Vector3D(0, -sy, 0); }
                else { t = tmz; z += sz; tmz += tdz; n = new Vector3D(0, 0, -sz); }
                if (t > len) break;
                bool solid = v[x, y, z] > 127;
                if (solid == inside) continue;
                hits.Add(new RayHit
                {
                    Position = from + dir * t,
                    Normal = inside ? -n : n,   // leaving rock: the face points along the ray
                    EntityId = e.EntityId,
                    Kind = HitKind.Asteroid,
                });
                if (!inside) return;
                inside = false;
            }
        }
    }
}
