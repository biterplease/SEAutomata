using System;

namespace Automata.Core.Geometry
{
    /// <summary>
    /// Oriented box, mirrors the members of VRage's MyOrientedBoundingBoxD the mod uses: centre, half extents and a
    /// (float) orientation. Overlap tests are separating-axis tests, allocation free.
    /// </summary>
    public struct MyOrientedBoundingBoxD
    {
        public Vector3D Center;
        public Vector3D HalfExtent;
        public Quaternion Orientation;

        /// <summary>Edge pairs closer to parallel than this skip their cross-product axis (it degenerates).</summary>
        private const double PARALLEL_EPS = 1e-9;

        public MyOrientedBoundingBoxD(Vector3D center, Vector3D halfExtents, Quaternion orientation)
        {
            Center = center;
            HalfExtent = halfExtents;
            Orientation = orientation;
        }

        /// <summary>The box <paramref name="box"/> placed by <paramref name="transform"/> (rotation and translation, no scale).</summary>
        public MyOrientedBoundingBoxD(BoundingBoxD box, MatrixD transform)
        {
            Center = Vector3D.Transform(box.Center, ref transform);
            HalfExtent = box.HalfExtents;
            Orientation = Quaternion.CreateFromRotationMatrix(transform);
        }

        public static MyOrientedBoundingBoxD CreateFromBoundingBox(BoundingBoxD box)
        {
            return new MyOrientedBoundingBoxD(box.Center, box.HalfExtents, Quaternion.Identity);
        }

        /// <summary>The world-axis box around this one.</summary>
        public BoundingBoxD GetAABB()
        {
            MatrixD r = MatrixD.CreateFromQuaternion(Orientation);
            Vector3D h = HalfExtent;
            Vector3D e = new Vector3D(
                Math.Abs(r.M11) * h.X + Math.Abs(r.M21) * h.Y + Math.Abs(r.M31) * h.Z,
                Math.Abs(r.M12) * h.X + Math.Abs(r.M22) * h.Y + Math.Abs(r.M32) * h.Z,
                Math.Abs(r.M13) * h.X + Math.Abs(r.M23) * h.Y + Math.Abs(r.M33) * h.Z);
            return new BoundingBoxD(Center - e, Center + e);
        }

        public bool Contains(ref Vector3D point)
        {
            MatrixD r = MatrixD.CreateFromQuaternion(Orientation);
            Vector3D d = point - Center;
            return Math.Abs(Vector3D.Dot(d, r.Right)) <= HalfExtent.X
                && Math.Abs(Vector3D.Dot(d, r.Up)) <= HalfExtent.Y
                && Math.Abs(Vector3D.Dot(d, r.Backward)) <= HalfExtent.Z;
        }

        public bool Intersects(ref BoundingBoxD box)
        {
            MyOrientedBoundingBoxD other = CreateFromBoundingBox(box);
            return Overlaps(ref this, ref other);
        }

        public bool Intersects(ref MyOrientedBoundingBoxD other)
        {
            return Overlaps(ref this, ref other);
        }

        public ContainmentType Contains(ref BoundingBoxD box)
        {
            MyOrientedBoundingBoxD other = CreateFromBoundingBox(box);
            return Contains(ref other);
        }

        public ContainmentType Contains(ref MyOrientedBoundingBoxD other)
        {
            if (!Overlaps(ref this, ref other)) return ContainmentType.Disjoint;
            MatrixD r = MatrixD.CreateFromQuaternion(other.Orientation);
            Vector3D ax = r.Right * other.HalfExtent.X, ay = r.Up * other.HalfExtent.Y, az = r.Backward * other.HalfExtent.Z;
            for (int i = 0; i < 8; i++)
            {
                Vector3D c = other.Center + ((i & 1) == 0 ? -ax : ax) + ((i & 2) == 0 ? -ay : ay) + ((i & 4) == 0 ? -az : az);
                if (!Contains(ref c)) return ContainmentType.Intersects;
            }
            return ContainmentType.Contains;
        }

