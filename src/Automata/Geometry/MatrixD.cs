using System;

namespace Automata.Core.Geometry
{
    /// <summary>
    /// Double precision 4x4 matrix, mirrors VRageMath.MatrixD: row-major, row vectors (v * M), rows are Right, Up,
    /// Backward and Translation. Forward = -Backward.
    /// </summary>
    public struct MatrixD
    {
        public double M11, M12, M13, M14;
        public double M21, M22, M23, M24;
        public double M31, M32, M33, M34;
        public double M41, M42, M43, M44;

        public static readonly MatrixD Identity = new MatrixD(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

        public MatrixD(double m11, double m12, double m13, double m14,
                       double m21, double m22, double m23, double m24,
                       double m31, double m32, double m33, double m34,
                       double m41, double m42, double m43, double m44)
        {
            M11 = m11; M12 = m12; M13 = m13; M14 = m14;
            M21 = m21; M22 = m22; M23 = m23; M24 = m24;
            M31 = m31; M32 = m32; M33 = m33; M34 = m34;
            M41 = m41; M42 = m42; M43 = m43; M44 = m44;
        }

        public Vector3D Right { get { return new Vector3D(M11, M12, M13); } set { M11 = value.X; M12 = value.Y; M13 = value.Z; } }
        public Vector3D Left { get { return new Vector3D(-M11, -M12, -M13); } set { M11 = -value.X; M12 = -value.Y; M13 = -value.Z; } }
        public Vector3D Up { get { return new Vector3D(M21, M22, M23); } set { M21 = value.X; M22 = value.Y; M23 = value.Z; } }
        public Vector3D Down { get { return new Vector3D(-M21, -M22, -M23); } set { M21 = -value.X; M22 = -value.Y; M23 = -value.Z; } }
        public Vector3D Backward { get { return new Vector3D(M31, M32, M33); } set { M31 = value.X; M32 = value.Y; M33 = value.Z; } }
        public Vector3D Forward { get { return new Vector3D(-M31, -M32, -M33); } set { M31 = -value.X; M32 = -value.Y; M33 = -value.Z; } }
        public Vector3D Translation { get { return new Vector3D(M41, M42, M43); } set { M41 = value.X; M42 = value.Y; M43 = value.Z; } }

        /// <summary>The matrix's vector for a grid direction (Forward, Up, ... rows; mirrors VRage's GetDirectionVector).</summary>
        public Vector3D GetDirectionVector(Base6Directions.Direction d)
        {
            switch (d)
            {
                case Base6Directions.Direction.Forward: return Forward;
                case Base6Directions.Direction.Backward: return Backward;
                case Base6Directions.Direction.Left: return Left;
                case Base6Directions.Direction.Right: return Right;
                case Base6Directions.Direction.Up: return Up;
                default: return Down;
            }
        }

        public static MatrixD CreateTranslation(Vector3D position)
        {
            MatrixD m = Identity;
            m.M41 = position.X; m.M42 = position.Y; m.M43 = position.Z;
            return m;
        }

        /// <summary>A world matrix at <paramref name="position"/> facing <paramref name="forward"/> (VRage's CreateWorld).</summary>
        public static MatrixD CreateWorld(Vector3D position, Vector3D forward, Vector3D up)
        {
            Vector3D z = Vector3D.Normalize(-forward);
            Vector3D x = Vector3D.Normalize(Vector3D.Cross(up, z));
            Vector3D y = Vector3D.Cross(z, x);
            return new MatrixD(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, position.X, position.Y, position.Z, 1);
        }

        public static MatrixD CreateWorld(Vector3D position)
        {
            return CreateWorld(position, Vector3D.Forward, Vector3D.Up);
        }

        public static MatrixD CreateFromAxisAngle(Vector3D axis, double angle)
        {
            double x = axis.X, y = axis.Y, z = axis.Z;
            double s = Math.Sin(angle), c = Math.Cos(angle);
            double xx = x * x, yy = y * y, zz = z * z, xy = x * y, xz = x * z, yz = y * z;
            return new MatrixD(
                xx + c * (1 - xx), xy - c * xy + s * z, xz - c * xz - s * y, 0,
                xy - c * xy - s * z, yy + c * (1 - yy), yz - c * yz + s * x, 0,
                xz - c * xz + s * y, yz - c * yz - s * x, zz + c * (1 - zz), 0,
                0, 0, 0, 1);
        }

        public static MatrixD CreateFromQuaternion(QuaternionD q)
        {
            double xx = q.X * q.X, yy = q.Y * q.Y, zz = q.Z * q.Z;
            double xy = q.X * q.Y, zw = q.Z * q.W, zx = q.Z * q.X, yw = q.Y * q.W, yz = q.Y * q.Z, xw = q.X * q.W;
            return new MatrixD(
                1 - 2 * (yy + zz), 2 * (xy + zw), 2 * (zx - yw), 0,
                2 * (xy - zw), 1 - 2 * (zz + xx), 2 * (yz + xw), 0,
                2 * (zx + yw), 2 * (yz - xw), 1 - 2 * (yy + xx), 0,
                0, 0, 0, 1);
        }

        public static MatrixD CreateFromQuaternion(Quaternion q)
        {
            return CreateFromQuaternion(new QuaternionD(q.X, q.Y, q.Z, q.W));
        }

        public static MatrixD Transpose(MatrixD m)
        {
            return new MatrixD(m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42,
                               m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44);
        }

        public static MatrixD Invert(MatrixD m)
        {
            MatrixD r;
            Invert(ref m, out r);
            return r;
        }

        /// <summary>General 4x4 inverse (cofactors). A singular matrix gives non-finite values, as VRage's does.</summary>
        public static void Invert(ref MatrixD m, out MatrixD r)
        {
            double a = m.M11, b = m.M12, c = m.M13, d = m.M14;
            double e = m.M21, f = m.M22, g = m.M23, h = m.M24;
            double i = m.M31, j = m.M32, k = m.M33, l = m.M34;
            double n = m.M41, o = m.M42, p = m.M43, q = m.M44;

            double kq_lp = k * q - l * p, jq_lo = j * q - l * o, jp_ko = j * p - k * o;
            double iq_ln = i * q - l * n, ip_kn = i * p - k * n, io_jn = i * o - j * n;

            double c11 = f * kq_lp - g * jq_lo + h * jp_ko;
            double c12 = -(e * kq_lp - g * iq_ln + h * ip_kn);
            double c13 = e * jq_lo - f * iq_ln + h * io_jn;
            double c14 = -(e * jp_ko - f * ip_kn + g * io_jn);
            double det = a * c11 + b * c12 + c * c13 + d * c14;
            double inv = 1.0 / det;

            double gq_hp = g * q - h * p, fq_ho = f * q - h * o, fp_go = f * p - g * o;
            double eq_hn = e * q - h * n, ep_gn = e * p - g * n, eo_fn = e * o - f * n;
            double gl_hk = g * l - h * k, fl_hj = f * l - h * j, fk_gj = f * k - g * j;
            double el_hi = e * l - h * i, ek_gi = e * k - g * i, ej_fi = e * j - f * i;

            r.M11 = c11 * inv;
            r.M21 = c12 * inv;
            r.M31 = c13 * inv;
            r.M41 = c14 * inv;

            r.M12 = -(b * kq_lp - c * jq_lo + d * jp_ko) * inv;
            r.M22 = (a * kq_lp - c * iq_ln + d * ip_kn) * inv;
            r.M32 = -(a * jq_lo - b * iq_ln + d * io_jn) * inv;
            r.M42 = (a * jp_ko - b * ip_kn + c * io_jn) * inv;

            r.M13 = (b * gq_hp - c * fq_ho + d * fp_go) * inv;
            r.M23 = -(a * gq_hp - c * eq_hn + d * ep_gn) * inv;
            r.M33 = (a * fq_ho - b * eq_hn + d * eo_fn) * inv;
            r.M43 = -(a * fp_go - b * ep_gn + c * eo_fn) * inv;

            r.M14 = -(b * gl_hk - c * fl_hj + d * fk_gj) * inv;
            r.M24 = (a * gl_hk - c * el_hi + d * ek_gi) * inv;
            r.M34 = -(a * fl_hj - b * el_hi + d * ej_fi) * inv;
            r.M44 = (a * fk_gj - b * ek_gi + c * ej_fi) * inv;
        }

        public static MatrixD operator *(MatrixD a, MatrixD b)
        {
            MatrixD r;
            Multiply(ref a, ref b, out r);
            return r;
        }

        public static void Multiply(ref MatrixD a, ref MatrixD b, out MatrixD r)
        {
            r.M11 = a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.M41;
            r.M12 = a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.M42;
            r.M13 = a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.M43;
            r.M14 = a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44;
            r.M21 = a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.M41;
            r.M22 = a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.M42;
            r.M23 = a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.M43;
            r.M24 = a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44;
            r.M31 = a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.M41;
            r.M32 = a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.M42;
            r.M33 = a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.M43;
            r.M34 = a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44;
            r.M41 = a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + a.M44 * b.M41;
            r.M42 = a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + a.M44 * b.M42;
            r.M43 = a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + a.M44 * b.M43;
            r.M44 = a.M41 * b.M14 + a.M42 * b.M24 + a.M43 * b.M34 + a.M44 * b.M44;
        }
    }
}
