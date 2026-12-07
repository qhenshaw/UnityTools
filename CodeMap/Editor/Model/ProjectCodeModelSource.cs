using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using PackageSource = UnityEditor.PackageManager.PackageSource;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// The open project's own scripts: every compiled assembly with source files under Assets, except Assets/Plugins
    /// (optionally with Plugins and embedded, local or git packages too), minus test assemblies. Types come from the loaded assemblies, so the map is
    /// as fresh as the last compile; script paths and line counts come from the source files.
    /// </summary>
    public class ProjectCodeModelSource : ICodeModelSource
    {
        private readonly bool _includePackages;

        public ProjectCodeModelSource(bool includePackages)
        {
            _includePackages = includePackages;
        }

        public string DisplayName => _includePackages ? "This project, plugins and packages" : "This project";

        public CodeModel Build()
        {
            _packageIncluded.Clear();
            List<UnityEditor.Compilation.Assembly> assemblies = CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                .Where(a => !IsTestAssembly(a) && a.sourceFiles.Any(IsIncluded))
                .ToList();
            var names = new HashSet<string>(assemblies.Select(a => a.name));
            var sources = new SourceIndex(assemblies.SelectMany(a => a.sourceFiles).Where(IsIncluded).Distinct());

            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && names.Contains(a.GetName().Name))
                .ToList();

            var types = new List<Type>();
            foreach (System.Reflection.Assembly assembly in loaded)
            {
                try
                {
                    types.AddRange(assembly.GetTypes());
                }
                catch (System.Reflection.ReflectionTypeLoadException e)
                {
                    types.AddRange(e.Types.Where(t => t != null));
                }
            }

            var scanner = new TypeScanner { SourceLookup = sources.Find };
            return scanner.Build(DisplayName, types);
        }

        private bool IsIncluded(string path)
        {
            // Assets/Plugins is Unity's folder for third-party code (FMOD, SDKs...), which would drown out your own.
            if (path.StartsWith("Assets/Plugins/", StringComparison.OrdinalIgnoreCase)) return _includePackages;
            if (path.StartsWith("Assets/", StringComparison.Ordinal)) return true;
            if (!_includePackages || !path.StartsWith("Packages/", StringComparison.Ordinal)) return false;
            int slash = path.IndexOf('/', "Packages/".Length);
            string root = slash < 0 ? path : path.Substring(0, slash);
            if (_packageIncluded.TryGetValue(root, out bool included)) return included;
            PackageInfo package = PackageInfo.FindForAssetPath(path);
            // Your own code lives in embedded, local and git packages; registry and built-in packages are Unity's.
            included = package != null && (package.source == PackageSource.Embedded || package.source == PackageSource.Local || package.source == PackageSource.Git);
            _packageIncluded[root] = included;
            return included;
        }

        private readonly Dictionary<string, bool> _packageIncluded = new Dictionary<string, bool>();

        /// <summary>
        /// A test assembly is an assembly definition that only compiles with UNITY_INCLUDE_TESTS, or the older
        /// "TestAssemblies" optional reference. Decided from the .asmdef alone: Unity adds nunit and the Test Runner to
        /// ordinary editor assemblies' references. Predefined assemblies (Assembly-CSharp...) have no .asmdef and are
        /// never skipped.
        /// </summary>
        private static bool IsTestAssembly(UnityEditor.Compilation.Assembly assembly)
        {
            string asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);
            if (string.IsNullOrEmpty(asmdef)) return false;
            try
            {
                var data = UnityEngine.JsonUtility.FromJson<AsmdefData>(File.ReadAllText(asmdef));
                return data != null && (Contains(data.defineConstraints, "UNITY_INCLUDE_TESTS") || Contains(data.optionalUnityReferences, "TestAssemblies"));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool Contains(string[] values, string value) => values != null && values.Any(v => v != null && v.Trim() == value);

        [Serializable]
        private class AsmdefData
        {
            public string[] defineConstraints;
            public string[] optionalUnityReferences;
        }

        /// <summary>
        /// Maps type names to the source file that declares them, with a line count. Files with several top-level
        /// types split their lines evenly between them, which is close enough for size rules.
        /// </summary>
        private class SourceIndex
        {
            private static readonly Regex Declaration = new Regex(
                @"^\s*(?:(?:public|internal|private|protected|static|abstract|sealed|partial|readonly|unsafe|new|ref|file)\s+)*(?:class|struct|interface|enum|record(?:\s+struct|\s+class)?)\s+(?<name>[A-Za-z_]\w*)(?:\s*<(?<args>[^>]*)>)?",
                RegexOptions.Multiline | RegexOptions.Compiled);

            private readonly Dictionary<string, List<(string path, int lines)>> _byName = new Dictionary<string, List<(string, int)>>();

            public SourceIndex(IEnumerable<string> files)
            {
                foreach (string file in files)
                {
                    string text;
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    int lines = text.Count(c => c == '\n') + 1;
                    MatchCollection matches = Declaration.Matches(text);
                    if (matches.Count == 0) continue;
                    int share = Math.Max(1, lines / matches.Count);
                    foreach (Match m in matches)
                    {
                        string key = Key(m.Groups["name"].Value, m.Groups["args"].Success ? m.Groups["args"].Value.Count(c => c == ',') + 1 : 0);
                        if (!_byName.TryGetValue(key, out List<(string, int)> list)) _byName[key] = list = new List<(string, int)>();
                        list.Add((file, share));
                    }
                }
            }

            public (string path, int lines) Find(Type type)
            {
                string name = type.Name;
                int tick = name.IndexOf('`');
                int arity = tick < 0 ? 0 : type.GetGenericArguments().Length;
                if (tick >= 0) name = name.Substring(0, tick);
                if (!_byName.TryGetValue(Key(name, arity), out List<(string path, int lines)> list) || list.Count == 0) return ("", 0);
                // Several files can declare the same name (different namespaces, or partial classes): prefer the one
                // named after the class, as Unity does for MonoScripts.
                (string path, int lines) best = list.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.path) == name);
                return best.path != null ? best : list[0];
            }

            private static string Key(string name, int arity) => arity == 0 ? name : name + "`" + arity;
        }
    }
}
