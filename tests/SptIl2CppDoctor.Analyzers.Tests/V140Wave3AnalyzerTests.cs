using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class V140Wave3AnalyzerTests
{
    private const string Wave3Stubs = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace EFT
        {
            public interface ISpawnSystem : IIl2CppObjectBase
            {
                void SelectSpawnPoint();
            }

            public class SpawnSystem : Il2CppSystem.Object, ISpawnSystem
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public SpawnSystem(IntPtr ptr) : base(ptr) { }

                [InlinedInto(new[] { "EFT.LocalGame.Start" }, 1, 0, null)]
                public void SelectSpawnPoint() { }
            }

            public class Minefield : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                public Minefield(IntPtr ptr) : base(ptr) { }
                public Il2CppSystem.Collections.IEnumerator FireCoroutine() => null!;

                [InlinedInto(new[] { "EFT.Player.Tick" }, 2, 0, null)]
                public void Trigger() { }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> Wave3StubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Wave3InteropStubs", Wave3Stubs));

    [Fact]
    public async Task Bl114_InheritedGetTargetMethod_AttributeGenericAndVirtualOverride()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            // Pattern 1: tyr-dehazardifier custom attribute + GetType().GetCustomAttribute<PatchTargetAttribute>()
            [AttributeUsage(AttributeTargets.Class)]
            public sealed class PatchTargetAttribute : Attribute
            {
                public Type TargetType { get; }
                public string MethodName { get; }
                public PatchTargetAttribute(Type targetType, string methodName)
                {
                    TargetType = targetType;
                    MethodName = methodName;
                }
            }

            public abstract class DisableDamagePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod()
                {
                    var attr = GetType().GetCustomAttribute<PatchTargetAttribute>();
                    return AccessTools.Method(attr!.TargetType, attr.MethodName);
                }
            }

            [PatchTarget(typeof(Minefield), nameof(Minefield.FireCoroutine))]
            public sealed class MinefieldCoroutinePatch : DisableDamagePatch
            {
                [PatchPrefix]
                private static bool Prefix() => false;
            }

            // Pattern 2: generic base class substituting typeof(T)
            public abstract class GenericTriggerPatch<T> : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(T), "Trigger");
            }

            public sealed class MinefieldTriggerPatch : GenericTriggerPatch<Minefield>
            {
                [PatchPrefix]
                private static void Prefix() { }
            }

            // Pattern 3: abstract property override on concrete subclass
            public abstract class VirtualTargetPatch : ModulePatch
            {
                protected abstract Type TargetType { get; }
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(TargetType, nameof(Minefield.Trigger));
            }

            public sealed class ConcreteVirtualPatch : VirtualTargetPatch
            {
                protected override Type TargetType => typeof(Minefield);

                [PatchPrefix]
                private static void Prefix() { }
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave3StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var d037 = Assert.Single(diags, static d => d.Id == "SPTIL037");
        Assert.Contains("MinefieldCoroutinePatch", d037.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        Assert.Equal(2, diags.Count(static d => d.Id == "SPTIL008"));
    }

    [Fact]
    public async Task Bl114_HelperIndirectedGetInterfaceMap_ResolvesImplementationMethod()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            public sealed class SelectSpawnPointPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => ImplementationOf(nameof(ISpawnSystem.SelectSpawnPoint));

                internal static MethodBase? ImplementationOf(string method)
                {
                    var map = typeof(SpawnSystem).GetInterfaceMap(typeof(ISpawnSystem));
                    return map.TargetMethods[Array.IndexOf(map.InterfaceMethods, typeof(ISpawnSystem).GetMethod(method))];
                }

                [PatchPostfix]
                private static void Postfix() { }
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave3StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var d008 = Assert.Single(diags, static d => d.Id == "SPTIL008");
        Assert.Contains("SelectSpawnPoint", d008.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bl114_ImperativeHarmonyPatch_DetectsTrapsOnLocalTargetAndHandlers()
    {
        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;

            namespace Mod;

            public static class ImperativePatcher
            {
                public static void Apply(Harmony harmony)
                {
                    var coro = AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));
                    if (coro != null)
                    {
                        harmony.Patch(coro, prefix: new HarmonyMethod(
                            typeof(ImperativePatcher).GetMethod(nameof(BadCoroPrefix), BindingFlags.NonPublic | BindingFlags.Static)));
                    }

                    var trig = AccessTools.Method(typeof(Minefield), nameof(Minefield.Trigger));
                    harmony.Patch(trig, transpiler: new HarmonyMethod(
                        typeof(ImperativePatcher).GetMethod(nameof(BadTranspiler), BindingFlags.NonPublic | BindingFlags.Static)));
                }

                private static bool BadCoroPrefix() => false;
                private static void BadTranspiler() { }
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave3StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.Single(diags, static d => d.Id == "SPTIL037");
        Assert.Single(diags, static d => d.Id == "SPTIL008");
        Assert.Single(diags, static d => d.Id == "SPTIL004");
    }
}
