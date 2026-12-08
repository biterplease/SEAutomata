using System;

namespace Automata.Core.Geometry
{
    /// <summary>
    /// Double precision 3D vector, mirrors the members of VRageMath.Vector3D the mod uses so moved code only changes its
    /// usings. Right +X, up +Y, back +Z (Space Engineers convention). Pure data: no game references.
    /// </summary>
    public struct Vector3D : IEquatable<Vector3D>
    {
        public double X, Y, Z;

        public static readonly Vector3D Zero = new Vector3D(0, 0, 0);
        public static readonly Vector3D One = new Vector3D(1, 1, 1);
        public static readonly Vector3D Right = new Vector3D(1, 0, 0);
        public static readonly Vector3D Left = new Vector3D(-1, 0, 0);
        public static readonly Vector3D Up = new Vector3D(0, 1, 0);
        public static readonly Vector3D Down = new Vector3D(0, -1, 0);
        public static readonly Vector3D Backward = new Vector3D(0, 0, 1);
        public static readonly Vector3D Forward = new Vector3D(0, 0, -1);

        public Vector3D(double x, double y, double z) { X = x; Y = y; Z = z; }
        public Vector3D(double value) { X = value; Y = value; Z = value; }

        public double Length() { return Math.Sqrt(X * X + Y * Y + Z * Z); }
        public double LengthSquared() { return X * X + Y * Y + Z * Z; }

        /// <summary>Normalizes in place and returns the previous length (0 leaves the vector unchanged).</summary>
        public double Normalize()
        {
            double len = Length();
            if (len > 0) { double inv = 1.0 / len; X *= inv; Y *= inv; Z *= inv; }
            return len;
        }

        public static Vector3D Normalize(Vector3D value)
        {
            double len = value.Length();
            if (len == 0) return value;
            double inv = 1.0 / len;
            return new Vector3D(value.X * inv, value.Y * inv, value.Z * inv);
        }

        public static void Normalize(ref Vector3D value, out Vector3D result)
        {
            double len = value.Length();
            double inv = len > 0 ? 1.0 / len : 1.0;
            result = new Vector3D(value.X * inv, value.Y * inv, value.Z * inv);
        }

        public static double Dot(Vector3D a, Vector3D b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static void Dot(ref Vector3D a, ref Vector3D b, out double result) { result = a.X * b.X + a.Y * b.Y + a.Z * b.Z; }

        public static Vector3D Cross(Vector3D a, Vector3D b)
        {
            return new Vector3D(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        public static double Distance(Vector3D a, Vector3D b) { return Math.Sqrt(DistanceSquared(a, b)); }
        public static void Distance(ref Vector3D a, ref Vector3D b, out double result) { result = Math.Sqrt(DistanceSquared(a, b)); }

        public static double DistanceSquared(Vector3D a, Vector3D b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }
        public static void DistanceSquared(ref Vector3D a, ref Vector3D b, out double result) { result = DistanceSquared(a, b); }

        public static Vector3D Min(Vector3D a, Vector3D b) { return new Vector3D(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)); }
        public static Vector3D Max(Vector3D a, Vector3D b) { return new Vector3D(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)); }
        public static Vector3D Abs(Vector3D v) { return new Vector3D(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z)); }

        public static Vector3D Clamp(Vector3D v, Vector3D min, Vector3D max)
        {
            return new Vector3D(Clamp1(v.X, min.X, max.X), Clamp1(v.Y, min.Y, max.Y), Clamp1(v.Z, min.Z, max.Z));
        }

        private static double Clamp1(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }

        /// <summary>The part of <paramref name="a"/> perpendicular to <paramref name="direction"/> (a unit vector).</summary>
        public static Vector3D Reject(Vector3D a, Vector3D direction)
        {
            return a - Dot(a, direction) * direction;
        }

        /// <summary>A unit vector perpendicular to <paramref name="v"/> (any, stable for the same input).</summary>
        public static Vector3D CalculatePerpendicularVector(Vector3D v)
        {
            Vector3D n = Normalize(v);
            Vector3D axis = Math.Abs(n.X) < 0.6 ? Right : (Math.Abs(n.Y) < 0.6 ? Up : Backward);
            return Normalize(Cross(n, axis));
        }

        /// <summary>Position transform (row vector times matrix, translation included).</summary>
        public static Vector3D Transform(Vector3D v, MatrixD m)
        {
            Vector3D r;
            Transform(ref v, ref m, out r);
            return r;
        }

        public static Vector3D Transform(Vector3D v, ref MatrixD m)
        {
            Vector3D r;
            Transform(ref v, ref m, out r);
            return r;
        }

