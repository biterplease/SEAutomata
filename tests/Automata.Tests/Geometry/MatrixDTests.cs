using System;
using Automata.Core.Geometry;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Geometry
{
    [TestClass]
    public class MatrixDTests
    {
        private static MatrixD SomeWorld()
        {
            return MatrixD.CreateWorld(new Vector3D(100, -20, 3.5), new Vector3D(1, 2, -3), new Vector3D(0, 1, 0.25));
        }

        [TestMethod]
        public void CreateWorld_Rows_Match_Arguments()
        {
            var pos = new Vector3D(1, 2, 3);
            MatrixD m = MatrixD.CreateWorld(pos, Vector3D.Right, Vector3D.Up);
            GeometryAssert.Near(Vector3D.Right, m.Forward);
            GeometryAssert.Near(Vector3D.Up, m.Up);
            GeometryAssert.Near(Vector3D.Backward, m.Right);
            GeometryAssert.Near(pos, m.Translation);
        }

        [TestMethod]
        public void CreateWorld_Is_Orthonormal_For_Skewed_Up()
        {
            MatrixD m = SomeWorld();
            Assert.AreEqual(1.0, m.Right.Length(), 1e-12);
            Assert.AreEqual(1.0, m.Up.Length(), 1e-12);
            Assert.AreEqual(1.0, m.Forward.Length(), 1e-12);
            Assert.AreEqual(0.0, Vector3D.Dot(m.Right, m.Up), 1e-12);
            Assert.AreEqual(0.0, Vector3D.Dot(m.Up, m.Forward), 1e-12);
        }

        [TestMethod]
        public void Transform_Then_Inverse_Returns_Point()
        {
            MatrixD m = SomeWorld();
            MatrixD inv = MatrixD.Invert(m);
            var p = new Vector3D(-7, 13, 0.5);
            GeometryAssert.Near(p, Vector3D.Transform(Vector3D.Transform(p, m), inv));
        }

        [TestMethod]
        public void Matrix_Times_Inverse_Is_Identity()
        {
            MatrixD m = SomeWorld();
            m.M12 += 0.3;   // not orthonormal: exercise the general inverse
            GeometryAssert.Near(MatrixD.Identity, m * MatrixD.Invert(m));
        }

        [TestMethod]
        public void TransformNormal_Ignores_Translation()
        {
            MatrixD m = MatrixD.CreateTranslation(new Vector3D(5, 5, 5));
            GeometryAssert.Near(Vector3D.Up, Vector3D.TransformNormal(Vector3D.Up, m));
        }

        [TestMethod]
        public void AxisAngle_Quarter_Turn_About_Up_Turns_Forward_Left()
        {
            MatrixD m = MatrixD.CreateFromAxisAngle(Vector3D.Up, Math.PI / 2);
            GeometryAssert.Near(Vector3D.Left, Vector3D.TransformNormal(Vector3D.Forward, m));
        }

        [TestMethod]
        public void Transpose_Of_Rotation_Is_Inverse()
        {
            MatrixD m = MatrixD.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D(1, 1, 0)), 0.7);
            GeometryAssert.Near(MatrixD.Invert(m), MatrixD.Transpose(m));
        }

        [TestMethod]
        public void Quaternion_Roundtrip_Covers_All_Branches()
        {
            var cases = new[]
            {
                MatrixD.Identity,
                MatrixD.CreateFromAxisAngle(Vector3D.Right, Math.PI),
                MatrixD.CreateFromAxisAngle(Vector3D.Up, Math.PI),
                MatrixD.CreateFromAxisAngle(Vector3D.Backward, Math.PI),
                MatrixD.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D(1, -2, 3)), 2.5),
                SomeWorld()
            };
            foreach (MatrixD m in cases)
            {
                MatrixD rot = m;
                rot.Translation = Vector3D.Zero;
                MatrixD back = MatrixD.CreateFromQuaternion(QuaternionD.CreateFromRotationMatrix(rot));
                GeometryAssert.Near(rot, back);
            }
        }

        [TestMethod]
        public void Slerp_Hits_Ends_And_Midpoint()
        {
            QuaternionD a = QuaternionD.Identity;
            QuaternionD b = QuaternionD.CreateFromRotationMatrix(MatrixD.CreateFromAxisAngle(Vector3D.Up, Math.PI / 2));
            GeometryAssert.Near(MatrixD.Identity, MatrixD.CreateFromQuaternion(QuaternionD.Slerp(a, b, 0)));
            GeometryAssert.Near(MatrixD.CreateFromAxisAngle(Vector3D.Up, Math.PI / 2), MatrixD.CreateFromQuaternion(QuaternionD.Slerp(a, b, 1)));
            GeometryAssert.Near(MatrixD.CreateFromAxisAngle(Vector3D.Up, Math.PI / 4), MatrixD.CreateFromQuaternion(QuaternionD.Slerp(a, b, 0.5)));
        }

        [TestMethod]
        public void Float_Quaternion_Keeps_Float_Precision()
        {
            MatrixD m = MatrixD.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D(1, -2, 3)), 2.5);
            GeometryAssert.Near(m, MatrixD.CreateFromQuaternion(Quaternion.CreateFromRotationMatrix(m)), 1e-6);
        }
    }
}
