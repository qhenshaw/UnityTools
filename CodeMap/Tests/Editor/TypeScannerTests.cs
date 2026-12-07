using System.Linq;
using NUnit.Framework;
using UnityTools.CodeMap.Editor;
using UnityTools.CodeMap.Tests.Fixtures;

namespace UnityTools.CodeMap.Tests
{
    public class TypeScannerTests
    {
        private const string Ns = "UnityTools.CodeMap.Tests.Fixtures.";
        private CodeModel _model;

        [OneTimeSetUp]
        public void Scan()
        {
            _model = new TypeScanner().Build("Fixtures",
                typeof(FxPlayer).Assembly.GetTypes().Where(t => t.Namespace == "UnityTools.CodeMap.Tests.Fixtures"));
        }

        private TypeNode Node(string name) => _model.Find(Ns + name);

        private bool HasEdge(string from, string to, DependencyKind kind) =>
            _model.Edges.Any(e => e.From == Ns + from && e.To == Ns + to && e.Kind == kind);

        [Test]
        public void NestedAndCompilerGeneratedTypes_AreFolded()
        {
            Assert.IsNull(_model.Types.FirstOrDefault(t => t.Name.Contains("<") || t.Name == "Muzzle"), "no hidden or nested nodes");
            Assert.IsTrue(HasEdge("FxWeapon", "FxLogger", DependencyKind.Field), "nested Muzzle's field counts for FxWeapon");
            Assert.IsTrue(HasEdge("FxPlayer", "FxLogger", DependencyKind.Uses), "the lambda's call counts for FxPlayer");
        }

        [Test]
        public void Kinds()
        {
            Assert.AreEqual(TypeKind.Interface, Node("IFxDamageable").Kind);
            Assert.AreEqual(TypeKind.MonoBehaviour, Node("FxPlayer").Kind);
            Assert.AreEqual(TypeKind.AbstractClass, Node("FxWeapon").Kind);
            Assert.AreEqual(TypeKind.Class, Node("FxLogger").Kind);
        }

        [Test]
        public void InheritanceAndInterfaces()
        {
            Assert.IsTrue(HasEdge("FxBrokenWeapon", "FxWeapon", DependencyKind.Inherits));
            Assert.AreEqual(Ns + "FxWeapon", Node("FxBrokenWeapon").BaseTypeId);
            Assert.IsTrue(HasEdge("FxHealth", "IFxDamageable", DependencyKind.Implements));
        }

        [Test]
        public void FieldsLookupsAndStaticAccess()
        {
            Assert.IsTrue(HasEdge("FxPlayer", "FxWeapon", DependencyKind.SerializedField));
            Assert.IsTrue(HasEdge("FxPlayer", "FxHealth", DependencyKind.Field));
            Assert.IsTrue(HasEdge("FxPlayer", "FxHealth", DependencyKind.ComponentLookup));
            Assert.IsTrue(HasEdge("FxPlayer", "FxManager", DependencyKind.StaticAccess));
            Assert.IsTrue(HasEdge("FxFinder", "FxPlayer", DependencyKind.ComponentLookup));
        }

        [Test]
        public void Facts()
        {
            Assert.IsTrue(Node("FxManager").Has(CodeFacts.Singleton));
            Assert.IsTrue(Node("FxPlayer").Has(CodeFacts.GetComponentInUpdate));
            Assert.IsFalse(Node("FxPlayer").Has(CodeFacts.FindInUpdate));
            Assert.IsTrue(Node("FxFinder").Has(CodeFacts.FindInUpdate));
            Assert.IsTrue(Node("FxFinder").Has(CodeFacts.StringMessaging));
            Assert.IsTrue(Node("FxBrokenWeapon").Has(CodeFacts.RefusedBequest));
            Assert.IsTrue(Node("FxSwitcher").Has(CodeFacts.TypeSwitch));
            Assert.IsFalse(Node("FxLogger").Has(CodeFacts.Singleton));
            Assert.IsTrue(Node("FxMenu").Has(CodeFacts.UnityDiscovered), "a [MenuItem] holder is found by Unity");
            Assert.IsFalse(Node("FxLogger").Has(CodeFacts.UnityDiscovered));
        }

        [Test]
        public void InterfaceMembersAreCounted()
        {
            Assert.AreEqual(1, Node("IFxDamageable").InterfaceMembers);
        }

        [Test]
        public void ProjectSource_ScansPackagesAndSkipsTests()
        {
            CodeModel model = new ProjectCodeModelSource(includePackages: true).Build();
            Assert.IsNotNull(model.Find(typeof(CodeAnalyzer).FullName), "UnityTools is an embedded, local or git package here");
            Assert.IsNull(model.Find(typeof(FxPlayer).FullName), "test assemblies are skipped");
            Assert.IsTrue(model.Types.Any(t => !string.IsNullOrEmpty(t.ScriptPath) && t.Lines > 0), "script paths and line counts come from the source files");
            Assert.DoesNotThrow(() => CodeAnalyzer.Analyze(model, new CodeMapSettings()));
        }
    }
}
