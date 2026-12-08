namespace Automata.Core.Geometry
{
    /// <summary>Single precision 3D vector (stored attitudes); conversions to and from <see cref="Vector3D"/>.</summary>
    public struct Vector3
    {
        public float X, Y, Z;

        public static readonly Vector3 Zero = new Vector3(0, 0, 0);

        public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }

        public static implicit operator Vector3D(Vector3 v) { return new Vector3D(v.X, v.Y, v.Z); }
        public static implicit operator Vector3(Vector3D v) { return new Vector3((float)v.X, (float)v.Y, (float)v.Z); }   // implicit both ways, as in VRageMath
        public float LengthSquared() { return X * X + Y * Y + Z * Z; }
        public override string ToString() { return "{X:" + X + " Y:" + Y + " Z:" + Z + "}"; }
    }
}
