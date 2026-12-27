using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class V140Wave2AnalyzerTests
{
    private const string Wave2Stubs = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace HarmonyLib
        {
            public static class GeneralExtensions
            {
                public static T GetDeclaredMember<T>(this T member) where T : System.Reflection.MemberInfo => member;
            }
        }

        namespace UnityEngine
        {
            public struct Vector3
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(10);
                public float x, y, z;
                public Vector3 normalized => this;
            }

            public struct Color32
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(11);
                public byte r, g, b, a;
            }
        }

        namespace EFT
        {
            public class WorldInteractiveObject : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public WorldInteractiveObject(IntPtr ptr) : base(ptr) { }
                public virtual void PlaySound() { }
                public virtual void Interact() { }
                private void PrivateHelper() { }
            }

            public class LootableContainer : WorldInteractiveObject
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                public LootableContainer(IntPtr ptr) : base(ptr) { }
                public override void Interact() { }
            }

            public class Minefield : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(3);
                public Minefield(IntPtr ptr) : base(ptr) { }
                public Il2CppSystem.Collections.IEnumerator FireCoroutine() => null!;
                public bool MoveNext() => false;
            }
        }

        namespace Newtonsoft.Json
        {
            public sealed class JsonSerializerSettings { }
            [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
            public sealed class JsonIgnoreAttribute : Attribute { }
            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Property | AttributeTargets.Field)]
            public sealed class JsonConverterAttribute : Attribute { public JsonConverterAttribute(Type t) { } }
            public static class JsonConvert
            {
                public static string SerializeObject(object? value) => "";
                public static string SerializeObject(object? value, JsonSerializerSettings? settings) => "";
                public static T? DeserializeObject<T>(string json) => default;
                public static T? DeserializeObject<T>(string json, JsonSerializerSettings? settings) => default;
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> Wave2StubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Wave2InteropStubs", Wave2Stubs));

    [Fact]
    public async Task Sptil035_InheritedNonOverriddenTarget_FlagsReflectedTypeMismatchAndRespectsGuards()
    {
        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            // TP: LootableContainer inherits PlaySound from WorldInteractiveObject without overriding
            public sealed class BadInheritedPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.PlaySound));

                [PatchPrefix]
                private static void Prefix() { }
            }

            // Safe: normalized with .GetDeclaredMember()
            public sealed class SafeDeclaredMemberPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.PlaySound))!.GetDeclaredMember();

                [PatchPrefix]
                private static void Prefix() { }
            }

            // Safe: targets declaring base type directly
            public sealed class SafeBaseTypePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(WorldInteractiveObject), nameof(WorldInteractiveObject.PlaySound));

                [PatchPrefix]
                private static void Prefix() { }
            }

            // Safe: overridden on LootableContainer (ReflectedType == DeclaringType)
            public sealed class SafeOverriddenPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.Interact));

                [PatchPrefix]
                private static void Prefix() { }
            }

            // Safe: private base member (AccessTools walks BaseType -> ReflectedType == DeclaringType)
            public sealed class SafePrivateBasePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(LootableContainer), "PrivateHelper");

                [PatchPrefix]
                private static void Prefix() { }
            }
            """;

        var comp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave2StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var d = Assert.Single(diags, static x => x.Id == "SPTIL035");
        Assert.Contains("LootableContainer.PlaySound", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("WorldInteractiveObject", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil037_CoroutinePrefixReturningFalseWithoutResult_FlagsAndExemptsFixedPrefixes()
    {
        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            // TP 1: returns false with no __result parameter
            public sealed class BadSkipNoResultPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                [PatchPrefix]
                private static bool Prefix() => false;
            }

            // TP 2: declares ref __result but never assigns it before returning false
            public sealed class BadSkipUnassignedResultPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                [PatchPrefix]
                private static bool Prefix(ref Il2CppSystem.Collections.IEnumerator __result) => false;
            }

            // Safe 1: assigns __result before returning false
            public sealed class GoodAssignedResultPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                [PatchPrefix]
                private static bool Prefix(ref Il2CppSystem.Collections.IEnumerator __result)
                {
                    __result = null!;
                    return false;
                }
            }

            // Safe 2: always returns true (including with nested lambda / local function returning false)
            public sealed class GoodAlwaysTruePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));

                [PatchPrefix]
                private static bool Prefix()
                {
                    Func<int, bool> pred = x => x > 0;
                    static bool LocalHelper() => false;
                    _ = pred(1) || LocalHelper();
                    return true;
                }
            }

            // Safe 3: target returns bool (not IEnumerator)
            public sealed class GoodNonCoroutinePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.Method(typeof(Minefield), nameof(Minefield.MoveNext));

                [PatchPrefix]
                private static bool Prefix() => false;
            }
            """;

        var comp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave2StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var hits = diags.Where(static d => d.Id == "SPTIL037").ToArray();
        Assert.Equal(2, hits.Length);
        Assert.Contains(hits, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadSkipNoResultPatch", StringComparison.Ordinal));
        Assert.Contains(hits, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadSkipUnassignedResultPatch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil018_ExpandedDtoWalkAndUnityMathStructStjAndNewtonsoft()
    {
        const string source = """
            using System;
            using EFT;
            using Newtonsoft.Json;
            using System.Text.Json;
            using UnityEngine;

            namespace Mod;

            public sealed class BadDtoWithIl2Cpp
            {
                public Minefield? Field { get; set; }
            }

            public sealed class BadDtoWithVector3
            {
                public Vector3 Position { get; set; }
            }

            public sealed class BadDtoWithIntPtr
            {
                public IntPtr Handle { get; set; }
            }

            public sealed class SafeDtoWithIgnoredIl2Cpp
            {
                [Newtonsoft.Json.JsonIgnore]
                [System.Text.Json.Serialization.JsonIgnore]
                public Minefield? Ignored { get; set; }

                public string Name { get; set; } = "";
            }

            public static class JsonCalls
            {
                public static void Run(BadDtoWithIl2Cpp dto1, BadDtoWithVector3 dto2, BadDtoWithIntPtr dto3, SafeDtoWithIgnoredIl2Cpp safe)
                {
                    _ = JsonConvert.SerializeObject(dto1);      // SPTIL018 (auto + full)
                    _ = JsonConvert.SerializeObject(dto2);      // SPTIL018 (auto + full, cyclic Vector3)
                    _ = JsonSerializer.Serialize(dto2);         // SPTIL018 (full only; auto defers STJ to SPT0105)
                    _ = JsonSerializer.Serialize(dto3);         // SPTIL018 (full only, IntPtr)
                    _ = JsonSerializer.Serialize(new Color32()); // SPTIL018 (full only, field-only Unity struct)

                    // Safe exemptions (0 SPTIL018)
                    _ = JsonConvert.SerializeObject(safe);
                    _ = JsonSerializer.Serialize(safe);
                    _ = JsonConvert.SerializeObject(dto1, new JsonSerializerSettings());
                    _ = JsonSerializer.Serialize(dto2, new JsonSerializerOptions());
                    _ = JsonConvert.SerializeObject(new Color32()); // Newtonsoft serializes public fields cleanly
                }
            }
            """;

        var comp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave2StubRef.Value]);

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new ManagedJsonOnIl2CppAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.Equal(5, fullDiags.Count(static d => d.Id == "SPTIL018"));

        var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new ManagedJsonOnIl2CppAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        Assert.Equal(2, autoDiags.Count(static d => d.Id == "SPTIL018"));
    }

    [Fact]
    public async Task Sptil018_DiamondDepthVisitAndOverriddenJsonIgnore_NoFnOrFp()
    {
        const string source = """
            using EFT;
            using Newtonsoft.Json;

            namespace Mod;

            public sealed class SharedLeafDto { public Minefield? Field { get; set; } }
            public sealed class Level3Dto { public SharedLeafDto? Leaf { get; set; } }
            public sealed class Level2Dto { public Level3Dto? L3 { get; set; } }
            public sealed class Level1Dto { public Level2Dto? L2 { get; set; } }
            public sealed class DiamondRootDto
            {
                public Level1Dto? Deep { get; set; }     // visits SharedLeafDto at depth 4 first
                public SharedLeafDto? Shallow { get; set; } // visits SharedLeafDto at depth 1 second
            }

            public class BaseDto { public virtual Minefield? Target { get; set; } }
            public sealed class IgnoredOverrideDto : BaseDto
            {
                [JsonIgnore]
                public override Minefield? Target { get; set; }
            }

            public static class Cases
            {
                public static void Run(DiamondRootDto diamond, IgnoredOverrideDto safe)
                {
                    _ = JsonConvert.SerializeObject(diamond);
                    _ = JsonConvert.SerializeObject(safe);
                }
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave2StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        var hit = Assert.Single(diags, static d => d.Id == "SPTIL018");
        Assert.Contains("DiamondRootDto", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PatchTargetResolver_NestedInGenericMakeGenericType_DoesNotCrash_AndConditionalImperativeSeedsLocal()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            public sealed class Outer<T>
            {
                public sealed class Inner { }
            }

            public sealed class MakeGenericZeroArityPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(Outer<int>.Inner).MakeGenericType(Type.EmptyTypes).GetMethod("Foo");

                [PatchPrefix]
                private static void Prefix() { }
            }

            public static class ConditionalImperativePatch
            {
                public static void Install(Harmony h, bool enabled)
                {
                    if (enabled)
                    {
                        var m = AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine));
                        h.Patch(m, prefix: new HarmonyMethod(typeof(ConditionalImperativePatch).GetMethod(nameof(BadPrefix)), priority: 100));
                    }
                }

                public static bool BadPrefix() => false;
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave2StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer()]);

        var hit = Assert.Single(diags, static d => d.Id == "SPTIL037");
        Assert.Contains("BadPrefix", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
