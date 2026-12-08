using System;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding.Scene;

namespace Automata.Simulation
{
    /// <summary>
    /// An asteroid as a dense array of LOD 0 content values (0..255; more than 127 is rock). LOD n reads average
    /// 2^n x 2^n x 2^n blocks of voxels, like the game's coarser levels.
    /// </summary>
    public sealed class DenseVoxelStorage : IVoxelStorage
    {
        private readonly byte[] content;

        public Vector3D Origin { get; }
        public Vector3I Size { get; }
        public bool Alive { get; set; } = true;
        /// <summary>Reads so far (a benchmark counts them).</summary>
        public int Reads { get; private set; }

        public DenseVoxelStorage(Vector3D origin, Vector3I size)
        {
            if (size.X <= 0 || size.Y <= 0 || size.Z <= 0) throw new ArgumentException("size");
            Origin = origin;
            Size = size;
            content = new byte[size.X * size.Y * size.Z];
        }

        public byte this[int x, int y, int z]
        {
            get { return InRange(x, y, z) ? content[Index(x, y, z)] : (byte)0; }
            set { if (InRange(x, y, z)) content[Index(x, y, z)] = value; }
        }

        private int Index(int x, int y, int z) { return x + Size.X * (y + Size.Y * z); }

        private bool InRange(int x, int y, int z)
        {
            return x >= 0 && y >= 0 && z >= 0 && x < Size.X && y < Size.Y && z < Size.Z;
        }

        public void ReadContent(int lod, Vector3I min, Vector3I max, byte[] target)
        {
            Reads++;
            int sx = max.X - min.X + 1, sy = max.Y - min.Y + 1, sz = max.Z - min.Z + 1;
            if (target.Length < sx * sy * sz) throw new ArgumentException("target too small");
            int step = 1 << lod, n = step * step * step;
            int i = 0;
            for (int z = min.Z; z <= max.Z; z++)
                for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++)
                    {
                        if (lod == 0) { target[i++] = this[x, y, z]; continue; }
                        int sum = 0;
                        for (int dz = 0; dz < step; dz++)
                            for (int dy = 0; dy < step; dy++)
                                for (int dx = 0; dx < step; dx++)
                                    sum += this[x * step + dx, y * step + dy, z * step + dz];
                        target[i++] = (byte)(sum / n);
                    }
        }

        public ContainmentType Intersect(ref BoundingBoxD box)
        {
            int x0 = Math.Max(0, (int)Math.Floor(box.Min.X)), y0 = Math.Max(0, (int)Math.Floor(box.Min.Y)), z0 = Math.Max(0, (int)Math.Floor(box.Min.Z));
            int x1 = Math.Min(Size.X - 1, (int)Math.Ceiling(box.Max.X) - 1);
            int y1 = Math.Min(Size.Y - 1, (int)Math.Ceiling(box.Max.Y) - 1);
            int z1 = Math.Min(Size.Z - 1, (int)Math.Ceiling(box.Max.Z) - 1);
            bool inside = box.Min.X >= 0 && box.Min.Y >= 0 && box.Min.Z >= 0
                && box.Max.X <= Size.X && box.Max.Y <= Size.Y && box.Max.Z <= Size.Z;
            bool any = false, all = inside;
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (content[Index(x, y, z)] > 127) any = true; else all = false;
                        if (any && !all) return ContainmentType.Intersects;
                    }
            if (!any) return ContainmentType.Disjoint;
            return all ? ContainmentType.Contains : ContainmentType.Intersects;
        }

        /// <summary>A rough rock ball: solid inside <paramref name="radius"/> (metres), the surface displaced by seeded noise.</summary>
        public static DenseVoxelStorage Sphere(Vector3D center, double radius, double roughness = 0, int seed = 0)
        {
            int n = (int)Math.Ceiling(radius * (1 + roughness) * 2) + 4;
            var origin = center - new Vector3D(n * 0.5);
            var s = new DenseVoxelStorage(origin, new Vector3I(n, n, n));
            var noise = new ValueNoise(seed);
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        var p = origin + new Vector3D(x + 0.5, y + 0.5, z + 0.5) - center;
                        double r = radius;
                        if (roughness > 0)
                        {
                            Vector3D d = Vector3D.Normalize(p);
                            r *= 1 + roughness * (noise.Sample(d * 3) * 2 - 1);
                        }
                        double depth = r - p.Length();   // > 0 inside
                        double c = 127.5 + depth * 255;    // smooth one-voxel surface, like the game's
                        s[x, y, z] = (byte)(c < 0 ? 0 : c > 255 ? 255 : c);
                    }
            return s;
        }
    }

    /// <summary>Deterministic 3D value noise in [0, 1] (trilinear over hashed lattice points).</summary>
    public sealed class ValueNoise
    {
        private readonly int seed;

        public ValueNoise(int seed) { this.seed = seed; }

        public double Sample(Vector3D p)
        {
            int x0 = (int)Math.Floor(p.X), y0 = (int)Math.Floor(p.Y), z0 = (int)Math.Floor(p.Z);
            double fx = Smooth(p.X - x0), fy = Smooth(p.Y - y0), fz = Smooth(p.Z - z0);
            double c000 = Hash(x0, y0, z0), c100 = Hash(x0 + 1, y0, z0), c010 = Hash(x0, y0 + 1, z0), c110 = Hash(x0 + 1, y0 + 1, z0);
            double c001 = Hash(x0, y0, z0 + 1), c101 = Hash(x0 + 1, y0, z0 + 1), c011 = Hash(x0, y0 + 1, z0 + 1), c111 = Hash(x0 + 1, y0 + 1, z0 + 1);
            double x00 = Lerp(c000, c100, fx), x10 = Lerp(c010, c110, fx), x01 = Lerp(c001, c101, fx), x11 = Lerp(c011, c111, fx);
            return Lerp(Lerp(x00, x10, fy), Lerp(x01, x11, fy), fz);
        }

        private static double Smooth(double t) { return t * t * (3 - 2 * t); }
        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        private double Hash(int x, int y, int z)
        {
            unchecked
            {
                uint h = (uint)seed * 0x9E3779B1u ^ (uint)x * 0x85EBCA77u ^ (uint)y * 0xC2B2AE3Du ^ (uint)z * 0x27D4EB2Fu;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
                return (h & 0xFFFFFF) / (double)0xFFFFFF;
            }
        }
    }
}
