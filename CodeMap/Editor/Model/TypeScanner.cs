using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// Builds a <see cref="CodeModel"/> from compiled types with reflection, plus an IL scan of every method body
    /// (<see cref="ILReader"/>) to find calls, field use, GetComponent/Find lookups, singleton access and the facts the
    /// Unity and SOLID rules need. Nested and compiler-generated types (lambdas, iterators, async state machines) are
    /// folded into the type that declares them, so a dependency inside a lambda counts for the class that wrote it.
    /// </summary>
    public class TypeScanner
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly HashSet<string> UpdateMethods = new HashSet<string> { "Update", "LateUpdate", "FixedUpdate", "OnGUI" };
        private static readonly HashSet<string> LookupMethods = new HashSet<string>
        {
            "GetComponent", "GetComponents", "GetComponentInChildren", "GetComponentsInChildren", "GetComponentInParent",
            "GetComponentsInParent", "TryGetComponent",
        };
        private static readonly HashSet<string> FindMethods = new HashSet<string>
        {
            "FindObjectOfType", "FindObjectsOfType", "FindAnyObjectByType", "FindFirstObjectByType", "FindObjectsByType",
            "Find", "FindWithTag", "FindGameObjectWithTag", "FindGameObjectsWithTag",
        };
        private static readonly HashSet<string> StringMessageMethods = new HashSet<string>
        {
            "SendMessage", "SendMessageUpwards", "BroadcastMessage", "Invoke", "InvokeRepeating", "CancelInvoke", "IsInvoking",
        };

        private readonly Dictionary<Type, TypeNode> _nodes = new Dictionary<Type, TypeNode>();
        private readonly Dictionary<(string, string, DependencyKind), DependencyEdge> _edges = new Dictionary<(string, string, DependencyKind), DependencyEdge>();

        /// <summary>Optional: the project-relative script path and line count for a type.</summary>
        public Func<Type, (string path, int lines)> SourceLookup;

        /// <summary>Optional: the assembly name to show for a type. Defaults to the reflection assembly name.</summary>
        public Func<Type, string> AssemblyName = t => t.Assembly.GetName().Name;

        /// <summary>Scans these types (nested ones are found and folded automatically) into a model.</summary>
        public CodeModel Build(string name, IEnumerable<Type> types)
        {
            _nodes.Clear();
            _edges.Clear();

            var all = new List<Type>();
            foreach (Type type in types)
            {
                if (type == null) continue;
                all.Add(type);
            }

            // Top-level types become nodes.
            foreach (Type type in all)
            {
                Type owner = Owner(type);
                if (owner == null || _nodes.ContainsKey(owner) || IsCompilerGenerated(owner)) continue;
                _nodes[owner] = CreateNode(owner);
            }

            // Every type (including nested and compiler-generated ones) contributes dependencies to its owner.
            var fieldUse = new Dictionary<Type, Dictionary<FieldInfo, HashSet<MethodBase>>>();
            foreach (Type type in all)
            {
                Type owner = Owner(type);
                if (owner == null || !_nodes.TryGetValue(owner, out TypeNode node)) continue;
                ScanType(type, owner, node, fieldUse);
            }

            foreach (KeyValuePair<Type, TypeNode> kv in _nodes) kv.Value.Lcom = Lcom(kv.Key, fieldUse);

            var model = new CodeModel { Name = name };
            model.Types.AddRange(_nodes.Values.OrderBy(n => n.Assembly).ThenBy(n => n.FullName));
            model.Edges.AddRange(_edges.Values);
            return model;
        }

        // ---------------------------------------------------------------- nodes

        private TypeNode CreateNode(Type type)
        {
            (string path, int lines) source = SourceLookup?.Invoke(type) ?? ("", 0);
            var node = new TypeNode
            {
                Id = Id(type),
                Name = DisplayName(type),
                Namespace = type.Namespace ?? "",
                Assembly = AssemblyName(type),
                Kind = KindOf(type),
                ScriptPath = source.path ?? "",
                Lines = source.lines,
            };

            MethodInfo[] methods = SafeMethods(type);
            node.Methods = methods.Count(m => !m.IsSpecialName && !IsCompilerGenerated(m));
            node.Fields = SafeFields(type).Count(f => !f.IsLiteral && !IsCompilerGenerated(f) && !f.Name.Contains("k__BackingField"))
                          + SafeProperties(type).Count(IsAutoProperty);
            if (type.IsInterface)
                node.InterfaceMembers = methods.Count(m => !m.IsSpecialName) + SafeProperties(type).Length + SafeEvents(type).Length;

            if (HasSingleton(type)) node.Facts |= CodeFacts.Singleton;
            if (IsUnityDiscovered(type)) node.Facts |= CodeFacts.UnityDiscovered;
            if (SafeFields(type).Any(f => f.IsStatic && !f.IsInitOnly && !f.IsLiteral && !IsCompilerGenerated(f) && !IsSingletonField(type, f)))
                node.Facts |= CodeFacts.MutableStatics;
            return node;
        }

        private static TypeKind KindOf(Type type)
        {
            if (type.IsInterface) return TypeKind.Interface;
            if (type.IsEnum) return TypeKind.Enum;
            if (type.IsValueType) return TypeKind.Struct;
            if (type.IsAbstract && type.IsSealed) return TypeKind.StaticClass;
            if (typeof(MonoBehaviour).IsAssignableFrom(type)) return type.IsAbstract ? TypeKind.AbstractClass : TypeKind.MonoBehaviour;
            if (typeof(ScriptableObject).IsAssignableFrom(type)) return type.IsAbstract ? TypeKind.AbstractClass : TypeKind.ScriptableObject;
            return type.IsAbstract ? TypeKind.AbstractClass : TypeKind.Class;
        }

        private static bool HasSingleton(Type type)
        {
            if (type.IsInterface || type.IsValueType) return false;
            return SafeProperties(type).Any(p => p.GetMethod != null && p.GetMethod.IsStatic && p.PropertyType == type)
                   || SafeFields(type).Any(f => IsSingletonField(type, f));
        }

        private static bool IsSingletonField(Type type, FieldInfo f) => f.IsStatic && f.FieldType == type;

        /// <summary>
        /// Derives from an editor type (EditorWindow, Editor, PropertyDrawer, AssetPostprocessor...), or it or one of
        /// its methods carries an editor attribute ([CustomEditor], [MenuItem], [InitializeOnLoad]...) or
        /// [RuntimeInitializeOnLoadMethod]: Unity finds these itself.
        /// </summary>
        private static bool IsUnityDiscovered(Type type)
        {
            try
            {
                for (Type b = type.BaseType; b != null; b = b.BaseType)
                    if (b.Assembly.GetName().Name.StartsWith("UnityEditor", StringComparison.Ordinal)) return true;
                if (HasUnityAttribute(type.GetCustomAttributesData())) return true;
                return SafeMethods(type).Any(m => m.IsStatic && HasUnityAttribute(m.GetCustomAttributesData()));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasUnityAttribute(IList<CustomAttributeData> attributes) =>
            attributes.Any(a =>
            {
                Type t = a.AttributeType;
                return (t.Namespace ?? "").StartsWith("UnityEditor", StringComparison.Ordinal) || t == typeof(RuntimeInitializeOnLoadMethodAttribute);
            });

        // ---------------------------------------------------------------- dependencies

        private void ScanType(Type type, Type owner, TypeNode node, Dictionary<Type, Dictionary<FieldInfo, HashSet<MethodBase>>> fieldUse)
        {
            bool isOwner = type == owner;
            if (isOwner)
            {
                Type baseType = type.BaseType;
                if (baseType != null && Target(baseType) is TypeNode b)
                {
                    node.BaseTypeId = b.Id;
                    Add(node, b, DependencyKind.Inherits);
                }
                IEnumerable<Type> inherited = baseType?.GetInterfaces() ?? Type.EmptyTypes;
                foreach (Type itf in SafeInterfaces(type).Except(inherited))
                    if (Target(itf) is TypeNode i) Add(node, i, DependencyKind.Implements);
            }

            foreach (FieldInfo field in SafeFields(type))
            {
                if (IsCompilerGenerated(field) && !field.Name.Contains("k__BackingField") && isOwner) continue;
                DependencyKind kind = IsSerialized(field) ? DependencyKind.SerializedField : DependencyKind.Field;
                foreach (Type t in Flatten(field.FieldType)) AddType(node, t, kind);
            }
            foreach (PropertyInfo property in SafeProperties(type))
                foreach (Type t in Flatten(property.PropertyType)) AddType(node, t, DependencyKind.Field);

            foreach (MethodBase method in SafeMethods(type).Cast<MethodBase>().Concat(SafeConstructors(type)))
            {
                foreach (ParameterInfo p in SafeParameters(method))
                    foreach (Type t in Flatten(p.ParameterType)) AddType(node, t, DependencyKind.Uses);
                if (method is MethodInfo mi)
                    foreach (Type t in Flatten(mi.ReturnType)) AddType(node, t, DependencyKind.Uses);
                ScanBody(method, type, owner, node, fieldUse);
            }
        }

        private void ScanBody(MethodBase method, Type type, Type owner, TypeNode node, Dictionary<Type, Dictionary<FieldInfo, HashSet<MethodBase>>> fieldUse)
        {
            List<ILReference> refs = ILReader.Read(method);
            if (refs.Count == 0) return;
            bool inUpdate = type == owner && UpdateMethods.Contains(method.Name) && !method.IsStatic;
            var typeChecks = new HashSet<string>();
            bool throwsNotImplemented = false;

            foreach (ILReference r in refs)
            {
                switch (r.Member)
                {
                    case MethodBase called:
                    {
                        Type declaring = called.DeclaringType;
                        string calledName = called.Name;
                        if (called is MethodInfo generic && generic.IsGenericMethod && (LookupMethods.Contains(calledName) || FindMethods.Contains(calledName)))
                        {
                            foreach (Type arg in generic.GetGenericArguments())
                                foreach (Type t in Flatten(arg)) AddType(node, t, DependencyKind.ComponentLookup);
                        }
                        if (declaring != null && IsUnityObjectApi(declaring))
                        {
                            if (inUpdate && FindMethods.Contains(calledName)) node.Facts |= CodeFacts.FindInUpdate;
                            if (inUpdate && LookupMethods.Contains(calledName)) node.Facts |= CodeFacts.GetComponentInUpdate;
                            if (StringMessageMethods.Contains(calledName) && SafeParameters(called).FirstOrDefault()?.ParameterType == typeof(string))
                                node.Facts |= CodeFacts.StringMessaging;
                        }
                        if (declaring == typeof(NotImplementedException) && called is ConstructorInfo) throwsNotImplemented = true;
                        if (declaring == null) break;

                        // A static property getter that returns its own type is a singleton's Instance.
                        bool staticAccess = called.IsStatic && called is MethodInfo getter && getter.IsSpecialName &&
                                            calledName.StartsWith("get_", StringComparison.Ordinal) && getter.ReturnType == declaring;
                        AddType(node, declaring, staticAccess ? DependencyKind.StaticAccess : DependencyKind.Uses);
                        if (called is MethodInfo gm && gm.IsGenericMethod)
                            foreach (Type arg in gm.GetGenericArguments())
                                foreach (Type t in Flatten(arg)) AddType(node, t, DependencyKind.Uses);
                        break;
                    }
                    case FieldInfo field:
                    {
                        if (field.DeclaringType == null) break;
                        AddType(node, field.DeclaringType, field.IsStatic ? DependencyKind.StaticAccess : DependencyKind.Uses);
                        if (!field.IsStatic && Owner(field.DeclaringType) == owner && type == owner && !method.IsStatic)
                        {
                            if (!fieldUse.TryGetValue(owner, out Dictionary<FieldInfo, HashSet<MethodBase>> uses)) fieldUse[owner] = uses = new Dictionary<FieldInfo, HashSet<MethodBase>>();
                            if (!uses.TryGetValue(field, out HashSet<MethodBase> methods)) uses[field] = methods = new HashSet<MethodBase>();
                            methods.Add(method);
                        }
                        break;
                    }
                    case Type t:
                    {
                        if (r.OpCode == OpCodes.Isinst || r.OpCode == OpCodes.Castclass || r.OpCode == OpCodes.Unbox_Any)
                        {
                            Type checkedType = t;
                            if (Target(checkedType) is TypeNode checkedNode && !checkedNode.IsAbstraction && checkedNode != node) typeChecks.Add(checkedNode.Id);
                        }
                        foreach (Type x in Flatten(t)) AddType(node, x, DependencyKind.Uses);
                        break;
                    }
                }
            }

            // Three or more checks against different concrete types in one method is a type switch.
            if (typeChecks.Count >= 3) node.Facts |= CodeFacts.TypeSwitch;
            if (throwsNotImplemented && method is MethodInfo m && IsOverride(m)) node.Facts |= CodeFacts.RefusedBequest;
        }

        private static bool IsOverride(MethodInfo m)
        {
            try
            {
                return m.IsVirtual && m.GetBaseDefinition().DeclaringType != m.DeclaringType;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsUnityObjectApi(Type declaring) =>
            declaring == typeof(UnityEngine.Object) || declaring == typeof(GameObject) || typeof(Component).IsAssignableFrom(declaring) && declaring.Assembly == typeof(Component).Assembly ||
            declaring.Assembly == typeof(MonoBehaviour).Assembly && declaring.Namespace == "UnityEngine";

        private static bool IsSerialized(FieldInfo f)
        {
            if (f.IsStatic || f.IsInitOnly || f.IsLiteral) return false;
            if (f.IsDefined(typeof(NonSerializedAttribute), false)) return false;
            // Unity only serializes fields of components, assets and [Serializable] classes or structs.
            Type declaring = f.DeclaringType;
            if (declaring == null || !(typeof(UnityEngine.Object).IsAssignableFrom(declaring) || declaring.IsDefined(typeof(SerializableAttribute), false))) return false;
            return f.IsPublic || f.IsDefined(typeof(SerializeField), false) || f.IsDefined(typeof(SerializeReference), false);
        }

        private void AddType(TypeNode from, Type type, DependencyKind kind)
        {
            if (Target(type) is TypeNode to) Add(from, to, kind);
        }

        private void Add(TypeNode from, TypeNode to, DependencyKind kind)
        {
            if (from == to) return;
            if (_edges.TryGetValue((from.Id, to.Id, kind), out DependencyEdge edge)) edge.Count++;
            else _edges[(from.Id, to.Id, kind)] = new DependencyEdge { From = from.Id, To = to.Id, Kind = kind };
        }

        /// <summary>The model node for a referenced type, or null when it's outside the scanned set.</summary>
        private TypeNode Target(Type type)
        {
            Type owner = Owner(type);
            return owner != null && _nodes.TryGetValue(owner, out TypeNode node) ? node : null;
        }

        /// <summary>The top-level, non-generic-instance type a type belongs to.</summary>
        private static Type Owner(Type type)
        {
            if (type == null || type.IsGenericParameter) return null;
            while (type.HasElementType) type = type.GetElementType();
            if (type == null || type.IsGenericParameter) return null;
            if (type.IsGenericType && !type.IsGenericTypeDefinition) type = type.GetGenericTypeDefinition();
            while (type.DeclaringType != null) type = type.DeclaringType;
            if (type.IsGenericType && !type.IsGenericTypeDefinition) type = type.GetGenericTypeDefinition();
            return type;
        }

        /// <summary>A type plus its element and generic argument types (List&lt;Enemy&gt; gives List and Enemy).</summary>
        private static IEnumerable<Type> Flatten(Type type)
        {
            if (type == null) yield break;
            while (type.HasElementType) type = type.GetElementType();
            if (type == null || type.IsGenericParameter) yield break;
            yield return type;
            if (!type.IsGenericType) yield break;
            foreach (Type arg in type.GetGenericArguments())
            foreach (Type t in Flatten(arg))
                yield return t;
        }

        // ---------------------------------------------------------------- cohesion

        /// <summary>
        /// Henderson-Sellers LCOM: 0 when every method uses every field, near 1 when methods share no fields. Uses
        /// instance fields and the instance methods that touch them, from the IL scan.
        /// </summary>
        private static float Lcom(Type type, Dictionary<Type, Dictionary<FieldInfo, HashSet<MethodBase>>> fieldUse)
        {
            if (type.IsInterface || type.IsEnum) return 0f;
            List<FieldInfo> fields = SafeFields(type).Where(f => !f.IsStatic && !f.IsLiteral).ToList();
            int methodCount = SafeMethods(type).Count(m => !m.IsStatic && !m.IsAbstract && !IsCompilerGenerated(m));
            if (fields.Count == 0 || methodCount <= 1) return 0f;
            fieldUse.TryGetValue(type, out Dictionary<FieldInfo, HashSet<MethodBase>> uses);
            double mean = fields.Average(f => uses != null && uses.TryGetValue(f, out HashSet<MethodBase> m) ? m.Count(x => !(x is ConstructorInfo)) : 0);
            double lcom = (mean - methodCount) / (1 - methodCount);
            return Mathf.Clamp01((float)lcom);
        }

        // ---------------------------------------------------------------- naming and safe reflection

        internal static string Id(Type type) => type.FullName ?? (type.Namespace + "." + type.Name);

        internal static string DisplayName(Type type)
        {
            string name = type.Name;
            int tick = name.IndexOf('`');
            if (tick < 0) return name;
            int arity = type.GetGenericArguments().Length;
            return name.Substring(0, tick) + "<" + new string(',', Math.Max(0, arity - 1)) + ">";
        }

        private static bool IsCompilerGenerated(MemberInfo member) =>
            member.Name.IndexOf('<') >= 0 || member.IsDefined(typeof(CompilerGeneratedAttribute), false);

        private static bool IsAutoProperty(PropertyInfo p) => p.GetMethod != null && p.GetMethod.IsDefined(typeof(CompilerGeneratedAttribute), false);

        private static MethodInfo[] SafeMethods(Type t) { try { return t.GetMethods(Declared).Where(m => !m.IsAbstract || t.IsInterface).ToArray(); } catch (Exception) { return Array.Empty<MethodInfo>(); } }
        private static ConstructorInfo[] SafeConstructors(Type t) { try { return t.GetConstructors(Declared); } catch (Exception) { return Array.Empty<ConstructorInfo>(); } }
        private static FieldInfo[] SafeFields(Type t) { try { return t.GetFields(Declared); } catch (Exception) { return Array.Empty<FieldInfo>(); } }
        private static PropertyInfo[] SafeProperties(Type t) { try { return t.GetProperties(Declared); } catch (Exception) { return Array.Empty<PropertyInfo>(); } }
        private static EventInfo[] SafeEvents(Type t) { try { return t.GetEvents(Declared); } catch (Exception) { return Array.Empty<EventInfo>(); } }
        private static Type[] SafeInterfaces(Type t) { try { return t.GetInterfaces(); } catch (Exception) { return Type.EmptyTypes; } }
        private static ParameterInfo[] SafeParameters(MethodBase m) { try { return m.GetParameters(); } catch (Exception) { return Array.Empty<ParameterInfo>(); } }
    }
}
