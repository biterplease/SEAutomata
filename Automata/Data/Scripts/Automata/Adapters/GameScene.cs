using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using Automata.Core.Pathfinding.Scene;
using Definitions = Sandbox.Definitions;

namespace Automata.Adapters
{
    /// <summary>
    /// The core pathfinder's live scene over the game (server, main thread; one per session). Same lifecycle as the mod's
    /// former LocalScene: a broad-phase tree of obstacle boxes filled lazily by area lookups (one pruning-structure query
    /// per area, reused for REFRESH_TICKS), per-grid block trees built the first time a query reaches the grid (in steps
    /// for the searches) and kept up to date by the grid's block events, entries unused for STALE_TICKS dropped.
    ///
    /// What the game had live and the core reads as data: each block's <see cref="SceneBlock"/> (made once, kept as the
    /// tree's user data), its flags refreshed where they can change: being built / ground (integrity events), doors open
    /// or not (polled with the grid's matrices, once per frame the grid is queried).
    /// </summary>
    public sealed class GameScene : ILiveScene
    {
        private const int REFRESH_TICKS = 30;
        private const int STALE_TICKS = 30 * 60 * 60;
        private const int PRUNE_EVERY = 300;
        private const double MIN_AREA_RADIUS = 60;
        private const double MOVING_SPEED = 0.05;

        /// <summary>Per entry: what the game side keeps (events, proxies, the build in progress).</summary>
        private sealed class Live
        {
            public MyEntity Entity;
            public IMyCubeGrid Grid;
            public SceneEntry Entry;
            public int Proxy = -1;
            public int UsedFrame;
            public int MovedFrame = -1;
            public Dictionary<IMySlimBlock, Indexed> Blocks;
            public int IndexedCount = -1;
            public bool Dirty = true;
            public Action<IMySlimBlock> OnAdded, OnRemoved, OnIntegrity;
            public Action<IMyCubeGrid, IMyCubeGrid> OnSplit;
            public List<IMySlimBlock> Pending;
            public int PendingIndex;
            public HashSet<IMySlimBlock> PendingRemoved;
            // Blocks whose flags are read again (doors; blocks not fully built)
            public readonly List<SceneBlock> Watched = new List<SceneBlock>();
            public int WatchedFrame = int.MinValue;
        }

        private struct Indexed
        {
            public int Proxy;
            public SceneBlock Block;
        }

        private struct Area
        {
            public BoundingSphereD Sphere;
            public int Frame;
        }

        private readonly MyDynamicAABBTreeD tree = new MyDynamicAABBTreeD(new Vector3D(2.0), 1.0);
        private readonly Dictionary<long, Live> entries = new Dictionary<long, Live>();
        private readonly List<Area> areas = new List<Area>();
        private readonly List<MyEntity> found = new List<MyEntity>();
        private readonly List<long> removeBuffer = new List<long>();
        private readonly List<Live> moving = new List<Live>();
        private readonly List<Live> overlapBuffer = new List<Live>();
        private readonly Dictionary<VRage.Game.MyDefinitionId, long> defKeys = new Dictionary<VRage.Game.MyDefinitionId, long>(VRage.Game.MyDefinitionId.Comparer);
        private readonly Dictionary<VRage.Game.MyDefinitionId, bool> fullCubeDefs = new Dictionary<VRage.Game.MyDefinitionId, bool>(VRage.Game.MyDefinitionId.Comparer);
        private readonly System.Diagnostics.Stopwatch buildWatch = new System.Diagnostics.Stopwatch();
        private int pruneCounter, frame;
        private long nextDefKey = 1, nextStamp = 1;

        public int Lookups { get; private set; }
        public int TreesBuilt { get; private set; }
        public int BlocksIndexed { get; private set; }
        public double BuildMs { get; private set; }
        public int RemovalVersion { get; private set; }

