using System;
using System.Collections.Generic;
using Automata.Core.Collections;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding.Scene;

namespace Automata.Simulation
{
    /// <summary>
    /// Builds a <see cref="SimulatedScene"/> from code: grids of blocks and asteroids, all data, no game. Ids are given
    /// out in order, so the same calls give the same scene (benchmarks compare runs).
    /// <code>
    /// var scene = new SceneBuilder()
    ///     .Grid(MatrixD.CreateWorld(new Vector3D(0, 0, -50)), isStatic: true).Fill(new Vector3I(-5, -5, 0), new Vector3I(5, 5, 0)).Done()
    ///     .Asteroid(new Vector3D(200, 0, 0), 60, roughness: 0.2, seed: 7)
    ///     .Build();
    /// </code>
    /// </summary>
    public sealed class SceneBuilder
    {
        public const double LargeGrid = 2.5, SmallGrid = 0.5;

        private readonly SimulatedScene scene = new SimulatedScene();
        private long nextId = 1000;
        private bool built;

        public GridBuilder Grid(MatrixD world, double gridSize = LargeGrid, bool isStatic = true, string name = null)
        {
            Check();
            var e = new SceneEntry
            {
                EntityId = nextId++,
                World = world,
                Inv = MatrixD.Invert(world),
                GridSize = gridSize,
                Static = isStatic,
                Blocks = new MyDynamicAABBTreeD(new Vector3D(0.1), 1.0),
                Name = name,
            };
            return new GridBuilder(this, e);
        }

        public SceneBuilder Asteroid(Vector3D center, double radius, double roughness = 0, int seed = 0, string name = null)
        {
            return Asteroid(DenseVoxelStorage.Sphere(center, radius, roughness, seed), name);
        }

        public SceneBuilder Asteroid(DenseVoxelStorage voxels, string name = null)
        {
            Check();
            var e = new SceneEntry
            {
                EntityId = nextId++,
                Voxels = voxels,
                Box = new BoundingBoxD(voxels.Origin, voxels.Origin + (Vector3D)voxels.Size),
                Name = name,
            };
            scene.Add(e);
            return this;
        }

        public SimulatedScene Build()
        {
            Check();
            built = true;
            return scene;
        }

        private void Check()
        {
            if (built) throw new InvalidOperationException("the scene was built already");
        }

        /// <summary>Adds blocks to one grid; <see cref="Done"/> adds the grid to the scene.</summary>
        public sealed class GridBuilder
        {
            private readonly SceneBuilder owner;
            private readonly SceneEntry entry;
            private BoundingBoxD local = BoundingBoxD.CreateInvalid();
            private readonly HashSet<Vector3I> used = new HashSet<Vector3I>();
            private Vector3I cellMin = Vector3I.MaxValue, cellMax = Vector3I.MinValue;

            internal GridBuilder(SceneBuilder owner, SceneEntry entry)
            {
                this.owner = owner;
                this.entry = entry;
            }

            /// <summary>One block over cells min..max (inclusive). Overlapping another block is an error.</summary>
            public GridBuilder Block(Vector3I min, Vector3I max, SceneBlockFlags flags = SceneBlockFlags.None, string name = null, long definitionKey = 0)
            {
                Vector3I lo = Vector3I.Min(min, max), hi = Vector3I.Max(min, max);
                for (int z = lo.Z; z <= hi.Z; z++)
                    for (int y = lo.Y; y <= hi.Y; y++)
                        for (int x = lo.X; x <= hi.X; x++)
                            if (!used.Add(new Vector3I(x, y, z))) throw new ArgumentException("cell " + new Vector3I(x, y, z) + " has a block already");
                var b = new SceneBlock { Min = lo, Max = hi, Flags = flags, Name = name, DefinitionKey = definitionKey, Grid = entry };
                if (lo == hi && flags == SceneBlockFlags.None) b.Flags |= SceneBlockFlags.FullCube;
                BoundingBoxD box = b.Box(entry.GridSize);
                entry.Blocks.AddProxy(ref box, b, 0u);
                local.Include(box);
                cellMin = Vector3I.Min(cellMin, lo);
                cellMax = Vector3I.Max(cellMax, hi);
                return this;
            }

            /// <summary>One armour cube per cell of min..max: a solid slab, wall or box.</summary>
            public GridBuilder Fill(Vector3I min, Vector3I max)
            {
                Vector3I lo = Vector3I.Min(min, max), hi = Vector3I.Max(min, max);
                for (int z = lo.Z; z <= hi.Z; z++)
                    for (int y = lo.Y; y <= hi.Y; y++)
                        for (int x = lo.X; x <= hi.X; x++)
                            Block(new Vector3I(x, y, z), new Vector3I(x, y, z));
                return this;
            }

            /// <summary>The shell of min..max (one cell thick), open where <paramref name="openFaces"/> says (bit per face: -X +X -Y +Y -Z +Z).</summary>
            public GridBuilder Hollow(Vector3I min, Vector3I max, int openFaces = 0)
            {
                Vector3I lo = Vector3I.Min(min, max), hi = Vector3I.Max(min, max);
                for (int z = lo.Z; z <= hi.Z; z++)
                    for (int y = lo.Y; y <= hi.Y; y++)
                        for (int x = lo.X; x <= hi.X; x++)
                        {
                            int face = x == lo.X ? 0 : x == hi.X ? 1 : y == lo.Y ? 2 : y == hi.Y ? 3 : z == lo.Z ? 4 : z == hi.Z ? 5 : -1;
                            if (face < 0) continue;   // inside
                            bool open = (x == lo.X && (openFaces & 1) != 0) || (x == hi.X && (openFaces & 2) != 0)
                                || (y == lo.Y && (openFaces & 4) != 0) || (y == hi.Y && (openFaces & 8) != 0)
                                || (z == lo.Z && (openFaces & 16) != 0) || (z == hi.Z && (openFaces & 32) != 0);
                            if (!open) Block(new Vector3I(x, y, z), new Vector3I(x, y, z));
                        }
                return this;
            }

            public SceneBuilder Done()
            {
                if (local.Min.X > local.Max.X) throw new InvalidOperationException("a grid needs at least one block");
                entry.Box = local.TransformFast(entry.World);
                entry.Version = 1;
                entry.BlocksStamp = 1;
                entry.Min = cellMin;
                entry.Max = cellMax;
                owner.scene.Add(entry);
                return owner;
            }
        }
    }
}
