using Automata.Geometry;

namespace Automata.Pathfinding.World
{
    /// <summary>A planet as the terrain checks and the lanes read it.</summary>
    public interface IPlanet
    {
        long EntityId { get; }
        string Name { get; }
        Vector3D Center { get; }
        double MinimumRadius { get; }
        double AtmosphereRadius { get; }
        bool HasAtmosphere { get; }
        Vector3D GetClosestSurfacePointGlobal(Vector3D p);
        float GetAirDensity(Vector3D p);
    }
}
