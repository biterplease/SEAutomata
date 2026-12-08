using System;
using System.Collections.Generic;

using Sandbox.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

using Automata.Inventory;
using Automata.Mining;
using Automata.Pathfinding;
using Automata.Util;
using Automata.Util.Logging;
using Automata.VirtualNetwork;
using Automata.Util.Strings;

using Automata.Core.Pathfinding;
using Automata.Core.Pathfinding.Scene;
using Automata.Core.Pathfinding.World;

namespace Automata.Drone
{
    /// <summary>
    /// Mining and ore survey, server side.
    ///  - Mine task: the drone needs an ore detector. At the site it scans first (no ore of the job left there: the job
    ///    ends, NoOre); the job's position is only where to look, the bore aims at what its own detector finds. It bores
    ///    in terrain clearing mode (no stone in the cargo) until the drill point is MINE_COLLECT_DOWN (straight down) /
    ///    MINE_COLLECT_ANGLED (angled bore) from the nearest voxel of the ore (OreScanner.NearestOre, read live), then
    ///    collects: whatever it cuts (stone, other ores) goes in the cargo; only the job's ore counts for the surveyor.
    ///    Straight on along the bore line (extensions), so the back-out is straight back along it, attitude held. It ends
    ///    on the cargo / load limit (the drone's settings: off to deliver), or when none of the job's ore came in for
    ///    NO_ORE_TICKS (a stone crusher mod, stone collection off on the server, the ore ran out here): back out, and with
    ///    room left another bore nearby on the same ore (QueueRebore, at most MINE_REBORES_MAX), else deliver.
    ///    A deposit is depleted only when a detector scan (the drone's, at the end of each bore) no longer finds it,
    ///    never because of what was delivered.
    ///  - Natural gravity, drill facing forward / back / left / right: an angled bore (PlanMineSite), as steep as the pitch
    ///    (forward / back) or roll (left / right) limit allows, from the side where the rock is thinnest.
    ///    Its scans before and after go to the surveyors (a deposit gone is how they learn it is depleted).
    ///  - "Survey for ores": while flying, a scan every few seconds (once it moved half a scan radius); the scans wait
    ///    in the drone until a mining surveyor is in antenna range, then go to it.
    /// </summary>
    public partial class DroneControllerBlock
    {

        private const double MINE_SITE_RADIUS = 40;
        private const int MINE_SITE_MAX_CELLS = 64;
        private const double MINE_COLLECT_DOWN = 2.5;      // m from the nearest ore voxel (drill point): collecting from here on
        private const double MINE_COLLECT_ANGLED = 2.5;     // the same for angled bores
        private const double MINE_NEAR_RADIUS = 16;        // m around the drill point read for the nearest ore voxel
        private const double MINE_BORE_EXTEND = 8;         // m further along the bore line per extension, until full
        private const int MINE_BORE_EXTENSIONS = 12;       // at most (~100 m past the deposit): then it takes what it has
        private const double MINE_BORE_SEARCH = 150;       // m of rock an angled bore may cross to the deposit
        private const int MINE_AZIMUTHS = 16;              // angled bore directions tried around the deposit
        private const double MINE_ANGLE_MARGIN = 2;        // degrees below the pitch / roll limit
        private const double MINE_ANGLE_MAX = 85;          // degrees from level, steepest angled bore
        private const double MINE_APPROACH_OUT = 20;       // m out along the bore line: approach / back-out point
        private const int MINE_REBORES_MAX = 4;
        private const int BORE_RETRIES_MAX = 3;            // stuck: back up (a hull length) and bore on, this many times, then deliver            // other bores per job nearby once a spot gives no more of the ore
        private const double REBORE_SPACING = 10;          // m: a new bore at least this far from the drone's earlier bores
        private const float MINE_BORE_SPEED = 1f;          // m/s through rock
        private const double MINE_REACH = 4;               // m: the drill point this close to an ore voxel is on the ore (the no-ore timer runs from here)
        private const double MINE_STEER_LATERAL = 2;       // m: the nearest ore voxel this far off the bore line: the bore's end moves to it
        private const int MINE_STEERS_MAX = 12;            // per bore
        private const int MINE_STEER_CHECK = 5;            // RunMine calls between live readings while collecting
        private const int MINE_APPROACH_STALL_TICKS = 30 * 60;   // collecting, not getting closer to the ore this long: the no-ore timer runs anyway
        #region Timing
        private const int MINE_MAX_TICKS = 20 * 3600;   // a bore at most this long (20 min; from the bore's start: after a quarry, boreElapsedStart)
        private int boreElapsedStart;                   // the Mine task's elapsed ticks when its bore began (0; a quarry's hand-off: later)
        private const int BORE_STALL_TICKS = 20 * 60;   // boring: neither closer to the bore's end (0.5 m) nor cargo growing this long: stuck
        private const int SURVEY_PUBLISH_TICKS = 300;
        #endregion
        private const int SURVEY_BUFFER_MAX = 64;

        private readonly OreScanner surveyScanner = new OreScanner();
        private readonly List<OreHit> surveyHits = new List<OreHit>();
        private readonly List<OreHit> siteHits = new List<OreHit>();
        private readonly List<SurveySweep> surveyBuffer = new List<SurveySweep>();
        private Vector3D lastSurveyCenter = new Vector3D(double.MaxValue);
        private int lastSurveyFrame = int.MinValue / 2, lastSurveyPublish = int.MinValue / 2;
        private bool surveyWarned;

        // Bore in progress
        private Vector3D boreEnd, boreDir, boreDeposit;
        private MyStringHash boreOre;
        private int boreTargetKg;   // the job's ore amount (kg of boreOre aboard that ends the bore); 0: no target
        private bool boreCollecting, boreClearingSet, boreClearingWas;
        private int boreExtensions, boreGainFrame, boreProgressFrame;
        private double boreBest;
        private bool boring;   // the bore order is flying: the load limit ends the bore here, not CheckLoad
        private double boreLastCargo;
        private double boreLastOre;            // kg of the job's ore aboard at the last gain
        private int oreGainFrame;              // the job's ore last grew (stone keeps cargo growing, not this)
        private Vector3D boreStart;            // tool point where the bore began (the way back out of the hole)
        private bool boreStartSet;
        private double boreCollectAt;          // m from the nearest ore voxel: collecting
        private int boreNearCheck;             // RunMine calls until the next live ore reading
        private int boreSteers, boreSteerCheck;            // collecting: the bore's end moved to the nearest ore voxel (count), calls until the next reading
        private double boreOreDist = double.MaxValue;      // last reading: drill point to the nearest ore voxel (MaxValue: none within the radius)
        private double boreOreBest = double.MaxValue;      // closest it has been while collecting
        private int boreOreBestFrame;
        private bool mineAngled;               // PlanMineSite planned an angled bore for this site
        private Vector3D mineAngledDir;        // its direction (into the rock)
        private readonly List<OreHit> planHits = new List<OreHit>();
        private int boreRetries;               // back-ups of this bore (stuck)
        private bool boreBackingUp;            // backing up along the bore before trying again
        private int boreBackUpFrame;
        private bool mineSiteFixed;            // the next Mine task's deposit is a rebore spot: no snapping to the nearest hit
        private int mineRebores;               // rebores queued in this job
        private readonly List<Vector3D> boreLineStarts = new List<Vector3D>();   // this job's bores (drill point start / end)
        private readonly List<Vector3D> boreLineEnds = new List<Vector3D>();
        private bool boreLane;                 // a pooled miner's lane (Mine task TargetBlock.X = 1): bored along the line as given
        private Vector3D boreEntryDir;         // the bore's first direction (into the rock)
        private readonly List<Vector3D> borePath = new List<Vector3D>();   // drill points where the bore began and bent: the way back out
        private bool boreHold;                 // a grid in the bore ahead: holding where it is (flight control)
        private int boreHoldFrame, boreHoldLast;   // holding (a grid ahead / for another drone) since, last held; 0: not
        private int boreAheadCheck;            // RunMine calls until the next look along the bore
        private const int BORE_AHEAD_EVERY = 2;            // RunMine calls between looks along the bore ahead (20 ticks)
        #region Timing
        private const int BORE_HOLD_MAX_TICKS = 90 * 60;   // held in the bore this long (something stays ahead): the bore ends there
        #endregion

