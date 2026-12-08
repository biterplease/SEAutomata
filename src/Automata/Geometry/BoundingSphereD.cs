namespace Automata.Core.Geometry
{
    /// <summary>Sphere, mirrors the members of VRageMath.BoundingSphereD the mod uses.</summary>
    public struct BoundingSphereD
    {
        public Vector3D Center;
        public double Radius;

        public BoundingSphereD(Vector3D center, double radius) { Center = center; Radius = radius; }

        public static BoundingSphereD CreateFromBoundingBox(BoundingBoxD box)
        {
            return new BoundingSphereD(box.Center, box.HalfExtents.Length());
        }

        public ContainmentType Contains(Vector3D point)
        {
            return Vector3D.DistanceSquared(point, Center) <= Radius * Radius ? ContainmentType.Contains : ContainmentType.Disjoint;
        }

        public bool Intersects(BoundingSphereD other)
        {
            double r = Radius + other.Radius;
            return Vector3D.DistanceSquared(Center, other.Center) <= r * r;
        }
    }
}
