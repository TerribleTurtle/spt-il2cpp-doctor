using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers;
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

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchILManipulatorAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchReverseAttribute : Attribute { }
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
                public HarmonyPatch() { }
                public HarmonyPatch(Type declaringType) { }
                public HarmonyPatch(string methodName) { }
                public HarmonyPatch(string methodName, MethodType methodType) { }
                public HarmonyPatch(Type declaringType, string methodName) { }
                public HarmonyPatch(Type declaringType, string methodName, Type[] argumentTypes) { }
                public HarmonyPatch(Type declaringType, string methodName, MethodType methodType) { }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyPrefix : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyPostfix : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyFinalizer : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyTranspiler : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyILManipulator : Attribute { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class HarmonyReversePatch : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyTargetMethod : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class HarmonyTargetMethods : Attribute { }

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
            var genericClassDiag = Assert.Single(
                report.Diagnostics,
                static d => d.SourceType == "SampleMod.GenericClassPatch" && d.RuleId == RuleIds.Sptil009GenericSharedBody);
            Assert.Contains("Il2CppDetourMethodPatcher", genericClassDiag.Message, StringComparison.Ordinal);
            Assert.Contains("Il2CppObjectPool.Get<T>", genericClassDiag.Message, StringComparison.Ordinal);
            Assert.Contains("Original.DeclaringType", genericClassDiag.Message, StringComparison.Ordinal);
            Assert.Contains("before handlers run", genericClassDiag.Message, StringComparison.Ordinal);
            Assert.NotNull(genericClassDiag.RecommendedFix);
            Assert.Contains("non-generic subclass/caller", genericClassDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("MonoBehaviour", genericClassDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("no sibling instantiation reaches", genericClassDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("__instance", genericClassDiag.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("__instance", genericClassDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("TryCast", genericClassDiag.RecommendedFix, StringComparison.Ordinal);

            Assert.True(RuleCatalog.TryGet(RuleIds.Sptil009GenericSharedBody, out var sptil009CatalogRule));
            Assert.Contains("non-generic subclass/caller", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.Contains("MonoBehaviour", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.Contains("Il2CppObjectPool.Get<T>", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.Contains("before handlers run", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.Contains("no sibling reaches", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("__instance", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("TryCast", sptil009CatalogRule.DefaultRecommendedFix, StringComparison.Ordinal);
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
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleLinqMod.CleanClosedGenericBaseParamTypeLinqPatch" && d.RuleId != RuleIds.Sptil035InheritedPatchReflectedType);
            AssertRuleForPatch(report, "SampleLinqMod.CleanClosedGenericBaseParamTypeLinqPatch", RuleIds.Sptil035InheritedPatchReflectedType, DiagnosticCertainty.ConfirmedTrap);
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

    [Fact]
    public void Analyze_HarmonyMixedScopes_PluralTargetMethods_AndILManipulator_MatchEngineBParity()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_mixed_scope_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", SyntheticInteropSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            const string modSource = """
                using System;
                using System.Collections.Generic;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleMixedScopeMod;

                // (a) Mixed class-level + method-level [HarmonyPatch] must retain class-scoped handlers AND let method-level attrs override class defaults
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
                public static class MixedScopeWithBothTrapsPatch
                {
                    // Class-scoped Prefix targeting GameWorld.HandleError -> SPTIL006
                    [HarmonyPrefix]
                    public static void Prefix(System.Exception error) { }

                    // Class-scoped convention Finalizer targeting GameWorld.HandleError -> SPTIL005
                    public static void Finalizer(int ___SomeField) { }

                    // Method-scoped override targeting GameWorld.get_InRaid -> SPTIL008
                    [HarmonyPatch(nameof(GameWorld.get_InRaid))]
                    [HarmonyPostfix]
                    public static void InRaidPostfix(ref bool __result) { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
                public static class CleanMixedScopePatch
                {
                    [HarmonyPrefix]
                    public static void Prefix(Il2CppSystem.Exception error) { }

                    [HarmonyPatch(nameof(GameWorld.CleanMethod))]
                    [HarmonyPostfix]
                    public static void CleanPostfix(int count) { }
                }

                // (b1) [HarmonyTargetMethods]-only class (no class [HarmonyPatch]) must not be skipped
                public static class PluralAttrOnlyPatch
                {
                    [HarmonyTargetMethods]
                    public static IEnumerable<MethodBase> FindTargets() => Array.Empty<MethodBase>();

                    [HarmonyTranspiler]
                    public static void BadTranspiler() { }

                    [HarmonyPrefix]
                    public static void Prefix(int ___SomeField) { }
                }

                // (b2) Partial/conflicting class [HarmonyPatch] + convention TargetMethods() must emit UNRESOLVED_DYNAMIC_TARGET (not MISSING_TARGET) + SPTIL004/SPTIL005
                [HarmonyPatch(typeof(GameWorld), "NonExistentMethodName")]
                public static class PartialClassAttrWithTargetMethodsPatch
                {
                    public static IEnumerable<MethodBase> TargetMethods() => Array.Empty<MethodBase>();

                    [HarmonyILManipulator]
                    public static void BadManipulator() { }

                    public static void Prefix(int ___SomeField) { }
                }

                // (c1) Explicit [HarmonyILManipulator] attribute on resolved IL2CPP target -> SPTIL004
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class ExplicitHarmonyILManipulatorPatch
                {
                    [HarmonyILManipulator]
                    public static void RewriteIl() { }
                }

                // (c2) Convention ILManipulator method name on [HarmonyPatch] class -> SPTIL004
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class ConventionILManipulatorPatch
                {
                    public static void ILManipulator() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleMixedScopeMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            // (a) Mixed class + method [HarmonyPatch] scopes
            var mixedPrefixDiag = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.MixedScopeWithBothTrapsPatch" && d.RuleId == RuleIds.Sptil006PatchSignatureMismatch);
            Assert.Equal("Prefix", mixedPrefixDiag.SourceMember);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, mixedPrefixDiag.Certainty);

            var mixedFinalizerDiag = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.MixedScopeWithBothTrapsPatch" && d.RuleId == RuleIds.Sptil005TripleUnderscoreField);
            Assert.Equal("Finalizer", mixedFinalizerDiag.SourceMember);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, mixedFinalizerDiag.Certainty);

            var mixedInlinedDiag = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.MixedScopeWithBothTrapsPatch" && d.RuleId == RuleIds.Sptil008InlinedTarget);
            Assert.Equal("InRaidPostfix", mixedInlinedDiag.SourceMember);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, mixedInlinedDiag.Certainty);

            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMixedScopeMod.MixedScopeWithBothTrapsPatch" && d.RuleId == RuleIds.MissingTarget);
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "SampleMixedScopeMod.CleanMixedScopePatch");

            // (b) [HarmonyTargetMethods] / TargetMethods()
            var pluralAttrDynamic = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.PluralAttrOnlyPatch" && d.RuleId == RuleIds.UnresolvedDynamicTarget);
            Assert.Equal("FindTargets", pluralAttrDynamic.SourceMember);
            AssertRuleForPatch(report, "SampleMixedScopeMod.PluralAttrOnlyPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMixedScopeMod.PluralAttrOnlyPatch", RuleIds.Sptil005TripleUnderscoreField, DiagnosticCertainty.ConfirmedTrap);

            var conventionPluralDynamic = Assert.Single(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.PartialClassAttrWithTargetMethodsPatch" && d.RuleId == RuleIds.UnresolvedDynamicTarget);
            Assert.Equal("TargetMethods", conventionPluralDynamic.SourceMember);
            AssertRuleForPatch(report, "SampleMixedScopeMod.PartialClassAttrWithTargetMethodsPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMixedScopeMod.PartialClassAttrWithTargetMethodsPatch", RuleIds.Sptil005TripleUnderscoreField, DiagnosticCertainty.ConfirmedTrap);
            Assert.DoesNotContain(
                report.Diagnostics,
                d => d.SourceType == "SampleMixedScopeMod.PartialClassAttrWithTargetMethodsPatch" && d.RuleId == RuleIds.MissingTarget);

            // (c) [HarmonyILManipulator] and convention ILManipulator -> SPTIL004
            AssertRuleForPatch(report, "SampleMixedScopeMod.ExplicitHarmonyILManipulatorPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleMixedScopeMod.ConventionILManipulatorPatch", RuleIds.Sptil004RemovedPatchKind, DiagnosticCertainty.ConfirmedTrap);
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
    public async Task Analyze_EngineAAndEngineB_DifferentialParityMatrix_MatchesAcrossSptil004ThroughSptil009()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_parity_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", SyntheticInteropSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            const string bepInExStubSource = """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """;
            var bepInExBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Unity.IL2CPP", bepInExStubSource);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepInExBytes);

            const string modSource = """
                using System;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace ParityMatrixMod;

                // Clean controls (must emit 0 diagnostics in both engines)
                public sealed class CleanModulePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod), [typeof(int)]);

                    [PatchPrefix]
                    public static bool Prefix(GameWorld __instance, int count) => true;
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
                public static class CleanMixedScopePatch
                {
                    [HarmonyPrefix]
                    public static void Prefix(Il2CppSystem.Exception error) { }

                    [HarmonyPatch(nameof(GameWorld.CleanMethod))]
                    [HarmonyPostfix]
                    public static void CleanPostfix(int count) { }
                }

                [HarmonyPatch(typeof(BaseLocalGame<int>), nameof(BaseLocalGame<int>.SpawnLoot))]
                public static class CleanValueTypeGenericPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                public sealed class CleanModuleReversePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod), [typeof(int)]);

                    [PatchReverse]
                    public static void Reverse(GameWorld instance, int count) { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class CleanMethodHarmonyReversePatch
                {
                    [HarmonyReversePatch]
                    public static void Reverse(GameWorld instance, int count) { }
                }

                [HarmonyReversePatch]
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class CleanClassHarmonyReversePatch
                {
                    public static void Stub(GameWorld instance, int count) { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class CleanConventionReversePatch
                {
                    public static void ReversePatch() { }
                }

                // SPTIL004: removed SPT [PatchTranspiler], [HarmonyTranspiler], [HarmonyILManipulator], and convention ILManipulator
                public sealed class Sptil004ModuleTranspilerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                    [PatchTranspiler]
                    public static void Transpiler() { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class Sptil004HarmonyILManipulatorAttrPatch
                {
                    [HarmonyILManipulator]
                    public static void ModifyIl() { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class Sptil004ConventionILManipulatorPatch
                {
                    public static void ILManipulator() { }
                }

                // SPTIL005: ___field triple-underscore injection
                public sealed class Sptil005TripleUnderscorePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                    [PatchPrefix]
                    public static void Prefix(int ___SomeField) { }
                }

                // SPTIL006: managed System.Exception instead of Il2CppSystem.Exception
                public sealed class Sptil006SignatureMismatchPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleError));

                    [PatchPrefix]
                    public static void Prefix(System.Exception error) { }
                }

                // Mixed class/method [HarmonyPatch]: class-scoped Prefix -> SPTIL006, method-scoped override -> SPTIL008
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
                public static class MixedScopeSptil006AndSptil008Patch
                {
                    [HarmonyPrefix]
                    public static void Prefix(System.Exception error) { }

                    [HarmonyPatch(nameof(GameWorld.get_InRaid))]
                    [HarmonyPostfix]
                    public static void InRaidPostfix(ref bool __result) { }
                }

                // SPTIL007: synthetic overload [OverloadResolutionPriority(-1)] and NativeFieldInfoPtr_* field accessor
                public sealed class Sptil007SyntheticOverloadPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunAdapter), [typeof(Action)]);

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                public sealed class Sptil007FieldAccessorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.SomeField));

                    [PatchPostfix]
                    public static void Postfix() { }
                }

                // SPTIL008: [InlinedInto] target
                public sealed class Sptil008InlinedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.get_InRaid));

                    [PatchPostfix]
                    public static void Postfix(ref bool __result) { }
                }

                // SPTIL009: generic method & reference-type generic class
                public sealed class Sptil009GenericMethodPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(GameWorld).GetMethod(nameof(GameWorld.Create))!.MakeGenericMethod(typeof(PlayerOwner));

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                public sealed class Sptil009GenericClassPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), nameof(BaseLocalGame<PlayerOwner>.SpawnLoot));

                    [PatchPrefix]
                    public static void Prefix() { }
                }
                """;

            // Engine A: compiled DLL analysis
            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "ParityMatrixMod", modSource, [interopBytes, frameworkBytes, bepInExBytes]);
            var engineAReport = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            var targetRuleSet = new HashSet<string>(StringComparer.Ordinal)
            {
                RuleIds.Sptil004RemovedPatchKind,
                RuleIds.Sptil005TripleUnderscoreField,
                RuleIds.Sptil006PatchSignatureMismatch,
                RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
                RuleIds.Sptil008InlinedTarget,
                RuleIds.Sptil009GenericSharedBody,
            };

            Assert.DoesNotContain(engineAReport.Diagnostics, d => !targetRuleSet.Contains(d.RuleId));

            var engineAByType = engineAReport.Diagnostics
                .Where(d => targetRuleSet.Contains(d.RuleId))
                .GroupBy(static d => d.SourceType!.Split('.').Last(), StringComparer.Ordinal)
                .ToDictionary(
                    static g => g.Key,
                    static g => g.Select(static d => d.RuleId).OrderBy(static id => id, StringComparer.Ordinal).ToArray(),
                    StringComparer.Ordinal);

            // Engine B: Roslyn C# source analysis using the exact same synthetic assemblies
            var syntaxTree = CSharpSyntaxTree.ParseText(modSource, new CSharpParseOptions(LanguageVersion.Preview));
            var bclRefs = ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(static p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "System.Linq.dll" or "System.Reflection.dll" or "netstandard.dll")
                .Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToList();
            bclRefs.Add(MetadataReference.CreateFromImage(interopBytes));
            bclRefs.Add(MetadataReference.CreateFromImage(frameworkBytes));
            bclRefs.Add(MetadataReference.CreateFromImage(bepInExBytes));

            var compilation = CSharpCompilation.Create(
                assemblyName: "ParityMatrixMod",
                syntaxTrees: [syntaxTree],
                references: bclRefs,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var compilerErrors = compilation.GetDiagnostics().Where(static d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
            Assert.Empty(compilerErrors);

            var engineBDiagnostics = await compilation
                .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new HarmonyPatchSafetyAnalyzer()))
                .GetAnalyzerDiagnosticsAsync();

            var root = await syntaxTree.GetRootAsync();
            var engineBByType = engineBDiagnostics
                .Where(d => targetRuleSet.Contains(d.Id))
                .GroupBy(
                    d => root.FindNode(d.Location.SourceSpan)
                        .AncestorsAndSelf()
                        .OfType<TypeDeclarationSyntax>()
                        .First()
                        .Identifier.ValueText,
                    StringComparer.Ordinal)
                .ToDictionary(
                    static g => g.Key,
                    static g => g.Select(static d => d.Id).OrderBy(static id => id, StringComparer.Ordinal).ToArray(),
                    StringComparer.Ordinal);

            // Every SPTIL004-SPTIL009 rule must be covered in both engines
            var coveredA = engineAByType.Values.SelectMany(static x => x).ToHashSet(StringComparer.Ordinal);
            var coveredB = engineBByType.Values.SelectMany(static x => x).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(targetRuleSet.OrderBy(static x => x, StringComparer.Ordinal), coveredA.OrderBy(static x => x, StringComparer.Ordinal));
            Assert.Equal(targetRuleSet.OrderBy(static x => x, StringComparer.Ordinal), coveredB.OrderBy(static x => x, StringComparer.Ordinal));

            // Exact 1:1 per-patch-class parity across all rules and clean controls
            Assert.Equal(
                engineBByType.Keys.OrderBy(static k => k, StringComparer.Ordinal),
                engineAByType.Keys.OrderBy(static k => k, StringComparer.Ordinal));

            foreach (var (patchType, expectedRules) in engineBByType)
            {
                Assert.True(engineAByType.TryGetValue(patchType, out var actualRules), $"Engine A missed diagnostics for {patchType}.");
                Assert.Equal(expectedRules, actualRules);
            }

            foreach (var cleanType in new[]
            {
                "CleanModulePatch",
                "CleanMixedScopePatch",
                "CleanValueTypeGenericPatch",
                "CleanModuleReversePatch",
                "CleanMethodHarmonyReversePatch",
                "CleanClassHarmonyReversePatch",
                "CleanConventionReversePatch",
            })
            {
                Assert.DoesNotContain(cleanType, engineAByType.Keys);
                Assert.DoesNotContain(cleanType, engineBByType.Keys);
            }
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
    public void Analyze_NestedInGenericTarget_PreservesNestedTypeNameInSptil009Message()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_nested_generic_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace EFT.HealthSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class ActiveEffect : Il2CppObjectBase { public ActiveEffect(IntPtr p) : base(p) { } }
                    public class BaseHealthController<TEffect> : Il2CppObjectBase
                    {
                        public BaseHealthController(IntPtr p) : base(p) { }
                        public class BodyPartHealHelper : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Heal = new IntPtr(1);
                            public BodyPartHealHelper(IntPtr p) : base(p) { }
                            public void Heal() { _ = NativeMethodInfoPtr_Heal; }
                        }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "NestedGenericMod",
                """
                using System.Reflection;
                using EFT.HealthSystem;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace NestedGenericMod;

                public sealed class ClosedNestedGenericPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(BaseHealthController<ActiveEffect>.BodyPartHealHelper), nameof(BaseHealthController<ActiveEffect>.BodyPartHealHelper.Heal));

                    [PatchPrefix]
                    public static void Prefix() { }
                }
                """,
                [interopBytes, frameworkBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);
            var diag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil009GenericSharedBody);
            Assert.Contains("+BodyPartHealHelper.Heal", diag.Message, StringComparison.Ordinal);
            Assert.Contains("BaseHealthController<EFT.HealthSystem.ActiveEffect>+BodyPartHealHelper.Heal", diag.Message, StringComparison.Ordinal);
            Assert.Equal("EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper", diag.TargetType);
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
    public void Analyze_EmitsSptil005OnIl2CppDeclaringType_EvenWhenTargetMethodIsMissing()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_missing_sptil005_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins", "sptushonka");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", SyntheticInteropSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", SyntheticPatchFrameworkSource);
            File.WriteAllBytes(Path.Combine(pluginsDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "MissingTargetTripleUnderscoreMod",
                """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace MissingTargetTripleUnderscoreMod;

                public sealed class MissingMethodWithTripleUnderscorePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(GameWorld), "RenamedOrDeleted41Method");

                    [PatchPrefix]
                    public static void Prefix(int ___SomeField) { }
                }
                """,
                [interopBytes, frameworkBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);
            AssertRuleForPatch(report, "MissingTargetTripleUnderscoreMod.MissingMethodWithTripleUnderscorePatch", RuleIds.MissingTarget, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "MissingTargetTripleUnderscoreMod.MissingMethodWithTripleUnderscorePatch", RuleIds.Sptil005TripleUnderscoreField, DiagnosticCertainty.ConfirmedTrap);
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
    public void Sptil008_CountGreaterThanZeroWithZeroDirectCalls_DistinguishesVirtualAndUnityMessageDispatch()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_008_dispatch_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace UnityEngine
                {
                    public class MonoBehaviour : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public MonoBehaviour(IntPtr p) : base(p) { }
                    }
                }
                namespace EFT
                {
                    public class DispatchHost : UnityEngine.MonoBehaviour
                    {
                        public DispatchHost(IntPtr p) : base(p) { }

                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.SubHost.Awake" }, 1, 0, null)]
                        public void Awake() { }

                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.Manager.Tick" }, 1, 0, null)]
                        public virtual void VirtualTick() { }

                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.Manager.Tick" }, 1, 0, null)]
                        public void ConcreteTick() { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type t, string name) => t.GetMethod(name);
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch { protected abstract MethodBase? GetTargetMethod(); }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "DispatchPatchMod",
                """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace DispatchPatchMod;

                public sealed class AwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(DispatchHost), nameof(DispatchHost.Awake));
                    [PatchPostfix]
                    public static void Postfix() { }
                }

                public sealed class VirtualPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(DispatchHost), nameof(DispatchHost.VirtualTick));
                    [PatchPostfix]
                    public static void Postfix() { }
                }

                public sealed class ConcretePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(DispatchHost), nameof(DispatchHost.ConcreteTick));
                    [PatchPostfix]
                    public static void Postfix() { }
                }
                """,
                [interopBytes, frameworkBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);
            var sptil008 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(3, sptil008.Length);

            var awake = Assert.Single(sptil008, static d => d.SourceType == "DispatchPatchMod.AwakePatch");
            Assert.Contains("Unity message dispatch", awake.Message, StringComparison.Ordinal);

            var virt = Assert.Single(sptil008, static d => d.SourceType == "DispatchPatchMod.VirtualPatch");
            Assert.Contains("virtual/interface dispatch", virt.Message, StringComparison.OrdinalIgnoreCase);

            var concrete = Assert.Single(sptil008, static d => d.SourceType == "DispatchPatchMod.ConcretePatch");
            Assert.Contains("(0 direct native calls)", concrete.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("virtual/interface dispatch", concrete.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Unity message dispatch", concrete.Message, StringComparison.Ordinal);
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
    public void Analyze_PositiveOverloadPriorityAndSharedInterfaceRefusal_GateOnGeneratedWrappers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_patch_501_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using System.Runtime.CompilerServices;

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace Il2CppSystem
                {
                    public class Action : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase { public Action(IntPtr p) : base(p) { } }
                }
                namespace EFT
                {
                    public class CompositeDisposable : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Add = new IntPtr(1);
                        private static readonly IntPtr NativeInterfaceMethodInfoPtr_SharedIface = new IntPtr(2);
                        public CompositeDisposable(IntPtr p) : base(p) { }

                        public void AddDisposable(Il2CppSystem.Action destroy) { _ = NativeMethodInfoPtr_Add; }

                        [OverloadResolutionPriority(1)]
                        public void AddDisposable(Action destroy) { }

                        public static void SharedIfaceMethod(int x) { _ = NativeInterfaceMethodInfoPtr_SharedIface; }
                        public static void SharedSibling(int x) { _ = NativeMethodInfoPtr_Add; }
                    }
                }
                """);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, interopBytes);

            var pluginBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "ModHelperLib",
                """
                using System;
                using System.Runtime.CompilerServices;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace ModHelperLib
                {
                    public sealed class ManagedIl2CppHelper : Il2CppObjectBase
                    {
                        public ManagedIl2CppHelper(IntPtr p) : base(p) { }

                        [OverloadResolutionPriority(1)]
                        public void RegisterCallback(Action cb) => cb();
                    }
                }
                """,
                [interopBytes]);
            File.WriteAllBytes(Path.Combine(pluginsDir, "ModHelperLib.dll"), pluginBytes);

            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type t, string name, Type[]? parameters = null) =>
                            parameters is null ? t.GetMethod(name) : t.GetMethod(name, parameters);
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch { protected abstract MethodBase? GetTargetMethod(); }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "SPTushonka.Reflection.dll"), frameworkBytes);

            using (var acsIdx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(acsPath))
            {
                var compType = acsIdx.FindType("EFT.CompositeDisposable")!;
                var t1 = compType.FindMethods("SharedIfaceMethod").Single().MetadataToken;
                var t2 = compType.FindMethods("SharedSibling").Single().MetadataToken;
                var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    assemblies: ["Assembly-CSharp"],
                    entries:
                    [
                        (0x220000L, t1, 0),
                        (0x220000L, t2, 0),
                    ]);
                File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);
            }

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "PositivePriorityMod",
                """
                using System;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using ModHelperLib;
                using SPTushonka.Reflection.Patching;

                namespace PositivePriorityMod;

                public sealed class BadPositivePriorityPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(CompositeDisposable), nameof(CompositeDisposable.AddDisposable), [typeof(Action)]);
                    [PatchPostfix]
                    public static void Postfix() { }
                }

                public sealed class CleanUnqualifiedNativePickPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(CompositeDisposable), nameof(CompositeDisposable.AddDisposable));
                    [PatchPostfix]
                    public static void Postfix() { }
                }

                public sealed class CleanModSubclassPositivePriorityPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(ManagedIl2CppHelper), nameof(ManagedIl2CppHelper.RegisterCallback), [typeof(Action)]);
                    [PatchPostfix]
                    public static void Postfix() { }
                }

                public sealed class SharedUnguardedInterfacePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(CompositeDisposable), nameof(CompositeDisposable.SharedIfaceMethod));
                    [PatchPostfix]
                    public static void Postfix() { }
                }
                """,
                [interopBytes, pluginBytes, frameworkBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            var sptil007 = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget);
            Assert.Equal("PositivePriorityMod.BadPositivePriorityPatch", sptil007.SourceType);
            Assert.Contains("[OverloadResolutionPriority(1)]", sptil007.Message, StringComparison.Ordinal);

            Assert.DoesNotContain(report.Diagnostics, static d => d.SourceType == "PositivePriorityMod.CleanUnqualifiedNativePickPatch");
            Assert.DoesNotContain(report.Diagnostics, static d => d.SourceType == "PositivePriorityMod.CleanModSubclassPositivePriorityPatch");

            var sharedIface = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.SharedNativeBody);
            Assert.Equal("PositivePriorityMod.SharedUnguardedInterfacePatch", sharedIface.SourceType);
            Assert.Contains("VTableDetour", sharedIface.Message, StringComparison.Ordinal);
            Assert.Contains("refuses unguarded shared-body interface", sharedIface.Message, StringComparison.Ordinal);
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

    [Fact]
    public void Analyze_GenericStaticHelpersAndGuardThrows_ResolveTargetsWithoutHidingMissingTargets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_generic_helper_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            const string interopSource = """
                using System;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }

                namespace EFT.UI
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;

                    public class DialogContext : Il2CppObjectBase
                    {
                        public DialogContext(IntPtr pointer) : base(pointer) { }
                    }

                    public class DialogWindow<T> : Il2CppObjectBase
                    {
                        public DialogWindow(IntPtr pointer) : base(pointer) { }
                        public void Update() { }
                    }

                    public class PaginationWindow : Il2CppObjectBase
                    {
                        public PaginationWindow(IntPtr pointer) : base(pointer) { }

                        [InlinedInto(new[] { "EFT.UI.RagfairPanel.Refresh()" }, 1, 0)]
                        public void Update() { }

                        public void Refresh(int page) { }
                    }
                }
                """;

            const string frameworkSource = """
                using System;
                using System.Reflection;

                namespace HarmonyLib
                {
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
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);
            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Modules", frameworkSource);

            const string modSource = """
                using System;
                using System.Reflection;
                using EFT.UI;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleGenericHelperMod;

                internal static class TargetHelpers
                {
                    public static MethodBase Target<T>(string name, Type[]? parameterTypes = null)
                    {
                        var method = AccessTools.Method(typeof(T), name, parameterTypes);
                        if (method is null)
                        {
                            throw new InvalidOperationException($"Missing {typeof(T).Name}.{name}");
                        }
                        return method;
                    }

                    public static MethodBase OuterTarget<T>(string name) => Target<T>(name);
                }

                internal static class GenericClassHelper<T>
                {
                    public static MethodBase Find(string name) => AccessTools.Method(typeof(T), name)!;
                    public static MethodBase FindWithParam<TArg>(string name) => AccessTools.Method(typeof(T), name, new[] { typeof(TArg) })!;
                }

                public abstract class BaseGenericPatch<TWindow> : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => TargetHelpers.Target<TWindow>("Update");
                }

                // 1. Generic static helper + if (m is null) throw -> reveals SPTIL009 on DialogWindow<DialogContext>.Update
                public sealed class DialogWindowGenericHelperPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        TargetHelpers.Target<DialogWindow<DialogContext>>("Update");

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 2. Nested generic static helper -> reveals SPTIL008 on PaginationWindow.Update
                public sealed class NestedGenericHelperInlinedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        TargetHelpers.OuterTarget<PaginationWindow>("Update");

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 3. Generic declaring-type helper (!0 + !!0) -> resolves cleanly with 0 warnings
                public sealed class GenericClassAndMethodHelperPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        GenericClassHelper<PaginationWindow>.FindWithParam<int>("Refresh");

                    [PatchPrefix]
                    public static void Prefix(int page) { }
                }

                // 4. Inherited GetTargetMethod() on generic base ModulePatch (!0) -> reveals SPTIL008
                public sealed class InheritedGenericBasePatch : BaseGenericPatch<PaginationWindow>
                {
                    [PatchPrefix]
                    public static void Prefix() { }
                }

                // 5. Genuinely missing target through Target<T> with guard throw -> must NOT falsely succeed or match !!0
                public sealed class MissingGenericHelperTargetPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        TargetHelpers.Target<PaginationWindow>("DoesNotExist");

                    [PatchPrefix]
                    public static void Prefix() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleGenericHelperMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            Assert.NotNull(report.PatchResolution);
            Assert.Equal(5, report.PatchResolution.TotalPatches);
            Assert.Equal(4, report.PatchResolution.ResolvedPatches);

            AssertRuleForPatch(report, "SampleGenericHelperMod.DialogWindowGenericHelperPatch", RuleIds.Sptil009GenericSharedBody, DiagnosticCertainty.ConfirmedTrap);
            AssertRuleForPatch(report, "SampleGenericHelperMod.NestedGenericHelperInlinedPatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);
            Assert.DoesNotContain(report.Diagnostics, static d => d.SourceType == "SampleGenericHelperMod.GenericClassAndMethodHelperPatch");
            AssertRuleForPatch(report, "SampleGenericHelperMod.InheritedGenericBasePatch", RuleIds.Sptil008InlinedTarget, DiagnosticCertainty.ConfirmedTrap);
            Assert.Contains(
                report.Diagnostics,
                static d => d.SourceType == "SampleGenericHelperMod.MissingGenericHelperTargetPatch" &&
                            (d.RuleId == RuleIds.MissingTarget || d.RuleId == RuleIds.UnresolvedDynamicTarget));
            Assert.DoesNotContain(report.Diagnostics, static d => d.Message.Contains("!!0", StringComparison.Ordinal));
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
    public void Analyze_Sptil008_SuppressesWhenAllNamedInliningCallersArePatched_AndPreservesTruncatedSubWrongOverloadAndReverseOnly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inlined_covered_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            const string interopSource = """
                using System;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }

                namespace EFT.UI
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;

                    public class ItemSelectionCell : Il2CppObjectBase
                    {
                        public ItemSelectionCell(IntPtr pointer) : base(pointer) { }

                        [InlinedInto(new[] { "EFT.UI.FuelSelectionCell.Awake()" }, 1, 0)]
                        public void Awake() { }

                        [InlinedInto(new[] { "EFT.UI.FuelSelectionCell.Awake()" }, 2, 0)]
                        public void TruncatedInlined() { }

                        [InlinedInto(new[] { "EFT.UI.FuelSelectionCell.Awake()", "sub_18001234" }, 2, 0)]
                        public void NativeSubInlined() { }

                        [InlinedInto(new[] { "EFT.UI.FuelSelectionCell.Show(Int32)" }, 1, 0)]
                        public void OverloadInlined() { }

                        [InlinedInto(new[] { "EFT.UI.ReverseOnlyCaller.Run()" }, 1, 0)]
                        public void ReverseCoveredInlined() { }

                        [InlinedInto(new[] { "EFT.UI.UncoveredCaller.Run()" }, 1, 3)]
                        public void PartialUncoveredInlined() { }
                    }

                    public class FuelSelectionCell : Il2CppObjectBase
                    {
                        public FuelSelectionCell(IntPtr pointer) : base(pointer) { }
                        public void Awake() { }
                        public void Show(int index) { }
                        public void Show(string label) { }
                    }

                    public class ReverseOnlyCaller : Il2CppObjectBase
                    {
                        public ReverseOnlyCaller(IntPtr pointer) : base(pointer) { }
                        public void Run() { }
                    }

                    public class UncoveredCaller : Il2CppObjectBase
                    {
                        public UncoveredCaller(IntPtr pointer) : base(pointer) { }
                        public void Run() { }
                    }
                }
                """;

            const string frameworkSource = """
                using System;
                using System.Reflection;

                namespace HarmonyLib
                {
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

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchReverseAttribute : Attribute { }
                }
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);
            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Modules", frameworkSource);

            const string modSource = """
                using System;
                using System.Reflection;
                using EFT.UI;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleCoveredInlinedMod;

                // Caller patches
                public sealed class FuelAwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.Awake));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class FuelShowStringPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.Show), new[] { typeof(string) });
                    [PatchPrefix] public static void Prefix(string label) { }
                }

                public sealed class ReverseOnlyCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ReverseOnlyCaller), nameof(ReverseOnlyCaller.Run));
                    [PatchReverse] public static void ReverseRun(ReverseOnlyCaller instance) { }
                }

                // 1. Sole inlining caller FuelSelectionCell.Awake() IS patched -> SUPPRESS SPTIL008
                public sealed class CoveredItemAwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.Awake));
                    [PatchPrefix] public static void Prefix() { }
                }

                // 2. Truncated Count=2 > Callers.Length=1 -> KEEP SPTIL008 Warning
                public sealed class TruncatedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.TruncatedInlined));
                    [PatchPrefix] public static void Prefix() { }
                }

                // 3. Contains sub_* -> KEEP SPTIL008 Warning
                public sealed class NativeSubPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.NativeSubInlined));
                    [PatchPrefix] public static void Prefix() { }
                }

                // 4. Caller overload Show(Int32) != patched Show(string) -> KEEP SPTIL008 Warning
                public sealed class WrongOverloadPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.OverloadInlined));
                    [PatchPrefix] public static void Prefix() { }
                }

                // 5. Caller only has [PatchReverse] -> KEEP SPTIL008 Warning
                public sealed class ReverseOnlyCoveredPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.ReverseCoveredInlined));
                    [PatchPrefix] public static void Prefix() { }
                }

                // 6. Uncovered partial (DirectCalls=3) -> KEEP SPTIL008 Warning
                public sealed class PartialUncoveredPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemSelectionCell), nameof(ItemSelectionCell.PartialUncoveredInlined));
                    [PatchPrefix] public static void Prefix() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleCoveredInlinedMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);

            var sptil008 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.DoesNotContain(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.CoveredItemAwakePatch");

            Assert.Equal(5, sptil008.Length);
            Assert.All(sptil008, static d => Assert.Equal(SptIl2CppDoctor.Core.Models.DiagnosticSeverity.Warning, d.Severity));
            var truncatedDiag = Assert.Single(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.TruncatedPatch");
            Assert.NotNull(truncatedDiag.RecommendedFix);
            Assert.DoesNotContain("FuelSelectionCell.Awake", truncatedDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("remaining 1 unlisted inlining caller(s)", truncatedDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("(1 of 2 already patched)", truncatedDiag.RecommendedFix, StringComparison.Ordinal);

            var nativeSubDiag = Assert.Single(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.NativeSubPatch");
            Assert.NotNull(nativeSubDiag.RecommendedFix);
            Assert.DoesNotContain("FuelSelectionCell.Awake", nativeSubDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("sub_18001234", nativeSubDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("(1 of 2 already patched)", nativeSubDiag.RecommendedFix, StringComparison.Ordinal);

            Assert.Contains(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.WrongOverloadPatch");
            Assert.Contains(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.ReverseOnlyCoveredPatch");
            Assert.Contains(sptil008, static d => d.SourceType == "SampleCoveredInlinedMod.PartialUncoveredPatch");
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
    public void Analyze_Sptil008_PartiallyCoveredCallers_FiltersAlreadyPatchedOutOfRecommendedFix_AcrossGameGlobalAndUnbuiltPaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inlined_partial_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            var unbuiltDir = Path.Combine(tempRoot, "unbuilt");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);
            Directory.CreateDirectory(unbuiltDir);

            const string interopSource = """
                using System;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }

                namespace EFT.InventoryLogic
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;

                    public class ItemManipulator : Il2CppObjectBase
                    {
                        public ItemManipulator(IntPtr pointer) : base(pointer) { }

                        [InlinedInto(new[]
                        {
                            "EFT.InventoryLogic.FoldDescriptor.ToOp()",
                            "EFT.InventoryLogic.HandsTranslator.Translate()",
                            "EFT.InventoryLogic.Switcher.IsInteractive()",
                            "EFT.InventoryLogic.UiContext.FoldItem()"
                        }, 4, 2)]
                        public void Fold() { }

                        [InlinedInto(new[]
                        {
                            "EFT.InventoryLogic.HandsTranslator.Translate()",
                            "UnityEngine.Object.Instantiate()"
                        }, 2, 0)]
                        public void MixedGlobalRemaining() { }

                        [InlinedInto(new[]
                        {
                            "EFT.InventoryLogic.HandsTranslator.Translate()",
                            "EFT.InventoryLogic.FoldDescriptor.ToOp()",
                            "UnityEngine.Object.Instantiate()"
                        }, 3, 0)]
                        public void MixedGameAndGlobalRemaining() { }
                    }

                    public class FoldDescriptor : Il2CppObjectBase
                    {
                        public FoldDescriptor(IntPtr p) : base(p) { }
                        public void ToOp() { }
                    }

                    public class HandsTranslator : Il2CppObjectBase
                    {
                        public HandsTranslator(IntPtr p) : base(p) { }
                        public void Translate() { }
                    }

                    public class Switcher : Il2CppObjectBase
                    {
                        public Switcher(IntPtr p) : base(p) { }
                        public void IsInteractive() { }
                    }

                    public class UiContext : Il2CppObjectBase
                    {
                        public UiContext(IntPtr p) : base(p) { }
                        public void FoldItem() { }
                    }
                }
                """;

            const string frameworkSource = """
                using System;
                using System.Reflection;

                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { }
                }

                namespace HarmonyLib
                {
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
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);
            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Unity.IL2CPP", frameworkSource);
            File.WriteAllBytes(Path.Combine(tempRoot, "BepInEx", "BepInEx.Unity.IL2CPP.dll"), frameworkBytes);
            Directory.CreateDirectory(Path.Combine(tempRoot, "BepInEx", "core"));
            File.WriteAllBytes(Path.Combine(tempRoot, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll"), frameworkBytes);

            const string modSource = """
                using System.Reflection;
                using EFT.InventoryLogic;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SamplePartialMod;

                public sealed class HandsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(HandsTranslator), nameof(HandsTranslator.Translate));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class SwitcherPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(Switcher), nameof(Switcher.IsInteractive));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class UiContextPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(UiContext), nameof(UiContext.FoldItem));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class FoldPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), nameof(ItemManipulator.Fold));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class MixedGlobalOnlyRemainingPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), nameof(ItemManipulator.MixedGlobalRemaining));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class MixedGameAndGlobalRemainingPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), nameof(ItemManipulator.MixedGameAndGlobalRemaining));
                    [PatchPrefix] public static void Prefix() { }
                }
                """;

            // 1. Compiled DLL (Engine A)
            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SamplePartialMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);
            var diags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(3, diags.Length);

            var foldDiag = Assert.Single(diags, static d => d.SourceType == "SamplePartialMod.FoldPatch");
            Assert.Equal(
                "Patch the remaining inlining caller(s): EFT.InventoryLogic.FoldDescriptor.ToOp() (3 of 4 already patched).",
                foldDiag.RecommendedFix);
            // Message preserves the factual inlining list so SARIF fingerprints remain stable
            Assert.Contains("EFT.InventoryLogic.HandsTranslator.Translate()", foldDiag.Message, StringComparison.Ordinal);

            var globalOnlyDiag = Assert.Single(diags, static d => d.SourceType == "SamplePartialMod.MixedGlobalOnlyRemainingPatch");
            Assert.Equal(
                "Do not patch global engine/BCL callers directly; patch an EFT/game caller higher in the call chain instead (1 of 2 already patched).",
                globalOnlyDiag.RecommendedFix);

            var mixedDiag = Assert.Single(diags, static d => d.SourceType == "SamplePartialMod.MixedGameAndGlobalRemainingPatch");
            Assert.Equal(
                "Patch the remaining EFT/game inlining caller(s): EFT.InventoryLogic.FoldDescriptor.ToOp() (do not hook global engine/BCL callers; 1 of 3 already patched).",
                mixedDiag.RecommendedFix);

            // 2. Unbuilt .csproj (RoslynPatchDiscovery parity)
            var csprojPath = Path.Combine(unbuiltDir, "SamplePartialUnbuilt.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(unbuiltDir, "Patches.cs"), modSource);

            var unbuiltReport = UnifiedEngineScanner.Scan(csprojPath, spt5Dir: tempRoot);
            var unbuiltFoldDiag = Assert.Single(
                unbuiltReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil008InlinedTarget &&
                            d.SourceType == "SamplePartialMod.FoldPatch");
            Assert.Equal(
                "Patch the remaining inlining caller(s): EFT.InventoryLogic.FoldDescriptor.ToOp() (3 of 4 already patched).",
                unbuiltFoldDiag.RecommendedFix);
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
    public void Analyze_Sptil008_CoveredCallerHandlerKinds_BlocksPostfixFinalizerOnPrefix_IgnoresZeroHandler_AndPreservesVoidPrefix()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inlined_kinds_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            const string interopSource = """
                using System;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }

                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;

                    public class BotOwner : Il2CppObjectBase
                    {
                        public BotOwner(IntPtr p) : base(p) { }
                        public void Activate() { }
                    }

                    public class BotHearingSensor : Il2CppObjectBase
                    {
                        public BotHearingSensor(IntPtr p) : base(p) { }

                        [InlinedInto(new[] { "EFT.BotOwner.Activate()" }, 1, 0)]
                        public void Init() { }

                        [InlinedInto(new[] { "EFT.FinalizerOnlyCaller.Run()" }, 1, 0)]
                        public void InitInFinalizerCaller() { }

                        [InlinedInto(new[] { "EFT.ZeroHandlerCaller.Run()" }, 1, 0)]
                        public void InitInZeroHandlerCaller() { }

                        [InlinedInto(new[] { "EFT.MultiPatchCaller.Run()" }, 1, 0)]
                        public void InitInMultiPatchCaller() { }

                        [InlinedInto(new[] { "EFT.BotOwner.Activate()", "EFT.UnpatchedCaller.Run()" }, 2, 0)]
                        public void InitPartiallyInPostfixCaller() { }
                    }

                    public class FinalizerOnlyCaller : Il2CppObjectBase
                    {
                        public FinalizerOnlyCaller(IntPtr p) : base(p) { }
                        public void Run() { }
                    }

                    public class ZeroHandlerCaller : Il2CppObjectBase
                    {
                        public ZeroHandlerCaller(IntPtr p) : base(p) { }
                        public void Run() { }
                    }

                    public class MultiPatchCaller : Il2CppObjectBase
                    {
                        public MultiPatchCaller(IntPtr p) : base(p) { }
                        public void Run() { }
                    }

                    public class UnpatchedCaller : Il2CppObjectBase
                    {
                        public UnpatchedCaller(IntPtr p) : base(p) { }
                        public void Run() { }
                    }

                    public class CutscenesClientController : Il2CppObjectBase
                    {
                        public CutscenesClientController(IntPtr p) : base(p) { }
                        public void TimelineShowed(string id, bool skip) { }
                    }

                    public class CutscenesServerController : Il2CppObjectBase
                    {
                        public CutscenesServerController(IntPtr p) : base(p) { }

                        [InlinedInto(new[] { "EFT.CutscenesClientController.TimelineShowed(String, Boolean)" }, 1, 0)]
                        public void PlayerViewCutsceneComplete() { }
                    }
                }
                """;

            const string frameworkSource = """
                using System;
                using System.Reflection;

                namespace HarmonyLib
                {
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

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchFinalizerAttribute : Attribute { }
                }
                """;

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);
            var frameworkBytes = SyntheticAssemblyCompiler.CompileToBytes("SPTushonka.Reflection", frameworkSource);

            const string modSource = """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace SampleHandlerKindsMod;

                // Caller patches
                public sealed class ActivateBotComponentPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotOwner), nameof(BotOwner.Activate));
                    [PatchPostfix] public static void PatchPostfix(BotOwner __instance) { }
                }

                public sealed class FinalizerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(FinalizerOnlyCaller), nameof(FinalizerOnlyCaller.Run));
                    [PatchFinalizer] public static void PatchFinalizer() { }
                }

                // 0-handler caller unit: MUST NOT count as caller coverage
                public sealed class ZeroHandlerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ZeroHandlerCaller), nameof(ZeroHandlerCaller.Run));
                }

                // Multiple patches on same caller: Postfix + Prefix union covers Prefix callee
                public sealed class MultiCallerPostfixPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(MultiPatchCaller), nameof(MultiPatchCaller.Run));
                    [PatchPostfix] public static void Postfix() { }
                }

                public sealed class MultiCallerPrefixPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(MultiPatchCaller), nameof(MultiPatchCaller.Run));
                    [PatchPrefix] public static void Prefix() { }
                }

                // Fika TimelineShowed pattern: void Prefix with ref bool skip (NO bool return!)
                public sealed class TimelineShowedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesClientController), nameof(CutscenesClientController.TimelineShowed));
                    [PatchPrefix] public static void Prefix(ref bool skip) { skip = true; }
                }

                // 1. SAIN HearingSensorPatch pattern: Prefix callee vs Postfix-only caller -> MUST FLAG SPTIL008
                public sealed class HearingSensorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 2. Prefix callee vs Finalizer-only caller -> MUST FLAG SPTIL008
                public sealed class PrefixInFinalizerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitInFinalizerCaller));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 3. Finalizer-only callee vs Postfix-only caller -> MUST FLAG SPTIL008
                public sealed class FinalizerInPostfixCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchFinalizer] public static void PatchFinalizer() { }
                }

                // 4. Prefix callee vs 0-handler caller -> MUST FLAG SPTIL008
                public sealed class PrefixInZeroHandlerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitInZeroHandlerCaller));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 5. 0-handler callee even when caller has Prefix -> MUST FLAG SPTIL008 (ignore 0-handler units)
                public sealed class ZeroHandlerCalleePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesServerController), nameof(CutscenesServerController.PlayerViewCutsceneComplete));
                }

                // 6. Partial coverage: Prefix callee with 1 Postfix-only caller + 1 unpatched caller -> MUST NOT count Postfix-only caller as already patched
                public sealed class PartialPrefixInPostfixCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitPartiallyInPostfixCaller));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 7. Fika PlayerViewCutsceneComplete pattern: Prefix+Postfix+Finalizer callee vs void Prefix caller -> SUPPRESS SPTIL008
                public sealed class PlayerViewCutsceneCompletePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesServerController), nameof(CutscenesServerController.PlayerViewCutsceneComplete));
                    [PatchPrefix] public static void Prefix() { }
                    [PatchPostfix] public static void Postfix() { }
                    [PatchFinalizer] public static void Finalizer() { }
                }

                // 8. Postfix callee vs Postfix-only caller -> SUPPRESS SPTIL008
                public sealed class PostfixInPostfixCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchPostfix] public static void PatchPostfix() { }
                }

                // 9. Finalizer callee vs Finalizer caller -> SUPPRESS SPTIL008
                public sealed class FinalizerInFinalizerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitInFinalizerCaller));
                    [PatchFinalizer] public static void PatchFinalizer() { }
                }

                // 10. Prefix callee vs union of Postfix + Prefix patches on same caller -> SUPPRESS SPTIL008
                public sealed class PrefixInMultiPatchCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitInMultiPatchCaller));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "SampleHandlerKindsMod", modSource, [interopBytes, frameworkBytes]);
            var report = PatchSafetyAnalyzer.Analyze([modPath], tempRoot);
            var sptil008 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();

            var hearingDiag = Assert.Single(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.HearingSensorPatch");
            Assert.Equal(SptIl2CppDoctor.Core.Models.DiagnosticSeverity.Warning, hearingDiag.Severity);
            Assert.Contains("EFT.BotOwner.Activate()", hearingDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("already patched", hearingDiag.RecommendedFix, StringComparison.Ordinal);

            Assert.Contains(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PrefixInFinalizerCallerPatch");
            Assert.Contains(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.FinalizerInPostfixCallerPatch");
            Assert.Contains(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PrefixInZeroHandlerCallerPatch");
            Assert.Contains(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.ZeroHandlerCalleePatch");

            var partialDiag = Assert.Single(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PartialPrefixInPostfixCallerPatch");
            Assert.Contains("EFT.BotOwner.Activate()", partialDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("EFT.UnpatchedCaller.Run()", partialDiag.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("already patched", partialDiag.RecommendedFix, StringComparison.Ordinal);

            Assert.Equal(6, sptil008.Length);
            Assert.DoesNotContain(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PlayerViewCutsceneCompletePatch");
            Assert.DoesNotContain(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PostfixInPostfixCallerPatch");
            Assert.DoesNotContain(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.FinalizerInFinalizerCallerPatch");
            Assert.DoesNotContain(sptil008, static d => d.SourceType == "SampleHandlerKindsMod.PrefixInMultiPatchCallerPatch");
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