        public static void Transform(ref Vector3D v, ref MatrixD m, out Vector3D r)
        {
            double x = v.X * m.M11 + v.Y * m.M21 + v.Z * m.M31 + m.M41;
            double y = v.X * m.M12 + v.Y * m.M22 + v.Z * m.M32 + m.M42;
            double z = v.X * m.M13 + v.Y * m.M23 + v.Z * m.M33 + m.M43;
            double w = v.X * m.M14 + v.Y * m.M24 + v.Z * m.M34 + m.M44;
            if (w != 1.0) { double inv = 1.0 / w; x *= inv; y *= inv; z *= inv; }
            r = new Vector3D(x, y, z);
        }

        /// <summary>Rotates <paramref name="v"/> by <paramref name="q"/> (unit quaternion).</summary>
        public static Vector3D Transform(Vector3D v, Quaternion q)
        {
            double x2 = q.X + (double)q.X, y2 = q.Y + (double)q.Y, z2 = q.Z + (double)q.Z;
            double wx = q.W * x2, wy = q.W * y2, wz = q.W * z2;
            double xx = q.X * x2, xy = q.X * y2, xz = q.X * z2;
            double yy = q.Y * y2, yz = q.Y * z2, zz = q.Z * z2;
            return new Vector3D(
                v.X * (1 - yy - zz) + v.Y * (xy - wz) + v.Z * (xz + wy),
                v.X * (xy + wz) + v.Y * (1 - xx - zz) + v.Z * (yz - wx),
                v.X * (xz - wy) + v.Y * (yz + wx) + v.Z * (1 - xx - yy));
        }

        /// <summary>Direction transform (rotation and scale only, no translation).</summary>
        public static Vector3D TransformNormal(Vector3D v, MatrixD m)
        {
            Vector3D r;
            TransformNormal(ref v, ref m, out r);
            return r;
        }

        public static Vector3D TransformNormal(Vector3D v, ref MatrixD m)
        {
            Vector3D r;
            TransformNormal(ref v, ref m, out r);
            return r;
        }

        public static void TransformNormal(ref Vector3D v, ref MatrixD m, out Vector3D r)
        {
            r = new Vector3D(v.X * m.M11 + v.Y * m.M21 + v.Z * m.M31,
                             v.X * m.M12 + v.Y * m.M22 + v.Z * m.M32,
                             v.X * m.M13 + v.Y * m.M23 + v.Z * m.M33);
        }

        public static Vector3D operator *(Vector3D a, Vector3D b) { return new Vector3D(a.X * b.X, a.Y * b.Y, a.Z * b.Z); }
        public static Vector3D operator /(Vector3D a, Vector3D b) { return new Vector3D(a.X / b.X, a.Y / b.Y, a.Z / b.Z); }
        public static Vector3D operator +(Vector3D a, double s) { return new Vector3D(a.X + s, a.Y + s, a.Z + s); }
        public static Vector3D operator -(Vector3D a, double s) { return new Vector3D(a.X - s, a.Y - s, a.Z - s); }

        public double Max() { return Math.Max(X, Math.Max(Y, Z)); }
        public double Min() { return Math.Min(X, Math.Min(Y, Z)); }
        public double AbsMax() { return Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z))); }
        public bool IsValid() { return !double.IsNaN(X + Y + Z) && !double.IsInfinity(X + Y + Z); }

        public static Vector3D operator +(Vector3D a, Vector3D b) { return new Vector3D(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vector3D operator -(Vector3D a, Vector3D b) { return new Vector3D(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vector3D operator -(Vector3D a) { return new Vector3D(-a.X, -a.Y, -a.Z); }
        public static Vector3D operator *(Vector3D a, double s) { return new Vector3D(a.X * s, a.Y * s, a.Z * s); }
        public static Vector3D operator *(double s, Vector3D a) { return new Vector3D(a.X * s, a.Y * s, a.Z * s); }
        public static Vector3D operator /(Vector3D a, double s) { double inv = 1.0 / s; return new Vector3D(a.X * inv, a.Y * inv, a.Z * inv); }
        public static bool operator ==(Vector3D a, Vector3D b) { return a.X == b.X && a.Y == b.Y && a.Z == b.Z; }
        public static bool operator !=(Vector3D a, Vector3D b) { return !(a == b); }

        public bool Equals(Vector3D other) { return this == other; }
        public override bool Equals(object obj) { return obj is Vector3D && this == (Vector3D)obj; }
        public override int GetHashCode() { unchecked { return (X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode(); } }
        public override string ToString() { return "{X:" + X + " Y:" + Y + " Z:" + Z + "}"; }
    }
}
