using System.Text.Json;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class UnifiedScanAndWave3CliTests
{
    [Fact]
    public void CliRunner_CheckProject_MapSymbols_AndUnifiedScan_StreamAllFormatsReadOnly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_cli_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Interop = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "SampleMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            // 1. Synthetic 4.1 & 5.0 Assembly-CSharp for map-symbols + scan
            SyntheticAssemblyCompiler.WriteAssembly(
                spt4Dir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class WavesSettings { }
                    public class WildSpawnWave { }
                    public class BossLocationSpawn { }
                    public class LocalGame
                    {
                        public static WildSpawnWave[] ModifySettings(WavesSettings w, WildSpawnWave[] waves) => waves;
                        public static BossLocationSpawn[] smethod_8(bool pve, WavesSettings w, BossLocationSpawn[] boss) => boss;
                        public void CreateBotByProfile(int id) { }
                    }
                }
                """);

            var spt5AcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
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
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;
                    public enum ELocalMode { Local, Pve }
                    public class WavesSettings : Il2CppObjectBase { public WavesSettings(IntPtr p) : base(p) { } }
                    public class WildSpawnWave : Il2CppObjectBase { public WildSpawnWave(IntPtr p) : base(p) { } }
                    public class BossLocationSpawn : Il2CppObjectBase { public BossLocationSpawn(IntPtr p) : base(p) { } }
                    public class LocalGame : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public LocalGame(IntPtr p) : base(p) { }
                        public static WildSpawnWave[] ModifySettings(WavesSettings w, WildSpawnWave[] waves) { _ = NativeMethodInfoPtr_Stub; return waves; }
                        public static BossLocationSpawn[] ModifyBossWaveSettings(ELocalMode m, WavesSettings w, BossLocationSpawn[] boss) { _ = NativeMethodInfoPtr_Stub; return boss; }
                        [InlinedInto(new[] { "EFT.LocalGame.Update()" }, 1, 0, null)]
                        public void CreateBotByProfile(int id) { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), spt5AcsBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string m) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """);

            // 2. Project with 1 check-project issue (LEGACY_SPT_GUID), 1 check-patches issue (SPTIL008), and 1 diff-api issue (MISSING_MEMBER)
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
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "SampleMod.csproj");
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
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "ModPlugin.cs"),
                """
                namespace SampleMod;
                public sealed class ModPlugin
                {
                    public const string OldDep = "com.spt.singleplayer";
                }
                """);

            // Compile SampleMod.dll against an older Assembly-CSharp containing a Removed41Method + patching inlined CreateBotByProfile
            var olderAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class LocalGame
                    {
                        public void CreateBotByProfile(int id) { }
                        public void DeletedIn50Method() { }
                    }
                }
                """);

            SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "SampleMod",
                """
                using EFT;
                using HarmonyLib;
                namespace SampleMod;

                [HarmonyPatch(typeof(LocalGame), nameof(LocalGame.CreateBotByProfile))]
                public static class InlinedBotPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix(LocalGame g) => g.DeletedIn50Method();
                }
                """,
                [olderAcsBytes, harmonyBytes]);

            var spt5Root = Path.Combine(tempRoot, "spt5");

            // A. check-project via CliRunner (JSON)
            using (var outProj = new StringWriter())
            using (var errProj = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["check-project", csprojPath, "--format", "json", "--fail-on", "warn"],
                    outProj,
                    errProj,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, code);
                Assert.Equal(string.Empty, errProj.ToString());
                using var doc = JsonDocument.Parse(outProj.ToString());
                Assert.Equal("check-project", doc.RootElement.GetProperty("command").GetString());
                Assert.Contains(
                    doc.RootElement.GetProperty("diagnostics").EnumerateArray(),
                    d => d.GetProperty("ruleId").GetString() == RuleIds.LegacySptGuid);
            }

            // B. map-symbols via CliRunner (Text + JSON; SARIF rejected with exit 2)
            using (var outSymText = new StringWriter())
            using (var errSymText = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root, "--format", "text"],
                    outSymText,
                    errSymText,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, code);
                Assert.Equal(string.Empty, errSymText.ToString());
                Assert.Contains("ModifyBossWaveSettings", outSymText.ToString(), StringComparison.Ordinal);
                Assert.Contains("[High]", outSymText.ToString(), StringComparison.Ordinal);
            }

            using (var outSymJson = new StringWriter())
            using (var errSymJson = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root, "--format", "json"],
                    outSymJson,
                    errSymJson,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, code);
                using var doc = JsonDocument.Parse(outSymJson.ToString());
                Assert.Equal("map-symbols", doc.RootElement.GetProperty("command").GetString());
                var entry = doc.RootElement.GetProperty("entries")[0];
                Assert.Equal("High", entry.GetProperty("confidence").GetString());
                Assert.Equal("ModifyBossWaveSettings", entry.GetProperty("bestMatch").GetProperty("targetMethod").GetString());
            }

            using (var outSymSarif = new StringWriter())
            using (var errSymSarif = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root, "--format", "sarif"],
                    outSymSarif,
                    errSymSarif,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, code);
                Assert.Equal(string.Empty, outSymSarif.ToString());
                Assert.NotEmpty(errSymSarif.ToString());
            }

            // Passing --spt4-dir to check-project is rejected loudly instead of silently ignored
            using (var outProjBadOpt = new StringWriter())
            using (var errProjBadOpt = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["check-project", csprojPath, "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root],
                    outProjBadOpt,
                    errProjBadOpt,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, code);
                Assert.Equal(string.Empty, outProjBadOpt.ToString());
                Assert.Contains("--spt4-dir", errProjBadOpt.ToString(), StringComparison.Ordinal);
            }

            // C. Unified scan via CliRunner (chains check-project + check-patches + diff-api across text, json, and sarif!)
            foreach (var fmt in new[] { "text", "json", "sarif" })
            {
                using var outScan = new StringWriter();
                using var errScan = new StringWriter();
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Root, "--format", fmt, "--fail-on", "error"],
                    outScan,
                    errScan,
                    getEnvironmentVariable: static _ => null);

                // MISSING_MEMBER is Error -> exit code 1 under --fail-on error
                Assert.Equal(1, code);
                Assert.Equal(string.Empty, errScan.ToString());
                var rendered = outScan.ToString();
                Assert.Contains(RuleIds.LegacySptGuid, rendered, StringComparison.Ordinal);
                Assert.Contains(RuleIds.Sptil008InlinedTarget, rendered, StringComparison.Ordinal);
                Assert.Contains(RuleIds.MissingMember, rendered, StringComparison.Ordinal);

                if (fmt == "sarif")
                {
                    using var sarif = JsonDocument.Parse(rendered);
                    Assert.Equal("2.1.0", sarif.RootElement.GetProperty("version").GetString());
                }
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
    public void UnifiedScan_RunsEngineBRoslynAnalyzersInMemoryOn50Project_DeduplicatesPatchRules_AndPopulatesSarifCatalog()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4d_scan_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "Wave4DMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            // 1. Synthetic BepInEx.Core, BepInEx.Unity.IL2CPP, Il2CppInterop.Runtime, 0Harmony, and Assembly-CSharp
            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                    public sealed class BepInDependency : Attribute
                    {
                        public BepInDependency(string g, string v) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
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
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                    public class ValueType : Object { public ValueType(IntPtr p) : base(p) { } }
                    public class Action : Object
                    {
                        public Action(IntPtr p) : base(p) { }
                        public static implicit operator Action(System.Action a) => new Action(IntPtr.Zero);
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string m) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                public class CompositeDisposable : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Add = new IntPtr(1);
                    public CompositeDisposable(IntPtr p) : base(p) { }
                    public void AddDisposable(Il2CppSystem.Action a) { _ = NativeMethodInfoPtr_Add; }
                    public T AddDisposable<T>(T d) => d;
                }
                namespace EFT
                {
                    public sealed class MongoID : Il2CppSystem.ValueType
                    {
                        private static readonly IntPtr NativeFieldInfoPtr__counter = new IntPtr(1);
                        public MongoID(IntPtr p) : base(p) { }
                        public ulong _counter { get; set; }
                        public MongoID Clone() => new MongoID(IntPtr.Zero);
                    }
                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Jump = new IntPtr(1);
                        public Player(IntPtr p) : base(p) { }
                        public Player() : base(IntPtr.Zero) { }
                        [InlinedInto(new[] { "EFT.Player.Update()" }, 1, 0, null)]
                        public void InlinedJump() { _ = NativeMethodInfoPtr_Jump; }
                    }
                }
                namespace EFT.InventoryLogic.Operations
                {
                    public class CommandWithOwner : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                        public CommandWithOwner(IntPtr p) : base(p) { }
                        public CommandWithOwner() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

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
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "Wave4DMod.csproj");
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
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            const string modCSharpSource = """
                using System;
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                using EFT;
                using EFT.InventoryLogic.Operations;
                using HarmonyLib;

                namespace Wave4DMod;

                [BepInPlugin("com.author.wave4d", "Wave4DMod", "1.0.0")]
                [BepInDependency("com.sptushonka.core", "5.0.0")] // SPTIL003 bare exact version
                public sealed class ModPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Update() { } // SPTIL002 stranded Unity lifecycle method
                }

                public sealed class MissingPtrCtorPlayer : Player; // SPTIL010 missing public (IntPtr) ctor

                public sealed class BrokenPayload : CommandWithOwner
                {
                    public BrokenPayload(IntPtr p) : base(p) { }
                    public BrokenPayload() : base() { } // SPTIL017 non-IntPtr base constructor instead of DerivedConstructorPointer<T>()
                    public string Action = "Send"; // SPTIL016 plain C# field on native-Newtonsoft model
                }

                public static class RuntimeFootguns
                {
                    public static void Trigger(CompositeDisposable ui, Action cb, MongoID src, Il2CppSystem.Object obj)
                    {
                        ui.AddDisposable(cb); // SPTIL014 generic AddDisposable<Action>
                        var copy = src;
                        copy._counter = 5; // SPTIL015 uncloned struct wrapper mutation
                        _ = obj is int; // SPTIL013 boxed primitive 'is'
                    }
                }

                [HarmonyPatch(typeof(Player), nameof(Player.InlinedJump))]
                public static class SharedInlinedPatch
                {
                    [HarmonyPrefix]
                    public static bool Prefix() => true; // SPTIL008 (reported by both Engine A .dll and Engine B .cs -> deduplicated to 1!)
                }
                """;
            File.WriteAllText(Path.Combine(projDir, "ModPlugin.cs"), modCSharpSource);

            SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "Wave4DMod",
                modCSharpSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppRuntimeBytes, harmonyBytes, acsBytes]);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = CliRunner.Run(
                ["scan", csprojPath, "--spt5-dir", spt5Root, "--format", "sarif", "--fail-on", "error"],
                stdout,
                stderr,
                getEnvironmentVariable: static _ => null);

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, stderr.ToString());

            using var sarif = JsonDocument.Parse(stdout.ToString());
            var run = sarif.RootElement.GetProperty("runs")[0];
            var results = run.GetProperty("results").EnumerateArray().ToArray();
            var ruleIds = results.Select(static r => r.GetProperty("ruleId").GetString()!).ToArray();

            Assert.Contains(RuleIds.Sptil002StrandedUnityMessageOnBasePlugin, ruleIds);
            Assert.Contains(RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid, ruleIds);
            Assert.Contains(RuleIds.Sptil010MissingIntPtrConstructor, ruleIds);
            Assert.Contains(RuleIds.Sptil013InvalidIl2CppCastOrPattern, ruleIds);
            Assert.Contains(RuleIds.Sptil014AddDisposableDelegateBinding, ruleIds);
            Assert.Contains(RuleIds.Sptil015UnclonedValueTypeMutation, ruleIds);
            Assert.Contains(RuleIds.Sptil016NativeJsonPlainField, ruleIds);
            Assert.Contains(RuleIds.Sptil017NonPointerBaseConstructor, ruleIds);

            // SPTIL008 on SharedInlinedPatch must appear once (deduplicated across Engine A binary check and Engine B Roslyn check)
            Assert.Equal(1, ruleIds.Count(static id => id == RuleIds.Sptil008InlinedTarget));

            // Driver rules in SARIF must carry real RuleCatalog shortDescriptions (not raw ruleId fallbacks)
            var driverRules = run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray().ToArray();
            var sptil016Rule = Assert.Single(driverRules, static r => r.GetProperty("id").GetString() == RuleIds.Sptil016NativeJsonPlainField);
            var descText = sptil016Rule.GetProperty("shortDescription").GetProperty("text").GetString();
            Assert.NotEqual(RuleIds.Sptil016NativeJsonPlainField, descText);
            Assert.Contains("Il2Cpp*Field", descText, StringComparison.Ordinal);

            var sptil017Rule = Assert.Single(driverRules, static r => r.GetProperty("id").GetString() == RuleIds.Sptil017NonPointerBaseConstructor);
            var sptil017Desc = sptil017Rule.GetProperty("shortDescription").GetProperty("text").GetString();
            Assert.NotEqual(RuleIds.Sptil017NonPointerBaseConstructor, sptil017Desc);
            Assert.Contains("DerivedConstructorPointer", sptil017Desc, StringComparison.Ordinal);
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
    public void UnifiedScan_Unbuilt50ProjectViaNuGetAssetsJson_RunsEngineBOffline_WhilePlainNet10AndLegacy41StaySelfGated()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4d_offline_{Guid.NewGuid():N}");
        try
        {
            var fakeNuGetCache = Path.Combine(tempRoot, "nuget_packages");
            var bepCorePkgDir = Path.Combine(fakeNuGetCache, "bepinex.core", "6.0.0-be.71", "lib", "net6.0");
            var bepIl2CppPkgDir = Path.Combine(fakeNuGetCache, "bepinex.unity.il2cpp", "6.0.0-be.71", "lib", "net6.0");
            Directory.CreateDirectory(bepCorePkgDir);
            Directory.CreateDirectory(bepIl2CppPkgDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(bepCorePkgDir, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(bepIl2CppPkgDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var repoDir = Path.Combine(tempRoot, "solution_repo");
            var clientDir = Path.Combine(repoDir, "UnbuiltClientMod");
            var clientObjDir = Path.Combine(clientDir, "obj");
            var helperDir = Path.Combine(repoDir, "PlainHelperLib");
            var legacyDir = Path.Combine(repoDir, "Legacy41Mod");
            Directory.CreateDirectory(clientObjDir);
            Directory.CreateDirectory(helperDir);
            Directory.CreateDirectory(legacyDir);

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
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            // 1. Unbuilt SPT 5.0 client project (no .dll on disk, no --spt5-dir passed, resolved strictly via obj/project.assets.json)
            File.WriteAllText(
                Path.Combine(clientDir, "UnbuiltClientMod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                  </ItemGroup>
                </Project>
                """);

            var escapedNuGetFolder = JsonEncodedText.Encode(fakeNuGetCache + Path.DirectorySeparatorChar).ToString();
            File.WriteAllText(
                Path.Combine(clientObjDir, "project.assets.json"),
                $$"""
                {
                  "version": 3,
                  "packageFolders": {
                    "{{escapedNuGetFolder}}": {}
                  },
                  "targets": {
                    "net10.0": {
                      "BepInEx.Core/6.0.0-be.71": {
                        "compile": {
                          "lib/net6.0/BepInEx.Core.dll": {}
                        }
                      },
                      "BepInEx.Unity.IL2CPP/6.0.0-be.71": {
                        "compile": {
                          "lib/net6.0/BepInEx.Unity.IL2CPP.dll": {}
                        }
                      }
                    }
                  }
                }
                """);

            File.WriteAllText(
                Path.Combine(clientDir, "Plugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;

                namespace UnbuiltClientMod;

                [BepInPlugin("com.author.unbuilt", "Unbuilt", "1.0.0")]
                public sealed class Plugin : BasePlugin
                {
                    public override void Load() { }
                    private void Awake() { } // SPTIL002 caught offline without --spt5-dir or built .dll!
                }
                """);

            // 2. Shared plain net10.0 helper library (zero BepInEx.Unity.IL2CPP reference -> self-gated)
            File.WriteAllText(
                Path.Combine(helperDir, "PlainHelperLib.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(helperDir, "Helper.cs"),
                """
                namespace PlainHelperLib;
                public sealed class Helper { public void Awake() { } }
                """);

            // 3. Unported 4.1 netstandard2.1 project (skipped by Roslyn Engine B to avoid IErrorTypeSymbol cascades)
            File.WriteAllText(
                Path.Combine(legacyDir, "Legacy41Mod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(legacyDir, "Broken41.cs"),
                """
                using Missing41Namespace;
                namespace Legacy41Mod;
                public sealed class Broken41 : NonExistentMonoBase { private void Awake() { } }
                """);

            var slnxPath = Path.Combine(repoDir, "MultiRepo.slnx");
            File.WriteAllText(
                slnxPath,
                """
                <Solution>
                  <Project Path="UnbuiltClientMod/UnbuiltClientMod.csproj" />
                  <Project Path="PlainHelperLib/PlainHelperLib.csproj" />
                  <Project Path="Legacy41Mod/Legacy41Mod.csproj" />
                </Solution>
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(slnxPath, spt5Dir: null);

            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.AssemblyName == "UnbuiltClientMod" &&
                            d.SourceType == "UnbuiltClientMod.Plugin" &&
                            d.SourceMember == "Awake");
            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.UnbuiltProjectAssembly &&
                            d.AssemblyName == "UnbuiltClientMod");

            // Plain net10.0 helper and legacy 4.1 project emit zero Engine B SPTIL* diagnostics
            Assert.DoesNotContain(
                report.Diagnostics,
                static d => d.AssemblyName is "PlainHelperLib" or "Legacy41Mod" &&
                            d.RuleId.StartsWith("SPTIL", StringComparison.Ordinal));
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
    public void UnifiedScan_DirectoryDiscovery_ExcludesChildCsprojFoldersAcrossBothEngines_AndScansUnlistedSpt5DualRepo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave6_scan_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            Directory.CreateDirectory(spt5Core);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            // Part A: Root net10.0 client project with nested child .csproj folders (UIFixes layout: root UIFixes.csproj + child Test/Subproj)
            var parentRepo = Path.Combine(tempRoot, "parent_child_repo");
            var childTestsDir = Path.Combine(parentRepo, "ParentMod.Tests");
            var deepChildDir = Path.Combine(parentRepo, "modules", "ChildAddon");
            Directory.CreateDirectory(childTestsDir);
            Directory.CreateDirectory(deepChildDir);

            File.WriteAllText(
                Path.Combine(parentRepo, "nuget.config"),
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

            var parentCsproj = Path.Combine(parentRepo, "ParentMod.csproj");
            File.WriteAllText(
                parentCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(parentRepo, "ParentPlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ParentMod;

                [BepInPlugin("com.author.parent", "Parent", "1.0.0")]
                public sealed class ParentPlugin : BasePlugin
                {
                    public override void Load() { }
                }
                """);

            // Child 1: skipped test project containing BOTH an Engine A legacy GUID and an Engine B SPTIL002 trap
            File.WriteAllText(
                Path.Combine(childTestsDir, "ParentMod.Tests.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(childTestsDir, "FakeTestPlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ParentMod.Tests;

                [BepInPlugin("com.spt.core", "Test", "1.0.0")]
                public sealed class FakeTestPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Update() { }
                }
                """);

            // Child 2: 2-level nested child .csproj (modules/ChildAddon/ChildAddon.csproj) scanned when ParentMod.csproj is targeted directly
            File.WriteAllText(
                Path.Combine(deepChildDir, "ChildAddon.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(deepChildDir, "ChildPlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ChildAddon;

                [BepInPlugin("com.spt.custom", "Child", "1.0.0")]
                public sealed class ChildPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Awake() { }
                }
                """);

            // Direct scan of ParentMod.csproj must exclude BOTH ParentMod.Tests/** and modules/ChildAddon/**
            var directParentReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(parentCsproj, spt5Root);
            Assert.DoesNotContain(directParentReport.Diagnostics, static d => d.RuleId == RuleIds.LegacySptGuid);
            Assert.DoesNotContain(directParentReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin);

            // Directory scan of parentRepo discovers ParentMod and ChildAddon separately (never attributing ChildPlugin to ParentMod, and skipping ParentMod.Tests)
            var dirParentReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(parentRepo, spt5Root);
            Assert.DoesNotContain(dirParentReport.Diagnostics, static d => d.AssemblyName == "ParentMod.Tests");
            Assert.DoesNotContain(
                dirParentReport.Diagnostics,
                static d => d.AssemblyName == "ParentMod" &&
                            d.RuleId is RuleIds.LegacySptGuid or RuleIds.Sptil002StrandedUnityMessageOnBasePlugin);
            Assert.Single(
                dirParentReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.AssemblyName == "ChildAddon");

            // Part B: Dual-version directory scan with root .sln listing only 4.1 project and unlisted SPT5/DualMod.SPT5.csproj
            var dualRepo = Path.Combine(tempRoot, "dual_scan_repo");
            var legacySrcDir = Path.Combine(dualRepo, "DualMod");
            var dualSpt5Dir = Path.Combine(dualRepo, "SPT5");
            Directory.CreateDirectory(legacySrcDir);
            Directory.CreateDirectory(dualSpt5Dir);

            File.WriteAllText(
                Path.Combine(dualRepo, "DualMod.sln"),
                """
                Microsoft Visual Studio Solution File, Format Version 12.00
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DualMod", "DualMod\DualMod.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                """);
            File.WriteAllText(
                Path.Combine(legacySrcDir, "DualMod.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup><Reference Include="spt-common" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(legacySrcDir, "DualPlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace DualMod;

                [BepInPlugin("com.author.dual", "Dual", "1.0.0")]
                public sealed class DualPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void OnGUI() { } // SPTIL002 caught via EnableDefaultCompileItems=false + ../DualMod/**/*.cs + @(LoaderAssembly)
                }
                """);
            File.WriteAllText(
                Path.Combine(dualSpt5Dir, "DualMod.SPT5.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>DualMod</AssemblyName>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="../DualMod/**/*.cs" />
                    <LoaderAssembly Include="BepInEx.Core;BepInEx.Unity.IL2CPP" />
                    <Reference Include="@(LoaderAssembly)">
                      <HintPath>$(Spt5GameDir)/BepInEx/core/%(Identity).dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            var dualScanReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(dualRepo, spt5Root);
            Assert.DoesNotContain(dualScanReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Contains(
                dualScanReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.SourceType == "DualMod.DualPlugin" &&
                            d.SourceMember == "OnGUI");

            // Part C: Multi-segment wildcard after '**' in <Compile Remove="**/Legacy/*.cs" /> and <Compile Include="features/**/Client/*.cs" />
            //         must NEVER strip intermediate segments and wipe active project .cs files (or over-include Server/*.cs).
            var globRepo = Path.Combine(tempRoot, "glob_compile_repo");
            var legacySubDir = Path.Combine(globRepo, "Patches", "Legacy");
            var featClientDir = Path.Combine(globRepo, "features", "Quests", "Client");
            var featServerDir = Path.Combine(globRepo, "features", "Quests", "Server");
            Directory.CreateDirectory(legacySubDir);
            Directory.CreateDirectory(featClientDir);
            Directory.CreateDirectory(featServerDir);

            File.WriteAllText(
                Path.Combine(globRepo, "nuget.config"),
                File.ReadAllText(Path.Combine(parentRepo, "nuget.config")));

            var globCsproj = Path.Combine(globRepo, "GlobMod.csproj");
            File.WriteAllText(
                globCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.71" />
                    <Compile Remove="**/Legacy/*.cs;features/**" />
                    <Compile Include="features/**/Client/*.cs" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(globRepo, "ActivePlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace GlobMod;

                [BepInPlugin("com.author.glob", "Glob", "1.0.0")]
                public sealed class ActivePlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Start() { } // SPTIL002 MUST still be detected (not wiped by Remove="**/Legacy/*.cs")!
                }
                """);
            File.WriteAllText(
                Path.Combine(legacySubDir, "RemovedOld.cs"),
                """
                namespace GlobMod;
                public static class RemovedOld { public const string Old = "com.spt.core"; }
                """);
            File.WriteAllText(
                Path.Combine(featClientDir, "ClientFeature.cs"),
                """
                namespace GlobMod;
                public static class ClientFeature { public const string Path = "SPT_Data/Client"; }
                """);
            File.WriteAllText(
                Path.Combine(featServerDir, "ServerFeature.cs"),
                """
                namespace GlobMod;
                public static class ServerFeature { public const string Old = "com.spt.singleplayer"; }
                """);

            var globReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(globCsproj, spt5Root);
            Assert.Contains(
                globReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.SourceType == "GlobMod.ActivePlugin" &&
                            d.SourceMember == "Start");
            Assert.Contains(
                globReport.Diagnostics,
                static d => d.RuleId == RuleIds.LegacySptDataPath);
            Assert.DoesNotContain(
                globReport.Diagnostics,
                static d => d.RuleId == RuleIds.LegacySptGuid);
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
    public void UnifiedScan_PreservesSameMethodMultiLineHits_Populates1BasedLineColumnEndLine_RecommendedFix_AndDllOnlyAssemblyPath()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave7_provenance_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "ProvenanceMod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(projDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                    public class Action : Object
                    {
                        public Action(IntPtr p) : base(p) { }
                        public static implicit operator Action(System.Action a) => new Action(IntPtr.Zero);
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                public class CompositeDisposable : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Add = new IntPtr(1);
                    public CompositeDisposable(IntPtr p) : base(p) { }
                    public void AddDisposable(Il2CppSystem.Action a) { _ = NativeMethodInfoPtr_Add; }
                    public T AddDisposable<T>(T d) => d;
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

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
                      <package pattern="SPTushonka.Modules" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "ProvenanceMod.csproj");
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
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            var csFilePath = Path.Combine(projDir, "SameMethodMultiLine.cs");
            const string source =
                "using System;\n" +                                                               // 1
                "namespace ProvenanceMod;\n" +                                                    // 2
                "\n" +                                                                            // 3
                "public static class SameMethodMultiLine\n" +                                     // 4
                "{\n" +                                                                           // 5
                "    public static void Run(CompositeDisposable ui, Action cb, Il2CppSystem.Object obj)\n" + // 6
                "    {\n" +                                                                       // 7
                "        ui.AddDisposable(cb);\n" +                                               // 8
                "        ui.AddDisposable(cb);\n" +                                               // 9
                "        _ = (obj is int) || (obj is int);\n" +                                   // 10
                "        _ = obj\n" +                                                             // 11
                "            is float;\n" +                                                       // 12
                "    }\n" +                                                                       // 13
                "}\n";                                                                            // 14
            File.WriteAllText(csFilePath, source);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Root);

            // 1. UNBUILT_PROJECT_ASSEMBLY must set FilePath to .csproj and keep AssemblyPath null (.dll-only)
            var unbuilt = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            Assert.Null(unbuilt.AssemblyPath);
            Assert.Equal(Path.GetFullPath(csprojPath), unbuilt.FilePath);

            // 2. Same-method multi-line SPTIL014 calls (lines 8 and 9) with identical messages must NEVER collapse
            var addDisposableHits = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil014AddDisposableDelegateBinding)
                .OrderBy(static d => d.Line)
                .ToArray();
            Assert.Equal(2, addDisposableHits.Length);
            Assert.Equal(8, addDisposableHits[0].Line);
            Assert.Equal(9, addDisposableHits[0].Column);
            Assert.Equal(8, addDisposableHits[0].EndLine);
            Assert.Equal(9, addDisposableHits[1].Line);
            Assert.Equal(9, addDisposableHits[1].Column);
            Assert.Equal(9, addDisposableHits[1].EndLine);

            // 3. Same-line distinct-column SPTIL013 hits (line 10) + multi-line span hit (lines 11..12) must all survive
            var castHits = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil013InvalidIl2CppCastOrPattern)
                .OrderBy(static d => d.Line)
                .ThenBy(static d => d.Column)
                .ToArray();
            Assert.Equal(3, castHits.Length);
            Assert.Equal(10, castHits[0].Line);
            Assert.Equal(10, castHits[1].Line);
            Assert.True(castHits[0].Column < castHits[1].Column);
            Assert.Equal(11, castHits[2].Line);
            Assert.Equal(12, castHits[2].EndLine);

            // 4. Every Engine B diagnostic populates RecommendedFix from RuleCatalog, Category, FilePath (.cs), and null AssemblyPath
            var engineBHits = report.Diagnostics.Where(static d => d.RuleId.StartsWith("SPTIL", StringComparison.Ordinal)).ToArray();
            Assert.Equal(5, engineBHits.Length);
            foreach (var hit in engineBHits)
            {
                Assert.Null(hit.AssemblyPath);
                Assert.Equal(Path.GetFullPath(csFilePath), hit.FilePath);
                Assert.False(string.IsNullOrWhiteSpace(hit.RecommendedFix));
                Assert.Equal(
                    RuleCatalog.GetOrCreate(hit.RuleId, hit.Severity, hit.Certainty).DefaultRecommendedFix,
                    hit.RecommendedFix);
                Assert.False(string.IsNullOrWhiteSpace(hit.Category));
                Assert.Equal("ProvenanceMod.SameMethodMultiLine", hit.SourceType);
                Assert.Equal("Run", hit.SourceMember);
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
    public void DirectoryScans_SkipZeroByteAndTruncatedDlls_AndStandaloneExeUtilities_WhileExplicitCorruptDllTargetsExit2()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave10b_corrupt_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var mixedDllDir = Path.Combine(tempRoot, "mixed_dlls");
            var corruptOnlyDir = Path.Combine(tempRoot, "corrupt_only");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(mixedDllDir);
            Directory.CreateDirectory(corruptOnlyDir);

            var spt4Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class LocalGame
                    {
                        public static void ModifySettings() { }
                        public static int smethod_8(int count) => count;
                        public void CreateBotByProfile(int id) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt4Dir, "Assembly-CSharp.dll"), spt4Bytes);

            var spt5Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class LocalGame
                    {
                        public static void ModifySettings() { }
                        public static int ModifyBossWaveSettings(int count) => count;
                        public void CreateBotByProfile(int id) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), spt5Bytes);

            var validModDll = SyntheticAssemblyCompiler.WriteAssembly(
                mixedDllDir,
                "Valid41Mod",
                """
                using EFT;
                namespace Valid41Mod;
                public static class Caller
                {
                    public static int Invoke() => LocalGame.smethod_8(1);
                }
                """,
                [spt4Bytes]);
            var validModBytes = File.ReadAllBytes(validModDll);

            var zeroByteDll = Path.Combine(mixedDllDir, "ZeroByte.dll");
            var truncHeaderDll = Path.Combine(mixedDllDir, "TruncHeader.dll");
            var truncMidDll = Path.Combine(mixedDllDir, "TruncMid.dll");
            var truncTailDll = Path.Combine(mixedDllDir, "TruncTail.dll");
            File.WriteAllBytes(zeroByteDll, []);
            File.WriteAllBytes(truncHeaderDll, validModBytes[..48]);
            File.WriteAllBytes(truncMidDll, validModBytes[..(validModBytes.Length / 2)]);
            File.WriteAllBytes(truncTailDll, validModBytes[..^16]);

            File.WriteAllBytes(Path.Combine(corruptOnlyDir, "OnlyZero.dll"), []);
            File.WriteAllBytes(Path.Combine(corruptOnlyDir, "OnlyTrunc.dll"), validModBytes[..128]);

            // 1. HasEcma335Metadata returns false (without throwing) on 0-byte/truncated .dlls and true on Valid41Mod.dll
            Assert.True(SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.HasEcma335Metadata(validModDll));
            Assert.False(SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.HasEcma335Metadata(zeroByteDll));
            Assert.False(SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.HasEcma335Metadata(truncHeaderDll));
            Assert.False(SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.HasEcma335Metadata(truncMidDll));
            Assert.False(SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.HasEcma335Metadata(truncTailDll));

            // 2. Directory scans across scan, check-patches, diff-api, and map-symbols skip corrupt .dlls and process Valid41Mod.dll
            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, mixedDllDir, "--spt5-dir", spt5Root, "--format", "json", "--fail-on", "none"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var scanned = doc.RootElement.GetProperty("scannedAssemblies").EnumerateArray().Select(static e => e.GetString()!).ToArray();
                Assert.Equal([Path.GetFullPath(validModDll)], scanned);
            }

            using (var mapOut = new StringWriter())
            using (var mapErr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["map-symbols", mixedDllDir, "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root, "--format", "json"],
                    mapOut,
                    mapErr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(mapErr.ToString());
                using var doc = JsonDocument.Parse(mapOut.ToString());
                var entries = doc.RootElement.GetProperty("entries").EnumerateArray().ToArray();
                Assert.Contains(
                    entries,
                    static e => e.GetProperty("sourceMethod").GetString() == "smethod_8" &&
                                e.GetProperty("bestMatch").GetProperty("targetMethod").GetString() == "ModifyBossWaveSettings");
            }

            // 3. Explicit single-file corrupt .dll targets and corrupt-only directories exit 2 across all 4 commands
            foreach (var badTarget in new[] { zeroByteDll, truncMidDll, corruptOnlyDir })
            {
                foreach (var args in new[]
                         {
                             new[] { "scan", badTarget, "--spt5-dir", spt5Root, "--format", "json" },
                             new[] { "check-patches", badTarget, "--spt5-dir", spt5Root, "--format", "json" },
                             new[] { "diff-api", badTarget, "--spt5-dir", spt5Root, "--format", "json" },
                             new[] { "map-symbols", badTarget, "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root, "--format", "json" },
                         })
                {
                    using var stdout = new StringWriter();
                    using var stderr = new StringWriter();
                    var exit = CliRunner.Run(args, stdout, stderr, getEnvironmentVariable: static _ => null);
                    Assert.Equal(2, exit);
                    Assert.NotEmpty(stderr.ToString());
                }
            }

            // 4. Unified scan on a repo directory skips standalone Exe utility projects and 0-byte bin/ output .dlls
            var repoDir = Path.Combine(tempRoot, "hybrid_repo");
            var clientDir = Path.Combine(repoDir, "ClientMod");
            var clientBinDir = Path.Combine(clientDir, "bin", "Debug", "net10.0");
            var nukerDir = Path.Combine(repoDir, "AssetNuker");
            Directory.CreateDirectory(clientBinDir);
            Directory.CreateDirectory(nukerDir);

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

            var clientCsproj = Path.Combine(clientDir, "ClientMod.csproj");
            File.WriteAllText(
                clientCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllBytes(Path.Combine(clientBinDir, "ClientMod.dll"), []);

            File.WriteAllText(
                Path.Combine(nukerDir, "AssetNuker.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="AssetsTools.NET" Version="3.0.0" />
                  </ItemGroup>
                </Project>
                """);

            var repoReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(repoDir, spt5Root);
            Assert.Equal([Path.GetFullPath(clientCsproj)], repoReport.ScannedAssemblies);
            Assert.DoesNotContain(repoReport.Diagnostics, static d => d.AssemblyName == "AssetNuker");
            Assert.DoesNotContain(repoReport.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            var unbuiltClient = Assert.Single(repoReport.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            Assert.Equal("ClientMod", unbuiltClient.AssemblyName);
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
    public void UnifiedScan_GameClassAttributeStubs_InjectedForGameLibsAndAnalyzerOnlyAssets_WithZeroFalsePositives()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_gameclass_cli_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "SPT5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr pointer) { }
                        public IntPtr Pointer => IntPtr.Zero;
                    }
                }
                namespace Il2CppInterop.Runtime.Injection
                {
                    public static class ClassInjector
                    {
                        public static IntPtr DerivedConstructorPointer<T>() => IntPtr.Zero;
                        public static void DerivedConstructorBody(object obj) { }
                        public static void InvokeBaseConstructor(object obj, params object[] args) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine
                {
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                    public class Component : Object
                    {
                        public Component(IntPtr ptr) : base(ptr) { }
                    }
                    public class Behaviour : Component
                    {
                        public Behaviour(IntPtr ptr) : base(ptr) { }
                    }
                    public class MonoBehaviour : Behaviour
                    {
                        public MonoBehaviour(IntPtr ptr) : base(ptr) { }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.CoreModule.dll"), unityBytes);

            const string gameClassModSource = """
                using System;
                using System.Collections.Generic;
                using Il2CppInterop.Runtime.Injection;
                using SPTushonka.GameClasses;
                using UnityEngine;

                namespace GameClassMod;

                [GameClass]
                public partial class CustomItem : MonoBehaviour
                {
                    [GameField("CustomName")]
                    public partial string Label { get; set; }

                    [GameComponent("CustomComp")]
                    public partial CustomBehaviour Attached { get; set; }
                }

                [GameClass]
                public partial class CustomBehaviour : MonoBehaviour
                {
                    public void HandleItem(CustomItem item) { }
                    private System.Threading.Tasks.Task Update() => System.Threading.Tasks.Task.CompletedTask;
                }

                public sealed class ManualChild : CustomItem
                {
                    public ManualChild(IntPtr ptr) : base(ptr) { }
                    public ManualChild()
                        : base(ClassInjector.DerivedConstructorPointer<ManualChild>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }
                """;

            const string validNuGetConfig = """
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
                """;

            // Case A: Direct EscapeFromTushonka.GameLibs in .csproj -> stubs injected, 0 SPTIL010/011/017/020 FPs, SPTIL012 still fires on Update(List<int>)
            var caseADir = Path.Combine(tempRoot, "caseA_gamelibs");
            Directory.CreateDirectory(caseADir);
            File.WriteAllText(Path.Combine(caseADir, "nuget.config"), validNuGetConfig);
            var caseACsproj = Path.Combine(caseADir, "GameLibsMod.csproj");
            File.WriteAllText(
                caseACsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(caseADir, "GameClassMod.cs"), gameClassModSource);

            var caseAReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(caseACsproj, spt5Root);
            Assert.DoesNotContain(caseAReport.Diagnostics, static d => d.RuleId is "SPTIL010" or "SPTIL011" or "SPTIL017" or "SPTIL020");
            var caseA012 = Assert.Single(caseAReport.Diagnostics, static d => d.RuleId == "SPTIL012");
            Assert.Contains("CustomBehaviour.Update", caseA012.Message, StringComparison.Ordinal);

            // Case B: Analyzer-only SPTushonka.Analyzers.IL2CPP present strictly in obj/project.assets.json (no "compile" group, not in .csproj)
            var caseBDir = Path.Combine(tempRoot, "caseB_assets_only");
            var caseBObjDir = Path.Combine(caseBDir, "obj");
            Directory.CreateDirectory(caseBObjDir);
            File.WriteAllText(Path.Combine(caseBDir, "nuget.config"), validNuGetConfig);
            var caseBCsproj = Path.Combine(caseBDir, "AssetsOnlyMod.csproj");
            File.WriteAllText(
                caseBCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(caseBObjDir, "project.assets.json"),
                """
                {
                  "version": 3,
                  "targets": {
                    "net10.0": {
                      "SPTushonka.Analyzers.IL2CPP/1.3.5.1-48982.6": {
                        "type": "package"
                      }
                    }
                  },
                  "libraries": {
                    "SPTushonka.Analyzers.IL2CPP/1.3.5.1-48982.6": {
                      "type": "package",
                      "files": [
                        "analyzers/dotnet/cs/SPTushonka.Analyzers.IL2CPP.dll"
                      ]
                    }
                  }
                }
                """);
            File.WriteAllText(Path.Combine(caseBDir, "GameClassMod.cs"), gameClassModSource);

            var caseBReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(caseBCsproj, spt5Root);
            Assert.DoesNotContain(caseBReport.Diagnostics, static d => d.RuleId is "SPTIL010" or "SPTIL011" or "SPTIL017" or "SPTIL020");
            var caseB012 = Assert.Single(caseBReport.Diagnostics, static d => d.RuleId == "SPTIL012");
            Assert.Contains("CustomBehaviour.Update", caseB012.Message, StringComparison.Ordinal);

            // Case C: Negative control — project references neither GameLibs nor SPTushonka.Analyzers.IL2CPP -> stubs NOT injected, SPTIL010 fires
            var caseCDir = Path.Combine(tempRoot, "caseC_no_analyzers");
            Directory.CreateDirectory(caseCDir);
            File.WriteAllText(Path.Combine(caseCDir, "nuget.config"), validNuGetConfig);
            var caseCCsproj = Path.Combine(caseCDir, "NoAnalyzersMod.csproj");
            File.WriteAllText(
                caseCCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(caseCDir, "GameClassMod.cs"), gameClassModSource);

            var caseCReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(caseCCsproj, spt5Root);
            Assert.Contains(caseCReport.Diagnostics, static d => d.RuleId == "SPTIL010");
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
    public void UnifiedScan_ForcesFullCoexistenceMode_FiringAllTenDeferredRulesEvenWithInjectedGameClassAttributeStubs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_clifull_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "SPT5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var spt5Plugins = Path.Combine(spt5Root, "BepInEx", "plugins", "sptushonka");
            var projDir = Path.Combine(tempRoot, "CliFullMod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(spt5Plugins);
            Directory.CreateDirectory(projDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }
                    public abstract class BaseUnityPlugin { }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type declaringType, string methodName) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public class HarmonyTranspiler : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);

            var il2cppCommonBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Common",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
                    public class InlinedIntoAttribute : Attribute
                    {
                        public readonly string[] Callers;
                        public readonly int Count;
                        public readonly int DirectCalls;
                        public readonly string? ForwardsTo;
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo)
                        {
                            Callers = callers;
                            Count = count;
                            DirectCalls = directCalls;
                            ForwardsTo = forwardsTo;
                        }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Common.dll"), il2cppCommonBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr pointer) { }
                        public IntPtr Pointer => IntPtr.Zero;
                    }
                }
                namespace Il2CppInterop.Runtime.Injection
                {
                    public static class ClassInjector
                    {
                        public static IntPtr DerivedConstructorPointer<T>() => IntPtr.Zero;
                        public static void DerivedConstructorBody(object obj) { }
                        public static void InvokeBaseConstructor(object obj, params object[] args) { }
                    }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr pointer) : base(pointer) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine
                {
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                    public class Component : Object
                    {
                        public Component(IntPtr ptr) : base(ptr) { }
                    }
                    public class Behaviour : Component
                    {
                        public Behaviour(IntPtr ptr) : base(ptr) { }
                    }
                    public class MonoBehaviour : Behaviour
                    {
                        public MonoBehaviour(IntPtr ptr) : base(ptr) { }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.CoreModule.dll"), unityBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                namespace EFT
                {
                    public class NativeCtorItem : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr__ctor = new IntPtr(1);
                        public NativeCtorItem(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr__ctor;
                        public NativeCtorItem(int id) : base(IntPtr.Zero) => _ = id;
                    }
                    public class Player : UnityEngine.MonoBehaviour
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Init = new IntPtr(1);
                        public Player(IntPtr ptr) : base(ptr) { }
                        public void Init() => _ = NativeMethodInfoPtr_Init;

                        [InlinedInto(new[] { "EFT.Player.Update" }, 2, 0, null)]
                        public void InlinedCheck() { }

                        public void GenericStep<T>(T item) => _ = item;
                    }
                }
                """,
                [il2cppCommonBytes, il2cppRuntimeBytes, unityBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

            var sptReflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "spt-reflection",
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
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                namespace SPTushonka.Reflection.Il2Cpp
                {
                    public static class MainThread
                    {
                        public static Il2CppThreadScope AttachToIl2Cpp() => default;
                        public readonly struct Il2CppThreadScope : IDisposable
                        {
                            public void Dispose() { }
                        }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Plugins, "spt-reflection.dll"), sptReflectionBytes);

            File.WriteAllText(
                Path.Combine(projDir, "nuget.config"),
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

            var csprojPath = Path.Combine(projDir, "CliFullMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <SptIl2CppDoctorCoexistenceMode>defer</SptIl2CppDoctorCoexistenceMode>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Analyzers.IL2CPP" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "AllDeferredTriggers.cs"),
                """
                using System;
                using System.Collections.Generic;
                using System.Reflection;
                using BepInEx;
                using EFT;
                using HarmonyLib;
                using Il2CppInterop.Runtime.Injection;
                using SPTushonka.GameClasses;
                using SPTushonka.Reflection.Il2Cpp;
                using SPTushonka.Reflection.Patching;
                using UnityEngine;

                namespace CliFullMod;

                [GameClass]
                public partial class CleanGeneratedClass : MonoBehaviour
                {
                    [GameField]
                    public partial string Label { get; set; }
                }

                // SPTIL001
                [BepInPlugin("com.author.clifull", "CliFull", "1.0.0")]
                public sealed class MonoPlugin : BaseUnityPlugin { }

                // SPTIL004
                [HarmonyPatch(typeof(Player), nameof(Player.Init))]
                public static class TranspilerPatch
                {
                    [HarmonyTranspiler]
                    public static IEnumerable<object> Transpiler(IEnumerable<object> instructions) => instructions;
                }

                // SPTIL005 + SPTIL006
                public sealed class FieldAndResultPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

                    [PatchPostfix]
                    private static void Postfix(int ___hidden, int __result)
                    {
                        _ = ___hidden;
                        _ = __result;
                    }
                }

                // SPTIL008
                public sealed class InlinedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.InlinedCheck));

                    [PatchPrefix]
                    private static bool Prefix() => true;
                }

                // SPTIL009
                public sealed class GenericPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.GenericStep));

                    [PatchPrefix]
                    private static bool Prefix() => true;
                }

                // SPTIL010
                public sealed class MissingIntPtrComponent : MonoBehaviour { }

                // SPTIL011 + SPTIL020
                public sealed class MissingBodyAndBaseCtor : NativeCtorItem
                {
                    public MissingBodyAndBaseCtor(IntPtr ptr) : base(ptr) { }

                    public MissingBodyAndBaseCtor(int id)
                        : base(ClassInjector.DerivedConstructorPointer<MissingBodyAndBaseCtor>())
                    {
                        _ = id;
                    }
                }

                // SPTIL019
                public static class WorkerLeak
                {
                    public static void Leak()
                    {
                        MainThread.AttachToIl2Cpp();
                    }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Root);
            var emittedIds = report.Diagnostics.Select(static d => d.RuleId).ToHashSet(StringComparer.Ordinal);

            string[] expectedTenDeferredRules =
            [
                "SPTIL001",
                "SPTIL004",
                "SPTIL005",
                "SPTIL006",
                "SPTIL008",
                "SPTIL009",
                "SPTIL010",
                "SPTIL011",
                "SPTIL019",
                "SPTIL020",
            ];

            foreach (var ruleId in expectedTenDeferredRules)
            {
                Assert.Contains(ruleId, emittedIds);
            }

            // [GameClass] CleanGeneratedClass itself still produces zero SPTIL010 hits (only MissingIntPtrComponent fires SPTIL010)
            var sptil010Hits = report.Diagnostics.Where(static d => d.RuleId == "SPTIL010").ToArray();
            var single010 = Assert.Single(sptil010Hits);
            Assert.Contains("MissingIntPtrComponent", single010.Message, StringComparison.Ordinal);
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
    public void UnifiedScan_CliFullFidelityGuard_RetainsAllSixNarrowedRulesSubsetsDespiteGameClassStubsAndDeferProperty()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_narrow_cli_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var spt5Plugins = Path.Combine(spt5Root, "BepInEx", "plugins", "spt");
            var projDir = Path.Combine(tempRoot, "CliNarrowMod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(spt5Plugins);
            Directory.CreateDirectory(projDir);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? PropertyGetter(Type type, string name) => type.GetProperty(name)?.GetGetMethod(true);
                        public static FieldInfo? Field(Type type, string name) => type.GetField(name);
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);

            var il2cppCommonBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Common",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All, Inherited = false)]
                    public sealed class OriginalNameAttribute : Attribute
                    {
                        public OriginalNameAttribute(string asm, string ns, string name) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Common.dll"), il2cppCommonBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr pointer) { }
                        public IntPtr Pointer => IntPtr.Zero;
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public abstract class Il2CppArrayBase<T> : Il2CppObjectBase
                    {
                        protected Il2CppArrayBase(IntPtr pointer) : base(pointer) { }
                    }
                    public sealed class Il2CppStructArray<T> : Il2CppArrayBase<T> where T : unmanaged
                    {
                        public Il2CppStructArray(IntPtr pointer) : base(pointer) { }
                    }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr pointer) : base(pointer) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class GrenadeFactory : Il2CppSystem.Object
                    {
                        public GrenadeFactory(IntPtr ptr) : base(ptr) { }
                        public GrenadeFactory() : base(IntPtr.Zero) { }
                    }

                    [OriginalName("Assembly-CSharp.dll", "EFT", "GameWorld")]
                    public class GameWorld : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_SomeField = new IntPtr(1);
                        private static readonly IntPtr NativeFieldOffset_SomeField = new IntPtr(2);
                        public GameWorld(IntPtr ptr) : base(ptr) { }
                        public int SomeField
                        {
                            get { _ = NativeFieldInfoPtr_SomeField; _ = NativeFieldOffset_SomeField; return 1; }
                        }
                    }

                    public class GenericContainer<T> : Il2CppSystem.Object
                    {
                        public GenericContainer(IntPtr ptr) : base(ptr) { }
                    }
                }

                namespace EFT.InventoryLogic
                {
                    public interface IContainerResizeResult : IIl2CppObjectBase { }
                    public struct NoContainerResizeResult : IContainerResizeResult { public int Code; }

                    public class ItemTemplate : Il2CppSystem.Object
                    {
                        public ItemTemplate(IntPtr ptr) : base(ptr) { }
                    }
                }
                """,
                [il2cppCommonBytes, il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

            var sptReflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "spt-reflection",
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
            File.WriteAllBytes(Path.Combine(spt5Plugins, "spt-reflection.dll"), sptReflectionBytes);

            var csprojPath = Path.Combine(projDir, "CliNarrowMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <SptIl2CppDoctorCoexistenceMode>defer</SptIl2CppDoctorCoexistenceMode>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Analyzers.IL2CPP" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "AllSixUpstreamCoveredSubsets.cs"),
                """
                using System;
                using System.Reflection;
                using System.Text.Json;
                using EFT;
                using EFT.InventoryLogic;
                using HarmonyLib;
                using Il2CppInterop.Runtime.InteropTypes.Arrays;
                using SPTushonka.GameClasses;
                using SPTushonka.Reflection.Patching;

                namespace CliNarrowMod;

                // Forces GameClassAttribute stub usage so detection signal is undeniably present in compilation
                [GameClass]
                public partial class ActiveGameClass : GrenadeFactory { }

                // 1. SPTIL007 upstream-covered subset: generated IL2CPP field accessor (SPT0010)
                public sealed class FieldAccessorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.PropertyGetter(typeof(GameWorld), nameof(GameWorld.SomeField));

                    [PatchPrefix]
                    private static bool Prefix() => true;
                }

                // 2. SPTIL013 upstream-covered subsets: generic IL2CPP, Il2CppArrayBase, interface -> IL2CPP struct (SPT0101/0102)
                public static class NarrowedCasts
                {
                    public static void Run(Il2CppSystem.Object obj, IContainerResizeResult iface)
                    {
                        if (obj is GenericContainer<GameWorld> gc) { _ = gc; }
                        if (obj is Il2CppStructArray<byte> bytes) { _ = bytes; }
                        if (iface is NoContainerResizeResult res) { _ = res; }
                    }
                }

                // 3. SPTIL016 upstream-covered subset: ItemTemplate plain field (SPT0302)
                public sealed class CustomItemTemplate : ItemTemplate
                {
                    public CustomItemTemplate(IntPtr ptr) : base(ptr) { }
                    public int CustomSlots;
                }

                // 4. SPTIL017 upstream-covered subset: non-UnityEngine.Object NonIntPtrBaseConstructor (SPT0305)
                public sealed class NonUnityBadBaseCtor : GrenadeFactory
                {
                    public NonUnityBadBaseCtor(IntPtr ptr) : base(ptr) { }
                    public NonUnityBadBaseCtor() : base() { }
                }

                // 5. SPTIL018 upstream-covered subset: System.Text.Json.JsonSerializer (SPT0105)
                public static class SystemTextJsonCall
                {
                    public static string Dump(GameWorld gw) => JsonSerializer.Serialize(gw);
                }

                // 6. SPTIL021 upstream-covered subsets: AccessTools.Field & System.Type.GetField (SPT0008)
                public static class SingleFieldReflectionCalls
                {
                    public static void Probe()
                    {
                        _ = AccessTools.Field(typeof(GameWorld), "SomeField");
                        _ = typeof(GameWorld).GetField("SomeField");
                    }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Root);

            var sptil007 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL007").ToArray();
            var sptil013 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL013").ToArray();
            var sptil016 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL016").ToArray();
            var sptil017 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL017").ToArray();
            var sptil018 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL018").ToArray();
            var sptil021 = report.Diagnostics.Where(static d => d.RuleId == "SPTIL021").ToArray();

            Assert.Contains(sptil007, static d => d.Message.Contains("field accessor", StringComparison.Ordinal));
            Assert.Equal(3, sptil013.Length);
            Assert.Contains(sptil016, static d => d.Message.Contains("CustomItemTemplate.CustomSlots", StringComparison.Ordinal));
            Assert.Contains(sptil017, static d => d.Message.Contains("NonUnityBadBaseCtor()", StringComparison.Ordinal));
            Assert.Contains(sptil018, static d => d.Message.Contains("System.Text.Json", StringComparison.Ordinal));
            Assert.Equal(2, sptil021.Length);
            Assert.Contains(sptil021, static d => d.Message.Contains("AccessTools.Field", StringComparison.Ordinal));
            Assert.Contains(sptil021, static d => d.Message.Contains("Type.GetField", StringComparison.Ordinal));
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
    public void UnifiedScan_NewtonsoftIdentityDedup_AndProjectAssetsPrecedenceOverStaleLocalSptushonkaDlls()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_refs_identity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "SPT5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var spt5Plugins = Path.Combine(spt5Root, "BepInEx", "plugins", "sptushonka");
            var nugetRoot = Path.Combine(tempRoot, "nuget-cache");
            var projDir = Path.Combine(tempRoot, "RefPrecedenceMod");
            var objDir = Path.Combine(projDir, "obj");

            var gameLibsDir = Path.Combine(nugetRoot, "escapefromtushonka.gamelibs", "1.3.5.1-48982.7", "ref", "net10.0");
            var managedJsonDir = Path.Combine(nugetRoot, "newtonsoft.json", "13.0.3", "lib", "net6.0");
            var sptModulesDir = Path.Combine(nugetRoot, "sptushonka.modules", "5.0.0-pre.202612152000", "lib", "net10.0");
            var bepIl2CppDir = Path.Combine(nugetRoot, "bepinex.unity.il2cpp", "6.0.0-be.86", "lib", "net10.0");
            var il2cppRtDir = Path.Combine(nugetRoot, "il2cppinterop.runtime", "1.6.25", "lib", "net10.0");
            var il2cppCommonDir = Path.Combine(nugetRoot, "il2cppinterop.common", "1.6.25", "lib", "netstandard2.0");

            foreach (var dir in new[]
                     {
                         spt5Core, spt5Interop, spt5Plugins, projDir, objDir,
                         gameLibsDir, managedJsonDir, sptModulesDir, bepIl2CppDir, il2cppRtDir, il2cppCommonDir,
                     })
            {
                Directory.CreateDirectory(dir);
            }

            var il2cppCommonBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Common",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Method)]
                    public sealed class FieldAccessorAttribute : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Common.dll"), il2cppCommonBytes);
            File.WriteAllBytes(Path.Combine(il2cppCommonDir, "Il2CppInterop.Common.dll"), il2cppCommonBytes);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr pointer) { }
                    }
                }
                namespace Il2CppSystem
                {
                    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Object(IntPtr pointer) : base(pointer) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(il2cppRtDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(bepIl2CppDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            // 1. Hollowed GameLibs Assembly-CSharp.dll ([FieldAccessor] with ZERO NativeFieldInfoPtr_*)
            var gameLibsAsmBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;

                namespace EFT
                {
                    public class Player : Il2CppSystem.Object
                    {
                        public Player(IntPtr ptr) : base(ptr) { }
                        public void Init() { }

                        [FieldAccessor]
                        public string ProfileId { get => ""; set { } }
                    }
                }
                """,
                [il2cppCommonBytes, il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(gameLibsDir, "Assembly-CSharp.dll"), gameLibsAsmBytes);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), gameLibsAsmBytes);

            // 2. IL2CPP Newtonsoft.Json.dll (references Il2CppInterop.Runtime, defines Il2CppNewtonsoft.Json.*)
            var il2cppNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                """
                using System;
                namespace Il2CppNewtonsoft.Json
                {
                    public class JsonConvert : Il2CppSystem.Object
                    {
                        public JsonConvert(IntPtr ptr) : base(ptr) { }
                        public static string SerializeObject(object? value) => "";
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(gameLibsDir, "Newtonsoft.Json.dll"), il2cppNewtonsoftBytes);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Newtonsoft.Json.dll"), il2cppNewtonsoftBytes);

            // 3. Managed NuGet Newtonsoft.Json.dll (same filename, does NOT reference Il2CppInterop.Runtime, defines Newtonsoft.Json.JsonConvert)
            var managedNewtonsoftBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Newtonsoft.Json",
                """
                namespace Newtonsoft.Json
                {
                    public static class JsonConvert
                    {
                        public static string SerializeObject(object? value) => "";
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(managedJsonDir, "Newtonsoft.Json.dll"), managedNewtonsoftBytes);

            // 4. Stale local SPTushonka.Reflection.dll in --spt5-dir (OMITS PatchReverseAttribute -> would cause false SPTIL004!)
            var staleSptReflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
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
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(spt5Plugins, "SPTushonka.Reflection.dll"), staleSptReflectionBytes);

            // 5. Fresh NuGet SPTushonka.Reflection.dll in project.assets.json (INCLUDES PatchReverseAttribute -> valid!)
            var freshSptReflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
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
                    public sealed class PatchPostfixAttribute : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchReverseAttribute : Attribute { }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(sptModulesDir, "SPTushonka.Reflection.dll"), freshSptReflectionBytes);

            // Write project.assets.json listing GameLibs Newtonsoft.Json BEFORE managed Newtonsoft.Json (reproducing filename-shadow bug)
            var escapedNugetRoot = nugetRoot.Replace("\\", "\\\\", StringComparison.Ordinal);
            File.WriteAllText(
                Path.Combine(objDir, "project.assets.json"),
                $$"""
                {
                  "version": 3,
                  "targets": {
                    "net10.0": {
                      "EscapeFromTushonka.GameLibs/1.3.5.1-48982.7": {
                        "compile": {
                          "ref/net10.0/Assembly-CSharp.dll": {},
                          "ref/net10.0/Newtonsoft.Json.dll": {}
                        }
                      },
                      "Newtonsoft.Json/13.0.3": {
                        "compile": {
                          "lib/net6.0/Newtonsoft.Json.dll": {}
                        }
                      },
                      "SPTushonka.Modules/5.0.0-pre.202612152000": {
                        "compile": {
                          "lib/net10.0/SPTushonka.Reflection.dll": {}
                        }
                      },
                      "BepInEx.Unity.IL2CPP/6.0.0-be.86": {
                        "compile": {
                          "lib/net10.0/BepInEx.Unity.IL2CPP.dll": {}
                        }
                      },
                      "Il2CppInterop.Runtime/1.6.25": {
                        "compile": {
                          "lib/net10.0/Il2CppInterop.Runtime.dll": {}
                        }
                      },
                      "Il2CppInterop.Common/1.6.25": {
                        "compile": {
                          "lib/netstandard2.0/Il2CppInterop.Common.dll": {}
                        }
                      }
                    }
                  },
                  "packageFolders": {
                    "{{escapedNugetRoot}}": {}
                  }
                }
                """);

            File.WriteAllText(
                Path.Combine(projDir, "nuget.config"),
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

            var csprojPath = Path.Combine(projDir, "RefPrecedenceMod.csproj");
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
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "Cases.cs"),
                """
                using System.Reflection;
                using EFT;
                using Newtonsoft.Json;
                using SPTushonka.Reflection.Patching;

                namespace RefPrecedenceMod;

                public static class JsonProbe
                {
                    public static string Dump(Player player) => JsonConvert.SerializeObject(player);
                }

                public sealed class ValidReversePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

                    [PatchReverse]
                    private static void ReverseInit(Player instance) { }
                }

                public sealed class HollowedFieldAccessorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        typeof(Player).GetProperty(nameof(Player.ProfileId))?.GetGetMethod();

                    [PatchPostfix]
                    private static void Postfix() { }
                }
                """);

            // A. Degraded scan (no --spt5-dir): managed Newtonsoft.Json loads alongside GameLibs Newtonsoft.Json -> SPTIL018 fires,
            //    [FieldAccessor] fires SPTIL007, and [PatchReverse] emits ZERO SPTIL004!
            var degradedReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: null);
            Assert.Contains(degradedReport.Diagnostics, static d => d.RuleId == "SPTIL018" && d.Message.Contains("Newtonsoft.Json", StringComparison.Ordinal));
            Assert.Contains(degradedReport.Diagnostics, static d => d.RuleId == "SPTIL007" && d.Message.Contains("get_ProfileId", StringComparison.Ordinal));
            Assert.DoesNotContain(degradedReport.Diagnostics, static d => d.RuleId == "SPTIL004");

            // B. --spt5-dir scan with stale local SPTushonka.Reflection.dll: project.assets.json wins over stale local DLL ->
            //    ZERO false SPTIL004 on [PatchReverse], AND managed Newtonsoft.Json still loads -> SPTIL018 fires!
            var spt5Report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            Assert.Contains(spt5Report.Diagnostics, static d => d.RuleId == "SPTIL018" && d.Message.Contains("Newtonsoft.Json", StringComparison.Ordinal));
            Assert.Contains(spt5Report.Diagnostics, static d => d.RuleId == "SPTIL007" && d.Message.Contains("get_ProfileId", StringComparison.Ordinal));
            Assert.DoesNotContain(spt5Report.Diagnostics, static d => d.RuleId == "SPTIL004");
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
    public void CompiledIlTrapAnalyzer_DetectsSptil023OnStandaloneDll_ExcludesSptReflection_AndSkipsDuplicatesWhenRoslynRuns()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil023_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var modRepo = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(modRepo, "TaskAwaitMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppTaskBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using System.Runtime.CompilerServices;

                namespace Il2CppSystem.Runtime.CompilerServices
                {
                    public sealed class TaskAwaiter : INotifyCompletion
                    {
                        public bool IsCompleted => true;
                        public void OnCompleted(System.Action continuation) => continuation();
                        public void GetResult() { }
                    }

                    public sealed class TaskAwaiter<TResult> : INotifyCompletion
                    {
                        public bool IsCompleted => true;
                        public void OnCompleted(System.Action continuation) => continuation();
                        public TResult GetResult() => default!;
                    }

                    public sealed class ConfiguredTaskAwaitable
                    {
                        public ConfiguredTaskAwaiter GetAwaiter() => new();
                        public sealed class ConfiguredTaskAwaiter : INotifyCompletion
                        {
                            public bool IsCompleted => true;
                            public void OnCompleted(System.Action continuation) => continuation();
                            public void GetResult() { }
                        }
                    }

                    public sealed class ConfiguredTaskAwaitable<TResult>
                    {
                        public ConfiguredTaskAwaiter GetAwaiter() => new();
                        public sealed class ConfiguredTaskAwaiter : INotifyCompletion
                        {
                            public bool IsCompleted => true;
                            public void OnCompleted(System.Action continuation) => continuation();
                            public TResult GetResult() => default!;
                        }
                    }
                }

                namespace Il2CppSystem.Threading.Tasks
                {
                    public class Task
                    {
                        public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => new();
                        public Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable ConfigureAwait(bool c) => new();
                    }

                    public class Task<TResult> : Task
                    {
                        public new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter<TResult> GetAwaiter() => new();
                        public new Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable<TResult> ConfigureAwait(bool c) => new();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Il2Cppmscorlib.dll"), il2cppTaskBytes);

            var sptReflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                using System.Threading.Tasks;

                namespace SPTushonka.Reflection.Il2Cpp
                {
                    public static class Il2CppTaskExtensions
                    {
                        public static async Task AsManaged(this Il2CppSystem.Threading.Tasks.Task task)
                        {
                            await task;
                        }

                        public static async Task<T> AsManaged<T>(this Il2CppSystem.Threading.Tasks.Task<T> task)
                        {
                            return await task;
                        }
                    }
                }
                """,
                [il2cppTaskBytes]);
            var sptReflectionPath = Path.Combine(spt5Core, "SPTushonka.Reflection.dll");
            File.WriteAllBytes(sptReflectionPath, sptReflectionBytes);

            const string modSource = """
                using System.Threading.Tasks;
                using SPTushonka.Reflection.Il2Cpp;

                namespace CompiledAwaitMod;

                public static class NetworkHelper
                {
                    public static async Task BareUntyped(Il2CppSystem.Threading.Tasks.Task t) => await t;
                    public static async Task<int> BareGeneric(Il2CppSystem.Threading.Tasks.Task<int> t) => await t;
                    public static async Task BareConfigured(Il2CppSystem.Threading.Tasks.Task t) => await t.ConfigureAwait(false);
                    public static async Task SafeManaged(Il2CppSystem.Threading.Tasks.Task t)
                    {
                        await t.AsManaged();
                        await Task.CompletedTask;
                    }

                    public static void SyncGetResult(Il2CppSystem.Threading.Tasks.Task t)
                    {
                        t.GetAwaiter().GetResult();
                    }
                }
                """;

            var modDllPath = Path.Combine(binDir, "TaskAwaitMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "TaskAwaitMod",
                modSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppTaskBytes, sptReflectionBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            // 1. Standalone .dll scan catches all 3 bare awaits and normalizes async state machines to enclosing methods
            var dllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: null);
            var dllHits = dllReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil023BareAwaitOnIl2CppTask).ToArray();
            Assert.Equal(3, dllHits.Length);
            Assert.Contains(dllHits, static d => d.SourceType == "CompiledAwaitMod.NetworkHelper" && d.SourceMember == "BareUntyped");
            Assert.Contains(dllHits, static d => d.SourceType == "CompiledAwaitMod.NetworkHelper" && d.SourceMember == "BareGeneric");
            Assert.Contains(dllHits, static d => d.SourceType == "CompiledAwaitMod.NetworkHelper" && d.SourceMember == "BareConfigured");
            Assert.DoesNotContain(dllHits, static d => d.SourceMember == "SafeManaged");
            Assert.DoesNotContain(dllHits, static d => d.SourceMember == "SyncGetResult");
            Assert.All(dllHits, static d =>
            {
                Assert.NotNull(d.AssemblyPath);
                Assert.Null(d.FilePath);
            });

            // 2. SPTushonka.Reflection.dll itself emits zero SPTIL023 hits
            var reflectionHits = SptIl2CppDoctor.Core.Analysis.CompiledIlTrapAnalyzer.Analyze([sptReflectionPath]);
            Assert.Empty(reflectionHits);

            // 3. .csproj scan with compiled .dll present runs Roslyn Engine B and skips Engine A SPTIL023 (zero duplicates!)
            var csprojPath = Path.Combine(projDir, "TaskAwaitMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.83" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projDir, "NetworkHelper.cs"), modSource);

            var csprojReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var csprojHits = csprojReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil023BareAwaitOnIl2CppTask).ToArray();
            Assert.Equal(3, csprojHits.Length);
            Assert.All(csprojHits, static d =>
            {
                Assert.NotNull(d.FilePath);
                Assert.True(d.Line > 0);
            });

            // 4. Degraded .csproj scan (no --spt5-dir -> Roslyn cannot resolve BepInEx.Unity.IL2CPP/Il2CppSystem.Task)
            //    falls back to Engine A on the built .dll instead of silently dropping SPTIL023
            var degradedCsprojReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: null);
            var degradedHits = degradedCsprojReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil023BareAwaitOnIl2CppTask).ToArray();
            Assert.Equal(3, degradedHits.Length);
            Assert.All(degradedHits, static d => Assert.NotNull(d.AssemblyPath));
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
    public void CompiledIlTrapAnalyzer_DetectsSptil024MissingBaseInterfaceOnStandaloneDll()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil024_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(modDir);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace Il2CppInterop.Runtime.Attributes
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class Il2CppImplementsAttribute : Attribute
                    {
                        public Il2CppImplementsAttribute(params Type[] interfaces) => Interfaces = interfaces;
                        public Type[] Interfaces { get; }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var unityUiBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.UI",
                """
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine.EventSystems
                {
                    public interface IEventSystemHandler : IIl2CppObjectBase { }
                    public interface IPointerClickHandler : IEventSystemHandler { }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.UI.dll"), unityUiBytes);

            var modDllPath = Path.Combine(modDir, "InterfaceMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "InterfaceMod",
                """
                using System;
                using Il2CppInterop.Runtime.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                using UnityEngine.EventSystems;

                namespace InterfaceMod;

                [Il2CppImplements(typeof(IPointerClickHandler))]
                public sealed class MissingBaseTrigger : Il2CppObjectBase
                {
                    public MissingBaseTrigger(IntPtr p) : base(p) { }
                }

                [Il2CppImplements(typeof(IPointerClickHandler), typeof(IEventSystemHandler))]
                public sealed class CompleteBaseTrigger : Il2CppObjectBase
                {
                    public CompleteBaseTrigger(IntPtr p) : base(p) { }
                }
                """,
                [il2cppRuntimeBytes, unityUiBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            var dllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: spt5Root);
            var sptil024 = dllReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration).ToArray();
            var hit = Assert.Single(sptil024);
            Assert.Equal("InterfaceMod.MissingBaseTrigger", hit.SourceType);
            Assert.Contains("IEventSystemHandler", hit.Message, StringComparison.Ordinal);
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
    public void UnifiedScan_TemplatedAssemblyNameAndHybridAnalyzersMapping_FindsBuiltDllAndEmitsZeroFalsePositives()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_munitions_scan_{Guid.NewGuid():N}");
        try
        {
            var repoDir = Path.Combine(tempRoot, "SPT-MunitionsExpert");
            var projDir = Path.Combine(repoDir, "MunitionsExpert");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(binDir);

            File.WriteAllText(
                Path.Combine(repoDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="SPTushonka.Analyzers.IL2CPP" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            File.WriteAllText(
                Path.Combine(repoDir, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <Authors>liquidwarp</Authors>
                    <AssemblyName>$(Authors)-$(MSBuildProjectName)</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "MunitionsExpert.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="SPTushonka.Analyzers.IL2CPP" Version="1.3.5.1-48982.8" PrivateAssets="all" />
                    <Reference Include="BepInEx.Unity.IL2CPP">
                      <HintPath>$(Spt5Dir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(
                Path.Combine(projDir, "Plugin.cs"),
                """
                namespace MunitionsExpert;
                public sealed class Plugin { }
                """);

            var builtDllPath = SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "liquidwarp-MunitionsExpert",
                """
                namespace MunitionsExpert;
                public sealed class Plugin { }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(repoDir, spt5Dir: null);

            Assert.Contains(report.ScannedAssemblies, p => string.Equals(p, Path.GetFullPath(builtDllPath), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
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
    public void UnifiedScan_SourceSuppressionBridge_HonorsPragmaAndSuppressMessageForSharedPatchRules_WhileKeepingDllOnlyStrict()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_src_suppression_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var spt5Plugins = Path.Combine(spt5Root, "BepInEx", "plugins", "sptushonka");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "WaiverMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(spt5Plugins);
            Directory.CreateDirectory(binDir);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin
                    {
                        public abstract void Load();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace Il2CppSystem
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name) => type.GetMethod(name);
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);

            var sptRefBytes = SyntheticAssemblyCompiler.CompileToBytes(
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
            File.WriteAllBytes(Path.Combine(spt5Plugins, "SPTushonka.Reflection.dll"), sptRefBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT.HealthSystem
                {
                    public class ActiveEffect : Il2CppObjectBase
                    {
                        public ActiveEffect(IntPtr p) : base(p) { }
                    }

                    public class BaseHealthController<TEffect> : Il2CppObjectBase
                    {
                        public BaseHealthController(IntPtr p) : base(p) { }

                        public class BodyPartHealHelper : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Heal = new IntPtr(1);
                            public BodyPartHealHelper(IntPtr p) : base(p) { }
                            public void Heal() { _ = NativeMethodInfoPtr_Heal; }
                        }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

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
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "WaiverMod.csproj");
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

            const string modSource = """
                using System.Diagnostics.CodeAnalysis;
                using System.Reflection;
                using EFT.HealthSystem;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace WaiverMod;

                public sealed class PragmaGuardedHealPatch : ModulePatch
                {
                #pragma warning disable SPTIL009
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(BaseHealthController<ActiveEffect>.BodyPartHealHelper), nameof(BaseHealthController<ActiveEffect>.BodyPartHealHelper.Heal));
                #pragma warning restore SPTIL009

                    [PatchPrefix]
                    public static void Prefix() { }
                }

                public sealed class SuppressAttrGuardedHealPatch : ModulePatch
                {
                    [SuppressMessage("SptIl2CppDoctor", "SPTIL009", Justification = "Checked native ObjectClass at runtime.")]
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Method(typeof(BaseHealthController<ActiveEffect>.BodyPartHealHelper), nameof(BaseHealthController<ActiveEffect>.BodyPartHealHelper.Heal));

                    [PatchPrefix]
                    public static void Prefix() { }
                }
                """;

            File.WriteAllText(Path.Combine(projDir, "HealPatches.cs"), modSource);

            var builtDllPath = SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "WaiverMod",
                modSource,
                [bepIl2CppBytes, il2cppRuntimeBytes, harmonyBytes, sptRefBytes, acsBytes]);

            // 1. Source+DLL unified scan honors #pragma and [SuppressMessage], passes --fail-on warn with exit 0, and reports SuppressedInSourceCount
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "--spt-dir", spt5Root, "--fail-on", "warn"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                var text = stdout.ToString();
                Assert.DoesNotContain(RuleIds.Sptil009GenericSharedBody, text, StringComparison.Ordinal);
                Assert.Contains("Suppressed in source: 2", text, StringComparison.Ordinal);
            }

            // 2. Raw compiled-DLL-only scan (no C# source) still reports SPTIL009 strictly
            var dllOnlyReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(builtDllPath, spt5Root);
            Assert.Equal(2, dllOnlyReport.Diagnostics.Count(static d => d.RuleId == RuleIds.Sptil009GenericSharedBody));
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
    public void CompiledIlTrapAnalyzer_DetectsSptil026OnStandaloneDll_IgnoresSafeUsage_AndSkipsDuplicatesWhenRoslynRuns()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil026_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var modRepo = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(modRepo, "OutBufferMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }");
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Il2CppArrayBase<T> : Il2CppObjectBase { public Il2CppArrayBase(IntPtr ptr) : base(ptr) { } }
                    public class Il2CppStructArray<T> : Il2CppArrayBase<T> where T : unmanaged
                    {
                        public Il2CppStructArray(IntPtr ptr) : base(ptr) { }
                        public Il2CppStructArray(long size) : base(IntPtr.Zero) { }
                        public static implicit operator Il2CppStructArray<T>(T[] arr) => new Il2CppStructArray<T>(IntPtr.Zero);
                        public static implicit operator T[](Il2CppStructArray<T> arr) => Array.Empty<T>();
                    }
                    public class Il2CppReferenceArray<T> : Il2CppArrayBase<T>
                    {
                        public Il2CppReferenceArray(IntPtr ptr) : base(ptr) { }
                        public Il2CppReferenceArray(long size) : base(IntPtr.Zero) { }
                        public static implicit operator Il2CppReferenceArray<T>(T[] arr) => new Il2CppReferenceArray<T>(IntPtr.Zero);
                        public static implicit operator T[](Il2CppReferenceArray<T> arr) => Array.Empty<T>();
                    }
                    public class Il2CppStringArray : Il2CppArrayBase<string>
                    {
                        public Il2CppStringArray(IntPtr ptr) : base(ptr) { }
                        public Il2CppStringArray(long size) : base(IntPtr.Zero) { }
                        public static implicit operator Il2CppStringArray(string[] arr) => new Il2CppStringArray(IntPtr.Zero);
                        public static implicit operator string[](Il2CppStringArray arr) => Array.Empty<string>();
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var il2cppMscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem { public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } } }
                namespace Il2CppSystem.Collections.Generic { public interface IList<T> { } }
                namespace Il2CppSystem.Threading.Tasks { public class Task : Il2CppSystem.Object { public Task(IntPtr p) : base(p) { } } }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Il2Cppmscorlib.dll"), il2cppMscorlibBytes);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                using Il2CppInterop.Runtime.InteropTypes.Arrays;
                namespace UnityEngine
                {
                    public struct Vector3 { public float x, y, z; }
                    public struct Plane { public float d; }
                    public struct Bounds { public Vector3 c; }
                    public struct Ray { public Vector3 o; }
                    public struct RaycastHit { public float d; }
                    public class Camera : Il2CppObjectBase { public Camera(IntPtr p) : base(p) { } }
                    public class RectTransform : Il2CppObjectBase
                    {
                        public RectTransform(IntPtr p) : base(p) { }
                        public void GetWorldCorners(Il2CppStructArray<Vector3> corners) { }
                    }
                    public class AudioClip : Il2CppObjectBase
                    {
                        public AudioClip(IntPtr p) : base(p) { }
                        public bool GetData(Il2CppStructArray<float> data, int offset) => true;
                        public bool SetData(Il2CppStructArray<float> data, int offset) => true;
                    }
                    public static class GeometryUtility
                    {
                        public static void CalculateFrustumPlanes(Camera cam, Il2CppStructArray<Plane> planes) { }
                        public static bool TestPlanesAABB(Il2CppStructArray<Plane> planes, Bounds b) => true;
                    }
                    public static class Physics
                    {
                        public static int RaycastNonAlloc(Ray ray, Il2CppStructArray<RaycastHit> hits, float maxDistance) => 0;
                        public static void GetAcceptableItemsNonAlloc<T>(Il2CppStructArray<int> slotFilter, Il2CppSystem.Collections.Generic.IList<T> outputList) { }
                    }
                }
                """,
                [il2cppRtBytes, il2cppMscorlibBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.CoreModule.dll"), unityBytes);

            const string modSource = """
                using Il2CppInterop.Runtime.InteropTypes.Arrays;
                using UnityEngine;

                namespace OutBufferMod;

                public static class Buffers
                {
                    public static void BadAudio(AudioClip clip)
                    {
                        var data = new float[512];
                        clip.GetData(data, 0);
                    }

                    public static void BadCorners(RectTransform rt)
                    {
                        var corners = new Vector3[4];
                        rt.GetWorldCorners(corners);
                    }

                    public static int BadRaycast(Ray ray)
                    {
                        var hits = new RaycastHit[8];
                        return Physics.RaycastNonAlloc(ray, hits, 50f);
                    }

                    public static void SafeCalls(AudioClip clip, Camera cam, Ray ray)
                    {
                        var il2cppData = new Il2CppStructArray<float>(512);
                        clip.GetData(il2cppData, 0);

                        var il2cppHits = new Il2CppStructArray<RaycastHit>(8);
                        _ = Physics.RaycastNonAlloc(ray, il2cppHits, 50f);

                        // Read-only filter T[] alongside a mutable IList<T> out-buffer (SAIN pattern) must NOT trigger SPTIL026
                        var filterSlots = new[] { 1, 2 };
                        Physics.GetAcceptableItemsNonAlloc<int>(filterSlots, null!);

                        // Read-only IN-buffer calls must NOT trigger SPTIL026
                        var planes = new Plane[6];
                        _ = GeometryUtility.TestPlanesAABB(planes, default);
                        var upload = new float[64];
                        clip.SetData(upload, 0);
                    }
                }
                """;

            var modDllPath = Path.Combine(binDir, "OutBufferMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "OutBufferMod",
                modSource,
                [bepIl2CppBytes, il2cppRtBytes, il2cppMscorlibBytes, unityBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            // 1. Standalone .dll scan detects all 3 out-buffer traps and emits 0 FPs on SafeCalls
            var dllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: null);
            var dllHits = dllReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil026ManagedArrayOutBuffer).ToArray();
            Assert.Equal(3, dllHits.Length);
            Assert.Contains(dllHits, static d => d.SourceMember == "BadAudio" && d.TargetMember == "GetData");
            Assert.Contains(dllHits, static d => d.SourceMember == "BadCorners" && d.TargetMember == "GetWorldCorners");
            Assert.Contains(dllHits, static d => d.SourceMember == "BadRaycast" && d.TargetMember == "RaycastNonAlloc");
            Assert.DoesNotContain(dllHits, static d => d.SourceMember == "SafeCalls");
            Assert.All(dllHits, static d =>
            {
                Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
                Assert.Equal(DiagnosticCertainty.ConfirmedTrap, d.Certainty);
                Assert.NotNull(d.AssemblyPath);
                Assert.Null(d.FilePath);
            });

            // 2. .csproj scan with --spt5-dir runs Engine B Roslyn and skips Engine A duplicates
            var csprojPath = Path.Combine(projDir, "OutBufferMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projDir, "Buffers.cs"), modSource);

            var csprojReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var csprojHits = csprojReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil026ManagedArrayOutBuffer).ToArray();
            Assert.Equal(3, csprojHits.Length);
            Assert.All(csprojHits, static d =>
            {
                Assert.NotNull(d.FilePath);
                Assert.True(d.Line > 0);
            });

            // 3. Degraded .csproj scan (no --spt5-dir) falls back to Engine A on the built .dll
            var degradedReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: null);
            var degradedHits = degradedReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil026ManagedArrayOutBuffer).ToArray();
            Assert.Equal(3, degradedHits.Length);
            Assert.All(degradedHits, static d => Assert.NotNull(d.AssemblyPath));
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
    public void DeployedFolderScans_RecurseIntoSubfoldersEvenWhenLooseTopLevelDllsExist_AcrossScanCheckPatchesAndDiffApi()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_recurse_plugins_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins");
            var nestedModDir = Path.Combine(pluginsDir, "ODT-Telemetry");
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(nestedModDir);

            var acs41Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Player
                    {
                        public void RemovedIn50() { }
                    }
                }
                """);
            var acs50Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Player
                    {
                        public void ActiveIn50() { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acs50Bytes);

            var patchFrameworkBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                using System;
                using System.Reflection;
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch { protected abstract MethodBase? GetTargetMethod(); }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchTranspilerAttribute : Attribute { }
                }
                """);

            // Loose top-level DLL in BepInEx/plugins/
            var topLevelDll = SyntheticAssemblyCompiler.WriteAssembly(
                pluginsDir,
                "TopLevelMod",
                "namespace TopLevelMod { public sealed class Entry { } }");

            // Nested subfolder plugin DLL with both a patch trap (SPTIL004) and a diff-api trap (MISSING_MEMBER)
            var nestedDll = SyntheticAssemblyCompiler.WriteAssembly(
                nestedModDir,
                "ODT-Telemetry",
                """
                using System.Reflection;
                using EFT;
                using SPTushonka.Reflection.Patching;
                namespace OdtTelemetry
                {
                    public sealed class BrokenNestedPatch : ModulePatch
                    {
                        protected override MethodBase? GetTargetMethod() => null;
                        [PatchTranspiler]
                        public static void Transpiler() { }
                        public static void CallOld(Player p) => p.RemovedIn50();
                    }
                }
                """,
                [acs41Bytes, patchFrameworkBytes]);

            // 1. UnifiedEngineScanner.Scan on plugins/ must scan BOTH top-level and nested subfolder DLLs
            var scanReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(pluginsDir, spt5Dir: spt5Root);
            Assert.Contains(Path.GetFullPath(topLevelDll), scanReport.ScannedAssemblies, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(Path.GetFullPath(nestedDll), scanReport.ScannedAssemblies, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(scanReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil004RemovedPatchKind && d.AssemblyName == "ODT-Telemetry");
            Assert.Contains(scanReport.Diagnostics, static d => d.RuleId == RuleIds.MissingMember && d.AssemblyName == "ODT-Telemetry");

            // 2. CLI check-patches and diff-api on plugins/ must also recurse into nested subfolders
            foreach (var (cmd, expectedRule) in new[] { ("check-patches", RuleIds.Sptil004RemovedPatchKind), ("diff-api", RuleIds.MissingMember) })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, pluginsDir, "--spt-dir", spt5Root, "--format", "json", "--fail-on", "none"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var scanned = doc.RootElement.GetProperty("scannedAssemblies").EnumerateArray().Select(static e => e.GetString()!).ToArray();
                Assert.Contains(Path.GetFullPath(topLevelDll), scanned, StringComparer.OrdinalIgnoreCase);
                Assert.Contains(Path.GetFullPath(nestedDll), scanned, StringComparer.OrdinalIgnoreCase);
                Assert.Contains(
                    doc.RootElement.GetProperty("diagnostics").EnumerateArray(),
                    d => d.GetProperty("ruleId").GetString() == expectedRule);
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
    public void TryFindCompiledProjectDll_SkipsStaleLegacyFrameworkBinariesForNet10Projects_AndMentionsBaseOutputPathWhenUnbuilt()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_tfm_dll_guard_{Guid.NewGuid():N}");
        try
        {
            var repoDir = Path.Combine(tempRoot, "UpgradedMod");
            var projDir = Path.Combine(repoDir, "UpgradedMod");
            var staleBinDir = Path.Combine(projDir, "bin", "Release", "netstandard2.1");
            var flatStaleBinDir = Path.Combine(projDir, "bin", "Debug");
            Directory.CreateDirectory(staleBinDir);
            Directory.CreateDirectory(flatStaleBinDir);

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

            var csprojPath = Path.Combine(projDir, "UpgradedMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projDir, "Plugin.cs"), "namespace UpgradedMod; public sealed class Plugin { }");

            // Case 1: Only stale netstandard2.1 DLL (by folder) and stale .NETFramework DLL (by TargetFrameworkAttribute) exist in bin/
            SyntheticAssemblyCompiler.WriteAssembly(
                staleBinDir,
                "UpgradedMod",
                """
                [assembly: System.Runtime.Versioning.TargetFramework(".NETStandard,Version=v2.1")]
                namespace UpgradedMod { public sealed class Stale41 { } }
                """);
            SyntheticAssemblyCompiler.WriteAssembly(
                flatStaleBinDir,
                "UpgradedMod",
                """
                [assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2")]
                namespace UpgradedMod { public sealed class StaleNet472 { } }
                """);

            var unbuiltReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: null);
            Assert.Equal([Path.GetFullPath(csprojPath)], unbuiltReport.ScannedAssemblies);
            var unbuiltDiag = Assert.Single(unbuiltReport.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            Assert.Contains("BaseOutputPath", unbuiltDiag.RecommendedFix!, StringComparison.Ordinal);

            // Case 2: Once a net10.0 DLL is present (even with an older timestamp than the stale netstandard2.1 DLL), pick the net10.0 DLL
            var net10BinDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            var net10DllPath = SyntheticAssemblyCompiler.WriteAssembly(
                net10BinDir,
                "UpgradedMod",
                """
                [assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v10.0")]
                namespace UpgradedMod { public sealed class Fresh50 { } }
                """);
            File.SetLastWriteTimeUtc(net10DllPath, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(Path.Combine(staleBinDir, "UpgradedMod.dll"), DateTime.UtcNow);

            var builtReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: null);
            Assert.DoesNotContain(builtReport.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);
            Assert.Contains(Path.GetFullPath(net10DllPath), builtReport.ScannedAssemblies, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetFullPath(Path.Combine(staleBinDir, "UpgradedMod.dll")), builtReport.ScannedAssemblies, StringComparer.OrdinalIgnoreCase);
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
    public void TransitiveProjectReferenceAndProjectAssets_PropagateIl2CppClientClassificationAcrossDiscoveryAndEngineB()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_transitive_ref_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var repoDir = Path.Combine(tempRoot, "repo");
            var sharedLibDir = Path.Combine(repoDir, "SharedClientLib");
            var pluginProjDir = Path.Combine(repoDir, "TransitivePlugin");
            var assetsOnlyProjDir = Path.Combine(repoDir, "AssetsClassifiedPlugin");
            var legacyDir = Path.Combine(repoDir, "Legacy41Sibling");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(sharedLibDir);
            Directory.CreateDirectory(pluginProjDir);
            Directory.CreateDirectory(assetsOnlyProjDir);
            Directory.CreateDirectory(Path.Combine(assetsOnlyProjDir, "obj"));
            Directory.CreateDirectory(legacyDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                spt5Core,
                "BepInEx.Unity.IL2CPP",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPluginAttribute : Attribute
                    {
                        public BepInPluginAttribute(string guid, string name, string ver) { }
                    }
                }
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);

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

            // Base client library referencing BepInEx.Unity.IL2CPP
            File.WriteAllText(
                Path.Combine(sharedLibDir, "SharedClientLib.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(sharedLibDir, "Helper.cs"), "namespace SharedClientLib; public static class Helper { }");

            // Downstream plugin project referencing ONLY SharedClientLib via <ProjectReference> (no direct BepInEx/SPT refs)
            var pluginCsproj = Path.Combine(pluginProjDir, "TransitivePlugin.csproj");
            File.WriteAllText(
                pluginCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\SharedClientLib\SharedClientLib.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(pluginProjDir, "TransitivePlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace TransitivePlugin;
                [BepInPlugin("com.author.transitive", "Transitive", "1.0.0")]
                public sealed class MyPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Awake() { } // SPTIL002 MUST fire via transitive ProjectReference!
                }
                """);

            // Project with no direct BepInEx XML ref, classified via obj/project.assets.json
            var assetsOnlyCsproj = Path.Combine(assetsOnlyProjDir, "AssetsClassifiedPlugin.csproj");
            File.WriteAllText(
                assetsOnlyCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(assetsOnlyProjDir, "obj", "project.assets.json"),
                """
                {
                  "version": 3,
                  "targets": {
                    "net10.0": {
                      "BepInEx.Unity.IL2CPP/6.0.0-be.103": {}
                    }
                  },
                  "libraries": {
                    "BepInEx.Unity.IL2CPP/6.0.0-be.103": { "type": "package" }
                  },
                  "packageFolders": {}
                }
                """);
            File.WriteAllText(
                Path.Combine(assetsOnlyProjDir, "AssetsPlugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace AssetsClassifiedPlugin;
                [BepInPlugin("com.author.assets", "Assets", "1.0.0")]
                public sealed class AssetsPlugin : BasePlugin
                {
                    public override void Load() { }
                    private void Update() { } // SPTIL002 MUST fire via project.assets.json classification!
                }
                """);

            // Sibling 4.1 manifest to verify dual-version auto-preference keeps BOTH transitive & assets-classified net10.0 client projects!
            File.WriteAllText(
                Path.Combine(legacyDir, "Legacy41Sibling.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup>
                  <ItemGroup><Reference Include="BepInEx" /></ItemGroup>
                </Project>
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(repoDir, spt5Dir: spt5Root);
            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.AssemblyName == "TransitivePlugin" &&
                            d.SourceMember == "Awake");
            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin &&
                            d.AssemblyName == "AssetsClassifiedPlugin" &&
                            d.SourceMember == "Update");
            Assert.DoesNotContain(report.Diagnostics, static d => d.AssemblyName == "Legacy41Sibling");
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
    public void DirectoryScans_SkipZeroByteAndMalformedCsprojFiles_WhileExplicitSingleMalformedCsprojExits2()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_badcsproj_skip_{Guid.NewGuid():N}");
        try
        {
            var repoDir = Path.Combine(tempRoot, "mixed_repo");
            var goodDir = Path.Combine(repoDir, "GoodMod");
            var emptyDir = Path.Combine(repoDir, "EmptyProject");
            var malformedDir = Path.Combine(repoDir, "MalformedProject");
            var onlyBadDir = Path.Combine(tempRoot, "only_bad_repo");
            Directory.CreateDirectory(goodDir);
            Directory.CreateDirectory(emptyDir);
            Directory.CreateDirectory(malformedDir);
            Directory.CreateDirectory(onlyBadDir);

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

            var goodCsproj = Path.Combine(goodDir, "GoodMod.csproj");
            File.WriteAllText(
                goodCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(goodDir, "Mod.cs"), "namespace GoodMod; public sealed class Mod { }");

            var zeroByteCsproj = Path.Combine(emptyDir, "ZeroByte.csproj");
            File.WriteAllText(zeroByteCsproj, string.Empty);

            var malformedCsproj = Path.Combine(malformedDir, "Malformed.csproj");
            File.WriteAllText(malformedCsproj, "<Project><PropertyGroup><TargetFramework>net10.0");

            var onlyZeroCsproj = Path.Combine(onlyBadDir, "OnlyEmpty.csproj");
            File.WriteAllText(onlyZeroCsproj, string.Empty);

            // 1. Directory scan and check-project skip 0-byte and malformed .csproj files and scan GoodMod.csproj cleanly
            foreach (var cmd in new[] { "scan", "check-project" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, repoDir, "--format", "json", "--fail-on", "error"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var scanned = doc.RootElement.GetProperty("scannedAssemblies").EnumerateArray().Select(static e => e.GetString()!).ToArray();
                Assert.Equal([Path.GetFullPath(goodCsproj)], scanned);
            }

            // 2. Explicit single 0-byte or malformed .csproj still fails loudly with exit 2
            foreach (var badTarget in new[] { zeroByteCsproj, malformedCsproj })
            {
                foreach (var cmd in new[] { "scan", "check-project" })
                {
                    using var stdout = new StringWriter();
                    using var stderr = new StringWriter();
                    var exit = CliRunner.Run(
                        [cmd, badTarget],
                        stdout,
                        stderr,
                        getEnvironmentVariable: static _ => null);
                    Assert.Equal(2, exit);
                    Assert.NotEmpty(stderr.ToString());
                }
            }

            // 3. Directory containing ONLY malformed/0-byte .csproj files exits 2 with a clear message
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", onlyBadDir],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.NotEmpty(stderr.ToString());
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
    public void UnifiedScan_ImplicitUsingsEnableWithoutObj_AndSemicolonReferencePaths_EnableFullEngineBDetection()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_impusings_synth_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var projDir = Path.Combine(tempRoot, "ImplicitUsingsMod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(projDir);

            var bepBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPluginAttribute : Attribute
                    {
                        public BepInPluginAttribute(string guid, string name, string ver) { }
                    }
                }
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepBytes);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr ptr) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var il2cppMscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using System.Runtime.CompilerServices;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem.Runtime.CompilerServices
                {
                    public class TaskAwaiter : Il2CppObjectBase, INotifyCompletion
                    {
                        public TaskAwaiter(IntPtr ptr) : base(ptr) { }
                        public bool IsCompleted => true;
                        public void OnCompleted(Action continuation) { }
                        public void GetResult() { }
                    }
                }
                namespace Il2CppSystem.Threading.Tasks
                {
                    public class Task : Il2CppObjectBase
                    {
                        public Task(IntPtr ptr) : base(ptr) { }
                        public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => new(IntPtr.Zero);
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Il2Cppmscorlib.dll"), il2cppMscorlibBytes);

            // Unbuilt project (zero obj/ folder!) using:
            // - <ImplicitUsings>enable</ImplicitUsings> (no explicit 'using System;' or 'using System.Threading.Tasks;')
            // - Semicolon-delimited path <Reference Include="$(SptDir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll;$(SptDir)\BepInEx\core\Il2CppInterop.Runtime.dll" />
            var csprojPath = Path.Combine(projDir, "ImplicitUsingsMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="$(UnsetGameDir)\BepInEx\core\BepInEx.Unity.IL2CPP.dll;$(UnsetGameDir)\BepInEx\core\Il2CppInterop.Runtime.dll" />
                  </ItemGroup>
                </Project>
                """);

            // Note: zero 'using System;' or 'using System.Threading.Tasks;' — relies entirely on ImplicitUsings!
            File.WriteAllText(
                Path.Combine(projDir, "Plugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace ImplicitUsingsMod;

                [BepInPlugin("com.author.impusings", "ImpUsings", "1.0.0")]
                public sealed class Plugin : BasePlugin
                {
                    public override void Load() { }
                    private void Awake() { }

                    public async Task RunAsync(Il2CppSystem.Threading.Tasks.Task nativeTask)
                    {
                        await nativeTask;
                    }
                }

                public sealed class MissingPtrCtor : Il2CppObjectBase
                {
                    public MissingPtrCtor() : base(IntPtr.Zero) { }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil002StrandedUnityMessageOnBasePlugin);
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil010MissingIntPtrConstructor);
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil023BareAwaitOnIl2CppTask);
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
    public void UnifiedScan_DeduplicatesLegacySptGuidAgainstSptil003OnSameBepInDependencyLine_WhileKeepingStandaloneLiterals()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_guid_dedup_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var projDir = Path.Combine(tempRoot, "DedupGuidMod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(projDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                spt5Core,
                "BepInEx.Unity.IL2CPP",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string ver) { }
                    }
                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                    public sealed class BepInDependency : Attribute
                    {
                        public BepInDependency(string guid, string version = "") { }
                    }
                }
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);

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

            var csprojPath = Path.Combine(projDir, "DedupGuidMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(projDir, "Plugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace DedupGuidMod;

                [BepInPlugin("com.spt.mycustommod", "MyMod", "1.0.0")]
                [BepInDependency("com.spt.core", "4.1.0")]
                public sealed class Plugin : BasePlugin
                {
                    public const string OtherLiteral = "com.spt.singleplayer";
                    public override void Load() { }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);

            // [BepInDependency("com.spt.core", "4.1.0")] should emit SPTIL003 only (no duplicate LEGACY_SPT_GUID for com.spt.core)
            Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid);
            Assert.DoesNotContain(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.LegacySptGuid &&
                            string.Equals(d.TargetMember, "com.spt.core", StringComparison.OrdinalIgnoreCase));

            // Standalone literal com.spt.singleplayer still fires LEGACY_SPT_GUID, while com.spt.mycustommod does NOT
            var remainingGuid = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.LegacySptGuid);
            Assert.Equal("com.spt.singleplayer", remainingGuid.TargetMember);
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
    public void UnifiedScan_Sptil003_EmitsTailoredGuidOnlyOrVersionOnlyRecommendedFix()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil003_fixtext_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var projDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(projDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                    public sealed class BepInDependency : Attribute
                    {
                        public BepInDependency(string guid, string version = "") { }
                    }
                }
                """);
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """,
                [bepCoreBytes]);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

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
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "FixTextMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(projDir, "Plugin.cs"),
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace FixTextMod;

                [BepInDependency("com.spt.core", ">=5.0.0")]
                [BepInDependency("com.other.mod", "1.2.3")]
                [BepInDependency("com.spt.custom", "4.1.0")]
                public sealed class Plugin : BasePlugin
                {
                    public override void Load() { }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var sptil003 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid).ToArray();
            Assert.Equal(3, sptil003.Length);

            var guidOnly = Assert.Single(sptil003, static d => d.Message.Contains("com.spt.core", StringComparison.Ordinal));
            Assert.NotNull(guidOnly.RecommendedFix);
            Assert.Contains("com.sptushonka.core", guidOnly.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("SemVer", guidOnly.RecommendedFix, StringComparison.OrdinalIgnoreCase);

            var versionOnly = Assert.Single(sptil003, static d => d.Message.Contains("1.2.3", StringComparison.Ordinal));
            Assert.NotNull(versionOnly.RecommendedFix);
            Assert.Contains(">=1.2.3", versionOnly.RecommendedFix, StringComparison.Ordinal);
            Assert.DoesNotContain("com.sptushonka", versionOnly.RecommendedFix, StringComparison.OrdinalIgnoreCase);

            var both = Assert.Single(sptil003, static d => d.Message.Contains("com.spt.custom", StringComparison.Ordinal));
            Assert.NotNull(both.RecommendedFix);
            Assert.Contains("com.sptushonka.custom", both.RecommendedFix, StringComparison.Ordinal);
            Assert.Contains(">=4.1.0", both.RecommendedFix, StringComparison.Ordinal);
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
    public void CompiledIlTrapAnalyzer_Sptil023_IgnoresSyncGetAwaiterGetResultInsideAsyncMethods()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil023_sync_async_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);

            var il2cppTaskBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using System.Runtime.CompilerServices;
                namespace Il2CppSystem.Runtime.CompilerServices
                {
                    public struct TaskAwaiter : INotifyCompletion
                    {
                        public bool IsCompleted => true;
                        public void OnCompleted(Action c) => c();
                        public void GetResult() { }
                    }
                    public struct TaskAwaiter<T> : INotifyCompletion
                    {
                        public bool IsCompleted => true;
                        public void OnCompleted(Action c) => c();
                        public T GetResult() => default!;
                    }
                }
                namespace Il2CppSystem.Threading.Tasks
                {
                    public class Task
                    {
                        public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => default;
                    }
                    public class Task<T> : Task
                    {
                        public new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter() => default;
                    }
                }
                """);

            var modDllPath = Path.Combine(tempRoot, "AsyncSyncMixMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "AsyncSyncMixMod",
                """
                using System.Threading.Tasks;

                namespace AsyncSyncMixMod;

                public static class Worker
                {
                    // Must NOT fire SPTIL023: awaits managed Task, then calls sync GetAwaiter().GetResult() on IL2CPP Task
                    public static async Task<int> ManagedAwaitPlusSyncIl2CppGetResult(
                        Il2CppSystem.Threading.Tasks.Task untypedTask,
                        Il2CppSystem.Threading.Tasks.Task<int> typedTask)
                    {
                        await Task.Yield();
                        untypedTask.GetAwaiter().GetResult();
                        return typedTask.GetAwaiter().GetResult();
                    }

                    // Must fire ONLY for the real bare await (untypedTask), NOT the sync typedTask.GetAwaiter().GetResult()
                    public static async Task<int> RealBareAwaitPlusSyncGetResult(
                        Il2CppSystem.Threading.Tasks.Task untypedTask,
                        Il2CppSystem.Threading.Tasks.Task<int> typedTask)
                    {
                        await untypedTask;
                        return typedTask.GetAwaiter().GetResult();
                    }
                }
                """,
                [il2cppTaskBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            var hits = SptIl2CppDoctor.Core.Analysis.CompiledIlTrapAnalyzer.Analyze([modDllPath]);
            var sptil023 = hits.Where(static d => d.RuleId == RuleIds.Sptil023BareAwaitOnIl2CppTask).ToArray();

            Assert.DoesNotContain(sptil023, static d => d.SourceMember == "ManagedAwaitPlusSyncIl2CppGetResult");
            var realHit = Assert.Single(sptil023);
            Assert.Equal("RealBareAwaitPlusSyncGetResult", realHit.SourceMember);
            Assert.Equal("Il2CppSystem.Threading.Tasks.Task", realHit.TargetType);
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
    public void CompiledIlTrapAnalyzer_Sptil024_SupportsRegisterTypeOptionsGenericCommaSplitAndInteropTierCheck()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sptil024_enginea_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(modDir);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                using System.Collections.Generic;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase { }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                    }
                }
                namespace Il2CppInterop.Runtime.Attributes
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class Il2CppImplementsAttribute : Attribute
                    {
                        public Il2CppImplementsAttribute(params Type[] interfaces) => Interfaces = interfaces;
                        public Type[] Interfaces { get; }
                    }
                }
                namespace Il2CppInterop.Runtime.Injection
                {
                    public sealed class Il2CppInterfaceCollection
                    {
                        public Il2CppInterfaceCollection(IEnumerable<Type> interfaces) { }
                        public static implicit operator Il2CppInterfaceCollection(Type[] interfaces) => new(interfaces);
                    }
                    public sealed class RegisterTypeOptions
                    {
                        public Il2CppInterfaceCollection? Interfaces { get; set; }
                    }
                    public static class ClassInjector
                    {
                        public static void RegisterTypeInIl2Cpp<T>(RegisterTypeOptions? options = null) { }
                        public static void RegisterTypeInIl2Cpp(Type t, RegisterTypeOptions? options = null) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var unityUiBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.UI",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine.EventSystems
                {
                    public interface IEventSystemHandler : IIl2CppObjectBase { }
                    public interface IPointerClickHandler : IEventSystemHandler { }
                    public interface IBeginDragHandler : IEventSystemHandler { }
                    public interface IGenericBase<T1, T2> : IIl2CppObjectBase { }
                    public interface IGenericDerived<T1, T2> : IGenericBase<T1, T2> { }

                    public class BaseWithEventSystem : Il2CppObjectBase, IEventSystemHandler
                    {
                        public BaseWithEventSystem(IntPtr p) : base(p) { }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.UI.dll"), unityUiBytes);

            var modDllPath = Path.Combine(modDir, "InterfaceParityMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "InterfaceParityMod",
                """
                using System;
                using Il2CppInterop.Runtime.Attributes;
                using Il2CppInterop.Runtime.Injection;
                using Il2CppInterop.Runtime.InteropTypes;
                using UnityEngine.EventSystems;

                namespace InterfaceParityMod;

                // Non-Interop-tier managed interfaces defined in the mod DLL itself: must NOT trigger SPTIL024
                public interface ILocalManagedBase { }
                public interface ILocalManagedDerived : ILocalManagedBase { }

                [Il2CppImplements(typeof(ILocalManagedDerived))]
                public sealed class ManagedOnlyAttr : Il2CppObjectBase
                {
                    public ManagedOnlyAttr(IntPtr p) : base(p) { }
                }

                // Multi-arg generic attribute: comma inside [[System.Int32,...],[System.String,...]] must NOT break parsing
                [Il2CppImplements(typeof(IGenericDerived<int, string>))]
                public sealed class GenericMissingBaseAttr : Il2CppObjectBase
                {
                    public GenericMissingBaseAttr(IntPtr p) : base(p) { }
                }

                public sealed class OptionsTrigger : Il2CppObjectBase
                {
                    public OptionsTrigger(IntPtr p) : base(p) { }

                    public static void RegisterImplicit()
                    {
                        ClassInjector.RegisterTypeInIl2Cpp<OptionsTrigger>(new RegisterTypeOptions
                        {
                            Interfaces = new[] { typeof(IPointerClickHandler) }
                        });
                    }

                    public static void RegisterExplicitCtor()
                    {
                        ClassInjector.RegisterTypeInIl2Cpp(typeof(OptionsTrigger), new RegisterTypeOptions
                        {
                            Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IBeginDragHandler) })
                        });
                    }

                    public static void RegisterComplete()
                    {
                        ClassInjector.RegisterTypeInIl2Cpp<OptionsTrigger>(new RegisterTypeOptions
                        {
                            Interfaces = new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) }
                        });
                    }
                }

                public sealed class InheritedBaseTrigger : BaseWithEventSystem
                {
                    public InheritedBaseTrigger(IntPtr p) : base(p) { }

                    // IEventSystemHandler is already inherited by BaseWithEventSystem -> must NOT trigger SPTIL024!
                    public static void RegisterInherited()
                    {
                        ClassInjector.RegisterTypeInIl2Cpp<InheritedBaseTrigger>(new RegisterTypeOptions
                        {
                            Interfaces = new[] { typeof(IPointerClickHandler) }
                        });
                    }
                }
                """,
                [il2cppRuntimeBytes, unityUiBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: spt5Root);
            var sptil024 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration).ToArray();

            // Expected 3 hits: GenericMissingBaseAttr, RegisterImplicit, RegisterExplicitCtor
            // Expected 0 FPs on: ManagedOnlyAttr (non-Interop tier), RegisterComplete, RegisterInherited
            Assert.Equal(3, sptil024.Length);
            Assert.Contains(sptil024, static d => d.SourceType == "InterfaceParityMod.GenericMissingBaseAttr" && d.Message.Contains("IGenericBase`2", StringComparison.Ordinal));
            Assert.Contains(sptil024, static d => d.SourceType == "InterfaceParityMod.OptionsTrigger" && d.SourceMember == "RegisterImplicit" && d.Message.Contains("IEventSystemHandler", StringComparison.Ordinal));
            Assert.Contains(sptil024, static d => d.SourceType == "InterfaceParityMod.OptionsTrigger" && d.SourceMember == "RegisterExplicitCtor" && d.Message.Contains("IEventSystemHandler", StringComparison.Ordinal));
            Assert.DoesNotContain(sptil024, static d => d.SourceType == "InterfaceParityMod.ManagedOnlyAttr");
            Assert.DoesNotContain(sptil024, static d => d.SourceMember == "RegisterComplete");
            Assert.DoesNotContain(sptil024, static d => d.SourceMember == "RegisterInherited");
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
    public void UnifiedScan_SharedPatchDedupAndPragmaSuppression_KeysBySourceMember_WithoutDroppingSiblingMethods()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_member_key_dedup_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var projDir = Path.Combine(tempRoot, "mod");
            var binDir = Path.Combine(projDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Core", "namespace BepInEx { public class Dummy { } }");
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Unity.IL2CPP", "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }", [bepCoreBytes]);
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string m) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """);
            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    public class TargetHost : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public TargetHost(IntPtr p) : base(p) { }

                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.Caller.Run" }, 1, 0, null)]
                        public void InlinedA() { }

                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.Caller.Run" }, 1, 0, null)]
                        public void InlinedB() { }
                    }
                }
                """);

            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), interopBytes);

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
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "MemberKeyMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);

            const string modSource = """
                using EFT;
                using HarmonyLib;

                namespace MemberKeyMod;

                public static class MultiMethodPatches
                {
                #pragma warning disable SPTIL008
                    [HarmonyPatch(typeof(TargetHost), nameof(TargetHost.InlinedA))]
                    [HarmonyPrefix]
                    public static bool PatchA() => true;
                #pragma warning restore SPTIL008

                    [HarmonyPatch(typeof(TargetHost), nameof(TargetHost.InlinedB))]
                    [HarmonyPrefix]
                    public static bool PatchB() => true;
                }
                """;

            File.WriteAllText(Path.Combine(projDir, "MultiMethodPatches.cs"), modSource);
            var modDllBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "MemberKeyMod",
                modSource,
                [bepCoreBytes, bepIl2CppBytes, harmonyBytes, interopBytes]);
            File.WriteAllBytes(Path.Combine(binDir, "MemberKeyMod.dll"), modDllBytes);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var sptil008 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();

            // PatchA was suppressed via #pragma, while PatchB was NOT suppressed -> PatchB MUST remain reported!
            var remaining = Assert.Single(sptil008);
            Assert.Equal("PatchB", remaining.SourceMember);
            Assert.Equal(1, report.SuppressedInSourceCount);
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
    public void SptDirPointingDirectlyToBepInExInterop_ResolvesTwoLevelPdataAndPrefersFullInteropOverRefStubs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_interop_dir_2level_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var nugetCacheDir = Path.Combine(tempRoot, "nuget_pkgs", "escapefromtushonka.gamelibs", "1.3.5.1", "ref", "net10.0");
            var projDir = Path.Combine(tempRoot, "mod");
            var objDir = Path.Combine(projDir, "obj");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(nugetCacheDir);
            Directory.CreateDirectory(objDir);

            // 1. Place GameAssembly.dll with .pdata TWO levels above BepInEx/interop
            File.WriteAllBytes(
                Path.Combine(spt5Root, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata([(0x1000u, 0x1040u, 0x3000u)]));

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Core", "namespace BepInEx { public class Dummy { } }");
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Unity.IL2CPP", "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }", [bepCoreBytes]);
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo? PropertyGetter(Type t, string name) => t.GetProperty(name)?.GetGetMethod();
                    }
                }
                """);
            var reflectionBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "SPTushonka.Reflection",
                """
                using System;
                using System.Reflection;
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch { protected abstract MethodBase? GetTargetMethod(); }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                """);

            // Full interop Assembly-CSharp (in BepInEx/interop): has NativeFieldInfoPtr_Health -> SPTIL007 detects field accessor!
            var fullInteropBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    public class Player : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_Health = new IntPtr(1);
                        public Player(IntPtr p) : base(p) { _ = NativeFieldInfoPtr_Health; }
                        public float Health => 100f;
                    }
                }
                """);

            // Hollowed GameLibs ref stub Assembly-CSharp (in project.assets.json): lacks NativeFieldInfoPtr_Health!
            var hollowedRefBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    public class Player : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Player(IntPtr p) : base(p) { }
                        public float Health => 100f;
                    }
                }
                """);

            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);
            File.WriteAllBytes(Path.Combine(spt5Core, "SPTushonka.Reflection.dll"), reflectionBytes);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), fullInteropBytes);
            File.WriteAllBytes(Path.Combine(nugetCacheDir, "Assembly-CSharp.dll"), hollowedRefBytes);

            // Check 1: InteropUniverse.Open on .../BepInEx/interop/ (even with trailing separator) loads 2-level-up GameAssembly.dll .pdata
            using (var universe = SptIl2CppDoctor.Core.Metadata.InteropUniverse.Open(spt5Interop + Path.DirectorySeparatorChar))
            {
                Assert.True(universe.Capabilities.InteropAssembliesLoaded);
                Assert.True(universe.Capabilities.PdataLoaded);
                Assert.True(universe.PdataIndex.Contains(0x1010));
            }

            // Check 2: UnifiedEngineScanner.Scan with --spt-dir .../BepInEx/interop loads full interop DLLs BEFORE hollowed project.assets.json ref stubs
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
                      <package pattern="EscapeFromTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            var csprojPath = Path.Combine(projDir, "InteropPrecedenceMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                    <PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-48982.8" />
                  </ItemGroup>
                </Project>
                """);

            var escapedNugetRoot = Path.Combine(tempRoot, "nuget_pkgs").Replace("\\", "\\\\", StringComparison.Ordinal);
            File.WriteAllText(
                Path.Combine(objDir, "project.assets.json"),
                $$"""
                {
                  "version": 3,
                  "targets": {
                    "net10.0": {
                      "EscapeFromTushonka.GameLibs/1.3.5.1": {
                        "type": "package",
                        "compile": {
                          "ref/net10.0/Assembly-CSharp.dll": {}
                        }
                      }
                    }
                  },
                  "libraries": {
                    "EscapeFromTushonka.GameLibs/1.3.5.1": {
                      "type": "package",
                      "path": "escapefromtushonka.gamelibs/1.3.5.1"
                    }
                  },
                  "packageFolders": {
                    "{{escapedNugetRoot}}": {}
                  }
                }
                """);

            File.WriteAllText(
                Path.Combine(projDir, "FieldPatch.cs"),
                """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace InteropPrecedenceMod;

                public sealed class HealthFieldPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.PropertyGetter(typeof(Player), nameof(Player.Health));

                    [PatchPostfix]
                    private static void Postfix() { }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Interop);
            var sptil007 = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget);
            Assert.Contains("Health", sptil007.Message, StringComparison.Ordinal);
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
    public void CompiledIlTrapAnalyzer_Wave3Parity_DetectsSptil027ThroughSptil030OnStandaloneDll_AndSkipsDuplicatesWhenRoslynRuns()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_rules_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var spt5Core = Path.Combine(spt5Root, "BepInEx", "core");
            var spt5Interop = Path.Combine(spt5Root, "BepInEx", "interop");
            var projDir = Path.Combine(tempRoot, "Wave3RulesMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Core);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public interface IIl2CppObjectBase
                    {
                        IntPtr Pointer { get; }
                    }
                    public class Il2CppObjectBase : IIl2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr p) { }
                        public IntPtr Pointer => IntPtr.Zero;
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var il2cppMscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Il2CppSystem
                {
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr p) : base(p) { }
                    }
                }
                namespace Il2CppSystem.Collections.Generic
                {
                    public class List<T> : Il2CppSystem.Object
                    {
                        public List(IntPtr p) : base(p) { }
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Il2Cppmscorlib.dll"), il2cppMscorlibBytes);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace UnityEngine
                {
                    public class Object : Il2CppObjectBase
                    {
                        public Object(IntPtr p) : base(p) { }
                    }
                    public class Component : Object
                    {
                        public Component(IntPtr p) : base(p) { }
                    }
                    public class Behaviour : Component
                    {
                        public Behaviour(IntPtr p) : base(p) { }
                    }
                    public class MonoBehaviour : Behaviour
                    {
                        public MonoBehaviour(IntPtr p) : base(p) { }
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "UnityEngine.CoreModule.dll"), unityBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo? method) { }
                    }

                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public MethodInfo? Patch(MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null) => null;
                    }

                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Core, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public interface IItemOwner : IIl2CppObjectBase { }

                    public class Item : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public Item(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Stub;
                    }

                    public class InventoryController : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Apply = new IntPtr(1);
                        public InventoryController(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Apply;
                        public void Apply(Il2CppSystem.Collections.Generic.List<Item> items) { }
                    }
                }
                """,
                [il2cppRtBytes, il2cppMscorlibBytes]);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), acsBytes);

            const string modSource = """
                using System;
                using System.Collections.Generic;
                using System.Runtime.CompilerServices;
                using EFT;
                using HarmonyLib;
                using UnityEngine;

                namespace Wave3RulesMod;

                public sealed class ExtraState { }

                // SPTIL030: non-abstract generic managed Il2CppObjectBase subclass
                public sealed class BadGenericBehaviour<T> : MonoBehaviour
                {
                    public BadGenericBehaviour(IntPtr ptr) : base(ptr) { }
                }

                // Safe composition helper + non-generic MonoBehaviour (0 SPTIL030)
                public sealed class SafeGenericHelper<T>
                {
                    public T? Value { get; set; }
                }

                public sealed class SafeConcreteChild : MonoBehaviour
                {
                    private readonly SafeGenericHelper<int> _helper = new();
                    public SafeConcreteChild(IntPtr ptr) : base(ptr) { }
                }

                public static class Wave3Traps
                {
                    // SPTIL027: ConditionalWeakTable keyed on Il2CppObjectBase
                    private static readonly ConditionalWeakTable<Item, ExtraState> ItemStates = new();

                    // Safe CWT keyed on managed type
                    private static readonly ConditionalWeakTable<ExtraState, Item> SafeStates = new();

                    // SPTIL028: CLR List<Item> in AccessTools.Method Type[] on IL2CPP target
                    public static object? BadLookup() =>
                        AccessTools.Method(typeof(InventoryController), "Apply", new[] { typeof(List<Item>) });

                    // Safe lookup using Il2CppSystem.Collections.Generic.List<Item> and object.Equals(object)
                    public static object? SafeLookup() =>
                        AccessTools.Method(typeof(InventoryController), "Apply", new[] { typeof(Il2CppSystem.Collections.Generic.List<Item>) })
                        ?? typeof(InventoryController).GetMethod("Equals", new[] { typeof(object) })
                        ?? typeof(MonoBehaviour).GetMethod("Equals", new[] { typeof(object) });

                    // SPTIL029: == and ReferenceEquals on IIl2CppObjectBase interface operands
                    public static bool BadInterfaceEq(IItemOwner a, IItemOwner b) =>
                        a == b;

                    public static bool BadInterfaceRefEq(IItemOwner a, IItemOwner b) =>
                        object.ReferenceEquals(a, b);

                    // Safe null check & native Pointer comparison
                    public static bool SafeInterfaceEq(IItemOwner? a, IItemOwner? b) =>
                        a != null && a.Pointer == b?.Pointer;
                }

                public sealed class SafeEquatableImpl : Il2CppSystem.Object, IEquatable<IItemOwner>
                {
                    public SafeEquatableImpl(IntPtr ptr) : base(ptr) { }
                    public bool Equals(IItemOwner? other) => ReferenceEquals(this, other);
                }
                """;

            var modDllPath = Path.Combine(binDir, "Wave3RulesMod.dll");
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Wave3RulesMod",
                modSource,
                [bepIl2CppBytes, il2cppRtBytes, il2cppMscorlibBytes, unityBytes, harmonyBytes, acsBytes]);
            File.WriteAllBytes(modDllPath, modBytes);

            // 1. Standalone .dll scan (Engine A CompiledIlTrapAnalyzer) catches SPTIL027, SPTIL028, SPTIL029, SPTIL030 with 0 FPs
            var dllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: spt5Root);
            Assert.Single(dllReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp);
            Assert.Single(dllReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature);
            var dllEqHits = dllReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil029InterfaceReferenceEquality).ToArray();
            Assert.Equal(2, dllEqHits.Length);
            Assert.DoesNotContain(dllEqHits, static d => d.SourceMember == "SafeInterfaceEq");
            Assert.Single(dllReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil030GenericManagedIl2CppSubclass);

            // 1b. Offline standalone .dll scan (spt5Dir: null) must NOT false-positive SPTIL028 on MonoBehaviour.Equals(object)
            var offlineDllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDllPath, spt5Dir: null);
            Assert.DoesNotContain(
                offlineDllReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature && d.SourceMember == "SafeLookup");
            Assert.Single(offlineDllReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil030GenericManagedIl2CppSubclass);

            // 2. .csproj scan with --spt5-dir runs Engine B Roslyn and skips Engine A duplicates
            var csprojPath = Path.Combine(projDir, "Wave3RulesMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projDir, "Wave3.cs"), modSource);

            var csprojReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            Assert.Single(csprojReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp);
            Assert.Single(csprojReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature);
            Assert.Equal(2, csprojReport.Diagnostics.Count(static d => d.RuleId == RuleIds.Sptil029InterfaceReferenceEquality));
            Assert.Single(csprojReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil030GenericManagedIl2CppSubclass);
            Assert.All(
                csprojReport.Diagnostics.Where(static d => d.RuleId is "SPTIL027" or "SPTIL028" or "SPTIL029" or "SPTIL030"),
                static d =>
                {
                    Assert.NotNull(d.FilePath);
                    Assert.True(d.Line > 0);
                });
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
    public void Wave4_ArtifactsOutput_FreshnessNotice_BuiltImperativeParity_ProvenanceBackfill_AndSuppressMessageWaivers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave4_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var repoDir = Path.Combine(tempRoot, "repo");
            var projDir = Path.Combine(repoDir, "DailyMod");
            var artifactsOutDir = Path.Combine(repoDir, "artifacts", "bin", "DailyMod", "release_net10.0");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(projDir);
            Directory.CreateDirectory(artifactsOutDir);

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
                      <package pattern="SPTushonka.*" />
                      <package pattern="BepInEx.*" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            File.WriteAllText(
                Path.Combine(repoDir, "Directory.Build.props"),
                """
                <Project>
                  <PropertyGroup>
                    <UseArtifactsOutput>true</UseArtifactsOutput>
                  </PropertyGroup>
                </Project>
                """);

            var bepinexBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepinexBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string m) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo m) { }
                    }
                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public void Patch(MethodBase original, HarmonyMethod? prefix = null) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class SharedHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_SharedA = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_SharedB = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_ImperativeShared = new IntPtr(3);
                        public SharedHost(IntPtr p) : base(p) { }
                        public void SharedA() { _ = NativeMethodInfoPtr_SharedA; }
                        public void SharedB() { _ = NativeMethodInfoPtr_SharedB; }
                        public void ImperativeShared() { _ = NativeMethodInfoPtr_ImperativeShared; }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, acsBytes);

            int tokA;
            int tokB;
            int tokImp;
            using (var idx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(acsPath))
            {
                var host = idx.FindType("EFT.SharedHost")!;
                tokA = Assert.Single(host.FindMethods("SharedA")).MetadataToken;
                tokB = Assert.Single(host.FindMethods("SharedB")).MetadataToken;
                tokImp = Assert.Single(host.FindMethods("ImperativeShared")).MetadataToken;
            }

            File.WriteAllBytes(
                Path.Combine(interopDir, "MethodAddressToToken.db"),
                MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    ["Assembly-CSharp"],
                    [
                        (0x2000L, tokA, 0),
                        (0x2000L, tokB, 0),
                        (0x3000L, tokImp, 0),
                        (0x3000L, tokB, 0),
                    ]));
            File.WriteAllBytes(
                Path.Combine(spt5Dir, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                [
                    (0x2000u, 0x2040u, 0x6000u),
                    (0x3000u, 0x3040u, 0x6020u),
                ]));

            // Scoped [assembly: SuppressMessage] MUST NOT suppress SharedPatchActive!
            // Class-level [SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY")] MUST suppress WaivedSharedPatch!
            // Imperative harmony.Patch(...) MUST still be caught even though the .dll exists!
            const string modSource = """
                using System.Diagnostics.CodeAnalysis;
                using EFT;
                using HarmonyLib;

                [assembly: SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY", Scope = "member", Target = "~M:DailyMod.OtherType.Unrelated")]

                namespace DailyMod
                {
                    [HarmonyPatch(typeof(SharedHost), nameof(SharedHost.SharedA))]
                    public static class ActiveSharedPatch
                    {
                        [HarmonyPrefix]
                        public static void Prefix() { }
                    }

                    [SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY", Justification = "Verified safe.")]
                    [HarmonyPatch(typeof(SharedHost), nameof(SharedHost.SharedA))]
                    public static class WaivedSharedPatch
                    {
                        [HarmonyPrefix]
                        public static void Prefix() { }
                    }

                    public static class ImperativeHook
                    {
                        public static void Install(Harmony h)
                        {
                            var target = typeof(SharedHost).GetMethod(nameof(SharedHost.ImperativeShared))!;
                            var prefix = typeof(ImperativeHook).GetMethod(nameof(Prefix))!;
                            h.Patch(target, new HarmonyMethod(prefix));
                        }

                        public static void Prefix() { }
                    }
                }
                """;

            var csprojPath = Path.Combine(projDir, "DailyMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.103" />
                  </ItemGroup>
                </Project>
                """);
            var csPath = Path.Combine(projDir, "Patches.cs");
            File.WriteAllText(csPath, modSource);

            // Emit compiled DLL into artifacts/bin/DailyMod/release_net10.0/DailyMod.dll (compiled WITHOUT CODE_ANALYSIS, so [SuppressMessage] is stripped from .dll metadata!)
            var dllPath = SyntheticAssemblyCompiler.WriteAssembly(
                artifactsOutDir,
                "DailyMod",
                modSource,
                [bepinexBytes, il2cppRuntimeBytes, harmonyBytes, acsBytes]);

            // Set source .cs mtime 10s NEWER than compiled .dll (and keep manifests <= dllTime) to trigger non-diagnostic freshness notice!
            var dllTime = DateTime.UtcNow.AddSeconds(-30);
            File.SetLastWriteTimeUtc(Path.Combine(repoDir, "Directory.Build.props"), dllTime);
            File.SetLastWriteTimeUtc(csprojPath, dllTime);
            File.SetLastWriteTimeUtc(dllPath, dllTime);
            File.SetLastWriteTimeUtc(csPath, dllTime.AddSeconds(10));

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir);

            // 1. Found compiled DLL inside artifacts/bin/DailyMod/release_net10.0/
            Assert.Contains(report.ScannedAssemblies, p => p.EndsWith("DailyMod.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);

            // 2. Non-diagnostic freshness notice emitted without creating any diagnostic
            Assert.Single(report.FreshnessNotices);
            Assert.Contains("Patches.cs", report.FreshnessNotices[0], StringComparison.Ordinal);

            // 3. WaivedSharedPatch suppressed via in-memory Roslyn [SuppressMessage] even though compiled DLL stripped it;
            //    ActiveSharedPatch NOT suppressed by scoped [assembly: SuppressMessage], AND gets FilePath:Line provenance backfilled!
            //    ImperativeHook caught via Roslyn imperative harmony.Patch(...) parity!
            var sharedDiags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.SharedNativeBody).ToList();
            Assert.Equal(2, sharedDiags.Count);
            Assert.Equal(1, report.SuppressedInSourceCount);
            Assert.DoesNotContain(sharedDiags, static d => d.SourceType == "DailyMod.WaivedSharedPatch");

            var activeDiag = Assert.Single(sharedDiags, static d => d.SourceType == "DailyMod.ActiveSharedPatch");
            Assert.Equal(csPath, activeDiag.FilePath);
            Assert.True(activeDiag.Line > 0);

            var impDiag = Assert.Single(sharedDiags, static d => d.SourceType == "DailyMod.ImperativeHook");
            Assert.Equal("ImperativeShared", impDiag.TargetMember);
            Assert.Equal(csPath, impDiag.FilePath);
            Assert.True(impDiag.Line > 0);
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
    public void UnifiedScan_ConfinesCustomOutputPaths_SupportsMultiBranchOutputPaths_AndHonorsBuiltPdataOverloadAndLambdaWaivers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_opus_review_fixes_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var outsideEscapeDir = Path.Combine(tempRoot, "outside_secret");
            var escapeRepoDir = Path.Combine(tempRoot, "escape_repo");
            var multiOutRepoDir = Path.Combine(tempRoot, "multi_out_repo");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(outsideEscapeDir);
            Directory.CreateDirectory(Path.Combine(escapeRepoDir, ".git"));
            Directory.CreateDirectory(Path.Combine(multiOutRepoDir, ".git"));

            var bepinexBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string g, string n, string v) { }
                    }
                }
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public virtual void Load() { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepinexBytes);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class CallerCountAttribute : Attribute
                    {
                        public CallerCountAttribute(int count) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRuntimeBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch() { }
                        public HarmonyPatch(Type t, string m) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo m) { }
                    }
                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public void Patch(MethodBase original, HarmonyMethod? prefix = null) { }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class RaidHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Shared1 = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Shared2 = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_Shared3 = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_PdataLeaf = new IntPtr(4);
                        public RaidHost(IntPtr p) : base(p) { }
                        public void Shared1() { _ = NativeMethodInfoPtr_Shared1; }
                        public void Shared2() { _ = NativeMethodInfoPtr_Shared2; }
                        public void Shared3() { _ = NativeMethodInfoPtr_Shared3; }
                        [CallerCount(0)]
                        public void PdataLeaf() { _ = NativeMethodInfoPtr_PdataLeaf; }
                    }
                }
                """,
                [il2cppRuntimeBytes]);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, acsBytes);

            int tokS1;
            int tokS2;
            int tokS3;
            int tokLeaf;
            using (var idx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(acsPath))
            {
                var host = idx.FindType("EFT.RaidHost")!;
                tokS1 = Assert.Single(host.FindMethods("Shared1")).MetadataToken;
                tokS2 = Assert.Single(host.FindMethods("Shared2")).MetadataToken;
                tokS3 = Assert.Single(host.FindMethods("Shared3")).MetadataToken;
                tokLeaf = Assert.Single(host.FindMethods("PdataLeaf")).MetadataToken;
            }

            // RVA 0x2000 shared by Shared1 & Shared2; RVA 0x3000 shared by Shared3 & Shared2; RVA 0x4000 is PdataLeaf (absent from .pdata!)
            File.WriteAllBytes(
                Path.Combine(interopDir, "MethodAddressToToken.db"),
                MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    ["Assembly-CSharp"],
                    [
                        (0x2000L, tokS1, 0),
                        (0x2000L, tokS2, 0),
                        (0x3000L, tokS3, 0),
                        (0x3000L, tokS2, 0),
                        (0x4000L, tokLeaf, 0),
                    ]));
            File.WriteAllBytes(
                Path.Combine(spt5Dir, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                [
                    (0x2000u, 0x2040u, 0x6000u),
                    (0x3000u, 0x3040u, 0x6020u),
                ]));

            // Part A: Untrusted <OutputPath>../outside_secret</OutputPath> and obj/ DLLs must NEVER be loaded!
            const string minimalModSource = """
                namespace EscapeMod
                {
                    public sealed class Dummy { }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(
                outsideEscapeDir,
                "EscapeMod",
                minimalModSource,
                [bepinexBytes, il2cppRuntimeBytes]);
            var escapeObjDir = Path.Combine(escapeRepoDir, "obj", "Release", "net10.0");
            Directory.CreateDirectory(escapeObjDir);
            SyntheticAssemblyCompiler.WriteAssembly(
                escapeObjDir,
                "EscapeMod",
                minimalModSource,
                [bepinexBytes, il2cppRuntimeBytes]);

            var escapeCsproj = Path.Combine(escapeRepoDir, "EscapeMod.csproj");
            File.WriteAllText(
                escapeCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputPath>..\outside_secret</OutputPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(escapeRepoDir, "Dummy.cs"), minimalModSource);

            var escapeReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(escapeCsproj, spt5Dir);
            Assert.DoesNotContain(escapeReport.ScannedAssemblies, static p => p.EndsWith("EscapeMod.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(escapeReport.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);

            // Part B: Conditional Release + Debug <OutputPath> branches + built .pdata SPTIL008 waiver + overloaded Prefix waiver isolation + lambda imperative waiver
            const string multiModSource = """
                using System;
                using System.Diagnostics.CodeAnalysis;
                using EFT;
                using HarmonyLib;

                namespace MultiOutMod
                {
                    // 1. Built .pdata leaf SPTIL008 suppressed via #pragma warning disable SPTIL008
                    #pragma warning disable SPTIL008
                    [HarmonyPatch(typeof(RaidHost), nameof(RaidHost.PdataLeaf))]
                    public static class WaivedPdataLeafPatch
                    {
                        [HarmonyPrefix]
                        public static void Prefix() { }
                    }
                    #pragma warning restore SPTIL008

                    // 2. Overloaded [HarmonyPatch] methods sharing name 'Prefix':
                    //    First overload is waived (Shared1), second overload is NOT waived (Shared3) and MUST still report!
                    [HarmonyPatch]
                    public static class OverloadedPatchContainer
                    {
                        [SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY")]
                        [HarmonyPatch(typeof(RaidHost), nameof(RaidHost.Shared1))]
                        [HarmonyPrefix]
                        public static void Prefix(int a) { _ = a; }

                        [HarmonyPatch(typeof(RaidHost), nameof(RaidHost.Shared3))]
                        [HarmonyPrefix]
                        public static void Prefix(string b) { _ = b; }
                    }

                    // 3. Imperative harmony.Patch inside a lambda inside a method carrying [SuppressMessage] MUST be waived
                    public static class LambdaImperativeWaiver
                    {
                        [SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY")]
                        public static void Install(Harmony h)
                        {
                            Action run = () =>
                            {
                                var target = typeof(RaidHost).GetMethod(nameof(RaidHost.Shared1))!;
                                var prefix = typeof(LambdaImperativeWaiver).GetMethod(nameof(Hook))!;
                                h.Patch(target, new HarmonyMethod(prefix));
                            };
                            run();
                        }

                        public static void Hook() { }
                    }
                }
                """;

            var multiCsproj = Path.Combine(multiOutRepoDir, "MultiOutMod.csproj");
            File.WriteAllText(
                multiCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(Configuration)'=='Release'">
                    <OutputPath>dist\Release\</OutputPath>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(Configuration)'=='Debug'">
                    <OutputPath>dist\Debug\</OutputPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                  </ItemGroup>
                </Project>
                """);
            var multiCsPath = Path.Combine(multiOutRepoDir, "Patches.cs");
            File.WriteAllText(multiCsPath, multiModSource);

            var releaseDistDir = Path.Combine(multiOutRepoDir, "dist", "Release");
            Directory.CreateDirectory(releaseDistDir);
            SyntheticAssemblyCompiler.WriteAssembly(
                releaseDistDir,
                "MultiOutMod",
                multiModSource,
                [bepinexBytes, il2cppRuntimeBytes, harmonyBytes, acsBytes]);

            var multiReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(multiCsproj, spt5Dir);

            // Discovered Release-only build despite trailing Debug <PropertyGroup>
            Assert.Contains(multiReport.ScannedAssemblies, static p => p.EndsWith("MultiOutMod.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(multiReport.Diagnostics, static d => d.RuleId == RuleIds.UnbuiltProjectAssembly);

            // Built .pdata SPTIL008 waived!
            Assert.DoesNotContain(multiReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil008InlinedTarget);

            // Overloaded Prefix(int) (Shared1) + LambdaImperativeWaiver (Shared1) waived, while unwaived Prefix(string) (Shared3) STILL fires with exact line!
            var remainingShared = multiReport.Diagnostics.Where(static d => d.RuleId == RuleIds.SharedNativeBody).ToList();
            var survivingOverload = Assert.Single(remainingShared);
            Assert.Equal("MultiOutMod.OverloadedPatchContainer", survivingOverload.SourceType);
            Assert.Equal("Shared3", survivingOverload.TargetMember);
            Assert.Equal(multiCsPath, survivingOverload.FilePath);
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
    public void DeployedPluginsHygiene_CompiledSptil003_DuplicatePluginGuid_AndSptushonkaCoreSeparation()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_plugins_hygiene_{Guid.NewGuid():N}");
        try
        {
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins");
            var coreDir = Path.Combine(pluginsDir, "sptushonka");
            var configMgrDir = Path.Combine(coreDir, "ConfigurationManager");
            var modADir = Path.Combine(pluginsDir, "ModA");
            var modBDir = Path.Combine(pluginsDir, "ModB");
            var squatterDir = Path.Combine(pluginsDir, "CoreSquatter");
            var monoDir = Path.Combine(pluginsDir, "LegacyMono");
            Directory.CreateDirectory(configMgrDir);
            Directory.CreateDirectory(modADir);
            Directory.CreateDirectory(modBDir);
            Directory.CreateDirectory(squatterDir);
            Directory.CreateDirectory(monoDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }

                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                    public sealed class BepInDependency : Attribute
                    {
                        [Flags]
                        public enum DependencyFlags { HardDependency = 1, SoftDependency = 2 }
                        public BepInDependency(string dependencyGUID, DependencyFlags flags = DependencyFlags.HardDependency) { }
                        public BepInDependency(string dependencyGUID, string minVersion) { }
                    }
                }
                """);

            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                "namespace BepInEx.Unity.IL2CPP { public abstract class BasePlugin { public abstract void Load(); } }");

            // 1. Core sptushonka plugins (must be skipped when scanning BepInEx/plugins/, but scanned when explicitly targeted)
            var sptCoreDll = SyntheticAssemblyCompiler.WriteAssembly(
                coreDir,
                "SPTushonka.Core",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace SPTushonka.Core
                {
                    [BepInPlugin("com.sptushonka.core", "SPTushonka Core", "5.0.0")]
                    [BepInDependency("com.spt.custom", "5.0.0")]
                    public sealed class SPTCorePlugin : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            var cfgMgrDll = SyntheticAssemblyCompiler.WriteAssembly(
                configMgrDir,
                "ConfigurationManager",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ConfigurationManager
                {
                    [BepInPlugin("com.bepis.bepinex.configurationmanager", "ConfigMgr", "18.0.0")]
                    public sealed class ConfigPlugin : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            // 2. ModA: duplicate GUID with ModB + compiled SPTIL003 (legacy GUID + bare exact version + valid range + SoftDependency enum)
            var modADll = SyntheticAssemblyCompiler.WriteAssembly(
                modADir,
                "ModA",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ModA
                {
                    [BepInPlugin("com.author.dup", "ModA", "1.0.0")]
                    [BepInDependency("com.spt.core", "5.0.0")]
                    [BepInDependency("com.other.exact", "1.2.3")]
                    [BepInDependency("com.other.valid", ">=1.2.3")]
                    [BepInDependency("com.other.soft", BepInDependency.DependencyFlags.SoftDependency)]
                    public sealed class PluginA : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            // 3. ModB: duplicate GUID with ModA
            var modBDll = SyntheticAssemblyCompiler.WriteAssembly(
                modBDir,
                "ModB",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace ModB
                {
                    [BepInPlugin("COM.AUTHOR.DUP", "ModB", "2.0.0")]
                    public sealed class PluginB : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            // 4. CoreSquatter: collides with skipped sptushonka/SPTushonka.Core.dll GUID
            var squatterDll = SyntheticAssemblyCompiler.WriteAssembly(
                squatterDir,
                "CoreSquatter",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace CoreSquatter
                {
                    [BepInPlugin("com.sptushonka.core", "Squatter", "1.0.0")]
                    public sealed class SquatterPlugin : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            // 5. Non-IL2CPP Mono mod with bare version dependency -> must NOT emit compiled SPTIL003 (IL2CPP-gated!)
            var monoDll = SyntheticAssemblyCompiler.WriteAssembly(
                monoDir,
                "LegacyMono",
                """
                using BepInEx;
                namespace LegacyMono
                {
                    [BepInPlugin("com.author.mono", "MonoMod", "1.0.0")]
                    [BepInDependency("com.other.exact", "1.2.3")]
                    public sealed class MonoPlugin { }
                }
                """,
                [bepCoreBytes]);

            // A. Broad BepInEx/plugins/ scan
            var pluginsReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(pluginsDir);

            // sptushonka/ core DLLs excluded from ScannedAssemblies (and SPTCorePlugin's planted SPTIL003 not reported)
            Assert.DoesNotContain(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(sptCoreDll), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(cfgMgrDll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(modADll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(modBDll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(squatterDll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(pluginsReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(monoDll), StringComparison.OrdinalIgnoreCase));

            // Compiled-DLL SPTIL003 fires ONLY on ModA's 2 bad [BepInDependency] attributes (0 on valid range, 0 on SoftDependency, 0 on LegacyMono, 0 on skipped SPTCorePlugin)
            var sptil003 = pluginsReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid).ToList();
            Assert.Equal(2, sptil003.Count);
            Assert.All(sptil003, static d => Assert.Equal("ModA", d.AssemblyName));
            Assert.Contains(sptil003, static d => d.Message.Contains("com.spt.core", StringComparison.Ordinal));
            Assert.Contains(sptil003, static d => d.Message.Contains("1.2.3", StringComparison.Ordinal));

            // DUPLICATE_PLUGIN_GUID fires on ModA, ModB, and CoreSquatter (against skipped sptushonka/SPTushonka.Core.dll), never on SPTushonka.Core.dll itself
            var dupGuids = pluginsReport.Diagnostics.Where(static d => d.RuleId == RuleIds.DuplicatePluginGuid).ToList();
            Assert.Equal(3, dupGuids.Count);
            Assert.Contains(dupGuids, static d => d.AssemblyName == "ModA" && d.Message.Contains("ModB.dll", StringComparison.Ordinal));
            Assert.Contains(dupGuids, static d => d.AssemblyName == "ModB" && d.Message.Contains("ModA.dll", StringComparison.Ordinal));
            Assert.Contains(dupGuids, static d => d.AssemblyName == "CoreSquatter" && d.Message.Contains("SPTushonka.Core.dll", StringComparison.Ordinal));
            Assert.DoesNotContain(dupGuids, static d => d.AssemblyName == "SPTushonka.Core");

            // B. Explicitly targeting BepInEx/plugins/sptushonka MUST scan it normally
            var coreDirectReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(coreDir);
            Assert.Contains(coreDirectReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(sptCoreDll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(coreDirectReport.ScannedAssemblies, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(cfgMgrDll), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(coreDirectReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid && d.AssemblyName == "SPTushonka.Core");

            // C. Built C# project where Roslyn Engine B runs IL2CPP analyzers must NOT double-emit SPTIL003 from compiled DLL
            var builtProjDir = Path.Combine(tempRoot, "BuiltProjMod");
            var builtBinDir = Path.Combine(builtProjDir, "bin", "Debug", "net10.0");
            var refsDir = Path.Combine(tempRoot, "refs");
            Directory.CreateDirectory(builtBinDir);
            Directory.CreateDirectory(refsDir);
            File.WriteAllBytes(Path.Combine(refsDir, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(refsDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);

            const string builtProjSource = """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace BuiltProjMod
                {
                    [BepInPlugin("com.author.builtproj", "BuiltProjMod", "1.0.0")]
                    [BepInDependency("com.other.exact", "1.2.3")]
                    public sealed class BuiltPlugin : BasePlugin { public override void Load() { } }
                }
                """;
            var builtCsPath = Path.Combine(builtProjDir, "Plugin.cs");
            File.WriteAllText(builtCsPath, builtProjSource);
            var builtCsprojPath = Path.Combine(builtProjDir, "BuiltProjMod.csproj");
            File.WriteAllText(
                builtCsprojPath,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BepInEx.Core"><HintPath>{Path.Combine(refsDir, "BepInEx.Core.dll")}</HintPath></Reference>
                    <Reference Include="BepInEx.Unity.IL2CPP"><HintPath>{Path.Combine(refsDir, "BepInEx.Unity.IL2CPP.dll")}</HintPath></Reference>
                  </ItemGroup>
                </Project>
                """);
            SyntheticAssemblyCompiler.WriteAssembly(
                builtBinDir,
                "BuiltProjMod",
                builtProjSource,
                [bepCoreBytes, bepIl2CppBytes]);

            var builtProjReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(builtCsprojPath);
            var builtSptil003 = Assert.Single(
                builtProjReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid);
            Assert.Equal(builtCsPath, builtSptil003.FilePath);
            Assert.True(builtSptil003.Line > 0);

            // D. Scanning a standalone SPTushonka.Core.dll built outside BepInEx/plugins with --spt-dir must NOT self-collide with spt5Dir/BepInEx/plugins/sptushonka/SPTushonka.Core.dll
            var standaloneCoreOutDir = Path.Combine(tempRoot, "core_build_out");
            Directory.CreateDirectory(standaloneCoreOutDir);
            var standaloneCoreDll = SyntheticAssemblyCompiler.WriteAssembly(
                standaloneCoreOutDir,
                "SPTushonka.Core",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace SPTushonka.Core
                {
                    [BepInPlugin("com.sptushonka.core", "SPTushonka Core", "5.0.0")]
                    public sealed class SPTCorePlugin : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);
            var standaloneCoreReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(standaloneCoreDll, spt5Dir: tempRoot);
            Assert.DoesNotContain(standaloneCoreReport.Diagnostics, static d => d.RuleId == RuleIds.DuplicatePluginGuid);

            // E. Standalone third-party mod DLL squatting on com.sptushonka.core with --spt-dir (including .../BepInEx/interop/ with trailing slash) MUST collide with sptushonka/SPTushonka.Core.dll
            var interopDirWithTrailingSlash = Path.Combine(tempRoot, "BepInEx", "interop") + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(interopDirWithTrailingSlash);
            var standaloneSquatterReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(squatterDll, spt5Dir: interopDirWithTrailingSlash);
            Assert.Contains(
                standaloneSquatterReport.Diagnostics,
                static d => d.RuleId == RuleIds.DuplicatePluginGuid &&
                            d.AssemblyName == "CoreSquatter" &&
                            d.Message.Contains("SPTushonka.Core.dll", StringComparison.Ordinal));

            // F. Intra-assembly duplicate [BepInPlugin] GUID (two plugin classes in 1 DLL) MUST fire DUPLICATE_PLUGIN_GUID
            var intraDupDir = Path.Combine(tempRoot, "intra_dup");
            Directory.CreateDirectory(intraDupDir);
            var intraDupDll = SyntheticAssemblyCompiler.WriteAssembly(
                intraDupDir,
                "IntraDupMod",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace IntraDupMod
                {
                    [BepInPlugin("com.author.same", "One", "1.0.0")]
                    public sealed class PluginOne : BasePlugin { public override void Load() { } }

                    [BepInPlugin("com.author.same", "Two", "1.0.0")]
                    public sealed class PluginTwo : BasePlugin { public override void Load() { } }
                }
                """,
                [bepCoreBytes, bepIl2CppBytes]);
            var intraDupReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(intraDupDll);
            Assert.Equal(2, intraDupReport.Diagnostics.Count(static d => d.RuleId == RuleIds.DuplicatePluginGuid));

            // G. Directory containing ONLY sptushonka/ core DLLs returns clean 0-target scan with redacted-safe notice, and check-patches returns exit 2 with helpful hint
            var coreOnlyPluginsDir = Path.Combine(tempRoot, "core_only_root", "BepInEx", "plugins");
            var coreOnlySubdir = Path.Combine(coreOnlyPluginsDir, "sptushonka");
            Directory.CreateDirectory(coreOnlySubdir);
            File.Copy(sptCoreDll, Path.Combine(coreOnlySubdir, "SPTushonka.Core.dll"));

            var coreOnlyReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(coreOnlyPluginsDir);
            Assert.Empty(coreOnlyReport.ScannedAssemblies);
            Assert.Empty(coreOnlyReport.Diagnostics);
            var coreNotice = Assert.Single(coreOnlyReport.FreshnessNotices);
            Assert.Contains("Skipped core directory", coreNotice, StringComparison.Ordinal);

            var redactor = SptIl2CppDoctor.Core.Formatting.PathRedactor.Create(workspaceRoot: coreOnlyPluginsDir);
            using var redactedSw = new StringWriter();
            SptIl2CppDoctor.Core.Formatting.ReportFormatter.Format(coreOnlyReport, ReportFormat.Text, redactedSw, redactor: redactor);
            var redactedText = redactedSw.ToString();
            Assert.Contains("<WORKSPACE>", redactedText, StringComparison.Ordinal);
            Assert.Contains("sptushonka", redactedText, StringComparison.Ordinal);
            Assert.DoesNotContain(tempRoot, redactedText, StringComparison.OrdinalIgnoreCase);

            using var cpOut = new StringWriter();
            using var cpErr = new StringWriter();
            var cpExit = SptIl2CppDoctor.Cli.CliRunner.Run(["check-patches", coreOnlyPluginsDir], cpOut, cpErr, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, cpExit);
            Assert.Contains("skipped core directory", cpErr.ToString(), StringComparison.OrdinalIgnoreCase);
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
    public void Wave2_CompiledDllSptil003SeverityParity_AndUnbuiltProjSptil008CallerSubtraction()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave2_parity_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            var unbuiltDir = Path.Combine(tempRoot, "unbuilt_proj");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);
            Directory.CreateDirectory(unbuiltDir);

            const string bepCoreSource = """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }

                    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                    public sealed class BepInDependency : Attribute
                    {
                        [Flags]
                        public enum DependencyFlags { HardDependency = 1, SoftDependency = 2 }
                        public BepInDependency(string guid, DependencyFlags flags = DependencyFlags.HardDependency) { }
                        public BepInDependency(string guid, string version) { }
                    }
                }
                """;
            const string bepIl2CppSource = """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """;
            const string il2cppRtSource = """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }
                """;
            const string harmonySource = """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo? method) { }
                    }

                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public MethodInfo? Patch(MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null) => null;
                    }

                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch
                    {
                        protected abstract MethodBase? GetTargetMethod();
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPrefixAttribute : Attribute { }
                }
                """;
            const string acsSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT.UI
                {
                    public class BrowseCategoriesPanel : Il2CppObjectBase
                    {
                        public BrowseCategoriesPanel(IntPtr ptr) : base(ptr) { }

                        [InlinedInto(new[] { "EFT.UI.RagfairCategoriesPanel.Awake()" }, 1, 0)]
                        public void Awake() { }

                        [InlinedInto(new[] { "EFT.UI.UnpatchedCaller.Run()" }, 1, 0)]
                        public void UncoveredMethod() { }
                    }

                    public class RagfairCategoriesPanel : Il2CppObjectBase
                    {
                        public RagfairCategoriesPanel(IntPtr ptr) : base(ptr) { }
                        public void Awake() { }
                    }

                    public class UnpatchedCaller : Il2CppObjectBase
                    {
                        public UnpatchedCaller(IntPtr ptr) : base(ptr) { }
                        public void Run() { }
                    }
                }
                """;

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Core", bepCoreSource);
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx.Unity.IL2CPP", bepIl2CppSource);
            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes("Il2CppInterop.Runtime", il2cppRtSource);
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes("0Harmony", harmonySource);
            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", acsSource, [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            // 1. Engine A compiled-DLL SPTIL003 severity parity
            var depModDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "DepSeverityMod",
                """
                using BepInEx;
                using BepInEx.Unity.IL2CPP;
                namespace DepSeverityMod;
                [BepInPlugin("com.author.dep", "Dep", "1.0.0")]
                [BepInDependency("com.sptushonka.core", "5.0.0")]
                [BepInDependency("com.spt.core")]
                [BepInDependency("com.aki.singleplayer", BepInDependency.DependencyFlags.SoftDependency)]
                [BepInDependency("com.other.mod", "1.0.0")]
                public sealed class DepPlugin : BasePlugin { public override void Load() { } }
                """,
                [bepCoreBytes, bepIl2CppBytes]);

            var dllReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(depModDll);
            var sptil003 = dllReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid).ToArray();
            Assert.Equal(4, sptil003.Length);
            var corePin = Assert.Single(sptil003, static d => d.Message.Contains("'5.0.0'", StringComparison.Ordinal));
            Assert.Equal(DiagnosticSeverity.Error, corePin.Severity);
            Assert.Contains("com.sptushonka.core", corePin.Message, StringComparison.Ordinal);
            Assert.Null(corePin.TargetType);
            Assert.Null(corePin.TargetMember);
            Assert.Equal(DiagnosticSeverity.Error, Assert.Single(sptil003, static d => d.Message.Contains("com.spt.core", StringComparison.Ordinal)).Severity);
            Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(sptil003, static d => d.Message.Contains("com.aki.singleplayer", StringComparison.Ordinal)).Severity);
            var thirdPartyPin = Assert.Single(sptil003, static d => d.Message.Contains("'1.0.0'", StringComparison.Ordinal));
            Assert.Equal(DiagnosticSeverity.Warning, thirdPartyPin.Severity);
            Assert.Contains("com.other.mod", thirdPartyPin.Message, StringComparison.Ordinal);
            Assert.Null(thirdPartyPin.TargetType);
            Assert.Null(thirdPartyPin.TargetMember);

            // 2. Unbuilt .csproj + --spt5-dir suppresses SPTIL008 when all named inlining callers are patched
            var csprojPath = Path.Combine(unbuiltDir, "UnbuiltInlinedMod.csproj");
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
                Path.Combine(unbuiltDir, "Patches.cs"),
                """
                using System.Reflection;
                using EFT.UI;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;
                namespace UnbuiltInlinedMod;
                public sealed class RagfairAwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(RagfairCategoriesPanel), nameof(RagfairCategoriesPanel.Awake));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class CoveredBrowseAwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BrowseCategoriesPanel), nameof(BrowseCategoriesPanel.Awake));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class UncoveredBrowsePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BrowseCategoriesPanel), nameof(BrowseCategoriesPanel.UncoveredMethod));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class ImperativeSiblingPatches
                {
                    public static void Prefix() { }
                    public static void Load()
                    {
                        var h = new Harmony("com.test.imp");
                        var prefix = new HarmonyMethod(typeof(ImperativeSiblingPatches).GetMethod(nameof(Prefix)));
                        // Covered imperative sibling and uncovered imperative sibling inside the SAME Load() method
                        h.Patch(AccessTools.Method(typeof(BrowseCategoriesPanel), nameof(BrowseCategoriesPanel.Awake)), prefix: prefix);
                        h.Patch(AccessTools.Method(typeof(BrowseCategoriesPanel), nameof(BrowseCategoriesPanel.UncoveredMethod)), prefix: prefix);
                    }
                }
                """);

            var unbuiltReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var unbuilt008 = unbuiltReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(2, unbuilt008.Length);
            Assert.All(unbuilt008, static d => Assert.Contains("UncoveredMethod", d.Message, StringComparison.Ordinal));
            Assert.Contains(unbuilt008, static d => d.SourceType == "UnbuiltInlinedMod.UncoveredBrowsePatch");
            Assert.Contains(unbuilt008, static d => d.SourceType == "UnbuiltInlinedMod.ImperativeSiblingPatches");

            // 3. Built .csproj + --spt5-dir MUST ALSO suppress covered SPTIL008 (preventing Engine B from leaking what Engine A suppressed)
            var builtBinDir = Path.Combine(unbuiltDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(builtBinDir);
            var patchesSource = File.ReadAllText(Path.Combine(unbuiltDir, "Patches.cs"));
            var builtModBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnbuiltInlinedMod",
                patchesSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppRtBytes, harmonyBytes, acsBytes]);
            File.WriteAllBytes(Path.Combine(builtBinDir, "UnbuiltInlinedMod.dll"), builtModBytes);

            var builtReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            var built008 = builtReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(2, built008.Length);
            Assert.All(built008, static d => Assert.Contains("UncoveredMethod", d.Message, StringComparison.Ordinal));
            Assert.DoesNotContain(built008, static d => d.SourceType == "UnbuiltInlinedMod.CoveredBrowseAwakePatch");
            Assert.Contains(built008, static d => d.SourceType == "UnbuiltInlinedMod.UncoveredBrowsePatch");
            Assert.Contains(built008, static d => d.SourceType == "UnbuiltInlinedMod.ImperativeSiblingPatches");

            // 4. Built .csproj where a ModulePatch targets the inlined method and ONLY an imperative harmony.Patch(...) covers its caller
            //    must also suppress Engine A's SPTIL008 (matching unbuilt-project behavior).
            var impCallerDir = Path.Combine(tempRoot, "built_imp_caller_proj");
            var impCallerBinDir = Path.Combine(impCallerDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(impCallerBinDir);
            var impCallerCsprojPath = Path.Combine(impCallerDir, "BuiltImpCallerMod.csproj");
            File.WriteAllText(
                impCallerCsprojPath,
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
            const string impCallerSource = """
                using System.Reflection;
                using EFT.UI;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;
                namespace BuiltImpCallerMod;
                public sealed class CoveredBrowseAwakePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BrowseCategoriesPanel), nameof(BrowseCategoriesPanel.Awake));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class ImperativeCallerCoverage
                {
                    public static void Prefix() { }
                    public static void Load()
                    {
                        var h = new Harmony("com.test.impcaller");
                        var prefix = new HarmonyMethod(typeof(ImperativeCallerCoverage).GetMethod(nameof(Prefix)));
                        h.Patch(AccessTools.Method(typeof(RagfairCategoriesPanel), nameof(RagfairCategoriesPanel.Awake)), prefix: prefix);
                    }
                }
                """;
            File.WriteAllText(Path.Combine(impCallerDir, "Patches.cs"), impCallerSource);
            var impCallerBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BuiltImpCallerMod",
                impCallerSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppRtBytes, harmonyBytes, acsBytes]);
            File.WriteAllBytes(Path.Combine(impCallerBinDir, "BuiltImpCallerMod.dll"), impCallerBytes);

            var builtImpCallerReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(impCallerCsprojPath, spt5Dir: spt5Root);
            Assert.DoesNotContain(builtImpCallerReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil008InlinedTarget);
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
    public void Wave3_Net6CoreClrLocalRefProject_RunsRoslynWithAccurateDefines_AndWin64SlotGuardedDowngradesInUnbuiltSource()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_tfm_shared_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "net6_local_mod");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }
                    public abstract class BaseUnityPlugin { }
                }
                """);
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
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
                        public HarmonyMethod(MethodInfo? method) { }
                    }

                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public MethodInfo? Patch(MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null) => null;
                    }

                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    }
                }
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
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class GuardedAlpha : Il2CppObjectBase
                    {
                        public GuardedAlpha(IntPtr ptr) : base(ptr) { }
                        public int Guarded() => 1;
                    }
                    public class GuardedBeta : Il2CppObjectBase
                    {
                        public GuardedBeta(IntPtr ptr) : base(ptr) { }
                        public int Peer() => 1;
                    }
                    public static class StaticFolded
                    {
                        public static int UnguardedA() => 1;
                        public static int UnguardedB() => 1;
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, acsBytes);

            using (var acsIdx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(acsPath))
            {
                var guardedToken = acsIdx.FindType("EFT.GuardedAlpha")!.FindMethods("Guarded").Single().MetadataToken;
                var peerToken = acsIdx.FindType("EFT.GuardedBeta")!.FindMethods("Peer").Single().MetadataToken;
                var unguardedAToken = acsIdx.FindType("EFT.StaticFolded")!.FindMethods("UnguardedA").Single().MetadataToken;
                var unguardedBToken = acsIdx.FindType("EFT.StaticFolded")!.FindMethods("UnguardedB").Single().MetadataToken;

                File.WriteAllBytes(
                    Path.Combine(interopDir, "MethodAddressToToken.db"),
                    MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                        ["Assembly-CSharp"],
                        [
                            (0x1000L, guardedToken, 0),
                            (0x1000L, peerToken, 0),
                            (0x2000L, unguardedAToken, 0),
                            (0x2000L, unguardedBToken, 0),
                        ]));
            }

            var csprojPath = Path.Combine(modDir, "Net6LocalMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net6.0</TargetFramework>
                    <GamePath>D:\NonExistent\EFT</GamePath>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="$(GamePath)\BepInEx\core\*.dll" />
                    <Reference Include="$(GamePath)\BepInEx\interop\*.dll" />
                    <Reference Include="$(GamePath)\BepInEx\plugins\sptushonka\*.dll" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(
                Path.Combine(modDir, "Plugin.cs"),
                """
                using System.Reflection;
                using BepInEx;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace Net6LocalMod;

                #if NET6_0_OR_GREATER
                [BepInPlugin("com.test.net6", "Net6", "1.0.0")]
                public sealed class BadLegacyPlugin : BaseUnityPlugin { }
                #endif

                #if NET10_0
                [BepInPlugin("com.test.net10", "Net10", "1.0.0")]
                public sealed class ShouldNotCompileUnderNet6 : BaseUnityPlugin { }
                #endif

                public sealed class GuardedSharedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(GuardedAlpha), nameof(GuardedAlpha.Guarded));
                    [PatchPrefix] public static void Prefix() { }
                }

                public sealed class UnguardedSharedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(StaticFolded), nameof(StaticFolded.UnguardedA));
                    [PatchPrefix] public static void Prefix() { }
                }
                """);

            var report = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);

            // 1. net6.0 warns on TFM, skips false NUGET_SOURCE_MAPPING, and runs Roslyn with NET6_0_OR_GREATER (not NET10_0)
            var tfmDiag = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.TargetFrameworkMismatch);
            Assert.Equal(DiagnosticSeverity.Warning, tfmDiag.Severity);
            Assert.DoesNotContain(report.Diagnostics, static d => d.RuleId == RuleIds.NuGetSourceMapping);

            var sptil001 = Assert.Single(report.Diagnostics, static d => d.RuleId == RuleIds.Sptil001BaseUnityPluginOnIl2Cpp);
            Assert.Contains("BadLegacyPlugin", sptil001.Message, StringComparison.Ordinal);

            // 2. Unbuilt RoslynPatchDiscovery downgrades Win64SlotGuarded to Info/ManualCheck while keeping Unguarded Warning/ConfirmedTrap
            var shared = report.Diagnostics.Where(static d => d.RuleId == RuleIds.SharedNativeBody).ToArray();
            Assert.Equal(2, shared.Length);

            var guarded = Assert.Single(shared, static d => d.TargetMember == "Guarded");
            Assert.Contains("Win64SlotGuarded", guarded.Message, StringComparison.Ordinal);
            Assert.Equal(DiagnosticSeverity.Info, guarded.Severity);
            Assert.Equal(DiagnosticCertainty.ManualCheck, guarded.Certainty);

            var unguarded = Assert.Single(shared, static d => d.TargetMember == "UnguardedA");
            Assert.Contains("Unguarded", unguarded.Message, StringComparison.Ordinal);
            Assert.Equal(DiagnosticSeverity.Warning, unguarded.Severity);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, unguarded.Certainty);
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
    public void Sptil008_InlinedIntoDiagnostics_IncludeNativeRvaWhenDbLoaded_AndPreserveBaselineKeys()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_008_rva_{Guid.NewGuid():N}");
        try
        {
            var spt5WithDb = Path.Combine(tempRoot, "spt5_with_db");
            var spt5NoDb = Path.Combine(tempRoot, "spt5_no_db");
            var modDir = Path.Combine(tempRoot, "mod");

            foreach (var root in new[] { spt5WithDb, spt5NoDb })
            {
                Directory.CreateDirectory(Path.Combine(root, "BepInEx", "core"));
                Directory.CreateDirectory(Path.Combine(root, "BepInEx", "interop"));
            }

            Directory.CreateDirectory(modDir);

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class CallerCountAttribute : Attribute
                    {
                        public CallerCountAttribute(int count) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }
                """);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public static class AccessTools
                    {
                        public static MethodInfo Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => type.GetMethod(name, parameters ?? Type.EmptyTypes)!;
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    [AttributeUsage(AttributeTargets.Method)] public sealed class PatchPrefixAttribute : Attribute { }
                    public abstract class ModulePatch { protected abstract MethodBase? GetTargetMethod(); }
                }
                """);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public sealed class TargetHost : Il2CppObjectBase
                    {
                        public TargetHost(IntPtr ptr) : base(ptr) { }

                        private static readonly IntPtr NativeMethodInfoPtr_NamedInlined_Public_Void_0 = IntPtr.Zero;
                        private static readonly IntPtr NativeMethodInfoPtr_GameForward_Public_Void_0 = IntPtr.Zero;
                        private static readonly IntPtr NativeMethodInfoPtr_GlobalForward_Public_Void_0 = IntPtr.Zero;
                        private static readonly IntPtr NativeMethodInfoPtr_Overloaded_Public_Void_Int32_0 = IntPtr.Zero;
                        private static readonly IntPtr NativeMethodInfoPtr_Overloaded_Public_Void_String_0 = IntPtr.Zero;

                        [CallerCount(0)]
                        [InlinedInto(new[] { "EFT.TargetHost.Outer()" }, 1, 0)]
                        public void NamedInlined() { }

                        [CallerCount(0)]
                        [InlinedInto(new string[0], 0, 0, "EFT.TargetHost.RealCallee()")]
                        public void GameForward() { }

                        [CallerCount(0)]
                        [InlinedInto(new string[0], 0, 0, "UnityEngine.Object.op_Equality(Object, Object)")]
                        public void GlobalForward() { }

                        [CallerCount(0)]
                        [InlinedInto(new string[0], 0, 0)]
                        public void Overloaded(int a) { }

                        [CallerCount(0)]
                        [InlinedInto(new string[0], 0, 0)]
                        public void Overloaded(string s) { }
                    }
                }
                """,
                [il2cppRtBytes]);

            foreach (var root in new[] { spt5WithDb, spt5NoDb })
            {
                File.WriteAllBytes(Path.Combine(root, "BepInEx", "core", "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
                File.WriteAllBytes(Path.Combine(root, "BepInEx", "core", "0Harmony.dll"), harmonyBytes);
                File.WriteAllBytes(Path.Combine(root, "BepInEx", "interop", "Assembly-CSharp.dll"), acsBytes);
            }

            var acsPathWithDb = Path.Combine(spt5WithDb, "BepInEx", "interop", "Assembly-CSharp.dll");
            using (var acsIdx = SptIl2CppDoctor.Core.Metadata.InteropAssemblyIndex.Load(acsPathWithDb))
            {
                var host = acsIdx.FindType("EFT.TargetHost")!;
                var namedToken = host.FindMethods("NamedInlined").Single().MetadataToken;
                var gameFwdToken = host.FindMethods("GameForward").Single().MetadataToken;
                var globalFwdToken = host.FindMethods("GlobalForward").Single().MetadataToken;
                var overloadedMethods = host.FindMethods("Overloaded").ToArray();
                var intOverloadToken = overloadedMethods.Single(static m => m.Parameters.Count == 1 && m.Parameters[0].Type.FullName == "System.Int32").MetadataToken;
                var strOverloadToken = overloadedMethods.Single(static m => m.Parameters.Count == 1 && m.Parameters[0].Type.FullName == "System.String").MetadataToken;

                File.WriteAllBytes(
                    Path.Combine(spt5WithDb, "BepInEx", "interop", "MethodAddressToToken.db"),
                    MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                        ["Assembly-CSharp"],
                        [
                            (0x11110L, namedToken, 0),
                            (0x22220L, gameFwdToken, 0),
                            (0x33330L, globalFwdToken, 0),
                            (0x44440L, intOverloadToken, 0),
                            (0x55550L, strOverloadToken, 0),
                        ]));
            }

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "InlinedRvaMod",
                """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;
                namespace InlinedRvaMod;
                public sealed class NamedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(TargetHost), nameof(TargetHost.NamedInlined));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class GameFwdPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(TargetHost), nameof(TargetHost.GameForward));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class GlobalFwdPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(TargetHost), nameof(TargetHost.GlobalForward));
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class OverloadedIntPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(TargetHost), nameof(TargetHost.Overloaded), [typeof(int)]);
                    [PatchPrefix] public static void Prefix() { }
                }
                public sealed class OverloadedStrPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(TargetHost), nameof(TargetHost.Overloaded), [typeof(string)]);
                    [PatchPrefix] public static void Prefix() { }
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var withDbReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDll, spt5Dir: spt5WithDb);
            var withDb008 = withDbReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(5, withDb008.Length);
            Assert.Contains("(RVA 0x11110)", Assert.Single(withDb008, static d => d.SourceType == "InlinedRvaMod.NamedPatch").Message, StringComparison.Ordinal);
            Assert.Contains("(RVA 0x22220)", Assert.Single(withDb008, static d => d.SourceType == "InlinedRvaMod.GameFwdPatch").Message, StringComparison.Ordinal);
            Assert.Contains("(RVA 0x33330)", Assert.Single(withDb008, static d => d.SourceType == "InlinedRvaMod.GlobalFwdPatch").Message, StringComparison.Ordinal);
            Assert.Contains("(RVA 0x44440)", Assert.Single(withDb008, static d => d.SourceType == "InlinedRvaMod.OverloadedIntPatch").Message, StringComparison.Ordinal);
            Assert.Contains("(RVA 0x55550)", Assert.Single(withDb008, static d => d.SourceType == "InlinedRvaMod.OverloadedStrPatch").Message, StringComparison.Ordinal);

            var noDbReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(modDll, spt5Dir: spt5NoDb);
            var noDb008 = noDbReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            Assert.Equal(5, noDb008.Length);
            Assert.All(noDb008, static d => Assert.DoesNotContain("RVA 0x", d.Message, StringComparison.Ordinal));

            // Portable --baseline snapshot from pre-RVA report must still match all 5 RVA-enriched findings
            using var baselineWriter = new StringWriter();
            SptIl2CppDoctor.Core.Formatting.JsonReportRenderer.Render(noDbReport, baselineWriter);
            var snapshot = SptIl2CppDoctor.Core.Analysis.BaselineFilter.Parse(baselineWriter.ToString(), "pre-rva.json");
            var filtered = SptIl2CppDoctor.Core.Analysis.BaselineFilter.Apply(withDbReport, snapshot);
            Assert.Empty(filtered.Diagnostics);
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
    public void Bl181_Sptil008_HandlerKindCoverage_EnforcesPrefixRuleAcrossUnbuiltBuiltAndImperativePaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_bl181_cli_{Guid.NewGuid():N}");
        try
        {
            var spt5Root = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Root, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Root, "BepInEx", "interop");
            var projDir = Path.Combine(tempRoot, "proj");
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(projDir);

            var bepCoreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Core",
                """
                using System;
                namespace BepInEx
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class BepInPlugin : Attribute
                    {
                        public BepInPlugin(string guid, string name, string version) { }
                    }
                }
                """);
            var bepIl2CppBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx.Unity.IL2CPP",
                """
                namespace BepInEx.Unity.IL2CPP
                {
                    public abstract class BasePlugin { public abstract void Load(); }
                }
                """);
            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.All)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo = null) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public IntPtr Pointer { get; }
                        public Il2CppObjectBase(IntPtr pointer) => Pointer = pointer;
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    using System.Reflection;
                    public abstract class ModulePatch
                    {
                        protected abstract MethodBase? GetTargetMethod();
                    }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class PatchPrefixAttribute : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class PatchPostfixAttribute : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class PatchFinalizerAttribute : Attribute { }
                }
                """);
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type declaringType, string methodName) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyPrefix : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyPostfix : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyFinalizer : Attribute { }
                    public sealed class HarmonyMethod
                    {
                        public HarmonyMethod(MethodInfo? method) { }
                    }
                    public sealed class Harmony
                    {
                        public Harmony(string id) { }
                        public MethodInfo? Patch(
                            MethodBase? original,
                            HarmonyMethod? prefix = null,
                            HarmonyMethod? postfix = null,
                            HarmonyMethod? transpiler = null,
                            HarmonyMethod? finalizer = null,
                            HarmonyMethod? ilmanipulator = null) => null;
                    }
                    public static class AccessTools
                    {
                        public static MethodInfo? Method(Type type, string name) => null;
                    }
                }
                """);
            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class BotOwner : Il2CppObjectBase
                    {
                        public BotOwner(IntPtr p) : base(p) { }
                        public void Activate() { }
                    }
                    public class BotHearingSensor : Il2CppObjectBase
                    {
                        public BotHearingSensor(IntPtr p) : base(p) { }

                        [InlinedInto(new[] { "EFT.BotOwner.Activate()" }, 1, 0)]
                        public void Init() { }

                        [InlinedInto(new[] { "EFT.ZeroCaller.Run()" }, 1, 0)]
                        public void InitZero() { }

                        [InlinedInto(new[] { "EFT.HarmonyPostfixCaller.Run()" }, 1, 0)]
                        public void InitHarmonyPostfix() { }

                        [InlinedInto(new[] { "EFT.HarmonyPrefixCaller.Run()" }, 1, 0)]
                        public void InitHarmonyPrefix() { }

                        [InlinedInto(new[] { "EFT.ImpPostfixCaller.Run()" }, 1, 0)]
                        public void InitImpPostfix() { }

                        [InlinedInto(new[] { "EFT.ImpZeroCaller.Run()" }, 1, 0)]
                        public void InitImpZero() { }

                        [InlinedInto(new[] { "EFT.ImpPrefixCaller.Run()" }, 1, 0)]
                        public void InitImpPrefix() { }
                    }
                    public class ZeroCaller : Il2CppObjectBase { public ZeroCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class HarmonyPostfixCaller : Il2CppObjectBase { public HarmonyPostfixCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class HarmonyPrefixCaller : Il2CppObjectBase { public HarmonyPrefixCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class ImpPostfixCaller : Il2CppObjectBase { public ImpPostfixCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class ImpZeroCaller : Il2CppObjectBase { public ImpZeroCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class ImpPrefixCaller : Il2CppObjectBase { public ImpPrefixCaller(IntPtr p) : base(p) { } public void Run() { } }
                    public class CutscenesClientController : Il2CppObjectBase
                    {
                        public CutscenesClientController(IntPtr p) : base(p) { }
                        public void TimelineShowed(string id, bool skip) { }
                    }
                    public class CutscenesServerController : Il2CppObjectBase
                    {
                        public CutscenesServerController(IntPtr p) : base(p) { }

                        [InlinedInto(new[] { "EFT.CutscenesClientController.TimelineShowed(String, Boolean)" }, 1, 0)]
                        public void PlayerViewCutsceneComplete() { }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Core.dll"), bepCoreBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), bepIl2CppBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var csprojPath = Path.Combine(projDir, "HandlerKindsCliMod.csproj");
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

            const string modSource = """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace HandlerKindsCliMod;

                // ModulePatch callers
                public sealed class ActivateBotComponentPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotOwner), nameof(BotOwner.Activate));
                    [PatchPostfix] public static void PatchPostfix() { }
                }

                public sealed class TimelineShowedPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesClientController), nameof(CutscenesClientController.TimelineShowed));
                    [PatchPrefix] public static void Prefix(ref bool skip) { skip = true; }
                }

                public sealed class ZeroHandlerCallerPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(ZeroCaller), nameof(ZeroCaller.Run));
                }

                // [HarmonyPatch] callers
                [HarmonyPatch(typeof(HarmonyPostfixCaller), nameof(HarmonyPostfixCaller.Run))]
                public static class HarmonyPostfixCallerPatch
                {
                    [HarmonyPostfix] public static void After() { }
                }

                [HarmonyPatch(typeof(HarmonyPrefixCaller), nameof(HarmonyPrefixCaller.Run))]
                public static class HarmonyPrefixCallerPatch
                {
                    public static void Prefix() { }
                }

                // ModulePatch callees
                // 1. Prefix callee vs Postfix-only caller -> KEEP SPTIL008
                public sealed class HearingSensorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 2. Postfix callee vs Postfix-only caller -> SUPPRESS SPTIL008
                public sealed class PostfixOnInitPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchPostfix] public static void PatchPostfix() { }
                }

                // 3. Mixed Prefix+Postfix+Finalizer callee vs void Prefix caller -> SUPPRESS SPTIL008
                public sealed class CutsceneCompletePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesServerController), nameof(CutscenesServerController.PlayerViewCutsceneComplete));
                    [PatchPrefix] public static void Prefix() { }
                    [PatchPostfix] public static void Postfix() { }
                    [PatchFinalizer] public static void Finalizer() { }
                }

                // 4. Prefix callee vs 0-handler caller -> KEEP SPTIL008
                public sealed class ZeroCallerTargetPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitZero));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // 5. [HarmonyPatch] Prefix callee vs [HarmonyPatch] Postfix-only caller -> KEEP SPTIL008
                [HarmonyPatch(typeof(BotHearingSensor), nameof(BotHearingSensor.InitHarmonyPostfix))]
                public static class HarmonyPrefixOnPostfixCallerPatch
                {
                    [HarmonyPrefix] public static bool Before() => false;
                }

                // 6. [HarmonyPatch] Prefix callee vs [HarmonyPatch] Prefix caller -> SUPPRESS SPTIL008
                [HarmonyPatch(typeof(BotHearingSensor), nameof(BotHearingSensor.InitHarmonyPrefix))]
                public static class HarmonyPrefixOnPrefixCallerPatch
                {
                    public static void Prefix() { }
                }

                // 7. Imperative Harmony.Patch callers and callees
                public static class ImperativePatches
                {
                    public static void Handler() { }
                    public static void Apply()
                    {
                        var h = new Harmony("com.test.bl181");
                        var hm = new HarmonyMethod(typeof(ImperativePatches).GetMethod(nameof(Handler)));

                        // Callers: Postfix-only (named), 0-handler (omitted/null), and Prefix (positional)
                        h.Patch(AccessTools.Method(typeof(ImpPostfixCaller), nameof(ImpPostfixCaller.Run)), postfix: hm);
                        h.Patch(AccessTools.Method(typeof(ImpZeroCaller), nameof(ImpZeroCaller.Run)), null, null);
                        h.Patch(AccessTools.Method(typeof(ImpPrefixCaller), nameof(ImpPrefixCaller.Run)), hm);

                        // Callee A: Prefix vs Postfix-only imperative caller -> KEEP SPTIL008
                        h.Patch(AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitImpPostfix)), prefix: hm);
                        // Callee B: Postfix vs Postfix-only imperative caller -> SUPPRESS SPTIL008
                        h.Patch(AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitImpPostfix)), postfix: hm);
                        // Callee C: Prefix vs 0-handler imperative caller -> KEEP SPTIL008
                        h.Patch(AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitImpZero)), prefix: hm);
                        // Callee D: Prefix vs positional Prefix imperative caller -> SUPPRESS SPTIL008
                        h.Patch(AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.InitImpPrefix)), hm);
                    }
                }
                """;
            File.WriteAllText(Path.Combine(projDir, "Patches.cs"), modSource);

            static void AssertExpectedSptil008(DoctorReport report)
            {
                var sptil008 = report.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
                Assert.Equal(5, sptil008.Length);
                Assert.Contains(sptil008, static d => d.SourceType == "HandlerKindsCliMod.HearingSensorPatch");
                Assert.Contains(sptil008, static d => d.SourceType == "HandlerKindsCliMod.ZeroCallerTargetPatch");
                Assert.Contains(sptil008, static d => d.SourceType == "HandlerKindsCliMod.HarmonyPrefixOnPostfixCallerPatch");
                Assert.Contains(sptil008, static d => d.SourceType == "HandlerKindsCliMod.ImperativePatches" && d.Message.Contains("InitImpPostfix", StringComparison.Ordinal));
                Assert.Contains(sptil008, static d => d.SourceType == "HandlerKindsCliMod.ImperativePatches" && d.Message.Contains("InitImpZero", StringComparison.Ordinal));

                Assert.DoesNotContain(sptil008, static d => d.SourceType == "HandlerKindsCliMod.PostfixOnInitPatch");
                Assert.DoesNotContain(sptil008, static d => d.SourceType == "HandlerKindsCliMod.CutsceneCompletePatch");
                Assert.DoesNotContain(sptil008, static d => d.SourceType == "HandlerKindsCliMod.HarmonyPrefixOnPrefixCallerPatch");
                Assert.DoesNotContain(sptil008, static d => d.Message.Contains("InitImpPrefix", StringComparison.Ordinal));
            }

            // Path A: Unbuilt .csproj
            var unbuiltReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            AssertExpectedSptil008(unbuiltReport);

            // Path B: Built .csproj (same source compiled into bin/Debug/net10.0)
            var builtBinDir = Path.Combine(projDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(builtBinDir);
            var builtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "HandlerKindsCliMod",
                modSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppRtBytes, harmonyBytes, acsBytes]);
            File.WriteAllBytes(Path.Combine(builtBinDir, "HandlerKindsCliMod.dll"), builtBytes);

            var builtReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(csprojPath, spt5Dir: spt5Root);
            AssertExpectedSptil008(builtReport);

            // Path C: Built .csproj where Engine A emits SPTIL008 on ModulePatch callees and ONLY imperative harmony.Patch(...) covers callers
            var impBuiltDir = Path.Combine(tempRoot, "built_imp_only");
            var impBuiltBinDir = Path.Combine(impBuiltDir, "bin", "Debug", "net10.0");
            Directory.CreateDirectory(impBuiltBinDir);
            var impBuiltCsproj = Path.Combine(impBuiltDir, "BuiltImpKindsMod.csproj");
            File.WriteAllText(
                impBuiltCsproj,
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
            const string impBuiltSource = """
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace BuiltImpKindsMod;

                // Postfix-only imperative caller MUST NOT suppress Engine A's Prefix HearingSensorPatch
                public sealed class HearingSensorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.Init));
                    [PatchPrefix] public static bool PatchPrefix() => false;
                }

                // Prefix imperative caller MUST suppress Engine A's mixed CutsceneCompletePatch
                public sealed class CutsceneCompletePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => AccessTools.Method(typeof(CutscenesServerController), nameof(CutscenesServerController.PlayerViewCutsceneComplete));
                    [PatchPrefix] public static void Prefix() { }
                    [PatchPostfix] public static void Postfix() { }
                    [PatchFinalizer] public static void Finalizer() { }
                }

                public static class ImperativeCallerOnly
                {
                    public static void Handler() { }
                    public static void Load()
                    {
                        var h = new Harmony("com.test.builtimp");
                        var hm = new HarmonyMethod(typeof(ImperativeCallerOnly).GetMethod(nameof(Handler)));
                        h.Patch(AccessTools.Method(typeof(BotOwner), nameof(BotOwner.Activate)), null, hm);
                        h.Patch(AccessTools.Method(typeof(CutscenesClientController), nameof(CutscenesClientController.TimelineShowed)), prefix: hm);
                    }
                }
                """;
            File.WriteAllText(Path.Combine(impBuiltDir, "Patches.cs"), impBuiltSource);
            var impBuiltBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BuiltImpKindsMod",
                impBuiltSource,
                [bepCoreBytes, bepIl2CppBytes, il2cppRtBytes, harmonyBytes, acsBytes]);
            File.WriteAllBytes(Path.Combine(impBuiltBinDir, "BuiltImpKindsMod.dll"), impBuiltBytes);

            var impBuiltReport = SptIl2CppDoctor.Core.Analysis.UnifiedEngineScanner.Scan(impBuiltCsproj, spt5Dir: spt5Root);
            var impBuilt008 = impBuiltReport.Diagnostics.Where(static d => d.RuleId == RuleIds.Sptil008InlinedTarget).ToArray();
            var impHearing = Assert.Single(impBuilt008);
            Assert.Equal("BuiltImpKindsMod.HearingSensorPatch", impHearing.SourceType);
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
