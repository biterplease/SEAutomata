using System;
#if AUTOMATA_CORE
using Automata.Core.Geometry;
#else
using VRageMath;
#endif

namespace Automata.Core.Pathfinding.Scene
{
    /// <summary>What the pathfinder may need to know about a block, as flags (cheap checks with &amp;).</summary>
    [Flags]
    public enum SceneBlockFlags : byte
    {
        None = 0,
        /// <summary>Its model is not finished (being built): all its cells are solid.</summary>
        Unfinished = 1,
        /// <summary>A single-cell armour cube: the whole cell, no measuring.</summary>
        FullCube = 2,
        /// <summary>A door, hangar door or gate.</summary>
        Door = 4,
        /// <summary>A door that is fully open: passable where its model is open.</summary>
        DoorOpen = 8,
        /// <summary>Has a functional part (a "fat" block: terminal block, connector, ...).</summary>
        Functional = 16,
    }

    /// <summary>
    /// A block as the pathfinder sees it: its cells (grid coordinates) and what kind of block it is. Pure data: the
    /// game adapter fills one per slim block (and keeps it as the block tree's user data); the simulator makes them
    /// from scenario descriptions. <see cref="Handle"/> is the adapter's own object (the slim block), opaque here.
    /// </summary>
    public sealed class SceneBlock
    {
        /// <summary>First and last cell (inclusive), grid coordinates.</summary>
        public Vector3I Min, Max;
        /// <summary>
        /// Identifies the block's model for the shape cache (definition id hash): blocks with the same key, orientation
        /// and cell offset have the same shape.
        /// </summary>
        public long DefinitionKey;
        /// <summary>Base6Directions of its forward and up (0..5 each): part of the shape cache key.</summary>
        public byte Forward, Up;
        public SceneBlockFlags Flags;
        /// <summary>The grid it is on.</summary>
        public SceneEntry Grid;
        /// <summary>Removed from its grid (destroyed, ground away, moved to another grid by a split).</summary>
        public bool Removed;
        /// <summary>The game adapter's object for this block (null in the simulator).</summary>
        public object Handle;
        /// <summary>For logs: the block's subtype (its type when it has none).</summary>
        public string Name;
        /// <summary>A functional block's own (terminal) name; null for others.</summary>
        public string DisplayName;

        public bool Has(SceneBlockFlags f) { return (Flags & f) != 0; }

        /// <summary>The block's box in grid coordinates (all its cells), metres.</summary>
        public BoundingBoxD Box(double gridSize)
        {
            double h = gridSize * 0.5;
            return new BoundingBoxD((Vector3D)Min * gridSize - h, (Vector3D)Max * gridSize + h);
        }

        public override string ToString() { return Name ?? ("block " + Min + ".." + Max); }
    }
}
