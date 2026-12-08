using System;

namespace Automata.Core.Geometry
{
    /// <summary>Mirrors the members of VRageMath.MathHelper the mod uses (float).</summary>
    public static class MathHelper
    {
        public const float Pi = (float)Math.PI;

        public static float Clamp(float value, float min, float max) { return value < min ? min : (value > max ? max : value); }
        public static double Clamp(double value, double min, double max) { return value < min ? min : (value > max ? max : value); }
        public static int Clamp(int value, int min, int max) { return value < min ? min : (value > max ? max : value); }
        public static float ToRadians(float degrees) { return degrees * (Pi / 180f); }
        public static float ToDegrees(float radians) { return radians * (180f / Pi); }
    }

    /// <summary>Mirrors the members of VRageMath.MathHelperD the mod uses (double).</summary>
    public static class MathHelperD
    {
        public const double Pi = Math.PI;

        public static double Clamp(double value, double min, double max) { return value < min ? min : (value > max ? max : value); }
        public static double ToRadians(double degrees) { return degrees * (Math.PI / 180.0); }
        public static double ToDegrees(double radians) { return radians * (180.0 / Math.PI); }
    }
}
