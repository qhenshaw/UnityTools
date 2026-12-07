// Small types for TypeScannerTests: each one exercises one thing the scanner should see in compiled code.
#pragma warning disable CS0649, CS0414, CS0169
using System;
using UnityEngine;

namespace UnityTools.CodeMap.Tests.Fixtures
{
    public interface IFxDamageable
    {
        void Damage(int amount);
    }

    public class FxHealth : MonoBehaviour, IFxDamageable
    {
        public void Damage(int amount) { }
    }

    public class FxManager
    {
        public static FxManager Instance { get; } = new FxManager();
        public int Count;
    }

    public class FxLogger
    {
        public void Log(string message) { }
    }

    public abstract class FxWeapon : MonoBehaviour
    {
        public abstract void Fire();

        // Nested types fold into FxWeapon.
        public class Muzzle
        {
            public FxLogger Logger;
        }
    }

    public class FxBrokenWeapon : FxWeapon
    {
        public override void Fire() => throw new NotImplementedException();
    }

    public class FxPlayer : MonoBehaviour
    {
        [SerializeField] private FxWeapon _weapon;
        private FxHealth _health;

        private void Update()
        {
            _health = GetComponent<FxHealth>();
            FxManager.Instance.Count++;
        }

        private void Start()
        {
            // The lambda compiles into a hidden class; its dependency must still count for FxPlayer.
            Action log = () => new FxLogger().Log("started");
            log();
        }
    }

    public class FxSwitcher
    {
        public int Score(object o)
        {
            if (o is FxPlayer) return 1;
            if (o is FxManager) return 2;
            if (o is FxLogger) return 3;
            return 0;
        }
    }

    public static class FxMenu
    {
        [UnityEditor.MenuItem("Tools/Code Map Fixture")]
        private static void Run() { }
    }

    public class FxFinder : MonoBehaviour
    {
        private void Update()
        {
            FindAnyObjectByType<FxPlayer>();
            SendMessage("Hello");
        }
    }
}
