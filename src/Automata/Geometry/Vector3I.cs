using System;

namespace Automata.Core.Geometry
{
    /// <summary>Integer 3D vector (grid cells), mirrors the members of VRageMath.Vector3I the mod uses.</summary>
    public struct Vector3I : IEquatable<Vector3I>
    {
        public int X, Y, Z;

        public static readonly Vector3I Zero = new Vector3I(0, 0, 0);
        public static readonly Vector3I One = new Vector3I(1, 1, 1);
        public static readonly Vector3I MinValue = new Vector3I(int.MinValue, int.MinValue, int.MinValue);
        public static readonly Vector3I MaxValue = new Vector3I(int.MaxValue, int.MaxValue, int.MaxValue);

        public Vector3I(int x, int y, int z) { X = x; Y = y; Z = z; }

        public static Vector3I Min(Vector3I a, Vector3I b) { return new Vector3I(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)); }
        public static Vector3I Max(Vector3I a, Vector3I b) { return new Vector3I(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)); }

        public static Vector3I Clamp(Vector3I v, Vector3I min, Vector3I max)
        {
            return new Vector3I(Clamp1(v.X, min.X, max.X), Clamp1(v.Y, min.Y, max.Y), Clamp1(v.Z, min.Z, max.Z));
        }

        private static int Clamp1(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        public static Vector3I Cross(Vector3I a, Vector3I b)
        {
            return new Vector3I(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        /// <summary>Component-wise floor of a double vector.</summary>
        public static Vector3I Round(Vector3D v)
        {
            return new Vector3I((int)Math.Round(v.X), (int)Math.Round(v.Y), (int)Math.Round(v.Z));
        }

        public int Size { get { return X * Y * Z; } }

        public static Vector3I Floor(Vector3D v)
        {
            return new Vector3I((int)Math.Floor(v.X), (int)Math.Floor(v.Y), (int)Math.Floor(v.Z));
        }

        public static Vector3I operator +(Vector3I a, Vector3I b) { return new Vector3I(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vector3I operator -(Vector3I a, Vector3I b) { return new Vector3I(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vector3I operator -(Vector3I a) { return new Vector3I(-a.X, -a.Y, -a.Z); }
        public static Vector3I operator +(Vector3I a, int s) { return new Vector3I(a.X + s, a.Y + s, a.Z + s); }
        public static Vector3I operator -(Vector3I a, int s) { return new Vector3I(a.X - s, a.Y - s, a.Z - s); }
        public static Vector3I operator >>(Vector3I a, int shift) { return new Vector3I(a.X >> shift, a.Y >> shift, a.Z >> shift); }
        public static Vector3I operator <<(Vector3I a, int shift) { return new Vector3I(a.X << shift, a.Y << shift, a.Z << shift); }
        public static Vector3I operator *(Vector3I a, Vector3I b) { return new Vector3I(a.X * b.X, a.Y * b.Y, a.Z * b.Z); }
        public static Vector3I operator *(Vector3I a, int s) { return new Vector3I(a.X * s, a.Y * s, a.Z * s); }
        public static bool operator ==(Vector3I a, Vector3I b) { return a.X == b.X && a.Y == b.Y && a.Z == b.Z; }
        public static bool operator !=(Vector3I a, Vector3I b) { return !(a == b); }
        public static implicit operator Vector3D(Vector3I v) { return new Vector3D(v.X, v.Y, v.Z); }

        public bool Equals(Vector3I other) { return this == other; }
        public override bool Equals(object obj) { return obj is Vector3I && this == (Vector3I)obj; }
        public override int GetHashCode() { unchecked { return (X * 397 ^ Y) * 397 ^ Z; } }
        public override string ToString() { return "{X:" + X + " Y:" + Y + " Z:" + Z + "}"; }
    }
}
