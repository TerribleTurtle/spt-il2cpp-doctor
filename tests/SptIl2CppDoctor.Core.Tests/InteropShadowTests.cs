using System.Collections.Immutable;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class InteropShadowTests
{
    private static ImmutableArray<byte> GetTestStrongNamePublicKey()
    {
        var key = typeof(Assert).Assembly.GetName().GetPublicKey();
        if (key is { Length: > 0 })
        {
            return ImmutableArray.Create(key);
        }

        var fallbackKey = typeof(Microsoft.CodeAnalysis.Compilation).Assembly.GetName().GetPublicKey();
        Assert.NotNull(fallbackKey);
        Assert.NotEmpty(fallbackKey!);
        return ImmutableArray.Create(fallbackKey!);
    }

    [Fact]
    public void InteropUniverse_PreservesInteropEntry_WhenPluginOrAdditionalDirectoryContainsSameNamedDll()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_interop_univ_shadow_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var pluginsDir = Path.Combine(spt5Root, "BepInEx", "plugins", "OffendingMod");
            var extraDir = Path.Combine(tempRoot, "extra_mod_bin");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(extraDir);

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

            var interopNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppNewtonsoft.Json
                {
                    public class JsonConvert : Il2CppObjectBase
                    {
                        public JsonConvert(IntPtr ptr) : base(ptr) { }
                    }
                }
                """,
                [il2cppRtBytes]);
            var interopNewtonsoftPath = Path.Combine(interopDir, "Newtonsoft.Json.dll");
            File.WriteAllBytes(interopNewtonsoftPath, interopNewtonsoftBytes);

            // Empty Unity/system stub in BepInEx/interop without Il2CppInterop.Runtime reference
            var emptyStubPath = SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "UnityEngine.EmptyStub",
                "namespace UnityEngine { public static class EmptyStub { } }");

            // Managed Newtonsoft.Json.dll in both BepInEx/plugins and additionalDirectories
            var managedNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                """
                namespace Newtonsoft.Json
                {
                    public static class JsonConvert { public static string SerializeObject(object? o) => ""; }
                }
                """);
            File.WriteAllBytes(Path.Combine(pluginsDir, "Newtonsoft.Json.dll"), managedNewtonsoftBytes);
            File.WriteAllBytes(Path.Combine(extraDir, "Newtonsoft.Json.dll"), managedNewtonsoftBytes);

            // Non-colliding plugin DLL must still resolve cleanly
            SyntheticAssemblyCompiler.WriteAssembly(
                pluginsDir,
                "OtherPlugin",
                "namespace OtherPlugin { public sealed class Helper { } }");

            using var universe = InteropUniverse.Open(spt5Root, [extraDir], loadNativeMaps: false);

            Assert.True(universe.Capabilities.InteropAssembliesLoaded);
            Assert.True(universe.HasInteropAssembly("Newtonsoft.Json"));
            Assert.True(universe.HasInteropAssembly("UnityEngine.EmptyStub"));
            Assert.False(universe.HasInteropAssembly("OtherPlugin"));

            Assert.True(universe.TryGetInteropAssemblyPath("Newtonsoft.Json", out var resolvedInteropPath));
            Assert.Equal(Path.GetFullPath(interopNewtonsoftPath), Path.GetFullPath(resolvedInteropPath));
            Assert.True(universe.TryGetInteropAssemblyPath("UnityEngine.EmptyStub", out var resolvedStubPath));
            Assert.Equal(Path.GetFullPath(emptyStubPath), Path.GetFullPath(resolvedStubPath));
            Assert.Contains("Newtonsoft.Json", universe.InteropAssemblyShortNames, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("UnityEngine.EmptyStub", universe.InteropAssemblyShortNames, StringComparer.OrdinalIgnoreCase);

            var il2cppType = universe.ResolveType("Newtonsoft.Json", "Il2CppNewtonsoft.Json.JsonConvert", out var defAsm);
            Assert.NotNull(il2cppType);
            Assert.Equal(Path.GetFullPath(interopNewtonsoftPath), Path.GetFullPath(defAsm!.FilePath));

            var pluginType = universe.ResolveType(null, "OtherPlugin.Helper", out var pluginAsm);
            Assert.NotNull(pluginType);
            Assert.Equal("OtherPlugin", pluginAsm!.ShortAssemblyName);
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
    public void UnifiedScan_DeployedFolder_FlagsManagedCollisionAsError_InteropCopyAsWarning_AndPassesRenamedAlcPayload()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_folder_shadow_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var deployedDir = Path.Combine(tempRoot, "deployed_plugins");
            var nestedSubDir = Path.Combine(deployedDir, "MyMod", "deps");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(nestedSubDir);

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

            var interopNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace Il2CppNewtonsoft.Json { public class JsonConvert : Il2CppObjectBase { public JsonConvert(IntPtr p) : base(p) { } } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Newtonsoft.Json.dll"), interopNewtonsoftBytes);

            var interopZLoggerBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "ZLogger",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace ZLogger { public class Logger : Il2CppObjectBase { public Logger(IntPtr p) : base(p) { } } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "ZLogger.dll"), interopZLoggerBytes);

            var interopUnityCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace UnityEngine { public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), interopUnityCoreBytes);

            // Empty non-IL2CPP stub in BepInEx/interop
            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "UnityEngine.EmptyStub",
                "namespace UnityEngine { public static class EmptyStub { } }");

            // Deployed folder contents:
            // 1. Clean plugin DLL at top level
            SyntheticAssemblyCompiler.WriteAssembly(
                deployedDir,
                "CleanPlugin",
                "namespace CleanPlugin { public sealed class Entry { } }");

            // 2. Native non-ECMA-335 companion DLL
            File.WriteAllBytes(Path.Combine(deployedDir, "OdtHangWatch.dll"), [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00]);

            // 3. Top-level managed collision -> Error
            var managedNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                "namespace Newtonsoft.Json { public static class JsonConvert { } }");
            var topManagedPath = Path.Combine(deployedDir, "Newtonsoft.Json.dll");
            File.WriteAllBytes(topManagedPath, managedNewtonsoftBytes);

            // 4. Nested subfolder managed collision -> Error
            var nestedManagedPath = SyntheticAssemblyCompiler.WriteAssembly(
                nestedSubDir,
                "ZLogger",
                "namespace ZLogger { public static class ManagedLogger { } }");

            // 5. Nested collision against non-IL2CPP empty interop stub -> Error
            var nestedStubCollisionPath = SyntheticAssemblyCompiler.WriteAssembly(
                nestedSubDir,
                "UnityEngine.EmptyStub",
                "namespace UnityEngine { public static class ManagedStub { } }");

            // 6. Redistributed IL2CPP interop copy -> Warning
            var copiedInteropPath = Path.Combine(deployedDir, "UnityEngine.CoreModule.dll");
            File.WriteAllBytes(copiedInteropPath, interopUnityCoreBytes);

            // 7. Renamed ALC payload (internal AssemblyDef.Name is still "Newtonsoft.Json", but filename does not collide) -> 0 findings!
            var renamedAlcPath = Path.Combine(nestedSubDir, "MyMod.Newtonsoft.alc.dll");
            File.WriteAllBytes(renamedAlcPath, managedNewtonsoftBytes);

            var report = UnifiedEngineScanner.Scan(deployedDir, spt5Dir: spt5Root);
            var shadowDiags = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow)
                .ToArray();

            Assert.Equal(4, shadowDiags.Length);
            Assert.All(shadowDiags, static d => Assert.Equal(DiagnosticCertainty.ConfirmedTrap, d.Certainty));

            Assert.Contains(shadowDiags, d =>
                d.Severity == DiagnosticSeverity.Error &&
                string.Equals(d.AssemblyPath, Path.GetFullPath(topManagedPath), StringComparison.OrdinalIgnoreCase));

            Assert.Contains(shadowDiags, d =>
                d.Severity == DiagnosticSeverity.Error &&
                string.Equals(d.AssemblyPath, Path.GetFullPath(nestedManagedPath), StringComparison.OrdinalIgnoreCase));

            Assert.Contains(shadowDiags, d =>
                d.Severity == DiagnosticSeverity.Error &&
                string.Equals(d.AssemblyPath, Path.GetFullPath(nestedStubCollisionPath), StringComparison.OrdinalIgnoreCase));

            Assert.Contains(shadowDiags, d =>
                d.Severity == DiagnosticSeverity.Warning &&
                string.Equals(d.AssemblyPath, Path.GetFullPath(copiedInteropPath), StringComparison.OrdinalIgnoreCase));

            Assert.DoesNotContain(shadowDiags, d =>
                string.Equals(d.AssemblyPath, Path.GetFullPath(renamedAlcPath), StringComparison.OrdinalIgnoreCase));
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
    public void UnifiedScan_ProjectBinSiblings_FlagsManagedCollisionAsError_AndSkipsInteropCopies()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_bin_shadow_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "BinShadowMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(binDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                "using System; namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } } }");
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var interopNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace Il2CppNewtonsoft.Json { public class JsonConvert : Il2CppObjectBase { public JsonConvert(IntPtr p) : base(p) { } } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Newtonsoft.Json.dll"), interopNewtonsoftBytes);

            var interopUnityCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace UnityEngine { public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), interopUnityCoreBytes);

            // Built mod DLL + 2 siblings in bin/:
            // - managed Newtonsoft.Json.dll -> Error
            // - IL2CPP interop copy UnityEngine.CoreModule.dll (uifixes-50 Private=true pattern) -> skipped!
            SyntheticAssemblyCompiler.WriteAssembly(binDir, "BinShadowMod", "namespace BinShadowMod { public sealed class Mod { } }");
            var managedSiblingPath = SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "Newtonsoft.Json",
                "namespace Newtonsoft.Json { public static class JsonConvert { } }");
            var interopSiblingPath = Path.Combine(binDir, "UnityEngine.CoreModule.dll");
            File.WriteAllBytes(interopSiblingPath, interopUnityCoreBytes);

            File.WriteAllText(
                Path.Combine(repoDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                    <add key="spt" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="spt">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "BinShadowMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projDir, "Mod.cs"), "namespace BinShadowMod; public sealed class Mod { }");

            var report = UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var shadowDiags = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow)
                .ToArray();

            var only = Assert.Single(shadowDiags);
            Assert.Equal(DiagnosticSeverity.Error, only.Severity);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, only.Certainty);
            Assert.Equal(Path.GetFullPath(managedSiblingPath), Path.GetFullPath(only.AssemblyPath!));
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
    public void UnifiedScan_CompiledAssemblyRef_FlagsStrongNameMismatchOnIl2CppDll_AndSkipsLegacy41MonoDll()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_asmref_shadow_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var outDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(outDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                "using System; namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } } }");
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }");
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var bepMonoBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx",
                "namespace BepInEx { public abstract class BaseUnityPlugin { } }");

            // Unsigned BepInEx/interop/Newtonsoft.Json.dll (empty PublicKey)
            var unsignedInteropNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                "using System; using Il2CppInterop.Runtime.InteropTypes; namespace Il2CppNewtonsoft.Json { public class JsonConvert : Il2CppObjectBase { public JsonConvert(IntPtr p) : base(p) { } public static string SerializeObject(object? o) => \"\"; } }",
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Newtonsoft.Json.dll"), unsignedInteropNewtonsoftBytes);

            // Strong-named managed Newtonsoft.Json.dll (non-empty PublicKeyToken)
            var strongNamedNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                "namespace Newtonsoft.Json { public static class JsonConvert { public static string SerializeObject(object? o) => \"\"; } }",
                cryptoPublicKey: GetTestStrongNamePublicKey());

            // 1. IL2CPP mod referencing strong-named managed Newtonsoft.Json -> Error
            var badIl2CppModBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BadIl2CppMod",
                """
                using BepInEx.Unity.IL2CPP;
                using Newtonsoft.Json;
                namespace BadIl2CppMod
                {
                    public sealed class Plugin : BasePlugin
                    {
                        public override void Load() => _ = JsonConvert.SerializeObject(null);
                    }
                }
                """,
                [bepIl2CppBytes, strongNamedNewtonsoftBytes]);
            var badIl2CppModPath = Path.Combine(outDir, "BadIl2CppMod.dll");
            File.WriteAllBytes(badIl2CppModPath, badIl2CppModBytes);

            // 2. Clean IL2CPP mod referencing unsigned interop Newtonsoft.Json -> 0 INTEROP_ASSEMBLY_SHADOW
            var cleanIl2CppModBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "CleanIl2CppMod",
                """
                using BepInEx.Unity.IL2CPP;
                using Il2CppNewtonsoft.Json;
                namespace CleanIl2CppMod
                {
                    public sealed class Plugin : BasePlugin
                    {
                        public override void Load() => _ = JsonConvert.SerializeObject(null);
                    }
                }
                """,
                [bepIl2CppBytes, il2cppRtBytes, unsignedInteropNewtonsoftBytes]);
            var cleanIl2CppModPath = Path.Combine(outDir, "CleanIl2CppMod.dll");
            File.WriteAllBytes(cleanIl2CppModPath, cleanIl2CppModBytes);

            // 3. Legacy SPT 4.1 Mono mod referencing strong-named managed Newtonsoft.Json -> 0 INTEROP_ASSEMBLY_SHADOW
            var legacy41ModBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Legacy41Mod",
                """
                using BepInEx;
                using Newtonsoft.Json;
                namespace Legacy41Mod
                {
                    public sealed class Plugin : BaseUnityPlugin
                    {
                        public string Run() => JsonConvert.SerializeObject(null);
                    }
                }
                """,
                [bepMonoBytes, strongNamedNewtonsoftBytes]);
            var legacy41ModPath = Path.Combine(outDir, "Legacy41Mod.dll");
            File.WriteAllBytes(legacy41ModPath, legacy41ModBytes);

            var badReport = UnifiedEngineScanner.Scan(badIl2CppModPath, spt5Dir: spt5Root);
            var badShadow = Assert.Single(badReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
            Assert.Equal(DiagnosticSeverity.Error, badShadow.Severity);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, badShadow.Certainty);
            Assert.Contains("Newtonsoft.Json", badShadow.Message, StringComparison.Ordinal);
            Assert.Contains("PublicKeyToken", badShadow.Message, StringComparison.Ordinal);

            var cleanReport = UnifiedEngineScanner.Scan(cleanIl2CppModPath, spt5Dir: spt5Root);
            Assert.DoesNotContain(cleanReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            var legacyReport = UnifiedEngineScanner.Scan(legacy41ModPath, spt5Dir: spt5Root);
            Assert.DoesNotContain(legacyReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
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
    public void ProjectHealthAnalyzer_InteropShadow_CatchesPackagesAndOutputCopies_AndRespectsExemptions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_shadow_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);
            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "CustomGameLib", "namespace CustomGameLib { public class Thing { } }");

            static string WriteClientProject(string root, string name, string propsXml, string itemsXml, string? assetsJson = null)
            {
                var dir = Path.Combine(root, name);
                Directory.CreateDirectory(dir);
                File.WriteAllText(
                    Path.Combine(dir, "nuget.config"),
                    """
                    <configuration>
                      <packageSources>
                        <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                        <add key="spt" value="https://nuget.sp-tushonka.com/v3/index.json" />
                      </packageSources>
                      <packageSourceMapping>
                        <packageSource key="spt">
                          <package pattern="BepInEx.*" />
                          <package pattern="Il2CppInterop.*" />
                          <package pattern="UnityEngine.Modules.IL2CPP" />
                          <package pattern="EscapeFromTushonka.*" />
                          <package pattern="SPTushonka.*" />
                        </packageSource>
                        <packageSource key="nuget.org">
                          <package pattern="*" />
                        </packageSource>
                      </packageSourceMapping>
                    </configuration>
                    """);

                var csproj = Path.Combine(dir, $"{name}.csproj");
                File.WriteAllText(
                    csproj,
                    $"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>net10.0</TargetFramework>
                        {propsXml}
                      </PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                        <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                        <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                        {itemsXml}
                      </ItemGroup>
                    </Project>
                    """);
                if (assetsJson is not null)
                {
                    var objDir = Path.Combine(dir, "obj");
                    Directory.CreateDirectory(objDir);
                    File.WriteAllText(Path.Combine(objDir, "project.assets.json"), assetsJson);
                }

                return csproj;
            }

            // 1. Bare colliding PackageReferences (degraded mode without --spt-dir) -> Warning
            var bareCsproj = WriteClientProject(
                tempRoot,
                "BareCollidingRefs",
                propsXml: "",
                itemsXml: """
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" PrivateAssets="all" />
                    <PackageReference Include="ZLogger" Version="2.5.0" />
                    <PackageReference Include="Utf8StringInterpolation" Version="1.3.0" />
                    <PackageReference Include="WebSocketSharp-netstandard" Version="1.0.1" />
                    """);
            var bareReport = ProjectHealthAnalyzer.Analyze(bareCsproj, spt5Dir: null);
            var bareShadows = bareReport.Diagnostics.Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow).ToArray();
            Assert.Equal(4, bareShadows.Length);
            Assert.All(bareShadows, static d =>
            {
                Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
                Assert.Equal(DiagnosticCertainty.ConfirmedTrap, d.Certainty);
            });

            // 2. CopyLocalLockFileAssemblies=true + Costura.Fody (does NOT exempt!) -> Error
            var copyLocalCsproj = WriteClientProject(
                tempRoot,
                "CopyLocalCostura",
                propsXml: "<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>",
                itemsXml: """
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" PrivateAssets="all" />
                    <PackageReference Include="Costura.Fody" Version="6.0.0" PrivateAssets="all" />
                    """);
            var copyLocalReport = ProjectHealthAnalyzer.Analyze(copyLocalCsproj, spt5Dir: null);
            var copyLocalShadow = Assert.Single(copyLocalReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
            Assert.Equal(DiagnosticSeverity.Error, copyLocalShadow.Severity);

            // 3. ExcludeAssets="all" and ExcludeAssets="compile;runtime" -> exempt (0 findings)
            var excludedCsproj = WriteClientProject(
                tempRoot,
                "ExcludedAssets",
                propsXml: "<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>",
                itemsXml: """
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" ExcludeAssets="all" />
                    <PackageReference Include="ZLogger" Version="2.5.0" ExcludeAssets="compile;runtime" />
                    """);
            var excludedReport = ProjectHealthAnalyzer.Analyze(excludedCsproj, spt5Dir: null);
            Assert.DoesNotContain(excludedReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            // 4. ILRepack without explicit copy -> exempt (0 findings)
            var ilRepackCleanCsproj = WriteClientProject(
                tempRoot,
                "IlRepackClean",
                propsXml: "<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>",
                itemsXml: """
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                    <PackageReference Include="ILRepack.Lib.MSBuild.Task" Version="2.0.34" PrivateAssets="all" />
                    """);
            var ilRepackCleanReport = ProjectHealthAnalyzer.Analyze(ilRepackCleanCsproj, spt5Dir: null);
            Assert.DoesNotContain(ilRepackCleanReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            // 5. ILRepack WITH explicit <None>/<Content CopyToOutputDirectory> -> Error (NOT exempt!)
            //    while Link renamed away from .dll (MyMod.Newtonsoft.bin) passes with 0 FPs!
            var ilRepackCopyCsproj = WriteClientProject(
                tempRoot,
                "IlRepackWithCopy",
                propsXml: "",
                itemsXml: """
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                    <PackageReference Include="ILRepack.Lib.MSBuild.Task" Version="2.0.34" PrivateAssets="all" />
                    <None Include="libs\Newtonsoft.Json.dll" CopyToOutputDirectory="PreserveNewest" />
                    <None Include="libs\Newtonsoft.Json.dll" Link="MyMod.Newtonsoft.bin" CopyToOutputDirectory="PreserveNewest" />
                    <Content Include="deps\ZLogger.dll" CopyToOutputDirectory="Always" />
                    """);
            var ilRepackCopyReport = ProjectHealthAnalyzer.Analyze(ilRepackCopyCsproj, spt5Dir: null);
            var copyShadows = ilRepackCopyReport.Diagnostics.Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow).ToArray();
            Assert.Equal(2, copyShadows.Length);
            Assert.All(copyShadows, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

            // 6. --spt-dir + project.assets.json intersection catches non-allowlist interop collision
            var assetsCsproj = WriteClientProject(
                tempRoot,
                "AssetsInteropMatch",
                propsXml: "",
                itemsXml: """<PackageReference Include="SomeVendorPkg" Version="1.0.0" />""",
                assetsJson: """
                    {
                      "version": 3,
                      "targets": {
                        "net10.0": {
                          "SomeVendorPkg/1.0.0": {
                            "runtime": {
                              "lib/net8.0/CustomGameLib.dll": {}
                            }
                          }
                        }
                      }
                    }
                    """);
            var assetsReport = ProjectHealthAnalyzer.Analyze(assetsCsproj, spt5Dir: spt5Root);
            var assetsShadow = Assert.Single(assetsReport.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
            Assert.Equal(DiagnosticSeverity.Warning, assetsShadow.Severity);
            Assert.Contains("CustomGameLib", assetsShadow.Message, StringComparison.Ordinal);

            // 7. Server, test, standalone utility, and 4.1 Mono projects are skipped
            var serverDir = Path.Combine(tempRoot, "ServerMod");
            Directory.CreateDirectory(serverDir);
            var serverCsproj = Path.Combine(serverDir, "ServerMod.csproj");
            File.WriteAllText(
                serverCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Server.Core" Version="5.0.*" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(serverCsproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            var mono41Dir = Path.Combine(tempRoot, "Mono41Mod");
            Directory.CreateDirectory(mono41Dir);
            var mono41Csproj = Path.Combine(mono41Dir, "Mono41Mod.csproj");
            File.WriteAllText(
                mono41Csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(mono41Csproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            var testDir = Path.Combine(tempRoot, "MyMod.Tests");
            Directory.CreateDirectory(testDir);
            var testCsproj = Path.Combine(testDir, "MyMod.Tests.csproj");
            File.WriteAllText(
                testCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
                    <PackageReference Include="xunit" Version="2.9.3" />
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(testCsproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            var utilDir = Path.Combine(tempRoot, "StandaloneTool");
            Directory.CreateDirectory(utilDir);
            var utilCsproj = Path.Combine(utilDir, "StandaloneTool.csproj");
            File.WriteAllText(
                utilCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(utilCsproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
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
    public void UnifiedScan_DegradedModeWithLocalAssemblyCSharp_AndTopLevelNativeDllWithNestedManagedMods_StillCatchShadows()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_shadow_regressions_{Guid.NewGuid():N}");
        try
        {
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }");

            var deployedDir = Path.Combine(tempRoot, "deployed");
            var nestedModDir = Path.Combine(deployedDir, "NestedMod");
            Directory.CreateDirectory(nestedModDir);

            // Top-level native non-ECMA-335 DLL only (no top-level managed DLLs)
            File.WriteAllBytes(Path.Combine(deployedDir, "OdtHangWatch.dll"), [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00]);

            // Nested IL2CPP mod + Assembly-CSharp.dll + managed Newtonsoft.Json.dll in degraded mode (spt5Dir: null)
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "NestedMod",
                "using BepInEx.Unity.IL2CPP; namespace NestedMod { public sealed class Plugin : BasePlugin { public override void Load() { } } }",
                [bepIl2CppBytes]);
            File.WriteAllBytes(Path.Combine(nestedModDir, "NestedMod.dll"), modBytes);
            SyntheticAssemblyCompiler.WriteAssembly(nestedModDir, "Assembly-CSharp", "namespace EFT { public class Player { } }");
            var nestedShadowPath = SyntheticAssemblyCompiler.WriteAssembly(
                nestedModDir,
                "Newtonsoft.Json",
                "namespace Newtonsoft.Json { public static class JsonConvert { } }");

            var report = UnifiedEngineScanner.Scan(deployedDir, spt5Dir: null);
            var shadow = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
            Assert.Equal(DiagnosticSeverity.Error, shadow.Severity);
            Assert.Equal(Path.GetFullPath(nestedShadowPath), Path.GetFullPath(shadow.AssemblyPath!));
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
    public void ProjectHealth_DirectBepInExInteropReferenceWithoutPrivateFalse_FlagsInteropAssemblyShadow_WhilePrivateFalseAndItemDefinitionGroupPass()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_bl129_interop_private_{Guid.NewGuid():N}");
        try
        {
            var badDir = Path.Combine(tempRoot, "missing_private_false");
            var goodElemDir = Path.Combine(tempRoot, "private_false_element");
            var goodDefGroupDir = Path.Combine(tempRoot, "item_def_group");
            Directory.CreateDirectory(badDir);
            Directory.CreateDirectory(goodElemDir);
            Directory.CreateDirectory(goodDefGroupDir);

            // Case 1: Direct BepInEx/interop <Reference> with <HintPath> and direct path Include WITHOUT <Private>false</Private> -> Warning INTEROP_ASSEMBLY_SHADOW
            var badCsproj = Path.Combine(badDir, "MissingPrivate.csproj");
            File.WriteAllText(
                badCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                      <Private>false</Private>
                    </Reference>
                    <Reference Include="Assembly-CSharp">
                      <HintPath>$(Spt5Dir)\BepInEx\interop\Assembly-CSharp.dll</HintPath>
                    </Reference>
                    <Reference Include="$(Spt5Dir)\BepInEx\interop\UnityEngine.CoreModule.dll" />
                  </ItemGroup>
                </Project>
                """);

            var badReport = ProjectHealthAnalyzer.Analyze(badCsproj);
            var badShadows = badReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow)
                .ToArray();
            Assert.Equal(2, badShadows.Length);
            Assert.All(badShadows, static d =>
            {
                Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
                Assert.Equal(DiagnosticCertainty.ConfirmedTrap, d.Certainty);
                Assert.Contains("Private", d.RecommendedFix!, StringComparison.Ordinal);
            });
            Assert.Contains(badShadows, static d => d.SourceMember == "Assembly-CSharp");
            Assert.Contains(badShadows, static d => d.SourceMember == "UnityEngine.CoreModule");

            // Case 2: Explicit <Private>false</Private> and Private="false" attribute -> 0 INTEROP_ASSEMBLY_SHADOW
            var goodElemCsproj = Path.Combine(goodElemDir, "HasPrivateFalse.csproj");
            File.WriteAllText(
                goodElemCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                      <Private>false</Private>
                    </Reference>
                    <Reference Include="Assembly-CSharp">
                      <HintPath>$(Spt5Dir)\BepInEx\interop\Assembly-CSharp.dll</HintPath>
                      <Private>false</Private>
                    </Reference>
                    <Reference Include="$(Spt5Dir)\BepInEx\interop\UnityEngine.CoreModule.dll" Private="false" />
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(goodElemCsproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);

            // Case 3: <ItemDefinitionGroup><Reference><Private>false</Private></Reference></ItemDefinitionGroup> -> 0 INTEROP_ASSEMBLY_SHADOW
            var goodDefCsproj = Path.Combine(goodDefGroupDir, "ItemDefPrivateFalse.csproj");
            File.WriteAllText(
                goodDefCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemDefinitionGroup>
                    <Reference>
                      <Private>false</Private>
                    </Reference>
                  </ItemDefinitionGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                    </Reference>
                    <Reference Include="Assembly-CSharp">
                      <HintPath>$(Spt5Dir)\BepInEx\interop\Assembly-CSharp.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);
            Assert.DoesNotContain(ProjectHealthAnalyzer.Analyze(goodDefCsproj).Diagnostics, static d => d.RuleId == RuleIds.InteropAssemblyShadow);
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
    public void CheckProject_AuditsTransitiveProjectAssetsStems_WhileRespectingExcludeAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_shadow_transitive_{Guid.NewGuid():N}");
        try
        {
            var projDir = Path.Combine(tempRoot, "TransitiveMod");
            var objDir = Path.Combine(projDir, "obj");
            Directory.CreateDirectory(objDir);

            File.WriteAllText(
                Path.Combine(projDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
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

            var csprojPath = Path.Combine(projDir, "TransitiveMod.csproj");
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
                    <PackageReference Include="ThirdPartyHttpLib" Version="1.0.0" />
                    <PackageReference Include="ExcludedWrapper" Version="1.0.0" ExcludeAssets="all" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(objDir, "project.assets.json"),
                """
                {
                  "version": 3,
                  "targets": {
                    "net10.0": {
                      "ThirdPartyHttpLib/1.0.0": {
                        "type": "package",
                        "dependencies": {
                          "Newtonsoft.Json": "13.0.3"
                        },
                        "compile": { "lib/net10.0/ThirdPartyHttpLib.dll": {} },
                        "runtime": { "lib/net10.0/ThirdPartyHttpLib.dll": {} }
                      },
                      "Newtonsoft.Json/13.0.3": {
                        "type": "package",
                        "compile": { "lib/net6.0/Newtonsoft.Json.dll": {} },
                        "runtime": { "lib/net6.0/Newtonsoft.Json.dll": {} }
                      },
                      "ExcludedWrapper/1.0.0": {
                        "type": "package",
                        "dependencies": {
                          "ZLogger": "2.5.0"
                        },
                        "compile": { "lib/net10.0/ExcludedWrapper.dll": {} },
                        "runtime": { "lib/net10.0/ExcludedWrapper.dll": {} }
                      },
                      "ZLogger/2.5.0": {
                        "type": "package",
                        "compile": { "lib/net8.0/ZLogger.dll": {} },
                        "runtime": { "lib/net8.0/ZLogger.dll": {} }
                      },
                      "HelperProject/1.0.0": {
                        "type": "project",
                        "dependencies": {
                          "Utf8StringInterpolation": "1.3.2",
                          "BepInEx.Unity.IL2CPP": "6.0.0-be.103"
                        },
                        "compile": { "bin/placeholder/HelperProject.dll": {} },
                        "runtime": { "bin/placeholder/HelperProject.dll": {} }
                      },
                      "Utf8StringInterpolation/1.3.2": {
                        "type": "package",
                        "compile": { "lib/net8.0/Utf8StringInterpolation.dll": {} },
                        "runtime": { "lib/net8.0/Utf8StringInterpolation.dll": {} }
                      },
                      "BepInEx.Unity.IL2CPP/6.0.0-be.103": {
                        "type": "package",
                        "dependencies": {
                          "WebSocketSharp-netstandard": "1.0.1"
                        },
                        "compile": { "lib/net10.0/BepInEx.Unity.IL2CPP.dll": {} },
                        "runtime": { "lib/net10.0/BepInEx.Unity.IL2CPP.dll": {} }
                      },
                      "WebSocketSharp-netstandard/1.0.1": {
                        "type": "package",
                        "compile": { "lib/netstandard2.0/websocket-sharp.dll": {} },
                        "runtime": { "lib/netstandard2.0/websocket-sharp.dll": {} }
                      }
                    }
                  }
                }
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            var shadows = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.InteropAssemblyShadow)
                .ToArray();

            // 1. ThirdPartyHttpLib -> transitive Newtonsoft.Json flagged as Error (CopyLocalLockFileAssemblies=true)
            var newtonsoftHit = Assert.Single(shadows, static d => d.TargetAssembly == "Newtonsoft.Json");
            Assert.Equal(DiagnosticSeverity.Error, newtonsoftHit.Severity);
            Assert.Equal("ThirdPartyHttpLib", newtonsoftHit.SourceMember);
            Assert.Contains("Newtonsoft.Json", newtonsoftHit.Message, StringComparison.Ordinal);

            // 2. HelperProject (project dep) -> transitive Utf8StringInterpolation flagged
            var utf8Hit = Assert.Single(shadows, static d => d.TargetAssembly == "Utf8StringInterpolation");
            Assert.Equal(DiagnosticSeverity.Error, utf8Hit.Severity);

            // 3. ExcludedWrapper (ExcludeAssets="all") -> transitive ZLogger must NOT be flagged
            Assert.DoesNotContain(shadows, static d => d.TargetAssembly == "ZLogger");

            // 4. Transitive dependency pulled exclusively by exempted SPT platform package (BepInEx.Unity.IL2CPP) must NOT be flagged
            Assert.DoesNotContain(shadows, static d => d.TargetAssembly == "websocket-sharp");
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
