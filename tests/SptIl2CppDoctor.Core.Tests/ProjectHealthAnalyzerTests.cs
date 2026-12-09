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
                      <package pattern="SPTushonka.Modules" />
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
}
