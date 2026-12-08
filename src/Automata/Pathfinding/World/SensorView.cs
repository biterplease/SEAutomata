#if AUTOMATA_CORE
using Automata.Core.Geometry;
#else
using VRageMath;
#endif

namespace Automata.Core.Pathfinding.World
{
    /// <summary>
    /// A drone's camera or sensor as the planner reads it, captured when the query is made: where it is, which way it
    /// looks and whether it works. Localized sensing: what no sensor or camera sees counts as clear (with a penalty).
    /// </summary>
    public struct SensorView
    {
        public long EntityId;
        public MatrixD World;
        /// <summary>Working (functional, enabled, powered) when captured.</summary>
        public bool Working;
        /// <summary>Its grid's id: a sleeping (turned off to save power) grid's blocks still count when listed.</summary>
        public long GridId;
    }
}
