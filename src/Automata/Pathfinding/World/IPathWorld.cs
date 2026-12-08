using System.Collections.Generic;
#if AUTOMATA_CORE
using Automata.Core.Geometry;
#else
using VRageMath;
#endif
using Automata.Core.Pathfinding.Scene;

namespace Automata.Core.Pathfinding.World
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

        /// <summary>The grid's block at <paramref name="cell"/> (null: none).</summary>
        SceneBlock BlockAt(SceneEntry grid, Vector3I cell);

        /// <summary>
        /// The scene entry of a grid or asteroid by entity id (added to the scene if it wasn't), null when it doesn't
        /// exist or isn't an obstacle kind (planet, character, ...).
        /// </summary>
        SceneEntry EntryOf(long entityId);

        /// <summary>The owner of a block and that player's faction (0: none / unknown).</summary>
        void OwnerOf(long blockId, out long player, out long faction);

        /// <summary>Worker threads are available (the game's parallel tasks); false: searches run inline.</summary>
        bool CanRunParallel { get; }

        /// <summary>Runs <paramref name="work"/> on a worker thread, then <paramref name="done"/> on the main thread.</summary>
        void RunParallel(System.Action work, System.Action done);
    }
}
