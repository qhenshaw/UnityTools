using System.Collections.Generic;

namespace UnityTools.CodeMap.Editor
{
    public enum IssueSeverity
    {
        Info,
        Warning,
        Error,
    }

    /// <summary>One problem found by a rule, on one or more types.</summary>
    public class CodeIssue
    {
        public string RuleId;
        public string RuleTitle;
        /// <summary>Short tag shown on the issue, such as "SRP", "DIP", "Cycle" or "Unity".</summary>
        public string Principle;
        public IssueSeverity Severity;
        /// <summary>One line naming what is wrong, with names and numbers.</summary>
        public string Message;
        /// <summary>Why it matters and what to do about it.</summary>
        public string Advice;
        /// <summary>The types involved. The first is the one the issue is "on".</summary>
        public readonly List<string> TypeIds = new List<string>();
        /// <summary>Dependencies to highlight in the graph, as (from, to).</summary>
        public readonly List<(string from, string to)> Edges = new List<(string, string)>();
    }
}