        private static Config.ServerConfig.MiningConfig MiningConfig
        {
            get { var c = AutomataSession.GetConfig(); return c != null ? c.Mining : Config.ServerConfig.Instance.Mining; }
        }

        /// <summary>m its ore detector scans (capped by the server's MaxScanRadius); 0 without one.</summary>
        public double OreDetectorRangeMeters
        {
            get { return oreDetector != null && !oreDetector.Closed && oreDetector.IsFunctional ? Math.Min(oreDetector.Range, MiningConfig.MaxScanRadius) : 0; }
        }

        private bool OreDetectorWorking { get { return oreDetector != null && !oreDetector.Closed && oreDetector.IsWorking; } }

        #region Mine task
        private TaskStatus RunMine(ref Orchestrator.Task task, bool starting, int elapsed)
        {
            int now = MyAPIGateway.Session.GameplayFrameCounter;
            if (starting)
            {
                if (!HasTool(Orchestrator.TaskType.Mine)) return Fail(Orchestrator.TaskFailure.MissingEquipment, TaskStatus.ToReturnHome);
                boreElapsedStart = 0;
                if (IsQuarryPrepare(ref task)) return StartQuarry(ref task, now);   // a designator's quarry preparation: no ore
                if (oreDetector == null || oreDetector.Closed || !oreDetector.IsFunctional)
                {
                    Report(MyStrings.Drone_MineNeedsAnOreDetector);
                    return Fail(Orchestrator.TaskFailure.MissingEquipment, TaskStatus.ToReturnHome);
                }
                boreDeposit = task.Position.ToVector3D();
                borePath.Clear();
                boreHold = false;
                boreHoldFrame = 0;
                boreOre = MyStringHash.NullOrEmpty;
                boreTargetKg = 0;
                if (task.Inventory != null)
                    foreach (var item in task.Inventory.GetAllItems()) { boreOre = item.Key; boreTargetKg = item.Value; break; }
                // Is the ore still there? (scanned in one go: a small sphere)
                siteHits.Clear();
                surveyScanner.Cancel();
                surveyScanner.RunAll(boreDeposit, MINE_SITE_RADIUS, siteHits, MINE_SITE_MAX_CELLS);
                RecordSweep(boreDeposit, MINE_SITE_RADIUS, siteHits);
                // The job's position is general: the deposit is where the drone's own detector finds the ore now
                // (a rebore spot is kept as chosen: the ore only needs to be still there)
                Vector3D live;
                bool fixedSite = mineSiteFixed;
                mineSiteFixed = false;
                // A pooled miner's lane: bored along the line as given (kept clear of the other miners' bores), so the
                // ore only needs to be found round it
                boreLane = task.TargetBlock.X == 1 && !fixedSite;
                if (!LiveDeposit(siteHits, boreDeposit, boreOre, out live) && !(fixedSite && OreWithin(boreDeposit, MINE_NEAR_RADIUS))
                    && !(boreLane && AnyOre(siteHits, boreOre)))
                {
                    Report(MyStrings.Drone_MineNoLeft, boreOre.String);
                    return Fail(Orchestrator.TaskFailure.NoOre, TaskStatus.ToReturnHome);
                }
                if (!fixedSite && !boreLane) boreDeposit = live;
                quarryDug = false;
                if (QuarryWanted(ref task)) return StartQuarry(ref task, now);
                if (quarryPlanned)
                {
                    // A quarry planned on the way, bored instead: its section isn't held for nothing
                    quarryPlanned = false;
                    Automata.Designator.QuarrySites.Release(_entityId);
                }
                return BeginBore(ToolPointWorld(), now, task.ApproachFrom.ToVector3D(), false);
            }
            if (!IsConstructionOrderActive()) { FinishMine(); return TaskStatus.Interrupted; }
            if (quarryActive) return RunQuarry(now, elapsed);
            if (quarryDug) Automata.Designator.QuarrySites.Refresh(_entityId);   // boring on from a quarry's floor: its section stays claimed
            Vector3D at = ToolPointWorld();
            // Something in the bore ahead (a grid, another drone): held there, never pushed into
            TaskStatus held;
            if (BoreHeld(now, at, out held)) return held;
            // Live: the nearest voxel of the ore from the drill point (every 3rd update), or the deposit point itself
            bool boreEndReached = constructionOrder.Arrived && !boreBackingUp;
            if (!boreCollecting && (--boreNearCheck < 0 || boreEndReached))
            {
                boreNearCheck = 2;
                if (OreWithin(at, boreCollectAt) || boreEndReached)
                {
                    boreCollecting = true;
                    SetDrillClearing(false);
                    boreGainFrame = now;
                    oreGainFrame = now;
                    boreOreBest = double.MaxValue;
                    boreOreBestFrame = now;
                    if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: within {1:F1} m of the ore{2}: terrain clearing off, collecting", Entity.EntityId, boreCollectAt, boreEndReached ? " (bore end)" : "");
                }
            }
            // Collecting: the bore line was aimed at the deposit's average position, the ore voxels can lie off it. The bore's
            // end moves to the nearest voxel of the ore (same direction, so the attitude and the way out stay), and the
            // no-ore timer only runs once the drill point is within reach of one
            if (boreCollecting && !boreBackingUp && --boreSteerCheck < 0)
            {
                boreSteerCheck = MINE_STEER_CHECK;
                Vector3D nearOre;
                double nearDist;
                if (OreScanner.NearestOre(at, MINE_NEAR_RADIUS, boreOre, out nearOre, out nearDist))
                {
                    boreOreDist = nearDist;
                    if (nearDist < boreOreBest - 0.5) { boreOreBest = nearDist; boreOreBestFrame = now; }
                    Vector3D want = nearOre + boreDir * 2;
                    Vector3D off = want - boreEnd;
                    double lateral = (off - boreDir * Vector3D.Dot(off, boreDir)).Length();
                    if (!boreLane && nearDist > MINE_REACH && lateral > MINE_STEER_LATERAL && boreSteers < MINE_STEERS_MAX)   // (a lane stays straight)
                    {
                        Vector3D old = boreEnd;
                        boreEnd = want;
                        if (DispatchBore())
                        {
                            boreSteers++;
                            borePath.Add(at);   // the bore bends here: the way back out too
                            if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: ore voxel {1:F1} m from the drill, {2:F1} m off the bore line: the bore's end moves to it ({3}/{4})", Entity.EntityId, nearDist, lateral, boreSteers, MINE_STEERS_MAX);
                        }
                        else boreEnd = old;
                    }
                }
                else boreOreDist = double.MaxValue;
            }
            if (boreCollecting && boreOreDist > MINE_REACH && boreOreDist < double.MaxValue && now - boreOreBestFrame < MINE_APPROACH_STALL_TICKS)
                oreGainFrame = now;   // still getting to the ore: the no-ore timer waits
            double cargo = CargoUsedVolume();
            if (cargo > boreLastCargo + 0.001) { boreLastCargo = cargo; boreGainFrame = now; }   // cutting (stone counts): not stuck
            double ore = MinedOre();
            if (ore > boreLastOre + 0.5) { boreLastOre = ore; oreGainFrame = now; }              // the job's ore coming in
            // The ordered amount is in: enough, whatever room is left
            if (boreTargetKg > 0 && ore >= boreTargetKg)
            {
                Report(MyStrings.Drone_MineOrderedAmountReachedKg, ore, boreOre.String);
                return EndBore(true);
            }
            // Ore is heavy: in gravity the load limit usually comes long before full containers
            if (CargoFillRatio() >= 0.95 || IsLoadLimitReached)
            {
                Report(IsLoadLimitReached ? MyStrings.Drone_MineMaxLoadReached : MyStrings.Drone_MineCargoFull);
                return EndBore(true);
            }
            // None of the job's ore for a while (only stone / other ores, or nothing: crushers, stone collection off):
            // this spot is done
            if (boreCollecting && now - oreGainFrame >= NO_ORE_TICKS)
            {
                Report(MyStrings.Drone_MineNoForS, boreOre.String, NO_ORE_TICKS / 60);
                return EndBore(false);
            }
            // Backing up after getting stuck: once back, on along the bore again (drill on all the while)
            if (boreBackingUp)
            {
                if (constructionOrder.Arrived)
                {
                    boreBackingUp = false;
                    if (DispatchBore()) { boreGainFrame = now; return TaskStatus.Running; }
                    return EndBore(true);
                }
                if (now - boreBackUpFrame > BORE_STALL_TICKS) { Report(MyStrings.Drone_MineCantBackUpEither); return EndBore(true); }
                return TaskStatus.Running;
            }
            // Stuck: pressing on rock it doesn't cut (hull wider than the bore, drill off / damaged) and nothing coming in:
            // back up a hull length and try again, BORE_RETRIES_MAX times, then deliver what it has
            double toEnd = Vector3D.Distance(at, boreEnd);
            if (toEnd < boreBest - 0.5) { boreBest = toEnd; boreProgressFrame = now; }
            if (!constructionOrder.Arrived && now - Math.Max(boreProgressFrame, boreGainFrame) > BORE_STALL_TICKS)
            {
                if (boreRetries < BORE_RETRIES_MAX && DispatchBackUp())
                {
                    boreRetries++;
                    Report(MyStrings.Drone_MineStuckM, toEnd, boreRetries, BORE_RETRIES_MAX);
                    return TaskStatus.Running;
                }
                Report(MyStrings.Drone_MineBoreStuckM, toEnd, MinedOre() > 0 ? Loc.T(MyStrings.Drone_TakingWhatItHas) : "");
                return EndBore(true);
            }
            if (constructionOrder.Arrived)
            {
                // On along the same line while the ore keeps coming (the back-out stays straight)
                if (boreExtensions < MINE_BORE_EXTENSIONS)
                {
                    boreExtensions++;
                    boreEnd += boreDir * MINE_BORE_EXTEND;
                    if (DispatchBore()) return TaskStatus.Running;
                }
                Report(MyStrings.Drone_MineNoMoreOreComing);
                return EndBore(false);
            }
            if (elapsed - boreElapsedStart > MINE_MAX_TICKS) return EndBore(true);
            return TaskStatus.Running;
        }

