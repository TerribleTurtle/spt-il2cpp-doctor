using System.Text;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class Wave4HardeningCoreTests
{
    [Fact]
    public void InteropAssemblyIndex_ThreeArgInlinedIntoAttribute_DoesNotDecodeTrailerBytesAsForwardsTo()
    {
        const string source = """
            using System;

            namespace Il2CppInterop.Common.Attributes
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class InlinedIntoAttribute : Attribute
                {
                    public InlinedIntoAttribute(string[] callers, int count, int directCalls) { }
                    public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    public string? ExtraNamed { get; set; }
                }
            }

            namespace EFT
            {
                public class InlineTarget
                {
                    [Il2CppInterop.Common.Attributes.InlinedIntoAttribute(new[] { "EFT.CallerA.Run" }, 0, 0)]
                    public void ThreeArgZeroNamed() { }

                    [Il2CppInterop.Common.Attributes.InlinedIntoAttribute(new[] { "EFT.CallerB.Run" }, 0, 0, ExtraNamed = "X")]
                    public void ThreeArgWithNamedArg() { }

                    [Il2CppInterop.Common.Attributes.InlinedIntoAttribute(new[] { "EFT.CallerC.Run" }, 0, 0, "EFT.RealForward.Go")]
                    public void FourArgWithForwardsTo() { }
                }
            }
            """;

        var dllBytes = SyntheticAssemblyCompiler.CompileToBytes("InlineBlobTest", source);
        using var idx = InteropAssemblyIndex.LoadFromBytes("InlineBlobTest.dll", dllBytes);
        var target = idx.FindType("EFT.InlineTarget");
        Assert.NotNull(target);

        var threeArgZero = Assert.Single(target!.FindMethods("ThreeArgZeroNamed"));
        Assert.NotNull(threeArgZero.InlinedInto);
        Assert.Null(threeArgZero.InlinedInto!.ForwardsTo);

        var threeArgNamed = Assert.Single(target.FindMethods("ThreeArgWithNamedArg"));
        Assert.NotNull(threeArgNamed.InlinedInto);
        Assert.Null(threeArgNamed.InlinedInto!.ForwardsTo);

        var fourArg = Assert.Single(target.FindMethods("FourArgWithForwardsTo"));
        Assert.NotNull(fourArg.InlinedInto);
        Assert.Equal("EFT.RealForward.Go", fourArg.InlinedInto!.ForwardsTo);
    }

    [Fact]
    public void InteropAssemblyIndex_TypeWithPdmMethods_PreservesDeclaringTypeReferenceAndFlag()
    {
        const string source = """
            namespace EFT
            {
                public class PdmHost
                {
                    public void _Update_g__Tick_1_0_PDM_0() { }
                    public void Normal() { }
                }
            }
            """;

        var dllBytes = SyntheticAssemblyCompiler.CompileToBytes("PdmRefTest", source);
        using var idx = InteropAssemblyIndex.LoadFromBytes("PdmRefTest.dll", dllBytes);
        var host = idx.FindType("EFT.PdmHost");
        Assert.NotNull(host);
        Assert.True(host!.HasPdmMethods);

        var normal = Assert.Single(host.FindMethods("Normal"));
        Assert.Same(host, normal.DeclaringType);
        Assert.True(normal.DeclaringType.HasPdmMethods);
    }

    [Fact]
    public void InteropUniverse_Il2CppSystemBlittableStructAndEnum_ClassifiedAsClrValueTypes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_blittable_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var rtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), rtBytes);

            var mscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem
                {
                    public class Object : Il2CppObjectBase { public Object(IntPtr ptr) : base(ptr) { } }
                    public class ValueType : Object { public ValueType(IntPtr ptr) : base(ptr) { } }
                    public struct Guid { public int A; }
                    public enum StringComparison { Ordinal = 4 }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2Cppmscorlib.dll"), mscorlibBytes);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            var guidType = universe.ResolveType("Il2Cppmscorlib", "Il2CppSystem.Guid", out _);
            var enumType = universe.ResolveType("Il2Cppmscorlib", "Il2CppSystem.StringComparison", out _);
            var objType = universe.ResolveType("Il2Cppmscorlib", "Il2CppSystem.Object", out _);
            Assert.NotNull(guidType);
            Assert.NotNull(enumType);
            Assert.NotNull(objType);

            Assert.False(universe.IsIl2CppObjectType(guidType!));
            Assert.False(universe.IsIl2CppObjectType(enumType!));
            Assert.True(universe.IsIl2CppObjectType(objType!));

            Assert.True(universe.IsClrValueType(new TypeSig(TypeSigKind.Named, "Il2Cppmscorlib", "Il2CppSystem.Guid", IsValueTypeHint: false)));
            Assert.True(universe.IsClrValueType(new TypeSig(TypeSigKind.Named, "Il2Cppmscorlib", "Il2CppSystem.StringComparison", IsValueTypeHint: false)));
            Assert.False(universe.IsClrValueType(new TypeSig(TypeSigKind.Named, "Il2Cppmscorlib", "Il2CppSystem.Object", IsValueTypeHint: false)));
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
    public void InteropUniverse_OpenDirectInteropDir_DetectsUpstreamBaselineDriftInParentBepInExCore()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_direct_interop_{Guid.NewGuid():N}");
        try
        {
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                coreDir,
                "Il2CppInterop.Runtime",
                """
                using System.Reflection;
                [assembly: AssemblyInformationalVersion("1.6.10+deadbeef")]
                namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { } }
                """);
            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                "namespace EFT { public class Stub { } }");

            using var universe = InteropUniverse.Open(interopDir, loadNativeMaps: false);
            Assert.NotNull(universe.UpstreamBaseline);
            Assert.True(universe.UpstreamBaseline!.HasDrift);
            Assert.Contains(
                universe.UpstreamBaseline.DriftedComponents,
                static c => c.PackageId == "Il2CppInterop.Runtime" && c.LocalVersion == "1.6.10");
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
    public void ProjectHealthAnalyzer_CsprojUnconditionalTfm_OverridesDirectoryBuildPropsNet10()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_tfm_override_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            var csprojPath = Path.Combine(tempRoot, "LegacyMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(csprojPath, out var discovered, out _, out _));
            var proj = Assert.Single(discovered);
            Assert.False(proj.IsNet10ClientProject);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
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
    public void ProjectHealthAnalyzer_IncludeAssetsAllowlist_HandlesAnalyzersBuildAndCompileOnly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_include_assets_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                    <add key="spt" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="spt">
                      <package pattern="SPTushonka.*" />
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(tempRoot, "AllowlistMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" IncludeAssets="analyzers;build" />
                    <PackageReference Include="ZLogger" Version="2.5.0" IncludeAssets="compile" />
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            var shadowDiags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow).ToArray();
            Assert.DoesNotContain(shadowDiags, static d => d.SourceMember == "Newtonsoft.Json");
            var zloggerDiag = Assert.Single(shadowDiags, static d => d.SourceMember == "ZLogger");
            Assert.Equal(DiagnosticSeverity.Warning, zloggerDiag.Severity);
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
    public void ProjectHealthAnalyzer_CpmConditionEvalAndTwoArgStringMethods_AndUncPathGuard()
    {
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\\attacker\share\evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath("//attacker/share/evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\\?\C:\Windows\System32"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\??\C:\evil.props"));
        Assert.False(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"..\shared\Build.props"));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_cpm_cond_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "Directory.Packages.props"),
                """
                <Project>
                  <ItemGroup Condition="$(TargetFramework.StartsWith(&quot;net10&quot;, StringComparison.OrdinalIgnoreCase))">
                    <PackageVersion Include="SPTushonka.Modules" Version="5.0.0" />
                  </ItemGroup>
                  <ItemGroup Condition="$(TargetFramework.StartsWith('net10', 99))">
                    <PackageVersion Include="IgnoredInvalidEnumArg" Version="1.0.0" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'netstandard2.1'">
                    <PackageVersion Include="SPTushonka.Modules" Version="4.1.7" />
                  </ItemGroup>
                </Project>
                """);

            var csprojPath = Path.Combine(tempRoot, "CpmMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="\\nonexistent-unc-host\share\evil.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Modules" />
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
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
    public void IlTargetResolver_ColonMethodWithIncompleteTypeArray_EmitsUnresolvedDynamicTarget()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_colon_dyn_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Foo
                    {
                        public void Bar(int x) { }
                        public void Bar(string s) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(string typeColonMethodname, Type[]? parameters = null, Type[]? generics = null) => null;
                    }
                }
                """);

            var sptRefBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection.Patching",
                """
                using System;
                using System.Reflection;
                namespace SPTushonka.Reflection.Patching
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPrefixAttribute : Attribute { }

                    public abstract class ModulePatch
                    {
                        protected abstract MethodBase? GetTargetMethod();
                    }
                }
                """);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "DynamicColonMod",
                """
                using System;
                using System.Reflection;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace DynamicColonMod
                {
                    public sealed class BadColonPatch : ModulePatch
                    {
                        private static readonly Type RuntimeType = Type.GetType(Environment.MachineName)!;
                        protected override MethodBase? GetTargetMethod() =>
                            AccessTools.Method("EFT.Foo:Bar", new[] { RuntimeType });

                        [PatchPrefix]
                        private static void PatchPrefix() { }
                    }
                }
                """,
                [harmonyBytes, sptRefBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], Path.Combine(tempRoot, "spt5"));
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.UnresolvedDynamicTarget);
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
    public void EcmaTypeSignature_ToDisplayString_PreservesMultiDimArrayRank()
    {
        var elem = new TypeSig(TypeSigKind.Primitive, "System.Runtime", "System.Int32", IsValueTypeHint: true);
        var arr2d = new TypeSig(TypeSigKind.Array, elem.AssemblyName, "System.Int32[,]", ElementType: elem);
        var arr3d = new TypeSig(TypeSigKind.Array, elem.AssemblyName, "System.Int32[,,]", ElementType: elem);
        var jaggedOf2d = new TypeSig(TypeSigKind.Array, elem.AssemblyName, "System.Int32[,][]", ElementType: arr2d);

        Assert.Equal("System.Int32[,]", arr2d.ToDisplayString());
        Assert.Equal("System.Int32[,,]", arr3d.ToDisplayString());
        Assert.Equal("System.Int32[,][]", jaggedOf2d.ToDisplayString());
    }

    [Fact]
    public void CliRunner_ExplainAndMapSymbols_WriteOutputFileSuccessfully()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_cli_out_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var explainOut = Path.Combine(tempRoot, "explain.txt");

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exitCode = CliRunner.Run(
                    ["explain", "SPTIL001", "-o", explainOut],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);

                Assert.Equal(0, exitCode);
                Assert.Equal(string.Empty, stderr.ToString());
                Assert.True(File.Exists(explainOut));
                var bytes = File.ReadAllBytes(explainOut);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                Assert.Contains("SPTIL001", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
            }

            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var managed4 = Path.Combine(spt4Dir, "EscapeFromTarkov_Data", "Managed");
            var interop5 = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(managed4);
            Directory.CreateDirectory(interop5);

            SyntheticAssemblyCompiler.WriteAssembly(
                managed4,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class LocalGame
                    {
                        public void AnchorA() { }
                        public static void smethod_8(int x) { }
                        public void AnchorB() { }
                    }
                }
                """);
            SyntheticAssemblyCompiler.WriteAssembly(
                interop5,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class LocalGame
                    {
                        public void AnchorA() { }
                        public static void ModifyBossWaveSettings(int x) { }
                        public void AnchorB() { }
                    }
                }
                """);

            var mapOut = Path.Combine(tempRoot, "symbols.json");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exitCode = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", spt4Dir, "--spt-dir", spt5Dir, "--format", "json", "-o", mapOut],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);

                Assert.Equal(0, exitCode);
                Assert.Equal(string.Empty, stderr.ToString());
                Assert.True(File.Exists(mapOut));
                var bytes = File.ReadAllBytes(mapOut);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                Assert.Contains("ModifyBossWaveSettings", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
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
    public void ProjectHealthAnalyzer_DirectInteropDir_ResolvesExpectedPrePatchMajorMinorFromParent2()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_prepatch_interop_{Guid.NewGuid():N}");
        try
        {
            var sptRoot = Path.Combine(tempRoot, "spt51");
            var patchersDir = Path.Combine(sptRoot, "BepInEx", "patchers");
            var interopDir = Path.Combine(sptRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(patchersDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                patchersDir,
                "sptushonka-prepatch",
                """
                using System.Reflection;
                [assembly: AssemblyVersion("5.1.0.0")]
                namespace SptPrePatch { public static class Stub { } }
                """);
            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                "namespace EFT { public class Stub { } }");

            var csprojPath = Path.Combine(modDir, "Mod50.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0" />
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath, spt5Dir: interopDir);
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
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
    public void CompiledIlTrapAnalyzer_Sptil028_MakeGenericTypeArgs_StructArraySuggestion_AndTernaryBranchStack()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_enginea_028_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            var rtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), rtBytes);

            var mscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem
                {
                    public class Object : Il2CppObjectBase { public Object(IntPtr ptr) : base(ptr) { } }
                }
                namespace Il2CppSystem.Collections.Generic
                {
                    public class List<T> : Il2CppSystem.Object { public List(IntPtr ptr) : base(ptr) { } }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2Cppmscorlib.dll"), mscorlibBytes);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                namespace UnityEngine
                {
                    public struct Vector3 { public float x, y, z; }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), unityBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class TargetType : Il2CppSystem.Object
                    {
                        public TargetType(IntPtr ptr) : base(ptr) { }
                        public void TakeVectors() { }
                        public void TakeList() { }
                    }
                }
                """,
                [rtBytes, mscorlibBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "EngineA028Mod",
                """
                using System;
                using EFT;
                using UnityEngine;

                namespace EngineA028Mod
                {
                    public static class Traps
                    {
                        public static readonly Type RtMarker = typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase);

                        public static void Run(bool flag)
                        {
                            _ = typeof(TargetType).GetMethod(flag ? "TakeVectors" : "TakeVectors", new[] { typeof(Vector3[]) });
                            _ = typeof(TargetType).GetMethod("TakeList", new[] { typeof(Il2CppSystem.Collections.Generic.List<>).MakeGenericType(typeof(object)) });
                        }
                    }
                }
                """,
                [rtBytes, mscorlibBytes, unityBytes, acsBytes]);

            using var universe = InteropUniverse.Open(Path.Combine(tempRoot, "spt5"), loadNativeMaps: false);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe);
            var sptil028 = diags.Where(static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature).ToArray();

            Assert.Contains(sptil028, static d => d.Message.Contains("Il2CppStructArray<UnityEngine.Vector3>", StringComparison.Ordinal));
            Assert.Contains(sptil028, static d => d.Message.Contains("System.Object", StringComparison.Ordinal) && d.TargetMember == "TakeList");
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
    public void CompiledIlTrapAnalyzer_Sptil028_PositiveOverloadPriority_GatesPerResolvedBaseType()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_028_pos_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "spt5", "BepInEx", "plugins");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(modDir);

            var rtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), rtBytes);

            var mscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem
                {
                    public class Object : Il2CppObjectBase { public Object(IntPtr ptr) : base(ptr) { } }
                    public class Action : Object { public Action(IntPtr ptr) : base(ptr) { } }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2Cppmscorlib.dll"), mscorlibBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using System.Runtime.CompilerServices;
                namespace EFT
                {
                    public class CompositeDisposable : Il2CppSystem.Object
                    {
                        public CompositeDisposable(IntPtr ptr) : base(ptr) { }
                        public void AddDisposable(Il2CppSystem.Action destroy) { }
                        [OverloadResolutionPriority(1)]
                        public void AddDisposable(Action destroy) { }
                    }
                }
                """,
                [rtBytes, mscorlibBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var pluginBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "ModDerivedLib",
                """
                using System;
                using System.Runtime.CompilerServices;
                using EFT;
                namespace ModDerivedLib
                {
                    public sealed class ModDerivedDisposable : CompositeDisposable
                    {
                        public ModDerivedDisposable(IntPtr ptr) : base(ptr) { }
                        [OverloadResolutionPriority(1)]
                        public void ModManagedAction(Action callback) => callback();
                    }
                }
                """,
                [rtBytes, mscorlibBytes, acsBytes]);
            File.WriteAllBytes(Path.Combine(pluginsDir, "ModDerivedLib.dll"), pluginBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "EngineA028PosMod",
                """
                using System;
                using EFT;
                using ModDerivedLib;

                namespace EngineA028PosMod
                {
                    public static class Traps
                    {
                        public static readonly Type RtMarker = typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase);

                        public static void Run()
                        {
                            // 1. Direct generated wrapper +1 synthetic overload -> MUST flag SPTIL028
                            _ = typeof(CompositeDisposable).GetMethod("AddDisposable", new[] { typeof(Action) });

                            // 2. Inherited generated wrapper +1 overload via mod subclass -> MUST flag SPTIL028
                            _ = typeof(ModDerivedDisposable).GetMethod("AddDisposable", new[] { typeof(Action) });

                            // 3. Mod-authored +1 managed method on subclass -> MUST NOT flag SPTIL028
                            _ = typeof(ModDerivedDisposable).GetMethod("ModManagedAction", new[] { typeof(Action) });
                        }
                    }
                }
                """,
                [rtBytes, mscorlibBytes, acsBytes, pluginBytes]);

            using var universe = InteropUniverse.Open(Path.Combine(tempRoot, "spt5"), loadNativeMaps: false);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe);
            var sptil028 = diags.Where(static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature).ToArray();

            Assert.Equal(2, sptil028.Length);
            Assert.All(sptil028, static d => Assert.Equal("AddDisposable", d.TargetMember));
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
