using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using SptIl2CppDoctor.CodeFixes;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class CodeFixProviderTests
{
    private const string SharedCodeFixStubsSource = """
        using System;
        using System.Runtime.CompilerServices;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace System.Runtime.CompilerServices
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
            internal sealed class OverloadResolutionPriorityAttribute : Attribute
            {
                public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;
                public int Priority { get; }
            }
        }

        public class CompositeDisposable : Il2CppSystem.Object
        {
            private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
            public CompositeDisposable(IntPtr ptr) : base(ptr) { }
            public CompositeDisposable() : base(IntPtr.Zero) { }

            public void AddDisposable(Il2CppSystem.Action destroy) { _ = NativeMethodInfoPtr_AddDisposable; }
            public T AddDisposable<T>(T disposable) => disposable;

            [OverloadResolutionPriority(-1)]
            public void AddDisposable(System.Action destroy) { }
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
            public class Player : UnityEngine.MonoBehaviour
            {
                public Player(IntPtr ptr) : base(ptr) { }
                public Player() : base(IntPtr.Zero) { }
                public virtual void Proceed<T>(int slotIndex) { }
                public virtual void OnInventoryOpened() { }
            }

            public class InventoryController : Il2CppSystem.Object
            {
                public InventoryController(IntPtr ptr) : base(ptr) { }
                public virtual bool TryCheckBuffer(Il2CppStructArray<byte> data) => true;
            }

            public interface IGenericMagazineProcess : IIl2CppObjectBase
            {
                void ExecuteStep<T>(int step);
            }
        }

        namespace EFT.UI
        {
            public class UIInputNode : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeFieldInfoPtr_UI = new IntPtr(1);
                public UIInputNode(IntPtr ptr) : base(ptr) { }
                public CompositeDisposable UI => new CompositeDisposable(IntPtr.Zero);
                public T AddDisposable<T>(T disposable) => disposable;
                public void AddDisposable(Il2CppSystem.Action destroy) { }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> SharedStubsRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("CodeFixStubs", SharedCodeFixStubsSource));

    // =========================================================================
    // SPTIL003 — BepInDependencyCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil003_SingleFix_RewritesLegacyGuidAndBareVersion_AndPreservesTrivia()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            /// <summary>Main plugin entry.</summary>
            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            // Keep leading dependency comment
            [BepInDependency(/* guid */ "com.SPT.Core", /* ver */ "5.0.0")] // Keep trailing comment
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider());

        Assert.Contains("\"com.sptushonka.core\"", fixedText, StringComparison.Ordinal);
        Assert.Contains("\">=5.0.0\"", fixedText, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Main plugin entry.</summary>", fixedText, StringComparison.Ordinal);
        Assert.Contains("// Keep leading dependency comment", fixedText, StringComparison.Ordinal);
        Assert.Contains("/* guid */", fixedText, StringComparison.Ordinal);
        Assert.Contains("/* ver */", fixedText, StringComparison.Ordinal);
        Assert.Contains("// Keep trailing comment", fixedText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("com.aki", "1.2.0", "com.sptushonka.core", ">=1.2.0")]
    [InlineData("com.spt", "v1.2.0-pre.1", "com.sptushonka.core", ">=1.2.0-pre.1")]
    [InlineData("com.other.mod", "1.2.0.0", "com.other.mod", ">=1.2.0")]
    [InlineData("com.other.mod", "1.2", "com.other.mod", ">=1.2.0")]
    [InlineData("com.other.mod", "1.2.0-", "com.other.mod", ">=1.2.0")]
    [InlineData("com.other.mod", "1.2.0+", "com.other.mod", ">=1.2.0")]
    [InlineData("com.other.mod", "1.2.0-bad suffix", "com.other.mod", ">=1.2.0")]
    [InlineData("com.other.mod", "", "com.other.mod", ">=1.0.0")]
    public async Task Sptil003_SingleFix_NormalizesMalformedVersionsAndNamedArguments(
        string inputGuid,
        string inputVersion,
        string expectedGuid,
        string expectedVersion)
    {
        var source = $$"""
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency(version: "{{inputVersion}}", guid: "{{inputGuid}}")]
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider());

        Assert.Contains($"version: \"{expectedVersion}\"", fixedText, StringComparison.Ordinal);
        Assert.Contains($"guid: \"{expectedGuid}\"", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil003_BatchFixer_FixesSharedAttributeListConstRefsAndMultipleDocuments()
    {
        const string doc0 = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.spt.core"), BepInDependency("com.aki.singleplayer", BepInDependency.DependencyFlags.SoftDependency)]
            [BepInDependency("com.spt.debugging", "4.0.0")]
            [BepInDependency("com.other.dep", MinDepVersion)]
            public sealed class FirstPlugin : BasePlugin
            {
                private const string MinDepVersion = "2.1.0";
                public override void Load() { }
            }
            """;

        const string doc1 = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.second", "Second", "1.0.0")]
            [BepInDependency("com.SPT.Custom", "5.0.0.0")]
            public sealed class SecondPlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var fixedDocs = await CodeFixTestHarness.ApplyBatchFixAllMultiDocumentAsync(
            [doc0, doc1],
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider(),
            FixAllScope.Solution,
            expectedInitialDiagnostics: 5);

        Assert.Contains("\"com.sptushonka.core\"", fixedDocs[0], StringComparison.Ordinal);
        Assert.Contains("\"com.sptushonka.singleplayer\"", fixedDocs[0], StringComparison.Ordinal);
        Assert.Contains("\"com.sptushonka.debugging\", \">=4.0.0\"", fixedDocs[0], StringComparison.Ordinal);
        Assert.Contains("\"com.other.dep\", \">=2.1.0\"", fixedDocs[0], StringComparison.Ordinal);
        Assert.Contains("\"com.sptushonka.custom\", \">=5.0.0\"", fixedDocs[1], StringComparison.Ordinal);
    }

    // =========================================================================
    // SPTIL010 — IntPtrConstructorCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil010_SingleFix_InsertsPublicIntPtrConstructor_PreservesTrivia_AndHandlesMissingUsingSystem()
    {
        const string sourceWithoutUsingSystem = """
            namespace SampleMod;

            /// <summary>Custom HUD overlay.</summary>
            public sealed class CustomHud : UnityEngine.MonoBehaviour
            {
                // Keep method comment
                private void Update() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            sourceWithoutUsingSystem,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Contains("public CustomHud(System.IntPtr ptr) : base(ptr) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Custom HUD overlay.</summary>", fixedText, StringComparison.Ordinal);
        Assert.Contains("// Keep method comment", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_BatchFixer_FixesSemicolonBodiesNonPublicUnchainedAndHierarchySubclassesWithoutCs0111()
    {
        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            // 1. Semicolon-bodied C# 12 class
            public class ManagedHudBase : UnityEngine.MonoBehaviour;

            // 2. Derived from ManagedHudBase (both fixed in same BatchFixer pass!)
            public sealed class ChildHud : ManagedHudBase { }

            // 3. Non-public (internal) IntPtr constructor -> upgraded in place (no duplicate CS0111)
            public sealed class InternalCtorHud : UnityEngine.MonoBehaviour
            {
                internal InternalCtorHud(IntPtr handle) : base(handle) { }
            }

            // 4. Unchained base(IntPtr.Zero) constructor -> re-chained to base(rawPtr)
            public sealed class ZeroChainedPlayer : Player
            {
                public ZeroChainedPlayer(IntPtr rawPtr) : base(IntPtr.Zero) { }
            }

            // 5. Implicit base() on (IntPtr) constructor -> chained to base(ptr)
            public sealed class ImplicitBasePlayer : Player
            {
                public ImplicitBasePlayer(IntPtr ptr) { }
            }

            // 6. Optional second parameter constructor -> adds dedicated 1-arg (IntPtr) overload
            public sealed class OptionalParamHud : UnityEngine.MonoBehaviour
            {
                public OptionalParamHud(IntPtr ptr, int flags = 0) : base(ptr) { _ = flags; }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 6);

        Assert.Contains("public ManagedHudBase(IntPtr ptr) : base(ptr) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public ChildHud(IntPtr ptr) : base(ptr) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public InternalCtorHud(IntPtr handle) : base(handle) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public ZeroChainedPlayer(IntPtr rawPtr) : base(rawPtr) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public ImplicitBasePlayer(IntPtr ptr) : base(ptr) { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public OptionalParamHud(IntPtr ptr) : base(ptr) { }", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_MultiDocumentPartialClass_RepairsExistingNonPublicConstructorInOtherFileWithoutCs0111()
    {
        const string part0 = """
            using EFT;

            namespace SampleMod;

            public sealed partial class SplitOverlay : Player
            {
                public int Frame { get; }
            }
            """;

        const string part1 = """
            using System;

            namespace SampleMod;

            public sealed partial class SplitOverlay
            {
                internal SplitOverlay(IntPtr ptr) : base(IntPtr.Zero) { }
            }
            """;

        var fixedDocs = await CodeFixTestHarness.ApplyBatchFixAllMultiDocumentAsync(
            [part0, part1],
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            FixAllScope.Solution,
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 1);

        Assert.DoesNotContain("SplitOverlay(System.IntPtr", fixedDocs[0], StringComparison.Ordinal);
        Assert.Contains("public SplitOverlay(IntPtr ptr) : base(ptr) { }", fixedDocs[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_PreservesValidThisAndParameterizedBaseChaining_WhenPromotingNonPublicIntPtrConstructors()
    {
        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            public abstract class TaggedManagedBase : UnityEngine.MonoBehaviour
            {
                public string Tag { get; }

                protected TaggedManagedBase(IntPtr ptr, string tag) : base(ptr)
                {
                    Tag = tag;
                }
            }

            public sealed class ThisChainedNullableHud : Player
            {
                private readonly string _label;

                public ThisChainedNullableHud(IntPtr ptr, string label) : base(ptr)
                {
                    _label = label;
                }

                internal ThisChainedNullableHud(IntPtr ptr) : this(ptr, "default") { }

                public string ReadLabel() => _label;
            }

            public sealed class ParameterizedBaseHud : TaggedManagedBase
            {
                internal ParameterizedBaseHud(IntPtr ptr) : base(ptr, "hud") { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 2);

        Assert.Contains("public ThisChainedNullableHud(IntPtr ptr) : this(ptr, \"default\") { }", fixedText, StringComparison.Ordinal);
        Assert.Contains("public ParameterizedBaseHud(IntPtr ptr) : base(ptr, \"hud\") { }", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_PrimaryConstructorAndPartialEdgeCases_RepairValidPrimaryBaseAndSkipUncompilableShapes()
    {
        // 1. Primary constructor whose abstract base has NO 1-arg (IntPtr) constructor -> must not emit CS1729
        const string unfixablePrimaryBaseSource = """
            using System;

            namespace SampleMod;

            public abstract class NoPtrBase : UnityEngine.MonoBehaviour
            {
                protected NoPtrBase() : base(IntPtr.Zero) { }
            }

            public sealed class UnfixablePrimaryHud(IntPtr ptr) : NoPtrBase
            {
                public IntPtr Unused => ptr;
            }
            """;

        var unfixableBaseActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            unfixablePrimaryBaseSource,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);
        Assert.Empty(unfixableBaseActions);

        // 2. Partial primary constructor with interface on primary part and base class on other part (both orders) -> must not emit CS8865 / CS8862 / CS0111
        const string interfaceOnPrimaryPart0 = """
            using System;

            namespace SampleMod;

            public sealed partial class InterfaceFirstSplitHud(IntPtr ptr) : IDisposable
            {
                public IntPtr Handle => ptr;
                public void Dispose() { }
            }

            public sealed partial class InterfaceFirstSplitHud : EFT.Player
            {
            }
            """;

        var ifaceFirstActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            interfaceOnPrimaryPart0,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);
        Assert.Empty(ifaceFirstActions);

        const string primaryOnSecondPart = """
            using System;

            namespace SampleMod;

            public sealed partial class BaseFirstSplitHud : EFT.Player
            {
            }

            public sealed partial class BaseFirstSplitHud(IntPtr ptr) : IDisposable
            {
                public IntPtr Handle => ptr;
                public void Dispose() { }
            }
            """;

        var baseFirstActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            primaryOnSecondPart,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);
        Assert.Empty(baseFirstActions);

        // 3. Partial class where second partial declares BOTH primary (IntPtr) parameter list AND base class -> repairs second partial cleanly
        const string fixableSecondPartialPrimary = """
            using System;

            namespace SampleMod;

            public sealed partial class FixableSecondPartialHud
            {
                public int Version => 1;
            }

            public sealed partial class FixableSecondPartialHud(IntPtr ptr) : EFT.Player
            {
            }
            """;

        var fixedSecondPartial = await CodeFixTestHarness.ApplySingleFixAsync(
            fixableSecondPartialPrimary,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);
        Assert.Contains("public sealed partial class FixableSecondPartialHud(IntPtr ptr) : EFT.Player(ptr)", fixedSecondPartial, StringComparison.Ordinal);
    }

    // =========================================================================
    // SPTIL012 — HideFromIl2CppCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil012_SingleFix_UsesShortAttributeWhenImported_QualifiedWhenUnimported_AndKeepsXmlDocAboveAttribute()
    {
        const string importedSource = """
            using System;
            using System.Threading.Tasks;
            using Il2CppInterop.Runtime.Attributes;

            namespace SampleMod;

            public sealed class CustomHud : UnityEngine.MonoBehaviour
            {
                public CustomHud(IntPtr ptr) : base(ptr) { }

                /// <summary>Refreshes item rows from managed cache.</summary>
                // Leading implementation note
                public Task Start() => Task.CompletedTask;
            }
            """;

        var fixedImported = await CodeFixTestHarness.ApplySingleFixAsync(
            importedSource,
            new ClassInjectionAnalyzer(),
            new HideFromIl2CppCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        var xmlDocIdx = fixedImported.IndexOf("/// <summary>Refreshes item rows from managed cache.</summary>", StringComparison.Ordinal);
        var commentIdx = fixedImported.IndexOf("// Leading implementation note", StringComparison.Ordinal);
        var attrIdx = fixedImported.IndexOf("[HideFromIl2Cpp]", StringComparison.Ordinal);
        var methodIdx = fixedImported.IndexOf("public Task Start", StringComparison.Ordinal);

        Assert.True(xmlDocIdx >= 0 && xmlDocIdx < commentIdx);
        Assert.True(commentIdx < attrIdx);
        Assert.True(attrIdx < methodIdx);

        const string unimportedSource = """
            using System;
            using System.Threading.Tasks;

            namespace SampleMod;

            public sealed class UnimportedHud : UnityEngine.MonoBehaviour
            {
                public UnimportedHud(IntPtr ptr) : base(ptr) { }

                [Obsolete("Legacy callback")]
                public Task Start() => Task.CompletedTask;
            }
            """;

        var fixedUnimported = await CodeFixTestHarness.ApplySingleFixAsync(
            unimportedSource,
            new ClassInjectionAnalyzer(),
            new HideFromIl2CppCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Contains("[Obsolete(\"Legacy callback\")]", fixedUnimported, StringComparison.Ordinal);
        Assert.Contains("[Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]", fixedUnimported, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil012_BatchFixer_DecoratesAllSixMethodsRefPropertiesOverridesAndExplicitInterfaces_WithAndWithoutImport()
    {
        const string unimportedSource = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using EFT;

            namespace SampleMod;

            public sealed class MultiUnsupportedOverlay : Player, IGenericMagazineProcess
            {
                private int _slot;

                public MultiUnsupportedOverlay(IntPtr ptr) : base(ptr) { }

                public void ResolveGeneric<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;

                public ref int GetSlotRef() => ref _slot;

                public ref int ExposedSlotRef => ref _slot;

                public Task Start() => Task.CompletedTask;

                public override void Proceed<T>(int slotIndex) { }

                void IGenericMagazineProcess.ExecuteStep<T>(int step) { }
            }
            """;

        var fixedUnimported = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            unimportedSource,
            new ClassInjectionAnalyzer(),
            new HideFromIl2CppCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 6);

        var qualifiedCount = fixedUnimported.Split("[Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]", StringSplitOptions.None).Length - 1;
        Assert.Equal(6, qualifiedCount);

        var importedSource = "using Il2CppInterop.Runtime.Attributes;\n" + unimportedSource;
        var fixedImported = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            importedSource,
            new ClassInjectionAnalyzer(),
            new HideFromIl2CppCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 6);

        var shortCount = fixedImported.Split("[HideFromIl2Cpp]", StringSplitOptions.None).Length - 1;
        Assert.Equal(6, shortCount);
    }

    // =========================================================================
    // SPTIL014 — AddDisposableActionCastCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil014_SingleFix_WrapsInlineLambdaWithParenthesizedIl2CppActionCast_AndPreservesTrivia()
    {
        const string source = """
            using EFT.UI;

            namespace SampleMod;

            public static class ScreenHelper
            {
                public static void Wire(UIInputNode node)
                {
                    // Before call
                    node.UI.AddDisposable(/* inline */ () => Cleanup()); // After call
                }

                private static void Cleanup() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Contains("node.UI.AddDisposable(/* inline */ (Il2CppSystem.Action)(() => Cleanup())); // After call", fixedText, StringComparison.Ordinal);
        Assert.Contains("// Before call", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil014_BatchFixer_FixesVariablesNewActionExplicitGenericArgsNamedArgsAndCustomVoidDelegates()
    {
        const string source = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public delegate void CustomCleanupDelegate();

            public static class LeakyUiScreen
            {
                public static void BindAll(UIInputNode node, Action onClose, CustomCleanupDelegate custom)
                {
                    node.UI.AddDisposable(onClose);
                    node.UI.AddDisposable(new Action(Cleanup));
                    node.UI.AddDisposable(() => Cleanup());
                    node.UI.AddDisposable<Action>(onClose);
                    node.UI.AddDisposable(disposable: onClose);
                    node.UI.AddDisposable(Cleanup);
                    node.AddDisposable(custom);
                }

                private static void Cleanup() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 7);

        Assert.DoesNotContain("AddDisposable<Action>", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)onClose", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)new Action(Cleanup)", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)(() => Cleanup())", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)new System.Action(Cleanup)", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)new System.Action(custom)", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil014_BatchFixer_HandlesNonVoidReturnLambdasAsyncLambdasAndReorderedNamedExtensionArguments()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using EFT.UI;

            namespace SampleMod;

            public static class CustomUiDisposableExtensions
            {
                public static T AddDisposable<T>(this UIInputNode node, T callback) => callback;
                public static void AddDisposable(this UIInputNode node, Il2CppSystem.Action destroyAction) { }
            }

            public static class TrickyDisposableCallers
            {
                public static void Wire(UIInputNode node, Dictionary<string, int> cache, Action onClose)
                {
                    node.UI.AddDisposable<Action>(() => cache.Remove("k"));
                    node.UI.AddDisposable<Action>(async () => await Task.Yield());
                    CustomUiDisposableExtensions.AddDisposable(node: node, callback: onClose);
                }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 3);

        Assert.Contains("(Il2CppSystem.Action)new System.Action(() => cache.Remove(\"k\"))", fixedText, StringComparison.Ordinal);
        Assert.Contains("(Il2CppSystem.Action)new System.Action(async () => await Task.Yield())", fixedText, StringComparison.Ordinal);
        Assert.Contains("CustomUiDisposableExtensions.AddDisposable(node: node, destroyAction: (Il2CppSystem.Action)onClose);", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil014_UsedReturnValue_DoesNotOfferUncompilableVoidCastFix()
    {
        const string source = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public static class UsedReturnCaller
            {
                public static Action Capture(UIInputNode node, Action onClose) =>
                    node.UI.AddDisposable(onClose);
            }
            """;

        var actions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Empty(actions);
    }

    // =========================================================================
    // SPTIL019 — AttachToIl2CppUsingCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil019_SingleFix_WrapsBareStatementInUsingVar_KeepingSubsequentStatementsInScopeAndPreservingTrivia()
    {
        const string source = """
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class WorkerJob
            {
                public static Task RunAsync() =>
                    Task.Run(() =>
                    {
                        // Attach worker thread before native calls
                        MainThread.AttachToIl2Cpp(); // Must detach on exit
                        DoNativeWork();
                    });

                private static void DoNativeWork() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Contains("using var scope = MainThread.AttachToIl2Cpp(); // Must detach on exit", fixedText, StringComparison.Ordinal);
        Assert.Contains("// Attach worker thread before native calls", fixedText, StringComparison.Ordinal);
        Assert.Contains("DoNativeWork();", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil019_BatchFixer_FixesMultiStatementBlocksDiscardsAndLocalsWithoutNameCollisions()
    {
        const string source = """
            using System;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class ThreadAttachmentCases
            {
                public static void MultipleInSameAndNestedScopes(bool flag)
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    _ = scope.ToString();

                    MainThread.AttachToIl2Cpp();
                    _ = MainThread.AttachToIl2Cpp();
                    DoNativeWork();

                    if (flag)
                    {
                        MainThread.AttachToIl2Cpp();
                        DoNativeWork();
                    }
                }

                public static void ConditionalLocal(bool flag)
                {
                    var conditionalScope = flag ? MainThread.AttachToIl2Cpp() : default;
                    _ = conditionalScope.ToString();
                }

                private static void DoNativeWork() { }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value],
            expectedInitialDiagnostics: 5);

        Assert.Contains("using var scope = MainThread.AttachToIl2Cpp();", fixedText, StringComparison.Ordinal);
        Assert.Contains("using var scope2 = MainThread.AttachToIl2Cpp();", fixedText, StringComparison.Ordinal);
        Assert.Contains("using var scope3 = MainThread.AttachToIl2Cpp();", fixedText, StringComparison.Ordinal);
        Assert.Contains("using var scope4 = MainThread.AttachToIl2Cpp();", fixedText, StringComparison.Ordinal);
        Assert.Contains("using var conditionalScope = flag ? MainThread.AttachToIl2Cpp() : default;", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil019_SingleFix_SkipsUnbracedIfSwitchSectionLastInBlockVoidLambdaAndVoidArrow()
    {
        const string source = """
            using System;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class UnfixableThreadScopeShapes
            {
                public static void UnbracedIf(bool flag)
                {
                    if (flag)
                        MainThread.AttachToIl2Cpp();
                }

                public static void SwitchSection(int mode)
                {
                    switch (mode)
                    {
                        case 1:
                            MainThread.AttachToIl2Cpp();
                            DoNativeWork();
                            break;
                    }
                }

                public static void LastInBlock()
                {
                    DoNativeWork();
                    MainThread.AttachToIl2Cpp();
                }

                public static void LastDiscardInBlock()
                {
                    DoNativeWork();
                    _ = MainThread.AttachToIl2Cpp();
                }

                public static void VoidLambda()
                {
                    Action callback = () => MainThread.AttachToIl2Cpp();
                    callback();
                }

                public static void VoidArrow() => MainThread.AttachToIl2Cpp();

                private static void DoNativeWork() { }
            }
            """;

        for (var i = 0; i < 6; i++)
        {
            var actions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
                source,
                new Il2CppThreadScopeAnalyzer(),
                new AttachToIl2CppUsingCodeFixProvider(),
                extraReferences: [SharedStubsRef.Value],
                diagnosticIndex: i);

            Assert.Empty(actions);
        }
    }

    [Fact]
    public async Task Sptil019_ReassignedLocal_DoesNotOfferInvalidCs1656UsingFix()
    {
        const string source = """
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class MutatedScopeLocal
            {
                public static void Reassigned()
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    scope = default;
                    _ = scope;
                }
            }
            """;

        var actions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new Il2CppThreadScopeAnalyzer(),
            new AttachToIl2CppUsingCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        Assert.Empty(actions);
    }

    // =========================================================================
    // SPTIL020 — DerivedConstructorBodyCodeFixProvider
    // =========================================================================

    [Fact]
    public async Task Sptil020_SingleFix_InsertsAtStatement0_PreservesCommentsAndCoexistingSptil011()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class UninitController : InventoryController
            {
                private readonly string _tag;

                public UninitController(IntPtr ptr) : base(ptr) => _tag = string.Empty;

                public UninitController(string tag)
                    : base(ClassInjector.DerivedConstructorPointer<UninitController>())
                {
                    // Existing initialization comment
                    _tag = tag;
                }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            extraReferences: [SharedStubsRef.Value]);

        var bodyIdx = fixedText.IndexOf("ClassInjector.DerivedConstructorBody(this);", StringComparison.Ordinal);
        var commentIdx = fixedText.IndexOf("// Existing initialization comment", StringComparison.Ordinal);
        var assignIdx = fixedText.IndexOf("_tag = tag;", StringComparison.Ordinal);
        Assert.True(bodyIdx >= 0, $"Expected ClassInjector.DerivedConstructorBody(this); in:\n{fixedText}");
        Assert.True(bodyIdx < commentIdx && commentIdx < assignIdx, $"Expected statement-0 insertion before existing comment/body:\n{fixedText}");

        // Verify coexisting SPTIL011 (missing InvokeBaseConstructor on base with non-IntPtr ctor) is preserved intact
        const string nonEmptyBaseStub = """
            using System;
            namespace EFT
            {
                public class GrenadeFactory : Il2CppSystem.Object
                {
                    public GrenadeFactory(IntPtr ptr) : base(ptr) { }
                    public GrenadeFactory() : base(IntPtr.Zero) { }
                }
            }
            """;
        var grenadeRef = AnalyzerTestHarness.CompileInteropStubReference("GrenadeFactoryStub", nonEmptyBaseStub);

        const string coexistingSource = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class CoexistingFactory : GrenadeFactory
            {
                public CoexistingFactory(IntPtr ptr) : base(ptr) { }

                public CoexistingFactory()
                    : base(ClassInjector.DerivedConstructorPointer<CoexistingFactory>())
                {
                }
            }
            """;

        var fixedCoexisting = await CodeFixTestHarness.ApplySingleFixAsync(
            coexistingSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            extraReferences: [grenadeRef]);

        Assert.Contains("ClassInjector.DerivedConstructorBody(this);", fixedCoexisting, StringComparison.Ordinal);

        var postCompilation = AnalyzerTestHarness.CreateModCompilation(
            fixedCoexisting,
            includeBepInExIl2Cpp: true,
            extraReferences: [grenadeRef]);
        var postDiags = await AnalyzerTestHarness.RunAnalyzersAsync(postCompilation, [new ClassInjectionAnalyzer()]);
        Assert.Empty(postDiags.Where(static d => d.Id == "SPTIL020"));
        Assert.Single(postDiags.Where(static d => d.Id == "SPTIL011"));
    }

    [Fact]
    public async Task Sptil020_SingleFix_QualifiesClassInjectorLocallyWithoutUsingEdits_AndUsesGlobalFallbackWhenShadowed()
    {
        const string noUsingSource = """
            using System;

            namespace SampleMod;

            public sealed class QualifiedWrapper : Il2CppSystem.Object
            {
                public QualifiedWrapper(IntPtr ptr) : base(ptr) { }

                public QualifiedWrapper()
                    : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<QualifiedWrapper>()) { }
            }
            """;

        var fixedQualified = await CodeFixTestHarness.ApplySingleFixAsync(
            noUsingSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider());

        Assert.DoesNotContain("using Il2CppInterop.Runtime.Injection;", fixedQualified, StringComparison.Ordinal);
        Assert.Contains("Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorBody(this);", fixedQualified, StringComparison.Ordinal);

        const string shadowedSource = """
            using System;

            namespace SampleMod
            {
                public static class Il2CppInterop { }

                public sealed class ShadowedWrapper : global::Il2CppSystem.Object
                {
                    public ShadowedWrapper(IntPtr ptr) : base(ptr) { }

                    public ShadowedWrapper(int x)
                        : base(global::Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<ShadowedWrapper>()) { _ = x; }
                }
            }
            """;

        var fixedShadowed = await CodeFixTestHarness.ApplySingleFixAsync(
            shadowedSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider());

        Assert.DoesNotContain("using Il2CppInterop.Runtime.Injection;", fixedShadowed, StringComparison.Ordinal);
        Assert.Contains("global::Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorBody(this);", fixedShadowed, StringComparison.Ordinal);
        Assert.Contains("_ = x;", fixedShadowed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil020_BatchFixer_FixesMultipleConstructorsAndDocumentsWithoutUsingCollisions()
    {
        const string doc1 = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class MultiCtorA : Il2CppSystem.Object
            {
                private readonly int _a;

                public MultiCtorA(IntPtr ptr) : base(ptr) { }

                public MultiCtorA()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorA>())
                {
                }

                public MultiCtorA(int a)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorA>())
                {
                    _a = a;
                }
            }
            """;

        const string doc2 = """
            using System;

            namespace SampleMod;

            public sealed class MultiCtorB : Il2CppSystem.Object
            {
                public MultiCtorB(IntPtr ptr) : base(ptr) { }

                public MultiCtorB()
                    : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<MultiCtorB>())
                {
                }
            }
            """;

        var fixedDocs = await CodeFixTestHarness.ApplyBatchFixAllMultiDocumentAsync(
            [doc1, doc2],
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            FixAllScope.Solution,
            expectedInitialDiagnostics: 3);

        Assert.Equal(2, fixedDocs.Count);
        Assert.Equal(2, fixedDocs[0].Split("ClassInjector.DerivedConstructorBody(this);", StringSplitOptions.None).Length - 1);
        Assert.Contains("Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorBody(this);", fixedDocs[1], StringComparison.Ordinal);
        Assert.DoesNotContain("using Il2CppInterop.Runtime.Injection;", fixedDocs[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil020_SingleFix_DeclinesPrimaryExpressionBodiedAndPartialBranchConstructorsCleanly()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class PrimaryUnfixable()
                : Il2CppSystem.Object(ClassInjector.DerivedConstructorPointer<PrimaryUnfixable>())
            {
                public PrimaryUnfixable(IntPtr ptr) : this() => _ = ptr;
            }

            public sealed class ExpressionBodiedUnfixable : Il2CppSystem.Object
            {
                private readonly bool _flag;
                public ExpressionBodiedUnfixable(IntPtr ptr) : base(ptr) { }

                public ExpressionBodiedUnfixable(bool flag)
                    : base(ClassInjector.DerivedConstructorPointer<ExpressionBodiedUnfixable>())
                    => _flag = flag;
            }

            public sealed class PartialBranchUnfixable : Il2CppSystem.Object
            {
                public PartialBranchUnfixable(IntPtr ptr) : base(ptr) { }

                public PartialBranchUnfixable(bool wire)
                    : base(ClassInjector.DerivedConstructorPointer<PartialBranchUnfixable>())
                {
                    if (wire)
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }
            }
            """;

        for (var i = 0; i < 3; i++)
        {
            var actions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
                source,
                new ClassInjectionAnalyzer(),
                new DerivedConstructorBodyCodeFixProvider(),
                diagnosticIndex: i);

            Assert.Empty(actions);
        }
    }

    [Fact]
    public async Task Sptil020_SingleFix_DeclinesConditionalHelperAndLocalFunctionCalls_WhileFixingUnrelatedHelperCalls()
    {
        const string conditionalHelperSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class ConditionalHelperUnfixable : Il2CppSystem.Object
            {
                public ConditionalHelperUnfixable(IntPtr ptr) : base(ptr) { }

                public ConditionalHelperUnfixable(bool wire)
                    : base(ClassInjector.DerivedConstructorPointer<ConditionalHelperUnfixable>())
                {
                    if (wire)
                    {
                        WireBody();
                    }
                }

                private void WireBody() => ClassInjector.DerivedConstructorBody(this);
            }

            public sealed class ConditionalLocalFuncUnfixable : Il2CppSystem.Object
            {
                public ConditionalLocalFuncUnfixable(IntPtr ptr) : base(ptr) { }

                public ConditionalLocalFuncUnfixable(bool wire)
                    : base(ClassInjector.DerivedConstructorPointer<ConditionalLocalFuncUnfixable>())
                {
                    void WireLocal() => ClassInjector.DerivedConstructorBody(this);
                    if (wire)
                    {
                        WireLocal();
                    }
                }
            }
            """;

        for (var i = 0; i < 2; i++)
        {
            var actions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
                conditionalHelperSource,
                new ClassInjectionAnalyzer(),
                new DerivedConstructorBodyCodeFixProvider(),
                diagnosticIndex: i);

            Assert.Empty(actions);
        }

        const string unrelatedHelperSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class UnrelatedHelperFixable : Il2CppSystem.Object
            {
                private int _value;
                public UnrelatedHelperFixable(IntPtr ptr) : base(ptr) { }

                public UnrelatedHelperFixable(int value)
                    : base(ClassInjector.DerivedConstructorPointer<UnrelatedHelperFixable>())
                {
                    InitState(value);
                }

                private void InitState(int value) => _value = value;
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplySingleFixAsync(
            unrelatedHelperSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider());

        Assert.Contains("ClassInjector.DerivedConstructorBody(this);", fixedText, StringComparison.Ordinal);
        Assert.Contains("InitState(value);", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil020_BatchFixer_MultiCtorPartialAndNestedClasses_FixesAllBlockCtorsAndSkipsUnfixableSibling()
    {
        const string partialPart0 = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed partial class SplitMultiCtorWrapper : Il2CppSystem.Object
            {
                private readonly int _id;

                public SplitMultiCtorWrapper(IntPtr ptr) : base(ptr) { }

                // Fixable ctor in part 0
                public SplitMultiCtorWrapper(int id)
                    : base(ClassInjector.DerivedConstructorPointer<SplitMultiCtorWrapper>())
                {
                    _id = id;
                }
            }
            """;

        const string partialPart1 = """
            using System;

            namespace SampleMod;

            public sealed partial class SplitMultiCtorWrapper
            {
                private readonly string? _label;

                // Fixable ctor in part 1 (no using Il2CppInterop.Runtime.Injection)
                public SplitMultiCtorWrapper(string label)
                    : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<SplitMultiCtorWrapper>())
                {
                    _label = label;
                }
            }

            public static class NestedFixHost
            {
                public sealed class NestedMultiCtorWrapper : Il2CppSystem.Object
                {
                    private readonly int _a;

                    public NestedMultiCtorWrapper(IntPtr ptr) : base(ptr) { }

                    /// <summary>Empty block ctor.</summary>
                    public NestedMultiCtorWrapper()
                        : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<NestedMultiCtorWrapper>()) { }

                    // Non-empty block ctor
                    public NestedMultiCtorWrapper(int a)
                        : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<NestedMultiCtorWrapper>())
                    {
                        _a = a;
                    }
                }
            }
            """;

        // Solution-wide FixAll fixes all 4 fixable ctors across split partial files and nested classes with zero compilation errors.
        var fixedDocs = await CodeFixTestHarness.ApplyBatchFixAllMultiDocumentAsync(
            [partialPart0, partialPart1],
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            FixAllScope.Solution,
            expectedInitialDiagnostics: 4);

        Assert.Equal(2, fixedDocs.Count);
        Assert.Equal(1, fixedDocs[0].Split("ClassInjector.DerivedConstructorBody(this);", StringSplitOptions.None).Length - 1);
        Assert.Equal(3, fixedDocs[1].Split("Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorBody(this);", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("using Il2CppInterop.Runtime.Injection;", fixedDocs[1], StringComparison.Ordinal);
        Assert.Contains("/// <summary>Empty block ctor.</summary>", fixedDocs[1], StringComparison.Ordinal);

        // Mixed file with fixable block ctor + unfixable expression-bodied ctor in same nested class: offers fix only for the block ctor.
        const string mixedSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public static class MixedHost
            {
                public sealed class MixedNestedWrapper : Il2CppSystem.Object
                {
                    private readonly int _a;
                    private readonly bool _b;

                    public MixedNestedWrapper(IntPtr ptr) : base(ptr) { }

                    public MixedNestedWrapper(int a)
                        : base(ClassInjector.DerivedConstructorPointer<MixedNestedWrapper>())
                    {
                        _a = a;
                    }

                    public MixedNestedWrapper(bool b)
                        : base(ClassInjector.DerivedConstructorPointer<MixedNestedWrapper>())
                        => _b = b;
                }
            }
            """;

        var blockCtorActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            mixedSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            diagnosticIndex: 0);
        Assert.Single(blockCtorActions);

        var exprCtorActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            mixedSource,
            new ClassInjectionAnalyzer(),
            new DerivedConstructorBodyCodeFixProvider(),
            diagnosticIndex: 1);
        Assert.Empty(exprCtorActions);
    }

    // -------------------------------------------------------------------------
    // SPTIL022 — LegacyChainloaderCodeFixProvider
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Sptil022_CodeFix_RewritesPluginInfosAndDependencyErrors_WithLocalQualificationAndBatchFixAll()
    {
        // 1. When BepInEx.Unity.IL2CPP is imported, uses short IL2CPPChainloader.Instance.*
        const string withUsingSource = """
            using BepInEx.Bootstrap;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            public static class CompatWithUsing
            {
                public static bool Check()
                {
                    Chainloader.DependencyErrors.Add("err");
                    return Chainloader.PluginInfos.ContainsKey("com.other.mod");
                }
            }
            """;

        var fixedWithUsing = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            withUsingSource,
            new PluginLifecycleAnalyzer(),
            new LegacyChainloaderCodeFixProvider(),
            expectedInitialDiagnostics: 2);

        Assert.Contains("IL2CPPChainloader.Instance.DependencyErrors.Add(\"err\");", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("return IL2CPPChainloader.Instance.Plugins.ContainsKey(\"com.other.mod\");", fixedWithUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("BepInEx.Unity.IL2CPP.IL2CPPChainloader", fixedWithUsing, StringComparison.Ordinal);

        // 2. When BepInEx.Unity.IL2CPP is NOT imported, qualifies locally without adding a 'using' directive
        const string withoutUsingSource = """
            using BepInEx.Bootstrap;

            namespace SampleMod;

            public static class CompatWithoutUsing
            {
                public static bool Check()
                {
                    var a = Chainloader.PluginInfos.ContainsKey("com.other.mod");
                    var b = BepInEx.Bootstrap.Chainloader.DependencyErrors.Count == 0;
                    return a && b;
                }
            }
            """;

        var fixedWithoutUsing = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            withoutUsingSource,
            new PluginLifecycleAnalyzer(),
            new LegacyChainloaderCodeFixProvider(),
            expectedInitialDiagnostics: 2);

        Assert.Contains("BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.ContainsKey(\"com.other.mod\")", fixedWithoutUsing, StringComparison.Ordinal);
        Assert.Contains("BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.DependencyErrors.Count == 0", fixedWithoutUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("using BepInEx.Unity.IL2CPP;", fixedWithoutUsing, StringComparison.Ordinal);

        // 3. Non-deterministic member (Chainloader.ManagerObject) declines cleanly without offering a broken rewrite
        const string managerObjectSource = """
            using BepInEx.Bootstrap;

            namespace SampleMod;

            public static class ManagerCompat
            {
                public static bool HasManager() => Chainloader.ManagerObject != null;
            }
            """;

        var managerActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            managerObjectSource,
            new PluginLifecycleAnalyzer(),
            new LegacyChainloaderCodeFixProvider());
        Assert.Empty(managerActions);

        // 4. When root 'BepInEx' is shadowed by a local symbol, falls back to global::BepInEx.Unity.IL2CPP.IL2CPPChainloader
        const string shadowedRootSource = """
            using BepInEx.Bootstrap;

            namespace SampleMod;

            public static class ShadowedRootCompat
            {
                public static bool Check()
                {
                    var BepInEx = 0;
                    return BepInEx == 0 && Chainloader.PluginInfos.ContainsKey("com.other.mod");
                }
            }
            """;

        var fixedShadowed = await CodeFixTestHarness.ApplySingleFixAsync(
            shadowedRootSource,
            new PluginLifecycleAnalyzer(),
            new LegacyChainloaderCodeFixProvider());

        Assert.Contains("global::BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.ContainsKey(\"com.other.mod\")", fixedShadowed, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // SPTIL023 — Il2CppTaskAsManagedCodeFixProvider
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Sptil023_CodeFix_AppendsAsManaged_HandlesPrecedenceConfigureAwaitQualificationAndDeclines()
    {
        // 1. When SPTushonka.Reflection.Il2Cpp is imported, appends .AsManaged() with precedence parens & BatchFixAll
        const string withUsingSource = """
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class TaskOpsWithUsing
            {
                public static async Task Run(
                    Il2CppSystem.Threading.Tasks.Task t1,
                    Il2CppSystem.Threading.Tasks.Task t2,
                    Il2CppSystem.Threading.Tasks.Task<int> typed,
                    bool flag)
                {
                    await t1;
                    var v = await typed;
                    await (flag ? t1 : t2);
                    await (t1 ?? t2);
                    await t1.ConfigureAwait(false);
                    var v2 = await typed.ConfigureAwait(true);
                    _ = v + v2;
                }
            }
            """;

        var fixedWithUsing = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            withUsingSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value],
            expectedInitialDiagnostics: 6);

        Assert.Contains("await t1.AsManaged();", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("var v = await typed.AsManaged();", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("await (flag ? t1 : t2).AsManaged();", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("await (t1 ?? t2).AsManaged();", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("await t1.AsManaged().ConfigureAwait(false);", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("var v2 = await typed.AsManaged().ConfigureAwait(true);", fixedWithUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("Il2CppTaskExtensions.AsManaged", fixedWithUsing, StringComparison.Ordinal);

        // 2. Unparenthesized low-precedence expression (cast / conditional) gets wrapped in parentheses before .AsManaged()
        const string castPrecedenceSource = """
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class CastPrecedenceOps
            {
                public static async Task Run(object raw)
                {
                    await (Il2CppSystem.Threading.Tasks.Task)raw;
                }
            }
            """;

        var fixedCast = await CodeFixTestHarness.ApplySingleFixAsync(
            castPrecedenceSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value]);

        Assert.Contains("await ((Il2CppSystem.Threading.Tasks.Task)raw).AsManaged();", fixedCast, StringComparison.Ordinal);

        // 3. When SPTushonka.Reflection.Il2Cpp is NOT imported, qualifies locally without adding a 'using' directive
        const string withoutUsingSource = """
            using System.Threading.Tasks;

            namespace SampleMod;

            public static class TaskOpsWithoutUsing
            {
                public static async Task Run(
                    Il2CppSystem.Threading.Tasks.Task t1,
                    Il2CppSystem.Threading.Tasks.Task<int> typed)
                {
                    await t1;
                    var v = await typed.ConfigureAwait(false);
                    _ = v;
                }
            }
            """;

        var fixedWithoutUsing = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            withoutUsingSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value],
            expectedInitialDiagnostics: 2);

        Assert.Contains("await SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions.AsManaged(t1);", fixedWithoutUsing, StringComparison.Ordinal);
        Assert.Contains("var v = await SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions.AsManaged(typed).ConfigureAwait(false);", fixedWithoutUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("using SPTushonka.Reflection.Il2Cpp;", fixedWithoutUsing, StringComparison.Ordinal);

        // 4. When root 'SPTushonka' is shadowed by a local symbol, falls back to global::
        const string shadowedRootSource = """
            using System.Threading.Tasks;

            namespace SampleMod;

            public static class ShadowedRootTaskOps
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task t1)
                {
                    var SPTushonka = 0;
                    _ = SPTushonka;
                    await t1;
                }
            }
            """;

        var fixedShadowedTask = await CodeFixTestHarness.ApplySingleFixAsync(
            shadowedRootSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value]);

        Assert.Contains("await global::SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions.AsManaged(t1);", fixedShadowedTask, StringComparison.Ordinal);

        // 5. Pre-stored ConfiguredTaskAwaitable local declines cleanly without offering a broken rewrite
        const string preStoredConfiguredSource = """
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class PreStoredConfiguredOps
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task t1)
                {
                    var configured = t1.ConfigureAwait(false);
                    await configured;
                }
            }
            """;

        var preStoredActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            preStoredConfiguredSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [Il2CppTaskAwaitAnalyzerTests.Il2CppTaskStubRef.Value]);
        Assert.Empty(preStoredActions);

        // 6. When Il2CppTaskExtensions is absent from compilation, declines cleanly
        const string noExtensionsStub = """
            using System;
            using System.Runtime.CompilerServices;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace Il2CppSystem.Runtime.CompilerServices
            {
                public sealed class TaskAwaiter : Il2CppSystem.ValueType, INotifyCompletion
                {
                    public TaskAwaiter(IntPtr ptr) : base(ptr) { }
                    public bool IsCompleted => true;
                    public void OnCompleted(System.Action continuation) => continuation();
                    public void GetResult() { }
                }
            }

            namespace Il2CppSystem.Threading.Tasks
            {
                public class Task : Il2CppSystem.Object
                {
                    public Task(IntPtr ptr) : base(ptr) { }
                    public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() =>
                        new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter(IntPtr.Zero);
                }
            }
            """;

        var noExtRef = AnalyzerTestHarness.CompileInteropStubReference("NoTaskExtensionsStub", noExtensionsStub);
        const string noExtSource = """
            using System.Threading.Tasks;

            namespace SampleMod;

            public static class NoExtOps
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task t1) => await t1;
            }
            """;

        var noExtActions = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            noExtSource,
            new Il2CppTaskAwaitAnalyzer(),
            new Il2CppTaskAsManagedCodeFixProvider(),
            extraReferences: [noExtRef]);
        Assert.Empty(noExtActions);
    }

    // -------------------------------------------------------------------------
    // SPTIL024 — Il2CppInterfaceClosureCodeFixProvider
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Sptil024_CodeFix_AppendsMissingBaseInterfaces_WithLocalQualificationAndBatchFixAll()
    {
        // 1. With using UnityEngine.EventSystems, appends short typeof(IEventSystemHandler) across all 4 syntax shapes in BatchFixAll
        const string withUsingSource = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class AttrTrigger : MonoBehaviour, IPointerClickHandler
            {
                public AttrTrigger(IntPtr p) : base(p) { }
            }

            public sealed class CollectionTrigger : MonoBehaviour, IPointerClickHandler
            {
                public CollectionTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    ClassInjector.RegisterTypeInIl2Cpp<CollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler) })
                    });
                    ClassInjector.RegisterTypeInIl2Cpp<CollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new[] { typeof(IBeginDragHandler) }
                    });
                    ClassInjector.RegisterTypeInIl2Cpp<CollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection([typeof(IPointerEnterHandler)])
                    });
                }
            }
            """;

        var fixedWithUsing = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            withUsingSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubRef.Value],
            expectedInitialDiagnostics: 4);

        Assert.Contains("[Il2CppImplements(typeof(IPointerClickHandler), typeof(IEventSystemHandler))]", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) }", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("new[] { typeof(IBeginDragHandler), typeof(IEventSystemHandler) }", fixedWithUsing, StringComparison.Ordinal);
        Assert.Contains("[typeof(IPointerEnterHandler), typeof(IEventSystemHandler)]", fixedWithUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("UnityEngine.EventSystems.IEventSystemHandler", fixedWithUsing, StringComparison.Ordinal);

        // 2. Without using UnityEngine.EventSystems, qualifies locally without adding a top-of-file using
        const string withoutUsingSource = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using UnityEngine;

            namespace SampleMod;

            [Il2CppImplements(typeof(UnityEngine.EventSystems.IPointerClickHandler))]
            public sealed class QualifiedTrigger : MonoBehaviour
            {
                public QualifiedTrigger(IntPtr p) : base(p) { }
            }
            """;

        var fixedWithoutUsing = await CodeFixTestHarness.ApplySingleFixAsync(
            withoutUsingSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubRef.Value]);

        Assert.Contains("typeof(UnityEngine.EventSystems.IEventSystemHandler)", fixedWithoutUsing, StringComparison.Ordinal);
        Assert.DoesNotContain("using UnityEngine.EventSystems;", fixedWithoutUsing, StringComparison.Ordinal);

        // 3. When root 'UnityEngine' is shadowed by a local variable, falls back to global::
        const string shadowedSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class ShadowedTrigger : global::UnityEngine.MonoBehaviour
            {
                public ShadowedTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    var UnityEngine = 0;
                    _ = UnityEngine;
                    ClassInjector.RegisterTypeInIl2Cpp<ShadowedTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new[] { typeof(global::UnityEngine.EventSystems.IPointerClickHandler) }
                    });
                }
            }
            """;

        var fixedShadowed = await CodeFixTestHarness.ApplySingleFixAsync(
            shadowedSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubRef.Value]);

        Assert.Contains("typeof(global::UnityEngine.EventSystems.IEventSystemHandler)", fixedShadowed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil024_CodeFix_DropsExplicitArrayLength_UnwrapsParenthesizedTypeOf_AndSkipsUnboundGenericInterfaces()
    {
        // 1. Explicit array length `new Type[1] { ... }` in both attribute and RegisterTypeOptions must drop the length (avoid CS0847)
        const string explicitLengthSource = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(new Type[1] { typeof(IPointerClickHandler) })]
            public sealed class ExplicitLenAttrTrigger : MonoBehaviour
            {
                public ExplicitLenAttrTrigger(IntPtr p) : base(p) { }
            }

            public sealed class ExplicitLenOptionsTrigger : MonoBehaviour
            {
                public ExplicitLenOptionsTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    ClassInjector.RegisterTypeInIl2Cpp<ExplicitLenOptionsTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Type[1] { typeof(IPointerClickHandler) }
                    });
                    ClassInjector.RegisterTypeInIl2Cpp<ExplicitLenOptionsTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection(new Type[1] { typeof(IBeginDragHandler) })
                    });
                }
            }
            """;

        var fixedExplicitLen = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            explicitLengthSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubRef.Value],
            expectedInitialDiagnostics: 3);

        Assert.DoesNotContain("new Type[1]", fixedExplicitLen, StringComparison.Ordinal);
        Assert.Contains("[Il2CppImplements(new Type[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) })]", fixedExplicitLen, StringComparison.Ordinal);
        Assert.Contains("Interfaces = new Type[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) }", fixedExplicitLen, StringComparison.Ordinal);
        Assert.Contains("new Il2CppInterfaceCollection(new Type[] { typeof(IBeginDragHandler), typeof(IEventSystemHandler) })", fixedExplicitLen, StringComparison.Ordinal);

        // 2. Parenthesized/converted RegisterTypeInIl2Cpp((typeof(Sub)), ...) must unwrap to discover Sub.BaseType interfaces
        const string extraIfacesStub = """
            namespace CustomIl2Cpp
            {
                public interface ISubPointerHandler : UnityEngine.EventSystems.IPointerClickHandler { }

                public class BaseWithEventSystem : UnityEngine.MonoBehaviour, UnityEngine.EventSystems.IEventSystemHandler
                {
                    public BaseWithEventSystem(System.IntPtr p) : base(p) { }
                }

                public interface IGenericBase<T> : Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase { }
                public interface IGenericDerived<T> : IGenericBase<T> { }
            }
            """;
        var extraRef = AnalyzerTestHarness.CompileInteropStubReference(
            "Sptil024EdgeStubs",
            Il2CppInterfaceRegistrationAnalyzerTests.Il2CppInterfaceStubSource + "\n" + extraIfacesStub);

        const string parenthesizedTargetSource = """
            using System;
            using CustomIl2Cpp;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            public sealed class DerivedTrigger : BaseWithEventSystem, ISubPointerHandler
            {
                public DerivedTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    ClassInjector.RegisterTypeInIl2Cpp((typeof(DerivedTrigger)), new RegisterTypeOptions
                    {
                        Interfaces = new[] { typeof(ISubPointerHandler) }
                    });
                }
            }
            """;

        var fixedParen = await CodeFixTestHarness.ApplySingleFixAsync(
            parenthesizedTargetSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [extraRef]);

        Assert.Contains("typeof(IPointerClickHandler)", fixedParen, StringComparison.Ordinal);
        Assert.DoesNotContain("typeof(IEventSystemHandler)", fixedParen, StringComparison.Ordinal);

        // 3. Closed generic interface fixes cleanly (even under shadowed root namespace), while unbound / out-of-scope generic interfaces are rejected (no CS0246)
        const string closedGenericSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ClosedGenericTrigger : MonoBehaviour
            {
                public ClosedGenericTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    var CustomIl2Cpp = 0;
                    _ = CustomIl2Cpp;
                    ClassInjector.RegisterTypeInIl2Cpp<ClosedGenericTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Type[1] { typeof(global::CustomIl2Cpp.IGenericDerived<int>) }
                    });
                }
            }
            """;

        var fixedClosedGeneric = await CodeFixTestHarness.ApplySingleFixAsync(
            closedGenericSource,
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [extraRef]);

        Assert.DoesNotContain("new Type[1]", fixedClosedGeneric, StringComparison.Ordinal);
        Assert.Contains("typeof(global::CustomIl2Cpp.IGenericBase<int>)", fixedClosedGeneric, StringComparison.Ordinal);

        const string unboundGenericSource = """
            using System;
            using CustomIl2Cpp;
            using Il2CppInterop.Runtime.Attributes;
            using UnityEngine;

            namespace SampleMod;

            [Il2CppImplements(typeof(IGenericDerived<>))]
            public sealed class GenericInterfaceTrigger : MonoBehaviour
            {
                public GenericInterfaceTrigger(IntPtr p) : base(p) { }
            }
            """;

        var unboundCompilation = AnalyzerTestHarness.CreateModCompilation(
            unboundGenericSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [extraRef]);
        var unboundTree = unboundCompilation.SyntaxTrees[0];
        var unboundModel = unboundCompilation.GetSemanticModel(unboundTree);
        var genericDerivedOpen = unboundCompilation.GetTypeByMetadataName("CustomIl2Cpp.IGenericDerived`1")!;
        var genericBaseOpen = unboundCompilation.GetTypeByMetadataName("CustomIl2Cpp.IGenericBase`1")!;
        var genericBaseUnbound = genericBaseOpen.ConstructUnboundGenericType();
        var genericBaseClosed = genericBaseOpen.Construct(unboundCompilation.GetSpecialType(SpecialType.System_Int32));
        var pos = unboundTree.GetRoot().FullSpan.Start;

        Assert.True(Il2CppInterfaceClosureCodeFixProvider.ContainsUnboundOrOutOfScopeTypeParameter(genericBaseUnbound, unboundModel, pos));
        Assert.True(Il2CppInterfaceClosureCodeFixProvider.ContainsUnboundOrOutOfScopeTypeParameter(genericBaseOpen, unboundModel, pos));
        Assert.True(Il2CppInterfaceClosureCodeFixProvider.ContainsUnboundOrOutOfScopeTypeParameter(genericDerivedOpen.AllInterfaces.First(static i => i.Name == "IGenericBase"), unboundModel, pos));
        Assert.False(Il2CppInterfaceClosureCodeFixProvider.ContainsUnboundOrOutOfScopeTypeParameter(genericBaseClosed, unboundModel, pos));

        var (_, unboundActions) = await CodeFixTestHarness.ProbeOfferedFixesAsync(
            [unboundGenericSource],
            new Il2CppInterfaceRegistrationAnalyzer(),
            new Il2CppInterfaceClosureCodeFixProvider(),
            extraReferences: [extraRef]);
        Assert.Empty(unboundActions);
    }

    [Fact]
    public async Task Sptil010_CodeFix_RepairsCSharp14PartialIntPtrConstructors_WithoutCs9279OrAccessibilityMismatch()
    {
        // Build C# 14 partial (IntPtr) constructor syntax nodes directly so tests exercise Roslyn 5.x partial
        // constructor shapes even under the Roslyn 4.12 test host.
        var definingDecl = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ConstructorDeclaration(
                attributeLists: default,
                modifiers: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TokenList(
                    Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Whitespace("    ")),
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.InternalKeyword,
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space)),
                    Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                        SyntaxTriviaList.Empty,
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword,
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space))),
                identifier: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier("PartialHud"),
                parameterList: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseParameterList("(IntPtr ptr)"),
                initializer: null,
                body: null,
                expressionBody: null,
                semicolonToken: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SemicolonToken));

        var implementingUnchained = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ConstructorDeclaration(
                attributeLists: default,
                modifiers: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TokenList(
                    Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Whitespace("    ")),
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.InternalKeyword,
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space)),
                    Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                        SyntaxTriviaList.Empty,
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword,
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space))),
                identifier: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier("PartialHud"),
                parameterList: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseParameterList("(IntPtr p)"),
                initializer: null,
                body: Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Block()
                    .WithOpenBraceToken(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space),
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenBraceToken,
                        Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space))),
                expressionBody: null,
                semicolonToken: default);

        var implementingWrongChain = implementingUnchained.WithInitializer(
            Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ConstructorInitializer(
                Microsoft.CodeAnalysis.CSharp.SyntaxKind.ThisConstructorInitializer,
                Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseArgumentList("()"))
            .WithColonToken(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Token(
                Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space),
                Microsoft.CodeAnalysis.CSharp.SyntaxKind.ColonToken,
                Microsoft.CodeAnalysis.CSharp.SyntaxFactory.TriviaList(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Space))));

        Assert.True(IntPtrConstructorCodeFixProvider.IsPartialDefiningDeclaration(definingDecl));
        Assert.False(IntPtrConstructorCodeFixProvider.IsPartialDefiningDeclaration(implementingUnchained));

        // 1. Defining declaration MUST become public and NEVER receive ': base(...)' (even if rewriteInitializerToBase=true)
        var fixedDef = IntPtrConstructorCodeFixProvider.RepairConstructorDeclarationSyntax(definingDecl, rewriteInitializerToBase: true);
        Assert.Equal("    public partial PartialHud(IntPtr ptr);", fixedDef.ToFullString());
        Assert.Null(fixedDef.Initializer);

        // 2. Implementing declaration without initializer becomes public AND appends ': base(p)'
        var fixedImpl = IntPtrConstructorCodeFixProvider.RepairConstructorDeclarationSyntax(implementingUnchained, rewriteInitializerToBase: true);
        Assert.Equal("    public partial PartialHud(IntPtr p) : base(p) { }", fixedImpl.ToFullString());

        // 3. Implementing declaration chaining ': this()' becomes public AND rewrites initializer to ': base(p)'
        var fixedWrongChain = IntPtrConstructorCodeFixProvider.RepairConstructorDeclarationSyntax(implementingWrongChain, rewriteInitializerToBase: true);
        Assert.Equal("    public partial PartialHud(IntPtr p) : base(p) { }", fixedWrongChain.ToFullString());

        // 4. Same-document and multi-document solution updates update BOTH defining and implementing parts with matching accessibility
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        workspace.AddProject(ProjectInfo.Create(projectId, VersionStamp.Create(), "PartialTest", "PartialTest", LanguageNames.CSharp));
        var class0 = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ClassDeclaration("PartialHud")
            .AddMembers(definingDecl);
        var class1 = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ClassDeclaration("PartialHud")
            .AddMembers(implementingUnchained);
        var doc0 = workspace.AddDocument(projectId, "Part0.cs", Microsoft.CodeAnalysis.Text.SourceText.From(string.Empty));
        var doc1 = workspace.AddDocument(projectId, "Part1.cs", Microsoft.CodeAnalysis.Text.SourceText.From(string.Empty));
        var solution = workspace.CurrentSolution
            .WithDocumentSyntaxRoot(doc0.Id, Microsoft.CodeAnalysis.CSharp.SyntaxFactory.CompilationUnit().AddMembers(class0))
            .WithDocumentSyntaxRoot(doc1.Id, Microsoft.CodeAnalysis.CSharp.SyntaxFactory.CompilationUnit().AddMembers(class1));

        var root0 = (await solution.GetDocument(doc0.Id)!.GetSyntaxRootAsync())!;
        var root1 = (await solution.GetDocument(doc1.Id)!.GetSyntaxRootAsync())!;
        var defNode = root0.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax>().Single();
        var implNode = root1.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax>().Single();

        var existingInfo = IntPtrConstructorCodeFixProvider.ExistingIntPtrConstructorInfo.Partial(
            implementingSymbol: null!,
            definingSyntax: defNode,
            definingDocumentId: doc0.Id,
            implementingSyntax: implNode,
            implementingDocumentId: doc1.Id);

        var updatedSolution = await IntPtrConstructorCodeFixProvider.RepairExistingIntPtrConstructorSolutionAsync(
            solution,
            existingInfo,
            rewriteInitializerToBase: true,
            CancellationToken.None);

        var text0 = (await updatedSolution.GetDocument(doc0.Id)!.GetTextAsync()).ToString();
        var text1 = (await updatedSolution.GetDocument(doc1.Id)!.GetTextAsync()).ToString();
        Assert.Contains("public partial PartialHud(IntPtr ptr);", text0, StringComparison.Ordinal);
        Assert.DoesNotContain(": base(", text0, StringComparison.Ordinal);
        Assert.Contains("public partial PartialHud(IntPtr p) : base(p)", text1, StringComparison.Ordinal);

        // 5. Same-document partial constructor updates BOTH declarations in one ReplaceNodes pass
        var singleClass = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ClassDeclaration("PartialHud")
            .AddMembers(definingDecl, implementingUnchained);
        var singleDoc = workspace.AddDocument(projectId, "SinglePart.cs", Microsoft.CodeAnalysis.Text.SourceText.From(string.Empty));
        var singleSolution = workspace.CurrentSolution
            .WithDocumentSyntaxRoot(singleDoc.Id, Microsoft.CodeAnalysis.CSharp.SyntaxFactory.CompilationUnit().AddMembers(singleClass));
        var singleRoot = (await singleSolution.GetDocument(singleDoc.Id)!.GetSyntaxRootAsync())!;
        var ctors = singleRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax>().ToArray();
        var singleInfo = IntPtrConstructorCodeFixProvider.ExistingIntPtrConstructorInfo.Partial(
            implementingSymbol: null!,
            definingSyntax: ctors[0],
            definingDocumentId: singleDoc.Id,
            implementingSyntax: ctors[1],
            implementingDocumentId: singleDoc.Id);
        var singleUpdated = await IntPtrConstructorCodeFixProvider.RepairExistingIntPtrConstructorSolutionAsync(
            singleSolution,
            singleInfo,
            rewriteInitializerToBase: true,
            CancellationToken.None);
        var singleText = (await singleUpdated.GetDocument(singleDoc.Id)!.GetTextAsync()).ToString();
        Assert.Contains("public partial PartialHud(IntPtr ptr);", singleText, StringComparison.Ordinal);
        Assert.Contains("public partial PartialHud(IntPtr p) : base(p)", singleText, StringComparison.Ordinal);
    }
}
