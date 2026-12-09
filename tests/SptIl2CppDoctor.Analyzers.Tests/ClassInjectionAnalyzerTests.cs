using System.Globalization;
using Microsoft.CodeAnalysis;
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

                // 1. Generic instance method whose non-generic types pass IsTypeSupported -> exported with MethodPointer == 0
                public T ResolveGeneric<T>(T item, int count) => item;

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
}