        /// <summary>A voxel map that isn't (part of) a planet.</summary>
        public static bool IsAsteroid(IMyEntity e)
        {
            var v = e as MyVoxelBase;
            return v != null && !(v is MyPlanet) && !(v.RootVoxel is MyPlanet);
        }

        #region Broad phase
        public void Ensure(BoundingSphereD sphere, int now)
        {
            frame = now;
            for (int i = areas.Count - 1; i >= 0; i--)
            {
                var a = areas[i];
                if (now - a.Frame > REFRESH_TICKS) { areas.RemoveAt(i); continue; }
                if (Vector3D.Distance(a.Sphere.Center, sphere.Center) + sphere.Radius <= a.Sphere.Radius) return;
            }
            if (sphere.Radius < MIN_AREA_RADIUS) sphere.Radius = MIN_AREA_RADIUS;
            found.Clear();
            MyGamePruningStructure.Instance.GetTopMostEntities(ref sphere, found, MyEntityQueryType.Both);
            Lookups++;
            for (int i = 0; i < found.Count; i++)
            {
                var e = found[i];
                if (e == null || e.MarkedForClose || e.Closed) continue;
                var grid = e as IMyCubeGrid;
                if (grid != null) { if (grid.Physics == null) continue; }   // projections, ghosts
                else if (!IsAsteroid(e)) continue;                        // planets: terrain checks
                Live l = Track(e, grid);
                BoundingBoxD box = BroadBox(e);
                tree.MoveProxy(l.Proxy, ref box, Vector3D.Zero);
                l.UsedFrame = now;
                l.MovedFrame = now;
                if (IsMoving(e) && !moving.Contains(l)) moving.Add(l);
            }
            found.Clear();
            areas.Add(new Area { Sphere = sphere, Frame = now });
        }

        // The entry of a grid or asteroid, added (with its proxy) if new
        private Live Track(MyEntity e, IMyCubeGrid grid)
        {
            Live l;
            if (entries.TryGetValue(e.EntityId, out l)) return l;
            var entry = new SceneEntry { EntityId = e.EntityId, Handle = e, Name = e.DisplayName, BlocksStamp = nextStamp++ };
            if (grid == null)
            {
                var v = (MyVoxelBase)e;
                entry.Voxels = new GameVoxelStorage(v);
                entry.StorageName = v.StorageName;
            }
            l = new Live { Entity = e, Grid = grid, Entry = entry };
            BoundingBoxD box = BroadBox(e);
            entry.Box = e.PositionComp.WorldAABB;
            l.Proxy = tree.AddProxy(ref box, l, 0u, true);
            entries[e.EntityId] = l;
            if (grid != null) ReadGrid(l);
            return l;
        }

        /// <summary>The entry of a grid or asteroid by id (looked up and added if it wasn't), null if it is no obstacle kind.</summary>
        public SceneEntry EntryOf(long entityId)
        {
            Live l;
            if (entries.TryGetValue(entityId, out l)) return l.Entry;
            IMyEntity ie;
            if (MyAPIGateway.Entities == null || !MyAPIGateway.Entities.TryGetEntityById(entityId, out ie)) return null;
            var e = ie as MyEntity;
            if (e == null || e.MarkedForClose || e.Closed) return null;
            var grid = e as IMyCubeGrid;
            if (grid == null && !IsAsteroid(e)) return null;
            l = Track(e, grid);
            l.UsedFrame = frame;
            return l.Entry;
        }

        private static bool IsMoving(MyEntity e)
        {
            var p = e.Physics;
            return p != null && (p.LinearVelocity.LengthSquared() > MOVING_SPEED * MOVING_SPEED
                                 || p.AngularVelocity.LengthSquared() > MOVING_SPEED * MOVING_SPEED);
        }

