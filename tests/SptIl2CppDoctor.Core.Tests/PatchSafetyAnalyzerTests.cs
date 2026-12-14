using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class PatchSafetyAnalyzerTests
{
    private const string SyntheticInteropSource = """
        using System;
        using System.Runtime.CompilerServices;

        namespace Il2CppInterop.Common.Attributes
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
            public sealed class InlinedIntoAttribute : Attribute
            {
                public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
            }

            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
            public sealed class CallerCountAttribute : Attribute
            {
                public CallerCountAttribute(int count) { }
            }

            [AttributeUsage(AttributeTargets.All)]
            public sealed class ObfuscatedNameAttribute : Attribute
            {
                public ObfuscatedNameAttribute(string obfuscatedName) { }
            }
        }

        namespace Il2CppInterop.Runtime.InteropTypes
        {
            public interface IIl2CppObjectBase { }
            public class Il2CppObjectBase : IIl2CppObjectBase
            {
                public Il2CppObjectBase(IntPtr ptr) { }
            }
        }

        namespace Il2CppSystem
        {
            public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
            {
                public Object(IntPtr ptr) : base(ptr) { }
            }

            public class Exception : Object
            {
                public Exception(IntPtr ptr) : base(ptr) { }
            }
        }

        namespace UnityEngine
        {
            public class MonoBehaviour : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
            {
                public MonoBehaviour(IntPtr ptr) : base(ptr) { }
            }
        }

        namespace Dissonance
        {
            public interface IDissonancePlayer
            {
                int Type { get; }
            }
        }

        namespace EFT
        {
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            public class PlayerOwner : Il2CppObjectBase
            {
                public PlayerOwner(IntPtr ptr) : base(ptr) { }
            }

            public class BaseLocalGame<TPlayerOwner> : Il2CppObjectBase
            {
                private static readonly IntPtr NativeMethodInfoPtr_SpawnLoot = new IntPtr(10);
                public BaseLocalGame(IntPtr ptr) : base(ptr) { }

                public void SpawnLoot()
                {
                    _ = NativeMethodInfoPtr_SpawnLoot;
                }
            }

            public class StructGenericBox<TVal> : Il2CppObjectBase where TVal : struct
            {
                private static readonly IntPtr NativeMethodInfoPtr_Compute = new IntPtr(11);
                public StructGenericBox(IntPtr ptr) : base(ptr) { }

                public void Compute(TVal v)
                {
                    _ = NativeMethodInfoPtr_Compute;
                }
            }

            public class GameWorld : UnityEngine.MonoBehaviour, Dissonance.IDissonancePlayer
            {
                private static readonly IntPtr NativeMethodInfoPtr_CleanMethod = new IntPtr(1);
                private static readonly IntPtr NativeMethodInfoPtr_HandleError = new IntPtr(2);
                private static readonly IntPtr NativeMethodInfoPtr_InlinedTarget = new IntPtr(3);
                private static readonly IntPtr NativeMethodInfoPtr_CreateGeneric = new IntPtr(4);
                private static readonly IntPtr NativeMethodInfoPtr_UnmarkedLeaf = new IntPtr(5);
                private static readonly IntPtr NativeMethodInfoPtr_SharedA = new IntPtr(6);
                private static readonly IntPtr NativeMethodInfoPtr_SharedB = new IntPtr(7);
                private static readonly IntPtr NativeMethodInfoPtr_Lambda = new IntPtr(8);
                private static readonly IntPtr NativeMethodInfoPtr_PdmLocal = new IntPtr(9);
                private static readonly IntPtr NativeInterfaceMethodInfoPtr_get_Type = new IntPtr(12);
                private static readonly IntPtr NativeFieldInfoPtr_SomeField = new IntPtr(13);

                public GameWorld(IntPtr ptr) : base(ptr) { }

                [CallerCount(2)]
                public void CleanMethod(int count)
                {
                    _ = NativeMethodInfoPtr_CleanMethod;
                }

                [CallerCount(2)]
                public void ProcessPacket(byte[] payload)
                {
                    _ = NativeMethodInfoPtr_CleanMethod;
                }

                [CallerCount(1)]
                public void HandleError(Il2CppSystem.Exception error)
                {
                    _ = NativeMethodInfoPtr_HandleError;
                }

                [OverloadResolutionPriority(-1)]
                public void RunAdapter(System.Action callback)
                {
                }

                public int SomeField
                {
                    get
                    {
                        _ = NativeFieldInfoPtr_SomeField;
                        return 42;
                    }
                }

                int Dissonance.IDissonancePlayer.Type
                {
                    get
                    {
                        _ = NativeInterfaceMethodInfoPtr_get_Type;
                        return 7;
                    }
                }

                [InlinedInto(new[] { "EFT.GameWorld.Update()" }, 1, 0, null)]
                public bool get_InRaid()
                {
                    _ = NativeMethodInfoPtr_InlinedTarget;
                    return true;
                }

                [CallerCount(0)]
                public void UnmarkedInlinedLeaf()
                {
                    _ = NativeMethodInfoPtr_UnmarkedLeaf;
                }

                public static T Create<T>(int id)
                {
                    _ = NativeMethodInfoPtr_CreateGeneric;
                    return default!;
                }

                public void SharedBodyMethodA()
                {
                    _ = NativeMethodInfoPtr_SharedA;
                }

                public void SharedBodyMethodB()
                {
                    _ = NativeMethodInfoPtr_SharedB;
                }

                [ObfuscatedName("<Awake>b__22_2")]
                public void _Awake_b__22_2()
                {
                    _ = NativeMethodInfoPtr_Lambda;
                }

                public static void Method_Internal_Static_Void_PDM_0()
                {
                    _ = NativeMethodInfoPtr_PdmLocal;
                }
            }
        }
        """;

    private const string SyntheticPatchFrameworkSource = """
        using System;
        using System.Reflection;

        namespace SPTushonka.Reflection.Patching
        {
            public abstract class ModulePatch
            {
                protected abstract MethodBase? GetTargetMethod();
            }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchPrefixAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchPostfixAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchFinalizerAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchTranspilerAttribute : Attribute { }
        }

        namespace SPTushonka.Reflection.Il2Cpp
        {
            public static class Il2CppMethods
            {
                public static MethodInfo? ByNativeName(Type type, string name) => null;
            }
        }

        namespace HarmonyLib
        {
            public enum MethodType
            {
                Normal = 0,
                Getter = 1,
                Setter = 2,
                Constructor = 3,
                StaticConstructor = 4,
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
            public sealed class HarmonyPatch : Attribute
            {
                public HarmonyPatch(Type declaringType) { }
                public HarmonyPatch(string methodName) { }
                public HarmonyPatch(Type declaringType, string methodName) { }
                public HarmonyPatch(Type declaringType, string methodName, Type[] argumentTypes) { }
                public HarmonyPatch(Type declaringType, string methodName, MethodType methodType) { }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyPrefix : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyTranspiler : Attribute { }

            public static class AccessTools
            {
                public const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                public const BindingFlags allDeclared = all | BindingFlags.DeclaredOnly;

                public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                public static MethodInfo? Method(string typeColonMethodName, Type[]? parameters = null, Type[]? generics = null) => null;
                public static MethodInfo? PropertyGetter(Type type, string name) => null;
                public static System.Collections.Generic.List<MethodInfo> GetDeclaredMethods(Type type) => new();
            }
        }
        """;

    [Fact]
    public void Analyze_DetectsAllPatchTraps_PreservesZeroFpsOnExplicitInterface_AndHandlesPdataAndSharedRva()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_test_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", SyntheticInteropSource);
            var interopPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(interopPath, interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            // Inspect metadata tokens of UnmarkedInlinedLeaf, SharedBodyMethodA, SharedBodyMethodB, CleanMethod
            int cleanToken, leafToken, sharedAToken, sharedBToken, explicitGetterToken, lambdaToken;
            using (var idx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(interopPath))
            {
                var gw = idx.FindType("EFT.GameWorld")!;
                cleanToken = gw.FindMethods("CleanMethod").Single().MetadataToken;
                leafToken = gw.FindMethods("UnmarkedInlinedLeaf").Single().MetadataToken;
                sharedAToken = gw.FindMethods("SharedBodyMethodA").Single().MetadataToken;
                sharedBToken = gw.FindMethods("SharedBodyMethodB").Single().MetadataToken;
                explicitGetterToken = gw.FindProperty("Dissonance.IDissonancePlayer.Type")!.Getter!.MetadataToken;
                lambdaToken = gw.FindMethods("_Awake_b__22_2").Single().MetadataToken;
            }

            // Write synthetic MethodAddressToToken.db:
            // - CleanMethod at 0x1000 (has .pdata entry)
            // - UnmarkedInlinedLeaf at 0x1050 (CallerCount=0 and NO .pdata entry -> SPTIL008 via PdataIndex!)
            // - SharedBodyMethodA & SharedBodyMethodB both at 0x2000 (-> SHARED_NATIVE_BODY!)
            var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                ["Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"],
                [
                    (0x1000L, cleanToken, 0),
                    (0x1020L, explicitGetterToken, 0),
                    (0x1030L, lambdaToken, 0),
                    (0x1050L, leafToken, 0),
                    (0x2000L, sharedAToken, 0),
                    (0x2000L, sharedBToken, 0),
                ]);
            File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);

            // Write synthetic GameAssembly.dll with .pdata covering 0x1000..0x1040 and 0x2000..0x2040 (omitting 0x1050!)
            var gameAsmBytes = MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                [
                    (0x1000u, 0x1040u, 0x3000u),
                    (0x2000u, 0x2040u, 0x3020u),
                ]);
            File.WriteAllBytes(Path.Combine(tempRoot, "GameAssembly.dll"), gameAsmBytes);

            const string modSource = """
                using System;
                using System.Linq;
                using System.Reflection;
                using Dissonance;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Il2Cpp;
                using SPTushonka.Reflection.Patching;

                namespace SampleMod;

                // 0. Clean valid patch + valid explicit interface getter + valid struct generic + valid lambda ByNativeName -> 0 warnings/errors!
                public sealed class ValidCleanPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod), [typeof(int)]);

                    [PatchPrefix]
                    public static bool Prefix(GameWorld __instance, int count) => true;
                }

                public sealed class ValidExplicitInterfaceGetterPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.PropertyGetter(typeof(GameWorld), "Dissonance.IDissonancePlayer.Type");

                    [PatchPostfix]
                    public static void Postfix(ref int __result) { }
                }

                public sealed class ValidStructGenericPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(StructGenericBox<int>), nameof(StructGenericBox<int>.Compute));

                    [PatchPrefix]
                    public static void Prefix(int v) { }
                }

                public sealed class ValidByNativeNameLambdaPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        Il2CppMethods.ByNativeName(typeof(GameWorld), "<Awake>b__22_2");

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 1. SPTIL004: removed [PatchTranspiler]
                public sealed class BadTranspilerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                    [PatchTranspiler]
                    public static void Transpiler() { }
                }

                // 2. SPTIL005: ___field triple-underscore parameter
                public sealed class BadTripleUnderscorePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                    [PatchPrefix]
                    public static void Prefix(int ___SomeField) { }
                }

                // 3. SPTIL006: System.Exception instead of Il2CppSystem.Exception
                public sealed class BadSignaturePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleError));

                    [PatchPrefix]
                    public static void Prefix(System.Exception error) { }
                }

                // 4A. SPTIL007: [OverloadResolutionPriority(-1)] synthetic overload
                public sealed class BadSyntheticPriorityPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunAdapter), [typeof(Action)]);

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 4B. SPTIL007: NativeFieldInfoPtr_* field accessor property getter
                public sealed class BadFieldAccessorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.SomeField));

                    [PatchPostfix]
                    public static void Postfix() { }
                }

                // 5A. SPTIL008: [InlinedInto] attribute
                public sealed class InlinedAttrPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.get_InRaid));

                    [PatchPostfix]
                    public static void Postfix(ref bool __result) { }
                }

                // 5B. SPTIL008: unmarked leaf function via PdataIndex (CallerCount=0, missing from .pdata)
                public sealed class UnmarkedLeafPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.UnmarkedInlinedLeaf));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 6A. SPTIL009: generic method MakeGenericMethod
                public sealed class GenericMethodPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.Create))!.MakeGenericMethod(typeof(PlayerOwner));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 6B. SPTIL009: method on reference-type generic class
                public sealed class GenericClassPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), nameof(BaseLocalGame<PlayerOwner>.SpawnLoot));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 7. SHARED_NATIVE_BODY: shares RVA 0x2000 with SharedBodyMethodB
                public sealed class SharedBodyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.SharedBodyMethodA));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 8. MISSING_TARGET: non-existent method name
                public sealed class MissingMethodPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), "Deleted41Method");

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 9A. UNRESOLVED_DYNAMIC_TARGET: ByNativeName on type with *_PDM_* local function
                public sealed class PdmLocalByNativeNamePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        Il2CppMethods.ByNativeName(typeof(GameWorld), "<Show>g__LocalHelper|12_0");

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 9B. UNRESOLVED_DYNAMIC_TARGET: LINQ GetNestedTypes predicate
                public sealed class DynamicLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod()
                    {
                        var nested = typeof(GameWorld).GetNestedTypes().FirstOrDefault(t => t.Name.Contains("State"));
                        return nested?.GetMethod("MoveNext");
                    }

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 10. Multi-method [HarmonyPatch(typeof(T))] class + closed value-type generic [HarmonyPatch(typeof(BaseLocalGame<int>))]
                [HarmonyPatch(typeof(GameWorld))]
                public static class MultiMethodHarmonyPatches
                {
                    [HarmonyPatch(nameof(GameWorld.CleanMethod))]
                    [HarmonyPrefix]
                    public static void CleanPrefix(int count) { }

                    [HarmonyPatch(nameof(GameWorld.get_InRaid))]
                    [HarmonyPrefix]
                    public static void InlinedMethodPrefix() { }
                }

                [HarmonyPatch(typeof(BaseLocalGame<int>), nameof(BaseLocalGame<int>.SpawnLoot))]
                public static class ValueTypeClosedHarmonyGenericPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.ProcessPacket), new[] { typeof(byte[]) })]
                public static class ArrayParamHarmonyPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix(byte[] payload) { }
                }

                [HarmonyPatch(typeof(BaseLocalGame<byte[]>), nameof(BaseLocalGame<byte[]>.SpawnLoot))]
                public static class ArrayGenericHarmonyPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleMod", modSource, [interopBytes, frameworkBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            Assert.True(report.Capabilities.InteropAssembliesLoaded);
            Assert.True(report.Capabilities.MethodAddressDbLoaded);
            Assert.True(report.Capabilities.PdataLoaded);

            // Verify clean patches (including NativeInterfaceMethodInfoPtr_* explicit interface getter!) produced 0 diagnostics
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ValidCleanPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ValidExplicitInterfaceGetterPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ValidStructGenericPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ValidByNativeNameLambdaPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ValueTypeClosedHarmonyGenericPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.ArrayParamHarmonyPatch");
            AssertRuleForPatch(report, "SampleMod.ArrayGenericHarmonyPatch", RuleIds.Sptil009GenericSharedBody, DiagnosticCertainty.ConfirmedTrap);
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.MultiMethodHarmonyPatches" && d.SourceMember == "CleanPrefix");
            Assert.Contains(
                report.Diagnostics,
                d => d.SourceType == "SampleMod.MultiMethodHarmonyPatches" &&
                     d.SourceMember == "InlinedMethodPrefix" &&
                     d.RuleId == RuleIds.Sptil008InlinedTarget);

            // Verify every trap fired with ConfirmedTrap certainty
            AssertRuleForPatch(report, "SampleMod.BadTranspilerPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.BadTripleUnderscorePatch", RuleIds.Sptil005TripleUnderscoreField, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.BadSignaturePatch", RuleIds.Sptil006PatchSignatureMismatch, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.BadSyntheticPriorityPatch", RuleIds.Sptil007SyntheticOrFieldAccessorTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.BadFieldAccessorPatch", RuleIds.Sptil007SyntheticOrFieldAccessorTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.InlinedAttrPatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.UnmarkedLeafPatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.GenericMethodPatch", RuleIds.Sptil009GenericSharedBody, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.GenericClassPatch", RuleIds.Sptil009GenericSharedBody, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMod.SharedBodyPatch", RuleIds.SharedNativeBody, DiagnosticCertainty.ConfirmedTrap);
            var sharedBodyDiag = Assert.Single(
                report.Diagnostics,
                static d => d.SourceType == "SampleMod.SharedBodyPatch" && d.RuleId == RuleIds.SharedNativeBody);
            Assert.NotNull(sharedBodyDiag.RecommendedFix);
            Assert.Contains("1.6.16+", sharedBodyDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("SharedBodyGuard", sharedBodyDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("primitives", sharedBodyDiag.RecommendedFix, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("byref", sharedBodyDiag.RecommendedFix, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(">8B", sharedBodyDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.True(RuleCatalog.TryGet(RuleIds.SharedNativeBody, out var sharedBodyCatalogRule));
            Assert.Contains("1.6.16+", sharedBodyCatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.Contains("SharedBodyGuard", sharedBodyCatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            AssertRuleForPatch(report, "SampleMod.MissingMethodPatch", RuleIds.MissingTarget, DiagnosticCertainty.ConfirmedTrap);

            // Verify PDM local function ByNativeName & LINQ dynamic targets emitted ManualCheck Info (NOT MISSING_TARGET!)
            AssertRuleForPatch(report, "SampleMod.PdmLocalByNativeNamePatch", RuleIds.UnresolvedDynamicTarget, DiagnosticCertainty.ManualCheck);
            AssertRuleForPatch(report, "SampleMod.DynamicLinqPatch", RuleIds.UnresolvedDynamicTarget, DiagnosticCertainty.ManualCheck);
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMod.PdmLocalByNativeNamePatch" && d.RuleId == RuleIds.MissingTarget);

            // Also verify CI degraded mode without --spt5-dir still catches SPTIL004 without false MISSING_TARGET spam
            var ciReport = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: null);
            Assert.False(ciReport.Capabilities.InteropAssembliesLoaded);
            AssertRuleForPatch(ciReport, "SampleMod.BadTranspilerPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
            Assert.DoesNotContain(ciReport.Diagnostics, d => d.RuleId == RuleIds.MissingTarget);
            Assert.Contains(ciReport.Diagnostics, d => d.RuleId == RuleIds.CiDegradedMode && d.Certainty == DiagnosticCertainty.ManualCheck);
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
    public void Analyze_StaticGetMethodsLinqPredicates_AndGetNestedTypesLoops_ResolvesTargetsAndBoundsCycles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_linq_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            const string interopSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr ptr) { }
                    }
                }

                namespace Il2CppSystem
                {
                    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                    public class Exception : Object
                    {
                        public Exception(IntPtr ptr) : base(ptr) { }
                    }
                }

                namespace EFT
                {
                    public class TlsContext : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_VerifyStatic = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_VerifyInstance = new IntPtr(2);
                        public TlsContext(IntPtr ptr) : base(ptr) { }

                        [InlinedInto(new[] { "EFT.TlsContext.NativeThunk()" }, 1, 0, null)]
                        public static int VerifyCallback(IntPtr userData, IntPtr chain)
                        {
                            _ = NativeMethodInfoPtr_VerifyStatic;
                            return 0;
                        }

                        public int VerifyCallback(IntPtr chain)
                        {
                            _ = NativeMethodInfoPtr_VerifyInstance;
                            return 0;
                        }
                    }

                    public class TarkovAppBase : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_BaseInit = new IntPtr(9);
                        private static readonly IntPtr NativeMethodInfoPtr_BasePriv = new IntPtr(24);
                        private static readonly IntPtr NativeMethodInfoPtr_BaseStat = new IntPtr(25);
                        public TarkovAppBase(IntPtr ptr) : base(ptr) { }
                        public virtual void VirtualInit(string mode) { _ = NativeMethodInfoPtr_BaseInit; }
                        private void BasePrivateHook(int code) { _ = NativeMethodInfoPtr_BasePriv; }
                        public static void BaseStaticHook(int code) { _ = NativeMethodInfoPtr_BaseStat; }
                    }

                    public class GenericScreenBase<TController> : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_BindGeneric = new IntPtr(26);
                        private static readonly IntPtr NativeMethodInfoPtr_BindStr = new IntPtr(27);
                        public GenericScreenBase(IntPtr ptr) : base(ptr) { }
                        public void BindController(TController ctrl) { _ = NativeMethodInfoPtr_BindGeneric; }
                        public void BindController(string fallbackName) { _ = NativeMethodInfoPtr_BindStr; }
                    }

                    public sealed class ConcreteIntScreen : GenericScreenBase<int>
                    {
                        public ConcreteIntScreen(IntPtr ptr) : base(ptr) { }
                    }

                    public class TarkovApp : TarkovAppBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_OverrideInit = new IntPtr(16);
                        public override void VirtualInit(string mode) { _ = NativeMethodInfoPtr_OverrideInit; }
                        private static readonly IntPtr NativeMethodInfoPtr_Throw3 = new IntPtr(10);
                        private static readonly IntPtr NativeMethodInfoPtr_Throw1 = new IntPtr(11);
                        private static readonly IntPtr NativeMethodInfoPtr_ShowCtrl = new IntPtr(12);
                        private static readonly IntPtr NativeMethodInfoPtr_ShowSession = new IntPtr(13);
                        private static readonly IntPtr NativeMethodInfoPtr_End6 = new IntPtr(14);
                        private static readonly IntPtr NativeMethodInfoPtr_End2 = new IntPtr(15);

                        public TarkovApp(IntPtr ptr) : base(ptr) { }

                        [InlinedInto(new[] { "EFT.TarkovApp.QuickThrow()" }, 1, 0, null)]
                        public void ThrowItem(int itemId)
                        {
                            _ = NativeMethodInfoPtr_Throw1;
                        }

                        public void ThrowItem(int itemId, float force, bool sync)
                        {
                            _ = NativeMethodInfoPtr_Throw3;
                        }

                        public void Show(int controllerId)
                        {
                            _ = NativeMethodInfoPtr_ShowCtrl;
                        }

                        public void Show(string session, int raidMode)
                        {
                            _ = NativeMethodInfoPtr_ShowSession;
                        }

                        public void OnGameEnd(int statusCode, bool exited, int extra)
                        {
                            _ = NativeMethodInfoPtr_End6;
                        }

                        public void OnGameEnd(string profileId, Il2CppSystem.Exception? error)
                        {
                            _ = NativeMethodInfoPtr_End2;
                        }

                        public sealed class __c : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Other = new IntPtr(20);
                            public __c(IntPtr ptr) : base(ptr) { }
                            internal void _Other_b__0() { _ = NativeMethodInfoPtr_Other; }
                        }

                        public sealed class __c__DisplayClass250_0 : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Load0 = new IntPtr(21);
                            private static readonly IntPtr NativeMethodInfoPtr_InlinedLoad = new IntPtr(22);
                            public __c__DisplayClass250_0(IntPtr ptr) : base(ptr) { }
                            internal void _LoadMapAndData_b__0(float totalProgress) { _ = NativeMethodInfoPtr_Load0; }

                            [InlinedInto(new[] { "EFT.TarkovApp.LoadMap()" }, 1, 0, null)]
                            internal void _LoadMapAndData_b__Inlined(float pr) { _ = NativeMethodInfoPtr_InlinedLoad; }
                        }

                        public sealed class _Explosion_d__7 : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_MoveNext = new IntPtr(23);
                            public _Explosion_d__7(IntPtr ptr) : base(ptr) { }
                            public bool MoveNext() { _ = NativeMethodInfoPtr_MoveNext; return false; }
                        }
                    }
                }
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            const string modSource = """
                using System;
                using System.Linq;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleLinqMod;

                public static class SharedNestedLookup
                {
                    public static MethodInfo? FindLambda(string name)
                    {
                        foreach (var nested in typeof(TarkovApp).GetNestedTypes())
                        {
                            var method = nested.GetMethod(name, AccessTools.allDeclared);
                            if (method != null)
                            {
                                return method;
                            }
                        }
                        return null;
                    }
                }

                // 1. AccessTools.GetDeclaredMethods + !m.IsStatic -> resolves clean instance VerifyCallback (skipping inlined static overload!)
                public sealed class CleanInstanceVerifyLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.GetDeclaredMethods(typeof(TlsContext))
                            .First(m => m.Name == nameof(TlsContext.VerifyCallback) && !m.IsStatic);

                    [PatchPrefix]
                    public static bool Prefix(ref int __result) => true;
                }

                // 2. GetMethods() + GetParameters().Length == 3 -> clean overload; Length == 1 -> catches SPTIL008!
                public sealed class CleanThrow3LinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods()
                            .First(x => x.Name == nameof(TarkovApp.ThrowItem) && x.GetParameters().Length == 3);

                    [PatchPostfix]
                    public static void Postfix(int itemId, float force, bool sync) { }
                }

                public sealed class InlinedThrow1LinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods()
                            .First(x => x.Name == nameof(TarkovApp.ThrowItem) && x.GetParameters().Length == 1);

                    [PatchPrefix]
                    public static void Prefix(int itemId) { }
                }

                // 3. GetMethods(BindingFlags) + GetParameters()[0].Name == "session"
                public sealed class CleanParamNameLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                            .First(x => x.Name == nameof(TarkovApp.Show) && x.GetParameters()[0].Name == "session");

                    [PatchPrefix]
                    public static void Prefix(string session, int raidMode) { }
                }

                // 4. GetMethods().Single(...) + ParameterType == typeof(string) -> catches SPTIL006 on bad System.Exception handler!
                public sealed class BadSigOnSingleParamTypeLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods()
                            .Single(m => m.Name == nameof(TarkovApp.OnGameEnd) && m.GetParameters()[0].ParameterType == typeof(string));

                    [PatchPrefix]
                    public static void Prefix(string profileId, System.Exception error) { }
                }

                // 5. Capturing closure <>c__DisplayClass predicate
                public sealed class CleanCapturingClosureLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod()
                    {
                        var wanted = nameof(TarkovApp.OnGameEnd);
                        var count = 3;
                        return typeof(TarkovApp).GetMethods()
                            .FirstOrDefault(m => m.Name == wanted && m.GetParameters().Length == count);
                    }

                    [PatchPrefix]
                    public static void Prefix(int statusCode) { }
                }

                // 5B. Overridden virtual method deduplication in GetMethods().Single(...)
                public sealed class CleanOverriddenVirtualSingleLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods()
                            .Single(m => m.Name == nameof(TarkovApp.VirtualInit));

                    [PatchPrefix]
                    public static void Prefix(string mode) { }
                }

                // 5C. AccessTools.Method on inherited private and static base methods (Harmony FindIncludingBaseTypes parity)
                public sealed class CleanAccessToolsInheritedPrivatePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(TarkovApp), "BasePrivateHook");

                    [PatchPrefix]
                    public static void Prefix(int code) { }
                }

                public sealed class CleanAccessToolsInheritedStaticPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method("EFT.TarkovApp:BaseStaticHook");

                    [PatchPrefix]
                    public static void Prefix(int code) { }
                }

                // 5D. GetMethods() LINQ ParameterType substitution on closed generic base class (ConcreteIntScreen : GenericScreenBase<int>)
                public sealed class CleanClosedGenericBaseParamTypeLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(ConcreteIntScreen).GetMethods()
                            .Single(m => m.Name == "BindController" && m.GetParameters()[0].ParameterType == typeof(int));

                    [PatchPrefix]
                    public static void Prefix(int ctrl) { }
                }

                // 6. GetNestedTypes().FirstOrDefault(t => t.Name.StartsWith(...)) -> AccessTools.Method(coroutine, "MoveNext")
                public sealed class CleanNestedStateMachineLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod()
                    {
                        var coroutine = typeof(TarkovApp).GetNestedTypes()
                            .FirstOrDefault(t => t.Name.StartsWith("_Explosion_d__", StringComparison.Ordinal));
                        return coroutine == null ? null : AccessTools.Method(coroutine, "MoveNext");
                    }

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 7. Cross-type helper GetNestedTypes() foreach loop (skips __c on iter 0, hits __c__DisplayClass250_0 on iter 1!)
                public sealed class CleanNestedForeachLoopPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        SharedNestedLookup.FindLambda("_LoadMapAndData_b__0");

                    [PatchPrefix]
                    public static void Prefix(float totalProgress) { }
                }

                public sealed class InlinedNestedForeachLoopPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        SharedNestedLookup.FindLambda("_LoadMapAndData_b__Inlined");

                    [PatchPrefix]
                    public static void Prefix(float pr) { }
                }

                // 8. Soundness & bounds: ambiguous Single(), recursive helper, and infinite loop degrade cleanly to UNRESOLVED_DYNAMIC_TARGET
                public sealed class AmbiguousSingleLinqPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(TarkovApp).GetMethods().Single(m => m.Name == nameof(TarkovApp.Show));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                public sealed class RecursiveHelperPatch : ModulePatch
                {
                    private static MethodBase? Spin() => Spin();
                    protected override MethodBase? GetTargetMethod() => Spin();

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                public sealed class BoundedInfiniteLoopPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod()
                    {
                        var i = 0;
                        while (i >= 0)
                        {
                            i++;
                        }
                        return null;
                    }

                    [PatchPrefix]
                    public static void Prefix() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleLinqMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            Assert.NotNull(report.PatchResolution);
            Assert.Equal(16, report.PatchResolution.TotalPatches);
            Assert.Equal(13, report.PatchResolution.ResolvedPatches);
            Assert.Equal(3, report.PatchResolution.UnresolvedDynamicPatches);
            Assert.Equal(0, report.PatchResolution.MissingTargetPatches);

            // Clean resolved patches emit 0 warnings/errors
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanInstanceVerifyLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanThrow3LinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanParamNameLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanCapturingClosureLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanOverriddenVirtualSingleLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanAccessToolsInheritedPrivatePatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanAccessToolsInheritedStaticPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanClosedGenericBaseParamTypeLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanNestedStateMachineLinqPatch");
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanNestedForeachLoopPatch");

            // Traps on LINQ / nested-loop resolved targets fire accurately
            AssertRuleForPatch(report, "SampleLinqMod.InlinedThrow1LinqPatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleLinqMod.BadSigOnSingleParamTypeLinqPatch", RuleIds.Sptil006PatchSignatureMismatch, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleLinqMod.InlinedNestedForeachLoopPatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);

            // Ambiguous Single, recursion, and unbounded loops degrade safely to ManualCheck UNRESOLVED_DYNAMIC_TARGET
            AssertRuleForPatch(report, "SampleLinqMod.AmbiguousSingleLinqPatch", RuleIds.UnresolvedDynamicTarget, DiagnosticCertainty.ManualCheck);
            AssertRuleForPatch(report, "SampleLinqMod.RecursiveHelperPatch", RuleIds.UnresolvedDynamicTarget, DiagnosticCertainty.ManualCheck);
            AssertRuleForPatch(report, "SampleLinqMod.BoundedInfiniteLoopPatch", RuleIds.UnresolvedDynamicTarget, DiagnosticCertainty.ManualCheck);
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
    public void Analyze_Sptil008ForwardsToAndDirectCallsParity_FlagsGlobalEngineAndBclTargets_WhilePreservingEftHints()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_fwd_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            const string interopSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr ptr) { }
                    }
                }

                namespace EFT.Vehicle
                {
                    public class BTRSide : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Remove = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_ClearSys = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_ClearIl2Cpp = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_ForwardEft = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr_DirectReached = new IntPtr(5);
                        private static readonly IntPtr NativeMethodInfoPtr_MixedCallers = new IntPtr(6);

                        public BTRSide(IntPtr ptr) : base(ptr) { }

                        [InlinedInto(new string[0], 0, 0, "UnityEngine.Transform.set_parent(Transform)")]
                        public void RemovePassenger() { _ = NativeMethodInfoPtr_Remove; }

                        [InlinedInto(new string[0], 0, 0, "System.Array.Clear(Array, Int32, Int32)")]
                        public void ResetManagedBuffer() { _ = NativeMethodInfoPtr_ClearSys; }

                        [InlinedInto(new string[0], 0, 0, "Il2CppSystem.Collections.Generic.Dictionary`2.Clear()")]
                        public void ClearPassengerMap() { _ = NativeMethodInfoPtr_ClearIl2Cpp; }

                        [InlinedInto(new string[0], 0, 0, "EFT.GameWorld.UnregisterGrenade(Throwable)")]
                        public void GrenadeDestroyStub() { _ = NativeMethodInfoPtr_ForwardEft; }

                        [InlinedInto(new string[0], 0, 3, null)]
                        public void DirectReachedStub() { _ = NativeMethodInfoPtr_DirectReached; }

                        [InlinedInto(new[] { "UnityEngine.UI.Button.Press()", "EFT.Vehicle.BTRView.Interact()" }, 2, 0, null)]
                        public void MixedInlinedCallers() { _ = NativeMethodInfoPtr_MixedCallers; }
                    }
                }
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            const string modSource = """
                using System.Reflection;
                using EFT.Vehicle;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleForwardsMod;

                public sealed class UnityEngineForwardsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.RemovePassenger));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class SystemForwardsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.ResetManagedBuffer));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class Il2CppSystemForwardsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.ClearPassengerMap));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class LegitimateEftForwardsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.GrenadeDestroyStub));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class DirectReachedCleanPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.DirectReachedStub));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class MixedCallersPreferencePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.MixedInlinedCallers));
                    [PatchPrefix] public static void Prefix() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleForwardsMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            // 1. DirectCalls > 0 with Count == 0 produces 0 SPTIL008 false positives (Engine A/B parity)
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleForwardsMod.DirectReachedCleanPatch");

            // 2. Global UnityEngine.*, System.*, and Il2CppSystem.* ForwardsTo warn AGAINST hooking the global target
            foreach (var (patchName, globalTarget) in new[]
            {
                ("SampleForwardsMod.UnityEngineForwardsPatch", "UnityEngine.Transform.set_parent(Transform)"),
                ("SampleForwardsMod.SystemForwardsPatch", "System.Array.Clear(Array, Int32, Int32)"),
                ("SampleForwardsMod.Il2CppSystemForwardsPatch", "Il2CppSystem.Collections.Generic.Dictionary`2.Clear()"),
            })
            {
                var diag = Assert.Single(report.Diagnostics, d => d.SourceType == patchName && d.RuleId == RuleIds.Sptil008InlinedTarget);
                Assert.Contains("global engine/BCL", diag.Message, StringComparison.Ordinal);
                Assert.NotNull(diag.RecommendedFix);
                Assert.Contains($"Do not patch global engine/BCL method '{globalTarget}'", diag.RecommendedFix, StringComparison.Ordinal);
                Assert.DoesNotContain($"Patch '{globalTarget}' instead", diag.RecommendedFix, StringComparison.Ordinal);
            }

            // 3. Legitimate EFT.* ForwardsTo hint is preserved intact
            var eftDiag = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleForwardsMod.LegitimateEftForwardsPatch" && d.RuleId == RuleIds.Sptil008InlinedTarget);
            Assert.Contains("EFT.GameWorld.UnregisterGrenade(Throwable)", eftDiag.Message, StringComparison.Ordinal);
            Assert.Equal("Patch 'EFT.GameWorld.UnregisterGrenade(Throwable)' instead unless reached via delegate/reflection.", eftDiag.RecommendedFix);

            // 4. Mixed callers prefer EFT.* caller over UnityEngine.* caller in recommendation
            var mixedDiag = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleForwardsMod.MixedCallersPreferencePatch" && d.RuleId == RuleIds.Sptil008InlinedTarget);
            Assert.NotNull(mixedDiag.RecommendedFix);
            Assert.Contains("EFT.Vehicle.BTRView.Interact()", mixedDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("UnityEngine.UI.Button.Press()", mixedDiag.RecommendedFix, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void AssertRuleForPatch(
        DoctorReport report,
        string sourceType,
        string expectedRuleId,
        DiagnosticCertainty expectedCertainty)
    {
        Assert.Contains(
            report.Diagnostics,
            d => d.SourceType == sourceType &&
                 d.RuleId == expectedRuleId &&
                 d.Certainty == expectedCertainty);
    }
}
