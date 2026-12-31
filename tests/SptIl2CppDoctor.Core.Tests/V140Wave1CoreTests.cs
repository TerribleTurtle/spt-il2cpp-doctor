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

    [Fact]
    public void EngineAParity_Sptil007OmittedNullCtorArgs_AndBuiltProjectUnifiedScan()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl132-007-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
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

            var il2cppRtBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                """
                using System;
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
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Reflection;
                namespace HarmonyLib
                {
                    public enum MethodType { Normal, Getter, Setter, Constructor, StaticConstructor }
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, MethodType mt) { }
                        public HarmonyPatch(Type t, MethodType mt, Type[]? args) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPostfix : Attribute { }
                    public static class AccessTools
                    {
                        public static ConstructorInfo? Constructor(Type type, Type[]? parameters = null, bool searchForStatic = false) => null;
                        public static ConstructorInfo? DeclaredConstructor(Type type, Type[]? parameters = null, bool searchForStatic = false) => null;
                    }
                }
                namespace SPTushonka.Reflection.Patching
                {
                    public abstract class ModulePatch
                    {
                        protected abstract MethodBase? GetTargetMethod();
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchPostfixAttribute : Attribute { }
                }
                """);
            File.WriteAllBytes(Path.Combine(coreDir, "0Harmony.dll"), harmonyBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class OnlyIntPtrCtor : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public OnlyIntPtrCtor(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    }

                    public class IntAndIntPtrCtor : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr__ctor_Int32 = new IntPtr(3);
                        public IntAndIntPtrCtor(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public IntAndIntPtrCtor(int id) : base(IntPtr.Zero) { _ = NativeMethodInfoPtr__ctor_Int32; _ = id; }
                    }

                    public class HasDefaultCtor : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr__ctor = new IntPtr(5);
                        public HasDefaultCtor(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public HasDefaultCtor() : base(IntPtr.Zero) => _ = NativeMethodInfoPtr__ctor;
                    }
                }
                """,
                [il2cppRtBytes]);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            const string modSource = """
                using System;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using SPTushonka.Reflection.Patching;

                namespace CtorParityMod;

                [HarmonyPatch(typeof(OnlyIntPtrCtor), MethodType.Constructor)]
                public static class OmittedAttrOnOnlyIntPtrPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix() { }
                }

                public sealed class OmittedAccessToolsOnOnlyIntPtrPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Constructor(typeof(OnlyIntPtrCtor));

                    [PatchPostfix]
                    private static void Postfix() { }
                }

                public sealed class NullDeclaredCtorOnOnlyIntPtrPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.DeclaredConstructor(typeof(OnlyIntPtrCtor), null);

                    [PatchPostfix]
                    private static void Postfix() { }
                }

                public sealed class OmittedAccessToolsOnIntCtorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Constructor(typeof(IntAndIntPtrCtor));

                    [PatchPostfix]
                    private static void Postfix() { }
                }

                [HarmonyPatch(typeof(HasDefaultCtor), MethodType.Constructor)]
                public static class GoodOmittedAttrOnDefaultCtorPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix() { }
                }

                public sealed class GoodOmittedAccessToolsOnDefaultCtorPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Constructor(typeof(HasDefaultCtor));

                    [PatchPostfix]
                    private static void Postfix() { }
                }

                [HarmonyPatch(typeof(OnlyIntPtrCtor), MethodType.Constructor, new[] { typeof(IntPtr) })]
                public static class ExplicitIntPtrAttrPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix() { }
                }

                public sealed class ExplicitIntPtrAccessToolsPatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() =>
                        AccessTools.Constructor(typeof(OnlyIntPtrCtor), new[] { typeof(IntPtr) });

                    [PatchPostfix]
                    private static void Postfix() { }
                }
                """;

            File.WriteAllText(Path.Combine(modDir, "Patches.cs"), modSource);
            var csprojPath = Path.Combine(modDir, "CtorParityMod.csproj");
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

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "CtorParityMod",
                modSource,
                [bepinBytes, il2cppRtBytes, harmonyBytes, acsBytes]);

            // Standalone Engine A check
            var patchReport = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);
            var engineA007 = patchReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget)
                .ToArray();
            Assert.Equal(2, engineA007.Length);
            Assert.Contains(engineA007, static d => d.SourceType == "CtorParityMod.ExplicitIntPtrAttrPatch");
            Assert.Contains(engineA007, static d => d.SourceType == "CtorParityMod.ExplicitIntPtrAccessToolsPatch");

            // Omitted args on IntAndIntPtrCtor must NOT resolve to (int) — should be MISSING_TARGET, while HasDefaultCtor resolves cleanly
            Assert.Contains(patchReport.Diagnostics, static d =>
                d.RuleId == RuleIds.MissingTarget &&
                d.SourceType == "CtorParityMod.OmittedAccessToolsOnIntCtorPatch");
            Assert.DoesNotContain(patchReport.Diagnostics, static d =>
                d.RuleId == RuleIds.MissingTarget &&
                d.SourceType is "CtorParityMod.GoodOmittedAttrOnDefaultCtorPatch" or "CtorParityMod.GoodOmittedAccessToolsOnDefaultCtorPatch");

            // Built-project UnifiedEngineScanner check (runs PatchSafetyAnalyzer before Engine B)
            var unifiedReport = UnifiedEngineScanner.Scan(csprojPath, spt5Dir);
            var unified007 = unifiedReport.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil007SyntheticOrFieldAccessorTarget)
                .ToArray();
            Assert.Equal(2, unified007.Length);
            Assert.Contains(unified007, static d => d.SourceType == "CtorParityMod.ExplicitIntPtrAttrPatch");
            Assert.Contains(unified007, static d => d.SourceType == "CtorParityMod.ExplicitIntPtrAccessToolsPatch");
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
    public void EngineAParity_Sptil034StaticNonPublicCtorQueries_AndIl2CppObjectBaseExclusion()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl132-034-{Guid.NewGuid():N}");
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

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                using System.Collections.Generic;
                using System.Reflection;
                namespace HarmonyLib
                {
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
                namespace EFT
                {
                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public Player(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Sptil034ParityMod",
                """
                using System.Linq;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace Sptil034ParityMod;

                public static class CtorQueryHost
                {
                    public static void SafeNonPublicOnly() =>
                        _ = typeof(Player).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();

                    public static void SafeStaticOnly() =>
                        _ = typeof(Player).GetConstructors(BindingFlags.Public | BindingFlags.Static).Single();

                    public static void SafeNonPublicStatic() =>
                        _ = typeof(Player).GetConstructors(BindingFlags.NonPublic | BindingFlags.Static)[0];

                    public static void SafeDeclaredStaticOnly() =>
                        _ = AccessTools.GetDeclaredConstructors(typeof(Player), searchForStatic: true).Single();

                    public static void SafeIl2CppObjectBaseGetCtors() =>
                        _ = typeof(Il2CppObjectBase).GetConstructors().Single();

                    public static void SafeIl2CppObjectBaseDeclaredCtors() =>
                        _ = AccessTools.GetDeclaredConstructors(typeof(Il2CppObjectBase)).First();

                    public static void BadPublicInstance() =>
                        _ = typeof(Player).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();

                    public static void BadDeclaredSearchStaticFalse() =>
                        _ = AccessTools.GetDeclaredConstructors(typeof(Player), searchForStatic: false).Single();

                    public static void BadDeclaredSearchStaticNull() =>
                        _ = AccessTools.GetDeclaredConstructors(typeof(Player), null).First();
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var modPath = Path.Combine(tempRoot, "Sptil034ParityMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            using var universe = InteropUniverse.Open(spt5Dir);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe)
                .Where(static d => d.RuleId == RuleIds.Sptil034UnfilteredIl2CppConstructorLookup)
                .ToArray();

            Assert.Equal(3, diags.Length);
            Assert.Contains(diags, static d => d.SourceMember == "BadPublicInstance");
            Assert.Contains(diags, static d => d.SourceMember == "BadDeclaredSearchStaticFalse");
            Assert.Contains(diags, static d => d.SourceMember == "BadDeclaredSearchStaticNull");

            var offlineDiags = CompiledIlTrapAnalyzer.Analyze([modPath], universe: null)
                .Where(static d => d.RuleId == RuleIds.Sptil034UnfilteredIl2CppConstructorLookup)
                .ToArray();
            Assert.DoesNotContain(offlineDiags, static d =>
                d.SourceMember is "SafeIl2CppObjectBaseGetCtors" or "SafeIl2CppObjectBaseDeclaredCtors");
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
    public void EngineAParity_Sptil031NewShadowingProperty_DoesNotWalkBaseType()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl132-031-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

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

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                namespace EFT
                {
                    public class BotControllerSettings : Il2CppSystem.ValueType
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public BotControllerSettings(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public BotControllerSettings() : base(IntPtr.Zero) { }
                    }

                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                        private static readonly IntPtr NativeFieldInfoPtr_BotSettings = new IntPtr(3);
                        public Player(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;

                        [FieldAccessor]
                        public BotControllerSettings BotSettings { get => new(); set { _ = NativeFieldInfoPtr_BotSettings; _ = value; } }
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "ShadowSetterMod",
                """
                using System;
                using EFT;

                namespace ShadowSetterMod;

                public sealed class DerivedShadowPlayer : Player
                {
                    public DerivedShadowPlayer(IntPtr ptr) : base(ptr) { }
                    public new BotControllerSettings? BotSettings { get; set; }
                }

                public sealed class DerivedPlainPlayer : Player
                {
                    public DerivedPlainPlayer(IntPtr ptr) : base(ptr) { }
                }

                public static class SetterCaller
                {
                    public static void SafeShadowNull(DerivedShadowPlayer shadow)
                    {
                        _ = shadow.Pointer;
                        shadow.BotSettings = null;
                    }

                    public static void BadInheritedNull(DerivedPlainPlayer plain)
                    {
                        _ = plain.Pointer;
                        plain.BotSettings = null!;
                    }
                }
                """,
                [il2cppRtBytes, acsBytes]);

            using var universe = InteropUniverse.Open(spt5Dir, [modDir]);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe)
                .Where(static d => d.RuleId == RuleIds.Sptil031NullValueTypeSetter)
                .ToArray();

            var onlyDiag = Assert.Single(diags);
            Assert.Equal("BadInheritedNull", onlyDiag.SourceMember);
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
    public void EngineAParity_Sptil005BlittableStructConstField_FlagsNamedLiteral()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl132-005-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string name) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPostfix : Attribute { }
                }
                """);

            var unityBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                namespace UnityEngine
                {
                    public struct Vector3
                    {
                        public const float kEpsilon = 1E-05f;
                        public float x;
                        public float y;
                        public float z;
                        private static readonly IntPtr NativeMethodInfoPtr_Normalize = new IntPtr(1);
                        public void Normalize() => _ = NativeMethodInfoPtr_Normalize;
                    }
                }
                """);

            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), unityBytes);

            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BlittableConstMod",
                """
                using HarmonyLib;
                using UnityEngine;

                namespace BlittableConstMod;

                [HarmonyPatch(typeof(Vector3), nameof(Vector3.Normalize))]
                public static class BadConstFieldPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix(float ___kEpsilon) => _ = ___kEpsilon;
                }

                [HarmonyPatch(typeof(Vector3), nameof(Vector3.Normalize))]
                public static class GoodRealFieldPatch
                {
                    [HarmonyPostfix]
                    public static void Postfix(float ___x, float ___0) { _ = ___x; _ = ___0; }
                }
                """,
                [harmonyBytes, unityBytes]);

            var modPath = Path.Combine(tempRoot, "BlittableConstMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            var report = PatchSafetyAnalyzer.Analyze([modPath], spt5Dir: spt5Dir);
            var sptil005 = report.Diagnostics
                .Where(static d => d.RuleId == RuleIds.Sptil005TripleUnderscoreField)
                .ToArray();

            var onlyDiag = Assert.Single(sptil005);
            Assert.Equal("BlittableConstMod.BadConstFieldPatch", onlyDiag.SourceType);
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
    public void EngineAParity_Sptil031HarmonyRefOutValueTypeParamsAndResult_FlagsActiveHandlersAndSkipsExemptions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt-bl184-031-{Guid.NewGuid():N}");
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
                    public class ValueType : Object
                    {
                        public ValueType(IntPtr ptr) : base(ptr) { }
                    }
                    public abstract class Enum : ValueType
                    {
                        protected Enum(IntPtr ptr) : base(ptr) { }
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
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type t, string name) { }
                    }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPostfix : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyFinalizer : Attribute { }
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
                    public sealed class HarmonyReversePatch : Attribute { }
                }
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
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchFinalizerAttribute : Attribute { }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class PatchReverseAttribute : Attribute { }
                }
                """);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class BotControllerSettings : Il2CppSystem.ValueType
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                        public BotControllerSettings(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public BotControllerSettings() : base(IntPtr.Zero) { }
                    }

                    public class SampleIl2CppEnum : Il2CppSystem.Enum
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                        public SampleIl2CppEnum(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    }

                    public struct BlittablePair
                    {
                        public int A;
                        public int B;
                    }

                    public class Player : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeClassPtr = new IntPtr(3);
                        public Player(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                        public void SetSettings(BotControllerSettings s) => _ = s;
                    }
                }
                """,
                [il2cppRtBytes]);

            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Runtime.dll"), il2cppRtBytes);
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), acsBytes);

            var modBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "HarmonyParamParityMod",
                """
                #nullable enable
                using System;
                using System.Reflection;
                using EFT;
                using HarmonyLib;
                using Il2CppInterop.Runtime.InteropTypes;
                using SPTushonka.Reflection.Patching;

                namespace HarmonyParamParityMod;

                public sealed class ActiveModulePatch : ModulePatch
                {
                    private static readonly Type Il2CppMarker = typeof(Il2CppObjectBase);
                    protected override MethodBase? GetTargetMethod() => null;

                    [PatchPrefix]
                    private static bool PrefixHandler(
                        ref BotControllerSettings? settings,
                        out BotControllerSettings __result,
                        out BotControllerSettings __state,
                        ref BlittablePair pair,
                        ref SampleIl2CppEnum enumVal,
                        ref Player player)
                    {
                        settings = null;                        // 1. SPTIL031 (ref param)
                        __result = default!;                    // 2. SPTIL031 (out __result)
                        __state = null!;                        // Exempt
                        pair = default;                         // Exempt
                        enumVal = null!;                        // Exempt
                        player = null!;                         // Exempt
                        return false;
                    }

                    [PatchPostfix]
                    private static void PostfixHandler(ref BotControllerSettings __result, ref BotControllerSettings ok)
                    {
                        __result = null!;                       // 3. SPTIL031 (ref __result)
                        ok = new BotControllerSettings();       // Exempt
                    }

                    [PatchFinalizer]
                    private static Exception? FinalizerHandler(ref BotControllerSettings? extra)
                    {
                        extra = default(BotControllerSettings); // 4. SPTIL031 (ref param)
                        return null;
                    }

                    [PatchReverse]
                    private static void ReverseHandler(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt
                    }

                    private static void Prefix(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt
                    }
                }

                public static class ActiveHarmonyAttributeHandlers
                {
                    [HarmonyPrefix]
                    public static bool Pref(out BotControllerSettings outParam)
                    {
                        outParam = null!;                       // 5. SPTIL031 (out param)
                        return false;
                    }

                    [HarmonyPostfix]
                    public static void Post(ref BotControllerSettings __result)
                    {
                        __result = default!;                    // 6. SPTIL031 (ref __result)
                    }

                    [HarmonyFinalizer]
                    public static Exception? Fin(ref BotControllerSettings finParam)
                    {
                        finParam = null!;                       // 7. SPTIL031 (ref param)
                        return null;
                    }

                    [HarmonyReversePatch]
                    public static void ReverseMethod(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt
                    }
                }

                [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                public static class ConventionHarmonyClassPatch
                {
                    public static bool Prefix(ref BotControllerSettings p)
                    {
                        p = null!;                              // 8. SPTIL031 (ref param)
                        return false;
                    }

                    public static void Postfix(ref BotControllerSettings __result)
                    {
                        __result = default(BotControllerSettings)!; // 9. SPTIL031 (ref __result)
                    }

                    public static void Helper(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt
                    }
                }

                public static class ConventionHarmonyMethodPatch
                {
                    [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                    public static Exception? Finalizer(out BotControllerSettings? p)
                    {
                        p = null;                               // 10. SPTIL031 (out param)
                        return null;
                    }
                }

                [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                [HarmonyReversePatch]
                public static class ClassLevelReversePatch
                {
                    public static void Prefix(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt
                    }
                }

                public static class NonPatchSerializationExtensions
                {
                    public static bool TryGetNullableMongoId(out BotControllerSettings? value)
                    {
                        value = null;                           // Exempt
                        return false;
                    }
                }
                """,
                [il2cppRtBytes, harmonyBytes, acsBytes]);

            var modPath = Path.Combine(tempRoot, "HarmonyParamParityMod.dll");
            File.WriteAllBytes(modPath, modBytes);

            using var universe = InteropUniverse.Open(spt5Dir);
            var diags = CompiledIlTrapAnalyzer.Analyze([modPath], universe)
                .Where(static d => d.RuleId == RuleIds.Sptil031NullValueTypeSetter)
                .ToArray();

            Assert.Equal(10, diags.Length);

            var resultDiags = diags
                .Where(static d => d.Message.Contains("__result", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(4, resultDiags.Length);
            Assert.All(resultDiags, static d =>
            {
                Assert.Contains("postfix", d.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Il2CppObjectBaseToPtrNotNull", d.Message, StringComparison.Ordinal);
            });

            var paramDiags = diags
                .Where(static d => !d.Message.Contains("__result", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(6, paramDiags.Length);
            Assert.All(paramDiags, static d =>
            {
                Assert.Contains("Il2CppObjectBaseToPtrNotNull", d.Message, StringComparison.Ordinal);
                Assert.Contains("CopyBoxedStructTo", d.Message, StringComparison.Ordinal);
            });

            Assert.DoesNotContain(diags, static d => d.SourceType == "HarmonyParamParityMod.NonPatchSerializationExtensions");
            Assert.DoesNotContain(diags, static d => d.SourceType == "HarmonyParamParityMod.ClassLevelReversePatch");
            Assert.DoesNotContain(diags, static d => d.SourceMember is "ReverseHandler" or "ReverseMethod" or "Helper");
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
