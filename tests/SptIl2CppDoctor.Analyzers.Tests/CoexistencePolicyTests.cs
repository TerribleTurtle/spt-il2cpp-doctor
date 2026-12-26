using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using SptIl2CppDoctor.CodeFixes;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class CoexistencePolicyTests
{
    private static readonly string[] TenDeferredRuleIds =
    [
        "SPTIL004",
        "SPTIL005",
        "SPTIL006",
        "SPTIL008",
        "SPTIL009",
        "SPTIL010",
        "SPTIL011",
        "SPTIL014",
        "SPTIL019",
        "SPTIL020",
    ];

    private static readonly string[] AlwaysActiveUniqueRuleIds =
    [
        "SPTIL002",
        "SPTIL003",
        "SPTIL012",
        "SPTIL015",
        "SPTIL023",
        "SPTIL026",
        "SPTIL027",
        "SPTIL028",
        "SPTIL029",
        "SPTIL030",
    ];

    private const string CoexistenceInteropStubSource = """
        using System;
        using System.Runtime.CompilerServices;
        using Il2CppInterop.Common.Attributes;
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

        namespace SPTushonka.Reflection.Patching
        {
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchTranspilerAttribute : Attribute { }
        }

        namespace SPTushonka.Reflection.Il2Cpp
        {
            public static class MainThread
            {
                public static Il2CppThreadScope AttachToIl2Cpp() => default;

                public readonly struct Il2CppThreadScope : IDisposable
                {
                    public void Dispose() { }
                }
            }
        }

        namespace EFT
        {
            public class NativeConstructorItem : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr__ctor = new IntPtr(1);
                public NativeConstructorItem(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr__ctor;
                public NativeConstructorItem(int id) : base(IntPtr.Zero) => _ = id;
            }

            public sealed class MongoID : Il2CppSystem.ValueType
            {
                public MongoID(IntPtr ptr) : base(ptr) { }
                public ulong _counter { get; set; }
                public MongoID Clone() => new MongoID(IntPtr.Zero);
            }

            public class CompositeDisposable : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Add = new IntPtr(1);
                public CompositeDisposable(IntPtr ptr) : base(ptr) { }
                public void AddDisposable(Il2CppSystem.Action destroy) => _ = NativeMethodInfoPtr_Add;
                public T AddDisposable<T>(T disposable) => disposable;
            }

            public interface ISampleNativeInterface : IIl2CppObjectBase { }

            public class Player : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeMethodInfoPtr_Init = new IntPtr(1);
                public Player(IntPtr ptr) : base(ptr) { }

                public void Init() => _ = NativeMethodInfoPtr_Init;

                [InlinedInto(new[] { "EFT.Player.Update" }, 2, 0, null)]
                public void InlinedCheck() { }

                public void GenericStep<T>(T item) => _ = item;

                public void SendNativeTag(Il2CppSystem.Object tag) => _ = tag;

                [OverloadResolutionPriority(-1)]
                public void SendNativeTag(string tag) => _ = tag;

                public int OverlapSphereNonAlloc(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int> results) => results.Length;

                public void TakeNativeObject(Il2CppSystem.Object obj) => _ = obj;
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> CoexistenceInteropRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("CoexistenceInteropStubs", CoexistenceInteropStubSource));

    private const string CoexistenceModPrimarySource = """
        using System;
        using System.Collections.Generic;
        using System.Reflection;
        using BepInEx;
        using BepInEx.Unity.IL2CPP;
        using EFT;
        using HarmonyLib;
        using Il2CppInterop.Runtime.Injection;
        using SPTushonka.Reflection.Il2Cpp;
        using SPTushonka.Reflection.Patching;
        using UnityEngine;

        namespace CoexistenceProbeMod;

        // SPTIL001 (resolved Mono BaseUnityPlugin stays active in deferred mode because upstream SPT0304 fires only when unresolved)
        [BepInPlugin("com.author.legacy", "LegacyMono", "1.0.0")]
        public sealed class LegacyMonoPlugin : BaseUnityPlugin
        {
        }

        // SPTIL002 + SPTIL003 + SPTSUP01 (unique, never deferred)
        [BepInPlugin("com.author.active", "ActiveIl2Cpp", "1.0.0")]
        [BepInDependency("com.SPT.Core", "5.0.0")]
        public sealed class ActiveIl2CppPlugin : BasePlugin
        {
            public override void Load() { }
            private void Awake() { }
        }

        // SPTIL004 (deferred: HarmonyTranspiler + removed PatchTranspiler)
        [HarmonyPatch(typeof(Player), nameof(Player.Init))]
        public static class BadHarmonyTranspilerPatch
        {
            [HarmonyTranspiler]
            public static IEnumerable<object> Transpiler(IEnumerable<object> instructions) => instructions;
        }

        public sealed class BadRemovedSptTranspilerPatch : ModulePatch
        {
            protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

            [PatchTranspiler]
            private static IEnumerable<object> PatchTranspiler(IEnumerable<object> instructions) => instructions;
        }

        // SPTIL005 + SPTIL006 + SPTSUP02 (005 & 006 deferred; SPTSUP02 never deferred)
        public sealed class BadFieldAndVoidResultPatch : ModulePatch
        {
            protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

            [PatchPostfix]
            private static void Postfix(int ___hiddenHealth, int __result)
            {
                _ = ___hiddenHealth;
                _ = __result;
            }
        }

        // SPTIL008 (deferred)
        public sealed class BadInlinedTargetPatch : ModulePatch
        {
            protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.InlinedCheck));

            [PatchPrefix]
            private static bool Prefix() => true;
        }

        // SPTIL009 (deferred)
        public sealed class BadGenericTargetPatch : ModulePatch
        {
            protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.GenericStep));

            [PatchPrefix]
            private static bool Prefix() => true;
        }

        // SPTIL010 (deferred) + SPTIL012 & SPTSUP02 (unique, never deferred)
        public sealed class MissingPtrCtorAndBadCallback : MonoBehaviour
        {
            public MissingPtrCtorAndBadCallback(int tag)
                : base(ClassInjector.DerivedConstructorPointer<MissingPtrCtorAndBadCallback>())
            {
                ClassInjector.DerivedConstructorBody(this);
                _ = tag;
            }

            private void LateUpdate() { }

            private System.Threading.Tasks.Task Update() => System.Threading.Tasks.Task.CompletedTask;
        }

        // SPTIL011 + local SPTIL020 (both deferred)
        public sealed class MissingBodyAndInvokeBase : NativeConstructorItem
        {
            public MissingBodyAndInvokeBase(IntPtr ptr) : base(ptr) { }

            public MissingBodyAndInvokeBase(int id)
                : base(ClassInjector.DerivedConstructorPointer<MissingBodyAndInvokeBase>())
            {
                _ = id;
            }
        }

        // Cross-file CompilationEnd SPTIL020 (deferred)
        public sealed class CrossFileMissingBodyDerived : CrossFileMissingBodyBase
        {
            public CrossFileMissingBodyDerived(IntPtr ptr) : base(ptr) { }

            public CrossFileMissingBodyDerived(string tag)
                : base(ClassInjector.DerivedConstructorPointer<CrossFileMissingBodyDerived>(), tag)
            {
            }
        }

        // SPTIL007 ([OverloadResolutionPriority(-1)] synthetic wrapper — stays active in deferred mode)
        public sealed class SyntheticOverloadTargetPatch : ModulePatch
        {
            protected override MethodBase? GetTargetMethod() =>
                typeof(Player).GetMethod(nameof(Player.SendNativeTag), new[] { typeof(string) });

            [PatchPrefix]
            private static bool Prefix() => true;
        }

        // SPTIL017 (ZeroOrDefaultIntPtr base pointer — stays active in deferred mode)
        public sealed class ZeroPointerBaseBehaviour : MonoBehaviour
        {
            public ZeroPointerBaseBehaviour(IntPtr ptr) : base(ptr) { }

            public ZeroPointerBaseBehaviour() : base(IntPtr.Zero) { }
        }

        // SPTIL014 (deferred to SPT0106) + SPTIL015/023/026-029 (unique, never deferred) + SPTIL019 (deferred)
        public static class RuntimeFootgunAndThreadScopeTriggers
        {
            public static void Execute(CompositeDisposable ui, MongoID sourceId, Player player, ISampleNativeInterface left, ISampleNativeInterface right)
            {
                ui.AddDisposable(() => { });

                var aliasedCopy = sourceId;
                aliasedCopy._counter = 99UL;

                MainThread.AttachToIl2Cpp();

                var managedBuffer = new int[4];
                _ = player.OverlapSphereNonAlloc(managedBuffer);
                _ = new System.Runtime.CompilerServices.ConditionalWeakTable<Player, string>();
                _ = typeof(Player).GetMethod(nameof(Player.TakeNativeObject), new[] { typeof(object) });
                _ = left == right;
            }

            public static async System.Threading.Tasks.Task AwaitIl2CppTask(Il2CppSystem.Threading.Tasks.Task task)
            {
                await task;
            }
        }

        // SPTIL030 (unique, never deferred)
        public sealed class GenericManagedIl2CppBehaviour<T> : MonoBehaviour
        {
            public GenericManagedIl2CppBehaviour(IntPtr ptr) : base(ptr) { }
        }
        """;

    private const string CoexistenceModSecondaryBaseSource = """
        using System;

        namespace CoexistenceProbeMod;

        public abstract class CrossFileMissingBodyBase : Il2CppSystem.Object
        {
            protected CrossFileMissingBodyBase(IntPtr ptr) : base(ptr) { }

            protected CrossFileMissingBodyBase(IntPtr ptr, string tag) : base(ptr)
            {
                _ = tag;
            }
        }
        """;

    private static ImmutableArray<DiagnosticAnalyzer> CreateAnalyzersUnderTest(bool includeSuppressorStubs = false)
    {
        var list = new List<DiagnosticAnalyzer>
        {
            new PluginLifecycleAnalyzer(),
            new BepInDependencyAnalyzer(),
            new HarmonyPatchSafetyAnalyzer(),
            new ClassInjectionAnalyzer(),
            new AddDisposableAnalyzer(),
            new Il2CppValueTypeMutationAnalyzer(),
            new Il2CppThreadScopeAnalyzer(),
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppOutBufferArrayAnalyzer(),
            new Il2CppConditionalWeakTableAnalyzer(),
            new Il2CppReflectionTypeArrayAnalyzer(),
            new Il2CppInterfaceEqualityAnalyzer(),
        };

        if (includeSuppressorStubs)
        {
            list.Add(new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer());
            list.Add(new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer());
            list.Add(new BepInExPluginBaseSuppressor());
            list.Add(new Il2CppUnusedMemberSuppressor());
        }

        return [.. list];
    }

    private static CSharpCompilation CreateProbeCompilation(
        bool includeUpstreamGameClassAttribute,
        IEnumerable<string>? additionalSources = null,
        IEnumerable<MetadataReference>? additionalReferences = null)
    {
        var sources = new List<string> { CoexistenceModPrimarySource, CoexistenceModSecondaryBaseSource };
        if (includeUpstreamGameClassAttribute)
        {
            sources.Add(AnalyzerTestHarness.UpstreamGameClassAttributesStubSource);
        }

        if (additionalSources is not null)
        {
            sources.AddRange(additionalSources);
        }

        var refs = new List<MetadataReference> { CoexistenceInteropRef.Value, Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value };
        if (additionalReferences is not null)
        {
            refs.AddRange(additionalReferences);
        }

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: true,
            extraReferences: refs);

        var compilerErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.Empty(compilerErrors);

        return compilation;
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    [InlineData("", false, false)]
    [InlineData("   ", true, true)]
    [InlineData("auto", false, false)]
    [InlineData("  Auto  ", true, true)]
    [InlineData("full", false, false)]
    [InlineData("  FULL  ", true, false)]
    [InlineData("defer", false, true)]
    [InlineData("  Defer  ", true, true)]
    [InlineData("unknown-mode", false, false)]
    [InlineData("unknown-mode", true, true)]
    public async Task CoexistenceMode_Matrix_ControlsTenOverlappingRules_WhilePreservingFiveUniqueRulesAndSuppressors(
        string? rawModeValue,
        bool hasUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        var compilation = CreateProbeCompilation(includeUpstreamGameClassAttribute: hasUpstreamGameClassAttribute);
        var globalOptions = rawModeValue is null
            ? null
            : AnalyzerTestHarness.CreateCoexistenceGlobalOptions(rawModeValue);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            CreateAnalyzersUnderTest(includeSuppressorStubs: true),
            reportSuppressedDiagnostics: false,
            globalOptions: globalOptions);

        var emittedIds = diagnostics.Select(static d => d.Id).ToHashSet(StringComparer.Ordinal);

        if (expectDeferred)
        {
            foreach (var deferredId in TenDeferredRuleIds)
            {
                Assert.DoesNotContain(deferredId, emittedIds);
            }
        }
        else
        {
            foreach (var deferredId in TenDeferredRuleIds)
            {
                Assert.Contains(deferredId, emittedIds);
            }

            // Both local and CompilationEnd cross-file SPTIL020 diagnostics fire when not deferred
            Assert.Equal(2, diagnostics.Count(static d => d.Id == "SPTIL020"));
        }

        // All unique always-active rules (including SPTIL026-SPTIL030) NEVER defer in any mode
        foreach (var uniqueId in AlwaysActiveUniqueRuleIds)
        {
            Assert.Contains(uniqueId, emittedIds);
        }

        // Narrowed gap-filling rules stay active in every mode:
        // - SPTIL001 on resolved BaseUnityPlugin (upstream SPT0304 fires only when BaseUnityPlugin is unresolved)
        // - SPTIL007 on synthetic [OverloadResolutionPriority(-1)] wrapper
        // - SPTIL017 on ZeroOrDefaultIntPtr base pointer
        Assert.Contains("SPTIL001", emittedIds);
        Assert.Contains("SPTIL007", emittedIds);
        Assert.Contains("SPTIL017", emittedIds);

        // SPTSUP01 and SPTSUP02 remain active in every mode:
        // - ActiveIl2CppPlugin's BepInEx002 is suppressed (0 BepInEx002 diagnostics remain)
        // - BadFieldAndVoidResultPatch.Postfix and MissingPtrCtorAndBadCallback.LateUpdate IDE0051 are suppressed,
        //   while non-callback private methods (ActiveIl2CppPlugin.Awake) stay unsuppressed
        Assert.DoesNotContain(diagnostics, static d => d.Id == "BepInEx002");
        var remainingIde0051Messages = diagnostics
            .Where(static d => d.Id == "IDE0051")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();
        Assert.Contains(remainingIde0051Messages, static m => m.Contains("ActiveIl2CppPlugin.Awake", StringComparison.Ordinal));
        Assert.DoesNotContain(remainingIde0051Messages, static m => m.Contains("BadFieldAndVoidResultPatch.Postfix", StringComparison.Ordinal));
        Assert.DoesNotContain(remainingIde0051Messages, static m => m.Contains("MissingPtrCtorAndBadCallback.LateUpdate", StringComparison.Ordinal));

        // Verify single-file IDE semantic analysis also respects deferral on SPTIL020
        var withAnalyzers = compilation.WithAnalyzers(
            [new ClassInjectionAnalyzer()],
            new CompilationWithAnalyzersOptions(
                options: AnalyzerTestHarness.CreateAnalyzerOptions(globalOptions),
                onAnalyzerException: null,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false));
        var primarySemanticModel = compilation.GetSemanticModel(compilation.SyntaxTrees[0]);
        var semanticDiags = await withAnalyzers.GetAnalyzerSemanticDiagnosticsAsync(
            primarySemanticModel,
            filterSpan: null,
            CancellationToken.None);

        if (expectDeferred)
        {
            Assert.DoesNotContain(semanticDiags, static d => d.Id is "SPTIL010" or "SPTIL011" or "SPTIL020");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL012");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL030");
        }
        else
        {
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL010");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL011");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL020");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL012");
            Assert.Contains(semanticDiags, static d => d.Id == "SPTIL030");
        }
    }

    [Fact]
    public async Task AutoMode_IgnoresWrongNamespaceGameClass_AndEmbeddedAttributeInInternalsVisibleToDependency()
    {
        const string wrongNamespaceAttrSource = """
            namespace CustomVendor.GameClasses
            {
                [System.AttributeUsage(System.AttributeTargets.Class)]
                public sealed class GameClassAttribute : System.Attribute { }
            }
            """;

        const string upstreamBuiltDependencyWithIvt = """
            using System.Runtime.CompilerServices;

            [assembly: InternalsVisibleTo("SampleClientMod")]

            namespace Microsoft.CodeAnalysis
            {
                internal sealed partial class EmbeddedAttribute : System.Attribute { }
            }

            namespace SPTushonka.GameClasses
            {
                [Microsoft.CodeAnalysis.Embedded]
                [System.AttributeUsage(System.AttributeTargets.Class, Inherited = false)]
                internal sealed class GameClassAttribute : System.Attribute { }
            }
            """;

        var ivtDependencyRef = AnalyzerTestHarness.CompileInteropStubReference(
            "UpstreamBuiltHelperMod",
            upstreamBuiltDependencyWithIvt);

        var compilation = CreateProbeCompilation(
            includeUpstreamGameClassAttribute: false,
            additionalSources: [wrongNamespaceAttrSource],
            additionalReferences: [ivtDependencyRef]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            CreateAnalyzersUnderTest());

        var emittedIds = diagnostics.Select(static d => d.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var deferredId in TenDeferredRuleIds)
        {
            Assert.Contains(deferredId, emittedIds);
        }
    }

    [Fact]
    public async Task CodeFixes_OfferZeroCompetingLightbulbsForDeferredRules_WorkInFullMode_AndKeepUniqueFixesActiveWhenDeferred()
    {
        const string sptil010And020Source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            public sealed class MissingCtorAndBodyBehaviour : MonoBehaviour
            {
                public MissingCtorAndBodyBehaviour(int tag)
                    : base(ClassInjector.DerivedConstructorPointer<MissingCtorAndBodyBehaviour>())
                {
                    _ = tag;
                }
            }
            """;

        const string sptil019Source = """
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class WorkerHelper
            {
                private static int _counter;

                public static void Run()
                {
                    MainThread.AttachToIl2Cpp();
                    _counter++;
                }
            }
            """;

        const string sptil003UniqueSource = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.SPT.Core", "5.0.0")]
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var autoOptions = AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto");
        var deferOptions = AnalyzerTestHarness.CreateCoexistenceGlobalOptions("defer");
        var fullOptions = AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full");

        // 1. Auto mode with upstream GameClassAttribute present: zero diagnostics and zero offered CodeActions for SPTIL010, SPTIL019, SPTIL020
        var (diags010Auto, actions010Auto) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil010And020Source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: autoOptions);
        Assert.Empty(diags010Auto);
        Assert.Empty(actions010Auto);

        var (diags020Auto, actions020Auto) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil010And020Source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: autoOptions);
        Assert.Empty(diags020Auto);
        Assert.Empty(actions020Auto);

        var (diags019Auto, actions019Auto) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil019Source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: autoOptions);
        Assert.Empty(diags019Auto);
        Assert.Empty(actions019Auto);

        // 2. Explicit defer mode without GameClassAttribute: zero diagnostics and zero offered CodeActions for SPTIL010, SPTIL019, SPTIL020
        var (diags010Defer, actions010Defer) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil010And020Source],
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: deferOptions);
        Assert.Empty(diags010Defer);
        Assert.Empty(actions010Defer);

        var (diags019Defer, actions019Defer) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil019Source],
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: deferOptions);
        Assert.Empty(diags019Defer);
        Assert.Empty(actions019Defer);

        // 3. Full mode WITH GameClassAttribute present: ungated SPTIL010, SPTIL019, SPTIL020 CodeFixes apply cleanly
        var fixed010Full = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil010And020Source,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: fullOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("public MissingCtorAndBodyBehaviour(IntPtr ptr) : base(ptr)", fixed010Full, StringComparison.Ordinal);

        var fixed020Full = await CodeFixTestHarness.ApplySingleFixAsync(
            fixed010Full,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: fullOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("ClassInjector.DerivedConstructorBody(this);", fixed020Full, StringComparison.Ordinal);

        var fixed019Full = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil019Source,
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: fullOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("using var", fixed019Full, StringComparison.Ordinal);

        // 4. Deferred SPTIL014 (upstream SPT0106) offers zero competing lightbulbs in auto/defer and applies cleanly in full mode
        const string sptil014Source = """
            using EFT;

            namespace SampleMod;

            public static class DisposableHelper
            {
                public static void Bind(CompositeDisposable ui)
                {
                    ui.AddDisposable(() => { });
                }
            }
            """;

        var (diags014Auto, actions014Auto) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil014Source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: autoOptions);
        Assert.Empty(diags014Auto);
        Assert.Empty(actions014Auto);

        var (diags014Defer, actions014Defer) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [sptil014Source],
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: deferOptions);
        Assert.Empty(diags014Defer);
        Assert.Empty(actions014Defer);

        var fixed014Full = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil014Source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [CoexistenceInteropRef.Value],
            globalOptions: fullOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("(Il2CppSystem.Action)", fixed014Full, StringComparison.Ordinal);

        // 5. Unique rule CodeFix (SPTIL003) applies cleanly even in defer mode with GameClassAttribute present
        var fixed003Defer = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil003UniqueSource,
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider(),
            globalOptions: deferOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("\"com.sptushonka.core\"", fixed003Defer, StringComparison.Ordinal);
        Assert.Contains("\">=5.0.0\"", fixed003Defer, StringComparison.Ordinal);

        // 6. Unique rule CodeFix (SPTIL022) stays active and applies cleanly in auto and defer modes
        const string sptil022UniqueSource = """
            using BepInEx.Bootstrap;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            public static class LegacyChainloaderCompat
            {
                public static bool HasOther() => Chainloader.PluginInfos.ContainsKey("com.other.mod");
            }
            """;

        var fixed022Defer = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil022UniqueSource,
            new PluginLifecycleAnalyzer(),
            new LegacyChainloaderCodeFixProvider(),
            globalOptions: deferOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("IL2CPPChainloader.Instance.Plugins.ContainsKey(\"com.other.mod\")", fixed022Defer, StringComparison.Ordinal);

        // 7. Unique rule CodeFix (SPTIL023) stays active and applies cleanly in auto and defer modes
        const string sptil023UniqueSource = """
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class BareIl2CppAwaitCompat
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task task) => await task;
            }
            """;

        var fixed023Defer = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil023UniqueSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value],
            globalOptions: deferOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("await task.AsManaged();", fixed023Defer, StringComparison.Ordinal);

        // 8. Unique rule CodeFix (SPTIL024) stays active and applies cleanly in auto and defer modes
        const string sptil024UniqueSource = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class IncompleteInterfaceCompat : MonoBehaviour
            {
                public IncompleteInterfaceCompat(IntPtr p) : base(p) { }
            }
            """;

        var fixed024Defer = await CodeFixTestHarness.ApplySingleFixAsync(
            sptil024UniqueSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubRef.Value],
            globalOptions: deferOptions,
            extraSources: [AnalyzerTestHarness.UpstreamGameClassAttributesStubSource]);
        Assert.Contains("[Il2CppImplements(typeof(IPointerClickHandler), typeof(IEventSystemHandler))]", fixed024Defer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil001_CoexistenceNarrowing_DefersUnresolvedBaseUnityPlugin_AndKeepsResolvedBaseUnityPlugin(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectUnresolvedDeferred)
    {
        const string source = """
            using BepInEx;

            namespace SampleMod;

            [BepInPlugin("com.author.legacy", "LegacyMono", "1.0.0")]
            public sealed class LegacyMonoPlugin : BaseUnityPlugin
            {
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        // 1. Unresolved BaseUnityPlugin (standard SPT 5.0 project without Mono BepInEx ref) -> deferred to upstream SPT0304
        var unresolvedCompilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: false);

        var unresolvedDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            unresolvedCompilation,
            [new PluginLifecycleAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        if (expectUnresolvedDeferred)
        {
            Assert.DoesNotContain(unresolvedDiags, static d => d.Id == "SPTIL001");
        }
        else
        {
            Assert.Contains(unresolvedDiags, static d => d.Id == "SPTIL001");
        }

        // 2. Resolved BaseUnityPlugin (dual-referenced Mono + IL2CPP project) -> upstream SPT0304 skips, so SPTIL001 stays active in ALL modes
        var resolvedCompilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: true);

        var resolvedDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            resolvedCompilation,
            [new PluginLifecycleAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Contains(resolvedDiags, static d => d.Id == "SPTIL001");
    }

    [Fact]
    public async Task UnresolvedPatchReverse_Sptil004_DefersInDetectedAutoAndDefer_AndFiresInFullAndUndetectedAuto()
    {
        const string unresolvedPatchReverseSource = """
            using System.Reflection;
            using EFT;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class UnresolvedReverseModulePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

                [PatchReverse]
                private static void ReverseStub() { }
            }
            """;

        var withUpstreamAttr = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [unresolvedPatchReverseSource, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [CoexistenceInteropRef.Value]);

        var withoutUpstreamAttr = AnalyzerTestHarness.CreateModCompilation(
            unresolvedPatchReverseSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [CoexistenceInteropRef.Value]);

        var autoDetectedDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            withUpstreamAttr,
            [new HarmonyPatchSafetyAnalyzer()]);
        Assert.DoesNotContain(autoDetectedDiags, static d => d.Id == "SPTIL004");

        var deferDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            withoutUpstreamAttr,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("defer"));
        Assert.DoesNotContain(deferDiags, static d => d.Id == "SPTIL004");

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            withUpstreamAttr,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));
        Assert.Contains(fullDiags, static d => d.Id == "SPTIL004");

        var autoUndetectedDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            withoutUpstreamAttr,
            [new HarmonyPatchSafetyAnalyzer()]);
        Assert.Contains(autoUndetectedDiags, static d => d.Id == "SPTIL004");
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil025_CoexistenceNarrowing_KeepsBaseAndInterfaceLists_AndDefersOperationsToSpt0106(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectOperationsDeferred)
    {
        const string source = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public enum ECoexistCustomAction
            {
                Toggle = 1,
            }

            public sealed class CoexistInteractions : ContextInteractions<CoexistInteractions.ENestedAction>
            {
                public CoexistInteractions(IntPtr ptr) : base(ptr) { }

                public enum ENestedAction
                {
                    Run = 1,
                }
            }

            public sealed class CoexistInterfaceImpl : Il2CppSystem.Object, IGeneratedGenericInterface<ECoexistCustomAction>
            {
                public CoexistInterfaceImpl(IntPtr ptr) : base(ptr) { }
                public void Handle(ECoexistCustomAction action) => _ = action;
            }

            public static class CoexistOperations
            {
                public static void Execute()
                {
                    _ = new Il2CppGenericBox<ECoexistCustomAction>();
                    _ = Il2CppGenericBox<ECoexistCustomAction>.DefaultValue;
                    Il2CppGenericBox<ECoexistCustomAction>.Touch();
                    GeneratedHelper.Process<ECoexistCustomAction>();
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericCustomEnumAnalyzerTests.Il2CppGenericEnumStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil025 = diagnostics.Where(static d => d.Id == "SPTIL025").ToArray();

        // Base-type (ContextInteractions<ENestedAction>) and interface-list (IGeneratedGenericInterface<ECoexistCustomAction>)
        // stay active in EVERY mode; the 4 operation sites (new, static property, static method, generic method)
        // defer to upstream SPT0106 in auto (with upstream) and defer modes.
        Assert.Equal(expectOperationsDeferred ? 2 : 6, sptil025.Length);
        Assert.Contains(sptil025, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ENestedAction", StringComparison.Ordinal));
        Assert.Contains(sptil025, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("IGeneratedGenericInterface", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auto", true)]
    [InlineData("defer", false)]
    public async Task Sptil025_Runtime1630_Coexistence_StillTracksEnumRegistration_WhenOperationsAreDeferred(
        string mode,
        bool includeUpstreamGameClassAttribute)
    {
        const string source = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public enum ERegisteredAction { Allow = 1 }
            public enum EUnregisteredAction { Deny = 1 }

            public sealed class RegisteredInteractions : ContextInteractions<ERegisteredAction>
            {
                public RegisteredInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class UnregisteredInteractions : ContextInteractions<EUnregisteredAction>
            {
                public UnregisteredInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class Startup
            {
                public static void Load()
                {
                    EnumInjector.RegisterEnumInIl2Cpp<ERegisteredAction>();
                    _ = new Il2CppGenericBox<EUnregisteredAction>();
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var runtime1630 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.30.0");
        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericCustomEnumAnalyzerTests.Il2CppGenericEnumStubRef.Value],
            il2CppInteropRuntimeReference: runtime1630);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        // Registered base-list enum is exempted even while operation checks are deferred;
        // unregistered base-list enum is still flagged, and the deferred `new Il2CppGenericBox<EUnregisteredAction>()` is skipped.
        var diag = Assert.Single(diagnostics, static d => d.Id == "SPTIL025");
        Assert.Contains("EUnregisteredAction", diag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
