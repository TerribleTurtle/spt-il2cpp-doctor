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

    [Fact]
    public void EngineAParity_Sptil035DeclaredPropertyAndDeclaredOnly_AndBuiltProjectUnifiedScan()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl132-035-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            var binDir = Path.Combine(modDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(binDir);

            var bepinBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepinBytes);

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
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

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
                        public static PropertyInfo? Property(Type type, string name) => null;
                        public static PropertyInfo? DeclaredProperty(Type type, string name) => null;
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
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class WorldInteractiveObject : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_BaseOnly = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Overridden = new IntPtr(2);
                        public WorldInteractiveObject(IntPtr ptr) : base(ptr) { }
                        public virtual int BaseOnlyProp { get { _ = NativeMethodInfoPtr_BaseOnly; return 1; } set { _ = NativeMethodInfoPtr_BaseOnly; _ = value; } }
                        public virtual int OverriddenProp { get { _ = NativeMethodInfoPtr_Overridden; return 2; } set { _ = NativeMethodInfoPtr_Overridden; _ = value; } }
                    }

                    public class LootableContainer : WorldInteractiveObject
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Overridden = new IntPtr(3);
                        public LootableContainer(IntPtr ptr) : base(ptr) { }
                        public override int OverriddenProp { get { _ = NativeMethodInfoPtr_Overridden; return 3; } set { _ = NativeMethodInfoPtr_Overridden; _ = value; } }
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            const string modSource = """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace PropParityMod;

                public sealed class SafeDeclaredPropertyGetterPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.DeclaredProperty(typeof(LootableContainer), nameof(LootableContainer.BaseOnlyProp))?.GetGetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class SafeDeclaredPropertySetMethodPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.DeclaredProperty(typeof(LootableContainer), nameof(LootableContainer.BaseOnlyProp))?.SetMethod;

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class SafeGetPropertyDeclaredOnlyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(LootableContainer).GetProperty(
                            nameof(LootableContainer.BaseOnlyProp),
                            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetGetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class SafeTypeInfoGetDeclaredPropertyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(LootableContainer).GetTypeInfo().GetDeclaredProperty(nameof(LootableContainer.BaseOnlyProp))?.GetMethod;

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class SafePropertyGetDeclaredMemberPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Property(typeof(LootableContainer), nameof(LootableContainer.BaseOnlyProp))!
                            .GetDeclaredMember()
                            .GetGetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class GoodDeclaredOverriddenPropertyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.DeclaredProperty(typeof(LootableContainer), nameof(LootableContainer.OverriddenProp))!.GetGetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class BadInheritedAccessToolsPropertyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Property(typeof(LootableContainer), nameof(LootableContainer.BaseOnlyProp))!.GetGetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class BadInheritedGetPropertyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(LootableContainer).GetProperty(
                            nameof(LootableContainer.BaseOnlyProp),
                            BindingFlags.Public | BindingFlags.Instance)!.GetSetMethod(true);

                    [PatchPrefix]
                    private static void Prefix() { }
                }
                """;

            File.WriteAllText(Path.Combine(modDir, "Patches.cs"), modSource);
            var csprojPath = Path.Combine(modDir, "PropParityMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0" />
                  </ItemGroup>
                </Project>
                """);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "PropParityMod",
                modSource,
                [bepinBytes, il2cppRtBytes, harmonyBytes, acsBytes]);

            // Standalone Engine A check
            var patchReport = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);
            Assert.DoesNotContain(patchReport.Diagnostics, static d => d.RuleId == RuleIds.UnresolvedDynamicTarget);
            var engineA035 = patchReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil035InheritedPatchReflectedType)
                .ToArray();
            Assert.Equal(2, engineA035.Length);
            Assert.Contains(engineA035, static d => d.SourceType == "PropParityMod.BadInheritedAccessToolsPropertyPatch");
            Assert.Contains(engineA035, static d => d.SourceType == "PropParityMod.BadInheritedGetPropertyPatch");
            Assert.DoesNotContain(patchReport.Diagnostics, static d =>
                d.RuleId == RuleIds.MissingTarget &&
                d.SourceType is "PropParityMod.GoodDeclaredOverriddenPropertyPatch" or "PropParityMod.SafePropertyGetDeclaredMemberPatch");
            Assert.Contains(patchReport.Diagnostics, static d =>
                d.RuleId == RuleIds.MissingTarget &&
                d.SourceType == "PropParityMod.SafeDeclaredPropertyGetterPatch");
            Assert.Contains(patchReport.Diagnostics, static d =>
                d.RuleId == RuleIds.MissingTarget &&
                d.SourceType == "PropParityMod.SafeTypeInfoGetDeclaredPropertyPatch");

            // Built-project UnifiedEngineScanner check (runs PatchSafetyAnalyzer before Engine B)
            var unifiedReport = UnifiedEngineScanner.Scan(csprojPath, spt5Dir);
            var unified035 = unifiedReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil035InheritedPatchReflectedType)
                .ToArray();
            Assert.Equal(2, unified035.Length);
            Assert.Contains(unified035, static d => d.SourceType == "PropParityMod.BadInheritedAccessToolsPropertyPatch");
            Assert.Contains(unified035, static d => d.SourceType == "PropParityMod.BadInheritedGetPropertyPatch");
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
