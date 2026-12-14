using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class SymbolAnchorMapperTests
{
    [Fact]
    public void Map_SyntheticLocalGameSmethod8_AndPdmConfidenceBands_NeverSilentlyGuess()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sym_test_{Guid.NewGuid():N}");
        try
        {
            var spt4Managed = Path.Combine(tempRoot, "spt4", "EscapeFromTarkov_Data", "Managed");
            var spt5Interop = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var mod41Dir = Path.Combine(tempRoot, "mod41");
            Directory.CreateDirectory(spt4Managed);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(mod41Dir);

            // Mirrors real 4.1 EFT.LocalGame + EmbeddedProfiler + GameObjectExtensions + AFKMonitor shapes
            const string spt4Source = """
                using System;
                using System.Collections;
                using System.Threading.Tasks;

                namespace EFT
                {
                    public class WavesSettings { }
                    public class WildSpawnWave { }
                    public class BossLocationSpawn { }
                    public class BotControllerSettings { }
                    public interface ISpawnSystem { }

                    public class LocalGame
                    {
                        public static LocalGame Create(WavesSettings w) => new();
                        public virtual void LateUpdate() { }
                        public virtual Task vmethod_1(BotControllerSettings s, ISpawnSystem sp) => Task.CompletedTask;
                        public virtual IEnumerator vmethod_5(Action run) { yield break; }
                        public virtual IEnumerator vmethod_2() { yield break; }
                        public virtual void Spawn() { }
                        public static WildSpawnWave[] ModifySettings(WavesSettings w, WildSpawnWave[] waves) => waves;
                        public static BossLocationSpawn[] smethod_8(bool isPve, WavesSettings w, BossLocationSpawn[] bossWaves) => bossWaves;
                        public Task<object> CreateBotByProfile(int id) => Task.FromResult(new object());
                        public virtual void vmethod_0() { }
                        public virtual void Stop(string id) { }
                        public virtual void CleanUp() { }
                    }

                    public class ProfilerHost
                    {
                        public struct CG_Struct0 { public int Id; }
                        public void CreateNewProfilerLogFile() { }
                        public void PruneAllFiles() { }
                        // 1. High-confidence PDM: unique () -> string signature after PruneAllFiles
                        public string CG_CreateNewProfilerLogFile() => "";
                        // 2. Medium-confidence PDM: unique 2-param static local function whose first param type drifted (bool -> int) in 5.0
                        public static int CG_smethod_0(bool oldMode, ref CG_Struct0 closure) => 0;
                    }

                    public class AFKMonitor
                    {
                        public void TryQuitApplication() { }
                        public void QuitApplication() { }
                        // 3. Ambiguous PDM: three identical () -> void local functions
                        public void CG_TryQuitApplication() { }
                        public void CG_TryQuitApplication1() { }
                        public void CG_TryQuitApplication2() { }
                    }
                }
                """;

            const string spt5Source = """
                using System;
                using System.Collections;

                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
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
                        public Il2CppObjectBase(IntPtr ptr) { }
                    }
                }

                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    public class Il2CppReferenceArray<T> : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Il2CppReferenceArray(IntPtr ptr) : base(ptr) { }
                    }
                }

                namespace Il2CppSystem
                {
                    public class Action : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Action(IntPtr ptr) : base(ptr) { }
                    }
                }

                namespace Il2CppSystem.Collections
                {
                    public interface IEnumerator { }
                }

                namespace Il2CppSystem.Threading.Tasks
                {
                    public class Task : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Task(IntPtr ptr) : base(ptr) { }
                    }

                    public class Task<T> : Task
                    {
                        public Task(IntPtr ptr) : base(ptr) { }
                    }
                }

                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;
                    using Il2CppInterop.Runtime.InteropTypes.Arrays;

                    public enum ELocalMode { Local, Pve }
                    public class WavesSettings : Il2CppObjectBase { public WavesSettings(IntPtr p) : base(p) { } }
                    public class WildSpawnWave : Il2CppObjectBase { public WildSpawnWave(IntPtr p) : base(p) { } }
                    public class BossLocationSpawn : Il2CppObjectBase { public BossLocationSpawn(IntPtr p) : base(p) { } }
                    public class BotControllerSettings : Il2CppObjectBase { public BotControllerSettings(IntPtr p) : base(p) { } }
                    public interface ISpawnSystem { }

                    public class LocalGame : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        private static readonly IntPtr NativeFieldInfoPtr_Bots = new IntPtr(2);

                        static LocalGame() { }
                        public LocalGame() : base(IntPtr.Zero) { }
                        public LocalGame(IntPtr ptr) : base(ptr) { }

                        public static LocalGame Create(WavesSettings w) { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual void LateUpdate() { _ = NativeMethodInfoPtr_Stub; }
                        public virtual Il2CppSystem.Threading.Tasks.Task LocalBotsSpawnInitialization() { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual Il2CppSystem.Threading.Tasks.Task LocalBotsControllerInitialization(BotControllerSettings s, ISpawnSystem sp) { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual Il2CppSystem.Collections.IEnumerator SessionRun(Il2CppSystem.Action run) { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual Il2CppSystem.Collections.IEnumerator InitSessionUI() { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public Il2CppSystem.Collections.IEnumerator ShowCountdown() { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public Il2CppSystem.Collections.IEnumerator ShowIntroVideo() { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual void Spawn() { _ = NativeMethodInfoPtr_Stub; }
                        public static Il2CppReferenceArray<WildSpawnWave> ModifySettings(WavesSettings w, Il2CppReferenceArray<WildSpawnWave> waves) { _ = NativeMethodInfoPtr_Stub; return waves; }
                        public static Il2CppReferenceArray<BossLocationSpawn> ModifyBossWaveSettings(ELocalMode mode, WavesSettings w, Il2CppReferenceArray<BossLocationSpawn> bossWaves) { _ = NativeMethodInfoPtr_Stub; return bossWaves; }
                        public Il2CppSystem.Threading.Tasks.Task<Il2CppObjectBase> CreateBotByProfile(int id) { _ = NativeMethodInfoPtr_Stub; return null!; }
                        public virtual void CreateSpawnLogger() { _ = NativeMethodInfoPtr_Stub; }
                        public virtual void Stop(string id) { _ = NativeMethodInfoPtr_Stub; }
                        public virtual void CleanUp() { _ = NativeMethodInfoPtr_Stub; }

                        public int _bots
                        {
                            get { _ = NativeFieldInfoPtr_Bots; return 0; }
                        }
                    }

                    public class ProfilerHost : Il2CppObjectBase
                    {
                        public struct __c__DisplayClass2_0 { public int Id; }
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public ProfilerHost(IntPtr ptr) : base(ptr) { }

                        public void CreateNewProfilerLogFile() { _ = NativeMethodInfoPtr_Stub; }
                        public void PruneAllFiles() { _ = NativeMethodInfoPtr_Stub; }

                        [CallerCount(0)]
                        [InlinedInto(new[] { "EFT.ProfilerHost.CreateNewProfilerLogFile()" }, 1, 0, null)]
                        public string Method_Private_String_PDM_0() { _ = NativeMethodInfoPtr_Stub; return ""; }

                        [CallerCount(0)]
                        public static int Method_Internal_Static_Int32_ELocalMode_byref___c__DisplayClass2_0_PDM_0(ELocalMode newMode, ref __c__DisplayClass2_0 closure)
                        {
                            _ = NativeMethodInfoPtr_Stub;
                            return 0;
                        }

                        [CallerCount(0)]
                        public static void Method_Internal_Static_Void_String_String_String_PDM_0(string a, string b, string c)
                        {
                            _ = NativeMethodInfoPtr_Stub;
                        }
                    }

                    public class AFKMonitor : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public AFKMonitor(IntPtr ptr) : base(ptr) { }

                        public void TryQuitApplication() { _ = NativeMethodInfoPtr_Stub; }
                        public void QuitApplication() { _ = NativeMethodInfoPtr_Stub; }
                        public void Method_Private_Void_PDM_0() { _ = NativeMethodInfoPtr_Stub; }
                        public void Method_Private_Void_PDM_1() { _ = NativeMethodInfoPtr_Stub; }
                        public void Method_Private_Void_PDM_2() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """;

            var spt4Bytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", spt4Source);
            File.WriteAllBytes(Path.Combine(spt4Managed, "Assembly-CSharp.dll"), spt4Bytes);
            SyntheticAssemblyCompiler.WriteAssembly(spt5Interop, "Assembly-CSharp", spt5Source);

            var spt4Root = Path.Combine(tempRoot, "spt4");
            var spt5Root = Path.Combine(tempRoot, "spt5");

            // 1. Ground-truth EFT.LocalGame.smethod_8 -> ModifyBossWaveSettings
            var smethod8Report = SymbolAnchorMapper.Map("EFT.LocalGame.smethod_8", spt4Root, spt5Root);
            var smethod8 = Assert.Single(smethod8Report.Entries);
            Assert.Equal(SymbolConfidenceBand.High, smethod8.Confidence);
            Assert.NotNull(smethod8.BestMatch);
            Assert.Equal("ModifyBossWaveSettings", smethod8.BestMatch.TargetMethod);
            Assert.Equal("ModifySettings", smethod8.LeftNeighborAnchor);
            Assert.Equal("CreateBotByProfile", smethod8.RightNeighborAnchor);

            // 2. Inserted 5.0 methods before vmethod_1 do not fool parameter scoring: vmethod_1 -> LocalBotsControllerInitialization
            var vmethod1Report = SymbolAnchorMapper.Map("EFT.LocalGame.vmethod_1", spt4Root, spt5Root);
            var vmethod1 = Assert.Single(vmethod1Report.Entries);
            Assert.NotNull(vmethod1.BestMatch);
            Assert.Equal("LocalBotsControllerInitialization", vmethod1.BestMatch.TargetMethod);

            // 3. *_PDM_N High confidence band (unique signature + neighbor anchor)
            var highPdmReport = SymbolAnchorMapper.Map("EFT.ProfilerHost.CG_CreateNewProfilerLogFile", spt4Root, spt5Root);
            var highPdm = Assert.Single(highPdmReport.Entries);
            Assert.Equal(SymbolConfidenceBand.High, highPdm.Confidence);
            Assert.NotNull(highPdm.BestMatch);
            Assert.Equal("Method_Private_String_PDM_0", highPdm.BestMatch.TargetMethod);
            Assert.True(highPdm.BestMatch.IsPdmLocalFunction);
            Assert.True(highPdm.BestMatch.IsInlined);

            // 4. *_PDM_N Medium confidence band (unique leader with parameter type drift)
            var medPdmReport = SymbolAnchorMapper.Map("EFT.ProfilerHost.CG_smethod_0", spt4Root, spt5Root);
            var medPdm = Assert.Single(medPdmReport.Entries);
            Assert.Equal(SymbolConfidenceBand.Medium, medPdm.Confidence);
            Assert.NotNull(medPdm.BestMatch);
            Assert.Equal("Method_Internal_Static_Int32_ELocalMode_byref___c__DisplayClass2_0_PDM_0", medPdm.BestMatch.TargetMethod);

            // 5. *_PDM_N Ambiguous confidence band (3 identical () -> void PDM methods: NEVER silently guesses!)
            var ambigPdmReport = SymbolAnchorMapper.Map("EFT.AFKMonitor.CG_TryQuitApplication", spt4Root, spt5Root);
            var ambigPdm = Assert.Single(ambigPdmReport.Entries);
            Assert.Equal(SymbolConfidenceBand.Ambiguous, ambigPdm.Confidence);
            Assert.Null(ambigPdm.BestMatch);
            Assert.Equal(3, ambigPdm.Candidates.Count);

            // 6. Scanning a compiled 4.1 mod DLL extracts both direct calls and reflection GetMethod targets
            const string mod41Source = """
                using System.Reflection;
                using EFT;
                namespace Sample41Mod;
                public class LegacyCaller
                {
                    public static MethodInfo? PatchTarget() => typeof(LocalGame).GetMethod("vmethod_0");
                    public static void CallDirect() => LocalGame.smethod_8(true, new WavesSettings(), []);
                }
                """;
            var mod41Dll = SyntheticAssemblyCompiler.WriteAssembly(mod41Dir, "Sample41Mod", mod41Source, [spt4Bytes]);
            var dllMapReport = SymbolAnchorMapper.Map(mod41Dll, spt4Root, spt5Root);
            Assert.Contains(dllMapReport.Entries, e => e.SourceMethod == "smethod_8" && e.BestMatch?.TargetMethod == "ModifyBossWaveSettings");
            Assert.Contains(dllMapReport.Entries, e => e.SourceMethod == "vmethod_0" && e.BestMatch?.TargetMethod == "CreateSpawnLogger");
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
    public void Map_TwentyMethodSyntheticCorpus_ExceedsSeventyPercentTop1PrecisionGate()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sym_20_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Dir);

            // 20 numbered methods across 5 shared types with realistic 4.1 -> 5.0 noise (added methods, drifted params, Il2Cpp arrays/tasks)
            const string src4 = """
                using System.Collections.Generic;
                using System.Threading.Tasks;
                namespace EFT
                {
                    public class ServiceA
                    {
                        public void Open() { }
                        public int method_0(string key) => 0;
                        public static bool smethod_1(int a, float b) => true;
                        public virtual void vmethod_2(string tag) { }
                        public Task<bool> method_3(int id) => Task.FromResult(true);
                        public void Close() { }
                    }
                    public class ServiceB
                    {
                        public void Begin() { }
                        public string[] method_0(int count) => [];
                        public virtual int vmethod_1() => 1;
                        public static void smethod_2(List<int> ids, bool force) { }
                        public float method_3(float x, float y, float z) => x;
                        public void End() { }
                    }
                    public class ServiceC
                    {
                        public void Setup() { }
                        public void method_0(int x) { }
                        public bool method_1(string name, int level) => false;
                        public static string smethod_2(int code) => "";
                        public virtual Task vmethod_3() => Task.CompletedTask;
                        public void Teardown() { }
                    }
                    public class ServiceD
                    {
                        public void ResetState() { }
                        public int method_0() => 0;
                        public void method_1(double dt, bool active) { }
                        public static int smethod_2(string path, int flags) => 0;
                        public virtual bool vmethod_3(int slot) => true;
                        public void FlushState() { }
                    }
                    public class ServiceE
                    {
                        public void Connect() { }
                        public void method_0(byte[] packet) { }
                        public static float smethod_1(float dist) => dist;
                        public virtual string vmethod_2(int idx, bool raw) => "";
                        public bool method_3(List<string> tags) => true;
                        public void Disconnect() { }
                    }
                }
                """;

            const string src5 = """
                using System;
                namespace Il2CppSystem.Collections.Generic { public class List<T> { } }
                namespace Il2CppSystem.Threading.Tasks { public class Task { } public class Task<T> : Task { } }
                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    public class Il2CppStringArray { }
                    public class Il2CppStructArray<T> { }
                }
                namespace EFT
                {
                    using Il2CppInterop.Runtime.InteropTypes.Arrays;
                    public enum EOpenMode { Normal, Fast }
                    public class ServiceA
                    {
                        public void Open() { }
                        public void NewHelperAddedIn50(string a, string b, string c) { }
                        public int LookupKey(string key) => 0;
                        public static bool CheckBounds(int a, float b) => true;
                        public virtual void OnTagged(string tag) { }
                        public Il2CppSystem.Threading.Tasks.Task<bool> ValidateAsync(int id) => null!;
                        public void Close() { }
                    }
                    public class ServiceB
                    {
                        public void Begin() { }
                        public Il2CppStringArray AllocateNames(int count) => null!;
                        public virtual int GetPriority() => 1;
                        public static void ApplyBatch(Il2CppSystem.Collections.Generic.List<int> ids, EOpenMode mode) { }
                        public float ComputeDistance(float x, float y, float z) => x;
                        public void End() { }
                    }
                    public class ServiceC
                    {
                        public void Setup() { }
                        public void ApplyIndex(int x) { }
                        public bool HasAccess(string name, int level) => false;
                        public static string FormatError(int code) => "";
                        public virtual Il2CppSystem.Threading.Tasks.Task WarmupAsync() => null!;
                        public void Teardown() { }
                    }
                    public class ServiceD
                    {
                        public void ResetState() { }
                        public int GetRevision() => 0;
                        public void StepSimulation(double dt, bool active) { }
                        public static int OpenChannel(string path, int flags, bool asyncFlag) => 0;
                        public virtual bool CanUseSlot(int slot) => true;
                        public void FlushState() { }
                    }
                    public class ServiceE
                    {
                        public void Connect() { }
                        public void SendPacket(Il2CppStructArray<byte> packet) { }
                        public static float Attenuate(float dist) => dist;
                        public virtual string DescribeSlot(int idx, bool raw) => "";
                        public bool ContainsAllTags(Il2CppSystem.Collections.Generic.List<string> tags) => true;
                        public void Disconnect() { }
                    }
                }
                """;

            SyntheticAssemblyCompiler.WriteAssembly(spt4Dir, "Assembly-CSharp", src4);
            SyntheticAssemblyCompiler.WriteAssembly(spt5Dir, "Assembly-CSharp", src5);

            (string Query, string Expected50)[] oracle =
            [
                ("EFT.ServiceA.method_0", "LookupKey"),
                ("EFT.ServiceA.smethod_1", "CheckBounds"),
                ("EFT.ServiceA.vmethod_2", "OnTagged"),
                ("EFT.ServiceA.method_3", "ValidateAsync"),
                ("EFT.ServiceB.method_0", "AllocateNames"),
                ("EFT.ServiceB.vmethod_1", "GetPriority"),
                ("EFT.ServiceB.smethod_2", "ApplyBatch"),
                ("EFT.ServiceB.method_3", "ComputeDistance"),
                ("EFT.ServiceC.method_0", "ApplyIndex"),
                ("EFT.ServiceC.method_1", "HasAccess"),
                ("EFT.ServiceC.smethod_2", "FormatError"),
                ("EFT.ServiceC.vmethod_3", "WarmupAsync"),
                ("EFT.ServiceD.method_0", "GetRevision"),
                ("EFT.ServiceD.method_1", "StepSimulation"),
                ("EFT.ServiceD.smethod_2", "OpenChannel"),
                ("EFT.ServiceD.vmethod_3", "CanUseSlot"),
                ("EFT.ServiceE.method_0", "SendPacket"),
                ("EFT.ServiceE.smethod_1", "Attenuate"),
                ("EFT.ServiceE.vmethod_2", "DescribeSlot"),
                ("EFT.ServiceE.method_3", "ContainsAllTags"),
            ];

            var correct = 0;
            foreach (var (query, expected) in oracle)
            {
                var res = SymbolAnchorMapper.Map(query, spt4Dir, spt5Dir);
                var entry = Assert.Single(res.Entries);
                if (entry.BestMatch?.TargetMethod == expected)
                {
                    correct++;
                }
            }

            var precision = (double)correct / oracle.Length;
            Assert.True(precision >= 0.70, $"Expected >= 70% top-1 precision across 20 methods, got {correct}/{oracle.Length} ({precision:P1}).");
            Assert.Equal(20, correct);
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
    public void PerTypeSpineMemoization_BuildsSpineOncePerType_AndMatchesSingleQueryOutput()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sym_memo_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Dir);

            const string src4 = """
                namespace EFT
                {
                    public class MemoHost
                    {
                        public void Start() { }
                        public int method_0(string key) => 0;
                        public static bool smethod_1(int a, float b) => true;
                        public virtual void vmethod_2(string tag) { }
                        public void Middle() { }
                        public int method_3(int id) => id;
                        public void Stop() { }
                    }
                }
                """;

            const string src5 = """
                namespace EFT
                {
                    public class MemoHost
                    {
                        public void Start() { }
                        public int LookupKey(string key) => 0;
                        public static bool CheckBounds(int a, float b) => true;
                        public virtual void OnTagged(string tag) { }
                        public void Middle() { }
                        public int ResolveId(int id) => id;
                        public void Stop() { }
                    }
                }
                """;

            SyntheticAssemblyCompiler.WriteAssembly(spt4Dir, "Assembly-CSharp", src4);
            SyntheticAssemblyCompiler.WriteAssembly(spt5Dir, "Assembly-CSharp", src5);

            using var universe4 = SptIl2CppDoctor.Core.Metadata.InteropUniverse.OpenSpt4(spt4Dir);
            using var universe5 = SptIl2CppDoctor.Core.Metadata.InteropUniverse.Open(spt5Dir, loadNativeMaps: false);
            var cache = new SymbolAnchorMapper.AnchorMemoCache();

            var wholeReport = SymbolAnchorMapper.Map("EFT.MemoHost", universe4, universe5, cache);
            Assert.Equal(4, wholeReport.Entries.Count);
            Assert.Equal(1, cache.SpineBuildCount);

            foreach (var entry in wholeReport.Entries)
            {
                var singleReport = SymbolAnchorMapper.Map($"EFT.MemoHost.{entry.SourceMethod}", spt4Dir, spt5Dir);
                var single = Assert.Single(singleReport.Entries);
                Assert.Equal(single.Confidence, entry.Confidence);
                Assert.Equal(single.BestMatch?.TargetMethod, entry.BestMatch?.TargetMethod);
                Assert.Equal(single.LeftNeighborAnchor, entry.LeftNeighborAnchor);
                Assert.Equal(single.RightNeighborAnchor, entry.RightNeighborAnchor);
                Assert.Equal(single.SharedAnchorCount, entry.SharedAnchorCount);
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
    public void EnrichDiagnostics_EnrichesNumberedMissesAcrossBands_LeavesNonNumberedUnchanged_AndOpensSpt4Lazily()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_sym_enrich_{Guid.NewGuid():N}");
        try
        {
            var spt4Managed = Path.Combine(tempRoot, "spt4", "EscapeFromTarkov_Data", "Managed");
            var spt5Interop = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            Directory.CreateDirectory(spt4Managed);
            Directory.CreateDirectory(spt5Interop);

            const string src4 = """
                namespace EFT
                {
                    public class EnrichHost
                    {
                        public void AnchorStart() { }
                        public static int smethod_8(bool flag, string name) => 0;
                        public void AnchorMid1() { }
                        public virtual void vmethod_0(int slot) { }
                        public void AnchorMid2() { }
                        public int method_1(bool legacyMode, int a, int b) => a + b;
                        public void AnchorMid3() { }
                        public void method_2(int x) { }
                        public void AnchorMid4() { }
                        public void method_9(string removed) { }
                        public void AnchorEnd() { }
                    }
                }
                """;

            const string src5 = """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    public enum ENewMode { A, B }
                    public class EnrichHost
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public void AnchorStart() { _ = NativeMethodInfoPtr_Stub; }
                        public static int ComputeBossWaves(bool flag, string name) { _ = NativeMethodInfoPtr_Stub; return 0; }
                        public void AnchorMid1() { _ = NativeMethodInfoPtr_Stub; }
                        [InlinedInto(new[] { "EFT.EnrichHost.AnchorMid1()" }, 1, 0, null)]
                        public virtual void InlinedSlotHook(int slot) { _ = NativeMethodInfoPtr_Stub; }
                        public void AnchorMid2() { _ = NativeMethodInfoPtr_Stub; }
                        public int DriftedCandidateA(ENewMode mode, int a, int b) { _ = NativeMethodInfoPtr_Stub; return a + b; }
                        public int DriftedCandidateB(ENewMode mode, int a, int b, string extra) { _ = NativeMethodInfoPtr_Stub; return a; }
                        public void AnchorMid3() { _ = NativeMethodInfoPtr_Stub; }
                        public void TiedCandidateOne(int x) { _ = NativeMethodInfoPtr_Stub; }
                        public void TiedCandidateTwo(int x) { _ = NativeMethodInfoPtr_Stub; }
                        public void AnchorMid4() { _ = NativeMethodInfoPtr_Stub; }
                        public void AnchorEnd() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """;

            SyntheticAssemblyCompiler.WriteAssembly(spt4Managed, "Assembly-CSharp", src4);
            SyntheticAssemblyCompiler.WriteAssembly(spt5Interop, "Assembly-CSharp", src5);

            var spt4Root = Path.Combine(tempRoot, "spt4");
            var spt5Root = Path.Combine(tempRoot, "spt5");
            using var universe5 = SptIl2CppDoctor.Core.Metadata.InteropUniverse.Open(spt5Root, loadNativeMaps: false);

            // 1. Lazy OpenSpt4: zero numbered misses must NEVER touch spt4Dir (even a nonexistent path!)
            var nonNumberedOnly = new List<DoctorDiagnostic>
            {
                new(
                    RuleId: RuleIds.MissingMember,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: "Method 'EFT.EnrichHost.NamedGone' (0 parameter(s)) no longer exists in SPT 5.0.",
                    RecommendedFix: "Original non-numbered fix.",
                    AssemblyName: "Mod",
                    AssemblyPath: "Mod.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.EnrichHost",
                    TargetMember: "NamedGone"),
                new(
                    RuleId: RuleIds.MissingMember,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: "Field or property 'EFT.EnrichHost.method_1' no longer exists in SPT 5.0.",
                    RecommendedFix: "Original field fix.",
                    AssemblyName: "Mod",
                    AssemblyPath: "Mod.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.EnrichHost",
                    TargetMember: "method_1"),
            };

            SymbolAnchorMapper.EnrichDiagnostics(nonNumberedOnly, universe5, Path.Combine(tempRoot, "missing_spt4_never_opened"));
            Assert.Equal("Original non-numbered fix.", nonNumberedOnly[0].RecommendedFix);
            Assert.Equal("Original field fix.", nonNumberedOnly[1].RecommendedFix);

            // 2. Mixed numbered + non-numbered diagnostics across High, High+[InlinedInto], Medium, Ambiguous, Unmatched, CG_*, and Named
            var mixed = new List<DoctorDiagnostic>
            {
                new(RuleIds.MissingTarget, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap,
                    "Missing smethod_8", "Base target fix.", "Mod", "Mod.dll", "Mod.P1", "GetTargetMethod",
                    "Assembly-CSharp", "EFT.EnrichHost", "smethod_8"),
                new(RuleIds.MissingTarget, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap,
                    "Missing vmethod_0", "Base inlined fix.", "Mod", "Mod.dll", "Mod.P2", "GetTargetMethod",
                    "Assembly-CSharp", "EFT.EnrichHost", "vmethod_0"),
                new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                    "Method 'EFT.EnrichHost.method_1' (3 parameter(s)) no longer exists in SPT 5.0.", "Base medium fix.", "Mod", "Mod.dll", null, null,
                    "Assembly-CSharp", "EFT.EnrichHost", "method_1"),
                new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                    "Method 'EFT.EnrichHost.method_2' (1 parameter(s)) no longer exists in SPT 5.0.", "Base ambiguous fix.", "Mod", "Mod.dll", null, null,
                    "Assembly-CSharp", "EFT.EnrichHost", "method_2"),
                new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                    "Method 'EFT.EnrichHost.method_9' (1 parameter(s)) no longer exists in SPT 5.0.", "Base unmatched fix.", "Mod", "Mod.dll", null, null,
                    "Assembly-CSharp", "EFT.EnrichHost", "method_9"),
                new(RuleIds.MissingTarget, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap,
                    "Missing CG_closure", "Base closure fix.", "Mod", "Mod.dll", "Mod.P3", "GetTargetMethod",
                    "Assembly-CSharp", "EFT.EnrichHost", "CG_ClosureMethod"),
                new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                    "Method 'EFT.EnrichHost.NamedRemoved' (0 parameter(s)) no longer exists in SPT 5.0.", "Base named fix.", "Mod", "Mod.dll", null, null,
                    "Assembly-CSharp", "EFT.EnrichHost", "NamedRemoved"),
            };

            SymbolAnchorMapper.EnrichDiagnostics(mixed, universe5, spt4Root);

            // High match
            Assert.Contains("Base target fix.", mixed[0].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("High", mixed[0].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("ComputeBossWaves", mixed[0].RecommendedFix, StringComparison.Ordinal);

            // High match carrying [InlinedInto]
            Assert.Contains("InlinedSlotHook", mixed[1].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("[InlinedInto]", mixed[1].RecommendedFix, StringComparison.Ordinal);

            // Medium match
            Assert.Contains("Base medium fix.", mixed[2].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("Medium", mixed[2].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("DriftedCandidateA", mixed[2].RecommendedFix, StringComparison.Ordinal);

            // Ambiguous match (lists both tied candidates, never claims High)
            Assert.Contains("Base ambiguous fix.", mixed[3].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("Ambiguous", mixed[3].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("TiedCandidateOne", mixed[3].RecommendedFix, StringComparison.Ordinal);
            Assert.Contains("TiedCandidateTwo", mixed[3].RecommendedFix, StringComparison.Ordinal);

            // Unmatched, CG_*, and non-numbered remain completely untouched
            Assert.Equal("Base unmatched fix.", mixed[4].RecommendedFix);
            Assert.Equal("Base closure fix.", mixed[5].RecommendedFix);
            Assert.Equal("Base named fix.", mixed[6].RecommendedFix);

            // Idempotency: re-running EnrichDiagnostics must not duplicate suffixes
            var snapshotHigh = mixed[0].RecommendedFix;
            SymbolAnchorMapper.EnrichDiagnostics(mixed, universe5, spt4Root);
            Assert.Equal(snapshotHigh, mixed[0].RecommendedFix);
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
