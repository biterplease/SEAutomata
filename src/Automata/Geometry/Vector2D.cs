using System;

namespace Automata.Core.Geometry
{
    /// <summary>Double precision 2D vector (mirrors the members of VRageMath.Vector2D the mod uses).</summary>
    public struct Vector2D
    {
        public double X, Y;

        public Vector2D(double x, double y) { X = x; Y = y; }

        public double Length() { return Math.Sqrt(X * X + Y * Y); }
        public double LengthSquared() { return X * X + Y * Y; }

        public static Vector2D operator +(Vector2D a, Vector2D b) { return new Vector2D(a.X + b.X, a.Y + b.Y); }
        public static Vector2D operator -(Vector2D a, Vector2D b) { return new Vector2D(a.X - b.X, a.Y - b.Y); }
        public static Vector2D operator *(Vector2D a, double s) { return new Vector2D(a.X * s, a.Y * s); }
        public static Vector2D operator *(double s, Vector2D a) { return new Vector2D(a.X * s, a.Y * s); }
        public override string ToString() { return "{X:" + X + " Y:" + Y + "}"; }
    }
}