        // The world box, grown by the distance the entity covers until its area is looked up again
        private static BoundingBoxD BroadBox(MyEntity e)
        {
            BoundingBoxD box = e.PositionComp.WorldAABB;
            var p = e.Physics;
            if (p != null)
            {
                double speed = p.LinearVelocity.Length() + p.AngularVelocity.Length() * box.HalfExtents.Length();
                if (speed > MOVING_SPEED) box.Inflate(speed * REFRESH_TICKS / 60.0);
            }
            return box;
        }

        private void UpdateMoving(int now)
        {
            for (int i = moving.Count - 1; i >= 0; i--)
            {
                var l = moving[i];
                Live cur;
                if (l.Proxy < 0 || l.Entity.MarkedForClose || l.Entity.Closed || !entries.TryGetValue(l.Entity.EntityId, out cur) || cur != l)
                {
                    moving.RemoveAt(i);
                    continue;
                }
                if (l.MovedFrame == now) continue;
                l.MovedFrame = now;
                BoundingBoxD box = BroadBox(l.Entity);
                tree.MoveProxy(l.Proxy, ref box, Vector3D.Zero);
                if (!IsMoving(l.Entity)) moving.RemoveAt(i);
            }
        }

        public void Overlapping(ref BoundingBoxD box, List<SceneEntry> result, int now)
        {
            frame = now;
            result.Clear();
            if (moving.Count > 0) UpdateMoving(now);
            tree.OverlapAllBoundingBox(ref box, overlapBuffer, 0u, true);
            for (int i = 0; i < overlapBuffer.Count; i++)
            {
                var l = overlapBuffer[i];
                if (l.Entity.MarkedForClose || l.Entity.Closed) { l.Entry.Closed = true; continue; }
                if (l.Grid != null && l.Grid.Physics == null) continue;
                l.UsedFrame = now;
                var e = l.Entry;
                if (l.Grid != null && (e.MatrixFrame != now || !e.Static))
                {
                    // Static grids once per frame (the checks call this thousands of times per plan), moving ones every time
                    e.MatrixFrame = now;
                    ReadGrid(l);
                }
                if (l.Watched.Count > 0 && l.WatchedFrame != now) RefreshWatched(l, now);
                result.Add(e);
            }
            overlapBuffer.Clear();
        }

        // The grid's matrices, box, size, static flag, velocity, as they are now
        private static void ReadGrid(Live l)
        {
            var e = l.Entry;
            var g = l.Grid;
            e.Inv = g.WorldMatrixNormalizedInv;
            e.World = g.WorldMatrix;
            e.GridSize = g.GridSize;
            e.Static = g.IsStatic;
            e.Min = g.Min;
            e.Max = g.Max;
            e.HasPhysics = g.Physics != null;
            e.LinearVelocity = g.Physics != null ? (Vector3D)g.Physics.LinearVelocity : Vector3D.Zero;
            e.Box = g.WorldAABB;
            e.Name = g.DisplayName;
        }

        public void Refresh(SceneEntry e)
        {
            Live l;
            if (!entries.TryGetValue(e.EntityId, out l) || l.Entry != e) return;
            if (l.Entity.MarkedForClose || l.Entity.Closed) { e.Closed = true; return; }
            if (l.Grid != null) { e.MatrixFrame = frame; ReadGrid(l); }
            else e.Box = l.Entity.PositionComp.WorldAABB;
            if (l.Watched.Count > 0) RefreshWatched(l, frame);
        }
        #endregion

        #region Block trees
        public MyDynamicAABBTreeD BlocksOf(SceneEntry entry)
        {
            Live l;
            if (entry.Voxel || !entries.TryGetValue(entry.EntityId, out l) || l.Grid == null) return null;
            Hook(l);
            if (l.Pending == null)
            {
                if (UpToDate(l)) return entry.Blocks;
                StartBuild(l);
            }
            buildWatch.Restart();
            var list = l.Pending;
            while (l.PendingIndex < list.Count) AddPending(l, list[l.PendingIndex++]);
            FinishBuild(l);
            BuildMs += buildWatch.Elapsed.TotalMilliseconds;
            return entry.Blocks;
        }

