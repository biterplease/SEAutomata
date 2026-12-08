namespace Automata.Core.Pathfinding.Scene
{
    /// <summary>
    /// A block's real shape in one of its cells (grid axes): empty, the whole cell, or N x N x N voxels (bit
    /// x + N y + N N z). Measured once per block definition, orientation and cell (PathfindingManager.Shapes).
    /// </summary>
    public struct BlockShape
    {
        public const int N = 5;                 // voxels per cell edge (a large block: 0.5 m)
        public const int COUNT = N * N * N;
        public byte Kind;                       // 0 empty, 1 full, 2 voxels
        public ulong Lo, Hi;

        public static BlockShape Full { get { return new BlockShape { Kind = 1 }; } }

        public bool Solid(int bit)
        {
            return bit < 64 ? (Lo & (1UL << bit)) != 0 : (Hi & (1UL << (bit - 64))) != 0;
        }

        public void Set(int bit)
        {
            Kind = 2;
            if (bit < 64) Lo |= 1UL << bit; else Hi |= 1UL << (bit - 64);
        }

        /// <summary>Voxels all set: the whole cell; none: empty.</summary>
        public void Normalise()
        {
            if (Kind != 2) return;
            int n = 0;
            for (int b = 0; b < COUNT; b++) if (Solid(b)) n++;
            if (n == 0) { Kind = 0; Lo = Hi = 0; }
            else if (n == COUNT) { Kind = 1; Lo = Hi = 0; }
        }
    }
}
