using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

/// <summary>
/// Opt-in local-cache coexistence proof test against real SPTushonka.Analyzers.IL2CPP 1.3.5.1-48982.8.
/// Runs automatically whenever the NuGet package is present in the local NuGet cache; skips cleanly in offline/CI environments.
/// </summary>
public sealed class RealUpstreamCoexistenceTests
{
    private const string TargetUpstreamPackageVersion = "1.3.5.1-48982.8";

    private sealed class CollectibleAnalyzerLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public CollectibleAnalyzerLoadContext(string mainAssemblyPath)
            : base(isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
            return resolved is not null ? LoadFromAssemblyPath(resolved) : null;
        }
    }

    private static string? TryLocateCachedUpstreamAnalyzerDll()
    {
        var nugetRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(nugetRoot))
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(userProfile))
            {
                return null;
            }

            nugetRoot = Path.Combine(userProfile, ".nuget", "packages");
        }

        var pinnedPath = Path.Combine(
            nugetRoot,
            "sptushonka.analyzers.il2cpp",
            TargetUpstreamPackageVersion,
            "analyzers",
            "dotnet",
            "cs",
            "SPTushonka.Analyzers.IL2CPP.dll");
        return File.Exists(pinnedPath) ? pinnedPath : null;
    }

    private static ImmutableArray<DiagnosticAnalyzer> CreateAllDoctorAnalyzers()
    {
        var analyzerTypes = typeof(ClassInjectionAnalyzer).Assembly
            .GetTypes()
            .Where(static t => !t.IsAbstract &&
                               typeof(DiagnosticAnalyzer).IsAssignableFrom(t) &&
                               !typeof(DiagnosticSuppressor).IsAssignableFrom(t))
            .OrderBy(static t => t.Name, StringComparer.Ordinal)
            .ToArray();

        return [.. analyzerTypes.Select(static t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)];
    }

    [Fact]
    public async Task RealUpstreamDll_AutoModeHasZeroDuplicatesAndZeroBlindSpots_AcrossStandardAndAdversarialProbes()
    {
        var upstreamDllPath = TryLocateCachedUpstreamAnalyzerDll();
        if (upstreamDllPath is null)
        {
            // Opt-in local-cache test: gracefully skip when SPTushonka.Analyzers.IL2CPP is absent (e.g. CI).
            return;
        }

        var alc = new CollectibleAnalyzerLoadContext(upstreamDllPath);
        try
        {
            var upstreamAssembly = alc.LoadFromAssemblyPath(upstreamDllPath);
            var upstreamAnalyzers = upstreamAssembly
                .GetTypes()
                .Where(static t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
                .Select(static t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
                .ToImmutableArray();
            var upstreamGenerators = upstreamAssembly
                .GetTypes()
                .Where(static t => !t.IsAbstract && typeof(IIncrementalGenerator).IsAssignableFrom(t))
                .Select(static t => ((IIncrementalGenerator)Activator.CreateInstance(t)!).AsSourceGenerator())
                .ToImmutableArray();

            Assert.NotEmpty(upstreamAnalyzers);
            Assert.NotEmpty(upstreamGenerators);

            const string interopSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                using Il2CppInterop.Runtime.InteropTypes.Arrays;

                namespace EFT
                {
                    public sealed class CustomBoxedStruct : Il2CppSystem.ValueType
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(10);
                        public CustomBoxedStruct(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public CustomBoxedStruct() : base(IntPtr.Zero) => _ = NativeClassPtr;
                    }

                    public class Player : UnityEngine.MonoBehaviour
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Init = new IntPtr(1);
                        private static readonly IntPtr NativeFieldInfoPtr__healthController = new IntPtr(2);
                        private static readonly IntPtr NativeFieldInfoPtr_NullableDuration = new IntPtr(3);

                        public Player(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Init;
                        public object? _healthController { get; set; }
                        public CustomBoxedStruct NullableDuration { get; set; } = null!;

                        public void Init() => _ = NativeMethodInfoPtr_Init;

                        [InlinedInto(new[] { "EFT.GameWorld.Tick" }, 2, 0, null)]
                        public bool InlinedCheck() => true;

                        public void GenericStep<T>(T item) => _ = item;
                    }
                }
                """;

            const string probeSource = """
                using System;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using Il2CppInterop.Runtime.Injection;
                using SPTushonka.GameClasses;
                using SPTushonka.Reflection.Patching;
                using UnityEngine;

                namespace RealCoexistenceProbe;

                // Edge 1: local var t = typeof(Player) -> SPT0008 fires, SPTIL021 must defer in auto (0 dups)
                public static class LocalTypeOfProbe
                {
                    public static void Inspect()
                    {
                        var t = typeof(Player);
                        _ = t.GetField("_healthController", BindingFlags.Instance | BindingFlags.NonPublic);
                        _ = AccessTools.Field(t, "_healthController");
                    }
                }

                // Edge 2: [GameClass] generic class -> SPT0401 fires, SPTIL030 must defer in auto (0 dups)
                [GameClass]
                public partial class GenericGameClass<T> : MonoBehaviour
                {
                }

                // Edge 3: non-[GameClass] generic managed subclass -> SPTIL030 fires uniquely
                public sealed class PlainGenericBehaviour<T> : MonoBehaviour
                {
                    public PlainGenericBehaviour(IntPtr ptr) : base(ptr) { }
                }

                // Edge 4: unchained public T(IntPtr) on MonoBehaviour -> SPT0301/SPT0305 silent, SPTIL010 MUST catch in auto
                public sealed class UnchainedMonoIntPtr : MonoBehaviour
                {
                    public UnchainedMonoIntPtr(IntPtr ptr)
                        : base(ClassInjector.DerivedConstructorPointer<UnchainedMonoIntPtr>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                        _ = ptr;
                    }
                }

                // Edge 5: single-ctor early return before DerivedConstructorBody -> SPT0305 silent, SPTIL020 MUST catch in auto
                public sealed class SingleCtorEarlyReturn : Il2CppSystem.Object
                {
                    public SingleCtorEarlyReturn(IntPtr ptr) : base(ptr) { }

                    public SingleCtorEarlyReturn(bool fast)
                        : base(ClassInjector.DerivedConstructorPointer<SingleCtorEarlyReturn>())
                    {
                        if (fast)
                        {
                            return;
                        }

                        ClassInjector.DerivedConstructorBody(this);
                    }
                }

                // Standard deferred probes: SPTIL008 (SPT0001) and SPTIL009 (SPT0004)
                public sealed class InlinedProbePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.InlinedCheck));
                    [PatchPrefix]
                    private static bool Prefix() => true;
                }

                public sealed class GenericProbePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.GenericStep));
                    [PatchPrefix]
                    private static bool Prefix() => true;
                }

                // Edge 6: SPTIL031 vs SPT0103 — default defers to SPT0103 (0 dups), null stays caught by SPTIL031
                public static class NullValueTypeSetterProbe
                {
                    public static void Reset(Player p)
                    {
                        p.NullableDuration = default!;
                        p.NullableDuration = null!;
                    }
                }
                """;

            var interopRef = AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", interopSource);
            var baseCompilation = AnalyzerTestHarness.CreateModCompilation(
                probeSource,
                includeBepInExIl2Cpp: true,
                extraReferences: [interopRef]);

            var driver = CSharpGeneratorDriver.Create(
                generators: upstreamGenerators,
                parseOptions: (CSharpParseOptions)baseCompilation.SyntaxTrees[0].Options);
            driver.RunGeneratorsAndUpdateCompilation(baseCompilation, out var generatedCompilation, out _);
            var csharpGenerated = (CSharpCompilation)generatedCompilation;

            // On Roslyn 4.12 (before 4.14's AddEmbeddedAttributeDefinition), GameClassGenerator's post-init callback
            // skips emitting GameClassAttribute; supply its exact generated attribute source so all 11 real upstream
            // SPTushonka.Analyzers.IL2CPP DiagnosticAnalyzers execute identically to .NET 10 SDK builds.
            if (csharpGenerated.GetTypeByMetadataName("SPTushonka.GameClasses.GameClassAttribute") is null)
            {
                var attrTree = CSharpSyntaxTree.ParseText(
                    AnalyzerTestHarness.UpstreamGameClassAttributesStubSource,
                    (CSharpParseOptions)baseCompilation.SyntaxTrees[0].Options,
                    path: "GameClassAttributes.g.cs");
                csharpGenerated = csharpGenerated.AddSyntaxTrees(attrTree);
            }

            Assert.NotNull(csharpGenerated.GetTypeByMetadataName("SPTushonka.GameClasses.GameClassAttribute"));

            var doctorAnalyzers = CreateAllDoctorAnalyzers();
            var combinedAnalyzers = upstreamAnalyzers.AddRange(doctorAnalyzers);

            // 1. Run in auto mode
            var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
                csharpGenerated,
                combinedAnalyzers,
                globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

            var autoUpstream = autoDiags.Where(static d => d.Id.StartsWith("SPT0", StringComparison.Ordinal)).ToArray();
            var autoDoctor = autoDiags.Where(static d => d.Id.StartsWith("SPTIL", StringComparison.Ordinal)).ToArray();

            // Zero duplicate squiggles on the same source line between upstream SPT0* and Doctor SPTIL*!
            var duplicatePairs = (
                from u in autoUpstream
                from d in autoDoctor
                where u.Location.IsInSource && d.Location.IsInSource &&
                      string.Equals(u.Location.SourceTree?.FilePath, d.Location.SourceTree?.FilePath, StringComparison.Ordinal) &&
                      u.Location.GetLineSpan().StartLinePosition.Line == d.Location.GetLineSpan().StartLinePosition.Line
                select $"{u.Id} <-> {d.Id} at line {u.Location.GetLineSpan().StartLinePosition.Line + 1}")
                .ToArray();

            Assert.True(
                duplicatePairs.Length == 0,
                $"Found duplicate auto-mode diagnostics against real SPTushonka.Analyzers.IL2CPP {TargetUpstreamPackageVersion}: {string.Join("; ", duplicatePairs)}");

            // Edge 1: upstream SPT0008 catches local typeof(Player); Doctor SPTIL021 deferred
            Assert.Contains(autoUpstream, static d => d.Id == "SPT0008");
            Assert.DoesNotContain(autoDoctor, static d => d.Id == "SPTIL021");

            // Edge 2 & 3: upstream SPT0401 catches GenericGameClass<T>; Doctor SPTIL030 catches PlainGenericBehaviour<T> only
            Assert.Contains(autoUpstream, static d => d.Id == "SPT0401");
            var auto030 = Assert.Single(autoDoctor, static d => d.Id == "SPTIL030");
            Assert.Contains("PlainGenericBehaviour<T>", auto030.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            // Edge 4 & 5: Doctor closes BOTH auto-mode blind spots
            var auto010 = Assert.Single(autoDoctor, static d => d.Id == "SPTIL010");
            Assert.Contains("UnchainedMonoIntPtr", auto010.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            var auto020 = Assert.Single(autoDoctor, static d => d.Id == "SPTIL020");
            Assert.Contains("SingleCtorEarlyReturn", auto020.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            // Edge 6: Doctor SPTIL031 defers default! to upstream SPT0103 (note: CompileInteropStubReference emits
            // RuntimeCompatibilityAttribute which GameTypes.IsGeneratedAssembly filters, same as SPT0001/SPT0004)
            // and stays active uniquely on null! with 0 duplicates.
            var auto031 = Assert.Single(autoDoctor, static d => d.Id == "SPTIL031");
            Assert.Contains("NullableDuration", auto031.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            // 2. Run in full mode: Doctor emits SPTIL021, SPTIL030 on GenericGameClass<T>, SPTIL031 on both default+null, SPTIL008, SPTIL009
            var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
                csharpGenerated,
                doctorAnalyzers,
                globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

            Assert.Equal(2, fullDiags.Count(static d => d.Id == "SPTIL021"));
            Assert.Equal(2, fullDiags.Count(static d => d.Id == "SPTIL030"));
            Assert.Equal(2, fullDiags.Count(static d => d.Id == "SPTIL031"));
            Assert.Contains(fullDiags, static d => d.Id == "SPTIL008");
            Assert.Contains(fullDiags, static d => d.Id == "SPTIL009");
        }
        finally
        {
            alc.Unload();
        }
    }
}
