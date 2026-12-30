using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class HarmonyPatchSafetyAnalyzerTests
{
    private const string SyntheticInteropAssemblySource = """
        using System;
        using System.Collections;
        using System.Runtime.CompilerServices;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace Dissonance
        {
            public interface IDissonancePlayer : IIl2CppObjectBase
            {
                int Type { get; }
            }
        }

        namespace EFT
        {
            public enum EPlayerSide
            {
                Usec = 1,
                Bear = 2,
                Savage = 4,
            }

            public interface IPlayer : IIl2CppObjectBase
            {
                string ProfileId { get; }
            }

            public class MongoID : Il2CppSystem.ValueType
            {
                public MongoID(IntPtr ptr) : base(ptr) { }
            }

            public class PlayerOwner : Il2CppObjectBase
            {
                public PlayerOwner(IntPtr ptr) : base(ptr) { }
            }

            internal class InternalPayload : Il2CppSystem.Object
            {
                public InternalPayload(IntPtr ptr) : base(ptr) { }
            }

            public class BaseLocalGame<TPlayerOwner> : Il2CppObjectBase
            {
                public class NestedRaidToken : Il2CppObjectBase
                {
                    public NestedRaidToken(IntPtr ptr) : base(ptr) { }
                }

                public class NestedBox<TItem> : Il2CppObjectBase
                {
                    public NestedBox(IntPtr ptr) : base(ptr) { }
                }

                private static readonly IntPtr NativeMethodInfoPtr_SpawnLoot = new IntPtr(10);
                private static readonly IntPtr NativeMethodInfoPtr_PrivateTick = new IntPtr(11);
                private static readonly IntPtr NativeMethodInfoPtr_AcceptToken = new IntPtr(14);
                private static readonly IntPtr NativeMethodInfoPtr_PrivateAcceptToken = new IntPtr(15);
                private static readonly IntPtr NativeMethodInfoPtr_AcceptGenericNested = new IntPtr(16);
                public BaseLocalGame(IntPtr ptr) : base(ptr) { }

                public void SpawnLoot() { _ = NativeMethodInfoPtr_SpawnLoot; }
                private void PrivateTick(TPlayerOwner owner) { _ = NativeMethodInfoPtr_PrivateTick; }
                public void AcceptToken(NestedRaidToken token) { _ = NativeMethodInfoPtr_AcceptToken; }
                private void PrivateAcceptToken(NestedRaidToken token, TPlayerOwner owner) { _ = NativeMethodInfoPtr_PrivateAcceptToken; }
                public void AcceptGenericNested<TItem>(NestedBox<TItem> box) { _ = NativeMethodInfoPtr_AcceptGenericNested; }
            }

            public class StructGenericBox<TVal> : Il2CppObjectBase where TVal : struct
            {
                private static readonly IntPtr NativeMethodInfoPtr_Compute = new IntPtr(12);
                public StructGenericBox(IntPtr ptr) : base(ptr) { }

                public void Compute(TVal v) { _ = NativeMethodInfoPtr_Compute; }
            }

            public struct BlittableHitInfo
            {
                private static readonly IntPtr NativeMethodInfoPtr_Apply = new IntPtr(13);

                [InlinedInto(new[] { "EFT.Ballistics.Calculator.Step()" }, 1, 0, null)]
                public void Apply(float force) { _ = NativeMethodInfoPtr_Apply; }
            }

            public class GameWorld : UnityEngine.MonoBehaviour, Dissonance.IDissonancePlayer
            {
                private static readonly IntPtr NativeMethodInfoPtr_CleanMethod = new IntPtr(1);
                private static readonly IntPtr NativeMethodInfoPtr_HandleError = new IntPtr(2);
                private static readonly IntPtr NativeMethodInfoPtr_HandleList = new IntPtr(3);
                private static readonly IntPtr NativeMethodInfoPtr_HandleDict = new IntPtr(4);
                private static readonly IntPtr NativeMethodInfoPtr_HandleBytes = new IntPtr(5);
                private static readonly IntPtr NativeMethodInfoPtr_HandleInterface = new IntPtr(6);
                private static readonly IntPtr NativeMethodInfoPtr_HandleMongoId = new IntPtr(7);
                private static readonly IntPtr NativeMethodInfoPtr_HandleSide = new IntPtr(8);
                private static readonly IntPtr NativeMethodInfoPtr_HandleDisposable = new IntPtr(9);
                private static readonly IntPtr NativeMethodInfoPtr_TryValidateRef = new IntPtr(10);
                private static readonly IntPtr NativeMethodInfoPtr_RunCallback = new IntPtr(11);
                private static readonly IntPtr NativeMethodInfoPtr_get_RealProperty = new IntPtr(12);
                private static readonly IntPtr NativeMethodInfoPtr_get_InRaid = new IntPtr(13);
                private static readonly IntPtr NativeMethodInfoPtr_ForwardingStub = new IntPtr(14);
                private static readonly IntPtr NativeMethodInfoPtr_DirectReachedMethod = new IntPtr(15);
                private static readonly IntPtr NativeMethodInfoPtr_Create = new IntPtr(16);
                private static readonly IntPtr NativeMethodInfoPtr_CoroutineStep = new IntPtr(17);
                private static readonly IntPtr NativeInterfaceMethodInfoPtr_get_Type = new IntPtr(18);
                private static readonly IntPtr NativeFieldInfoPtr_SomeField = new IntPtr(19);
                private static readonly IntPtr NativeFieldOffset_SomeField = new IntPtr(20);
                private static readonly IntPtr NativeFieldInfoPtr_OnTimeTick = new IntPtr(21);

                public GameWorld(IntPtr ptr) : base(ptr) { }
                public GameWorld(int seed) : base(IntPtr.Zero) { }

                public void CleanMethod(int count) { _ = NativeMethodInfoPtr_CleanMethod; }
                public virtual void HandleError(Il2CppSystem.Exception error) { _ = NativeMethodInfoPtr_HandleError; }
                public void HandleList(Il2CppSystem.Collections.Generic.List<PlayerOwner> owners) { _ = NativeMethodInfoPtr_HandleList; }
                public void HandleDict(Il2CppSystem.Collections.Generic.Dictionary<string, PlayerOwner> lookup) { _ = NativeMethodInfoPtr_HandleDict; }
                public void HandleBytes(Il2CppStructArray<byte> payload) { _ = NativeMethodInfoPtr_HandleBytes; }
                public void HandleInterface(IPlayer player) { _ = NativeMethodInfoPtr_HandleInterface; }
                public void HandleMongoId(MongoID id) { _ = NativeMethodInfoPtr_HandleMongoId; }
                public void HandleSide(EPlayerSide side) { _ = NativeMethodInfoPtr_HandleSide; }
                public void HandleDisposable(Il2CppSystem.IDisposable resource) { _ = NativeMethodInfoPtr_HandleDisposable; }
                public bool TryValidateRef(ref PlayerOwner owner, int code) { _ = NativeMethodInfoPtr_TryValidateRef; return true; }
                public IEnumerator CoroutineStep() { _ = NativeMethodInfoPtr_CoroutineStep; yield break; }

                public void RunCallback(Il2CppSystem.Action callback) { _ = NativeMethodInfoPtr_RunCallback; }

                [OverloadResolutionPriority(-1)]
                public void RunCallback(System.Action callback) { }

                public int SomeField
                {
                    get { _ = NativeFieldInfoPtr_SomeField; _ = NativeFieldOffset_SomeField; return 42; }
                    set { _ = NativeFieldOffset_SomeField; }
                }

                public event System.Action? OnTimeTick;

                public Il2CppSystem.Action? OnTimeTickField
                {
                    get { _ = NativeFieldInfoPtr_OnTimeTick; return null; }
                    set { _ = NativeFieldInfoPtr_OnTimeTick; }
                }

                public bool RealProperty
                {
                    get { _ = NativeMethodInfoPtr_get_RealProperty; return true; }
                }

                int Dissonance.IDissonancePlayer.Type
                {
                    get { _ = NativeInterfaceMethodInfoPtr_get_Type; return 7; }
                }

                public bool InRaid
                {
                    [InlinedInto(new[] { "EFT.GameWorld.Update()" }, 1, 0, null)]
                    get { _ = NativeMethodInfoPtr_get_InRaid; return true; }
                }

                [InlinedInto(new string[0], 0, 0, "EFT.GameWorld.UnregisterGrenade(Throwable)")]
                public void ForwardingStub() { _ = NativeMethodInfoPtr_ForwardingStub; }

                [InlinedInto(new string[0], 0, 3, null)]
                public void DirectReachedMethod() { _ = NativeMethodInfoPtr_DirectReachedMethod; }

                [InlinedInto(new string[0], 0, 0, null)]
                private void OnEnable() { }

                [ObfuscatedName("<Awake>b__22_2")]
                public void _Awake_b__22_2() { }

                private class PrivatePayload : Il2CppSystem.Object
                {
                    public PrivatePayload(IntPtr ptr) : base(ptr) { }
                }

                private class PrivateInterfacePayload : Il2CppObjectBase, IPlayer
                {
                    public PrivateInterfacePayload(IntPtr ptr) : base(ptr) { }
                    public string ProfileId => string.Empty;
                }

                private void PrivateHandlePayload(PrivatePayload payload) { _ = NativeMethodInfoPtr_CleanMethod; }
                private void PrivateHandleInterfacePayload(PrivateInterfacePayload payload) { _ = NativeMethodInfoPtr_CleanMethod; }
                private void PrivateHandlePayloadList(Il2CppSystem.Collections.Generic.List<PrivatePayload> payloads) { _ = NativeMethodInfoPtr_CleanMethod; }
                private void PrivateHandleInternalPayload(InternalPayload payload) { _ = NativeMethodInfoPtr_CleanMethod; }

                public static T Create<T>(int id)
                {
                    _ = NativeMethodInfoPtr_Create;
                    return default!;
                }
            }

            public class ClientGameWorld : GameWorld
            {
                public ClientGameWorld(IntPtr ptr) : base(ptr) { }
                public override void HandleError(Il2CppSystem.Exception error) { base.HandleError(error); }
            }
        }
        """;

    private static readonly Lazy<MetadataReference> FullInteropRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticInteropAssemblySource, metadataOnly: false));

    private static readonly Lazy<MetadataReference> GameLibsStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticInteropAssemblySource, metadataOnly: true));

    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace NonIl2CppProject;

            public sealed class UnportedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(GameWorld).GetProperty(nameof(GameWorld.InRaid))?.GetGetMethod();

                [PatchTranspiler]
                private static void Transpiler() { }

                [PatchPrefix]
                private static void Prefix(int ___SomeField, System.Exception error) { }
            }

            [HarmonyPatch(typeof(BaseLocalGame<PlayerOwner>), nameof(BaseLocalGame<PlayerOwner>.SpawnLoot))]
            public static class UnportedHarmonyPatch
            {
                [HarmonyTranspiler]
                public static void Transpiler() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task NonIl2CppManagedHarmonyTargets_SkipWithoutFalsePositives()
    {
        const string source = """
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public class ManagedHttpService<TClient>
            {
                private int _retryCount = 3;

                public void Send(Exception ex) { }

                [OverloadResolutionPriority(-1)]
                public void SendAdapter(Action cb) { }

                public T ExecuteGeneric<T>(T input) => input;
            }

            [HarmonyPatch(typeof(ManagedHttpService<string>), nameof(ManagedHttpService<string>.Send))]
            public static class ManagedHarmonyTranspilerAndFieldPatch
            {
                [HarmonyTranspiler]
                public static void Transpiler() { }

                [HarmonyReversePatch]
                public static void ReverseSend(object instance, Exception ex) { }

                [HarmonyPrefix]
                public static void Prefix(ref int ____retryCount, Exception ex) { }
            }

            [HarmonyPatch(typeof(ManagedHttpService<string>), nameof(ManagedHttpService<string>.SendAdapter))]
            public static class ManagedOverloadPriorityHarmonyPatch
            {
                public static void Prefix() { }
            }

            public sealed class ManagedGenericModulePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(ManagedHttpService<string>)
                        .GetMethod(nameof(ManagedHttpService<string>.ExecuteGeneric))!
                        .MakeGenericMethod(typeof(string));

                [PatchPrefix]
                private static void Prefix(ref int ____retryCount) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil004_RemovedSptAttributesAndHarmonyIlPatchesOnIl2CppTargets_ReportErrors_WhileValidHandlersStayClean()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace CustomVendor
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class PatchTranspilerAttribute : Attribute { }
            }

            namespace SampleMod
            {
                public sealed class RemovedSptAttributesPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => null;

                    [PatchTranspiler]
                    private static void BadTranspiler() { }

                    [PatchILManipulator]
                    private static void BadManipulator() { }

                    [PatchReverse]
                    private static void BadReverse() { }

                    [CustomVendor.PatchTranspiler]
                    private static void UnrelatedVendorAttribute() { }

                    [PatchPrefix]
                    private static bool ValidPrefix() => true;
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class HarmonyIlAttributesPatch
                {
                    [HarmonyTranspiler]
                    public static void ExplicitTranspiler() { }

                    [HarmonyILManipulator]
                    public static void ExplicitManipulator() { }

                    [HarmonyReversePatch]
                    public static void ExplicitReverse(GameWorld instance, int count) { }
                }

                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class HarmonyConventionTranspilerPatch
                {
                    public static void Transpiler() { }
                    public static void ReversePatch() { }
                }

                [HarmonyReversePatch]
                [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
                public static class ClassLevelHarmonyReversePatch
                {
                    public static void Stub(GameWorld instance, int count) { }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var sptil004 = diagnostics.Where(static d => d.Id == "SPTIL004").ToArray();
        Assert.Equal(6, sptil004.Length);
        Assert.All(sptil004, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(
            sptil004,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadReverse", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("upgrade SPTushonka.Modules", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil004, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ExplicitReverse", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil004, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains(".ReversePatch", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil004, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ClassLevelHarmonyReversePatch", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil004, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UnrelatedVendorAttribute", StringComparison.Ordinal));

        // When SPTushonka.Modules ships PatchReverseAttribute (post-9f2232dd), resolved [PatchReverse] is also clean
        var upgradedPatchReverseRef = AnalyzerTestHarness.CompileInteropStubReference(
            "SPTushonka.Modules.UpgradedPatchReverse",
            """
            using System;
            namespace SPTushonka.Reflection.Patching
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class PatchReverseAttribute : Attribute { }
            }
            """);
        var upgradedCompilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value, upgradedPatchReverseRef]);
        var upgradedDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            upgradedCompilation,
            [new HarmonyPatchSafetyAnalyzer()]);
        var upgradedSptil004 = upgradedDiagnostics.Where(static d => d.Id == "SPTIL004").ToArray();
        Assert.Equal(5, upgradedSptil004.Length);
        Assert.DoesNotContain(upgradedSptil004, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadReverse", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil005_TripleUnderscoreFieldParametersOnIl2CppTargets_ReportsErrors_IgnoresStandardHarmonyInjections()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class ModuleTripleUnderscorePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                [PatchPrefix]
                private static void Prefix(
                    GameWorld __instance,
                    int __0,
                    ref object __state,
                    MethodBase __originalMethod,
                    bool __runOriginal,
                    int ___SomeField)
                {
                }

                [PatchFinalizer]
                private static Exception? Finalizer(Exception __exception) => __exception;
            }

            [HarmonyPatch(typeof(GameWorld))]
            public static class ClassOnlyIl2CppHarmonyTripleUnderscorePatch
            {
                public static void Prefix(string ____internalName) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, static d => Assert.Equal("SPTIL005", d.Id));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("__instance.SomeField", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("__instance._internalName", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil006_PatchSignatureCheckParity_CatchesBclVsIl2CppAndImplicitOperatorTraps_AllowsBridgedAndHierarchyTypes()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // --- POSITIVE TRAPS (must all report SPTIL006) ---

            public sealed class BadSystemExceptionNamedAndPositionalPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleError));

                [PatchPrefix]
                private static void Prefix(System.Exception error, System.Exception __0) { }
            }

            public sealed class BadSystemActionImplicitOperatorTrapPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunCallback), [typeof(Il2CppSystem.Action)]);

                [PatchPrefix]
                private static void Prefix(System.Action callback) { }
            }

            public sealed class BadManagedByteArrayImplicitOperatorTrapPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleBytes));

                [PatchPrefix]
                private static void Prefix(byte[] payload) { }
            }

            public sealed class BadManagedListAndUnbridgedDictionaryPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleList));

                [PatchPrefix]
                private static void Prefix(List<PlayerOwner> owners) { }
            }

            public sealed class BadUnbridgedIDictionaryPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleDict));

                [PatchPrefix]
                private static void Prefix(IDictionary<string, PlayerOwner> lookup) { }
            }

            public sealed class BadUnsealedClassAgainstIl2CppInterfacePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleInterface));

                [PatchPrefix]
                private static void Prefix(MemoryStream player) { }
            }

            public sealed class BadNonBlittableMongoIdBoxVsManagedGuidPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleMongoId));

                [PatchPrefix]
                private static void Prefix(Guid id) { }
            }

            public sealed class BadInstanceResultAndVoidResultPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.CleanMethod));

                [PatchPostfix]
                private static void Postfix(PlayerOwner __instance, ref int __result) { }
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
            public static class BadHarmonyArgumentMappedPatch
            {
                [HarmonyPrefix]
                public static void Prefix([HarmonyArgument(0)] System.Exception customError) { }
            }

            public sealed class BadInvariantIl2CppGenericListTypeArgumentPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleList));

                [PatchPrefix]
                private static void Prefix(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object> owners) { }
            }

            // --- NEGATIVE / CLEAN CASES (must produce 0 diagnostics!) ---

            public sealed class ValidExactAndBaseAndObjectAndIntPtrPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(ClientGameWorld), nameof(GameWorld.HandleError));

                [PatchPrefix]
                private static void Prefix(
                    ClientGameWorld __instance,
                    Il2CppSystem.Exception error,
                    Il2CppSystem.Object __0)
                {
                }

                [PatchPostfix]
                private static void Postfix(UnityEngine.MonoBehaviour __instance, object error) { }

                [PatchFinalizer]
                private static Exception? Finalizer(IntPtr __instance, Exception __exception) => __exception;
            }

            public sealed class ValidBridgedSystemEnumerableAndIListPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleList));

                [PatchPrefix]
                private static void Prefix(IEnumerable<PlayerOwner> owners, IList<PlayerOwner> __0) { }
            }

            public sealed class ValidBridgedSystemDisposablePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleDisposable));

                [PatchPrefix]
                private static void Prefix(IDisposable resource) { }
            }

            public sealed class ValidBlittableEnumStandInPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleSide));

                [PatchPrefix]
                private static void Prefix(int side) { }
            }

            [HarmonyPatch(typeof(GameWorld), MethodType.Constructor, new[] { typeof(int) })]
            public static class ValidConstructorInstanceHarmonyPatch
            {
                [HarmonyPostfix]
                public static void Postfix(GameWorld __instance, int seed) { }
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.TryValidateRef), new[] { typeof(PlayerOwner), typeof(int) }, new[] { ArgumentType.Ref, ArgumentType.Normal })]
            public static class ValidHarmonyArgumentRemapAndByRefPatch
            {
                [HarmonyPrefix]
                [HarmonyArgument("code", "owner")]
                public static void Prefix(int owner, [HarmonyArgument(0)] ref PlayerOwner realOwner, ref bool __result) { }
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CoroutineStep), MethodType.Enumerator)]
            public static class ValidEnumeratorStateMachineHarmonyPatch
            {
                [HarmonyPostfix]
                public static void Postfix(ref bool __result) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.All(diagnostics, static d => Assert.Equal("SPTIL006", d.Id));
        Assert.Equal(12, diagnostics.Length);

        foreach (var cleanName in new[]
        {
            "ValidExactAndBaseAndObjectAndIntPtrPatch",
            "ValidBridgedSystemEnumerableAndIListPatch",
            "ValidBridgedSystemDisposablePatch",
            "ValidBlittableEnumStandInPatch",
            "ValidConstructorResultHarmonyPatch",
            "ValidHarmonyArgumentRemapAndByRefPatch",
            "ValidEnumeratorStateMachineHarmonyPatch",
        })
        {
            Assert.DoesNotContain(
                diagnostics,
                d => d.GetMessage(CultureInfo.InvariantCulture).Contains(cleanName, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sptil007_SyntheticOverloadAndFieldAccessors_PreservesExplicitInterfaceAndGameLibsStubs()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class BadSyntheticPriorityPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunCallback), [typeof(System.Action)]);

                [PatchPrefix]
                private static void Prefix() { }
            }

            public sealed class BadFieldGetterPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.SomeField));

                [PatchPostfix]
                private static void Postfix() { }
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.SomeField), MethodType.Setter)]
            public static class BadFieldSetterHarmonyPatch
            {
                [HarmonyPrefix]
                public static void Prefix(int value) { }
            }

            public sealed class BadMovedEventBackingFieldPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(GameWorld).GetProperty(nameof(GameWorld.OnTimeTickField))!.GetMethod;

                [PatchPostfix]
                private static void Postfix() { }
            }

            // --- CLEAN TARGETS (must produce 0 diagnostics!) ---

            public sealed class CleanExplicitInterfacePropertyFullNamePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(GameWorld), "Dissonance.IDissonancePlayer.Type");

                [PatchPostfix]
                private static void Postfix(ref int __result) { }
            }

            public sealed class CleanExplicitInterfacePropertyBareNamePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(GameWorld), "Type");

                [PatchPostfix]
                private static void Postfix(ref int __result) { }
            }

            public sealed class CleanRealMethodBackedPropertyPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.RealProperty));

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            public sealed class CleanNativeOverloadCallbackPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunCallback), [typeof(Il2CppSystem.Action)]);

                [PatchPrefix]
                private static void Prefix(Il2CppSystem.Action callback) { }
            }
            """;

        // 1. Against full interop assembly: 4 SPTIL007 errors (synthetic overload + field getter + field setter + moved <Event>Field), 0 FPs on explicit interface / real property / native overload
        var fullCompilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var fullDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fullCompilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Equal(4, fullDiagnostics.Length);
        Assert.All(fullDiagnostics, static d => Assert.Equal("SPTIL007", d.Id));

        // 2. Against GameLibs reference-only stubs (metadataOnly: true, private NativeFieldInfoPtr_* stripped):
        //    0 false positives on property stubs, while [OverloadResolutionPriority(-1)] is STILL caught!
        var gameLibsCompilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [GameLibsStubRef.Value]);

        var gameLibsDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            gameLibsCompilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var onlySynthetic = Assert.Single(gameLibsDiagnostics);
        Assert.Equal("SPTIL007", onlySynthetic.Id);
        Assert.Contains("OverloadResolutionPriority(-1)", onlySynthetic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil008_And_Sptil009_InlinedAndGenericSharedBody_PositiveAndNegative()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.InteropTypes;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class CustomSourceOwner : Il2CppObjectBase
            {
                public CustomSourceOwner(IntPtr ptr) : base(ptr) { }
            }

            // --- SPTIL008 POSITIVES ---

            public sealed class InlinedCallersPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(GameWorld).GetProperty(nameof(GameWorld.InRaid))?.GetGetMethod();

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            public sealed class InlinedForwardingStubPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.ForwardingStub));

                [PatchPrefix]
                private static void Prefix() { }
            }

            [HarmonyPatch(typeof(BlittableHitInfo), nameof(BlittableHitInfo.Apply))]
            public static class InlinedBlittableStructHarmonyPatch
            {
                [HarmonyPrefix]
                public static void Prefix(float force) { }
            }

            // --- SPTIL008 NEGATIVES (Count == 0 && DirectCalls > 0; Unity engine message OnEnable with Count == 0) ---

            public sealed class CleanDirectReachedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.DirectReachedMethod));

                [PatchPrefix]
                private static void Prefix() { }
            }

            public sealed class CleanUnityMessageZeroDirectCallsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "OnEnable");

                [PatchPrefix]
                private static void Prefix() { }
            }

            // --- SPTIL009 POSITIVES ---

            public sealed class GenericMethodMakeGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(GameWorld).GetMethod(nameof(GameWorld.Create), BindingFlags.Public | BindingFlags.Static)!
                        .MakeGenericMethod(typeof(PlayerOwner));

                [PatchPrefix]
                private static void Prefix(int id) { }
            }

            public sealed class AccessToolsGenericMethodPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.Create), [typeof(int)], [typeof(int)]);

                [PatchPrefix]
                private static void Prefix(int id) { }
            }

            public sealed class RefTypeClosedGenericClassPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), nameof(BaseLocalGame<PlayerOwner>.SpawnLoot));

                [PatchPrefix]
                private static void Prefix() { }
            }

            [HarmonyPatch(typeof(BaseLocalGame<byte[]>), nameof(BaseLocalGame<byte[]>.SpawnLoot))]
            public static class ArrayClosedGenericClassHarmonyPatch
            {
                [HarmonyPrefix]
                public static void Prefix() { }
            }

            public sealed class UnboundGenericClassPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(BaseLocalGame<>).GetMethod("SpawnLoot");

                [PatchPrefix]
                private static void Prefix() { }
            }

            public sealed class PrivateMethodOnGenericClassWithSourceTypeArgPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(BaseLocalGame<CustomSourceOwner>), "PrivateTick");

                [PatchPrefix]
                private static void Prefix(CustomSourceOwner owner) { }
            }

            // --- SPTIL009 NEGATIVES (value-type generic instantiations do NOT share reference-type native bodies) ---

            public sealed class CleanStructConstrainedGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(StructGenericBox<int>), nameof(StructGenericBox<int>.Compute));

                [PatchPrefix]
                private static void Prefix(int v) { }
            }

            [HarmonyPatch(typeof(BaseLocalGame<int>), nameof(BaseLocalGame<int>.SpawnLoot))]
            public static class CleanValueTypeClosedGenericHarmonyPatch
            {
                [HarmonyPrefix]
                public static void Prefix() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var sptil008 = diagnostics.Where(static d => d.Id == "SPTIL008").ToArray();
        var sptil009 = diagnostics.Where(static d => d.Id == "SPTIL009").ToArray();

        Assert.Equal(3, sptil008.Length);
        Assert.Contains(sptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("EFT.GameWorld.Update()", StringComparison.Ordinal));
        Assert.Contains(sptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("EFT.GameWorld.UnregisterGrenade(Throwable)", StringComparison.Ordinal));
        Assert.Contains(sptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BlittableHitInfo.Apply", StringComparison.Ordinal));

        Assert.Equal(6, sptil009.Length);
        var sptil009GenericClass = sptil009
            .Where(static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("generic IL2CPP class", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(4, sptil009GenericClass.Length);
        foreach (var diag in sptil009GenericClass)
        {
            var message = diag.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("Il2CppDetourMethodPatcher", message, StringComparison.Ordinal);
            Assert.Contains("Il2CppObjectPool.Get<T>", message, StringComparison.Ordinal);
            Assert.Contains("Original.DeclaringType", message, StringComparison.Ordinal);
            Assert.Contains("before handlers run", message, StringComparison.Ordinal);
            Assert.Contains("MonoBehaviour", message, StringComparison.Ordinal);
            Assert.Contains("no sibling instantiation reaches", message, StringComparison.Ordinal);
            Assert.DoesNotContain("__instance", message, StringComparison.Ordinal);
            Assert.DoesNotContain("TryCast", message, StringComparison.Ordinal);
        }

        Assert.All(sptil009, static d =>
        {
            var message = d.GetMessage(CultureInfo.InvariantCulture);
            Assert.DoesNotContain("guard __instance", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TryCast", message, StringComparison.Ordinal);
        });
        Assert.Equal(9, diagnostics.Length);
    }

    [Fact]
    public async Task Sptil008_GlobalEngineAndBclForwardsToFiltering_WarnsAgainstGlobalHooks_AndPreservesEftTargets()
    {
        const string customInteropSource = """
            using System;
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT.Vehicle
            {
                public class BTRSide : Il2CppObjectBase
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Remove = new IntPtr(1);
                    private static readonly IntPtr NativeMethodInfoPtr_ClearSys = new IntPtr(2);
                    private static readonly IntPtr NativeMethodInfoPtr_ClearIl2Cpp = new IntPtr(3);
                    private static readonly IntPtr NativeMethodInfoPtr_EftStub = new IntPtr(4);
                    private static readonly IntPtr NativeMethodInfoPtr_Mixed = new IntPtr(5);

                    public BTRSide(IntPtr ptr) : base(ptr) { }

                    [InlinedInto(new string[0], 0, 0, "UnityEngine.Transform.set_parent(Transform)")]
                    public void RemovePassenger() { _ = NativeMethodInfoPtr_Remove; }

                    [InlinedInto(new string[0], 0, 0, "System.Array.Clear(Array, Int32, Int32)")]
                    public void ResetManagedBuffer() { _ = NativeMethodInfoPtr_ClearSys; }

                    [InlinedInto(new string[0], 0, 0, "Il2CppSystem.Collections.Generic.Dictionary`2.Clear()")]
                    public void ClearPassengerMap() { _ = NativeMethodInfoPtr_ClearIl2Cpp; }

                    [InlinedInto(new string[0], 0, 0, "EFT.Vehicle.BTRView.SyncPassengers()")]
                    public void SyncStub() { _ = NativeMethodInfoPtr_EftStub; }

                    [InlinedInto(new[] { "UnityEngine.UI.Button.Press()", "EFT.Vehicle.BTRView.Interact()" }, 2, 0, null)]
                    public void MixedInlinedCallers() { _ = NativeMethodInfoPtr_Mixed; }
                }
            }
            """;

        var vehicleInteropRef = AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp-Vehicle", customInteropSource, metadataOnly: false);

        const string modSource = """
            using System.Reflection;
            using EFT.Vehicle;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleForwardsMod;

            public sealed class UnityEngineForwardsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.RemovePassenger));
                [PatchPrefix] private static void Prefix() { }
            }

            public sealed class SystemForwardsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.ResetManagedBuffer));
                [PatchPrefix] private static void Prefix() { }
            }

            [HarmonyPatch(typeof(BTRSide), nameof(BTRSide.ClearPassengerMap))]
            public static class Il2CppSystemForwardsHarmonyPatch
            {
                [HarmonyPrefix] public static void Prefix() { }
            }

            public sealed class EftForwardsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.SyncStub));
                [PatchPrefix] private static void Prefix() { }
            }

            public sealed class MixedCallersPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BTRSide), nameof(BTRSide.MixedInlinedCallers));
                [PatchPrefix] private static void Prefix() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            modSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value, vehicleInteropRef]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Equal(5, diagnostics.Length);
        Assert.All(diagnostics, static d => Assert.Equal("SPTIL008", d.Id));

        foreach (var globalTarget in new[]
        {
            "UnityEngine.Transform.set_parent(Transform)",
            "System.Array.Clear(Array, Int32, Int32)",
            "Il2CppSystem.Collections.Generic.Dictionary`2.Clear()",
        })
        {
            var diag = Assert.Single(
                diagnostics,
                d => d.GetMessage(CultureInfo.InvariantCulture).Contains(globalTarget, StringComparison.Ordinal));
            var msg = diag.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains($"do not patch global engine/BCL method '{globalTarget}'", msg, StringComparison.Ordinal);
            Assert.DoesNotContain($"patch '{globalTarget}' unless", msg, StringComparison.Ordinal);
        }

        var eftDiag = Assert.Single(
            diagnostics,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("EFT.Vehicle.BTRView.SyncPassengers()", StringComparison.Ordinal));
        Assert.Contains("patch 'EFT.Vehicle.BTRView.SyncPassengers()' unless reached via delegate/reflection", eftDiag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var mixedDiag = Assert.Single(
            diagnostics,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MixedInlinedCallers", StringComparison.Ordinal));
        var mixedMsg = mixedDiag.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("patch the EFT/game inlining caller(s) (EFT.Vehicle.BTRView.Interact())", mixedMsg, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetResolver_StaticFormsPartialClassesMultiHarmonyAndDynamicSkips_ProduceExactResults()
    {
        const string part1 = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public partial class SplitPartialModulePatch : ModulePatch
            {
                private static readonly System.Type TargetType = AccessTools.TypeByName("EFT.GameWorld")!;

                private static MethodBase? ResolveHelper(string propName) =>
                    AccessTools.PropertyGetter(TargetType, propName);

                protected override MethodBase? GetTargetMethod() => ResolveHelper(nameof(GameWorld.InRaid));
            }
            """;

        const string part2 = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Il2Cpp;
            using SPTushonka.Reflection.Patching;
            using SPTushonka.Reflection.Utils;

            namespace SampleMod;

            public partial class SplitPartialModulePatch
            {
                [PatchPostfix]
                private static void Postfix(ref string __result) { } // SPTIL006 (bool vs string) + SPTIL008 (InRaid inlined)
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
            public static class MultiMethodOverrideHarmonyPatches
            {
                [HarmonyPatch(nameof(GameWorld.CleanMethod))]
                [HarmonyPrefix]
                public static void CleanPrefix(int count) { }

                // Method-level [HarmonyPatch] overrides class-level CleanMethod default!
                [HarmonyPatch(nameof(GameWorld.InRaid), MethodType.Getter)]
                [HarmonyPostfix]
                public static void InRaidOverridePostfix(ref bool __result) { } // SPTIL008!
            }

            [HarmonyPatch]
            public static class CustomHarmonyTargetMethodPatch
            {
                [HarmonyTargetMethod]
                private static MethodBase? TargetMethod() =>
                    AccessTools.Method("EFT.GameWorld:TryValidateRef", [typeof(PlayerOwner).MakeByRefType(), typeof(int)]);

                [HarmonyPrefix]
                public static void Prefix(ref PlayerOwner owner, int code) { }
            }

            public sealed class CleanByNativeNameObfuscatedLambdaPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    Il2CppMethods.ByNativeName(typeof(GameWorld), "<Awake>b__22_2");

                [PatchPrefix]
                private static void Prefix() { }
            }

            public sealed class CleanEmptyTypesCtorPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(GameWorld).GetConstructor([typeof(int)]);

                [PatchPostfix]
                private static void Postfix(int seed) { }
            }

            // --- DYNAMIC / UNRESOLVED TARGETS (must skip cleanly with 0 FPs!) ---

            public sealed class DynamicLinqGetMethodsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    PatchConstants.EftTypes
                        .FirstOrDefault(static t => t.Name == "GameWorld")?
                        .GetMethods()
                        .FirstOrDefault(static m => m.Name.StartsWith("Clean", StringComparison.Ordinal));

                [PatchPrefix]
                private static void Prefix(System.Exception anything) { }
            }

            public sealed class DynamicPdmByNativeNamePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    Il2CppMethods.ByNativeName(typeof(GameWorld), "<Show>g__MissingPdmLocal|12_0");

                [PatchPrefix]
                private static void Prefix() { }
            }

            [HarmonyPatch]
            public static class DynamicPluralHarmonyTargetMethodsPatch
            {
                [HarmonyTargetMethods]
                private static IEnumerable<MethodBase> TargetMethods() => Enumerable.Empty<MethodBase>();

                [HarmonyPrefix]
                public static void Prefix(System.Exception anything) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [part1, part2],
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Equal(3, diagnostics.Length);
        Assert.Single(diagnostics, static d => d.Id == "SPTIL006");
        Assert.Equal(2, diagnostics.Count(static d => d.Id == "SPTIL008"));
    }

    [Fact]
    public async Task Sptil006_NonGenericNestedTypeInsideConstructedGenericOuterType_RebindsWithoutCrash()
    {
        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class PublicNestedInGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), nameof(BaseLocalGame<PlayerOwner>.AcceptToken));

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<PlayerOwner>.NestedRaidToken token) { }
            }

            public sealed class PrivateNestedInGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), "PrivateAcceptToken");

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<PlayerOwner>.NestedRaidToken token, PlayerOwner owner) { }
            }

            public sealed class MismatchedNestedInGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(BaseLocalGame<PlayerOwner>), "PrivateAcceptToken");

                [PatchPrefix]
                private static void Prefix(string token, PlayerOwner owner) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var sptil006 = diagnostics.Where(static d => d.Id == "SPTIL006").ToArray();
        Assert.Single(sptil006);
        Assert.Contains("MismatchedNestedInGenericPatch", sptil006[0].GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Sptil006_UnboundPrivateProbeParams_ContainingTypeGenerics_AndMixedHarmonyPatchScopes()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.InteropTypes;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // --- (a) Unbound private-probe parameter types: valid base/interface params must produce 0 SPTIL006 ---

            public sealed class ValidPrivatePayloadBaseParamPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandlePayload");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase __0) { }

                [PatchPostfix]
                private static void Postfix(Il2CppSystem.Object __0) { }
            }

            public sealed class ValidPrivateInterfacePayloadParamPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandleInterfacePayload");

                [PatchPrefix]
                private static void Prefix(IPlayer __0) { }

                [PatchPostfix]
                private static void Postfix(IIl2CppObjectBase __0) { }
            }

            public sealed class ValidPrivatePayloadListParamPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandlePayloadList");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase __0) { }

                [PatchPostfix]
                private static void Postfix(IEnumerable<Il2CppObjectBase> __0) { }
            }

            public sealed class ValidPrivateInternalPayloadParamPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandleInternalPayload");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase __0) { }

                [PatchPostfix]
                private static void Postfix(Il2CppSystem.Object __0) { }
            }

            // Unbound private-probe parameter mismatches must STILL report SPTIL006
            public sealed class BadPrivatePayloadSystemExceptionPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandlePayload");

                [PatchPrefix]
                private static void Prefix(Exception __0) { }
            }

            public sealed class BadPrivatePayloadUnrelatedSiblingPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), "PrivateHandlePayload");

                [PatchPrefix]
                private static void Prefix(PlayerOwner __0) { }
            }

            // --- (b) ContainingType generics: BaseLocalGame<T>.Nested must match cleanly without SPTIL006 FP ---

            public sealed class ValidUnboundGenericNestedTokenPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(BaseLocalGame<>).GetMethod("AcceptToken");

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<PlayerOwner>.NestedRaidToken token) { }
            }

            public sealed class ValidUnboundGenericPrivateNestedTokenPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(BaseLocalGame<>).GetMethod("PrivateAcceptToken");

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<PlayerOwner>.NestedRaidToken token, PlayerOwner owner) { }
            }

            // Mismatched outer ContainingType arg inside generic nested method must STILL report SPTIL006
            public sealed class BadOuterTypeArgNestedGenericPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(BaseLocalGame<PlayerOwner>).GetMethod("AcceptGenericNested");

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<string>.NestedBox<int> box) { }
            }

            // --- (c) Mixed class-level and method-level [HarmonyPatch] scopes ---

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
            public static class MixedScopeHarmonyPatchWithBothDiagnostics
            {
                // Class-level handler targeting GameWorld.HandleError -> must report SPTIL006
                [HarmonyPrefix]
                public static void Prefix(Exception error) { }

                // Method-level override targeting GameWorld.InRaid getter -> must report SPTIL008
                [HarmonyPatch(nameof(GameWorld.InRaid), MethodType.Getter)]
                [HarmonyPostfix]
                public static void InRaidPostfix(ref bool __result) { }
            }

            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.HandleError))]
            public static class MixedScopeCleanHarmonyPatch
            {
                [HarmonyPrefix]
                public static void Prefix(Il2CppSystem.Exception error) { }

                [HarmonyPatch(nameof(GameWorld.CleanMethod))]
                [HarmonyPostfix]
                public static void CleanPostfix(int count) { }
            }

            [HarmonyReversePatch]
            [HarmonyPatch(typeof(GameWorld), nameof(GameWorld.CleanMethod))]
            public static class MixedScopeReversePatchSingleSptil004
            {
                [HarmonyPrefix]
                public static void Prefix(int count) { }

                [HarmonyPatch(nameof(GameWorld.HandleError))]
                [HarmonyPostfix]
                public static void ErrorPostfix(Il2CppSystem.Exception error) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var sptil004 = diagnostics.Where(static d => d.Id == "SPTIL004").ToArray();
        var sptil006 = diagnostics.Where(static d => d.Id == "SPTIL006").ToArray();
        var sptil008 = diagnostics.Where(static d => d.Id == "SPTIL008").ToArray();

        // Class-level [HarmonyReversePatch] is valid in SPT 5.0 IL2CPP and must not emit SPTIL004
        Assert.Empty(sptil004);

        // Exactly 4 SPTIL006 errors (2 bad private payload, 1 bad outer generic arg, 1 mixed-scope class-level Prefix)
        Assert.Equal(4, sptil006.Length);
        Assert.Contains(sptil006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadPrivatePayloadSystemExceptionPatch", StringComparison.Ordinal));
        Assert.Contains(sptil006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadPrivatePayloadUnrelatedSiblingPatch", StringComparison.Ordinal));
        Assert.Contains(sptil006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadOuterTypeArgNestedGenericPatch", StringComparison.Ordinal));
        Assert.Contains(sptil006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MixedScopeHarmonyPatchWithBothDiagnostics", StringComparison.Ordinal));

        // Zero FPs on clean private-probe, unbound nested generic, and clean mixed-scope classes
        foreach (var cleanName in new[]
        {
            "ValidPrivatePayloadBaseParamPatch",
            "ValidPrivateInterfacePayloadParamPatch",
            "ValidPrivatePayloadListParamPatch",
            "ValidUnboundGenericNestedTokenPatch",
            "ValidUnboundGenericPrivateNestedTokenPatch",
            "MixedScopeCleanHarmonyPatch",
        })
        {
            Assert.DoesNotContain(
                sptil006,
                d => d.GetMessage(CultureInfo.InvariantCulture).Contains(cleanName, StringComparison.Ordinal));
        }

        // Method-level sibling in MixedScopeHarmonyPatchWithBothDiagnostics still fires SPTIL008
        Assert.Single(sptil008);
        Assert.Contains("InRaid", sptil008[0].GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Sptil006_TrulyUnboundPrivateProbeMetadataTypes_AllowCompatibleBasesInterfacesAndCovariance_AndRejectMismatches()
    {
        // Emit a valid ECMA-335 interop assembly whose TypeDef MetadataName contains a literal '.' ("Dotted.Payload"),
        // which Roslyn's GetTypeByMetadataName cannot rebind into mainCompilation while privateProbe resolves it on private methods.
        const string dottedInteropSource = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT
            {
                public class Dotted_Payload : Il2CppSystem.Object, IPlayer
                {
                    public Dotted_Payload(IntPtr ptr) : base(ptr) { }
                    public string ProfileId => string.Empty;
                }

                public class DottedHost : Il2CppObjectBase
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                    public DottedHost(IntPtr ptr) : base(ptr) { }

                    private void HandleSingle(Dotted_Payload payload) { _ = NativeMethodInfoPtr_Stub; }
                    private void HandleList(Il2CppSystem.Collections.Generic.List<Dotted_Payload> payloads) { _ = NativeMethodInfoPtr_Stub; }
                    private void HandleArray(Dotted_Payload[] payloads) { _ = NativeMethodInfoPtr_Stub; }
                    private void HandleEnumerable(System.Collections.Generic.IEnumerable<Dotted_Payload> payloads) { _ = NativeMethodInfoPtr_Stub; }
                    private void HandleGrouping(System.Linq.IGrouping<int, Dotted_Payload> grouping) { _ = NativeMethodInfoPtr_Stub; }
                }
            }
            """;

        var baseRefs = AnalyzerTestHarness.CreateModCompilation(
            string.Empty,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]).References;

        var stubCompilation = CSharpCompilation.Create(
            assemblyName: "Assembly-CSharp-Dotted",
            syntaxTrees: [CSharpSyntaxTree.ParseText(dottedInteropSource, new CSharpParseOptions(LanguageVersion.Preview))],
            references: baseRefs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = stubCompilation.Emit(peStream);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var peBytes = peStream.ToArray();
        var replaced = ReplaceAsciiTokenInPlace(peBytes, "Dotted_Payload", "Dotted.Payload");
        Assert.True(replaced > 0, "Expected to patch Dotted_Payload metadata name to Dotted.Payload.");
        var dottedRef = MetadataReference.CreateFromImage(peBytes);

        const string modSource = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.InteropTypes;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // --- VALID COMPATIBLE PATCHES ON UNBOUND PROBE TYPE (must produce 0 SPTIL006) ---

            public sealed class ValidUnboundSingleBaseAndInterfacePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleSingle");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase __0) { }

                [PatchPostfix]
                private static void Postfix(Il2CppSystem.Object __0) { }

                [PatchFinalizer]
                private static Exception? Finalizer(IPlayer __0, Exception __exception) => __exception;
            }

            public sealed class ValidUnboundListBaseAndCovariantEnumerablePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleList");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase __0) { }

                [PatchPostfix]
                private static void Postfix(IEnumerable<Il2CppObjectBase> __0) { }
            }

            public sealed class ValidUnboundArrayCovariancePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleArray");

                [PatchPrefix]
                private static void Prefix(Il2CppObjectBase[] __0) { }

                [PatchPostfix]
                private static void Postfix(IEnumerable<IPlayer> __0) { }
            }

            public sealed class ValidUnboundDirectInterfaceAndValueArgGroupingPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleEnumerable");

                [PatchPrefix]
                private static void Prefix(IEnumerable<Il2CppObjectBase> __0) { }

                [PatchPostfix]
                private static void Postfix(IEnumerable<IPlayer> __0) { }
            }

            public sealed class ValidUnboundGroupingWithIdenticalValueTypeArgPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleGrouping");

                [PatchPrefix]
                private static void Prefix(IGrouping<int, Il2CppObjectBase> __0) { }
            }

            // --- MISMATCHED PATCHES ON UNBOUND PROBE TYPE (must each report SPTIL006) ---

            public sealed class BadUnboundSingleExceptionPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleSingle");

                [PatchPrefix]
                private static void Prefix(Exception __0) { }
            }

            public sealed class BadUnboundSingleSiblingPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleSingle");

                [PatchPrefix]
                private static void Prefix(PlayerOwner __0) { }
            }

            public sealed class BadUnboundInvariantListPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleList");

                [PatchPrefix]
                private static void Prefix(IList<Il2CppObjectBase> __0) { }
            }

            public sealed class BadUnboundArraySiblingPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleArray");

                [PatchPrefix]
                private static void Prefix(PlayerOwner[] __0) { }
            }

            public sealed class BadUnboundGroupingDifferentValueTypeArgPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(DottedHost), "HandleGrouping");

                [PatchPrefix]
                private static void Prefix(IGrouping<long, Il2CppObjectBase> __0) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            modSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value, dottedRef]);

        // Prove non-tautologically that mainCompilation cannot bind EFT.Dotted.Payload via GetTypeByMetadataName
        Assert.Null(compilation.GetTypeByMetadataName("EFT.Dotted.Payload"));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.All(diagnostics, static d => Assert.Equal("SPTIL006", d.Id));
        Assert.Equal(5, diagnostics.Length);
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadUnboundSingleExceptionPatch", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadUnboundSingleSiblingPatch", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadUnboundInvariantListPatch", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadUnboundArraySiblingPatch", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadUnboundGroupingDifferentValueTypeArgPatch", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil007_CoexistenceNarrowing_SkipsFieldAccessorsWhenDeferred_AndKeepsSyntheticOverloads(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string modSource = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // Synthetic [OverloadResolutionPriority(-1)] overload — MUST stay active in all modes
            public sealed class SyntheticOverloadPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.RunCallback), new[] { typeof(Action) });

                [PatchPrefix]
                private static void Prefix() { }
            }

            // Generated IL2CPP field accessor (NativeFieldInfoPtr_SomeField) — skipped in deferred mode (SPT0010)
            public sealed class FieldAccessorPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.SomeField));

                [PatchPrefix]
                private static void Prefix() { }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { modSource, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { modSource };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil007 = diagnostics.Where(static d => d.Id == "SPTIL007").ToArray();
        Assert.Contains(
            sptil007,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OverloadResolutionPriority(-1)", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Single(sptil007);
            Assert.DoesNotContain(
                sptil007,
                static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("field accessor", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(2, sptil007.Length);
            Assert.Contains(
                sptil007,
                static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("field accessor", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("full", true, false)]
    [InlineData("auto", true, true)]
    [InlineData("auto", false, false)]
    public async Task Sptil007_HollowedGameLibsFieldAccessorAttribute_DetectedWithoutNativeFieldInfoPtr(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string hollowedGameLibsStubSource = """
            using System;
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace Il2CppInterop.Common.Attributes
            {
                [AttributeUsage(AttributeTargets.Property | AttributeTargets.Method)]
                public sealed class FieldAccessorAttribute : Attribute { }
            }

            namespace EFT.InventoryLogic.Operations
            {
                // Hollowed ref-assembly style: zero NativeFieldInfoPtr_* fields, marked only with [FieldAccessor]
                public class CommandWithOwner : Il2CppSystem.Object
                {
                    public CommandWithOwner(IntPtr ptr) : base(ptr) { }

                    [FieldAccessor]
                    public string FromOwner
                    {
                        get => throw null!;
                        set => throw null!;
                    }

                    public string RealNativeProperty
                    {
                        get => throw null!;
                        set => throw null!;
                    }
                }
            }
            """;

        var hollowedRef = AnalyzerTestHarness.CompileInteropStubReference(
            "HollowedGameLibsFieldAccessorStub",
            hollowedGameLibsStubSource);

        const string modSource = """
            using System.Reflection;
            using EFT.InventoryLogic.Operations;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class HollowedFieldAccessorGetterPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(CommandWithOwner), nameof(CommandWithOwner.FromOwner));

                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class HollowedFieldAccessorSetterPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertySetter(typeof(CommandWithOwner), nameof(CommandWithOwner.FromOwner));

                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class RealPropertyPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(CommandWithOwner), nameof(CommandWithOwner.RealNativeProperty));

                [PatchPostfix]
                private static void Postfix() { }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { modSource, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { modSource };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [hollowedRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil007 = diagnostics.Where(static d => d.Id == "SPTIL007").ToArray();
        if (expectDeferred)
        {
            Assert.Empty(sptil007);
        }
        else
        {
            Assert.Equal(2, sptil007.Length);
            Assert.Contains(sptil007, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("get_FromOwner", StringComparison.Ordinal));
            Assert.Contains(sptil007, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("set_FromOwner", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task TargetResolver_FoldsTypeOfBaseType_ForPatchSafetyChecks()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class DerivedGameWorld : GameWorld
            {
                public DerivedGameWorld(IntPtr ptr) : base(ptr) { }
            }

            public sealed class BaseTypeInlinedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(DerivedGameWorld).BaseType!, nameof(GameWorld.InRaid));

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            public sealed class BaseTypeSignatureMismatchPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(DerivedGameWorld).BaseType?.GetMethod(nameof(GameWorld.HandleError));

                [PatchPrefix]
                private static void Prefix(System.Exception error) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Contains(diagnostics, static d => d.Id == "SPTIL008" && d.GetMessage(CultureInfo.InvariantCulture).Contains("get_InRaid", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.Id == "SPTIL006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("HandleError", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil008_CountGreaterThanZeroWithZeroDirectCalls_DistinguishesVirtualAndUnityMessageDispatch()
    {
        const string stubSource = """
            using System;
            using Il2CppInterop.Common.Attributes;
            using UnityEngine;

            namespace EFT
            {
                public class InlinedDispatchHost : MonoBehaviour
                {
                    public InlinedDispatchHost(IntPtr ptr) : base(ptr) { }

                    [InlinedInto(new[] { "EFT.DerivedHost.Awake" }, 1, 0, null)]
                    public void Awake() { }

                    [InlinedInto(new[] { "EFT.RaidManager.Tick" }, 1, 0, null)]
                    public virtual void TickVirtual() { }

                    [InlinedInto(new[] { "EFT.RaidManager.Tick" }, 1, 0, null)]
                    public void TickNonVirtual() { }
                }
            }
            """;

        var stubRef = AnalyzerTestHarness.CompileInteropStubReference("InlinedDispatchHostStub", stubSource);

        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class AwakePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(InlinedDispatchHost), nameof(InlinedDispatchHost.Awake));
                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class VirtualPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(InlinedDispatchHost), nameof(InlinedDispatchHost.TickVirtual));
                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class NonVirtualPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(InlinedDispatchHost), nameof(InlinedDispatchHost.TickNonVirtual));
                [PatchPostfix]
                private static void Postfix() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [stubRef]);

        var diagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]))
            .Where(static d => d.Id == "SPTIL008")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(3, diagnostics.Length);
        var awakeMsg = Assert.Single(diagnostics, static m => m.Contains("InlinedDispatchHost.Awake", StringComparison.Ordinal));
        Assert.Contains("Unity message dispatch", awakeMsg, StringComparison.Ordinal);

        var virtualMsg = Assert.Single(diagnostics, static m => m.Contains("InlinedDispatchHost.TickVirtual", StringComparison.Ordinal));
        Assert.Contains("virtual/interface dispatch", virtualMsg, StringComparison.OrdinalIgnoreCase);

        var nonVirtualMsg = Assert.Single(diagnostics, static m => m.Contains("InlinedDispatchHost.TickNonVirtual", StringComparison.Ordinal));
        Assert.Contains("(0 direct native calls)", nonVirtualMsg, StringComparison.Ordinal);
        Assert.DoesNotContain("virtual/interface dispatch", nonVirtualMsg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Unity message dispatch", nonVirtualMsg, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil007_PositiveOverloadPriority_FlagsGeneratedWrappers_AndSkipsModSubclasses()
    {
        const string stubSource = """
            using System;
            using System.Runtime.CompilerServices;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
                internal sealed class OverloadResolutionPriorityAttribute : Attribute
                {
                    public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;
                    public int Priority { get; }
                }
            }

            namespace EFT
            {
                public class CompositeDisposable : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
                    public CompositeDisposable(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_AddDisposable;

                    public void AddDisposable(Il2CppSystem.Action destroy) { }

                    [OverloadResolutionPriority(1)]
                    public void AddDisposable(Action destroy) { }
                }
            }
            """;

        var stubRef = AnalyzerTestHarness.CompileInteropStubReference("PositivePriorityStub", stubSource);

        const string source = """
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.InteropTypes;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class ModManagedSubclass : CompositeDisposable
            {
                public ModManagedSubclass(IntPtr ptr) : base(ptr) { }

                [OverloadResolutionPriority(1)]
                public void ModManagedHelper(Action cb) => cb();
            }

            public sealed class BadPositivePriorityPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(CompositeDisposable), nameof(CompositeDisposable.AddDisposable), [typeof(Action)]);

                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class CleanUnqualifiedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(CompositeDisposable), nameof(CompositeDisposable.AddDisposable));

                [PatchPostfix]
                private static void Postfix() { }
            }

            public sealed class CleanModSubclassPositivePriorityPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(ModManagedSubclass), nameof(ModManagedSubclass.ModManagedHelper), [typeof(Action)]);

                [PatchPostfix]
                private static void Postfix() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [stubRef]);

        var diags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]))
            .Where(static d => d.Id == "SPTIL007")
            .ToArray();

        var hit = Assert.Single(diags);
        Assert.Contains("[OverloadResolutionPriority(1)]", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("CompositeDisposable.AddDisposable", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetResolver_GenericStaticHelpersAndGuardThrows_ResolveRealTrapsAndPreserveMissingOrDynamicSafety()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            internal static class HelperTargets
            {
                public static MethodBase Target<T>(string name)
                {
                    var method = AccessTools.Method(typeof(T), name);
                    if (method is null)
                    {
                        throw new InvalidOperationException($"Missing {typeof(T).Name}.{name}");
                    }
                    return method;
                }

                public static MethodBase OuterGetter<T>(string propName) => InnerGetter<T>(propName);

                private static MethodBase InnerGetter<T>(string propName)
                {
                    var method = AccessTools.PropertyGetter(typeof(T), propName);
                    if (method != null)
                    {
                        return method;
                    }
                    throw new InvalidOperationException("Missing getter");
                }

                public static MethodBase RuntimeFlagThrow<T>(string name, bool enabled)
                {
                    var method = AccessTools.Method(typeof(T), name);
                    if (!enabled)
                    {
                        throw new InvalidOperationException("Disabled");
                    }
                    return method!;
                }
            }

            internal static class GenericClassHelper<T>
            {
                public static MethodBase FindGetter(string propName) => AccessTools.PropertyGetter(typeof(T), propName)!;
            }

            // 1. Generic static helper + if (method is null) throw -> catches SPTIL009 on BaseLocalGame<PlayerOwner>.AcceptToken
            public sealed class GenericHelperGenericDetourPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    HelperTargets.Target<BaseLocalGame<PlayerOwner>>(nameof(BaseLocalGame<PlayerOwner>.AcceptToken));

                [PatchPrefix]
                private static void Prefix(BaseLocalGame<PlayerOwner>.NestedRaidToken token) { }
            }

            // 2. Nested generic helper + inverted if (method != null) return method; throw -> catches SPTIL008 on GameWorld.InRaid
            public sealed class NestedGenericHelperInlinedGetterPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    HelperTargets.OuterGetter<GameWorld>(nameof(GameWorld.InRaid));

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            // 3. Generic declaring-type helper -> catches SPTIL008 on GameWorld.InRaid
            public sealed class GenericClassHelperInlinedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    GenericClassHelper<GameWorld>.FindGetter(nameof(GameWorld.InRaid));

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            // 4. Unrelated runtime-flag throw must still degrade safely (0 FPs)
            public sealed class RuntimeFlagGuardPatch : ModulePatch
            {
                private static bool _flag;

                protected override MethodBase? GetTargetMethod() =>
                    HelperTargets.RuntimeFlagThrow<GameWorld>(nameof(GameWorld.CleanMethod), _flag);

                [PatchPrefix]
                private static void Prefix(System.Exception anything) { }
            }

            // 5. Missing target through Target<T> must NOT match a bogus method (0 FPs)
            public sealed class MissingTargetGenericHelperPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    HelperTargets.Target<GameWorld>("DoesNotExist");

                [PatchPrefix]
                private static void Prefix(System.Exception anything) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.Single(diagnostics, static d => d.Id == "SPTIL009");
        Assert.Equal(2, diagnostics.Count(static d => d.Id == "SPTIL008"));
        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL006");
    }

    [Fact]
    public async Task TargetResolver_TakenReturnNullGuardDoesNotFallThrough_AndUntakenReturnNullGuardResolves()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // 1. Taken 'if (x == null) return null;' MUST stop immediately and NOT fall through to InRaid (0 SPTIL008)
            public sealed class TakenReturnNullGuardPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod()
                {
                    Type? missing = null;
                    if (missing == null)
                    {
                        return null;
                    }

                    return AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.InRaid));
                }

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            // 2. Untaken 'if (m == null) return null;' resolves cleanly and catches SPTIL008 on GameWorld.InRaid
            public sealed class UntakenReturnNullGuardPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod()
                {
                    var method = AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.InRaid));
                    if (method is null)
                    {
                        return null;
                    }

                    return method;
                }

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        var sptil008 = Assert.Single(diagnostics, static d => d.Id == "SPTIL008");
        var diagLine = sptil008.Location.GetLineSpan().StartLinePosition.Line;
        var untakenClassLine = source.Split('\n')
            .Select(static (text, idx) => (text, idx))
            .Single(static x => x.text.Contains("class UntakenReturnNullGuardPatch", StringComparison.Ordinal))
            .idx;
        Assert.True(diagLine > untakenClassLine);
    }

    private static int ReplaceAsciiTokenInPlace(byte[] buffer, string search, string replacement)
    {
        var needle = Encoding.ASCII.GetBytes(search);
        var subst = Encoding.ASCII.GetBytes(replacement);
        Assert.Equal(needle.Length, subst.Length);

        var count = 0;
        for (var i = 0; i <= buffer.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (buffer[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                Buffer.BlockCopy(subst, 0, buffer, i, subst.Length);
                count++;
                i += needle.Length - 1;
            }
        }

        return count;
    }
}
