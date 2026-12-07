using System.Collections.Generic;
using System.Linq;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>Everything a rule can read.</summary>
    public class RuleContext
    {
        public CodeModel Model;
        public Dictionary<string, TypeMetrics> Metrics;
        public List<List<string>> TypeCycles;
        public List<List<string>> AssemblyCycles;
        public CodeMapSettings Settings;
    }

    /// <summary>A check that turns the code model into issues. Add one to <see cref="CodeRules.All"/>.</summary>
    public interface ICodeRule
    {
        string Id { get; }
        string Title { get; }
        string Principle { get; }
        IssueSeverity Severity { get; }
        string Description { get; }
        IEnumerable<CodeIssue> Evaluate(RuleContext context);
    }

    /// <summary>Base class that fills in the rule's fields on each issue.</summary>
    public abstract class CodeRule : ICodeRule
    {
        public abstract string Id { get; }
        public abstract string Title { get; }
        public abstract string Principle { get; }
        public abstract IssueSeverity Severity { get; }
        public abstract string Description { get; }
        public abstract IEnumerable<CodeIssue> Evaluate(RuleContext context);

        protected CodeIssue Issue(string message, string advice, params string[] typeIds)
        {
            var issue = new CodeIssue
            {
                RuleId = Id,
                RuleTitle = Title,
                Principle = Principle,
                Severity = Severity,
                Message = message,
                Advice = advice,
            };
            issue.TypeIds.AddRange(typeIds);
            return issue;
        }

        protected static string Name(RuleContext c, string id) => c.Model.Find(id)?.Name ?? id;
    }

    /// <summary>The built-in rules, in the order the Rules menu lists them.</summary>
    public static class CodeRules
    {
        public static List<ICodeRule> All() => new List<ICodeRule>
        {
            new CircularDependencyRule(),
            new AssemblyCycleRule(),
            new LayerViolationRule(),
            new GodClassRule(),
            new LowCohesionRule(),
            new HighCouplingRule(),
            new SingletonHubRule(),
            new ConcreteDependencyRule(),
            new FatInterfaceRule(),
            new RefusedBequestRule(),
            new TypeSwitchRule(),
            new DeepInheritanceRule(),
            new FindInUpdateRule(),
            new StringMessagingRule(),
            new UnreferencedTypeRule(),
        };
    }

    public class CircularDependencyRule : CodeRule
    {
        public override string Id => "CM001";
        public override string Title => "Circular dependency";
        public override string Principle => "Cycle";
        public override IssueSeverity Severity => IssueSeverity.Error;
        public override string Description => "Types that depend on each other in a loop can't be changed, tested or reused alone.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (List<string> cycle in c.TypeCycles)
            {
                var members = new HashSet<string>(cycle);
                IEnumerable<string> InCycle(string id) => c.Model.DependenciesOf(id).Where(members.Contains);
                // The type with the most dependencies inside the cycle is usually the one to untangle first.
                string hub = cycle.OrderByDescending(id => InCycle(id).Count() + c.Model.DependentsOf(id).Count(members.Contains)).First();
                List<string> loop = CycleFinder.ShortestLoop(hub, InCycle);
                string loopText = string.Join(" \u2192 ", loop.Select(id => Name(c, id)));
                string message = cycle.Count <= 3
                    ? $"{cycle.Count} types depend on each other: {loopText}"
                    : $"{cycle.Count} types are tangled in one cycle around {Name(c, hub)} (e.g. {loopText})";
                CodeIssue issue = Issue(message,
                    "Break the loop at its weakest edge: have the lower-level type raise an event (C# event, UnityEvent or a message) " +
                    "or depend on an interface that the higher-level type implements, instead of calling it directly. " +
                    "Select a type to see the shortest loop through it.",
                    new[] { hub }.Concat(cycle.Where(id => id != hub)).ToArray());
                foreach (string from in cycle)
                foreach (string to in InCycle(from))
                    issue.Edges.Add((from, to));
                yield return issue;
            }
        }
    }

    public class AssemblyCycleRule : CodeRule
    {
        public override string Id => "CM002";
        public override string Title => "Assembly cycle";
        public override string Principle => "Cycle";
        public override IssueSeverity Severity => IssueSeverity.Error;
        public override string Description => "Unity refuses cyclic assembly definition references, so a cycle between folders blocks splitting them into assemblies.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (List<string> cycle in c.AssemblyCycles)
            {
                var members = new HashSet<string>(cycle);
                List<DependencyEdge> crossing = c.Model.Edges.Where(e =>
                {
                    TypeNode a = c.Model.Find(e.From), b = c.Model.Find(e.To);
                    return a != null && b != null && a.Assembly != b.Assembly && members.Contains(a.Assembly) && members.Contains(b.Assembly);
                }).ToList();
                CodeIssue issue = Issue($"Assemblies {string.Join(" and ", cycle)} reference each other ({crossing.Count} dependencies cross between them)",
                    "Pick the direction you want (usually UI → Gameplay → Core) and move or invert the dependencies that go the other way.",
                    crossing.SelectMany(e => new[] { e.From, e.To }).Distinct().ToArray());
                foreach (DependencyEdge e in crossing) issue.Edges.Add((e.From, e.To));
                yield return issue;
            }
        }
    }

    public class LayerViolationRule : CodeRule
    {
        public override string Id => "CM003";
        public override string Title => "Layer violation";
        public override string Principle => "Architecture";
        public override IssueSeverity Severity => IssueSeverity.Error;
        public override string Description => "A dependency breaks one of the project's layer rules (e.g. Core must not use UI).";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (LayerRule rule in c.Settings.LayerRules)
            {
                foreach (DependencyEdge e in c.Model.Edges)
                {
                    TypeNode from = c.Model.Find(e.From), to = c.Model.Find(e.To);
                    if (from == null || to == null || from.Assembly != rule.From || to.Assembly != rule.To) continue;
                    CodeIssue issue = Issue($"{from.Name} ({from.Assembly}) depends on {to.Name} ({to.Assembly}); the rule says {rule.From} must not use {rule.To}",
                        $"Move the shared part down into {rule.From}, or define an interface in {rule.From} that {to.Name} implements.",
                        from.Id, to.Id);
                    issue.Edges.Add((from.Id, to.Id));
                    yield return issue;
                }
            }
        }
    }

    public class GodClassRule : CodeRule
    {
        public override string Id => "CM010";
        public override string Title => "God class";
        public override string Principle => "SRP";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "A very large class that knows and does too much (Single Responsibility).";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            CodeMapSettings s = c.Settings;
            foreach (TypeNode t in c.Model.Types)
            {
                var reasons = new List<string>();
                if (t.Lines > s.GodClassLines) reasons.Add($"{t.Lines} lines");
                if (t.Methods > s.GodClassMethods) reasons.Add($"{t.Methods} methods");
                if (t.Fields > s.GodClassFields) reasons.Add($"{t.Fields} fields");
                if (reasons.Count < 2) continue;
                yield return Issue($"{t.Name} is too big: {string.Join(", ", reasons)}, {c.Metrics[t.Id].Ce} dependencies",
                    "Group its methods by the fields they use; each group is a responsibility that can become its own class or component.",
                    t.Id);
            }
        }
    }

    public class LowCohesionRule : CodeRule
    {
        public override string Id => "CM011";
        public override string Title => "Low cohesion";
        public override string Principle => "SRP";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "The class's methods share few fields (high LCOM), a sign of several unrelated jobs.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                if (t.Methods < c.Settings.LowCohesionMinMethods || t.Lcom < c.Settings.LowCohesionLcom) continue;
                yield return Issue($"{t.Name} has low cohesion (LCOM {t.Lcom:0.00} over {t.Methods} methods)",
                    "Split it along the groups of methods that touch the same fields.", t.Id);
            }
        }
    }

    public class HighCouplingRule : CodeRule
    {
        public override string Id => "CM012";
        public override string Title => "High coupling";
        public override string Principle => "Coupling";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "Depends on many other types, so changes anywhere can break it.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                int ce = c.Metrics[t.Id].Ce;
                if (ce <= c.Settings.HighCouplingCe) continue;
                yield return Issue($"{t.Name} depends on {ce} types (limit {c.Settings.HighCouplingCe})",
                    "Introduce a facade or events so it talks to fewer collaborators, or split it.", t.Id);
            }
        }
    }

    public class SingletonHubRule : CodeRule
    {
        public override string Id => "CM013";
        public override string Title => "Singleton hub";
        public override string Principle => "DIP";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "A singleton reached from many types is hidden global coupling.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                if (!t.Has(CodeFacts.Singleton)) continue;
                List<string> users = c.Model.Incoming(t.Id).Where(e => e.Kind == DependencyKind.StaticAccess).Select(e => e.From).Distinct().ToList();
                if (users.Count < c.Settings.HubSingletonCa) continue;
                CodeIssue issue = Issue($"{t.Name}.Instance is used by {users.Count} types",
                    "Pass it in (serialized reference, constructor or a service locator such as UnityTools.Services) behind an interface, so users can be tested without it.",
                    new[] { t.Id }.Concat(users).ToArray());
                foreach (string u in users) issue.Edges.Add((u, t.Id));
                yield return issue;
            }
        }
    }

    public class ConcreteDependencyRule : CodeRule
    {
        public override string Id => "CM014";
        public override string Title => "Depends on a concrete class";
        public override string Principle => "DIP";
        public override IssueSeverity Severity => IssueSeverity.Info;
        public override string Description => "Calls a concrete class directly although it implements an interface that other code already depends on.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            // Interfaces that something depends on (not just implements): proven abstractions worth using.
            var usedAbstractions = new HashSet<string>(c.Model.Edges
                .Where(e => e.Kind != DependencyKind.Implements && e.Kind != DependencyKind.Inherits)
                .Select(e => e.To)
                .Where(id => c.Model.Find(id)?.Kind == TypeKind.Interface));

            foreach (TypeNode t in c.Model.Types)
            {
                List<string> deps = c.Model.DependenciesOf(t.Id).ToList();
                var concrete = new List<(string type, string abstraction)>();
                // Only direct calls and fields: serialized references and lookups are Unity wiring, and
                // static access is covered by the singleton rule.
                foreach (string dep in c.Model.Outgoing(t.Id).Where(e => e.Kind == DependencyKind.Uses || e.Kind == DependencyKind.Field).Select(e => e.To).Distinct())
                {
                    TypeNode target = c.Model.Find(dep);
                    if (target == null || target.IsAbstraction) continue;
                    string abstraction = c.Model.Outgoing(dep)
                        .Where(e => e.Kind == DependencyKind.Implements && usedAbstractions.Contains(e.To))
                        .Select(e => e.To).FirstOrDefault();
                    if (abstraction == null || deps.Contains(abstraction)) continue;
                    concrete.Add((dep, abstraction));
                }
                if (concrete.Count == 0) continue;
                string list = string.Join(", ", concrete.Select(x => $"{Name(c, x.type)} (as {Name(c, x.abstraction)})"));
                CodeIssue issue = Issue($"{t.Name} calls concrete classes it could reach through an interface: {list}",
                    $"Depend on the interface so {t.Name} works with any implementation and can be tested with a fake.",
                    new[] { t.Id }.Concat(concrete.Select(x => x.type)).ToArray());
                foreach (var x in concrete) issue.Edges.Add((t.Id, x.type));
                yield return issue;
            }
        }
    }

    public class FatInterfaceRule : CodeRule
    {
        public override string Id => "CM015";
        public override string Title => "Fat interface";
        public override string Principle => "ISP";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "An interface with so many members that implementers must provide things they don't need.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                if (t.Kind != TypeKind.Interface || t.InterfaceMembers <= c.Settings.FatInterfaceMembers) continue;
                yield return Issue($"{t.Name} has {t.InterfaceMembers} members (limit {c.Settings.FatInterfaceMembers})",
                    "Split it into small role interfaces (e.g. IHealth, IInventoryOwner) that callers can ask for one at a time.", t.Id);
            }
        }
    }

    public class RefusedBequestRule : CodeRule
    {
        public override string Id => "CM016";
        public override string Title => "Refused bequest";
        public override string Principle => "LSP";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "Overrides a member only to throw NotImplementedException, so it can't stand in for its base type.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types.Where(t => t.Has(CodeFacts.RefusedBequest)))
            {
                string baseName = Name(c, t.BaseTypeId);
                CodeIssue issue = Issue($"{t.Name} throws NotImplementedException from a member of {baseName}",
                    $"Code holding a {baseName} will crash with this subclass. Move the member to a narrower base class or interface.", t.Id);
                if (t.BaseTypeId != null) issue.Edges.Add((t.Id, t.BaseTypeId));
                yield return issue;
            }
        }
    }

    public class TypeSwitchRule : CodeRule
    {
        public override string Id => "CM017";
        public override string Title => "Switch on type";
        public override string Principle => "OCP";
        public override IssueSeverity Severity => IssueSeverity.Info;
        public override string Description => "Chooses behaviour by checking concrete types, so every new type means editing this class.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types.Where(t => t.Has(CodeFacts.TypeSwitch)))
            {
                yield return Issue($"{t.Name} branches on concrete types",
                    "Move the varying behaviour into a virtual method or interface on those types (polymorphism), so new types need no edits here.", t.Id);
            }
        }
    }

    public class DeepInheritanceRule : CodeRule
    {
        public override string Id => "CM018";
        public override string Title => "Deep inheritance";
        public override string Principle => "Design";
        public override IssueSeverity Severity => IssueSeverity.Info;
        public override string Description => "A long chain of base classes is hard to follow; prefer composition (components).";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                int depth = c.Metrics[t.Id].InheritanceDepth;
                if (depth < c.Settings.DeepInheritance) continue;
                yield return Issue($"{t.Name} is {depth} levels below its root base class", "Replace some levels with components or composition.", t.Id);
            }
        }
    }

    public class FindInUpdateRule : CodeRule
    {
        public override string Id => "CM020";
        public override string Title => "Lookup in Update";
        public override string Principle => "Unity";
        public override IssueSeverity Severity => IssueSeverity.Warning;
        public override string Description => "Find or GetComponent every frame is slow and hides a dependency the Inspector can't show.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                bool find = t.Has(CodeFacts.FindInUpdate), get = t.Has(CodeFacts.GetComponentInUpdate);
                if (!find && !get) continue;
                List<string> targets = c.Model.Outgoing(t.Id).Where(e => e.Kind == DependencyKind.ComponentLookup).Select(e => e.To).Distinct().ToList();
                string what = find && get ? "Find and GetComponent" : find ? "FindObjectOfType" : "GetComponent";
                string of = targets.Count > 0 ? " for " + string.Join(", ", targets.Select(id => Name(c, id))) : "";
                CodeIssue issue = Issue($"{t.Name} calls {what} every frame{of}",
                    "Cache the reference in Awake, or better, expose a [SerializeField] so the dependency is visible and assigned in the Inspector.",
                    new[] { t.Id }.Concat(targets).ToArray());
                foreach (string target in targets) issue.Edges.Add((t.Id, target));
                yield return issue;
            }
        }
    }

    public class StringMessagingRule : CodeRule
    {
        public override string Id => "CM021";
        public override string Title => "String-based call";
        public override string Principle => "Unity";
        public override IssueSeverity Severity => IssueSeverity.Info;
        public override string Description => "SendMessage, BroadcastMessage or Invoke by name: a dependency the compiler and this map can't see.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types.Where(t => t.Has(CodeFacts.StringMessaging)))
            {
                yield return Issue($"{t.Name} calls methods by name (SendMessage/Invoke)",
                    "Use an interface (TryGetComponent<IPickupReceiver>), a C# event or a UnityEvent so renames don't silently break it.", t.Id);
            }
        }
    }

    public class UnreferencedTypeRule : CodeRule
    {
        public override string Id => "CM022";
        public override string Title => "Unreferenced type";
        public override string Principle => "Dead code";
        public override IssueSeverity Severity => IssueSeverity.Info;
        public override string Description => "Nothing in code uses this type. Types Unity finds itself (MonoBehaviours, ScriptableObjects, editor windows, drawers, menu items) are skipped.";

        public override IEnumerable<CodeIssue> Evaluate(RuleContext c)
        {
            foreach (TypeNode t in c.Model.Types)
            {
                if (t.IsUnityEntryPoint || c.Metrics[t.Id].Ca > 0) continue;
                yield return Issue($"No code references {t.Name}", "Delete it if it is left over, or mark it with [UsedImplicitly] if reflection uses it.", t.Id);
            }
        }
    }
}