        /// <summary>
        /// The bore from the drill point 'tool': straight to the deposit (angled: PlanMineSite's line; a pooled lane: along
        /// laneFrom -> deposit), terrain clearing until within collecting reach of the ore. 'quarry': from the bottom of a
        /// quarry (its way out stays the pit's).
        /// </summary>
        private TaskStatus BeginBore(Vector3D tool, int now, Vector3D laneFrom, bool quarry)
        {
            if (quarry) QuarryBackOutPath(tool);   // the pit's way out first: the bore goes on from it
            if (mineAngled && !quarry) boreDir = mineAngledDir;
            else if (boreLane && !quarry)
            {
                boreDir = boreDeposit - laneFrom;
                if (boreDir.LengthSquared() < 1) boreDir = flightState.WorldMatrix.Forward;
                boreDir.Normalize();
            }
            else
            {
                boreDir = boreDeposit - tool;
                if (boreDir.LengthSquared() < 1) boreDir = quarry ? -quarryUp : flightState.WorldMatrix.Forward;
                boreDir.Normalize();
            }
            boreEnd = tool + boreDir * (Math.Max(0, Vector3D.Dot(boreDeposit - tool, boreDir)) + 2);
            boreExtensions = 0;
            boreRetries = 0;
            boreBackingUp = false;
            boreCollectAt = mineAngled ? MINE_COLLECT_ANGLED : MINE_COLLECT_DOWN;
            boreNearCheck = 0;
            boreSteers = 0;
            boreSteerCheck = 0;
            boreOreDist = boreOreBest = double.MaxValue;
            boreOreBestFrame = now;
            boreCollecting = OreWithin(tool, boreCollectAt);
            SetDrillClearing(!boreCollecting);
            if (!quarry) BackOutAlongBore(tool);
            SetToolEnabled(Orchestrator.TaskType.Mine, true);
            boreLastCargo = CargoUsedVolume();
            boreGainFrame = now;
            boreLastOre = MinedOre();
            oreGainFrame = now;
            boreStart = tool;
            boreStartSet = true;
            if (!quarry) boreEntryDir = boreDir;   // (a quarry's: down its axis, from the surface)
            borePath.Add(tool);
            boreAheadCheck = 0;
            if (!DispatchBore()) { FinishMine(); return Fail(Orchestrator.TaskFailure.Unreachable, TaskStatus.ToReturnHome); }
            if (Log.DebugEnabled) Log.Debug("Drone {0}: mine {1}: boring {2:F0} m to the deposit ({3}, {4:F0}° from level), collecting within {5:F1} m of the ore{6}", Entity.EntityId, boreOre, Vector3D.Distance(tool, boreDeposit), mineAngled ? "angled" : "straight", flightState.InGravity ? MathHelperD.ToDegrees(Math.Asin(MathHelperD.Clamp(-Vector3D.Dot(boreDir, flightState.GravityUp), -1, 1))) : 0, boreCollectAt, boreCollecting ? " (there already)" : "");
            return TaskStatus.Running;
        }

        /// <summary>
        /// The bore is over. 'deliver' (full, stuck, too long), or no room left, or no other spot: deliver what it has
        /// (everything aboard: stone, other ores; only the job's ore counts). Otherwise another bore nearby on the same
        /// ore: back out of this one, then the new site (QueueRebore).
        /// </summary>
        private TaskStatus EndBore(bool deliver)
        {
            boreLineStarts.Add(boreStart);
            boreLineEnds.Add(ToolPointWorld());
            FinishMine();   // its scan goes to the surveyors: a deposit no longer found is how they learn it is depleted
            bool room = CargoFillRatio() < 0.95 && !IsLoadLimitReached;
            if (!deliver && room && !quarryDug && mineRebores < MINE_REBORES_MAX && QueueRebore()) return TaskStatus.Done;   // next: back out, the new site (a quarry: none)
            bool got = MinedOre() > 0;
            if (got) { jobBlocksDone++; return TaskStatus.Done; }
            if (CargoUsedVolume() > 0.01) return TaskStatus.Done;   // stone / other ores: delivered all the same (no claim about the deposit)
            Report(MyStrings.Drone_MineNothingCollected);
            return Fail(Orchestrator.TaskFailure.NoOre, TaskStatus.ToReturnHome);
        }

