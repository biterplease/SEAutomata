using System.IO;

namespace Automata.Core.Pathfinding.World
{
    /// <summary>
    /// The game's mod storage (MyAPIGateway.Utilities in the mod, memory streams in tests). Readers and writers are the
    /// ModAPI-whitelisted System.IO types; the caller disposes them.
    /// </summary>
    public interface IPathStorage
    {
        bool WorldFileExists(string name);
        BinaryReader ReadWorldFile(string name);
        BinaryWriter WriteWorldFile(string name);
        /// <summary>A text file in the mod's local (per machine) storage.</summary>
        TextWriter WriteLocalFile(string name);
    }
}