        public bool BuildStep(SceneEntry entry, double budgetMs, System.Diagnostics.Stopwatch clock)
        {
            Live l;
            if (entry.Voxel || !entries.TryGetValue(entry.EntityId, out l) || l.Grid == null) return true;
            Hook(l);
            if (l.Pending == null)
            {
                if (UpToDate(l)) return true;
                StartBuild(l);
            }
            double t0 = clock.Elapsed.TotalMilliseconds;
            var list = l.Pending;
            while (l.PendingIndex < list.Count)
            {
                AddPending(l, list[l.PendingIndex++]);
                if ((l.PendingIndex & 63) == 0 && clock.Elapsed.TotalMilliseconds - t0 > budgetMs) { BuildMs += clock.Elapsed.TotalMilliseconds - t0; return false; }
            }
            FinishBuild(l);
            BuildMs += clock.Elapsed.TotalMilliseconds - t0;
            return true;
        }

        private static bool UpToDate(Live l)
        {
            var mg = l.Grid as MyCubeGrid;
            int count = mg != null ? mg.BlocksCount : -1;
            return !l.Dirty && (count < 0 || count == l.IndexedCount);
        }

        /// <summary>The scene block of a slim block of the grid (made if the grid's tree doesn't have it yet).</summary>
        public SceneBlock BlockOf(SceneEntry entry, IMySlimBlock slim)
        {
            Live l;
            Indexed ix;
            if (entries.TryGetValue(entry.EntityId, out l) && l.Blocks != null && l.Blocks.TryGetValue(slim, out ix)) return ix.Block;
            return MakeBlock(entry, slim);
        }

        private void Hook(Live l)
        {
            if (l.Blocks != null) return;
            l.Entry.Blocks = new MyDynamicAABBTreeD(new Vector3D(0.1), 1.0);
            l.Blocks = new Dictionary<IMySlimBlock, Indexed>();
            var live = l;
            l.OnAdded = b =>
            {
                if (live.Pending != null) { AddBlock(live, b); live.Entry.Version++; }
                else if (!live.Dirty) { AddBlock(live, b); SyncCount(live); live.Entry.Version++; }
                live.Entry.BlocksStamp = nextStamp++;
            };
            l.OnRemoved = b =>
            {
                RemovalVersion++;
                if (live.Pending != null)
                {
                    RemoveBlock(live, b);
                    if (live.PendingRemoved == null) live.PendingRemoved = new HashSet<IMySlimBlock>();
                    live.PendingRemoved.Add(b);
                    live.Entry.Version++;
                }
                else if (!live.Dirty) { RemoveBlock(live, b); SyncCount(live); live.Entry.Version++; }
                live.Entry.BlocksStamp = nextStamp++;
            };
            l.OnIntegrity = b =>
            {
                // Welded up / ground down: Unfinished follows (watched while not fully built)
                Indexed ix;
                if (live.Blocks == null || b == null || !live.Blocks.TryGetValue(b, out ix)) return;
                bool unfinished = b.BuildLevelRatio < 1f;
                if (unfinished == ix.Block.Has(SceneBlockFlags.Unfinished)) return;
                SetFlag(ix.Block, SceneBlockFlags.Unfinished, unfinished);
                if (unfinished) { if (!live.Watched.Contains(ix.Block)) live.Watched.Add(ix.Block); }
                else if (!ix.Block.Has(SceneBlockFlags.Door)) live.Watched.Remove(ix.Block);
            };
            l.OnSplit = (g1, g2) =>
            {
                RemovalVersion++;
                live.Dirty = true;
                live.Pending = null;
                live.PendingRemoved = null;
                live.Entry.Version++;
                live.Entry.BlocksStamp = nextStamp++;
            };
            l.Grid.OnBlockAdded += l.OnAdded;
            l.Grid.OnBlockRemoved += l.OnRemoved;
            l.Grid.OnBlockIntegrityChanged += l.OnIntegrity;
            l.Grid.OnGridSplit += l.OnSplit;
        }

