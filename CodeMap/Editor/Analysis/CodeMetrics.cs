using System.Collections.Generic;
using System.Linq;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>Coupling numbers for one type.</summary>
    public struct TypeMetrics
    {
        /// <summary>Afferent coupling: how many types depend on this one.</summary>
        public int Ca;
        /// <summary>Efferent coupling: how many types this one depends on.</summary>
        public int Ce;
        /// <summary>Ce / (Ca + Ce). 0 is depended on and stable, 1 depends on others and is easy to change.</summary>
        public float Instability;
        /// <summary>Base classes in the model above this type.</summary>
        public int InheritanceDepth;
        /// <summary>How many of the dependencies are concrete classes rather than interfaces or abstract classes.</summary>
        public int ConcreteDependencies;
    }

    /// <summary>Computes <see cref="TypeMetrics"/> for every type in a model.</summary>
    public static class CodeMetrics
    {
        public static Dictionary<string, TypeMetrics> Compute(CodeModel model)
        {
            var result = new Dictionary<string, TypeMetrics>();
            foreach (TypeNode type in model.Types)
            {
                List<string> deps = model.DependenciesOf(type.Id).ToList();
                int ca = model.DependentsOf(type.Id).Count();
                int ce = deps.Count;
                result[type.Id] = new TypeMetrics
                {
                    Ca = ca,
                    Ce = ce,
                    Instability = ca + ce == 0 ? 0f : (float)ce / (ca + ce),
                    InheritanceDepth = Depth(model, type),
                    ConcreteDependencies = deps.Count(d => model.Find(d) is TypeNode t && !t.IsAbstraction && t.Kind != TypeKind.Enum && t.Kind != TypeKind.Struct),
                };
            }
            return result;
        }

        private static int Depth(CodeModel model, TypeNode type)
        {
            int depth = 0;
            var seen = new HashSet<string>();
            for (TypeNode t = model.Find(type.BaseTypeId); t != null && seen.Add(t.Id); t = model.Find(t.BaseTypeId)) depth++;
            return depth;
        }
    }
}