        /// <summary>
        /// Another bore on the job's ore near the last one, at least REBORE_SPACING from the drone's earlier bores: an ore
        /// hit of the last scan (FinishMine's, the drone's detector), else a spot around the last deposit where the ore
        /// still is (OreScanner.NearestOre). Same bore angle as before (angled: same direction; straight: from above).
        /// Tasks inserted after the BackOut that follows: NavigateToolTo, Mine, BackOut. False: no such spot.
        /// </summary>
        private bool QueueRebore()
        {
            int back = taskIndex + 1;
            if (back >= currentJob.Tasks.Count || currentJob.Tasks[back].Type != Orchestrator.TaskType.BackOut) return false;
            var mine = currentJob.Tasks[taskIndex];
            IMyEntity e;
            var voxel = mine.TargetEntityId != 0 && MyAPIGateway.Entities.TryGetEntityById(mine.TargetEntityId, out e) ? e as IMyVoxelBase : null;
            if (voxel == null) return false;
            Vector3D outward = mineAngled ? -mineAngledDir
                             : flightState.InGravity ? flightState.GravityUp
                             : Vector3D.Normalize(boreDeposit - voxel.PositionComp.WorldAABB.Center);
            // Candidates: the scan's hits of the ore (nearest the last deposit first), then a ring around it
            var spots = new List<Vector3D>();
            var dists = new List<double>();
            for (int i = 0; i < siteHits.Count; i++)
            {
                if (siteHits[i].Ore != boreOre) continue;
                double d = Vector3D.Distance(siteHits[i].Position, boreDeposit);
                int at = dists.Count;
                while (at > 0 && dists[at - 1] > d) at--;
                dists.Insert(at, d);
                spots.Insert(at, siteHits[i].Position);
            }
            Vector3D u = Vector3D.CalculatePerpendicularVector(outward), v = Vector3D.Cross(outward, u);
            for (int ring = 1; ring <= 2; ring++)
                for (int k = 0; k < 6; k++)
                {
                    double ang = k * Math.PI / 3 + (ring - 1) * Math.PI / 6;
                    spots.Add(boreDeposit + (u * Math.Cos(ang) + v * Math.Sin(ang)) * REBORE_SPACING * ring);
                }
            for (int i = 0; i < spots.Count; i++)
            {
                Vector3D spot = spots[i];
                if (NearEarlierBore(spot)) continue;
                Vector3D ore;
                double d;
                if (!OreScanner.NearestOre(spot, MINE_NEAR_RADIUS, boreOre, out ore, out d)) continue;   // the detector: still there?
                if (NearEarlierBore(ore)) continue;
                Vector3D entry;
                if (!OreScanner.FindSurface(voxel, ore, outward, MINE_BORE_SEARCH, out entry, MineFreeRun())) continue;
                Vector3D approach = entry + outward * MINE_APPROACH_OUT;
                var nav = Orchestrator.Task.NavigateToolTo(0, entry, approach, (float)flightState.Gravity.Length());
                var next = mine;
                next.Position = Vector3DData.FromVector3D(ore);
                next.ApproachFrom = Vector3DData.FromVector3D(entry);
                currentJob.Tasks.Insert(back + 1, nav);
                currentJob.Tasks.Insert(back + 2, next);
                currentJob.Tasks.Insert(back + 3, Orchestrator.Task.BackOut(0, approach));
                mineRebores++;
                mineSiteFixed = true;
                if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: another bore on {1} ({2}/{3}) {4:F0} m from the last deposit, {5:F0} m of rock", Entity.EntityId, boreOre, mineRebores, MINE_REBORES_MAX, Vector3D.Distance(ore, boreDeposit), Vector3D.Distance(entry, ore));
                return true;
            }
            if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: no other spot of {1} near the last deposit", Entity.EntityId, boreOre);
            return false;
        }

        // Within REBORE_SPACING of one of this job's bores (a segment, drill point start to end)
        private bool NearEarlierBore(Vector3D p)
        {
            for (int i = 0; i < boreLineStarts.Count; i++)
            {
                Vector3D a = boreLineStarts[i], ab = boreLineEnds[i] - a;
                double len2 = ab.LengthSquared();
                double t = len2 > 1e-6 ? MathHelperD.Clamp(Vector3D.Dot(p - a, ab) / len2, 0, 1) : 0;
                if (Vector3D.DistanceSquared(p, a + ab * t) < REBORE_SPACING * REBORE_SPACING) return true;
            }
            return false;
        }

        /// <summary>
        /// In gravity, a route starting in the ground (a bore hole) first climbs out: back along the bore to where it
        /// began when the drone is in it, then straight up until the hull clears the surface. Points appended, 'start'
        /// moved to the last one. False: already clear.
        /// </summary>
        private bool ClimbOut(ref Vector3D start, double hull, List<Vector3D> points)
        {
            if (!flightState.InGravity) return false;
            double need = hull + BerthNow(1);   // (the route clearance)
            double h = Pathfinding.Pathfinder.Manager.HeightAboveTerrain(start);
            if (h == double.MaxValue || h >= need) return false;
            Vector3D up = flightState.GravityUp;
            if (boreStartSet && boreDir.LengthSquared() > 0.5)
            {
                // In the bore (near its line, past its start): out the way it came
                Vector3D tool = ToolPointWorld();
                Vector3D rel = tool - boreStart;
                double along = Vector3D.Dot(rel, boreDir);
                if (along > 0.5 && (rel - boreDir * along).Length() < hull)
                {
                    start += boreStart - tool;
                    points.Add(start);
                    h = Pathfinding.Pathfinder.Manager.HeightAboveTerrain(start);
                    if (h == double.MaxValue) h = need;
                }
            }
            if (h < need)
            {
                start += up * (need - h + 1);
                points.Add(start);
            }
            if (Log.DebugEnabled) Log.Debug("Drone {0}: route starts in the ground: climbing out first ({1} point(s))", Entity.EntityId, points.Count);
            return true;
        }

        // The job's deposit as the drone's detector sees it: the hit of the ore nearest the job's position (within the
        // merge distance). False: none there (depleted)
        private static bool LiveDeposit(List<OreHit> hits, Vector3D jobDeposit, MyStringHash ore, out Vector3D at)
        {
            at = jobDeposit;
            double merge = MiningConfig.DepositMergeMeters, best = merge * merge;
            bool found = false;
            for (int i = 0; i < hits.Count; i++)
            {
                if (ore != MyStringHash.NullOrEmpty && hits[i].Ore != ore) continue;
                double d2 = Vector3D.DistanceSquared(hits[i].Position, jobDeposit);
                if (d2 > best) continue;
                best = d2;
                at = hits[i].Position;
                found = true;
            }
            return found;
        }

        private static bool AnyOre(List<OreHit> hits, MyStringHash ore)
        {
            for (int i = 0; i < hits.Count; i++) if (ore == MyStringHash.NullOrEmpty || hits[i].Ore == ore) return true;
            return false;
        }

        /// <summary>
        /// Boring, every BORE_AHEAD_EVERY calls: a grid in the rest of the bore (BoreBlockedAhead) holds the drone where it
        /// is (boreHold), as does the shared-site watch (siteYielding: another drone in the way); held, the bore's clocks
        /// wait. Held BORE_HOLD_MAX_TICKS: the bore ends there (what it has is delivered). A drone deeper in this bore
        /// that wants out (backing out, held for this one): this one ends its bore and backs out first. True: 'status'
        /// is this call's result.
        /// </summary>
        private bool BoreHeld(int now, Vector3D at, out TaskStatus status)
        {
            status = TaskStatus.Running;
            if (boreBackingUp) { boreHold = false; boreHoldFrame = 0; return false; }
            if (--boreAheadCheck < 0)
            {
                boreAheadCheck = BORE_AHEAD_EVERY;
                string what;
                bool was = boreHold;
                boreHold = BoreBlockedAhead(at, boreEnd, out what);
                if (boreHold && !was && Log.DebugEnabled) Log.Debug("Drone {0}: mine: {1} in the bore ahead: holding", Entity.EntityId, what);
                if (!boreHold && was && Log.DebugEnabled) Log.Debug("Drone {0}: mine: the bore ahead is clear again", Entity.EntityId);
            }
            var other = siteYielding ? DroneById(siteYieldFor) : null;
            if (other != null && other.InBoreBackingOut)
            {
                if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: drone {1} deeper in the bore wants out: backing out first", Entity.EntityId, other._entityId);
                Report(MyStrings.Drone_MineDroneWantsOut, Nicknames.Of(other.block));
                status = EndBore(true);
                return true;
            }
            if (!boreHold && !siteYielding)
            {
                if (boreHoldFrame != 0 && now - boreHoldLast > 60) boreHoldFrame = 0;   // (the watch lets go for an update between its holds)
                return false;
            }
            if (boreHoldFrame == 0) boreHoldFrame = now;
            boreHoldLast = now;
            boreProgressFrame = boreGainFrame = oreGainFrame = boreOreBestFrame = now;   // holding is no stall
            if (now - boreHoldFrame < BORE_HOLD_MAX_TICKS) return true;
            Report(MyStrings.Drone_MineBoreBlockedS, BORE_HOLD_MAX_TICKS / 60);
            boreHold = false;
            boreHoldFrame = 0;
            status = EndBore(true);
            return true;
        }

        /// <summary>
        /// A grid in the bore from the drill point at 'from' to 'to' (not the drone's own; the rock it bores doesn't
        /// count): the hull swept along it at its attitude, Core.Pathfinding.Clearances.WORK round it, its front past the end, as far as
        /// the drone's instruments see. 'what': its name.
        /// </summary>
        private bool BoreBlockedAhead(Vector3D from, Vector3D to, out string what)
        {
            what = null;
            var pm = PathfindingManager.Instance;
            if (pm == null || localHullBox.Max.X < localHullBox.Min.X || Vector3D.DistanceSquared(from, to) < 0.25) return false;
            RefreshDroneGrids();
            PathQuery q;
            BuildPathQuery(out q);
            q.NoVoxels = true;
            q.Berth = Core.Pathfinding.Clearances.WORK;
            pm.BeginPlan();
            Vector3D off = HullCentreWorld - from;
            Vector3D hit;
            IMyEntity e;
            if (!pm.SegmentBlocked(ref q, from + off, to + off, 0, out hit, out e)) return false;
            what = PathfindingManager.Describe(pm.LastHitBlock) ?? (e != null ? e.DisplayName : "?");
            return true;
        }