        // A rebuild: a new tree (a search on another thread may still read the old one: never cleared under it)
        private static void StartBuild(Live l)
        {
            l.Dirty = true;
            l.Entry.Blocks = new MyDynamicAABBTreeD(new Vector3D(0.1), 1.0);
            foreach (var kv in l.Blocks) kv.Value.Block.Removed = true;
            l.Blocks = new Dictionary<IMySlimBlock, Indexed>();
            l.Watched.Clear();
            l.Pending = new List<IMySlimBlock>();
            l.Grid.GetBlocks(l.Pending);
            l.PendingIndex = 0;
            l.PendingRemoved = null;
            l.Entry.Version++;
        }

        private void AddPending(Live l, IMySlimBlock b)
        {
            if (l.PendingRemoved == null || !l.PendingRemoved.Contains(b)) AddBlock(l, b);
        }

        private void FinishBuild(Live l)
        {
            BlocksIndexed += l.Pending.Count;
            TreesBuilt++;
            l.Pending = null;
            l.PendingRemoved = null;
            SyncCount(l);
            l.Dirty = false;
            l.Entry.Version++;
        }

        private static void SyncCount(Live l)
        {
            var mg = l.Grid as MyCubeGrid;
            if (mg != null) l.IndexedCount = mg.BlocksCount;
        }

        private void AddBlock(Live l, IMySlimBlock b)
        {
            if (b == null || l.Blocks.ContainsKey(b)) return;
            var sb = MakeBlock(l.Entry, b);
            BoundingBoxD box = sb.Box(l.Grid.GridSize);
            l.Blocks[b] = new Indexed { Proxy = l.Entry.Blocks.AddProxy(ref box, sb, 0u, true), Block = sb };
            if (sb.Has(SceneBlockFlags.Door) || sb.Has(SceneBlockFlags.Unfinished)) l.Watched.Add(sb);
        }

        private static void RemoveBlock(Live l, IMySlimBlock b)
        {
            Indexed ix;
            if (b == null || !l.Blocks.TryGetValue(b, out ix)) return;
            l.Entry.Blocks.RemoveProxy(ix.Proxy);
            l.Blocks.Remove(b);
            ix.Block.Removed = true;
            if (ix.Block.Has(SceneBlockFlags.Door) || ix.Block.Has(SceneBlockFlags.Unfinished)) l.Watched.Remove(ix.Block);
        }

        private SceneBlock MakeBlock(SceneEntry entry, IMySlimBlock b)
        {
            var o = b.Orientation;
            var sb = new SceneBlock
            {
                Min = b.Min,
                Max = b.Max,
                DefinitionKey = DefinitionKey(b.BlockDefinition.Id),
                Forward = (byte)o.Forward,
                Up = (byte)o.Up,
                Grid = entry,
                Handle = b,
                Name = SubtypeName(b),
                DisplayName = b.FatBlock != null ? b.FatBlock.DisplayNameText : null,
            };
            var flags = SceneBlockFlags.None;
            if (b.FatBlock != null) flags |= SceneBlockFlags.Functional;
            if (b.BuildLevelRatio < 1f) flags |= SceneBlockFlags.Unfinished;
            if (b.Min == b.Max && b.FatBlock == null && FullCube(b)) flags |= SceneBlockFlags.FullCube;
            var door = b.FatBlock as IMyDoor;
            if (door != null)
            {
                flags |= SceneBlockFlags.Door;
                if (door.Status == Sandbox.ModAPI.Ingame.DoorStatus.Open) flags |= SceneBlockFlags.DoorOpen;
            }
            sb.Flags = flags;
            return sb;
        }

