using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class BlindReviewRegressionCoreTests
{
    [Fact]
    public void ProjectHealthAnalyzer_IsUnsafeUncOrDevicePath_RejectsMixedSlashUncAndNtDevicePaths()
    {
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"/\attacker/share/evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\/attacker\share\evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"/\.\CON"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\/?\C:\Windows\System32"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"/??/C:/evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"\??/C:/evil.props"));
        Assert.True(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"/??\C:\evil.props"));

        Assert.False(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"..\shared\Build.props"));
        Assert.False(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"/usr/local/share/build.props"));
        Assert.False(ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(@"C:\dev\mod\Build.props"));
    }

    [Fact]
    public void ProjectHealthAnalyzer_MsBuildCondition_EvaluatesBacktickQuotedStringLiterals()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_backtick_cond_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var csprojPath = Path.Combine(tempRoot, "BacktickMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework.StartsWith(`net10`))' == 'true'">
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework.Contains(`net10`, `OrdinalIgnoreCase`))' == 'true'">
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(csprojPath, out var projects, out _, out _));
            var proj = Assert.Single(projects);
            Assert.True(proj.IsNet10ClientProject);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.InteropAssemblyShadow && d.SourceMember == "Newtonsoft.Json");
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
    public void ProjectHealthAnalyzer_CpmConditionalProperties_InactiveLegacyBlockDoesNotOverwriteActiveNet10Version()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cpm_cond_props_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "Directory.Packages.props"),
                """
                <Project>
                  <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <SptModulesVer>5.0.0</SptModulesVer>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(TargetFramework)' == 'netstandard2.1'">
                    <SptModulesVer>4.1.7</SptModulesVer>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="SPTushonka.Modules" Version="$(SptModulesVer)" />
                  </ItemGroup>
                </Project>
                """);

            var csprojPath = Path.Combine(tempRoot, "CpmPropsMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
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
    public void UnifiedEngineScanner_LocalVariableInitializerInGetTargetMethod_DedupesAndHonorsPragmaSuppression()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_local_var_attr_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            var binDir = Path.Combine(modDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(binDir);

            var bepinBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepinBytes);

            var il2cppCommonBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Common",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Common.dll"), il2cppCommonBytes);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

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
            File.WriteAllBytes(Path.Combine(coreDir, "SPTushonka.Reflection.Patching.dll"), sptRefBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class Player : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public Player(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;

                        [InlinedInto(new[] { "EFT.Player.Update" }, 1, 0, null)]
                        public void InlinedCheck() { }

                        public void TakeGuid(IntPtr g) { }
                    }
                }
                """,
                [il2cppCommonBytes, il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            const string modSource = """
                using System;
                using System.Reflection;
                using EFT;
                using SPTushonka.Reflection.Patching;

                namespace LocalAttrMod
                {
                    public sealed class ActiveInlinePatch : ModulePatch
                    {
                        private static readonly MethodInfo? CachedTarget =
                            typeof(Player).GetMethod(nameof(Player.TakeGuid), new[] { typeof(Guid) });

                        protected override MethodBase? GetTargetMethod()
                        {
                            var localTarget = typeof(Player).GetMethod(nameof(Player.TakeGuid), new[] { typeof(Guid) });
                            _ = localTarget;
                            _ = CachedTarget;
                            return typeof(Player).GetMethod(nameof(Player.InlinedCheck));
                        }

                        [PatchPrefix]
                        private static bool Prefix() => true;
                    }

                    public sealed class SuppressedInlinePatch : ModulePatch
                    {
                #pragma warning disable SPTIL008
                        protected override MethodBase? GetTargetMethod()
                        {
                            var target = typeof(Player).GetMethod(nameof(Player.InlinedCheck));
                            return target;
                        }
                #pragma warning restore SPTIL008

                        [PatchPrefix]
                        private static bool Prefix() => true;
                    }
                }
                """;

            File.WriteAllText(Path.Combine(modDir, "Patches.cs"), modSource);
            var csprojPath = Path.Combine(modDir, "LocalAttrMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0" />
                  </ItemGroup>
                </Project>
                """);

            SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "LocalAttrMod",
                modSource,
                [bepinBytes, il2cppCommonBytes, il2cppRtBytes, sptRefBytes, acsBytes]);

            var report = UnifiedEngineScanner.Scan(csprojPath, spt5Dir);
            var sptil008 = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget)
                .ToArray();

            var activeDiag = Assert.Single(sptil008);
            Assert.Equal("LocalAttrMod.ActiveInlinePatch", activeDiag.SourceType);
            Assert.Equal("GetTargetMethod", activeDiag.SourceMember);
            Assert.NotNull(activeDiag.FilePath);
            Assert.NotNull(activeDiag.Line);

            // Local variable initializer inside GetTargetMethod() must attribute to "GetTargetMethod" (not "localTarget"),
            // while field initializer CachedTarget must continue attributing to "CachedTarget".
            var sptil028 = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature)
                .ToArray();
            Assert.Equal(2, sptil028.Length);
            Assert.Contains(sptil028, static d => d.SourceMember == "GetTargetMethod");
            Assert.Contains(sptil028, static d => d.SourceMember == "CachedTarget");
            Assert.DoesNotContain(sptil028, static d => d.SourceMember == "localTarget");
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
    public void UnifiedEngineScanner_TryFindCompiledProjectDll_SkipsLockedDllCleanly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_locked_dll_{Guid.NewGuid():N}");
        try
        {
            var modDir = Path.Combine(tempRoot, "mod");
            var releaseDir = Path.Combine(modDir, "bin", "Release", "net10.0");
            var debugDir = Path.Combine(modDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(releaseDir);
            Directory.CreateDirectory(debugDir);

            const string modCode = "namespace LockedMod { public sealed class Dummy { } }";
            File.WriteAllText(Path.Combine(modDir, "Dummy.cs"), modCode);
            var csprojPath = Path.Combine(modDir, "LockedMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                  </ItemGroup>
                </Project>
                """);

            var releaseDll = SyntheticAssemblyCompiler.WriteAssembly(releaseDir, "LockedMod", modCode);
            var debugDll = SyntheticAssemblyCompiler.WriteAssembly(debugDir, "LockedMod", modCode);

            using (var exclusiveLock = new FileStream(releaseDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var report = UnifiedEngineScanner.Scan(csprojPath);
                Assert.Contains(report.ScannedAssemblies, p => string.Equals(p, debugDll, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            }

            File.Delete(debugDll);

            using (var exclusiveLock = new FileStream(releaseDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var report = UnifiedEngineScanner.Scan(csprojPath);
                Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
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
    public void CompiledIlTrapAnalyzer_Sptil028_GenericParameterStructuralMatching_FlagsWrongGenericArgsAndSubstitutesBaseTypeArgs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_enginea_028_genmatch_{Guid.NewGuid():N}");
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
                    public struct Guid { public int A; }
                }
                namespace Il2CppSystem.Collections.Generic
                {
                    public class List<T> : Il2CppSystem.Object { public List(IntPtr ptr) : base(ptr) { } }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2Cppmscorlib.dll"), mscorlibBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class GenericHost<T> : Il2CppSystem.Object
                    {
                        public GenericHost(IntPtr ptr) : base(ptr) { }
                        public void Accept(T item) { }
                    }

                    public class TargetSub : GenericHost<Il2CppSystem.Guid>
                    {
                        public TargetSub(IntPtr ptr) : base(ptr) { }
                        public void TakeList(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Guid> items) { }
                        public void RealClrSignature(System.Collections.Generic.List<int> realList, object realObj) { }
                    }
                }
                """,
                [rtBytes, mscorlibBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "EngineA028GenericMod",
                """
                using System;
                using EFT;

                namespace EngineA028GenericMod
                {
                    public static class Traps
                    {
                        public static readonly Type RtMarker = typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase);

                        public static void Run()
                        {
                            // Wrong CLR type arg inside Il2CppSystem.Collections.Generic.List<>: MUST warn!
                            _ = typeof(TargetSub).GetMethod("TakeList", new[] { typeof(Il2CppSystem.Collections.Generic.List<System.Guid>) });
                            // Exact matching IL2CPP generic arg: MUST NOT warn!
                            _ = typeof(TargetSub).GetMethod("TakeList", new[] { typeof(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Guid>) });

                            // Inherited GenericHost<Il2CppSystem.Guid>.Accept(T): wrong CLR System.Guid MUST warn!
                            _ = typeof(TargetSub).GetMethod("Accept", new[] { typeof(System.Guid) });
                            // Matching Il2CppSystem.Guid: MUST NOT warn!
                            _ = typeof(TargetSub).GetMethod("Accept", new[] { typeof(Il2CppSystem.Guid) });

                            // Genuine non-synthetic CLR signature on IL2CPP type: exact structural match MUST NOT warn!
                            _ = typeof(TargetSub).GetMethod("RealClrSignature", new[] { typeof(System.Collections.Generic.List<int>), typeof(object) });
                        }
                    }
                }
                """,
                [rtBytes, mscorlibBytes, acsBytes]);

            using var universe = InteropUniverse.Open(Path.Combine(tempRoot, "spt5"), loadNativeMaps: false);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe);
            var sptil028 = diags.Where(static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature).ToArray();

            Assert.Equal(2, sptil028.Length);
            Assert.Contains(sptil028, static d => d.TargetMember == "TakeList" && d.Message.Contains("System.Guid", StringComparison.Ordinal));
            Assert.Contains(sptil028, static d => d.TargetMember == "Accept" && d.Message.Contains("System.Guid", StringComparison.Ordinal));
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
    public void CompiledIlTrapAnalyzer_Sptil028_IndexedStelem_OverwritesSlotInPlaceWithoutStaleEntries()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_enginea_028_stelem_{Guid.NewGuid():N}");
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
                    public struct Guid { public int A; }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2Cppmscorlib.dll"), mscorlibBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class TargetType : Il2CppSystem.Object
                    {
                        public TargetType(IntPtr ptr) : base(ptr) { }
                        public void TakeGuid(Il2CppSystem.Guid g) { }
                        public void TakePair(int a, Il2CppSystem.Guid g) { }
                    }
                }
                """,
                [rtBytes, mscorlibBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "EngineA028StelemMod",
                """
                using System;
                using EFT;

                namespace EngineA028StelemMod
                {
                    public static class Traps
                    {
                        public static readonly Type RtMarker = typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase);

                        public static void OverwrittenSlotIsClean()
                        {
                            var arr = new Type[1];
                            arr[0] = typeof(System.Guid);
                            arr[0] = typeof(Il2CppSystem.Guid);
                            _ = typeof(TargetType).GetMethod("TakeGuid", arr);
                        }

                        public static void NonConstantIndexMarksIncomplete(int dynamicIdx)
                        {
                            var arr = new Type[1];
                            arr[0] = typeof(System.Guid);
                            arr[dynamicIdx] = typeof(Il2CppSystem.Guid);
                            _ = typeof(TargetType).GetMethod("TakeGuid", arr);
                        }

                        public static void OutOfOrderConstantIndicesStillFlag()
                        {
                            var arr = new Type[2];
                            arr[1] = typeof(System.Guid);
                            arr[0] = typeof(int);
                            _ = typeof(TargetType).GetMethod("TakePair", arr);
                        }
                    }
                }
                """,
                [rtBytes, mscorlibBytes, acsBytes]);

            using var universe = InteropUniverse.Open(Path.Combine(tempRoot, "spt5"), loadNativeMaps: false);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe);
            var sptil028 = diags.Where(static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature).ToArray();

            var onlyHit = Assert.Single(sptil028);
            Assert.Equal("OutOfOrderConstantIndicesStillFlag", onlyHit.SourceMember);
            Assert.Equal("TakePair", onlyHit.TargetMember);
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
    public void CompiledIlTrapAnalyzer_Sptil024_TernaryStackAlignmentAndIndexedStelem()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_enginea_024_ternary_{Guid.NewGuid():N}");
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
                    public interface IIl2CppObjectBase { IntPtr Pointer { get; } }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr ptr) { }
                        public IntPtr Pointer => IntPtr.Zero;
                    }
                }
                namespace Il2CppInterop.Runtime.Injection
                {
                    public sealed class Il2CppInterfaceCollection
                    {
                        public Il2CppInterfaceCollection(Type[] interfaces) { }
                        public static implicit operator Il2CppInterfaceCollection(Type[] interfaces) => new(interfaces);
                    }

                    public sealed class RegisterTypeOptions
                    {
                        public bool LogSuccess { get; set; }
                        public Il2CppInterfaceCollection? Interfaces { get; set; }
                    }

                    public static class ClassInjector
                    {
                        public static void RegisterTypeInIl2Cpp<T>(RegisterTypeOptions options) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), rtBytes);

            var uiBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.UI",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine
                {
                    public class MonoBehaviour : Il2CppObjectBase
                    {
                        public MonoBehaviour(IntPtr ptr) : base(ptr) { }
                    }
                }
                namespace UnityEngine.EventSystems
                {
                    public interface IEventSystemHandler : IIl2CppObjectBase { }
                    public interface IPointerClickHandler : IEventSystemHandler { }
                    public class BaseWithHandler : UnityEngine.MonoBehaviour, IEventSystemHandler
                    {
                        public BaseWithHandler(IntPtr ptr) : base(ptr) { }
                    }
                }
                """,
                [rtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.UI.dll"), uiBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "EngineA024Mod",
                """
                using System;
                using Il2CppInterop.Runtime.Injection;
                using UnityEngine;
                using UnityEngine.EventSystems;

                namespace EngineA024Mod
                {
                    public sealed class SubInheritingHandler : BaseWithHandler
                    {
                        public SubInheritingHandler(IntPtr ptr) : base(ptr) { }
                    }

                    public sealed class SubMissingHandler : MonoBehaviour
                    {
                        public SubMissingHandler(IntPtr ptr) : base(ptr) { }
                    }

                    public static class Registration
                    {
                        public static void RegisterWithTernary(bool verbose)
                        {
                            // BaseWithHandler already implements IEventSystemHandler; ternary before Interfaces must not break stack alignment!
                            ClassInjector.RegisterTypeInIl2Cpp<SubInheritingHandler>(new RegisterTypeOptions
                            {
                                LogSuccess = verbose ? true : false,
                                Interfaces = new[] { typeof(IPointerClickHandler) },
                            });
                        }

                        public static void RegisterWithOverwrittenTypeArraySlot()
                        {
                            // Slot 0 is overwritten so IEventSystemHandler is NO LONGER present; MUST emit SPTIL024!
                            var ifaces = new Type[1];
                            ifaces[0] = typeof(IEventSystemHandler);
                            ifaces[0] = typeof(IPointerClickHandler);
                            ClassInjector.RegisterTypeInIl2Cpp<SubMissingHandler>(new RegisterTypeOptions
                            {
                                Interfaces = ifaces,
                            });
                        }
                    }
                }
                """,
                [rtBytes, uiBytes]);

            using var universe = InteropUniverse.Open(Path.Combine(tempRoot, "spt5"), loadNativeMaps: false);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe);
            var sptil024 = diags.Where(static d => d.RuleId == RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration).ToArray();

            var onlyHit = Assert.Single(sptil024);
            Assert.Equal("RegisterWithOverwrittenTypeArraySlot", onlyHit.SourceMember);
            Assert.Contains("IEventSystemHandler", onlyHit.Message, StringComparison.Ordinal);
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
