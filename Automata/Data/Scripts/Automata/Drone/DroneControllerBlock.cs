using System;
using System.Collections.Generic;
using System.Text;

using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using SpaceEngineers.Game.ModAPI;
using VRage.Game.Components;
using VRage.ModAPI;
using VRage.Game.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;

using Automata.Util.Logging;
using Automata.Pathfinding;
using Automata.Util;
using Automata.VirtualNetwork;
using Automata.Network;
using Sandbox.Definitions;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game;
using VRage.Utils;
using VRage.Game.ObjectBuilders.ComponentSystem;
using Automata.Util.Strings;
using BlendTypeEnum = VRageRender.MyBillboard.BlendTypeEnum;

using Automata.Core.Pathfinding;
using Automata.Core.Pathfinding.Scene;
using Automata.Core.Pathfinding.World;

namespace Automata.Drone
{
    // No [MyComponentType]: the saved component is keyed "MyGameLogicComponent" and must resolve to the entity's GameLogic
    // slot on load. Mapping it to this type made MyComponentContainer.Deserialize look for a component that doesn't
    // exist, create a null one and crash the world load.
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_RemoteControl), false,
        "AutomataSmallDroneController",
        "AutomataLargeDroneController")]
    public partial class DroneControllerBlock : MyGameLogicComponent, IDebugDrawable, INicknamed
    {

        private struct FlightState
        {
            public MatrixD WorldMatrix, WorldMatrixToLocal; // WorldToLocal = transpose; use with TransformNormal only
            public Vector3D Position, LinearVelocity, AngularVelocity, Gravity, GravityUp;
            public Vector3D FrameVelocity;      // velocity of the order's anchor grid at the drone (zero when not anchored)
            public Vector3D RelativeVelocity;   // LinearVelocity - FrameVelocity
            public bool InGravity;
        }
        public struct ToolMount
        {
            public IMyCubeBlock Block;
            public Vector3D LocalPoint;     // working point, controller-local
            public Vector3D LocalForward, LocalUp;
            public double WorkRadius;       // welder/grinder/drill sphere; 0 for connectors
            public bool CanConnect;         // connector with a "connector" dummy (ejectors have none)
            public bool SmallConnector;     // small connectors only lock to small connectors
        }
        private ToolMount welderMount, grinderMount, drillMount;
        public const int MOUNT_NONE = int.MinValue, MOUNT_WELDER = -1, MOUNT_GRINDER = -2, MOUNT_DRILL = -3;
        private const double TOOL_REACH_FRACTION = 0.9;   // target sits this far out on the work sphere (1 = surface)
        private static readonly Dictionary<string, IMyModelDummy> dummyCache = new Dictionary<string, IMyModelDummy>();
        private readonly List<ToolMount> connectorMounts = new List<ToolMount>();
        private FlightState flightState;
        private IMyUtilitiesDelegate utilitiesDelegate;
        private IMySessionDelegate sessionDelegate;


        private long _entityId;
        private IMyEntity entity;
        private IMyCubeBlock block;
        private readonly List<IMyCubeGrid> _gridCache = new List<IMyCubeGrid>();
        private readonly List<IMySlimBlock> _blockCache = new List<IMySlimBlock>();

        private TerminalDisplayManager terminalLogger;

        
        private DroneControllerSettings settings;
        private Capabilities capabilities;
        private string errorReason;                        // why the drone is in State.Error (LCD alert line)
        private readonly StringBuilder sb = new StringBuilder(64);
        private State currentState = State.Initializing;
        private bool initialized = false;
        private string lastHullLogged;   // debug: the hull line last logged
        private string lastFlightLogged; // debug: the flight capability line last logged
        private string lastParkNote;     // the park-mode warning last reported

        // Instruments the pathfinder counts (on, or switched off by the dock routine)
        private int CountOn<T>(List<T> blocks) where T : class, IMyFunctionalBlock
        {
            int n = 0;
            var asleep = settings != null ? settings.SleepingBlockIds : null;
            for (int i = 0; i < blocks.Count; i++) if (Pathfinding.Pathfinder.InstrumentOn(blocks[i], asleep)) n++;
            return n;
        }
        private readonly int[] thrusterBaseline = new int[6];   // functional thrusters per direction, as built / docked
        private string damageNote, lastDamageNote;             // partial thruster loss (reported once per change)

        private IMyShipController shipController;
        private IMyShipWelder welder;
        private IMyShipGrinder grinder;
        private IMyShipDrill drill;          // the one the bore is aimed with (drillMount)
        private readonly List<IMyShipDrill> drills = new List<IMyShipDrill>();   // all of them: switched together
        private IMyOreDetector oreDetector;   // first functional one (ore survey, mining)
        public IMyRadioAntenna primaryAntenna;
        private readonly List<IMySensorBlock> sensors = new List<IMySensorBlock>();
        private readonly List<IMyCameraBlock> cameraBlocks = new List<IMyCameraBlock>();   // pathfinding "eyes" (simulated)
        private readonly List<IMyShipConnector> connectors = new List<IMyShipConnector>();
        private readonly List<IMyLandingGear> landingGears = new List<IMyLandingGear>();
        private struct GyroMapping
        {
            public IMyGyro Gyro;
            public int PitchSrc, YawSrc, RollSrc;
            public int PitchSign, YawSign, RollSign;
        }
        private readonly List<GyroMapping> gyroscopes = new List<GyroMapping>();
        // Controller-local axes, in command order: pitch = Right (+X), yaw = Up (+Y), roll = Backward (+Z)
        private static readonly Base6Directions.Direction[] ControllerAxes =
        {
            Base6Directions.Direction.Right, Base6Directions.Direction.Up, Base6Directions.Direction.Backward
        };
        private readonly List<IMyThrust>[] hydrogenThrusters = new List<IMyThrust>[6];
        private readonly List<IMyThrust>[] atmoThrusters = new List<IMyThrust>[6];
        private readonly List<IMyThrust>[] ionThrusters = new List<IMyThrust>[6];
        // cache to prevent recalculating every time
        private readonly List<IMyThrust>[] allThrusters = new List<IMyThrust>[6];

        private ThrustProfile combinedThrustProfile;
        private readonly List<IMyGasTank> hydrogenTanks = new List<IMyGasTank>();
        private readonly List<IMyBatteryBlock> batteries = new List<IMyBatteryBlock>();
        private readonly List<IMyCargoContainer> cargoContainers = new List<IMyCargoContainer>();

        private float physicalMass = 0.0f;
        private float baseMass = 0.0f;

        private Queue<Orchestrator.Task> taskQueue = new Queue<Orchestrator.Task>();

        #region Fields - Power Monitoring
        private bool needsHydrogenRefuel = false;
        private bool needsBatteryRecharge = false;
        public float currentH2Level = 100f;
        public float currentBatteryLevel = 100f;
        #endregion

        #region Server-Imperative settings
        #region Timing
        private int POWER_CHECK_INTERVAL_MIN_TICKS = 300;// 5 second default
        private int COMPONENT_CHECK_INTERVAL_MIN_TICKS = 3600; // 60 second default;
        #endregion
        private int lastComponentCheckFrame = 0;
        #endregion
        
        #region Fields - Navigation
        private List<Vector3D> currentPath = new List<Vector3D>();
        // private PathfindingManager pathfindingManager;
        private FlightOrder activeFlightOrder;
        private Vector3D? navDebugTarget;
        private Vector3D? navDebugTargetApproachFrom;
        private bool navDebugApproachInvalid;    // text in "Approach from" that isn't a GPS / coordinates
        // Custom nav (terminal, this machine; not saved): the route's entries, each a target and the point to approach it from
        private readonly List<KeyValuePair<Vector3D, Vector3D?>> customNav = new List<KeyValuePair<Vector3D, Vector3D?>>();
        // ...and the drone's attitude (forward, up) where each was recorded (zero: typed in, none)
        private readonly List<KeyValuePair<Vector3D, Vector3D>> customNavAtt = new List<KeyValuePair<Vector3D, Vector3D>>();
        // ...and each one's number (kept: removing some doesn't renumber the rest), the ones selected
        private readonly List<int> customNavIds = new List<int>();
        private readonly HashSet<int> customNavSel = new HashSet<int>();
        private int customNavNext = 1;

        // Leg chaining (pathfinding hand-over): the manager answers NextLegRequested by calling EnqueueLeg().
        public event Action<DroneControllerBlock> NextLegRequested;
        private FlightOrder nextLeg;
        private bool nextLegRequested;
        private readonly Queue<FlightOrder> queuedLegs = new Queue<FlightOrder>();
        private FlightOrder lastQueuedLeg;
        private Vector3D legDir;          // current leg, written by ComputeApproachVelocity
        private double legRemaining;
        private bool legPassed;
        private bool arrivalReported;     // "arrived" logged once per order

        // Relative navigation
        private IMyTerminalBlock anchorBlock;   // resolved anchor of the active order
        private IMyEntity followEntity;         // resolved entity of the active escort order (FlightOrder.FollowEntityId)

        // Hull box of the whole mechanical grid group, controller frame (for pathfinding ray bundles / clearance)
        private BoundingBoxD localHullBox = BoundingBoxD.CreateInvalid();

        // Home connector / observation area
        private IMyShipConnector homeConnector;
        private int homeConnectorCheckedFrame;
        private int observationDrawStartFrame;
        public const double OBSERVATION_UNIT = 2.5;                    // m per observation-area block (large grid cube)
        public const int OBSERVATION_SIZE_MIN = 1;
        public const int OBSERVATION_SIZE_MAX = 10;
        public const int OBSERVATION_OFFSET_MAX = 15;   // blocks
        private const float OBSERVATION_GRID_CELL = 2.5f;              // m, grid spacing drawn on the area faces
        private static readonly MyStringId DrawMaterial = MyStringId.GetOrCompute("Square");

        // Debug: place mount / relative navigation
        private int debugMountSelection = MOUNT_NONE;
        private Vector3D? debugMountTarget;
        private long debugAnchorId;
        private Vector3D? debugRelativeOffset;

        private bool gyroOverrideActive = false;
        private bool thrustOverridesActive = false;

        private const double Kp = 1.0d;
        private double integralForward = 0.0;
        private double integralUp = 0.0;
        private double integralRight = 0.0;
        private const double INTEGRAL_GAIN = 0.1d;   // Ki — start small, tune up until drift disappears without overshoot
        private const double INTEGRAL_MAX = 0.5d;     // anti-windup clamp, same units as the *GAIN term it's added to
        private const double INTEGRAL_MAX_BORING = 2.0d;   // boring: the rock pushes steadily (drill reaction, wall contact)
        private const double FINAL_LEG    = 10.0;  // m: last stretch at ApproachSpeed; orientation must be settled here
        private const double XT_GAIN      = 0.5;   // 1/s: sideways correction speed per metre off the line
        // Strict orders (docking, corridors): a stiffer pull onto the line, plus an integral that takes out a steady
        // offset (thrust imbalance, gravity, a moving base) the proportional part alone settles with
        private const double XT_GAIN_STRICT = 1.2;      // 1/s
        private const double XT_MIN_STRICT = 0.15;      // m/s: back to a strict line from beyond its tolerance, at least
        private const double XT_INTEGRAL_GAIN = 0.4;    // (m/s) per (m·s)
        private const double XT_INTEGRAL_MAX = 0.3;     // m/s
        private Vector3D xtIntegral;
        private FlightOrder xtIntegralOrder;
        private const double XT_CAPTURE   = 1.0;   // m: counts as "on the line"
        private const double TRANS_BRAKE  = 0.5;   // fraction of available accel used to plan the stop
        private const double TRANS_LINEAR = 1.0;   // m: linear zone near the target
        private const double ORIENT_GATE  = 0.05;  // rad (~3°): max orientation error allowed on the final leg
        private const double ARRIVE_SPEED = 0.1;   // m/s
        private const double LOOSE_ARRIVE_SPEED = 0.3;   // m/s: route legs, back-outs (FlightOrder.LooseArrival)
        private const double LOOSE_ORIENT_GATE = 0.17;   // rad (~10°): same
        private const double FINAL_SLOW_ZONE = 3.0;      // m: FinalSpeed only this close (a braking curve beyond)
        private const double MAX_DESCENT_SPEED = 10.0;   // m/s along gravity
        // Orders of a job (construction order: work sites, routes to them, docks): the stop is planned with less of the
        // available accel than the command may change by (a reserve for lag, a heavier load, a thruster that gives less),
        // with a margin of distance, a ramp that keeps the last metres slow, and a full-power brake when it runs past the curve
        private const double JOB_BRAKE         = 0.3;    // fraction of available accel the stop is planned with (TRANS_BRAKE 0.5)
        private const double JOB_STOP_LAG      = 0.3;    // s of travel kept in front of the stop point (speed x this: no margin left at a standstill)
        private const double JOB_RAMP          = 0.45;   // 1/s: speed at most this x the distance left (+ final speed), stopping
        private const double JOB_BRAKE_OVER    = 0.4;    // m/s over the curve: the command may then change by EMERGENCY_FRACTION
        private const double EMERGENCY_FRACTION = 0.9;   // share of available accel for the command while over the curve
        private bool overCurve;                          // set by ComputeApproachVelocity, read by RateLimitCommand
        private double diagAlong, diagGate;              // last speed profile / gate (stall diagnostics)
        // Space, a watched route leg whose direction no working camera looks along: the drone turns to face it before it
        // picks up speed (a stretch nothing sees is assumed clear: leaving a dock sideways to the cameras, it flew into the station)
        private const double FACE_SEEN_MIN = 30;         // m of sight along the leg wanted before it moves (short legs: their length)
        private const int FACE_HOLD_TICKS = 6 * 60;      // at most this long per leg (cameras that never face it, a blind drone: on as before)
        private FlightOrder faceOrder;
        private int faceTicks, faceCheck;
        private bool faceSeen = true;
        private Vector3D commandedVelocity;              // rate-limited velocity command
        #endregion

        #region Field - rotation
        private Vector3D lastAngularVelocity;
        private double rotAlphaEstimate = 0.5;
        private double lastBoxAlpha = 0;
        private Vector3D orientationTarget;
        private Vector3D orientationTargetDebug;
        private bool orientationTargetSet;
        private const double ROT_MAX_SPEED    = 1.0;   // rad/s, keep below the gyro/world angular speed cap
        private const double ROT_FLIP_ANGLE   = 2.8;   // rad (~160°): from here the rotation keeps its side
        private Vector3D lastRotAxis;                  // world axis of the rotation under way (zero: none)
        private double lastDesiredRotSpeed;            // rad/s last asked of the gyros (debug)
        private const double ROT_BRAKE_FACTOR = 0.2;   // plan the stop using 20% of α, to absorb lag and estimation error
        private const double ROT_LINEAR_ZONE  = 0.02;  // rad (~1.1°): switch to linear near the target, since √ is too steep near zero
        private const double ROT_DONE_ANGLE   = 0.01;  // rad (~0.6°)
        private const double ROT_DONE_SPEED   = 0.02;  // rad/s
        private const double GYRO_SIGN        = -1.0;   // one global sign, see test 2
        #endregion

        public DroneControllerBlock(){
            this.utilitiesDelegate = new MyUtilitiesDelegate();
            // this.settings = settings ?? new DroneControllerSettings();
            // this.operationMode = settings.OperationMode;
            this.utilitiesDelegate = utilitiesDelegate ?? new MyUtilitiesDelegate();
            this.sessionDelegate = sessionDelegate ?? new MySessionDelegate();

            foreach (Base6Directions.Direction dir in Enum.GetValues(typeof(Base6Directions.Direction)))
            {
                ionThrusters[(int)dir] = new List<IMyThrust>();
                atmoThrusters[(int)dir] = new List<IMyThrust>();
                hydrogenThrusters[(int)dir] = new List<IMyThrust>();
                allThrusters[(int)dir] = new List<IMyThrust>();
            }          
        }

        #region Core API Lifecycle
        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            entity = Entity;
            if (Entity.Storage == null)
                Entity.Storage = new MyModStorageComponent();
            block = (IMyCubeBlock)Entity;
            NeedsUpdate |= MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            base.UpdateOnceBeforeFrame();
            DroneControllerTerminalControls.DoOnce(ModContext);
            
            if (block?.CubeGrid?.Physics == null)
                return;

            // EACH_FRAME is switched on only while flying / holding (UpdateFrameSubscription)
            NeedsUpdate |= MyEntityUpdateEnum.EACH_10TH_FRAME;
            NeedsUpdate |= MyEntityUpdateEnum.EACH_100TH_FRAME;
        }

        public override void UpdateBeforeSimulation()
        {
            base.UpdateBeforeSimulation();
            try
            {
                if (!initialized || !IsServer)     // flight control is server-side only
                    return;
                if (!settings.IsEnabled)
                {
                    // AI off: hands off; the game's own dampeners hold the drone where it is
                    if (thrustOverridesActive) ClearAllThrustOverrides();
                    if (gyroOverrideActive) ReleaseGyroscopes();
                    return;
                }
                if (currentState == State.Error)
                {
                    // Lost what it needs (damage): hands off until repaired
                    if (thrustOverridesActive) ClearAllThrustOverrides();
                    if (gyroOverrideActive) ReleaseGyroscopes();
                    return;
                }
                // Economy flight coasting (EcoMaybeRest) or holding on the dampeners (Hold.cs): the flight tick rests
                if (EcoResting() || DampenerHolding()) { flightTickSkipped = true; return; }
                CaptureFlightState();
                if (flightTickSkipped)
                {
                    // Back from a rest: the per-tick differences (thrust gains, gyro α) and the rate-limited command start
                    // from now, not from ticks ago
                    flightTickSkipped = false;
                    lastLinearVelocity = flightState.LinearVelocity;
                    lastAngularVelocity = flightState.AngularVelocity;
                    commandedVelocity = flightState.LinearVelocity;
                }
                if (activeFlightOrder != null && !RefreshAnchoredOrder(activeFlightOrder))
                {
                    Report(MyStrings.Drone_NavAnchorLostOrderCancelled);
                    ClearFlightOrder();
                }
                if (preflightStage != 0)
                {
                    UpdatePreflight();                 // waking up from dock / landing: flight on hold
                    if (preflightStage != 0) return;
                }
                if (activeFlightOrder == null && isParked)
                {
                    // Docked / landed and idle: hands off, systems may be asleep
                    if (thrustOverridesActive) ClearAllThrustOverrides();
                    if (gyroOverrideActive) ReleaseGyroscopes();
                    return;
                }
                // (not while boring: the rock pushing on the drone isn't the thrusters' doing - gains learnt in contact
                // over- / under-drive them once it is out)
                if (thrustOverridesActive && !boring)
                    LearnThrustGains();
                else
                    lastLinearVelocity = flightState.LinearVelocity;
                double orientationError = 0;
                bool orienting = false;
                Vector3D fwd, up;
                ecoActive = false;
                if (activeFlightOrder != null)
                {
                    BuildOrderFrame(activeFlightOrder, out fwd, out up);
                    ecoActive = EconomyAttitude(activeFlightOrder, ref fwd, ref up);   // economy flight: the burn / flip attitude
                    Vector3D orderFwd = fwd, orderUp = up;
                    bool wiggling = !ecoActive && UnstickWiggle(ref fwd, ref up);
                    UpdateOrientation(ref fwd, ref up, out orientationError);
                    if (wiggling) orientationError = AngleOff(ref orderFwd, ref orderUp);   // the order's gates go by its own attitude
                    orienting = true;
                }
                else if (orientationTargetSet)
                {
                    BuildAimFrame(ref orientationTarget, out fwd, out up);
                    if (UpdateOrientation(ref fwd, ref up, out orientationError))
                    {
                        orientationTargetSet = false;
                        orientationTarget = Vector3D.Zero;
                    }
                    orienting = true;
                }
                if (!orienting && gyroOverrideActive)
                    ReleaseGyroscopes();

                if (activeFlightOrder != null)
                {
                    FlightOrder o = activeFlightOrder;
                    if (ecoActive)
                    {
                        ComputeApproachVelocity(o, orientationError);   // only for its leg bookkeeping (legPassed, legDir...: the chaining)
                        EconomyTranslate(o);
                        pushBlockedTicks = 0;
                    }
                    else
                    {
                        // Shared site: holding still for another drone (UpdateSharedSite10), the order waits
                        Vector3D v = RateLimitCommand(siteYielding || boreHold ? flightState.FrameVelocity : ComputeApproachVelocity(o, orientationError));
                        UpdateTranslation(ref v);
                        WatchPush(v - flightState.FrameVelocity);
                    }
                    KeepPhysicsAwake();
                    if (!siteYielding && !boreHold) AdvanceFlightPhase(o, orientationError);

                    Vector3D rWorld = Vector3D.TransformNormal(o.ReferenceOffset.ToVector3D(), flightState.WorldMatrix);
                    double tol = o.ArrivalTolerance;
                    double arriveSpeed = o.LooseArrival ? LOOSE_ARRIVE_SPEED : ARRIVE_SPEED;
                    o.Arrived = o.Phase == FlightPhase.Approach
                        && Vector3D.DistanceSquared(flightState.Position + rWorld, o.Target.ToVector3D()) < tol * tol
                        && flightState.RelativeVelocity.LengthSquared() < arriveSpeed * arriveSpeed
                        && orientationError < (o.LooseArrival ? LOOSE_ORIENT_GATE : ORIENT_GATE);
                    if (o.Arrived && !arrivalReported && nextLeg == null && queuedLegs.Count == 0 && dockingHomeId == 0)
                    {
                        arrivalReported = true;
                        Report(MyStrings.Drone_NavArrived);
                        SetState(State.Standby);
                    }
                    UpdateLegChaining(o);
                    if (ecoActive && ReferenceEquals(activeFlightOrder, o)) EcoMaybeRest(o, orientationError);
                    else if (!ecoActive) MaybeDampenerHold(o, orientationError);
                }
                else if (thrustOverridesActive)
                {
                    ClearAllThrustOverrides();
                }
            }
            catch (Exception ex)
            {
                Log.Error("IAIDroneControllerBlock {0}: UpdateBeforeSimulation error: {1}", Entity.EntityId, ex);
            }
        }

        public override void UpdateBeforeSimulation10()
        {
            base.UpdateBeforeSimulation10();
            try
            {
                if (!initialized)
                {
                    // Not ready (e.g. still being built): retry every INIT_RETRY_EVERY calls, not every 10 ticks
                    if (initRetryCountdown > 0) { initRetryCountdown--; return; }
                    initRetryCountdown = INIT_RETRY_EVERY - 1;
                    Initialize();
                    if (!initialized && IsServer && settings != null) display.Flush(settings);   // show why (header alert)
                    return;
                }
                FlushSettingSync();
                RecordWaypoints10();   // custom nav recording (the player's machine)
                if (IsServer) SendNavigationRoutes();
                if (!IsServer)
                {
                    CaptureFlightState();   // clients: UI only (load writer, draw)
                    return;
                }
                if (preflightStage == 0)
                    isParked = IsParkedNow();
                if (!frameUpdatesOn || EcoResting() || holdActive)
                    CaptureFlightState();          // keep a recent snapshot for UI / monitoring while idle (or resting / holding)
                CheckHoldDrift();
                if (settings.IsEnabled)
                {
                    // Gears are off in flight (switched on only for a park landing)
                    if (activeFlightOrder != null && preflightStage == 0 && dockingHomeId == 0) KeepGearsOff();
                    UpdateParking10();
                    UpdateConnectorPower();
                    CheckLegStart();
                    UpdateRouteWatch();
                    UpdateFreeFlightWatch();
                    RecordFlight10();
                    RecordTrail10();
                    UpdateRecovery10();
                    UpdateLanes10();
                    UpdateDocking();
                    UpdatePendingRoute10();
                    UpdateConstruction10();
                    UpdateSharedSite10();
                    UpdateCombat10();
                    UpdateTaskScan10();
                    UpdateSurvey10();
                }
                UpdateFrameSubscription();
                // Stop countdown in the header: once a second
                int stopLeft = StopRemainingSeconds();
                if (stopLeft != shownStopSeconds)
                {
                    shownStopSeconds = stopLeft;
                    UpdateAlert();
                }
                display.Flush(settings);
            }
            catch (Exception ex)
            {
                Log.Error("DroneControllerBlock {0}: UpdateBeforeSimulation10 error: {1}", Entity.EntityId, ex);
            }
        }

        public override void UpdateBeforeSimulation100()
        {
            base.UpdateBeforeSimulation100();
            try
            {
                if (!initialized)
                    return;
                UpdateGravity();
                if (!IsServer)
                {
                    // clients: keep the block lists (terminal) and thrust figures (load labels) current, nothing else
                    combinedThrustProfile = CalculateThrustProfile(shipController, physicalMass, allThrusters);
                    if (capabilitiesDirty || sessionDelegate.GameplayFrameCounter - lastComponentCheckFrame > COMPONENT_CHECK_INTERVAL_MIN_TICKS)
                    {
                        lastComponentCheckFrame = sessionDelegate.GameplayFrameCounter;
                        capabilitiesDirty = false;
                        CheckCapabilities();
                    }
                    return;
                }
                bool flying = frameUpdatesOn && !isParked && preflightStage == 0;
                if (flying)
                    UpdateMass();                   // cargo can change while working; idle / docked drones are re-measured at pre-flight
                if (!isParked)
                    combinedThrustProfile = CalculateThrustProfile(shipController, physicalMass, allThrusters);
                if (settings.IsEnabled) UpdatePowerGuard();   // out in the field without power to fly: stopped, checked at a low rate
                MonitorPower();                     // levels for the header always; acts only with the AI on
                FlushJobReports();                  // outcomes of orchestrator jobs not heard yet
                FlushAlerts();                      // chat lines for the orchestrator not taken yet
                SendJobKeepalive();                 // still on a construction / mining job: its announcer keeps it
                PublishSurveys();                   // ore scans waiting for a surveyor in range
                if (settings.IsEnabled)
                {
                    ReportThrustGains();
                    CheckLoad();
                    UpdateConstruction100();
                    GuardCollectors();
                    UpdateOrchestratorJobs();
                    ClearWhenIdle();
                    ReturnWhenIdle();
                    // Ownership / range can change mid-flight: re-validate the anchor at a low rate
                    if (anchorBlock != null && activeFlightOrder != null && activeFlightOrder.AnchorEntityId != 0
                        && AnchorDirectory.Resolve(block, activeFlightOrder.AnchorEntityId) == null)
                    {
                        Report(MyStrings.Drone_NavAnchorNoLongerAvailable);
                        ClearFlightOrder();
                    }
                }
                UpdateAlert();
                if (IsServer) FlushSettingsStorage();
                // Full block rescan: when blocks were added / removed (event-driven), else every ComponentCheckInterval
                var currentFrame = sessionDelegate.GameplayFrameCounter;
                if (capabilitiesDirty || currentFrame - lastComponentCheckFrame > COMPONENT_CHECK_INTERVAL_MIN_TICKS)
                {
                    lastComponentCheckFrame = currentFrame;
                    capabilitiesDirty = false;
                    CheckCapabilities();
                }
                // SaveSettings();
            }
            catch (Exception ex)
            {
                Log.Error("IAIDroneControllerBlock {0}: UpdateBeforeSimulation100 error: {1}", Entity.EntityId, ex);
            }
        }

        public override void MarkForClose()
        {
            try
            {
                HideNavGps();
                UnregisterDrone(this);
                if (IsServer)
                {
                    ReleaseConnectorClaims();
                    ForgetParkedSpot();
                    Shutdown();
                    // Controller removed (ground down, replaced), not the whole grid: leave the ship flyable
                    var cb = Entity as IMyCubeBlock;
                    if (cb != null && cb.CubeGrid != null && !cb.CubeGrid.MarkedForClose && settings != null)
                    {
                        WakeSystems();
                        RestoreConnectors();
                    }
                    var queue = AutomataSession.GetMessageQueue();
                    if (queue != null) queue.ReaderClosed(_entityId);
                }
                UnsubscribeGridEvents();
                if (AutomataSession.Instance != null)
                {
                    AutomataSession.Instance.Anchors.Forget(Entity.EntityId);
                    AutomataSession.Instance.RequestDraw(this, false);
                }

            }
            catch (Exception ex)
            {
                Log.Error("IAIDroneControllerBlock MarkForClose error: {0}", ex);
            }
            base.MarkForClose();
        }
        #endregion

        #region State load/save
        // Settings are serialized only when the game builds this block's object builder (world save, streaming,
        // blueprint copy): setters just mark them dirty. SaveSettings() keeps its name so call sites don't change.
        private bool settingsDirty;
        private string loadedSettingsData;   // from Deserialize, consumed by LoadSettings

        private void SaveSettings()
        {
            settingsDirty = true;
        }

        /// <summary>
        /// Changed settings into Entity.Storage: at world save (IsSerialized) and, on the server, every 100 ticks, so
        /// players who join later get the current settings with the entity (not the last save's).
        /// </summary>
        private void FlushSettingsStorage()
        {
            try
            {
                if (settings == null || !settingsDirty || Entity == null) return;
                if (Entity.Storage == null)
                    Entity.Storage = new MyModStorageComponent();
                Entity.Storage.SetValue(AutomataSession.MOD_GUID, SaveText());
                settingsDirty = false;
            }
            catch (Exception ex)
            {
                Log.Error("DroneControllerBlock {0}: settings storage error: {1}", Entity?.EntityId, ex);
            }
        }

        /// <summary>
        /// The drone's save struct (<see cref="DroneSaveData"/>): settings, and on the server its job, operating state and
        /// messages in flight (saved data not applied yet is passed through).
        /// </summary>
        private string SaveText()
        {
            var data = new DroneSaveData { Settings = settings, EntityId = Entity.EntityId };
            if (IsServer)
            {
                if (initialized && savedSave == null)
                {
                    data.Job = CaptureJobState();
                    data.Operating = CaptureOperatingState();
                    data.Combat = CaptureCombatState();
                }
                else if (savedSave != null)
                {
                    data.Job = savedSave.Job;
                    data.Operating = savedSave.Operating;
                    data.Combat = savedSave.Combat;
                }
            }
            return Util.BlockSave.ToText(data);
        }

        // Called before Serialize whenever the object builder is built. Also mirrors the data into Entity.Storage:
        // the documented streamed-to-clients path, and a fallback if the custom component is ever dropped
        // (e.g. several mods' gamelogic merged into a composite component).
        public override bool IsSerialized()
        {
            settingsDirty = true;   // the whole save struct (job, operating state) is current at every save
            FlushSettingsStorage();
            // Only when this is the block's sole gamelogic: a composite (another mod's gamelogic on the same block)
            // cannot be matched back on load. Entity.Storage carries the settings then.
            return Entity != null && Entity.GameLogic == this;
        }

        public override MyObjectBuilder_ComponentBase Serialize(bool copy = false)
        {
            string data = null;
            try
            {
                // Not initialized yet (e.g. never had physics): hand back what was loaded, don't lose it
                data = settings != null ? SaveText() : loadedSettingsData;
            }
            catch (Exception ex)
            {
                Log.Error("DroneControllerBlock {0}: Serialize error: {1}", Entity?.EntityId, ex);
            }
            return new MyObjectBuilder_ModCustomComponent
            {
                CustomModData = data ?? "",
                ComponentType = nameof(DroneControllerBlock),
                SubtypeName = nameof(DroneControllerBlock),
                RemoveExistingComponentOnNewInsert = false,
            };
        }

        public override void Deserialize(MyObjectBuilder_ComponentBase ob)
        {
            var custom = ob as MyObjectBuilder_ModCustomComponent;
            if (custom != null && !string.IsNullOrEmpty(custom.CustomModData))
                loadedSettingsData = custom.CustomModData;
        }

        // Custom component data first, then Entity.Storage (older saves), then defaults
        private void LoadSettings()
        {
            try
            {
                string base64Data = loadedSettingsData;
                if (string.IsNullOrEmpty(base64Data) && Entity?.Storage != null)
                    Entity.Storage.TryGetValue(AutomataSession.MOD_GUID, out base64Data);
                if (string.IsNullOrEmpty(base64Data))
                {
                    settings = new DroneControllerSettings();
                    MigrateSettings();   // new drones get the defaults it adds (stone ignored...) too
                    return;
                }
                if (base64Data.StartsWith(Util.BlockSave.PREFIX, StringComparison.Ordinal))
                {
                    var data = Util.BlockSave.FromText<DroneSaveData>(base64Data, Entity.EntityId);
                    settings = data != null && data.Settings != null ? data.Settings : new DroneControllerSettings();
                    if (data != null && IsServer && (data.Job != null || data.Operating != null || data.Combat != null)
                        && Util.BlockSave.OwnState(data.EntityId, Entity.EntityId, "Drone"))
                    {
                        data.Settings = null;
                        savedSave = data;   // applied once the drone is set up (ResumeSaved)
                    }
                }
                else   // older saves: settings only
                    settings = MyAPIGateway.Utilities.SerializeFromBinary<DroneControllerSettings>(Convert.FromBase64String(base64Data))
                               ?? new DroneControllerSettings();
                loadedSettingsData = null;
            }
            catch (Exception ex)
            {
                Log.Error("DroneControllerBlock {0}: LoadSettings error: {1}", Entity?.EntityId, ex);
                // Fallback to safe default settings on deserialization failure to prevent null references
                settings = new DroneControllerSettings(); 
            }
            MigrateSettings();
        }

        // Older settings: the "Combat handover" operation mode became the Combat drone profile managed by an orchestrator;
        // ranges clamped to the current limits
        private string lastMineNote, lastCollectorNote;

        private void MigrateSettings()
        {
            if (settings == null) return;
            if (settings.OperationMode == OperationMode.CombatHandover)
            {
                settings.OperationMode = OperationMode.ManagedByOrchestrator;
                settings.BehaviourProfile = BehaviourProfile.IsCombatDrone;
                if (Log.DebugEnabled) Log.Debug("Drone {0}: 'Combat handover' mode migrated: managed by orchestrator, Combat drone profile", Entity != null ? Entity.EntityId : 0);
            }
            settings.CombatHandoverDistance = MathHelper.Clamp(settings.CombatHandoverDistance, COMBAT_HANDOVER_MIN, COMBAT_HANDOVER_MAX);
            settings.AutoLaunchRadius = MathHelper.Clamp(settings.AutoLaunchRadius, 0f, AUTO_LAUNCH_RADIUS_MAX);
            settings.EscortFollowDistance = MathHelper.Clamp(settings.EscortFollowDistance, ESCORT_FOLLOW_MIN, ESCORT_FOLLOW_MAX);
            // Saved before the setting existed: 0 (ProtoBuf default) -> the default radius
            if (settings.LocalJobRadius <= 0) settings.LocalJobRadius = 15000f;
            settings.LocalJobRadius = MathHelper.Clamp(settings.LocalJobRadius, LOCAL_JOB_RADIUS_MIN, LOCAL_JOB_RADIUS_MAX);
            // Stone is ignored by default (once: a player who takes it off the list keeps it off)
            if (!settings.StoneIgnoreDefaulted)
            {
                if (settings.IgnoredOres == null) settings.IgnoredOres = new List<string>();
                if (!settings.IgnoredOres.Contains(Automata.Mining.MiningSurveyorBlock.STONE_KEY)) settings.IgnoredOres.Add(Automata.Mining.MiningSurveyorBlock.STONE_KEY);
                settings.StoneIgnoreDefaulted = true;
            }
        }
        #endregion

        #region Initialization
        #region Timing
        private const int INIT_RETRY_EVERY = 10;   // UpdateBeforeSimulation10 calls (100 ticks) between attempts
        #endregion
        private int initRetryCountdown;
        private bool initLogged;
        private string initLoggedReason;

        public void Initialize()
        {
            if (!initLogged)
            {
                initLogged = true;
                if (Log.DebugEnabled) Log.Debug("initializing drone {0}", entity.EntityId);
            }
            if (initialized){
                Report(MyStrings.Drone_DroneAlreadyInitialized, _entityId);
                return;
            }
            _entityId = entity.EntityId;
            this.utilitiesDelegate = new MyUtilitiesDelegate();
            this.sessionDelegate = new MySessionDelegate();
            if (terminalLogger == null)
                terminalLogger = new TerminalDisplayManager(block as IMyTerminalBlock, 10);
            if (settings == null) LoadSettings();   // Initialize retries every 10 ticks: keep what was loaded / received




            if (currentState != State.Error) currentState = State.Initializing;   // retried every 10 ticks: log an error once

            POWER_CHECK_INTERVAL_MIN_TICKS = TimeUtil.SecondsToTicks(AutomataSession.GetConfig().Drone.PowerCheckIntervalMinSeconds);
            COMPONENT_CHECK_INTERVAL_MIN_TICKS = TimeUtil.SecondsToTicks(AutomataSession.GetConfig().Drone.ComponentCheckIntervalMinSeconds);

            shipController = entity as IMyShipController;
            if (shipController == null)
            {
                if (currentState != State.Error) Report(MyStrings.Drone_ErrorEntity);
                errorReason = Loc.T(MyStrings.Drone_NotAShipController);
                SetState(State.Error);
                UpdateAlert();
                return;
            }

            if (!CheckCapabilities())
            {
                if (currentState != State.Error) Report(MyStrings.Drone_ErrorFailedCapabilityCheck, errorReason);
                if (errorReason != initLoggedReason)
                {
                    initLoggedReason = errorReason;
                    if (Log.DebugEnabled) Log.Debug("Drone {0}: not ready, retrying every {1} s: {2}", entity.EntityId, INIT_RETRY_EVERY * 10 / 60.0, errorReason);
                }
                SetState(State.Error);
                UpdateAlert();
                return;
            }


            if (IsServer) SyncAntennaReg(AutomataSession.GetMessageQueue());   // the virtual network is simulated on the server only

            UpdateMass();
            initialized = true;
            if (IsServer) RegisterDrone(this);
            isParked = IsParkedNow();
            Report(MyStrings.Drone_InitializedInMode, settings.OperationMode);
            SetState(isParked ? State.Docked : State.Standby);
        }
        #endregion

        #region Capability Detection
        public bool CheckCapabilities()
        {
            var cubeBlock = entity as IMyCubeBlock;
            if (cubeBlock == null) return false;

            var shipController = entity as IMyShipController;
            if (shipController?.CubeGrid == null) return false;

            this.shipController = shipController;
            UpdateMass();
            UpdateGravity();

            for (int i = 0; i < 6; i++) // one for each of Base6Directions.Direction
            {
                hydrogenThrusters[i].Clear();
                atmoThrusters[i].Clear();
                ionThrusters[i].Clear();
                allThrusters[i].Clear();
            }
            gyroscopes.Clear();
            landingGears.Clear();
            cargoContainers.Clear();
            sensors.Clear();
            cameraBlocks.Clear();
            hydrogenTanks.Clear();
            batteries.Clear();
            connectors.Clear();
            connectorMounts.Clear();
            welderMount = default(ToolMount);
            grinderMount = default(ToolMount);
            drillMount = default(ToolMount);
            welder = null;
            grinder = null;
            drill = null;
            drills.Clear();
            collectors.Clear();
            collectorMounts.Clear();
            collectorDepth.Clear();
            collectorProfiles.Clear();
            primaryAntenna = null;
            oreDetector = null;
            IMyDefensiveCombatBlock foundDefensive = null;
            IMyOffensiveCombatBlock foundOffensive = null;
            IMyFlightMovementBlock foundFlight = null;
            lastGyroCmd = new Vector3D(double.NaN, double.NaN, double.NaN);

            CaptureFlightState();
            var controllerMatrix = shipController.Orientation;
            int oreDetectors = 0, cameras = 0, wheels = 0;
            string smallConnector = null;
            string overloadSource = null;   // an Automata computer on the drone's own grids (a drone ordering itself around)
            _gridCache.Clear();
            var gridGroup = cubeBlock.CubeGrid.GetGridGroup(GridLinkTypeEnum.Mechanical);
            gridGroup.GetGrids(_gridCache);
            SubscribeGridEvents(_gridCache, gridGroup);   // blocks added / removed trigger the next rescan
            // A controller built into a station (or a ship on a rotor of one) is no drone: it can't fly the group
            bool onStatic = false;
            for (int i = 0; i < _gridCache.Count && !onStatic; i++) onStatic = _gridCache[i].IsStatic;

            // Hull box of the whole group, in the controller's frame (conservative: transformed AABBs)
            MatrixD worldToController = MatrixD.Invert(flightState.WorldMatrix);
            localHullBox = BoundingBoxD.CreateInvalid();

            foreach (var grid in _gridCache)
            {
                var lb = grid.LocalAABB;
                var gridBox = new BoundingBoxD(lb.Min, lb.Max).TransformFast(grid.WorldMatrix * worldToController);
                localHullBox = localHullBox.Include(ref gridBox);

                _blockCache.Clear();
                grid.GetBlocks(_blockCache);

                foreach (var slimBlock in _blockCache)
                {
                    var fatBlock = slimBlock.FatBlock;
                    if (fatBlock == null || !fatBlock.IsFunctional) continue;

                    if (overloadSource == null) overloadSource = ComputerName(fatBlock);

                    if (fatBlock is IMyShipConnector)
                    {
                        // Small connectors (they mate with small ones only): combat drones, ore scouts and ore haulers
                        if (!SmallConnectorsAllowed && !Logistics.ConveyorNetwork.IsStandardConnector((IMyShipConnector)fatBlock))
                        {
                            smallConnector = ((IMyShipConnector)fatBlock).CustomName;   // ignored; an error only if it has no other
                            continue;
                        }
                        connectors.Add((IMyShipConnector)fatBlock);
                        connectorMounts.Add(BuildMount((IMyShipConnector)fatBlock, ref flightState.WorldMatrixToLocal, ref flightState.Position));
                    }
                    else if (fatBlock is IMyShipWelder && welder == null)
                    {
                        welder = (IMyShipWelder)fatBlock;
                        welderMount = BuildMount(fatBlock, ref flightState.WorldMatrixToLocal, ref flightState.Position);
                    }
                    else if (fatBlock is IMyShipGrinder && grinder == null)
                    {
                        grinder = (IMyShipGrinder)fatBlock;
                        grinderMount = BuildMount(fatBlock, ref flightState.WorldMatrixToLocal, ref flightState.Position);
                    }
                    else if (fatBlock is IMyShipDrill)
                    {
                        drills.Add((IMyShipDrill)fatBlock);
                        if (drill == null)
                        {
                            drill = (IMyShipDrill)fatBlock;
                            drillMount = BuildMount(fatBlock, ref flightState.WorldMatrixToLocal, ref flightState.Position);
                        }
                    }
                    else if (fatBlock is IMyCollector)
                        AddCollector((IMyCollector)fatBlock);
                    else if (fatBlock is IMyLandingGear)
                        landingGears.Add((IMyLandingGear)fatBlock);
                    else if (fatBlock is IMyGyro)
                    {
                        var gyro = (IMyGyro)fatBlock;
                        if (gyro.CubeGrid == shipController.CubeGrid) // block orientation is only comparable within one grid
                            gyroscopes.Add(BuildGyroMapping(gyro, controllerMatrix));
                    }
                    else if (fatBlock is IMyThrust)
                    {
                        var thruster = (IMyThrust)fatBlock;
                        var relDir = DetermineThrusterDirection(ref thruster, ref flightState.WorldMatrixToLocal);

                        // Classify by definition: vanilla ion subtypes (e.g. LargeBlockLargeThrust) don't contain "Ion"
                        var thrustDef = MyDefinitionManager.Static.GetCubeBlockDefinition(thruster.BlockDefinition) as MyThrustDefinition;
                        string thrusterType = thrustDef != null ? thrustDef.ThrusterType.String : string.Empty;
                        if (thrusterType == "Hydrogen")
                            hydrogenThrusters[(int)relDir].Add(thruster);
                        else if (thrusterType == "Atmospheric")
                            atmoThrusters[(int)relDir].Add(thruster);
                        else
                            ionThrusters[(int)relDir].Add(thruster);   // "Ion" and modded types

                    }
                    else if (fatBlock is IMySensorBlock)
                        sensors.Add((IMySensorBlock)fatBlock);
                    else if (fatBlock is IMyGasTank)
                    {
                        var gasTank = (IMyGasTank)fatBlock;
                        if (gasTank.BlockDefinition.SubtypeName.Contains("Hydrogen"))
                            hydrogenTanks.Add(gasTank);
                    }
                    else if (fatBlock is IMyBatteryBlock)
                        batteries.Add((IMyBatteryBlock)fatBlock);
                    else if (fatBlock is IMyCargoContainer)
                        cargoContainers.Add((IMyCargoContainer)fatBlock);
                    else if (fatBlock is IMyOreDetector)
                    {
                        oreDetectors++;
                        if (oreDetector == null) oreDetector = (IMyOreDetector)fatBlock;
                    }
                    else if (fatBlock is IMyDefensiveCombatBlock)
                    {
                        if (foundDefensive == null) foundDefensive = (IMyDefensiveCombatBlock)fatBlock;
                    }
                    else if (fatBlock is IMyOffensiveCombatBlock)
                    {
                        if (foundOffensive == null) foundOffensive = (IMyOffensiveCombatBlock)fatBlock;
                    }
                    else if (fatBlock is IMyFlightMovementBlock)
                    {
                        if (foundFlight == null) foundFlight = (IMyFlightMovementBlock)fatBlock;
                    }
                    else if (fatBlock is IMyCameraBlock)
                    {
                        cameras++;
                        cameraBlocks.Add((IMyCameraBlock)fatBlock);
                    }
                    else if (fatBlock is IMyMotorSuspension)
                        wheels++;
                    else if (fatBlock is IMyRadioAntenna)
                    {
                        var antenna = (IMyRadioAntenna)fatBlock;
                        if (antenna.EnableBroadcasting && antenna.IsWorking)
                        {
                            if (primaryAntenna == null || AntennaUtil.Range(antenna) > AntennaUtil.Range(primaryAntenna))
                                primaryAntenna = antenna;
                        }
                    }
                }
            }
            // Drones always transfer power through their connectors (needed to recharge when docked)
            for (int i = 0; i < connectors.Count; i++)
                EnsurePowerTransferOverride(connectors[i]);
            display.Bind(shipController, settings.LCDScreenTag);   // its own grid only

            // Damage: a thrust direction the drone had and lost entirely (destroyed / below functional) - it can no
            // longer be steered that way and would drift. Docked (or first check): the current set is its design.
            string crippled = null;
            for (int d = 0; d < 6; d++)
            {
                int n = hydrogenThrusters[d].Count + atmoThrusters[d].Count + ionThrusters[d].Count;
                if (!initialized || isParked) thrusterBaseline[d] = n;
                else if (n > thrusterBaseline[d]) thrusterBaseline[d] = n;
                if (thrusterBaseline[d] > 0 && n == 0)
                    crippled = (crippled == null ? "" : crippled + ", ") + (Base6Directions.Direction)d;
                else if (n < thrusterBaseline[d] && initialized && !isParked)
                    damageNote = string.Format("{0} {1}/{2}", (Base6Directions.Direction)d, n, thrusterBaseline[d]);
            }
            if (crippled != null) crippled = Loc.F(MyStrings.Drone_DamagedNoThrust, crippled);
            SetCombatBlocks(foundDefensive, foundOffensive, foundFlight);
            string combatMissing = CombatMissingBlocks();
            // (checked at home only, like the combat blocks: a detector lost out there must not strand the drone)
            if (combatMissing == null && settings.BehaviourProfile == BehaviourProfile.IsOreScout && oreDetectors == 0 && (!initialized || isParked))
                combatMissing = "";   // reported below as the ore scout's missing detector
            // Janitors / harvesters need a collector (checked at home only, as above)
            bool collectorMissing = combatMissing == null && IsCollectorProfile(settings.BehaviourProfile) && collectors.Count == 0 && (!initialized || isParked);

            bool hasMinimum = overloadSource == null && !onStatic && crippled == null && combatMissing == null && !collectorMissing && gyroscopes.Count > 0 &&
                (
                    HasAnyDirectionalComponent(hydrogenThrusters) ||
                    HasAnyDirectionalComponent(ionThrusters) ||
                    HasAnyDirectionalComponent(atmoThrusters)
                ) && connectors.Count > 0;
            for (int i = 0; i < 6; i++)
            {
                allThrusters[i].AddRange(ionThrusters[i]);
                allThrusters[i].AddRange(atmoThrusters[i]);
                allThrusters[i].AddRange(hydrogenThrusters[i]);
            }
            for (int i = 0; i < 6; i++)
                directionalThrustCache[i] = -1.0d;
            if (hasMinimum) errorReason = null;
            else
            {
                capabilities = Capabilities.None;   // nothing to offer; don't keep what a removed block gave
                sb.Clear();
                if (overloadSource != null) sb.Append(Loc.F(MyStrings.Drone_SystemOverloadFoundOnGrid, overloadSource));
                else if (onStatic) sb.Append(Loc.T(MyStrings.Drone_PartOfAStaticGrid));
                else if (crippled != null) sb.Append(crippled);
                else if (collectorMissing) sb.Append(Loc.T(MyStrings.Drone_CollectorProfileMissing));
                else if (combatMissing == "") sb.Append(Loc.T(MyStrings.Drone_OreScoutProfileMissingOre));
                else if (combatMissing != null) sb.Append(Loc.T(MyStrings.Drone_CombatDroneProfileMissing)).Append(combatMissing);
                else if (smallConnector != null && connectors.Count == 0)
                    sb.AppendLoc(MyStrings.Drone_SmallConnectorOnlyCombatDrones, smallConnector);
                else
                {
                    sb.Append(Loc.T(MyStrings.Drone_Missing));
                    if (gyroscopes.Count == 0) sb.Append(' ').Append(Loc.T(MyStrings.Drone_Gyroscope));
                    if (!HasAnyDirectionalComponent(hydrogenThrusters) && !HasAnyDirectionalComponent(ionThrusters)
                        && !HasAnyDirectionalComponent(atmoThrusters)) sb.Append(' ').Append(Loc.T(MyStrings.Drone_Thrusters));
                    if (connectors.Count == 0) sb.Append(' ').Append(Loc.T(MyStrings.Drone_Connector));
                }
                errorReason = sb.ToString();
            }
            if (!hasMinimum){
                if (initialized && IsServer && currentState != State.Error)
                {
                    // Lost what it needs mid-operation (damage, blocks removed): work and flight stop, the game's own
                    // dampeners hold what they can
                    Report(MyStrings.Drone_ErrorStopped, errorReason);
                    StopJob(errorReason);
                    ClearFlightOrder();
                }
                ClearAllThrustOverrides();   // lists are rebuilt already, so this reaches every current thruster
                ReleaseGyroscopes();         // and hands the drone back to the game's own dampeners
                currentState = State.Error;
                return false;
            }
            if (initialized && IsServer && currentState == State.Error && !routeError && !Grounded)
            {
                Report(MyStrings.Drone_SystemsRestored);
                SetState(IsParkedNow() ? State.Docked : State.Standby);
            }
            if (damageNote != null)
            {
                if (damageNote != lastDamageNote) Report(MyStrings.Drone_WarningThrustersLostLeft, damageNote);
                lastDamageNote = damageNote;
                damageNote = null;
            }
            else lastDamageNote = null;

            // Docked / landed, the ship mass the controller reports is not the drone's: 0 on a station (no thrust profile,
            // so no "can fly" capability and no bids at all), or the other ship's too. The drone's own grids then.
            float capabilityMass = physicalMass;
            if (physicalMass < 1f || IsParkedNow())
            {
                double own = DroneOwnMass();
                if (own > 1) capabilityMass = (float)own;
            }
            // Parked, the dock routine has the thrusters off (and tanks may be stockpiling): count what wakes up
            bool potential = IsParkedNow() || preflightStage != 0;
            float airDensity; bool airAtmosphere;
            AirAt(shipController, out airDensity, out airAtmosphere);
            combinedThrustProfile = CalculateThrustProfile(shipController, capabilityMass, allThrusters, airDensity, airAtmosphere, potential);

            capabilities = Capabilities.None;
            if (connectors.Count > 0) capabilities |= Capabilities.CanDock;
            if (welder != null) capabilities |= Capabilities.CanWeld;
            if (grinder != null) capabilities |= Capabilities.CanGrind;
            if (drill != null) capabilities |= Capabilities.CanDrill;
            if (collectors.Count > 0) capabilities |= Capabilities.CanCollect;
            if (oreDetectors > 0) capabilities |= Capabilities.CanScoutOre;
            if (aiDefensive != null && aiOffensive != null && aiFlight != null) capabilities |= Capabilities.HasDefenseSystems;   // combat handover
            if (sensors.Count > 0) capabilities |= Capabilities.HasSensors;
            if (cameras > 0) capabilities |= Capabilities.HasCameras;
            if (wheels > 0) capabilities |= Capabilities.HasWheels;
            capabilities |= CargoVolumeCapability(TotalCargoVolume());
            capabilities |= LiftCapability(PayloadIn1G());

            CalibrateRotationCapabilities();
            // Managed, no home connector: it parks on landing gears (TODO/12), so it needs some
            string parkNote = settings.OperationMode == OperationMode.ManagedByOrchestrator && settings.HomeConnectorId == 0 && landingGears.Count == 0
                ? Loc.T(MyStrings.Drone_NoHomeConnector) : null;
            if (parkNote != null && parkNote != lastParkNote && IsServer) Report(MyStrings.Drone_Warning, parkNote);
            lastParkNote = parkNote;
            // Mining happens only through a mining surveyor's jobs (orchestrator); a miner left stand-alone just waits
            bool miner = drills.Count > 0 || settings.BehaviourProfile == BehaviourProfile.IsMiningDrone;
            string mineNote = !miner ? null
                : settings.OperationMode != OperationMode.ManagedByOrchestrator ? Loc.T(MyStrings.Drone_MiningNeedsManagedByOrchestrator)
                : drills.Count == 0 ? Loc.T(MyStrings.Drone_MiningDroneProfileWithout)
                : oreDetector == null ? Loc.T(MyStrings.Drone_MiningNeedsAnOreDetector)
                : cargoContainers.Count == 0 ? Loc.T(MyStrings.Drone_MiningNeedsACargoContainer)
                : null;
            if (mineNote != null && mineNote != lastMineNote && IsServer) Report(MyStrings.Drone_Warning, mineNote);
            lastMineNote = mineNote;
            // Collectors: how each one can harvest on this drone (its kind, where its beam points); a harvester none of
            // whose beams can reach a plot is told so
            string collectNote = collectors.Count > 0 && IsServer ? ProfileCollectors() : null;
            if (collectNote != null && collectNote != lastCollectorNote) Report(MyStrings.Drone_Warning, collectNote);
            lastCollectorNote = collectNote;
            // Combat drones: AI block settings that hold the drone back in a fight (LCD alert + terminal)
            string aiNote = CombatAiSettingsNote();
            if (aiNote != null && aiNote != combatAiNote && IsServer) Report(MyStrings.Drone_Warning, aiNote);
            combatAiNote = aiNote;
            if (initialized && IsServer && parkPhase == ParkPhase.None && isParked) RegisterParkedSpot();
            if (localHullBox.Max.X >= localHullBox.Min.X)
            {
                Vector3D size = localHullBox.Size;
                string hull = string.Format("hull {0:F1} x {1:F1} x {2:F1} m (width x height x length, controller frame, {3} grids){4}",
                          size.X, size.Y, size.Z, _gridCache.Count,
                          welder != null ? string.Format(", welder faces {0}, reach {1:F1} m", Base6Directions.GetClosestDirection((Vector3)welderMount.LocalForward), welderMount.WorkRadius) : ", no welder")
                          + string.Format("; {0} sensors ({8} on), {1} cameras ({9} on), thrusters F{2} B{3} U{4} D{5} L{6} R{7}", sensors.Count, cameraBlocks.Count,
                                          allThrusters[(int)Base6Directions.Direction.Forward].Count, allThrusters[(int)Base6Directions.Direction.Backward].Count,
                                          allThrusters[(int)Base6Directions.Direction.Up].Count, allThrusters[(int)Base6Directions.Direction.Down].Count,
                                          allThrusters[(int)Base6Directions.Direction.Left].Count, allThrusters[(int)Base6Directions.Direction.Right].Count,
                                          CountOn(sensors), CountOn(cameraBlocks));
                if (hull != lastHullLogged)   // rescans are frequent: only changes
                {
                    lastHullLogged = hull;
                    if (Log.DebugEnabled) Log.Debug("Drone {0}: {1}", Entity.EntityId, hull);
                }
            }

            // Gravity: all thruster types (ion counts at its in-air effectiveness), lifting the drone's own mass with
            // the up-facing thrusters. In a planet's gravity now: that air and that gravity; elsewhere 1 g at sea level.
            float localG = (float)shipController.GetNaturalGravity().Length();
            bool hereInGravity = localG > 0.1f;
            var lift = CalculateThrustProfile(shipController, capabilityMass, allThrusters,
                                              hereInGravity ? airDensity : 1f, hereInGravity ? airAtmosphere : true, potential);
            float liftG = capabilityMass > 0.1f ? lift.Up.Max / capabilityMass : 0f;
            if (liftG > (hereInGravity ? localG : 9.81f))
                capabilities |= Capabilities.CanFlyAtmosphere;
            // Space: no air (atmospheric thrusters drop to their minimum), any direction able to move the drone
            var vacuum = CalculateThrustProfile(shipController, capabilityMass, allThrusters, 0f, false, potential);
            float spaceAccel = capabilityMass > 0.1f ? vacuum.MaxThrust.Max / capabilityMass : 0f;
            spaceThrustMax = vacuum.MaxThrust.Max;
            if (spaceAccel > 0.981f)
                capabilities |= Capabilities.CanFlySpace;
            string flight = string.Format("{0:N0} kg ({1}), lift {2:F2} m/s2 vs {3:F2} (air {4:F2}{5}), space {6:F2} m/s2, up thrusters {8}: {7}",
                          capabilityMass, potential ? "parked, sleeping thrusters counted" : "flying", liftG,
                          hereInGravity ? localG : 9.81f, hereInGravity ? airDensity : 1f, airAtmosphere ? "" : ", no atmosphere", spaceAccel,
                          capabilities & (Capabilities.CanFlyAtmosphere | Capabilities.CanFlySpace), ThrusterStates(allThrusters[(int)Base6Directions.Direction.Up]));
            if (flight != lastFlightLogged)   // rescans are frequent: only changes
            {
                lastFlightLogged = flight;
                if (Log.DebugEnabled) Log.Debug("Drone {0}: flight {1}", Entity.EntityId, flight);
            }

            return true;
        }
        // m³ of all cargo containers (not tools, connectors or tanks)
        private double TotalCargoVolume()
        {
            double volume = 0;
            for (int i = 0; i < cargoContainers.Count; i++)
            {
                var inv = cargoContainers[i].GetInventory(0);
                if (inv != null) volume += (double)inv.MaxVolume;
            }
            return volume;
        }

        /// <summary>Exactly one size class, for quick job pre-filtering (anything from 1000 m³ up is the top class).</summary>
        public static Capabilities CargoVolumeCapability(double volume)
        {
            if (volume <= 0) return Capabilities.CargoVolumeNil;
            if (volume < 10) return Capabilities.CargoVolumeLt10m3;
            if (volume < 100) return Capabilities.CargoVolumeLt100m3;
            if (volume < 1000) return Capabilities.CargoVolumeLt1000m3;
            return Capabilities.CargoVolumeLt10000m3;
        }

        /// <summary>
        /// kg the drone can carry in 1 g beyond its own mass, within its max-load (gravity) setting. Rated thrust:
        /// counts thrusters switched off by docking.
        /// </summary>
        public double PayloadIn1G()
        {
            double limitPct = settings != null ? settings.MaxLoadGravity : 100.0;
            return Math.Max(0, RatedThrust(Base6Directions.Direction.Up) / 9.81 * limitPct / 100.0 - DroneOwnMass());
        }

        private const double SPACE_MIN_ACCEL = 0.981;   // m/s2: what "can fly in space" asks for (CanFlySpace)
        private double spaceThrustMax;                   // N, the strongest direction in vacuum (capability scan)

        /// <summary>kg the drone can carry in space beyond its own mass: its best direction still accelerating at SPACE_MIN_ACCEL.</summary>
        public double PayloadInSpace()
        {
            return Math.Max(0, spaceThrustMax / SPACE_MIN_ACCEL - DroneOwnMass());
        }

        /// <summary>Exactly one lift class, for quick job pre-filtering (100 t and up is the top class).</summary>
        public static Capabilities LiftCapability(double payloadKg)
        {
            if (payloadKg <= 1) return Capabilities.LiftNil;
            if (payloadKg < 1000) return Capabilities.LiftLt1t;
            if (payloadKg < 10000) return Capabilities.LiftLt10t;
            if (payloadKg < 100000) return Capabilities.LiftLt100t;
            return Capabilities.LiftLt1000t;
        }

        private void CalibrateRotationCapabilities()
        {
            if (shipController == null) return;
            double torque = 0;
            for (int i = 0; i < gyroscopes.Count; i++)
            {
                var g = gyroscopes[i].Gyro;
                if (!g.IsFunctional || !g.Enabled) continue;

                var def = MyDefinitionManager.Static.GetCubeBlockDefinition(g.BlockDefinition) as MyGyroDefinition;
                if (def != null)
                    torque += def.ForceMagnitude * g.GyroPower;
            }

            Vector3D size = shipController.CubeGrid.LocalAABB.Size;
            double a = Math.Max(size.X, Math.Max(size.Y, size.Z));
            double c = Math.Min(size.X, Math.Min(size.Y, size.Z));
            double b = size.X + size.Y + size.Z - a - c;
            double inertia = physicalMass * (a*a+b*b) / 12.0;
            if (inertia > 0 && torque > 0)
            {
                double boxAlpha = torque / inertia;
                rotAlphaEstimate = lastBoxAlpha > 0 ? rotAlphaEstimate * (boxAlpha / lastBoxAlpha) : boxAlpha;
                lastBoxAlpha = boxAlpha;
            }
        }
        private Base6Directions.Direction DetermineThrusterDirection(ref IMyThrust thruster, ref MatrixD worldToController)
        {
            Vector3D localPush = Vector3D.TransformNormal(thruster.WorldMatrix.Backward, worldToController);
            return Base6Directions.GetClosestDirection((VRageMath.Vector3)localPush);
        }
        private static GyroMapping BuildGyroMapping(IMyGyro gyro, MyBlockOrientation controllerOrientation)
        {
            var m = new GyroMapping { Gyro = gyro };
            for (int k = 0; k < 3; k++)
            {
                var gridDir = controllerOrientation.TransformDirection(ControllerAxes[k]);   // controller-local -> grid
                var gyroDir = gyro.Orientation.TransformDirectionInverse(gridDir);          // grid -> gyro-local
                Vector3I v  = Base6Directions.GetIntVector(gyroDir);                        // exactly one component is ±1
                if (v.X != 0)      { m.PitchSrc = k; m.PitchSign = v.X; }
                else if (v.Y != 0) { m.YawSrc   = k; m.YawSign   = v.Y; }
                else               { m.RollSrc  = k; m.RollSign  = v.Z; }
            }
            return m;
        }
        #endregion

       public void Shutdown()
        {
            taskQueue.Clear();
            currentPath.Clear();
            if (welder?.Enabled == true) welder.Enabled = false;
            if (grinder?.Enabled == true) grinder.Enabled = false;
            if (drill?.Enabled == true) drill.Enabled = false;
            ClearFlightOrder();
            orientationTargetSet = false;
            ClearAllThrustOverrides();
            ResetIntegralTerms();
            ReleaseGyroscopes();
            // DisableGyroscopeOverride();
            currentState = State.Standby;
        }

        #region Gyro and rotation controls
        private Vector3D lastGyroCmd = new Vector3D(double.NaN, double.NaN, double.NaN);
        // cmd: rad/s in the controller's frame — X = pitch, Y = yaw, Z = roll
        private void ApplyGyroscopesCommand(ref Vector3D cmd)
        {
            if (Vector3D.DistanceSquared(cmd, lastGyroCmd) < 1e-6)
                return;   // < 0.001 rad/s change
            lastGyroCmd = cmd;
            for (int i = 0; i < gyroscopes.Count; i++)
            {
                var m = gyroscopes[i];
                if (!m.Gyro.IsWorking) continue;
                m.Gyro.Pitch = (float)(m.PitchSign * cmd.GetDim(m.PitchSrc));
                m.Gyro.Yaw   = (float)(m.YawSign   * cmd.GetDim(m.YawSrc));
                m.Gyro.Roll  = (float)(m.RollSign  * cmd.GetDim(m.RollSrc));
                if (!m.Gyro.GyroOverride)
                    m.Gyro.GyroOverride = true;
            }
            gyroOverrideActive = true;
        }

        private void ReleaseGyroscopes()
        {
            if (!IsServer) return;   // block properties are synced from the server
            for (int i = 0; i < gyroscopes.Count; i++)
            {
                var g = gyroscopes[i].Gyro;
                g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f;
                g.GyroOverride = false;
            }
            gyroOverrideActive = false;
            lastGyroCmd = new Vector3D(double.NaN, double.NaN, double.NaN);
        }
        // gUp = normalized -gravity. fallbackFwd = current forward, used when the request points straight up/down.
        private void ClampToGravityLimits(ref Vector3D fwd, ref Vector3D up, ref Vector3D gUp, ref Vector3D fallbackFwd)
        {
            Vector3D fH = fwd - gUp * Vector3D.Dot(fwd, gUp);
            if (fH.LengthSquared() < 1e-6)
                fH = fallbackFwd - gUp * Vector3D.Dot(fallbackFwd, gUp);
            fH.Normalize();
            double maxPitch = MathHelperD.ToRadians(settings.PGravityAlignMaxPitchDegrees);
            double pitch = MathHelperD.Clamp(Math.Asin(MathHelperD.Clamp(Vector3D.Dot(fwd, gUp), -1, 1)), -maxPitch, maxPitch);
            fwd = fH * Math.Cos(pitch) + gUp * Math.Sin(pitch);

            Vector3D levelUp = Vector3D.Normalize(gUp - fwd * Vector3D.Dot(gUp, fwd));
            Vector3D levelRight = Vector3D.Cross(fwd, levelUp);
            double maxRoll = MathHelperD.ToRadians(settings.PGravityAlignMaxRollDegrees);
            double roll = MathHelperD.Clamp(Math.Atan2(Vector3D.Dot(up, levelRight), Vector3D.Dot(up, levelUp)), -maxRoll, maxRoll);
            up = levelUp * Math.Cos(roll) + levelRight * Math.Sin(roll);
        }
        private void BuildAimFrame(ref Vector3D targetPos, out Vector3D fwd, out Vector3D up)
        {
            MatrixD worldMatrix = flightState.WorldMatrix;
            Vector3D currentFwd = worldMatrix.Forward;
            fwd = Vector3D.Normalize(targetPos - flightState.Position);
            Vector3D g = flightState.Gravity;

            Vector3D gUp = flightState.GravityUp;
            up = gUp;

            FinalizeFrame(ref fwd, ref up, false);
        }
        // Aim forward at a world point. In gravity it asks for zero roll (up = gUp); in space it keeps the current roll.
        private void FinalizeFrame(ref Vector3D fwd, ref Vector3D up, bool ignoreGravityLimits)
        {
            fwd.Normalize();
            if (settings.AlignToPGravity && flightState.InGravity && !ignoreGravityLimits)
            {
                Vector3D gUp = flightState.GravityUp, curFwd = flightState.WorldMatrix.Forward;
                ClampToGravityLimits(ref fwd, ref up, ref gUp, ref curFwd);
                return;
            }
            up -= fwd * Vector3D.Dot(up, fwd);
            if (up.LengthSquared() < 1e-6) up = flightState.WorldMatrix.Backward;
            up.Normalize();
        }
        private void AdvanceFlightPhase(FlightOrder o, double orientationError)
        {
            if (o.Phase == FlightPhase.MatchSpeed)
            {
                if (flightState.RelativeVelocity.LengthSquared() < 0.25 && anchorBlock != null)   // within 0.5 m/s of the anchor
                {
                    // Start the relative legs from wherever the speed match left us
                    MatrixD m = anchorBlock.WorldMatrix;
                    Vector3DData here = Vector3DData.FromVector3D(WorldToAnchorPoint(ref m, ReferencePoint(o)));
                    o.TransitStartLocal = here;
                    if (!o.UseApproachLine) o.ApproachFromLocal = here;
                    o.Phase = o.UseApproachLine && !o.DirectApproach ? FlightPhase.Transit : FlightPhase.Approach;
                    o.Captured = o.DirectApproach;
                    RefreshAnchoredOrder(o);
                }
            }
            else if (o.Phase == FlightPhase.Transit)
            {
                double tol = o.LineTolerance > 0 ? o.LineTolerance : Math.Min(WaypointTol, TRANSIT_TOLERANCE_MAX);   // approach points: never the full player tolerance
                if (Vector3D.DistanceSquared(ReferencePoint(o), o.ApproachFrom.ToVector3D()) < tol * tol
                    && flightState.RelativeVelocity.LengthSquared() < 0.25)            // settled below 0.5 m/s
                {
                    o.Phase = FlightPhase.Align;
                    o.Captured = false;
                }
            }
            else if (o.Phase == FlightPhase.Align
                        && orientationError < ORIENT_GATE
                        && (o.LineTolerance <= 0
                            || Vector3D.DistanceSquared(ReferencePoint(o), o.ApproachFrom.ToVector3D()) < o.LineTolerance * o.LineTolerance)
                        && flightState.AngularVelocity.LengthSquared() < ROT_DONE_SPEED * ROT_DONE_SPEED)
            {
                o.Phase = FlightPhase.Approach;
                o.Captured = false;
            }
        }
        // The point the order positions (controller, or ReferenceOffset such as a connector), world
        private Vector3D ReferencePoint(FlightOrder o)
        {
            return flightState.Position + Vector3D.TransformNormal(o.ReferenceOffset.ToVector3D(), flightState.WorldMatrix);
        }
        private void BuildOrderFrame(FlightOrder o, out Vector3D fwd, out Vector3D up)
        {
            if (o.Phase == FlightPhase.Transit || o.Phase == FlightPhase.MatchSpeed)
            {
                if (o.HoldAttitudeInTransit)
                {
                    // Translation only: the drone turns at the approach point (Align), where it has room
                    fwd = flightState.WorldMatrix.Forward;
                    up = flightState.WorldMatrix.Up;
                    return;
                }
                fwd = o.Phase == FlightPhase.Transit
                    ? o.ApproachFrom.ToVector3D() - o.TransitStart.ToVector3D()
                    : (o.UseApproachLine ? o.ApproachFrom.ToVector3D() : o.Target.ToVector3D()) - flightState.Position;
                if (fwd.LengthSquared() < 1e-6) fwd = flightState.WorldMatrix.Forward;
                if (flightState.InGravity) { LevelFrame(ref fwd, out up); return; }
                up = flightState.WorldMatrix.Up;
                FinalizeFrame(ref fwd, ref up, false);
                return;
            }
            switch (o.Orientation)
            {
                case FlightOrientationMode.LookAt:
                    fwd = o.LookAtPoint.ToVector3D() - flightState.Position;
                    up = flightState.InGravity ? flightState.GravityUp : flightState.WorldMatrix.Up;
                    break;
                case FlightOrientationMode.Explicit:
                    fwd = o.Forward.ToVector3D();
                    up = o.Up.ToVector3D();
                    break;
                default:   // FaceTravel
                    fwd = o.Target.ToVector3D() - o.ApproachFrom.ToVector3D();
                    if (fwd.LengthSquared() < 1e-6) fwd = flightState.WorldMatrix.Forward;
                    if (flightState.InGravity && !o.IgnoreGravityLimits) { LevelFrame(ref fwd, out up); return; }
                    up = flightState.InGravity ? flightState.GravityUp : flightState.WorldMatrix.Up;
                    break;
            }
            FinalizeFrame(ref fwd, ref up, o.IgnoreGravityLimits);
        }

        // Travel in gravity: level, heading along 'fwd' (the current heading when it points straight up / down), down
        // thrust along gravity. The P-Gravity pitch / roll limits are for work attitudes, corridors and economy tilt.
        private void LevelFrame(ref Vector3D fwd, out Vector3D up)
        {
            up = flightState.GravityUp;
            Vector3D h = fwd - up * Vector3D.Dot(fwd, up);
            if (h.LengthSquared() < 1e-4 * fwd.LengthSquared())
            {
                Vector3D cur = flightState.WorldMatrix.Forward;
                h = cur - up * Vector3D.Dot(cur, up);
                if (h.LengthSquared() < 1e-6) { cur = flightState.WorldMatrix.Up; h = cur - up * Vector3D.Dot(cur, up); }   // nose down: the belly's way
            }
            if (h.LengthSquared() < 1e-9) h = Vector3D.CalculatePerpendicularVector(up);
            fwd = Vector3D.Normalize(h);
        }
        // Returns true when settled on the target orientation.
        private bool UpdateOrientation(ref Vector3D targetFwd, ref Vector3D targetUp, out double angleRemaining)
        {
            MatrixD wm = flightState.WorldMatrix;
            QuaternionD qCur = QuaternionD.CreateFromRotationMatrix(wm);
            QuaternionD qTgt = QuaternionD.CreateFromForwardUp(targetFwd, targetUp);
            // Concatenate(a, b) = "a, then b"  →  the world-frame rotation still left to do
            QuaternionD qErr = QuaternionD.Concatenate(QuaternionD.Inverse(qCur), qTgt);
            if (qErr.W < 0) qErr = -qErr;                            // take the short way round

            Vector3D axis; double angle;
            qErr.GetAxisAngle(out axis, out angle);
            angleRemaining = angle;
            if (angle < 1e-6) axis = Vector3D.Zero;                   // axis is undefined at zero angle
            // Near 180° the short way flips sides from tick to tick (the command cancels itself out and the drone never
            // turns): keep turning the way it started, around the up axis when it hasn't started yet (a yaw)
            if (angle > ROT_FLIP_ANGLE)
            {
                Vector3D refAxis = lastRotAxis.LengthSquared() > 0.5 ? lastRotAxis : wm.Up;
                if (Vector3D.Dot(axis, refAxis) < 0) axis = -axis;   // the same rotation the other way: (2π - angle) ≈ angle here
            }
            lastRotAxis = angle > ROT_DONE_ANGLE ? axis : Vector3D.Zero;

            Vector3D angVel = flightState.AngularVelocity;   // world, rad/s

            if (angle < ROT_DONE_ANGLE && angVel.LengthSquared() < ROT_DONE_SPEED * ROT_DONE_SPEED)
            {
                Vector3D hold = Vector3D.Zero;
                ApplyGyroscopesCommand(ref hold);                     // 0 = hold; gyros only react to disturbances
                lastAngularVelocity = angVel;
                return true;
            }

            // Fastest speed that can still brake to zero within the remaining angle
            double alpha = rotAlphaEstimate * ROT_BRAKE_FACTOR;
            double speed = angle > ROT_LINEAR_ZONE
                ? Math.Sqrt(2 * alpha * angle)
                : angle * Math.Sqrt(2 * alpha / ROT_LINEAR_ZONE);      // matches the curve at the boundary
            speed = Math.Min(speed, ROT_MAX_SPEED);
            Vector3D desiredWorld = axis * speed;
            lastDesiredRotSpeed = speed;

            // Correct α from real behaviour: while the gyros are saturated, measured acceleration ≈ their capability
            if ((desiredWorld - angVel).LengthSquared() > 0.09)       // more than 0.3 rad/s off target → saturated
            {
                double measured = (angVel - lastAngularVelocity).Length() * TimeUtil.TICKS_PER_SECOND;
                rotAlphaEstimate += (measured - rotAlphaEstimate) * 0.05;
            }
            lastAngularVelocity = angVel;

            Vector3D cmd = Vector3D.TransformNormal(desiredWorld, flightState.WorldMatrixToLocal) * GYRO_SIGN;  // X=pitch, Y=yaw, Z=roll
            ApplyGyroscopesCommand(ref cmd);
            return false;
        }
        #endregion

        #region Navigation controls
        public FlightOrder OrderGoTo(Vector3D target, Vector3D? approachFrom = null)
        {
            var o = CreateGoTo(target, approachFrom);
            Report(MyStrings.Drone_NavColonArg0MArg1, Vector3D.Distance(flightState.Position, target), approachFrom.HasValue ? Loc.T(MyStrings.Drone_ApproachLine) : "");
            return o;
        }

        // Effective speeds: Safe <= Approach <= Max
        // Not clamped to each other (see SpeedSettingsProblem); the floor only keeps the maths finite
        private const float MIN_FLIGHT_SPEED = 0.05f;
        private float MaxSpeed { get { return MathHelper.Clamp(settings.MaxSpeed, MIN_FLIGHT_SPEED, MAX_SPEED_MAX); } }
        private float ApproachSpeed { get { return MathHelper.Clamp(settings.ApproachSpeed, MIN_FLIGHT_SPEED, APPROACH_SPEED_MAX); } }
        private float SafeSpeed { get { return MathHelper.Clamp(settings.SafeSpeed, MIN_FLIGHT_SPEED, SAFE_SPEED_MAX); } }

        /// <summary>
        /// The full name of an Automata computer block (Orchestrator, Logistics Computer, Mining Surveyor, Construction
        /// Computer), else null. A Drone Controller sharing its grids with one is overloaded: it would announce, bid on and
        /// be sent on its own jobs, dock to its own connectors, and so on.
        /// </summary>
        private static string ComputerName(IMyCubeBlock b)
        {
            string sub = b.BlockDefinition.SubtypeName;
            if (sub == null || !sub.StartsWith("Automata", StringComparison.Ordinal)) return null;
            if (sub.IndexOf("Orchestrator", StringComparison.Ordinal) >= 0) return "Orchestrator";
            if (sub.IndexOf("LogisticsComputer", StringComparison.Ordinal) >= 0) return "Logistics Computer";
            if (sub.IndexOf("MiningSurveyor", StringComparison.Ordinal) >= 0) return "Mining Surveyor";
            if (sub.IndexOf("ConstructionComputer", StringComparison.Ordinal) >= 0) return "Construction Computer";
            return null;
        }

        /// <summary>
        /// The LCD header's alert line: the most important current problem. Errors (red) stop the drone or make
        /// its settings unusable; warnings (yellow) are conditions it is handling or waiting on.
        /// </summary>
        private void UpdateAlert()
        {
            if (settings == null) return;
            var level = DisplayAlertLevel.None;
            string text = null;
            string speed = SpeedSettingsProblem();
            int stop;
            if (currentState == State.Error) { level = DisplayAlertLevel.Error; text = errorReason ?? Loc.T(MyStrings.Keen_Error); }
            else if (speed != null) { level = DisplayAlertLevel.Error; text = speed; }
            else if (!settings.IsEnabled) { level = DisplayAlertLevel.Warning; text = Loc.T(MyStrings.Drone_AIDisabled); }
            else if ((stop = StopRemainingSeconds()) > 0)
            {
                level = DisplayAlertLevel.Warning;
                text = Loc.F(MyStrings.Drone_StopOrderActiveResumeIn, stop / 60, stop % 60);
            }
            else if (thrustObstructedDir >= 0 && activeFlightOrder != null)
            {
                level = DisplayAlertLevel.Warning;
                text = Loc.F(MyStrings.Drone_StuckThrustHasNoEffect, (Base6Directions.Direction)thrustObstructedDir);
            }
            else if (loadLevel == 2) { level = DisplayAlertLevel.Warning; text = Loc.T(MyStrings.Drone_MaxLoadExceeded); }
            else if (needsBatteryRecharge) { level = DisplayAlertLevel.Warning; text = Loc.T(MyStrings.Drone_BatteryLow); }
            else if (needsHydrogenRefuel) { level = DisplayAlertLevel.Warning; text = Loc.T(MyStrings.Drone_HydrogenLow); }
            else if (lastConstructionProblem != null) { level = DisplayAlertLevel.Warning; text = lastConstructionProblem; }
            else if (combatAiNote != null) { level = DisplayAlertLevel.Warning; text = combatAiNote; }
            else if ((text = MissingInstrumentsWarning()) != null) level = DisplayAlertLevel.Warning;
            display.SetAlert(level, text);
        }

        /// <summary>Speed settings that make no sense together, or null.</summary>
        private string SpeedSettingsProblem()
        {
            if (settings.MaxSpeed <= 0) return Loc.T(MyStrings.Drone_MaxSpeedIs0);
            if (settings.ApproachSpeed <= 0) return Loc.T(MyStrings.Drone_ApproachSpeedIs0);
            if (settings.SafeSpeed <= 0) return Loc.T(MyStrings.Drone_SafeSpeedIs0);
            if (settings.ApproachSpeed > settings.MaxSpeed) return Loc.T(MyStrings.Drone_ApproachSpeedMaxSpeed);
            if (settings.SafeSpeed > settings.ApproachSpeed) return Loc.T(MyStrings.Drone_SafeSpeedApproachSpeed);
            return null;
        }
        private double FinalSpeedFor(FlightOrder o)
        {
            // FinalSpeed is for the final approach only; the transit to the approach point ends at ApproachSpeed
            return o.FinalSpeed > 0 && o.Phase == FlightPhase.Approach ? Math.Min(o.FinalSpeed, ApproachSpeed) : ApproachSpeed;
        }

        private FlightOrder CreateGoTo(Vector3D target, Vector3D? approachFrom)
        {
            ResetOrderState();
            BeginFlight();
            if (preflightStage == 0) SetState(State.NavigatingToTarget);
            Vector3D here = flightState.Position;
            activeFlightOrder = new FlightOrder
            {
                Target = Vector3DData.FromVector3D(target),
                ApproachFrom = Vector3DData.FromVector3D(approachFrom ?? here),
                TransitStart = Vector3DData.FromVector3D(here),
                Phase = approachFrom.HasValue ? FlightPhase.Transit : FlightPhase.Approach,
                Orientation = FlightOrientationMode.FaceTravel,
                ArrivalTolerance = Math.Min(WaypointTol, TRANSIT_TOLERANCE_MAX)
            };
            return activeFlightOrder;
        }

        /// <summary>
        /// Relative navigation: target (and optional approach point) are offsets in the anchor block's frame,
        /// as (Right, Up, Forward) metres. The drone first matches the anchor grid's velocity, then flies the
        /// order in the anchor's moving frame. The anchor must pass the owner/faction check.
        /// </summary>
        public FlightOrder OrderGoToRelative(IMyTerminalBlock anchor, Vector3D localTarget, Vector3D? localApproachFrom = null)
        {
            if (anchor == null || AnchorDirectory.Resolve(block, anchor.EntityId) == null) return null;
            ResetOrderState();
            BeginFlight();
            if (preflightStage == 0) SetState(State.NavigatingToTarget);
            MatrixD m = anchor.WorldMatrix;
            Vector3DData here = Vector3DData.FromVector3D(WorldToAnchorPoint(ref m, flightState.Position));
            var o = new FlightOrder
            {
                AnchorEntityId = anchor.EntityId,
                TargetLocal = Vector3DData.FromVector3D(localTarget),
                ApproachFromLocal = localApproachFrom.HasValue ? Vector3DData.FromVector3D(localApproachFrom.Value) : here,
                TransitStartLocal = here,
                UseApproachLine = localApproachFrom.HasValue,
                // A route planned again on the way (replanning) carries on at its speed: matching the anchor's would brake
                // the drone to a stop relative to it every time (a long trip crawled at a replan per 25 m)
                Phase = replanning ? (localApproachFrom.HasValue ? FlightPhase.Transit : FlightPhase.Approach) : FlightPhase.MatchSpeed,
                Orientation = FlightOrientationMode.FaceTravel,
                ArrivalTolerance = Math.Min(WaypointTol, TRANSIT_TOLERANCE_MAX)
            };
            anchorBlock = anchor;
            activeFlightOrder = o;
            RefreshAnchoredOrder(o);
            return o;
        }

        /// <summary>
        /// Tools (welder, grinder, drill): puts the target on the far side of the work sphere, as far from
        /// the target as the tool still reaches, with the drone level. The heading is chosen so the tool's
        /// horizontal facing points at the target; a tool facing straight down makes the drone hover above it.
        /// </summary>
        public FlightOrder OrderWorkAt(ref ToolMount mount, Vector3D target)
        {
            if (mount.Block == null || mount.WorkRadius <= 0) return null;
            CaptureFlightState();
            Vector3D gUp = flightState.InGravity ? flightState.GravityUp : flightState.WorldMatrix.Up;
            Vector3D toTarget = target - flightState.Position;
            Vector3D dir = toTarget - gUp * Vector3D.Dot(toTarget, gUp);
            if (dir.LengthSquared() < 1e-4) dir = LevelHeading(ref gUp);
            dir.Normalize();

            // Mount facing in controller axes: a along Right, b along Forward
            double a = mount.LocalForward.X, b = -mount.LocalForward.Z;
            double h = Math.Sqrt(a * a + b * b);
            Vector3D heading = dir;
            if (h > 0.1)
            {
                a /= h; b /= h;
                heading = b * dir - a * Vector3D.Cross(dir, gUp);   // gives a·Right + b·Forward == dir
            }
            MatrixD frame = MatrixD.CreateWorld(Vector3D.Zero, heading, gUp);
            Vector3D toolFwd = Vector3D.TransformNormal(mount.LocalForward, frame);
            Vector3D sphereCentre = target - toolFwd * (mount.WorkRadius * TOOL_REACH_FRACTION);
            Vector3D goal = sphereCentre - Vector3D.TransformNormal(mount.LocalPoint, frame);

            var order = CreateGoTo(goal, null);
            SetOrderOrientation(frame.Forward, frame.Up);
            order.ArrivalTolerance = (float)Math.Max(0.25, mount.WorkRadius * 0.25);
            return order;
        }

        /// <summary>
        /// Debug "Place mount" through the pathfinder: the same pose as <see cref="OrderWorkAt"/>, reached by a route
        /// to an approach point out along the tool's facing (the drone's length + 2.5 m, room to turn), then in.
        /// </summary>
        private FlightOrder RouteWorkAt(ref ToolMount mount, Vector3D target)
        {
            var direct = OrderWorkAt(ref mount, target);   // computes the pose (and a direct order, replaced below)
            if (direct == null) return null;
            Vector3D goal = direct.Target.ToVector3D();
            Vector3D fwd = direct.Forward.ToVector3D(), up = direct.Up.ToVector3D();
            MatrixD frame = MatrixD.CreateWorld(Vector3D.Zero, fwd, up);
            Vector3D toolFwd = Vector3D.TransformNormal(mount.LocalForward, frame);
            Vector3D approach = WithTurnRoom(goal - toolFwd * ManoeuvreDistance(), -toolFwd, Vector3D.TransformNormal(HullCentreLocal, frame), ref frame);
            MatrixD world = MatrixD.Identity;
            ResetRoute();
            if (FlyRoute(null, ref world, goal, approach, DroneRadius(), Vector3D.Zero, ref frame, false) != Orchestrator.TaskFailure.None)
            {
                ClearFlightOrder();
                return null;
            }
            constructionOrder.Watched = false;   // the last stretch ends at the target itself
            return constructionOrder;
        }

        // Current forward flattened onto the plane normal to 'up' (falls back to other axes when vertical)
        private Vector3D LevelHeading(ref Vector3D up)
        {
            Vector3D h = flightState.WorldMatrix.Forward - up * Vector3D.Dot(flightState.WorldMatrix.Forward, up);
            if (h.LengthSquared() < 1e-4)
                h = flightState.WorldMatrix.Down - up * Vector3D.Dot(flightState.WorldMatrix.Down, up);
            if (h.LengthSquared() < 1e-4)
                h = Vector3D.CalculatePerpendicularVector(up);
            return Vector3D.Normalize(h);
        }

        // Applies to v the smallest rotation taking unit vector 'from' onto unit vector 'to' (Rodrigues)
        private static Vector3D RotateOnto(Vector3D v, ref Vector3D from, ref Vector3D to)
        {
            double cos = MathHelperD.Clamp(Vector3D.Dot(from, to), -1, 1);
            Vector3D k = Vector3D.Cross(from, to);
            double sin = k.Length();
            if (sin < 1e-6)
            {
                if (cos > 0) return v;                                   // already aligned
                k = Vector3D.CalculatePerpendicularVector(from);         // opposite: any perpendicular axis, 180°
                sin = 0;
            }
            else k /= sin;
            return v * cos + Vector3D.Cross(k, v) * sin + k * (Vector3D.Dot(k, v) * (1 - cos));
        }

        public void SetOrderOrientation(Vector3D forward, Vector3D up)   // must not be parallel
        {
            var o = activeFlightOrder;
            o.Orientation = FlightOrientationMode.Explicit;
            o.Forward = Vector3DData.FromVector3D(forward);
            o.Up = Vector3DData.FromVector3D(up);
            if (o.AnchorEntityId != 0 && (anchorBlock == null || anchorBlock.EntityId != o.AnchorEntityId))
                anchorBlock = AnchorDirectory.Resolve(block, o.AnchorEntityId);
            if (o.AnchorEntityId != 0 && anchorBlock != null)
            {
                MatrixD m = anchorBlock.WorldMatrix;
                o.ForwardLocal = Vector3DData.FromVector3D(WorldToAnchorDir(ref m, forward));
                o.UpLocal = Vector3DData.FromVector3D(WorldToAnchorDir(ref m, up));
            }
        }

        /// <summary>
        /// Adds a leg after the current route. The leg that currently ends the route will pass its waypoint
        /// with 'passBehavior' / 'exitSpeed' once this leg is handed over. Without an active order this is OrderGoTo.
        /// </summary>
        public FlightOrder QueueGoTo(Vector3D target, WaypointBehavior passBehavior, float exitSpeed)
        {
            FlightOrder last = lastQueuedLeg ?? nextLeg ?? activeFlightOrder;
            if (last == null) return OrderGoTo(target);
            last.Behavior = passBehavior;
            last.ExitSpeed = exitSpeed;
            Vector3DData from = last.Target;
            var leg = new FlightOrder
            {
                Target = Vector3DData.FromVector3D(target),
                ApproachFrom = from,
                TransitStart = from,
                Phase = FlightPhase.Approach,
                Orientation = FlightOrientationMode.FaceTravel,
                ArrivalTolerance = Math.Min(WaypointTol, TRANSIT_TOLERANCE_MAX)
            };
            if (last.AnchorEntityId != 0)
            {
                // Stay in the anchor's moving frame: the new leg starts at the previous leg's local target
                IMyTerminalBlock anchor = anchorBlock != null && anchorBlock.EntityId == last.AnchorEntityId
                    ? anchorBlock : AnchorDirectory.Resolve(block, last.AnchorEntityId);
                if (anchor != null)
                {
                    MatrixD m = anchor.WorldMatrix;
                    leg.AnchorEntityId = last.AnchorEntityId;
                    leg.TargetLocal = Vector3DData.FromVector3D(WorldToAnchorPoint(ref m, target));
                    leg.ApproachFromLocal = last.TargetLocal;
                    leg.TransitStartLocal = last.TargetLocal;
                }
            }
            EnqueueLeg(leg);
            return leg;
        }

        /// <summary>
        /// Hand-over point for the pathfinding manager: legs queued here are taken when the active leg asks for
        /// its successor (NextLegRequested), before it has to commit to braking.
        /// </summary>
        public void EnqueueLeg(FlightOrder leg)
        {
            if (leg == null) return;
            if (activeFlightOrder == null)
            {
                ResetOrderState();
                BeginFlight();
                activeFlightOrder = leg;     // nothing to chain onto: fly it now
                return;
            }
            queuedLegs.Enqueue(leg);
            lastQueuedLeg = leg;
        }

        public void ClearFlightOrder()
        {
            CancelPendingRoute();   // (whoever clears the order drops a route waiting for its search)
            activeFlightOrder = null;
            goingToDeparture = false;
            ResetOrderState();
        }

        private void ResetOrderState()
        {
            CaptureFlightState();            // idle drones don't refresh it every frame
            WakeFrameUpdates();
            // A replan mid-flight keeps the command: started again from the real speed each time, a brake that the
            // replans (every second or so while parts of the route are out of view) kept cutting short got only half way
            if (!replanning) commandedVelocity = flightState.LinearVelocity;
            nextLeg = null;
            nextLegRequested = false;
            queuedLegs.Clear();
            lastQueuedLeg = null;
            anchorBlock = null;
            followEntity = null;
            legPassed = false;
            dockingHomeId = 0;
            arrivalReported = false;
            pushBlockedTicks = 0;
            physicsWakes = 0;
        }

        // Anchored orders: rebuild world fields from the anchor frame. Also sets Frame/RelativeVelocity.
        // Returns false when the anchor can no longer be used.
        private bool RefreshAnchoredOrder(FlightOrder o)
        {
            if (o.FollowEntityId != 0) return RefreshFollowOrder(o);
            if (o.AnchorEntityId == 0) return true;
            if (anchorBlock == null || anchorBlock.EntityId != o.AnchorEntityId || anchorBlock.Closed)
            {
                anchorBlock = AnchorDirectory.Resolve(block, o.AnchorEntityId);   // ownership re-checked here
                if (anchorBlock == null) return false;
            }
            var physics = anchorBlock.CubeGrid?.Physics;
            if (physics == null) return false;

            MatrixD m = anchorBlock.WorldMatrix;
            o.Target       = Vector3DData.FromVector3D(AnchorToWorldPoint(ref m, o.TargetLocal.ToVector3D()));
            o.ApproachFrom = Vector3DData.FromVector3D(AnchorToWorldPoint(ref m, o.ApproachFromLocal.ToVector3D()));
            o.TransitStart = Vector3DData.FromVector3D(AnchorToWorldPoint(ref m, o.TransitStartLocal.ToVector3D()));
            if (o.Orientation == FlightOrientationMode.Explicit)
            {
                if (o.ForwardLocal.ToVector3D().LengthSquared() < 1e-6 || o.UpLocal.ToVector3D().LengthSquared() < 1e-6)
                {
                    // Set in world space only (e.g. by a leg provider): capture it in the anchor frame once
                    o.ForwardLocal = Vector3DData.FromVector3D(WorldToAnchorDir(ref m, o.Forward.ToVector3D()));
                    o.UpLocal = Vector3DData.FromVector3D(WorldToAnchorDir(ref m, o.Up.ToVector3D()));
                }
                o.Forward = Vector3DData.FromVector3D(AnchorToWorldDir(ref m, o.ForwardLocal.ToVector3D()));
                o.Up      = Vector3DData.FromVector3D(AnchorToWorldDir(ref m, o.UpLocal.ToVector3D()));
            }
            flightState.FrameVelocity = physics.GetVelocityAtPoint(flightState.Position);
            flightState.RelativeVelocity = flightState.LinearVelocity - flightState.FrameVelocity;
            return true;
        }

        // Anchor frame convention: (X, Y, Z) = (Right, Up, Forward) of the anchor block
        private static Vector3D AnchorToWorldPoint(ref MatrixD m, Vector3D local)
        {
            return m.Translation + m.Right * local.X + m.Up * local.Y + m.Forward * local.Z;
        }
        private static Vector3D AnchorToWorldDir(ref MatrixD m, Vector3D local)
        {
            return m.Right * local.X + m.Up * local.Y + m.Forward * local.Z;
        }
        private static Vector3D WorldToAnchorPoint(ref MatrixD m, Vector3D world)
        {
            return WorldToAnchorDir(ref m, world - m.Translation);
        }
        private static Vector3D WorldToAnchorDir(ref MatrixD m, Vector3D w)
        {
            return new Vector3D(Vector3D.Dot(w, m.Right), Vector3D.Dot(w, m.Up), Vector3D.Dot(w, m.Forward));
        }

        // Asks for the next leg before braking has to start; hands over when the waypoint is passed
        // (RunThrough / SlowApproach) or reached (FullStop).
        /// <summary>
        /// Hands over to the next queued leg now, e.g. when a leg can't settle within its tolerance (stalled close
        /// to its waypoint). False when there is no next leg.
        /// </summary>
        private bool ForceLegHandover()
        {
            FlightOrder next = nextLeg;
            if (next == null && queuedLegs.Count > 0)
            {
                next = queuedLegs.Dequeue();
                if (queuedLegs.Count == 0) lastQueuedLeg = null;
            }
            if (next == null) return false;
            nextLeg = null;
            nextLegRequested = false;
            legPassed = false;
            if (activeFlightOrder != null && next.AnchorEntityId != activeFlightOrder.AnchorEntityId) anchorBlock = null;
            activeFlightOrder = next;
            return true;
        }

        private void UpdateLegChaining(FlightOrder o)
        {
            if (o.Phase != FlightPhase.Approach) return;
            if (nextLeg == null)
            {
                if (!nextLegRequested)
                {
                    bool request = o.Arrived || legDir.LengthSquared() < 0.5;   // zero-length leg or already there
                    if (!request)
                    {
                        double v = Math.Max(0, Vector3D.Dot(flightState.RelativeVelocity, legDir));
                        double brakeDist = v * v / (2 * PlanBrake(-legDir, ReferenceEquals(o, constructionOrder) ? JOB_BRAKE : TRANS_BRAKE));
                        request = legRemaining < brakeDist * 1.5 + 20.0;
                    }
                    if (request)
                    {
                        nextLegRequested = true;
                        var handler = NextLegRequested;
                        if (handler != null) handler(this);   // manager answers via EnqueueLeg; until then this leg brakes to a stop
                    }
                }
                if (nextLegRequested && queuedLegs.Count > 0)
                {
                    nextLeg = queuedLegs.Dequeue();
                    if (queuedLegs.Count == 0) lastQueuedLeg = null;
                }
                return;
            }
            bool handOver = o.Behavior == WaypointBehavior.FullStop || legDir.LengthSquared() < 0.5 ? o.Arrived : legPassed;
            if (!handOver) return;
            FlightOrder next = nextLeg;
            nextLeg = null;
            nextLegRequested = false;
            legPassed = false;
            if (next.AnchorEntityId != o.AnchorEntityId) anchorBlock = null;   // re-resolved on the next refresh
            activeFlightOrder = next;
        }
        private void UpdateTranslation(ref Vector3D desiredVelocity)
        {
            if (shipController == null) return;
            if (!thrustOverridesActive) ResetIntegralTerms();
            // Every tick, not only at the start: dampeners switched back on (a cockpit, a script, a reload) fire the
            // thrusters left at override 0 against every small command - the last metres then never closed
            if (shipController.DampenersOverride) shipController.DampenersOverride = false;
            Vector3D velErr = desiredVelocity - flightState.LinearVelocity;
            double eF = Vector3D.Dot(velErr, flightState.WorldMatrix.Forward);
            double eU = Vector3D.Dot(velErr, flightState.WorldMatrix.Up);
            double eR = Vector3D.Dot(velErr, flightState.WorldMatrix.Right);

            // Pushing and not moving: the integral holds (it would only wind up towards whatever holds the drone, then
            // push that way for seconds after the command turned round - a back-out cancelled by it)
            if (pushStallTicks <= PUSH_BOOST_DELAY_TICKS) UpdateIntegralTerms(eF, eU, eR);
            // ...and the overrides are written again every second (a thruster that stopped working and came back, an
            // override reset by the game: the write-skip cache would keep them stale)
            if (pushStallTicks > PUSH_BOOST_DELAY_TICKS && pushStallTicks % 60 == 0)
                for (int i = 0; i < 6; i++) directionalThrustCache[i] = -1.0;

            // The acceleration asked (holding the weight aside): at most the Max thrust setting allows, except while over
            // the braking curve (an overshoot: what it has)
            double aF = Kp * eF + integralForward, aU = Kp * eU + integralUp, aR = Kp * eR + integralRight;
            // Asking to move and not moving (PushStalled): the push grows step by step (PushBoost), and every axis that
            // asks gets at least THRUST_FLOOR of its face - small commands near the line / the target went nowhere
            double boost = PushBoost;
            if (boost > 1) { aF *= boost; aU *= boost; aR *= boost; }
            if (!overCurve)
            {
                double aLen = Math.Sqrt(aF * aF + aU * aU + aR * aR), cap = AccelCap * Math.Max(1, boost);
                if (aLen > cap) { double k = cap / aLen; aF *= k; aU *= k; aR *= k; }
            }
            double forceFwdBack   = (-Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Forward) + aF) * physicalMass;
            double forceUpDown    = (-Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Up)      + aU) * physicalMass;
            double forceLeftRight = (-Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Right)   + aR) * physicalMass;
            if (boost > 1)
            {
                forceFwdBack   = FloorForce(forceFwdBack,   eF, Base6Directions.Direction.Forward, Base6Directions.Direction.Backward);
                forceUpDown    = FloorForce(forceUpDown,    eU, Base6Directions.Direction.Up,      Base6Directions.Direction.Down);
                forceLeftRight = FloorForce(forceLeftRight, eR, Base6Directions.Direction.Right,   Base6Directions.Direction.Left);
            }

            ApplyAxisForce(forceUpDown,    Base6Directions.Direction.Up,      Base6Directions.Direction.Down,
                EffectiveMax(Base6Directions.Direction.Up),      EffectiveMax(Base6Directions.Direction.Down));
            ApplyAxisForce(forceLeftRight, Base6Directions.Direction.Right,   Base6Directions.Direction.Left,
                EffectiveMax(Base6Directions.Direction.Right),   EffectiveMax(Base6Directions.Direction.Left));
            ApplyAxisForce(forceFwdBack,   Base6Directions.Direction.Forward, Base6Directions.Direction.Backward,
                EffectiveMax(Base6Directions.Direction.Forward), EffectiveMax(Base6Directions.Direction.Backward));
            thrustOverridesActive = true;
        }
        #region Push boost (asking to move, not moving)
        // Under a small steady command the drone sat still with its thrusters "on" for minutes (dock corridors: 0.1-2 % of a
        // face). While it asks for at least PUSH_BOOST_MIN_SPEED and moves at less than PUSH_MOVED_SHARE of it, the push grows
        // after PUSH_BOOST_DELAY_TICKS up to PUSH_BOOST_MAX over PUSH_BOOST_RAMP_TICKS, and each axis that asks gets at least
        // THRUST_FLOOR of its face. Moving at half the ask (or holding still): normal again.
        private const double PUSH_BOOST_MIN_SPEED = 0.03;   // m/s asked
        private const double PUSH_BOOST_MAX = 4.0;
        private const double THRUST_FLOOR = 0.04;           // share of the face's thrust
        private const double FLOOR_MIN_ERROR = 0.02;        // m/s of velocity error on the axis: it asks
        #region Timing
        private const int PUSH_BOOST_DELAY_TICKS = 45;
        private const int PUSH_BOOST_RAMP_TICKS = 180;
        #endregion
        private int pushStallTicks;   // asking and not moving, ticks in a row (WatchPush)

        private double PushBoost
        {
            get
            {
                if (pushStallTicks <= PUSH_BOOST_DELAY_TICKS || siteYielding || boring) return 1;
                return 1 + (PUSH_BOOST_MAX - 1) * Math.Min(1.0, (pushStallTicks - PUSH_BOOST_DELAY_TICKS) / (double)PUSH_BOOST_RAMP_TICKS);
            }
        }

        // 'force' (N, signed along +axis) at least THRUST_FLOOR of the face that the velocity error 'err' asks for
        private double FloorForce(double force, double err, Base6Directions.Direction positive, Base6Directions.Direction negative)
        {
            if (Math.Abs(err) < FLOOR_MIN_ERROR) return force;
            if (err > 0) return Math.Max(force, THRUST_FLOOR * EffectiveMax(positive));
            return Math.Min(force, -THRUST_FLOOR * EffectiveMax(negative));
        }

        /// <summary>
        /// Stuck in flight now: pressed against something (PUSH_BLOCKED_TICKS), or a stall reported in the last
        /// STALLED_RECENT_TICKS and still not moving. Other drones don't wait for it (shared site).
        /// </summary>
        internal bool StalledNow
        {
            get
            {
                if (activeFlightOrder == null) return false;
                if (pushBlockedTicks >= PUSH_BLOCKED_TICKS || pushStallTicks >= PUSH_BLOCKED_TICKS) return true;
                return lastStallFrame > 0 && MyAPIGateway.Session.GameplayFrameCounter - lastStallFrame < STALLED_RECENT_TICKS
                       && flightState.LinearVelocity.LengthSquared() < 0.01;
            }
        }
        #region Timing
        private const int STALLED_RECENT_TICKS = 30 * 60;
        #endregion
        private int lastStallFrame;   // LogStall

        // Still not moving with the boost half way up: the attitude is shaken a little (yaw, pitch, roll, WIGGLE_ANGLE each
        // way, WIGGLE_STEP_TICKS per step), then back to the order's; again every WIGGLE_CYCLE_TICKS while it lasts. A
        // drone "stuck" in open space with its thrusters at full override came loose when it was turned a little.
        private static readonly double WIGGLE_ANGLE = MathHelperD.ToRadians(3.0);
        private const int WIGGLE_STEP_TICKS = 20;
        private const int WIGGLE_STEPS = 6;
        #region Timing
        private const int WIGGLE_START_TICKS = PUSH_BOOST_DELAY_TICKS + PUSH_BOOST_RAMP_TICKS / 2;
        private const int WIGGLE_TICKS = WIGGLE_STEP_TICKS * WIGGLE_STEPS;
        private const int WIGGLE_CYCLE_TICKS = WIGGLE_TICKS + 2 * 60;
        #endregion

        private bool UnstickWiggle(ref Vector3D fwd, ref Vector3D up)
        {
            int t = pushStallTicks - WIGGLE_START_TICKS;
            if (t < 0 || siteYielding || boring || activeFlightOrder == null) return false;
            t %= WIGGLE_CYCLE_TICKS;
            if (t >= WIGGLE_TICKS) return false;
            if (t == 0 && Log.DebugEnabled) Log.Debug("Drone {0}: not moving under thrust ({1:F2} m/s asked, {2:F2} moved): shaking its attitude {3:F0}°", Entity.EntityId, pushAsked, pushMoved, MathHelperD.ToDegrees(WIGGLE_ANGLE));
            int step = t / WIGGLE_STEP_TICKS;
            Vector3D f = Vector3D.Normalize(fwd), u = Vector3D.Normalize(up);
            Vector3D axis = step < 2 ? u : step < 4 ? Vector3D.Normalize(Vector3D.Cross(f, u)) : f;   // yaw, pitch, roll
            MatrixD m = MatrixD.CreateFromAxisAngle(axis, (step % 2 == 0 ? 1 : -1) * WIGGLE_ANGLE);
            fwd = Vector3D.TransformNormal(f, m);
            up = Vector3D.TransformNormal(u, m);
            return true;
        }

        // rad between the drone's attitude and fwd / up (the larger of the two)
        private double AngleOff(ref Vector3D fwd, ref Vector3D up)
        {
            MatrixD wm = flightState.WorldMatrix;
            double a = Math.Acos(MathHelperD.Clamp(Vector3D.Dot(wm.Forward, Vector3D.Normalize(fwd)), -1, 1));
            double b = Math.Acos(MathHelperD.Clamp(Vector3D.Dot(wm.Up, Vector3D.Normalize(up)), -1, 1));
            return Math.Max(a, b);
        }
        #endregion

        // Largest acceleration the drone can hold along u (world unit vector), gravity included.
        // Gravity is split per controller axis: a tilted drone spends part of each group just holding
        // its own weight (e.g. pitched 10° nose-down, the Backward group must also cancel g·sin10°).
        private double AvailableAccel(Vector3D u)
        {
            if (physicalMass <= 0) return 0.1;
            double invMass = 1.0 / physicalMass;
            double s = double.MaxValue;
            s = AxisLimitG(s, Vector3D.Dot(u, flightState.WorldMatrix.Right),   Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Right),
                EffectiveMax(Base6Directions.Direction.Right) * invMass,   EffectiveMax(Base6Directions.Direction.Left) * invMass);
            s = AxisLimitG(s, Vector3D.Dot(u, flightState.WorldMatrix.Up),      Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Up),
                EffectiveMax(Base6Directions.Direction.Up) * invMass,      EffectiveMax(Base6Directions.Direction.Down) * invMass);
            s = AxisLimitG(s, Vector3D.Dot(u, flightState.WorldMatrix.Forward), Vector3D.Dot(flightState.Gravity, flightState.WorldMatrix.Forward),
                EffectiveMax(Base6Directions.Direction.Forward) * invMass, EffectiveMax(Base6Directions.Direction.Backward) * invMass);
            if (s == double.MaxValue) s = 0.1;
            return MathHelperD.Clamp(s, 0.1, 50.0);
        }

        #region Max thrust (setting): the share of the strongest face's thrust used to accelerate and brake
        // LCD header: the name and, per face, the thrust the setting lets it use (the full ratings are in the terminal)
        private void RefreshThrustTable()
        {
            if (display == null || block == null) return;
            display.SetName(Nicknames.Of(block));
            double strongest = 0;
            for (int i = 0; i < 6; i++) strongest = Math.Max(strongest, ProfileMax(i));
            double cap = strongest * ThrustFraction;
            Func<Base6Directions.Direction, string> f = d => DroneStatusDisplay.Force(Math.Min(ProfileMax((int)d), cap));
            display.SetThrustTable(f(Base6Directions.Direction.Forward) + ", " + f(Base6Directions.Direction.Backward),
                                   f(Base6Directions.Direction.Left) + ", " + f(Base6Directions.Direction.Right),
                                   f(Base6Directions.Direction.Up) + ", " + f(Base6Directions.Direction.Down));
        }

        private const double MAX_THRUST_MIN_FRACTION = 0.01;   // 0 % on the slider still lets it move (1 %)
        private const double BRAKE_OF_CAP = 0.8;               // stops are planned with this much of the cap (the rest corrects)

        private double ThrustFraction
        {
            get { return settings != null ? MathHelperD.Clamp(settings.MaxThrustPercent / 100.0, MAX_THRUST_MIN_FRACTION, 1.0) : 0.5; }
        }

        // Thrust of the strongest face (N), learnt gains included
        private double StrongestFaceThrust()
        {
            double best = 0;
            for (int i = 0; i < 6; i++) best = Math.Max(best, EffectiveMax((Base6Directions.Direction)i));
            return best;
        }

        /// <summary>Acceleration the setting allows (m/s², gravity aside): Max thrust % of the strongest face, over the mass.</summary>
        private double AccelCap
        {
            get { return physicalMass > 0 ? Math.Max(0.05, ThrustFraction * StrongestFaceThrust() / physicalMass) : 0.1; }
        }

        /// <summary>What the drone may use along u: what it has there, at most the setting's cap.</summary>
        private double UsableAccel(Vector3D u)
        {
            return Math.Min(AvailableAccel(u), AccelCap);
        }

        /// <summary>The deceleration a stop is planned with along u: 'frac' of what it has there, at most BRAKE_OF_CAP of the cap.</summary>
        private double PlanBrake(Vector3D u, double frac)
        {
            return Math.Min(AvailableAccel(u) * frac, AccelCap * BRAKE_OF_CAP);
        }
        #endregion
        private static void GetLeg(FlightOrder o, out Vector3D a, out Vector3D t)
        {
            switch (o.Phase)
            {
                case FlightPhase.Transit:
                    a = o.TransitStart.ToVector3D();
                    t = o.ApproachFrom.ToVector3D();
                    break;
                case FlightPhase.Align:
                    a = t = o.ApproachFrom.ToVector3D();
                    break;   // zero-length line = hold the point
                default:
                    a = o.ApproachFrom.ToVector3D();
                    t = o.Target.ToVector3D();
                    break;
            }
        }
        private Vector3D ComputeApproachVelocity(FlightOrder o, double orientationError)
        {
            Vector3D frameVel = flightState.FrameVelocity;
            if (o.Phase == FlightPhase.MatchSpeed)
            {
                legPassed = false;
                legDir = Vector3D.Zero;
                return frameVel;      // hold still relative to the anchor until the speeds match
            }
            Vector3D rWorld = Vector3D.TransformNormal(o.ReferenceOffset.ToVector3D(), flightState.WorldMatrix);
            Vector3D p = flightState.Position + rWorld;                     // the point being positioned
            Vector3D a;
            Vector3D t;
            GetLeg(o, out a, out t);

            Vector3D line = t - a;
            double len = line.Length();
            Vector3D d = len > 1e-3 ? line / len : Vector3D.Zero;

            // Closest point on the line. Before capture it can't slide into the final leg,
            // so the drone always joins the line at least FINAL_LEG before the target.
            // A leg no longer than FINAL_LEG is all final leg: nothing to join "before" it, so no pin to its start (the
            // gate still holds the along speed back while off the line)
            double sMax = o.Captured || len <= FINAL_LEG ? len : Math.Max(0.0, len - FINAL_LEG);
            double s = MathHelperD.Clamp(Vector3D.Dot(p - a, d), 0.0, sMax);
            Vector3D crossTrack = a + d * s - p;
            double xt = crossTrack.Length();
            bool strict = o.LineTolerance > 0 && o.Phase == FlightPhase.Approach;   // final approach of a strict order
            double capture = strict ? o.LineTolerance : XT_CAPTURE;
            if (!o.Captured && xt < capture) o.Captured = true;
            // On the line anywhere along the leg counts too: measured only to the clamped point, a leg shorter than
            // FINAL_LEG (dock corridor legs: strict, not loose) pinned the drone to its start - the pull back there and the
            // gated push along cancelled out ~1.8 tolerances past it, 0.03 m/s asked, and it sat there until the timeout
            if (!o.Captured && len > 1e-3)
            {
                double sFree = MathHelperD.Clamp(Vector3D.Dot(p - a, d), 0.0, len);
                if ((a + d * sFree - p).LengthSquared() < capture * capture)
                {
                    o.Captured = true;
                    sMax = len;
                    s = sFree;
                    crossTrack = a + d * s - p;
                    xt = crossTrack.Length();
                }
            }
            // Route legs join their line anywhere. Uncaptured, a leg shorter than FINAL_LEG clamps the drone's point on
            // the line to the leg's start: after a loose arrival (up to 1.5 m off) it was pulled back there while
            // pushing on, and hovered in between, metres short of the target, until the task timed out.
            if (!o.Captured && o.LooseArrival)
            {
                o.Captured = true;
                sMax = len;
                s = MathHelperD.Clamp(Vector3D.Dot(p - a, d), 0.0, sMax);
                crossTrack = a + d * s - p;
                xt = crossTrack.Length();
            }

            double remaining = len - s;
            legDir = d;
            legRemaining = remaining;
            // Crossed the plane through the waypoint, or inside its bubble (pass-through legs: the waypoint tolerance)
            double passBubble = WaypointBubble(o, len);
            legPassed = len > 1e-3 && (Vector3D.Dot(p - t, d) >= 0 || (passBubble > 0 && Vector3D.DistanceSquared(p, t) < passBubble * passBubble));

            // Brake to the exit speed when a next leg is known, else to a stop (final-leg rules apply only then)
            double vExit = ExitSpeedFor(o);
            bool stopping = vExit <= 0;
            // Final leg: ApproachSpeed, FinalSpeed (e.g. docking at Safe speed) only in the last FINAL_SLOW_ZONE metres
            // (a dock approach doesn't crawl its whole 10 m)
            // (a braking curve down to FinalSpeed at FINAL_SLOW_ZONE, so it gets there slow enough)
            double finalSpeed = FinalSpeedFor(o);
            bool job = ReferenceEquals(o, constructionOrder);
            double brakeFrac = job ? JOB_BRAKE : TRANS_BRAKE;
            double slowBrake = len > 1e-3 ? PlanBrake(-d, brakeFrac) * 0.5 : 1.0;
            double maxSpeed = stopping && remaining < FINAL_LEG
                ? Math.Min(ApproachSpeed, Math.Sqrt(finalSpeed * finalSpeed + 2 * slowBrake * Math.Max(0, remaining - FINAL_SLOW_ZONE)))
                : MaxSpeed;

            double along = 0, profile = 0;
            overCurve = false;
            if (len > 1e-3)
            {
                double brake = PlanBrake(-d, brakeFrac);
                double closing = Math.Max(0, Vector3D.Dot(flightState.RelativeVelocity, d));
                double usable  = Math.Max(0, remaining - closing / Kp - (job && stopping ? closing * JOB_STOP_LAG : 0));   // distance eaten by controller lag
                if (stopping)
                    along = usable > TRANS_LINEAR
                        ? Math.Sqrt(2 * brake * usable)
                        : usable * Math.Sqrt(2 * brake / TRANS_LINEAR);
                else
                    along = Math.Sqrt(vExit * vExit + 2 * brake * usable);
                profile = along;
                along = Math.Min(along, maxSpeed);
                // A job's last stretch: never faster than a ramp to the final speed (a stop 1.5-2 s out at any speed)
                if (job && stopping) along = Math.Min(along, finalSpeed + JOB_RAMP * Math.Max(0, remaining));
                overCurve = job && stopping && closing > along + JOB_BRAKE_OVER;

                if (flightState.InGravity)
                {
                    double down = -Vector3D.Dot(d, flightState.GravityUp);     // > 0 when the line descends
                    if (down > 1e-3) along = Math.Min(along, MAX_DESCENT_SPEED / down);
                }
                if (o.SpeedCap > 0) along = Math.Min(along, o.SpeedCap);       // the whole order (a bore cuts its way)
                along = Math.Min(along, laneSpeedCap);                          // a flight lane: stoppable behind the drone ahead
            }

            // Don't advance while far off the line, or on the final leg while still turning
            double gate = strict
                ? MathHelperD.Clamp(2.0 - xt / o.LineTolerance, 0, 1)          // strict: full speed within tolerance, stop at 2x
                : MathHelperD.Clamp(1.0 - xt / (XT_CAPTURE * 4), 0, 1);
            if (stopping && remaining < FINAL_LEG && orientationError > (o.LooseArrival ? LOOSE_ORIENT_GATE : ORIENT_GATE)) gate = 0;
            // A tight route leg: turned to its attitude where it starts, then along it (TurnFirst)
            if (o.TurnFirst && o.Phase == FlightPhase.Approach && orientationError > LOOSE_ORIENT_GATE) gate = 0;
            if (!ecoActive && !flightState.InGravity && o.Watched && routeOwner != RouteOwner.None && !o.HoldAttitudeInTransit && len > 1e-3 && preflightStage == 0)
            {
                if (!ReferenceEquals(faceOrder, o)) { faceOrder = o; faceTicks = 0; faceCheck = 0; faceSeen = true; }
                if (--faceCheck < 0)
                {
                    faceCheck = 9;
                    var fpm = PathfindingManager.Instance;
                    PathQuery fq;
                    BuildPathQuery(out fq);
                    faceSeen = fpm == null || !AnyCameraOn() || fpm.ObservedRange(ref fq, d) >= Math.Min(len, FACE_SEEN_MIN);
                }
                if (!faceSeen && faceTicks < FACE_HOLD_TICKS)
                {
                    if (faceTicks == 0) if (Log.DebugEnabled) Log.Debug("Drone {0}: no camera looks along the leg ({1:F0} m): turning to face it first", Entity.EntityId, len);
                    faceTicks++;
                    gate = 0;
                }
            }

            Vector3D vCross = Vector3D.Zero;
            if (xt > 1e-3)
            {
                Vector3D xDir = crossTrack / xt;
                double xBrake = PlanBrake(-xDir, brakeFrac);
                double vx = Math.Min((strict ? XT_GAIN_STRICT : XT_GAIN) * xt, Math.Sqrt(2 * xBrake * xt));
                // Strict line, off it by more than its tolerance: at least XT_MIN_STRICT back towards it (the along speed is
                // gated to ~0 out there, so a weak pull back left the drone parked beside its line)
                if (strict && xt > o.LineTolerance) vx = Math.Max(vx, Math.Min(XT_MIN_STRICT, Math.Sqrt(2 * xBrake * xt)));
                vCross = xDir * Math.Min(maxSpeed, vx);
            }
            if (xtIntegralOrder != o) { xtIntegral = Vector3D.Zero; xtIntegralOrder = o; }
            if (strict && xt < o.LineTolerance * 4)
            {
                // Only across the line (the along part is the speed profile's); bounded, so it can't wind up
                xtIntegral += crossTrack * (XT_INTEGRAL_GAIN / TimeUtil.TICKS_PER_SECOND);
                if (len > 1e-3) xtIntegral -= d * Vector3D.Dot(xtIntegral, d);
                double li = xtIntegral.Length();
                if (li > XT_INTEGRAL_MAX) xtIntegral *= XT_INTEGRAL_MAX / li;
                vCross += xtIntegral;
            }
            else xtIntegral *= 0.9;
            Vector3D desired = d * (along * gate) + vCross;
            diagAlong = along;
            diagGate = gate;
            // The speed settings bound the whole vector (along + across + integral), not each part on its own
            double vCap = o.SpeedCap > 0 ? Math.Min(MaxSpeed, o.SpeedCap) : MaxSpeed;
            vCap = Math.Min(vCap, laneSpeedCap);
            double dl = desired.Length();
            if (dl > vCap) desired *= vCap / dl;
            SampleSpeedLimit(profile > maxSpeed + 0.05 && gate > 0.5, maxSpeed, stopping && remaining < FINAL_LEG, finalSpeed);

            // The reference point also moves when the drone rotates (v_ref = v + ω × r); compensate.
            // Anchored orders fly in the anchor's moving frame: add its velocity as feed-forward.
            return frameVel + desired - Vector3D.Cross(flightState.AngularVelocity, rWorld);
        }
        #region Physics wake
        // Havok puts a body that has been (nearly) still for a moment to sleep, and the game applies thruster force
        // only to awake bodies (MyThrusterBlockThrustComponent: AddForce activeOnly). It wakes the grid itself only when
        // an override value changes or the grid already moves - neither happens under a steady small command (settled
        // at an approach point, after a shared-site hold, the last metres): the drone then sat still with its thrusters
        // "on" (0.01 m/s for minutes; the push watch read it as pressed against something). Woken here every tick it
        // asks for thrust or torque.
        private int physicsWakes;   // per order, for the log

        private void KeepPhysicsAwake()
        {
            bool asking = gyroOverrideActive;
            for (int i = 0; i < 6 && !asking; i++) asking = groupThrottle[i] > 0;
            if (!asking) return;
            bool woke = false;
            for (int i = -1; i < droneGrids.Count; i++)
            {
                var g = i < 0 ? block.CubeGrid : droneGrids[i];
                if (g == null || g.Physics == null || g.Physics.IsActive) continue;
                g.Physics.Activate();
                woke = true;
            }
            if (woke && physicsWakes++ == 0)
                if (Log.DebugEnabled) Log.Debug("Drone {0}: grid physics asleep under thrust: woken (speed {1:F2} m/s)", Entity.EntityId, flightState.LinearVelocity.Length());
        }
        #endregion

        #region Push watch (pressed against something)
        // The command asks to move and the drone barely does: the hull is pressed against something (a block, terrain,
        // another drone) - or held by a lock. Measured on the command, so it also sees the small pushes of the last
        // metres, which the thrust-gain obstruction flag (10 % throttle and more) never does. Jobs react to it
        // (NavigateToolTo: back out, another face).
        private const double PUSH_MIN_SPEED = 0.2;        // m/s asked, at least
        private const double PUSH_MOVED_SHARE = 0.25;     // moving at less than this share of it along the command
        private const int PUSH_BLOCKED_TICKS = 4 * 60;    // for this long: blocked
        private int pushBlockedTicks;
        private Vector3D pushBlockedDir;                   // world: the way it pushes (and can't go)
        private double pushAsked, pushMoved;              // m/s, last sample (stall log)

        private void WatchPush(Vector3D cmdRel)
        {
            double c = cmdRel.Length();
            pushAsked = c;
            if (siteYielding || boring || c < PUSH_BOOST_MIN_SPEED) { pushMoved = 0; pushBlockedTicks = 0; pushStallTicks = 0; return; }   // bores cut their way
            Vector3D dir = cmdRel / c;
            pushMoved = Vector3D.Dot(flightState.RelativeVelocity, dir);
            // The push boost: asking (even a little) and not moving
            if (pushMoved >= c * 0.5) pushStallTicks = 0;
            else if (pushMoved < c * PUSH_MOVED_SHARE) pushStallTicks++;
            if (c < PUSH_MIN_SPEED) { pushBlockedTicks = 0; return; }
            if (pushMoved >= c * PUSH_MOVED_SHARE) { pushBlockedTicks = 0; return; }
            pushBlockedDir = pushBlockedTicks == 0 ? dir : Vector3D.Normalize(pushBlockedDir * 0.95 + dir * 0.05);
            if (++pushBlockedTicks == PUSH_BLOCKED_TICKS)
            {
                MatrixD wm = flightState.WorldMatrix;
                if (Log.DebugEnabled) Log.Debug("Drone {0}: pressed against something: asks {1:F2} m/s (F {2:F2} U {3:F2} R {4:F2}), moves {5:F2} m/s that way for {6} s; " + "thrust obstructed {7}, gear locked {8}, connector locked {9}; {10}", Entity.EntityId, c, Vector3D.Dot(dir, wm.Forward), Vector3D.Dot(dir, wm.Up), Vector3D.Dot(dir, wm.Right), pushMoved, PUSH_BLOCKED_TICKS / 60, thrustObstructedDir >= 0 ? ((Base6Directions.Direction)thrustObstructedDir).ToString() : "no", AnyGearLocked(), DockedConnector() != null || AnyConnectorLocked(), ThrustAndContactDiag());
            }
        }

        /// <summary>Pressed against something for PUSH_BLOCKED_TICKS (and still): 'away' the way back out (world).</summary>
        private bool PushBlocked(out Vector3D away)
        {
            away = -pushBlockedDir;
            return pushBlockedTicks >= PUSH_BLOCKED_TICKS && pushBlockedDir.LengthSquared() > 0.5;
        }

        /// <summary>
        /// Stall / push diagnostics: per face the thrust the game actually applies (IMyThrust.CurrentThrust, N) against
        /// the override asked, and whatever the hull box (+0.3 m) touches now. Thrust applied and no motion: something
        /// holds the drone; no thrust applied: the game ignores the override.
        /// </summary>
        private string ThrustAndContactDiag()
        {
            var sb = new System.Text.StringBuilder("thrust applied/asked");
            for (int d = 0; d < 6; d++)
            {
                double applied = 0, asked = 0;
                var list = allThrusters[d];
                for (int i = 0; i < list.Count; i++)
                {
                    var t = list[i];
                    if (t == null || t.Closed) continue;
                    applied += t.CurrentThrust;
                    asked += t.ThrustOverride;
                }
                if (applied < 1 && asked < 1) continue;
                sb.Append(' ').Append(((Base6Directions.Direction)d).ToString()[0]).Append(' ')
                  .Append(DroneStatusDisplay.Force(applied).Trim()).Append('/').Append(DroneStatusDisplay.Force(asked).Trim());
            }
            var phys = block.CubeGrid.Physics;
            sb.AppendFormat(", physics {0}", phys == null ? "none" : phys.IsActive ? "awake" : "asleep");
            if (phys != null)
            {
                // The body as Havok has it: its mass (a much bigger one: attached to something) and its own velocity
                sb.AppendFormat(", body mass {0:F0} kg (drone {1:F0} kg), body speed {2:F2} m/s, push boost x{3:F1}", phys.Mass, physicalMass,
                                phys.LinearVelocity.Length(), PushBoost);
            }
            if (block.CubeGrid.IsStatic) sb.Append(", GRID IS STATIC");
            // Grids physically joined to it (rotors, pistons, merge, locked gear / connector): they move with it
            diagGroup.Clear();
            block.CubeGrid.GetGridGroup(GridLinkTypeEnum.Physical).GetGrids(diagGroup);
            if (diagGroup.Count > 1)
            {
                sb.AppendFormat(", physically joined to {0} grid(s):", diagGroup.Count - 1);
                int shown = 0;
                for (int i = 0; i < diagGroup.Count && shown < 3; i++)
                {
                    if (diagGroup[i] == block.CubeGrid) continue;
                    sb.AppendFormat(" '{0}'{1}", diagGroup[i].DisplayName, diagGroup[i].IsStatic ? " (static)" : "");
                    shown++;
                }
            }
            diagGroup.Clear();
            // Other drones whose hull touches this one's (+0.3 m), or close
            if (localHullBox.Max.X >= localHullBox.Min.X)
            {
                MatrixD wmd = block.CubeGrid.WorldMatrix;
                var mine = new MyOrientedBoundingBoxD(HullCentreWorld, localHullBox.HalfExtents + new Vector3D(0.3), Quaternion.CreateFromRotationMatrix(wmd));
                for (int i = 0; i < allDrones.Count; i++)
                {
                    var other = allDrones[i];
                    if (other == this || other.block == null || other.block.Closed || other.localHullBox.Max.X < other.localHullBox.Min.X) continue;
                    Vector3D oc = other.HullCentreWorld;
                    double dist = Vector3D.Distance(oc, mine.Center);
                    if (dist > mine.HalfExtent.Length() + other.localHullBox.HalfExtents.Length() + 1) continue;
                    var theirs = new MyOrientedBoundingBoxD(oc, other.localHullBox.HalfExtents, Quaternion.CreateFromRotationMatrix(other.block.CubeGrid.WorldMatrix));
                    sb.AppendFormat(", drone {0} {1:F1} m away{2}", Nicknames.Of(other.block), dist, mine.Intersects(ref theirs) ? " TOUCHING" : "");
                }
            }
            var pm = Core.Pathfinding.PathfindingManager.Instance;
            if (pm != null && localHullBox.Max.X >= localHullBox.Min.X)
            {
                PathQuery q;
                BuildPathQuery(out q);
                q.SeeAll = true;
                var box = new MyOrientedBoundingBoxD(HullCentreWorld, localHullBox.HalfExtents + new Vector3D(0.3),
                                                     Quaternion.CreateFromRotationMatrix(flightState.WorldMatrix));
                pm.BeginPlan();
                bool free = pm.BoxFree(ref q, ref box);
                if (!free && pm.LastHitBlock != null)
                    sb.AppendFormat(", hull (+0.3 m) touches {0} on '{1}'", pm.LastHitBlock.Name, pm.LastHitBlock.Grid != null ? pm.LastHitBlock.Grid.Name : "?");
                else sb.Append(free ? ", hull (+0.3 m) touches nothing" : ", hull (+0.3 m) touches asteroid rock");
            }
            return sb.ToString();
        }

        private readonly List<IMyCubeGrid> diagGroup = new List<IMyCubeGrid>();

        private bool AnyGearLocked()
        {
            for (int i = 0; i < landingGears.Count; i++) if (landingGears[i].IsLocked) return true;
            return false;
        }

        private bool AnyConnectorLocked()
        {
            for (int i = 0; i < connectors.Count; i++) if (connectors[i].IsConnected) return true;
            return false;
        }
        #endregion
        #region Speed-limit watch
        // Share of recent flight (~30 s time constant) spent held at a speed setting: a timeout then says so (terminal,
        // LCD, broadcast controller). The settings are always obeyed, even if a task times out because of them.
        private const double SPEED_WATCH_ALPHA = 1.0 / 1800;
        private double speedBoundShare;
        private string speedCapName;
        private double speedCapValue;

        private void SampleSpeedLimit(bool bound, double cap, bool finalLeg, double finalSpeed)
        {
            if (bound && flightState.RelativeVelocity.Length() < cap * 0.85) bound = false;   // not yet up to it
            speedBoundShare += ((bound ? 1.0 : 0.0) - speedBoundShare) * SPEED_WATCH_ALPHA;
            if (!bound) return;
            speedCapValue = cap;
            if (cap >= MaxSpeed - 1e-3) speedCapName = Loc.T(MyStrings.Drone_MaxSpeed);
            else if (!finalLeg || cap >= ApproachSpeed - 1e-3) speedCapName = Loc.T(MyStrings.Drone_ApproachSpeed);
            else speedCapName = Math.Abs(finalSpeed - SafeSpeed) < 1e-3 ? Loc.T(MyStrings.Drone_SafeSpeed) : Loc.T(MyStrings.Drone_ApproachSpeed);
        }

        /// <summary>A timeout of 'what' while mostly held at a speed setting: said on the terminal / LCD and broadcast.</summary>
        private void NoteSpeedTimeout(string what)
        {
            if (speedBoundShare < 0.5 || speedCapName == null) return;
            string text = Loc.F(MyStrings.Drone_TimedOutHeld, what, speedCapName, speedCapValue);
            Report(text);
        }
        #endregion

        private double ExitSpeedFor(FlightOrder o)
        {
            return nextLeg == null ? 0 : ExitSpeedVia(o, nextLeg, false);
        }

        // The same with 'next' as the leg after 'o' ('peeked': the first queued leg, not nextLeg; the rest follow it)
        private double ExitSpeedVia(FlightOrder o, FlightOrder next, bool peeked)
        {
            if (o.Phase != FlightPhase.Approach || o.Behavior == WaypointBehavior.FullStop) return 0;
            double v = Math.Max(0, o.ExitSpeed);
            if (o.Behavior == WaypointBehavior.SlowApproach) v = Math.Min(v, ApproachSpeed);
            Vector3D a, t;
            GetLeg(o, out a, out t);
            v = Math.Min(v, TurnPassSpeed(a, o.Target.ToVector3D(), next.Target.ToVector3D()));   // the bend into the next leg
            v = Math.Min(v, StoppableSpeed(o, next, peeked));
            return Math.Min(v, MaxSpeed);
        }

        #region Bends: the speed a waypoint is passed at, from the drone's thrust
        // Share of the usable acceleration (Max thrust) planned for turning: the rest holds the line and brakes
        private const double TURN_ACCEL_SHARE = 0.5;
        private const double TURN_MIN_DEGREES = 2;   // straighter: no limit

        /// <summary>
        /// The fastest the drone can pass 'w' coming from 'a' and going on to 'b' and still follow the bend: the bend as a
        /// circle through the corner whose chord is the shorter leg (r = chord / (2 sin(turn / 2)): a rounded corner's
        /// chords give its arc's radius), v = sqrt(a_side x r), a_side = TURN_ACCEL_SHARE of the usable acceleration
        /// towards the inside of the bend. double.MaxValue for a straight pass.
        /// </summary>
        private double TurnPassSpeed(Vector3D a, Vector3D w, Vector3D b)
        {
            Vector3D din = w - a, dout = b - w;
            double lin = din.Length(), lout = dout.Length();
            if (lin < 1e-3 || lout < 1e-3) return double.MaxValue;
            din /= lin;
            dout /= lout;
            double turn = Math.Acos(MathHelperD.Clamp(Vector3D.Dot(din, dout), -1, 1));
            if (MathHelperD.ToDegrees(turn) < TURN_MIN_DEGREES) return double.MaxValue;
            Vector3D inward = dout - din;
            if (inward.LengthSquared() < 1e-9) return double.MaxValue;
            inward.Normalize();
            double radius = Math.Min(lin, lout) / (2 * Math.Sin(turn * 0.5));
            double side = UsableAccel(inward) * TURN_ACCEL_SHARE;
            return Math.Sqrt(Math.Max(0, side * radius));
        }
        #endregion

        private const int STOP_LOOKAHEAD_LEGS = 12;
        private readonly List<FlightOrder> stopChain = new List<FlightOrder>();

        // The fastest the drone may pass the end of 'o' and still make every following waypoint at its pass speed and stop
        // where the chain stops (short legs after a run-through - a rounded corner's chords, a staging leg - used to be
        // entered at up to twice the Approach speed, and a stop two legs on couldn't be made: it overshot into the ground)
        private double StoppableSpeed(FlightOrder o, FlightOrder next, bool peeked)
        {
            stopChain.Clear();
            stopChain.Add(next);
            bool skip = peeked;   // (the first queued leg is 'next' itself)
            foreach (var q in queuedLegs)
            {
                if (skip) { skip = false; continue; }
                if (stopChain.Count >= STOP_LOOKAHEAD_LEGS) break;
                stopChain.Add(q);
            }
            // Backwards from the last leg looked at (a stop is assumed after it: conservative)
            double vNext = 0;   // the fastest the leg after this one may be entered
            for (int i = stopChain.Count - 1; i >= 0; i--)
            {
                var leg = stopChain[i];
                Vector3D from = (i == 0 ? o : stopChain[i - 1]).Target.ToVector3D();
                Vector3D d = leg.Target.ToVector3D() - from;
                double len = d.Length();
                double pass = 0;   // this leg's speed at its end
                if (i < stopChain.Count - 1 && leg.Behavior != WaypointBehavior.FullStop)
                {
                    pass = Math.Max(0, leg.ExitSpeed);
                    if (leg.Behavior == WaypointBehavior.SlowApproach) pass = Math.Min(pass, ApproachSpeed);
                    pass = Math.Min(pass, TurnPassSpeed(from, leg.Target.ToVector3D(), stopChain[i + 1].Target.ToVector3D()));
                    pass = Math.Min(pass, vNext);
                }
                double cap = leg.SpeedCap > 0 ? leg.SpeedCap : MaxSpeed;
                double brake = len > 1e-3 ? PlanBrake(-d / len, ReferenceEquals(o, constructionOrder) ? JOB_BRAKE : TRANS_BRAKE) : 1;
                vNext = Math.Min(cap, Math.Sqrt(pass * pass + 2 * brake * len));
            }
            stopChain.Clear();
            return vNext;
        }
        private Vector3D RateLimitCommand(Vector3D target)
        {
            Vector3D delta = target - commandedVelocity;
            double len = delta.Length();
            if (len > 1e-6)
            {
                // Max thrust setting: the command changes at most at the usable acceleration; over the braking curve (it would
                // overshoot) the emergency share of what it has
                double maxStep = (overCurve ? AvailableAccel(delta / len) * EMERGENCY_FRACTION : UsableAccel(delta / len)) / TimeUtil.TICKS_PER_SECOND;
                if (len > maxStep) delta *= maxStep / len;
            }
            commandedVelocity += delta;
            return commandedVelocity;
        }
        // Net acceleration a along u needs thrust accel (a·comp − gAxis) on this axis, which must stay
        // inside [−negCap, posCap]. Returns the tighter of s and this axis' limit on a.
        private static double AxisLimitG(double s, double comp, double gAxis, double posCap, double negCap)
        {
            if (Math.Abs(comp) < 1e-3) return s;
            double limit = comp > 0 ? (posCap + gAxis) / comp : (negCap - gAxis) / -comp;
            return Math.Min(s, limit);
        }
        // force: Newtons, signed along the +axis (Up / Right / Forward)
        private void ApplyAxisForce(double force,
            Base6Directions.Direction positive, Base6Directions.Direction negative,
            double positiveMax, double negativeMax)
        {
            if (force >= 0)
            {
                SetDirectionalThrustOverride(negative, 0);
                SetDirectionalThrustOverride(positive, positiveMax > 0 ? force / positiveMax : 0);
            }
            else
            {
                SetDirectionalThrustOverride(positive, 0);
                SetDirectionalThrustOverride(negative, negativeMax > 0 ? -force / negativeMax : 0);
            }
        } 
        #region Thrust gain learning
        // Real acceleration per unit of estimated thrust, per thruster group (index = Base6Directions.Direction).
        // Corrects errors in MaxEffectiveThrust / mass so the braking plan and the throttle match reality.
        private const double GAIN_LEARN_RATE = 0.02;
        private const double GAIN_MIN = 0.5, GAIN_MAX = 1.5;
        private const double GAIN_OBSTRUCTED_RATIO = 0.25;   // below this share of the expected push: obstructed, not learned
        #region Timing
        private const int GAIN_OBSTRUCTED_TICKS = 180;       // 3 s of that: flag it (LCD warning)
        #endregion
        private readonly int[] obstructedTicks = new int[6];
        private int thrustObstructedDir = -1;
        private readonly double[] thrustGain         = { 1, 1, 1, 1, 1, 1 };
        private readonly double[] reportedThrustGain = { 1, 1, 1, 1, 1, 1 };
        private readonly double[] groupThrottle      = new double[6];   // throttle applied last tick
        private readonly double[] groupThrottleAvg   = new double[6];   // ~0.5 s average, for "steady" detection
        private Vector3D lastLinearVelocity;

        private float ProfileMax(int dir)
        {
            switch ((Base6Directions.Direction)dir)
            {
                case Base6Directions.Direction.Forward:  return combinedThrustProfile.Forward.Max;
                case Base6Directions.Direction.Backward: return combinedThrustProfile.Backward.Max;
                case Base6Directions.Direction.Left:     return combinedThrustProfile.Left.Max;
                case Base6Directions.Direction.Right:    return combinedThrustProfile.Right.Max;
                case Base6Directions.Direction.Up:       return combinedThrustProfile.Up.Max;
                default:                                 return combinedThrustProfile.Down.Max;
            }
        }
        private double EffectiveMax(Base6Directions.Direction dir)
        {
            return ProfileMax((int)dir) * thrustGain[(int)dir];
        }
        private void LearnThrustGains()
        {
            Vector3D thrustAccel = (flightState.LinearVelocity - lastLinearVelocity) * TimeUtil.TICKS_PER_SECOND
                                 - flightState.Gravity;                         // what the thrusters produced
            lastLinearVelocity = flightState.LinearVelocity;

            for (int i = 0; i < 6; i++)
                groupThrottleAvg[i] += (groupThrottle[i] - groupThrottleAvg[i]) / 30.0;

            LearnAxis(ref thrustAccel, flightState.WorldMatrix.Forward, Base6Directions.Direction.Forward, Base6Directions.Direction.Backward);
            LearnAxis(ref thrustAccel, flightState.WorldMatrix.Up,      Base6Directions.Direction.Up,      Base6Directions.Direction.Down);
            LearnAxis(ref thrustAccel, flightState.WorldMatrix.Right,   Base6Directions.Direction.Right,   Base6Directions.Direction.Left);
        }
        private void LearnAxis(ref Vector3D thrustAccel, Vector3D axis, Base6Directions.Direction pos, Base6Directions.Direction neg)
        {
            if (physicalMass <= 0) return;
            int p = (int)pos, n = (int)neg;
            int active = groupThrottle[p] > 0 ? p : (groupThrottle[n] > 0 ? n : -1);   // ApplyAxisForce drives one side only
            // The obstruction flag needs consecutive samples of the group actually pushing
            if (active != p) ClearObstructed(p);
            if (active != n) ClearObstructed(n);
            if (active < 0) return;
            if (groupThrottle[active] < 0.1 || Math.Abs(groupThrottle[active] - groupThrottleAvg[active]) > 0.02)
            {
                ClearObstructed(active);   // not pushing hard / not steady yet
                return;
            }

            double expected = groupThrottle[active] * ProfileMax(active) / physicalMass;    // nominal, before correction
            if (expected < 0.5) return;
            double measured = Vector3D.Dot(thrustAccel, axis) * (active == p ? 1 : -1);
            double ratio = measured / expected;
            if (ratio < GAIN_OBSTRUCTED_RATIO)
            {
                // Next to no effect: something is in the way (or pushing back), not a weak thruster group.
                // Learning from this would cripple the drone for the rest of the flight.
                if (++obstructedTicks[active] > GAIN_OBSTRUCTED_TICKS && thrustObstructedDir != active)
                {
                    thrustObstructedDir = active;
                    if (Log.DebugEnabled) Log.Debug("Drone {0}: thrust obstructed: {1} group at {2:P0} throttle gives {3:F2} m/s² of the {4:F2} expected", Entity.EntityId, (Base6Directions.Direction)active, groupThrottle[active], measured, expected);
                }
                return;
            }
            obstructedTicks[active] = 0;
            if (thrustObstructedDir == active) thrustObstructedDir = -1;
            ratio = MathHelperD.Clamp(ratio, GAIN_MIN, GAIN_MAX);
            thrustGain[active] += (ratio - thrustGain[active]) * GAIN_LEARN_RATE;
        }

        private void ClearObstructed(int dir)
        {
            obstructedTicks[dir] = 0;
            if (thrustObstructedDir == dir) thrustObstructedDir = -1;
        }

        // Each take-off starts from the thrusters' own figures: gains learned on another load / in another place
        // (or while pushing against something) don't carry over
        private void ResetThrustGains()
        {
            for (int i = 0; i < 6; i++)
            {
                thrustGain[i] = 1;
                obstructedTicks[i] = 0;
            }
            thrustObstructedDir = -1;
        }
        // Debug aid: echo the learned factors to the block's custom info when any moved by more than 0.05
        private void ReportThrustGains()
        {
            bool changed = false;
            for (int i = 0; i < 6; i++)
                if (Math.Abs(thrustGain[i] - reportedThrustGain[i]) > 0.05) { changed = true; break; }
            if (!changed) return;
            for (int i = 0; i < 6; i++)
                reportedThrustGain[i] = thrustGain[i];
            if (Log.DebugEnabled) Log.Debug("Drone {6}: thrust gain F{0:F2} B{1:F2} L{2:F2} R{3:F2} U{4:F2} D{5:F2}", thrustGain[0], thrustGain[1], thrustGain[2], thrustGain[3], thrustGain[4], thrustGain[5], _entityId);
        }
        #endregion

        private readonly double[] directionalThrustCache = new double[6] {
            -1.0,
            -1.0,
            -1.0,
            -1.0,
            -1.0,
            -1.0,
        };
        private void SetDirectionalThrustOverride(Base6Directions.Direction direction, double thrustAmount)
        {
            float value = MathHelper.Clamp((float)thrustAmount, 0f, 1f);
            groupThrottle[(int)direction] = value;   // recorded before the write-skip, for thrust-gain learning
            // Small changes are skipped, but never a move off zero (or back to it): fine settling on a heavy drone asks
            // for a throttle of a few thousandths, which would otherwise never be written and the drone creeps / stalls
            float cached = (float)directionalThrustCache[(int)direction];
            if ((cached == 0f) == (value == 0f) && Math.Abs(cached - value) < (value < 0.05f ? 0.0005f : 0.005f))
                return;
            directionalThrustCache[(int)direction] = value;

            var thrusters = allThrusters[(int)direction];
            for (int i = 0; i < thrusters.Count; i++)
            {
                IMyThrust t = thrusters[i];
                if (!t.IsWorking || !t.IsFunctional) continue;
                t.ThrustOverridePercentage = value;
            }
        }
        private void ClearAllThrustOverrides()
        {
            if (!IsServer) return;
            for (int i = 0; i < 6; i++)
            {
                foreach(IMyThrust thruster in allThrusters[i])
                {
                    thruster.ThrustOverridePercentage = 0f;
                }
                directionalThrustCache[i] = -1.0d;
                groupThrottle[i] = 0;
            }
            thrustOverridesActive = false;
            if (shipController != null)
                shipController.DampenersOverride = true;
        }

        private void UpdateIntegralTerms(double localForwardSpeed, double localUpSpeed, double localRightSpeed)
        {
            double dt = 1.0d / TimeUtil.TICKS_PER_SECOND; // UpdateBeforeSimulation runs at a fixed 60Hz tick

            double max = boring ? INTEGRAL_MAX_BORING : INTEGRAL_MAX;
            // Winding back (the error against the integral: the command turned round) INTEGRAL_UNWIND x faster: at the
            // plain gain a full integral took ~10 s to undo at 0.5 m/s of error, pushing the old way all that time
            integralForward = MathHelperD.Clamp(integralForward + localForwardSpeed * IntegralGain(localForwardSpeed, integralForward) * dt, -max, max);
            integralUp      = MathHelperD.Clamp(integralUp      + localUpSpeed      * IntegralGain(localUpSpeed, integralUp) * dt, -max, max);
            integralRight   = MathHelperD.Clamp(integralRight   + localRightSpeed   * IntegralGain(localRightSpeed, integralRight) * dt, -max, max);
        }
        private const double INTEGRAL_UNWIND = 5.0;
        private static double IntegralGain(double err, double integral)
        {
            return err * integral < 0 ? INTEGRAL_GAIN * INTEGRAL_UNWIND : INTEGRAL_GAIN;
        }
        private void ResetIntegralTerms()
        {
            integralForward = 0.0;
            integralUp = 0.0;
            integralRight = 0.0;
        }
        #endregion


        #region Debug Flight
        private static string ConvertVectorToGPS(string name, Vector3D position)
        {
            return string.Format("GPS:{0}:{1:F2}:{2:F2}:{3:F2}:#FF75C9F1:",
                name, position.X, position.Y, position.Z);
        }

        private static Vector3D? ParseGPSString(string gpsString)
        {
            if (string.IsNullOrEmpty(gpsString))
                return null;
            var parts = gpsString.Split(':');
            if (parts.Length < 5 || !parts[0].Equals("GPS", StringComparison.OrdinalIgnoreCase))
                return null;
            double x, y, z;
            if (double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x) &&
                double.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y) &&
                double.TryParse(parts[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z))
                return new Vector3D(x, y, z);
            return null;
        }
        #endregion

        #region Terminal Properties

        public bool Terminal_Enabled
        {
            get { return settings != null && settings.IsEnabled; }
            set
            {
                if (settings != null) {
                    if (settings.IsEnabled == value) return;
                    settings.IsEnabled = value;
                    if (IsServer && initialized)   // clients only mirror the flag; the server acts on it
                    {
                        if (settings.IsEnabled)
                        {
                            CheckCapabilities();
                            ApplyOperationMode();
                            Report(MyStrings.Drone_AIEnabled, settings.OperationMode);
                        }
                        else DisableAI();
                    }
                    SaveSettings();
                    SyncSetting(DroneSettingKey.Enabled);
                    RefreshTerminal();   // controls that depend on the AI being off (operation mode)
                }
            }
        }

        // Changed only with the AI off (terminal); the server re-applies the mode's side effects when the AI goes on
        public long Terminal_OperationModeValue
        {
            get { return settings != null ? (long)settings.OperationMode : 0L; }
            set
            {
                if (settings == null || value < 0 || value > (long)OperationMode.ManagedByPlayer) return;   // CombatHandover: obsolete
                if ((long)settings.OperationMode == value) return;
                settings.OperationMode = (OperationMode)value;
                SaveSettings();
                SyncSetting(DroneSettingKey.OperationModeValue);
                RefreshTerminal();   // job / debug controls enable by mode
            }
        }

        public void Terminal_SetCurrentAsHome()
        {
            // Docked to one of our / our faction's connectors: that connector becomes home, with this exact pose
            RequestAction(DroneAction.SetCurrentAsHome);
        }


        public const float WAYPOINT_TOLERANCE_MIN = 0f, WAYPOINT_TOLERANCE_MAX = 500f;   // combat drones: arriving "near" is enough
        private const float TRANSIT_TOLERANCE_MAX = 50f;   // orders other than player / combat route legs (work, docking, job legs): the old limit
        private float WaypointTol { get { return settings != null ? Math.Max(0.5f, settings.WaypointTolerance) : 5f; } }   // 0 means as close as it gets

        /// <summary>
        /// Radius round a pass-through leg's waypoint within which it counts as passed (handed over to the next leg): the
        /// drone's waypoint tolerance, at most TRANSIT_TOLERANCE_MAX and half the leg. 0 (only the plane through the
        /// waypoint): full stops, strict / corridor legs, direct approaches, the work position, the dock. Before, route and
        /// sweep legs ignored the tolerance: line control held the drone on the exact point until it crossed that plane.
        /// </summary>
        private double WaypointBubble(FlightOrder o, double len)
        {
            if (o.Behavior == WaypointBehavior.FullStop || o.LineTolerance > 0 || o.DirectApproach
                || ReferenceEquals(o, constructionOrder) || ReferenceEquals(o, dockingOrder)) return 0;
            return Math.Min(Math.Min(WaypointTol, TRANSIT_TOLERANCE_MAX), len * 0.5);
        }
        public float Terminal_WaypointTolerance
        {
            get { return settings != null ? settings.WaypointTolerance : 5f; }
            set
            {
                if (settings == null) return;
                settings.WaypointTolerance = MathHelper.Clamp(value, WAYPOINT_TOLERANCE_MIN, WAYPOINT_TOLERANCE_MAX);
                SaveSettings();
                SyncSetting(DroneSettingKey.WaypointTolerance);
            }
        }

        // Each clamped on its own; odd combinations (approach > max...) are flagged in the LCD header, not corrected
        public const float MAX_SPEED_MIN = 0f, MAX_SPEED_MAX = 1000f;
        public const float APPROACH_SPEED_MIN = 0f, APPROACH_SPEED_MAX = 100f;
        public const float SAFE_SPEED_MIN = 0f, SAFE_SPEED_MAX = 50f;

        public const float MAX_THRUST_MIN = 0f, MAX_THRUST_MAX = 100f;

        public float Terminal_MaxThrustPercent
        {
            get { return settings != null ? settings.MaxThrustPercent : 50f; }
            set
            {
                if (settings == null) return;
                settings.MaxThrustPercent = MathHelper.Clamp(value, MAX_THRUST_MIN, MAX_THRUST_MAX);
                SaveSettings();
                SyncSetting(DroneSettingKey.MaxThrustPercent);
                RefreshThrustTable();
            }
        }

        public float Terminal_MaxSpeed
        {
            get { return settings != null ? settings.MaxSpeed : 50f; }
            set { if (settings != null) { settings.MaxSpeed = MathHelper.Clamp(value, MAX_SPEED_MIN, MAX_SPEED_MAX); SaveSettings(); SyncSetting(DroneSettingKey.MaxSpeed); } }
        }

        public float Terminal_ApproachSpeed
        {
            get { return settings != null ? settings.ApproachSpeed : 10f; }
            set { if (settings != null) { settings.ApproachSpeed = MathHelper.Clamp(value, APPROACH_SPEED_MIN, APPROACH_SPEED_MAX); SaveSettings(); SyncSetting(DroneSettingKey.ApproachSpeed); } }
        }

        public float Terminal_SafeSpeed
        {
            get { return settings != null ? settings.SafeSpeed : 2.5f; }
            set { if (settings != null) { settings.SafeSpeed = MathHelper.Clamp(value, SAFE_SPEED_MIN, SAFE_SPEED_MAX); SaveSettings(); SyncSetting(DroneSettingKey.SafeSpeed); } }
        }

        // Max load, percent (0–200). Writer text shows the resulting mass limit.
        public float Terminal_MaxLoadGravity
        {
            get { return settings != null ? settings.MaxLoadGravity : 80f; }
            set { if (settings != null) { settings.MaxLoadGravity = MathHelper.Clamp(value, 0f, 200f); loadLevel = 0; SaveSettings(); SyncSetting(DroneSettingKey.MaxLoadGravity); } }
        }
        public float Terminal_MaxLoadSpace
        {
            get { return settings != null ? settings.MaxLoadSpace : 80f; }
            set { if (settings != null) { settings.MaxLoadSpace = MathHelper.Clamp(value, 0f, 200f); loadLevel = 0; SaveSettings(); SyncSetting(DroneSettingKey.MaxLoadSpace); } }
        }
        public void Terminal_WriteMaxLoad(StringBuilder sb, bool gravity)
        {
            if (settings == null) return;
            float pct = gravity ? settings.MaxLoadGravity : settings.MaxLoadSpace;
            double mass = (gravity ? MaxMassGravity() : MaxMassSpace()) * pct / 100.0;
            if (mass >= 10000) sb.AppendLoc(MyStrings.Drone_T, pct.ToString("F0"), (mass / 1000).ToString("F1"));
            else sb.AppendLoc(MyStrings.Drone_Kg, pct.ToString("F0"), mass.ToString("F0"));
        }

        // LCD output
        public Color Terminal_LcdForeground
        {
            get { return settings != null ? new Color(settings.LcdForeground) : new Color(0, 255, 0); }
            set { if (settings != null) { settings.LcdForeground = value.PackedValue; display.MarkStyleDirty(); SaveSettings(); SyncSetting(DroneSettingKey.LcdForeground); } }
        }
        public Color Terminal_LcdBackground
        {
            get { return settings != null ? new Color(settings.LcdBackground) : new Color(32, 32, 32); }
            set { if (settings != null) { settings.LcdBackground = value.PackedValue; display.MarkStyleDirty(); SaveSettings(); SyncSetting(DroneSettingKey.LcdBackground); } }
        }
        public float Terminal_LcdFontSize
        {
            get { return settings != null ? settings.LcdFontSize : 0.6f; }
            set { if (settings != null) { settings.LcdFontSize = MathHelper.Clamp(value, 0.1f, 2f); display.MarkStyleDirty(); SaveSettings(); SyncSetting(DroneSettingKey.LcdFontSize); } }
        }
        public bool Terminal_LcdShowHeader
        {
            get { return settings != null && settings.LcdShowHeader; }
            set { if (settings != null) { settings.LcdShowHeader = value; display.MarkStyleDirty(); SaveSettings(); SyncSetting(DroneSettingKey.LcdShowHeader); } }
        }

        /// <summary>Home connector, or a parking spot / recharge connector (park mode).</summary>
        public void Terminal_GoHome()
        {
            RequestAction(DroneAction.GoHome);
        }

        public void Terminal_StopOrders()
        {
            RequestAction(DroneAction.StopOrders);
        }

        public bool Terminal_AlignToPGravity
        {
            get { return settings != null && settings.AlignToPGravity; }
            set { if (settings != null) { settings.AlignToPGravity = value; SaveSettings(); SyncSetting(DroneSettingKey.AlignToPGravity); } }
        }

        public float Terminal_MaxPitchDegrees
        {
            get { return settings != null ? settings.PGravityAlignMaxPitchDegrees : 45f; }
            set { if (settings != null) { settings.PGravityAlignMaxPitchDegrees = MathHelper.Clamp(value, 0f, 90f); SaveSettings(); SyncSetting(DroneSettingKey.MaxPitchDegrees); } }
        }

        public float Terminal_MaxRollDegrees
        {
            get { return settings != null ? settings.PGravityAlignMaxRollDegrees : 45f; }
            set { if (settings != null) { settings.PGravityAlignMaxRollDegrees = MathHelper.Clamp(value, 0f, 90f); SaveSettings(); SyncSetting(DroneSettingKey.MaxRollDegrees); } }
        }

        /// <summary>The nickname as set (empty: logs show the controller's name).</summary>
        public string Nickname { get { return settings != null ? settings.Nickname ?? "" : ""; } }

        public string Terminal_Nickname
        {
            set
            {
                if (settings == null) return;
                value = value != null ? value.Trim() : "";
                if (settings.Nickname == value) return;
                settings.Nickname = value;
                SaveSettings();
                SyncSetting(DroneSettingKey.Nickname);
            }
        }

        public StringBuilder Terminal_LCDScreenTag
        {
            get { return settings != null ? new StringBuilder(settings.LCDScreenTag) : new StringBuilder(""); }
            set
            {
                if (settings == null) return;
                string tag = value != null ? value.ToString().Trim() : "";
                settings.LCDScreenTag = tag.Length > 0 ? tag : "[AutomataDrone]";
                if (shipController != null) display.Bind(shipController, settings.LCDScreenTag);
                SaveSettings(); SyncSetting(DroneSettingKey.LCDScreenTag);
            }
        }

        public bool Terminal_MonitorHydrogen
        {
            get { return settings != null && settings.MonitorHydrogenLevels; }
            set { if (settings != null) { settings.MonitorHydrogenLevels = value; SaveSettings(); SyncSetting(DroneSettingKey.MonitorHydrogen); } }
        }

        public float Terminal_H2RefuelThreshold
        {
            get { return settings != null ? settings.HydrogenRefuelThreshold : 25f; }
            set { if (settings != null) { settings.HydrogenRefuelThreshold = MathHelper.Clamp(value, 5f, 50f); SaveSettings(); SyncSetting(DroneSettingKey.H2RefuelThreshold); } }
        }

        public float Terminal_H2OperationalThreshold
        {
            get { return settings != null ? settings.HydrogenOperationalThreshold : 50f; }
            set { if (settings != null) { settings.HydrogenOperationalThreshold = MathHelper.Clamp(value, 10f, 95f); SaveSettings(); SyncSetting(DroneSettingKey.H2OperationalThreshold); } }
        }

        public bool Terminal_AlwaysRefuel
        {
            get { return settings != null && settings.AlwaysRefuelWhenDocked; }
            set { if (settings != null) { settings.AlwaysRefuelWhenDocked = value; SaveSettings(); SyncSetting(DroneSettingKey.AlwaysRefuel); } }
        }

        public bool Terminal_MonitorBattery
        {
            get { return settings != null && settings.MonitorBatteryLevels; }
            set { if (settings != null) { settings.MonitorBatteryLevels = value; SaveSettings(); SyncSetting(DroneSettingKey.MonitorBattery); } }
        }

        public float Terminal_BatteryRefuelThreshold
        {
            get { return settings != null ? settings.BatteryRefuelThreshold : 20f; }
            set { if (settings != null) { settings.BatteryRefuelThreshold = MathHelper.Clamp(value, 5f, 50f); SaveSettings(); SyncSetting(DroneSettingKey.BatteryRefuelThreshold); } }
        }

        public float Terminal_BatteryOperationalThreshold
        {
            get { return settings != null ? settings.BatteryOperationalThreshold : 80f; }
            set { if (settings != null) { settings.BatteryOperationalThreshold = MathHelper.Clamp(value, 10f, 95f); SaveSettings(); SyncSetting(DroneSettingKey.BatteryOperationalThreshold); } }
        }

        public StringBuilder Terminal_Debug_SetOrientationTargetInput
        {
            get
            {
                if (settings == null) return new StringBuilder("");
                return new StringBuilder(ConvertVectorToGPS(Loc.T(MyStrings.Drone_Orientation), orientationTarget));
            }
            set
            {
                if (settings == null) return;
                Vector3D? pos = ParseGPSString(value != null ? value.ToString() : null);
                if (pos.HasValue)
                {
                    orientationTargetDebug = pos.Value;
                }
            }
        }

        public void Terminal_Debug_SetOrientationTarget()
        {
            RequestAction(new DroneActionPacket { Action = DroneAction.Orient, VectorA = Vector3DData.FromVector3D(orientationTargetDebug), HasVectorA = true });
        }
        public StringBuilder Textbox_Debug_NavigationTargetGPS
        {
            get {
                return navDebugTarget.HasValue ? new StringBuilder(ConvertVectorToGPS("DebugNavTarget", navDebugTarget.Value)) : new StringBuilder();
            }
            set { navDebugTarget = ParseGPSString(value != null ? value.ToString() : null); }
        }
        public StringBuilder Textbox_Debug_NavigationTargetGPSApproachFrom
        {
            get
            {
                return navDebugTargetApproachFrom.HasValue
                    ? new StringBuilder(ConvertVectorToGPS("DebugNavTargetApproachFrom", navDebugTargetApproachFrom.Value))
                    : new StringBuilder();
            }
            set
            {
                if (settings == null) return;
                string text = value != null ? value.ToString() : null;
                navDebugTargetApproachFrom = ParseGPSString(text);
                navDebugApproachInvalid = !navDebugTargetApproachFrom.HasValue && !string.IsNullOrWhiteSpace(text);
            }
        }

        #region Terminal - custom nav (debug)
        // The line under the label: what custom routes are (its tooltip; a label has none)
        public void Terminal_CustomNavInfoContent(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            items.Add(new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(Loc.T(MyStrings.Drone_CustomNavInfo)),
                                                      MyStringId.GetOrCompute(Loc.T(MyStrings.Drone_CustomNavInfoTooltip)), null));
        }

        // The list: "GPS ..." from "GPS ..." per entry, by its number
        public void Terminal_CustomNavContent(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            for (int i = 0; i < customNav.Count; i++)
            {
                var e = customNav[i];
                int id = customNavIds[i];
                string target = ConvertVectorToGPS("WP" + id, e.Key);
                string text = e.Value.HasValue ? Loc.F(MyStrings.Drone_NavWaypointFrom, target, ConvertVectorToGPS("WP" + id + " from", e.Value.Value)) : target;
                var item = new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(text), MyStringId.NullOrEmpty, id);
                items.Add(item);
                if (customNavSel.Contains(id)) selected.Add(item);
            }
        }

        public void Terminal_CustomNavSelect(List<MyTerminalControlListBoxItem> selected)
        {
            customNavSel.Clear();
            if (selected == null) return;
            for (int i = 0; i < selected.Count; i++) if (selected[i].UserData is int) customNavSel.Add((int)selected[i].UserData);
        }

        // A waypoint at the end of the list: its number, its attitude (zero: none)
        private void AddCustomNav(Vector3D target, Vector3D? from, Vector3D fwd, Vector3D up)
        {
            customNav.Add(new KeyValuePair<Vector3D, Vector3D?>(target, from));
            customNavAtt.Add(new KeyValuePair<Vector3D, Vector3D>(fwd, up));
            customNavIds.Add(customNavNext++);
        }

        private void ClearCustomNav()
        {
            customNav.Clear();
            customNavAtt.Clear();
            customNavIds.Clear();
            customNavSel.Clear();
            customNavNext = 1;
        }

        public void Terminal_CustomNavAdd()
        {
            if (!navDebugTarget.HasValue) { Feedback(MyStrings.Drone_NavInvalidTargetGPS); return; }
            if (navDebugApproachInvalid) { Feedback(MyStrings.Drone_NavInvalidApproachGPS); return; }
            if (CustomNavPoints() + (navDebugTargetApproachFrom.HasValue ? 2 : 1) > MAX_ROUTE_POINTS) { Feedback(MyStrings.Drone_NavRouteFull, MAX_ROUTE_POINTS); return; }
            AddCustomNav(navDebugTarget.Value, navDebugTargetApproachFrom, Vector3D.Zero, Vector3D.Zero);
            navDebugTarget = null;
            navDebugTargetApproachFrom = null;
            navDebugApproachInvalid = false;
            RefreshTerminal();
        }

        /// <summary>Remove: the selected waypoints (one or more); the others keep their numbers.</summary>
        public void Terminal_CustomNavRemove()
        {
            if (customNavSel.Count == 0) return;
            for (int i = customNav.Count - 1; i >= 0; i--)
            {
                if (!customNavSel.Contains(customNavIds[i])) continue;
                customNav.RemoveAt(i);
                customNavAtt.RemoveAt(i);
                customNavIds.RemoveAt(i);
            }
            customNavSel.Clear();
            RefreshTerminal();
        }

        public void Terminal_CustomNavClear()
        {
            ClearCustomNav();
            RefreshTerminal();
        }

        // The list as one route, in order: each target after its approach point
        // ---- Recording (this machine; not saved): the drone's hull centre every few seconds while the player flies it ----
        private const float RECORD_SECONDS_MIN = 0.5f, RECORD_SECONDS_MAX = 10f, RECORD_SECONDS_STEP = 0.5f;
        private const double MERGE_WITHIN = 0.5;        // m: commit merges waypoints closer than this into their midpoint (duplicates)
        private const double STRAIGHT_TOLERANCE = 1.0;  // m: commit drops a waypoint within this of the line past it
        private bool recording;
        private float recordSeconds = 2f;
        private int recordLast = int.MinValue / 2;
        // Show waypoints: the list as temporary GPS markers of this player's (hashes), until then
        private readonly List<int> navGps = new List<int>();
        private long navGpsIdentity;
        private int navGpsUntil;

        public float Terminal_RecordSeconds
        {
            get { return recordSeconds; }
            set { recordSeconds = MathHelper.Clamp(value, RECORD_SECONDS_MIN, RECORD_SECONDS_MAX); }
        }

        public bool RecordControlsEnabled { get { return IsManagedByPlayer; } }

        /// <summary>The record frequency one step (0.5 s) up / down (toolbar); nothing past the ends or while the
        /// controls are off.</summary>
        public void Terminal_RecordSecondsStep(int sign)
        {
            if (!RecordControlsEnabled) return;
            float v = recordSeconds + RECORD_SECONDS_STEP * Math.Sign(sign);
            if (v < RECORD_SECONDS_MIN - 0.001f || v > RECORD_SECONDS_MAX + 0.001f) return;
            recordSeconds = MathHelper.Clamp(v, RECORD_SECONDS_MIN, RECORD_SECONDS_MAX);
            RefreshTerminal();
        }

        public void Terminal_RecordAddWaypoint()
        {
            if (!RecordControlsEnabled) return;
            AddRecordedWaypoint(true);
        }

        public void Terminal_RecordStart()
        {
            if (!RecordStartEnabled) return;
            recording = true;
            recordLast = int.MinValue / 2;   // a waypoint where it is now: joined to the last one by a straight line
            Feedback(MyStrings.Drone_NavRecordingStarted, recordSeconds);
            RefreshTerminal();
        }

        public void Terminal_RecordStop()
        {
            if (!RecordStopEnabled) return;
            recording = false;
            Feedback(MyStrings.Drone_NavRecordingStopped, customNav.Count);
            RefreshTerminal();
        }

        public bool RecordStartEnabled { get { return RecordControlsEnabled && !recording; } }
        public bool RecordStopEnabled { get { return RecordControlsEnabled && recording; } }
        public bool RecordCommitEnabled { get { return RecordControlsEnabled && !recording && customNav.Count > 0; } }

        private void RecordWaypoints10()
        {
            if (navGps.Count > 0 && MyAPIGateway.Session.GameplayFrameCounter > navGpsUntil) { HideNavGps(); RefreshTerminal(); }
            if (!recording) return;
            int now = MyAPIGateway.Session.GameplayFrameCounter;
            if (now - recordLast < recordSeconds * 60) return;
            recordLast = now;
            AddRecordedWaypoint(false);
        }

        // The drone's hull centre as a waypoint (target only); not within half a metre of the last one (hovering)
        private void AddRecordedWaypoint(bool manual)
        {
            Vector3D here = localHullBox.Max.X >= localHullBox.Min.X ? Entity.GetPosition() + Vector3D.TransformNormal(localHullBox.Center, Entity.WorldMatrix)
                                                                    : (Entity as IMyCubeBlock).CubeGrid.WorldAABB.Center;
            if (!manual && customNav.Count > 0 && Vector3D.DistanceSquared(customNav[customNav.Count - 1].Key, here) < 0.25) return;
            if (CustomNavPoints() + 1 > MAX_ROUTE_POINTS)
            {
                recording = false;
                NavNotice(MyStrings.Drone_NavMaxWaypoints);
                RefreshTerminal();
                return;
            }
            AddCustomNav(here, null, Entity.WorldMatrix.Forward, Entity.WorldMatrix.Up);   // its attitude as the player flies it
            if (manual || customNav.Count == 1 || customNav.Count % 10 == 0) RefreshTerminal();   // (the list: not at every sample)
        }

        private int CustomNavPoints()
        {
            int points = 0;
            for (int i = 0; i < customNav.Count; i++) points += customNav[i].Value.HasValue ? 2 : 1;
            return points;
        }

        // A message for the drone's LCD where it can go there (the server: single player, the host), else the terminal
        private void NavNotice(MyStringId format, params object[] args)
        {
            if (IsServer) Report(format, args);
            else Feedback(format, args);
        }

        /// <summary>
        /// Commit: the list as one route (each target after its approach point), cleaned up - duplicates out, waypoints
        /// within MERGE_WITHIN of each other merged into their midpoint - into the route memory as a custom route of the
        /// player's (server: there the ones (almost) in line with their neighbours go, STRAIGHT_TOLERANCE, where the
        /// shortcut is clear). The list empties.
        /// </summary>
        public void Terminal_RecordCommit()
        {
            if (!RecordCommitEnabled) return;
            var raw = new List<Vector3D>();
            var rawAtt = new List<KeyValuePair<Vector3D, Vector3D>>();
            for (int i = 0; i < customNav.Count; i++)
            {
                if (customNav[i].Value.HasValue) { raw.Add(customNav[i].Value.Value); rawAtt.Add(customNavAtt[i]); }
                raw.Add(customNav[i].Key);
                rawAtt.Add(customNavAtt[i]);
            }
            var clean = new List<Vector3D>();
            var cleanAtt = new List<KeyValuePair<Vector3D, Vector3D>>();
            CleanRoute(raw, rawAtt, clean, cleanAtt, null);
            if (clean.Count < 2) { Feedback(MyStrings.Drone_NavNoWaypoints); return; }
            var points = new List<Vector3DData>(clean.Count);
            var fwds = new List<Vector3DData>(clean.Count);
            var ups = new List<Vector3DData>(clean.Count);
            for (int i = 0; i < clean.Count; i++)
            {
                points.Add(Vector3DData.FromVector3D(clean[i]));
                fwds.Add(Vector3DData.FromVector3D(cleanAtt[i].Key));
                ups.Add(Vector3DData.FromVector3D(cleanAtt[i].Value));
            }
            RequestAction(new DroneActionPacket { Action = DroneAction.CommitRoute, Points = points, Forwards = fwds, Ups = ups });
            Feedback(MyStrings.Drone_NavRouteCleaned, raw.Count, clean.Count);
            ClearCustomNav();
            HideNavGps();
            RefreshTerminal();
        }

        // The waypoints cleaned up (into 'outPts'), each with its recorded attitude (a merged run: its first one's).
        // 'clear' (a, b, forward, up: the hull flying a -> b in that attitude is clear): straight stretches are dropped
        // only where the shortcut is; null: duplicates only (the client: the server has the scene)
        private static void CleanRoute(List<Vector3D> raw, List<KeyValuePair<Vector3D, Vector3D>> rawAtt, List<Vector3D> outPts,
                                       List<KeyValuePair<Vector3D, Vector3D>> outAtt, Func<Vector3D, Vector3D, Vector3D, Vector3D, bool> clear)
        {
            // Duplicates; then runs of waypoints within MERGE_WITHIN of the run's first: their midpoint
            var merged = new List<Vector3D>();
            var mergedAtt = new List<KeyValuePair<Vector3D, Vector3D>>();
            int i = 0;
            while (i < raw.Count)
            {
                Vector3D sum = raw[i];
                int n = 1, j = i + 1;
                while (j < raw.Count && Vector3D.DistanceSquared(raw[j], raw[i]) < MERGE_WITHIN * MERGE_WITHIN) { sum += raw[j]; n++; j++; }
                Vector3D mid = sum / n;
                if (merged.Count == 0 || Vector3D.DistanceSquared(merged[merged.Count - 1], mid) > 0.01) { merged.Add(mid); mergedAtt.Add(rawAtt[i]); }
                i = j;
            }
            // Straight stretches: a waypoint within STRAIGHT_TOLERANCE of the line between the ones kept around it goes
            // (Douglas-Peucker, iterative)
            if (merged.Count < 3 || clear == null) { outPts.AddRange(merged); outAtt.AddRange(mergedAtt); return; }
            var keep = new bool[merged.Count];
            keep[0] = keep[merged.Count - 1] = true;
            var stack = new Stack<KeyValuePair<int, int>>();
            stack.Push(new KeyValuePair<int, int>(0, merged.Count - 1));
            while (stack.Count > 0)
            {
                var s = stack.Pop();
                if (s.Value - s.Key < 2) continue;
                int far = -1;
                double farD = -1;
                Vector3D a = merged[s.Key], ab = merged[s.Value] - a;
                double len2 = ab.LengthSquared();
                for (int k = s.Key + 1; k < s.Value; k++)
                {
                    double t = len2 > 1e-6 ? MathHelperD.Clamp(Vector3D.Dot(merged[k] - a, ab) / len2, 0, 1) : 0;
                    double d = Vector3D.DistanceSquared(merged[k], a + ab * t);
                    if (d > farD) { farD = d; far = k; }
                }
                // In line, and the shortcut clear (in the attitude flown at its start): the ones between go
                if (farD <= STRAIGHT_TOLERANCE * STRAIGHT_TOLERANCE && clear(a, merged[s.Value], mergedAtt[s.Key].Key, mergedAtt[s.Key].Value)) continue;
                keep[far] = true;
                stack.Push(new KeyValuePair<int, int>(s.Key, far));
                stack.Push(new KeyValuePair<int, int>(far, s.Value));
            }
            for (int k = 0; k < merged.Count; k++)
                if (keep[k]) { outPts.Add(merged[k]); outAtt.Add(mergedAtt[k]); }
        }

        /// <summary>Show waypoints (a switch): the list's waypoints as temporary GPS markers of this player's, by their
        /// numbers (added silently); off again by itself after the debug draw time.</summary>
        public bool Terminal_ShowWaypoints
        {
            get { return navGps.Count > 0; }
            set
            {
                if (!IsManagedByPlayer || value == (navGps.Count > 0)) return;   // (the switch is off outside debug)
                HideNavGps();
                if (value) ShowWaypoints();
                RefreshTerminal();
            }
        }

        private void ShowWaypoints()
        {
            if (customNav.Count == 0 || MyAPIGateway.Session == null || MyAPIGateway.Session.Player == null || MyAPIGateway.Session.GPS == null) return;
            navGpsIdentity = MyAPIGateway.Session.Player.IdentityId;
            var tb = Entity as Sandbox.ModAPI.IMyTerminalBlock;
            string tag = Loc.F(MyStrings.Drone_NavWaypointGpsDescription, tb != null ? tb.CustomName : "");
            for (int i = 0; i < customNav.Count; i++)
            {
                int id = customNavIds[i];
                if (customNav[i].Value.HasValue) ShowNavGps(Loc.F(MyStrings.Drone_NavWaypointGpsFrom, id), tag, customNav[i].Value.Value);
                ShowNavGps(Loc.F(MyStrings.Drone_NavWaypointGps, id), tag, customNav[i].Key);
            }
            navGpsUntil = MyAPIGateway.Session.GameplayFrameCounter + DebugDrawTimeoutTicks;
        }

        private void ShowNavGps(string name, string description, Vector3D at)
        {
            var gps = MyAPIGateway.Session.GPS.Create(name, description, at, true, true);   // temporary: not saved
            gps.GPSColor = Color.Cyan;
            MyAPIGateway.Session.GPS.AddGps(navGpsIdentity, gps);                     // hidden: no sound
            MyAPIGateway.Session.GPS.SetShowOnHud(navGpsIdentity, gps.Hash, true);    // shown: no sound either
            navGps.Add(gps.Hash);
        }

        private void HideNavGps()
        {
            if (navGps.Count == 0 || MyAPIGateway.Session == null || MyAPIGateway.Session.GPS == null) { navGps.Clear(); return; }
            for (int i = 0; i < navGps.Count; i++) MyAPIGateway.Session.GPS.RemoveGps(navGpsIdentity, navGps[i]);
            navGps.Clear();
        }

        public void Terminal_CustomNavNavigate()
        {
            if (customNav.Count == 0) { Feedback(MyStrings.Drone_NavNoWaypoints); return; }
            var points = new List<Vector3DData>();
            for (int i = 0; i < customNav.Count; i++)
            {
                if (customNav[i].Value.HasValue) points.Add(Vector3DData.FromVector3D(customNav[i].Value.Value));
                points.Add(Vector3DData.FromVector3D(customNav[i].Key));
            }
            RequestAction(new DroneActionPacket { Action = DroneAction.NavigateRoute, Points = points });
        }
        #endregion

        #region Terminal - place mount (debug)
        public void Terminal_Debug_MountListContent(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            AddMountItem(items, selected, welder, MOUNT_WELDER, Loc.T(MyStrings.Drone_Welder));
            AddMountItem(items, selected, grinder, MOUNT_GRINDER, Loc.T(MyStrings.Drone_Grinder));
            AddMountItem(items, selected, drill, MOUNT_DRILL, Loc.T(MyStrings.Drone_Drill));
            // Connectors: use "Go home" (docking)
        }
        private void AddMountItem(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected,
                                  IMyCubeBlock b, int code, string text)
        {
            if (b == null) return;
            var item = new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(text), MyStringId.NullOrEmpty, code);
            items.Add(item);
            if (code == debugMountSelection) selected.Add(item);
        }
        public void Terminal_Debug_SelectMount(List<MyTerminalControlListBoxItem> selected)
        {
            object data = selected != null && selected.Count > 0 ? selected[0].UserData : null;
            debugMountSelection = data is int ? (int)data : MOUNT_NONE;
        }
        public StringBuilder Textbox_Debug_PlaceMountTargetGPS
        {
            get { return debugMountTarget.HasValue ? new StringBuilder(ConvertVectorToGPS("DebugMountTarget", debugMountTarget.Value)) : new StringBuilder(); }
            set { debugMountTarget = ParseGPSString(value != null ? value.ToString() : null); }
        }
        public void Terminal_Debug_PlaceMount()
        {
            if (!debugMountTarget.HasValue) { Feedback(MyStrings.Drone_MountInvalidTargetGPS); return; }
            if (debugMountSelection == MOUNT_NONE) { Feedback(MyStrings.Drone_MountSelectAMountFirst); return; }
            RequestAction(new DroneActionPacket { Action = DroneAction.PlaceMount, Code = debugMountSelection,
                VectorA = Vector3DData.FromVector3D(debugMountTarget.Value), HasVectorA = true });
        }

        private void ExecutePlaceMount(int code, Vector3D target)
        {
            FlightOrder order = null;
            string name;
            switch (code)
            {
                case MOUNT_WELDER:  name = Loc.T(MyStrings.Drone_WelderLower);  order = RouteWorkAt(ref welderMount, target);  break;
                case MOUNT_GRINDER: name = Loc.T(MyStrings.Drone_GrinderLower); order = RouteWorkAt(ref grinderMount, target); break;
                case MOUNT_DRILL:   name = Loc.T(MyStrings.Drone_DrillLower);   order = RouteWorkAt(ref drillMount, target);   break;
                default:
                    Report(MyStrings.Drone_MountSelectAMountFirst);
                    return;
            }
            if (order == null) { Report(MyStrings.Drone_MountNotAvailable, name); return; }
            Report(MyStrings.Drone_MountM, name, Vector3D.Distance(flightState.Position, order.Target.ToVector3D()));
        }
        #endregion

        #region Terminal - home connector & observation area
        public bool HasHomeConnector { get { return settings != null && settings.HomeConnectorId != 0; } }

        // Owner/faction check is repeated at a low rate (ownership can change); cached in between.
        public IMyShipConnector GetHomeConnector()
        {
            if (settings == null || settings.HomeConnectorId == 0) return null;
            int now = MyAPIGateway.Session.GameplayFrameCounter;
            if (homeConnector != null && !homeConnector.Closed && homeConnector.EntityId == settings.HomeConnectorId
                && now - homeConnectorCheckedFrame < 100)
                return homeConnector;
            homeConnector = AnchorDirectory.Resolve(block, settings.HomeConnectorId) as IMyShipConnector;
            homeConnectorCheckedFrame = now;
            return homeConnector;
        }

        public void Terminal_HomeConnectorListContent(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            var none = new MyTerminalControlListBoxItem(MyStrings.Drone_NonePark,
                MyStrings.Drone_ManagedByOrchestratorWithLanding, 0L);
            items.Add(none);
            if (settings == null || AutomataSession.Instance == null) return;
            RequestAnchorListIfStale();
            bool found = false;
            var entries = AutomataSession.Instance.Anchors.Get(block);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Kind != AnchorKind.Connector || !AnchorDirectory.ViewerAllowed(entries[i].OwnerId)) continue;
                var item = new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(FormatAnchor(entries[i])), MyStringId.NullOrEmpty, entries[i].EntityId);
                items.Add(item);
                if (entries[i].EntityId == settings.HomeConnectorId) { selected.Add(item); found = true; }
            }
            if (!found && settings.HomeConnectorId == 0) selected.Add(none);
        }

        public void Terminal_SelectHomeConnector(List<MyTerminalControlListBoxItem> selected)
        {
            if (settings == null || selected == null || selected.Count == 0 || !(selected[0].UserData is long)) return;
            long id = (long)selected[0].UserData;
            if (id == settings.HomeConnectorId) return;
            RequestAction(new DroneActionPacket { Action = DroneAction.SelectHomeConnector, Id = id });
        }

        // Server: only ids from this drone's filtered list (drone owner AND requesting player), or none
        private void ExecuteSelectHomeConnector(long id, long identity)
        {
            if (id != 0 && !IsListedAnchor(id, AnchorKind.Connector, identity)) return;
            if (id == settings.HomeConnectorId) return;
            settings.HomeConnectorId = id;
            settings.HomeDockConnectorId = 0;
            settings.HomeDockRecorded = false;
            homeConnector = null;
            if (id == 0 && settings.ObservationAreaDraw) Terminal_ObservationAreaDraw = false;
            var home = GetHomeConnector();
            if (home != null && initialized)
            {
                if (EnsureDockPose(home, true)) Report(MyStrings.Drone_HomeSet, home.CustomName);
                else Report(MyStrings.Drone_HomeSetNoDroneConnector, home.CustomName);
            }
            SaveSettings();
            SyncSetting(DroneSettingKey.HomeConnector);   // clients: selection + observation-area controls
            RefreshTerminal();
        }

        public void Terminal_ScanAnchors()
        {
            RequestAction(DroneAction.ScanAnchors);
        }

        private void ExecuteScanAnchors(ulong steamId, long identity)
        {
            if (AutomataSession.Instance == null) return;
            int wait;
            if (!AutomataSession.Instance.Anchors.TryManualScan(block, out wait))
            {
                Report(MyStrings.Drone_ScanWaitS, wait);
                return;
            }
            Report(MyStrings.Drone_ScanConnectorsBeaconsInRange, AutomataSession.Instance.Anchors.Get(block).Count);
            SendAnchorList(steamId, identity);
        }

        // "Add by name": exact connector name, searched within the server's name-search radius
        private string connectorNameQuery = "";
        public StringBuilder Textbox_ConnectorNameQuery
        {
            get { return new StringBuilder(connectorNameQuery); }
            set { connectorNameQuery = value != null ? value.ToString() : ""; }
        }

        public void Terminal_AddConnectorByName()
        {
            if (string.IsNullOrWhiteSpace(connectorNameQuery)) { Feedback(MyStrings.Drone_AddEnterAConnectorName); return; }
            RequestAction(new DroneActionPacket { Action = DroneAction.AddConnectorByName, Text = connectorNameQuery.Trim() });
        }

        private void ExecuteAddConnectorByName(string name, ulong steamId, long identity)
        {
            if (AutomataSession.Instance == null || block == null || string.IsNullOrWhiteSpace(name)) return;
            int wait;
            int added = AutomataSession.Instance.Anchors.TryAddByName(block, name, identity, out wait);
            if (added < 0) { Report(MyStrings.Drone_AddWaitS, wait); return; }
            if (added == 0) { Report(MyStrings.Drone_AddConnectorNotFound, name); return; }
            Report(added == 1 ? MyStrings.Drone_AddedMatchingConnector : MyStrings.Drone_AddedMatchingConnectors, added);
            SendAnchorList(steamId, identity);
        }

        // viewerIdentity: the player asking (server side); 0 = the local player (UI)
        private bool IsListedAnchor(long id, AnchorKind kind, long viewerIdentity = 0)
        {
            if (AutomataSession.Instance == null) return false;
            var entries = AutomataSession.Instance.Anchors.Get(block);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].EntityId != id || entries[i].Kind != kind) continue;
                return viewerIdentity != 0 ? AnchorDirectory.IsAllowed(viewerIdentity, entries[i].OwnerId)
                                           : AnchorDirectory.ViewerAllowed(entries[i].OwnerId);
            }
            return false;
        }

        private static string FormatAnchor(AnchorEntry e)
        {
            return e.Distance >= 1000
                ? Loc.F(MyStrings.Drone_Km, e.Name, e.Distance / 1000.0)
                : Loc.F(MyStrings.Drone_M, e.Name, e.Distance);
        }

        public bool Terminal_ObservationAreaDraw
        {
            get { return settings != null && settings.ObservationAreaDraw; }
            set
            {
                if (settings == null) return;
                bool on = value && GetHomeConnector() != null;
                settings.ObservationAreaDraw = on;
                observationDrawStartFrame = MyAPIGateway.Session.GameplayFrameCounter;
                if (on) RequestClientSettings();
                UpdateDrawRequest();
            }
        }

        // axis: 0 = X (width, right), 1 = Y (height, up), 2 = Z (depth, forward)
        // axis: 0 = X, 1 = Y, 2 = Z (Vector3I.AxisValue uses Base6Directions.Axis, where 0 is Z)
        private static int GetAxis(Vector3I v, int axis)
        {
            return axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        }

        // Whole observation area at once (received from the network): clamped like the sliders
        private void SetObservationArea(Vector3I size, Vector3I offset)
        {
            if (settings == null) return;
            settings.ObservationAreaSizeBlocks = Vector3IData.FromVector3I(Vector3I.Clamp(size, new Vector3I(OBSERVATION_SIZE_MIN), new Vector3I(OBSERVATION_SIZE_MAX)));
            settings.ObservationAreaOffsetBlocks = Vector3IData.FromVector3I(Vector3I.Clamp(offset, new Vector3I(-OBSERVATION_OFFSET_MAX), new Vector3I(OBSERVATION_OFFSET_MAX)));
            SaveSettings();
            SyncSetting(DroneSettingKey.ObservationArea);
        }

        private static Vector3I WithAxis(Vector3I v, int axis, int value)
        {
            if (axis == 0) v.X = value; else if (axis == 1) v.Y = value; else v.Z = value;
            return v;
        }

        // in blocks (1 block = OBSERVATION_UNIT metres)
        public int Terminal_GetObservationSize(int axis)
        {
            return settings != null ? GetAxis(settings.ObservationAreaSizeBlocks.ToVector3I(), axis) : 5;
        }
        public void Terminal_SetObservationSize(int axis, float value)
        {
            if (settings == null) return;
            Vector3I v = settings.ObservationAreaSizeBlocks.ToVector3I();
            v = WithAxis(v, axis, MathHelper.Clamp((int)Math.Round(value), OBSERVATION_SIZE_MIN, OBSERVATION_SIZE_MAX));
            settings.ObservationAreaSizeBlocks = Vector3IData.FromVector3I(v);
            SaveSettings();
            SyncSetting(DroneSettingKey.ObservationArea);
        }
        public int Terminal_GetObservationOffset(int axis)
        {
            return settings != null ? GetAxis(settings.ObservationAreaOffsetBlocks.ToVector3I(), axis) : 0;
        }
        public void Terminal_SetObservationOffset(int axis, float value)
        {
            if (settings == null) return;
            Vector3I v = settings.ObservationAreaOffsetBlocks.ToVector3I();
            v = WithAxis(v, axis, MathHelper.Clamp((int)Math.Round(value), -OBSERVATION_OFFSET_MAX, OBSERVATION_OFFSET_MAX));
            settings.ObservationAreaOffsetBlocks = Vector3IData.FromVector3I(v);
            SaveSettings();
            SyncSetting(DroneSettingKey.ObservationArea);
        }

        #region GPS observation area (stand-alone)
        /// <summary>Stand-alone: the observation area centred on the selected GPS point (offsets off).</summary>
        public bool Terminal_ObservationAtGps
        {
            get { return settings != null && settings.ObservationAreaAtGps; }
            set
            {
                if (settings == null) return;
                SetObservationGps(value, settings.ObservationGpsName, settings.ObservationGpsSet ? (Vector3D?)settings.ObservationGpsPosition.ToVector3D() : null);
            }
        }

        public string Terminal_ObservationGpsName { get { return settings != null ? settings.ObservationGpsName : null; } }
        public Vector3D? Terminal_ObservationGpsPosition
        {
            get { return settings != null && settings.ObservationGpsSet ? (Vector3D?)settings.ObservationGpsPosition.ToVector3D() : null; }
        }

        /// <summary>The GPS point the area is centred on (a terminal selection).</summary>
        public void Terminal_SetObservationGps(string name, Vector3D position)
        {
            if (settings == null) return;
            SetObservationGps(settings.ObservationAreaAtGps, name, position);
        }

        private void SetObservationGps(bool on, string name, Vector3D? position)
        {
            if (settings == null) return;
            settings.ObservationAreaAtGps = on;
            settings.ObservationGpsName = name;
            settings.ObservationGpsSet = position.HasValue;
            settings.ObservationGpsPosition = position.HasValue ? Vector3DData.FromVector3D(position.Value) : default(Vector3DData);
            SaveSettings();
            SyncSetting(DroneSettingKey.ObservationGps);
            RefreshTerminal();   // the offset sliders / GPS list enable with it
        }

        private static string EncodeGps(string name, Vector3DData pos, bool set)
        {
            if (!set) return "";
            Vector3D p = pos.ToVector3D();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return (name ?? "").Replace("\n", " ") + "\n" + p.X.ToString("R", inv) + ";" + p.Y.ToString("R", inv) + ";" + p.Z.ToString("R", inv);
        }

        private static bool DecodeGps(string text, out string name, out Vector3D pos)
        {
            name = null;
            pos = Vector3D.Zero;
            if (string.IsNullOrEmpty(text)) return false;
            int nl = text.LastIndexOf('\n');
            if (nl < 0) return false;
            var parts = text.Substring(nl + 1).Split(';');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double x, y, z;
            if (parts.Length != 3 || !double.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out x)
                || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out y)
                || !double.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out z)) return false;
            name = text.Substring(0, nl);
            pos = new Vector3D(x, y, z);
            return true;
        }

        // The GPS point when the area is centred on one (stand-alone, checked, a point selected)
        private bool ObservationGps(out Vector3D point)
        {
            point = Vector3D.Zero;
            if (settings == null || !settings.ObservationAreaAtGps || !settings.ObservationGpsSet
                || settings.OperationMode != OperationMode.StandAlone) return false;
            point = settings.ObservationGpsPosition.ToVector3D();
            return true;
        }
        #endregion

        /// <summary>
        /// Observation area in world space: box matrix (home connector orientation, box centre) and half extents.
        /// Centred on the selected GPS point instead when "GPS observation area" is on (offsets ignored).
        /// </summary>
        public bool TryGetObservationArea(out MatrixD boxMatrix, out Vector3D halfExtents)
        {
            boxMatrix = MatrixD.Identity;
            halfExtents = Vector3D.Zero;
            var home = GetHomeConnector();
            if (home == null || settings == null) return false;
            MatrixD m = home.WorldMatrix;
            Vector3I size = Vector3I.Clamp(settings.ObservationAreaSizeBlocks.ToVector3I(),
                new Vector3I(OBSERVATION_SIZE_MIN), new Vector3I(OBSERVATION_SIZE_MAX));
            Vector3I offset = Vector3I.Clamp(settings.ObservationAreaOffsetBlocks.ToVector3I(),
                new Vector3I(-OBSERVATION_OFFSET_MAX), new Vector3I(OBSERVATION_OFFSET_MAX));
            // Even sizes: shift half a block so the faces land on block boundaries around the connector's cell
            Vector3D centerBlocks = new Vector3D(
                offset.X + ((size.X & 1) == 0 ? 0.5 : 0),
                offset.Y + ((size.Y & 1) == 0 ? 0.5 : 0),
                offset.Z + ((size.Z & 1) == 0 ? 0.5 : 0));
            boxMatrix = m;
            Vector3D gps;
            boxMatrix.Translation = ObservationGps(out gps) ? gps : AnchorToWorldPoint(ref m, centerBlocks * OBSERVATION_UNIT);
            halfExtents = new Vector3D(size.X, size.Y, size.Z) * (OBSERVATION_UNIT * 0.5);   // symmetric: Z sign irrelevant
            return true;
        }

        /// <summary>
        /// Called from the session's Draw() (clients only). Returns false to stop being drawn.
        /// </summary>
        public void StopDebugDraw()
        {
            if (settings != null) settings.ObservationAreaDraw = false;
            // Multiplayer client: the server stops sending this player the route (else only its subscription's expiry did)
            if (navDrawOn && !IsServer) RequestAction(new DroneActionPacket { Action = DroneAction.DrawNavigation, Code = 0 });
            StopNavigationDraw();
        }

        public bool DrawDebug()
        {
            if (settings == null || Entity == null || Entity.MarkedForClose)
                return false;
            bool area = DrawObservationArea();
            bool nav = DrawNavigationTargets();
            return area || nav;
        }

        // Keeps the session drawing this drone while any overlay is on
        private void UpdateDrawRequest()
        {
            if (AutomataSession.Instance != null)
                AutomataSession.Instance.RequestDraw(this, (settings != null && settings.ObservationAreaDraw) || navDrawOn);
        }

        private bool DrawObservationArea()
        {
            if (!settings.ObservationAreaDraw) return false;
            if (MyAPIGateway.Session.GameplayFrameCounter - observationDrawStartFrame > DebugDrawTimeoutTicks)
            {
                settings.ObservationAreaDraw = false;
                return false;
            }
            MatrixD boxMatrix;
            Vector3D half;
            if (!TryGetObservationArea(out boxMatrix, out half))
            {
                settings.ObservationAreaDraw = false;
                return false;
            }
            var localBox = new BoundingBoxD(-half, half);
            // Translucent faces, plus a grid of ~2.5 m cells on every face (like the tool-sphere overlay)
            Color faces = Color.GreenYellow * 0.15f;
            Color grid = Color.GreenYellow * 0.6f;
            var cells = new Vector3I(
                Math.Max(1, (int)Math.Round(half.X * 2 / OBSERVATION_GRID_CELL)),
                Math.Max(1, (int)Math.Round(half.Y * 2 / OBSERVATION_GRID_CELL)),
                Math.Max(1, (int)Math.Round(half.Z * 2 / OBSERVATION_GRID_CELL)));
            // keep line size 0.002, makes an elegant box
            MySimpleObjectDraw.DrawTransparentBox(ref boxMatrix, ref localBox, ref faces, ref faces, MySimpleObjectRasterizer.Solid, cells,
                0.002f, DrawMaterial, null, false, -1, BlendTypeEnum.Standard);
            MySimpleObjectDraw.DrawTransparentBox(ref boxMatrix, ref localBox, ref grid, ref grid, MySimpleObjectRasterizer.Wireframe, cells,
                0.002f, null, DrawMaterial, false, -1, BlendTypeEnum.SDR);
            return true;
        }
        #endregion

        #region Terminal - relative navigation (debug)
        public void Terminal_Debug_AnchorListContent(List<MyTerminalControlListBoxItem> items, List<MyTerminalControlListBoxItem> selected)
        {
            if (settings == null || AutomataSession.Instance == null) return;
            RequestAnchorListIfStale();
            var home = GetHomeConnector();
            if (home != null && AnchorDirectory.ViewerAllowed(home.OwnerId))
            {
                var item = new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(Loc.F(MyStrings.Drone_HomeColonArg0, home.CustomName)), MyStringId.NullOrEmpty, home.EntityId);
                items.Add(item);
                if (debugAnchorId == home.EntityId) selected.Add(item);
            }
            var entries = AutomataSession.Instance.Anchors.Get(block);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Kind != AnchorKind.Beacon || !AnchorDirectory.ViewerAllowed(entries[i].OwnerId)) continue;
                var item = new MyTerminalControlListBoxItem(MyStringId.GetOrCompute(Loc.F(MyStrings.Drone_Beacon, FormatAnchor(entries[i]))), MyStringId.NullOrEmpty, entries[i].EntityId);
                items.Add(item);
                if (entries[i].EntityId == debugAnchorId) selected.Add(item);
            }
        }
        public void Terminal_Debug_SelectAnchor(List<MyTerminalControlListBoxItem> selected)
        {
            debugAnchorId = selected != null && selected.Count > 0 && selected[0].UserData is long ? (long)selected[0].UserData : 0;
        }
        public StringBuilder Textbox_Debug_RelativeOffset
        {
            get
            {
                return debugRelativeOffset.HasValue
                    ? new StringBuilder(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}, {1:F1}, {2:F1}",
                        debugRelativeOffset.Value.X, debugRelativeOffset.Value.Y, debugRelativeOffset.Value.Z))
                    : new StringBuilder();
            }
            set { debugRelativeOffset = ParseVectorString(value != null ? value.ToString() : null); }
        }
        public void Terminal_Debug_NavigateRelative()
        {
            if (!debugRelativeOffset.HasValue) { Feedback(MyStrings.Drone_RelOffsetMustBeRight); return; }
            if (debugAnchorId == 0) { Feedback(MyStrings.Drone_RelSelectAnAnchor); return; }
            RequestAction(new DroneActionPacket { Action = DroneAction.NavigateRelative, Id = debugAnchorId,
                VectorA = Vector3DData.FromVector3D(debugRelativeOffset.Value), HasVectorA = true });
        }

        private void ExecuteNavigateRelative(long anchorId, Vector3D offset, long identity)
        {
            IMyTerminalBlock anchor = AnchorDirectory.Resolve(block, anchorId);
            if (anchor == null || !AnchorDirectory.IsAllowed(identity, anchor.OwnerId)) { Report(MyStrings.Drone_RelAnchorNotAvailable); return; }
            // Through the pathfinder, anchored to the block (moving grids)
            CaptureFlightState();
            MatrixD am = anchor.WorldMatrix;
            Vector3D target = AnchorToWorldPoint(ref am, offset);
            Vector3D gUp = flightState.InGravity ? flightState.GravityUp : flightState.WorldMatrix.Up;
            Vector3D heading = target - flightState.Position;
            heading -= gUp * Vector3D.Dot(heading, gUp);
            if (heading.LengthSquared() < 1e-4) heading = flightState.WorldMatrix.Forward;
            MatrixD frame = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Normalize(heading), gUp);
            ResetRoute();
            if (FlyRoute(anchor, ref am, target, target, DroneRadius(), Vector3D.Zero, ref frame, false) != Orchestrator.TaskFailure.None)
            {
                ClearFlightOrder();
                Report(MyStrings.Drone_RelNoRoute);
                return;
            }
            Report(MyStrings.Drone_Rel, anchor.CustomName, offset.X, offset.Y, offset.Z);
        }
        #endregion

        // Rebuilds the terminal controls (list contents, Visible/Enabled) - standard ShowInToolbarConfig toggle
        private void RefreshTerminal()
        {
            var tb = block as IMyTerminalBlock;
            if (tb == null || MyAPIGateway.Utilities.IsDedicated) return;
            bool v = tb.ShowInToolbarConfig;
            tb.ShowInToolbarConfig = !v;
            tb.ShowInToolbarConfig = v;
        }

        // "x, y, z" (also accepts ';' or spaces as separators) or a GPS string
        private static Vector3D? ParseVectorString(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.StartsWith("GPS:", StringComparison.OrdinalIgnoreCase)) return ParseGPSString(text);
            var parts = text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3) return null;
            double x, y, z;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var ns = System.Globalization.NumberStyles.Float;
            if (double.TryParse(parts[0], ns, ci, out x) && double.TryParse(parts[1], ns, ci, out y) && double.TryParse(parts[2], ns, ci, out z))
                return new Vector3D(x, y, z);
            return null;
        }
        #endregion
        #region State helpers
        private bool AnyLandingGearLocked()
        {
            foreach (var landingGear in landingGears)
                if (landingGear.IsLocked) return true;
            return false;
        }
        private bool AnyConnectorsConnected()
        {
            foreach (var connector in connectors)
                if (connector.IsConnected) return true;
            return false;
        }
        private void UpdateMass()
        {
            if (shipController == null) return;
            var massInfo = shipController.CalculateShipMass();
            physicalMass = massInfo.PhysicalMass;
            baseMass = massInfo.BaseMass;
        }
        // Natural gravity changes slowly with position: refreshed every 100 ticks (and at init / rescans)
        private void UpdateGravity()
        {
            if (shipController == null) return;
            flightState.Gravity = shipController.GetNaturalGravity();
            double g2 = flightState.Gravity.LengthSquared();
            flightState.InGravity = g2 > 0.01;
            flightState.GravityUp = flightState.InGravity ? -flightState.Gravity / Math.Sqrt(g2) : Vector3D.Zero;
        }
        private void CaptureFlightState()
        {
            if (shipController == null) return;
            flightState.WorldMatrix = shipController.WorldMatrix;
            MatrixD.Transpose(ref flightState.WorldMatrix, out flightState.WorldMatrixToLocal);
            var v = shipController.GetShipVelocities();
            flightState.LinearVelocity  = v.LinearVelocity;
            flightState.AngularVelocity = v.AngularVelocity;
            flightState.Position = flightState.WorldMatrix.Translation;
            flightState.FrameVelocity = Vector3D.Zero;             // RefreshAnchoredOrder overrides for anchored orders
            flightState.RelativeVelocity = flightState.LinearVelocity;
        }
        #endregion

        #region Static Helpers
        private static ToolMount BuildMount(IMyCubeBlock b, ref MatrixD worldToController, ref Vector3D controllerPos)
        {
            var m = new ToolMount { Block = b };
            MatrixD w = b.WorldMatrix;
            Vector3D point = w.Translation;

            Vector3D forward = w.Forward;

            var def = MyDefinitionManager.Static.GetCubeBlockDefinition(b.BlockDefinition);
            var tool = def as MyShipToolDefinition;
            var drillDef = def as MyShipDrillDefinition;
            if (tool != null)
            {
                // As MyShipToolBase does: the sphere hangs off the model dummy "detector_shiptool",
                // SensorOffset metres along the dummy's forward. Fallback: block centre.
                bool found = false;
                if (b.Model != null)
                {
                    dummyCache.Clear();
                    b.Model.GetDummies(dummyCache);
                    foreach (var kv in dummyCache)
                    {
                        if (kv.Key.IndexOf("detector_shiptool", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        // like MyShipToolBase.LoadDummies: the dummy's forward is used unnormalised (its scale applies)
                        Matrix dm = kv.Value.Matrix;
                        Vector3D dummyPos = Vector3D.Transform((Vector3D)dm.Translation, w);
                        Vector3D dummyFwd = Vector3D.TransformNormal((Vector3D)dm.Forward, w);
                        if (dummyFwd.LengthSquared() < 1e-6) dummyFwd = w.Forward;
                        point = dummyPos + dummyFwd * tool.SensorOffset;
                        forward = Vector3D.Normalize(dummyFwd);
                        found = true;
                        break;
                    }
                    dummyCache.Clear();
                }
                if (!found) point += w.Forward * tool.SensorOffset;
                m.WorkRadius = tool.SensorRadius;
            }
            else if (drillDef != null)
            {
                point += w.Forward * drillDef.CutOutOffset;  // MyShipDrill: cut-out sphere from the block centre
                m.WorkRadius = drillDef.CutOutRadius;
            }
            else if (b is IMyShipConnector)
            {
                // Connection point and axis exactly as the game computes them (see ConnectorGeometry)
                m.CanConnect = ConnectorGeometry(b, out point, out forward);
                m.SmallConnector = !Logistics.ConveyorNetwork.IsStandardConnector((IMyShipConnector)b);
            }
            Vector3D up = w.Up - forward * Vector3D.Dot(w.Up, forward);
            if (up.LengthSquared() < 1e-3) up = w.Backward - forward * Vector3D.Dot(w.Backward, forward);
            up.Normalize();
            m.LocalPoint   = Vector3D.TransformNormal(point - controllerPos, worldToController);
            m.LocalForward = Vector3D.TransformNormal(forward, worldToController);
            m.LocalUp      = Vector3D.TransformNormal(up, worldToController);
            return m;
        }
        private static bool HasAnyDirectionalComponent<T>(List<T>[] componentArray)
        {
            if (componentArray == null) return false;
            for (int i = 0; i < 6; i++)
                if (componentArray[i].Count > 0) return true;
            return false;
        }
        // Thrust per direction at the drone's air (planet density / atmosphere as the thrust component reads them).
        // Not IMyThrust.MaxEffectiveThrust: its planetary influence is cached by the grid's thrust component and goes
        // stale (or stays at its initial value) while the drone is docked or its thrusters are switched off.
        private ThrustProfile CalculateThrustProfile(IMyShipController sc, float currentMass, List<IMyThrust>[] thrusters, bool potential = false)
        {
            float density; bool atmosphere;
            AirAt(sc, out density, out atmosphere);
            return CalculateThrustProfile(sc, currentMass, thrusters, density, atmosphere, potential);
        }

        /// <summary>potential: also thrusters switched off by the dock routine (or simply off / unfuelled while parked):
        /// what the drone has once it wakes. Otherwise only working thrusters.</summary>
        private ThrustProfile CalculateThrustProfile(IMyShipController sc, float currentMass, List<IMyThrust>[] thrusters,
                                                     float airDensity, bool inAtmosphere, bool potential)
        {
            ThrustProfile thrustProfile = new ThrustProfile();
            if (sc == null || thrusters == null || currentMass < 0.1f) return thrustProfile;
            var asleep = settings != null ? settings.SleepingBlockIds : null;
            for (int i = 0; i < 6; i++)
            {
                float dirThrust = 0f;
                var list = thrusters[i];
                for (int k = 0; k < list.Count; k++)
                {
                    var t = list[k];
                    if (t == null || t.Closed || !t.IsFunctional) continue;
                    // Parked: every functional thruster (pre-flight switches on any that are off)
                    bool counts = potential ? true : t.IsWorking;
                    if (counts) dirThrust += t.MaxThrust * AirMultiplier(t, airDensity, inAtmosphere);
                }
                var direction = (Base6Directions.Direction)i;
                var v = new DirectionalValue(dirThrust, direction);
                switch (direction)
                {
                    case Base6Directions.Direction.Forward:  thrustProfile.Forward = v; break;
                    case Base6Directions.Direction.Backward: thrustProfile.Backward = v; break;
                    case Base6Directions.Direction.Up:       thrustProfile.Up = v; break;
                    case Base6Directions.Direction.Down:     thrustProfile.Down = v; break;
                    case Base6Directions.Direction.Left:     thrustProfile.Left = v; break;
                    default:                                 thrustProfile.Right = v; break;
                }
            }
            thrustProfile.Valid = true;
            return thrustProfile;
        }

        // Debug: "2 (1 working, 1 asleep, 0 off, 0 broken)"
        private string ThrusterStates(List<IMyThrust> list)
        {
            int working = 0, asleep = 0, off = 0, broken = 0;
            var sleeping = settings != null ? settings.SleepingBlockIds : null;
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                if (t == null || t.Closed || !t.IsFunctional) broken++;
                else if (t.IsWorking) working++;
                else if (sleeping != null && sleeping.Contains(t.EntityId)) asleep++;
                else off++;
            }
            return string.Format("{0} ({1} working, {2} asleep, {3} off/unpowered, {4} broken)", list.Count, working, asleep, off, broken);
        }

        // As MyEntityThrustComponent.RecalculatePlanetaryInfluence: the closest planet's air density at the grid
        private static void AirAt(IMyShipController sc, out float density, out bool hasAtmosphere)
        {
            density = 0f;
            hasAtmosphere = false;
            if (sc == null || sc.CubeGrid == null) return;
            BoundingBoxD box = sc.CubeGrid.PositionComp.WorldAABB;
            var planet = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(ref box);
            if (planet == null) return;
            density = planet.GetAirDensity(box.Center);
            hasAtmosphere = planet.HasAtmosphere;
        }

        private static readonly Dictionary<MyDefinitionId, MyThrustDefinition> thrustDefinitions = new Dictionary<MyDefinitionId, MyThrustDefinition>();

        // As MyThrusterBlockThrustComponent.CalculateForceMultiplier
        private static float AirMultiplier(IMyThrust t, float influence, bool inAtmosphere)
        {
            MyThrustDefinition def;
            MyDefinitionId id = t.BlockDefinition;
            if (!thrustDefinitions.TryGetValue(id, out def))
            {
                def = MyDefinitionManager.Static.GetCubeBlockDefinition(id) as MyThrustDefinition;
                thrustDefinitions[id] = def;
            }
            if (def == null) return 1f;
            if (def.NeedsAtmosphereForInfluence && !inAtmosphere) return def.EffectivenessAtMinInfluence;
            if (def.MaxPlanetaryInfluence != def.MinPlanetaryInfluence)
            {
                float v = MathHelper.Clamp((influence - def.MinPlanetaryInfluence) * def.InvDiffMinMaxPlanetaryInfluence, 0f, 1f);
                return MathHelper.Lerp(def.EffectivenessAtMinInfluence, def.EffectivenessAtMaxInfluence, v);
            }
            return 1f;
        }
        #endregion
    }
}
