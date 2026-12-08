using System;

namespace Automata.Core.Geometry
{
    /// <summary>Axis-aligned box, mirrors the members of VRageMath.BoundingBoxD the mod uses.</summary>
    public struct BoundingBoxD : IEquatable<BoundingBoxD>
    {
        public Vector3D Min, Max;

        public BoundingBoxD(Vector3D min, Vector3D max) { Min = min; Max = max; }

        public Vector3D Center { get { return (Min + Max) * 0.5; } }
        public Vector3D HalfExtents { get { return (Max - Min) * 0.5; } }
        public Vector3D Extents { get { return Max - Min; } }
        public Vector3D Size { get { return Max - Min; } }
        public double Volume { get { Vector3D s = Max - Min; return s.X * s.Y * s.Z; } }

        /// <summary>An empty box (Min = +max, Max = -max) that the first Include makes valid.</summary>
        public static BoundingBoxD CreateInvalid()
        {
            return new BoundingBoxD(new Vector3D(double.MaxValue), new Vector3D(-double.MaxValue));
        }

        public static BoundingBoxD CreateFromSphere(BoundingSphereD sphere)
        {
            Vector3D r = new Vector3D(sphere.Radius);
            return new BoundingBoxD(sphere.Center - r, sphere.Center + r);
        }

        /// <summary>Grows this box to hold <paramref name="point"/>; returns the grown box (and changes this one).</summary>
        public BoundingBoxD Include(Vector3D point)
        {
            Min = Vector3D.Min(Min, point);
            Max = Vector3D.Max(Max, point);
            return this;
        }

        public BoundingBoxD Include(ref Vector3D point) { return Include(point); }

        public BoundingBoxD Include(BoundingBoxD box)
        {
            Min = Vector3D.Min(Min, box.Min);
            Max = Vector3D.Max(Max, box.Max);
            return this;
        }

        public BoundingBoxD Include(ref BoundingBoxD box) { return Include(box); }

        public BoundingBoxD Inflate(double size)
        {
            Vector3D d = new Vector3D(size);
            Min -= d;
            Max += d;
            return this;
        }

        public BoundingBoxD Inflate(Vector3D size)
        {
            Min -= size;
            Max += size;
            return this;
        }

        /// <summary>A copy grown by <paramref name="size"/> on every side (this box is unchanged).</summary>
        public BoundingBoxD GetInflated(double size)
        {
            Vector3D d = new Vector3D(size);
            return new BoundingBoxD(Min - d, Max + d);
        }

        public BoundingBoxD GetInflated(Vector3D size) { return new BoundingBoxD(Min - size, Max + size); }

        public BoundingBoxD Translate(Vector3D offset)
        {
            Min += offset;
            Max += offset;
            return this;
        }

        /// <summary>The overlap of the two boxes (invalid, Min &gt; Max, when they don't overlap).</summary>
        public BoundingBoxD Intersect(BoundingBoxD box)
        {
            return new BoundingBoxD(Vector3D.Max(Min, box.Min), Vector3D.Min(Max, box.Max));
        }

        public bool Intersects(BoundingBoxD box) { return Intersects(ref box); }

        /// <summary>True when the boxes overlap or touch.</summary>
        public bool Intersects(ref BoundingBoxD box)
        {
            return Max.X >= box.Min.X && Min.X <= box.Max.X
                && Max.Y >= box.Min.Y && Min.Y <= box.Max.Y
                && Max.Z >= box.Min.Z && Min.Z <= box.Max.Z;
        }

        public bool Intersects(BoundingSphereD sphere) { return Intersects(ref sphere); }

        public bool Intersects(ref BoundingSphereD sphere)
        {
            Vector3D c = Vector3D.Clamp(sphere.Center, Min, Max);
            return Vector3D.DistanceSquared(sphere.Center, c) <= sphere.Radius * sphere.Radius;
        }

        public ContainmentType Contains(Vector3D point)
        {
            return point.X >= Min.X && point.X <= Max.X && point.Y >= Min.Y && point.Y <= Max.Y
                && point.Z >= Min.Z && point.Z <= Max.Z ? ContainmentType.Contains : ContainmentType.Disjoint;
        }

        public ContainmentType Contains(BoundingBoxD box) { return Contains(ref box); }

        public ContainmentType Contains(ref BoundingBoxD box)
        {
            if (!Intersects(ref box)) return ContainmentType.Disjoint;
            return Min.X <= box.Min.X && box.Max.X <= Max.X && Min.Y <= box.Min.Y && box.Max.Y <= Max.Y
                && Min.Z <= box.Min.Z && box.Max.Z <= Max.Z ? ContainmentType.Contains : ContainmentType.Intersects;
        }

        /// <summary>Distance from <paramref name="point"/> to the box (0 inside).</summary>
        public double Distance(Vector3D point) { return Math.Sqrt(DistanceSquared(point)); }

        public double DistanceSquared(Vector3D point)
        {
            return Vector3D.DistanceSquared(point, Vector3D.Clamp(point, Min, Max));
        }

        /// <summary>The world-axis box around this box transformed by <paramref name="m"/> (Arvo's method).</summary>
        public BoundingBoxD TransformFast(MatrixD m) { return TransformFast(ref m); }

        public BoundingBoxD TransformFast(ref MatrixD m)
        {
            Vector3D c = Center, h = HalfExtents;
            Vector3D tc = Vector3D.Transform(c, ref m);
            Vector3D th = new Vector3D(
                Math.Abs(m.M11) * h.X + Math.Abs(m.M21) * h.Y + Math.Abs(m.M31) * h.Z,
                Math.Abs(m.M12) * h.X + Math.Abs(m.M22) * h.Y + Math.Abs(m.M32) * h.Z,
                Math.Abs(m.M13) * h.X + Math.Abs(m.M23) * h.Y + Math.Abs(m.M33) * h.Z);
            return new BoundingBoxD(tc - th, tc + th);
        }

        public static bool operator ==(BoundingBoxD a, BoundingBoxD b) { return a.Min == b.Min && a.Max == b.Max; }
        public static bool operator !=(BoundingBoxD a, BoundingBoxD b) { return !(a == b); }
        public bool Equals(BoundingBoxD other) { return this == other; }
        public override bool Equals(object obj) { return obj is BoundingBoxD && this == (BoundingBoxD)obj; }
        public override int GetHashCode() { unchecked { return Min.GetHashCode() * 397 ^ Max.GetHashCode(); } }
        public override string ToString() { return "{Min:" + Min + " Max:" + Max + "}"; }
    }
}