        // Backing out of its bore (a BackOut after a Mine, the drill point still in past where the bore began)
        private bool InBoreBackingOut
        {
            get
            {
                if (currentJob == null || borePath.Count == 0 || taskIndex < 1 || taskIndex >= currentJob.Tasks.Count) return false;
                if (currentJob.Tasks[taskIndex].Type != Orchestrator.TaskType.BackOut || currentJob.Tasks[taskIndex - 1].Type != Orchestrator.TaskType.Mine) return false;
                return Vector3D.Dot(ToolPointWorld() - borePath[0], boreEntryDir) > 0.5;
            }
        }

        // Boring, or backing out of the bore
        private bool InBore { get { return boring && !boreBackingUp || InBoreBackingOut; } }

        /// <summary>
        /// BackOut after a Mine: the way the drill came in - back through the bore's bends to where it began, then out to
        /// 'target' (attitude held). The rock isn't checked (its own bore); grids are: another drone in the way that
        /// watches the site (shared-site watch: it holds this one, or backs out first) is waited for; anything else ends
        /// the way out before it. False: nothing to fly.
        /// </summary>
        private bool DispatchBoreBackOut(Vector3D target, Vector3D here, ref ToolMount mount)
        {
            var pts = new List<Vector3D>();
            Vector3D prev = here;
            for (int i = borePath.Count - 1; i >= 0; i--)
            {
                if (Vector3D.DistanceSquared(borePath[i], prev) < 1) continue;
                pts.Add(borePath[i]);
                prev = borePath[i];
            }
            if (Vector3D.DistanceSquared(target, prev) >= 1) pts.Add(target);
            var pm = PathfindingManager.Instance;
            if (pm != null && localHullBox.Max.X >= localHullBox.Min.X)
            {
                RefreshDroneGrids();
                PathQuery q;
                BuildPathQuery(out q);
                q.NoVoxels = true;
                q.Berth = Core.Pathfinding.Clearances.WORK;
                Vector3D off = HullCentreWorld - here;
                Vector3D from = here;
                for (int i = 0; i < pts.Count; i++)
                {
                    pm.BeginPlan();
                    Vector3D hit;
                    IMyEntity e;
                    if (pm.SegmentBlocked(ref q, from + off, pts[i] + off, 0, out hit, out e))
                    {
                        string name = PathfindingManager.Describe(pm.LastHitBlock) ?? (e != null ? e.DisplayName : "?");
                        var drone = DroneOf(e);
                        if (drone != null && drone.WatchingSharedSite && WatchingSharedSite)
                        {
                            if (Log.DebugEnabled) Log.Debug("Drone {0}: back-out along the bore: drone {1} in the way, waiting for it", Entity.EntityId, drone._entityId);
                            break;
                        }
                        Vector3D dir = pts[i] - from;
                        double len = dir.Length();
                        dir /= len;
                        double half = PathfindingManager.HullHalfSizeAlong(ref q, ref q.Controller, dir);
                        double run = MathHelper.Clamp(Vector3D.Dot(hit - (from + off), dir) - half - Core.Pathfinding.Clearances.WORK, 0, len);
                        pts.RemoveRange(i, pts.Count - i);
                        if (run >= BACK_OUT_MIN) pts.Add(from + dir * run);
                        if (Log.DebugEnabled) Log.Debug("Drone {0}: back-out along the bore shortened: {1} behind", Entity.EntityId, name);
                        break;
                    }
                    from = pts[i];
                }
            }
            if (pts.Count == 0)
            {
                if (Log.DebugEnabled) Log.Debug("Drone {0}: no back-out along the bore: something right behind; the next route starts here", Entity.EntityId);
                return false;
            }
            Vector3D fwd = flightState.WorldMatrix.Forward, up = flightState.WorldMatrix.Up;
            constructionLegs.Clear();
            FlightOrder last = null;
            for (int i = 0; i < pts.Count; i++)
            {
                FlightOrder o = i == 0 ? OrderGoTo(pts[0], here) : QueueGoTo(pts[i], Core.Pathfinding.WaypointBehavior.FullStop, 0);
                if (o == null) return false;
                if (i == 0) o.TransitStart = o.ApproachFrom;
                MakeDirect(o);
                o.ReferenceOffset = Vector3DData.FromVector3D(mount.LocalPoint);
                o.LineTolerance = CONSTRUCTION_LINE_TOLERANCE;
                o.FinalSpeed = ApproachSpeed;
                o.ArrivalTolerance = CONSTRUCTION_ROUTE_TOLERANCE;
                o.LooseArrival = true;
                MatrixD none = MatrixD.Identity;
                SetExplicitAttitude(o, true, ref none, fwd, up);
                if (i < pts.Count - 1) constructionLegs.Add(o);
                last = o;
            }
            constructionOrder = last;
            if (Log.DebugEnabled) Log.Debug("Drone {0}: backing out along the bore ({1} point(s), {2} bend(s))", Entity.EntityId, pts.Count, Math.Max(0, borePath.Count - 1));
            return true;
        }

        // The hull's radius round the drill's axis (bids: how far apart pooled miners bore); 0: not measured / no drill
        private double BoreCrossRadius()
        {
            if (localHullBox.Max.X < localHullBox.Min.X || drillMount.Block == null) return 0;
            Vector3D f = drillMount.LocalForward;
            if (f.LengthSquared() < 0.5) return 0;
            f.Normalize();
            Vector3D c = localHullBox.Center, h = localHullBox.HalfExtents;
            double best = 0;
            for (int i = 0; i < 8; i++)
            {
                Vector3D corner = c + new Vector3D((i & 1) != 0 ? h.X : -h.X, (i & 2) != 0 ? h.Y : -h.Y, (i & 4) != 0 ? h.Z : -h.Z) - drillMount.LocalPoint;
                best = Math.Max(best, (corner - f * Vector3D.Dot(corner, f)).Length());
            }
            return best;
        }

        // A voxel of the job's ore within 'distance' of 'point' (the drill point), read live from the voxels
        private bool OreWithin(Vector3D point, double distance)
        {
            Vector3D near;
            double d;
            return OreScanner.NearestOre(point, Math.Max(distance, MINE_NEAR_RADIUS), boreOre, out near, out d) && d <= distance;
        }

        // The BackOut after the bore: straight back along the bore line, as far out as it was planned (attitude held)
        private void BackOutAlongBore(Vector3D tool)
        {
            if (taskIndex + 1 >= currentJob.Tasks.Count) return;
            var back = currentJob.Tasks[taskIndex + 1];
            if (back.Type != Orchestrator.TaskType.BackOut || back.RelativeBeaconEntityId != 0) return;
            double out_ = Math.Max(MINE_APPROACH_OUT, Vector3D.Distance(tool, back.Position.ToVector3D()));
            back.Position = back.ApproachFrom = Vector3DData.FromVector3D(tool - boreDir * out_);
            currentJob.Tasks[taskIndex + 1] = back;
        }

