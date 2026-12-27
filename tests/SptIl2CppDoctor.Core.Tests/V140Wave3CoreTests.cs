using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class V140Wave3CoreTests
{
    [Fact]
    public void Bl114_UnbuiltProjectScan_RunsMethodAddressDbAndPdataAndUnresolvedDynamicViaRoslyn()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-v140-w3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var pluginsSptDir = Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(pluginsSptDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class CallerCountAttribute : Attribute
                    {
                        public CallerCountAttribute(int count) => Count = count;
                        public int Count { get; }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { IntPtr Pointer { get; } }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr ptr) => Pointer = ptr;
                    }
                }
                namespace Il2CppSystem
                {
                    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                }
                """);

            var bepinBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo? m) { }
                    }
                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public MethodInfo? Patch(MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null, HarmonyMethod? transpiler = null, HarmonyMethod? finalizer = null, HarmonyMethod? ilmanipulator = null) => null;
                    }
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type? type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                        public static System.Collections.Generic.List<MethodInfo> GetDeclaredMethods(Type type) => new();
                        public static Type? TypeByName(string name) => null;
                    }
                }
                """);

            var sptReflBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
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
                }
                """);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;

                namespace EFT
                {
                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_SharedA = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_SharedB = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_Leaf = new IntPtr(3);

                        public Player(IntPtr ptr) : base(ptr) { }

                        [CallerCount(2)]
                        public void SharedMethodA() { _ = NativeMethodInfoPtr_SharedA; }

                        [CallerCount(2)]
                        public void SharedMethodB() { _ = NativeMethodInfoPtr_SharedB; }

                        [CallerCount(0)]
                        public void UnmarkedLeaf() { _ = NativeMethodInfoPtr_Leaf; }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepinBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);
            File.WriteAllBytes(Path.Combine(pluginsSptDir, "SPTushonka.Reflection.dll"), sptReflBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            int tokenSharedA;
            int tokenSharedB;
            int tokenLeaf;
            using (var asmIdx = InteropAssemblyIndex.Load(Path.Combine(interopDir, "Assembly-CSharp.dll")))
            {
                var pType = asmIdx.FindType("EFT.Player")!;
                tokenSharedA = pType.FindMethods("SharedMethodA")[0].MetadataToken;
                tokenSharedB = pType.FindMethods("SharedMethodB")[0].MetadataToken;
                tokenLeaf = pType.FindMethods("UnmarkedLeaf")[0].MetadataToken;
            }

            var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                assemblies: ["Assembly-CSharp"],
                entries:
                [
                    (0x2000L, tokenSharedA, 0),
                    (0x2000L, tokenSharedB, 0),
                    (0x4500L, tokenLeaf, 0),
                ]);
            File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);

            var pdataPe = MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                functions:
                [
                    (0x2000u, 0x2040u, 0x7000u),
                ]);
            File.WriteAllBytes(Path.Combine(spt5Dir, "GameAssembly.dll"), pdataPe);

            // Create an UNBUILT net10.0 client mod project (no bin/ DLL!)
            var modDir = Path.Combine(tempRoot, "UnbuiltMod");
            Directory.CreateDirectory(modDir);
            var csprojPath = Path.Combine(modDir, "UnbuiltMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                    <Reference Include="Il2CppInterop.Runtime" />
                    <Reference Include="0Harmony" />
                    <Reference Include="SPTushonka.Reflection" />
                    <Reference Include="Assembly-CSharp" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(modDir, "Patches.cs"),
                """
                using System.Linq;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace UnbuiltMod;

                public sealed class SharedBodyPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Player), nameof(Player.SharedMethodA));

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class LinqDeclaredMethodsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.GetDeclaredMethods(typeof(Player))
                            .First(m => m.Name == nameof(Player.SharedMethodB) && m.GetParameters().Length == 0);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class ExternalPluginSoftDepPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(AccessTools.TypeByName("ConfigurationManager.ConfigurationManager"), "DrawTooltip");

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public sealed class DynamicTargetPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(Player), System.Environment.GetEnvironmentVariable("DYNAMIC_METHOD")!);

                    [PatchPrefix]
                    private static void Prefix() { }
                }

                public static class ImperativeLeafInstaller
                {
                    public static void Install(Harmony h)
                    {
                        var leaf = AccessTools.Method(typeof(Player), nameof(Player.UnmarkedLeaf));
                        h.Patch(leaf, prefix: new HarmonyMethod(typeof(ImperativeLeafInstaller).GetMethod(nameof(Prefix))));
                    }

                    public static void InstallSuppressed(Harmony h)
                    {
                        var leaf = AccessTools.Method(typeof(Player), nameof(Player.UnmarkedLeaf));
                #pragma warning disable SPTIL008
                        h?.Patch(leaf, prefix: new HarmonyMethod(typeof(ImperativeLeafInstaller).GetMethod(nameof(Prefix))));
                #pragma warning restore SPTIL008
                    }

                    public static void HelperWrapper(Harmony h, MethodBase target)
                    {
                        h.Patch(target, prefix: new HarmonyMethod(typeof(ImperativeLeafInstaller).GetMethod(nameof(Prefix))));
                    }

                    public static void Prefix() { }
                }
                """);

            var report = UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Dir);

            Assert.True(report.Capabilities.InteropAssembliesLoaded);
            Assert.True(report.Capabilities.MethodAddressDbLoaded);
            Assert.True(report.Capabilities.PdataLoaded);
            Assert.NotNull(report.PatchResolution);
            Assert.Equal(5, report.PatchResolution!.TotalPatches);
            Assert.Equal(4, report.PatchResolution.ResolvedPatches);
            Assert.Equal(1, report.PatchResolution.UnresolvedDynamicPatches);
            Assert.Equal(4, report.PatchResolution.MatchedMethodAddressDbPatches);
            Assert.Equal(1, report.SuppressedInSourceCount);

            var sharedDiags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.SharedNativeBody).ToArray();
            Assert.Equal(2, sharedDiags.Length);
            Assert.Contains(sharedDiags, static d => d.SourceType == "UnbuiltMod.SharedBodyPatch" && d.Line is not null);
            Assert.Contains(sharedDiags, static d => d.SourceType == "UnbuiltMod.LinqDeclaredMethodsPatch" && d.Line is not null);

            var pdataLeafDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil008InlinedTarget);
            Assert.Equal("UnmarkedLeaf", pdataLeafDiag.TargetMember);
            Assert.NotNull(pdataLeafDiag.Line);

            var dynDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.UnresolvedDynamicTarget);
            Assert.Equal("UnbuiltMod.DynamicTargetPatch", dynDiag.SourceType);

            var unbuiltDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            Assert.Contains(".db/.pdata", unbuiltDiag.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("binary RVA, .pdata", unbuiltDiag.RecommendedFix, StringComparison.Ordinal);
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
