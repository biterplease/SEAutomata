using System.Collections.Generic;
using Automata.Core.Geometry;
using Automata.Core.Pathfinding;
using Automata.Core.Pathfinding.World;
using Automata.Simulation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Automata.Tests.Pathfinding
{
    /// <summary>The planner end to end on simulated scenes: the answer each scenario must get, and routes the hull can fly.</summary>
    [TestClass]
    public class PlannerScenarioTests
    {
        public static IEnumerable<object[]> AllScenarios()
        {
            foreach (var s in Scenarios.All()) yield return new object[] { s.Name };
        }

        private static Scenario Get(string name)
        {
            foreach (var s in Scenarios.All()) if (s.Name == name) return s;
            Assert.Fail("no scenario " + name);
            return null;
        }

        [TestMethod]
        [DynamicData(nameof(AllScenarios))]
        public void Scenario_Gets_Its_Answer_And_A_Clear_Route(string name)
        {
            var s = Get(name);
            var run = PlanRun.Plan(s, Scenarios.Unhurried());
            Assert.AreEqual(s.Expected, run.Result, name);
            if (run.Result == RouteResult.Direct) Assert.AreEqual(0, run.Waypoints.Count, "direct: no waypoints");
            if (run.Result == RouteResult.Detour) Assert.IsTrue(run.Waypoints.Count > 0, "detour: waypoints");
            if (run.Result != RouteResult.Blocked) Assert.AreEqual(0, run.SolidSamples(), "route points inside blocks or rock");
        }

        [TestMethod]
        [DynamicData(nameof(AllScenarios))]
        public void Scenario_Is_Deterministic(string name)
        {
            var s = Get(name);
            var a = PlanRun.Plan(s, Scenarios.Unhurried());
            var b = PlanRun.Plan(s, Scenarios.Unhurried());
            Assert.AreEqual(a.Result, b.Result);
            Assert.AreEqual(a.Waypoints.Count, b.Waypoints.Count);
            for (int i = 0; i < a.Waypoints.Count; i++)
                Assert.IsTrue(Vector3D.DistanceSquared(a.Waypoints[i], b.Waypoints[i]) < 1e-12, "waypoint " + i);
        }

        [TestMethod]
        public void Without_Queued_Searches_The_Hard_Ones_Run_Inline()
        {
            var run = PlanRun.Plan(Get("wall"), Scenarios.Unhurried(), false);
            Assert.AreEqual(RouteResult.Detour, run.Result);
            Assert.AreEqual(1, run.Calls);
        }

        [TestMethod]
        public void World_Ray_Hits_Block_Face_And_Rock()
        {
            var scene = new SceneBuilder()
                .Grid(MatrixD.Identity).Fill(new Vector3I(0, 0, 0), new Vector3I(0, 0, 0)).Done()
                .Asteroid(new Vector3D(0, 0, 100), 20)
                .Build();
            var world = new SimulatedWorld(scene);
            var hits = new List<RayHit>();
            world.CastRay(new Vector3D(0, 0, -10), new Vector3D(0, 0, 200), hits);
            Assert.IsTrue(hits.Count >= 2);
            Assert.AreEqual(HitKind.Grid, hits[0].Kind);
            Assert.AreEqual(-1.25, hits[0].Position.Z, 1e-9);
            Assert.AreEqual(-1, hits[0].Normal.Z, 1e-9);
            Assert.AreEqual(HitKind.Asteroid, hits[1].Kind);
            Assert.AreEqual(80, hits[1].Position.Z, 1.5);
            Assert.IsTrue(hits[1].Normal.Z < 0, "entering rock: face against the ray");
        }
    }
}
