using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppReflectionTypeArrayAnalyzerTests
{
    private const string ReflectionStubSource = """
        using System;
        using System.Runtime.CompilerServices;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace System.Runtime.CompilerServices
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
            internal sealed class OverloadResolutionPriorityAttribute : Attribute
            {
                public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;
                public int Priority { get; }
            }
        }

        namespace EFT
        {
            public enum EBodyPart { Head, Chest }

            public interface IInventoryTarget : IIl2CppObjectBase
            {
                void Apply(Il2CppSystem.Collections.Generic.List<Item> items);
            }

            public class Item : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public Item(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Stub;
            }

            public class InventoryController : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Apply = new IntPtr(1);
                public InventoryController(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Apply;
                public InventoryController(Il2CppSystem.Collections.Generic.List<Item> items) : base(IntPtr.Zero) { }

                public void Apply(Il2CppSystem.Collections.Generic.List<Item> items) { }
                public void ApplyNames(Il2CppStringArray names) { }
                public void RunCallback(Il2CppSystem.Action callback) { }
                public void StartWork(Il2CppSystem.Collections.IEnumerator routine) { }

                [OverloadResolutionPriority(-1)]
                public void StartWork(System.Collections.IEnumerator routine) { }

                public void TakeScalar(int count, string label, bool flag, EBodyPart part, ref float ratio) { }
                public void TakeRealClrSpan(ReadOnlySpan<byte> bytes) { }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> ReflectionStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("ReflectionStubs", ReflectionStubSource));

    [Fact]
    public async Task Flags_ClrSystemAndArrayTypes_InReflectionTypeArrays_OnIl2CppTargets()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Reflection;
            using EFT;
            using HarmonyLib;

            namespace SampleMod;

            public static class ReflectionTraps
            {
                public static void AllTraps()
                {
                    // 1. Type.GetMethod with CLR List<T>
                    _ = typeof(InventoryController).GetMethod("Apply", new[] { typeof(List<Item>) });

                    // 2. AccessTools.Method with CLR string[]
                    _ = AccessTools.Method(typeof(InventoryController), "ApplyNames", new[] { typeof(string[]) });

                    // 3. AccessTools.DeclaredMethod with CLR Action
                    _ = AccessTools.DeclaredMethod(typeof(InventoryController), "RunCallback", [typeof(Action)]);

                    // 4. Synthetic [OverloadResolutionPriority(-1)] overload taking System.Collections.IEnumerator still flagged
                    _ = typeof(InventoryController).GetMethod("StartWork", new[] { typeof(IEnumerator) });

                    // 5. Local Type[] variable + MakeByRefType on CLR List<T>
                    var sig = new[] { typeof(List<Item>).MakeByRefType() };
                    _ = AccessTools.Method(typeof(InventoryController), "Apply", sig);

                    // 6. AccessTools.Constructor with CLR List<T>
                    _ = AccessTools.Constructor(typeof(InventoryController), new[] { typeof(List<Item>) });

                    // 7. Type.GetConstructor with CLR int[] via MakeArrayType
                    _ = typeof(InventoryController).GetConstructor(new[] { typeof(int).MakeArrayType() });

                    // 8. AccessTools.Method colon syntax with CLR System.Object
                    _ = AccessTools.Method("EFT.InventoryController:Apply", new[] { typeof(object) });

                    // 9. IIl2CppObjectBase interface target with CLR Nullable<int>
                    _ = typeof(IInventoryTarget).GetMethod("Apply", new[] { typeof(int?) });

                    // 10. Nested CLR type inside Il2CppSystem generic
                    _ = typeof(InventoryController).GetMethod("Apply", new[] { typeof(Il2CppSystem.Collections.Generic.List<string[]>) });

                    // 11. Chained MakeArrayType().MakeByRefType()
                    _ = typeof(InventoryController).GetMethod("Apply", new[] { typeof(int).MakeArrayType().MakeByRefType() });
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [ReflectionStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()]);

        var hits = diags.Where(static d => d.Id == "SPTIL028").ToArray();
        Assert.Equal(11, hits.Length);
        Assert.All(hits, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("Il2Cpp", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DoesNotFlag_Il2CppTypes_Scalars_RealNonSyntheticMethods_ManagedSubclasses_OrPlainTypes()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public sealed class PlainManagedHelper
            {
                public void Process(List<int> items, string[] names) { }
            }

            public sealed class ManagedIl2CppSubclass : InventoryController
            {
                public ManagedIl2CppSubclass(IntPtr ptr) : base(ptr) { }

                [HideFromIl2Cpp]
                public void ProcessManaged(List<Item> items, string[] names) { }
            }

            public static class SafeReflection
            {
                public static void AllSafe()
                {
                    // 1. Proper Il2CppSystem.* and Il2Cpp*Array types
                    _ = typeof(InventoryController).GetMethod("Apply", new[] { typeof(Il2CppSystem.Collections.Generic.List<Item>) });
                    _ = AccessTools.Method(typeof(InventoryController), "ApplyNames", new[] { typeof(Il2CppStringArray) });
                    _ = AccessTools.Method(typeof(InventoryController), "RunCallback", new[] { typeof(Il2CppSystem.Action) });
                    _ = typeof(InventoryController).GetMethod("StartWork", new[] { typeof(Il2CppSystem.Collections.IEnumerator) });

                    // 2. Allowed CLR scalars, string, IntPtr, EFT enum, and scalar MakeByRefType
                    _ = AccessTools.Method(
                        typeof(InventoryController),
                        "TakeScalar",
                        new[] { typeof(int), typeof(string), typeof(bool), typeof(EBodyPart), typeof(float).MakeByRefType() });

                    // 3. Real inherited non-synthetic object.Equals(object)
                    _ = typeof(InventoryController).GetMethod("Equals", new[] { typeof(object) });

                    // 4. Real non-synthetic unstripped method actually taking ReadOnlySpan<byte>
                    _ = typeof(InventoryController).GetMethod("TakeRealClrSpan", new[] { typeof(ReadOnlySpan<byte>) });

                    // 5. Empty Type[] array
                    _ = typeof(InventoryController).GetMethod("ToString", Type.EmptyTypes);
                    _ = typeof(InventoryController).GetMethod("ToString", Array.Empty<Type>());

                    // 6. Plain managed class
                    _ = AccessTools.Method(typeof(PlainManagedHelper), "Process", new[] { typeof(List<int>), typeof(string[]) });

                    // 7. Managed subclass of Il2CppObjectBase (can have [HideFromIl2Cpp] CLR methods)
                    _ = AccessTools.Method(typeof(ManagedIl2CppSubclass), "ProcessManaged", new[] { typeof(List<Item>), typeof(string[]) });
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [ReflectionStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL028");
    }

    [Fact]
    public async Task SelfGates_OnNonIl2CppCompilation()
    {
        const string source = """
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public static class Probe
            {
                public static void Run() =>
                    _ = typeof(InventoryController).GetMethod("Apply", new[] { typeof(List<Item>) });
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [ReflectionStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL028");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using System.Collections.Generic;
            using EFT;
            using HarmonyLib;

            namespace SampleMod;

            public static class Probe
            {
                public static void Run() =>
                    _ = AccessTools.Method(typeof(InventoryController), "Apply", new[] { typeof(List<Item>) });
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [ReflectionStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diags, static d => d.Id == "SPTIL028");
    }

    [Fact]
    public async Task PositiveOverloadPriority_FlagsGeneratedWrappers_AndPreservesModSubclassPerBaseWalk()
    {
        const string stubSource = """
            using System;
            using System.Runtime.CompilerServices;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
                internal sealed class OverloadResolutionPriorityAttribute : Attribute
                {
                    public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;
                    public int Priority { get; }
                }
            }

            namespace EFT
            {
                public class NonGeneratedRuntimeBase : Il2CppSystem.Object
                {
                    public NonGeneratedRuntimeBase(IntPtr ptr) : base(ptr) { }

                    [OverloadResolutionPriority(1)]
                    public void RealManagedBaseMethod(Action callback) => callback();
                }

                public class CompositeDisposable : NonGeneratedRuntimeBase
                {
                    private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
                    public CompositeDisposable(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_AddDisposable;

                    public void AddDisposable(Il2CppSystem.Action destroy) { }

                    [OverloadResolutionPriority(1)]
                    public void AddDisposable(Action destroy) { }
                }
            }
            """;

        var stubRef = AnalyzerTestHarness.CompileInteropStubReference("PositiveReflectionStub", stubSource);

        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using EFT;
            using HarmonyLib;

            namespace SampleMod;

            public sealed class ModDerivedDisposable : CompositeDisposable
            {
                public ModDerivedDisposable(IntPtr ptr) : base(ptr) { }

                [OverloadResolutionPriority(1)]
                public void ModManagedAction(Action callback) => callback();
            }

            public static class Probe
            {
                public static void Run()
                {
                    // 1. Generated wrapper +1 synthetic overload -> MUST flag SPTIL028
                    _ = typeof(CompositeDisposable).GetMethod("AddDisposable", [typeof(Action)]);

                    // 2. Inherited non-generated base +1 real managed method walked from generated wrapper -> MUST NOT flag SPTIL028
                    _ = typeof(CompositeDisposable).GetMethod("RealManagedBaseMethod", [typeof(Action)]);

                    // 3. Mod-authored +1 managed method on Il2CppObjectBase subclass -> MUST NOT flag SPTIL028
                    _ = AccessTools.Method(typeof(ModDerivedDisposable), "ModManagedAction", [typeof(Action)]);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [stubRef]);

        var diags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()]))
            .Where(static d => d.Id == "SPTIL028")
            .ToArray();

        var hit = Assert.Single(diags);
        Assert.Contains("AddDisposable", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
