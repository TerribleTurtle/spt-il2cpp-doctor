using System.Globalization;
using System.Text.Json;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class Phase3HardeningCoreTests
{
    [Fact]
    public void ServerProjectWithReferenceOutputAssemblyFalse_StaysDedicatedServer_ZeroServerPackageAndNuGetFps()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_refout_{Guid.NewGuid():N}");
        try
        {
            var serverDir = Path.Combine(tempRoot, "MyModServer");
            var clientDir = Path.Combine(tempRoot, "MyModClient");
            Directory.CreateDirectory(serverDir);
            Directory.CreateDirectory(clientDir);

            File.WriteAllText(
                Path.Combine(clientDir, "MyModClient.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(serverDir, "MyModServer.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTarkov.Server.Core" Version="5.0.0" />
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.0" />
                    <ProjectReference Include="..\MyModClient\MyModClient.csproj" ReferenceOutputAssembly="false" Private="false" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var report = ProjectHealthAnalyzer.Analyze(tempRoot);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.ServerPackageTrap);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);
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
    public void PackageReferenceUpdate_MergesMetadataOntoInclude_EliminatingPrePatchAndInteropShadowFps()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_pkgupd_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(tempRoot, "UpdateMergeMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                    <PackageReference Update="SPTushonka.Modules" PrivateAssets="all" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                    <PackageReference Update="Newtonsoft.Json" ExcludeAssets="all" />
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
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
    public void NuGetSourceMapping_ProbesTransitiveBepInExCoreCommonAndAnalyzers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_nuget_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="BepInEx.Unity.IL2CPP" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="EscapeFromTushonka.GameLibs" />
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(tempRoot, "TransitiveProbeMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            var nugetDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);
            Assert.Contains("BepInEx.Core", nugetDiag.Message, StringComparison.Ordinal);
            Assert.Contains("BepInEx.Unity.Common", nugetDiag.Message, StringComparison.Ordinal);
            Assert.Contains("SPTushonka.Analyzers.IL2CPP", nugetDiag.Message, StringComparison.Ordinal);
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
    public void LegacySptGuid_LineKeyedDedup_KeepsStandaloneLaterLineWhenFirstLineIsDeduplicated()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_guidline_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var csprojPath = Path.Combine(tempRoot, "MultiLineGuidMod.csproj");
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

            File.WriteAllText(
                Path.Combine(tempRoot, "Plugin.cs"),
                """
                namespace MultiLineGuidMod;
                public static class PluginGuids
                {
                    public const string LineOne = "com.spt.core";
                    public const string LineTwo = "com.spt.core";
                }
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            var guidDiags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.LegacySptGuid).ToArray();
            Assert.Equal(2, guidDiags.Length);
            Assert.NotEqual(guidDiags[0].Line, guidDiags[1].Line);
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
    public void CompiledDllChecks_CatchPrePatchMajorMinorMismatchAndAlignedLegacyFrameworkAssemblies()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_bin_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var sptCore51Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Core",
                """
                [assembly: System.Reflection.AssemblyVersion("5.1.0.0")]
                namespace SPTushonka.Core { public static class Marker { public static void Touch() { } } }
                """);
            var sptReflection51Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                [assembly: System.Reflection.AssemblyVersion("5.1.0.0")]
                namespace SPTushonka.Reflection { public static class PatchMarker { public static void Ping() { } } }
                """);
            var bepMonoBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.Mono",
                "namespace BepInEx.Unity.Mono { public abstract class BaseUnityPlugin { } }");
            var bepCore5Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                [assembly: System.Reflection.AssemblyVersion("5.4.21.0")]
                namespace BepInEx { public static class CoreMarker { public static void Ping() { } } }
                """);
            var sptPrePatchBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPT.PrePatch",
                "namespace SPT.PrePatch { public static class PrePatchMarker { public static void Check() { } } }");

            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "LegacyAndMismatchMod",
                """
                public sealed class BadMod : BepInEx.Unity.Mono.BaseUnityPlugin
                {
                    public static void Run()
                    {
                        SPTushonka.Core.Marker.Touch();
                        SPTushonka.Reflection.PatchMarker.Ping();
                        BepInEx.CoreMarker.Ping();
                        SPT.PrePatch.PrePatchMarker.Check();
                    }
                }
                """,
                [sptCore51Bytes, sptReflection51Bytes, bepMonoBytes, bepCore5Bytes, sptPrePatchBytes]);

            var modPath = Path.Combine(tempRoot, "LegacyAndMismatchMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            var scanReport = UnifiedEngineScanner.Scan(modPath, spt5Dir: spt5Dir);
            Assert.Contains(scanReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate && d.TargetAssembly == "SPTushonka.Core");
            Assert.Contains(scanReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate && d.TargetAssembly == "SPTushonka.Reflection");

            var legacyTargets = scanReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacyFramework)
                .Select(static d => d.TargetAssembly)
                .ToArray();
            Assert.Contains("BepInEx.Unity.Mono", legacyTargets);
            Assert.Contains("BepInEx.Core", legacyTargets);
            Assert.Contains("SPT.PrePatch", legacyTargets);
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
    public void EngineAPatchingParity_FieldAccessorAttr_SharedBodyAttr_ReverseOnly_HarmonyArgument_InvariantGeneric_AndCctorBacking()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_p3_patch_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
                    public sealed class FieldAccessorAttribute : Attribute { }

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class SharedBodyAttribute : Attribute
                    {
                        public readonly string[] Methods;
                        public readonly int Count;
                        public SharedBodyAttribute(string[] methods, int count) { Methods = methods; Count = count; }
                    }

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                }
                namespace Il2CppSystem.Collections.Generic
                {
                    public class List<T> : Il2CppSystem.Object { public List(IntPtr p) : base(p) { } }
                }
                """);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    public enum MethodType { Normal = 0, Getter = 1, Setter = 2, Constructor = 3, StaticConstructor = 4 }
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string name) { }
                        public HarmonyPatch(Type t, string name, MethodType mt) { }
                        public HarmonyPatch(Type t, MethodType mt, Type[] args) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyPrefix : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyPostfix : Attribute { }
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)] public sealed class HarmonyReversePatch : Attribute { }
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Parameter, AllowMultiple = true)]
                    public sealed class HarmonyArgument : Attribute
                    {
                        public HarmonyArgument(int index) { }
                        public HarmonyArgument(string originalName, string newName) { }
                    }
                }
                """);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;

                namespace EFT
                {
                    public class Item : Il2CppSystem.Object { public Item(IntPtr p) : base(p) { } }

                    public struct BlittableCoords
                    {
                        public float X;
                        public void Reset() { }
                    }

                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Apply = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Shared = new IntPtr(2);
                        private static IntPtr NativeDirectCallPtr_Apply;

                        static Player()
                        {
                            // Mirrors Pass20GenerateStaticConstructors Ldsfld NativeMethodInfoPtr_* inside .cctor()
                            NativeDirectCallPtr_Apply = NativeMethodInfoPtr_Apply;
                        }

                        public Player(IntPtr p) : base(p) { }
                        public Player(int seed) : base(IntPtr.Zero) => _ = seed;

                        [FieldAccessor]
                        public int Health { get => 0; set { } }

                        [SharedBody(new[] { "EFT.Other.Folded()" }, 3)]
                        public bool SharedMethod() => NativeMethodInfoPtr_Shared != IntPtr.Zero;

                        [InlinedInto(new[] { "EFT.GameWorld.Tick()" }, 2, 0, null)]
                        public bool InlinedMethod() => NativeMethodInfoPtr_Apply != IntPtr.Zero;

                        public void ApplyItems(Il2CppSystem.Collections.Generic.List<Item> items, int count)
                        {
                            _ = (items, count, NativeMethodInfoPtr_Apply);
                        }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            // 1. Verify .cctor() with Ldsfld NativeMethodInfoPtr_* is ManagedOrUnstripped (NOT Patchable!) and [FieldAccessor] is FieldAccessor
            using (var universe = InteropUniverse.Open(spt5Dir))
            {
                var inspectReport = InteropInspector.Inspect("EFT.Player", universe, includeFieldAccessors: true);
                var cctor = Assert.Single(inspectReport.Methods, static m => m.Name == ".cctor");
                Assert.Equal(Il2CppBackingKind.ManagedOrUnstripped, cctor.BackingKind);
                Assert.Equal(PatchabilityVerdict.ManagedWrapperOrUnstripped, cctor.Verdict);

                var healthGetter = Assert.Single(inspectReport.Methods, static m => m.Name == "get_Health");
                Assert.Equal(Il2CppBackingKind.FieldAccessor, healthGetter.BackingKind);
                Assert.Equal(PatchabilityVerdict.UnpatchableFieldAccessor, healthGetter.Verdict);

                // Verify Scope 1 InspectReportRenderer summary math + trimmed Native: line + blank line separation
                using var sw = new StringWriter();
                InspectReportRenderer.RenderText(inspectReport, sw, useAnsi: false);
                var inspectText = sw.ToString();
                Assert.Contains("Managed=", inspectText, StringComparison.Ordinal);
                Assert.DoesNotContain("sharedBodyGuard=NotShared", inspectText, StringComparison.Ordinal);
                Assert.DoesNotContain("sharedBodyGuard=NotApplicable", inspectText, StringComparison.Ordinal);
                Assert.DoesNotContain("pdata=n/a", inspectText, StringComparison.Ordinal);
            }

            // 2. Verify Engine A patching fixes
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "EngineAParityMod",
                """
                using EFT;
                using HarmonyLib;

                namespace EngineAParityMod;

                [HarmonyPatch(typeof(Player), nameof(Player.Health), MethodType.Getter)]
                public static class FieldAccessorAttrPatch
                {
                    [HarmonyPrefix] public static bool Prefix() => true;
                }

                [HarmonyPatch(typeof(Player), nameof(Player.SharedMethod))]
                public static class SharedBodyAttrPatch
                {
                    [HarmonyPrefix] public static bool Prefix() => true;
                }

                [HarmonyPatch(typeof(Player), nameof(Player.InlinedMethod))]
                [HarmonyReversePatch]
                public static class ReverseOnlyInlinedPatch
                {
                    public static bool CallOriginal(Player p) => false;
                }

                [HarmonyPatch(typeof(Player), nameof(Player.ApplyItems))]
                public static class HarmonyArgAndInvariantGenericPatch
                {
                    [HarmonyPrefix]
                    [HarmonyArgument("count", "renamedCount")]
                    public static void Prefix(
                        [HarmonyArgument(0)] Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object> wrongInvariantList,
                        int renamedCount) => _ = (wrongInvariantList, renamedCount);
                }

                [HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(int) })]
                public static class BadCtorResultPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix(Player __result) => _ = __result;
                }

                [HarmonyPatch(typeof(BlittableCoords), nameof(BlittableCoords.Reset))]
                public static class BlittableFieldPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix(ref float ___X, float ___0) => _ = (___X, ___0);
                }

                [HarmonyPatch(typeof(Player), nameof(Player.ApplyItems))]
                public static class Il2CppDigitIndexFieldPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix(int ___0) => _ = ___0;
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var modPath = Path.Combine(tempRoot, "EngineAParityMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            var patchReport = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);
            Assert.Contains(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.FieldAccessorAttrPatch" && d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget);
            Assert.Contains(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.SharedBodyAttrPatch" && d.RuleId == RuleIds.SharedNativeBody);
            Assert.DoesNotContain(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.ReverseOnlyInlinedPatch" && d.RuleId == RuleIds.Sptil008InlinedTarget);
            Assert.Contains(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.HarmonyArgAndInvariantGenericPatch" && d.RuleId == RuleIds.Sptil006PatchSignatureMismatch && d.Message.Contains("wrongInvariantList", StringComparison.Ordinal));
            Assert.DoesNotContain(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.HarmonyArgAndInvariantGenericPatch" && d.Message.Contains("renamedCount", StringComparison.Ordinal));
            Assert.Contains(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.BadCtorResultPatch" && d.RuleId == RuleIds.Sptil006PatchSignatureMismatch && d.Message.Contains("returns void", StringComparison.Ordinal));
            Assert.DoesNotContain(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.BlittableFieldPatch" && d.RuleId == RuleIds.Sptil005TripleUnderscoreField);
            Assert.Contains(patchReport.Diagnostics, static d => d.SourceType == "EngineAParityMod.Il2CppDigitIndexFieldPatch" && d.RuleId == RuleIds.Sptil005TripleUnderscoreField && d.Message.Contains("___0", StringComparison.Ordinal));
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
    public void Scope1Readability_TextRendererHeaderAndRuleCatalogProseLengths_MeetBudgets()
    {
        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: ["MyMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(RuleIds.Sptil001BaseUnityPluginOnIl2Cpp, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap, "Msg 1", "Fix 1", "MyMod", null, "MyPlugin", null, null, null, null),
                new DoctorDiagnostic(RuleIds.Sptil002StrandedUnityMessageOnBasePlugin, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap, "Msg 2", "Fix 2", "MyMod", null, "MyPlugin", "Update", null, null, null),
            ]);

        using var sw = new StringWriter();
        TextReportRenderer.Render(report, sw, useAnsi: false);
        var rendered = sw.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("Scanned targets: 1", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Scanned assemblies:", rendered, StringComparison.Ordinal);
        Assert.Contains("Fix: Fix 1\n\n[Error][ConfirmedTrap] SPTIL002", rendered, StringComparison.Ordinal);

        // RuleCatalog Scope 1 prose compactness budgets
        foreach (var rule in RuleCatalog.All)
        {
            Assert.True(
                rule.ShortDescription.Length <= 110,
                $"Rule {rule.Id} ShortDescription is {rule.ShortDescription.Length} chars (>110): {rule.ShortDescription}");
            Assert.True(
                rule.DefaultRecommendedFix.Length <= 180,
                $"Rule {rule.Id} DefaultRecommendedFix is {rule.DefaultRecommendedFix.Length} chars (>180): {rule.DefaultRecommendedFix}");
        }
    }
}
