using System;

namespace Automata.Core.Geometry
{
    /// <summary>Double precision quaternion, mirrors VRageMath.QuaternionD (XNA formulas).</summary>
    public struct QuaternionD
    {
        public double X, Y, Z, W;

        public static readonly QuaternionD Identity = new QuaternionD(0, 0, 0, 1);

        public QuaternionD(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }

        public static QuaternionD CreateFromRotationMatrix(MatrixD m)
        {
            QuaternionD q;
            double trace = m.M11 + m.M22 + m.M33;
            if (trace > 0)
            {
                double s = Math.Sqrt(trace + 1);
                q.W = s * 0.5;
                s = 0.5 / s;
                q.X = (m.M23 - m.M32) * s;
                q.Y = (m.M31 - m.M13) * s;
                q.Z = (m.M12 - m.M21) * s;
            }
            else if (m.M11 >= m.M22 && m.M11 >= m.M33)
            {
                double s = Math.Sqrt(1 + m.M11 - m.M22 - m.M33);
                double inv = 0.5 / s;
                q.X = 0.5 * s;
                q.Y = (m.M12 + m.M21) * inv;
                q.Z = (m.M13 + m.M31) * inv;
                q.W = (m.M23 - m.M32) * inv;
            }
            else if (m.M22 > m.M33)
            {
                double s = Math.Sqrt(1 + m.M22 - m.M11 - m.M33);
                double inv = 0.5 / s;
                q.X = (m.M21 + m.M12) * inv;
                q.Y = 0.5 * s;
                q.Z = (m.M32 + m.M23) * inv;
                q.W = (m.M31 - m.M13) * inv;
            }
            else
            {
                double s = Math.Sqrt(1 + m.M33 - m.M11 - m.M22);
                double inv = 0.5 / s;
                q.X = (m.M31 + m.M13) * inv;
                q.Y = (m.M32 + m.M23) * inv;
                q.Z = 0.5 * s;
                q.W = (m.M12 - m.M21) * inv;
            }
            return q;
        }

        public static QuaternionD Slerp(QuaternionD a, QuaternionD b, double amount)
        {
            double cos = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
            bool flip = false;
            if (cos < 0) { flip = true; cos = -cos; }
            double wa, wb;
            if (cos > 0.999999)
            {
                wa = 1 - amount;
                wb = flip ? -amount : amount;
            }
            else
            {
                double angle = Math.Acos(cos);
                double inv = 1.0 / Math.Sin(angle);
                wa = Math.Sin((1 - amount) * angle) * inv;
                wb = flip ? -Math.Sin(amount * angle) * inv : Math.Sin(amount * angle) * inv;
            }
            return new QuaternionD(wa * a.X + wb * b.X, wa * a.Y + wb * b.Y, wa * a.Z + wb * b.Z, wa * a.W + wb * b.W);
        }
    }
}
