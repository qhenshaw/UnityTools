using System.Collections.Generic;
using System.Linq;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>Everything one analysis found: metrics per type, cycles and issues.</summary>
    public class AnalysisReport
    {
        public CodeModel Model;
        public Dictionary<string, TypeMetrics> Metrics;
        public List<List<string>> TypeCycles;
        public List<List<string>> AssemblyCycles;
        public readonly List<CodeIssue> Issues = new List<CodeIssue>();

        private Dictionary<string, List<CodeIssue>> _byType;
        private HashSet<(string, string)> _cycleEdges;

        /// <summary>Issues that involve this type, worst first.</summary>
        public IReadOnlyList<CodeIssue> IssuesFor(string typeId)
        {
            if (_byType == null)
            {
                _byType = new Dictionary<string, List<CodeIssue>>();
                foreach (CodeIssue issue in Issues)
                foreach (string id in issue.TypeIds.Distinct())
                {
                    if (!_byType.TryGetValue(id, out List<CodeIssue> list)) _byType[id] = list = new List<CodeIssue>();
                    list.Add(issue);
                }
            }
            return _byType.TryGetValue(typeId, out List<CodeIssue> found) ? found : (IReadOnlyList<CodeIssue>)System.Array.Empty<CodeIssue>();
        }

        /// <summary>The worst severity of the issues on this type, or null when it has none.</summary>
        public IssueSeverity? WorstSeverity(string typeId)
        {
            IReadOnlyList<CodeIssue> issues = IssuesFor(typeId);
            return issues.Count == 0 ? (IssueSeverity?)null : issues.Max(i => i.Severity);
        }

        /// <summary>True when the dependency from → to is part of a circular dependency.</summary>
        public bool IsCycleEdge(string from, string to)
        {
            if (_cycleEdges == null)
            {
                _cycleEdges = new HashSet<(string, string)>();
                foreach (List<string> cycle in TypeCycles)
                {
                    var members = new HashSet<string>(cycle);
                    foreach (string a in cycle)
                    foreach (string b in Model.DependenciesOf(a))
                        if (members.Contains(b)) _cycleEdges.Add((a, b));
                }
            }
            return _cycleEdges.Contains((from, to));
        }

        public int Count(IssueSeverity severity) => Issues.Count(i => i.Severity == severity);
    }

    /// <summary>Runs every enabled rule over a model.</summary>
    public static class CodeAnalyzer
    {
        public static AnalysisReport Analyze(CodeModel model, CodeMapSettings settings, IEnumerable<ICodeRule> rules = null)
        {
            model.Reindex();
            var report = new AnalysisReport
            {
                Model = model,
                Metrics = CodeMetrics.Compute(model),
                TypeCycles = CycleFinder.FindCycles(model.Types.Select(t => t.Id), model.DependenciesOf),
                AssemblyCycles = CycleFinder.FindCycles(model.Assemblies, assembly => AssemblyDependencies(model, assembly)),
            };
            var context = new RuleContext
            {
                Model = model,
                Metrics = report.Metrics,
                TypeCycles = report.TypeCycles,
                AssemblyCycles = report.AssemblyCycles,
                Settings = settings,
            };
            foreach (ICodeRule rule in rules ?? CodeRules.All())
            {
                if (settings.DisabledRules.Contains(rule.Id)) continue;
                report.Issues.AddRange(rule.Evaluate(context));
            }
            report.Issues.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : string.CompareOrdinal(a.RuleId, b.RuleId));
            return report;
        }

        public static IEnumerable<string> AssemblyDependencies(CodeModel model, string assembly) =>
            model.Types.Where(t => t.Assembly == assembly)
                .SelectMany(t => model.DependenciesOf(t.Id))
                .Select(id => model.Find(id).Assembly)
                .Where(a => a != assembly)
                .Distinct();
    }
}