        /// <summary>
        /// NavigateToolTo before a Mine task, natural gravity, drill facing forward / back / left / right: an angled bore.
        /// As steep as the pitch (forward / back) or roll (left / right) limit allows; of MINE_AZIMUTHS directions around
        /// the deposit (found by the drone's detector), the one crossing the least rock (nearer the drone on a tie). The
        /// site (entry point, approach out along the line), the Mine task and the BackOut follow the line. Drill facing
        /// down (or up), space, nothing found: the planned (straight) site. It is the player's part that the limits, thrust
        /// and cargo let the drone get in and back out at that angle.
        /// </summary>
        private void PlanMineSite(ref Orchestrator.Task nav, ref Orchestrator.Task mine)
        {
            mineAngled = false;
            if (!flightState.InGravity || drill == null || drillMount.LocalForward.LengthSquared() < 0.5) return;
            if (nav.RelativeBeaconEntityId != 0 || taskIndex + 1 >= currentJob.Tasks.Count) return;
            var face = Base6Directions.GetClosestDirection((Vector3)drillMount.LocalForward);
            if (face == Base6Directions.Direction.Down || face == Base6Directions.Direction.Up) return;
            IMyEntity e;
            var voxel = mine.TargetEntityId != 0 && MyAPIGateway.Entities.TryGetEntityById(mine.TargetEntityId, out e) ? e as IMyVoxelBase : null;
            if (voxel == null) return;
            MyStringHash ore = MyStringHash.NullOrEmpty;
            if (mine.Inventory != null) foreach (var item in mine.Inventory.GetAllItems()) { ore = item.Key; break; }
            Vector3D deposit = mine.Position.ToVector3D();
            // A pooled miner's lane: through its own end as given (not the deposit the detector finds: every lane would
            // aim there), the way in by rock only (the same choice for its neighbours: the lanes stay side by side)
            bool lane = mine.TargetBlock.X == 1;
            if (!lane && oreDetector != null && !oreDetector.Closed && oreDetector.IsFunctional)
            {
                planHits.Clear();
                surveyScanner.Cancel();
                surveyScanner.RunAll(deposit, MINE_SITE_RADIUS, planHits, MINE_SITE_MAX_CELLS);
                Vector3D live;
                if (LiveDeposit(planHits, deposit, ore, out live)) deposit = live;
                planHits.Clear();
            }
            bool sideways = face == Base6Directions.Direction.Left || face == Base6Directions.Direction.Right;
            double limit = settings != null && settings.AlignToPGravity
                         ? (sideways ? settings.PGravityAlignMaxRollDegrees : settings.PGravityAlignMaxPitchDegrees) : MINE_ANGLE_MAX;
            limit = Math.Min(limit, maxWorkTiltDegrees);
            double angle = MathHelperD.ToRadians(MathHelperD.Clamp(limit - MINE_ANGLE_MARGIN, 0, MINE_ANGLE_MAX));
            Vector3D up = flightState.GravityUp;
            Vector3D e1 = Vector3D.CalculatePerpendicularVector(up), e2 = Vector3D.Cross(up, e1);
            Vector3D bestDir = Vector3D.Zero, bestEntry = Vector3D.Zero;
            double bestScore = double.MaxValue;
            double free = MineFreeRun();   // the line must leave the ground for this long: a pit / shaft dug before isn't the surface
            for (int k = 0; k < MINE_AZIMUTHS; k++)
            {
                double az = k * MathHelperD.TwoPi / MINE_AZIMUTHS;
                Vector3D dir = (e1 * Math.Cos(az) + e2 * Math.Sin(az)) * Math.Cos(angle) - up * Math.Sin(angle);
                Vector3D entry;
                if (!OreScanner.FindSurface(voxel, deposit, -dir, MINE_BORE_SEARCH, out entry, free)) continue;
                double score = Vector3D.Distance(entry, deposit) + (lane ? 0 : 0.05 * Vector3D.Distance(entry, flightState.Position));
                if (score >= bestScore) continue;
                bestScore = score;
                bestDir = dir;
                bestEntry = entry;
            }
            if (bestScore == double.MaxValue)
            {
                if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: no angled way in within {1:F0} m at {2:F0}° ({3} drill): the planned site", Entity.EntityId, MINE_BORE_SEARCH, MathHelperD.ToDegrees(angle), face);
                return;
            }
            // Pooled miners of an older orchestrator: the site moved away from the planned one (the Mine task's
            // ApproachFrom): a parallel bore, the same offset across the line (lanes: already their own line, offset 0)
            Vector3D offset = nav.Position.ToVector3D() - mine.ApproachFrom.ToVector3D();
            offset -= bestDir * Vector3D.Dot(offset, bestDir);
            if (offset.LengthSquared() > 0.25)
            {
                Vector3D shiftedEntry;
                if (OreScanner.FindSurface(voxel, deposit + offset, -bestDir, MINE_BORE_SEARCH, out shiftedEntry, free))
                {
                    deposit += offset;
                    bestEntry = shiftedEntry;
                }
            }
            Vector3D approach = bestEntry - bestDir * MINE_APPROACH_OUT;
            nav.Position = Vector3DData.FromVector3D(bestEntry);
            nav.ApproachFrom = Vector3DData.FromVector3D(approach);
            currentJob.Tasks[taskIndex] = nav;
            mine.ApproachFrom = Vector3DData.FromVector3D(bestEntry);
            mine.Position = Vector3DData.FromVector3D(deposit);
            currentJob.Tasks[taskIndex + 1] = mine;
            if (taskIndex + 2 < currentJob.Tasks.Count && currentJob.Tasks[taskIndex + 2].Type == Orchestrator.TaskType.BackOut)
            {
                var back = currentJob.Tasks[taskIndex + 2];
                back.Position = back.ApproachFrom = Vector3DData.FromVector3D(approach);
                currentJob.Tasks[taskIndex + 2] = back;
            }
            mineAngled = true;
            mineAngledDir = bestDir;
            if (Log.DebugEnabled) Log.Debug("Drone {0}: mine: angled bore {1:F0}° from level ({2} drill, limit {3:F0}°), {4:F0} m of rock from {5}", Entity.EntityId, MathHelperD.ToDegrees(angle), face, limit, Vector3D.Distance(bestEntry, deposit), bestEntry);
        }

        // Open air the angled bore's line needs past its entry: the hull's length and some, at most the approach distance
        private double MineFreeRun()
        {
            return Math.Min(MINE_APPROACH_OUT, Math.Max(10, DroneLength() + 6));
        }

        private Vector3D ToolPointWorld()
        {
            CaptureFlightState();
            return flightState.Position + Vector3D.TransformNormal(drillMount.LocalPoint, flightState.WorldMatrix);
        }

        // Straight along the bore line from where the drill is, attitude held, slowly (it cuts its way)
        private bool DispatchBore()
        {
            Vector3D here = ToolPointWorld();
            var order = OrderGoTo(boreEnd, here);
            if (order == null) return false;
            siteWatchEnd = boreEnd;   // the shared-site watch covers the whole bore
            order.TransitStart = order.ApproachFrom;
            order.HoldAttitudeInTransit = true;
            order.ReferenceOffset = Vector3DData.FromVector3D(drillMount.LocalPoint);
            order.LineTolerance = CONSTRUCTION_LINE_TOLERANCE;
            order.FinalSpeed = Math.Min(MINE_BORE_SPEED, SafeSpeed);
            order.SpeedCap = order.FinalSpeed;   // all the way, not only the last metres: it cuts its way
            order.ArrivalTolerance = 0.5f;
            MatrixD none = MatrixD.Identity;
            SetExplicitAttitude(order, true, ref none, flightState.WorldMatrix.Forward, flightState.WorldMatrix.Up);
            constructionOrder = order;
            constructionLegs.Clear();
            boring = true;
            boreBest = Vector3D.Distance(here, boreEnd);
            boreProgressFrame = MyAPIGateway.Session.GameplayFrameCounter;
            return true;
        }

        // Stuck: straight back along the bore by a hull length (at least 4 m, not past where it began), attitude held,
        // drill on; then DispatchBore again
        private bool DispatchBackUp()
        {
            Vector3D here = ToolPointWorld();
            double back = Math.Max(4, DroneLength());
            if (boreStartSet) back = Math.Min(back, Math.Max(1, Vector3D.Dot(here - boreStart, boreDir)));
            var order = OrderGoTo(here - boreDir * back, here);
            if (order == null) return false;
            order.TransitStart = order.ApproachFrom;
            order.HoldAttitudeInTransit = true;
            order.ReferenceOffset = Vector3DData.FromVector3D(drillMount.LocalPoint);
            order.LineTolerance = CONSTRUCTION_LINE_TOLERANCE;
            order.FinalSpeed = Math.Min(MINE_BORE_SPEED * 2, SafeSpeed);
            order.SpeedCap = order.FinalSpeed;
            order.ArrivalTolerance = 0.5f;
            MatrixD none = MatrixD.Identity;
            SetExplicitAttitude(order, true, ref none, flightState.WorldMatrix.Forward, flightState.WorldMatrix.Up);
            constructionOrder = order;
            constructionLegs.Clear();
            boring = true;
            boreBackingUp = true;
            boreBackUpFrame = MyAPIGateway.Session.GameplayFrameCounter;
            return true;
        }

