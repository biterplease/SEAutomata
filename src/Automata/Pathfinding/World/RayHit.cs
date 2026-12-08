#if AUTOMATA_CORE
using Automata.Core.Geometry;
#else
using VRageMath;
#endif

namespace Automata.Core.Pathfinding.World
{
    /// <summary>What a physics ray hit (the kind decides whether it is an obstacle).</summary>
    public enum HitKind : byte
    {
        Other = 0,
        Grid,
        /// <summary>An asteroid (a voxel map that isn't part of a planet).</summary>
        Asteroid,
        /// <summary>Planet terrain: the terrain checks handle it, not the obstacle checks.</summary>
        Planet,
        Character,
        FloatingObject,
    }

    /// <summary>One hit of a physics ray, nearest first in a cast's list.</summary>
    public struct RayHit
    {
        public Vector3D Position;
        public Vector3D Normal;
        /// <summary>The top-most entity hit (the grid, not a subpart).</summary>
        public long EntityId;
        public HitKind Kind;
        /// <summary>Grids: whether the grid has physics (projections don't).</summary>
        public bool HasPhysics;
    }
}
