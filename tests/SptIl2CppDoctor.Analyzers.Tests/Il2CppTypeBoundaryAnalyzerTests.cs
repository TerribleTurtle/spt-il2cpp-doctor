using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppTypeBoundaryAnalyzerTests
{
    private const string SyntheticIl2CppTypesSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace EFT
        {
            public enum ECaliber
            {
                NineMm = 1,
                FiveFiveSix = 2,
            }

            public struct HitVector3
            {
                public float X;
                public float Y;
                public float Z;

                public static implicit operator Il2CppSystem.Object(HitVector3 v) => new Il2CppSystem.Object(IntPtr.Zero);
                public static explicit operator HitVector3(Il2CppSystem.Object o) => default;
            }

            public class MongoID : Il2CppSystem.ValueType
            {
                public MongoID(IntPtr ptr) : base(ptr) { }
            }

            public interface IItemOwner : IIl2CppObjectBase { }
            public interface IKillable : IIl2CppObjectBase { }
            public interface IMedEffect : IIl2CppObjectBase { }
            public interface IFractureEffect : IMedEffect { }
            public interface IServerDependentOperation : IIl2CppObjectBase { }
            public interface IUnrelatedRadio : IIl2CppObjectBase { }

            public class Item : Il2CppSystem.Object
            {
                public Item(IntPtr ptr) : base(ptr) { }
            }

            public class Ammo : Item
            {
                public Ammo(IntPtr ptr) : base(ptr) { }
            }

            public class LootItem : Il2CppSystem.Object, IKillable
            {
                public LootItem(IntPtr ptr) : base(ptr) { }
            }

            public class Corpse : LootItem
            {
                public Corpse(IntPtr ptr) : base(ptr) { }
            }

            // Unsealed by PassSptUnsealClasses even though it was sealed in IL2CPP and implements zero interfaces
            public class UnsealedAudioClip : Il2CppSystem.Object
            {
                public UnsealedAudioClip(IntPtr ptr) : base(ptr) { }
            }

            public abstract class AbstractOperation : Il2CppSystem.Object
            {
                protected AbstractOperation(IntPtr ptr) : base(ptr) { }
            }

            public class MoveOperation : AbstractOperation, IServerDependentOperation
            {
                public MoveOperation(IntPtr ptr) : base(ptr) { }
            }

            public class InventoryController : Il2CppSystem.Object, IItemOwner
            {
                public InventoryController(IntPtr ptr) : base(ptr) { }
            }

            public class GenericContainer<T> : Il2CppSystem.Object
            {
                public GenericContainer(IntPtr ptr) : base(ptr) { }
                public bool IsActive => true;
            }

            public class NonGenericStashInteractions : GenericContainer<Item>
            {
                public NonGenericStashInteractions(IntPtr ptr) : base(ptr) { }
            }

            public abstract class BaseItemCollection : Il2CppSystem.Object
            {
                protected BaseItemCollection(IntPtr ptr) : base(ptr) { }
            }

            public class ConcreteBridgedItemCollection : BaseItemCollection, Il2CppSystem.Collections.Generic.IEnumerable<Item>
            {
                public ConcreteBridgedItemCollection(IntPtr ptr) : base(ptr) { }
                public System.Collections.Generic.IEnumerator<Item> GetEnumerator() => System.Linq.Enumerable.Empty<Item>().GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> SyntheticIl2CppTypesReference =
        new(() => AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticIl2CppTypesSource));

    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public static class UnportedCasts
            {
                public static bool Check(Il2CppSystem.Object obj) =>
                    obj is Il2CppSystem.Collections.Generic.List<Item> ||
                    obj is Il2CppStructArray<byte>;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [SyntheticIl2CppTypesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil013_GenericIl2CppInstantiationAndIl2CppArraysInIsAsSwitchAndRecursivePatterns_ReportError()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public static class BrokenGenericAndArrayCasts
            {
                public static void Inspect(Il2CppSystem.Object obj, IIl2CppObjectBase iface)
                {
                    // 1. 'is' to generic IL2CPP class
                    if (obj is Il2CppSystem.Collections.Generic.List<Item>) { }

                    // 2. 'as' to generic IL2CPP class
                    var container = obj as GenericContainer<Item>;

                    // 3. 'switch' statement declaration & type patterns to generic IL2CPP interface and arrays
                    switch (obj)
                    {
                        case Il2CppSystem.Collections.Generic.IEnumerable<Item> seq:
                            _ = seq;
                            break;
                        case Il2CppReferenceArray<Item>:
                            break;
                        case Il2CppStringArray strs:
                            _ = strs;
                            break;
                    }

                    // 4. 'as' to Il2CppStructArray<byte> and 'is' to Il2CppArrayBase<int>
                    var bytes = obj as Il2CppStructArray<byte>;
                    if (obj is Il2CppArrayBase<int>) { }

                    // 5. Recursive property pattern to generic IL2CPP type + switch expression arm + CLR array from IIl2CppObjectBase
                    if (iface is GenericContainer<Item> { IsActive: true } active) { _ = active; }
                    var mapped = iface switch
                    {
                        byte[] raw => raw.Length,
                        _ => 0,
                    };
                    _ = container;
                    _ = bytes;
                    _ = mapped;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        Assert.Equal(9, sptil013.Length);
        Assert.All(sptil013, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.All(sptil013, static d => Assert.Contains("TryCast", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil013_BoxedPrimitivesEnumsStructsAndUnimplementedUnsealedInterfaces_ReportError()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public static class BrokenBoxAndInterfaceCasts
            {
                public static void InspectBoxes(Il2CppSystem.Object boxed)
                {
                    // 1-5. Direct 'boxed is ...' (half-ported 4.1 code) AND workaround '(object)boxed is ...' for primitive, blittable struct, and enum
                    if (boxed is int directCount) { _ = directCount; }
                    if (boxed is HitVector3 directVec) { _ = directVec; }
                    if ((object)boxed is int count) { _ = count; }
                    if ((object)boxed is HitVector3 vec) { _ = vec; }
                    var side = (object)boxed switch
                    {
                        ECaliber cal => (int)cal,
                        _ => 0,
                    };
                    _ = side;
                }

                public static void InspectUnsealedInterfaces(
                    IKillable killable,
                    UnsealedAudioClip audioClip,
                    BaseItemCollection baseCollection,
                    Il2CppSystem.Collections.Generic.Dictionary<string, Item> il2cppDict)
                {
                    // 4. UnsealClasses trap: someInterface is UnrelatedWrapper (compiles under UnsealClasses, silently false at runtime)
                    if (killable is UnsealedAudioClip clip) { _ = clip; }

                    // 5. Unsealed wrapper -> unimplemented IL2CPP interface
                    var radio = audioClip as IUnrelatedRadio;

                    // 6. Unsealed wrapper -> unimplemented System.IDisposable
                    if (audioClip is IDisposable disp) { disp.Dispose(); }

                    // 7. BridgeSystemInterfaces gap: Il2Cpp Dictionary<K,V> is NOT bridged to System.Collections.Generic.IDictionary<K,V>
                    if (il2cppDict is IDictionary<string, Item> managedDict) { _ = managedDict; }

                    // 8. Subtype implements IEnumerable<Item>, NOT incompatible closed generic IEnumerable<UnsealedAudioClip>
                    if (baseCollection is IEnumerable<UnsealedAudioClip> wrongClosed) { _ = wrongClosed; }

                    _ = radio;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        Assert.Equal(10, sptil013.Length);
        Assert.All(sptil013, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal(5, sptil013.Count(static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Unbox", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Sptil013_MostDerivedWrappersBridgeSystemInterfacesAndManagedSubtypes_ProduceZeroFalsePositives()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public interface IModInventoryExtension
            {
                void Sync();
            }

            public sealed class CustomModInventoryController : InventoryController, IModInventoryExtension
            {
                public CustomModInventoryController(IntPtr ptr) : base(ptr) { }
                public void Sync() { }
            }

            public static class ValidSpt50Casts
            {
                public static void Verify(
                    Item baseItem,
                    IKillable killable,
                    AbstractOperation operation,
                    InventoryController invController,
                    IMedEffect medEffect,
                    GenericContainer<Item> genericBase,
                    Il2CppSystem.Collections.Generic.List<Item> il2cppList,
                    Il2CppSystem.IDisposable il2cppDisposable,
                    BaseItemCollection baseCollection,
                    Il2CppSystem.Object rawIl2CppObj,
                    object plainClrObject)
                {
                    // 1. Most-derived non-generic wrapper class -> derived class ('is', 'as', 'switch', 'and not')
                    if (baseItem is Ammo ammo) { _ = ammo; }
                    var asAmmo = baseItem as Ammo;
                    if (killable is LootItem loot and not Corpse) { _ = loot; }

                    // 2. Generic base -> non-generic derived wrapper (Il2CppWrapperTypes resolves non-generic subclass!)
                    if (genericBase is NonGenericStashInteractions stash) { _ = stash; }

                    // 3. Property-only recursive pattern and 'var' pattern on generic base (no runtime type narrow!)
                    if (genericBase is { IsActive: true }) { }
                    if (genericBase is var sameRef) { _ = sameRef; }

                    // 4. Abstract base class -> interface implemented by concrete game subtype (MoveOperation : AbstractOperation, IServerDependentOperation)
                    if (operation is IServerDependentOperation dep) { _ = dep; }

                    // 5. Game base class -> managed interface implemented by injected mod subclass in current compilation
                    if (invController is IModInventoryExtension ext) { ext.Sync(); }

                    // 6. Non-generic IL2CPP interface -> sub-interface, and Il2CppSystem.Object -> non-generic ValueType box wrapper (MongoID)
                    if (medEffect is IFractureEffect frac) { _ = frac; }
                    if (rawIl2CppObj is MongoID mongoId) { _ = mongoId; }

                    // 7. BridgeSystemInterfaces static upcasts, non-generic subtype bridge casts, and generic covariance (IEnumerable<Item> -> IEnumerable<Il2CppSystem.Object>)
                    if (il2cppList is IList<Item> asSysList && il2cppList is IEnumerable asSysEnum) { _ = asSysList; _ = asSysEnum; }
                    if (il2cppDisposable is IDisposable sysDisp) { sysDisp.Dispose(); }
                    if (baseCollection is IEnumerable<Item> bridgedItems) { _ = bridgedItems; }
                    if (baseCollection is IEnumerable<Il2CppSystem.Object> covariantItems) { _ = covariantItems; }

                    // 8. Proper TryCast / Cast / Unbox / op_Explicit and plain managed CLR object pattern matching
                    var listViaTryCast = rawIl2CppObj.TryCast<Il2CppSystem.Collections.Generic.List<Item>>();
                    var unboxedInt = rawIl2CppObj.Unbox<int>();
                    var explicitVec = (HitVector3)rawIl2CppObj;
                    if (plainClrObject is int plainInt) { _ = plainInt; }
                    if (plainClrObject is List<Item> plainList) { _ = plainList; }

                    _ = asAmmo;
                    _ = listViaTryCast;
                    _ = unboxedInt;
                    _ = explicitVec;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil013_Il2CppInterop1622BlittableStructsWithInterfaces_AllowStructSourceAndCatchInterfaceToStructIsCheck()
    {
        const string interop1622StubSource = """
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT.InventoryLogic
            {
                public interface IContainerResizeResult : IIl2CppObjectBase { }

                public struct NoContainerResizeResult : IContainerResizeResult
                {
                    public int Code;
                }
            }
            """;

        var stub1622Ref = AnalyzerTestHarness.CompileInteropStubReference("Interop1622TypeBoundaryStubs", interop1622StubSource);

        const string source = """
            using EFT.InventoryLogic;

            namespace SampleMod;

            public static class Interop1622BoundaryPatterns
            {
                public static int ValidStructSourcePatterns(NoContainerResizeResult resizeStruct)
                {
                    IContainerResizeResult passedAsInterface = resizeStruct;
                    _ = passedAsInterface;

                    if (resizeStruct is IContainerResizeResult asIface) { _ = asIface; }
                    if ((object)resizeStruct is int plainInt) { return plainInt; }

                    return (object)resizeStruct switch
                    {
                        string text => text.Length,
                        _ => 0,
                    };
                }

                public static int BrokenInterfaceToStructPatterns(IContainerResizeResult iface)
                {
                    if (iface is NoContainerResizeResult direct)
                    {
                        return direct.Code;
                    }

                    return iface switch
                    {
                        NoContainerResizeResult matched => matched.Code,
                        _ => -1,
                    };
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value, stub1622Ref]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        Assert.Equal(2, sptil013.Length);
        Assert.All(sptil013, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains("NoContainerResizeResult", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("Unbox", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil013_CoexistenceNarrowing_SkipsUpstreamSubsetsWhenDeferred_AndRetainsUniqueGapFillingCases(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string narrowingStubSource = """
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT.InventoryLogic
            {
                public interface IContainerResizeResult : IIl2CppObjectBase { }

                public struct NoContainerResizeResult : IContainerResizeResult
                {
                    public int Code;
                }

                [OriginalName("Assembly-CSharp.dll", "EFT.InventoryLogic", "GeneratedDamageStruct")]
                public struct GeneratedDamageStruct
                {
                    public float Amount;
                }

                [OriginalName("Assembly-CSharp.dll", "EFT.InventoryLogic", "GeneratedCaliberEnum")]
                public enum GeneratedCaliberEnum
                {
                    NineMm = 1,
                }
            }
            """;

        var narrowingStubRef = AnalyzerTestHarness.CompileInteropStubReference(
            "NarrowingTypeBoundaryStubs",
            narrowingStubSource);

        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;
            using EFT.InventoryLogic;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public struct ModLocalStruct
            {
                public int Value;
            }

            public static class NarrowingMatrixCasts
            {
                public static void Inspect(
                    Il2CppSystem.Object boxed,
                    IIl2CppObjectBase anyIface,
                    IContainerResizeResult resizeIface,
                    IKillable killable,
                    UnsealedAudioClip audioClip,
                    Il2CppSystem.Collections.Generic.Dictionary<string, Item> il2cppDict)
                {
                    // --- Upstream-covered subsets (skipped in deferred mode: SPT0101 + SPT0102) ---
                    // 1. Generic IL2CPP class (SPT0101 checks TypeKind.Class only)
                    if (boxed is GenericContainer<Item>) { }

                    // 2. Generic IL2CPP interface (upstream SPT0101 skips TypeKind.Interface -> KEPT in deferred mode)
                    if (boxed is Il2CppSystem.Collections.Generic.IEnumerable<Item>) { }

                    // 3-5. Il2CppArrayBase family (SPT0101)
                    var bytes = anyIface as Il2CppStructArray<byte>;
                    if (boxed is Il2CppStringArray) { }
                    if (boxed is Il2CppArrayBase<int>) { }

                    // 6-8. IIl2CppObjectBase-interface -> IL2CPP-generated struct/enum (SPT0102)
                    if (resizeIface is NoContainerResizeResult resizeStruct) { _ = resizeStruct; }
                    if (killable is GeneratedDamageStruct) { }
                    if (killable is GeneratedCaliberEnum) { }

                    // --- Unique gap-filling subsets (MUST stay active in all modes) ---
                    // 9-11. IIl2CppObjectBase-interface -> BCL primitive / BCL struct / mod-local struct
                    if (resizeIface is int) { }
                    if (resizeIface is Guid) { }
                    if (resizeIface is ModLocalStruct) { }

                    // 12-15. Non-interface (Il2CppSystem.Object) -> boxed value types (primitive, IL2CPP struct/enum)
                    if ((object)boxed is int boxedInt) { _ = boxedInt; }
                    if ((object)boxed is GeneratedDamageStruct boxedGenStruct) { _ = boxedGenStruct; }
                    if ((object)boxed is GeneratedCaliberEnum boxedGenEnum) { _ = boxedGenEnum; }
                    if ((object)boxed is NoContainerResizeResult boxedResize) { _ = boxedResize; }

                    // 16. Managed CLR T[] array
                    if (anyIface is byte[]) { }

                    // 17-20. Unimplemented unsealed interface & unbridged System.* interfaces
                    if (killable is UnsealedAudioClip clip) { _ = clip; }
                    var radio = audioClip as IUnrelatedRadio;
                    if (audioClip is IDisposable disp) { disp.Dispose(); }
                    if (il2cppDict is IDictionary<string, Item> managedDict) { _ = managedDict; }
                    _ = bytes;
                    _ = radio;
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value, narrowingStubRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        var messages = sptil013.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        // Unique 13 diagnostics MUST stay active in every mode (including generic IL2CPP interface skipped by upstream SPT0101)
        Assert.Contains(messages, static m => m.Contains("IEnumerable<Item>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'int' from 'IContainerResizeResult'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'Guid' from 'IContainerResizeResult'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'ModLocalStruct' from 'IContainerResizeResult'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'int' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'GeneratedDamageStruct' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'GeneratedCaliberEnum' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'NoContainerResizeResult' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("managed CLR array 'byte[]'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("UnsealedAudioClip", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IUnrelatedRadio", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IDisposable", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IDictionary<string, Item>", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Equal(13, sptil013.Length);
            Assert.DoesNotContain(messages, static m => m.Contains("GenericContainer<Item>", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("array wrapper 'Il2CppStructArray<byte>'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("array wrapper 'Il2CppStringArray'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("array wrapper 'Il2CppArrayBase<int>'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("'NoContainerResizeResult' from 'IContainerResizeResult'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("'GeneratedDamageStruct' from 'IKillable'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("'GeneratedCaliberEnum' from 'IKillable'", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(20, sptil013.Length);
            Assert.Contains(messages, static m => m.Contains("GenericContainer<Item>", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("array wrapper 'Il2CppStructArray<byte>'", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("array wrapper 'Il2CppStringArray'", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("array wrapper 'Il2CppArrayBase<int>'", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("'NoContainerResizeResult' from 'IContainerResizeResult'", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("'GeneratedDamageStruct' from 'IKillable'", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("'GeneratedCaliberEnum' from 'IKillable'", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil013_ExplicitCasts_CatchBrokenIl2CppCasts_RespectCoexistence_AndSkipValidOrUserDefinedOperators(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string explicitCastStubSource = """
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT.InventoryLogic
            {
                public interface IContainerResizeResult : IIl2CppObjectBase { }

                [OriginalName("Assembly-CSharp.dll", "EFT.InventoryLogic", "NoContainerResizeResult")]
                public struct NoContainerResizeResult : IContainerResizeResult
                {
                    public int Code;
                }
            }
            """;

        var stubRef = AnalyzerTestHarness.CompileInteropStubReference(
            "ExplicitCastBoundaryStubs",
            explicitCastStubSource);

        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;
            using EFT.InventoryLogic;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public static class ExplicitCastCases
            {
                public static void Inspect(
                    Il2CppSystem.Object boxed,
                    IIl2CppObjectBase anyIface,
                    IContainerResizeResult resizeIface,
                    Item baseItem,
                    IKillable killable,
                    UnsealedAudioClip audioClip,
                    Il2CppSystem.Collections.Generic.Dictionary<string, Item> il2cppDict)
                {
                    // --- Upstream-covered subsets (deferred in auto/defer; active in full/CLI) ---
                    var c1 = (GenericContainer<Item>)boxed;
                    var c2 = (Il2CppReferenceArray<Item>)anyIface;
                    var c3 = (NoContainerResizeResult)resizeIface;

                    // --- Unique gap-filling explicit casts (MUST fire in every mode) ---
                    var u1 = (Il2CppSystem.Collections.Generic.IEnumerable<Item>)boxed;
                    var u2 = (byte[])(object)anyIface;
                    var u3 = (int)(object)boxed;
                    var u4 = (UnsealedAudioClip)killable;
                    var u5 = (IUnrelatedRadio)audioClip;
                    var u6 = (IDictionary<string, Item>)il2cppDict;

                    // --- Valid explicit casts & user-defined op_Explicit (MUST NOT fire) ---
                    var ok1 = (Ammo)baseItem;
                    var ok2 = (LootItem)killable;
                    var ok3 = (HitVector3)boxed; // user-defined op_Explicit (PassSptBoxingConversions)
                    var ok4 = (object)boxed;
                    var ok5 = (GenericContainer<Item>?)null;

                    _ = (c1, c2, c3, u1, u2, u3, u4, u5, u6, ok1, ok2, ok3, ok4, ok5);
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppTypesReference.Value, stubRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        var messages = sptil013.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        Assert.Contains(messages, static m => m.Contains("IEnumerable<Item>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("managed CLR array 'byte[]'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'int' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("UnsealedAudioClip", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IUnrelatedRadio", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IDictionary<string, Item>", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Equal(6, sptil013.Length);
            Assert.DoesNotContain(messages, static m => m.Contains("GenericContainer<Item>", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("Il2CppReferenceArray<Item>", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("NoContainerResizeResult", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(9, sptil013.Length);
            Assert.Contains(messages, static m => m.Contains("GenericContainer<Item>", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("Il2CppReferenceArray<Item>", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("NoContainerResizeResult", StringComparison.Ordinal));
        }
    }

    private const string GeneratedGenericInterop1630StubSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace EFT.Generated1630
        {
            [OriginalName("Assembly-CSharp.dll", "EFT.Generated1630", "GeneratedCaliberEnum")]
            public enum GeneratedCaliberEnum
            {
                NineMm = 1,
            }

            [OriginalName("Assembly-CSharp.dll", "EFT.Generated1630", "GeneratedDamageStruct")]
            public struct GeneratedDamageStruct
            {
                public float Amount;
            }

            public class GeneratedItem : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public GeneratedItem(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
            }

            public class GeneratedNullableBox<T> : Il2CppSystem.ValueType
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public GeneratedNullableBox(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
            }

            public class GeneratedList<T> : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public GeneratedList(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
            }

            public class GeneratedMap<TKey, TValue> : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public GeneratedMap(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
            }

            public class GeneratedOuter<T> : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public GeneratedOuter(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;

                public class Nested : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                    public Nested(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                }
            }

            public interface IGeneratedSequence<T> : IIl2CppObjectBase
            {
                [CallerCount(0)]
                int GetCount();
            }

            public interface IGeneratedKillable : IIl2CppObjectBase
            {
                [CallerCount(0)]
                bool IsAlive();
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> GeneratedGenericInterop1630StubRef =
        new(() => AnalyzerTestHarness.CompileInteropStubReference("GeneratedGenericInterop1630Stubs", GeneratedGenericInterop1630StubSource));

    [Fact]
    public async Task Sptil013_OnIl2CppInterop1630OrNewer_ExemptsResolvableGenericClasses_AndFlagsUnresolvableArgsInterfacesArraysAndBoxes()
    {
        const string source = """
            using System;
            using EFT.Generated1630;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ModInjectedComponent : MonoBehaviour
            {
                public ModInjectedComponent(IntPtr ptr) : base(ptr) { }
            }

            public enum ModCustomEnum
            {
                First = 1,
            }

            public struct ModCustomStruct
            {
                public int Value;
            }

            public static class GenericCastsOn1630
            {
                public static void CheckValid(Il2CppSystem.Object obj, IIl2CppObjectBase anyIface)
                {
                    // All resolvable by Il2CppWrapperTypes.FindInstantiation / FindArgument in 1.6.30+
                    if (obj is GeneratedList<GeneratedItem> items) { _ = items; }
                    var ints = obj as GeneratedList<int>;
                    var map = obj as GeneratedMap<string, GeneratedDamageStruct>;
                    var enums = (GeneratedList<GeneratedCaliberEnum>)obj;
                    if (obj is GeneratedList<GeneratedList<GeneratedItem>>) { }
                    if (obj is GeneratedList<Il2CppReferenceArray<GeneratedItem>>) { }
                    if (obj is GeneratedList<Il2CppStructArray<int>>) { }
                    if (obj is GeneratedList<Il2CppStringArray>) { }
                    if (obj is GeneratedOuter<GeneratedItem>.Nested) { }
                    if (obj is GeneratedList<GeneratedNullableBox<int>>) { }
                    if (anyIface is GeneratedList<GeneratedItem>) { }
                    _ = (ints, map, enums);
                }

                public static void CheckStillBroken(Il2CppSystem.Object obj, IGeneratedKillable killable)
                {
                    // 1-7. Generic classes with non-generated / unresolvable type arguments still fall back to T
                    if (obj is GeneratedList<ModInjectedComponent>) { }
                    var customEnums = (GeneratedList<ModCustomEnum>)obj;
                    var customStructs = obj as GeneratedList<ModCustomStruct>;
                    if (obj is GeneratedList<Guid>) { }
                    if (obj is GeneratedList<GeneratedItem[]>) { }
                    if (obj is GeneratedList<Il2CppArrayBase<int>>) { }
                    if (obj is GeneratedOuter<ModCustomEnum>.Nested) { }

                    // 8-11. Generic IL2CPP interface, top-level IL2CPP array, boxed primitive, and unimplemented interface -> generic class
                    if (obj is IGeneratedSequence<GeneratedItem>) { }
                    if (obj is Il2CppReferenceArray<GeneratedItem>) { }
                    if (obj is int) { }
                    if (killable is GeneratedList<GeneratedItem>) { }

                    _ = (customEnums, customStructs);
                }
            }
            """;

        var runtime1630 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.30.0");
        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [GeneratedGenericInterop1630StubRef.Value],
            il2CppInteropRuntimeReference: runtime1630);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        var messages = sptil013.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        Assert.Equal(11, sptil013.Length);
        Assert.Contains(messages, static m => m.Contains("GeneratedList<ModInjectedComponent>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("GeneratedList<ModCustomEnum>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("GeneratedList<ModCustomStruct>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("GeneratedList<Guid>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("GeneratedList<GeneratedItem[]>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("GeneratedList<Il2CppArrayBase<int>>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'Nested'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IGeneratedSequence<GeneratedItem>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("Il2CppReferenceArray<GeneratedItem>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'int' from 'Object'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("from interface 'IGeneratedKillable' to unsealed IL2CPP wrapper 'GeneratedList<GeneratedItem>'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil013_OnIl2CppInterop1629_StillFlagsAllGenericIl2CppClasses()
    {
        const string source = """
            using EFT.Generated1630;

            namespace SampleMod;

            public static class GenericCastsOn1629
            {
                public static void Check(Il2CppSystem.Object obj)
                {
                    if (obj is GeneratedList<GeneratedItem>) { }
                    var ints = obj as GeneratedList<int>;
                    if (obj is GeneratedOuter<GeneratedItem>.Nested) { }
                    _ = ints;
                }
            }
            """;

        var runtime1629 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.29.0");
        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [GeneratedGenericInterop1630StubRef.Value],
            il2CppInteropRuntimeReference: runtime1629);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]);

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        Assert.Equal(3, sptil013.Length);
        Assert.All(sptil013, static d => Assert.Contains("1.6.29", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil013_OnIl2CppInterop1630_Coexistence_DefersUnresolvableGenericClass_AndKeepsGenericInterface(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using EFT.Generated1630;

            namespace SampleMod;

            public enum ModLocalFlag { On = 1 }

            public static class Coexistence1630Casts
            {
                public static void Check(Il2CppSystem.Object obj)
                {
                    if (obj is GeneratedList<GeneratedItem>) { }
                    if (obj is GeneratedList<ModLocalFlag>) { }
                    if (obj is IGeneratedSequence<GeneratedItem>) { }
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var runtime1630 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.30.0");
        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [GeneratedGenericInterop1630StubRef.Value],
            il2CppInteropRuntimeReference: runtime1630);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil013 = diagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        var messages = sptil013.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        Assert.DoesNotContain(messages, static m => m.Contains("GeneratedList<GeneratedItem>", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("IGeneratedSequence<GeneratedItem>", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Single(sptil013);
            Assert.DoesNotContain(messages, static m => m.Contains("GeneratedList<ModLocalFlag>", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(2, sptil013.Length);
            Assert.Contains(messages, static m => m.Contains("GeneratedList<ModLocalFlag>", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sptil013_ScansReferencedAssembliesForManagedIl2CppSubclassesImplementingManagedInterfaces()
    {
        const string referencedModSource = """
            using System;
            using UnityEngine;

            namespace SharedModLib
            {
                public interface ISharedFeature { }
                public interface ISecondaryFeature { }
                public interface IUnimplementedFeature { }

                public sealed class SharedFeatureBehaviour : MonoBehaviour, ISharedFeature, ISecondaryFeature
                {
                    public SharedFeatureBehaviour(IntPtr ptr) : base(ptr) { }
                }

                // Generated IL2CPP wrapper implementing System.ICloneable MUST NOT be treated as a managed subclass
                [Il2CppInterop.Common.Attributes.OriginalName("Assembly-CSharp.dll", "SharedModLib", "GeneratedCloneableWrapper")]
                public class GeneratedCloneableWrapper : Il2CppSystem.Object, System.ICloneable
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                    public GeneratedCloneableWrapper(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    public object Clone() => this;
                }
            }
            """;

        var referencedModRef = AnalyzerTestHarness.CompileInteropStubReference("SharedModLib", referencedModSource);

        const string consumerSource = """
            using System;
            using SharedModLib;
            using UnityEngine;

            namespace ConsumerMod;

            public static class FeatureChecks
            {
                public static void Check(MonoBehaviour mb, ISharedFeature feature)
                {
                    // Valid: SharedModLib.SharedFeatureBehaviour is a referenced-assembly managed Il2CppObjectBase implementing both interfaces
                    if (mb is ISharedFeature) { }
                    if (feature is ISecondaryFeature) { }

                    // Invalid: no managed Il2CppObjectBase subtype implements IUnimplementedFeature or ICloneable
                    // (GeneratedCloneableWrapper is a generated IL2CPP interop wrapper, not a managed subclass)
                    if (mb is IUnimplementedFeature) { }
                    if (mb is ICloneable) { }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            consumerSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [referencedModRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()]))
            .Where(static d => d.Id == "SPTIL013")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, static m => m.Contains("IUnimplementedFeature", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static m => m.Contains("ICloneable", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static m => m.Contains("ISharedFeature", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static m => m.Contains("ISecondaryFeature", StringComparison.Ordinal));
    }
}
