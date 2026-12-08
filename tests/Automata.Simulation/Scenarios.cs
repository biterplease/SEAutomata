using System;
using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Config;
using Automata.Core.Pathfinding;

namespace Automata.Simulation
{
    /// <summary>A route to plan in a scene: what the tests check and the benchmark times. Built fresh on every call (seeded).</summary>
    public sealed class Scenario
    {
        public string Name;
        public Func<SimulatedScene> Scene;
        public Vector3D Start, Goal;
        /// <summary>The drone's hull around its controller (controller-local), and the clearance asked for.</summary>
        public BoundingBoxD Hull = new BoundingBoxD(new Vector3D(-2), new Vector3D(2));
        public double Clearance = 2;
        /// <summary>What the planner must answer.</summary>
        public RouteResult Expected;

        public override string ToString() { return Name; }
    }

    /// <summary>The standard set: one per kind of obstacle the planner meets. Add, don't change (the benchmark compares by name).</summary>
    public static class Scenarios
    {
        /// <summary>
        /// The shipped settings with every time budget <paramref name="scale"/> times longer: tests get answers that don't
        /// depend on how fast or busy the machine is (the benchmark uses the shipped budgets, as in game).
        /// </summary>
        public static PathfindingConfig Unhurried(double scale = 20)
        {
            var c = new PathfindingConfig();
            c.ThetaMaxMs *= scale;
            c.PathSearchMaxMs *= scale;
            c.StraightMaxMs *= scale;
            c.MemoryMaxMs *= scale;
            c.LatticeMaxMs *= scale;
            return c;
        }

        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario
            {
                Name = "open-space",
                Scene = () => new SceneBuilder().Grid(MatrixD.CreateTranslation(new Vector3D(100, 0, 0))).Fill(new Vector3I(0, 0, 0), new Vector3I(2, 2, 2)).Done().Build(),
                Start = new Vector3D(0, 0, -60), Goal = new Vector3D(0, 0, 60), Expected = RouteResult.Direct,
            };
            yield return new Scenario
            {
                Name = "wall",
                Scene = () => new SceneBuilder().Grid(MatrixD.Identity).Fill(new Vector3I(-10, -10, 0), new Vector3I(10, 10, 0)).Done().Build(),
                Start = new Vector3D(0, 0, -60), Goal = new Vector3D(0, 0, 60), Expected = RouteResult.Detour,
            };
            yield return new Scenario
            {
                Name = "rotated-wall",
                Scene = () => new SceneBuilder().Grid(MatrixD.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D(1, 1, 0)), 0.6) * MatrixD.CreateTranslation(new Vector3D(3, -4, 0)))
                    .Fill(new Vector3I(-12, -8, 0), new Vector3I(12, 8, 1)).Done().Build(),
                Start = new Vector3D(0, 0, -70), Goal = new Vector3D(0, 0, 70), Expected = RouteResult.Detour,
            };
            yield return new Scenario
            {
                Name = "hangar-in",
                Scene = () => new SceneBuilder().Grid(MatrixD.Identity).Hollow(new Vector3I(-6, -6, -6), new Vector3I(6, 6, 6), 32).Done().Build(),
                Start = new Vector3D(0, 0, 60), Goal = Vector3D.Zero, Expected = RouteResult.Direct,
            };
            yield return new Scenario
            {
                Name = "hangar-round",   // in by the open +Z face from the -Z side
                Scene = () => new SceneBuilder().Grid(MatrixD.Identity).Hollow(new Vector3I(-6, -6, -6), new Vector3I(6, 6, 6), 32).Done().Build(),
                Start = new Vector3D(0, 0, -60), Goal = Vector3D.Zero, Expected = RouteResult.Detour,
            };
            yield return new Scenario
            {
                Name = "enclosed",
                Scene = () => new SceneBuilder().Grid(MatrixD.Identity).Hollow(new Vector3I(-6, -6, -6), new Vector3I(6, 6, 6)).Done().Build(),
                Start = new Vector3D(0, 0, 60), Goal = Vector3D.Zero, Expected = RouteResult.Blocked,
            };
            yield return new Scenario
            {
                Name = "asteroid",
                Scene = () => new SceneBuilder().Asteroid(Vector3D.Zero, 40, 0.2, 7).Build(),
                Start = new Vector3D(0, 0, -120), Goal = new Vector3D(0, 0, 120), Expected = RouteResult.Detour,
            };
            yield return new Scenario
            {
                Name = "asteroid-field",
                Scene = () =>
                {
                    var b = new SceneBuilder();
                    var rnd = new Random(42);
                    b.Asteroid(new Vector3D(4, -3, 0), 30, 0.2, 1);   // one on the line for sure
                    for (int i = 0; i < 24; i++)
                        b.Asteroid(new Vector3D(rnd.Next(-90, 90), rnd.Next(-90, 90), rnd.Next(-250, 250)), rnd.Next(10, 25), 0.2, 100 + i);
                    return b.Build();
                },
                Start = new Vector3D(0, 0, -320), Goal = new Vector3D(0, 0, 320), Expected = RouteResult.Detour,
            };
            yield return new Scenario
            {
                Name = "station-clutter",
                Scene = () =>
                {
                    var b = new SceneBuilder();
                    var rnd = new Random(7);
                    for (int i = 0; i < 12; i++)
                    {
                        var g = b.Grid(MatrixD.CreateTranslation(new Vector3D(rnd.Next(-40, 40), rnd.Next(-40, 40), rnd.Next(-120, 120))), SceneBuilder.LargeGrid, i % 3 == 0, "box " + i);
                        int sx = rnd.Next(2, 8), sy = rnd.Next(2, 8), sz = rnd.Next(2, 8);
                        g.Fill(new Vector3I(-sx, -sy, -sz), new Vector3I(sx, sy, sz));
                        g.Done();
                    }
                    var w = b.Grid(MatrixD.CreateTranslation(new Vector3D(0, 0, 10)), SceneBuilder.LargeGrid, true, "wall");
                    w.Fill(new Vector3I(-8, -8, 0), new Vector3I(8, 8, 0));
                    w.Done();
                    return b.Build();
                },
                Start = new Vector3D(0, 0, -160), Goal = new Vector3D(0, 0, 160), Expected = RouteResult.Detour,
            };
        }
    }

    /// <summary>One plan of a scenario: the answer, the waypoints and what it cost.</summary>
    public sealed class PlanRun
    {
        public Scenario Scenario;
        public SimulatedScene Scene;
        public RouteResult Result;
        public List<Vector3D> Waypoints = new List<Vector3D>();
        public double Ms;
        public int Checks, Rays, Blocks, NotSeen;

        /// <summary>Main-thread ms over all the calls, and the queued search's ms (0 when none ran).</summary>
        public double SearchMs;
        /// <summary>PlanRoute calls until an answer (more than 1: it waited for a queued search), and the stage that answered.</summary>
        public int Calls;
        /// <summary>Bytes allocated while planning (scene building excluded), when <see cref="AllocatedBytes"/> is set.</summary>
        public long Allocated;
        /// <summary>The process's allocated-bytes counter (the benchmark sets it; null: not counted).</summary>
        public static Func<long> AllocatedBytes;

        /// <summary>
        /// Plans the scenario with a fresh planner over a fresh scene (nothing cached from an earlier run), as a drone
        /// does: asks, and while the answer is Pending (a queued search) ticks and asks again.
        /// </summary>
        public static PlanRun Plan(Scenario s, PathfindingConfig config = null, bool queuedSearches = true)
        {
            config = config ?? new PathfindingConfig();
            var run = new PlanRun { Scenario = s, Scene = s.Scene() };
            var world = new SimulatedWorld(run.Scene) { Frame = 1000, CanRunParallel = queuedSearches };
            var pm = new PathfindingManager(config, run.Scene, world);
            PathfindingManager.Instance = pm;
            long alloc0 = AllocatedBytes != null ? AllocatedBytes() : 0;
            try
            {
                if (queuedSearches) pm.Searches = new PathSearchQueue(pm, config);
                pm.Update();
                Vector3D dir = Vector3D.Normalize(s.Goal - s.Start);
                Vector3D up = Math.Abs(dir.Y) > 0.9 ? Vector3D.Forward : Vector3D.Up;
                double total = 0;
                for (int tick = 0; tick < 600; tick++)
                {
                    var q = new PathQuery
                    {
                        Controller = MatrixD.CreateWorld(s.Start, dir, up),
                        LocalHull = s.Hull,
                        Clearance = s.Clearance,
                        SeeAll = true,
                        Owner = 1,
                        AsyncOk = queuedSearches,
                    };
                    run.Waypoints.Clear();
                    pm.BeginPlan();
                    run.Result = pm.PlanRoute(ref q, s.Start, s.Goal, run.Waypoints);
                    run.Calls++;
                    int notSeen, checks, rays, blocks;
                    double ms;
                    pm.PlanStats(out notSeen, out checks, out rays, out blocks, out ms);
                    run.NotSeen += notSeen; run.Checks += checks; run.Rays += rays; run.Blocks += blocks;
                    total += ms;
                    if (run.Result != RouteResult.Pending) break;
                    world.Tick();
                    pm.Update();
                }
                run.Ms = total;
                run.SearchMs = world.ParallelMs;
                if (AllocatedBytes != null) run.Allocated = AllocatedBytes() - alloc0;
            }
            finally
            {
                pm.Unload();
                PathfindingManager.Instance = null;
            }
            return run;
        }

        /// <summary>
        /// Points of the route (every 0.5 m, the hull's centre and its box corners, unrotated) inside a block or rock:
        /// zero for a route the hull can fly.
        /// </summary>
        public int SolidSamples()
        {
            var pts = new List<Vector3D> { Scenario.Start };
            pts.AddRange(Waypoints);
            pts.Add(Scenario.Goal);
            Vector3D h = Scenario.Hull.HalfExtents;
            int bad = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                double len = Vector3D.Distance(pts[i - 1], pts[i]);
                int n = Math.Max(1, (int)Math.Ceiling(len / 0.5));
                for (int k = 0; k <= n; k++)
                {
                    Vector3D c = pts[i - 1] + (pts[i] - pts[i - 1]) * ((double)k / n);
                    if (Scene.Solid(c)) { bad++; continue; }
                    for (int corner = 0; corner < 8; corner++)
                    {
                        var p = c + new Vector3D((corner & 1) != 0 ? h.X : -h.X, (corner & 2) != 0 ? h.Y : -h.Y, (corner & 4) != 0 ? h.Z : -h.Z);
                        if (Scene.Solid(p)) { bad++; break; }
                    }
                }
            }
            return bad;
        }

        /// <summary>Route length, start to goal through the waypoints.</summary>
        public double Length()
        {
            double len = 0;
            Vector3D prev = Scenario.Start;
            foreach (var w in Waypoints) { len += Vector3D.Distance(prev, w); prev = w; }
            return len + Vector3D.Distance(prev, Scenario.Goal);
        }
    }
}
