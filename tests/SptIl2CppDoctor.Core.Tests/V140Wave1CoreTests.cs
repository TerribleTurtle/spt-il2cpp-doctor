using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class V140Wave1CoreTests
{
    [Fact]
    public void Wave1EngineAParity_Sptil007IntPtrCtor_InteropInspector_AndSptil031Through034()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-v140-w1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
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
                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    public class Il2CppArrayBase<T> : Il2CppObjectBase
                    {
                        public Il2CppArrayBase(IntPtr ptr) : base(ptr) { }
                        public virtual T this[int index] { get => default!; set { } }
                    }
                    public class Il2CppReferenceArray<T> : Il2CppArrayBase<T> where T : Il2CppObjectBase
                    {
                        public Il2CppReferenceArray(IntPtr ptr) : base(ptr) { }
                        public override T this[int index] { get => default!; set { } }
                    }
                }
                namespace Il2CppSystem
                {
                    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Object(IntPtr ptr) : base(ptr) { }
                    }
                    public class ValueType : Object
                    {
                        public ValueType(IntPtr ptr) : base(ptr) { }
                    }
                }
                """);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Collections.Generic;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public enum MethodType { Normal, Getter, Setter, Constructor }
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, MethodType mt, Type[] args) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPostfix : Attribute { }
                    public static class AccessTools
                    {
                        public static List<ConstructorInfo> GetDeclaredConstructors(Type type, bool? searchForStatic = null) => new();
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
                    public class BotControllerSettings : Il2CppSystem.ValueType
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public BotControllerSettings(IntPtr ptr) : base(ptr) { }
                        public BotControllerSettings() : base(IntPtr.Zero) { }
                    }

                    public interface IBasePriceSource : IIl2CppObjectBase
                    {
                        double GetPrice();
                    }

                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                        private static readonly IntPtr NativeFieldInfoPtr_BotSettings = new IntPtr(3);
                        private static readonly IntPtr NativeFieldInfoPtr_StaticSettings = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr__ctor_Int32 = new IntPtr(5);

                        public Player(IntPtr ptr) : base(ptr) { }
                        public Player(int id) : base(IntPtr.Zero) { _ = NativeMethodInfoPtr__ctor_Int32; _ = id; }

                        [FieldAccessor]
                        public BotControllerSettings BotSettings { get => new(); set { _ = NativeFieldInfoPtr_BotSettings; _ = value; } }

                        [FieldAccessor]
                        public static BotControllerSettings StaticSettings { get => new(); set { _ = NativeFieldInfoPtr_StaticSettings; _ = value; } }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            // 1. InteropInspector marks T(IntPtr) ctor as UnpatchableSyntheticOverload
            using (var universe = InteropUniverse.Open(spt5Dir))
            {
                var inspectReport = InteropInspector.Inspect("EFT.Player..ctor", universe);
                Assert.True(inspectReport.Found);
                var intPtrCtor = Assert.Single(inspectReport.Methods, static m => m.Signature.Contains("System.IntPtr", StringComparison.Ordinal));
                Assert.Equal(PatchabilityVerdict.UnpatchableSyntheticOverload, intPtrCtor.Verdict);
                Assert.Contains(intPtrCtor.PatchNotes, static n => n.Contains("T(IntPtr)", StringComparison.Ordinal));

                var realCtor = Assert.Single(inspectReport.Methods, static m => m.Signature.Contains("System.Int32", StringComparison.Ordinal));
                Assert.Equal(PatchabilityVerdict.Patchable, realCtor.Verdict);
            }

            // 2. Compiled mod DLL triggers SPTIL007 (IntPtr ctor) + SPTIL031-034 with 0 FPs
            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Wave1ParityMod",
                """
                using System;
                using System.Linq;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using Il2CppInterop.Runtime.InteropTypes.Arrays;

                namespace Wave1ParityMod;

                public sealed class PlainBadPriceSource : IBasePriceSource
                {
                    public IntPtr Pointer => IntPtr.Zero;
                    public double GetPrice() => 0;
                }

                public sealed class GoodIl2CppPriceSource : Il2CppSystem.Object, IBasePriceSource
                {
                    public GoodIl2CppPriceSource(IntPtr ptr) : base(ptr) { }
                    public double GetPrice() => 1;
                }

                [HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(IntPtr) })]
                public static class IntPtrCtorPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix() { }
                }

                public static class TrapHost
                {
                    private static readonly object ManagedSync = new();

                    public static void Run(Player player, Il2CppReferenceArray<BotControllerSettings> arr)
                    {
                        // SPTIL031
                        player.BotSettings = null!;
                        arr[0] = null!;
                        // Safe static setter (0 SPTIL031)
                        Player.StaticSettings = null!;

                        // SPTIL033
                        lock (player) { _ = player.Pointer; }
                        // Safe managed lock (0 SPTIL033)
                        lock (ManagedSync) { _ = ManagedSync.GetHashCode(); }

                        // SPTIL034
                        _ = AccessTools.GetDeclaredConstructors(typeof(Player)).Single();
                        _ = typeof(Player).GetConstructors()[0];
                        // Safe managed type lookup (0 SPTIL034)
                        _ = typeof(PlainBadPriceSource).GetConstructors().Single();
                    }
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var modPath = Path.Combine(tempRoot, "Wave1ParityMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            var patchReport = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);
            Assert.Contains(patchReport.Diagnostics, static d =>
                d.SourceType == "Wave1ParityMod.IntPtrCtorPatch" &&
                d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget &&
                d.Message.Contains("IntPtr", StringComparison.Ordinal));

            using var u = InteropUniverse.Open(spt5Dir);
            var trapDiags = CompiledIlTrapAnalyzer.Analyze([modPath], u);

            Assert.Equal(2, trapDiags.Count(static d => d.RuleId == RuleIds.Sptil031NullValueTypeSetter));
            var d032 = Assert.Single(trapDiags, static d => d.RuleId == RuleIds.Sptil032PlainClassImplementsIl2CppInterface);
            Assert.Equal("Wave1ParityMod.PlainBadPriceSource", d032.SourceType);
            Assert.Single(trapDiags, static d => d.RuleId == RuleIds.Sptil033ManagedLockOnIl2CppWrapper);
            Assert.Equal(2, trapDiags.Count(static d => d.RuleId == RuleIds.Sptil034UnfilteredIl2CppConstructorLookup));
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
