namespace Automata.Core.Geometry
{
    /// <summary>The six grid directions, mirrors VRageMath.Base6Directions (same order and values).</summary>
    public static class Base6Directions
    {
        public enum Direction : byte
        {
            Forward = 0,
            Backward = 1,
            Left = 2,
            Right = 3,
            Up = 4,
            Down = 5
        }

        private static readonly Vector3I[] IntVectors =
        {
            new Vector3I(0, 0, -1), new Vector3I(0, 0, 1), new Vector3I(-1, 0, 0),
            new Vector3I(1, 0, 0), new Vector3I(0, 1, 0), new Vector3I(0, -1, 0)
        };

        public static Vector3I GetIntVector(Direction d) { return IntVectors[(int)d]; }
        public static Vector3I GetIntVector(int d) { return IntVectors[d]; }

        public static Vector3D GetVector(Direction d) { return IntVectors[(int)d]; }

        public static Direction GetOppositeDirection(Direction d) { return (Direction)((int)d ^ 1); }
    }
}
