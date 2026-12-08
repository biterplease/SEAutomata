using System;
using Sandbox.Game.Entities;
using VRage.Voxels;
using VRageMath;
using Automata.Core.Pathfinding.Scene;

namespace Automata.Adapters
{
    /// <summary>
    /// An asteroid's storage for the core's rock checks (main thread, or a search's worker: reads take turns on the buffer;
    /// ThreadStatic isn't whitelisted).
    /// Storage voxel j covers [j, j + 1) m from <see cref="Origin"/> (asteroids aren't rotated).
    /// </summary>
    public sealed class GameVoxelStorage : IVoxelStorage
    {
        private readonly MyVoxelBase voxel;
        private readonly MyStorageData data = new MyStorageData(MyStorageDataTypeFlags.Content);

        public GameVoxelStorage(MyVoxelBase voxel) { this.voxel = voxel; }

        public Vector3D Origin { get { return voxel.PositionLeftBottomCorner - (Vector3D)voxel.StorageMin; } }
        public Vector3I Size { get { return voxel.Storage != null ? voxel.Storage.Size : Vector3I.Zero; } }
        public bool Alive { get { return !voxel.Closed && !voxel.MarkedForClose && voxel.Storage != null; } }

        public void ReadContent(int lod, Vector3I min, Vector3I max, byte[] content)
        {
            VRage.ModAPI.IMyStorage storage = voxel.Storage;   // (the ModAPI interface: the game's own IMyStorage is prohibited)
            Vector3I n = max - min + 1;
            int count = n.X * n.Y * n.Z;
            if (storage == null) { Array.Clear(content, 0, count); return; }
            lock (data)
            {
                data.Resize(n);
                storage.ReadRange(data, MyStorageDataTypeFlags.Content, lod, min, max);
                for (int i = 0; i < count; i++) content[i] = data.Content(i);   // (x fastest, as the core reads it)
            }
        }

        public ContainmentType Intersect(ref BoundingBoxD box)
        {
            VRage.ModAPI.IMyStorage storage = voxel.Storage;
            if (storage == null) return ContainmentType.Disjoint;
            var sb = new BoundingBox((Vector3)box.Min, (Vector3)box.Max);
            return storage.Intersect(ref sb, true);
        }
    }
}
