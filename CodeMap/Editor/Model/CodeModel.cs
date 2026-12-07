using System.Collections.Generic;
using System.Linq;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>What kind of script a <see cref="TypeNode"/> is. Unity kinds matter to some rules: a MonoBehaviour with
    /// no code references may still be used by scenes and prefabs.</summary>
    public enum TypeKind
    {
        Class,
        AbstractClass,
        StaticClass,
        Interface,
        Struct,
        Enum,
        MonoBehaviour,
        ScriptableObject,
    }

    /// <summary>How one type depends on another. A real scanner fills these in from the compiled assemblies.</summary>
    public enum DependencyKind
    {
        /// <summary>Derives from the target class.</summary>
        Inherits,
        /// <summary>Implements the target interface.</summary>
        Implements,
        /// <summary>Has a field or property of the target type (or a collection of it).</summary>
        Field,
        /// <summary>A [SerializeField] or public field assigned in the Inspector.</summary>
        SerializedField,
        /// <summary>Calls a method on, creates or takes a parameter of the target type.</summary>
        Uses,
        /// <summary>Reads a static member of the target, such as a singleton's Instance.</summary>
        StaticAccess,
        /// <summary>GetComponent, FindObjectOfType or FindAnyObjectByType of the target.</summary>
        ComponentLookup,
    }

    /// <summary>Things a scanner notices inside a type's method bodies, used by the Unity and SOLID rules.</summary>
    [System.Flags]
    public enum CodeFacts
    {
        None = 0,
        /// <summary>Has a static Instance (or similar) that returns itself.</summary>
        Singleton = 1 << 0,
        /// <summary>Calls Find*/FindObjectOfType from Update, LateUpdate or FixedUpdate.</summary>
        FindInUpdate = 1 << 1,
        /// <summary>Calls GetComponent from Update, LateUpdate or FixedUpdate.</summary>
        GetComponentInUpdate = 1 << 2,
        /// <summary>Uses SendMessage/BroadcastMessage/Invoke with a method name string.</summary>
        StringMessaging = 1 << 3,
        /// <summary>Overrides a member only to throw NotImplementedException.</summary>
        RefusedBequest = 1 << 4,
        /// <summary>Branches on concrete types (is/as/switch on type) to decide behaviour.</summary>
        TypeSwitch = 1 << 5,
        /// <summary>Has mutable static fields (global state).</summary>
        MutableStatics = 1 << 6,
        /// <summary>Unity finds it on its own: an EditorWindow, custom Editor or drawer, or a [MenuItem],
        /// [InitializeOnLoad] or [RuntimeInitializeOnLoadMethod] entry point. No code references are needed.</summary>
        UnityDiscovered = 1 << 7,
    }

    /// <summary>One script type in the code model.</summary>
    public class TypeNode
    {
        public string Id;
        public string Name;
        public string Namespace;
        public string Assembly;
        public TypeKind Kind;
        /// <summary>Project-relative path to the script, for Open Script. Empty for types without one.</summary>
        public string ScriptPath = "";
        public int Lines;
        public int Methods;
        public int Fields;
        /// <summary>Public members, for interfaces (Interface Segregation).</summary>
        public int InterfaceMembers;
        /// <summary>Lack of cohesion of methods, 0 (every method uses the same fields) to 1 (no shared fields).</summary>
        public float Lcom;
        public CodeFacts Facts;
        /// <summary>Name of the base class, when it is in the model.</summary>
        public string BaseTypeId;

        public string FullName => string.IsNullOrEmpty(Namespace) ? Name : Namespace + "." + Name;
        public bool IsAbstraction => Kind == TypeKind.Interface || Kind == TypeKind.AbstractClass;
        /// <summary>Types Unity creates or calls on its own (scenes, prefabs, assets, editor windows, menu items), so zero code references is fine.</summary>
        public bool IsUnityEntryPoint => Kind == TypeKind.MonoBehaviour || Kind == TypeKind.ScriptableObject || Has(CodeFacts.UnityDiscovered);
        public bool Has(CodeFacts fact) => (Facts & fact) != 0;

        public override string ToString() => FullName;
    }

    /// <summary>A dependency from one type to another. <see cref="Count"/> is how many places in the code use it.</summary>
    public class DependencyEdge
    {
        public string From;
        public string To;
        public DependencyKind Kind;
        public int Count = 1;

        public override string ToString() => $"{From} -{Kind}-> {To}";
    }

    /// <summary>
    /// The scripts of a project and how they depend on each other. Built by an <see cref="ICodeModelSource"/>,
    /// read by <see cref="CodeAnalyzer"/> and the window.
    /// </summary>
    public class CodeModel
    {
        public string Name = "";
        public readonly List<TypeNode> Types = new List<TypeNode>();
        public readonly List<DependencyEdge> Edges = new List<DependencyEdge>();

        private Dictionary<string, TypeNode> _byId;
        private Dictionary<string, List<DependencyEdge>> _outgoing;
        private Dictionary<string, List<DependencyEdge>> _incoming;

        public TypeNode Find(string id)
        {
            EnsureIndex();
            return id != null && _byId.TryGetValue(id, out TypeNode node) ? node : null;
        }

        /// <summary>Edges from this type to the types it depends on.</summary>
        public IReadOnlyList<DependencyEdge> Outgoing(string id)
        {
            EnsureIndex();
            return _outgoing.TryGetValue(id, out List<DependencyEdge> list) ? list : (IReadOnlyList<DependencyEdge>)System.Array.Empty<DependencyEdge>();
        }

        /// <summary>Edges from the types that depend on this type.</summary>
        public IReadOnlyList<DependencyEdge> Incoming(string id)
        {
            EnsureIndex();
            return _incoming.TryGetValue(id, out List<DependencyEdge> list) ? list : (IReadOnlyList<DependencyEdge>)System.Array.Empty<DependencyEdge>();
        }

        /// <summary>The distinct types this type depends on (any edge kind).</summary>
        public IEnumerable<string> DependenciesOf(string id) => Outgoing(id).Select(e => e.To).Distinct();

        /// <summary>The distinct types that depend on this type.</summary>
        public IEnumerable<string> DependentsOf(string id) => Incoming(id).Select(e => e.From).Distinct();

        public IEnumerable<string> Assemblies => Types.Select(t => t.Assembly).Distinct();

        /// <summary>Call after changing <see cref="Types"/> or <see cref="Edges"/>.</summary>
        public void Reindex() => _byId = null;

        private void EnsureIndex()
        {
            if (_byId != null) return;
            _byId = new Dictionary<string, TypeNode>();
            foreach (TypeNode t in Types) _byId[t.Id] = t;
            _outgoing = new Dictionary<string, List<DependencyEdge>>();
            _incoming = new Dictionary<string, List<DependencyEdge>>();
            foreach (DependencyEdge e in Edges)
            {
                if (!_byId.ContainsKey(e.From) || !_byId.ContainsKey(e.To) || e.From == e.To) continue;
                if (!_outgoing.TryGetValue(e.From, out List<DependencyEdge> o)) _outgoing[e.From] = o = new List<DependencyEdge>();
                if (!_incoming.TryGetValue(e.To, out List<DependencyEdge> i)) _incoming[e.To] = i = new List<DependencyEdge>();
                o.Add(e);
                i.Add(e);
            }
        }
    }

    /// <summary>
    /// Builds a <see cref="CodeModel"/>: <see cref="ProjectCodeModelSource"/> reads the project's compiled assemblies
    /// (reflection plus IL scanning), <see cref="SampleCodeModelSource"/> is made-up data for learning the window.
    /// </summary>
    public interface ICodeModelSource
    {
        string DisplayName { get; }
        CodeModel Build();
    }
}