        /// <summary>Separating-axis test over the 15 candidate axes (Gottschalk et al.); touching boxes overlap.</summary>
        private static bool Overlaps(ref MyOrientedBoundingBoxD a, ref MyOrientedBoundingBoxD b)
        {
            MatrixD ma = MatrixD.CreateFromQuaternion(a.Orientation), mb = MatrixD.CreateFromQuaternion(b.Orientation);
            Vector3D a0 = ma.Right, a1 = ma.Up, a2 = ma.Backward;
            Vector3D b0 = mb.Right, b1 = mb.Up, b2 = mb.Backward;
            Vector3D ea = a.HalfExtent, eb = b.HalfExtent;

            // R[i,j] = Ai . Bj, the rotation of b in a's frame; t = centre offset in a's frame
            double r00 = Vector3D.Dot(a0, b0), r01 = Vector3D.Dot(a0, b1), r02 = Vector3D.Dot(a0, b2);
            double r10 = Vector3D.Dot(a1, b0), r11 = Vector3D.Dot(a1, b1), r12 = Vector3D.Dot(a1, b2);
            double r20 = Vector3D.Dot(a2, b0), r21 = Vector3D.Dot(a2, b1), r22 = Vector3D.Dot(a2, b2);
            Vector3D d = b.Center - a.Center;
            double t0 = Vector3D.Dot(d, a0), t1 = Vector3D.Dot(d, a1), t2 = Vector3D.Dot(d, a2);

            double q00 = Math.Abs(r00) + PARALLEL_EPS, q01 = Math.Abs(r01) + PARALLEL_EPS, q02 = Math.Abs(r02) + PARALLEL_EPS;
            double q10 = Math.Abs(r10) + PARALLEL_EPS, q11 = Math.Abs(r11) + PARALLEL_EPS, q12 = Math.Abs(r12) + PARALLEL_EPS;
            double q20 = Math.Abs(r20) + PARALLEL_EPS, q21 = Math.Abs(r21) + PARALLEL_EPS, q22 = Math.Abs(r22) + PARALLEL_EPS;

            // a's face axes
            if (Math.Abs(t0) > ea.X + eb.X * q00 + eb.Y * q01 + eb.Z * q02) return false;
            if (Math.Abs(t1) > ea.Y + eb.X * q10 + eb.Y * q11 + eb.Z * q12) return false;
            if (Math.Abs(t2) > ea.Z + eb.X * q20 + eb.Y * q21 + eb.Z * q22) return false;

            // b's face axes
            if (Math.Abs(t0 * r00 + t1 * r10 + t2 * r20) > ea.X * q00 + ea.Y * q10 + ea.Z * q20 + eb.X) return false;
            if (Math.Abs(t0 * r01 + t1 * r11 + t2 * r21) > ea.X * q01 + ea.Y * q11 + ea.Z * q21 + eb.Y) return false;
            if (Math.Abs(t0 * r02 + t1 * r12 + t2 * r22) > ea.X * q02 + ea.Y * q12 + ea.Z * q22 + eb.Z) return false;

            // edge cross products Ai x Bj
            if (Math.Abs(t2 * r10 - t1 * r20) > ea.Y * q20 + ea.Z * q10 + eb.Y * q02 + eb.Z * q01) return false;
            if (Math.Abs(t2 * r11 - t1 * r21) > ea.Y * q21 + ea.Z * q11 + eb.X * q02 + eb.Z * q00) return false;
            if (Math.Abs(t2 * r12 - t1 * r22) > ea.Y * q22 + ea.Z * q12 + eb.X * q01 + eb.Y * q00) return false;
            if (Math.Abs(t0 * r20 - t2 * r00) > ea.X * q20 + ea.Z * q00 + eb.Y * q12 + eb.Z * q11) return false;
            if (Math.Abs(t0 * r21 - t2 * r01) > ea.X * q21 + ea.Z * q01 + eb.X * q12 + eb.Z * q10) return false;
            if (Math.Abs(t0 * r22 - t2 * r02) > ea.X * q22 + ea.Z * q02 + eb.X * q11 + eb.Y * q10) return false;
            if (Math.Abs(t1 * r00 - t0 * r10) > ea.X * q10 + ea.Y * q00 + eb.Y * q22 + eb.Z * q21) return false;
            if (Math.Abs(t1 * r01 - t0 * r11) > ea.X * q11 + ea.Y * q01 + eb.X * q22 + eb.Z * q20) return false;
            if (Math.Abs(t1 * r02 - t0 * r12) > ea.X * q12 + ea.Y * q02 + eb.X * q21 + eb.Y * q20) return false;

            return true;
        }
    }
}
