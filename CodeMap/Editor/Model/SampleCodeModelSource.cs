namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// A made-up action game with the usual problems baked in, so the window has something to show before a real
    /// scanner exists: a GameManager god class and singleton hub, a GameManager → UIManager → PlayerController loop,
    /// Gameplay and UI assemblies that reference each other, a fat interface, a refused bequest and Find in Update.
    /// </summary>
    public class SampleCodeModelSource : ICodeModelSource
    {
        public const string Core = "Game.Core";
        public const string Gameplay = "Game.Gameplay";
        public const string UI = "Game.UI";

        public string DisplayName => "Sample project (mock data)";

        /// <summary>The layer rules the sample is checked against: Core is the bottom, UI the top.</summary>
        public static void AddLayerRules(CodeMapSettings settings)
        {
            settings.LayerRules.Add(new LayerRule(Core, Gameplay));
            settings.LayerRules.Add(new LayerRule(Core, UI));
            settings.LayerRules.Add(new LayerRule(Gameplay, UI));
        }

        public CodeModel Build()
        {
            var m = new CodeModel { Name = DisplayName };

            // Game.Core
            T(m, "GameManager", Core, TypeKind.MonoBehaviour, 1840, 96, 41, lcom: 0.91f, facts: CodeFacts.Singleton | CodeFacts.MutableStatics);
            T(m, "AudioManager", Core, TypeKind.MonoBehaviour, 310, 22, 12, lcom: 0.35f, facts: CodeFacts.Singleton);
            T(m, "SaveSystem", Core, TypeKind.StaticClass, 260, 14, 6, lcom: 0.4f, facts: CodeFacts.MutableStatics);
            T(m, "EventBus", Core, TypeKind.StaticClass, 90, 6, 2, lcom: 0.1f);
            T(m, "GameSettings", Core, TypeKind.ScriptableObject, 70, 2, 14);
            T(m, "IDamageable", Core, TypeKind.Interface, 12, 2, 0, members: 2);
            T(m, "ISaveable", Core, TypeKind.Interface, 10, 2, 0, members: 2);
            T(m, "IAudioService", Core, TypeKind.Interface, 14, 4, 0, members: 4);
            T(m, "LegacyScoreCalculator", Core, TypeKind.Class, 140, 9, 4, lcom: 0.5f);

            // Game.Gameplay
            T(m, "PlayerController", Gameplay, TypeKind.MonoBehaviour, 640, 38, 22, lcom: 0.72f);
            T(m, "PlayerHealth", Gameplay, TypeKind.MonoBehaviour, 120, 9, 5, lcom: 0.2f);
            T(m, "IPlayerService", Gameplay, TypeKind.Interface, 60, 14, 0, members: 14);
            T(m, "Inventory", Gameplay, TypeKind.Class, 280, 21, 8, lcom: 0.45f);
            T(m, "Weapon", Gameplay, TypeKind.AbstractClass, 150, 11, 7, lcom: 0.3f);
            T(m, "Pistol", Gameplay, TypeKind.MonoBehaviour, 60, 4, 2, baseType: "Weapon");
            T(m, "Shotgun", Gameplay, TypeKind.MonoBehaviour, 85, 5, 3, baseType: "Weapon", facts: CodeFacts.RefusedBequest);
            T(m, "DamageDealer", Gameplay, TypeKind.MonoBehaviour, 130, 7, 4, lcom: 0.3f, facts: CodeFacts.TypeSwitch);
            T(m, "EnemyAI", Gameplay, TypeKind.MonoBehaviour, 420, 26, 15, lcom: 0.55f, facts: CodeFacts.FindInUpdate);
            T(m, "EnemySpawner", Gameplay, TypeKind.MonoBehaviour, 180, 10, 9, lcom: 0.3f);
            T(m, "Pickup", Gameplay, TypeKind.MonoBehaviour, 70, 4, 3, facts: CodeFacts.StringMessaging);
            T(m, "LevelLoader", Gameplay, TypeKind.MonoBehaviour, 150, 9, 5, lcom: 0.25f);

            // Game.UI
            T(m, "UIManager", UI, TypeKind.MonoBehaviour, 520, 34, 27, lcom: 0.68f, facts: CodeFacts.Singleton);
            T(m, "HUD", UI, TypeKind.MonoBehaviour, 210, 12, 10, lcom: 0.3f, facts: CodeFacts.GetComponentInUpdate);
            T(m, "InventoryPanel", UI, TypeKind.MonoBehaviour, 240, 15, 11, lcom: 0.4f);
            T(m, "PauseMenu", UI, TypeKind.MonoBehaviour, 110, 8, 5, lcom: 0.2f);
            T(m, "DialogueBox", UI, TypeKind.MonoBehaviour, 160, 10, 6, lcom: 0.25f);

            // Inheritance and interfaces
            E(m, "AudioManager", "IAudioService", DependencyKind.Implements);
            E(m, "PlayerController", "IPlayerService", DependencyKind.Implements);
            E(m, "PlayerHealth", "IDamageable", DependencyKind.Implements);
            E(m, "EnemyAI", "IDamageable", DependencyKind.Implements);
            E(m, "Pistol", "Weapon", DependencyKind.Inherits);
            E(m, "Shotgun", "Weapon", DependencyKind.Inherits);

            // GameManager knows everyone (god class), including Gameplay and UI types (layer violations)
            E(m, "GameManager", "PlayerController", DependencyKind.SerializedField);
            E(m, "GameManager", "UIManager", DependencyKind.StaticAccess, 14);
            E(m, "GameManager", "EnemySpawner", DependencyKind.SerializedField);
            E(m, "GameManager", "LevelLoader", DependencyKind.Field);
            E(m, "GameManager", "SaveSystem", DependencyKind.Uses, 6);
            E(m, "GameManager", "AudioManager", DependencyKind.StaticAccess, 9);
            E(m, "GameManager", "GameSettings", DependencyKind.SerializedField);
            E(m, "GameManager", "EventBus", DependencyKind.Uses, 4);
            E(m, "GameManager", "Inventory", DependencyKind.Uses, 3);
            E(m, "GameManager", "ISaveable", DependencyKind.Uses);

            // UIManager → PlayerController → GameManager closes a loop
            E(m, "UIManager", "PlayerController", DependencyKind.ComponentLookup, 3);
            E(m, "UIManager", "HUD", DependencyKind.SerializedField);
            E(m, "UIManager", "InventoryPanel", DependencyKind.SerializedField);
            E(m, "UIManager", "PauseMenu", DependencyKind.SerializedField);
            E(m, "UIManager", "DialogueBox", DependencyKind.SerializedField);
            E(m, "UIManager", "GameManager", DependencyKind.StaticAccess, 5);
            E(m, "PlayerController", "GameManager", DependencyKind.StaticAccess, 11);
            E(m, "PlayerController", "Inventory", DependencyKind.Field);
            E(m, "PlayerController", "PlayerHealth", DependencyKind.ComponentLookup);
            E(m, "PlayerController", "Weapon", DependencyKind.SerializedField);
            E(m, "PlayerController", "AudioManager", DependencyKind.StaticAccess, 6);
            E(m, "PlayerController", "UIManager", DependencyKind.StaticAccess, 4);

            // Inventory ↔ InventoryPanel: Gameplay calls back into UI
            E(m, "Inventory", "InventoryPanel", DependencyKind.Uses, 2);
            E(m, "InventoryPanel", "Inventory", DependencyKind.Field, 5);

            E(m, "PlayerHealth", "GameManager", DependencyKind.StaticAccess, 2);
            E(m, "PlayerHealth", "HUD", DependencyKind.Uses);
            E(m, "PlayerHealth", "AudioManager", DependencyKind.StaticAccess);
            E(m, "Weapon", "IDamageable", DependencyKind.Uses);
            E(m, "Weapon", "AudioManager", DependencyKind.StaticAccess, 2);
            E(m, "DamageDealer", "PlayerHealth", DependencyKind.Uses);
            E(m, "DamageDealer", "EnemyAI", DependencyKind.Uses);
            E(m, "EnemyAI", "PlayerController", DependencyKind.ComponentLookup, 2);
            E(m, "EnemyAI", "GameManager", DependencyKind.StaticAccess, 3);
            E(m, "EnemyAI", "AudioManager", DependencyKind.StaticAccess);
            E(m, "EnemySpawner", "EnemyAI", DependencyKind.SerializedField);
            E(m, "EnemySpawner", "GameSettings", DependencyKind.SerializedField);
            E(m, "Pickup", "Inventory", DependencyKind.Uses);
            E(m, "Pickup", "AudioManager", DependencyKind.StaticAccess);
            E(m, "LevelLoader", "SaveSystem", DependencyKind.Uses, 2);
            E(m, "LevelLoader", "EventBus", DependencyKind.Uses);
            E(m, "SaveSystem", "ISaveable", DependencyKind.Uses);
            E(m, "HUD", "PlayerHealth", DependencyKind.ComponentLookup);
            E(m, "PauseMenu", "GameManager", DependencyKind.StaticAccess, 2);
            E(m, "PauseMenu", "AudioManager", DependencyKind.StaticAccess);
            E(m, "DialogueBox", "EventBus", DependencyKind.Uses);
            E(m, "DialogueBox", "PlayerController", DependencyKind.Uses);
            E(m, "DialogueBox", "GameManager", DependencyKind.StaticAccess);

            return m;
        }

        private static void T(CodeModel m, string name, string assembly, TypeKind kind, int lines, int methods, int fields,
            float lcom = 0f, int members = 0, string baseType = null, CodeFacts facts = CodeFacts.None)
        {
            m.Types.Add(new TypeNode
            {
                Id = name,
                Name = name,
                Namespace = assembly,
                Assembly = assembly,
                Kind = kind,
                ScriptPath = $"Assets/Scripts/{assembly.Substring(assembly.IndexOf('.') + 1)}/{name}.cs",
                Lines = lines,
                Methods = methods,
                Fields = fields,
                Lcom = lcom,
                InterfaceMembers = members,
                BaseTypeId = baseType,
                Facts = facts,
            });
        }

        private static void E(CodeModel m, string from, string to, DependencyKind kind, int count = 1) =>
            m.Edges.Add(new DependencyEdge { From = from, To = to, Kind = kind, Count = count });
    }
}
