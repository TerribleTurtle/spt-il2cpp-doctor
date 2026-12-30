using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class ProjectHealthAnalyzerTests
{
    [Fact]
    public void Analyze_ValidSpt50Manifests_FikaStyleSlnxAndModulesStyleSln_ProduceZeroFalsePositives()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_clean_{Guid.NewGuid():N}");
        try
        {
            // 1. Fika-Plugin style: .slnx + imported Build.props (net10.0) + exact & wildcard packageSourceMapping
            var fikaRoot = Path.Combine(tempRoot, "fika_repo");
            var fikaProjDir = Path.Combine(fikaRoot, "Sample.Core");
            Directory.CreateDirectory(fikaProjDir);

            File.WriteAllText(
                Path.Combine(fikaRoot, "nuget.config"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules" />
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

            File.WriteAllText(
                Path.Combine(fikaRoot, "Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(fikaRoot, "Sample.slnx"),
                """
                <Solution>
                  <Project Path="Sample.Core/Sample.Core.csproj" />
                </Solution>
                """);

            File.WriteAllText(
                Path.Combine(fikaProjDir, "Sample.Core.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\Build.props" />
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" IncludeAssets="compile" PrivateAssets="all" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" PrivateAssets="all" />
                    <PackageReference Include="SPTushonka.Modules" Version="[5.0.0-pre.1]" IncludeAssets="compile" PrivateAssets="all" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(fikaProjDir, "Plugin.cs"),
                """""
                using BepInEx;
                using BepInEx.Unity.IL2CPP;

                // Old 4.1 comment mentioning com.spt.core and SPT_Data/Server must NOT trigger false positives!
                /* Multi-line migration note:
                   com.spt.singleplayer -> com.sptushonka.singleplayer
                   SPT_Data -> SPT_Runtime */
                namespace Sample.Core;

                [BepInPlugin("com.sample.core", "Sample", "1.0.0")]
                [BepInDependency("com.sptushonka.core", ">=5.0.0")]
                public sealed class Plugin : BasePlugin
                {
                    public string QuoteChar => @"""";
                    public string QuotePrefix => @"""hello";
                    // Comment after @"""" mentioning com.spt.core and SPT_Data/Server must still be ignored!
                    public string RuntimeFolder => "SPT_Runtime/Server";
                }
                """"");

            var fikaReport = ProjectHealthAnalyzer.Analyze(Path.Combine(fikaRoot, "Sample.slnx"));
            Assert.Single(fikaReport.ScannedAssemblies);
            Assert.Empty(fikaReport.Diagnostics);

            // 2. SP-Tushonka/modules style: .sln + Directory.Build.props + Directory.Packages.props + SPTushonka.* / UnityEngine.* wildcards
            var modulesRoot = Path.Combine(tempRoot, "modules_repo");
            var modCommonDir = Path.Combine(modulesRoot, "SPTushonka.Common");
            Directory.CreateDirectory(modCommonDir);

            File.WriteAllText(
                Path.Combine(modulesRoot, "NuGet.Config"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                    <add key="tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="tushonka">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.*" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            File.WriteAllText(
                Path.Combine(modulesRoot, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(modulesRoot, "Directory.Packages.props"),
                """
                <Project>
                  <ItemGroup>
                    <PackageVersion Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                    <PackageVersion Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-48982.2" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(modulesRoot, "Modules.sln"),
                """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "SPTushonka.Common", "SPTushonka.Common\SPTushonka.Common.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                """);

            File.WriteAllText(
                Path.Combine(modCommonDir, "SPTushonka.Common.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" />
                  </ItemGroup>
                </Project>
                """);

            var modulesReport = ProjectHealthAnalyzer.Analyze(Path.Combine(modulesRoot, "Modules.sln"));
            Assert.Single(modulesReport.ScannedAssemblies);
            Assert.Empty(modulesReport.Diagnostics);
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
    public void Analyze_DetectsTfm_ServerTrap_LegacyRefs_PrePatchGate_Guids_AndDataPaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_traps_{Guid.NewGuid():N}");
        try
        {
            var projDir = Path.Combine(tempRoot, "Broken41Mod");
            Directory.CreateDirectory(projDir);

            var csprojPath = Path.Combine(projDir, "Broken41Mod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>netstandard2.1;net472</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.0-pre.1" />
                    <PackageReference Include="SPTushonka.Modules" Version="4.1.0" />
                    <PackageReference Include="SPT.Common" Version="4.1.0" />
                    <Reference Include="spt-reflection">
                      <HintPath>..\BepInEx\plugins\spt\spt-reflection.dll</HintPath>
                    </Reference>
                    <Reference Include="Assembly-CSharp">
                      <HintPath>..\EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "LegacyPlugin.cs"),
                """
                using System.IO;
                namespace Broken41Mod;

                [BepInDependency("com.spt.core", "4.1.0")]
                public sealed class LegacyPlugin
                {
                    public string LoadConfig(string root) => $"{Path.Combine(root, "SPT_Data")}/Server/database";
                }
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.TargetFrameworkMismatch &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap &&
                     d.Message.Contains("netstandard2.1", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.NuGetSourceMapping &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap);

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.ServerPackageTrap &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap &&
                     d.RecommendedFix!.Contains("SPTushonka.Modules", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.PrePatchVersionGate &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap &&
                     d.Message.Contains("4.1", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacyFramework &&
                     d.Certainty == DiagnosticCertainty.ApiDiffHandoff &&
                     d.Message.Contains("SPT.Common", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacyFramework &&
                     d.Certainty == DiagnosticCertainty.ApiDiffHandoff &&
                     d.Message.Contains("EscapeFromTarkov_Data", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacySptGuid &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap &&
                     d.Message.Contains("com.spt.core", StringComparison.Ordinal));

            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacySptDataPath &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap &&
                     d.RecommendedFix!.Contains("SPT_Runtime", StringComparison.Ordinal));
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
    public void Analyze_NuGetPackageSourceMappingWildcards_CatchesBepInExShadowingAndPartialWildcards()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_nuget_{Guid.NewGuid():N}");
        try
        {
            // Case A: BepInEx feed shadows SP-Tushonka because BOTH map BepInEx.* (tied specificity -> NuGet queries both!)
            var tiedDir = Path.Combine(tempRoot, "tied_shadow");
            Directory.CreateDirectory(tiedDir);
            WriteMinimal50Csproj(tiedDir);
            File.WriteAllText(
                Path.Combine(tiedDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="BepInEx" value="https://nuget.bepinex.dev/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.*" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                    </packageSource>
                    <packageSource key="BepInEx">
                      <package pattern="BepInEx.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var tiedReport = ProjectHealthAnalyzer.Analyze(Path.Combine(tiedDir, "Sample50Mod.csproj"));
            Assert.Contains(
                tiedReport.Diagnostics,
                d => d.RuleId == RuleIds.NuGetSourceMapping &&
                     d.Message.Contains("BepInEx.Unity.IL2CPP", StringComparison.Ordinal));

            // Case B: SP-Tushonka only maps "*" while BepInEx maps "BepInEx.*" (more specific non-SPT pattern wins!)
            var outrankedDir = Path.Combine(tempRoot, "outranked_wildcard");
            Directory.CreateDirectory(outrankedDir);
            WriteMinimal50Csproj(outrankedDir);
            File.WriteAllText(
                Path.Combine(outrankedDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="BepInEx" value="https://nuget.bepinex.dev/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="*" />
                    </packageSource>
                    <packageSource key="BepInEx">
                      <package pattern="BepInEx.*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var outrankedReport = ProjectHealthAnalyzer.Analyze(Path.Combine(outrankedDir, "Sample50Mod.csproj"));
            Assert.Contains(
                outrankedReport.Diagnostics,
                d => d.RuleId == RuleIds.NuGetSourceMapping &&
                     d.Message.Contains("BepInEx.Unity.IL2CPP", StringComparison.Ordinal));

            // Case C: Missing Il2CppInterop.* and UnityEngine.Modules.IL2CPP (falls back to NuGet "*")
            var incompleteDir = Path.Combine(tempRoot, "incomplete_mapping");
            Directory.CreateDirectory(incompleteDir);
            WriteMinimal50Csproj(incompleteDir);
            File.WriteAllText(
                Path.Combine(incompleteDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.*" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="BepInEx.Unity.IL2CPP" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var incompleteReport = ProjectHealthAnalyzer.Analyze(Path.Combine(incompleteDir, "Sample50Mod.csproj"));
            Assert.Contains(
                incompleteReport.Diagnostics,
                d => d.RuleId == RuleIds.NuGetSourceMapping &&
                     d.Message.Contains("Il2CppInterop", StringComparison.Ordinal) &&
                     d.Message.Contains("UnityEngine.Modules.IL2CPP", StringComparison.Ordinal));

            // Case D: Multi-project solution sharing exact SPTushonka.Modules mapping where Project 2 adds unmapped EscapeFromTushonka.Extra
            var multiSlnDir = Path.Combine(tempRoot, "multi_sln");
            var p1Dir = Path.Combine(multiSlnDir, "ProjA");
            var p2Dir = Path.Combine(multiSlnDir, "ProjB");
            Directory.CreateDirectory(p1Dir);
            Directory.CreateDirectory(p2Dir);
            File.WriteAllText(
                Path.Combine(multiSlnDir, "nuget.config"),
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
            File.WriteAllText(
                Path.Combine(multiSlnDir, "Multi.slnx"),
                """
                <Solution>
                  <Project Path="ProjA/ProjA.csproj" />
                  <Project Path="ProjB/ProjB.csproj" />
                </Solution>
                """);
            WriteMinimal50Csproj(p1Dir);
            File.Move(Path.Combine(p1Dir, "Sample50Mod.csproj"), Path.Combine(p1Dir, "ProjA.csproj"));
            File.WriteAllText(
                Path.Combine(p2Dir, "ProjB.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="EscapeFromTushonka.ExtraTools" Version="1.3.5.1" />
                  </ItemGroup>
                </Project>
                """);

            var multiReport = ProjectHealthAnalyzer.Analyze(Path.Combine(multiSlnDir, "Multi.slnx"));
            Assert.Contains(
                multiReport.Diagnostics,
                d => d.RuleId == RuleIds.NuGetSourceMapping &&
                     d.Message.Contains("EscapeFromTushonka.ExtraTools", StringComparison.Ordinal));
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
    public void Analyze_DirectoryDiscovery_UnionsRootSlnWithUnlistedSpt5Csproj_AutoPrefersNet10ClientOver41_AndSkipsTests()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_dual_{Guid.NewGuid():N}");
        try
        {
            // 1. Dual-version repo (BigBrain / SAIN layout):
            //    - Root .sln only lists legacy 4.1 project + shared netstandard2.1 lib + test project
            //    - Unlisted SPT5/Mod.SPT5.csproj targets net10.0 with @(LoaderAssembly) + <Compile Include="../Mod/**/*.cs" />
            //    - Nested SPT5/Tests/VersionContract.csproj lives inside a Tests subfolder under SPT5/
            var dualRepo = Path.Combine(tempRoot, "dual_repo");
            var legacyModDir = Path.Combine(dualRepo, "Mod");
            var sharedLibDir = Path.Combine(dualRepo, "Mod.Shared");
            var rootTestsDir = Path.Combine(dualRepo, "Mod.Tests");
            var spt5Dir = Path.Combine(dualRepo, "SPT5");
            var spt5NestedTestsDir = Path.Combine(spt5Dir, "Tests");
            Directory.CreateDirectory(legacyModDir);
            Directory.CreateDirectory(sharedLibDir);
            Directory.CreateDirectory(rootTestsDir);
            Directory.CreateDirectory(spt5NestedTestsDir);

            File.WriteAllText(
                Path.Combine(dualRepo, "Mod.sln"),
                """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Mod", "Mod\Mod.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Mod.Shared", "Mod.Shared\Mod.Shared.csproj", "{22222222-2222-2222-2222-222222222222}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Mod.Tests", "Mod.Tests\Mod.Tests.csproj", "{33333333-3333-3333-3333-333333333333}"
                EndProject
                """);

            File.WriteAllText(
                Path.Combine(legacyModDir, "Mod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Core" Version="5.*" />
                    <Reference Include="spt-reflection" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(legacyModDir, "Plugin.cs"),
                """
                namespace Mod;
                public sealed class Plugin
                {
                    public string Path => "SPT_Runtime/Mod";
                }
                """);

            File.WriteAllText(
                Path.Combine(sharedLibDir, "Mod.Shared.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(rootTestsDir, "Mod.Tests.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.8.0" />
                    <PackageReference Include="xunit" Version="2.9.0" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(spt5Dir, "Mod.SPT5.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>Mod</AssemblyName>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="../Mod/**/*.cs" />
                    <LoaderAssembly Include="BepInEx.Core;BepInEx.Unity.IL2CPP;Il2CppInterop.Runtime" />
                    <SptAssembly Include="SPTushonka.Common;SPTushonka.Reflection" />
                    <Reference Include="@(LoaderAssembly)">
                      <HintPath>$(Spt5GameDir)/BepInEx/core/%(Identity).dll</HintPath>
                    </Reference>
                    <Reference Include="@(SptAssembly)">
                      <HintPath>$(Spt5GameDir)/BepInEx/plugins/sptushonka/%(Identity).dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            // Nested test utility under SPT5/Tests/ with legacy literal that must NEVER bleed into Mod.SPT5
            File.WriteAllText(
                Path.Combine(spt5NestedTestsDir, "VersionContract.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(spt5NestedTestsDir, "Program.cs"),
                """
                public static class Program { public const string Legacy = "com.spt.core"; }
                """);

            var dualDirReport = ProjectHealthAnalyzer.Analyze(dualRepo);
            var scannedSingle = Assert.Single(dualDirReport.ScannedAssemblies);
            Assert.EndsWith("Mod.SPT5.csproj", scannedSingle, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(dualDirReport.Diagnostics);

            // Explicit .csproj target on the legacy 4.1 manifest must STILL analyze the 4.1 project directly
            var explicitLegacyReport = ProjectHealthAnalyzer.Analyze(Path.Combine(legacyModDir, "Mod.csproj"));
            Assert.Contains(explicitLegacyReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);

            // Explicit .sln target preserves the solution's non-test projects (while still skipping Mod.Tests)
            var explicitSlnReport = ProjectHealthAnalyzer.Analyze(Path.Combine(dualRepo, "Mod.sln"));
            Assert.Contains(explicitSlnReport.ScannedAssemblies, static p => p.EndsWith("Mod.csproj", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(explicitSlnReport.ScannedAssemblies, static p => p.EndsWith("Mod.Tests.csproj", StringComparison.OrdinalIgnoreCase));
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
    public void Analyze_DirectoryDiscovery_PreservesStandaloneNet60Il2CppPorts_Pure41Repos_AndExcludesChildCsprojFolders()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_preserve_{Guid.NewGuid():N}");
        try
        {
            // 1. Standalone net6.0 IL2CPP client port alongside a net10.0 dedicated server project (NorvinskMaps layout):
            //    Must NOT drop the net6.0 client project!
            var net6Repo = Path.Combine(tempRoot, "net6_port_repo");
            var serverDir = Path.Combine(net6Repo, "ModServer");
            Directory.CreateDirectory(serverDir);

            File.WriteAllText(
                Path.Combine(net6Repo, "Net6ClientMod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net6.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                    <Reference Include="Il2CppInterop.Runtime" />
                  </ItemGroup>
                </Project>
                """);
            // Child server project sits in a subfolder beneath root Net6ClientMod.csproj and contains legacy string in server code
            File.WriteAllText(
                Path.Combine(serverDir, "ModServer.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Server.Core" Version="5.0.0" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(serverDir, "ServerOnly.cs"),
                """
                namespace ModServer;
                public sealed class ServerOnly { public const string Old = "com.spt.server"; }
                """);

            var net6Report = ProjectHealthAnalyzer.Analyze(net6Repo);
            Assert.Contains(net6Report.ScannedAssemblies, static p => p.EndsWith("Net6ClientMod.csproj", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(
                net6Report.Diagnostics,
                static d => d.RuleId == RuleIds.TargetFrameworkMismatch &&
                            d.AssemblyName == "Net6ClientMod" &&
                            d.Message.Contains("net6.0", StringComparison.Ordinal));
            // Child ModServer.csproj folder must be excluded from parent Net6ClientMod's C# literal walk
            Assert.DoesNotContain(net6Report.Diagnostics, static d => d.RuleId == RuleIds.LegacySptGuid);

            // 2. Pure 4.1 repository (zero net10.0 client projects): must preserve 4.1 client manifest
            var pure41Repo = Path.Combine(tempRoot, "pure41_repo");
            Directory.CreateDirectory(pure41Repo);
            File.WriteAllText(
                Path.Combine(pure41Repo, "Pure41Mod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="spt-common" />
                  </ItemGroup>
                </Project>
                """);

            var pure41Report = ProjectHealthAnalyzer.Analyze(pure41Repo);
            Assert.Single(pure41Report.ScannedAssemblies);
            Assert.Contains(pure41Report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Contains(pure41Report.Diagnostics, static d => d.RuleId == RuleIds.LegacyFramework);

            // 3. Mod directory or explicit .csproj stored underneath an ancestor 'tests' folder (e.g. C:\Users\x\tests\SampleMod):
            //    Ancestor segments ABOVE the scanned directory/solution root must NEVER trigger IsTestOrBenchmarkProject,
            //    and explicit .csproj targets must NEVER be silently skipped even if named *.Tests.csproj.
            var underTestsModDir = Path.Combine(tempRoot, "tests", "fixtures", "UnzippedMod");
            Directory.CreateDirectory(underTestsModDir);
            File.WriteAllText(
                Path.Combine(underTestsModDir, "UnzippedMod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup><Reference Include="spt-common" /></ItemGroup>
                </Project>
                """);

            var underTestsDirReport = ProjectHealthAnalyzer.Analyze(underTestsModDir);
            Assert.Single(underTestsDirReport.ScannedAssemblies);
            Assert.Contains(underTestsDirReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);

            var explicitTestsNamedCsproj = Path.Combine(tempRoot, "tests", "ExplicitTarget.Tests.csproj");
            File.WriteAllText(
                explicitTestsNamedCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                </Project>
                """);

            var explicitCsprojReport = ProjectHealthAnalyzer.Analyze(explicitTestsNamedCsproj);
            Assert.Single(explicitCsprojReport.ScannedAssemblies);
            Assert.Contains(explicitCsprojReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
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
    public void Analyze_Populates1BasedXmlAndCSharpProvenance_RemovesLineLabelFromSourceMember_AndKeepsAssemblyPathNull()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_provenance_{Guid.NewGuid():N}");
        try
        {
            var projDir = Path.Combine(tempRoot, "Provenance41Mod");
            Directory.CreateDirectory(projDir);

            var nugetConfigPath = Path.Combine(tempRoot, "nuget.config");
            File.WriteAllText(
                nugetConfigPath,
                "<configuration>\n" +                                                             // 1
                "  <packageSources>\n" +                                                          // 2
                "    <add key=\"NuGet\" value=\"https://api.nuget.org/v3/index.json\" />\n" +     // 3
                "    <add key=\"SP-Tushonka\" value=\"https://nuget.sp-tushonka.com/v3/index.json\" />\n" + // 4
                "  </packageSources>\n" +                                                         // 5
                "  <packageSourceMapping>\n" +                                                    // 6
                "    <packageSource key=\"SP-Tushonka\">\n" +                                     // 7
                "      <package pattern=\"SPTushonka.*\" />\n" +                                  // 8
                "    </packageSource>\n" +                                                        // 9
                "    <packageSource key=\"NuGet\">\n" +                                           // 10
                "      <package pattern=\"*\" />\n" +                                             // 11
                "    </packageSource>\n" +                                                        // 12
                "  </packageSourceMapping>\n" +                                                   // 13
                "</configuration>\n");                                                            // 14

            var csprojPath = Path.Combine(projDir, "Provenance41Mod.csproj");
            File.WriteAllText(
                csprojPath,
                "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +                                         // 1
                "  <PropertyGroup>\n" +                                                           // 2
                "    <TargetFrameworks>netstandard2.1;net472</TargetFrameworks>\n" +              // 3
                "    <Description>\n" +                                                           // 4
                "      Multi-line XML note with com.spt.singleplayer inside\n" +                  // 5
                "    </Description>\n" +                                                          // 6
                "  </PropertyGroup>\n" +                                                          // 7
                "  <ItemGroup>\n" +                                                               // 8
                "    <PackageReference Include=\"SPTushonka.Reflection\" Version=\"5.0.0-pre.1\" />\n" + // 9
                "    <PackageReference Include=\"SPTushonka.Modules\" Version=\"4.1.0\" />\n" +   // 10
                "    <Reference Include=\"Assembly-CSharp\">\n" +                                 // 11
                "      <HintPath>..\\EscapeFromTarkov_Data\\Managed\\Assembly-CSharp.dll</HintPath>\n" + // 12
                "    </Reference>\n" +                                                            // 13
                "  </ItemGroup>\n" +                                                              // 14
                "</Project>\n");                                                                  // 15

            var csPath = Path.Combine(projDir, "LegacyLiterals.cs");
            File.WriteAllText(
                csPath,
                "namespace Provenance41Mod;\n" +                                                  // 1
                "\n" +                                                                            // 2
                "[BepInDependency(\"com.spt.core\", \"4.1.0\")]\n" +                              // 3
                "public sealed class LegacyLiterals\n" +                                          // 4
                "{\n" +                                                                           // 5
                "    public static readonly string MultiLinePaths = \"\"\"\n" +                   // 6
                "        header\n" +                                                              // 7
                "        SPT_Data/Server\n" +                                                     // 8
                "        middle\n" +                                                              // 9
                "        Aki_Data/Tables\n" +                                                     // 10
                "        \"\"\";\n" +                                                             // 11
                "}\n");                                                                           // 12

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);
            Assert.NotEmpty(report.Diagnostics);

            // Every ProjectHealthAnalyzer diagnostic points to a manifest/.cs FilePath and keeps AssemblyPath strictly null
            Assert.All(report.Diagnostics, static d =>
            {
                Assert.Null(d.AssemblyPath);
                Assert.False(string.IsNullOrWhiteSpace(d.FilePath));
                Assert.NotNull(d.Line);
                Assert.True(d.Line >= 1);
            });

            var tfmDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal(Path.GetFullPath(csprojPath), tfmDiag.FilePath);
            Assert.Equal(3, tfmDiag.Line);

            var serverPkgDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.ServerPackageTrap);
            Assert.Equal(Path.GetFullPath(csprojPath), serverPkgDiag.FilePath);
            Assert.Equal(9, serverPkgDiag.Line);

            var prePatchDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            Assert.Equal(Path.GetFullPath(csprojPath), prePatchDiag.FilePath);
            Assert.Equal(10, prePatchDiag.Line);

            var hintDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.LegacyFramework);
            Assert.Equal(Path.GetFullPath(csprojPath), hintDiag.FilePath);
            Assert.Equal(12, hintDiag.Line);

            var nugetDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);
            Assert.Equal(Path.GetFullPath(nugetConfigPath), nugetDiag.FilePath);
            Assert.Equal(6, nugetDiag.Line);

            var xmlGuidDiag = Assert.Single(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacySptGuid && d.FilePath == Path.GetFullPath(csprojPath));
            Assert.Equal(5, xmlGuidDiag.Line);
            Assert.Null(xmlGuidDiag.SourceMember);

            var csGuidDiag = Assert.Single(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacySptGuid && d.FilePath == Path.GetFullPath(csPath));
            Assert.Equal(3, csGuidDiag.Line);
            Assert.NotNull(csGuidDiag.Column);
            Assert.True(csGuidDiag.Column >= 1);
            Assert.Null(csGuidDiag.SourceMember);

            var dataPathDiags = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacySptDataPath)
                .OrderBy(static d => d.Line)
                .ToArray();
            Assert.Equal(2, dataPathDiags.Length);
            Assert.Equal(8, dataPathDiags[0].Line);
            Assert.Null(dataPathDiags[0].SourceMember);
            Assert.Equal(10, dataPathDiags[1].Line);
            Assert.Null(dataPathDiags[1].SourceMember);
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
    public void WorkspaceBoundaryAndAncestorWalk_ReachingFilesystemRoot_PreservesRootAndTerminatesWithoutLooping()
    {
        var root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        var probeDir = Path.Combine(root, $"spt_boundary_probe_{Guid.NewGuid():N}");

        var ancestorsToRoot = ProjectHealthAnalyzer
            .EnumerateAncestorsUpToBoundary(probeDir, root)
            .Take(16)
            .ToArray();
        Assert.Equal(2, ancestorsToRoot.Length);
        Assert.Equal(probeDir, ancestorsToRoot[0]);
        Assert.Equal(root, ancestorsToRoot[1]);

        var ancestorsToUnrelatedBoundary = ProjectHealthAnalyzer
            .EnumerateAncestorsUpToBoundary(probeDir, Environment.CurrentDirectory)
            .Take(16)
            .ToArray();
        Assert.Equal(2, ancestorsToUnrelatedBoundary.Length);
        Assert.Equal(root, ancestorsToUnrelatedBoundary[1]);

        var boundary = ProjectHealthAnalyzer.FindWorkspaceBoundary(probeDir);
        Assert.True(Path.IsPathFullyQualified(boundary), $"Expected fully-qualified boundary path, got '{boundary}'.");
        Assert.Equal(root, boundary);
    }

    [Fact]
    public void Analyze_PreprocessorDirectivesAndSptRuntimePathJoins_SkipsInactive41BlocksAndSptRuntimeData_WhileFiringActive41AndRootSptData()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_legacy_data_{Guid.NewGuid():N}");
        try
        {
            var portedDir = Path.Combine(tempRoot, "Ported50Mod");
            var unportedDir = Path.Combine(tempRoot, "Unported41Mod");
            Directory.CreateDirectory(portedDir);
            Directory.CreateDirectory(unportedDir);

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

            // 1. Ported net10.0 mod with DefineConstants SPT5_IL2CPP + conditional GoldMaster DefineConstants + SPT_Runtime/SPT_Data joins
            var portedCsproj = Path.Combine(portedDir, "Ported50Mod.csproj");
            File.WriteAllText(
                portedCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <DefineConstants>$(DefineConstants);SPT5_IL2CPP</DefineConstants>
                    <DefineConstants Condition="'$(Configuration)' == 'GoldMaster|AnyCPU'">TRACE;GOLDMASTER</DefineConstants>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            const string dualConditionalSource = """
                using System.IO;

                namespace DualPortSample;

                #if SPT5_IL2CPP
                [BepInDependency("com.sptushonka.core", ">=5.0.0")]
                #elif !DEBUG
                [BepInDependency("com.SPT.core", "4.1.0")]
                #endif
                public sealed class DualPlugin
                {
                #if !SPT5_IL2CPP
                    public const string LegacySinglePlayer = "com.aki.singleplayer";
                #else
                    public const string CurrentSinglePlayer = "com.sptushonka.singleplayer";
                #endif

                #if GOLDMASTER
                    public const string ConditionalInactive = "com.spt.goldmaster";
                #endif

                #if NET10_0_OR_GREATER
                    public const string TfmActive = "com.sptushonka.custom";
                #else
                    public const string TfmInactive = "com.spt.custom";
                #endif

                    public static string[] ResolveRuntimeDataPaths(string gameRoot) =>
                    [
                        Path.Combine(gameRoot, "SPT_Runtime", "SPT_Data", "database", "locations"),
                        Path.Join(gameRoot, "SPT_Runtime", "SPT_Data", "database", "templates", "quests.json"),
                        Path.Combine(Path.Combine(gameRoot, "SPT_Runtime"), "SPT_Data", "Server"),
                        Path.Combine(new[] { gameRoot, "SPT_Runtime", "SPT_Data", "locales" }),
                        $"{gameRoot}/SPT_Runtime/SPT_Data/database",
                        @"SPT_Runtime\SPT_Data\templates",
                    ];
                }
                """;
            File.WriteAllText(Path.Combine(portedDir, "DualPlugin.cs"), dualConditionalSource);

            var portedReport = ProjectHealthAnalyzer.Analyze(portedCsproj);
            Assert.Empty(portedReport.Diagnostics);

            // 2. Unported 4.1 project compiling the same conditional blocks WITHOUT SPT5_IL2CPP + mixed SPT_Runtime/SPT_Data vs root SPT_Data array
            var unportedCsproj = Path.Combine(unportedDir, "Unported41Mod.csproj");
            File.WriteAllText(
                unportedCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                    <DefineConstants>$(DefineConstants);RELEASE</DefineConstants>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(unportedDir, "DualPlugin41.cs"),
                dualConditionalSource + "\n" +
                """
                public static class FallbackLoader
                {
                    // Fallback array probing SPT_Runtime/SPT_Data first exempts the legacy SPT_Data fallback element;
                    // Aki_Data and standalone root SPT_Data still trigger LEGACY_SPT_DATA_PATH.
                    public static string[] CandidateQuestPaths(string gameRoot) =>
                    [
                        Path.Combine(gameRoot, "SPT_Runtime", "SPT_Data", "database", "templates", "quests.json"),
                        Path.Combine(gameRoot, "SPT_Data", "database", "templates", "quests.json"),
                        "SPT_Runtime/Aki_Data/Tables",
                    ];

                    public static string StandaloneLegacyPath(string gameRoot) =>
                        Path.Combine(gameRoot, "SPT_Data", "Server", "database");
                }
                """);

            var unportedReport = ProjectHealthAnalyzer.Analyze(unportedCsproj);
            var guidTargets = unportedReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacySptGuid)
                .Select(static d => d.TargetMember)
                .ToArray();
            Assert.Contains("com.SPT.core", guidTargets);
            Assert.Contains("com.aki.singleplayer", guidTargets);
            Assert.Contains("com.spt.custom", guidTargets);
            Assert.DoesNotContain("com.spt.goldmaster", guidTargets);

            var dataDiags = unportedReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacySptDataPath)
                .ToArray();
            Assert.Equal(2, dataDiags.Length);
            Assert.Single(dataDiags, static d => string.Equals(d.TargetMember, "SPT_Data", StringComparison.Ordinal));
            Assert.Single(dataDiags, static d => string.Equals(d.TargetMember, "Aki_Data", StringComparison.Ordinal));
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
    public void Analyze_StandaloneExeUtilityWithoutModRefs_SkippedInDirectoryAndSolutionDiscovery_WhileNet6Plugins_ModExe_AndExplicitCsprojStillFire()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_exe_skip_{Guid.NewGuid():N}");
        try
        {
            var repoDir = Path.Combine(tempRoot, "fika_headless_like");
            var clientDir = Path.Combine(repoDir, "Fika.Headless");
            var nukerDir = Path.Combine(repoDir, "Fika.Headless.AssetNuker");
            var winGuiDir = Path.Combine(repoDir, "Fika.Headless.GuiTool");
            Directory.CreateDirectory(clientDir);
            Directory.CreateDirectory(nukerDir);
            Directory.CreateDirectory(winGuiDir);

            File.WriteAllText(
                Path.Combine(repoDir, "nuget.config"),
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

            WriteMinimal50Csproj(clientDir);
            var clientCsproj = Path.Combine(clientDir, "Fika.Headless.csproj");
            File.Move(Path.Combine(clientDir, "Sample50Mod.csproj"), clientCsproj);

            var nukerCsproj = Path.Combine(nukerDir, "Fika.Headless.AssetNuker.csproj");
            File.WriteAllText(
                nukerCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="AssetsTools.NET" Version="3.0.0" />
                    <PackageReference Include="AssetsTools.NET.Texture" Version="1.0.0" />
                    <PackageReference Include="SixLabors.ImageSharp" Version="3.1.11" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(nukerDir, "Program.cs"),
                """
                public static class Program { public const string Unrelated = "SPT_Data"; }
                """);

            var winGuiCsproj = Path.Combine(winGuiDir, "Fika.Headless.GuiTool.csproj");
            File.WriteAllText(
                winGuiCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>WinExe</OutputType>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            var slnxPath = Path.Combine(repoDir, "Fika.Headless.slnx");
            File.WriteAllText(
                slnxPath,
                """
                <Solution>
                  <Project Path="Fika.Headless/Fika.Headless.csproj" />
                  <Project Path="Fika.Headless.AssetNuker/Fika.Headless.AssetNuker.csproj" />
                  <Project Path="Fika.Headless.GuiTool/Fika.Headless.GuiTool.csproj" />
                </Solution>
                """);

            // 1. Directory discovery and solution discovery skip standalone Exe/WinExe utilities with zero mod refs
            var dirReport = ProjectHealthAnalyzer.Analyze(repoDir);
            Assert.Equal([Path.GetFullPath(clientCsproj)], dirReport.ScannedAssemblies);
            Assert.Empty(dirReport.Diagnostics);

            var slnxReport = ProjectHealthAnalyzer.Analyze(slnxPath);
            Assert.Equal([Path.GetFullPath(clientCsproj)], slnxReport.ScannedAssemblies);
            Assert.Empty(slnxReport.Diagnostics);

            // 2. Explicit .csproj target on the standalone Exe still analyzes it directly
            var explicitExeReport = ProjectHealthAnalyzer.Analyze(nukerCsproj);
            Assert.Equal([Path.GetFullPath(nukerCsproj)], explicitExeReport.ScannedAssemblies);
            Assert.Contains(explicitExeReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);

            // 3. An Exe project that DOES reference Harmony/BepInEx/SPT/Unity is NOT skipped during directory discovery
            var modExeRepo = Path.Combine(tempRoot, "mod_exe_repo");
            Directory.CreateDirectory(modExeRepo);
            File.WriteAllText(
                Path.Combine(modExeRepo, "MisconfiguredPluginExe.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net6.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="0Harmony" />
                  </ItemGroup>
                </Project>
                """);

            var modExeDirReport = ProjectHealthAnalyzer.Analyze(modExeRepo);
            Assert.Single(modExeDirReport.ScannedAssemblies);
            Assert.Contains(
                modExeDirReport.Diagnostics,
                static d => d.RuleId == RuleIds.TargetFrameworkMismatch &&
                            d.Message.Contains("net6.0", StringComparison.Ordinal));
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
    public void Analyze_SptushonkaAnalyzersIl2Cpp_ExemptFromPrePatchGate_AndRequiredInNuGetSourceMappingForGameLibs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_analyzers_coexist_{Guid.NewGuid():N}");
        try
        {
            // Case 1: Direct SPTushonka.Analyzers.IL2CPP (EFT-versioned 1.3.5.1-*) + SPTushonka.* mapping -> zero diagnostics
            var directCleanDir = Path.Combine(tempRoot, "direct_clean");
            Directory.CreateDirectory(directCleanDir);
            File.WriteAllText(
                Path.Combine(directCleanDir, "nuget.config"),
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
            var directCleanCsproj = Path.Combine(directCleanDir, "DirectAnalyzersMod.csproj");
            File.WriteAllText(
                directCleanCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Analyzers.IL2CPP" Version="1.3.5.1-48982.6" PrivateAssets="all" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            var directCleanReport = ProjectHealthAnalyzer.Analyze(directCleanCsproj);
            Assert.Empty(directCleanReport.Diagnostics);

            // Case 2: GameLibs referenced with narrow SPTushonka.Modules-only mapping -> warns on transitive SPTushonka.Analyzers.IL2CPP
            var narrowMapDir = Path.Combine(tempRoot, "narrow_mapping");
            Directory.CreateDirectory(narrowMapDir);
            File.WriteAllText(
                Path.Combine(narrowMapDir, "nuget.config"),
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
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);
            WriteMinimal50Csproj(narrowMapDir);

            var narrowReport = ProjectHealthAnalyzer.Analyze(Path.Combine(narrowMapDir, "Sample50Mod.csproj"));
            var narrowDiag = Assert.Single(narrowReport.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);
            Assert.Contains("SPTushonka.Analyzers.IL2CPP", narrowDiag.Message, StringComparison.Ordinal);
            Assert.Contains("SPTushonka.*", narrowDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("SPTushonka.Modules", narrowDiag.RecommendedFix!, StringComparison.Ordinal);

            // Case 3: Negative control — non-analyzer SPTushonka.Modules with EFT-like 1.3.5.1-* STILL triggers PREPATCH_VERSION_GATE
            var badModulesVerDir = Path.Combine(tempRoot, "bad_modules_ver");
            Directory.CreateDirectory(badModulesVerDir);
            File.Copy(Path.Combine(directCleanDir, "nuget.config"), Path.Combine(badModulesVerDir, "nuget.config"));
            var badModulesCsproj = Path.Combine(badModulesVerDir, "BadModulesVer.csproj");
            File.WriteAllText(
                badModulesCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="1.3.5.1-*" />
                  </ItemGroup>
                </Project>
                """);

            var badModulesReport = ProjectHealthAnalyzer.Analyze(badModulesCsproj);
            Assert.Contains(
                badModulesReport.Diagnostics,
                static d => d.RuleId == RuleIds.PrePatchVersionGate &&
                            d.SourceMember == "SPTushonka.Modules");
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
    public void ServerPackageTrap_FlagsAllServerOnlySptushonkaPackagesInClientProjects_AndSkipsDedicatedServerProjects()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_server_pkg_trap_{Guid.NewGuid():N}");
        try
        {
            var clientDir = Path.Combine(tempRoot, "ClientWithServerPackages");
            var serverDir = Path.Combine(tempRoot, "DedicatedServerHelper");
            Directory.CreateDirectory(clientDir);
            Directory.CreateDirectory(serverDir);

            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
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

            var clientCsproj = Path.Combine(clientDir, "ClientWithServerPackages.csproj");
            File.WriteAllText(
                clientCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Common" Version="5.0.0-pre.*" />
                    <PackageReference Include="SPTushonka.DI" Version="5.0.0-pre.*" />
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.0-pre.*" />
                    <PackageReference Include="SPTushonka.Server.Core" Version="5.0.0-pre.*" />
                    <PackageReference Include="SPTushonka.Server.Web" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            var serverCsproj = Path.Combine(serverDir, "DedicatedServerHelper.csproj");
            File.WriteAllText(
                serverCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Common" Version="5.0.0-pre.*" />
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            var clientReport = ProjectHealthAnalyzer.Analyze(clientCsproj);
            var trapIds = clientReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.ServerPackageTrap)
                .Select(static d => d.SourceMember ?? string.Empty)
                .OrderBy(static id => id, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(
                ["SPTushonka.Common", "SPTushonka.DI", "SPTushonka.Reflection", "SPTushonka.Server.Core", "SPTushonka.Server.Web"],
                trapIds);

            var serverReport = ProjectHealthAnalyzer.Analyze(serverCsproj);
            Assert.Empty(serverReport.Diagnostics);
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
    public void Analyze_Stable50ModulesVersions_PassPrePatchGate_AndWildcardRecommendsStable50()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "spt-doctor-stable50-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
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

            foreach (var version in new[] { "5.0.0", "5.0.*", "[5.0.0, 5.1.0)" })
            {
                var modPath = Path.Combine(tempRoot, $"CleanMod_{version.Replace("*", "star").Replace("[", "").Replace(")", "").Replace(",", "_").Replace(" ", "")}.csproj");
                File.WriteAllText(
                    modPath,
                    $"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>net10.0</TargetFramework>
                      </PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" PrivateAssets="all" />
                        <PackageReference Include="SPTushonka.Modules" Version="{version}" PrivateAssets="all" />
                      </ItemGroup>
                    </Project>
                    """);

                var cleanReport = ProjectHealthAnalyzer.Analyze(modPath);
                Assert.DoesNotContain(cleanReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            }

            var wildcardCsproj = Path.Combine(tempRoot, "WildcardMod.csproj");
            File.WriteAllText(
                wildcardCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" PrivateAssets="all" />
                    <PackageReference Include="SPTushonka.Modules" Version="*" PrivateAssets="all" />
                  </ItemGroup>
                </Project>
                """);

            var wildcardReport = ProjectHealthAnalyzer.Analyze(wildcardCsproj);
            var gateDiag = Assert.Single(wildcardReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            Assert.Contains("5.0.*", gateDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("5.0.0-pre.*", gateDiag.RecommendedFix!, StringComparison.Ordinal);

            var omittedVerCsproj = Path.Combine(tempRoot, "OmittedVerMod.csproj");
            File.WriteAllText(
                omittedVerCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" PrivateAssets="all" />
                    <PackageReference Include="SPTushonka.Modules" PrivateAssets="all" />
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.*" PrivateAssets="all" />
                  </ItemGroup>
                </Project>
                """);

            var omittedReport = ProjectHealthAnalyzer.Analyze(omittedVerCsproj);
            var omittedGate = Assert.Single(omittedReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            Assert.Contains("5.0.*", omittedGate.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("5.0.0-pre.*", omittedGate.RecommendedFix!, StringComparison.Ordinal);

            var serverTrap = Assert.Single(omittedReport.Diagnostics, static d => d.RuleId == RuleIds.ServerPackageTrap);
            Assert.Contains("5.0.*", serverTrap.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("5.0.0-pre.*", serverTrap.RecommendedFix!, StringComparison.Ordinal);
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
    public void TryDiscoverProjects_TemplatedAssemblyName_ExpandsDirectoryBuildPropsAndMsBuildProjectName()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_asmname_{Guid.NewGuid():N}");
        try
        {
            // Case 1: Directory.Build.props sets Authors + templated AssemblyName using $(Authors)-$(MSBuildProjectName)
            var repo1 = Path.Combine(tempRoot, "repo_props_template");
            var proj1Dir = Path.Combine(repo1, "MunitionsExpert");
            Directory.CreateDirectory(proj1Dir);
            File.WriteAllText(
                Path.Combine(repo1, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <Authors>liquidwarp</Authors>
                    <AssemblyName>$(Authors)-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(proj1Dir, "MunitionsExpert.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(repo1, out var projs1, out _, out _));
            var p1 = Assert.Single(projs1);
            Assert.Equal("liquidwarp-MunitionsExpert", p1.AssemblyName);

            // Case 2: Directory.Build.props defines templated AssemblyName referencing Authors set in .csproj
            var repo2 = Path.Combine(tempRoot, "repo_csproj_authors");
            var proj2Dir = Path.Combine(repo2, "MunitionsExpert");
            Directory.CreateDirectory(proj2Dir);
            File.WriteAllText(
                Path.Combine(repo2, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <AssemblyName>$(Authors)-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(proj2Dir, "MunitionsExpert.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Authors>liquidwarp</Authors>
                  </PropertyGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(repo2, out var projs2, out _, out _));
            var p2 = Assert.Single(projs2);
            Assert.Equal("liquidwarp-MunitionsExpert", p2.AssemblyName);

            // Case 3: Conditional fallback AssemblyName in Directory.Build.targets does not clobber explicit AssemblyName
            var repo3 = Path.Combine(tempRoot, "repo_targets_fallback");
            var proj3Dir = Path.Combine(repo3, "MunitionsExpert");
            Directory.CreateDirectory(proj3Dir);
            File.WriteAllText(
                Path.Combine(repo3, "Directory.Build.targets"),
                """
                <Project>
                  <PropertyGroup>
                    <AssemblyName Condition="'$(AssemblyName)' == ''">fallback-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(proj3Dir, "MunitionsExpert.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Authors>liquidwarp</Authors>
                    <AssemblyName>$(Authors)-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(repo3, out var projs3, out _, out _));
            var p3 = Assert.Single(projs3);
            Assert.Equal("liquidwarp-MunitionsExpert", p3.AssemblyName);

            // Case 4: Self-appending $(AssemblyName).Client does not double-append, and PropertyGroup empty-default does not clobber
            var repo4 = Path.Combine(tempRoot, "repo_self_append");
            var proj4Dir = Path.Combine(repo4, "MunitionsExpert");
            Directory.CreateDirectory(proj4Dir);
            File.WriteAllText(
                Path.Combine(repo4, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <Authors>liquidwarp</Authors>
                    <AssemblyName>$(Authors)-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(repo4, "Directory.Build.targets"),
                """
                <Project>
                  <PropertyGroup Condition="'' == '$(Authors)'">
                    <Authors>wrong-fallback</Authors>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(proj4Dir, "MunitionsExpert.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>$(AssemblyName).Client</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);

            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(repo4, out var projs4, out _, out _));
            var p4 = Assert.Single(projs4);
            Assert.Equal("liquidwarp-MunitionsExpert.Client", p4.AssemblyName);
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
    public void Analyze_HybridLocalReferenceProjectWithOnlyAnalyzersPackage_RequiresMappingOnlyForReferencedSptPackages()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_proj_hybrid_nuget_{Guid.NewGuid():N}");
        try
        {
            const string hybridCsproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Analyzers.IL2CPP" Version="1.3.5.1-48982.8" PrivateAssets="all" />
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                    </Reference>
                    <Reference Include="Il2CppInterop.Runtime">
                      <HintPath>$(Spt5Dir)\BepInEx\core\Il2CppInterop.Runtime.dll</HintPath>
                    </Reference>
                    <Reference Include="SPTushonka.Common">
                      <HintPath>$(Spt5Dir)\BepInEx\plugins\sptushonka\SPTushonka.Common.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """;

            // Case 1: Exact mapping for SPTushonka.Analyzers.IL2CPP (even with BepInEx feed present) -> zero diagnostics
            var exactDir = Path.Combine(tempRoot, "hybrid_exact");
            Directory.CreateDirectory(exactDir);
            File.WriteAllText(Path.Combine(exactDir, "HybridMod.csproj"), hybridCsproj);
            File.WriteAllText(
                Path.Combine(exactDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="BepInEx" value="https://nuget.bepinex.dev/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.Analyzers.IL2CPP" />
                    </packageSource>
                    <packageSource key="BepInEx">
                      <package pattern="BepInEx.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var exactReport = ProjectHealthAnalyzer.Analyze(Path.Combine(exactDir, "HybridMod.csproj"));
            Assert.Empty(exactReport.Diagnostics);

            // Case 2: Wildcard SPTushonka.* mapping -> zero diagnostics
            var wildcardDir = Path.Combine(tempRoot, "hybrid_wildcard");
            Directory.CreateDirectory(wildcardDir);
            File.WriteAllText(Path.Combine(wildcardDir, "HybridMod.csproj"), hybridCsproj);
            File.WriteAllText(
                Path.Combine(wildcardDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var wildcardReport = ProjectHealthAnalyzer.Analyze(Path.Combine(wildcardDir, "HybridMod.csproj"));
            Assert.Empty(wildcardReport.Diagnostics);

            // Case 3: Shadowed SPTushonka.Analyzers.IL2CPP (tied with NuGet) -> warns ONLY for SPTushonka.Analyzers.IL2CPP
            var shadowedDir = Path.Combine(tempRoot, "hybrid_shadowed");
            Directory.CreateDirectory(shadowedDir);
            File.WriteAllText(Path.Combine(shadowedDir, "HybridMod.csproj"), hybridCsproj);
            File.WriteAllText(
                Path.Combine(shadowedDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="SPTushonka.*" />
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var shadowedReport = ProjectHealthAnalyzer.Analyze(Path.Combine(shadowedDir, "HybridMod.csproj"));
            var shadowDiag = Assert.Single(shadowedReport.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);
            Assert.Contains("SPTushonka.Analyzers.IL2CPP", shadowDiag.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("BepInEx.Unity.IL2CPP", shadowDiag.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("EscapeFromTushonka.GameLibs", shadowDiag.Message, StringComparison.Ordinal);

            // Case 4: Missing nuget.config altogether -> still warns because SPTushonka.Analyzers.IL2CPP requires SPT feed
            var noConfigDir = Path.Combine(tempRoot, "hybrid_noconfig");
            Directory.CreateDirectory(noConfigDir);
            File.WriteAllText(Path.Combine(noConfigDir, "HybridMod.csproj"), hybridCsproj);

            var noConfigReport = ProjectHealthAnalyzer.Analyze(Path.Combine(noConfigDir, "HybridMod.csproj"));
            Assert.Contains(noConfigReport.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            // Case 5: Unported 4.1 project with legacy BepInEx.BaseLib PackageReference + incomplete nuget.config -> still guides full 5.0 mapping
            var legacyPkgDir = Path.Combine(tempRoot, "legacy_bepinex_baselib");
            Directory.CreateDirectory(legacyPkgDir);
            File.WriteAllText(
                Path.Combine(legacyPkgDir, "Legacy41.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.BaseLib" Version="5.4.21" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(legacyPkgDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var legacyPkgReport = ProjectHealthAnalyzer.Analyze(Path.Combine(legacyPkgDir, "Legacy41.csproj"));
            Assert.Contains(
                legacyPkgReport.Diagnostics,
                static d => d.RuleId == RuleIds.NuGetSourceMapping &&
                            d.Message.Contains("BepInEx.Unity.IL2CPP", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static void WriteMinimal50Csproj(string directory)
    {
        File.WriteAllText(
            Path.Combine(directory, "Sample50Mod.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
              </ItemGroup>
            </Project>
            """);
    }

    [Fact]
    public void Analyze_DualTargetMsBuildConditions_PrefersActiveSpt50Net10BranchAndSkipsInactiveLegacyBranch()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_dualcond_{Guid.NewGuid():N}");
        try
        {
            var repo1 = Path.Combine(tempRoot, "cond_config");
            var repo2 = Path.Combine(tempRoot, "multi_tfm");
            Directory.CreateDirectory(repo1);
            Directory.CreateDirectory(repo2);

            const string cleanNuget = """
                <configuration>
                  <packageSources>
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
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
                """;
            File.WriteAllText(Path.Combine(repo1, "nuget.config"), cleanNuget);
            File.WriteAllText(Path.Combine(repo2, "nuget.config"), cleanNuget);

            // Case 1: Dual-target via Condition on PropertyGroup/TargetFramework & ItemGroup
            var csproj1 = Path.Combine(repo1, "DualConfigMod.csproj");
            File.WriteAllText(
                csproj1,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup Condition="'$(Configuration)' == 'SPT5'">
                    <TargetFramework>net10.0</TargetFramework>
                    <DefineConstants>$(DefineConstants);SPT5</DefineConstants>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(Configuration)' != 'SPT5'">
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(Configuration)' == 'SPT5'">
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(Configuration)' != 'SPT5'">
                    <PackageReference Include="BepInEx.Core" Version="5.*" />
                    <PackageReference Include="UnityEngine.Modules" Version="2022.3.43" />
                    <Reference Include="SPT.Common" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(repo1, "Plugin.cs"),
                """
                namespace DualConfigMod;
                public static class Constants
                {
                #if SPT5
                    public const string Dep = "com.sptushonka.core";
                #else
                    public const string Dep = "com.spt.core";
                #endif
                }
                """);

            var report1 = ProjectHealthAnalyzer.Analyze(csproj1);
            Assert.Empty(report1.Diagnostics);
            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(csproj1, out var projs1, out _, out _));
            Assert.True(Assert.Single(projs1).IsNet10ClientProject);

            // Case 2: Multi-target <TargetFrameworks>net10.0;netstandard2.1</TargetFrameworks> with Condition on ItemGroup & PackageReference
            var csproj2 = Path.Combine(repo2, "DualMultiTfmMod.csproj");
            File.WriteAllText(
                csproj2,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net10.0;netstandard2.1</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'netstandard2.1'">
                    <PackageReference Include="BepInEx.Core" Version="5.*" />
                    <Reference Include="spt-common" />
                  </ItemGroup>
                  <ItemGroup>
                    <PackageReference Condition="'$(TargetFramework)' == 'netstandard2.1'" Include="UnityEngine.Modules" Version="2022.3.43" />
                  </ItemGroup>
                </Project>
                """);

            var report2 = ProjectHealthAnalyzer.Analyze(csproj2);
            Assert.Empty(report2.Diagnostics);
            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(csproj2, out var projs2, out _, out _));
            Assert.True(Assert.Single(projs2).IsNet10ClientProject);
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
    public void Analyze_LegacyFrameworkPrecision_CatchesWildcardBepInEx5_UnityEngineModules_DirectManagedPaths_AndExpandedHintPath()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_legacy_refs_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var csproj = Path.Combine(tempRoot, "LegacyTraps.csproj");
            File.WriteAllText(
                csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                    <EftManagedDir>C:\SPT4\EscapeFromTarkov_Data\Managed</EftManagedDir>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Core" Version="5.*" />
                    <PackageReference Include="UnityEngine.Modules" Version="2022.3.43" />
                    <Reference Include="C:\SPT4\EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll" />
                    <Reference Include="$(EftManagedDir)\UnityEngine.*.dll" />
                    <Reference Include="Comfort">
                      <HintPath>$(EftManagedDir)\Comfort.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            var report = ProjectHealthAnalyzer.Analyze(csproj);
            var legacyDiags = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacyFramework)
                .ToArray();

            Assert.Contains(legacyDiags, static d => d.SourceMember == "BepInEx.Core");
            Assert.Contains(legacyDiags, static d => d.SourceMember == "UnityEngine.Modules");
            Assert.Contains(legacyDiags, static d => d.Message.Contains("Assembly-CSharp", StringComparison.Ordinal) &&
                                                     d.Message.Contains("EscapeFromTarkov_Data", StringComparison.Ordinal));
            Assert.Contains(legacyDiags, static d => d.Message.Contains("UnityEngine.*", StringComparison.Ordinal) &&
                                                     d.Message.Contains("EscapeFromTarkov_Data", StringComparison.Ordinal));
            Assert.Contains(legacyDiags, static d => d.SourceMember == "Comfort" &&
                                                     d.Message.Contains("EscapeFromTarkov_Data", StringComparison.Ordinal));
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
    public void Analyze_NuGetLocalRefSiblingConfig_DeduplicatesMissingConfig_AndSkipsUnexpandedPrePatchVersion()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_nuget_scope_{Guid.NewGuid():N}");
        try
        {
            // Case 1: Direct 5.0 local HintPath client project with sibling server NuGet.Config (no sp-tushonka feed) -> 0 NUGET_SOURCE_MAPPING!
            var localRefRepo = Path.Combine(tempRoot, "local_ref_with_server_nuget");
            var clientDir = Path.Combine(localRefRepo, "Client");
            Directory.CreateDirectory(clientDir);
            File.WriteAllText(
                Path.Combine(localRefRepo, "NuGet.Config"),
                """
                <configuration>
                  <packageSources>
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                </configuration>
                """);
            var localClientCsproj = Path.Combine(clientDir, "LocalClient.csproj");
            File.WriteAllText(
                localClientCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                    </Reference>
                    <Reference Include="Il2CppInterop.Runtime">
                      <HintPath>$(Spt5Dir)\BepInEx\core\Il2CppInterop.Runtime.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            var localReport = ProjectHealthAnalyzer.Analyze(localClientCsproj);
            Assert.DoesNotContain(localReport.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            // Case 2: Multi-project repo with NO nuget.config -> deduplicate missing nuget.config to 1 warning per repo/solution!
            var multiNoConfigRepo = Path.Combine(tempRoot, "multi_no_config");
            var modADir = Path.Combine(multiNoConfigRepo, "ModA");
            var modBDir = Path.Combine(multiNoConfigRepo, "ModB");
            Directory.CreateDirectory(modADir);
            Directory.CreateDirectory(modBDir);
            WriteMinimal50Csproj(modADir);
            File.Move(Path.Combine(modADir, "Sample50Mod.csproj"), Path.Combine(modADir, "ModA.csproj"));
            WriteMinimal50Csproj(modBDir);
            File.Move(Path.Combine(modBDir, "Sample50Mod.csproj"), Path.Combine(modBDir, "ModB.csproj"));

            var multiReport = ProjectHealthAnalyzer.Analyze(multiNoConfigRepo);
            Assert.Single(multiReport.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            // Case 3: Unexpanded $(SptVersion) in SPTushonka.Modules PackageReference -> no false PREPATCH_VERSION_GATE Error!
            var unexpandedVerRepo = Path.Combine(tempRoot, "unexpanded_prepatch");
            Directory.CreateDirectory(unexpandedVerRepo);
            File.WriteAllText(
                Path.Combine(unexpandedVerRepo, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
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
            var unexpandedCsproj = Path.Combine(unexpandedVerRepo, "PropVersionMod.csproj");
            File.WriteAllText(
                unexpandedCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="SPTushonka.Modules" Version="$(ExternalSptVersion)" />
                  </ItemGroup>
                </Project>
                """);

            var propVerReport = ProjectHealthAnalyzer.Analyze(unexpandedCsproj);
            Assert.DoesNotContain(propVerReport.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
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
    public void TryDiscoverProjects_SkipsWildcardSptarkovServerMod_DesktopToolLibraries_AndUnityEditorHelpers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_nonmod_skip_{Guid.NewGuid():N}");
        try
        {
            var repoDir = Path.Combine(tempRoot, "mixed_ecosystem");
            var clientDir = Path.Combine(repoDir, "RealClientMod");
            var serverWildcardDir = Path.Combine(repoDir, "WildcardServerMod");
            var wpfLibDir = Path.Combine(repoDir, "ModManager.WpfLib");
            var avaloniaLibDir = Path.Combine(repoDir, "ModManager.AvaloniaLib");
            var unityEditorDir = Path.Combine(repoDir, "UnityPreviewEditor");
            Directory.CreateDirectory(clientDir);
            Directory.CreateDirectory(serverWildcardDir);
            Directory.CreateDirectory(wpfLibDir);
            Directory.CreateDirectory(avaloniaLibDir);
            Directory.CreateDirectory(unityEditorDir);

            File.WriteAllText(
                Path.Combine(repoDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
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

            WriteMinimal50Csproj(clientDir);
            var clientCsproj = Path.Combine(clientDir, "RealClientMod.csproj");
            File.Move(Path.Combine(clientDir, "Sample50Mod.csproj"), clientCsproj);

            // 1. Wildcard SPTarkov.*.dll server mod
            var serverCsproj = Path.Combine(serverWildcardDir, "WildcardServerMod.csproj");
            File.WriteAllText(
                serverCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <Reference Include="$(SptDir)\SPT\SPTarkov.*.dll" />
                  </ItemGroup>
                </Project>
                """);

            // 2. Non-mod WPF desktop class library (OutputType=Library)
            File.WriteAllText(
                Path.Combine(wpfLibDir, "ModManager.WpfLib.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0-windows</TargetFramework>
                    <UseWPF>true</UseWPF>
                  </PropertyGroup>
                </Project>
                """);

            // 3. Non-mod Avalonia desktop class library (OutputType=Library)
            File.WriteAllText(
                Path.Combine(avaloniaLibDir, "ModManager.AvaloniaLib.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Avalonia" Version="11.2.0" />
                  </ItemGroup>
                </Project>
                """);

            // 4. UNITY_EDITOR-only preview helper library (references UnityEditor/UnityEngine without BepInEx/SPT)
            File.WriteAllText(
                Path.Combine(unityEditorDir, "UnityPreviewEditor.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                    <DefineConstants>UNITY_EDITOR</DefineConstants>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="UnityEditor" />
                    <Reference Include="UnityEngine.CoreModule" />
                  </ItemGroup>
                </Project>
                """);

            var dirReport = ProjectHealthAnalyzer.Analyze(repoDir);
            Assert.Empty(dirReport.Diagnostics);
            Assert.Contains(Path.GetFullPath(clientCsproj), dirReport.ScannedAssemblies, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(dirReport.ScannedAssemblies, static p => p.Contains("WpfLib", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(dirReport.ScannedAssemblies, static p => p.Contains("AvaloniaLib", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(dirReport.ScannedAssemblies, static p => p.Contains("UnityPreviewEditor", StringComparison.OrdinalIgnoreCase));

            // Wildcard server mod is also classified as dedicated server even when analyzed directly
            var directServerReport = ProjectHealthAnalyzer.Analyze(serverCsproj);
            Assert.Empty(directServerReport.Diagnostics);

            // Web-SDK dedicated server mod referencing a CLI tool package (e.g. Spectre.Console) is classified as dedicated server, not dropped as a non-mod utility
            var webServerOnlyDir = Path.Combine(tempRoot, "web_server_with_tool_pkg");
            Directory.CreateDirectory(webServerOnlyDir);
            File.WriteAllText(
                Path.Combine(webServerOnlyDir, "WebServerMod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Spectre.Console" Version="0.49.1" />
                  </ItemGroup>
                </Project>
                """);
            Assert.True(ProjectHealthAnalyzer.TryDiscoverProjects(webServerOnlyDir, out var webServerProjs, out _, out _));
            var webServerProj = Assert.Single(webServerProjs);
            Assert.True(webServerProj.IsDedicatedServerMod);
            Assert.False(webServerProj.IsStandaloneExecutableUtility);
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
    public void Analyze_LegacySptGuid_RestrictsToOfficialFirstPartyModules_AndTargetFrameworkMismatchReportsTargetFrameworksAndActualTfm()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_guid_tfm_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var csprojPath = Path.Combine(tempRoot, "GuidAndTfmMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net8.0;net9.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(tempRoot, "Plugin.cs"),
                """
                namespace GuidAndTfmMod;
                public static class Guids
                {
                    public const string ThirdParty1 = "com.spt.batteriesrecharged";
                    public const string ThirdParty2 = "com.spt.tasklistlocations";
                    public const string ThirdParty3 = "com.spt.core.helper";
                    public const string ThirdParty4 = "com.aki.gamesense";
                    public const string NonPlugin1 = "com.spt.common";
                    public const string NonPlugin2 = "com.spt.reflection";
                    public const string Official1 = "com.spt.core";
                    public const string Official2 = "com.spt.custom";
                    public const string Official3 = "com.aki.prepatch";
                    public const string Official4 = "com.spt.singleplayer";
                }
                """);

            var report = ProjectHealthAnalyzer.Analyze(csprojPath);

            var guidTargets = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.LegacySptGuid)
                .Select(static d => d.TargetMember ?? string.Empty)
                .OrderBy(static g => g, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(["com.aki.prepatch", "com.spt.core", "com.spt.custom", "com.spt.singleplayer"], guidTargets);

            var tfmDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal("TargetFrameworks", tfmDiag.SourceMember);
            Assert.Contains("<TargetFrameworks>", tfmDiag.Message, StringComparison.Ordinal);
            Assert.Contains("net8.0", tfmDiag.Message, StringComparison.Ordinal);
            Assert.Contains("net9.0", tfmDiag.Message, StringComparison.Ordinal);
            Assert.Contains("<TargetFrameworks>", tfmDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("net8.0", tfmDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("netstandard2.1/net472", tfmDiag.RecommendedFix!, StringComparison.Ordinal);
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
    public void CheckProject_CentralPackageManagement_ExpandsLocalProps_FollowsImports_AndHonorsVersionOverride()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cpm_props_override_{Guid.NewGuid():N}");
        try
        {
            var projADir = Path.Combine(tempRoot, "ModA");
            var projBDir = Path.Combine(tempRoot, "ModB");
            var projCDir = Path.Combine(tempRoot, "ModC");
            Directory.CreateDirectory(projADir);
            Directory.CreateDirectory(projBDir);
            Directory.CreateDirectory(projCDir);

            File.WriteAllText(
                Path.Combine(tempRoot, "nuget.config"),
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

            File.WriteAllText(
                Path.Combine(tempRoot, "SharedVersions.props"),
                """
                <Project>
                  <PropertyGroup>
                    <SharedSptVersion>5.0.*</SharedSptVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="SPTushonka.Modules" Version="$(SharedSptVersion)" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(tempRoot, "Directory.Packages.props"),
                """
                <Project>
                  <Import Project="SharedVersions.props" />
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                    <LegacyBepVersion>5.4.23</LegacyBepVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageVersion Include="BepInEx.Core" Version="$(LegacyBepVersion)" />
                  </ItemGroup>
                </Project>
                """);

            // ModA: inherits SPTushonka.Modules=5.0.* via <Import> + local prop -> 0 PREPATCH_VERSION_GATE
            var csprojA = Path.Combine(projADir, "ModA.csproj");
            File.WriteAllText(
                csprojA,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" />
                    <PackageReference Include="SPTushonka.Modules" />
                  </ItemGroup>
                </Project>
                """);
            var reportA = ProjectHealthAnalyzer.Analyze(csprojA);
            Assert.DoesNotContain(reportA.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);

            // ModB: overrides central 5.0.* with VersionOverride="4.1.0" -> MUST trigger PREPATCH_VERSION_GATE
            var csprojB = Path.Combine(projBDir, "ModB.csproj");
            File.WriteAllText(
                csprojB,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" />
                    <PackageReference Include="SPTushonka.Modules" VersionOverride="4.1.0" />
                  </ItemGroup>
                </Project>
                """);
            var reportB = ProjectHealthAnalyzer.Analyze(csprojB);
            var gateHit = Assert.Single(reportB.Diagnostics, static d => d.RuleId == RuleIds.PrePatchVersionGate);
            Assert.Contains("4.1.0", gateHit.Message, StringComparison.Ordinal);

            // ModC: inherits BepInEx.Core=$(LegacyBepVersion) -> 5.4.23 -> MUST trigger LEGACY_FRAMEWORK
            var csprojC = Path.Combine(projCDir, "ModC.csproj");
            File.WriteAllText(
                csprojC,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Core" />
                  </ItemGroup>
                </Project>
                """);
            var reportC = ProjectHealthAnalyzer.Analyze(csprojC);
            var legacyHit = Assert.Single(reportC.Diagnostics, static d => d.RuleId == RuleIds.LegacyFramework);
            Assert.Contains("5.4.23", legacyHit.Message, StringComparison.Ordinal);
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
    public void FindWorkspaceBoundary_RecognizesGitWorktreeFile()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_git_worktree_boundary_{Guid.NewGuid():N}");
        try
        {
            var worktreeRoot = Path.Combine(tempRoot, "wt-branch");
            var nestedProjDir = Path.Combine(worktreeRoot, "src", "MyMod");
            Directory.CreateDirectory(nestedProjDir);

            // Git worktrees place a .git FILE (not directory) at the worktree root
            File.WriteAllText(Path.Combine(worktreeRoot, ".git"), "gitdir: /main/repo/.git/worktrees/wt-branch\n");
            // Poison ancestor Directory.Build.props above worktree root must NOT be discovered across the .git file boundary
            File.WriteAllText(
                Path.Combine(tempRoot, "Directory.Build.props"),
                "<Project><PropertyGroup><TargetFramework>net472</TargetFramework></PropertyGroup></Project>");

            var boundary = ProjectHealthAnalyzer.FindWorkspaceBoundary(nestedProjDir);
            Assert.Equal(Path.GetFullPath(worktreeRoot), Path.GetFullPath(boundary), ignoreCase: true);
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
    public void Analyze_Net6ToNet9CoreClrLocalRefProjects_WarnOnTfmWithoutFalseNuGetMapping_WhileLegacyStaysError()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_coreclr_tfm_{Guid.NewGuid():N}");
        try
        {
            var net6Dir = Path.Combine(tempRoot, "net6_mod");
            var net8WinDir = Path.Combine(tempRoot, "net8_win_mod");
            var legacyDir = Path.Combine(tempRoot, "legacy_mod");
            Directory.CreateDirectory(net6Dir);
            Directory.CreateDirectory(net8WinDir);
            Directory.CreateDirectory(legacyDir);

            var net6Csproj = Path.Combine(net6Dir, "MenuOverhaul.csproj");
            File.WriteAllText(
                net6Csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net6.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                  </ItemGroup>
                </Project>
                """);

            var net8WinCsproj = Path.Combine(net8WinDir, "MapsMod.csproj");
            File.WriteAllText(
                net8WinCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0-windows</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                  </ItemGroup>
                </Project>
                """);

            var legacyCsproj = Path.Combine(legacyDir, "Old41Mod.csproj");
            File.WriteAllText(
                legacyCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Unity.IL2CPP" />
                  </ItemGroup>
                </Project>
                """);

            var net6Report = ProjectHealthAnalyzer.Analyze(net6Csproj);
            var net6Tfm = Assert.Single(net6Report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal(DiagnosticSeverity.Warning, net6Tfm.Severity);
            Assert.DoesNotContain(net6Report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            var net8Report = ProjectHealthAnalyzer.Analyze(net8WinCsproj);
            var net8Tfm = Assert.Single(net8Report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal(DiagnosticSeverity.Warning, net8Tfm.Severity);
            Assert.DoesNotContain(net8Report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            var legacyReport = ProjectHealthAnalyzer.Analyze(legacyCsproj);
            var legacyTfm = Assert.Single(legacyReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal(DiagnosticSeverity.Error, legacyTfm.Severity);

            // Preprocessor symbols must match the declared CoreCLR major version (never injecting NET10_0 for net6.0-net9.0)
            var net6Defines = ProjectHealthAnalyzer.BuildEffectivePreprocessorSymbols([], ["net6.0"]);
            Assert.Contains("NET", net6Defines);
            Assert.Contains("NETCOREAPP", net6Defines);
            Assert.Contains("NET5_0_OR_GREATER", net6Defines);
            Assert.Contains("NET6_0_OR_GREATER", net6Defines);
            Assert.Contains("NET6_0", net6Defines);
            Assert.DoesNotContain("NET7_0_OR_GREATER", net6Defines);
            Assert.DoesNotContain("NET10_0", net6Defines);

            var net8WinDefines = ProjectHealthAnalyzer.BuildEffectivePreprocessorSymbols([], ["net8.0-windows"]);
            Assert.Contains("NET8_0_OR_GREATER", net8WinDefines);
            Assert.Contains("NET8_0", net8WinDefines);
            Assert.DoesNotContain("NET9_0_OR_GREATER", net8WinDefines);
            Assert.DoesNotContain("NET10_0", net8WinDefines);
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
