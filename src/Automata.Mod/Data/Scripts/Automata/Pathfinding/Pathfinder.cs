using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using Automata.Adapters;
using Automata.Core.Pathfinding;
using Automata.Core.Pathfinding.Scene;
using Automata.Core.Pathfinding.World;
using CoreConfig = Automata.Core.Config;
using CoreLog = Automata.Core.Util.Logging;
using Automata.Util.Logging;

namespace Automata.Pathfinding
{
    /// <summary>
    /// The session's pathfinding (server): the core planner (<see cref="PathfindingManager.Instance"/>) over the game
    /// adapters, the route memory and search queue it owns, and the mod's own lanes and sweep cache. Also the few
    /// conversions the drone needs between the game's objects and the planner's (entries, blocks, instruments).
    /// </summary>
    public static class Pathfinder
    {
        public static PathfindingManager Manager { get { return PathfindingManager.Instance; } }
        public static GameScene Scene { get; private set; }
        public static GameWorld World { get; private set; }
        /// <summary>Directional flight lanes; null on clients.</summary>
        public static FlightLanes Lanes { get; private set; }
        /// <summary>Asteroid area sweeps' orbits; null on clients.</summary>
        public static SweepCache Sweeps { get; private set; }
        private static PathWarmUp warmUp;

        public static void Load(CoreConfig.PathfindingConfig config)
        {
            ConnectCoreLog();
            Scene = new GameScene();
            World = new GameWorld(Scene);
            var pm = new PathfindingManager(config, Scene, World);
            PathfindingManager.Instance = pm;
#if PERF
            RouteStats.Storage = World;
#endif
            bool server = World.IsServer;
            if (server)
            {
                pm.Memory = new RouteMemory(config.PathMemoryMaxNodes, config.PathMemoryMaxAgeHours) { Storage = World };
                pm.Memory.Load(World.Frame);
                Lanes = new FlightLanes(config);
                Lanes.Load(World.Frame);
                Sweeps = new SweepCache();
                Sweeps.Load();
            }
            if (config.PathSearchWorkers > 0 && config.AllowLazyTheta && server)
            {
                pm.Searches = new PathSearchQueue(pm, config);
                warmUp = new PathWarmUp();
                pm.Searches.WarmUpSource = warmUp.Update;
            }
            if (Log.DebugEnabled) Log.Debug("Pathfinding: chain straight line > {0} > {1} > repositioning", "memory", config.AllowLazyTheta ? "Lazy Theta*" : "(Lazy Theta* off)");
        }

        // The core's log lines go to the mod's log, at the server's level; its texts through the game's localization
        private static readonly Dictionary<string, MyStringId> textIds = new Dictionary<string, MyStringId>();

        private static void ConnectCoreLog()
        {
            CoreLog.Log.Sink = new ModLogSink();
            CoreLog.Log.Level = (CoreConfig.LogLevel)(byte)Config.ServerConfig.Instance.Logging.LogLevel;
            CoreLog.Log.Nickname = Util.Nicknames.Of;
            Core.Util.Text.Resolver = key =>
            {
                MyStringId id;
                if (!textIds.TryGetValue(key, out id)) { id = MyStringId.GetOrCompute("{LOC:" + key + "}"); textIds[key] = id; }
                return VRage.MyTexts.GetString(id);
            };
        }

        private sealed class ModLogSink : CoreLog.ILogSink
        {
            public void Write(CoreConfig.LogLevel level, string line)
            {
                switch (level)
                {
                    case CoreConfig.LogLevel.Error: Log.Error("{0}", line); break;
                    case CoreConfig.LogLevel.Warning: Log.Warning("{0}", line); break;
                    case CoreConfig.LogLevel.Debug: Log.Debug("{0}", line); break;
                    case CoreConfig.LogLevel.Info: Log.Info("{0}", line); break;
                    default: Log.Verbose("{0}", line); break;
                }
            }
        }

        /// <summary>Every tick (server and clients): the planner's budgets and scene upkeep.</summary>
        public static void Update()
        {
            var pm = Manager;
            if (pm != null) pm.Update();
        }

        /// <summary>World save: the memory and lanes go to world storage.</summary>
        public static void SaveData()
        {
            var pm = Manager;
            int frame = World != null ? World.Frame : 0;
            if (pm != null && pm.Memory != null) pm.Memory.Save(frame);
            if (Lanes != null) Lanes.Save(frame);
            if (Sweeps != null) Sweeps.Save();
        }

        public static void Unload()
        {
            var pm = Manager;
            if (pm != null) pm.Unload();
            if (Scene != null) Scene.Clear();
            PathfindingManager.Instance = null;
#if PERF
            RouteStats.Storage = null;
#endif
            Scene = null;
            World = null;
            Lanes = null;
            Sweeps = null;
            warmUp = null;
            CoreLog.Log.Sink = null;
            Core.Util.Text.Resolver = null;
        }

