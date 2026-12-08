using System.Collections.Generic;
using Automata.Geometry;
using Automata.Pathfinding.Scene;

namespace Automata.Pathfinding.World
{
    /// <summary>
    /// Everything the pathfinder asks the game besides the scene: physics rays, gravity, planets, the frame counter,
    /// blocks under a hit point. The mod implements it over MyAPIGateway; the simulator over its scene (rays against
    /// block boxes and voxels, gravity and planets as configured). A search on a worker thread doesn't call it (no rays
    /// off the main thread, as before).
    /// </summary>
    public interface IPathWorld
    {
        /// <summary>GameplayFrameCounter: 60 per second.</summary>
        int Frame { get; }
        /// <summary>The server (or single player): planning runs only there.</summary>
        bool IsServer { get; }

        /// <summary>All hits along from..to, nearest first (<paramref name="hits"/> is cleared first).</summary>
        void CastRay(Vector3D from, Vector3D to, List<RayHit> hits);

        /// <summary>Natural gravity at <paramref name="p"/> (zero in space).</summary>
        Vector3D NaturalGravity(Vector3D p);

        /// <summary>The planet whose gravity or terrain is closest to <paramref name="p"/>, null in space.</summary>
        IPlanet ClosestPlanet(Vector3D p);

        /// <summary>The block of grid <paramref name="gridId"/> whose cells hold world point <paramref name="p"/> (null: none, or not a grid).</summary>
        SceneBlock BlockAt(long gridId, Vector3D p);

        /// <summary>Whether entity <paramref name="entityId"/> still exists (not closed).</summary>
        bool Exists(long entityId);
    }
}
