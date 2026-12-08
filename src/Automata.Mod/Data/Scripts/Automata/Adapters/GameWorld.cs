using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using Automata.Core.Pathfinding.Scene;
using Automata.Core.Pathfinding.World;

namespace Automata.Adapters
{
    /// <summary>
    /// The pathfinder's world services over the game (server, main thread): physics rays, gravity, planets, the frame,
    /// block lookups, owners and worker threads. One per session, next to the <see cref="GameScene"/> it resolves entries in.
    /// </summary>
    public sealed class GameWorld : IPathWorld, IPathStorage
    {
        private readonly GameScene scene;
        private readonly List<IHitInfo> gameHits = new List<IHitInfo>();
        private readonly Dictionary<long, GamePlanet> planets = new Dictionary<long, GamePlanet>();

        public GameWorld(GameScene scene) { this.scene = scene; }

        public int Frame { get { return MyAPIGateway.Session != null ? MyAPIGateway.Session.GameplayFrameCounter : 0; } }
        public bool IsServer { get { return MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer; } }

        public void CastRay(Vector3D from, Vector3D to, List<RayHit> hits)
        {
            hits.Clear();
            gameHits.Clear();
            MyAPIGateway.Physics.CastRay(from, to, gameHits);
            for (int i = 0; i < gameHits.Count; i++)
            {
                var h = gameHits[i];
                var e = h.HitEntity;
                if (e == null) continue;
                var top = e.GetTopMostParent();
                var r = new RayHit { Position = h.Position, Normal = h.Normal, EntityId = top.EntityId };
                var grid = top as IMyCubeGrid;
                if (grid != null) { r.Kind = HitKind.Grid; r.HasPhysics = grid.Physics != null; }
                else if (top is MyVoxelBase) r.Kind = GameScene.IsAsteroid(top) ? HitKind.Asteroid : HitKind.Planet;
                else if (top is IMyCharacter) r.Kind = HitKind.Character;
                else if (top is IMyFloatingObject) r.Kind = HitKind.FloatingObject;
                else r.Kind = HitKind.Other;
                hits.Add(r);
            }
            gameHits.Clear();
        }

        public Vector3D NaturalGravity(Vector3D p)
        {
            float interference;
            return MyAPIGateway.Physics.CalculateNaturalGravityAt(p, out interference);
        }

        public IPlanet ClosestPlanet(Vector3D p)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(p);
            if (planet == null) return null;
            GamePlanet gp;
            if (!planets.TryGetValue(planet.EntityId, out gp) || gp.Planet != planet)
            {
                gp = new GamePlanet(planet);
                planets[planet.EntityId] = gp;
            }
            return gp;
        }

        public SceneBlock BlockAt(SceneEntry grid, Vector3I cell)
        {
            var g = grid != null ? grid.Handle as IMyCubeGrid : null;
            var slim = g != null ? g.GetCubeBlock(cell) : null;
            return slim != null ? scene.BlockOf(grid, slim) : null;
        }

        public SceneEntry EntryOf(long entityId) { return scene.EntryOf(entityId); }

        public void OwnerOf(long blockId, out long player, out long faction)
        {
            player = 0;
            faction = 0;
            IMyEntity e;
            var b = blockId != 0 && MyAPIGateway.Entities.TryGetEntityById(blockId, out e) ? e as IMyCubeBlock : null;
            if (b == null) return;
            player = b.OwnerId;
            var f = player != 0 && MyAPIGateway.Session != null && MyAPIGateway.Session.Factions != null ? MyAPIGateway.Session.Factions.TryGetPlayerFaction(player) : null;
            if (f != null) faction = f.FactionId;
        }

        public bool CanRunParallel { get { return MyAPIGateway.Parallel != null; } }

        public void RunParallel(Action work, Action done) { MyAPIGateway.Parallel.Start(work, done); }

        // ---- IPathStorage: the mod's storage (world: saved with the world; local: per machine) ----
        public bool WorldFileExists(string name) { return MyAPIGateway.Utilities.FileExistsInWorldStorage(name, typeof(GameWorld)); }
        public BinaryReader ReadWorldFile(string name) { return MyAPIGateway.Utilities.ReadBinaryFileInWorldStorage(name, typeof(GameWorld)); }
        public BinaryWriter WriteWorldFile(string name) { return MyAPIGateway.Utilities.WriteBinaryFileInWorldStorage(name, typeof(GameWorld)); }
        public TextWriter WriteLocalFile(string name) { return MyAPIGateway.Utilities.WriteFileInLocalStorage(name, typeof(GameWorld)); }
    }

    /// <summary>A planet for the terrain checks (one per planet, kept by <see cref="GameWorld"/>).</summary>
    public sealed class GamePlanet : IPlanet
    {
        public readonly MyPlanet Planet;

        public GamePlanet(MyPlanet planet) { Planet = planet; }

        public long EntityId { get { return Planet.EntityId; } }
        public string Name { get { return Planet.StorageName; } }
        public Vector3D Center { get { return Planet.PositionComp.GetPosition(); } }
        public double MinimumRadius { get { return Planet.MinimumRadius; } }
        public double AtmosphereRadius { get { return Planet.AtmosphereRadius; } }
        public bool HasAtmosphere { get { return Planet.HasAtmosphere; } }
        public Vector3D GetClosestSurfacePointGlobal(Vector3D p) { return Planet.GetClosestSurfacePointGlobal(ref p); }
        public float GetAirDensity(Vector3D p) { return Planet.GetAirDensity(p); }
    }
}
