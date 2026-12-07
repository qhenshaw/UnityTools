using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityTools.CodeMap.Editor;

namespace UnityTools.CodeMap.Tests
{
    public class CodeMapTests
    {
        private static CodeModel Model(params (string from, string to)[] edges)
        {
            var model = new CodeModel();
            foreach (string id in edges.SelectMany(e => new[] { e.from, e.to }).Distinct())
                model.Types.Add(new TypeNode { Id = id, Name = id, Assembly = "A", Kind = TypeKind.Class });
            foreach ((string from, string to) in edges)
                model.Edges.Add(new DependencyEdge { From = from, To = to, Kind = DependencyKind.Uses });
            return model;
        }

        private static AnalysisReport Sample()
        {
            var settings = new CodeMapSettings();
            SampleCodeModelSource.AddLayerRules(settings);
            return CodeAnalyzer.Analyze(new SampleCodeModelSource().Build(), settings);
        }

        [Test]
        public void CycleFinder_FindsEachLoopOnce()
        {
            CodeModel model = Model(("A", "B"), ("B", "C"), ("C", "A"), ("C", "D"), ("D", "E"), ("E", "D"), ("E", "F"));
            List<List<string>> cycles = CycleFinder.FindCycles(model.Types.Select(t => t.Id), model.DependenciesOf);
            Assert.AreEqual(2, cycles.Count);
            CollectionAssert.AreEqual(new[] { "A", "B", "C" }, cycles[0]);
            CollectionAssert.AreEqual(new[] { "D", "E" }, cycles[1]);
        }

        [Test]
        public void CycleFinder_NoCyclesInADag()
        {
            CodeModel model = Model(("A", "B"), ("A", "C"), ("B", "D"), ("C", "D"));
            Assert.IsEmpty(CycleFinder.FindCycles(model.Types.Select(t => t.Id), model.DependenciesOf));
        }

        [Test]
        public void ShortestLoop_ReturnsTheShortestPathBack()
        {
            CodeModel model = Model(("A", "B"), ("B", "C"), ("C", "A"), ("A", "D"), ("D", "A"));
            CollectionAssert.AreEqual(new[] { "A", "D", "A" }, CycleFinder.ShortestLoop("A", model.DependenciesOf));
            Assert.IsNull(CycleFinder.ShortestLoop("A", Model(("A", "B")).DependenciesOf));
        }

        [Test]
        public void Metrics_InstabilityIsEfferentOverTotal()
        {
            CodeModel model = Model(("A", "B"), ("A", "C"), ("D", "A"));
            Dictionary<string, TypeMetrics> metrics = CodeMetrics.Compute(model);
            Assert.AreEqual(2, metrics["A"].Ce);
            Assert.AreEqual(1, metrics["A"].Ca);
            Assert.AreEqual(2f / 3f, metrics["A"].Instability, 1e-5f);
            Assert.AreEqual(0f, metrics["B"].Instability);
        }

        [Test]
        public void Sample_HasTheTangleAndTheInventoryLoop()
        {
            AnalysisReport report = Sample();
            Assert.AreEqual(2, report.TypeCycles.Count);
            Assert.Contains("GameManager", report.TypeCycles[0]);
            CollectionAssert.AreEqual(new[] { "Inventory", "InventoryPanel" }, report.TypeCycles[1]);
            Assert.AreEqual(1, report.AssemblyCycles.Count, "Gameplay and UI reference each other");
            Assert.IsTrue(report.IsCycleEdge("PlayerController", "GameManager"));
            Assert.IsFalse(report.IsCycleEdge("GameManager", "SaveSystem"));
        }

        [TestCase("CM010", "GameManager")]
        [TestCase("CM013", "GameManager")]
        [TestCase("CM014", "DamageDealer")]
        [TestCase("CM015", "IPlayerService")]
        [TestCase("CM016", "Shotgun")]
        [TestCase("CM017", "DamageDealer")]
        [TestCase("CM020", "EnemyAI")]
        [TestCase("CM021", "Pickup")]
        [TestCase("CM022", "LegacyScoreCalculator")]
        public void Sample_RuleFiresOnTheExpectedType(string ruleId, string typeId)
        {
            AnalysisReport report = Sample();
            Assert.IsTrue(report.Issues.Any(i => i.RuleId == ruleId && i.TypeIds[0] == typeId),
                $"{ruleId} should fire on {typeId}. Got: {string.Join("; ", report.Issues.Where(i => i.RuleId == ruleId).Select(i => i.Message))}");
        }

        [Test]
        public void LayerRule_FlagsCoreUsingUi()
        {
            AnalysisReport report = Sample();
            Assert.IsTrue(report.Issues.Any(i => i.RuleId == "CM003" && i.TypeIds.SequenceEqual(new[] { "GameManager", "UIManager" })));
        }

        [Test]
        public void DisabledRule_DoesNotRun()
        {
            var settings = new CodeMapSettings();
            settings.DisabledRules.Add("CM001");
            AnalysisReport report = CodeAnalyzer.Analyze(new SampleCodeModelSource().Build(), settings);
            Assert.IsFalse(report.Issues.Any(i => i.RuleId == "CM001"));
            Assert.IsFalse(report.Issues.Any(i => i.RuleId == "CM003"), "no layer rules were added");
        }

        [Test]
        public void Layout_PutsDependenciesBelowTheirUsers()
        {
            CodeModel model = Model(("A", "B"), ("B", "C"));
            GraphLayout.Layout(model, model.Types.Select(t => t.Id).ToList(), out Dictionary<string, int> rows);
            Assert.Less(rows["A"], rows["B"]);
            Assert.Less(rows["B"], rows["C"]);
        }
    }
}
