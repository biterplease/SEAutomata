#if AUTOMATA_CORE
using Automata.Core.Geometry;
#else
using VRageMath;
#endif

namespace Automata.Core.Pathfinding.Scene
{
    /// <summary>
    /// An asteroid's voxels as the pathfinder reads them: content 0..255 per voxel (more than 127: rock), 1 m voxels at
    /// LOD 0, axis-aligned (asteroids aren't rotated). Storage voxel j covers [j, j + 1) m from <see cref="Origin"/>.
    /// The game adapter wraps the voxel map's storage; the simulator keeps a dense array.
    /// </summary>
    public interface IVoxelStorage
    {
        /// <summary>World position of storage voxel (0, 0, 0)'s corner.</summary>
        Vector3D Origin { get; }
        /// <summary>Storage size in LOD 0 voxels.</summary>
        Vector3I Size { get; }
        /// <summary>False once the asteroid is gone (closed, removed).</summary>
        bool Alive { get; }

        /// <summary>
        /// Reads the content of voxels <paramref name="min"/>..<paramref name="max"/> (inclusive, in <paramref name="lod"/>
        /// voxels) into <paramref name="content"/>, x fastest: index = x + sx * (y + sy * z), sx / sy the range's sizes.
        /// </summary>
        void ReadContent(int lod, Vector3I min, Vector3I max, byte[] content);

        /// <summary>Whether any rock is in <paramref name="box"/> (storage coordinates: metres from <see cref="Origin"/>).</summary>
        ContainmentType Intersect(ref BoundingBoxD box);
    }
}
