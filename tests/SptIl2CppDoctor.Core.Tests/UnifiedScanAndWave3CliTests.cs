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
                var code = CliRunner.Run(["check-project", csprojPath, "--format", "json", "--fail-on", "warn"], outProj, errProj);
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
                    errSymText);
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
                    errSymJson);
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
                    errSymSarif);
                Assert.Equal(2, code);
                Assert.Equal(string.Empty, outSymSarif.ToString());
                Assert.NotEmpty(errSymSarif.ToString());
            }

            // Passing --spt4-dir to scan is rejected loudly instead of silently ignored
            using (var outScanBadOpt = new StringWriter())
            using (var errScanBadOpt = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt4-dir", spt4Dir, "--spt5-dir", spt5Root],
                    outScanBadOpt,
                    errScanBadOpt);
                Assert.Equal(2, code);
                Assert.Equal(string.Empty, outScanBadOpt.ToString());
                Assert.Contains("--spt4-dir", errScanBadOpt.ToString(), StringComparison.Ordinal);
            }

            // C. Unified scan via CliRunner (chains check-project + check-patches + diff-api across text, json, and sarif!)
            foreach (var fmt in new[] { "text", "json", "sarif" })
            {
                using var outScan = new StringWriter();
                using var errScan = new StringWriter();
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Root, "--format", fmt, "--fail-on", "error"],
                    outScan,
                    errScan);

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
                stderr);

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
}
