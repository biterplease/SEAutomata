using System;

namespace Automata.Core.Geometry
{
    /// <summary>
    /// Single precision quaternion, mirrors VRageMath.Quaternion: the game's oriented boxes store their orientation
    /// as floats, so the moved code keeps the same precision.
    /// </summary>
    public struct Quaternion
    {
        public float X, Y, Z, W;

        public static readonly Quaternion Identity = new Quaternion(0, 0, 0, 1);

        public Quaternion(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }

        public static Quaternion CreateFromRotationMatrix(MatrixD m)
        {
            QuaternionD q = QuaternionD.CreateFromRotationMatrix(m);
            return new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
        }

        /// <summary>The inverse rotation (conjugate over squared length).</summary>
        public static Quaternion Inverse(Quaternion q)
        {
            float inv = 1f / (q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            return new Quaternion(-q.X * inv, -q.Y * inv, -q.Z * inv, q.W * inv);
        }

        public static Quaternion Slerp(Quaternion a, Quaternion b, float amount)
        {
            QuaternionD q = QuaternionD.Slerp(new QuaternionD(a.X, a.Y, a.Z, a.W), new QuaternionD(b.X, b.Y, b.Z, b.W), amount);
            return new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
        }
    }
}