        // A block's subtype for the logs; blocks with none (the vanilla hangar door): its type
        private static string SubtypeName(IMySlimBlock b)
        {
            var id = b.BlockDefinition.Id;
            return !string.IsNullOrEmpty(id.SubtypeName) ? id.SubtypeName : id.TypeId.ToString().Replace("MyObjectBuilder_", "");
        }

        // Doors (open or not) and blocks being built, read again: once per frame the grid is queried
        private static void RefreshWatched(Live l, int now)
        {
            l.WatchedFrame = now;
            for (int i = 0; i < l.Watched.Count; i++)
            {
                var sb = l.Watched[i];
                var slim = sb.Handle as IMySlimBlock;
                if (slim == null) continue;
                SetFlag(sb, SceneBlockFlags.Unfinished, slim.BuildLevelRatio < 1f);
                var door = slim.FatBlock as IMyDoor;
                if (door != null) SetFlag(sb, SceneBlockFlags.DoorOpen, door.Status == Sandbox.ModAPI.Ingame.DoorStatus.Open);
            }
        }

        private static void SetFlag(SceneBlock b, SceneBlockFlags f, bool on)
        {
            b.Flags = on ? (b.Flags | f) : (b.Flags & ~f);
        }

        // Definition ids as small numbers (the shape cache's key)
        private long DefinitionKey(VRage.Game.MyDefinitionId id)
        {
            long k;
            if (!defKeys.TryGetValue(id, out k)) { k = nextDefKey++; defKeys[id] = k; }
            return k;
        }

        // A full armor cube (its collision merges with its neighbours': rays can't see its faces inside a wall)
        private bool FullCube(IMySlimBlock slim)
        {
            bool full;
            var id = slim.BlockDefinition.Id;
            if (fullCubeDefs.TryGetValue(id, out full)) return full;
            var def = slim.BlockDefinition as Definitions.MyCubeBlockDefinition;
            full = def != null && def.CubeDefinition != null && def.CubeDefinition.CubeTopology == VRage.Game.MyCubeTopology.Box;
            fullCubeDefs[id] = full;
            return full;
        }
        #endregion

        #region Upkeep
        public void Update(int now)
        {
            frame = now;
            if (++pruneCounter < PRUNE_EVERY) return;
            pruneCounter = 0;
            removeBuffer.Clear();
            foreach (var kv in entries)
            {
                var l = kv.Value;
                if (l.Entity.MarkedForClose || l.Entity.Closed) { removeBuffer.Add(kv.Key); RemovalVersion++; }
                else if (now - l.UsedFrame > STALE_TICKS) removeBuffer.Add(kv.Key);
            }
            for (int i = 0; i < removeBuffer.Count; i++) Remove(removeBuffer[i]);
            removeBuffer.Clear();
        }

        private void Remove(long id)
        {
            Live l;
            if (!entries.TryGetValue(id, out l)) return;
            if (l.Proxy >= 0) tree.RemoveProxy(l.Proxy);
            Unhook(l);
            l.Entry.Closed = true;
            entries.Remove(id);
        }

        private static void Unhook(Live l)
        {
            if (l.Grid != null && l.OnAdded != null)
            {
                l.Grid.OnBlockAdded -= l.OnAdded;
                l.Grid.OnBlockRemoved -= l.OnRemoved;
                l.Grid.OnBlockIntegrityChanged -= l.OnIntegrity;
                l.Grid.OnGridSplit -= l.OnSplit;
            }
            l.OnAdded = l.OnRemoved = l.OnIntegrity = null;
            l.OnSplit = null;
            l.Entry.Blocks = null;   // (not cleared: a search on another thread may still read it)
            l.Blocks = null;
            l.Watched.Clear();
        }

        public void Clear()
        {
            foreach (var kv in entries) { Unhook(kv.Value); kv.Value.Entry.Closed = true; }
            entries.Clear();
            moving.Clear();
            tree.Clear();
            areas.Clear();
        }
        #endregion
    }
}