        /// <summary>
        /// A route request's lane step: a flight lane of the drone's network that fits start -> goal (FlightLanes.FindLane):
        /// its line appended to 'waypoints'. See FlightLanes.
        /// </summary>
        public static FlightLanes.Join LaneRoute(long owner, long droneId, Vector3D start, Vector3D goal, Vector3D hullHalf, List<Vector3D> waypoints,
                                                 bool chain, out FlightLanes.LaneLeg leg)
        {
            leg = new FlightLanes.LaneLeg { AB = true };
            if (Lanes == null) return FlightLanes.Join.None;
            return Lanes.FindLane(owner, droneId, start, goal, hullHalf, World.Frame, waypoints, chain, out leg);
        }

        #region Conversions (game objects <-> the planner's)
        /// <summary>The planner's entry of a grid or asteroid (null: none, or no obstacle kind).</summary>
        public static SceneEntry Entry(IMyEntity e)
        {
            return e != null && Scene != null ? Scene.EntryOf(e.GetTopMostParent().EntityId) : null;
        }

        /// <summary>The grid of an entry (null: an asteroid, or none).</summary>
        public static IMyCubeGrid GridOf(SceneEntry e) { return e != null ? e.Handle as IMyCubeGrid : null; }

        /// <summary>The game entity of an entry (grid or voxel map).</summary>
        public static IMyEntity EntityOf(SceneEntry e) { return e != null ? e.Handle as IMyEntity : null; }

        /// <summary>The slim block of a planner block.</summary>
        public static IMySlimBlock SlimOf(SceneBlock b) { return b != null ? b.Handle as IMySlimBlock : null; }

        /// <summary>A block's subtype for the logs; blocks with none (the vanilla hangar door): its type.</summary>
        public static string BlockName(IMySlimBlock b)
        {
            if (b == null) return "?";
            var id = b.BlockDefinition.Id;
            return !string.IsNullOrEmpty(id.SubtypeName) ? id.SubtypeName : id.TypeId.ToString().Replace("MyObjectBuilder_", "");
        }

        /// <summary>Functional and switched on (or switched off by the dock routine: 'sleeping', may be null).</summary>
        public static bool InstrumentOn(IMyFunctionalBlock b, List<long> sleeping)
        {
            return b != null && !b.Closed && b.IsFunctional && (b.Enabled || (sleeping != null && sleeping.Contains(b.EntityId)));
        }

        /// <summary>The drone's cameras / sensors as the planner reads them, now ('into' is refilled).</summary>
        public static List<SensorView> Views<T>(List<T> blocks, List<long> sleeping, List<SensorView> into) where T : IMyFunctionalBlock
        {
            into.Clear();
            if (blocks == null) return into;
            for (int i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                if (b == null) continue;
                into.Add(new SensorView { EntityId = b.EntityId, World = b.WorldMatrix, Working = InstrumentOn(b, sleeping), GridId = b.CubeGrid != null ? b.CubeGrid.EntityId : 0 });
            }
            return into;
        }

        /// <summary>The grids' ids ('into' is refilled).</summary>
        public static List<long> Ids(List<IMyCubeGrid> grids, List<long> into)
        {
            into.Clear();
            if (grids != null) for (int i = 0; i < grids.Count; i++) if (grids[i] != null) into.Add(grids[i].EntityId);
            return into;
        }
        #endregion
    }
}

namespace Automata.Pathfinding
{
    /// <summary>
    /// The planner's checks with the game's entity as the answer (the drone works with grids and voxel maps): the core's
    /// own overloads answer with the scene entry, these look its entity up (no cost: the entry carries it).
    /// </summary>
    public static class PathfinderGameExtensions
    {
        public static bool SegmentBlocked(this PathfindingManager pm, ref PathQuery q, Vector3D a, Vector3D b, double skipStart, out Vector3D hit, out IMyEntity hitEntity)
        {
            SceneEntry e;
            bool r = pm.SegmentBlocked(ref q, ref q.Controller, a, b, skipStart, out hit, out e);
            hitEntity = Pathfinder.EntityOf(e);
            return r;
        }

        public static bool SegmentBlocked(this PathfindingManager pm, ref PathQuery q, ref MatrixD attitude, Vector3D a, Vector3D b, double skipStart,
                                          out Vector3D hit, out IMyEntity hitEntity, bool extendPastEnd = true, bool frontBerth = true)
        {
            SceneEntry e;
            bool r = pm.SegmentBlocked(ref q, ref attitude, a, b, skipStart, out hit, out e, extendPastEnd, frontBerth);
            hitEntity = Pathfinder.EntityOf(e);
            return r;
        }

        public static bool EntitiesAhead(this PathfindingManager pm, ref PathQuery q, ref MatrixD attitude, Vector3D from, Vector3D to, out Vector3D hit, out IMyEntity hitEntity,
                                         bool rock = false)
        {
            SceneEntry e;
            bool r = pm.EntitiesAhead(ref q, ref attitude, from, to, out hit, out e, rock);
            hitEntity = Pathfinder.EntityOf(e);
            return r;
        }

        public static bool LegRaysBlocked(this PathfindingManager pm, ref PathQuery q, ref MatrixD attitude, Vector3D from, Vector3D to, out Vector3D hit, out IMyEntity hitEntity)
        {
            SceneEntry e;
            bool r = pm.LegRaysBlocked(ref q, ref attitude, from, to, out hit, out e);
            hitEntity = Pathfinder.EntityOf(e);
            return r;
        }
    }
}
