using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class V140Wave2CoreTests
{
    [Fact]
    public void Wave2EngineAParity_Sptil035InheritedReflectedType_AndSptil037CoroutinePrefixSkip()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-v140-w2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { IntPtr Pointer { get; } }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr ptr) => Pointer = ptr;
                    }
                }
                namespace Il2CppSystem
                {
                    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                }
                namespace Il2CppSystem.Collections
                {
                    public interface IEnumerator : Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase { }
                }
                """);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class GeneralExtensions
                    {
                        public static T GetDeclaredMember<T>(this T member) where T : MemberInfo => member;
                    }
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch
                    {
                        protected abstract MethodBase? GetTargetMethod();
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPrefixAttribute : Attribute { }
                }
                """);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class WorldInteractiveObject : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_PlaySound = new IntPtr(1);
                        public WorldInteractiveObject(IntPtr ptr) : base(ptr) { }
                        public virtual void PlaySound() { _ = NativeMethodInfoPtr_PlaySound; }
                        public virtual void Interact() { _ = NativeMethodInfoPtr_PlaySound; }
                    }

                    public class LootableContainer : WorldInteractiveObject
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Interact = new IntPtr(2);
                        public LootableContainer(IntPtr ptr) : base(ptr) { }
                        public override void Interact() { _ = NativeMethodInfoPtr_Interact; }
                    }

                    public class Minefield : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Fire = new IntPtr(3);
                        public Minefield(IntPtr ptr) : base(ptr) { }
                        public Il2CppSystem.Collections.IEnumerator FireCoroutine() { _ = NativeMethodInfoPtr_Fire; return null!; }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Wave2ParityMod",
                """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace Wave2ParityMod;

                public sealed class BadInheritedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.PlaySound));

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class SafeDeclaredMemberPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.PlaySound))!.GetDeclaredMember();

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class BadCoroutineSkipPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                    [PatchPrefix]
                    private static bool Prefix() => false;
                }

                public sealed class BadCoroutineReadsResultOnlyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                    private static void Log(string msg) => _ = msg;

                    [PatchPrefix]
                    private static bool Prefix(ref Il2CppSystem.Collections.IEnumerator __result)
                    {
                        if (__result == null)
                        {
                            Log("skip");
                            return false;
                        }

                        return true;
                    }
                }

                public sealed class GoodAlwaysTrueBlockPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                    [PatchPrefix]
                    private static bool Prefix()
                    {
                        var marker = 42;
                        _ = marker;
                        return true;
                    }
                }

                public sealed class GoodCoroutineSkipPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                    private static Il2CppSystem.Collections.IEnumerator BuildEmpty(Minefield owner)
                    {
                        _ = owner;
                        return null!;
                    }

                    [PatchPrefix]
                    private static bool Prefix(ref Minefield __instance, ref Il2CppSystem.Collections.IEnumerator __result)
                    {
                        __result = BuildEmpty(__instance);
                        return false;
                    }
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var modPath = Path.Combine(tempRoot, "Wave2ParityMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            var report = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);

            var d035 = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil035InheritedPatchReflectedType);
            Assert.Equal("Wave2ParityMod.BadInheritedPatch", d035.SourceType);

            var d037s = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil037CoroutinePrefixSkipWithoutResult).ToArray();
            Assert.Equal(2, d037s.Length);
            Assert.Contains(d037s, static d => d.SourceType == "Wave2ParityMod.BadCoroutineSkipPatch");
            Assert.Contains(d037s, static d => d.SourceType == "Wave2ParityMod.BadCoroutineReadsResultOnlyPatch");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
