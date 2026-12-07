using System.Linq;
using System.Text;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>Turns an analysis into text for code reviews, wikis or Graphviz.</summary>
    public static class CodeMapExport
    {
        public static string Markdown(AnalysisReport report)
        {
            var sb = new StringBuilder();
            CodeModel model = report.Model;
            sb.AppendLine($"# Code Map report: {model.Name}");
            sb.AppendLine();
            sb.AppendLine($"{model.Types.Count} types, {model.Assemblies.Count()} assemblies, {report.TypeCycles.Count} cycles, " +
                          $"{report.Count(IssueSeverity.Error)} errors, {report.Count(IssueSeverity.Warning)} warnings, {report.Count(IssueSeverity.Info)} info.");
            sb.AppendLine();
            sb.AppendLine("| Severity | Rule | Principle | Issue |");
            sb.AppendLine("|---|---|---|---|");
            foreach (CodeIssue issue in report.Issues)
                sb.AppendLine($"| {issue.Severity} | {issue.RuleId} {issue.RuleTitle} | {issue.Principle} | {issue.Message.Replace("|", "\\|")} |");
            sb.AppendLine();
            sb.AppendLine("| Type | Assembly | Lines | Uses (Ce) | Used by (Ca) | Instability |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (TypeNode t in model.Types.OrderBy(t => t.Assembly).ThenBy(t => t.Name))
            {
                TypeMetrics m = report.Metrics[t.Id];
                sb.AppendLine($"| {t.Name} | {t.Assembly} | {t.Lines} | {m.Ce} | {m.Ca} | {m.Instability:0.00} |");
            }
            return sb.ToString();
        }

        public static string Dot(AnalysisReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("digraph CodeMap {");
            sb.AppendLine("  rankdir=TB; node [shape=box, style=rounded, fontname=Helvetica];");
            foreach (IGrouping<string, TypeNode> assembly in report.Model.Types.GroupBy(t => t.Assembly))
            {
                sb.AppendLine($"  subgraph \"cluster_{assembly.Key}\" {{ label=\"{assembly.Key}\";");
                foreach (TypeNode t in assembly) sb.AppendLine($"    \"{t.Id}\" [label=\"{t.Name}\"];");
                sb.AppendLine("  }");
            }
            foreach (var pair in report.Model.Edges.Select(e => (e.From, e.To)).Distinct())
            {
                string attrs = report.IsCycleEdge(pair.From, pair.To) ? " [color=red]" : "";
                sb.AppendLine($"  \"{pair.From}\" -> \"{pair.To}\"{attrs};");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