        // Drill off, its mode back, what it holds counted for the report, the site scanned again for the surveyors
        private void FinishMine()
        {
            boring = false;
            // The rock it took: read again by the next lattice over it (RockLattice)
            var rockPm = Core.Pathfinding.PathfindingManager.Instance;
            if (rockPm != null) rockPm.ForgetRock(flightState.Position, 100);
            quarryActive = false;
            quarryPlanned = false;
            Automata.Designator.QuarrySites.Release(_entityId);   // its section on a quarry site (none: nothing)
            boreHold = false;
            boreHoldFrame = 0;
            boreCollecting = false;   // the survey (suppressed while collecting) runs again
            SetToolEnabled(Orchestrator.TaskType.Mine, false);
            RestoreDrillClearing();
            double aboard = MinedOre();
            siteHits.Clear();
            surveyScanner.Cancel();
            if (oreDetector != null && !oreDetector.Closed && oreDetector.IsFunctional)
            {
                surveyScanner.RunAll(boreDeposit, MINE_SITE_RADIUS, siteHits, MINE_SITE_MAX_CELLS);
                RecordSweep(boreDeposit, MINE_SITE_RADIUS, siteHits);
            }
            if (Log.DebugEnabled) Log.Debug("Drone {0}: mine done: {1:F0} kg of {2} aboard", Entity.EntityId, aboard, boreOre.String);
        }

        private void SetDrillClearing(bool on)
        {
            if (drill == null) return;
            if (!boreClearingSet) { boreClearingWas = drill.TerrainClearingMode; boreClearingSet = true; }
            for (int i = 0; i < drills.Count; i++)
                if (drills[i] != null && !drills[i].Closed && drills[i].TerrainClearingMode != on) drills[i].TerrainClearingMode = on;
        }

        private void RestoreDrillClearing()
        {
            if (!boreClearingSet) return;
            boreClearingSet = false;
            for (int i = 0; i < drills.Count; i++)
                if (drills[i] != null && !drills[i].Closed && drills[i].TerrainClearingMode != boreClearingWas) drills[i].TerrainClearingMode = boreClearingWas;
        }

        // kg of the job's ore aboard (cargo and the drill's own inventory)
        private double MinedOre()
        {
            return OreAboardKg(boreOre);
        }

        // kg of 'ore' aboard (cargo and the drills' own inventories)
        private double OreAboardKg(MyStringHash ore)
        {
            if (ore == MyStringHash.NullOrEmpty) return 0;
            double kg = 0;
            for (int c = 0; c < cargoContainers.Count + drills.Count; c++)   // cargo and every drill's own inventory
            {
                var inv = c < cargoContainers.Count ? cargoContainers[c].GetInventory(0)
                        : drills[c - cargoContainers.Count] != null && !drills[c - cargoContainers.Count].Closed ? drills[c - cargoContainers.Count].GetInventory(0) : null;
                if (inv == null) continue;
                itemBuffer.Clear();
                inv.GetItems(itemBuffer);
                for (int i = 0; i < itemBuffer.Count; i++)
                    if (ItemKeys.Of(itemBuffer[i].Type) == ore) kg += (double)itemBuffer[i].Amount;
            }
            itemBuffer.Clear();
            return kg;
        }
        #endregion

        #region Survey task (scout jobs) and recall
        private readonly OreScanner taskScanner = new OreScanner();
        private readonly List<OreHit> taskHits = new List<OreHit>();

        // Fly-by ore scan: the scan is centred where the drone is when the task starts and runs in the background
        // (UpdateTaskScan10) while the drone flies on. A scan still running from the previous waypoint is finished first.
        private TaskStatus RunSurvey(bool starting)
        {
            if (taskScanner.Running)
            {
                StepTaskScan();
                if (taskScanner.Running) return TaskStatus.Running;
            }
            if (!OreDetectorWorking)
            {
                Report(MyStrings.Drone_SurveyNeedsAWorkingOre, oreDetector == null ? Loc.T(MyStrings.Keen_None) : !oreDetector.Enabled ? Loc.T(MyStrings.Drone_SwitchedOff) : Loc.T(MyStrings.Drone_NotWorking));
                return Fail(Orchestrator.TaskFailure.MissingEquipment, TaskStatus.ToReturnHome);
            }
            CaptureFlightState();
            taskHits.Clear();
            double r = Math.Min(oreDetector.Range, MiningConfig.MaxScanRadius);
            if (!taskScanner.Begin(flightState.Position, r))
                RecordSweep(flightState.Position, r, taskHits);   // nothing to scan here: an empty sweep still says so
            return TaskStatus.Done;
        }

        private void StepTaskScan()
        {
            if (!taskScanner.Step(MiningConfig.ScanCellsPerUpdate, taskHits)) return;
            RecordSweep(taskScanner.Center, taskScanner.Radius, taskHits);
            Report(MyStrings.Drone_SurveyOreHitM, taskHits.Count, taskScanner.Radius);
            taskHits.Clear();
        }

        // UpdateBeforeSimulation10, server: the fly-by scan in the background
        private void UpdateTaskScan10()
        {
            if (taskScanner.Running) StepTaskScan();
        }

        /// <summary>Server: the scout laser's recall: the current job is dropped (reported Aborted), the drone goes home.</summary>
        public bool Recall(string by)
        {
            if (!IsServer || !initialized || settings == null) return false;
            ClearRouteError();
            Report(MyStrings.Drone_Recalled, by);
            EndCombat(Loc.T(MyStrings.Drone_RecalledLower));
            // In a block / bore / quarry shaft: backs out first, then home (2026-11-07: the job just stopped, the drone
            // flew home from the shaft's bottom with the drill state still on)
            int keep = BackOutIndex();
            if (keep >= 0)
            {
                if (jobSource == JobSource.Orchestrator) ReportJobOutcome(JobOutcome.Aborted, Loc.T(MyStrings.Drone_RecalledLower));
                Automata.Designator.QuarrySites.Release(_entityId);
                taskScanner.Cancel();
                if (Log.DebugEnabled) Log.Debug("Drone {0}: recalled in a block / bore: backing out first, then home", _entityId);
                CutJobToBackOut(keep, true);
                return true;
            }
            StopJob(Loc.T(MyStrings.Drone_RecalledLower));
            taskScanner.Cancel();
            ClearFlightOrder();
            if (!IsAtRest()) GoRest();
            owesReturn = !IsAtRest() || departureFallback;   // no way back now: ReturnWhenIdle tries again
            lastReturnTryFrame = MyAPIGateway.Session.GameplayFrameCounter;
            return true;
        }
        #endregion

        #region Survey
        // UpdateBeforeSimulation10, server, AI on
        private void UpdateSurvey10()
        {
            if (settings == null || !settings.SurveyForOres) return;
            if (isParked || preflightStage != 0) return;   // docked: nothing new to see
            if (taskScanner.Running) return;               // a scout job's scan is under way
            if (!OreDetectorWorking)
            {
                if (!surveyWarned) { surveyWarned = true; Report(MyStrings.Drone_SurveyForOresNeeds); }
                surveyScanner.Cancel();
                return;
            }
            surveyWarned = false;
            if (cPhase == ConstructionPhase.Running && boreCollecting) return;   // the mine task uses the scanner
            var config = MiningConfig;
            int now = MyAPIGateway.Session.GameplayFrameCounter;
            if (surveyScanner.Running)
            {
                if (surveyScanner.Step(config.ScanCellsPerUpdate, surveyHits))
                {
                    RecordSweep(surveyScanner.Center, surveyScanner.Radius, surveyHits);
                    surveyHits.Clear();
                }
                return;
            }
            double r = Math.Min(oreDetector.Range, config.MaxScanRadius);
            if (now - lastSurveyFrame < config.DroneSurveyIntervalSeconds * 60) return;
            if (Vector3D.DistanceSquared(flightState.Position, lastSurveyCenter) < r * r * 0.25) return;
            lastSurveyFrame = now;
            lastSurveyCenter = flightState.Position;
            surveyHits.Clear();
            surveyScanner.Begin(flightState.Position, r);
        }

