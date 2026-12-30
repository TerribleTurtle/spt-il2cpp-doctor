using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class ClassInjectionAnalyzerTests
{
    private const string SyntheticIl2CppBasesSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace EFT
        {
            public enum EBodyPart
            {
                Head = 0,
                Chest = 1,
            }

            public struct BlittableShotVector
            {
                public float X;
                public float Y;
            }

            public class MongoID : Il2CppSystem.ValueType
            {
                public MongoID(IntPtr ptr) : base(ptr) { }
            }

            public class Player : UnityEngine.MonoBehaviour
            {
                public Player(IntPtr ptr) : base(ptr) { }
                public Player() : base(IntPtr.Zero) { }

                public virtual void OnInventoryOpened() { }
                public virtual void Proceed<T>(int slotIndex) { }
            }

            public class InventoryController : Il2CppSystem.Object
            {
                public InventoryController(IntPtr ptr) : base(ptr) { }
                public InventoryController(Player player, bool examined) : base(IntPtr.Zero) { }

                public virtual bool TryCheckBuffer(Il2CppStructArray<byte> data) => true;
                public virtual void RunStep(string label) { }
            }

            public class FactoryWithoutNativeCtors : Il2CppSystem.Object
            {
                public FactoryWithoutNativeCtors(IntPtr ptr) : base(ptr) { }
            }

            public class GrenadeFactory : Il2CppSystem.Object
            {
                public GrenadeFactory(IntPtr ptr) : base(ptr) { }
                public GrenadeFactory() : base(IntPtr.Zero) { }
            }

            public interface IMagazineProcess : IIl2CppObjectBase
            {
                void RunStep(string label);
            }

            public interface IGenericMagazineProcess : IIl2CppObjectBase
            {
                void ExecuteStep<T>(int step);
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> SyntheticIl2CppBasesReference =
        new(() => AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticIl2CppBasesSource));

    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class UnportedOverlay : UnityEngine.MonoBehaviour
            {
                public UnportedOverlay() : base(IntPtr.Zero) { }
            }

            public sealed class UnportedController : InventoryController
            {
                public UnportedController(Player p) : base(ClassInjector.DerivedConstructorPointer<UnportedController>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil010_MissingOrNonPublicOrUnchainedIntPtrConstructor_ReportsError()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1. Implicit default ctor chaining to base() (like FikaObservedGrenade : Player)
            public sealed class MissingIntPtrCtorSubclass : Player;

            // 2. Non-public (protected / internal / private) IntPtr ctor
            public sealed class ProtectedIntPtrCtorSubclass : UnityEngine.MonoBehaviour
            {
                internal ProtectedIntPtrCtorSubclass(IntPtr ptr) : base(ptr) { }
            }

            // 3. Public IntPtr ctor that passes IntPtr.Zero instead of forwarding ptr
            public sealed class UnchainedZeroIntPtrSubclass : Player
            {
                public UnchainedZeroIntPtrSubclass(IntPtr ptr) : base(IntPtr.Zero) { }
            }

            // 4. Public IntPtr ctor that implicitly calls base() instead of base(ptr)
            public sealed class ImplicitBaseCallIntPtrSubclass : Player
            {
                public ImplicitBaseCallIntPtrSubclass(IntPtr ptr) { }
            }

            // 5. Public IntPtr ctor with extra optional parameter (does not match GetConstructor([typeof(IntPtr)]))
            public sealed class OptionalSecondParamSubclass : UnityEngine.MonoBehaviour
            {
                public OptionalSecondParamSubclass(IntPtr ptr, int flags = 0) : base(ptr) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil010 = diagnostics.Where(static d => d.Id == "SPTIL010").ToArray();
        Assert.Equal(5, sptil010.Length);
        Assert.All(sptil010, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingIntPtrCtorSubclass", StringComparison.Ordinal));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ProtectedIntPtrCtorSubclass", StringComparison.Ordinal));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UnchainedZeroIntPtrSubclass", StringComparison.Ordinal));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ImplicitBaseCallIntPtrSubclass", StringComparison.Ordinal));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OptionalSecondParamSubclass", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil010_AbstractClassesPartialClassesPrimaryCtorsAndThisDelegation_ProduceZeroFalsePositives()
    {
        const string sourcePart1 = """
            using System;
            using EFT;

            namespace SampleMod;

            public abstract class AbstractManagedBase : UnityEngine.MonoBehaviour
            {
                protected AbstractManagedBase(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ValidStandardSubclass : AbstractManagedBase
            {
                public ValidStandardSubclass(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ValidNintPrimaryCtorSubclass(nint ptr) : UnityEngine.MonoBehaviour(ptr);

            public sealed class ValidThisChainedSubclass : UnityEngine.MonoBehaviour
            {
                private readonly bool _ready;

                private ValidThisChainedSubclass(IntPtr ptr, bool ready) : base(ptr)
                {
                    _ready = ready;
                }

                public ValidThisChainedSubclass(IntPtr ptr) : this(ptr, true) { }
            }

            public partial class SplitPartialSubclass : UnityEngine.MonoBehaviour
            {
                private int _ticks;
            }

            // Plain managed non-Il2Cpp class must be ignored completely
            public sealed class PlainManagedService
            {
                public PlainManagedService(string name) { }
            }
            """;

        const string sourcePart2 = """
            using System;

            namespace SampleMod;

            public partial class SplitPartialSubclass
            {
                public SplitPartialSubclass(IntPtr ptr) : base(ptr) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [sourcePart1, sourcePart2],
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL010"));
    }

    [Fact]
    public async Task Sptil011_DerivedConstructorPointerOnNonEmptyBaseWithoutInvokeBaseConstructor_ReportsWarning()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class UninitializedInventoryController : InventoryController
            {
                public UninitializedInventoryController(IntPtr ptr) : base(ptr) { }

                public UninitializedInventoryController(Player player)
                    : base(ClassInjector.DerivedConstructorPointer<UninitializedInventoryController>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public sealed class UninitializedGrenadeFactory : GrenadeFactory
            {
                public UninitializedGrenadeFactory(IntPtr ptr) : base(ptr) { }

                public UninitializedGrenadeFactory()
                    : base(ClassInjector.DerivedConstructorPointer<UninitializedGrenadeFactory>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public abstract class BrokenManagedBaseController : InventoryController
            {
                protected BrokenManagedBaseController(IntPtr ptr) : base(ptr) { }

                protected BrokenManagedBaseController(IntPtr ptr, Player player) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    // Forgot ClassInjector.InvokeBaseConstructor!
                }
            }

            public sealed class BrokenLeafController : BrokenManagedBaseController
            {
                public BrokenLeafController(IntPtr ptr) : base(ptr) { }

                public BrokenLeafController(Player player)
                    : base(ClassInjector.DerivedConstructorPointer<BrokenLeafController>(), player)
                {
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil011 = diagnostics.Where(static d => d.Id == "SPTIL011").ToArray();
        Assert.Equal(3, sptil011.Length);
        Assert.All(sptil011, static d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(sptil011, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UninitializedInventoryController", StringComparison.Ordinal));
        Assert.Contains(sptil011, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UninitializedGrenadeFactory", StringComparison.Ordinal));
        Assert.Contains(sptil011, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenLeafController", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil011_DirectAndChainedInvokeBaseConstructorAndTrivialBases_ProduceZeroFalsePositives()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1. Direct InvokeBaseConstructor + generic InvokeBaseConstructor<TBase>
            public sealed class DirectInitializedController : InventoryController
            {
                public DirectInitializedController(IntPtr ptr) : base(ptr) { }

                public DirectInitializedController(Player player)
                    : base(ClassInjector.DerivedConstructorPointer<DirectInitializedController>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor(this, player, true);
                }

                public DirectInitializedController(Player player, bool examined)
                    : base(ClassInjector.DerivedConstructorPointer<DirectInitializedController>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<InventoryController>(this, player, examined);
                }
            }

            // 2. Multi-hop : this(...) and : base(...) managed hierarchy chaining (Fika BaseInventoryController -> BotInventoryController pattern)
            public abstract class ManagedBaseInventoryController : InventoryController
            {
                protected ManagedBaseInventoryController(IntPtr ptr) : base(ptr) { }

                protected ManagedBaseInventoryController(IntPtr ptr, Player player, bool examined) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<InventoryController>(this, player, examined);
                }

                protected ManagedBaseInventoryController(Player player, bool examined)
                    : this(ClassInjector.DerivedConstructorPointer<ManagedBaseInventoryController>(), player, examined)
                {
                }
            }

            public sealed class ManagedChildInventoryController : ManagedBaseInventoryController
            {
                public ManagedChildInventoryController(IntPtr ptr) : base(ptr) { }

                public ManagedChildInventoryController(Player player)
                    : base(ClassInjector.DerivedConstructorPointer<ManagedChildInventoryController>(), player, false)
                {
                }
            }

            // 3. Direct Il2CppSystem.Object subclass (trivial native base ctor) & base without non-(IntPtr) ctors
            public sealed class ManagedObjectBridge : Il2CppSystem.Object
            {
                public ManagedObjectBridge(IntPtr ptr) : base(ptr) { }

                public ManagedObjectBridge()
                    : base(ClassInjector.DerivedConstructorPointer<ManagedObjectBridge>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public sealed class ManagedFactoryWithoutBaseCtors : FactoryWithoutNativeCtors
            {
                public ManagedFactoryWithoutBaseCtors(IntPtr ptr) : base(ptr) { }

                public ManagedFactoryWithoutBaseCtors()
                    : base(ClassInjector.DerivedConstructorPointer<ManagedFactoryWithoutBaseCtors>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL011"));
    }

    [Fact]
    public async Task Sptil012_UnsupportedIl2CppExportSignaturesWithoutHideFromIl2Cpp_ReportsError()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using EFT;

            namespace SampleMod;

            public struct ManagedModPayload
            {
                public string Label;
                public int Count;
            }

            public sealed class UninjectableHelperType : Il2CppSystem.Object
            {
                internal UninjectableHelperType(IntPtr ptr) : base(ptr) { }
            }

            public sealed class GenericManagedSub<T> : Il2CppSystem.Object
            {
                public GenericManagedSub(IntPtr ptr) : base(ptr) { }
            }

            public sealed class BadExportedOverlay : UnityEngine.MonoBehaviour
            {
                private int _slot;

                public BadExportedOverlay(IntPtr ptr) : base(ptr) { }

                // 1. Generic instance method with constructed-T IL2CPP parameter passing IsTypeSupported -> crashes ConvertMethodInfo
                public void ResolveGeneric<T>(Il2CppSystem.Collections.Generic.List<T> items, int count) => _ = (items, count);

                // 2. ByRef return passing IsTypeSupported -> crashes ConvertMethodInfo via MakeGenericType(Int32&)
                public ref int GetSlotRef() => ref _slot;

                // 3. Unity message returning System.Threading.Tasks.Task
                public Task Start() => Task.CompletedTask;

                // 4. Unity coroutine message returning managed System.Collections.IEnumerator instead of Il2CppSystem.Collections.IEnumerator
                private IEnumerator OnBecameVisible()
                {
                    yield break;
                }

                // 5. Unity message taking managed float[] instead of Il2CppStructArray<float>
                private void OnAudioFilterRead(float[] data, int channels) { }

                // 10. By-ref return property accessor passing IsTypeSupported -> crashes ConvertMethodInfo on get_ExposedSlotRef
                public ref int ExposedSlotRef => ref _slot;

                // 11. Non-slot method taking closed generic managed Il2CppObjectBase subclass -> passes IsTypeSupported and crashes ConvertMethodInfo on null class ptr
                public void AcceptGenericManaged(GenericManagedSub<int> sub) { }
            }

            public sealed class BadExportedPlayerAndInventory : InventoryController
            {
                public BadExportedPlayerAndInventory(IntPtr ptr) : base(ptr) { }

                // 6. Unbound IL2CPP base virtual method taking Span<byte>
                public bool TryCheckBuffer(Span<byte> data) => false;

                // 7. Unbound IL2CPP virtual slot method using in/out/ref managed non-blittable struct, delegate, and List<T>
                public void RunStep(in ManagedModPayload payload, Action callback, List<string> tags, out DateTime finishedAt)
                {
                    finishedAt = default;
                }
            }

            public sealed class BadOverridePlayer : Player, IGenericMagazineProcess
            {
                public BadOverridePlayer(IntPtr ptr) : base(ptr) { }

                // 8. Generic override of IL2CPP virtual method -> native vtable slot stays on base Player.Proceed<T>
                public override void Proceed<T>(int slotIndex) { }

                // 9. Unbound IL2CPP virtual slot taking an Il2CppObjectBase subclass that lacks a public (IntPtr) constructor
                public void OnInventoryOpened(UninjectableHelperType helper) { }

                // 12. Explicit IL2CPP interface implementation with generic signature -> writes MethodPointer == 0x0 into interface vtable
                void IGenericMagazineProcess.ExecuteStep<T>(int step) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil012 = diagnostics.Where(static d => d.Id == "SPTIL012").ToArray();
        Assert.Equal(12, sptil012.Length);
        Assert.All(sptil012, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ResolveGeneric", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GetSlotRef", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Start", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnBecameVisible", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnAudioFilterRead", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("TryCheckBuffer", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("RunStep", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Proceed", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnInventoryOpened", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ExposedSlotRef", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AcceptGenericManaged", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ExecuteStep", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil012_HideFromIl2CppValidIl2CppSignaturesStaticMethodsAndManagedHelpers_ProduceZeroFalsePositives()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using EFT;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public sealed class CleanExportedOverlay : UnityEngine.MonoBehaviour
            {
                private int _slot;

                public CleanExportedOverlay(IntPtr ptr) : base(ptr) { }

                // Hidden generic, ref-return, Task, Span<T>, delegate, and List<T> methods
                [HideFromIl2Cpp]
                public T ResolveGeneric<T>(T item) => item;

                [HideFromIl2Cpp]
                public ref int GetSlotRef() => ref _slot;

                [HideFromIl2Cpp]
                public ref int HiddenSlotRefProp => ref _slot;

                [HideFromIl2Cpp]
                public Task Start() => Task.CompletedTask;

                [HideFromIl2Cpp]
                private void OnAudioFilterRead(Span<float> buffer, Action done, List<int> tags) { }

                // Non-virtual bare-T generic helpers are handled cleanly by ClassInjector (IL2CPP_TYPE_MVAR) without crashing
                public T BareGenericHelper<T>(T item, int count) => item;
                public void UnregisterPacket<T>() { }

                // Static methods are never exported by ClassInjector
                public static T StaticGenericHelper<T>(Span<byte> bytes, List<T> items) => items[0];

                // Valid IL2CPP-supported Unity coroutine & exported methods (primitives, string, Il2Cpp arrays, Il2Cpp value types, byref Il2Cpp types)
                private Il2CppSystem.Collections.IEnumerator OnBecameVisible() => null!;

                public void ExportedInteropMethod(
                    string label,
                    ref int count,
                    out EBodyPart part,
                    ref BlittableShotVector shot,
                    ref MongoID id,
                    Il2CppStructArray<byte> rawBytes,
                    Il2CppReferenceArray<Player> players,
                    Il2CppStringArray names,
                    Il2CppSystem.Collections.Generic.List<Player> playerList,
                    Il2CppSystem.Action il2cppAction,
                    IMagazineProcess process)
                {
                    part = EBodyPart.Head;
                }

                // Purely managed non-slot C# methods automatically skipped by SPT ClassInjector.ReportIneligible
                public async Task<int> FetchManagedBackendAsync(List<string> ids, Action<int> onProgress)
                {
                    await Task.CompletedTask;
                    onProgress(ids.Count);
                    return ids.Count;
                }
            }

            public sealed class CleanInventorySubclass : InventoryController, IMagazineProcess
            {
                public CleanInventorySubclass(IntPtr ptr) : base(ptr) { }

                // Bound IL2CPP override + managed convenience overload sharing the name (ClassInjector.ReportUnboundOverrides parity)
                public override bool TryCheckBuffer(Il2CppStructArray<byte> data) => true;

                public bool TryCheckBuffer(byte[] managedData, float? optionalScale = null) => true;

                // Bound explicit IL2CPP interface implementation + managed convenience overload sharing the name
                void IMagazineProcess.RunStep(string label) { }

                public Task RunStep(List<string> managedBatch) => Task.CompletedTask;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL012"));
    }

    [Fact]
    public async Task Sptil017_NonAbstractManagedSubclassCallingNonIntPtrBaseConstructor_ReportsError()
    {
        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            // 1. Explicit parameterless ctor implicitly calling base() alongside valid (IntPtr) wrapping ctor
            public sealed class BadImplicitEmptyBaseSubclass : GrenadeFactory
            {
                public BadImplicitEmptyBaseSubclass(IntPtr ptr) : base(ptr) { }

                public BadImplicitEmptyBaseSubclass() { }
            }

            // 2. Explicit : base() call on native base
            public sealed class BadExplicitEmptyBaseSubclass : GrenadeFactory
            {
                public BadExplicitEmptyBaseSubclass(IntPtr ptr) : base(ptr) { }

                public BadExplicitEmptyBaseSubclass() : base() { }
            }

            // 3. Ported 4.1 parameterized : base(player, examined) call instead of DerivedConstructorPointer<T>()
            public sealed class BadParameterizedBaseSubclass : InventoryController
            {
                public BadParameterizedBaseSubclass(IntPtr ptr) : base(ptr) { }

                public BadParameterizedBaseSubclass(Player player, bool examined) : base(player, examined) { }
            }

            // 4. C# 12 primary constructor calling non-IntPtr base constructor
            public sealed class BadPrimaryCtorSubclass(Player player, bool examined) : InventoryController(player, examined)
            {
                public BadPrimaryCtorSubclass(IntPtr ptr) : this(null!, false) { }
            }

            // 5. Concrete subclass calling a non-IntPtr constructor on an abstract managed base
            public abstract class AbstractNonPtrManagedBase : InventoryController
            {
                protected AbstractNonPtrManagedBase(IntPtr ptr) : base(ptr) { }

                protected AbstractNonPtrManagedBase(Player player, bool examined) : base(player, examined) { }
            }

            public sealed class BadConcreteFromAbstractBase : AbstractNonPtrManagedBase
            {
                public BadConcreteFromAbstractBase(IntPtr ptr) : base(ptr) { }

                public BadConcreteFromAbstractBase(Player player) : base(player, true) { }
            }

            // 6. Implicit int -> nint numeric widening accidentally binding native (IntPtr) base constructor
            public sealed class BadIntWideningBaseSubclass : FactoryWithoutNativeCtors
            {
                public BadIntWideningBaseSubclass(IntPtr ptr) : base(ptr) { }

                public BadIntWideningBaseSubclass(int capacity) : base(capacity) { }
            }

            // 7. C# 12 primary constructor with implicit parameterless : base() initializer
            public sealed class BadImplicitPrimaryBaseSubclass(int tag) : GrenadeFactory
            {
                public int Tag { get; } = tag;

                public BadImplicitPrimaryBaseSubclass(IntPtr ptr) : this(0) { }
            }

            // 8. Non-wrapping constructor passing IntPtr.Zero / : this(IntPtr.Zero) instead of DerivedConstructorPointer<T>()
            public sealed class BadZeroPointerWorkaroundSubclass : GrenadeFactory
            {
                public BadZeroPointerWorkaroundSubclass(IntPtr ptr) : base(ptr) { }

                public BadZeroPointerWorkaroundSubclass() : base(IntPtr.Zero) { }

                public BadZeroPointerWorkaroundSubclass(string label) : this(IntPtr.Zero) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil017 = diagnostics.Where(static d => d.Id == "SPTIL017").ToArray();
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadImplicitEmptyBaseSubclass()", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadExplicitEmptyBaseSubclass()", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadParameterizedBaseSubclass(Player, bool)", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadPrimaryCtorSubclass(Player, bool)", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadConcreteFromAbstractBase(Player)", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadIntWideningBaseSubclass(int)", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadImplicitPrimaryBaseSubclass(int)", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadZeroPointerWorkaroundSubclass()", StringComparison.Ordinal));
        Assert.Contains(sptil017, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadZeroPointerWorkaroundSubclass(string)", StringComparison.Ordinal));
        Assert.Equal(9, sptil017.Length);
        Assert.All(sptil017, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Fact]
    public async Task Sptil017_DerivedConstructorPointerThisChainsAbstractBasesAndIntPtrWrappers_ProduceZeroFalsePositives()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1. Direct DerivedConstructorPointer + multi-hop : this(...) chain reaching DerivedConstructorPointer
            public sealed class CleanChainedController : InventoryController
            {
                public CleanChainedController(IntPtr ptr) : base(ptr) { }

                public CleanChainedController() : this("default") { }

                public CleanChainedController(string tag) : this(null!, tag.Length > 0) { }

                public CleanChainedController(Player player, bool examined)
                    : base(ClassInjector.DerivedConstructorPointer<CleanChainedController>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor(this, player, examined);
                }
            }

            // 2. : this(ClassInjector.DerivedConstructorPointer<T>()) delegating directly to (IntPtr) wrapping ctor
            public sealed class CleanThisToIntPtrWrapper : GrenadeFactory
            {
                public CleanThisToIntPtrWrapper(IntPtr ptr) : base(ptr) { }

                public CleanThisToIntPtrWrapper()
                    : this(ClassInjector.DerivedConstructorPointer<CleanThisToIntPtrWrapper>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<GrenadeFactory>(this);
                }
            }

            // 3. Abstract + non-abstract multi-level managed hierarchy forwarding (IntPtr, ...) (Fika BaseGameController / BaseInventoryController pattern)
            public abstract class AbstractGameControllerBase : GrenadeFactory
            {
                protected AbstractGameControllerBase(IntPtr ptr) : base(ptr) { }

                protected AbstractGameControllerBase(IntPtr ptr, string mode) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = mode;
                }

                // Abstract base constructors are exempt unless called by a concrete subclass
                protected AbstractGameControllerBase(string unallocatedMode) : base() { }
            }

            public class IntermediateGameController : AbstractGameControllerBase
            {
                public IntermediateGameController(IntPtr ptr) : base(ptr) { }

                protected IntermediateGameController(IntPtr ptr, string mode, bool strict) : base(ptr, mode)
                {
                    _ = strict;
                }

                public IntermediateGameController(string mode, bool strict)
                    : this(ClassInjector.DerivedConstructorPointer<IntermediateGameController>(), mode, strict)
                {
                }
            }

            public sealed class LeafGameController : IntermediateGameController
            {
                public LeafGameController(IntPtr ptr) : base(ptr) { }

                public LeafGameController(string mode)
                    : base(ClassInjector.DerivedConstructorPointer<LeafGameController>(), mode, true)
                {
                }
            }

            // 4. Primary (nint) wrapping constructor
            public sealed class CleanPrimaryWrapper(nint ptr) : UnityEngine.MonoBehaviour(ptr);

            // 5. Missing/broken single-(IntPtr) ctors remain exclusively owned by SPTIL010 (0 duplicate SPTIL017 errors)
            public sealed class OnlyImplicitDefaultCtor : GrenadeFactory;

            public sealed class BrokenSingleIntPtrWrapper : GrenadeFactory
            {
                public BrokenSingleIntPtrWrapper(IntPtr ptr) { }
            }

            // 6. Plain managed hierarchy (not Il2CppObjectBase) must be completely ignored
            public class PlainManagedBase
            {
                public PlainManagedBase(string name) { }
            }

            public sealed class PlainManagedDerived : PlainManagedBase
            {
                public PlainManagedDerived() : base("ok") { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL017"));
        Assert.Equal(2, diagnostics.Count(static d => d.Id == "SPTIL010"));
    }

    [Fact]
    public async Task Sptil020_DerivedConstructorPointerWithoutDerivedConstructorBody_ReportsError()
    {
        const string externalGeneratedMultiArgSource = """
            using System;
            using Il2CppInterop.Common.Attributes;

            namespace EFT
            {
                public class GeneratedMultiArgWrapper : Il2CppSystem.Object
                {
                    private static readonly int NativeFieldOffset_Mode = 16;

                    public GeneratedMultiArgWrapper(IntPtr ptr) : base(ptr) { }

                    [CallerCount(0)]
                    public GeneratedMultiArgWrapper(IntPtr ptr, string mode) : base(ptr)
                    {
                        _ = NativeFieldOffset_Mode;
                        _ = mode;
                    }
                }
            }
            """;

        var externalGeneratedRef = AnalyzerTestHarness.CompileInteropStubReference(
            "GeneratedMultiArgInterop",
            externalGeneratedMultiArgSource);

        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1. Direct Il2CppSystem.Object subclass (not gated on RequiresNativeBaseConstructorInvocation)
            public sealed class MissingBodyOnIl2CppObject : Il2CppSystem.Object
            {
                public MissingBodyOnIl2CppObject(IntPtr ptr) : base(ptr) { }

                public MissingBodyOnIl2CppObject()
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyOnIl2CppObject>())
                {
                }
            }

            // 2. Native base with fields/ctors omitting DerivedConstructorBody(this) (DisplayableErrorWrapper pattern)
            public sealed class MissingBodyOnInventoryController : InventoryController
            {
                private readonly Player _player;

                public MissingBodyOnInventoryController(IntPtr ptr) : base(ptr) => _player = null!;

                public MissingBodyOnInventoryController(Player player)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyOnInventoryController>())
                {
                    _player = player;
                    ClassInjector.InvokeBaseConstructor(this, player, true);
                }
            }

            // 3. C# 12 primary constructor passing DerivedConstructorPointer<T>()
            public sealed class MissingBodyPrimaryCtor()
                : Il2CppSystem.Object(ClassInjector.DerivedConstructorPointer<MissingBodyPrimaryCtor>())
            {
                public MissingBodyPrimaryCtor(IntPtr ptr) : this() => _ = ptr;
            }

            // 4. Expression-bodied constructor without DerivedConstructorBody(this)
            public sealed class MissingBodyExpressionCtor : Il2CppSystem.Object
            {
                private readonly bool _ready;

                public MissingBodyExpressionCtor(IntPtr ptr) : base(ptr) { }

                public MissingBodyExpressionCtor(bool ready)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyExpressionCtor>())
                    => _ready = ready;
            }

            // 5. Uncalled local function and uncalled lambda containing DerivedConstructorBody(this)
            public sealed class MissingBodyUncalledClosures : Il2CppSystem.Object
            {
                public MissingBodyUncalledClosures(IntPtr ptr) : base(ptr) { }

                public MissingBodyUncalledClosures(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyUncalledClosures>())
                {
                    void UnusedLocalInit() => ClassInjector.DerivedConstructorBody(this);
                    Action unusedLambda = () => ClassInjector.DerivedConstructorBody(this);
                    _ = mode;
                    _ = unusedLambda;
                }
            }

            // 6. Wrong-instance argument passed to DerivedConstructorBody(...)
            public sealed class MissingBodyWrongInstanceArg : Il2CppSystem.Object
            {
                public MissingBodyWrongInstanceArg(IntPtr ptr) : base(ptr) { }

                public MissingBodyWrongInstanceArg(Il2CppSystem.Object other)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyWrongInstanceArg>())
                {
                    ClassInjector.DerivedConstructorBody(other);
                }
            }

            // 7. Partial branch (only one arm of if calls DerivedConstructorBody(this))
            public sealed class MissingBodyPartialBranch : Il2CppSystem.Object
            {
                public MissingBodyPartialBranch(IntPtr ptr) : base(ptr) { }

                public MissingBodyPartialBranch(bool wire)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyPartialBranch>())
                {
                    if (wire)
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }
            }

            // 8. Helper called on another instance (not this-bound)
            public sealed class MissingBodyOtherReceiverHelper : Il2CppSystem.Object
            {
                public MissingBodyOtherReceiverHelper(IntPtr ptr) : base(ptr) { }

                public MissingBodyOtherReceiverHelper(MissingBodyOtherReceiverHelper other)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyOtherReceiverHelper>())
                {
                    other.WireSelf();
                }

                private void WireSelf() => ClassInjector.DerivedConstructorBody(this);
            }

            // 9. Same-assembly multi-hop : base(...) where ancestor never calls DerivedConstructorBody(this)
            public abstract class BrokenManagedBaseNoBody : Il2CppSystem.Object
            {
                protected BrokenManagedBaseNoBody(IntPtr ptr) : base(ptr) { }

                protected BrokenManagedBaseNoBody(IntPtr ptr, string tag) : base(ptr)
                {
                    _ = tag;
                }
            }

            public sealed class BrokenLeafNoBody : BrokenManagedBaseNoBody
            {
                public BrokenLeafNoBody(IntPtr ptr) : base(ptr) { }

                public BrokenLeafNoBody(string tag)
                    : base(ClassInjector.DerivedConstructorPointer<BrokenLeafNoBody>(), tag)
                {
                }
            }

            // 10. External generated wrapper with multi-arg (IntPtr, string) ctor must NOT bail out
            public sealed class MissingBodyOnGeneratedMultiArgBase : GeneratedMultiArgWrapper
            {
                public MissingBodyOnGeneratedMultiArgBase(IntPtr ptr) : base(ptr) { }

                public MissingBodyOnGeneratedMultiArgBase(string mode)
                    : base(ClassInjector.DerivedConstructorPointer<MissingBodyOnGeneratedMultiArgBase>(), mode)
                {
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value, externalGeneratedRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Equal(10, sptil020.Length);
        Assert.All(sptil020, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyOnIl2CppObject()", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyOnInventoryController(Player)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyPrimaryCtor()", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyExpressionCtor(bool)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyUncalledClosures(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyWrongInstanceArg(Object)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyPartialBranch(bool)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyOtherReceiverHelper(MissingBodyOtherReceiverHelper)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenLeafNoBody(string)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingBodyOnGeneratedMultiArgBase(string)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil020_ValidDirectChainedExternalManagedBaseAndHelperFlows_ProduceZeroFalsePositives()
    {
        const string externalManagedModSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace Fika.Core.Game
            {
                public abstract class HostGameController : Il2CppSystem.Object
                {
                    protected HostGameController(IntPtr ptr) : base(ptr) { }

                    protected HostGameController(IntPtr ptr, string profileId, bool headless) : base(ptr)
                    {
                        ClassInjector.DerivedConstructorBody(this);
                        _ = profileId;
                        _ = headless;
                    }
                }
            }
            """;

        var externalManagedModRef = AnalyzerTestHarness.CompileInteropStubReference(
            "Fika.Core",
            externalManagedModSource);

        const string source = """
            using System;
            using EFT;
            using Fika.Core.Game;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace SampleMod;

            // 1. Direct call + expression-bodied direct call + cast-to-Il2CppObjectBase direct call
            public sealed class CleanDirectBody : Il2CppSystem.Object
            {
                public CleanDirectBody(IntPtr ptr) : base(ptr) { }

                public CleanDirectBody()
                    : base(ClassInjector.DerivedConstructorPointer<CleanDirectBody>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }

                public CleanDirectBody(int tag)
                    : base(ClassInjector.DerivedConstructorPointer<CleanDirectBody>())
                    => ClassInjector.DerivedConstructorBody((Il2CppObjectBase)this);
            }

            // 2. : this(...) delegation chain calling DerivedConstructorBody(this) in target ctor
            public sealed class CleanThisChainedBody : Il2CppSystem.Object
            {
                public CleanThisChainedBody(IntPtr ptr) : base(ptr) { }

                private CleanThisChainedBody(IntPtr ptr, string mode) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = mode;
                }

                public CleanThisChainedBody(string mode)
                    : this(ClassInjector.DerivedConstructorPointer<CleanThisChainedBody>(), mode)
                {
                }
            }

            // 3. Multi-hop same-assembly : base(...) chain (Fika Base -> Intermediate -> Leaf)
            public abstract class CleanMultiHopBase : Il2CppSystem.Object
            {
                protected CleanMultiHopBase(IntPtr ptr) : base(ptr) { }

                protected CleanMultiHopBase(IntPtr ptr, string mode) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = mode;
                }
            }

            public class CleanMultiHopMiddle : CleanMultiHopBase
            {
                public CleanMultiHopMiddle(IntPtr ptr) : base(ptr) { }

                protected CleanMultiHopMiddle(IntPtr ptr, string mode, bool strict) : base(ptr, mode)
                {
                    _ = strict;
                }
            }

            public sealed class CleanMultiHopLeaf : CleanMultiHopMiddle
            {
                public CleanMultiHopLeaf(IntPtr ptr) : base(ptr) { }

                public CleanMultiHopLeaf(string mode)
                    : base(ClassInjector.DerivedConstructorPointer<CleanMultiHopLeaf>(), mode, true)
                {
                }
            }

            // 4. External-metadata multi-arg managed base ctor (Fika.Headless -> Fika.Core HostGameController)
            public sealed class CleanExternalManagedChild : HostGameController
            {
                public CleanExternalManagedChild(IntPtr ptr) : base(ptr) { }

                public CleanExternalManagedChild(string profileId)
                    : base(ClassInjector.DerivedConstructorPointer<CleanExternalManagedChild>(), profileId, true)
                {
                }
            }

            // 5. this-bound instance helpers (implicit this, explicit this, base helper) and called local function
            public abstract class CleanHelperBase : Il2CppSystem.Object
            {
                protected CleanHelperBase(IntPtr ptr) : base(ptr) { }

                protected void InitializeDerivedBody()
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public sealed class CleanHelperDerived : CleanHelperBase
            {
                public CleanHelperDerived(IntPtr ptr) : base(ptr) { }

                public CleanHelperDerived()
                    : base(ClassInjector.DerivedConstructorPointer<CleanHelperDerived>())
                {
                    InitializeDerivedBody();
                }

                public CleanHelperDerived(int a)
                    : base(ClassInjector.DerivedConstructorPointer<CleanHelperDerived>())
                {
                    this.InitializeDerivedBody();
                    _ = a;
                }

                public CleanHelperDerived(string b)
                    : base(ClassInjector.DerivedConstructorPointer<CleanHelperDerived>())
                {
                    base.InitializeDerivedBody();
                    _ = b;
                }

                public CleanHelperDerived(bool c)
                    : base(ClassInjector.DerivedConstructorPointer<CleanHelperDerived>())
                {
                    void WireNow() => ClassInjector.DerivedConstructorBody(this);
                    WireNow();
                    _ = c;
                }

                public CleanHelperDerived(long d)
                    : base(ClassInjector.DerivedConstructorPointer<CleanHelperDerived>())
                {
                    if (d > 0)
                    {
                        InitializeDerivedBody();
                    }
                    else
                    {
                        InitializeDerivedBody();
                    }
                }
            }

            // 6. Single-(IntPtr) ctor is owned by SPTIL010, never SPTIL020
            public sealed class SingleIntPtrOwnedBySptil010 : Il2CppSystem.Object
            {
                public SingleIntPtrOwnedBySptil010(IntPtr ptr)
                    : base(ClassInjector.DerivedConstructorPointer<SingleIntPtrOwnedBySptil010>())
                {
                    _ = ptr;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value, externalManagedModRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL020"));
        Assert.Single(diagnostics.Where(static d => d.Id == "SPTIL010"));
    }

    [Fact]
    public async Task Sptil020_ExternalGeneratedWrapperMarkers_PreventFalseBailoutAcrossAllInteropMarkerKinds()
    {
        const string markersStubSource = """
            using System;
            using Il2CppInterop.Common.Attributes;

            namespace EFT
            {
                public class DirectCallMarkerBase : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeDirectCallPtr_Ctor = new IntPtr(1);
                    public DirectCallMarkerBase(IntPtr ptr) : base(ptr) => _ = NativeDirectCallPtr_Ctor;
                    public DirectCallMarkerBase(IntPtr ptr, int tag) : base(ptr) => _ = tag;
                }

                public class InterfacePtrMarkerBase : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeInterfaceMethodInfoPtr_Run = new IntPtr(2);
                    public InterfacePtrMarkerBase(IntPtr ptr) : base(ptr) => _ = NativeInterfaceMethodInfoPtr_Run;
                    public InterfacePtrMarkerBase(IntPtr ptr, int tag) : base(ptr) => _ = tag;
                }

                public class CachedScanMarkerBase : Il2CppSystem.Object
                {
                    public CachedScanMarkerBase(IntPtr ptr) : base(ptr) { }

                    [CachedScanResults(RefRangeStart = 1, RefRangeEnd = 2)]
                    public CachedScanMarkerBase(IntPtr ptr, int tag) : base(ptr) => _ = tag;
                }

                [OriginalName("Assembly-CSharp.dll", "EFT", "OriginalNameMarkerBase")]
                public class OriginalNameMarkerBase : Il2CppSystem.Object
                {
                    public OriginalNameMarkerBase(IntPtr ptr) : base(ptr) { }
                    public OriginalNameMarkerBase(IntPtr ptr, int tag) : base(ptr) => _ = tag;
                }
            }
            """;

        var markersRef = AnalyzerTestHarness.CompileInteropStubReference("InteropMarkerVariants", markersStubSource);

        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class ChildA : DirectCallMarkerBase
            {
                public ChildA(IntPtr ptr) : base(ptr) { }
                public ChildA(int tag) : base(ClassInjector.DerivedConstructorPointer<ChildA>(), tag) { }
            }

            public sealed class ChildB : InterfacePtrMarkerBase
            {
                public ChildB(IntPtr ptr) : base(ptr) { }
                public ChildB(int tag) : base(ClassInjector.DerivedConstructorPointer<ChildB>(), tag) { }
            }

            public sealed class ChildC : CachedScanMarkerBase
            {
                public ChildC(IntPtr ptr) : base(ptr) { }
                public ChildC(int tag) : base(ClassInjector.DerivedConstructorPointer<ChildC>(), tag) { }
            }

            public sealed class ChildD : OriginalNameMarkerBase
            {
                public ChildD(IntPtr ptr) : base(ptr) { }
                public ChildD(int tag) : base(ClassInjector.DerivedConstructorPointer<ChildD>(), tag) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [markersRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Equal(4, sptil020.Length);
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ChildA(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ChildB(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ChildC(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ChildD(int)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil020_SiblingProjectCompilationReference_ManagedMultiArgBaseConstructorDoesNotFalsePositive()
    {
        const string siblingProjectSource = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SiblingModCore;

            public class SiblingManagedBase : InventoryController
            {
                public SiblingManagedBase(IntPtr ptr) : base(ptr) { }

                protected SiblingManagedBase(IntPtr ptr, string id) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = id;
                }
            }
            """;

        var siblingCompilation = AnalyzerTestHarness.CreateModCompilation(
            siblingProjectSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(siblingCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        // CompilationReference preserves DeclaringSyntaxReferences from the sibling project (IDE solution workspace behavior).
        var siblingCompilationRef = siblingCompilation.ToMetadataReference();

        const string childProjectSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using SiblingModCore;

            namespace ChildMod;

            public sealed class ChildController : SiblingManagedBase
            {
                public ChildController(IntPtr ptr) : base(ptr) { }

                public ChildController(string id)
                    : base(ClassInjector.DerivedConstructorPointer<ChildController>(), id)
                {
                }
            }
            """;

        var childCompilation = AnalyzerTestHarness.CreateModCompilation(
            childProjectSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value, siblingCompilationRef]);

        Assert.Empty(childCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            childCompilation,
            [new ClassInjectionAnalyzer()]);

        Assert.Empty(diagnostics.Where(static d => d.Id == "SPTIL020"));
    }

    [Fact]
    public async Task Sptil020_SingleFileSemanticDiagnostics_ReportsLocalMissingBodyWithoutCompilationEnd_AndDefersCrossTypeChains()
    {
        const string localMissingSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class LocalMissingBodyWrapper : Il2CppSystem.Object
            {
                public LocalMissingBodyWrapper(IntPtr ptr) : base(ptr) { }

                public LocalMissingBodyWrapper(int value)
                    : base(ClassInjector.DerivedConstructorPointer<LocalMissingBodyWrapper>())
                {
                    _ = value;
                }
            }
            """;

        const string crossTypeBaseSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public abstract class CrossFileManagedBase : Il2CppSystem.Object
            {
                protected CrossFileManagedBase(IntPtr ptr) : base(ptr) { }

                protected CrossFileManagedBase(IntPtr ptr, string id) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = id;
                }
            }
            """;

        const string crossTypeDerivedSource = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class CrossFileManagedDerived : CrossFileManagedBase
            {
                public CrossFileManagedDerived(IntPtr ptr) : base(ptr) { }

                public CrossFileManagedDerived(string id)
                    : base(ClassInjector.DerivedConstructorPointer<CrossFileManagedDerived>(), id)
                {
                }
            }
            """;

        const string partialPartA = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed partial class PartialSemanticWrapper : Il2CppSystem.Object
            {
                public PartialSemanticWrapper(IntPtr ptr) : base(ptr) { }

                public PartialSemanticWrapper(string tag)
                    : base(ClassInjector.DerivedConstructorPointer<PartialSemanticWrapper>())
                {
                    InitDerivedBody();
                    _ = tag;
                }
            }
            """;

        const string partialPartB = """
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed partial class PartialSemanticWrapper
            {
                private void InitDerivedBody() => ClassInjector.DerivedConstructorBody(this);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [localMissingSource, crossTypeBaseSource, crossTypeDerivedSource, partialPartA, partialPartB],
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ClassInjectionAnalyzer()));

        // 1. Single-type missing body must report SPTIL020 immediately in single-file IDE semantic analysis (no CompilationEnd wait).
        var localSemanticModel = compilation.GetSemanticModel(compilation.SyntaxTrees[0]);
        var localSemanticDiags = await withAnalyzers.GetAnalyzerSemanticDiagnosticsAsync(localSemanticModel, filterSpan: null, CancellationToken.None);
        var localSptil020 = localSemanticDiags.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Single(localSptil020);
        Assert.Contains("LocalMissingBodyWrapper(int)", localSptil020[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // 2. Cross-type managed-base chain must defer cleanly (zero false positives in single-file semantic mode).
        var derivedSemanticModel = compilation.GetSemanticModel(compilation.SyntaxTrees[2]);
        var derivedSemanticDiags = await withAnalyzers.GetAnalyzerSemanticDiagnosticsAsync(derivedSemanticModel, filterSpan: null, CancellationToken.None);
        Assert.Empty(derivedSemanticDiags.Where(static d => d.Id == "SPTIL020"));

        // 3. Partial class calling helper declared in sibling partial file must emit zero false positives in single-file semantic mode.
        var partialASemanticModel = compilation.GetSemanticModel(compilation.SyntaxTrees[3]);
        var partialASemanticDiags = await withAnalyzers.GetAnalyzerSemanticDiagnosticsAsync(partialASemanticModel, filterSpan: null, CancellationToken.None);
        Assert.Empty(partialASemanticDiags.Where(static d => d.Id == "SPTIL020"));

        // 4. Full compilation diagnostics match exactly 1 SPTIL020 (LocalMissingBodyWrapper only).
        var fullDiags = await withAnalyzers.GetAnalyzerDiagnosticsAsync(CancellationToken.None);
        var fullSptil020 = fullDiags.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Single(fullSptil020);
        Assert.Contains("LocalMissingBodyWrapper(int)", fullSptil020[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil020_PartialClassesAndNestedTypes_HandleSplitHelpersNestedSubclassesAndPlainNestedHelpers()
    {
        const string file1 = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed partial class PartialCleanBody : Il2CppSystem.Object
            {
                public PartialCleanBody(IntPtr ptr) : base(ptr) { }

                public PartialCleanBody()
                    : base(ClassInjector.DerivedConstructorPointer<PartialCleanBody>())
                {
                    WireInOtherPart();
                }

                public PartialCleanBody(int x)
                    : this(ClassInjector.DerivedConstructorPointer<PartialCleanBody>(), x)
                {
                }
            }

            public sealed partial class PartialBrokenBody : Il2CppSystem.Object
            {
                public PartialBrokenBody(IntPtr ptr) : base(ptr) { }

                public PartialBrokenBody(int x)
                    : base(ClassInjector.DerivedConstructorPointer<PartialBrokenBody>())
                {
                    DoUnrelatedWork(x);
                }
            }

            public static class PlainOuterHost
            {
                public sealed class NestedCleanWrapper : Il2CppSystem.Object
                {
                    public NestedCleanWrapper(IntPtr ptr) : base(ptr) { }

                    public NestedCleanWrapper()
                        : base(ClassInjector.DerivedConstructorPointer<NestedCleanWrapper>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }

                public sealed class NestedBrokenWrapper : Il2CppSystem.Object
                {
                    public NestedBrokenWrapper(IntPtr ptr) : base(ptr) { }

                    public NestedBrokenWrapper(string name)
                        : base(ClassInjector.DerivedConstructorPointer<NestedBrokenWrapper>())
                    {
                        _ = name;
                    }
                }
            }

            public sealed class OuterIl2CppHost : Il2CppSystem.Object
            {
                public OuterIl2CppHost(IntPtr ptr) : base(ptr) { }

                public OuterIl2CppHost()
                    : base(ClassInjector.DerivedConstructorPointer<OuterIl2CppHost>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }

                public sealed class InnerMissingBodyChild : Il2CppSystem.Object
                {
                    public InnerMissingBodyChild(IntPtr ptr) : base(ptr) { }

                    public InnerMissingBodyChild(int code)
                        : base(ClassInjector.DerivedConstructorPointer<InnerMissingBodyChild>())
                    {
                        _ = code;
                    }
                }

                public sealed class PlainNestedHelper
                {
                    public PlainNestedHelper(int value) { _ = value; }
                }
            }

            public sealed class OuterBrokenHost : Il2CppSystem.Object
            {
                public OuterBrokenHost(IntPtr ptr) : base(ptr) { }

                public OuterBrokenHost(bool flag)
                    : base(ClassInjector.DerivedConstructorPointer<OuterBrokenHost>())
                {
                    _ = flag;
                }

                public sealed class InnerCleanChild : Il2CppSystem.Object
                {
                    public InnerCleanChild(IntPtr ptr) : base(ptr) { }

                    public InnerCleanChild()
                        : base(ClassInjector.DerivedConstructorPointer<InnerCleanChild>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }
            }
            """;

        const string file2 = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed partial class PartialCleanBody
            {
                private void WireInOtherPart() => ClassInjector.DerivedConstructorBody(this);

                private PartialCleanBody(IntPtr ptr, int x) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = x;
                }
            }

            public sealed partial class PartialBrokenBody
            {
                private int _last;
                private void DoUnrelatedWork(int x) => _last = x;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [file1, file2],
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Equal(4, sptil020.Length);
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("PartialBrokenBody(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("NestedBrokenWrapper(string)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("InnerMissingBodyChild(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OuterBrokenHost(bool)", StringComparison.Ordinal));
    }

    [Fact]
    public void PrivateMetadataProbeAnalyzers_DoNotRootCompilationAcrossGc()
    {
        var weakCompilation = RunProbeUsingAnalyzersAndDropCompilation();

        for (var i = 0; i < 5; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weakCompilation.TryGetTarget(out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Compilation> RunProbeUsingAnalyzersAndDropCompilation()
    {
        const string probeInteropSource = """
            using System;
            using Il2CppInterop.Common.Attributes;

            namespace EFT
            {
                [OriginalName("Assembly-CSharp.dll", "EFT", "ProbeTarget")]
                public class ProbeTarget : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                    public ProbeTarget(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    public ProbeTarget(IntPtr ptr, int tag) : base(ptr) => _ = tag;
                    public void Trigger() { }
                }
            }
            """;

        var probeInteropRef = AnalyzerTestHarness.CompileInteropStubReference("ProbeInterop", probeInteropSource);

        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class GcProbeInjected : ProbeTarget
            {
                public GcProbeInjected(IntPtr ptr) : base(ptr) { }
                public GcProbeInjected(int tag) : base(ClassInjector.DerivedConstructorPointer<GcProbeInjected>(), tag) { }
            }

            [HarmonyPatch(typeof(ProbeTarget), nameof(ProbeTarget.Trigger))]
            public static class GcProbePatch
            {
                public static void Postfix(ProbeTarget __instance) => _ = __instance;
            }

            public static class GcProbeReflection
            {
                public static FieldInfo? Probe() => typeof(ProbeTarget).GetField("_missing", BindingFlags.Instance | BindingFlags.NonPublic);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [probeInteropRef]);

        var diagnostics = AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new ClassInjectionAnalyzer(),
                new HarmonyPatchSafetyAnalyzer(),
                new Il2CppFieldReflectionAnalyzer(),
            ]).GetAwaiter().GetResult();

        Assert.Contains(diagnostics, static d => d.Id == "SPTIL020");
        Assert.Contains(diagnostics, static d => d.Id == "SPTIL021");
        return new WeakReference<Compilation>(compilation);
    }

    [Fact]
    public async Task GameClassAttribute_SkipsCtorRules_SatisfiesSptil012IntPtrCtor_AndHandlesManualSubclassesWithoutGenerator()
    {
        const string gameClassAttributesStub = """
            #nullable enable
            namespace SPTushonka.GameClasses
            {
                [System.AttributeUsage(System.AttributeTargets.Class, Inherited = false)]
                internal sealed class GameClassAttribute : System.Attribute;

                [System.AttributeUsage(System.AttributeTargets.Property)]
                internal sealed class GameFieldAttribute(string? name = null) : System.Attribute
                {
                    public string? Name { get; } = name;
                }

                [System.AttributeUsage(System.AttributeTargets.Property)]
                internal sealed class GameComponentAttribute(string? name = null) : System.Attribute
                {
                    public string? Name { get; } = name;
                }
            }
            """;

        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;
            using Il2CppInterop.Runtime.Injection;
            using SPTushonka.GameClasses;
            using UnityEngine;

            namespace CustomVendor
            {
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class GameClassAttribute : Attribute { }
            }

            namespace SampleMod
            {
                [GameClass]
                public partial class MyGameItem : GrenadeFactory
                {
                    [GameField("CustomName")]
                    public partial string Label { get; set; }

                    [GameComponent("CustomComp")]
                    public partial MyGameBehaviour Attached { get; set; }
                }

                [GameClass]
                public partial class MyGameBehaviour : MonoBehaviour
                {
                    // Valid callback referencing a [GameClass] type must satisfy SPTIL012 HasPublicIntPtrConstructor
                    public void OnItemReceived(MyGameItem item) { }

                    // Unsupported managed Task return on 0-arg Unity callback must STILL trigger SPTIL012 on [GameClass] types
                    private System.Threading.Tasks.Task Update() => System.Threading.Tasks.Task.CompletedTask;
                }

                // Manual subclass of [GameClass] without GameClassGenerator having emitted Base(IntPtr)
                public class ManualChildItem : MyGameItem
                {
                    public ManualChildItem(IntPtr ptr) : base(ptr) { }

                    public ManualChildItem()
                        : base(ClassInjector.DerivedConstructorPointer<ManualChildItem>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                        ClassInjector.InvokeBaseConstructor(this);
                    }
                }

                // Primary-constructor manual subclass of [GameClass]
                public sealed class PrimaryManualChildItem(IntPtr ptr) : MyGameItem(ptr);

                // Grandchild chaining through manual subclass to [GameClass]
                public sealed class GrandChildItem : ManualChildItem
                {
                    public GrandChildItem(IntPtr ptr) : base(ptr) { }

                    public GrandChildItem()
                        : base(ClassInjector.DerivedConstructorPointer<GrandChildItem>())
                    {
                        ClassInjector.DerivedConstructorBody(this);
                        ClassInjector.InvokeBaseConstructor(this);
                    }
                }

                // Broken manual subclass of [GameClass]: missing (IntPtr) ctor, missing DerivedConstructorBody and InvokeBaseConstructor
                public sealed class BrokenManualChildItem : MyGameItem
                {
                    public BrokenManualChildItem(int value)
                        : base(ClassInjector.DerivedConstructorPointer<BrokenManualChildItem>())
                    {
                        _ = value;
                    }
                }

                // Negative control: wrong namespace [CustomVendor.GameClass] must still fire SPTIL010
                [CustomVendor.GameClass]
                public sealed class WrongNamespaceGameClass : MonoBehaviour
                {
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [gameClassAttributesStub, source],
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var sptil010 = diagnostics.Where(static d => d.Id == "SPTIL010").ToArray();
        var sptil011 = diagnostics.Where(static d => d.Id == "SPTIL011").ToArray();
        var sptil012 = diagnostics.Where(static d => d.Id == "SPTIL012").ToArray();
        var sptil017 = diagnostics.Where(static d => d.Id == "SPTIL017").ToArray();
        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();

        // SPTIL010 fires ONLY on BrokenManualChildItem and WrongNamespaceGameClass (zero FPs on MyGameItem, MyGameBehaviour, ManualChildItem, PrimaryManualChildItem, GrandChildItem)
        Assert.Equal(2, sptil010.Length);
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenManualChildItem", StringComparison.Ordinal));
        Assert.Contains(sptil010, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("WrongNamespaceGameClass", StringComparison.Ordinal));

        // SPTIL011 and SPTIL020 fire ONLY on BrokenManualChildItem (zero FPs on [GameClass] types or valid manual subclasses)
        var diag011 = Assert.Single(sptil011);
        Assert.Contains("BrokenManualChildItem", diag011.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var diag020 = Assert.Single(sptil020);
        Assert.Contains("BrokenManualChildItem", diag020.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // Zero SPTIL017 FPs across [GameClass] and manual subclasses
        Assert.Empty(sptil017);

        // SPTIL012 stays active on [GameClass] (flags Update(List<int>)), while OnItemReceived(MyGameItem) stays clean
        var diag012 = Assert.Single(sptil012);
        Assert.Contains("MyGameBehaviour.Update", diag012.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // Negative control under default auto mode: presence of SPTushonka.GameClasses.GameClassAttribute defers SPTIL010/011/020 while SPTIL012 still fires
        var autoDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);
        Assert.DoesNotContain(autoDiagnostics, static d => d.Id is "SPTIL010" or "SPTIL011" or "SPTIL020");
        var autoDiag012 = Assert.Single(autoDiagnostics, static d => d.Id == "SPTIL012");
        Assert.Contains("MyGameBehaviour.Update", autoDiag012.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil017_CoexistenceNarrowing_SkipsNonUnityNonIntPtrBaseCtorWhenDeferred_AndKeepsUnityObjectZeroAndWidening(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            // --- Skipped in deferred mode (upstream SPT0305): NonIntPtrBaseConstructor on non-UnityEngine.Object ---
            public sealed class NonUnityImplicitBase : GrenadeFactory
            {
                public NonUnityImplicitBase(IntPtr ptr) : base(ptr) { }
                public NonUnityImplicitBase() { }
            }

            public sealed class NonUnityExplicitBase : GrenadeFactory
            {
                public NonUnityExplicitBase(IntPtr ptr) : base(ptr) { }
                public NonUnityExplicitBase() : base() { }
            }

            public sealed class NonUnityParameterizedBase : InventoryController
            {
                public NonUnityParameterizedBase(IntPtr ptr) : base(ptr) { }
                public NonUnityParameterizedBase(Player p) : base(p, true) { }
            }

            // --- Kept in ALL modes: UnityEngine.Object : base() + ZeroOrDefaultIntPtr + ImplicitIntWidening ---
            public sealed class UnityImplicitBase : Player
            {
                public UnityImplicitBase(IntPtr ptr) : base(ptr) { }
                public UnityImplicitBase() { }
            }

            public sealed class UnityExplicitBase : Player
            {
                public UnityExplicitBase(IntPtr ptr) : base(ptr) { }
                public UnityExplicitBase() : base() { }
            }

            public sealed class NonUnityZeroPtr : GrenadeFactory
            {
                public NonUnityZeroPtr(IntPtr ptr) : base(ptr) { }
                public NonUnityZeroPtr() : base(IntPtr.Zero) { }
            }

            public sealed class NonUnityDefaultPtr : GrenadeFactory
            {
                public NonUnityDefaultPtr(IntPtr ptr) : base(ptr) { }
                public NonUnityDefaultPtr(string tag) : base(default) { _ = tag; }
            }

            public sealed class NonUnityImplicitIntWidening : GrenadeFactory
            {
                public NonUnityImplicitIntWidening(IntPtr ptr) : base(ptr) { }
                public NonUnityImplicitIntWidening(int rawId) : base(rawId) { }
            }

            public sealed class NonUnityThisDelegationZeroAndWidening : GrenadeFactory
            {
                public NonUnityThisDelegationZeroAndWidening(IntPtr ptr) : base(ptr) { }
                public NonUnityThisDelegationZeroAndWidening() : this(IntPtr.Zero) { }
                public NonUnityThisDelegationZeroAndWidening(int rawId) : this((IntPtr)0) { _ = rawId; }
            }

            public sealed class UnityZeroAndWidening : Player
            {
                public UnityZeroAndWidening(IntPtr ptr) : base(ptr) { }
                public UnityZeroAndWidening() : base(IntPtr.Zero) { }
                public UnityZeroAndWidening(int rawId) : base(rawId) { }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil017 = diagnostics.Where(static d => d.Id == "SPTIL017").ToArray();
        var messages = sptil017.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        // All 9 UnityEngine.Object / ZeroOrDefaultIntPtr / ImplicitIntWidening hits MUST stay active in every mode
        Assert.Contains(messages, static m => m.Contains("UnityImplicitBase()", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("UnityExplicitBase()", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("NonUnityZeroPtr()", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("NonUnityDefaultPtr(string)", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("NonUnityImplicitIntWidening(int)", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("NonUnityThisDelegationZeroAndWidening()", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("NonUnityThisDelegationZeroAndWidening(int)", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("UnityZeroAndWidening()", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("UnityZeroAndWidening(int)", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Equal(9, sptil017.Length);
            Assert.DoesNotContain(messages, static m => m.Contains("NonUnityImplicitBase()", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("NonUnityExplicitBase()", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("NonUnityParameterizedBase(", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(12, sptil017.Length);
            Assert.Contains(messages, static m => m.Contains("NonUnityImplicitBase()", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("NonUnityExplicitBase()", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("NonUnityParameterizedBase(", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("auto", true, true)]
    [InlineData("defer", false, true)]
    [InlineData("full", true, false)]
    public async Task Sptil011And020_MultiCtorBypass_FiresInDeferredModeWhenSiblingCtorSatisfiesCall_AndStaysDeferredOnSingleCtor(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // Single-ctor class -> upstream SPT0305/SPT0306 cover it, so deferred in auto/defer
            public sealed class SingleCtorMissingBoth : GrenadeFactory
            {
                public SingleCtorMissingBoth(IntPtr ptr) : base(ptr) { }

                public SingleCtorMissingBoth()
                    : base(ClassInjector.DerivedConstructorPointer<SingleCtorMissingBoth>())
                {
                }
            }

            // Multi-ctor bypass -> ctor 1 calls DerivedConstructorBody + InvokeBaseConstructor (blinding upstream's type-wide token scan),
            // ctor 2 omits both -> SPTIL011 + SPTIL020 MUST fire on ctor 2 even in auto/defer!
            public sealed class MultiCtorBypass : GrenadeFactory
            {
                public MultiCtorBypass(IntPtr ptr) : base(ptr) { }

                public MultiCtorBypass()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorBypass>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor(this);
                }

                public MultiCtorBypass(int tag)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorBypass>())
                {
                    _ = tag;
                }
            }

            // Multi-ctor where NEITHER ctor calls DerivedConstructorBody/InvokeBaseConstructor -> upstream covers it, stays deferred in auto/defer
            public sealed class MultiCtorAllMissing : GrenadeFactory
            {
                public MultiCtorAllMissing(IntPtr ptr) : base(ptr) { }

                public MultiCtorAllMissing()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorAllMissing>())
                {
                }

                public MultiCtorAllMissing(int tag)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorAllMissing>())
                {
                    _ = tag;
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil011 = diagnostics.Where(static d => d.Id == "SPTIL011")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();
        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        // MultiCtorBypass(int) MUST fire in every mode (auto, defer, full)
        Assert.Contains(sptil011, static m => m.Contains("MultiCtorBypass(int)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static m => m.Contains("MultiCtorBypass(int)", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Single(sptil011);
            Assert.Single(sptil020);
        }
        else
        {
            Assert.Equal(4, sptil011.Length);
            Assert.Equal(4, sptil020.Length);
        }
    }

    [Theory]
    [InlineData("auto", true, true)]
    [InlineData("defer", false, true)]
    [InlineData("full", true, false)]
    public async Task Sptil020_MultiCtorDelegationToSingleCtorBase_ResolvesBodyFlowInDeferredModes(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1-ctor managed base class whose single non-IntPtr constructor calls DerivedConstructorBody(this)
            public class SingleCtorDerivedBase : Il2CppSystem.Object
            {
                public SingleCtorDerivedBase(IntPtr ptr) : base(ptr) { }

                protected SingleCtorDerivedBase(IntPtr ptr, string tag) : base(ptr)
                {
                    _ = tag;
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            // Clean multi-ctor subclass where every non-IntPtr ctor delegates to the 1-ctor base -> 0 SPTIL020 in all modes
            public sealed class MultiCtorAllDelegateToSingleCtorBase : SingleCtorDerivedBase
            {
                public MultiCtorAllDelegateToSingleCtorBase(IntPtr ptr) : base(ptr) { }

                public MultiCtorAllDelegateToSingleCtorBase()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorAllDelegateToSingleCtorBase>(), "a")
                {
                }

                public MultiCtorAllDelegateToSingleCtorBase(int value)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorAllDelegateToSingleCtorBase>(), value.ToString())
                {
                }
            }

            // Mixed multi-ctor subclass: ctor 1 calls DerivedConstructorBody directly, ctor 2 delegates to 1-ctor base -> 0 SPTIL020 in all modes
            public sealed class MultiCtorMixedDirectAndBaseDelegation : SingleCtorDerivedBase
            {
                public MultiCtorMixedDirectAndBaseDelegation(IntPtr ptr) : base(ptr) { }

                public MultiCtorMixedDirectAndBaseDelegation()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorMixedDirectAndBaseDelegation>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }

                public MultiCtorMixedDirectAndBaseDelegation(int value)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorMixedDirectAndBaseDelegation>(), value.ToString())
                {
                }
            }

            // Bypass multi-ctor subclass: ctor 1 satisfies DerivedConstructorBody ONLY via the 1-ctor base,
            // ctor 2 omits DerivedConstructorBody -> SPTIL020 MUST fire on ctor 2 in auto, defer, and full!
            public sealed class MultiCtorBypassWithBaseDelegatingSibling : SingleCtorDerivedBase
            {
                public MultiCtorBypassWithBaseDelegatingSibling(IntPtr ptr) : base(ptr) { }

                public MultiCtorBypassWithBaseDelegatingSibling()
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorBypassWithBaseDelegatingSibling>(), "base-body")
                {
                }

                public MultiCtorBypassWithBaseDelegatingSibling(int tag)
                    : base(ClassInjector.DerivedConstructorPointer<MultiCtorBypassWithBaseDelegatingSibling>())
                {
                    _ = tag;
                }
            }

            // Negative control: 1-ctor class missing DerivedConstructorBody stays deferred in auto/defer, fires in full
            public sealed class SingleCtorStillDeferred : Il2CppSystem.Object
            {
                public SingleCtorStillDeferred(IntPtr ptr) : base(ptr) { }

                public SingleCtorStillDeferred()
                    : base(ClassInjector.DerivedConstructorPointer<SingleCtorStillDeferred>())
                {
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Contains(sptil020, static m => m.Contains("MultiCtorBypassWithBaseDelegatingSibling(int)", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static m => m.Contains("MultiCtorAllDelegateToSingleCtorBase", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static m => m.Contains("MultiCtorMixedDirectAndBaseDelegation", StringComparison.Ordinal));

        if (expectDeferred)
        {
            Assert.Single(sptil020);
        }
        else
        {
            Assert.Equal(2, sptil020.Length);
            Assert.Contains(sptil020, static m => m.Contains("SingleCtorStillDeferred()", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sptil012_ChecksUnityCallbackArity_SuppressingNonUnityArityOverloads()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ArityCheckedBehaviour : MonoBehaviour
            {
                public ArityCheckedBehaviour(IntPtr ptr) : base(ptr) { }

                // Non-Unity arity overloads with managed types: ClassInjector skips them safely, never bound as Unity callbacks
                private void Reset(List<int> items) { }
                private void Update(List<int> items) { }
                private void OnTriggerEnter(List<int> a, List<int> b) { }
                private void OnAudioFilterRead(List<int> onlyOneArg) { }

                // True Unity callback arities with unsupported managed signatures MUST still trigger SPTIL012
                private Task Start() => Task.CompletedTask;
                private void OnTriggerEnter(List<int> badCollider) { }
                private void OnAudioFilterRead(float[] data, int channels) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true);

        var sptil012 = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]))
            .Where(static d => d.Id == "SPTIL012")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(3, sptil012.Length);
        Assert.Contains(sptil012, static m => m.Contains("ArityCheckedBehaviour.Start", StringComparison.Ordinal));
        Assert.Contains(sptil012, static m => m.Contains("ArityCheckedBehaviour.OnTriggerEnter", StringComparison.Ordinal));
        Assert.Contains(sptil012, static m => m.Contains("ArityCheckedBehaviour.OnAudioFilterRead", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil012, static m => m.Contains("ArityCheckedBehaviour.Reset", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil012, static m => m.Contains("ArityCheckedBehaviour.Update", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil020_EarlyReturnBypassingDerivedConstructorBody_ReportsError_WhileThrowAndPostBodyReturnStayClean()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            // 1. Early `if (skip) return;` bypasses DerivedConstructorBody(this) -> MUST report SPTIL020
            public sealed class EarlyIfReturnBypass : Il2CppSystem.Object
            {
                public EarlyIfReturnBypass(IntPtr ptr) : base(ptr) { }

                public EarlyIfReturnBypass(bool skip)
                    : base(ClassInjector.DerivedConstructorPointer<EarlyIfReturnBypass>())
                {
                    if (skip)
                    {
                        return;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            // 2. Early return inside switch case bypasses DerivedConstructorBody(this) -> MUST report SPTIL020
            public sealed class EarlySwitchReturnBypass : Il2CppSystem.Object
            {
                public EarlySwitchReturnBypass(IntPtr ptr) : base(ptr) { }

                public EarlySwitchReturnBypass(int mode)
                    : base(ClassInjector.DerivedConstructorPointer<EarlySwitchReturnBypass>())
                {
                    switch (mode)
                    {
                        case 0:
                            return;
                        default:
                            break;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            // 3. Valid cases: return after DerivedConstructorBody, throw guard before body, body in early-return branch, lambda return
            public sealed class SafeEarlyExits : Il2CppSystem.Object
            {
                public SafeEarlyExits(IntPtr ptr) : base(ptr) { }

                public SafeEarlyExits(bool skip)
                    : base(ClassInjector.DerivedConstructorPointer<SafeEarlyExits>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    if (skip)
                    {
                        return;
                    }
                }

                public SafeEarlyExits(string? arg)
                    : base(ClassInjector.DerivedConstructorPointer<SafeEarlyExits>())
                {
                    if (arg is null)
                    {
                        throw new ArgumentNullException(nameof(arg));
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }

                public SafeEarlyExits(int mode, bool flag)
                    : base(ClassInjector.DerivedConstructorPointer<SafeEarlyExits>())
                {
                    Action cb = () => { return; };
                    _ = cb;
                    if (flag)
                    {
                        ClassInjector.DerivedConstructorBody(this);
                        return;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }

                // Recovering try/catch whose catch clause falls through into DerivedConstructorBody(this)
                public SafeEarlyExits(double value)
                    : base(ClassInjector.DerivedConstructorPointer<SafeEarlyExits>())
                {
                    try
                    {
                        throw new InvalidOperationException();
                    }
                    catch
                    {
                        _ = value;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var sptil020 = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full")))
            .Where(static d => d.Id == "SPTIL020")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(2, sptil020.Length);
        Assert.Contains(sptil020, static m => m.Contains("EarlyIfReturnBypass(bool)", StringComparison.Ordinal));
        Assert.Contains(sptil020, static m => m.Contains("EarlySwitchReturnBypass(int)", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static m => m.Contains("SafeEarlyExits", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil030_NonAbstractGenericManagedIl2CppSubclasses_ReportErrorAndSkipAbstractAndNonGeneric()
    {
        const string source = """
            using System;
            using UnityEngine;

            namespace SampleMod;

            // 1. Non-abstract open generic MonoBehaviour subclass -> SPTIL030
            public sealed class GenericManagedBehaviour<T> : MonoBehaviour
            {
                public GenericManagedBehaviour(IntPtr ptr) : base(ptr) { }
            }

            // 2. Non-abstract & abstract nested Il2CppObjectBase subclasses inside generic outer class -> SPTIL030 (IsGenericType == true)
            public sealed class OuterGenericHost<T>
            {
                public sealed class NestedBehaviour : MonoBehaviour
                {
                    public NestedBehaviour(IntPtr ptr) : base(ptr) { }
                }

                // Also fails ClassInjector when inherited by a concrete subclass
                public abstract class AbstractNestedBase : MonoBehaviour
                {
                    protected AbstractNestedBase(IntPtr ptr) : base(ptr) { }
                }
            }

            // 3. Abstract generic base AND concrete subclass inheriting closed managed generic base -> BOTH SPTIL030
            public abstract class AbstractGenericBase<T> : MonoBehaviour
            {
                protected AbstractGenericBase(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ConcreteIntBehaviour : AbstractGenericBase<int>
            {
                public ConcreteIntBehaviour(IntPtr ptr) : base(ptr) { }
            }

            // Safe: plain managed generic helper + composition into non-generic MonoBehaviour
            public sealed class PlainGenericHelper<T>
            {
                public T? Value { get; set; }
            }

            public sealed class ComposedIntBehaviour : MonoBehaviour
            {
                private readonly PlainGenericHelper<int> _helper = new();
                public ComposedIntBehaviour(IntPtr ptr) : base(ptr) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil030 = diags.Where(static d => d.Id == "SPTIL030").ToArray();
        Assert.Equal(5, sptil030.Length);
        Assert.All(sptil030, static d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GenericManagedBehaviour<T>", StringComparison.Ordinal));
        Assert.Contains(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("NestedBehaviour", StringComparison.Ordinal));
        Assert.Contains(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AbstractNestedBase", StringComparison.Ordinal));
        Assert.Contains(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AbstractGenericBase<T>", StringComparison.Ordinal));
        Assert.Contains(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ConcreteIntBehaviour", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ComposedIntBehaviour", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task Sptil030_StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using System;
            using UnityEngine;

            namespace SampleMod;

            public sealed class GenericManagedBehaviour<T> : MonoBehaviour
            {
                public GenericManagedBehaviour(IntPtr ptr) : base(ptr) { }
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diags, static d => d.Id == "SPTIL030");
    }

    [Fact]
    public async Task Sptil010_ParameterlessMonoBehaviourAndScriptableObject_ReportsWarning_WhileNonUnityAndExplicitCtorStayError()
    {
        const string source = """
            using System;
            using EFT;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ParameterlessBehaviour : MonoBehaviour
            {
                public int Value;
            }

            public sealed class ParameterlessAsset : ScriptableObject
            {
                public string NameTag = string.Empty;
            }

            public sealed class ExplicitCtorBehaviour : MonoBehaviour
            {
                public ExplicitCtorBehaviour() { }
            }

            public sealed class ParameterlessPlayer : Player;
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]))
            .Where(static d => d.Id == "SPTIL010")
            .ToArray();

        Assert.Equal(4, diags.Length);

        var beh = Assert.Single(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ParameterlessBehaviour", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Warning, beh.Severity);

        var asset = Assert.Single(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ParameterlessAsset", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Warning, asset.Severity);

        var explicitBeh = Assert.Single(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ExplicitCtorBehaviour", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Error, explicitBeh.Severity);

        var player = Assert.Single(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ParameterlessPlayer", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Error, player.Severity);
    }

    [Theory]
    [InlineData("full", true)]
    [InlineData("auto", true)]
    [InlineData("defer", true)]
    public async Task Sptil017_ObjectCreationOnImplicitParameterlessCtor_ReportsErrorInAllCoexistenceModes(
        string mode,
        bool includeUpstreamGameClass)
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class ExtendedProductionScheme : Player
            {
                public string Tag { get; set; } = string.Empty;
            }

            // Never instantiated via 'new' -> must NOT trigger SPTIL017
            public sealed class NeverConstructedSubclass : Player;

            // Proper derived pointer ctor -> must NOT trigger SPTIL017
            public sealed class SafeDerivedScheme : Player
            {
                public SafeDerivedScheme(IntPtr ptr) : base(ptr) { }
                public SafeDerivedScheme() : base(ClassInjector.DerivedConstructorPointer<SafeDerivedScheme>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public static class Factory
            {
                public static ExtendedProductionScheme CreateBroken() => new ExtendedProductionScheme { Tag = "x" };
                public static SafeDerivedScheme CreateSafe() => new SafeDerivedScheme();
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticIl2CppBasesReference.Value]);

        var diags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode)))
            .Where(static d => d.Id == "SPTIL017")
            .ToArray();

        var hit = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("ExtendedProductionScheme", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("NeverConstructedSubclass", StringComparison.Ordinal));
    }
}
