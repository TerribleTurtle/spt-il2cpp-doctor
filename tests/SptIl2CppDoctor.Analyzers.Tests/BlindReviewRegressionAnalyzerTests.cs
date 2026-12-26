using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class BlindReviewRegressionAnalyzerTests
{
    [Fact]
    public async Task Sptil020_ContinueInSwitchInsideDoWhile_AndForwardGotoEpilogueVsBypass()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            // 1. Continue inside switch inside do-while bypasses DerivedConstructorBody(this) -> MUST report SPTIL020
            public sealed class ContinueInSwitchDoWhile : MonoBehaviour
            {
                public ContinueInSwitchDoWhile(IntPtr ptr) : base(ptr) { }

                public ContinueInSwitchDoWhile(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<ContinueInSwitchDoWhile>())
                {
                    do
                    {
                        switch (mode)
                        {
                            case 1:
                                continue;
                            default:
                                break;
                        }

                        ClassInjector.DerivedConstructorBody(this);
                    } while (mode > 10);
                }
            }

            // 2. Forward goto to epilogue label that calls DerivedConstructorBody(this) -> MUST NOT report SPTIL020
            public sealed class ForwardGotoEpilogue : MonoBehaviour
            {
                public ForwardGotoEpilogue(IntPtr ptr) : base(ptr) { }

                public ForwardGotoEpilogue(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<ForwardGotoEpilogue>())
                {
                    if (mode < 0)
                    {
                        goto done;
                    }

                    _ = mode * 2;
                done:
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            // 3. Both if/else branches jump to epilogue label calling DerivedConstructorBody(this) -> MUST NOT report SPTIL020
            public sealed class BothBranchesGotoEpilogue : MonoBehaviour
            {
                public BothBranchesGotoEpilogue(IntPtr ptr) : base(ptr) { }

                public BothBranchesGotoEpilogue(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<BothBranchesGotoEpilogue>())
                {
                    if (mode < 0)
                    {
                        goto done;
                    }
                    else
                    {
                        goto done;
                    }
                done:
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            // 4. Forward goto jumping OVER DerivedConstructorBody(this) -> MUST report SPTIL020
            public sealed class ForwardGotoBypass : MonoBehaviour
            {
                public ForwardGotoBypass(IntPtr ptr) : base(ptr) { }

                public ForwardGotoBypass(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<ForwardGotoBypass>())
                {
                    if (mode < 0)
                    {
                        goto exit;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                exit:
                    ;
                }
            }

            // 5. Switch goto case / goto default followed by unconditional DerivedConstructorBody(this) -> MUST NOT report SPTIL020
            public sealed class SwitchGotoCaseBeforeBody : MonoBehaviour
            {
                public SwitchGotoCaseBeforeBody(IntPtr ptr) : base(ptr) { }

                public SwitchGotoCaseBeforeBody(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<SwitchGotoCaseBeforeBody>())
                {
                    switch (mode)
                    {
                        case 1:
                            goto case 2;
                        case 2:
                            goto default;
                        default:
                            break;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Equal(2, sptil020.Length);
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ContinueInSwitchDoWhile", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ForwardGotoBypass", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ForwardGotoEpilogue", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BothBranchesGotoEpilogue", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SwitchGotoCaseBeforeBody", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil025_NonGenericSubclassOfClosedIl2CppGenericInReferencedAssembly_ReportsBaseListAndCreation()
    {
        const string externalLibSource = """
            using System;
            using EFT.UI;

            namespace ExternalHelperLib
            {
                public enum EExternalCustomAction
                {
                    Toggle = 1,
                }

                public class ExternalNonGenericInteractions : ContextInteractions<EExternalCustomAction>
                {
                    public ExternalNonGenericInteractions(IntPtr ptr) : base(ptr) { }
                    public ExternalNonGenericInteractions() : base(IntPtr.Zero) { }
                }
            }
            """;

        var externalLibComp = AnalyzerTestHarness.CreateModCompilation(
            externalLibSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericCustomEnumAnalyzerTests.Il2CppGenericEnumStubRef.Value]);
        Assert.Empty(externalLibComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        using var externalStream = new MemoryStream();
        var emitResult = externalLibComp.Emit(externalStream);
        Assert.True(emitResult.Success);
        var externalLibRef = MetadataReference.CreateFromImage(externalStream.ToArray());

        const string modSource = """
            using System;
            using ExternalHelperLib;

            namespace SampleMod;

            public sealed class ModDerivedFromNonGenericClosedBase : ExternalNonGenericInteractions
            {
                public ModDerivedFromNonGenericClosedBase(IntPtr ptr) : base(ptr) { }
            }

            public static class ModFactory
            {
                public static object Create() => new ExternalNonGenericInteractions();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            modSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericCustomEnumAnalyzerTests.Il2CppGenericEnumStubRef.Value, externalLibRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var sptil025 = diagnostics.Where(static d => d.Id == "SPTIL025").ToArray();
        Assert.Equal(2, sptil025.Length);
        Assert.All(sptil025, static d => Assert.Contains("EExternalCustomAction", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil002_VirtualOverrideForwardedViaBasePluginReference_ProducesZeroFalsePositives_WhileUnforwardedStillWarns()
    {
        const string source = """
            using System;
            using BepInEx.Unity.IL2CPP;
            using UnityEngine;

            namespace SampleMod;

            public abstract class ModPluginBase : BasePlugin
            {
                public override void Load()
                {
                    OnEnable();
                    AddComponent<PluginDriver>();
                }

                protected virtual void OnEnable() { }
                internal virtual void Update() { }
                protected virtual void LateUpdate() { }
            }

            public sealed class ConcreteModPlugin : ModPluginBase
            {
                protected override void OnEnable() { }
                internal override void Update() { }
                protected override void LateUpdate() { }
            }

            public sealed class PluginDriver : MonoBehaviour
            {
                public PluginDriver(IntPtr ptr) : base(ptr) { }
                private ModPluginBase? _plugin;
                private void Update() => _plugin?.Update();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        var sptil002 = diagnostics.Where(static d => d.Id == "SPTIL002").ToArray();
        Assert.Equal(2, sptil002.Length);
        Assert.All(sptil002, static d => Assert.Contains("LateUpdate", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.DoesNotContain(sptil002, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnEnable", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil002, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'Update'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil015_LoopSecondPassRuns_WhenBackEdgeIntersectionEmptiesTrackedState()
    {
        const string interopSource = """
            using System;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT
            {
                public sealed class MongoID : Il2CppSystem.ValueType
                {
                    public MongoID(IntPtr ptr) : base(ptr) { }
                    public ulong _counter { get; set; }
                    public MongoID Clone() => new MongoID(IntPtr.Zero);
                }
            }
            """;

        var interopRef = AnalyzerTestHarness.CompileInteropStubReference("Sptil015LoopStub", interopSource);

        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            public static class LoopSecondPassCases
            {
                public static void ForLoopBackEdgeEmptiesOwnedFresh(ref MongoID external, int count)
                {
                    ref var slot = ref external;
                    slot = new MongoID(IntPtr.Zero);
                    for (var i = 0; i < count; i++)
                    {
                        var copy = slot;
                        slot = new MongoID(IntPtr.Zero);
                        copy._counter = 1UL;
                        slot = ref external;
                    }
                }

                public static void WhileLoopBackEdgeEmptiesOwnedFresh(ref MongoID external, int count)
                {
                    ref var slot = ref external;
                    slot = new MongoID(IntPtr.Zero);
                    var i = 0;
                    while (i++ < count)
                    {
                        var copy = slot;
                        slot = new MongoID(IntPtr.Zero);
                        copy._counter = 2UL;
                        slot = ref external;
                    }
                }

                public static void ForEachLoopBackEdgeEmptiesOwnedFresh(ref MongoID external, int[] items)
                {
                    ref var slot = ref external;
                    slot = new MongoID(IntPtr.Zero);
                    foreach (var _ in items)
                    {
                        var copy = slot;
                        slot = new MongoID(IntPtr.Zero);
                        copy._counter = 3UL;
                        slot = ref external;
                    }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        var sptil015 = diagnostics.Where(static d => d.Id == "SPTIL015").ToArray();
        Assert.Equal(3, sptil015.Length);
    }
}