        private void RecordSweep(Vector3D center, double radius, List<OreHit> hits)
        {
            // No mining surveyor of the owner / faction anywhere: nobody to hand it to, the scan is lost
            if (!Mining.MiningSurveyorBlock.AnyFor(block.OwnerId))
            {
                if (!noSurveyorLogged) if (Log.DebugEnabled) Log.Debug("Drone {0}: ore scan at {1} ({2} hit(s)) dropped: no mining surveyor", Entity.EntityId, center, hits.Count);
                noSurveyorLogged = true;
                surveyBuffer.Clear();
                return;
            }
            noSurveyorLogged = false;
            var sweep = new SurveySweep
            {
                Center = Vector3DData.FromVector3D(center),
                Radius = (float)radius,
                ScannedUtcTicks = DateTime.UtcNow.Ticks,
            };
            jobFinds += hits.Count;   // (scout jobs: their order lane is kept when something was found)
            for (int i = 0; i < hits.Count; i++)
                sweep.Hits.Add(new MiningOreDepositSample { Ore = hits[i].Ore.String, Position = Vector3DData.FromVector3D(hits[i].Position),
                                                             Voxels = hits[i].Voxels, VoxelId = hits[i].VoxelId });
            surveyBuffer.Add(sweep);
            if (surveyBuffer.Count > SURVEY_BUFFER_MAX) surveyBuffer.RemoveAt(0);
            if (Log.DebugEnabled) Log.Debug("Drone {0}: ore scan at {1} ({2:F0} m): {3} hit(s), {4} scan(s) waiting for a surveyor", Entity.EntityId, center, radius, hits.Count, surveyBuffer.Count);
            lastSurveyPublish = int.MinValue / 2;   // straight away if a surveyor is in range (else held until one is)
            PublishSurveys();
        }
        private bool noSurveyorLogged;

        // The copy of the scans in the network (taken by a surveyor in range = those scans are dropped; else sent again once it has expired)
        private Message<MiningSurveyDataBroadcast> surveySent;
        private readonly List<SurveySweep> surveySentSweeps = new List<SurveySweep>();

        // UpdateBeforeSimulation100: waiting scans to the surveyors in range (dropped once one got them)
        private void PublishSurveys()
        {
            if (surveyBuffer.Count == 0) { surveySent = null; surveySentSweeps.Clear(); return; }
            if (!Mining.MiningSurveyorBlock.AnyFor(block.OwnerId))
            {
                if (Log.DebugEnabled) Log.Debug("Drone {0}: {1} held ore scan(s) dropped: no mining surveyor any more", _entityId, surveyBuffer.Count);
                surveyBuffer.Clear();
                surveySent = null;
                surveySentSweeps.Clear();
                return;
            }
            var queue = AutomataSession.GetMessageQueue();
            if (queue == null) return;
            if (surveySent != null)
            {
                if (surveySent.Delivered)
                {
                    for (int i = 0; i < surveySentSweeps.Count; i++) surveyBuffer.Remove(surveySentSweeps[i]);
                    if (Log.DebugEnabled) Log.Debug("Drone {0}: {1} ore scan(s) taken by the surveyors", _entityId, surveySentSweeps.Count);
                    surveySent = null;
                    surveySentSweeps.Clear();
                    if (surveyBuffer.Count == 0) return;
                }
                else if (queue.InFlight(surveySent)) return;
                else { surveySent = null; surveySentSweeps.Clear(); }
            }
            int now = MyAPIGateway.Session.GameplayFrameCounter;
            if (now - lastSurveyPublish < SURVEY_PUBLISH_TICKS) return;
            lastSurveyPublish = now;
            if (!EnsureNetworkRegistration(queue)) return;
            long nowTicks = DateTime.UtcNow.Ticks;
            var payload = new MiningSurveyDataBroadcast { DroneEntityId = _entityId };
            for (int i = 0; i < surveyBuffer.Count; i++)
            {
                surveyBuffer[i].AgeSeconds = Math.Max(0, (nowTicks - surveyBuffer[i].ScannedUtcTicks) / (double)TimeSpan.TicksPerSecond);
                payload.Sweeps.Add(surveyBuffer[i]);
            }
            var msg = new Message<MiningSurveyDataBroadcast>
            {
                Payload = payload,
                MessageId = IdGenerator.GenerateId(ref jobMessageCounter, _entityId),
                CreatedAt = TimeUtil.DateTimeToTimestamp(DateTime.UtcNow),
                SenderId = _entityId,
                SenderOwnerId = block.OwnerId,
                RecipientBlockType = MessageQueue.IAIBlockType.MiningSurveyor,
                Channel = Channel.MINING_DATA_FOUND_ANNOUNCEMENT,
            };
            if (queue.BroadcastMessage(antennaReg, msg, false, VirtualNetwork.MessageQueue.IAIBlockType.Drone) != ErrorCode.None) return;
            surveySent = msg;
            surveySentSweeps.Clear();
            surveySentSweeps.AddRange(surveyBuffer);
            if (Log.DebugEnabled) Log.Debug("Drone {0}: {1} ore scan(s) sent to the surveyors", _entityId, surveyBuffer.Count);
        }

        private GridAntennaReg antennaReg;

        /// <summary>The drone grid's entry in the network (null: no queue). Any mode: reports and surveys go out; docked by a connector the drone is reached through the grid it is docked to.</summary>
        private GridAntennaReg SyncAntennaReg(MessageQueue queue)
        {
            if (queue == null) return null;
            return GridAntennaReg.Ensure(queue, ref antennaReg, block) ? antennaReg : null;
        }

        private bool EnsureNetworkRegistration(MessageQueue queue)
        {
            return SyncAntennaReg(queue) != null;
        }
        #endregion

        private const double MINE_APPROACH_SLIDE_STEP = 2;    // m: the approach point moved out this far at a time
        private const double MINE_APPROACH_SLIDE_MAX = 120;   // m past where it was, at most

        /// <summary>
        /// A bore's approach point where the hull fits (DispatchToolTo; the same check the route's goal gets, with the
        /// rock read whether in view or not). 2026-11-07: the Platinum bore began at the bottom of a pit earlier bores dug,
        /// 6 m from the deposit; the approach 15 m out was inside its walls for the hull's sphere ("no route: the goal is
        /// inside something" once in view, 1.3 km out), the job dropped and the same one issued again, 10 round trips of
        /// 10 km. It moves out along the bore line, MINE_APPROACH_SLIDE_STEP at a time, to where the hull fits; the bore's
        /// final leg drills its way in from there (terrain clearing) and the BackOut ends there. None within
        /// MINE_APPROACH_SLIDE_MAX: as it was (the route reports it).
        /// </summary>
        private Vector3D MineApproachThatFits(Vector3D target, Vector3D approach, Vector3D referenceOffset, ref MatrixD frame)
        {
            var pm = PathfindingManager.Instance;
            if (pm == null) return approach;
            Vector3D dir = approach - target;
            double d0 = dir.Length();
            if (d0 < 0.5) return approach;
            dir /= d0;
            PathQuery q;
            BuildPathQuery(out q);
            q.SeeAll = true;   // the rock it is sent to: known (surveyed), seen or not
            Vector3D toHull = Vector3D.TransformNormal(referenceOffset - HullCentreLocal, frame);
            for (double d = d0; d <= d0 + MINE_APPROACH_SLIDE_MAX; d += MINE_APPROACH_SLIDE_STEP)
            {
                Vector3D a = target + dir * d;
                if (!pm.HullFits(ref q, a - toHull)) continue;
                if (d > d0 && Log.DebugEnabled) Log.Debug("Drone {0}: bore approach {1:F0} m out had no room for the hull: {2:F0} m out", Entity.EntityId, d0, d);
                return a;
            }
            if (Log.DebugEnabled) Log.Debug("Drone {0}: bore approach: no room for the hull within {1:F0} m out along the bore line", Entity.EntityId, d0 + MINE_APPROACH_SLIDE_MAX);
            return approach;
        }
    }
}
