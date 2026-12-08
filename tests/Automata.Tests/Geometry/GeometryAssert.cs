using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    internal static class GeometryAssert
    {
        public const double Eps = 1e-9;

        public static void Near(Vector3D expected, Vector3D actual, double eps = Eps)
        {
            if (Vector3D.DistanceSquared(expected, actual) > eps * eps)
                Assert.Fail("Expected " + expected + ", got " + actual);
        }

        public static void Near(MatrixD e, MatrixD a, double eps = Eps)
        {
            double[] x = { e.M11, e.M12, e.M13, e.M14, e.M21, e.M22, e.M23, e.M24, e.M31, e.M32, e.M33, e.M34, e.M41, e.M42, e.M43, e.M44 };
            double[] y = { a.M11, a.M12, a.M13, a.M14, a.M21, a.M22, a.M23, a.M24, a.M31, a.M32, a.M33, a.M34, a.M41, a.M42, a.M43, a.M44 };
            for (int i = 0; i < 16; i++)
                Assert.AreEqual(x[i], y[i], eps, "element " + (i / 4 + 1) + "," + (i % 4 + 1));
        }
    }
}
