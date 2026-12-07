using System;
using System.Collections.Generic;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>An architecture rule between assemblies: <see cref="From"/> must not depend on <see cref="To"/>.</summary>
    [Serializable]
    public class LayerRule
    {
        public string From;
        public string To;

        public LayerRule(string from, string to)
        {
            From = from;
            To = to;
        }
    }

    /// <summary>
    /// Thresholds for the rules. The defaults follow common static analysis tools (NDepend, SonarQube) scaled down
    /// for game scripts. In the full tool these would live in Project Settings so a team shares them.
    /// </summary>
    [Serializable]
    public class CodeMapSettings
    {
        public int GodClassLines = 500;
        public int GodClassMethods = 40;
        public int GodClassFields = 25;
        public float LowCohesionLcom = 0.8f;
        public int LowCohesionMinMethods = 10;
        public int HighCouplingCe = 8;
        public int HubSingletonCa = 5;
        public int FatInterfaceMembers = 8;
        public int DeepInheritance = 4;
        public readonly List<LayerRule> LayerRules = new List<LayerRule>();
        /// <summary>Rule ids that are turned off.</summary>
        public readonly HashSet<string> DisabledRules = new HashSet<string>();
    }
}
